namespace GmcSmeta.Core.Tests;

public sealed class CostCurrentMaterialsQuantitySourceTests
{
    [Fact]
    public void NewerMaterialsQuantityUsesOnlyExactMountedRoleAndSelectedWriter()
    {
        var roots=AppResourceSource.ReadSource("EstimateView.FinancialRoots.cs");
        var common=roots.Split("private FinancialReservation? CaptureCostCurrentPriceTicket(")[1]
            .Split("private bool FinancialRootBasisCurrent(")[0];
        Assert.Contains("SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,\"qty\").Value is not null",common);
        Assert.Contains("!ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas)",common);
        Assert.Contains("!ScopedEstimateReady(document) || _scopedWritePending",common);
        var native=AppResourceSource.ReadSource("EstimateView.Materials.FinancialRoot.cs");
        var offer=native.Split("private CostCurrentMaterialsQuantityRole? CostCurrentMaterialsQuantity(")[1]
            .Split("// One ordinary physical root")[0];
        foreach(var guard in new[]{"field!=\"qty\"","!ScopedEstimateReady(document)","_scopedConfirmedReadback is not null",
            "_inputReadback is not null","_financialRootPassive is not null","_materialsSalePreviews.Count!=0",
            "HasChildren:false,HasFact:false","Fact:null,NativeProcurementId:>0",
            "!ReferenceEquals(data,_materialsKpPublished)","!ReferenceEquals(source,shown)",
            "CostCurrentPriceOwner(cost,cursor,_scopedCursor,_materialsFeedObserved",
            "!ReferenceEquals(markup.Cursor,cursor)","!ReferenceEquals(operand,native)",
            "!series.CanReserve(cost.Original,source.Id,field)","operand.ProcurementId!=source.NativeProcurementId",
            "operand.Fact.Value is not null","source.NativeReadValues?.MatchesSaleBefore(\"qty\",raw)!=true",
            "SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,\"qty\").Value is not null",
            "!MatchesScopedMaterialsMarkup(source.Id,markup)"})
            Assert.Contains(guard,offer);
        var app=AppResourceSource.ReadSource("EstimateView.Materials.cs");
        Assert.Contains("if (inline && CostCurrentMaterialsQuantity(row,field,cursor) is not null)",app);
        Assert.Contains("CostCurrentQuantity = CostCurrentMaterialsQuantity(scopedRow,field,cursor)",app);
        Assert.Contains("!currentQuantity.Matches(CostCurrentMaterialsQuantity(row,field,editor.Cursor))",app);
        Assert.Contains("!opened.Matches(CostCurrentMaterialsQuantity(editor.Row,editor.Field,editor.Cursor))",app);
        var submit=app.Split("private async Task SubmitScopedMaterialsFinancialPriceAsync(")[1]
            .Split("// One admission/target planner")[0];
        Assert.Contains("if(quantity is not null && selected is null)",submit);
        Assert.Contains("ProjectFinancialRootMaterialMoney([exact.Ticket.Change],\"qty\",source,row)",submit);
        Assert.Contains("BeginMaterialsCellDisplay(editor,paint.QtyText,MaterialDisplayCell.Quantity,paint)",submit);
        Assert.Contains("BeginCostTabIdentityPreview(row,\"qty\",paint.QtyText)",submit);
        Assert.Contains("pricePreview=outcome=>{qty(outcome);money(outcome);}",submit);
        Assert.Contains("OwnsReservation(exact.Cost.Original,exact.Ticket,null)",submit);
        Assert.Contains("FinancialRoots!.Prepare(exact.Cost.Original,exact.Ticket,Guid.NewGuid(),session)",submit);
        Assert.Contains("await SubmitScopedCellAsync(prepared",submit);
        Assert.DoesNotContain("QueueCompanyRow(",submit);
        var aggregate=AppResourceSource.ReadSource("EstimateView.Materials.Aggregates.cs");
        Assert.Contains("owner is not null && cursor.IsCompletedContinuationOf(owner) && cursor.Version == owner.Version",aggregate);
        Assert.Contains("&& SameContractBasis() && batches.All",aggregate);
    }
}
