using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsArticleInverseTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.TransportAmount,false)]
    [InlineData(SqlTotalsArticle.PnrAmount,true)]
    [InlineData(SqlTotalsArticle.PnrCost,false)]
    [InlineData(SqlTotalsArticle.TransportCost,true)]
    [InlineData(SqlTotalsArticle.ConsumablesCost,false)]
    [InlineData(SqlTotalsArticle.OtherCost,true)]
    [InlineData(SqlTotalsArticle.ReserveCost,false)]
    [InlineData(SqlTotalsArticle.SmrAmount,true)]
    [InlineData(SqlTotalsArticle.SmrAmount,false)]
    public void OwnUndoThenRedoKeepsPositionsAndRepricesCanonicalHeaderAndGrid(SqlTotalsArticle field,bool vatTop) =>
        VerifyInverse(field,vatTop,"sum");

    [Theory]
    [InlineData(SqlTotalsArticle.TransportAmount,true)]
    [InlineData(SqlTotalsArticle.PnrAmount,false)]
    [InlineData(SqlTotalsArticle.PnrCost,false)]
    [InlineData(SqlTotalsArticle.TransportCost,true)]
    [InlineData(SqlTotalsArticle.ConsumablesCost,false)]
    [InlineData(SqlTotalsArticle.OtherCost,true)]
    [InlineData(SqlTotalsArticle.ReserveCost,false)]
    public void RubleHistoryInPercentModeKeepsTheMaterialDerivedSmr(SqlTotalsArticle field,bool vatTop) =>
        VerifyInverse(field,vatTop,"percent");

    private static void VerifyInverse(SqlTotalsArticle field,bool vatTop,string mode)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,mode,1);
        var step=f.Write(field,null);
        var values=f.Before.ToArray();
        values[(int)field]=step.Command.Intent.Changes[0].Desired;
        var (header,grid)=f.Full(values);
        var row=new EstimateRow(RowKind.Position,1,1,25,false,"1","position","pcs",1m,25m,25m,17.25m,false,"");
        var parent=new EstimateDocument(10,"КП","КП","","",header.Form,header.VatRate,vatTop,false,"",1,header.Positions,[row],[row],header)
            { SmrMode=mode,SmrPercent=Money.FromDouble((double)values[(int)SqlTotalsArticle.SmrPercent].Value!),
                RoundRows=vatTop,Statistics=new(header.Materials,header.Smr,0m) };
        var floor=f.End;
        for(var direction=0;direction<2;direction++)
        {
            var inverse=step.Command.CreateInverse(f.Session,step.Result,Guid.NewGuid());
            var change=Assert.Single(inverse.Intent.Changes);
            Assert.Equal(values[(int)field],change.Expected);
            var own=new SqlWriteReceipt(inverse.Intent,[new(change.Target,change.Expected,change.Desired)]);
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
            var evidence=new SqlServerCostTotals.OwnExpense(grid,f.Capture(values),floor,step.Kinds,inverse,result,f.Session) { Document=header };
            var basis=new SqlServerCostTotals.ParentBasis(parent,floor,inverse.FixtureNonce!,[(inverse,own)]);
            var next=new SqlWriteFeedCursor(floor.ProtocolEpoch,floor.Version+1,floor.TrackingStartVersion,floor.JournalTableObjectId);
            var evt=f.Event(evidence,next.Version);
            var cp=new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,evidence.Kinds,false,false) {Window=new(next,[evt])};
            var after=values.ToArray(); after[(int)field]=change.Desired;
            int reads=0;
            SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(after); }
            Assert.Null((evidence with {Result=new(SqlWriteExecutionState.ConfirmedApplied,own,alreadyRecorded:true)}).ProjectPublication(cp,Fresh,basis));
            Assert.Null(evidence.ProjectPublication(cp with {HistoryLost=true},Fresh,basis));
            Assert.Null(evidence.ProjectPublication(cp with {Window=new(next,[f.Event(step,next.Version)])},Fresh,basis));
            Assert.Null(evidence.ProjectPublication(cp,Fresh,basis with {Floor=next}));
            Assert.Null(evidence.ProjectPublication(cp,Fresh,basis with {Document=parent with {MoneyFromStages=true}}));
            Assert.Null(evidence.ProjectPublication(cp,Fresh,basis with {Document=parent with {Locked=true}}));
            Assert.Null(evidence.ProjectPublication(cp,Fresh,basis with {Document=parent with {SmrMode=mode=="sum"?"percent":"sum"}}));
            if (mode=="percent")
            {
                Assert.False(grid.SmrEditable);
                Assert.Equal(Totals.PercentSmr(header.Materials,parent.SmrPercent),header.Smr);
                Assert.NotEqual(Money.FromDouble((double)values[(int)SqlTotalsArticle.SmrAmount].Value!),header.Smr);
                Assert.Null(evidence.ProjectPublication(cp,Fresh,basis with {Document=parent with {SmrPercent=parent.SmrPercent+1m}}));
                Assert.Null((evidence with {Data=grid with {SmrEditable=true}}).ProjectPublication(cp,Fresh,basis));
            }
            Assert.Equal(0,reads);
            var stale=after.ToArray(); stale[(int)field]=SqlWriteValue.From(change.Desired.Value is double d?Math.BitIncrement(d):0d);
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(stale),basis));
            foreach (var retained in new[]{SqlTotalsArticle.SmrPercent,SqlTotalsArticle.SmrAmount}.Where(a=>a!=field))
            {
                var drift=after.ToArray();var raw=(double)drift[(int)retained].Value!;
                drift[(int)retained]=SqlWriteValue.From(Math.BitIncrement(raw));
                Assert.True(f.Full(after).Grid.SameTotals(f.Full(drift).Grid)); // same display is not a native match
                Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(drift),basis));
            }
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(after,locked:true),basis));
            var projected=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(cp,Fresh,basis));
            Assert.Equal(1,reads);
            var expected=f.Full(after);
            Assert.Equal(expected.Document,projected.Document);
            Assert.True(expected.Grid.SameTotals(projected.Totals));
            Assert.Equal(expected.Grid.ArticleSubtotals(),projected.Totals.ArticleSubtotals());
            Assert.Same(parent.Rows,projected.Parent!.Rows);Assert.Same(parent.PositionsInOrder,projected.Parent.PositionsInOrder);
            Assert.Equal(expected.Document.Smr,projected.Parent.Statistics.Smr);
            if (!SqlTotalsArticlePolicy.IsClient(field))
            {
                Assert.Same(parent,projected.Parent);
                Assert.Same(header,projected.Document);
                Assert.NotEqual(grid.ArticleSubtotals().Cost,projected.Totals.ArticleSubtotals().Cost);
                Assert.Equal(grid.Total,projected.Totals.Total);
            }
            parent=projected.Parent;header=projected.Document!;grid=projected.Totals;floor=next;values=after;step=evidence;
        }
    }

    [Fact]
    public void OnlyVisibleOwnedSingleInverseJoinsExistingExpenseRead()
    {
        var view=AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var read=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        var load=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("!TotalsTransportHistoryPublished(step)",view);
        Assert.Contains("PlainTotalsCell(change.Field) is { } cell && PlainTotalsArticle(cell.Key, cell.Column) is not null",view);
        Assert.Contains("!SqlTotalsArticlePolicy.DirectFifoMode(parent.SmrMode)",view);
        Assert.Contains("!native.SmrMode.MatchesNative(parent.SmrMode)",view);
        Assert.Contains("own.CanRetainParent(input.Parent,input.Floor",view);
        Assert.Contains("prior.Target!=next.Target",view);
        Assert.Contains("!article.CanReadOwnArticle(next.Target.Field) || !article.MatchesOwnReadbackOwner(native)",view);
        Assert.Contains("native.LegalOwner?.CompanyId!=_doc.CompanyId",view);
        Assert.Contains("!SqlTotalsArticleCommand.CompanyClientReadback(native) || !read.HasOwnHeaderBasis(_scopedReadNonce)",view);
        Assert.Contains("!prior.After.Equals(next.Expected) || !prior.Before.Equals(next.Desired)",view);
        Assert.Contains("!ReferenceEquals(read.Original,_scopedTotalsGridOriginal)",view);
        Assert.Contains("result.AlreadyRecorded || !SqlWriteReceipt.IsConfirmed",view);
        Assert.Contains("input.Visit==_totalsFeedVisit && input.Load==_totalsLoadVersion",view);
        Assert.Contains("ReferenceEquals(accepted.Receipt,inverse.Evidence.Result.Receipt)",read);
        Assert.Contains("TotalsInverseVisitCurrent(inverse.Input)",read);
        Assert.Contains("SqlServerCostTotals.TryReadOwnArticle(conn, tx, _contractId, expense, checkpoint, ct,",load);
    }
}
