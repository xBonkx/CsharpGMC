using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PercentSmrPriceDiscountPreviewTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const int Position=19;

    private static (SqlFinancialGraphOriginal Native, EstimateDocument Source) Basis(bool vatTop=true,
        double price=123.45d, double percent=12.5d,string name="Монтаж труб")
    {
        var (native,doc)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"percent",name:name,vatTop:vatTop,sale:price,smr:999);
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Contract,doc.ContractId,"smr_percent")]=SqlWriteValue.From(percent);
        var read=EstimateDeletePreview.Calculate(doc with {SmrPercent=Money.FromDouble(percent)},doc.Rows,true);
        return (native with {Graph=new(doc.ContractId,cells)},read with {Statistics=EstimateReader.Statistics(read.Totals)});
    }

    private static SqlFinancialGraphCommand Discount(SqlFinancialGraphOriginal original,decimal percent=10,bool whole=true) =>
        SqlFinancialGraphCommand.CreateEstimatePriceDiscount(original,percent,true,whole,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PercentStaysUntouchedAsPreparedSalePricesDriveSmrVatAndOwnUndo(bool vatTop)
    {
        var (native,source)=Basis(vatTop);
        var cmd=Discount(native);
        Assert.Equal("percent",cmd.PriceDiscountSmrMode);
        Assert.Equal("price",Assert.Single(cmd.Intent.Changes).Target.Field);
        var display=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(cmd.PreviewEstimatePriceDiscount(source));
        Assert.Equal(111m,display.Prices[Position]);Assert.Empty(display.WorkPrices);
        Assert.Equal(4m,display.Money.PositionsInOrder[0].WorkPrice);
        Assert.Equal(333m,display.Money.Rows[0].Amount);Assert.Equal(333m,display.Money.Rows[1].Amount);
        Assert.Equal(12.5m,display.Money.SmrPercent);Assert.Equal(41.63m,display.Money.Totals.Smr);
        Assert.Equal(41.63m,display.Money.Statistics.Smr);Assert.Equal(0m,display.Money.Statistics.WorkRows);
        Assert.Equal(378.13m,display.Money.Totals.Net);
        Assert.Equal(vatTop ? 75.63m : 378.13m*20m/120m,display.Money.Totals.Vat);
        Assert.Equal(vatTop ? 453.76m : 378.13m,display.Money.Totals.Total);
        Assert.False(cmd.MatchesReadback(native));var applied=Confirm(cmd);
        Assert.True(cmd.MatchesReadback(cmd.Advance(Session,applied)));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var undo=cmd.CreateInverse(Session,applied,Guid.NewGuid());
        var restored=undo.PreviewEstimatePriceDiscount(display.Money)!.Money;
        Assert.Equal(source.Totals,restored.Totals);Assert.Equal(source.Statistics,restored.Statistics);
        Assert.Equal(source.SmrPercent,restored.SmrPercent);
        Assert.Equal(display.Money.Totals,undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid())
            .PreviewEstimatePriceDiscount(restored)!.Money.Totals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AcceptedPercentWriterBorrowsTheSamePricesSmrAndVatForBothWarmCostPages(bool vatTop)
    {
        var (native,doc)=Basis(vatTop:vatTop,name:"Фланец");
        var cmd=Discount(native);
        var display=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(cmd.PreviewEstimatePriceDiscount(doc));
        var delta=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromSmrDiscount(doc,cmd,display,default));
        var writer=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var cursor=new SqlWriteFeedCursor(native.Identity.ProtocolEpoch,80,7,48);
        HashSet<string> kinds=[writer.Intent.Kind];
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,false,false);
        Assert.True(delta.OwnsColdCheckpoint(writer,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint));
        Assert.False(delta.OwnsColdCheckpoint(writer,doc,native.FixtureNonce,Session,cursor,kinds,checkpoint with {HistoryLost=true}));
        Assert.Same(display.Money,delta.Document);
        var original=Assert.Single(doc.PositionsInOrder);
        var row=new CostMaterialsPosition(original.Id,original.SystemId,null,original.Name,original.Unit,
            original.Qty,original.Price,original.PurchasePrice,null,"","","",false);
        var materials=new CostMaterialsData([], [row],doc.Totals.Transport,null,false);
        var material=Assert.Single(delta.Materials(materials,default)!.Positions);
        Assert.Equal(display.Prices[original.Id],material.Price);
        Assert.Equal(333m,Money.Amount(material.Qty,material.Price));
        var sr=new CostSummaryRow(row.Id,row.SystemId,row.Name,row.Unit,row.Qty,"",0,original.Amount,0,0,
            true,false,true,true,null,row.Price,null,null,false,null,false,false);
        var summary=new CostSummaryData([], [sr],[],[],doc.Totals.Smr) {DocumentTotals=doc.Totals,RoundClientRows=true};
        var checkedSummary=Assert.IsType<CostSummaryData>(delta.Summary(summary,default));
        Assert.Equal(333m,checkedSummary.Rows.Single().MSell);
        Assert.Equal(41.63m,checkedSummary.SmrContract);
        Assert.Same(display.Money.Totals,checkedSummary.DocumentTotals);
        Assert.Equal(doc.Totals,summary.DocumentTotals);
        Assert.Equal(original.Price,materials.Positions.Single().Price);
        Assert.Null(delta.Materials(materials with {Positions=[row with { Price=row.Price+1 }]},default));
        Assert.Null(delta.Summary(summary with {DocumentTotals=null},default));
        Assert.Null(AcceptedMoneyImage.Create(doc,display.Money,[Discount(native,percent:20).Intent.Changes],default));
    }

    [Fact]
    public void SameRoundedSmrIsNotEvidenceForItsRate()
    {
        var (native,source)=Basis(price:.01d);
        // Both rates display zero SMR for these three cents; only the actual rate is admissible.
        var cmd=Discount(native);
        Assert.Equal(0m,source.Totals.Smr);
        Assert.NotNull(cmd.PreviewEstimatePriceDiscount(source));
        Assert.Null(cmd.PreviewEstimatePriceDiscount(source with {SmrPercent=12m}));
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells.Remove(new(SqlWriteEntity.Contract,source.ContractId,"smr_percent"));
        Assert.Null(Discount(native with {Graph=new(source.ContractId,cells)}).PreviewEstimatePriceDiscount(source));
    }

    [Fact]
    public void NoPaintForUnprovenRoundingLinkedOrChangedDocumentOrNoOp()
    {
        var (native,source)=Basis();
        var cmd=Discount(native);
        foreach(var bad in new[]{source with {RoundRows=false},source with {RoundRows=null},source with {Locked=true},
            source with {MoneyFromStages=true},source with {SmrMode="sum"},source with {Totals=source.Totals with {Total=0m}}})
            Assert.Null(cmd.PreviewEstimatePriceDiscount(bad));
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Act,8,"signed")]=SqlWriteValue.From(true);
        Assert.Null(Discount(native with {Graph=new(source.ContractId,cells)}).PreviewEstimatePriceDiscount(source));
        var (tiny,small)=Basis(price:.01d);
        Assert.Null(Discount(tiny,1m,false).PreviewEstimatePriceDiscount(small));
    }

    [Fact]
    public void PercentUsesTheExistingPostAdmissionDisplayAndOwnHistoryHook()
    {
        var submit=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("""estimate.SmrMode is "sum" or "pos" or "percent");""",submit);
        Assert.Contains("command.PriceDiscountSmrMode==estimate.SmrMode",submit);
        Assert.Contains("cellOutcome: display.Complete, displayAccepted: display.Begin",submit);
        var history=AppResourceSource.ReadSource("EstimateView.PriceDiscountPreview.cs");
        Assert.Contains("document.SmrMode!=discount.PriceDiscountSmrMode",history);
        Assert.Contains("discount.MatchesReadback(basis.Original)",history);
    }
}
