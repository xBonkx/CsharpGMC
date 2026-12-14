namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSupplierActionSourceTests
{
    [Fact]
    public void SupplierDialogRequiresExactDisplayedGroupAfterConfirmation()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private async void MaterialsSupplier_Click", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var dialog = source.IndexOf("dialog.ShowDialog()", start, StringComparison.Ordinal);
        var dispatch = source.IndexOf("await QueueMaterialsCells(\"Поставщик\"", start, StringComparison.Ordinal);
        Assert.True(dialog > start && dispatch > dialog);
        var capture = source[start..dialog];
        var guard = source[dialog..dispatch];
        Assert.Contains("if (_scopedReadNonce is not null)", capture);
        Assert.Contains("var displayedRows = _materialsVisibleRows;", capture);
        Assert.Contains("GridSelectionScope.Rows(grid).OfType<MaterialsRow>().ToArray()", capture);
        Assert.Contains("_scopedReadNonce is not null || !CanContinueMaterialsWrite", guard);
        Assert.Contains("!ReferenceEquals(displayedRows, _materialsVisibleRows)", guard);
        Assert.Contains("!ReferenceEquals(displayedData, _materialsData)", guard);
        Assert.Contains("displayedMode != _materialsMode", guard);
        Assert.Contains("displayedOrder != _materialsOrderVersion", guard);
        Assert.Contains(".SequenceEqual(selectedRows, ReferenceEqualityComparer.Instance)", guard);
        Assert.Contains("MaterialsSelectedIds().OrderBy", guard);
    }
}
