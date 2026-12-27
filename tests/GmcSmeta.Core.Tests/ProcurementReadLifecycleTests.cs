using System.Threading;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementReadLifecycleTests
{
    [Fact]
    public void RuntimeBuyScopeDoesNotCompileFixtureProvenanceOrGrantLinkedNoteAdmission()
    {
        const string editable = "SELECT CASE WHEN c.locked=0 AND ISNULL(c.stage_rest,0)=0 " +
            "AND ISNULL(o.archived,0)=0 AND " +
            "CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Updateability'))=N'READ_WRITE' " +
            "THEN 1 ELSE 0 END ";
        const string owner = " FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=@id";

        var runtime = SqlServerProcurement.OwnedBuyWriteScopeFor(runtime: true);
        Assert.Equal(editable + ", CAST(NULL AS nvarchar(40))" + owner, runtime);
        Assert.DoesNotContain("dbo.__pilot_provenance", runtime);
        Assert.DoesNotContain("gmc_write_adapters", runtime);

        var fixture = SqlServerProcurement.OwnedBuyWriteScopeFor(runtime: false);
        Assert.Equal(editable +
            ", CASE WHEN COL_LENGTH(N'dbo.gmc_write_operations',N'generated_identity') IS NOT NULL " +
            "AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=N'" +
            SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind + "' " +
            "AND protocol_version=2 AND enabled=1) THEN (SELECT CASE WHEN COUNT_BIG(*)=1 THEN MAX(token) END " +
            "FROM dbo.__pilot_provenance) END" + owner, fixture);

        // Both existing owned read routes use the same immutable launch gate.
        var source = AppResourceSource.ReadSource(Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerProcurement.cs"));
        Assert.Contains("OwnedBuyWriteScope => OwnedBuyWriteScopeFor(SqlRuntimeAdmission.Active)", source);
        Assert.Contains("(includeProcurementIdentity ? OwnedBuyWriteScope : BuyWriteScope), conn, tx)", source);
        Assert.Contains("new SqlCommand(OwnedBuyWriteScope, conn, tx)", source);
        Assert.Contains("ReadLinkedNoteNonce(reader) != basis.Snapshot.LinkedNoteNonce", source);
        Assert.Contains("if (reader.IsDBNull(1)) return null;", source);
    }

    [Fact]
    public void NonemptyOwnedWindowSkipsHistoryReadOnlyForTheUnchangedPublishedSelection()
    {
        var load = AppResourceSource.ReadSource("ProcurementPane.Loading.cs");
        var selection = AppResourceSource.ReadSource("ProcurementPane.xaml.cs");
        var sql = Path.Combine("..", "GmcSmeta.Core", "Db", "SqlServerProcurement.cs");
        var deltaStart = load.IndexOf("if (refresh?.Delta is { } delta)", StringComparison.Ordinal);
        var deltaEnd = load.IndexOf("// An idle poll already", deltaStart, StringComparison.Ordinal);
        var delta = load[deltaStart..deltaEnd];
        Assert.Contains("FindRetainableMovementHistory(prefetched)", load[..deltaStart]);
        Assert.Contains("_buyFeedRetainedHistoryRow = historyRowToKeep;", delta);
        Assert.Contains("ReferenceEquals(historyRowToKeep, SelectedHistoryRow())", delta);
        Assert.Contains("_movementHistoryObservedCursor = scoped.Cursor;", delta);
        Assert.Contains("else if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();", delta);
        Assert.Contains("ReferenceEquals(row, _buyFeedRetainedHistoryRow)", selection);
        Assert.Contains("if (!retainFeedHistory)", selection);
        Assert.Contains("if (loadHistory && !retainFeedHistory", selection);
        Assert.Contains("CompleteWindowFrom = basis.Cursor", AppResourceSource.ReadSource(sql));
    }

    [Theory]
    [InlineData(12, 14, false, false, false, true)]  // another row changed
    [InlineData(13, 14, false, false, false, true)]  // history read during the window
    [InlineData(11, 14, false, false, false, false)] // gap before start
    [InlineData(15, 14, false, false, false, false)] // don't move history backwards
    [InlineData(12, 14, true, false, false, false)]  // changed selected row
    [InlineData(12, 14, false, true, false, false)]  // full rebootstrap / no proof
    [InlineData(12, 14, false, false, true, false)]  // different generation
    public void MovementHistoryRequiresAnUnchangedPositionAndCompleteWindow(
        long historyVersion, long windowEnd, bool selectedChanged, bool fullFallback, bool epochChanged, bool expected)
    {
        var epoch = Guid.NewGuid();
        var @base = new SqlWriteFeedCursor(epoch, 12, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, windowEnd, 1, 7);
        var history = new SqlWriteFeedCursor(epochChanged ? Guid.NewGuid() : epoch, historyVersion, 1, 7);
        var other = new SqlServerProcurement.BuyRow(selectedChanged ? 10 : 20, "s", "p", "m", 1, 0,
            "none", "", "", "", null, "", "", "", null, null, "", "", false, 0, 0, false, false, []);
        var snapshot = new SqlServerProcurement.ScopedBuySnapshot(new([other], [], "", DateTime.Today),
            end, System.Collections.Immutable.ImmutableDictionary<(long, SqlProcurementField), SqlProcurementFieldOriginal>.Empty,
            null, 1, true, true);
        var refresh = new SqlServerProcurement.ScopedBuyRefresh(snapshot,
            fullFallback ? null : new([other], [], end)) { CompleteWindowFrom = fullFallback ? null : @base };
        Assert.Equal(expected, refresh.CanRetainMovementHistory(10, history));
        Assert.False(refresh.CanRetainMovementHistory(10, null));
        var broken = refresh with { Snapshot = snapshot with { HistoryLost = true } };
        Assert.False(broken.CanRetainMovementHistory(10, history));
    }

    [Fact]
    public void RecoveredInlineReceiptCannotSendTheRetainedRightHandDraft()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var owner = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.ScopedCells.cs"));
        Assert.Contains("pending = pending with { JournalRecovery = true };", owner);
        Assert.Contains("if (!pending.JournalRecovery && continuation && matches", owner);
        Assert.Contains("deferred.Visit == _controlExportVisibilityGeneration", owner);
        Assert.Contains("RecoverUnsentScopedBuyInline(deferred.Original, deferred.Input, reason);", owner);
    }

    [Fact]
    public void NonInlineJournalRecoveryCannotSettleOrPublishFromAnEarlierVisibleVisit()
    {
        var source = AppResourceSource.ReadSource("ProcurementPane.ScopedCells.cs");
        var queryAt = source.IndexOf("if (queriedJournal)", StringComparison.Ordinal);
        var lookupAt = source.IndexOf("result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32", queryAt, StringComparison.Ordinal);
        var query = source[queryAt..lookupAt];
        Assert.DoesNotContain("pending.Inline", query);
        var latch = query.IndexOf("pending = pending with { JournalRecovery = true };", StringComparison.Ordinal);
        var retain = query.IndexOf("_pendingScopedBuy = pending;", StringComparison.Ordinal);
        var visit = query.IndexOf("if (!RecoveryVisitCurrent()) return;", StringComparison.Ordinal);
        Assert.True(latch >= 0 && retain > latch && visit > retain);
        Assert.Contains("attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration", source);
        Assert.Contains("ReferenceEquals(pending.Owner, Window.GetWindow(this))", source);

        var confirmed = source.IndexOf("_pendingScopedBuy = confirmed;", lookupAt, StringComparison.Ordinal);
        var beforePublish = source.IndexOf("if (confirmed.JournalRecovery && !RecoveryVisitCurrent()) return;", confirmed, StringComparison.Ordinal);
        var publish = source.IndexOf("await TryPatchScopedBuyRowsAsync(confirmed)", confirmed, StringComparison.Ordinal);
        Assert.True(confirmed > lookupAt && beforePublish > confirmed && publish > beforePublish);
        var fenced = source.IndexOf("else if (SqlWriteReceipt.IsConfirmedNonApplication", publish, StringComparison.Ordinal);
        var beforeClear = source.IndexOf("if (pending.JournalRecovery && !RecoveryVisitCurrent()) return;", fenced, StringComparison.Ordinal);
        var clear = source.IndexOf("ClearScopedBuyPending();", fenced, StringComparison.Ordinal);
        Assert.True(fenced > publish && beforeClear > fenced && clear > beforeClear);
        Assert.Contains("if (pending.Result is not null) _ = RecoverScopedBuyAsync();", source);
    }

    [Fact]
    public void PreCancelledReadsDoNotOpenOrExecuteSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var connection = new SqlConnection();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerProcurement.ReadBuySnapshotIfChanged("", 1, "", null, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerProcurement.MovementsForPosition(connection, 1, 1, cancellation.Token));
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("reordered", true)]
    [InlineData("missing", false)]
    [InlineData("wrong", false)]
    [InlineData("duplicate", false)]
    [InlineData("midnight", false)]
    [InlineData("too-large", false)]
    public void SparseReadRequiresExactIdsAndDay(string scenario, bool expected)
    {
        var day = new DateTime(2026, 11, 28);
        long[] ids = { 1, 2 }, returned = { 1, 2 };
        var after = day;
        switch (scenario)
        {
            case "reordered": returned = new long[] { 2, 1 }; break;
            case "missing": returned = new long[] { 1 }; break;
            case "wrong": returned = new long[] { 1, 3 }; break;
            case "duplicate": returned = new long[] { 1, 1 }; break;
            case "midnight": after = day.AddDays(1); break;
            case "too-large": ids = returned = Enumerable.Range(1, 257).Select(i => (long)i).ToArray(); break;
        }
        Assert.Equal(expected, SqlServerProcurement.CanPublishBuyDelta(ids, returned, day, after));
    }

    [Fact]
    public void OwnedSparseReadUsesLogicalLimitWithoutRelaxingPhysicalOrLegacyLimit()
    {
        var day = new DateTime(2026, 12, 15);
        var ids = Enumerable.Range(1, SqlProcurementFieldCommand.MaxOwnedPositions).Select(i => (long)i).ToArray();
        Assert.True(SqlServerProcurement.CanPublishOwnedBuyDelta(ids, ids.Reverse().ToArray(), day, day));
        Assert.False(SqlServerProcurement.CanPublishBuyDelta(ids, ids, day, day));
        Assert.False(SqlServerProcurement.CanPublishOwnedBuyDelta(ids, ids[..^1], day, day));
        Assert.False(SqlServerProcurement.CanPublishOwnedBuyDelta(ids, ids[..^1].Append(1L).ToArray(), day, day));
        Assert.False(SqlServerProcurement.CanPublishOwnedBuyDelta(ids, ids[..^1].Append(long.MaxValue).ToArray(), day, day));
        Assert.False(SqlServerProcurement.CanPublishOwnedBuyDelta(ids, ids, day, day.AddDays(1)));
        var tooLarge = ids.Append((long)ids.Length+1).ToArray();
        Assert.False(SqlServerProcurement.CanPublishOwnedBuyDelta(tooLarge, tooLarge, day, day));
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlServerProcurement.BuyRowsQuery(SqlServerProcurement.MaxIncrementalBuyRows+1));
    }

    [Fact]
    public void SparseStructureTracksExactParentAndOrder()
    {
        var key = new SqlServerProcurement.BuyRowStructure(1, 2, 3, 4, 5, 6);
        Assert.Equal(key, key with { });
        Assert.NotEqual(key, key with { ParentPositionId = 7 });
        Assert.NotEqual(key, key with { ParentSystemId = 7 });
        Assert.NotEqual(key, key with { SystemOrder = 7 });
        Assert.NotEqual(key, key with { PositionOrder = 7 });
    }

    [Fact]
    public void DeferredSelectionBelongsToOneVisibleVisitAndDoesNotMutateAfterReentry()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        var loader = File.ReadAllText(Path.Combine(app, "ProcurementPane.Loading.cs"));
        Assert.Contains("request == _buySelectionRequest", pane);
        Assert.Contains("attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration", pane);
        Assert.Contains("_buySelectionNeedsResume |= _buySelectionQueued;", loader);
        var resume = loader.IndexOf("private void ResumeVisibleBuyReads()", StringComparison.Ordinal);
        var repaint = loader.IndexOf("PublishBuySelectionCore(loadHistory: false);", resume, StringComparison.Ordinal);
        var resumedRead = loader.IndexOf("ResumeScopedBuyPending()", resume, StringComparison.Ordinal);
        Assert.True(resume >= 0 && repaint > resume && resumedRead > repaint);
        var publish = pane[pane.IndexOf("private void PublishBuySelectionCore", StringComparison.Ordinal)..];
        foreach (var call in new[] { "MovementHistoryGrid.ItemsSource = null;",
            "ReplacementDetail.Text = row?.Replacement ?? \"\";",
            "ResponsibleDetail.Text = row?.Responsible ?? \"\";",
            "DirectDetail.IsChecked = row?.DirectToSite ?? false;" })
        {
            var boundary = publish.IndexOf(call, StringComparison.Ordinal);
            Assert.True(boundary >= 0);
            Assert.StartsWith("if (!SelectionVisitCurrent()) return;", publish[(boundary + call.Length)..].TrimStart());
        }
    }

    [Fact]
    public void RealizedBuyEditorBlocksPublicationWithoutDiscardingReceipt()
    {
        var loader = AppResourceSource.ReadSource("ProcurementPane.Loading.cs");
        var reload = loader[loader.IndexOf("private async Task<bool> ReloadAsync", StringComparison.Ordinal)..];
        var editor = reload.IndexOf("if (GridEditInteraction.EditingCellContent(BuyGrid) is not null ||", StringComparison.Ordinal);
        var settle = reload.IndexOf("!GridEditInteraction.FinishIdleRowEdit(BuyGrid)", StringComparison.Ordinal);
        var invalidate = reload.IndexOf("_revision = \"\";", StringComparison.Ordinal);
        Assert.True(editor >= 0 && settle > editor && invalidate > settle);
        Assert.Contains("if (requiredReadback && GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))", reload[editor..settle]);
        Assert.Contains("!ReferenceEquals(pendingBefore, _pendingScopedBuy)) return false;", reload[settle..invalidate]);
        Assert.Contains("bool ScopedReloadVisitCurrent() => !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)", reload);
        Assert.DoesNotContain("ClearScopedBuyPending()", reload[..invalidate]);
        var queue = AppResourceSource.ReadSource("ProcurementPane.CellQueue.cs");
        var wait = queue.IndexOf("if (_buyEditSnapshot is not null || GridEditInteraction.EditingCellContent(BuyGrid) is not null)", StringComparison.Ordinal);
        var rowCommit = queue.IndexOf("!BuyGrid.CommitEdit(DataGridEditingUnit.Row, true)", StringComparison.Ordinal);
        Assert.True(wait >= 0 && rowCommit > wait);
        Assert.Contains("continue;", queue[wait..rowCommit]);
        Assert.Contains("_buyEditSnapshot is null && !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)", queue);
        var pane = AppResourceSource.ReadSource("ProcurementPane.xaml.cs");
        var begin = pane[pane.IndexOf("private void BuyGrid_BeginningEdit", StringComparison.Ordinal)..];
        var block = begin.IndexOf("if (_applyingBuySnapshot || _restoringBuySelection)", StringComparison.Ordinal);
        var reset = begin.IndexOf("_buyEditSnapshot = null;", StringComparison.Ordinal);
        Assert.True(block >= 0 && reset > block);
        Assert.Contains("e.Cancel = true;", begin[block..reset]);
    }

    [Fact]
    public void OnlyOrdinaryReloadsAreCancellableAndHistoryUsesOneConnection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var loader = File.ReadAllText(Path.Combine(app, "ProcurementPane.Loading.cs"));
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        var incremental = File.ReadAllText(Path.Combine(app, "ProcurementPane.Incremental.cs")).ReplaceLineEndings("\n");
        Assert.Contains("bool requiredReadback = true", loader);
        Assert.Contains("requiredReadback ? null : new CancellationTokenSource()", loader);
        Assert.Contains("token.IsCancellationRequested || generation != _reloadGeneration", loader);
        Assert.Contains("token.IsCancellationRequested || generation != _historyLoadToken", loader);
        Assert.Contains("conn, _contractId, row.PositionId, token", loader);
        Assert.Contains("CancelMovementHistory();", pane);
        Assert.Contains("else SuspendBuyReads();", pane);
        Assert.Contains("TryReloadAsync(allowUnchanged: true, requiredReadback: false)", pane);
        Assert.Contains("ReloadAsync(preserveStatus: true)", incremental);
        Assert.Contains("catch (Exception) when (!requiredReadback &&", loader);
        Assert.Contains("_ = _owner.TryReloadAsync();", pane);
        Assert.Contains("_allRows = items;", loader);
        Assert.Contains("await Task.Run(() => PrepareBuyRows(accepted, token), token)", loader);
        var projection = loader.IndexOf("await Task.Run(() => PrepareBuyRows", StringComparison.Ordinal);
        var guard = loader.IndexOf("generation != _reloadGeneration", projection, StringComparison.Ordinal);
        var publish = loader.IndexOf("_allRows = items;", StringComparison.Ordinal);
        Assert.True(projection >= 0 && guard > projection && publish > guard);
        Assert.Contains("if (accepted.Day != DateTime.Today)", loader);
        Assert.Contains("RefreshBuySnapshotOwnedSchema32Async", loader);
        Assert.Contains("_scopedBuyPollTimer?.Stop();", loader);
        Assert.Contains("_scopedBuyPollCancellation?.Cancel();", loader);
        Assert.Contains("if (_scopedBuyPollCancellation is not null || !CanPollScopedBuy()) return;", loader);
        Assert.Contains("!GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) && !HasUnsubmittedBuyDetails()", loader);
        Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)", loader);
        Assert.Contains("if (!CanPublish()) return;", loader);
        Assert.Contains("if (refresh.Delta is { Rows.Count: 0 })", loader);
        Assert.Contains("prefetched: refresh", loader);
        Assert.Contains("preparedRows = await Task.Run(() => PrepareBuyRows(snapshot, token), token)", loader);
        Assert.Contains("preparedRows ?? await Task.Run(() => PrepareBuyRows(accepted, token), token)", loader);
        Assert.Contains("preparedReplacements: replacements", loader);
        Assert.Contains("if (prefetched is not null)", loader);
        Assert.Contains("var refresh = prefetched ??", loader);
        Assert.Contains("TryPrepareBuyFeedReplacements(delta, out replacements)", loader);
        Assert.Contains("if (delta.Rows.Count != 0)", loader);
        Assert.Contains("TryPrepareBuyReplacements(delta.Rows, delta.Rows.Count", loader);
        Assert.Contains("if (replacements.Count != 0) PublishBuyReplacements(replacements);", loader);
        Assert.Contains("_scopedBuyHistoryCursor = scoped.Cursor;", loader);
        // A synchronous WPF rebind must not publish the old visit's cursor or consume its pending receipt.
        Assert.Contains("if (_scopedBuyNonce is not null && _applyingBuySnapshot) return false;", loader);
        Assert.Contains("attachment == _attachmentGeneration && IsLoaded && (requiredReadback || IsVisible)", loader);
        Assert.Contains("ReferenceEquals(pending, _pendingScopedBuy)", loader);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)", loader);
        foreach (var call in new[] { "PublishBuyReplacements(replacements);", "RebuildScopeFilters();",
            "UpdateCategoryCounts();", "ApplyProcurementFilters();" })
        {
            var boundary = loader.IndexOf(call, loader.IndexOf("private async Task<bool> ReloadAsync", StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.True(boundary >= 0);
            Assert.StartsWith("if (!CanPublishScopedReload()) return false;", loader[(boundary + call.Length)..].TrimStart());
        }
        var revealIntent = loader.IndexOf("var revealCreated = pending is", StringComparison.Ordinal);
        var completion = loader.IndexOf("CompleteScopedBuyReadback(pending, pendingContinuation && !scoped!.HistoryLost, matches);", StringComparison.Ordinal);
        Assert.True(revealIntent >= 0 && completion > revealIntent);
        var reveal = loader[revealIntent..completion];
        Assert.Contains("pending.InlineVisit == recoveryVisit", reveal);
        Assert.Contains("var revealState = revealCreated && matches", reveal);
        Assert.Contains("TryRevealCreatedBuyRow(created, revealState, CanRevealCreated);", reveal);
        Assert.Contains("pending.SelectionVersion == _scopedBuySelectionVersion", reveal);
        Assert.Contains("ReferenceEquals(pending.SelectionAnchor.Item, BuyGrid.CurrentCell.Item)", reveal);
        Assert.Contains("ReferenceEquals(pending.SelectionAnchor.Column, BuyGrid.CurrentCell.Column)", reveal);
        Assert.Contains("SelectionVersion: _scopedBuySelectionVersion, SelectionAnchor: BuyGrid.CurrentCell", File.ReadAllText(Path.Combine(app, "ProcurementPane.ScopedCells.cs")));
        Assert.Contains("pending.InlineVisit == _controlExportVisibilityGeneration", reveal);
        Assert.Contains("ReferenceEquals(pending.Owner, Window.GetWindow(this))", reveal);
        Assert.Contains("ReferenceEquals(scoped, _scopedBuySnapshot)", reveal);
        Assert.Contains("if (!ScopedReloadVisitCurrent() || !ReferenceEquals(scoped, _scopedBuySnapshot)) return false;", reveal);
        Assert.DoesNotContain("GridSelectionScope.SelectRows(BuyGrid, new[] { created });", loader);
        var highlight = loader[loader.IndexOf("private void TryRevealCreatedBuyRow", StringComparison.Ordinal)..
            loader.IndexOf("private bool TryPrepareBuyFeedReplacements", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(source, BuyGrid.ItemsSource)", highlight);
        Assert.Contains("restored.CurrentId != expected.CurrentId", highlight);
        Assert.Contains("!ReferenceEquals(restored.Column, expected.Column)", highlight);
        Assert.Contains("!restored.Cells.ToHashSet().SetEquals(expected.Cells)", highlight);
        Assert.Contains("GridSelectionScope.RestoreKeyedCellsAndCurrent", highlight);
        Assert.Contains("isCurrent: SelectionCurrent", highlight);
        Assert.Contains("BuyGrid.SelectedCells.Count == columns.Length", highlight);
        Assert.Contains("ReferenceEquals(cell.Item, created)", highlight);
        Assert.DoesNotContain("TryCommitEditor", highlight);
        var delay = loader.IndexOf("await Task.Delay(150, token)", StringComparison.Ordinal);
        var historySql = loader.IndexOf("SqlServerDatabase.OpenAsync(_connectionString, token)", delay, StringComparison.Ordinal);
        Assert.True(delay >= 0 && historySql > delay);
        var historyLoad = loader[loader.IndexOf("private async Task LoadSelectedMovementHistoryAsync", StringComparison.Ordinal)..];
        Assert.Contains("!ReferenceEquals(_historyCancellation, cancellation)", historyLoad);
        Assert.Contains("ReferenceEquals(selected, row)", historyLoad);
        Assert.Contains("_buyCellSession is not null || _pendingScopedBuy is not null", historyLoad);
        Assert.True(historyLoad.IndexOf("_historyCancellation = cancellation;", StringComparison.Ordinal) <
            historyLoad.IndexOf("MovementHistoryGrid.ItemsSource = null;", StringComparison.Ordinal));
        foreach (var call in new[] { "MovementHistoryGrid.ItemsSource = null;", "MovementDeleteButton.IsEnabled = false;",
            "MovementEditButton.IsEnabled = false;", "MovementHistoryGrid.ItemsSource = rows;", "UpdateHistoryButtons();" })
        {
            var boundary = historyLoad.IndexOf(call, StringComparison.Ordinal);
            Assert.True(boundary >= 0);
            Assert.StartsWith("if (!HistoryVisitCurrent()) return;", historyLoad[(boundary + call.Length)..].TrimStart());
        }
        Assert.Contains("TryReloadAsync(allowUnchanged: true, requiredReadback: false)", loader);
        Assert.Contains("old.SnapshotStructure != row.Structure", incremental);
        Assert.Contains("CanPublishBuyDelta(ids, rows.Select", incremental);
        Assert.Contains("if (!TryReuseBuyPlan(replacements))", incremental);
        var scopedPatch = incremental[incremental.IndexOf("private async Task<bool> TryPatchScopedBuyRowsAsync", StringComparison.Ordinal)..];
        Assert.Contains("bool Superseded() => attachment != _attachmentGeneration || generation != _reloadGeneration", scopedPatch);
        var rebind = scopedPatch.IndexOf("PublishBuyReplacements(replacements);", StringComparison.Ordinal);
        var guardAfterRebind = scopedPatch.IndexOf("if (!IsLoaded || Superseded() || _snapshotDay != DateTime.Today ||\n                GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;", StringComparison.Ordinal);
        var cursorPublication = scopedPatch.IndexOf("_scopedBuyHistoryCursor = delta.ObservedCursor;", StringComparison.Ordinal);
        Assert.True(rebind >= 0 && guardAfterRebind > rebind && cursorPublication > guardAfterRebind);
        Assert.Contains("if (!published && !Superseded())", scopedPatch);
        Assert.Contains("_buyRowIndex ??= GridRowSequence.UniqueIndices(_allRows, row => row.PositionId)", incremental);
        Assert.Contains("if (index is null) return false;", incremental);
        Assert.Contains("_publishedBuyFilter != CurrentBuyFilter()", incremental);
        Assert.Contains("SameBuyPlanInputs(_allRows[x.Index], x.Row", incremental);
        Assert.Contains("visibleIndex.TryGetValue(row.PositionId, out var slot)", incremental);
        Assert.Contains("!ReferenceEquals(display[slot], _allRows[i])", incremental);
        Assert.Contains("_buyDisplayKeys[slot] != BuyDisplayKey.Of(_allRows[i])", incremental);
        Assert.Contains("if (visibleChanges.Count == 0)", incremental);
        Assert.Contains("_buyVisibleIndex = GridRowSequence.UniqueIndices(keys, key => key.Id);", incremental);
        Assert.True(incremental.IndexOf("_buyDisplayKeys = keys;", StringComparison.Ordinal) <
            incremental.IndexOf("BuyGrid.ItemsSource = view;", StringComparison.Ordinal));
        Assert.Contains("display[slot] = row;", incremental);
        Assert.Equal(2, incremental.Split("PublishBuyDisplayChange(view, () =>", StringSplitOptions.None).Length - 1);
        var restore = incremental[incremental.IndexOf("private void PublishBuyDisplayChange(ListCollectionView expectedView, Action publish)", StringComparison.Ordinal)..
            incremental.IndexOf("private async Task<bool> TryPatchCommittedBuyRowsAsync", StringComparison.Ordinal)];
        var displayPublish = restore.IndexOf("publish();", StringComparison.Ordinal);
        Assert.True(displayPublish > 0 && restore.IndexOf("++_buyViewportGeneration", StringComparison.Ordinal) < displayPublish);
        foreach (var viewportGuard in new[] { "generation == _buyViewportGeneration", "attachment == _attachmentGeneration",
            "reload == _reloadGeneration", "visit == _controlExportVisibilityGeneration", "BuyReadAdmissionCurrent",
            "ReferenceEquals(BuyGrid.ItemsSource, expectedView)", "ReferenceEquals(expectedView.SourceCollection, _buyDisplay)",
            "!GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)" })
            Assert.Contains(viewportGuard, restore);
        Assert.Contains("if (CurrentView())", restore);
        Assert.Contains("GridSelectionScope.RestoreKeyedCellsAndCurrent(BuyGrid, expectedView.OfType<ProcurementPreviewRow>()", restore);
        Assert.Contains("isCurrent: CurrentView", restore);
        Assert.Contains("finally { _restoringBuySelection = wasRestoring; }", restore);
        Assert.Contains("if (!CurrentView()) return;", restore);
        Assert.Contains("viewport.RestoreDeferred(BuyGrid, () => IsVisible && CurrentView());", restore);
        Assert.DoesNotContain("ApplyBuyDisplay(_buyDisplay.Select", incremental);
        Assert.Contains("string.IsNullOrWhiteSpace(old.CostPrice) == string.IsNullOrWhiteSpace(next.CostPrice)", incremental);
        Assert.Contains("ProcurementViewPlanner.Build(visible, filter.Mode, filter.Sort, token)",
            File.ReadAllText(Path.Combine(app, "ProcurementPane.Filtering.cs")));
        Assert.Contains("if (suppliersChanged || _buyCellSession is not null) RebuildScopeFilters();", incremental);
        Assert.Contains("_publishedBuyFilter = filter;", File.ReadAllText(Path.Combine(app, "ProcurementPane.Filtering.cs")));
        Assert.Contains("_snapshotDay == DateTime.Today", pane);
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerProcurement.cs"));
        Assert.Contains("for (var attempt = 0; attempt < 2; attempt++)", sql);
        Assert.Contains("if (!CanReuseBuySnapshot(revision, confirmed, day, DateTime.Today)) continue;", sql);
    }

    [Fact]
    public void OwnedProcurementSnapshotUsesSharedProjectionAndNeverFabricatesRevision()
    {
        Assert.Throws<InvalidOperationException>(() => { _ = SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(
            "Server=localhost;Database=GmcSmetaPilot_Test;Integrated Security=True",
            "abcdef0123456789abcdef0123456789", 7); });
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerProcurement.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var sql = File.ReadAllText(Path.Combine(db, "SqlServerProcurement.cs"));
        var scoped = sql[sql.IndexOf("internal static Task<ScopedBuySnapshot> ReadBuySnapshotOwnedSchema32Async", StringComparison.Ordinal)..
            sql.IndexOf("private static BuySnapshot ReadBuyProjection", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", scoped);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(displayed, historyBasis)", scoped);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, recoveryBasis, out var minimum)", scoped);
        Assert.Contains("SqlFeedSnapshot.CannotRetainHistory(cursor, displayed, minimum)", scoped);
        Assert.Contains("SqlFeedSnapshot.CannotRetainHistory(cursor, historyBasis, minimum)", scoped);
        Assert.Contains("SqlFeedSnapshot.CannotRetainHistory(current, displayed, minimum) ||", scoped);
        Assert.Contains("SqlFeedSnapshot.CannotRetainHistory(current, historyBasis, minimum)) return null;", scoped);
        Assert.Contains("HistoryLost = historyLost", scoped);
        Assert.Contains("ReadBuyProjection(conn, tx, contractId, day, ct, includeProcurementIdentity: true)", scoped);
        Assert.Contains("ReadCompleteWindow(conn, tx, basis.Cursor, token: ct)", scoped);
        Assert.Contains("TryPlanOwnedBuyFeed(basis, page, out var ids, ct)", scoped);
        Assert.Contains("next with { Cursor = page.Cursor, HistoryLost = false, FirstReceiptRegistered = firstReceiptRegistered }", scoped);
        Assert.Contains("CaptureOwnedBuySnapshot(conn, tx, contractId, ct, observed, basis.Cursor)", scoped);
        Assert.Contains("return Full(page.RequiresResync && page.Reason != \"CompleteWindowBudgetExceeded\");", scoped);
        Assert.Contains("if (!observed.IsCompletedContinuationOf(basis.Cursor))", scoped);
        Assert.Contains("!reader.Read() || SqlFlag.Read(reader, 0) != basis.WriteScope", scoped);
        Assert.Contains("admitted != basis.ProjectionAdmitted", scoped);
        Assert.DoesNotContain("if (!basis.Snapshot.CanWrite", scoped);
        Assert.Contains("SqlProcurementFeedProjection.CaptureEligibleOwned", scoped);
        Assert.Contains("SqlFeedSnapshot.MaxLargeRows", scoped);
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx)", scoped);
        Assert.Contains("ids.Chunk(MaxIncrementalBuyRows)", scoped);
        Assert.Contains("ReadOwnedBuyDeltaBatch(conn, tx, contractId, batch, current, day, ct, budget)", scoped);
        Assert.Contains("if (delta is null) return null;", scoped);
        Assert.Contains("ChargeBuyRowText(reader, budget)", scoped);
        Assert.Contains("if (next is null) return Full();", scoped);
        Assert.Contains("!old.SameOwnership(original)", scoped);
        Assert.Contains("row.ProcurementId != updated.ProcurementId", scoped);
        Assert.Contains("builder.ToImmutable()", scoped);
        var incremental = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Incremental.cs"));
        Assert.Contains("TryMergeOwnedBuyDelta(basis, delta)", incremental);
        Assert.Contains("historyBasis: basis.Cursor", incremental);
        Assert.DoesNotContain("_scopedBuyFullCursor =", incremental);
        Assert.Contains("if (merged is null) return false;", incremental);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        Assert.DoesNotContain("ReadCellWriteBaseline", scoped);
        var exact = File.ReadAllText(Path.Combine(db, "SqlPlainPositionRead.cs"));
        Assert.Contains("if (allowIneligible && !schema32Fixture)", exact);
        Assert.Contains("if (ordinal <= previous || ordinal >= targets.Count)", exact);
        Assert.Contains("if (!reader.Read() || reader.GetInt32(10) != index)", exact);
        var projection = File.ReadAllText(Path.Combine(db, "SqlProcurementFeedProjection.cs"));
        Assert.Contains("allowIneligible: true", projection);
        Assert.Contains("schema32Fixture: true", projection);
    }

    [Fact]
    public void OwnedProcurementFilterKeepsNewDetailDraftWhenItsRowWouldBeHidden()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Filtering.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var filter = File.ReadAllText(Path.Combine(app, "ProcurementPane.Filtering.cs"));
        var worker = filter[filter.IndexOf("private async void RequestBuyFilter()", StringComparison.Ordinal)..];
        var afterAwait = worker[worker.IndexOf("var plan = await Task.Run", StringComparison.Ordinal)..
            worker.IndexOf("PublishBuyFilterPlan(plan, filter);", StringComparison.Ordinal)];
        Assert.Contains("_scopedBuyNonce is not null && HasUnsubmittedBuyDetails()", afterAwait);
        Assert.Contains("!plan.Any(entry => entry.PositionId == draftRow.PositionId)", afterAwait);
        Assert.Contains("return;", afterAwait[afterAwait.IndexOf("!plan.Any", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("_categoryRefreshPending = false", afterAwait);

        var scoped = File.ReadAllText(Path.Combine(app, "ProcurementPane.ScopedCells.cs"));
        var completion = scoped[scoped.IndexOf("private async Task CompleteScopedBuyAsync", StringComparison.Ordinal)..];
        Assert.Contains("if (_categoryRefreshPending && _pendingScopedBuy is null) RequestBuyFilter();", completion);
    }

    [Fact]
    public void OwnedProcurementSettlesDispatchedQueueEvenIfEditorPresentationFails()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.ScopedCells.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var owner = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ProcurementPane.ScopedCells.cs"));
        var completion = owner[owner.IndexOf("private async Task CompleteScopedBuyAsync", StringComparison.Ordinal)..];
        var presentation = completion.IndexOf("try", completion.IndexOf("await Task.Yield();", StringComparison.Ordinal), StringComparison.Ordinal);
        var boundary = completion.IndexOf("catch (Exception) when (dispatch is not null)", StringComparison.Ordinal);
        var acknowledgement = completion.IndexOf("var ack = await dispatch;", StringComparison.Ordinal);
        Assert.True(presentation >= 0 && presentation < boundary && boundary < acknowledgement);
        Assert.Contains("UpdateScopedBuyGrid();", completion[presentation..boundary]);
        var receipt = completion.IndexOf("_pendingScopedBuy = confirmed;", acknowledgement, StringComparison.Ordinal);
        var readback = completion.IndexOf("await TryPatchScopedBuyRowsAsync(confirmed)", acknowledgement, StringComparison.Ordinal);
        Assert.True(acknowledgement < receipt && receipt < readback);
        Assert.DoesNotContain("EnqueueScoped", completion);
    }

    [Fact]
    public void OwnedProcurementHostAndMovementHistoryDoNotFallBackToLegacyReader()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        string Read(string name) => File.ReadAllText(Path.Combine(app, name));
        Assert.Contains("new ProcurementPane(_sqlConnectionString, _contractId, _estimate.Title, _scopedReadNonce, _scopedCursor,", Read("EstimateView.xaml.cs"));
        Assert.Contains("new ProcurementWindow(connection, doc.Id, doc.Title, nonce, snapshot.Cursor, reportObjectId: doc.ObjectId", Read("MainWindow.SqlServer.cs"));
        Assert.Contains("OpenOwnedTreeWorkspace(doc, \"procurement\")", Read("MainWindow.SqlServer.cs"));
        Assert.Contains("RunDocumentCommand(() => OpenProcurement(doc))", Read("MainWindow.xaml.cs"));
        Assert.Contains("DocumentFileRouteCurrent(route)", Read("MainWindow.SqlServer.cs"));
        Assert.Contains("new ProcurementPane(connectionString, contractId, title, scopedNonce, displayed, legacyAdmission,", Read("ProcurementWindow.xaml.cs"));
        Assert.Contains("_contractProcurementPane?.HasCacheActivity == true", Read("EstimateView.xaml.cs"));
        var pane = Read("ProcurementPane.xaml.cs");
        var loader = Read("ProcurementPane.Loading.cs");
        var owner = Read("ProcurementPane.ScopedCells.cs");
        Assert.Contains("public void RefreshFromSqlServer() => _ = RefreshBuyExplicitAsync();", pane);
        Assert.Contains("=> await RefreshBuyExplicitAsync();", pane);
        Assert.Contains("await RecoverScopedBuyAsync();", pane);
        Assert.Contains("if (ResumeScopedBuyPending()) return;", pane);
        Assert.Contains("if (ResumeScopedBuyPending()) return;", loader);
        var resume = owner[owner.IndexOf("private bool ResumeScopedBuyPending()", StringComparison.Ordinal)..
            owner.IndexOf("private async Task CompleteScopedBuyAsync", StringComparison.Ordinal)];
        Assert.Contains("if (pending.Result is not null) _ = RecoverScopedBuyAsync();", resume);
        Assert.Contains("else SetStatus(", resume);
        Assert.DoesNotContain("EnqueueScoped", resume);
        Assert.DoesNotContain("ReconcileOwnedSchema32", resume);
        Assert.Contains("CompleteScopedBuyAsync(pending) : Task.CompletedTask", resume);
        Assert.DoesNotContain("CompleteScopedBuyAsync(pending,", resume);
        Assert.Contains("if (!BuyReadAdmissionCurrent || !IsLoaded || _pendingScopedBuy is { Result: null }) return false;", loader);
        Assert.Contains("ReadMovementHistoryOwnedSchema32Async", Read("ProcurementPane.Loading.cs"));
        Assert.Contains("RequireBuyLaunchContinuation(refresh.Snapshot.Cursor)", Read("ProcurementPane.Loading.cs"));
        Assert.Contains("var displayed = observed ?? _scopedBuyLaunchCursor;", loader);
        Assert.Contains("displayed: displayed", loader);
        Assert.Contains("displayed: refresh.Snapshot.Cursor", loader);
        Assert.Contains("displayed: scoped!.Cursor", loader);
        Assert.Contains("!cursor.IsCompletedContinuationOf(_scopedBuyLaunchCursor)", loader);
        Assert.Contains("!cursor.IsCompletedContinuationOf(observed)", loader);
        Assert.Contains("ReferenceEquals(lastObserved, _scopedBuyHistoryCursor)", loader);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", loader);
        Assert.Contains("System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Released", loader);
        Assert.DoesNotContain("_scopedBuyHistoryCursor = null;", loader);
        Assert.DoesNotContain("_scopedBuyHistoryCursor = null;", Read("ProcurementPane.Incremental.cs"));
        Assert.Contains("!ReferenceEquals(observed, _scopedBuyHistoryCursor)", Read("ProcurementPane.Incremental.cs"));
        Assert.Contains("_buyEditSnapshot is not null || _buyCellSession is not null || HasUnsubmittedBuyDetails()", loader);
        Assert.Contains("!requiredReadback && HasUnsubmittedBuyDetails()", loader);
        Assert.Contains("observed is null || !observed.IsCompletedContinuationOf(scoped.Cursor)", loader);
        Assert.Contains("row.SnapshotRow ?? throw new InvalidOperationException(\"Нет исходной строки закупок.\"), floor, token)", loader);
        Assert.Contains("RequireRecoveryBasis(observed, _movementHistoryObservedCursor)", loader);
        Assert.Contains("if (!history.Cursor.IsCompletedContinuationOf(floor))", loader);
        Assert.Contains("_movementHistoryObservedCursor = history.Cursor;", loader);
        Assert.DoesNotContain("_scopedBuyHistoryCursor = history.Cursor", loader);
        Assert.DoesNotContain("_scopedBuyFullCursor = history.Cursor", loader);
        Assert.Contains("HasPublishedBuySnapshot", Read("ProcurementPane.Filtering.cs"));
        var exports = Read("ProcurementPane.Exports.cs");
        Assert.Contains("ScopedBuyReportReady", exports);
        Assert.Contains("ProcurementControlExport.ReadOwned(_connectionString, nonce, _contractId, launchFloor!)", exports);
        Assert.Contains("ProcurementRequestPlanner.ReadOwnedReportOnWorker", exports);
        Assert.Contains("observed.IsCompletedContinuationOf(basis.Cursor)", exports);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)", exports);
        Assert.Equal(2, exports.Split("visit == _controlExportVisibilityGeneration", StringSplitOptions.None).Length - 1);
        Assert.Contains("InvalidateBuyReportVisit();", Read("ProcurementPane.Loading.cs"));
        Assert.Contains("private void InvalidateBuyReportVisit() => ++_controlExportVisibilityGeneration;", exports);
        Assert.Contains("var previewAccepted = preview.ShowDialog() == true;", exports);
        Assert.Contains("var fileAccepted = file.ShowDialog(Window.GetWindow(this)) == true;", exports);
        Assert.Contains("RequireShownReportRows(report, _buyReportObjectId, basis!.Snapshot.Rows, selectedIds)", exports);
        Assert.Contains("SelectShopRows(report.Rows, selectedIds)", exports);
        Assert.Contains("var selectionVersion = _scopedBuySelectionVersion;", exports);
        Assert.Contains("selectionVersion == _scopedBuySelectionVersion && selectedIds.SetEquals(SelectedBuyingIds())", exports);
        Assert.Contains("!HasUnsubmittedBuyDetails()", exports);
        Assert.Contains("!_batchBusy && !_controlExportBusy", Read("ProcurementPane.Loading.cs"));
        Assert.Contains("enabled: !_controlExportBusy && (_scopedBuyNonce is null || ScopedBuyReportReady)", Read("ProcurementPane.Navigation.cs"));
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerProcurement.cs"));
        var history = sql[sql.IndexOf("internal static Task<(IReadOnlyList<MovementHistoryRow> Rows, SqlWriteFeedCursor Cursor)> ReadMovementHistoryOwnedSchema32Async", StringComparison.Ordinal)..
            sql.IndexOf("/// <summary>Python proc_view.py:delete_movement", StringComparison.Ordinal)];
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, cursor)", history);
        Assert.Contains("rows[0].Structure != displayed.Structure", history);
        Assert.Contains("BuyRowsQuery(1) + \";\\nIF @@ROWCOUNT = 1 \" + MovementHistoryQuery", history);
        Assert.Contains("ReadMovementHistory(reader, ct)", history);
        Assert.Contains("return (Rows: movements, Cursor: snapshotCursor);", history);
        Assert.Contains("if (!reader.NextResult())", history);
        Assert.Contains("if (reader.NextResult())", history);
        Assert.Contains("new SqlCommand(MovementHistoryQuery, conn, tx)", sql);
        Assert.Contains("return ReadMovementHistory(reader, token);", sql);
        Assert.DoesNotContain("MovementsForPosition(conn", history);
        Assert.DoesNotContain("SqlServerDatabase.Revision", history);
    }

    [Fact]
    public void LegacyProcurementRechecksHostAndSqlAdmissionBeforeUsingRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        string Read(string name) => File.ReadAllText(Path.Combine(app, name));
        var pane = Read("ProcurementPane.xaml.cs");
        Assert.Contains("LegacyBuyAdmissionCurrent => _scopedBuyNonce is null", pane);
        Assert.Contains("_legacyBuyAdmission?.Invoke() ?? true", pane);
        Assert.Contains("CanStartReadOperation => LegacyBuyAdmissionCurrent", pane);
        Assert.Contains("!_writeStarted && _owner.LegacyBuyAdmissionCurrent", pane);
        Assert.Contains("() => _scopedReadNonce is null && !_detached", Read("EstimateView.xaml.cs"));
        Assert.Contains("legacyAdmission:", Read("MainWindow.SqlServer.cs"));
        Assert.Contains("() => ScopedShellNonce is null && connection == _sqlConnectionString && !_startupClosed", Read("MainWindow.SqlServer.cs"));
        Assert.Contains("LegacyBuyAdmissionCurrent && ReferenceEquals(_buyCellSession, session)", Read("ProcurementPane.CellQueue.cs"));
        var load = Read("ProcurementPane.Loading.cs");
        Assert.Contains("!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _reloadGeneration", load);
        Assert.Contains("!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _historyLoadToken", load);
        Assert.Contains("!LegacyBuyAdmissionCurrent || !IsLoaded", Read("ProcurementPane.Incremental.cs"));
        Assert.Contains("nonce is null ? LegacyBuyAdmissionCurrent : ScopedBuyReportReady", Read("ProcurementPane.Exports.cs"));
        // All four legacy reads use the same guarded revision command. Do
        // not add a separate metadata round trip in front of that command.
        Assert.Contains("SqlServerDatabase.RevisionAsync(conn, token)", load);
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var sql = File.ReadAllText(Path.Combine(db, "SqlServerProcurement.cs"));
        Assert.Contains("if (SqlServerDatabase.Revision(conn) != committedRevision)", sql);
        Assert.Contains("string Revision() => token.CanBeCanceled", sql);
        Assert.DoesNotContain("RequireLegacyWorkspace(conn", sql);
        var report = File.ReadAllText(Path.Combine(db, "ProcurementRequestPlanner.ReportRead.cs"));
        Assert.Contains("SqlServerDatabase.RevisionAsync(conn, token)", report);
        Assert.DoesNotContain("RequireLegacyWorkspace(conn", report);
        var database = File.ReadAllText(Path.Combine(db, "SqlServerDatabase.cs"));
        Assert.Contains("cmd.CommandText = SqlWriteClientAdmission.LegacyRevisionSql;", database);
        var admission = File.ReadAllText(Path.Combine(db, "SqlWriteClientAdmission.cs"));
        Assert.Contains("IF @footprint=0 BEGIN ", admission);
        Assert.Contains("SqlServerDatabase.RevisionSql + \"; END ELSE SELECT @footprint;\"", admission);
        Assert.Contains("internal static string? LockLegacyRevision", admission);
        Assert.Contains("LegacyLockedRevisionSql", admission);
    }

    [Fact]
    public void LegalProcurementUsesTheSharedDocumentIdentityWithoutRelaxingPlainKpWriters()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlPlainPositionRead.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        string Read(string name) => File.ReadAllText(Path.Combine(db, name));
        var read = Read("SqlPlainPositionRead.cs");
        Assert.Contains("schema32Fixture ? OwnedProcurementTemplate : ProcurementTemplate", read);
        Assert.Contains("c.kind IN (N'main',N'dop')", read);
        Assert.Contains("b.agreement_id=g.id", read);
        Assert.Contains("g.object_id=c.object_id", read);
        var legalStart = read.IndexOf("private const string LegalProcurementEligibility", StringComparison.Ordinal);
        var legalEnd = read.IndexOf("private const string ProcurementOwnerColumns", legalStart, StringComparison.Ordinal);
        var sharedStart = read.IndexOf("internal const string GenuineLinkedStageCopiesSql", StringComparison.Ordinal);
        Assert.True(sharedStart >= 0 && sharedStart < legalStart);
        var legal = read[sharedStart..legalEnd];
        Assert.Contains("linked.stage_src=p.id AND NOT EXISTS(", legal);
        Assert.Contains("dest.stage_sys_src=p.system_id", legal);
        Assert.Contains("root.stage_sys_src=sy.parent_id", legal);
        Assert.Contains("d.stage_of=c.id AND d.object_id=c.object_id AND d.kind=N'kp'", legal);
        Assert.Contains("ml.document_id=c.id AND ml.agreement_id=c.agreement_id", legal);
        Assert.Contains("ml.document_id=d.id AND (d.agreement_id IS NULL OR ml.agreement_id<>d.agreement_id)", legal);
        Assert.Contains("parent.stage_src=p.parent_id AND parent.parent_id IS NULL", legal);
        Assert.Contains("GROUP BY dest.contract_id HAVING COUNT(*)>1", legal);
        Assert.Contains("AND c.locked=0 AND p.stage_src IS NULL", legal);
        Assert.Contains("c.kind=N'main' AND c.base_contract_id IS NULL", legal);
        Assert.Contains("c.base_contract_id IS NULL AND EXISTS", legal);
        Assert.Contains("b.kind=N'kp' AND (b.agreement_id IS NULL OR b.agreement_id=g.id)", legal);
        Assert.Contains("ml.document_id=c.id AND ml.agreement_id=g.id", legal);
        Assert.DoesNotContain("d.kind=N'main' AND d.id<>COALESCE(b.id,c.id)", legal);
        Assert.DoesNotContain("DATALENGTH(c.number)>0", legal);
        Assert.Contains("AND c.kind=N'kp' AND c.stage_of IS NULL", read);
        var original = Read("SqlProcurementFieldOriginal.cs");
        Assert.Contains("SqlSectionIdentity? LegalOwner", original);
        Assert.Contains("LegalOwner.Dependencies()", original);
        Assert.Contains("Equals(LegalOwner, other.LegalOwner)", original);
        Assert.Contains("Equals(LegalBase, other.LegalBase)", original);
        Assert.Contains("ReadLegalBase(reader, 25, owner, budget)", original);
        Assert.Contains("ReadLegalBase(reader, allowIneligible ? 36 : 32, owner, textBudget)", Read("SqlProcurementFeedProjection.cs"));
        Assert.Contains("SqlWriteValue.From(baseOwner.AgreementId)", original);
        Assert.Contains("ReadLegalOwner(reader, identity, 15, budget, documentLocked,", original);
        Assert.Contains("procurementOwner: !materialSupplier", original);
        Assert.Contains("ReadLegalOwner(reader, identity, 22, textBudget, documentLocked,", Read("SqlProcurementFeedProjection.cs"));
        var command = Read("SqlProcurementFieldCommand.cs");
        Assert.Contains("IdentityScopes(exclusiveContract: false)", command);
        Assert.Contains("if (!before.SameOwnership(now))", command);
    }
}
