using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CompareReadLifecycleTests
{
    [Fact]
    public void CompareExportChecksExactPairProjectionWhenNonTrashJournalMoves()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs"));
        var core = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCompare.cs"));
        Assert.Contains("proved = await SqlServerCompare.ProveOwnedExportAsync", ui);
        Assert.Contains("selectedPair.A, selectedPair.B, res, cursor, kinds, token, _ordinaryOwnedKpOnly", ui);
        Assert.Contains("ReadOwnedPair(conn, tx, objectId, idA, idB, ct, ordinaryKpOnly, applicationOrigin)", core);
        Assert.Contains("SqlKpExportProjection.SameComparison(rendered,", core);
    }

    [Fact]
    public void CancelledComparisonDoesNotOpenSql()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCompare.Compare("invalid connection", 1, 2, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() =>
            SqlServerCompare.CompareOwnedSchema32("invalid connection", "invalid nonce",
                1, 1, 2, null, cancellation.Token));
        Assert.Throws<ArgumentException>(() =>
            SqlServerCompare.CompareOwnedSchema32("invalid connection", "invalid nonce",
                1, 1, 1, null, default));
    }

    [Fact]
    public void AcceptedComparisonRechecksLiveFloorOnActivationAndDuringLocalFiltering()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs"));
        Assert.Contains("Activated += (_, _) => { if (_result is not null) RequireCurrentPresentation(); };", ui);
        var check = ui[ui.IndexOf("private bool RequireCurrentPresentation()", StringComparison.Ordinal)..
            ui.IndexOf("private void InvalidateDisplayedScope", StringComparison.Ordinal)];
        Assert.Contains("if (!RequireCurrentDisplayedScope()) return false;", check);
        Assert.Contains("if (_scopedNonce is null || !_displayReady) return true;", check);
        Assert.Contains("var live = _scopedCursor?.Invoke();", check);
        Assert.Contains("if (displayed?.IsCompletedContinuationOf(live) == true) return true;", check);
        Assert.Contains("if (!_publishingExport && live?.IsCompletedContinuationOf(displayed) == true)", check);
        Assert.Contains("_ = RefreshAsync();", check);
        Assert.Contains("else InvalidateDisplayedScope(_requestGeneration);", check);
        Assert.Contains("return false;", check[check.IndexOf("_ = RefreshAsync();", StringComparison.Ordinal)..]);
        Assert.Contains("void ShowResult()", ui);
        Assert.Contains("ReferenceEquals(_display, display) && RequireCurrentPresentation()", ui);
    }

    [Fact]
    public void ComparisonRejectsStaleResultsAndFiltersLocally()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs"));
        Assert.Contains("Loaded += async", source);
        Assert.Contains("_loadCancellation?.Cancel()", source);
        Assert.Contains("await Task.Run", source);
        Assert.Contains("SqlServerCompare.Compare(_connectionString, a.Id, b.Id, token)", source);
        Assert.Contains("SqlServerCompare.CompareOwnedSchema32(_connectionString, nonce, _objectId,", source);
        Assert.Contains("a.Id, b.Id, displayed, token, _ordinaryOwnedKpOnly, _applicationOrigin)", source);
        Assert.Contains("live?.IsCompletedContinuationOf(displayed) == true", source);
        Assert.Contains("snapshot.Cursor.IsCompletedContinuationOf(_scopedCursor?.Invoke())", source);
        Assert.Contains("_displayedCursor = snapshot.Cursor;", source);
        Assert.Contains("PairCurrent(a.Id, b.Id)", source);
        Assert.Contains("_scopedSelectionCurrent?.Invoke(a.Id, b.Id) == false", source);
        Assert.Contains("!ReferenceEquals(_loadCancellation, cancellation)", source);
        Assert.Contains("var generation = ++_requestGeneration;", source);
        Assert.Contains("request == _requestGeneration && render == _renderGeneration", source);
        Assert.Contains("ReferenceEquals(_display, display) && RequireCurrentPresentation() && (initial?.Invoke() ?? true)", source);
        Assert.Contains("_initialPublicationCurrent = PublicationCurrent;", source);
        Assert.Contains("if (!PublicationCurrent() || !ReferenceEquals(_result, snapshot.Result))", source);
        Assert.Contains("_result = null;", source);
        Assert.Contains("ExportButton.IsEnabled = false;", source);
        Assert.Contains("ExportButton.IsEnabled = !_exportBusy && _result is not null;", source);
        Assert.Contains("_displayReady = false;", source);
        Assert.Contains("_displayReady = true;\n            ExportButton.IsEnabled", source.Replace("\r\n", "\n"));
        Assert.Contains("_displayedPair = (a.Id, b.Id);", source);
        Assert.Contains("_scopedSelectionCurrent?.Invoke(aId, bId) == true", source);
        Assert.Contains("if (!RequireCurrentDisplayedScope() || _display is not { } display) return;", source);
        Assert.Contains("if (!_initializing && _result is not null) ShowResult();", source);
        Assert.Contains("CompareDisplayProjection.Build(result, token)", source);
        Assert.Contains("_display = null;", source);
        Assert.Contains("display.AllRows : display.ChangedRows", source);
        var showResult = source[source.IndexOf("private void ShowResult()", StringComparison.Ordinal)..
            source.IndexOf("private async void Export_Click", StringComparison.Ordinal)];
        var chooseRows = showResult.IndexOf("var rows = ShowSameCheck.IsChecked == true ? display.AllRows : display.ChangedRows;", StringComparison.Ordinal);
        var rebind = showResult.IndexOf("if (!ReferenceEquals(CompareGrid.ItemsSource, rows)) CompareGrid.ItemsSource = rows;", StringComparison.Ordinal);
        var postBind = showResult.IndexOf("if (!Current()) return;", rebind, StringComparison.Ordinal);
        Assert.True(chooseRows >= 0 && rebind > chooseRows && postBind > rebind);
        Assert.DoesNotContain("new ObservableCollection<ComparePreviewRow>", source);
    }

    [Fact]
    public void ComparisonReadsShareRevisionFenceAndOnlyOneWorkerRuns()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCompare.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var sql = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCompare.cs"));
        Assert.Contains("var revision = Revision();", sql);
        Assert.Contains("if (revision != Revision())", sql);
        Assert.Contains("string Revision() => SqlReadCancellation.Revision(conn, token);", sql);
        var scoped = sql[sql.IndexOf("CompareOwnedSchema32(string connectionString", StringComparison.Ordinal)..];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", scoped);
        Assert.Contains("CaptureSchema32ReadCursorAndKinds(conn, tx, ct, displayed)", scoped);
        Assert.DoesNotContain("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", scoped);
        Assert.Contains("return (Pair: pair, Cursor: cursor, Kinds: kinds);", scoped);
        Assert.DoesNotContain("SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct)", scoped);
        Assert.Contains("return (result, documents.Cursor, documents.Kinds);", scoped);
        Assert.Contains("WHERE object_id=@object AND id IN (@a,@b)", scoped);
        Assert.Contains("LoadSqlAsync(conn, idA, ct, tx, includeDiscount: true)", scoped);
        Assert.Contains("LoadSqlAsync(conn, idB, ct, tx, includeDiscount: true)", scoped);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        Assert.True(scoped.IndexOf("}, token);", StringComparison.Ordinal) <
            scoped.IndexOf("DocumentCompare.CompareDocuments", StringComparison.Ordinal));
        var shell = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.SqlServer.cs"));
        Assert.Contains("var route = CaptureDocumentFileRoute(connection);", shell);
        Assert.Contains("route.Cursor, route.Nonce is null ? null : SelectionCurrent", shell);
        Assert.Contains("route.Nonce is null ? null : () => ScopedShellCursor", shell);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs"));
        Assert.Contains("await _readGate.WaitAsync(token)", ui);
        Assert.Contains("finally { _readGate.Release(); }", ui);
    }

    [Fact]
    public void ExportStagesOnWorkerAndRejectsSupersededSnapshotBeforePublishing()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "CompareDialog.xaml.cs"));
        var stage = ui.IndexOf("await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        Assert.True(stage >= 0);
        var guard = ui.IndexOf("!RequireCurrentDisplayedScope()) return;", stage, StringComparison.Ordinal);
        var publish = ui.IndexOf("await Task.Run(() => prepared.Publish());", stage, StringComparison.Ordinal);
        Assert.True(guard > stage && publish > guard);
        Assert.Contains("_exportCancellation?.Cancel();", ui);
        Assert.Contains("sheet.Range(5, 6, row - 1, 10)", ui);
        Assert.Contains("ExportButton.IsEnabled = _displayReady && _result is not null && RequireCurrentDisplayedScope();", ui);
        var fence = ui.IndexOf("_publishingExport = true;", guard, StringComparison.Ordinal);
        Assert.True(fence > guard && fence < publish);
        var finalGuard = ui.IndexOf("!RequireCurrentDisplayedScope()) return;", fence, StringComparison.Ordinal);
        Assert.True(finalGuard > fence && finalGuard < publish);
        Assert.Contains("if (!_closed && _displayReady && ReferenceEquals(res, _result) && RequireCurrentDisplayedScope())", ui);
        Assert.Contains("if (_closed || _exportBusy || !_displayReady || _result is not", ui);
        Assert.Contains("ComboA.IsEnabled = ComboB.IsEnabled = SwapButton.IsEnabled = false;", ui);
        Assert.Contains("Closing += (_, e) => { if (_publishingExport) e.Cancel = true; };", ui);
        Assert.Contains("if (_closed || _publishingExport) return;", ui);
        Assert.Contains("await Task.Run(prepared.Dispose)", ui);
        var probe = ui.IndexOf("await SqlServerCompare.ProveOwnedExportAsync(_connectionString, nonce, _objectId,", stage, StringComparison.Ordinal);
        var proof = ui.IndexOf("!proved.IsCompletedContinuationOf(_scopedCursor?.Invoke())", probe, StringComparison.Ordinal);
        Assert.True(probe > stage && proof > probe && proof < fence);
        Assert.Contains("selectedPair.A, selectedPair.B, res, cursor, kinds, token, _ordinaryOwnedKpOnly", ui);
        Assert.Contains("ReferenceEquals(cursor, _displayedCursor)", ui);
        Assert.Contains("ReferenceEquals(kinds, _displayedKinds)", ui);
        Assert.Contains("_displayedKinds = snapshot.Kinds;", ui);
        Assert.Contains("request == _requestGeneration && pair is { } selected && _displayedPair == pair", ui);
        Assert.Contains("!proved.IsCompletedContinuationOf(_scopedCursor?.Invoke())", ui[finalGuard..publish]);
        Assert.Contains("prepared.Publish();", ui[finalGuard..publish]);
        Assert.DoesNotContain("SqlServerDatabase.Revision", ui);
    }
}
