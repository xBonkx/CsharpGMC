using System.Diagnostics;
using System.Globalization;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// The large fixture reuses the common real Summary work burst runner. Only
// exact restored identity and the additional 2500 unchanged native roots
// differ from the previously verified 47-root ordinary work seed.
internal static class RuntimeLargeSummaryWorkInputChecks
{
    internal static bool Diagnostic=>Enabled&&Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE_NATIVE_PHASES")=="1";
    internal static bool SharedDisplayExpected=>Diagnostic&&Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE_SHARED_DISPLAY")=="1";
    internal static string Database=>SharedDisplayExpected?"GmcSmetaPilot_Test_Dot_LargeSummaryWork3_20261226":
        Diagnostic?"GmcSmetaPilot_Test_Dot_LargeSummaryWork2_20261226":"GmcSmetaPilot_Test_Dot_LargeSummaryWork_20261226";
    internal static Guid DatabaseGuid=>Guid.Parse(SharedDisplayExpected?"78e8b168-dd31-4a64-a5d8-808d49e3f587":
        Diagnostic?"c4ad5257-1a4a-4c93-a6bc-1df3612a3101":"f43c8472-98a1-45c2-b0ad-5f35eb2510de");
    internal static Guid Epoch=>Guid.Parse(SharedDisplayExpected?"8707591f-f910-476a-b6e4-d70c2516a0b5":
        Diagnostic?"fadd885f-7e7e-452d-9d71-8c395aa17278":"9a1de9ea-318c-426a-a78f-4242c4ca55e9");
    internal static string Deployment=>SharedDisplayExpected?"bbcc3c789b994578af8d6a390a747f71":
        Diagnostic?"5af15f138cdd4400ad311145947fe6b9":"e1c9b9a529564a32a09e9d22a1ece9f4";
    internal const int Document=30072,NativeRootCount=2547;
    internal const string SmrMode="pos";
    internal static readonly long[] Ids=RuntimeOrdinarySummaryWorkBurst30Checks.Ids;
    internal static bool Enabled=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE")=="1";

    // Buffer the exact routed input stages in the existing observer; no CSV or
    // console output, artificial waits, forced layout or fake editor readiness.
    private static readonly List<GestureProbe> probes=[];
    internal static GestureProbe? BeginGesture(DataGrid grid,long id,string field,int index)
    {
        if(!Diagnostic)return null;
        var probe=new GestureProbe(grid,id,field,index);
        probes.Add(probe);return probe;
    }
    internal static IDisposable? MeasureCheck(int index)=>Diagnostic&&probes.Count>index
        ?probes[index].Phase("held_validation"):null;
    internal static void ReportDiagnostics()
    {
        if(!Diagnostic)return;
        foreach(var probe in probes)
            Console.WriteLine($"LARGE_SUMMARY_WORK_PHASE i={probe.Index+1} row={probe.Id} field={probe.Field} target_realized={probe.InitiallyVisible} "+
                string.Join(" ",probe.Timings.OrderBy(p=>p.Key).Select(p=>$"{p.Key}_ms={p.Value.ToString("F2",CultureInfo.InvariantCulture)}")));
        if(SharedDisplayExpected)Console.WriteLine($"LARGE_SUMMARY_SINGLE_WORK_DISPLAY gestures={probes.Count} maps={probes.Sum(p=>p.Count("summary_single_work_map"))} exact_scalar_ref_reused={probes.Sum(p=>p.Count("summary_single_work_reuse"))} fallback_maps={probes.Sum(p=>p.Count("summary_combined_money_map"))} pass={SharedDisplayVerified()}");
    }
    internal static bool SharedDisplayVerified()=>!SharedDisplayExpected||probes.Count==30&&probes.All(p=>
        p.Count("summary_single_work_map")==1&&p.Count("summary_single_work_reuse")==1&&p.Count("summary_combined_money_map")==0);
    internal sealed class GestureProbe:IDisposable
    {
        private readonly IDisposable observer;
        internal readonly int Index;
        internal readonly long Id;
        internal readonly string Field;
        internal bool InitiallyVisible;
        internal readonly Dictionary<string,double> Timings=new(StringComparer.Ordinal);
        private readonly Dictionary<string,int> counts=new(StringComparer.Ordinal);
        internal int Count(string name)=>counts.GetValueOrDefault(name);
        internal GestureProbe(DataGrid grid,long id,string field,int index)
        {
            Id=id;Field=field;Index=index;
            observer=GridEditInteraction.ObserveInputPhases(grid,Record);
        }
        private void Record(string phase,double milliseconds)
        {
            Timings[phase]=Timings.GetValueOrDefault(phase)+milliseconds;
            counts[phase]=counts.GetValueOrDefault(phase)+1;
        }
        internal void RecordPhase(string phase,double milliseconds)=>Record(phase,milliseconds);
        internal void TargetVisible(bool visible)=>InitiallyVisible=visible;
        internal IDisposable Phase(string name)=>new Timing(this,name);
        public void Dispose()=>observer.Dispose();
        private sealed class Timing(GestureProbe owner,string name):IDisposable
        {
            private readonly long started=Stopwatch.GetTimestamp();
            private bool disposed;
            public void Dispose()
            {
                if(disposed)return;disposed=true;
                owner.Record(name,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    internal static bool MatchesSeed(IReadOnlyDictionary<(long,string),SqlWriteValue> original)
    {
        if(!Enabled || !original.Keys.Select(k=>k.Item1).Distinct().Order().SequenceEqual(
            Enumerable.Range(71124,47).Concat(Enumerable.Range(81362,2500)).Select(id=>(long)id)))return false;
        bool Match(long id,string field,object? value)=>
            original.TryGetValue((id,field),out var actual)&&actual.MatchesNative(value);
        bool PlainText(long id,string field)=>original.TryGetValue((id,field),out var actual) &&
            actual.Value is null or "" or "{}";
        bool ExactId(long id,string field,long value)=>Match(id,field,value)||Match(id,field,checked((int)value));
        bool Plain(long id)=>Match(id,"parent_id",null)&&Match(id,"stage_src",null)&&
            Match(id,"out_of_kp",false)&&Match(id,"area_manual",null)&&PlainText(id,"formulas")&&PlainText(id,"extra_json")&&
            new[]{"procurement_count","child_count","linked_count","act_count","shipment_count","movement_count"}
                .All(field=>Match(id,field,0L));
        foreach(var id in Enumerable.Range(71124,47).Select(v=>(long)v))
            if(!Plain(id))return false;
        foreach(var id in Enumerable.Range(81362,2500).Select(v=>(long)v))
            if(!Plain(id)||!ExactId(id,"system_id",42952)||!Match(id,"qty",1d)||!Match(id,"price",1d)||
                !Match(id,"purchase_price",0d)||!Match(id,"work_price",0d)||
                !Match(id,"work_cost",null)||!Match(id,"work_sell",null))return false;
        // The large backup preserves the same exact native SMR rates as the
        // earlier ordinary dataset. Reuse its original proof, not another seed.
        var original47=original.Where(x=>x.Key.Item1 is >=71124 and <=71170)
            .ToDictionary(x=>x.Key,x=>x.Value);
        return RuntimeOrdinarySummaryWorkBurst30Checks.MatchesSeed(original47,exactLarge:true);
    }
}
