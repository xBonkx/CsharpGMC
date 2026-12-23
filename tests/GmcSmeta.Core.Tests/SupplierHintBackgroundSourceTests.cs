namespace GmcSmeta.Core.Tests;

public sealed class SupplierHintBackgroundSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void BulkSupplierDialogsSnapshotNamesAndUseDeferredHints()
    {
        var materials = Source("GmcSmeta.App/EstimateView.Materials.cs");
        Assert.Contains("var supplierNames = _materialsById.Values.Select(p => p.Supplier).ToArray();", materials);
        Assert.Contains("dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: _sqlConnectionString);", materials);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _sqlConnectionString);", materials);
        Assert.Contains("var supplierNames = basis.Directory?.Select(s => s.Name).ToArray() ?? [];", materials);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None);", materials);

        var summary = Source("GmcSmeta.App/EstimateView.CostSummary.cs");
        Assert.Contains("var supplierNames = SummaryRecs.Select(p => p.Supplier).ToArray();", summary);
        Assert.Contains("dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: connection);", summary);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _sqlConnectionString);", summary);

        var summaryBulk = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("var supplierNames = SummaryRecs.Select(row => row.Supplier).ToArray();", summaryBulk);
        Assert.Contains("dialog.EnableSupplierCompletion(supplierNames, initialRows: 32);", summaryBulk);

        var materialsScoped = Source("GmcSmeta.App/EstimateView.Materials.Supplier.cs");
        Assert.Contains("var supplierNames = basis.Directory?.Select(s => s.Name).ToArray() ?? [];", materialsScoped);
        Assert.Contains("dialog.EnableSupplierCompletion(supplierNames, initialRows: 32);", materialsScoped);

        var procurement = Source("GmcSmeta.App/ProcurementPane.xaml.cs");
        Assert.Contains("var supplierNames = _allRows.Select(r => r.Supplier).ToArray();", procurement);
        Assert.Contains("dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: _connectionString);", procurement);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _connectionString);", procurement);
        Assert.Contains("SupplierCompletion.AttachDeferredNames(e.EditingElement, ScopedSupplierNames(basis), 32, CancellationToken.None);", procurement);

        var scopedProcurement = Source("GmcSmeta.App/ProcurementPane.ScopedCells.cs");
        Assert.Contains("private static string[] ScopedSupplierNames(SqlServerProcurement.ScopedBuySnapshot basis) =>", scopedProcurement);
        Assert.Contains("basis.Suppliers?.Select(s => s.Name).ToArray() ?? [];", scopedProcurement);
        Assert.Contains("dialog.EnableSupplierCompletion(ScopedSupplierNames(basis), initialRows: 32);", scopedProcurement);
    }

    [Fact]
    public void OrderDialogAssignsSupplierItemsOnce()
    {
        var dialog = Source("GmcSmeta.App/ProcurementOrderDialog.cs");
        Assert.Contains("var captured = supplierNames as string[] ?? supplierNames.ToArray();", dialog);
        Assert.Contains("private static string[] NormalizeSupplierNames(IEnumerable<string> names) =>", dialog);
        Assert.Contains("_supplier.ItemsSource = captured.Length > 32", dialog);
        Assert.Contains("private async Task LoadSupplierNamesAsync(string[] captured, CancellationToken token)", dialog);
        Assert.Contains("_supplier.ItemsSource = full;", dialog);
        Assert.DoesNotContain("_supplier.Items.Add", dialog);
    }

    [Fact]
    public void DeferredCompletionMergesBackgroundDocumentAndSharedDirectory()
    {
        var completion = Source("GmcSmeta.App/SupplierCompletion.cs");
        Assert.Contains("connectionString is null ? null : () => Task.Run(() => SqlServerSuppliers.ReadNames(connectionString)),", completion);
        Assert.Contains("choices = sorted is null ? Normalize(choices.Concat(shared!)) :", completion);
        Assert.Contains("shared is null ? sorted : Normalize(sorted.Concat(shared));", completion);
        var dialog = Source("GmcSmeta.App/PromptDialog.cs");
        Assert.Contains("SupplierCompletion.AttachDeferredNames(Box,capturedNames,initialRows,cancel.Token,connectionString);", dialog);
    }
}
