using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsPercentInverseTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 7)]
    public void OwnFooterPercentUndoRedoPublishesOneVerifiedHeaderToParentAndTotals(bool vatTop, int desired)
    {
        const SqlTotalsArticle field = SqlTotalsArticle.SmrPercent;
        var f = OwnTotalsBothClientReadbackTests.Publish(vatTop, "percent", 1);
        var step = f.Write(field, desired);
        var oldHeader = f.Full(f.Before).Document;
        var row = new EstimateRow(RowKind.Position,1,1,25,false,"1","position","pcs",1m,25m,25m,17.25m,false,"");
        EstimateDocument Parent(ContractTotals d, SqlWriteValue pct) =>
            new EstimateDocument(10,"КП","КП","","",d.Form,d.VatRate,vatTop,false,"",1,d.Positions,[row],[row],d)
            { SmrMode = "percent", SmrPercent = Money.FromDouble((double)pct.Value!), RoundRows = vatTop,
              Statistics = EstimateReader.Statistics(d) };

        // Forward footer commands keep their existing separate header-series route.
        Assert.False(step.CanRetainParent(Parent(oldHeader, f.Before[(int)field]), step.Published,
            step.Command.FixtureNonce!, [(step.Command,step.Result.Receipt!)]));
        var values = f.Before.ToArray();
        values[(int)field] = Assert.Single(step.Command.Intent.Changes).Desired;
        var (header, grid) = f.Full(values);
        var parent = Parent(header, values[(int)field]);
        var floor = f.End;
        for (int direction = 0; direction < 2; direction++)
        {
            var inverse = step.Command.CreateInverse(f.Session,step.Result,Guid.NewGuid());
            var change = Assert.Single(inverse.Intent.Changes);
            var own = new SqlWriteReceipt(inverse.Intent,[new(change.Target,change.Expected,change.Desired)]);
            var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,own);
            var evidence = new SqlServerCostTotals.OwnExpense(grid,f.Capture(values),floor,step.Kinds,inverse,result,f.Session)
                { Document = header };
            var basis = new SqlServerCostTotals.ParentBasis(parent,floor,inverse.FixtureNonce!,[(inverse,own)]);
            var next = new SqlWriteFeedCursor(floor.ProtocolEpoch,floor.Version+1,floor.TrackingStartVersion,floor.JournalTableObjectId);
            var cp = new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,evidence.Kinds,false,false)
                { Window = new(next,[f.Event(evidence,next.Version)]) };
            var after = values.ToArray();
            after[(int)field] = change.Desired;
            int reads = 0;
            SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(after); }

            Assert.Null(evidence.ProjectPublication(cp with { HistoryLost=true }, Fresh, basis));
            Assert.Null(evidence.ProjectPublication(cp with { Window=new(next,[f.Event(step,next.Version)]) }, Fresh, basis));
            Assert.Null((evidence with { Result=new(SqlWriteExecutionState.ConfirmedApplied,own,alreadyRecorded:true) })
                .ProjectPublication(cp, Fresh, basis));
            Assert.Null(evidence.ProjectPublication(cp, Fresh, basis with { Document=parent with { SmrPercent=parent.SmrPercent+1m } }));
            Assert.Null(evidence.ProjectPublication(cp, Fresh, basis with { Document=parent with { MoneyFromStages=true } }));
            Assert.Null(evidence.ProjectPublication(cp, Fresh, basis with { Document=parent with { Locked=true } }));
            Assert.Equal(0,reads);
            var stale = after.ToArray();
            stale[(int)field] = SqlWriteValue.From(Math.BitIncrement((double)change.Desired.Value!));
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(stale),basis));
            Assert.Null(evidence.ProjectPublication(cp,()=>f.Capture(after,locked:true),basis));

            var projection = Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(cp,Fresh,basis));
            var expected = f.Full(after);
            Assert.Equal(1,reads);
            Assert.Equal(expected.Document,projection.Document);
            var updated = Assert.IsType<EstimateDocument>(projection.Parent);
            Assert.Same(projection.Document,updated.Totals);
            Assert.Equal(Money.FromDouble((double)change.Desired.Value!),updated.SmrPercent);
            Assert.Equal(EstimateReader.Statistics(expected.Document),updated.Statistics);
            Assert.Same(parent.Rows,updated.Rows);
            Assert.Same(parent.PositionsInOrder,updated.PositionsInOrder);
            Assert.True(expected.Grid.SameTotals(projection.Totals));
            Assert.Equal(expected.Grid.ArticleSubtotals(),projection.Totals.ArticleSubtotals());
            parent=updated; header=updated.Totals; grid=projection.Totals; floor=next; values=after; step=evidence;
        }
    }
}
