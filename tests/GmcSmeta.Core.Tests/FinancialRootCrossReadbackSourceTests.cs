namespace GmcSmeta.Core.Tests;

public sealed class FinancialRootCrossReadbackSourceTests
{
    [Fact]
    public void ConfirmedActiveCrossUsesExistingOwnerAndFullParentReceiptProofAtPublication()
    {
        var cost=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostReadback.cs");
        var parent=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var nav=AppResourceSource.ReadSource("EstimateView.xaml.cs");
        Assert.Contains("Active:true,Paint:not null,Prefix:{} prefix,TargetWriterOwner:not null",cost);
        Assert.Contains("!ReferenceEquals(parent.Original,read.FinancialRootOriginal)",cost);
        Assert.Contains("!ReferenceEquals(read.Writes[0].Receipt,source.ConfirmedReceipt)",cost);
        Assert.Contains("!ReferenceEquals(read.Writes[1].Receipt,target.ConfirmedReceipt)",cost);
        Assert.Contains("!ExactFinancialRootPrefix(burst)",cost);
        Assert.Contains("source.CrossTab?source.Parent.Original:source.Tab.Original",cost);
        Assert.Contains("oldSeries!.AdvanceOwn(advanced.Original,financialRead!.Writes,financialRead.Operands,source.Session)",cost);
        Assert.Contains("!readback.Source.ViewCurrent()",cost);
        Assert.Contains("!ReferenceEquals(readback.Parent.Original.Graph,_scopedEstimateFinancial?.Original.Graph)",cost);
        Assert.Contains("financial_root_cross_cost_prepared_exact",parent);
        Assert.Contains("PrepareAddressedCostRead(capturedCost,companySparse,enabled,ct,financialRead:verified)",parent);
        Assert.Contains("!TryPublishAddressedCostReadback(scopedInsert,FocusOwnerCurrent)",nav);
        Assert.Contains("!PassiveFinancialCovered(_visibleEstimateMode)",nav);
    }
}
