namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSameGroupQuantitySourceTests
{
    [Fact]
    public void CompanySameQuantityOffersOnlyTheExactPhysicalGroupLane()
    {
        var queue=AppResourceSource.ReadSource("EstimateView.Materials.GroupQueue.cs");
        var root=AppResourceSource.ReadSource("EstimateView.Materials.FinancialRoot.cs");
        var editor=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        var group=AppResourceSource.ReadSource("EstimateView.CostSummary.GroupWorkQueue.cs");
        Assert.Contains("CompanyMaterialsGroupQuantityCandidate(MaterialsRow row,string field)",queue);
        Assert.Contains("field==\"qty\" && _doc.CompanyId is >0 && _materialsMode==\"same\"",queue);
        Assert.Contains("_scopedCellBurst?.GroupLane is {Mode:\"materials\",CompanyBasis:not null}",queue);
        Assert.Contains("MaterialsSameSingletonCurrent(row,data)",queue);
        Assert.Contains("!row.IsGroup && MaterialsGroupKey(row,_materialsMode) is {Mode:SqlCostGroupMode.Same}",queue);
        Assert.Contains("if(companyQuantity)return false;",queue);
        Assert.Contains("if(edit.Field==\"qty\" && edit.GroupCompanyPhysicalCell is null)return false;",queue);
        Assert.Contains("if(edit.Field==\"qty\")return false; // never a selector/legacy quantity writer",queue);
        Assert.Contains("CompanyCostGroupScalarLaneAvailable(companyBurst,\"materials\",company,physicalId,field,readingOwn)",queue);
        Assert.Contains("var mixedQuantity=groupScalar && !scalarLane && sameQuantity && CompanyMaterialsGroupQuantityCandidate(row,field);",root);
        Assert.Contains("FinancialRootScalarNativeReady(row.PositionId,basis,field)",root);
        Assert.Contains("field==\"qty\" && groupPrice is {Available:true,CompanyPhysicalCell:not null,StandaloneCompanyPhysical:false}",editor);
        Assert.Contains("if(groupLane is not null && !typedGroup",editor);
        Assert.Contains("lane.Members.Contains(id) || lane.FullMembers.Contains(id)",group);
        Assert.Contains("!series.OwnsCommand",queue);
    }

    [Fact]
    public void QuantityPromotionAndNewGroupDraftRetainExistingNativeTokens()
    {
        var queue=AppResourceSource.ReadSource("EstimateView.Materials.GroupQueue.cs");
        var paint=AppResourceSource.ReadSource("EstimateView.Materials.PricePreview.cs");
        Assert.Contains("!quantity.OwnsPaint(pinned.Edit,paint.SettledAfter!=long.MaxValue)",queue);
        Assert.Contains("!row.OwnsFinancialRootPaint",queue);
        Assert.Contains("CompanyFinancialScalarPrefix(burst,financial,\"materials\"",queue);
        Assert.Contains("PromoteCompanyFinancialGroup(burst,finance,\"materials\",Owner,prior)",queue);
        Assert.Contains("FinancialReservation:{Field:\"qty\"},FinancialBasis:not null,Field:\"qty\"",paint);
        Assert.Contains("!row.IsGroup && CompanyMaterialsGroupQuantityCandidate(row,edit.Field)",paint);
        Assert.Contains("draft.QuantitySettlement=BeginCostTabIdentityPreview(row,\"qty\",text);",paint);
        Assert.Contains("draft.QuantitySettlement?.Invoke(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);",paint);
        Assert.Contains("MaterialsGroupScalarCell(r.Field)",paint);
    }
}
