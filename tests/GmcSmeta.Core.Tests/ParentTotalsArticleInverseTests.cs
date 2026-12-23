using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsArticleInverseTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.TransportAmount,false)]
    [InlineData(SqlTotalsArticle.PnrAmount,true)]
    public void OwnUndoThenRedoKeepsPositionsAndRepricesCanonicalHeaderAndGrid(SqlTotalsArticle field,bool vatTop)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",1);
        var step=f.Write(field,null);
        var values=f.Before.ToArray();
        values[(int)field]=step.Command.Intent.Changes[0].Desired;
        var (header,grid)=f.Full(values);
        var parent=new EstimateDocument(10,"КП","КП","","",header.Form,header.VatRate,vatTop,false,"",1,header.Positions,[],[],header)
            { SmrMode="sum",RoundRows=vatTop,Statistics=new(header.Materials,header.Smr,0m) };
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
            Assert.Equal(0,reads);
            var stale=after.ToArray(); stale[(int)field]=SqlWriteValue.From(change.Desired.Value is double d?Math.BitIncrement(d):0d);
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(stale),basis));
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(after,locked:true),basis));
            var projected=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(cp,Fresh,basis));
            Assert.Equal(1,reads);
            var expected=f.Full(after);
            Assert.Equal(expected.Document,projected.Document);
            Assert.True(expected.Grid.SameTotals(projected.Totals));
            Assert.Same(parent.Rows,projected.Parent!.Rows);Assert.Same(parent.PositionsInOrder,projected.Parent.PositionsInOrder);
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
        Assert.Contains("prior.Target.Field is not (\"pnr_amount\" or \"transport_amount\")",view);
        Assert.Contains("!prior.After.Equals(next.Expected) || !prior.Before.Equals(next.Desired)",view);
        Assert.Contains("!ReferenceEquals(read.Original,_scopedTotalsGridOriginal)",view);
        Assert.Contains("result.AlreadyRecorded || !SqlWriteReceipt.IsConfirmed",view);
        Assert.Contains("input.Visit==_totalsFeedVisit && input.Load==_totalsLoadVersion",view);
        Assert.Contains("ReferenceEquals(accepted.Receipt,inverse.Evidence.Result.Receipt)",read);
        Assert.Contains("TotalsInverseVisitCurrent(inverse.Input)",read);
        Assert.Contains("SqlServerCostTotals.TryReadOwnArticle(conn, tx, _contractId, expense, checkpoint, ct,",load);
    }
}
