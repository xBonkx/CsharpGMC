using System.Diagnostics;
internal static class SqlR66NoteObservation
{
    internal const string Flag = "--r66-single-note-observation";
    internal static bool IsSupportedOptIn(IReadOnlyList<string> args) =>
        args.Count==2 && args[1]==Flag &&
        args[0] is "--sql-concurrency-baseline" or "--sql-concurrency-schema32-note-writer";
    internal static int SelfCheck()
    {
        if (!IsSupportedOptIn(["--sql-concurrency-baseline",Flag]) ||
            !IsSupportedOptIn(["--sql-concurrency-schema32-note-writer",Flag]) ||
            IsSupportedOptIn(["--sql-concurrency-schema32-review",Flag]) ||
            IsSupportedOptIn(["--sql-concurrency-baseline",Flag,Flag]) ||
            IsSupportedOptIn([Flag,"--sql-concurrency-baseline"]))
            throw new InvalidOperationException("R66 opt-in argument shape changed.");
        var calls=new List<string>();
        void Reject(string original,bool committed,string reread,string[] expectedCalls)
        {
            calls.Clear();
            var rejected=false;
            try
            {
                Observe("legacy",()=> { calls.Add("source"); return (0,original); },
                    (_,_)=> { calls.Add("commit"); return committed; },
                    ()=> { calls.Add("readback"); return reread; });
            }
            catch(InvalidOperationException) { rejected=true; }
            if(!rejected || !calls.SequenceEqual(expectedCalls))
                throw new InvalidOperationException("R66 failed observation escaped its expected phase.");
        }
        Reject("nonempty",true,Desired,["source"]);
        Reject("",false,Desired,["source","commit"]);
        Reject("",true,"different",["source","commit","readback"]);
        var confirmed=Observe("scoped",()=> (0,""),(_,_)=>true,()=>Desired);
        if(confirmed.Clients!=1 || !confirmed.ConfirmedCommit || confirmed.Actual!=Desired)
            throw new InvalidOperationException("R66 confirmation evidence changed.");
        var current="";
        var serial=ObserveSeries("legacy",()=> (0,current),(_,value)=>{current=value;return true;},()=>current);
        if(serial.Clients!=1 || !serial.Edits.Select(edit=>edit.Expected).SequenceEqual(SeriesValues) ||
            serial.Edits.Where((edit,index)=>index>0 && edit.Original!=serial.Edits[index-1].Actual).Any() ||
            serial.Edits.Any(edit=>edit.SourceMs<0 || edit.WriteAckMs<0 || edit.ReadbackMs<0) || current!="")
            throw new InvalidOperationException("R66 serial workload or phase evidence changed.");
        var writes=0;
        var driftRejected=false;
        try
        {
            ObserveSeries("scoped",()=> (0,writes==0?"":"peer drift"),
                (_,_)=>{writes++;return true;},()=>Desired);
        }
        catch(InvalidOperationException) { driftRejected=true; }
        if(!driftRejected || writes!=1)
            throw new InvalidOperationException("R66 series scheduled a write from a different predecessor.");
        F61NetworkSqlTrace.Sample Event(string phase,string kind,bool failed=false) =>
            new("r66_note/legacy/0/"+phase,kind,0,1,1d,failed,1);
        F61NetworkSqlTrace.Sample[] observed=
        [
            Event("source","command"),Event("source","commit"),
            Event("write","command"),Event("write","commit"),Event("readback","command")
        ];
        var provider=SummarizeProvider(serial,observed);
        if(!provider[0].Complete || provider[0].Source.Commits!=1 || provider[0].Write.Commits!=1 ||
            provider.Skip(1).Any(t=>t.Complete) ||
            SummarizeProvider(serial,observed.Append(Event("write","commit")))[0].Complete ||
            SummarizeProvider(serial,observed.Append(Event("write","command",true)))[0].Complete ||
            SummarizeProvider(serial,observed.Where(e=>e.Phase!="r66_note/legacy/0/readback"))[0].Complete ||
            SummarizeProvider(serial,observed,["r66_note/legacy/0/write"])[0].Complete ||
            !SummarizeProvider(serial,observed,["r66_note/scoped/0/write","setup"])[0].Complete)
            throw new InvalidOperationException("R66 provider phase evidence is incomplete or ambiguous.");
        Console.WriteLine("PASS R66 offline argument and observation self-check");
        return 0;
    }
    internal const string Desired = "S-01 R66 standalone probe";
    private static readonly string[] SeriesValues = [Desired, "S-01 R66 sample 2", "S-01 R66 sample 3", ""];
    internal sealed record Evidence(string Schema, string Mode, int Clients, string LogicalEdit,
        string Original, string Expected, string Actual, bool ConfirmedCommit, double ElapsedMs,
        double SourceMs, double WriteAckMs, double ReadbackMs);
    internal sealed record Series(string Schema,string Mode,int Clients,string LogicalEdit,Evidence[] Edits);

