using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsActTransitionSourceTests
{
    [Fact]
    public void ActLoadKeepsPublishedSheetUntilTheNextSnapshotIsReady()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.Loading.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var loader = File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs")).Replace("\r\n", "\n");
        var editor = File.ReadAllText(Path.Combine(app, "ActsEditorView.xaml.cs")).Replace("\r\n", "\n");
        var begin = loader.IndexOf("private async Task<bool?> ReloadAsync(", StringComparison.Ordinal);
        var read = loader.IndexOf("await Task.Run", begin, StringComparison.Ordinal);
        Assert.True(begin >= 0 && read > begin);
        var pending = loader[begin..read];
        Assert.Contains("BeginActLoadingPresentation();", pending);
        Assert.DoesNotContain("ShowActUnavailable(", pending);
        Assert.DoesNotContain("ClearActSheetState();", pending);
        Assert.DoesNotContain("_actId = requested", pending);
        var publish = loader[read..];
        var current = loader.IndexOf("token.IsCancellationRequested || generation != _actLoadGeneration", begin, StringComparison.Ordinal);
        Assert.True(current >= begin && current < loader.IndexOf("ClearActSheetState();", read, StringComparison.Ordinal));
        Assert.True(publish.IndexOf("ApplyActSnapshot(loaded, LoadOwnerCurrent);", StringComparison.Ordinal) <
            publish.IndexOf("EndActLoadingPresentation();", StringComparison.Ordinal));
        Assert.Contains("EditorRoot.IsEnabled = false;", loader);
        Assert.Contains("EditorRoot.IsEnabled = true;", loader);
        Assert.Contains("_actId = requested; // Retry the requested act", loader);
        Assert.Contains("public long SelectedActId => _resumeActId ?? (_loadingAct ? _activeReadActId : _actId);", editor);
        Assert.Contains("if (_building || _loadingAct || _loadFailed || string.IsNullOrEmpty(_revision)", editor);
        var apply = editor[editor.IndexOf("private bool ApplyActSnapshot", StringComparison.Ordinal)..
            editor.IndexOf("private void ClearActSheetState", StringComparison.Ordinal)];
        Assert.True(apply.IndexOf("if (!BuildGrid(isCurrent, loaded.PreparedRows)) return false;", StringComparison.Ordinal) <
            apply.IndexOf("EditorRoot.Visibility = Visibility.Visible;", StringComparison.Ordinal));
    }

    [Fact]
    public void FullActPublicationRechecksOwnerInsideSynchronousGridRebind()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var loader = File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs")).Replace("\r\n", "\n");
        var editor = File.ReadAllText(Path.Combine(app, "ActsEditorView.xaml.cs")).Replace("\r\n", "\n");
        Assert.Contains("ApplyActSnapshot(loaded, LoadOwnerCurrent);", loader);
        Assert.Contains("if (!BuildGrid(isCurrent, loaded.PreparedRows)) return false;", editor);
        Assert.Contains("if (!LoadOwnerCurrent() || !applied) return null;\n            _actsRevision = loaded.Revision;\n            _revision = loaded.Revision;\n            ScopedReadCursor = loaded.ScopedCursor;", loader);
        Assert.Contains("if (isCurrent is not null && (!isCurrent() || GridEditInteraction.HasLayoutBlockingEdit(ActGrid)))", editor);
        Assert.Contains("ActGrid.ItemsSource = items;\n        if (!CurrentGrid()) return false;", editor);
        Assert.Contains("FilterRows(isCurrent is null ? null : CurrentGrid);\n        return CurrentGrid();", editor);
        Assert.Contains("if (view.Filter is not null) view.Filter = null;", editor);
        Assert.Contains("else view.Filter = BuildActRowFilter();\n        if (isCurrent?.Invoke() == false) return;", editor);
    }

    [Fact]
    public void CheckedSignedOrDraftActFormatsOnceAndHandsOffOnlyTheSameRealGrid()
    {
        var load = AppResourceSource.ReadSource("ActsEditorView.Loading.cs");
        var start = load.IndexOf("var mayCheckOpening = loaded.PreparedRows is null", StringComparison.Ordinal);
        var linkedProof = load.IndexOf("!loaded.LinkedReportLinesConfirmed", start, StringComparison.Ordinal);
        var verified = load.IndexOf("var checkedOpening = mayCheckOpening && openingMember.CheckedOwner;", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && linkedProof > start && verified > linkedProof);
        var setup = load[start..load.IndexOf("acceptedCursor = loaded.ScopedCursor", start, StringComparison.Ordinal)];
        Assert.Contains("ReadOpeningActMember(contractId, loaded.ActId, loaded.Sheet, loaded.Details, loaded.Acts,", setup);
        Assert.Contains("schema32: scopedNonce is not null, requireSelection: requireLinkedMember, token: token)", setup);
        Assert.Contains("(linked is null || !scopedEditable && _publishedActId == 0)", setup);
        Assert.Contains("!loaded.FeedHistoryLost && confirmedReadback is null && historyReadback is null", setup);
        Assert.Contains("var openingAct = openingMember.Selected;", setup);
        Assert.Contains("ActFooter.For(openingActs, openingAct, openingTotals, token);", setup);
        Assert.DoesNotContain("openingActs.First(", setup);
        var owner = load[load.IndexOf("internal static (SqlServerActs.ActInfo? Selected, bool CheckedOwner) ReadOpeningActMember", StringComparison.Ordinal)..
            load.IndexOf("private static Task<ActLoadSnapshot> ReadOwnedActSnapshotAsync", StringComparison.Ordinal)];
        Assert.Contains("sheet?.NativeOwner == ((long)contractId, actId)", owner);
        Assert.Contains("details is { } detail && detail.Id == actId && detail.ContractId == contractId", owner);
        Assert.Contains("if (act.Id != actId) continue;", owner);
        Assert.Contains("if (selected is not null) return default;", owner);
        Assert.Contains("selected = act;", owner);
        Assert.Contains("selected.ContractId == contractId && selected.Signed == details!.Signed", owner);
        Assert.Contains("LoadOwnerCurrent() && IsLoaded && IsVisible && _sheet is null", setup);
        Assert.Contains("attachment == _exportAttachmentGeneration", setup);
        Assert.Contains("EstimateRowViewIndex.OpeningViewportRowBudget(ActualHeight", setup);
        Assert.Contains("Task.Run<IReadOnlyList<KsRowVm>>", setup);
        Assert.Contains("var all = PrepareActGridRows", setup);
        Assert.Contains("PreparedRows = mounted ?? formatted", setup);
        Assert.Contains("if (!LoadOwnerCurrent()) return null;", setup);
        var viewport = AppResourceSource.ReadSource("ActsEditorView.Viewport.cs");
        Assert.Contains("OpeningGridRows.Bind(ActGrid, prefix", viewport);
        Assert.Contains("OpeningGridRows.TryTrimToViewport(ActGrid, source,", viewport);
        Assert.Contains("source.Count > shown + 4", AppResourceSource.ReadSource("OpeningGridRows.cs"));
        Assert.Contains("ReferenceEquals(opening.Sheet, sheet) && ReferenceEquals(opening.Cursor, cursor)", viewport);
        Assert.DoesNotContain("OpeningActRows", AppResourceSource.ReadSource("ActsEditorView.xaml"));
    }

    [Fact]
    public void OutsideActFilterUsesTheSameStateForOpeningQuantityReadbackAndViewport()
    {
        var editor=AppResourceSource.ReadSource("ActsEditorView.xaml.cs");
        Assert.Contains("(!restOutside || !r.InAct && r.RestRaw > 0.000001m)",editor);
        Assert.Contains("!rest && !restOutside",editor);
        Assert.Contains("GridSearchQuery.MatchHierarchy(rows, words, parents,",editor);
        Assert.Contains("system.Label",editor);
        Assert.Contains("OnlyRestOutsideToggle.IsChecked = false;",editor);
        Assert.Contains("OnlyRestOutsideToggle.IsChecked == true",editor);
        var opening=AppResourceSource.ReadSource("ActsEditorView.Viewport.cs");
        Assert.Contains("ActFilterState Filter",opening);
        Assert.Contains("CaptureActFilter() == saved.Filter",opening);
        var loader=AppResourceSource.ReadSource("ActsEditorView.Loading.cs");
        Assert.Contains("saved.Filter == filterState",loader);
        Assert.Contains("CaptureActFilter() == filterState",loader);
        Assert.Contains("filterState.OnlyRestOutside",loader);
        var queue=AppResourceSource.ReadSource("ActsEditorView.QuantityQueue.cs");
        Assert.Contains("CaptureActFilter().Active",queue);
        Assert.Contains("CaptureActFilter() == filterState",queue);
        Assert.Contains("filter(row) != visible.Contains(row)",queue);
    }

    [Fact]
    public void ColdEditorStartsWithLoadingSurfaceNotEmptyGrid()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var xaml = XDocument.Load(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ActsEditorView.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => xaml.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
        Assert.Equal("Collapsed", (string?)Named("EditorRoot").Attribute("Visibility"));
        Assert.Equal("Collapsed", (string?)Named("EmptyPanel").Attribute("Visibility"));
        Assert.NotEqual("Collapsed", (string?)Named("ActLoadingPanel").Attribute("Visibility"));
    }

    [Fact]
    public void QuantityWriteAllowsOnlyOwnedQueueAndKeepsLegacyReadbackGuard()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var editor = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ActsEditorView.xaml.cs"));
        Assert.Contains("(ActWritePending && !CanEditQueuedQuantity) || e.Row.Item is not KsRowVm row", editor);
        Assert.Contains("if (ActWritePending && !CanEditQueuedQuantity) { e.Cancel = true; return; }", editor);
        Assert.Contains("TryQueueQuantity(row, editor, input, step)", editor);
        var queue = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ActsEditorView.QuantityQueue.cs"));
        Assert.Contains("session.Edits[session.Confirmed]", queue);
        Assert.Contains("var revision = _revision;", queue);
        Assert.Contains("Take(SqlServerActs.QuantityWriteBatchLimit - 1)", queue);
        Assert.Contains("TakeWhile(next => next.Charge is null)", queue);
        Assert.Contains("ChargeEditorActive()", queue);
        Assert.Contains("session.Confirmed += 1 + following.Length;", queue);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerActs.cs"));
        var writer = sql[sql.IndexOf("public static SqlServerDatabase.SaveResult SetQtyWithFormula", StringComparison.Ordinal)..
            sql.IndexOf("public static SqlServerDatabase.SaveResult SetQuantitiesBatch", StringComparison.Ordinal)];
        Assert.Contains("foreach (var edit in following)", writer);
        Assert.Contains("edit.AllowOver, syncWork: false", writer);
        Assert.Contains("if (!PositionBelongsToContract(conn, tx, edit.PositionId, contractId))", writer);
        Assert.True(writer.IndexOf("foreach (var edit in following)", StringComparison.Ordinal) <
            writer.IndexOf("tx.Commit()", StringComparison.Ordinal));
        Assert.Contains("_revision = saved.Revision;", queue);
        Assert.Contains("session.Reconciling = true;", queue);
        Assert.Contains("RefreshChangedRowsAsync(session.Edits[^1].PositionId, preview, () =>", queue);
        Assert.Contains("session.Edits.Count != confirmedCount", queue);
        Assert.Contains("if (!publishing) continue;", queue);
        Assert.DoesNotContain("FilterRows();", queue);
        Assert.Contains("filter(row) != visible.Contains(row)", queue);
        Assert.Contains("PreserveQuantityViewport(() => view.Filter = filter)", queue);
        Assert.Contains("var filter = BuildActRowFilter();", queue);
        Assert.Contains("GridSearchQuery.MatchHierarchy(rows, words, parents,", editor);
        Assert.Contains("return o => o is KsRowVm r && matched.Contains(r);", editor);
        Assert.Contains("GridSelectionScope.CaptureState<KsRowVm>(ActGrid, Identity)", queue);
        var viewport = queue[queue.IndexOf("private void PreserveQuantityViewport(Action refresh)", StringComparison.Ordinal)..
            queue.IndexOf("private void ShowQuantityRecovery", StringComparison.Ordinal)];
        Assert.Contains("GridSelectionScope.RestoreKeyedCellsAndCurrent(ActGrid, ActGrid.Items.OfType<KsRowVm>()", viewport);
        Assert.Contains("var generation = _actLoadGeneration;", viewport);
        Assert.Contains("generation == _actLoadGeneration", viewport);
        Assert.Contains("ReferenceEquals(_sheet, sheet)", viewport);
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, source)", viewport);
        Assert.Contains("CaptureActFilter() == filterState", viewport);
        Assert.Contains("GridEditInteraction.EditingCellContent(ActGrid) is null", viewport);
        Assert.Contains("isCurrent: CurrentView", viewport);
        Assert.Contains("if (CurrentView()) viewport?.Restore(ActGrid, CurrentView);", viewport);
        Assert.Contains("if (beginPublish is not null && !beginPublish()) return true;", editor);
        Assert.Contains("RefreshQuantityFilterIfNeeded();", editor);
        var preview = queue[queue.IndexOf("private void PublishQuantityPreview", StringComparison.Ordinal)..
            queue.IndexOf("private async Task UpdateQuantityTotalsAsync", StringComparison.Ordinal)];
        Assert.Contains("session.PositionRows ??=", preview);
        Assert.Contains("foreach (var p in changes)", preview);
        Assert.DoesNotContain("Preview.Snapshot()", preview);
        Assert.DoesNotContain("ProjectActSections(", preview);
        var totals = queue[queue.IndexOf("private async Task UpdateQuantityTotalsAsync", StringComparison.Ordinal)..
            queue.IndexOf("private KsRowVm MakeQuantityPreviewRow", StringComparison.Ordinal)];
        Assert.Contains("await Task.Run", totals);
        Assert.Contains("KsQuantityPreview.FinancialAmounts(snapshot, details, current)", totals);
        Assert.Contains("TotalValue.Text = Money.Format(amounts.Gross)", totals);
        Assert.Contains("if (version != session.Edits.Count) continue;", totals);
        Assert.Contains("session.Reconciling", totals);
        Assert.Contains("StepRow(row.PositionId, step, order, queued: true)", queue);
        Assert.Contains("await ReloadAsync(session.Target.ActId, reuseList: false, requiredReadback: true)", queue);
        var save = editor[editor.IndexOf("private async Task SaveQtyAsync", StringComparison.Ordinal)..
            editor.IndexOf("private decimal RemainingOf", StringComparison.Ordinal)];
        Assert.Contains("advance = await RefreshChangedRowsAsync(positionId)", save);
        Assert.True(save.LastIndexOf("_inSave = false;", StringComparison.Ordinal) <
            save.IndexOf("StepRow(positionId, step, priorOrder);", StringComparison.Ordinal));
        Assert.Contains("KsActSheetProjection.QuantityPatch(previousSheet, snapshot.Sheet, editedPositionId)", editor);
        Assert.Contains("if (!patch.TryGetValue(vm.PositionId, out var p))", editor);
    }

}
