using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsClientSeriesReadbackTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(7, false)]
    [InlineData(7, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void RebuildsParentClientHeaderFromOneProvenRowAndNeverReplacesPositionOriginals(int count, bool vatTop)
    {
        SqlTotalsArticle[] order = [SqlTotalsArticle.PnrAmount,SqlTotalsArticle.OtherCost,SqlTotalsArticle.TransportAmount,
            SqlTotalsArticle.ReserveCost,SqlTotalsArticle.PnrCost,SqlTotalsArticle.TransportCost,SqlTotalsArticle.ConsumablesCost,SqlTotalsArticle.SmrAmount];
        if (vatTop) (order[0],order[2]) = (order[2],order[0]);
        var articles = order[..count];
        if (vatTop && count == 2) articles[1] = SqlTotalsArticle.PnrAmount;
        if (vatTop && count > 1) Array.Reverse(articles);
        var f = OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",count);
        var steps = articles.Select((a,i) => f.Write(a,i == 1 ? null : 195.125437m+i)).ToArray();
        var before = steps[0].Document!;
        var pos = new EstimateRow(RowKind.Position,1,1,2,false,"1","position","pcs",1m,25m,25m,17.25m,false,"");
        var parent = new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",
            1,before.Positions,[pos],[pos],before)
        {
            SmrMode = "sum", RoundRows = vatTop, DeclaredTotal = before.Total, KpPhase = "review",
            Statistics = new(before.Materials,before.Smr,0m),
            NativeSectionOrders = new Dictionary<int,int?> { [1] = 4 }
        };
        var first = steps[0];
        var basis = new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,
            steps.Select(w => ((ISqlWriteAdapter)w.Command,w.Result.Receipt!)).ToArray());
        var batch = steps.Skip(1).Aggregate(first,(b,w) => Assert.IsType<SqlServerCostTotals.OwnExpense>(b.PairWith(w)));
        var events = steps.Select((w,i) => f.Event(w,11+i)).ToArray(); var window = f.Window(events);
        var values = f.Before.ToArray();
        for (var i = 0; i < count; i++) values[(int)articles[i]] = steps[i].Command.Intent.Changes[0].Desired;
        var expected = f.Full(values);
        var reads = 0;
        SqlTotalsArticleOriginal Row() { reads++; return f.Capture(values); }
        var result = Assert.IsType<SqlServerCostTotals.OwnedTotals>(batch.ProjectPublication(window,Row,basis));
        var projected = Assert.IsType<EstimateDocument>(result.Parent);
        Assert.Equal(1,reads);
        Assert.NotSame(parent,projected);
        Assert.Same(result.Document,projected.Totals);
        Assert.Equal(expected.Document,projected.Totals);
        Assert.True(expected.Grid.SameTotals(result.Totals));
        Assert.Same(parent.Rows,projected.Rows);
        Assert.Same(parent.PositionsInOrder,projected.PositionsInOrder);
        Assert.Same(parent.NativeSectionOrders,projected.NativeSectionOrders);
        if (count < 8) Assert.Same(parent.Statistics,projected.Statistics);
        Assert.Equal(parent with { Totals = expected.Document, Statistics = parent.Statistics with { Smr = expected.Document.Smr } },projected);
        Assert.Equal(expected.Grid.ArticleSubtotals(),result.Totals.ArticleSubtotals());
        foreach (var w in steps) Assert.Equal(w.Command.Intent.Changes[0].Desired,
            Assert.Single(w.Command.CreateInverse(f.Session,w.Result,Guid.NewGuid()).Intent.Changes).Expected);
        Assert.True(parent.SourceCheck.Matches);
        Assert.Equal(EstimateSourceCheck.Compare(null,parent.DeclaredTotal,expected.Document),projected.SourceCheck);
        Assert.False(projected.SourceCheck.Matches);

        // A bad parent or foreign/partial feed is rejected before the native read.
        Assert.Null(batch.ProjectPublication(window with { HistoryLost = true },Row,basis));
        Assert.Null(batch.ProjectPublication(f.Window(events[..^1]),Row,basis));
        var foreign = f.Event(f.Write(articles[^1],45m),10+count);
        Assert.Null(batch.ProjectPublication(f.Window([..events[..^1],foreign]),Row,basis));
        Assert.Null(batch.ProjectPublication(window,Row,basis with { Floor = f.End }));
        Assert.Null(batch.ProjectPublication(window,Row,basis with { Document = parent with { Locked = true } }));
        Assert.Null(batch.ProjectPublication(window,Row,basis with { Document = projected }));
        Assert.Null(batch.ProjectPublication(window,Row,basis with { Writes = [..basis.Writes.SkipLast(1)] }));
        Assert.Equal(1,reads);
        // Any displaced write, including a one-bit difference in an untouched
        // scalar or a displayed-equivalent NULL/zero, precludes publishing rows.
        foreach (var a in SqlTotalsArticlePolicy.Articles)
        {
            var drift = values.ToArray();
            drift[(int)a] = values[(int)a].Value is double d ? SqlWriteValue.From(Math.BitIncrement(d)) : SqlWriteValue.From(0d);
            Assert.Null(batch.ProjectPublication(window,() => f.Capture(drift),basis));
        }
    }
}
