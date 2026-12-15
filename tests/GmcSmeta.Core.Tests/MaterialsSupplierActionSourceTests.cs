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

        var owned = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.Materials.Supplier.cs"));
        var feed = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token)", feed);
        Assert.Contains("_scopedMaterialsSupplier = scoped.Suppliers", feed);
        Assert.Contains("SqlProcurementFeedProjection.CaptureEligibleOwned", owned);
        Assert.Contains("ReferenceEquals(basis.Cursor, cursor)", owned);
        Assert.Contains("original.SupplierName ?? \"\", source.Supplier", owned);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", owned);
        Assert.Contains("p.NativeProcurementId is > 0", owned);
        Assert.Contains("SqlPositionFeedFields.Supplier, materialSupplier: true", owned);
        Assert.Contains("original.NativeParentId == source.ParentId", owned);
        Assert.Contains("root.ParentId is null && root.SystemId == source.SystemId", owned);
        Assert.Contains("row.IsSub == (_materialsById[row.PositionId].ParentId is not null)", owned);
        Assert.Contains("!row.MemberIds.All(id => Eligible(id) && _materialsById[id].ParentId is null)", owned);
        Assert.Contains("row.IsSub && field is not (\"qty\" or \"purchase_price\" or \"cost_note\" or \"cost_color\" or \"supplier\")", source);
        Assert.Contains("captureProcurementIdentity: enabledKinds.Contains", feed);
        Assert.Contains("_materialsMode != \"same\"", owned);
        Assert.Contains("SequenceEqual(ids)", owned);
        Assert.Contains("AssignOwnedMaterialSupplier(nonce", owned);
        Assert.Contains("SqlSupplierChoice.TryResolveDirectoryName", owned);
        Assert.DoesNotContain("SetSupplierBatch", owned);
        Assert.Contains("await AssignScopedMaterialsSupplierAsync()", capture);
        Assert.Contains("editor.Field == \"supplier\" && !ReferenceEquals(editor.SupplierBasis", source);
        var clearStart = source.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        var clearCapture = source.IndexOf("var supplierContextCurrent = field == \"supplier\" ? CaptureScopedMaterialsSupplierContext() : null", clearStart, StringComparison.Ordinal);
        var clearConfirm = source.IndexOf("MessageBox.Show", clearStart, StringComparison.Ordinal);
        var clearGuard = source.IndexOf("supplierContextCurrent?.Invoke() == false", clearConfirm, StringComparison.Ordinal);
        var clearDispatch = source.IndexOf("await SubmitScopedMaterialsSelectionAsync", clearConfirm, StringComparison.Ordinal);
        Assert.True(clearStart >= 0 && clearStart < clearCapture && clearCapture < clearConfirm &&
            clearConfirm < clearGuard && clearGuard < clearDispatch);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", source[clearGuard..clearDispatch]);
        Assert.Contains("MessageBoxResult.No", source[clearConfirm..clearGuard]);
        Assert.Contains("var contextCurrent = CaptureScopedMaterialsSupplierContext()", owned);
        Assert.Contains("if (!contextCurrent()", owned);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", owned);
        Assert.Contains("ReferenceEquals(basis, _scopedMaterialsSupplier)", owned);
        Assert.Contains("ReferenceEquals(data, _materialsData)", owned);
        Assert.Contains("ReferenceEquals(visible, _materialsVisibleRows)", owned);
        Assert.Contains("ReferenceEquals(grid, MaterialsGrid)", owned);
        Assert.Contains("nonce == _scopedReadNonce", owned);
        Assert.Contains("revision == _materialsRevision", owned);
        Assert.Contains("mode == _materialsMode", owned);
        Assert.Contains("order == _materialsOrderVersion", owned);
        Assert.Contains("visit == _materialsFeedVisit", owned);
        Assert.Contains("generation == _materialsLoadVersion", owned);
        Assert.Contains("contract == _contractId", owned);
        Assert.Contains("connection == _sqlConnectionString", owned);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", owned);
        Assert.Contains("await SubmitScopedMaterialsSelectionAsync(\"supplier\"", owned);
    }
}
