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
    internal static bool NotifyPairEnabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_NOTIFY_PAIR_062")=="1";
    internal static (string Database,Guid Guid,string Deployment,Guid Epoch) Target(string side)
    {
        if(NotifyPairEnabled)return side switch
        {
            "profile-before"=>("GmcSmetaPilot_Test_Dot_Smr062NotifyBefore_20261227",Guid.Parse("5efe4668-d3a4-47f3-9e4c-16cc4120c8ef"),
                "efde103e00f142e19e416f17a634c9fe",Guid.Parse("e2b7f510-aadb-4038-93ce-2df062fb4727")),
            "profile-after"=>("GmcSmetaPilot_Test_Dot_Smr062NotifyAfter_20261227",Guid.Parse("6056f709-3149-4b0d-a474-432574f7b2dd"),
                "6c06e20db387452898161a605f44b73e",Guid.Parse("fa533ae5-fa55-468d-8823-7dc661e74a3c")),
            _=>throw new InvalidOperationException("No reviewed SMR notification fixture")
        };
        return side switch
    {
        // Restored from the checksum-verified ordinary same-row pre-install seed;
        // never accept caller-supplied database names or GUID/deployment/epoch.
        "profile-before"=>("GmcSmetaPilot_Test_Dot_Smr062ProfileBefore_20261227",Guid.Parse("b3f26d9f-2103-47bd-9a4e-e77c5ba3ac0d"),
            "cf746affbe7d4c53b620fd1d4667f109",Guid.Parse("205b1381-b65d-4632-ab50-e6b4d32bdd83")),
        "profile-after"=>("GmcSmetaPilot_Test_Dot_Smr062ProfileAfter_20261227",Guid.Parse("21f74940-b071-43ff-a8f6-a4288aaf8b38"),
            "0d4d31aaf31648f5a05a704d919cb114",Guid.Parse("010a7248-4de0-4a67-b188-9dc012b54c68")),
        _=>throw new InvalidOperationException("No reviewed cold SMR fixture")
        };
    }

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

    // The full held series, not just the synchronous Enter callbacks. Compare
    // the actual overlay's bound amounts, including unrounded margin decimals.
    // These are observations only; no row values or binding state are altered.
    internal sealed class NotifySeries:IDisposable
    {
        private readonly record struct Amounts(string MaterialCost,string MaterialSell,string WorkCost,string WorkSell,
            string TotalCost,string TotalSell,string MaterialMargin,string WorkMargin,bool MaterialNegative,bool WorkNegative,
            decimal MaterialLegacy,decimal WorkLegacy)
        {
            internal static Amounts From(EstimateView.SummaryRow row)
            {
                var value=row.ShownMoney.Value;
                return new(value.MCostText,value.MSellText,value.WCostText,value.WSellText,row.PreviewTotalCostText,
                    row.PreviewTotalSellText,value.MatMarginText,value.WorkMarginText,value.MatMarginNeg,value.WorkMarginNeg,
                    value.MatLegacyMargin,value.WorkLegacyMargin);
            }
        }
        private readonly Dictionary<EstimateView.SummaryRow,Amounts> observations=new(ReferenceEqualityComparer.Instance);
        private readonly PropertyChangedEventHandler handler;
        private bool retired;
        internal int Changed{get;private set;}
        internal int Redundant{get;private set;}
        internal NotifySeries(IEnumerable<EstimateView.SummaryRow> rows)
        {
            handler=Observe;
            foreach(var row in rows){observations.Add(row,Amounts.From(row));row.PropertyChanged+=handler;}
        }
        private void Observe(object? sender,PropertyChangedEventArgs args)
        {
            if(retired || args.PropertyName!=nameof(EstimateView.SummaryRow.ShownMoney) ||
                sender is not EstimateView.SummaryRow row || !observations.TryGetValue(row,out var previous))return;
            var next=Amounts.From(row);
            if(next==previous)Redundant++;else Changed++;
            observations[row]=next;
        }
        internal void Finish()
        {
            if(retired)return;
            retired=true;
            foreach(var r in observations.Keys)r.PropertyChanged-=handler;
        }
        internal bool Report(string side,int edits,int expectedRows)
        {
            bool pass=retired&&observations.Count==expectedRows&&Changed==edits*expectedRows &&
                (side=="profile-before"?Redundant>0:Redundant==0);
            Console.WriteLine($"SMR062_NOTIFY side={side} owners={observations.Count} changed={Changed} exact_equal={Redundant} includes_raw_margin=true entire_held_series=true pass={pass}");
            return pass;
        }
        public void Dispose()=>Finish();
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
