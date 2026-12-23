using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsArticleSeriesReadbackTests
{
    [Theory]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    [InlineData(7, true)]
    public void EveryDistinctAcknowledgedArticleNeedsItsOwnNativePostimage(int size, bool reverse)
    {
        SqlTotalsArticle[] order = [SqlTotalsArticle.PnrCost, SqlTotalsArticle.TransportAmount, SqlTotalsArticle.PnrAmount,
            SqlTotalsArticle.OtherCost, SqlTotalsArticle.ConsumablesCost, SqlTotalsArticle.TransportCost, SqlTotalsArticle.ReserveCost];
        var articles = order[..size];
        if (reverse) Array.Reverse(articles);
        var f = OwnTotalsBothClientReadbackTests.Publish(reverse, "sum", size);
        var writes = articles.Select((a,i) => f.Write(a, i == 0 ? null : i == 1 ? 0m : 50.015006m + i)).ToArray();
        var events = writes.Select((w,i) => f.Event(w,11+i)).ToArray();
        var fullWindow = f.Window(events);
        var batch = writes[0];
        var values = (SqlWriteValue[])f.Before.Clone();
        for (var i = 0; i < size; i++)
        {
            if (i != 0)
            {
                Assert.Null(batch.ProvenField(fullWindow)); // no prefix can publish the full grid
                var w = writes[i];
                Assert.Null(batch.PairWith(w with { Result = new(SqlWriteExecutionState.Unconfirmed) }));
                Assert.Null(batch.PairWith(w with { Result = new(SqlWriteExecutionState.ConfirmedApplied, w.Result.Receipt, alreadyRecorded:true) }));
                Assert.Null(batch.PairWith(w with { Before = f.Capture(f.Before) }));
                batch = Assert.IsType<SqlServerCostTotals.OwnExpense>(batch.PairWith(w));
            }
            values[(int)articles[i]] = writes[i].Command.Intent.Changes[0].Desired;
        }
        var first = SqlTotalsArticlePolicy.Column(articles[0]);
        Assert.Equal(size,batch.ReceiptCount);
        Assert.Equal(first,batch.ProvenField(fullWindow));
        var projected = Assert.IsType<CostTotalsData>(batch.Project(first,f.Capture(values),out var document));
        var expected = f.Full(values);
        Assert.Equal(expected.Document,document);
        Assert.True(expected.Grid.SameTotals(projected));
        Assert.Equal(expected.Grid.ArticleSubtotals(),projected.ArticleSubtotals());
        Assert.Same(f.Grid.Lines[0],projected.Lines[0]); // materials
        Assert.Same(f.Grid.Lines[1],projected.Lines[1]); // SMR
        foreach (var a in SqlTotalsArticlePolicy.Articles)
        {
            var drift = values.ToArray();
            drift[(int)a] = values[(int)a].Value is double d ? SqlWriteValue.From(Math.BitIncrement(d)) : SqlWriteValue.From(0d);
            Assert.Null(batch.Project(first,f.Capture(drift))); // even NULL vs 0 or a single native bit
        }
        Assert.Null(batch.Project(first,f.Capture(values,locked:true)));
        Assert.Null(batch.PairWith(f.Write(articles[0],88m)));
        var withSmr = Assert.IsType<SqlServerCostTotals.OwnExpense>(batch.PairWith(f.Write(SqlTotalsArticle.SmrAmount,88m)));
        Assert.Null(withSmr.ProvenField(fullWindow)); // missing the SMR receipt
        Assert.Null(batch.ProvenField(fullWindow with { HistoryLost = true }));
        Assert.Null(batch.ProvenField(f.Window(events[..^1])));
        var wrong = events.ToArray(); wrong[1] = f.Event(f.Write(articles[1],81m),12);
        Assert.Null(batch.ProvenField(f.Window(wrong)));
        (wrong[0],wrong[1]) = (events[1],events[0]);
        Assert.Null(batch.ProvenField(f.Window(wrong)));
        foreach (var w in writes)
            Assert.Equal(w.Command.Intent.Changes[0].Desired,Assert.Single(w.Command.CreateInverse(f.Session,w.Result,Guid.NewGuid()).Intent.Changes).Expected);
    }
}
