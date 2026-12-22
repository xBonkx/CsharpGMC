using System.Threading;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentReadLifecycleTests
{
    [Fact]
    public void CancelledReadDoesNotExecuteSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var conn = new SqlConnection();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerShipments.ShipmentsOf(conn, 1, token: cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerShipments.DocumentsOf(conn, 1, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerShipments.IssuableRows(conn, 1, token: cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerShipments.ReadObjectCandidates(conn, 1, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            SqlServerShipments.LinesOf(conn, 1, token: cancellation.Token));
    }

    [Fact]
    public void RetiredScopedBindCannotContinueAcrossSynchronousWpfCallbacks()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app, "ShipmentsPane.xaml.cs")).ReplaceLineEndings("\n");
        var apply = pane[pane.IndexOf("private void ApplyShipment", StringComparison.Ordinal)..
            pane.IndexOf("private static ShipmentPreviewRow BuildPreviewRow", StringComparison.Ordinal)];
        Assert.Contains("LinesGrid.ItemsSource = view;\n        if (!CurrentBind()) return;", apply);
        Assert.Contains("RestoreGridState(gridState, view, scopedBindCurrent)", apply);
        Assert.Contains("UpdateShipmentSteps(current, scopedBindCurrent)", apply);
        Assert.Contains("++_shipmentSelectionGeneration;\n        if (!IsLoaded || _building) return;", pane);
        var loader = File.ReadAllText(Path.Combine(app, "ShipmentsPane.Loading.cs")).ReplaceLineEndings("\n");
        Assert.Contains("selectionGeneration == _shipmentSelectionGeneration", loader);
        Assert.Contains("if (!CurrentBind()) return false;", loader);
        Assert.Contains("_scopedShipmentPoll = null;\n        cancellation?.Cancel();", loader);
        Assert.Contains("if (publishing && token.IsCancellationRequested) ResumeShipmentReadIfNeeded();", loader);
    }

    [Fact]
    public void ScopedFailedReloadKeepsVisitOwnershipWhileClearing()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var loader = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ShipmentsPane.Loading.cs"));
        var reload = loader.IndexOf("private async Task ReloadAsync", StringComparison.Ordinal);
        var failureStart = loader.IndexOf("catch (Exception ex)", reload, StringComparison.Ordinal);
        var failure = loader[failureStart..loader.IndexOf("finally", failureStart, StringComparison.Ordinal)];
        const string fence = "if (nonce is not null && !ScopedFailureCurrent()) return;";
        var before = failure.IndexOf(fence, StringComparison.Ordinal);
        var revoke = failure.IndexOf("_objectSnapshot = null;", StringComparison.Ordinal);
        var reserve = failure.IndexOf("_bindingOrdinaryScopedShipment = bindingOrdinaryScopedShipment", StringComparison.Ordinal);
        var clear = failure.IndexOf("ClearShipment(ShipmentReadbackFailure(readback, ex), nonce is null ? null : ScopedFailureCurrent);", StringComparison.Ordinal);
        var after = failure.LastIndexOf(fence, StringComparison.Ordinal);
        var target = failure.IndexOf("_shipmentId = targetId;", StringComparison.Ordinal);
        Assert.True(before >= 0 && before < revoke && revoke < reserve && reserve < clear && clear < after && after < target);
        Assert.Contains("attachment == _attachmentGeneration", failure);
        Assert.Contains("IsLoaded && IsVisible && ReadAdmissionCurrent && ReceiptVisitCurrent()", failure);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", failure);
        Assert.DoesNotContain("_shipmentReadback = null", failure);
    }

    [Fact]
    public void NavigationCancelsOnlyOrdinaryReadsAndRetainsRequestedId()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var loader = File.ReadAllText(Path.Combine(app, "ShipmentsPane.Loading.cs")).ReplaceLineEndings("\n");
        var pane = File.ReadAllText(Path.Combine(app, "ShipmentsPane.xaml.cs")).ReplaceLineEndings("\n");
        Assert.Contains("bool requiredReadback = true", loader);
        Assert.Contains("requiredReadback ? null : new CancellationTokenSource()", loader);
        Assert.Contains("if (_quantityBusy || _ordinaryShipmentCancellation is not", loader);
        Assert.Contains("_resumeShipmentId = _activeShipmentReadId;", loader);
        Assert.Contains("requestedId: _resumeShipmentId, reuseObject: true, requiredReadback: false", loader);
        Assert.Contains("token.IsCancellationRequested || generation != _loadGeneration", loader);
        Assert.Contains("SqlServerDatabase.RevisionAsync(conn, token)", loader);
        Assert.Contains("SqlServerShipments.ReadObjectCandidates(conn, _objectId, token, transaction)", loader);
        var core = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerShipments.cs"));
        var batchStart = core.IndexOf("public static (List<ShipmentDocument> Documents, List<IssuableRow> Candidates) ReadObjectCandidates", StringComparison.Ordinal);
        var batchEnd = core.IndexOf("private static List<IssuableRow> ReadIssuableRows", batchStart, StringComparison.Ordinal);
        var batch = core[batchStart..batchEnd];
        Assert.Contains("CreateIssuableReadCommand(conn, objectId)", batch);
        Assert.Contains("ShipmentDocumentsSql +", batch);
        Assert.Contains("cmd.Transaction = transaction;", batch);
        Assert.Equal(1, batch.Split("SqlReadCancellation.ExecuteReader(cmd, token)", StringSplitOptions.None).Length - 1);
        Assert.Contains("ReadShipmentDocuments(reader, token)", batch);
        Assert.Contains("!reader.NextResult() || reader.FieldCount != 13", batch);
        Assert.Contains("ReadIssuableRows(reader, token)", batch);
        Assert.Contains("if (reader.NextResult()) throw", batch);
        Assert.Contains("StopScopedShipmentTimer();", pane);
        Assert.Contains("CancelOrdinaryShipmentRead();", pane);
        Assert.Contains("await ReloadAsync(preserveStatus: true)", pane);
        Assert.Contains("if (attachment != _attachmentGeneration) ResumeShipmentReadIfNeeded();", pane);
        Assert.Contains("SqlServerShipments.ReadChangedRows(", pane);
        Assert.Contains("var unmatched = byId.Keys.ToHashSet();", loader);
        Assert.Contains("unmatched.Remove(row.PositionId);", loader);
        Assert.Contains("lines.Where(l => unmatched.Contains(l.PositionId))", loader);
        Assert.DoesNotContain("rows.Select(r => r.PositionId).ToHashSet()", loader);
        Assert.Contains("var counts = CountShipmentRows(rows, token);", loader);
        Assert.Contains("var documentTitles = obj.DocumentTitles;", loader);
        Assert.Contains("cached is not null && cached.Revision == revision", loader);
        Assert.Contains("UpdateSummary(snapshot.LineCount, snapshot.Counts);", pane);
        var owned = loader[loader.IndexOf("private ShipmentSnapshot ReadScopedSnapshot", StringComparison.Ordinal)..
            loader.IndexOf("private static ShipmentSnapshot BuildShipmentSnapshot", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", owned);
        Assert.Contains("CaptureOwnedProjectionCheckpoint(conn, tx, ct", owned);
        Assert.Contains("checkpoint.Unchanged", owned);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(displayed)", owned);
        Assert.Contains("if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed))", owned);
        Assert.Contains("ReadObjectSnapshot(conn, \"\", false, ct, tx)", owned);
        Assert.Contains("LinesOf(conn, current.Id, positionIds: null, token: ct, transaction: tx,\n                    printEvidence: printLines)", owned);
        Assert.Contains("DateTime.Today != day", owned);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owned);
        Assert.True(owned.IndexOf("}, token);", StringComparison.Ordinal) <
            owned.IndexOf(": BuildShipmentSnapshot", StringComparison.Ordinal));
        Assert.Contains("var displayed = _scopedShipmentCursor;", loader);
        Assert.Contains("ReadScopedShipmentAsync(nonce, targetId, displayed, cached, reuseScoped, token)", loader);
        Assert.Contains("await _scopedShipmentReadGate.WaitAsync(token)", loader);
        Assert.Contains("finally { _scopedShipmentReadGate.Release(); }", loader);
        Assert.Contains("var lines = unchanged ? null :", owned);
        Assert.Contains("ReusePublished: true", owned);
        Assert.DoesNotContain("RequireEpoch(", owned);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(cached.Cursor)", owned);
        var publication = loader[loader.IndexOf("private bool PublishShipmentSnapshot", StringComparison.Ordinal)..];
        Assert.Contains("snapshot.Object.Day != DateTime.Today", publication);
        Assert.Contains("!incoming.IsCompletedContinuationOf(_scopedShipmentCursor)", publication);
        Assert.Contains("if (!snapshot.ReusePublished)", publication);
        Assert.Contains("if (snapshot.Object.Cursor is { } cursor) _scopedShipmentCursor = cursor;", publication);
        Assert.True(publication.IndexOf("!incoming.IsCompletedContinuationOf(_scopedShipmentCursor)", StringComparison.Ordinal) <
            publication.IndexOf("ApplyShipment(snapshot", StringComparison.Ordinal));
        Assert.True(publication.IndexOf("ApplyShipment(snapshot", StringComparison.Ordinal) <
            publication.IndexOf("_scopedShipmentCursor = cursor;", StringComparison.Ordinal));
        Assert.Contains("_scopedShipmentCursor = displayed;", pane);
        Assert.Contains("if (displayed is not { IsPartial: false })", pane);
        Assert.Contains("if (displayed is not { IsPartial: false })", loader);
        Assert.True(loader.IndexOf("if (displayed is not { IsPartial: false })", StringComparison.Ordinal) <
            loader.IndexOf("await _scopedShipmentReadGate.WaitAsync(token)", StringComparison.Ordinal));
        Assert.DoesNotContain("_scopedShipmentCursor = null", loader + pane);
        var poll = loader[loader.IndexOf("private async Task PollScopedShipmentAsync", StringComparison.Ordinal)..
            loader.IndexOf("private void CancelOrdinaryShipmentRead", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(basis, _objectSnapshot)", poll);
        Assert.Contains("selected == (Current?.Id ?? 0)", poll);
        Assert.Contains("if (!CurrentPoll()) return;", poll);
        var editGuard = loader[loader.IndexOf("private bool HasShipmentGridEdit", StringComparison.Ordinal)..
            loader.IndexOf("private void StartScopedShipmentTimer", StringComparison.Ordinal)];
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(LinesGrid)", editGuard);
        Assert.Contains("!HasShipmentGridEdit();", editGuard);
        Assert.Contains("ReferenceEquals(view, LinesGrid.ItemsSource)", poll);

        Assert.Contains("!snapshot.ReusePublished && snapshot.ShipmentId == _shipmentId", poll);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", poll);
        Assert.Contains("attachment == _attachmentGeneration", poll);
        Assert.Contains("if (publishing ? !SameVisit() : !CurrentPoll()) return;", poll);
        Assert.Contains("publishing = true;", poll);
        var visitFence = poll[poll.IndexOf("bool SameVisit()", StringComparison.Ordinal)..
            poll.IndexOf("bool CurrentPoll()", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(basis, _objectSnapshot)", visitFence);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", visitFence);
        var capture = poll.IndexOf("CaptureGridState()", StringComparison.Ordinal);
        var recheck = poll.IndexOf("if (!CurrentPoll()) return;", capture, StringComparison.Ordinal);
        Assert.True(capture >= 0 && recheck > capture &&
            recheck < poll.IndexOf("publishing = true;", StringComparison.Ordinal));
        Assert.Contains("if (nonce is not null && !ReferenceEquals(displayed, _scopedShipmentCursor)) return;", loader);
        Assert.Contains("attachment != _attachmentGeneration || !IsLoaded", loader);
        Assert.Contains("(HasShipmentGridEdit() || _scopedNonce is not null && !discardHeaderDraft && HasHeaderDraft())) return;", loader);
        Assert.Contains("HeaderDirty() => HasPublishedShipment && HasHeaderDraft()", pane);
        Assert.Contains("HasPublishedShipment => _scopedNonce is null ? _revision.Length > 0 : _objectSnapshot?.Cursor is { IsPartial: false }", pane);
        Assert.Contains("requiredReadback: false, discardHeaderDraft: discardHeaderDraft", pane);
        Assert.Contains("!ScopedKindEnabled(snapshot.Object, SqlServerShipments.OwnedShipmentHeader.FixtureKind)", publication);
        var revoke = publication.IndexOf("_needsReloadAfterAttach = true;", StringComparison.Ordinal);
        var bind = publication.IndexOf("ApplyShipment(snapshot", StringComparison.Ordinal);
        var admit = publication.IndexOf("_needsReloadAfterAttach = false;", StringComparison.Ordinal);
        Assert.True(revoke >= 0 && revoke < bind && bind < admit);
        var selected = publication.IndexOf("ShipmentCombo.SelectedIndex =", StringComparison.Ordinal);
        var ownerFence = publication.IndexOf("if (!CurrentBind()) return false;", bind, StringComparison.Ordinal);
        var publish = publication.IndexOf("_objectSnapshot = snapshot.Object;", StringComparison.Ordinal);
        Assert.True(selected > revoke && bind > selected && ownerFence > bind && publish > ownerFence && admit > publish);
        var enable = publication.IndexOf("NewShipmentButton.IsEnabled = _snapshotCanWrite;", ownerFence, StringComparison.Ordinal);
        var finalFence = publication.IndexOf("if (!CurrentBind()) return false;", enable, StringComparison.Ordinal);
        Assert.True(enable > ownerFence && finalFence > enable && publish > finalFence);
        Assert.Contains("if (!CurrentVisit()) return false;", publication[selected..bind]);
        Assert.Contains("if (generation == _loadGeneration && attachment == _attachmentGeneration)", poll);
        Assert.Contains("PublishShipmentSnapshot(snapshot, gridState, targetId, CurrentVisit)", loader);
        Assert.Contains("IsLoaded && IsVisible && ReadAdmissionCurrent", loader);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor);", loader);
        Assert.Contains("CaptureGridState()", poll);
        Assert.Contains("PublishShipmentSnapshot(snapshot, state, target, SameVisit)", poll);
        Assert.Contains("_needsReloadAfterAttach = true;", poll);
        Assert.Contains("CancelScopedShipmentPoll();", loader);
        Assert.Contains("StartScopedShipmentTimer();", pane);
        Assert.Contains("var (documents, candidates) = shipments.Count == 0", loader);
        Assert.DoesNotContain("DocumentsOf(conn, _objectId, token, transaction)", loader);
        Assert.Contains("if (!ReadAdmissionCurrent)", loader);
    }
}
