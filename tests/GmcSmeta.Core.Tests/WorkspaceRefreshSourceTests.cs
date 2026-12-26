namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceRefreshSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void F5UsesAnIndependentReaderAndRejectsLateResponses()
    {
        var code = Source("MainWindow.Navigation.cs");
        var start = code.IndexOf("private async void RefreshWorkspaceNavigation()", StringComparison.Ordinal);
        var end = code.IndexOf("private async void ReloadAndSelect(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var refresh = code[start..end];
        Assert.Contains("_navigationRefreshInProgress", refresh);
        Assert.Contains("await Task.Run", refresh);
        Assert.Contains("SqlServerDatabase.OpenAsync(connection, token)", refresh);
        Assert.Contains("Workspace.ReadConsistentNavigation(read, token)", refresh);
        Assert.Contains("navigationGeneration == _estimateOpenGeneration", refresh);
        Assert.Contains("dataGeneration == _navigationDataGeneration", refresh);
        Assert.Contains("!_startupClosed", refresh);
        Assert.True(refresh.IndexOf("if (!IsCurrent())", StringComparison.Ordinal) <
            refresh.IndexOf("ApplyNavigationData(loaded.Objects", StringComparison.Ordinal));
        Assert.Contains("_navigationRefreshInProgress = false;", refresh);
        Assert.Contains("ReferenceEquals(_navigationRefreshCancellation, cancellation)", refresh);
        Assert.Contains("catch (Exception) when (token.IsCancellationRequested)", refresh);
    }

    [Fact]
    public void ScopedGlobalSearchRevalidatesTheAcceptedDocumentAfterTreeCallbacks()
    {
        var code = Source("MainWindow.Navigation.cs");
        var search = code[code.IndexOf("private async void OpenGlobalSearch()", StringComparison.Ordinal)
            ..code.IndexOf("private async void RefreshWorkspaceNavigation()", StringComparison.Ordinal)];
        Assert.Contains("acceptedGeneration == _navigationDataGeneration", search);
        Assert.Contains("current.Version == acceptedCursor.Version", search);
        Assert.Contains("current.IsCompletedContinuationOf(acceptedCursor)", search);
        Assert.Contains("ReferenceEquals(row, doc)", search);
        Assert.Contains("ReferenceEquals(row, targetObject)", search);
        Assert.Contains("""
            if (!AcceptedHitCurrent(mode)) return;
            ObjectSearch.Clear();
            if (!AcceptedHitCurrent(mode)) return;
            SynchronizeNavigation(doc, rebuildTree: true);
            if (!AcceptedHitCurrent(targetMode)) return;
            OpenEstimate(doc.Id, position);
            """.ReplaceLineEndings("\n"), search.Replace("\n        ", "\n"));
    }

    [Fact]
    public void RefreshRetainsSearchAndDoesNotRebuildUnchangedTree()
    {
        var code = Source("MainWindow.Navigation.cs");
        Assert.Contains("_objects.SequenceEqual(objects) && _docs.SequenceEqual(documents)", code);
        Assert.Contains("if (changed) SynchronizeNavigation(doc, rebuildTree: true)", code);
        Assert.Contains("estimate.RequestRefresh()", code);
        Assert.Contains("!editing.CanTransferDocument", code);
        Assert.Contains("preserveSearch: true, rebuildTree: changed", code);
        Assert.Contains("if (!preserveSearch) ObjectSearch.Clear()", code);
        Assert.Contains("if (rebuildTree) RefreshNavigation()", code);
        Assert.Contains("_directorView.RequestRefresh()", code);
        Assert.Contains("++_navigationDataGeneration", code);
        // Post-write refresh: только worker + revision fence, без синхронного чтения.
        Assert.Contains("private async Task ReloadNavigationDataAsync(", code);
        Assert.Contains("Workspace.ReadConsistentNavigation(read, token)", code);
        Assert.DoesNotContain("Workspace.ReadNavigation(", code);
    }

    [Fact]
    public void KsSummaryReusesViewsAndColumnsAndExportsTotalsInOnePass()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ContractActsWorkspace.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ContractActsWorkspace.xaml.cs"));
        Assert.Contains("_summaryAllRows = null;", code);
        Assert.Contains("_summaryRestRows = null;", code);
        Assert.Contains("_summaryPositionViews.Clear();", code);
        Assert.Contains("_summaryRestRows ??= BuildSummaryRows(true)", code);
        Assert.Contains("_summaryAllRows ??= BuildSummaryRows(false)", code);
        Assert.Contains("_summaryColumnKeys.SequenceEqual(keys)", code);
        var workbook = Source("KsProgressWorkbook.cs");
        Assert.Contains("KsWorkspaceProjection.ExportSummaryGroups(summary)", workbook);
        Assert.Contains("foreach (var (actId, quantity) in row.PerAct)", workbook);
        Assert.Contains("sheet.Cell(index, 6).FormulaA1 = $\"D{index}*E{index}\";", workbook);
        Assert.Contains("sheet.Cell(index, offset).FormulaA1 = acts.Count > 0", workbook);
        Assert.Contains("sheet.Cell(index, offset + 2).FormulaA1 = $\"D{index}-{doneLetter}{index}\";", workbook);
        Assert.Contains("sheet.Cell(index, offset + 1).Value = (double)row.DoneSumRaw;", workbook);
        Assert.Contains("sheet.Cell(index, offset + 3).Value = (double)row.LeftSumRaw;", workbook);
        Assert.Contains("new[] { 6, 8 + acts.Count, 10 + acts.Count }", workbook);
        Assert.Contains("SUM({letter}{FirstDataRow}:{letter}{index - 1})", workbook);
        Assert.Contains("internal const int HeaderRow = 4;", workbook);
        Assert.Contains("sheet.SheetView.FreezeRows(HeaderRow);", workbook);
        Assert.Contains("int row = KsProgressWorkbook.FirstDataRow;", Source("KsProgressExcelVerification.cs"));
        Assert.DoesNotContain("doneSumByAct", workbook);
    }

    [Fact]
    public void KsProgressExportStagesOffUiAndRejectsSupersededSummary()
    {
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        var export = Source("ContractActsWorkspace.Export.cs");
        var workbook = Source("KsProgressWorkbook.cs");
        Assert.Contains("_summaryExportCancellation?.Cancel();", workspace);
        Assert.Contains("if (_summaryExportCancellation is not null || !IsVisible || SummaryPage.Visibility != Visibility.Visible) return;", export);
        Assert.Contains("if (_summaryCancellation is not null)", export);
        Assert.Contains("!CanExportOwnedProgress(_ownedProgressCursor)", export);
        Assert.Contains("var acts = SqlKsProgressExportProjection.InWorkbookOrder(_summaryActs);", export);
        Assert.Contains("ContractDocumentSave.Destination(owner,", export);
        Assert.Contains("if (path is null || !IsCurrent()) return;", export);
        Assert.Contains("version == _summaryVersion", export);
        Assert.Contains("ReferenceEquals(summary, _summary)", export);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Stage", export);
        var stage = export.IndexOf("await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var publish = export.IndexOf("await Task.Run(prepared.Publish)", StringComparison.Ordinal);
        Assert.True(stage >= 0 && publish > stage);
        Assert.Contains("if (!IsCurrent()) return;", export[stage..publish]);
        Assert.Contains("KsProgressExcelVerification.SaveAndVerify(book, stream, summary, totals, acts, token);",
            export[stage..publish]);
        var verification = Source("KsProgressExcelVerification.cs");
        Assert.Contains("EvaluateFormulasBeforeSaving = true", verification);
        Assert.Contains("new XLWorkbook(stream)", verification);
        Assert.Contains("cell.CachedValue", verification);
        Assert.Contains("seen.Count != summary.Positions.Count", verification);
        Assert.Contains("decimal.Round(expected, decimals, MidpointRounding.AwayFromZero)", verification);
        Assert.Contains("await using var prepared = await Task.Run(() => ExportFilePublication.Stage", export);
        Assert.Contains("prepared.PublishIfProvenAsync(ViewCurrent,", export);
        Assert.Contains("proof => OwnedVisitCurrent(verified = proof), token)) return;", export);
        Assert.Contains("token.ThrowIfCancellationRequested();", workbook);
        Assert.DoesNotContain("SummaryGrid", workbook);
        Assert.DoesNotContain("SqlServerDatabase.Open", workbook);
    }


    [Fact]
    public void AllActsOverviewPreparesSearchOffUiAndDoesNotRebindEquivalentResults()
    {
        var code = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("if (!_initialized || _closed || _loading) return;", code);
        Assert.Contains("bool RequestCurrent() => !(token.IsCancellationRequested || _closed || version != _requestVersion)", code);
        Assert.Contains("if (!RequestCurrent()) return;", code);
        Assert.Contains("else PublishTreeRows(RequestCurrent);", code);
        Assert.Contains("_visibleGroups = null;", code);
        Assert.Contains("SameVisibleGroups(_visibleGroups, groups)", code);
        Assert.Contains("_visibleRows.ContainsKey(act.Id)", code);
        Assert.Contains("foreach (var id in _markedIds.ToArray())", code);
        Assert.Contains("_markedIds.RemoveWhere(id => !visibleRows.TryGetValue(id, out var row) || !row.CanMark)", code);
        Assert.Contains("SetSelectedAct(act)", code);
        Assert.Contains("_treeRows = new([], new());", code);
    }

}
