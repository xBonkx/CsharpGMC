using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsExpenseSeriesReadbackTests
{
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void ParentNeedsEntireMatchingInternalFifoFloorAndNativeRow(int count, bool reverse)
    {
        SqlTotalsArticle[] costs = [SqlTotalsArticle.PnrCost, SqlTotalsArticle.TransportCost,
            SqlTotalsArticle.ConsumablesCost, SqlTotalsArticle.OtherCost, SqlTotalsArticle.ReserveCost];
        var selected = costs[..count];
        if (reverse) Array.Reverse(selected);
        var f = OwnTotalsBothClientReadbackTests.Publish(reverse, "sum", count);
        var writes = selected.Select((a,i) => f.Write(a, i == 0 ? null : i == 1 ? 0m : 65.00375m+i)).ToArray();
        var submitted = writes.Select(w => ((ISqlWriteAdapter)w.Command, w.Result.Receipt!)).ToArray();
        var first = writes[0];
        var header = first.Document!;
        var pos = new EstimateRow(RowKind.Position,1,1,2,false,"1","position","pcs",1m,25m,25m,17.25m,false,"");
        var parent = new EstimateDocument(header.Id,"","","","",header.Form,header.VatRate,f.Grid.VatTop,false,"",
            1,header.Positions,[pos],[pos],header) { RoundRows = true, SmrMode = "sum" };
        var floor = first.Published;
        var nonce = first.Command.FixtureNonce!;
        var batch = writes.Skip(1).Aggregate(first, (prev,next) => Assert.IsType<SqlServerCostTotals.OwnExpense>(prev.PairWith(next)));
        Assert.True(batch.CanRetainParent(parent,floor,nonce,submitted));
        Assert.False(batch.CanRetainParent(parent,floor,nonce,submitted[..^1]));
        Assert.False(batch.CanRetainParent(parent,floor,nonce,submitted.AsEnumerable().Reverse().ToArray()));
        var other = f.Write(selected[1],19m);
        var wrong = submitted.ToArray();
        wrong[1] = (other.Command,submitted[1].Item2);
        Assert.False(batch.CanRetainParent(parent,floor,nonce,wrong));
        wrong[1] = (submitted[1].Item1,other.Result.Receipt!);
        Assert.False(batch.CanRetainParent(parent,floor,nonce,wrong));
        Assert.False(batch.CanRetainParent(parent,f.End,nonce,submitted));
        Assert.False(batch.CanRetainParent(parent with { Locked = true },floor,nonce,submitted));
        Assert.False(batch.CanRetainParent(parent with { MoneyFromStages = true },floor,nonce,submitted));
        Assert.False(batch.CanRetainParent(parent with { Totals = header with { Total = header.Total+0.01m } },
            floor,nonce,submitted));
        var events = writes.Select((w,i) => f.Event(w,11+i)).ToArray();
        var window = f.Window(events);
        var field = SqlTotalsArticlePolicy.Column(selected[0]);
        Assert.Equal(field,batch.ProvenField(window));
        Assert.Null(batch.ProvenField(f.Window(events[..^1])));
        Assert.Null(batch.ProvenField(window with { HistoryLost = true }));
        Assert.Null(batch.ProvenField(f.Window([..events[..^1],f.Event(other,10+count)])));
        var after = f.Before.ToArray();
        for (var i = 0; i < count; i++) after[(int)selected[i]] = writes[i].Command.Intent.Changes[0].Desired;
        Assert.True(f.Full(after).Grid.SameTotals(batch.Project(field,f.Capture(after),out var retainedHeader)));
        Assert.Same(parent.Totals,retainedHeader);
        foreach (var a in SqlTotalsArticlePolicy.Articles)
        {
            var drift = after.ToArray();
            drift[(int)a] = after[(int)a].Value is double d ? SqlWriteValue.From(Math.BitIncrement(d)) : SqlWriteValue.From(0d);
            Assert.Null(batch.Project(field,f.Capture(drift)));
        }
        foreach (var client in new[] { SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount })
        {
            var sale = f.Write(client,900m);
            var mixed = Assert.IsType<SqlServerCostTotals.OwnExpense>(batch.PairWith(sale));
            // A client reprice requires the real published parent statistics, not this incomplete synthetic model.
            Assert.False(mixed.CanRetainParent(parent,floor,nonce,[..submitted,(sale.Command,sale.Result.Receipt!)]));
        }
    }
}
