using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PositionSmrPriceDiscountPreviewTests
{
    private static readonly Guid Session=Guid.NewGuid();
    private const int Position=19;
    private static SqlFinancialGraphCommand Discount(SqlFinancialGraphOriginal basis,decimal percent=10,bool whole=true) =>
        SqlFinancialGraphCommand.CreateEstimatePriceDiscount(basis,percent,true,whole,Guid.NewGuid(),Session);
    private static SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PosModeProjectsUnitsAndUsesCalculatedSmrNotHiddenHeaderAcrossOwnUndoRedo(bool vatTop)
    {
        var (native,source)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos",vatTop:vatTop,name:"Монтаж труб",smr:999);
        var command=Discount(native,percent:25);
        Assert.Equal("pos",command.PriceDiscountSmrMode);
        var shown=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(command.PreviewEstimatePriceDiscount(source));
        Assert.Equal(93m,shown.Prices[Position]);Assert.Equal(3m,shown.WorkPrices[Position]);
        Assert.Equal(279m,shown.Money.Rows[0].Amount);Assert.Equal(279m,shown.Money.Rows[1].Amount);
        Assert.Equal(9m,shown.Money.Totals.Smr); Assert.Equal(291.50m,shown.Money.Totals.Net);
        Assert.Equal(vatTop ? 58.30m : 291.50m*20m/120m,shown.Money.Totals.Vat);
        Assert.Equal(vatTop ? 349.80m : 291.50m,shown.Money.Totals.Total);
        Assert.Equal(9m,shown.Money.Statistics.Smr);Assert.Equal(0m,shown.Money.Statistics.WorkRows);
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="smr_amount" && c.Desired.MatchesNative(749.25d));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var receipt=Confirm(command); Assert.False(command.MatchesReadback(native));Assert.True(command.MatchesReadback(command.Advance(Session,receipt)));
        var undo=command.CreateInverse(Session,receipt,Guid.NewGuid());
        var before=Assert.IsType<SqlFinancialGraphCommand.DiscountPriceDisplay>(undo.PreviewEstimatePriceDiscount(shown.Money));
        Assert.Equal(source.Totals,before.Money.Totals);Assert.Equal(source.Statistics,before.Money.Statistics);
        Assert.Equal(4m,before.WorkPrices[Position]);Assert.Equal(123.45m,before.Prices[Position]);
        var redo=undo.CreateInverse(Session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(shown.Money.Totals,redo.PreviewEstimatePriceDiscount(before.Money)!.Money.Totals);
    }

    [Fact]
    public void WorkOnlyChangeLeavesMaterialsAndPriceTokensAlone()
    {
        var (native,source)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos",sale:.01d);
        var shown=Discount(native,1m,false).PreviewEstimatePriceDiscount(source)!;
        Assert.Empty(shown.Prices);Assert.Equal(3.96m,shown.WorkPrices[Position]);
        Assert.Equal(11.88m,shown.Money.Totals.Smr); Assert.Equal(source.Totals.Materials,shown.Money.Totals.Materials);
    }

    [Fact]
    public void RoundsAggregateWorkOnceAcrossTwoHalfUnits()
    {
        var (native,source)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos",sale:10d);
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Position,Position,"qty")]=SqlWriteValue.From(.5d);
        cells[new(SqlWriteEntity.Position,Position,"work_price")]=SqlWriteValue.From(1.02d);
        foreach (var (key,value) in cells.Where(c=>c.Key.Entity==SqlWriteEntity.Position).ToArray())
            cells.Add(new(key.Entity,Position+1,key.Field),value);
        var a=source.Rows[1] with {Qty=.5m,WorkPrice=1.02m,Amount=5m};
        var b=a with {Id=Position+1,SortKey=2};
        var rows=new[]{source.Rows[0],a,b};
        var orders=source.NativePositionOrders!.ToDictionary(p=>p.Key,p=>p.Value);
        orders[b.Id]=(a.SystemId,null,1,null,false);
        source=EstimateDeletePreview.Calculate(source with {NativePositionOrders=orders},rows,true);
        source=source with {Statistics=EstimateReader.Statistics(source.Totals)};
        var command=Discount(native with {Graph=new(native.Identity.ContractId,cells)},50m,false);
        var shown=command.PreviewEstimatePriceDiscount(source)!;
        Assert.Equal(.51m,shown.Money.Totals.Smr);Assert.All(shown.WorkPrices.Values,v=>Assert.Equal(.51m,v));
        Assert.Equal(5m,shown.Money.Rows[0].Amount);
    }

    [Theory]
    [InlineData("work_price",4.01d)]
    [InlineData("work_price",null)]
    [InlineData("formulas","{\"work_price\":\"=2+2\"}")]
    [InlineData("stage_src",13L)]
    public void MismatchedWorkNullFormulaOrStageFallsBack(string field,object? value)
    {
        var (native,source)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos");
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Position,Position,field)]=SqlWriteValue.From(value);
        Assert.Null(Discount(native with {Graph=new(native.Identity.ContractId,cells)}).PreviewEstimatePriceDiscount(source));
    }

    [Fact]
    public void LinkedAndStaleOrPartialSourceNeverGetsOverlay()
    {
        var (native,source)=FixedSmrPriceDiscountPreviewTests.Basis(mode:"pos");
        var command=Discount(native);
        foreach(var bad in new[]{source with {Locked=true},source with {SmrMode="sum"},source with {NativePositionOrders=null},
            source with {Totals=source.Totals with {Smr=34m}}, source with {MoneyFromStages=true}})
            Assert.Null(command.PreviewEstimatePriceDiscount(bad));
        var cells=native.Graph.Cells.ToDictionary(c=>c.Key,c=>c.Value);
        cells[new(SqlWriteEntity.Act,8,"signed")]=SqlWriteValue.From(true);
        Assert.Null(Discount(native with {Graph=new(native.Identity.ContractId,cells)}).PreviewEstimatePriceDiscount(source));
    }

    [Fact]
    public void RecycledRowSettlesBothCellTokensIncludingWorkOnlyDisplay()
    {
        var app=AppResourceSource.ReadSource("EstimateView.PriceDiscountPreview.cs");
        Assert.Contains("""row.BeginNumericPreview("work_price", Display(value), value)""",app);
        Assert.Contains("NotifyPendingCellOutcome(sale, outcome)",app);
        Assert.Contains("NotifyPendingCellOutcome(work, outcome)",app);
        Assert.Contains("tokens.Remove(e.Row, out var old)",app);
        Assert.Contains("NotifyPendingCellOutcome(old.Settle, PendingCellOutcome.Rejected)",app);
    }
}
