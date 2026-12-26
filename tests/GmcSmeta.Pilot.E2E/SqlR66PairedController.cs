using System.Diagnostics;

/// <summary>Owned-fixture paired request controller; never opens or changes SQL itself.</summary>
internal static class SqlR66PairedController
{
    internal sealed record Target(long ContractId,long PositionId);
    internal sealed record Client<T>(Guid FixtureIdentity,object LeaseIdentity,Target Target,
        Func<CancellationToken,Task<(T Basis,string Original)>> Capture,
        Func<T,string,CancellationToken,Task<bool>> Commit,
        Func<CancellationToken,Task<string>> ReadBack);
    internal sealed record Edit(int Sequence,int Client,Target Target,string Original,string Expected,string Actual,
        long RequestStart,long RequestEnd);
    internal sealed record Pair(Edit Left,Edit Right,bool RequestIntervalsOverlap);
    internal sealed record Failure(int Client,int Sequence,string Phase,string ErrorType);

    internal static int SelfCheck()
    {
        var fixture=Guid.NewGuid();
        var commits=new int[31];
        var ready=Enumerable.Range(0,31).Select(_=>new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        Client<int> Fake(int client,bool drift=false)
        {
            var value="";
            var next=0;
            return new(fixture,new object(),new(client+1,client+100),
                _=>Task.FromResult((next,drift && next==1?"other":value)),
                async (sequence,desired,ct)=>
                {
                    if(Interlocked.Increment(ref commits[sequence])==2) ready[sequence].TrySetResult(true);
                    await ready[sequence].Task.WaitAsync(ct).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromMilliseconds(1),ct).ConfigureAwait(false);
                    value=desired;
                    next++;
                    return true;
                },_=>Task.FromResult(value));
        }
        var left=Fake(0); var right=Fake(1);
        var measured=Run(left,right,30,TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        if(measured.Length!=30 || measured[0].Left.Sequence!=1 ||
            measured.Any(p=>p.Left.Actual!=p.Left.Expected || p.Right.Actual!=p.Right.Expected ||
                !p.RequestIntervalsOverlap) || commits.Any(count=>count!=2))
            throw new InvalidOperationException("R66 paired pure request fixture lost overlap or write evidence.");
        bool refusedLease=false,refusedBudget=false;
        try { _=Run(left,right with {LeaseIdentity=left.LeaseIdentity},30,TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
        catch(ArgumentException) { refusedLease=true; }
        try { _=Run(left,right,29,TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
        catch(ArgumentOutOfRangeException) { refusedBudget=true; }
        if(!refusedLease || !refusedBudget)
            throw new InvalidOperationException("R66 paired pure lease/budget checks did not refuse.");
        // In the drift case both first callbacks share the same in-process
        // rendezvous; the second write may not start after a changed original.
        Array.Clear(commits);
        for(var i=0;i<ready.Length;i++) ready[i]=new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool refusedDrift=false;
        var failures=new System.Collections.Concurrent.ConcurrentBag<Failure>();
        try { _=Run(Fake(0),Fake(1,true),30,TimeSpan.FromSeconds(15),observeFailure:failures.Add).GetAwaiter().GetResult(); }
        catch(InvalidOperationException) { refusedDrift=true; }
        if(!refusedDrift || commits[0]!=2 || commits.Skip(1).Any(count=>count!=0) ||
            !failures.Any(f=>f is {Client:1,Sequence:1,Phase:"predecessor",ErrorType:"InvalidOperationException"}))
            throw new InvalidOperationException("R66 paired drift was not safely stopped.");
        Console.WriteLine("PASS R66 offline paired controller");
        return 0;
    }

    internal static async Task<Pair[]> Run<T>(Client<T> left,Client<T> right,int measuredEdits,
        TimeSpan timeout,CancellationToken cancellation=default,Action<Failure>? observeFailure=null)
    {
        if(left.FixtureIdentity==Guid.Empty || left.FixtureIdentity!=right.FixtureIdentity ||
            left.LeaseIdentity is null || right.LeaseIdentity is null ||
            ReferenceEquals(left.LeaseIdentity,right.LeaseIdentity) ||
            left.Target is not {ContractId:>0,PositionId:>0} || right.Target is not {ContractId:>0,PositionId:>0} ||
            left.Target.ContractId==right.Target.ContractId || left.Target.PositionId==right.Target.PositionId)
            throw new ArgumentException("Distinct owned-fixture leases and targets are required.");
        if(measuredEdits is < 30 or > 100)
            throw new ArgumentOutOfRangeException(nameof(measuredEdits));
        if(timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(timeout);
        using var barrier=new Barrier(2);
        var trace=new[]{new Edit[measuredEdits+1],new Edit[measuredEdits+1]};
        Task Worker(Client<T> client,int index)=>Task.Run(async ()=>
        {
            var previous="";
            var sequence=0;
            var phase="start";
            try
            {
                for(;sequence<=measuredEdits;sequence++)
                {
                    phase="capture";
                    stop.Token.ThrowIfCancellationRequested();
                    var (basis,original)=await client.Capture(stop.Token).ConfigureAwait(false);
                    phase="predecessor";
                    if(!string.Equals(previous,original,StringComparison.Ordinal))
                        throw new InvalidOperationException("R66 exact predecessor changed.");
                    var desired=FormattableString.Invariant($"S-01 R66 pair {index}:{sequence}");
                    phase="start-barrier";
                    barrier.SignalAndWait(stop.Token);
                    phase="write";
                    var started=Stopwatch.GetTimestamp();
                    var confirmed=await client.Commit(basis,desired,stop.Token).ConfigureAwait(false);
                    var ended=Stopwatch.GetTimestamp();
                    if(!confirmed) throw new InvalidOperationException("R66 operation was not confirmed.");
                    phase="readback";
                    var actual=await client.ReadBack(stop.Token).ConfigureAwait(false);
                    if(!string.Equals(actual,desired,StringComparison.Ordinal))
                        throw new InvalidOperationException("R66 readback changed.");
                    trace[index][sequence]=new(sequence,index,client.Target,original,desired,actual,started,ended);
                    previous=actual;
                    phase="end-barrier";
                    barrier.SignalAndWait(stop.Token);
                }
            }
            catch(Exception error)
            {
                stop.Cancel();
                // Only safe synthetic identity/phase evidence; never a SQL error message or values.
                observeFailure?.Invoke(new(index,sequence,phase,error.GetType().Name));
                throw;
            }
        });
        // Do not return or dispose the fixture until both workers have stopped.
        // Cancellation bounds cooperative callbacks; never abandon an in-flight commit.
        await Task.WhenAll(Worker(left,0),Worker(right,1)).ConfigureAwait(false);
        return Enumerable.Range(1,measuredEdits).Select(i=>
        {
            var l=trace[0][i]; var r=trace[1][i];
            return new Pair(l,r,Math.Max(l.RequestStart,r.RequestStart)<Math.Min(l.RequestEnd,r.RequestEnd));
        }).ToArray();
    }
}
