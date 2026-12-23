using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class WorkOnlySmrHandoffTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheContractWorkChangesAcrossTheWarmTabsAndOwnUndoRedo(bool vatTop)
    {
        var (native,doc)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos",sale:.01d,vatTop:vatTop);
        var session=Guid.NewGuid();
        var graph=SqlFinancialGraphCommand.CreateEstimatePriceDiscount(native,1m,true,false,Guid.NewGuid(),session);
        var before=Assert.Single(doc.PositionsInOrder);
        var material=new CostMaterialsPosition(before.Id,before.SystemId,null,before.Name,before.Unit,
            before.Qty,before.Price,before.PurchasePrice,null,"","","",false);
        var materials=new CostMaterialsData([], [material],doc.Totals.Transport,null,false);
        var retail=SqlServerCostSummary.FinalizeRow(new CostSummaryRow(before.Id,before.SystemId,before.Name,before.Unit,
            before.Qty,"",0,0,0,0,true,false,true,false,null,before.Price,null,17m,false,null,false,false),roundClientRows:true);
        var summary=new CostSummaryData([], [retail],[],[],doc.Totals.Smr) {DocumentTotals=doc.Totals,RoundClientRows=true};
        var prepared=CostSummaryAmounts.PrepareSnapshot(summary);
        var after=Apply(graph,doc,summary,11.88m);
        Assert.Throws<InvalidOperationException>(()=>graph.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var undo=graph.CreateInverse(session,Receipt(graph),Guid.NewGuid());
        var restored=Apply(undo,after.Document,after.Summary,doc.Totals.Smr);
        Assert.Equal(doc.Totals,restored.Document.Totals);
        var redo=undo.CreateInverse(session,Receipt(undo),Guid.NewGuid());
        Assert.Equal(after.Document.Totals,Apply(redo,restored.Document,restored.Summary,11.88m).Document.Totals);

        (EstimateDocument Document,CostSummaryData Summary) Apply(SqlFinancialGraphCommand command,
            EstimateDocument basis,CostSummaryData source,decimal smr)
        {
            var display=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(command.PreviewEstimatePriceDiscount(basis));
            Assert.Empty(display.Prices); Assert.Equal(before.Id,AcceptedMoneyImage.DiscountAnchor(display));
            Assert.Single(display.WorkPrices); Assert.Equal(smr,display.Money.Totals.Smr);
            var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(basis,command,display,default));
            Assert.True(delta.WorkUnitsOnly); Assert.Same(display.Money,delta.Document);
            // The core proof retains the exact rows; work-sale retail is not this SMR.
            Assert.Same(materials,delta.Materials(materials,default));
            var changed=Assert.IsType<CostSummaryData>(delta.Summary(source,default));
            Assert.Same(source.Rows,changed.Rows); Assert.Same(source.Extra,changed.Extra);
            Assert.Same(display.Money.Totals,changed.DocumentTotals); Assert.Equal(smr,changed.SmrContract);
            var totals=CostSummaryAmounts.TryUpdateSnapshot(CostSummaryAmounts.PrepareSnapshot(source),changed)!;
            Assert.Equal(smr,totals.Amounts.DocumentWorkSell); Assert.Equal(prepared.Amounts.WorkSell,totals.Amounts.WorkSell);
            Assert.Null(delta.Materials(materials with {Positions=[]},default));
            Assert.Null(delta.Summary(source with {Rows=[]},default));
            Assert.Null(delta.Summary(source with {Rows=[retail,retail]},default));
            Assert.Null(delta.Summary(source with {Rows=[retail with {Qty=retail.Qty+1m}]},default));
            Assert.Null(delta.Summary(source with {DocumentTotals=null},default));
            Assert.Null(AcceptedMoneyImage.FromSmrDiscount(basis with {},command,display,default));
            return (display.Money,changed);
        }
    }

    private static SqlWriteExecutionResult Receipt(SqlFinancialGraphCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
}
