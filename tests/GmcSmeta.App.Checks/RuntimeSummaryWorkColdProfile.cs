using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.ComponentModel;
using System.Windows.Controls;
using GmcSmeta.App;
namespace GmcSmeta.App.Checks;

// The existing native burst owns the SQL hold, gestures and exact receipt
// checks. This profile observes only the dispatcher thread in that same burst.
// No forced layout, synthetic edits, app method prewarming or per-event I/O.
internal sealed class RuntimeSummaryWorkColdProfile
{
    internal static bool IsProfile(string? side)=>side is "profile-before" or "profile-after";
    internal static (string Database,Guid Guid,string Deployment,Guid Epoch) Target(string side)=>side switch
    {
        // Restored from the checksum-verified ordinary same-row pre-install seed;
        // never accept caller-supplied database names or GUID/deployment/epoch.
        "profile-before"=>("GmcSmetaPilot_Test_Dot_Smr062ProfileBefore_20261227",Guid.Parse("b3f26d9f-2103-47bd-9a4e-e77c5ba3ac0d"),
            "cf746affbe7d4c53b620fd1d4667f109",Guid.Parse("205b1381-b65d-4632-ab50-e6b4d32bdd83")),
        "profile-after"=>("GmcSmetaPilot_Test_Dot_Smr062ProfileAfter_20261227",Guid.Parse("21f74940-b071-43ff-a8f6-a4288aaf8b38"),
            "0d4d31aaf31648f5a05a704d919cb114",Guid.Parse("010a7248-4de0-4a67-b188-9dc012b54c68")),
        _=>throw new InvalidOperationException("No reviewed cold SMR fixture")
    };

    private readonly List<RuntimeLargeSummaryWorkInputChecks.GestureProbe> gestures=new(6);
    private readonly List<CommitObservation> commits=new(6);
    private readonly int dispatcherThread=Environment.CurrentManagedThreadId;
    private readonly record struct Compilation(TimeSpan Time,long Methods);
    private static Compilation ReadCompilation()=>new(JitInfo.GetCompilationTime(currentThread:true),
        JitInfo.GetCompiledMethodCount(currentThread:true));
    internal RuntimeSummaryWorkColdProfile()
    {
        // Initialize only the profiling counters. Do not execute/prepare any
        // method from the application's editor, price, projection or WPF layout.
        _=ReadCompilation();
    }
    internal RuntimeLargeSummaryWorkInputChecks.GestureProbe Gesture(DataGrid grid,long id,string field,int index)
    {
        var probe=new RuntimeLargeSummaryWorkInputChecks.GestureProbe(grid,id,field,index);
        gestures.Add(probe);return probe;
    }
    internal CommitObservation ObserveCommit(DataGrid grid,EstimateView.SummaryRow row,
        EstimateView.SummaryRow header,EstimateView.SummaryRow total)
    {
        var result=new CommitObservation(grid,row,header,total,dispatcherThread);
        commits.Add(result);return result;
    }
    internal void Report()
    {
        static string F(double value)=>value.ToString("F2",CultureInfo.InvariantCulture);
        for(int i=0;i<gestures.Count;i++)
        {
            var p=gestures[i];
            Console.WriteLine($"SMR062_PROFILE_PHASE n={p.Index+1} row={p.Id} field={p.Field} realized={p.InitiallyVisible} "+
                string.Join(" ",p.Timings.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>$"{x.Key}_ms={F(x.Value)}")));
            if(i>=commits.Count)continue;
            var c=commits[i];
            if(!c.Finished)continue;
            Console.WriteLine($"SMR062_PROFILE_COMMIT n={p.Index+1} thread={dispatcherThread} elapsed_ms={F(c.ElapsedMs)} ui_jit_ms={F(c.JitMs)} ui_jit_methods={c.JitMethods} layout_callbacks={c.Layouts} "+
                string.Join(" ",Enumerable.Range(0,3).Select(k=>$"{CommitObservation.Labels[k]}_notifications={c.Counts[k]} {CommitObservation.Labels[k]}_last_ms={F(c.LastMs(k))}")));
        }
        // Phase scopes are nested/inclusive, not independent samples to sum.
        // JIT counts cover actual dispatcher execution including diagnostic callbacks;
        // last_ms is when an observer received the notification, not its CPU cost.
        Console.WriteLine("SMR062_PROFILE_NOTE nested_inclusive=true diagnostic_callbacks_included=true notification_stamps_not_cost=true");
    }

    internal sealed class CommitObservation:IDisposable
    {
        internal static readonly string[] Labels=["row","group","total"];
        private readonly DataGrid grid;
        private readonly EstimateView.SummaryRow[] rows;
        private readonly int thread;
        internal readonly int[] Counts=new int[3];
        private readonly long[] last=new long[3];
        private readonly PropertyChangedEventHandler handler;
        private long started,ended;
        private Compilation compilationBefore,compilationAfter;
        private bool active;
        internal bool Finished{get;private set;}
        internal int Layouts{get;private set;}
        internal double ElapsedMs=>Stopwatch.GetElapsedTime(started,ended).TotalMilliseconds;
        internal double JitMs=>(compilationAfter.Time-compilationBefore.Time).TotalMilliseconds;
        internal long JitMethods=>compilationAfter.Methods-compilationBefore.Methods;
        internal double LastMs(int i)=>Counts[i]==0?0:Stopwatch.GetElapsedTime(started,last[i]).TotalMilliseconds;
        internal CommitObservation(DataGrid grid,EstimateView.SummaryRow row,EstimateView.SummaryRow group,
            EstimateView.SummaryRow total,int thread)
        {
            this.grid=grid;rows=[row,group,total];this.thread=thread;
            handler=Changed;foreach(var r in rows)r.PropertyChanged+=handler;grid.LayoutUpdated+=Layout;
        }
        internal void Begin()
        {
            RequireThread();
            compilationBefore=ReadCompilation();
            started=Stopwatch.GetTimestamp();active=true;
        }
        private void RequireThread()
        {
            if(Environment.CurrentManagedThreadId!=thread)throw new InvalidOperationException("SMR profile changed UI thread");
        }
        private void Changed(object? sender,PropertyChangedEventArgs args)
        {
            if(!active)return;
            for(int i=0;i<rows.Length;i++)if(ReferenceEquals(sender,rows[i]))
            {Counts[i]++;last[i]=Stopwatch.GetTimestamp();return;}
        }
        private void Layout(object? sender,EventArgs args){if(active)Layouts++;}
        internal void Finish()
        {
            if(!active)return;
            ended=Stopwatch.GetTimestamp();active=false;
            RequireThread();compilationAfter=ReadCompilation();Finished=true;
        }
        public void Dispose()
        {
            if(active)Finish();
            foreach(var r in rows)r.PropertyChanged-=handler;
            grid.LayoutUpdated-=Layout;
        }
    }
}
