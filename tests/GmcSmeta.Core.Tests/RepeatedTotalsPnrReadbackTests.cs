using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RepeatedTotalsPnrReadbackTests
{
    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand entry) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new(entry.Intent,entry.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(false,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(false,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(false,SqlWriteExecutionState.Rejected)]
    public async Task KpPercentHeaderProjectsExactMoneyBeforeWritesAndReconcilesEachFifoMember(bool vatTop,SqlWriteExecutionState middle)
    {
        const SqlTotalsArticle pct=SqlTotalsArticle.SmrPercent,tr=SqlTotalsArticle.TransportAmount;
        var f=OwnTotalsBothClientReadbackTests.Publish(vatTop,"percent",3);
        var a=f.Write(pct,13.81875m); var b=f.Write(tr,10.38m);
        var c=a.Document!;
        var doc=new EstimateDocument(c.Id,"КП","КП","","",c.Form,c.VatRate,vatTop,false,"",1,c.Positions,[],[],c)
            { SmrMode="percent", SmrPercent=4.015m, RoundRows=vatTop, Statistics=EstimateReader.Statistics(c) };
        var hits=0;
        var gate=new OrderedWriteGate(); using var hold=gate.Reserve(); await hold.WaitAsync();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,f.End.ProtocolEpoch,cmd =>
            Task.FromResult(++hits==2 && middle!=SqlWriteExecutionState.ConfirmedApplied ? new SqlWriteExecutionResult(middle) : Confirm(cmd))));
        Task<ContractCellSaveQueue.Receipt> Submit(SqlTotalsArticleCommand cmd) =>
            queue.EnqueueScoped(SqlWriteExecutor.Prepare(cmd.Intent,cmd),gate.Reserve());
        var one=Submit(a.Command); var two=Submit(b.Command);
        var back=SqlTotalsArticleCommand.FollowingArticle(a.Command.FixtureNonce!,a.Before,pct,a.Command,one,Guid.NewGuid(),f.Session,
            doc.SmrPercent,mixedPrefix:true,intervening:[new(b.Command,two)]);
        var three=Submit(back);
        var changes=new[]{a.Command.Intent.Changes.Single(),b.Command.Intent.Changes.Single(),back.Intent.Changes.Single()};
        var after=f.Before.ToArray();
        for(int i=0;i<changes.Length;i++)
        {
            after[(int)(i==1?tr:pct)]=changes[i].Desired;
            var expected=f.Full(after).Document;
            var got=Assert.IsType<EstimateDocument>(a.Before.ProjectPercentHeader(doc,changes.Take(i+1)));
            Assert.Equal(expected,got.Totals); Assert.Equal(EstimateReader.Statistics(expected),got.Statistics);
            var linked = Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromArticles(doc,a.Before,changes.Take(i+1),got));
            Assert.Same(got,linked.Document);
            Assert.Equal(Money.FromDouble((double)after[(int)pct].Value!),got.SmrPercent);
            Assert.Same(doc.Rows,got.Rows); Assert.Same(doc.PositionsInOrder,got.PositionsInOrder);
        }
        Assert.Equal(0,hits); Assert.False(three.IsCompleted);
        hold.Dispose(); var acks=await Task.WhenAll(one,two,three).WaitAsync(TimeSpan.FromSeconds(5));
        if (middle!=SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(2,hits); Assert.False(acks[2].Saved); Assert.Null(back.DirectArticleAcknowledgement()); return;
        }
        var steps=new[]{a with { Result=acks[0].ScopedResult! },b with { Result=acks[1].ScopedResult! },
            a with {Command=back,Result=acks[2].ScopedResult!}};
        var events=steps.Select((step,i)=>f.Event(step,11+i)).ToArray();
        var receipts=steps.Select(step=>step.Result.Receipt!).ToArray();
        bool Proves(params SqlWriteNotification[] es)=>f.Window(es).Window!.ProvesCellWrites(a.Published,receipts,articles:[pct,tr,pct],percentHeader:true);
        Assert.True(Proves(events)); Assert.False(Proves(events[0],events[2])); Assert.False(Proves(events[1],events[0],events[2]));
        Assert.False(Proves(events[0],f.Event(f.Write(tr,10.38m),12),events[2]));
        Assert.NotNull(a.Before.ProjectPercentHeader(doc,changes,f.Capture(after)));
        var peer=after.ToArray(); peer[(int)pct]=SqlWriteValue.From(Math.BitIncrement((double)peer[(int)pct].Value!));
        Assert.Equal(f.Full(after).Document,f.Full(peer).Document);
        Assert.Null(a.Before.ProjectPercentHeader(doc,changes,f.Capture(peer)));
        Assert.Null(a.Before.ProjectPercentHeader(doc,changes,f.Capture(after,locked:true)));
        Assert.Null(a.Before.ProjectPercentHeader(doc with { SmrPercent=4m },changes));
        Assert.Null(a.Before.ProjectPercentHeader(doc with { MoneyFromStages=true },changes));
        Assert.Null(a.Before.ProjectPercentHeader(doc,[changes[2]]));
        for (int i=2;i>=0;i--)
        {
            var inverse=steps[i].Command.CreateInverse(f.Session,steps[i].Result,Guid.NewGuid()).Intent.Changes.Single();
            var index=(int)(i==1?tr:pct); Assert.Equal(after[index],inverse.Expected); after[index]=inverse.Desired;
        }
        Assert.Equal(f.Before,after);
    }

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,true, false)]
    [InlineData(SqlTotalsArticle.PnrAmount,false, false)]
    [InlineData(SqlTotalsArticle.PnrAmount,true, true)]
    [InlineData(SqlTotalsArticle.TransportAmount,false, true)]
    [InlineData(SqlTotalsArticle.TransportAmount,true, false)]
    [InlineData(SqlTotalsArticle.SmrAmount,false, false)]
    [InlineData(SqlTotalsArticle.SmrAmount,true, true)]
    [InlineData(SqlTotalsArticle.PnrCost,true,false)]
    [InlineData(SqlTotalsArticle.TransportCost,true,false)]
    [InlineData(SqlTotalsArticle.ConsumablesCost,true,false)]
    [InlineData(SqlTotalsArticle.OtherCost,true,false)]
    [InlineData(SqlTotalsArticle.ReserveCost,true,false)]
    public async Task BothInputsAreAdmittedBeforeAckButOnlyConfirmedPredecessorCanAdvanceAndUndo(SqlTotalsArticle article,bool vatTop,bool restoreOriginal)
    {
        var f = OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",2);
        var first = f.Write(article,45.125875m);
        var a = first.Command.Intent.Changes[0];
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var seen = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,entry =>
        {
            seen.Add(entry.Intent.OperationId);
            if (entry.Adapter is SqlTotalsArticleCommand { RequiresParentSeriesProof:true } dependent)
                Assert.NotNull(dependent.DirectArticleAcknowledgement());
            return Task.FromResult(Confirm(entry));
        }));
        var one = queue.EnqueueScoped(SqlWriteExecutor.Prepare(first.Command.Intent,first.Command),gate.Reserve());
        var next = SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,first.Command,one,
            Guid.NewGuid(),f.Session,restoreOriginal ? Money.FromDouble((double)a.Expected.Value!) : 97.987655m);
        Assert.True(next.MatchesRepeatOwner(first.Before.Locked,first.Before.SmrMode));
        Assert.False(next.MatchesRepeatOwner(SqlWriteValue.From(true),first.Before.SmrMode));
        Assert.Equal(article==SqlTotalsArticle.PnrAmount,next.MatchesRepeatOwner(first.Before.Locked,SqlWriteValue.From("percent")));
        var b = next.Intent.Changes[0];
        var key = article switch { SqlTotalsArticle.PnrAmount or SqlTotalsArticle.PnrCost => "pnr",
            SqlTotalsArticle.TransportAmount or SqlTotalsArticle.TransportCost => "trans", SqlTotalsArticle.SmrAmount => "smr",
            SqlTotalsArticle.ConsumablesCost => "consumables", SqlTotalsArticle.OtherCost => "other", _ => "reserve" };
        var client = SqlTotalsArticlePolicy.IsClient(article);
        var preview = f.Grid.PreviewLine(key,client ? "sell" : "cost",Money.FromDouble((double)b.Desired.Value!));
        var proposed = f.Before.ToArray(); proposed[(int)article] = b.Desired;
        Assert.True(f.Full(proposed).Grid.SameTotals(preview));
        var two = queue.EnqueueScoped(SqlWriteExecutor.Prepare(next.Intent,next),gate.Reserve());
        Assert.False(one.IsCompleted); Assert.False(two.IsCompleted);
        Assert.Null(next.DirectArticleAcknowledgement()); Assert.Empty(seen);
        Assert.Equal(a.Desired,b.Expected);
        if (client)
        {
            var oldLink = new SqlWriteExpectation(new(SqlWriteEntity.Contract,first.Before.ContractId, article switch { SqlTotalsArticle.PnrAmount => "pnr_fifo_previous",
                SqlTotalsArticle.TransportAmount => "transport_fifo_previous", _ => "smr_fifo_previous" }),
                SqlWriteValue.From(first.Command.Intent.OperationId.ToString("N")+":"+first.Command.Intent.RequestFingerprint));
            var legacy = new SqlWriteIntent(next.Intent.OperationId,f.Session,next.Intent.Kind,[b],
                first.Before.Dependencies([article]).Concat(article==SqlTotalsArticle.TransportAmount ?
                    [new SqlWriteExpectation(first.Before.SmrModeTarget,first.Before.SmrMode)] : []).Append(oldLink),protocolEpoch:first.Published.ProtocolEpoch);
            Assert.Equal(legacy.RequestFingerprint,next.Intent.RequestFingerprint);
        }
        string link = client ? article switch { SqlTotalsArticle.PnrAmount => "pnr_fifo_previous", SqlTotalsArticle.TransportAmount => "transport_fifo_previous", _ => "smr_fifo_previous" }
            : SqlTotalsArticlePolicy.Column(article) + "_fifo_previous";
        Assert.Contains(next.Intent.Expectations,x=>x.Target.Field=="locked" && x.Expected.MatchesNative(false));
        Assert.Equal(article != SqlTotalsArticle.PnrAmount,next.Intent.Expectations.Any(x=>x.Target==first.Before.SmrModeTarget && x.Expected.MatchesNative("sum")));
        Assert.Contains(next.Intent.Expectations,x => x.Target.Field==link &&
            x.Expected.MatchesNative(first.Command.Intent.OperationId.ToString("N")+":"+first.Command.Intent.RequestFingerprint));
        hold.Dispose();
        var ack = await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.All(ack,x => Assert.True(x.Saved));
        Assert.Equal(new[]{first.Command.Intent.OperationId,next.Intent.OperationId},seen);
        first = first with { Result=ack[0].ScopedResult! };
        var second = first with { Command=next,Result=ack[1].ScopedResult! };
        var batch = Assert.IsType<SqlServerCostTotals.OwnExpense>(first.PairWith(second));
        Assert.Null(second.ProvenField(f.Window(f.Event(second,12)))); // not an independently witnessed write
        var window = f.Window(f.Event(first,11),f.Event(second,12));
        var parent = new EstimateDocument(10,"КП","КП","","",first.Document!.Form,first.Document.VatRate,vatTop,false,"",
            0,first.Document.Positions,[],[],first.Document)
            { SmrMode="sum",RoundRows=vatTop,Statistics=new(first.Document.Materials,first.Document.Smr,0m) };
        var basis = new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,
            [(first.Command,first.Result.Receipt!), (next,second.Result.Receipt!)]);
        var final = f.Before.ToArray(); final[(int)article] = b.Desired;
        var reads = 0;
        SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(final); }
        var result = Assert.IsType<SqlServerCostTotals.OwnedTotals>(batch.ProjectPublication(window,Fresh,basis));
        Assert.Equal(f.Full(final).Document,result.Parent!.Totals);
        Assert.Equal(f.Full(final).Document.Smr,result.Parent!.Statistics.Smr);
        Assert.True(f.Full(final).Grid.SameTotals(result.Totals));
        Assert.Same(parent.Rows,result.Parent.Rows); Assert.Equal(1,reads);
        if (!client) Assert.Same(parent,result.Parent); // a cost cannot rewrite the client header
        Assert.Equal(f.Full(final).Grid.ArticleSubtotals(),result.Totals.ArticleSubtotals());
        Assert.Null(batch.ProjectPublication(window with { HistoryLost=true },Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(f.Event(second,12)),Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(f.Event(f.Write(article,61m),11),f.Event(second,12)),Fresh,basis));
        Assert.Null(batch.ProjectPublication(window,Fresh,basis with { Writes=[(next,second.Result.Receipt!)] }));
        Assert.Equal(1,reads);
        final[(int)article]=a.Desired;
        Assert.Null(batch.ProjectPublication(window,Fresh,basis));
        var undo2 = next.CreateInverse(f.Session,second.Result,Guid.NewGuid());
        var undo1 = first.Command.CreateInverse(f.Session,first.Result,Guid.NewGuid());
        Assert.False(undo2.RequiresParentSeriesProof); Assert.DoesNotContain(undo2.Intent.Expectations,x=>x.Target.Field==link);
        Assert.Equal(article == SqlTotalsArticle.SmrAmount,undo2.Intent.Expectations.Any(x=>x.Target==first.Before.SmrModeTarget && x.Expected.MatchesNative("sum")));
        Assert.Equal(client,undo2.Intent.Expectations.Any(x=>x.Target.Field=="locked"));
        Assert.Equal(b.Desired,undo2.Intent.Changes[0].Expected); Assert.Equal(a.Desired,undo2.Intent.Changes[0].Desired);
        Assert.Equal(a.Desired,undo1.Intent.Changes[0].Expected); Assert.Equal(a.Expected,undo1.Intent.Changes[0].Desired);
    }

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.PnrCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.TransportCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.ConsumablesCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.ReserveCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.ReserveCost,SqlWriteExecutionState.Unconfirmed)]
    public Task ContinuousEditsUseEveryOwnReceiptAndOneTerminalRead(SqlTotalsArticle article,SqlWriteExecutionState secondState) =>
        Continuous(article,secondState,"sum");

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.PnrCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.TransportCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.ConsumablesCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.ReserveCost,SqlWriteExecutionState.ConfirmedApplied)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.ReserveCost,SqlWriteExecutionState.Rejected)]
    public Task ContinuousRubleArticlesInPercentModeKeepExactUnchangedSmr(SqlTotalsArticle article,SqlWriteExecutionState secondState) =>
        Continuous(article,secondState,"percent");

    private static async Task Continuous(SqlTotalsArticle article,SqlWriteExecutionState secondState,string mode)
    {
        var f = OwnTotalsBothClientReadbackTests.Publish(true,mode,4);
        var first = f.Write(article,45.125875m);
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var calls = 0;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,entry =>
        {
            if (++calls == 2 && secondState != SqlWriteExecutionState.ConfirmedApplied) return Task.FromResult(new SqlWriteExecutionResult(secondState));
            if (entry.Adapter is SqlTotalsArticleCommand { RequiresParentSeriesProof:true } dependent)
                Assert.NotNull(dependent.DirectArticleAcknowledgement());
            return Task.FromResult(Confirm(entry));
        }));
        var commands = new List<SqlTotalsArticleCommand>();
        var pending = new List<Task<ContractCellSaveQueue.Receipt>>();
        foreach (decimal? value in new decimal?[]{45.125875m,81.5m,article is SqlTotalsArticle.SmrAmount || !SqlTotalsArticlePolicy.IsClient(article) ? null : 45.125875m,0m})
        {
            var cmd = commands.Count == 0 ? first.Command :
                SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,commands[^1],pending[^1],
                    Guid.NewGuid(),f.Session,value);
            pending.Add(queue.EnqueueScoped(SqlWriteExecutor.Prepare(cmd.Intent,cmd),gate.Reserve()));
            commands.Add(cmd);
        }
        Assert.All(pending,p => Assert.False(p.IsCompleted));
        hold.Dispose();
        var acks = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
        var source = new SqlServerCostTotals.OwnedTotals(f.Grid,first.Before,first.Published,first.Kinds,false)
            { Document=first.Document };
        SqlServerCostTotals.OwnExpense? ledger=null;
        for(var i=0;i<acks.Length;i++)
            ledger=acks[i].ScopedResult?.Receipt is { } own
                ? SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,ledger,i,f.Session,commands[i],acks[i],own) : null;
        if (secondState != SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Null(ledger);
            Assert.Equal(2,calls);
            Assert.All(acks.Skip(1),a => Assert.False(a.Saved));
            Assert.Null(commands[2].DirectArticleAcknowledgement());
            return;
        }
        Assert.Equal(4,calls);
        var steps = commands.Select((c,i) => first with {Command=c,Result=acks[i].ScopedResult!}).ToArray();
        var batch = Assert.IsType<SqlServerCostTotals.OwnExpense>(ledger);
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,1,f.Session,commands[1],acks[1],steps[1].Result.Receipt!));
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,0,f.Session,commands[0],acks[0] with {UnknownCommit=true},steps[0].Result.Receipt!));
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,0,f.Session,commands[0],acks[0],steps[1].Result.Receipt!));
        Assert.False(commands[1].CanPrecedeArticle(article,f.Capture(f.Before),f.Session)); // identical values, different publication
        Assert.False(commands[1].CanPrecedeArticle(article,first.Before,Guid.NewGuid()));
        var other = f.Write(article == SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount,61m);
        Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,
            first.Before,article,other.Command,pending[0],Guid.NewGuid(),f.Session,60m));
        Assert.Null(SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,first.Command,
            pending[1],Guid.NewGuid(),f.Session,60m).DirectArticleAcknowledgement()); // genuine receipt of a different write
        var mixed = Assert.IsType<SqlServerCostTotals.OwnExpense>(other.PairWith(steps[0]));
        Assert.Equal(article!=SqlTotalsArticle.PnrAmount,mixed.PairWith(steps[1]) is not null); // original basic PNR has no mode witness
        Assert.Null(mixed.PairWith(steps[2])); // missing immediate predecessor
        var events = steps.Select((s,i) => f.Event(s,11+i)).ToArray();
        var final = f.Before.ToArray(); final[(int)article] = commands[^1].Intent.Changes[0].Desired;
        var parent = new EstimateDocument(10,"КП","КП","","",first.Document!.Form,first.Document.VatRate,true,false,"",
            0,first.Document.Positions,[],[],first.Document)
            { SmrMode=mode,SmrPercent=4.015m,RoundRows=true,Statistics=new(first.Document.Materials,first.Document.Smr,0m) };
        var basis = new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,
            steps.Select(s => ((ISqlWriteAdapter)s.Command,s.Result.Receipt!)).ToArray());
        var reads = 0;
        SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(final); }
        var result = Assert.IsType<SqlServerCostTotals.OwnedTotals>(batch.ProjectPublication(f.Window(events),Fresh,basis));
        Assert.Same(parent.Rows,result.Parent!.Rows); Assert.Equal(f.Full(final).Document,result.Parent.Totals);
        Assert.Equal(f.Full(final).Document.Smr,result.Parent!.Statistics.Smr);
        Assert.True(f.Full(final).Grid.SameTotals(result.Totals)); Assert.Equal(1,reads);
        Assert.Null(steps[0].PairWith(steps[2]));
        Assert.Null(batch.ProjectPublication(f.Window(events[0],events[2],events[1],events[3]),Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(events[0],events[1],events[3]),Fresh,basis));
        Assert.Equal(1,reads);
        if (mode == "percent")
        {
            Assert.True(commands[2].BindsRepeatToMode);
            Assert.False(commands[2].MatchesRepeatOwner(first.Before.Locked,SqlWriteValue.From("sum")));
            Assert.Equal(parent.SmrPercent,result.Parent.SmrPercent);
            Assert.Same(parent.PositionsInOrder,result.Parent.PositionsInOrder);
            Assert.Null(batch.ProjectPublication(f.Window(events),Fresh,basis with { Document=parent with { SmrPercent=4.016m } }));
            var drift=final.ToArray(); drift[(int)SqlTotalsArticle.SmrPercent]=SqlWriteValue.From(Math.BitIncrement(4.015d));
            Assert.Equal(f.Full(final).Document,f.Full(drift).Document); // same visible kopecks, foreign native preimage
            Assert.Null(batch.ProjectPublication(f.Window(events),()=>f.Capture(drift),basis));
            Assert.Null(batch.ProjectPublication(f.Window(events),Fresh,basis with { Document=parent with { MoneyFromStages=true } }));
        }
        if (article == SqlTotalsArticle.SmrAmount || !SqlTotalsArticlePolicy.IsClient(article))
        {
            var cleared=final.ToArray(); cleared[(int)article]=SqlWriteValue.From(null);
            Assert.True(f.Full(cleared).Grid.SameTotals(result.Totals)); // NULL and 0 display identically
            Assert.Null(batch.ProjectPublication(f.Window(events),() => f.Capture(cleared),basis));
            Assert.Null(batch.ProjectPublication(f.Window(events),() => f.Capture(final,locked:true),basis));
            Assert.Null(batch.ProjectPublication(f.Window(events),Fresh,basis with { Document=parent with { SmrMode="pos" } }));
        }
        for (var i=3;i>=0;i--)
        {
            var undo = commands[i].CreateInverse(f.Session,steps[i].Result,Guid.NewGuid());
            Assert.Equal(final[(int)article],undo.Intent.Changes[0].Expected);
            final[(int)article]=undo.Intent.Changes[0].Desired;
        }
        Assert.Equal(f.Before[(int)article],final[(int)article]);
    }

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.TransportCost,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.ReserveCost,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Rejected,false)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.Unconfirmed,false)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlTotalsArticle.TransportCost,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.Unconfirmed,true)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Rejected,true)]
    public Task MixedPrefixRepeatsOnlyFromLastOwnReceiptForThatCell(SqlTotalsArticle a, SqlWriteExecutionState middle, bool returning) =>
        Mixed(a,middle,returning,"sum");

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.ConfirmedApplied,false)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.ConfirmedApplied,true)]
    [InlineData(SqlTotalsArticle.OtherCost,SqlWriteExecutionState.Unconfirmed,true)]
    public Task MixedPercentModeQueueDoesNotReplayOrHidePeerWrites(SqlTotalsArticle a, SqlWriteExecutionState middle, bool returning) =>
        Mixed(a,middle,returning,"percent");

    private static async Task Mixed(SqlTotalsArticle a, SqlWriteExecutionState middle, bool returning,string mode)
    {
        const SqlTotalsArticle prefixField = SqlTotalsArticle.ConsumablesCost;
        var f = OwnTotalsBothClientReadbackTests.Publish(true,mode,3);
        var prefix=f.Write(prefixField,19.255285m); var first=f.Write(a,51.354255m);
        var gate=new OrderedWriteGate(); using var hold=gate.Reserve(); await hold.WaitAsync();
        var hits=0;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,f.End.ProtocolEpoch,entry =>
            Task.FromResult(++hits==2 && middle!=SqlWriteExecutionState.ConfirmedApplied ? new SqlWriteExecutionResult(middle) : Confirm(entry))));
        Task<ContractCellSaveQueue.Receipt> Put(SqlTotalsArticleCommand c) => queue.EnqueueScoped(SqlWriteExecutor.Prepare(c.Intent,c),gate.Reserve());
        var entries=returning ? new[]{first,prefix} : new[]{prefix,first};
        var one=Put(entries[0].Command); var two=Put(entries[1].Command);
        var cmd=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,a,first.Command,returning ? one : two,
            Guid.NewGuid(),f.Session,73.125485m,mixedPrefix:true,intervening:returning ? [new(prefix.Command,two)] : null);
        var three=Put(cmd);
        Assert.False(one.IsCompleted); Assert.False(two.IsCompleted); Assert.False(three.IsCompleted);
        Assert.True(cmd.BindsRepeatToMode);
        Assert.Contains(cmd.Intent.Expectations,x=>x.Target==first.Before.SmrModeTarget && x.Expected.MatchesNative(mode));
        Assert.False(cmd.MatchesRepeatOwner(SqlWriteValue.From(true),first.Before.SmrMode));
        Assert.False(cmd.MatchesRepeatOwner(first.Before.Locked,SqlWriteValue.From(mode=="sum" ? "percent" : "sum")));
        var value=cmd.Intent.Changes[0].Desired; var after=f.Before.ToArray();
        after[(int)prefixField]=prefix.Command.Intent.Changes[0].Desired; after[(int)a]=value;
        var key=a switch { SqlTotalsArticle.PnrAmount => "pnr", SqlTotalsArticle.SmrAmount => "smr",
            SqlTotalsArticle.ReserveCost => "reserve", SqlTotalsArticle.OtherCost => "other", _ => "trans" };
        var preview=f.Grid.PreviewLine("consumables","cost",Money.FromDouble((double)after[(int)prefixField].Value!))
            .PreviewLine(key,SqlTotalsArticlePolicy.IsClient(a) ? "sell" : "cost",Money.FromDouble((double)value.Value!));
        Assert.True(f.Full(after).Grid.SameTotals(preview)); Assert.Equal(0,hits);
        hold.Dispose(); var acks=await Task.WhenAll(one,two,three).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(acks[0].Saved);
        if (middle!=SqlWriteExecutionState.ConfirmedApplied)
        {
            Assert.Equal(2,hits); Assert.False(acks[1].Saved); Assert.False(acks[2].Saved);
            Assert.Null(cmd.DirectArticleAcknowledgement()); return;
        }
        Assert.Equal(3,hits); Assert.All(acks,x=>Assert.True(x.Saved));
        var steps=new[]{entries[0] with { Result=acks[0].ScopedResult! },entries[1] with { Result=acks[1].ScopedResult! },
            first with { Command=cmd,Result=acks[2].ScopedResult! }};
        var src=new SqlServerCostTotals.OwnedTotals(f.Grid,first.Before,first.Published,first.Kinds,false) { Document=first.Document };
        SqlServerCostTotals.OwnExpense? ledger=null;
        for(var i=0;i<steps.Length;i++)
            ledger=SqlServerCostTotals.OwnExpense.AppendDirectFifo(src,ledger,i,f.Session,steps[i].Command,acks[i],steps[i].Result.Receipt!);
        var batch=Assert.IsType<SqlServerCostTotals.OwnExpense>(ledger);
        Assert.Null(steps[0].PairWith(steps[2])); // no missing intermediate receipt, even when both ends are A
        var omitted=SqlTotalsArticleCommand.FollowingArticle(entries[0].Command.FixtureNonce!,first.Before,returning ? a : prefixField,entries[0].Command,one,
            Guid.NewGuid(),f.Session,75m,mixedPrefix:true);
        var jumped=entries[0] with { Command=omitted,Result=Confirm(SqlWriteExecutor.Prepare(omitted.Intent,omitted)) };
        var firstTwo=Assert.IsType<SqlServerCostTotals.OwnExpense>(steps[0].PairWith(steps[1]));
        Assert.Null(firstTwo.PairWith(jumped)); // A,B,A requires B as well as A
        if (returning)
        {
            foreach (var bad in new[]{acks[0], acks[1] with { UnknownCommit=true }, acks[1] with { ScopedResult=
                new(SqlWriteExecutionState.ConfirmedApplied,acks[1].ScopedResult!.Receipt,alreadyRecorded:true) }})
            {
                var invalid=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,a,first.Command,one,
                    Guid.NewGuid(),f.Session,75m,intervening:[new(prefix.Command,Task.FromResult(bad))]);
                Assert.Null(invalid.DirectArticleAcknowledgement());
            }
            Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,
                first.Before,a,first.Command,one,Guid.NewGuid(),f.Session,75m,intervening:[new(first.Command,one)]));
        }
        var parent=new EstimateDocument(10,"КП","КП","","",first.Document!.Form,first.Document.VatRate,true,false,"",0,
            first.Document.Positions,[],[],first.Document) { SmrMode=mode,SmrPercent=4.015m,RoundRows=true,Statistics=new(first.Document.Materials,first.Document.Smr,0m) };
        var basis=new SqlServerCostTotals.ParentBasis(parent,first.Published,first.Command.FixtureNonce!,
            steps.Select(x=>((ISqlWriteAdapter)x.Command,x.Result.Receipt!)).ToArray());
        var events=steps.Select((s,i)=>f.Event(s,11+i)).ToArray(); var reads=0;
        SqlTotalsArticleOriginal Fresh(){reads++;return f.Capture(after);}
        var saved=Assert.IsType<SqlServerCostTotals.OwnedTotals>(batch.ProjectPublication(f.Window(events),Fresh,basis));
        Assert.True(saved.Totals.SameTotals(preview)); Assert.Equal(f.Full(after).Document,saved.Parent!.Totals); Assert.Same(parent.Rows,saved.Parent.Rows);
        Assert.Null(batch.ProjectPublication(f.Window(f.Event(f.Write(prefixField,0m),11),events[1],events[2]),Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(events[1],events[2]),Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(events),Fresh,basis with { Writes=basis.Writes.Skip(1).ToArray() }));
        Assert.Equal(1,reads);
        var peer=after.ToArray(); peer[(int)prefixField]=f.Before[(int)prefixField];
        Assert.Null(batch.ProjectPublication(f.Window(events),()=>f.Capture(peer),basis));
        for(var i=2;i>=0;i--)
        {
            var c=Assert.Single(steps[i].Command.CreateInverse(f.Session,steps[i].Result,Guid.NewGuid()).Intent.Changes);
            var col=i==(returning ? 1 : 0) ? prefixField : a; Assert.Equal(after[(int)col],c.Expected); after[(int)col]=c.Desired;
        }
        Assert.Equal(f.Before,after);
    }

    [Fact]
    public void ReturnAcrossTwoCellsPinsEveryInterveningOperationInFifoOrder()
    {
        var f=OwnTotalsBothClientReadbackTests.Publish(true,"sum",4);
        var a=f.Write(SqlTotalsArticle.SmrAmount,43m); var b=f.Write(SqlTotalsArticle.PnrCost,18m);
        var c=f.Write(SqlTotalsArticle.TransportAmount,64m); var op=Guid.NewGuid();
        static SqlTotalsArticleCommand.FifoInput Input(SqlServerCostTotals.OwnExpense s) =>
            new(s.Command,Task.FromResult(ContractCellSaveQueue.Receipt.Success("") with { ScopedIntent=s.Command.Intent,ScopedResult=s.Result }));
        SqlServerCostTotals.OwnExpense Return(params SqlTotalsArticleCommand.FifoInput[] gap)
        {
            var cmd=SqlTotalsArticleCommand.FollowingArticle(a.Command.FixtureNonce!,a.Before,SqlTotalsArticle.SmrAmount,
                a.Command,Input(a).Completion,op,f.Session,91m,intervening:gap);
            return a with {Command=cmd,Result=Confirm(SqlWriteExecutor.Prepare(cmd.Intent,cmd))};
        }
        var end=Return(Input(b),Input(c)); var reordered=Return(Input(c),Input(b));
        Assert.NotEqual(end.Command.Intent.RequestFingerprint,reordered.Command.Intent.RequestFingerprint);
        var prefix=Assert.IsType<SqlServerCostTotals.OwnExpense>(Assert.IsType<SqlServerCostTotals.OwnExpense>(a.PairWith(b)).PairWith(c));
        var all=Assert.IsType<SqlServerCostTotals.OwnExpense>(prefix.PairWith(end));
        Assert.Null(prefix.PairWith(reordered));
        Assert.Null(prefix.PairWith(Return(Input(c))));
        Assert.Throws<SqlWriteDependencyException>(() => Return(Input(b),Input(b)));
        var events=new[]{a,b,c,end}.Select((x,i)=>f.Event(x,11+i)).ToArray();
        Assert.Equal("smr_amount",all.ProvenField(f.Window(events)));
        Assert.Null(all.ProvenField(f.Window(events[0],events[2],events[1],events[3])));
    }

    [Theory]
    [InlineData("systems")]
    [InlineData("pos")]
    public void PositionAndSystemModesDoNotAdmitExtendedRepeat(string mode)
    {
        const SqlTotalsArticle article = SqlTotalsArticle.PnrAmount;
        var f = OwnTotalsBothClientReadbackTests.Publish(false,mode,1);
        var first=f.Write(article,45m);
        var pending=new TaskCompletionSource<ContractCellSaveQueue.Receipt>();
        var second=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,first.Command,pending.Task,
            Guid.NewGuid(),f.Session,56m);
        Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,
            first.Before,article,first.Command,pending.Task,Guid.NewGuid(),f.Session,63m,mixedPrefix:true));
        var transport=f.Write(SqlTotalsArticle.TransportAmount,45m);
        Assert.False(transport.Command.CanPrecedeArticle(SqlTotalsArticle.TransportAmount,transport.Before,f.Session));
        Assert.False(first.Command.CanPrecedeArticle(SqlTotalsArticle.TransportAmount,first.Before,f.Session));
        foreach (var cost in new[]{SqlTotalsArticle.PnrCost, SqlTotalsArticle.TransportCost, SqlTotalsArticle.ConsumablesCost,
            SqlTotalsArticle.OtherCost, SqlTotalsArticle.ReserveCost})
        {
            var ordinary=f.Write(cost,45m);
            Assert.False(ordinary.Command.CanPrecedeArticle(cost,ordinary.Before,f.Session));
            var sum=OwnTotalsBothClientReadbackTests.Publish(false,"sum",2);
            var signed=sum.Capture(sum.Before,locked:true);
            var usual=SqlTotalsArticleCommand.CreateOwnedSchema32(first.Command.FixtureNonce!,signed,Guid.NewGuid(),f.Session,
                new Dictionary<SqlTotalsArticle,decimal?> { [cost]=3m });
            Assert.False(usual.CanPrecedeArticle(cost,signed,f.Session));
        }
        var group=SqlTotalsArticleCommand.CreateOwnedSchema32(first.Command.FixtureNonce!,first.Before,Guid.NewGuid(),f.Session,
            new Dictionary<SqlTotalsArticle,decimal?> { [SqlTotalsArticle.PnrAmount]=2m,[SqlTotalsArticle.TransportAmount]=3m },Guid.NewGuid());
        Assert.False(group.CanPrecedeArticle(article,first.Before,f.Session));
        Assert.False(second.CanPrecedeArticle(article,first.Before,f.Session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,
            first.Before,article,second,pending.Task,Guid.NewGuid(),f.Session,63m));
    }

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.PnrAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.TransportAmount,SqlWriteExecutionState.Unconfirmed)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.Rejected)]
    [InlineData(SqlTotalsArticle.SmrAmount,SqlWriteExecutionState.Unconfirmed)]
    public async Task FailureOrUnknownStopsFollowingInputBeforeDispatch(SqlTotalsArticle article,SqlWriteExecutionState state)
    {
        var f = OwnTotalsBothClientReadbackTests.Publish(false,"sum",2);
        var first=f.Write(article,45m);
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var calls=0;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,_ =>
            { calls++; return Task.FromResult(new SqlWriteExecutionResult(state)); }));
        var one=queue.EnqueueScoped(SqlWriteExecutor.Prepare(first.Command.Intent,first.Command),gate.Reserve());
        var second=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,first.Command,one,
            Guid.NewGuid(),f.Session,56m);
        var two=queue.EnqueueScoped(SqlWriteExecutor.Prepare(second.Intent,second),gate.Reserve());
        hold.Dispose();
        var ack=await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1,calls); Assert.All(ack,x=>Assert.False(x.Saved)); Assert.Null(second.DirectArticleAcknowledgement());
        var replay=Task.FromResult(ContractCellSaveQueue.Receipt.Success("") with
            { ScopedIntent=first.Command.Intent,ScopedResult=new(SqlWriteExecutionState.ConfirmedApplied,first.Result.Receipt,alreadyRecorded:true) });
        Assert.Null(SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,article,first.Command,replay,
            Guid.NewGuid(),f.Session,56m).DirectArticleAcknowledgement());
    }
    [Theory]
    [InlineData("sum",false)]
    [InlineData("sum",true)]
    [InlineData("percent",false)]
    [InlineData("percent",true)]
    public async Task IsolatedInterveningArticleConflictStopsDependentReturnBeforeSql(string mode,bool conflictFirst)
    {
        // A -> B -> A -> C. A and B have disjoint native fields, but the
        // return to A owns the complete intervening direct-receipt prefix.
        var f=OwnTotalsBothClientReadbackTests.Publish(false,mode,4);
        var first=f.Write(SqlTotalsArticle.PnrAmount,45m);
        var between=f.Write(SqlTotalsArticle.TransportAmount,65m);
        var tail=f.Write(SqlTotalsArticle.OtherCost,75m);
        var gate=new OrderedWriteGate();using var hold=gate.Reserve();await hold.WaitAsync();
        var calls=new List<SqlWritePreparedCommand>();
        var failed=conflictFirst?first.Command:between.Command;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,f.End.ProtocolEpoch,entry=>
        {
            calls.Add(entry);
            if(!ReferenceEquals(entry.Adapter,failed))return Task.FromResult(Confirm(entry));
            var delta=Assert.Single(entry.Intent.Changes);
            return Task.FromResult(new SqlWriteExecutionResult(SqlWriteExecutionState.Rejected,
                conflict:new SqlWriteConflict(delta.Target,delta.Expected,SqlWriteValue.From(99d),delta.Desired,true)));
        }));
        Task<ContractCellSaveQueue.Receipt> Put(SqlTotalsArticleCommand c)=>queue.EnqueueScoped(SqlWriteExecutor.Prepare(c.Intent,c),gate.Reserve());
        var one=Put(first.Command);var two=Put(between.Command);
        var next=SqlTotalsArticleCommand.FollowingArticle(first.Command.FixtureNonce!,first.Before,SqlTotalsArticle.PnrAmount,
            first.Command,one,Guid.NewGuid(),f.Session,56m,mixedPrefix:true,intervening:[new(between.Command,two)]);
        Assert.False(SqlWriteExecutor.Prepare(between.Command.Intent,between.Command).DomainScope.ConflictsWith(SqlWriteExecutor.Prepare(next.Intent,next).DomainScope));
        var three=Put(next);var four=Put(tail.Command);
        var tasks=new[]{one,two,three,four};Assert.All(tasks,p=>Assert.False(p.IsCompleted));
        hold.Dispose();var receipts=await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
        await queue.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        // The genuinely independent B may still drain on isolated A rollback;
        // C cannot jump the refused dependent return to A. No retry/SQL dispatch.
        Assert.Equal(new[]{first.Command.Intent.OperationId,between.Command.Intent.OperationId},calls.Select(c=>c.Intent.OperationId));
        int rejected=conflictFirst?0:1, applied=1-rejected;
        Assert.True(receipts[rejected].IsolatedConflict);Assert.True(receipts[applied].Saved);
        Assert.False(receipts[rejected].Saved);Assert.Null(next.DirectArticleAcknowledgement());
        Assert.Same(next.Intent,receipts[2].ScopedIntent);Assert.Same(tail.Command.Intent,receipts[3].ScopedIntent);
        Assert.All(receipts.Skip(2),r=>{Assert.False(r.Saved);Assert.False(r.UnknownCommit);Assert.Null(r.ScopedResult);});
        Assert.True(queue.Blocked);Assert.Equal(0,queue.PendingCount);
        var commands=new[]{first.Command,between.Command,next,tail.Command};
        var owner=commands[applied];var result=receipts[applied].ScopedResult!;
        Assert.Equal(owner.Intent.Changes[0].Expected,owner.CreateInverse(f.Session,result,Guid.NewGuid()).Intent.Changes[0].Desired);
        Assert.Throws<InvalidOperationException>(()=>owner.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>failed.CreateInverse(f.Session,receipts[rejected].ScopedResult!,Guid.NewGuid()));
        queue.ResumeAfterReadback();Assert.Equal(2,calls.Count);
    }

}
