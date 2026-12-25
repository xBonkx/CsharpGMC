using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Reflection;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsDerivedHeaderReadbackTests
{
    [Theory]
    [InlineData("pos",SqlTotalsArticle.PnrAmount,true,false)]
    [InlineData("pos",SqlTotalsArticle.TransportAmount,false,false)]
    [InlineData("pos",SqlTotalsArticle.PnrCost,false,false)]
    [InlineData("systems",SqlTotalsArticle.PnrAmount,false,false)]
    [InlineData("systems",SqlTotalsArticle.TransportAmount,true,false)]
    [InlineData("systems",SqlTotalsArticle.OtherCost,true,false)]
    [InlineData("pos",SqlTotalsArticle.PnrAmount,true,true)]
    [InlineData("systems",SqlTotalsArticle.PnrAmount,false,true)]
    public async Task OwnDirectArticleAndItsInverseKeepTheExactDerivedSmrWithoutReadingPositions(string mode,SqlTotalsArticle kind,bool roundRows,bool repeat)
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(roundRows,mode,repeat ? 2 : 1);
        var first=f.Write(kind,27.12m);
        var before=first.Document!;
        var a=new EstimateRow(RowKind.Position,1,1,42,false,"1","Клапан","шт",3m,25.225m,Money.Amount(3m,25.225m),null,false,"")
            {SystemId=5,WorkPrice=1.53m};
        var b=a with {Id=43,SortKey=2,Qty=2.5m,Price=15.125m,Amount=Money.Amount(2.5m,15.125m),WorkPrice=2.337m};
        var section=new EstimateRow(RowKind.System,0,0,5,false,"","П1","",0m,0m,before.Materials,null,false,"") {SystemId=5};
        var parent=new EstimateDocument(10,"КП","КП","","",before.Form,before.VatRate,roundRows,false,"",1,2,[section,a,b],[a,b],before)
            {SmrMode=mode,RoundRows=roundRows,SmrPercent=Money.FromDouble((double)f.Before[(int)SqlTotalsArticle.SmrPercent].Value!),
                Statistics=EstimateReader.Statistics(before)};
        decimal V(SqlTotalsArticle article)=>Money.FromDouble((double)f.Before[(int)article].Value!);
        var terms=new TotalsContract(10,"kp",before.Form,before.VatRate,mode,V(SqlTotalsArticle.SmrAmount),parent.SmrPercent,
            before.Transport,before.Pnr,before.DiscountPercent);
        var raw=parent.PositionsInOrder.Select(r=>new Totals.ClientRow(r.Id,r.SystemId,r.Qty,r.Price,r.WorkPrice ?? 0m)
            {Native=Totals.NativeClientValues.Read((double)r.Qty,(double)r.Price,(double)r.WorkPrice!.Value)});
        var basis=Assert.IsType<Totals.ClientBasis>(Totals.ClientBasis.TryCreate(terms,roundRows,roundRows,23.385m,2,raw,before));
        var extras=new List<(string,decimal,decimal,string)> { ("Куплено вне КП",12.005m,0m,"mat"),("Прочие работы",4.337m,0m,"works") };
        var notes=new List<string>();
        CostArticleProjection.Append(extras,notes,V(SqlTotalsArticle.PnrCost),before.Pnr,V(SqlTotalsArticle.TransportCost),before.Transport,
            V(SqlTotalsArticle.ConsumablesCost),V(SqlTotalsArticle.OtherCost),V(SqlTotalsArticle.ReserveCost));
        var summary=new CostSummaryData([(5L,"П1",false)],parent.PositionsInOrder.Select(r=>
            new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,r.Qty,"",0m,r.Amount,0m,0m,true,false,true,true,
                null,r.Price,null,null,false,null,false,false){ProcurementIdentityKnown=true}).ToArray(),extras,notes,before.Smr)
            {DocumentTotals=before,RoundClientRows=roundRows};
        var amounts=CostSummaryAmounts.PrepareSnapshot(summary);
        var view=SqlNoteFeedView.ForFinancialRows(10,summary.Rows.Select(r=>r.Id),new Dictionary<long,long>(),true);
        var source=(SqlFinancialArticleSnapshot)typeof(SqlFinancialArticleSnapshot).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
            .Invoke([first.Before,view,first.Published,amounts,first.Data,basis,first.Command.FixtureNonce,null]);
        var evidence=first with { DerivedBasis=source };
        SqlServerCostTotals.OwnExpense[] steps=[evidence];
        if (repeat)
        {
            // Exactly the existing A→A gate: one PNR and its immediate
            // second input. Different articles/third input are not admitted.
            Assert.False(SqlTotalsArticlePolicy.DirectFifoMode(mode));
            Assert.True(first.Command.CanPrecedeArticle(kind,first.Before,f.Session));
            Assert.False(first.Command.CanPrecedeArticle(SqlTotalsArticle.TransportAmount,first.Before,f.Session));
            var gate=new OrderedWriteGate(); using var hold=gate.Reserve(); await hold.WaitAsync();
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,f.End.ProtocolEpoch,entry=>
                Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(entry.Intent,
                    entry.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))))));
            Task<ContractCellSaveQueue.Receipt> Submit(SqlTotalsArticleCommand command) =>
                queue.EnqueueScoped(SqlWriteExecutor.Prepare(command.Intent,command),gate.Reserve());
            var one=Submit(first.Command);
            var second=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,kind,first.Command,one,
                Guid.NewGuid(),f.Session,roundRows ? 97.987655m : V(kind));
            Assert.False(second.CanPrecedeArticle(kind,first.Before,f.Session));
            var two=Submit(second);
            Assert.False(one.IsCompleted); Assert.False(two.IsCompleted);
            hold.Dispose(); var acks=await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.All(acks,a=>Assert.True(a.Saved));
            steps=[evidence with {Result=acks[0].ScopedResult!},evidence with {Command=second,Result=acks[1].ScopedResult!}];
            var publication=new SqlServerCostTotals.OwnedTotals(first.Data,first.Before,first.Published,first.Kinds,false)
                {Document=before,MixedFinancial=source};
            var prefix=Assert.IsType<SqlServerCostTotals.OwnExpense>(SqlServerCostTotals.OwnExpense.AppendDirectFifo(
                publication,null,0,f.Session,steps[0].Command,acks[0],steps[0].Result.Receipt!));
            evidence=Assert.IsType<SqlServerCostTotals.OwnExpense>(SqlServerCostTotals.OwnExpense.AppendDirectFifo(
                publication,prefix,1,f.Session,steps[1].Command,acks[1],steps[1].Result.Receipt!));
        }
        var parentBasis=new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,
            steps.Select(s=>((ISqlWriteAdapter)s.Command,s.Result.Receipt!)).ToArray());
        var events=steps.Select((s,i)=>f.Event(s,first.Published.Version+i+1)).ToArray();
        var checkpoint=f.Window(events);
        var values=f.Before.ToArray(); values[(int)kind]=steps[^1].Command.Intent.Changes[0].Desired;
        var reads=0;
        SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(values); }
        Assert.Null(first.ProjectPublication(checkpoint,Fresh,parentBasis)); // no exact native client basis
        Assert.Null(evidence.ProjectPublication(checkpoint with {HistoryLost=true},Fresh,parentBasis));
        Assert.Null(evidence.ProjectPublication(checkpoint with {Window=new(checkpoint.Cursor,events,silentJournalEntries:true)},Fresh,parentBasis));
        if (repeat)
        {
            Assert.Null(evidence.ProjectPublication(f.Window(events.Reverse().ToArray()),Fresh,parentBasis));
            Assert.Null(evidence.ProjectPublication(f.Window([f.Event(f.Write(kind,61m),events[0].CommitVersion),events[1]]),Fresh,parentBasis));
            Assert.Null(evidence.ProjectPublication(f.Window(events[1]),Fresh,parentBasis));
            // A second independent article now retains the same exact native
            // header; the existing unproved repeat admission above stays closed.
            var other=f.Write(SqlTotalsArticle.TransportAmount,45m) with { DerivedBasis=source };
            var distinct=Assert.IsType<SqlServerCostTotals.OwnExpense>(steps[0].PairWith(other));
            Assert.True(distinct.CanRetainParent(parent,first.Published,first.Command.FixtureNonce!,
                [(steps[0].Command,steps[0].Result.Receipt!),(other.Command,other.Result.Receipt!)]));
        }
        Assert.Null(evidence.ProjectPublication(checkpoint,Fresh,parentBasis with {Document=parent with {Statistics=new(1m,1m,0m)}}));
        Assert.Equal(0,reads);
        var drift=values.ToArray(); drift[(int)SqlTotalsArticle.SmrAmount]=SqlWriteValue.From(Math.BitIncrement((double)drift[(int)SqlTotalsArticle.SmrAmount].Value!));
        Assert.Null(evidence.ProjectPublication(checkpoint,()=>f.Capture(drift),parentBasis));
        var projected=Assert.IsType<SqlServerCostTotals.OwnedTotals>(evidence.ProjectPublication(checkpoint,Fresh,parentBasis));
        Assert.Equal(1,reads); Assert.Equal(f.Full(values).Document,projected.Document);
        Assert.True(f.Full(values).Grid.SameTotals(projected.Totals));
        Assert.Equal(before.Smr,projected.Document!.Smr); Assert.Same(parent.Rows,projected.Parent!.Rows);
        Assert.Same(parent.PositionsInOrder,projected.Parent.PositionsInOrder);
        Assert.True(projected.HasDerivedHeaderBasis(first.Command.FixtureNonce));
        Assert.Null(projected.MixedFinancial); Assert.Null(projected.Opening); // no new mixed-writer admission

        var restored=projected;
        foreach(var step in steps.Reverse())
        {
            var inverse=step.Command.CreateInverse(f.Session,step.Result,Guid.NewGuid());
            var ch=Assert.Single(inverse.Intent.Changes);
            Assert.Equal(values[(int)kind],ch.Expected);
            // Capture owns the array just like the real SQL decoder. Allocate
            // each native postimage separately; never mutate the published one.
            values=values.ToArray(); values[(int)kind]=ch.Desired;
            var own=new SqlWriteReceipt(inverse.Intent,[new(ch.Target,ch.Expected,ch.Desired)]);
            var undo=new SqlServerCostTotals.OwnExpense(restored.Totals,restored.Original!,restored.Cursor,restored.EnabledKinds,inverse,
                new(SqlWriteExecutionState.ConfirmedApplied,own),f.Session) {Document=restored.Document,DerivedBasis=restored.HeaderBasis};
            var undoBasis=new SqlServerCostTotals.ParentBasis(restored.Parent!,restored.Cursor,inverse.FixtureNonce!,[(inverse,own)]);
            var next=new SqlWriteFeedCursor(restored.Cursor.ProtocolEpoch,restored.Cursor.Version+1,restored.Cursor.TrackingStartVersion,restored.Cursor.JournalTableObjectId);
            var undoCheckpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(next,undo.Kinds,false,false){Window=new(next,[f.Event(undo,next.Version)])};
            restored=Assert.IsType<SqlServerCostTotals.OwnedTotals>(undo.ProjectPublication(undoCheckpoint,()=>f.Capture(values),undoBasis));
            Assert.Equal(f.Full(values).Document,restored.Document); Assert.Same(parent.Rows,restored.Parent!.Rows);
            Assert.True(restored.HasDerivedHeaderBasis(inverse.FixtureNonce));
        }
        Assert.Equal(f.Before,values); Assert.Equal(before,restored.Document); Assert.True(first.Data.SameTotals(restored.Totals));
    }
}
