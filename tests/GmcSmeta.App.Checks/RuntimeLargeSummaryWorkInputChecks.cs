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
    internal static bool ScrollDiagnostic=>Diagnostic&&Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE_SCROLL_PHASES")=="1";
    internal static string? SlotPairSide=>Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_LARGE_SLOT_PAIR");
    internal static string Database=>SlotPairSide=="before"?"GmcSmetaPilot_Test_Dot_Smr062LargeBefore_20261227":
        SlotPairSide=="after"?"GmcSmetaPilot_Test_Dot_Smr062LargeAfter_20261227":ScrollDiagnostic?"GmcSmetaPilot_Test_Dot_LargeSummaryWork4_20261226":
        SharedDisplayExpected?"GmcSmetaPilot_Test_Dot_LargeSummaryWork3_20261226":
        Diagnostic?"GmcSmetaPilot_Test_Dot_LargeSummaryWork2_20261226":"GmcSmetaPilot_Test_Dot_LargeSummaryWork_20261226";
    internal static Guid DatabaseGuid=>Guid.Parse(SlotPairSide=="before"?"879a5c54-bb2e-4f04-9a13-ff5443c056b9":
        SlotPairSide=="after"?"9be08a11-cf03-4f18-90bd-afa461c43847":ScrollDiagnostic?"1d63da6e-8d3f-4b3e-aee3-e2155a16ce1b":
        SharedDisplayExpected?"78e8b168-dd31-4a64-a5d8-808d49e3f587":
        Diagnostic?"c4ad5257-1a4a-4c93-a6bc-1df3612a3101":"f43c8472-98a1-45c2-b0ad-5f35eb2510de");
    internal static Guid Epoch=>Guid.Parse(SlotPairSide=="before"?"66a25ba4-1ce0-4ff6-bb79-c5da289236ee":
        SlotPairSide=="after"?"8383cd82-66fc-48fa-b801-d0d2069e0d9d":ScrollDiagnostic?"4a442e08-f2d4-4e92-a355-453ea3b61c42":
        SharedDisplayExpected?"8707591f-f910-476a-b6e4-d70c2516a0b5":
        Diagnostic?"fadd885f-7e7e-452d-9d71-8c395aa17278":"9a1de9ea-318c-426a-a78f-4242c4ca55e9");
    internal static string Deployment=>SlotPairSide=="before"?"610999ed077343ba94cdc547787a34fa":
        SlotPairSide=="after"?"8d08a302901f432290667e4f820ea16b":ScrollDiagnostic?"41054481b0fc48bd8af321f31d164506":
        SharedDisplayExpected?"bbcc3c789b994578af8d6a390a747f71":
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
        if(ScrollDiagnostic)foreach(var probe in probes)foreach(var sample in probe.ScrollPhases)Console.WriteLine(sample);
        if(SharedDisplayExpected)Console.WriteLine($"LARGE_SUMMARY_SINGLE_WORK_DISPLAY gestures={probes.Count} maps={probes.Sum(p=>p.Count("summary_single_work_map"))} exact_scalar_ref_reused={probes.Sum(p=>p.Count("summary_single_work_reuse"))} fallback_maps={probes.Sum(p=>p.Count("summary_combined_money_map"))} pass={SharedDisplayVerified()}");
    }
    internal static bool ReportSlotPair(IReadOnlyList<int> exactLabels)
    {
        if(SlotPairSide is not ("before" or "after"))return false;
        int expected=exactLabels.Sum();
        int slots=probes.Sum(p=>p.Count("summary_money_mounted_slot"));
        int lookups=probes.Sum(p=>p.Count("summary_money_indexof"));
        // The archived BEFORE DLL has no slot instrumentation: its production
        // callback unconditionally called IndexOf exactly once for each label.
        // Count that actual accepted prefix's labels; don't call it a sampled
        // old marker. The AFTER DLL records every native slot/fallback branch.
        bool before=SlotPairSide=="before";
        bool pass=probes.Count==30&&exactLabels.Count==30&&expected>30&&
            (before?slots==0&&lookups==0:slots==expected&&lookups==0);
        Console.WriteLine($"LARGE_SUMMARY_SLOT_PAIR side={SlotPairSide} gestures={exactLabels.Count} accepted_labels={expected} "+
            $"baseline_indexof_from_exact_published_labels={(before?expected:0)} sampled_slots={slots} sampled_indexof={lookups} pass={pass}");
        return pass;
    }
    internal static bool SharedDisplayVerified()=>!SharedDisplayExpected||probes.Count==30&&probes.All(p=>
        p.Count("summary_single_work_map")==1&&p.Count("summary_single_work_reuse")==1&&p.Count("summary_combined_money_map")==0);
    internal sealed class GestureProbe:IDisposable
    {
        private readonly IDisposable observer;
        private readonly DataGrid grid;
        private bool samplingViewport;
        private ViewportTiming? activeViewport;
        internal readonly List<string> ScrollPhases=[];
        internal readonly int Index;
        internal readonly long Id;
        internal readonly string Field;
        internal bool InitiallyVisible;
        internal readonly Dictionary<string,double> Timings=new(StringComparer.Ordinal);
        private readonly Dictionary<string,int> counts=new(StringComparer.Ordinal);
        internal int Count(string name)=>counts.GetValueOrDefault(name);
        internal GestureProbe(DataGrid grid,long id,string field,int index)
        {
            Id=id;Field=field;Index=index;this.grid=grid;
            observer=GridEditInteraction.ObserveInputPhases(grid,Record);
        }
        private void Record(string phase,double milliseconds)
        {
            if(samplingViewport)return; // test snapshot, not application layout work
            activeViewport?.RecordApplication(phase,milliseconds);
            Timings[phase]=Timings.GetValueOrDefault(phase)+milliseconds;
            counts[phase]=counts.GetValueOrDefault(phase)+1;
        }
        internal void RecordPhase(string phase,double milliseconds)=>Record(phase,milliseconds);
        internal void TargetVisible(bool visible)=>InitiallyVisible=visible;
        internal IDisposable Phase(string name)=>ScrollDiagnostic&&name is ("scroll_into_view" or "update_layout" or "click")
            ?new ViewportTiming(this,grid,name):new Timing(this,name);
        public void Dispose()=>observer.Dispose();

        private sealed record ViewportState(object? Source,object? Selected,DataGridCellInfo Cell,int Realized,int Visible,double X,double Y);
        private ViewportState Viewport(DataGrid target)
        {
            samplingViewport=true;
            try
            {
                var offset=GridViewportOffsets.Capture(target);
                return new(target.ItemsSource,target.SelectedItem,target.CurrentCell,
                    GridViewportOffsets.RealizedRows(target).Count(),GridViewportOffsets.VisibleItems(target).Count(),
                    offset?.Horizontal??double.NaN,offset?.Vertical??double.NaN);
            }
            finally{samplingViewport=false;}
        }

        // One existing native scroll/layout/click call, with read-only event
        // observation. No new layout, generator realization, offset or selection.
        private sealed class ViewportTiming:IDisposable
        {
            private readonly GestureProbe owner;
            private readonly DataGrid grid;
            private readonly string name;
            private readonly ViewportState before;
            private readonly ScrollViewer? scroll;
            private readonly ScrollChangedEventHandler scrollObserver;
            private readonly long started;
            private readonly Dictionary<string,double> application=new(StringComparer.Ordinal);
            private int loaded,unloaded,layouts,scrolls,currentChanges,selectionChanges;
            private double deltaX,deltaY;
            private bool disposed;
            internal ViewportTiming(GestureProbe owner,DataGrid grid,string name)
            {
                this.owner=owner;this.grid=grid;this.name=name;
                before=owner.Viewport(grid);
                scroll=GridViewportOffsets.FindScrollViewer(grid);
                grid.LoadingRow+=Loaded;grid.UnloadingRow+=Unloaded;grid.LayoutUpdated+=Layout;
                grid.CurrentCellChanged+=CurrentChanged;grid.SelectedCellsChanged+=Selection;
                scrollObserver=Scroll;
                grid.AddHandler(ScrollViewer.ScrollChangedEvent,scrollObserver,true);
                owner.activeViewport=this;
                started=Stopwatch.GetTimestamp();
            }
            private void Loaded(object? sender,DataGridRowEventArgs e)=>loaded++;
            private void Unloaded(object? sender,DataGridRowEventArgs e)=>unloaded++;
            private void Layout(object? sender,EventArgs e)=>layouts++;
            private void CurrentChanged(object? sender,EventArgs e)=>currentChanges++;
            private void Selection(object? sender,SelectedCellsChangedEventArgs e)=>selectionChanges++;
            private void Scroll(object sender,ScrollChangedEventArgs e)
            {
                if(scroll is null||!ReferenceEquals(e.OriginalSource,scroll))return;
                scrolls++;deltaX+=Math.Abs(e.HorizontalChange);deltaY+=Math.Abs(e.VerticalChange);
            }
            internal void RecordApplication(string phase,double ms)=>application[phase]=application.GetValueOrDefault(phase)+ms;
            public void Dispose()
            {
                if(disposed)return;disposed=true;
                var elapsed=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                owner.activeViewport=null;
                grid.LoadingRow-=Loaded;grid.UnloadingRow-=Unloaded;grid.LayoutUpdated-=Layout;
                grid.CurrentCellChanged-=CurrentChanged;grid.SelectedCellsChanged-=Selection;
                grid.RemoveHandler(ScrollViewer.ScrollChangedEvent,scrollObserver);
                var after=owner.Viewport(grid);
                owner.Record(name,elapsed);
                var app=string.Join(",",application.OrderBy(p=>p.Key).Select(p=>$"{p.Key}:{p.Value.ToString("F2",CultureInfo.InvariantCulture)}"));
                owner.ScrollPhases.Add(string.Create(CultureInfo.InvariantCulture,
                    $"LARGE_SUMMARY_SCROLL_PHASE i={owner.Index+1} row={owner.Id} field={owner.Field} target_visible_before={owner.InitiallyVisible} phase={name} ms={elapsed:F2} loaded={loaded} unloaded={unloaded} layouts={layouts} scroll_events={scrolls} delta_x={deltaX:F1} delta_y={deltaY:F1} source_same={ReferenceEquals(before.Source,after.Source)} current_same={before.Cell.Equals(after.Cell)} selected_same={ReferenceEquals(before.Selected,after.Selected)} current_changes={currentChanges} selection_changes={selectionChanges} realized_before={before.Realized} realized_after={after.Realized} visible_before={before.Visible} visible_after={after.Visible} x_before={before.X:F1} x_after={after.X:F1} y_before={before.Y:F1} y_after={after.Y:F1} measured_app={app}"));
            }
        }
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
