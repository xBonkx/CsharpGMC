using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RepeatedTotalsPnrReadbackTests
{
    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand entry) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new(entry.Intent,entry.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task BothInputsAreAdmittedBeforeAckButOnlyConfirmedPredecessorCanAdvanceAndUndo(bool vatTop, bool restoreOriginal)
    {
        const SqlTotalsArticle pnr = SqlTotalsArticle.PnrAmount;
        var f = OwnTotalsBothClientReadbackTests.Publish(vatTop,"sum",2);
        var first = f.Write(pnr,45.125875m);
        var a = first.Command.Intent.Changes[0];
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var seen = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,entry =>
        {
            seen.Add(entry.Intent.OperationId);
            if (entry.Adapter is SqlTotalsArticleCommand { RequiresParentSeriesProof:true } dependent)
                Assert.NotNull(dependent.DirectPnrAcknowledgement());
            return Task.FromResult(Confirm(entry));
        }));
        var one = queue.EnqueueScoped(SqlWriteExecutor.Prepare(first.Command.Intent,first.Command),gate.Reserve());
        var next = SqlTotalsArticleCommand.FollowingPnr(first.Command.FixtureNonce!,first.Before,first.Command,one,
            Guid.NewGuid(),f.Session,restoreOriginal ? Money.FromDouble((double)a.Expected.Value!) : 97.987655m);
        var b = next.Intent.Changes[0];
        var two = queue.EnqueueScoped(SqlWriteExecutor.Prepare(next.Intent,next),gate.Reserve());
        Assert.False(one.IsCompleted); Assert.False(two.IsCompleted);
        Assert.Null(next.DirectPnrAcknowledgement()); Assert.Empty(seen);
        Assert.Equal(a.Desired,b.Expected);
        Assert.Contains(next.Intent.Expectations,x => x.Target.Field=="pnr_fifo_previous" &&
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
        var final = f.Before.ToArray(); final[(int)pnr] = b.Desired;
        var reads = 0;
        SqlTotalsArticleOriginal Fresh() { reads++; return f.Capture(final); }
        var result = Assert.IsType<SqlServerCostTotals.OwnedTotals>(batch.ProjectPublication(window,Fresh,basis));
        Assert.Equal(f.Full(final).Document,result.Parent!.Totals);
        Assert.True(f.Full(final).Grid.SameTotals(result.Totals));
        Assert.Same(parent.Rows,result.Parent.Rows); Assert.Equal(1,reads);
        Assert.Null(batch.ProjectPublication(window with { HistoryLost=true },Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(f.Event(second,12)),Fresh,basis));
        Assert.Null(batch.ProjectPublication(f.Window(f.Event(f.Write(pnr,61m),11),f.Event(second,12)),Fresh,basis));
        Assert.Null(batch.ProjectPublication(window,Fresh,basis with { Writes=[(next,second.Result.Receipt!)] }));
        Assert.Equal(1,reads);
        final[(int)pnr]=a.Desired;
        Assert.Null(batch.ProjectPublication(window,Fresh,basis));
        var undo2 = next.CreateInverse(f.Session,second.Result,Guid.NewGuid());
        var undo1 = first.Command.CreateInverse(f.Session,first.Result,Guid.NewGuid());
        Assert.False(undo2.RequiresParentSeriesProof); Assert.DoesNotContain(undo2.Intent.Expectations,x=>x.Target.Field=="pnr_fifo_previous");
        Assert.Equal(b.Desired,undo2.Intent.Changes[0].Expected); Assert.Equal(a.Desired,undo2.Intent.Changes[0].Desired);
        Assert.Equal(a.Desired,undo1.Intent.Changes[0].Expected); Assert.Equal(a.Expected,undo1.Intent.Changes[0].Desired);
    }

    [Theory]
    [InlineData(SqlWriteExecutionState.Rejected)]
    [InlineData(SqlWriteExecutionState.Unconfirmed)]
    public async Task FailureOrUnknownStopsFollowingInputBeforeDispatch(SqlWriteExecutionState state)
    {
        var f = OwnTotalsBothClientReadbackTests.Publish(false,"sum",2);
        var first=f.Write(SqlTotalsArticle.PnrAmount,45m);
        var gate = new OrderedWriteGate(); using var hold = gate.Reserve(); await hold.WaitAsync();
        var calls=0;
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(f.Session,first.Published.ProtocolEpoch,_ =>
            { calls++; return Task.FromResult(new SqlWriteExecutionResult(state)); }));
        var one=queue.EnqueueScoped(SqlWriteExecutor.Prepare(first.Command.Intent,first.Command),gate.Reserve());
        var second=SqlTotalsArticleCommand.FollowingPnr(first.Command.FixtureNonce!,first.Before,first.Command,one,
            Guid.NewGuid(),f.Session,56m);
        var two=queue.EnqueueScoped(SqlWriteExecutor.Prepare(second.Intent,second),gate.Reserve());
        hold.Dispose();
        var ack=await Task.WhenAll(one,two).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1,calls); Assert.All(ack,x=>Assert.False(x.Saved)); Assert.Null(second.DirectPnrAcknowledgement());
        var replay=Task.FromResult(ContractCellSaveQueue.Receipt.Success("") with
            { ScopedIntent=first.Command.Intent,ScopedResult=new(SqlWriteExecutionState.ConfirmedApplied,first.Result.Receipt,alreadyRecorded:true) });
        Assert.Null(SqlTotalsArticleCommand.FollowingPnr(first.Command.FixtureNonce!,first.Before,first.Command,replay,
            Guid.NewGuid(),f.Session,56m).DirectPnrAcknowledgement());
    }
}
