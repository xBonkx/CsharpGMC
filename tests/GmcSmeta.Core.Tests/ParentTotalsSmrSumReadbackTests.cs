using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsSmrSumReadbackTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void SingleDirectSumReplacesGridParentAndStatisticFromTheSameNativeHeader(bool vatTop, bool clear)
    {
        const SqlTotalsArticle a = SqlTotalsArticle.SmrAmount;
        var f = OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",1);
        var e = f.Write(a, clear ? null : 92.123875m);
        var before = e.Document!;
        var pos = new EstimateRow(RowKind.Position,1,1,2,false,"1","position","pcs",1m,25m,25m,17.25m,false,"");
        var parent = new EstimateDocument(before.Id,"КП","КП","","",before.Form,before.VatRate,vatTop,false,"",
            1,before.Positions,[pos],[pos],before)
        {
            SmrMode = "sum", RoundRows = vatTop, SmrPercent = 4.015m, DeclaredTotal = before.Total,
            Statistics = new(before.Materials,before.Smr,0m), NativeSectionOrders = new Dictionary<int,int?> { [1] = 4 }
        };
        var receipt = e.Result.Receipt!;
        var basis = new SqlServerCostTotals.ParentBasis(parent,e.Published,e.Command.FixtureNonce!,[(e.Command,receipt)]);
        var notice = f.Event(e,11); var window = f.Window(notice);
        var after = f.Before.ToArray(); after[(int)a] = e.Command.Intent.Changes[0].Desired;
        int reads = 0;
        SqlTotalsArticleOriginal Row() { reads++; return f.Capture(after); }
        var result = Assert.IsType<SqlServerCostTotals.OwnedTotals>(e.ProjectPublication(window,Row,basis));
        var projected = Assert.IsType<EstimateDocument>(result.Parent);
        var expected = f.Full(after);
        Assert.Equal(1,reads);
        Assert.Equal(expected.Document,projected.Totals);
        Assert.Same(result.Document,projected.Totals);
        Assert.True(expected.Grid.SameTotals(result.Totals));
        Assert.Equal(expected.Grid.ArticleSubtotals(),result.Totals.ArticleSubtotals());
        Assert.Equal(parent with { Totals = expected.Document, Statistics = parent.Statistics with { Smr = expected.Document.Smr } },projected);
        Assert.Same(parent.Rows,projected.Rows);
        Assert.Same(parent.PositionsInOrder,projected.PositionsInOrder);
        Assert.Same(parent.NativeSectionOrders,projected.NativeSectionOrders);
        Assert.Equal(f.Grid.Lines[1].Cost,result.Totals.Lines[1].Cost);
        for (var i = 0; i < f.Grid.Lines.Count; i++)
            if (i != 1) Assert.Same(f.Grid.Lines[i],result.Totals.Lines[i]);
        Assert.Equal(EstimateSourceCheck.Compare(null,parent.DeclaredTotal,expected.Document),projected.SourceCheck);
        Assert.Equal(receipt.Changes[0].After,Assert.Single(e.Command.CreateInverse(f.Session,e.Result,Guid.NewGuid()).Intent.Changes).Expected);

        Assert.Null(e.ProjectPublication(window with { HistoryLost = true },Row,basis));
        Assert.Null(e.ProjectPublication(f.Window(f.Event(f.Write(a,9m),11)),Row,basis));
        Assert.Null(e.ProjectPublication(window,Row,basis with { Document = parent with { Locked = true } }));
        Assert.Null(e.ProjectPublication(window,Row,basis with { Document = parent with { SmrMode = "pos" } }));
        Assert.Null((e with { Data = e.Data with { SmrEditable = false } }).ProjectPublication(window,Row,basis));
        Assert.Null((e with { Result = new(SqlWriteExecutionState.Unconfirmed) }).ProjectPublication(window,Row,basis));
        Assert.Null((e with { Result = new(SqlWriteExecutionState.ConfirmedApplied,receipt,alreadyRecorded:true) }).ProjectPublication(window,Row,basis));
        Assert.Equal(1,reads);
        Assert.Null(e.ProjectPublication(window,() => f.Capture(after,locked:true),basis));
        var drift = after.ToArray(); drift[(int)a] = clear ? SqlWriteValue.From(0d) : SqlWriteValue.From(Math.BitIncrement((double)after[(int)a].Value!));
        Assert.Null(e.ProjectPublication(window,() => f.Capture(drift),basis));
        drift = after.ToArray(); drift[(int)SqlTotalsArticle.SmrPercent] = SqlWriteValue.From(19d);
        Assert.Null(e.ProjectPublication(window,() => f.Capture(drift),basis));
        var other = f.Write(SqlTotalsArticle.PnrAmount,56m);
        Assert.NotNull(e.PairWith(other));
        Assert.NotNull(other.PairWith(e));
        Assert.Null(e.PairWith(f.Write(a,56m))); // no same-field predecessor
        Assert.False(f.Window(notice,f.Event(other,11)).Window!.ProvesCellWrites(e.Published,[receipt,other.Result.Receipt!],
            articles:[a, SqlTotalsArticle.PnrAmount]));
        foreach (var mode in new[] { "percent", "systems", "pos" })
            Assert.Throws<SqlWriteDependencyException>(() => OwnTotalsBothClientReadbackTests.Publish(vatTop,mode,1).Write(a,55m));
    }
}