    internal static Series ObserveSeries<T>(string mode,Func<(T Basis,string? Original)> capture,
        Func<T,string,bool> write,Func<string?> readback,Action<string?>? setTracePhase=null)
    {
        var edits=new Evidence[SeriesValues.Length];
        var previous="";
        for(var i=0;i<SeriesValues.Length;i++)
        {
            edits[i]=ObserveStep(mode,previous,SeriesValues[i],capture,write,readback,i,setTracePhase);
            previous=edits[i].Actual;
        }
        return new("gmc-s01-serial-note-diagnostic-v1",mode,1,"primary:row-2500:note",edits);
    }

    internal static Evidence Observe<T>(string mode, Func<(T Basis,string? Original)> capture,
        Func<T,string,bool> write, Func<string?> readback) =>
        ObserveStep(mode,"",Desired,capture,write,readback);

    private static Evidence ObserveStep<T>(string mode,string expectedOriginal,string desired,
        Func<(T Basis,string? Original)> capture,Func<T,string,bool> write,Func<string?> readback,
        int sequence=0,Action<string?>? setTracePhase=null)
    {
        if (mode is not ("legacy" or "scoped")) throw new ArgumentException("Expected known note mode.",nameof(mode));
        var started=Stopwatch.GetTimestamp();
        var (basis,original)=Phase("source",capture);
        var captured=Stopwatch.GetTimestamp();
        if (!string.Equals(original,expectedOriginal,StringComparison.Ordinal))
            throw new InvalidOperationException("R66 spare position no longer matches the expected prior note.");
        if (!Phase("write",()=>write(basis,desired))) throw new InvalidOperationException("R66 note commit was not confirmed.");
        var acknowledged=Stopwatch.GetTimestamp();
        var actual=Phase("readback",readback);
        var verified=Stopwatch.GetTimestamp();
        if (!string.Equals(actual,desired,StringComparison.Ordinal))
            throw new InvalidOperationException("R66 authoritative note readback disagrees.");
        return new("gmc-s01-single-note-observation-v1",mode,1,"primary:row-2500:note",original!,
            desired,actual!,true,Stopwatch.GetElapsedTime(started,verified).TotalMilliseconds,
            Stopwatch.GetElapsedTime(started,captured).TotalMilliseconds,
            Stopwatch.GetElapsedTime(captured,acknowledged).TotalMilliseconds,
            Stopwatch.GetElapsedTime(acknowledged,verified).TotalMilliseconds);

        U Phase<U>(string name,Func<U> action)
        {
            setTracePhase?.Invoke(TraceKey(mode,sequence,name));
            try { return action(); }
            finally { setTracePhase?.Invoke(null); }
        }
    }

    private static string TraceKey(string mode,int sequence,string name) =>
        FormattableString.Invariant($"r66_note/{mode}/{sequence}/{name}");

    internal sealed record PhaseCounts(int Commands,int Commits,int Errors,int Unfinished);
    internal sealed record OperationTrace(int Sequence,PhaseCounts Source,PhaseCounts Write,
        PhaseCounts Readback,bool Complete);

    internal static OperationTrace[] SummarizeProvider(Series series,IEnumerable<F61NetworkSqlTrace.Sample> events,
        IEnumerable<string>? unfinishedPhases=null)
    {
        var prefix="r66_note/"+series.Mode+"/";
        var phases=events.Where(e=>e.Phase.StartsWith(prefix,StringComparison.Ordinal))
            .ToLookup(e=>e.Phase,StringComparer.Ordinal);
        var unfinished=(unfinishedPhases??[]).ToLookup(p=>p,StringComparer.Ordinal);
        return Enumerable.Range(0,series.Edits.Length).Select(i=>
        {
            var source=Count("source"); var write=Count("write"); var readback=Count("readback");
            // Read-only Snapshot transactions can commit in source/readback;
            // only the write phase can prove a fresh business commit.
            return new OperationTrace(i,source,write,readback,source.Commands>0 && write.Commands>0 &&
                readback.Commands>0 && write.Commits==1 && source.Errors+write.Errors+readback.Errors==0 &&
                source.Unfinished+write.Unfinished+readback.Unfinished==0);
            PhaseCounts Count(string name)
            {
                var key=TraceKey(series.Mode,i,name);
                var entries=phases[key];
                return new(entries.Count(e=>e.Kind=="command"&&!e.Failed),entries.Count(e=>e.Kind=="commit"&&!e.Failed),
                    entries.Count(e=>e.Failed || e.Kind is not ("command" or "commit")),unfinished[key].Count());
            }
        }).ToArray();
    }
}
