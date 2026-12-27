namespace GmcSmeta.Core.Tests;

public sealed class CostCurrentSummaryQuantitySourceTests
{
    [Fact]
    public void NewerSummaryQuantityUsesOnlyExactMountedRoleAndSelectedWriter()
    {
        var native=AppResourceSource.ReadSource("EstimateView.CostSummary.FinancialRoot.cs");
        var offer=native.Split("private CostCurrentSummaryQuantityRole? CostCurrentSummaryQuantity(")[1]
            .Split("// One ordinary physical row")[0];
        foreach(var guard in new[]{"column!=\"qty\"","!ScopedSummaryInputReady(estimate)","_scopedConfirmedReadback is not null",
            "_inputReadback is not null","_financialRootPassive is not null","_summarySalePreviewOwner is not null",
            "_summaryMoneyDrafts.Count!=0","_summaryPaintedGroups.Count!=0","HasKids:false,IsFact:false",
            "identity.HasChildren(id)","CostCurrentPriceOwner(cost,cursor,_scopedCursor,_summaryFeedObserved",
            "NativeProcurementId:>0,Fact:false,FactPrice:null","NativeComponents:{Complete:true,Count:0}",
            "!ReferenceEquals(operand,proved)","!series.CanReserve(cost.Original,id,\"qty\")",
            "operand.ProcurementId!=native.NativeProcurementId","operand.Fact.Value is not null",
            "operand.Quantity?.MatchesNative(raw.Qty)!=true","!costs.MatchesBefore(\"cost_price\",operand.Fact)",
            "SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,\"qty\").Value is not null"})
            Assert.Contains(guard,offer);
        var app=AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("if (CostCurrentSummaryQuantity(row,column,estimate) is not null) return true;",app);
        Assert.Contains("CostCurrentQuantity=currentQuantity",app);
        Assert.Contains("!currentQuantity.Matches(CostCurrentSummaryQuantity(row,column,quantityEstimate))",app);
        Assert.Contains("!opened.Matches(CostCurrentSummaryQuantity(edit.Row,edit.Field,document))",app);
        Assert.Contains("!ReferenceEquals(opened.Native,row)",app);
        var submit=app.Split("private async Task SubmitScopedSummarySinglePriceAsync(")[1]
            .Split("private static string? SummaryInlineText(")[0];
        Assert.Contains("quantity is not null ? \"qty\"",submit);
        Assert.Contains("if(selected is not {} exact || basis is null",submit);
        Assert.Contains("ProjectSummaryRootMoney(edit.Row,quantity.Native,quantity.Data,exact.Ticket.Change,Current",submit);
        Assert.Contains("OwnsCommand(graph,basis.Original,exact.Ticket.Position,\"qty\",exact.Ticket)",submit);
        Assert.Contains("quantityPaint.Begin() ?? throw",submit);
        Assert.Contains("quantityPaint.Prepared?.Invoke(prepared)",submit);
        Assert.Contains("FinancialRoots!.Prepare(basis.Original,exact.Ticket,Guid.NewGuid(),session)",submit);
        Assert.Contains("await SubmitScopedCellAsync(prepared",submit);
        Assert.DoesNotContain("QueueFinancialRoot(",submit);
        var paint=AppResourceSource.ReadSource("EstimateView.AddressedPurchaseCostTabs.cs");
        Assert.Contains("BeginCostTabIdentityPreview(row,\"qty\",shown.QtyRaw,new(()=>shown))",paint);
        var aggregate=AppResourceSource.ReadSource("EstimateView.CostSummary.Aggregates.cs");
        Assert.Contains("summaryCursor.IsCompletedContinuationOf(owner) && summaryCursor.Version == owner!.Version",aggregate);
        Assert.Contains("var projectContract = !stableDocument && SameContractBasis()",aggregate);
    }
}
