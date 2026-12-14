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
        Console.WriteLine("PASS R66 offline argument and observation self-check");
        return 0;
    }
    internal const string Desired = "S-01 R66 standalone probe";
    internal sealed record Evidence(string Schema, string Mode, int Clients, string LogicalEdit,
        string Original, string Expected, string Actual, bool ConfirmedCommit, double ElapsedMs);

    internal static Evidence Observe<T>(string mode, Func<(T Basis,string? Original)> capture,
        Func<T,string,bool> write, Func<string?> readback)
    {
        if (mode is not ("legacy" or "scoped")) throw new ArgumentException("Expected known note mode.",nameof(mode));
        var started=Stopwatch.GetTimestamp();
        var (basis,original)=capture();
        if (!string.Equals(original,"",StringComparison.Ordinal))
            throw new InvalidOperationException("R66 spare position must have the exact seed note.");
        if (!write(basis,Desired)) throw new InvalidOperationException("R66 note commit was not confirmed.");
        var actual=readback();
        if (!string.Equals(actual,Desired,StringComparison.Ordinal))
            throw new InvalidOperationException("R66 authoritative note readback disagrees.");
        return new("gmc-s01-single-note-observation-v1",mode,1,"primary:row-2500:note",original!,
            Desired,actual!,true,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
