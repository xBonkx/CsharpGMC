namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSameSaleHistorySourceTests
{
    [Fact]
    public void SameOnlyCapturesOneCurrentLiteralSaleInverseNotGroupOrQuantityHistory()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var gate=AppResourceSource.ReadSource("EstimateView.Materials.SameSaleHistory.cs");
        Assert.Contains("bool sameSaleHistory=!summary && _materialsMode==\"same\";",cost);
        Assert.Contains("if(sameSaleHistory && sameOwner is null)return null;",cost);
        Assert.Contains("sameOwner is not null?CaptureAddressedMaterialsRead(parent,read,session,Owner,sameSingletonSaleHistory:true)",cost);
        Assert.Contains("sameSingletonSaleHistory ? mode==\"same\" : mode==\"kp\"",cost);
        foreach(var guard in new[]{"SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}",
            "writer.OwnFinancialSaleHistoryValue(receipt,_scopedSession)",
            "change.Target is not {Entity:SqlWriteEntity.Position,Field:\"price\",Id:>0}",
            "ReferenceEquals(current.Command,command)","ReferenceEquals(current.Receipt,receipt)",
            "ExactHistory(_scopedUndo) || ExactHistory(_scopedRedo)",
            "ScopedQueuePending==0 && !ScopedQueueBlocked",
            "source is not {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0}",
            "native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}",
            "identity.HasChildren(id)","MaterialsRowsPublished(data)",
            "MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string)==key",
            "members.Length!=1 || members[0].Id!=id","displayedMembers.Length!=1",
            "MaterialsSameSingletonCurrent(row,data)","GridSelectionScope.IsCurrentRow(grid,row)",
            "writer.MatchesAddressedFinancialRootHistoryPreview(tab.Original,operand)",
            "writer.MatchesAddressedFinancialRootHistoryPreview(parent.Original,parentOperand)",
            "SameFinancialRootNativeParent(tab,id)","ReferenceEquals(markup.Originals.GetValueOrDefault(id),operand)",
            "ExportFilter() is not {Query:\"\",NoCost:false,NoPrice:false,SystemId:null}",
            "ReferenceEquals(items,grid.ItemsSource)","ReferenceEquals(ordered,_materialsOrderedPublished)"})
            Assert.Contains(guard,gate);
        Assert.DoesNotContain("OwnFinancialSelectedHistoryValue(receipt",gate);
        Assert.DoesNotContain("CreateInverse(",gate);
        Assert.DoesNotContain("SubmitScopedEstimate",gate);
    }

    [Fact]
    public void SameSaleHistoryKeepsCommonNativePostimageAndExactPublication()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var reader=AppResourceSource.ReadSource("EstimateView.FinancialRootReadback.cs");
        Assert.Contains("ReadOwnSelectedFinancialHistory(conn,tx,nonce,history,historyPage,cursor,ct)",parent);
        Assert.Contains("p0_native_materials_same_sale_history_sparse_exact",parent);
        Assert.Contains("p0_native_materials_same_sale_history_sparse_refused",parent);
        Assert.Contains("if(traceRequiredNative)StartupTrace.Mark(\"p0_native_full_fallback_enter\");",parent);
        Assert.Contains("page.ProvesCellWrites(floor,[receipt],exactFifo:true)",reader);
        Assert.Contains("oldSeries!.AdvanceOwnSelectedHistory(source.Parent.Original,advanced.Original",cost);
        Assert.Contains("advancedRoot=advancedRoot with {DerivedMaterialsGraph=null};",cost);
        Assert.Contains("p0_native_materials_same_sale_history_published",cost);
        Assert.Contains("readback.Source.ViewCurrent()",cost);
    }
}
