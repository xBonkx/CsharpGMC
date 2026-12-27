namespace GmcSmeta.Core.Tests;

public sealed class ScopedDerivedCostRefusalSourceTests
{
    [Fact]
    public void AreaCostNoticeFollowsOnlyTheCompletedRefusalAndCurrentNativeOwner()
    {
        var materials = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var wrapper = materials.Split("private void MaterialsGrid_BeginningEdit(", StringSplitOptions.None)[1]
            .Split("private void MaterialsGrid_BeginningEditCore(", StringSplitOptions.None)[0];
        Assert.Contains("MaterialsGrid_BeginningEditCore(sender, e);", wrapper);
        Assert.Contains("if (e.Cancel) ExplainDerivedCostRefusal(sender, e);", wrapper);
        Assert.True(wrapper.IndexOf("MaterialsGrid_BeginningEditCore(sender, e);", StringComparison.Ordinal) <
            wrapper.IndexOf("if (e.Cancel) ExplainDerivedCostRefusal(sender, e);", StringComparison.Ordinal));
        var notice = AppResourceSource.ReadSource("EstimateView.DerivedCostRefusal.cs");
        Assert.Contains("!e.Cancel || sender is not DataGrid grid || !ReferenceEquals(grid, MaterialsGrid)", notice);
        Assert.Contains("ScopedMaterialsField(e.Column.Header?.ToString() ?? \"\") is not (\"name\" or \"purchase_price\")", notice);
        Assert.DoesNotContain("\"price\"", notice);
        Assert.Contains("!native.Supports(row.PositionId, \"name\")", notice);
        Assert.Contains("Source: { ParentId: null, IsAreaSummary: true, Work: false } source", notice);
        Assert.Contains("SqlEstimateIdentityOriginal.Summary(root)", notice);
        Assert.Contains("native.Owner.ContractId != _contractId || native.Owner.ObjectId != _objectId", notice);
        Assert.Contains("native.Owner.CompanyId != _doc.CompanyId || native.Owner.ProtocolEpoch != parent.ProtocolEpoch", notice);
        Assert.Contains("ReferenceEquals(_scopedIdentityCursor, parent)", notice);
        Assert.Contains("cursor.IsCompletedContinuationOf(parent)", notice);
        Assert.Contains("ReferenceEquals(_materialsFeedBasis, cursor)", notice);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, row) && ReferenceEquals(grid.CurrentCell.Column, column)", notice);
        Assert.Contains("ReferenceEquals(row.Source, source)", notice);
        Assert.Contains("ReferenceEquals(native, _scopedEstimateIdentity) && ReferenceEquals(parent, _scopedCursor)", notice);
        Assert.Contains("revision == _serverRevision && revision == _materialsRevision", notice);
        Assert.Contains("!Current() || EstimateOperationNotice.Tag is not null || EstimateOperationNotice.Text.Length != 0", notice);
        Assert.Contains("new EstimateOperationStatus(EstimateOperationNotice, Current)", notice);
        Assert.Contains("notice.Stamp.Dispose();", notice);
        foreach (var ev in new[] { "CurrentCellChanged", "UnloadingRow", "IsVisibleChanged", "Unloaded", "LayoutUpdated" })
        {
            Assert.Contains("grid." + ev + " +=", notice);
            Assert.Contains("grid." + ev + " -=", notice);
        }
        Assert.Contains("grid.AddHandler(ScrollViewer.ScrollChangedEvent", notice);
        Assert.Contains("grid.RemoveHandler(ScrollViewer.ScrollChangedEvent", notice);
        Assert.DoesNotContain("SetStatus(", notice);
        Assert.DoesNotContain("CommitEdit", notice);
        Assert.DoesNotContain("CancelEdit", notice);
        Assert.DoesNotContain("e.Cancel =", notice);
        Assert.DoesNotContain("SqlCommand", notice);
        Assert.DoesNotContain("SummaryGrid", notice);
        Assert.Contains("field == \"name\" ? !native.Supports(row.PositionId, \"name\")",notice);
        Assert.Contains("row.HasFact || source is not { Fact: null, NativeProcurementId: > 0 }",notice);
        Assert.Contains("!DerivedPurchaseRoute(native, root, row.PositionId, source.SystemId, row.Name, row.Unit)",notice);
        Assert.Contains("native.EstimateCells",notice);
        Assert.Contains("CompanyId: > 0, Locked: false",notice);
        Assert.Contains("native.HasChildren(position) && root is { Parent: null, StageSource: null, SourceOwner: null, Outside: false }",notice);
        Assert.Contains("field == \"purchase_price\" ? DerivedPurchaseRefusalMessage",notice);
        Assert.Contains("Плановую цену закупки составной позиции м² меняйте в «Смете» после завершения сохранения.",notice);
    }
}
