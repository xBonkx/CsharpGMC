namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPlanAdmissionSourceTests
{
    [Fact]
    public void MaterialsPriceEditorsKeepTheirDisplayedOwnerUntilFifoAdmission()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.cs"));
        var start = app.IndexOf("private bool TrySubmitScopedMaterialsCell(", StringComparison.Ordinal);
        var end = app.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialsEdit(", start, StringComparison.Ordinal);
        var submit = app[start..end];
        var plan = submit.IndexOf("var allowsFocusHandoff = field is \"purchase_price\" or \"cost_note\" or \"price\";", StringComparison.Ordinal);
        var next = submit.IndexOf("if (field == \"supplier\" && row.IsSub", StringComparison.Ordinal);
        Assert.True(plan >= 0 && plan < next, "Both ordinary prices must use the final inline owner check.");
        var route = submit[plan..next];
        Assert.Contains("if (allowsFocusHandoff ||", route);
        Assert.Contains("editor.Visit == _materialsFeedVisit", route);
        Assert.Contains("ReferenceEquals(editor, _scopedMaterialsEditor)", route);
        Assert.Contains("ReferenceEquals(editor.Snapshot, _materialsData)", route);
        Assert.Contains("ReferenceEquals(editor.Originals, _scopedMaterialsCells)", route);
        Assert.Contains("order == _materialsOrderVersion", route);
        // CurrentCell may already be the click/Tab destination when WPF raises CellEditEnding.
        Assert.Contains("allowsFocusHandoff ? grid.CurrentCell.Item : row", route);
        Assert.Contains("allowsFocusHandoff ? grid.CurrentCell.Column : column", route);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, handoffItem)", route);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Column, handoffColumn)", route);
        Assert.Contains("load == _materialsLoadVersion && _materialsRevision == _serverRevision", route);
        Assert.Contains("ownerBeforeAdmission: InlineOwnerCurrent", route);
        Assert.Contains("field is not (\"cost_note\" or \"price\") || GridSelectionScope.IsCurrentRow(grid, row)", route);
        Assert.Contains("row.MemberIds.Order().SequenceEqual(ids)", route);
        Assert.Contains("return admitted;", route);
        Assert.DoesNotContain("ScopedMaterialsTargets(", route); // would reject its own pending write
    }
}
