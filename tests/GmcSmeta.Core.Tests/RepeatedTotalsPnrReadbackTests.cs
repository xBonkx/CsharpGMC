using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RepeatedTotalsPnrReadbackTests
{
    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand entry) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new(entry.Intent,entry.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount,true, false)]
    [InlineData(SqlTotalsArticle.PnrAmount,false, false)]
    [InlineData(SqlTotalsArticle.PnrAmount,true, true)]
    [InlineData(SqlTotalsArticle.TransportAmount,false, true)]
    [InlineData(SqlTotalsArticle.TransportAmount,true, false)]
    [InlineData(SqlTotalsArticle.SmrAmount,false, false)]
    [InlineData(SqlTotalsArticle.SmrAmount,true, true)]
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
                Assert.NotNull(dependent.DirectSaleAcknowledgement());
            return Task.FromResult(Confirm(entry));
        }));
        var one = queue.EnqueueScoped(SqlWriteExecutor.Prepare(first.Command.Intent,first.Command),gate.Reserve());
        var next = SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,first.Command,one,
            Guid.NewGuid(),f.Session,restoreOriginal ? Money.FromDouble((double)a.Expected.Value!) : 97.987655m);
        var b = next.Intent.Changes[0];
        var preview = f.Grid.PreviewLine(article switch { SqlTotalsArticle.PnrAmount => "pnr", SqlTotalsArticle.TransportAmount => "trans", _ => "smr" },"sell",Money.FromDouble((double)b.Desired.Value!));
        var proposed = f.Before.ToArray(); proposed[(int)article] = b.Desired;
        Assert.True(f.Full(proposed).Grid.SameTotals(preview));
        var two = queue.EnqueueScoped(SqlWriteExecutor.Prepare(next.Intent,next),gate.Reserve());
        Assert.False(one.IsCompleted); Assert.False(two.IsCompleted);
        Assert.Null(next.DirectSaleAcknowledgement()); Assert.Empty(seen);
        Assert.Equal(a.Desired,b.Expected);
        if (article == SqlTotalsArticle.PnrAmount)
        {
            var oldLink = new SqlWriteExpectation(new(SqlWriteEntity.Contract,first.Before.ContractId,"pnr_fifo_previous"),
                SqlWriteValue.From(first.Command.Intent.OperationId.ToString("N")+":"+first.Command.Intent.RequestFingerprint));
            var legacy = new SqlWriteIntent(next.Intent.OperationId,f.Session,next.Intent.Kind,[b],
                first.Before.Dependencies([article]).Append(oldLink),protocolEpoch:first.Published.ProtocolEpoch);
            Assert.Equal(legacy.RequestFingerprint,next.Intent.RequestFingerprint);
        }
        string link = article switch { SqlTotalsArticle.PnrAmount => "pnr_fifo_previous", SqlTotalsArticle.TransportAmount => "transport_fifo_previous", _ => "smr_fifo_previous" };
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
    public async Task ContinuousEditsUseEveryOwnReceiptAndOneTerminalRead(SqlTotalsArticle article,SqlWriteExecutionState secondState)
    {
        var f = OwnTotalsBothClientReadbackTests.Publish(true,"sum",4);
        var first = f.Write(article,45.125875m);
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var calls = 0;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,entry =>
        {
            if (++calls == 2 && secondState != SqlWriteExecutionState.ConfirmedApplied) return Task.FromResult(new SqlWriteExecutionResult(secondState));
            if (entry.Adapter is SqlTotalsArticleCommand { RequiresParentSeriesProof:true } dependent)
                Assert.NotNull(dependent.DirectSaleAcknowledgement());
            return Task.FromResult(Confirm(entry));
        }));
        var commands = new List<SqlTotalsArticleCommand>();
        var pending = new List<Task<ContractCellSaveQueue.Receipt>>();
        foreach (decimal? value in new decimal?[]{45.125875m,81.5m,article == SqlTotalsArticle.SmrAmount ? null : 45.125875m,0m})
        {
            var cmd = commands.Count == 0 ? first.Command :
                SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,commands[^1],pending[^1],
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
            Assert.Null(commands[2].DirectSaleAcknowledgement());
            return;
        }
        Assert.Equal(4,calls);
        var steps = commands.Select((c,i) => first with {Command=c,Result=acks[i].ScopedResult!}).ToArray();
        var batch = Assert.IsType<SqlServerCostTotals.OwnExpense>(ledger);
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,1,f.Session,commands[1],acks[1],steps[1].Result.Receipt!));
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,0,f.Session,commands[0],acks[0] with {UnknownCommit=true},steps[0].Result.Receipt!));
        Assert.Null(SqlServerCostTotals.OwnExpense.AppendDirectFifo(source,null,0,f.Session,commands[0],acks[0],steps[1].Result.Receipt!));
        Assert.False(commands[1].CanPrecedeSale(article,f.Capture(f.Before),f.Session)); // identical values, different publication
        Assert.False(commands[1].CanPrecedeSale(article,first.Before,Guid.NewGuid()));
        var other = f.Write(article == SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount,61m);
        Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,
            first.Before,article,other.Command,pending[0],Guid.NewGuid(),f.Session,60m));
        Assert.Null(SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,first.Command,
            pending[1],Guid.NewGuid(),f.Session,60m).DirectSaleAcknowledgement()); // genuine receipt of a different write
        Assert.Null(Assert.IsType<SqlServerCostTotals.OwnExpense>(other.PairWith(steps[0])).PairWith(steps[1])); // no mixed prefix
        var events = steps.Select((s,i) => f.Event(s,11+i)).ToArray();
        var final = f.Before.ToArray(); final[(int)article] = commands[^1].Intent.Changes[0].Desired;
        var parent = new EstimateDocument(10,"КП","КП","","",first.Document!.Form,first.Document.VatRate,true,false,"",
            0,first.Document.Positions,[],[],first.Document)
            { SmrMode="sum",RoundRows=true,Statistics=new(first.Document.Materials,first.Document.Smr,0m) };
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
        if (article == SqlTotalsArticle.SmrAmount)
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

    [Fact]
    public void PercentModeDoesNotAdmitExtendedRepeat()
    {
        const SqlTotalsArticle article = SqlTotalsArticle.PnrAmount;
        var f = OwnTotalsBothClientReadbackTests.Publish(false,"percent",1);
        var first=f.Write(article,45m);
        var pending=new TaskCompletionSource<ContractCellSaveQueue.Receipt>();
        var second=SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,first.Command,pending.Task,
            Guid.NewGuid(),f.Session,56m);
        var transport=f.Write(SqlTotalsArticle.TransportAmount,45m);
        Assert.False(transport.Command.CanPrecedeSale(SqlTotalsArticle.TransportAmount,transport.Before,f.Session));
        Assert.False(first.Command.CanPrecedeSale(SqlTotalsArticle.TransportAmount,first.Before,f.Session));
        var group=SqlTotalsArticleCommand.CreateOwnedSchema32(first.Command.FixtureNonce!,first.Before,Guid.NewGuid(),f.Session,
            new Dictionary<SqlTotalsArticle,decimal?> { [SqlTotalsArticle.PnrAmount]=2m,[SqlTotalsArticle.TransportAmount]=3m },Guid.NewGuid());
        Assert.False(group.CanPrecedeSale(article,first.Before,f.Session));
        Assert.False(second.CanPrecedeSale(article,first.Before,f.Session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,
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
        var second=SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,first.Command,one,
            Guid.NewGuid(),f.Session,56m);
        var two=queue.EnqueueScoped(SqlWriteExecutor.Prepare(second.Intent,second),gate.Reserve());
        hold.Dispose();
        var ack=await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1,calls); Assert.All(ack,x=>Assert.False(x.Saved)); Assert.Null(second.DirectSaleAcknowledgement());
        var replay=Task.FromResult(ContractCellSaveQueue.Receipt.Success("") with
            { ScopedIntent=first.Command.Intent,ScopedResult=new(SqlWriteExecutionState.ConfirmedApplied,first.Result.Receipt,alreadyRecorded:true) });
        Assert.Null(SqlTotalsArticleCommand.FollowingSale(first.Command.FixtureNonce!,first.Before,article,first.Command,replay,
            Guid.NewGuid(),f.Session,56m).DirectSaleAcknowledgement());
    }
}
