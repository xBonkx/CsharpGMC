namespace GmcSmeta.Core.Tests;

public sealed class ContextTargetReadinessTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void StageHeaderCannotFallbackToAnUnrelatedStage()
    {
        // Inline stages now own the same physical estimate header. Refuse an
        // unrelated column and revalidate the exact clicked stage on execution.
        var source = Source("EstimateView.InlineStages.cs");
        var begin = source.IndexOf("private void InlineStageHeader_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private void ShowInlineStageMenu", begin, StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin);
        var header = source[begin..end];
        Assert.Contains("_inlineStageColumns.IndexOf(header.Column)", header);
        Assert.Contains("if (index < 0 || index > data.Stages.Count) return;", header);
        Assert.Contains("index == data.Stages.Count ? data.Rest : data.Stages[index]", header);
        Assert.Contains("if (stage is null) return;", header);
        Assert.Contains("ShowInlineStageMenu(header, stage, data)", header);
        var menu = source[end..];
        Assert.Contains("ReferenceEquals(snapshot, _inlineStagesData)", menu);
        Assert.Contains("stageCursor.IsCompletedContinuationOf(_scopedCursor)", menu);
        Assert.Contains("snapshot.Revision == _serverRevision", menu);
        Assert.Contains("!stage.Rest && !stage.Locked && stage.StageSum is null", menu);
        Assert.Contains("snapshot.Stages.Any(item => ReferenceEquals(item, stage))", menu);
        Assert.Contains("if (CanOpen()", menu);
        Assert.Contains("if (!Allowed()) return;", menu);
        Assert.DoesNotContain("Columns.First", header);
    }

    [Fact]
    public void RetargetingFullRowMenuRechecksOwnerBetweenWpfSelectionEvents()
    {
        var target = Source("ContextMenuTarget.cs");
        Assert.Contains("GridSelectionScope.SelectSingleRow(grid, item)", target);
        var scope = Source("GridSelectionScope.cs");
        var begin = scope.IndexOf("internal static bool SelectSingleRow(", StringComparison.Ordinal);
        Assert.True(begin >= 0);
        var end = scope.IndexOf("internal static ", begin + 10, StringComparison.Ordinal);
        var method = scope[begin..end];
        var clear = method.IndexOf("grid.UnselectAll();", StringComparison.Ordinal);
        var set = method.IndexOf("grid.SelectedItem = item;", StringComparison.Ordinal);
        Assert.True(clear >= 0 && set > clear);
        Assert.Contains("new CellRestoreFence", method[..clear]);
        Assert.Contains("!fence.IsCurrent", method[clear..set]);
        Assert.Contains("grid.SelectedItems.Count != 0", method[clear..set]);
        Assert.Contains("fence.IsCurrent", method[set..]);
        Assert.Contains("grid.SelectedItems.Count == 1", method[set..]);
    }

    [Fact]
    public void ActMenuRetainsSelectionAndRejectsChangedSnapshotOrSignedAct()
    {
        var target = Source("ContextMenuTarget.cs");
        var scope = Source("GridSelectionScope.cs");
        Assert.Contains("if (IsSelectedRow(grid, item)) return true;", scope);
        Assert.Contains("grid.UnselectAll();", scope);
        Assert.Contains("grid.InputHitTest(point)", target);
        Assert.Contains("return GridSelectionScope.SelectSingleRow(grid, item) ? item : null;", target);
        var editor = Source("ActsEditorView.xaml.cs");
        var start = editor.IndexOf("private void ActGrid_ContextMenuOpening", StringComparison.Ordinal);
        var end = editor.IndexOf("private List<KsBatchPosition> SelectedPositionStates", start, StringComparison.Ordinal);
        var menu = editor[start..end];
        Assert.Contains("hit is null", menu);
        Assert.Contains("!_signed && !_contractLocked", menu);
        Assert.Contains("_contractId == menuContractId", menu);
        Assert.Contains("ReferenceEquals(_sheet, menuSheet)", menu);
        Assert.Contains("SequenceEqual(menuRows)", menu);
        Assert.Contains("menuTarget.ScopedNonce is null ? CanExecute() && menuRows.Length > 0", menu);
        Assert.Contains("CanRead() && CanFillScopedSelection(menuRows, resolve)", menu);
        Assert.Contains("if (CanFill()) FillRest_Click", menu);
        Assert.Contains("CanRead() && CanClearScopedSelection(menuRows, resolve)", menu);
        Assert.Contains("if (CanClear()) ClearSelected_Click", menu);
    }

    [Theory]
    [InlineData("КП / смета — Excel (как в Python)", "pdf: false")]
    [InlineData("КП / смета — PDF", "pdf: true")]
    [InlineData("КП — Excel, с выделением НДС", "pdf: false, vatLine: true")]
    [InlineData("КП — PDF, с выделением НДС", "pdf: true, vatLine: true")]
    [InlineData("Внутренние расценки — Excel", "pdf: false, internalPrices: true")]
    [InlineData("Внутренние расценки — PDF", "pdf: true, internalPrices: true")]
    [InlineData("Позиционная смета — Excel", "pdf: false, positional: true")]
    [InlineData("Позиционная смета — PDF", "pdf: true, positional: true")]
    public void EveryNavigationExportSpecifiesExactFormatAndOptions(string caption, string args)
    {
        var main = Source("MainWindow.xaml.cs");
        Assert.Contains("AddKpExport(\"" + caption + "\", " + args + ");", main);
        Assert.Contains("void AddKpExport(string label, bool pdf,", main);
        Assert.Contains("ExportKpDocument(doc, internalPrices, positional, pdf, vatLine)", main);
        var export = Source("MainWindow.ContractExport.cs");
        Assert.Contains("if (pdf)", export);
        Assert.Contains("ContractDocumentSave.PdfAsync", export);
        Assert.Contains("KpPdfForms.Create", export);
        Assert.Contains("ContractDocumentSave.XlsxAsync", export);
        Assert.Contains("KpExcelForms.Create", export);
    }
}
