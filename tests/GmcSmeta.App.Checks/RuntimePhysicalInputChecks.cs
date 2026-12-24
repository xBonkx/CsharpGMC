using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real test-copy document, with native routed mouse/text/Enter events rather
// than BeginEdit or assignments to editor.Text. No private admission probes.
internal static class RuntimePhysicalInputChecks
{
    private const int NumericQuota=30, TextQuota=6;
    private const double Budget=50;
    private static readonly string[] NumericFields=["qty","price","purchase_price"];
    private static readonly string[] NativeFields=["name","unit","qty","price","purchase_price"];
    private sealed record Slot(int Index,string Field,long Id,bool Known)
    {
        internal bool Numeric=>NumericFields.Contains(Field);
    }
    private sealed class Sample(Slot slot)
    {
        internal readonly Slot Slot=slot;
        internal string Input="",Reason="not_dispatched";
        internal bool InitiallyVisible,VisibleAtInput,Clicked,ClickClean,Attempted,Ready,CommitAttempted,Committed,Immediate,Verified;
        internal int CommitEvents;
        internal double QueueMs,ScrollMs,ClickMs=double.NaN,FirstSymbolMs=double.NaN,InputMs=double.NaN,NextMs=double.NaN,EnterMs=double.NaN;
        internal DateTime? AttemptUtc,CommitUtc;
        internal bool Fast=>Ready && VisibleAtInput && QueueMs+InputMs<=Budget &&
            (!InitiallyVisible || double.IsNaN(NextMs) || NextMs<=Budget) && Committed && EnterMs<=Budget;
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_MIXED")!="1" ||
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")!=document.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Physical mixed test requires the caller's verified disposable document");
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        // Status observation only: never invoke a private candidate/admission
        // method, change a guard, or re-submit an uncertain write.
        object? State(string key)=>typeof(EstimateView).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(page);
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;

        if(State("_estimate") is not EstimateDocument owner || owner.ContractId!=document || owner.Locked)
            throw new InvalidOperationException("The mounted document is not the selected editable test KP");

        // Only this off-screen fixture window is activated. All input events
        // below are routed to its own WPF cell, never the OS/global input queue.
        Window.GetWindow(page)?.Activate();
        bool failed=false;
        foreach(var tab in new[]{"Estimate","Materials","Summary"})
        {
            if(Unsafe())return 1;
            var open=Stopwatch.StartNew();
            ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
            try
            {
                Program.PumpUntil(()=>Idle() && (tab=="Estimate" ||
                    tab=="Materials"&&State("_materialsData") is not null ||
                    tab=="Summary"&&State("_costSummaryData") is not null),tab+" physical mixed open");
            }
            catch(TimeoutException ex)
            {Console.WriteLine($"PHYSICAL_TIMEOUT {tab} phase=open ms={open.Elapsed.TotalMilliseconds:F1} failure={ex.Message}");return 1;}
            if(Unsafe())return 1;
            if(tab=="Estimate" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled)
                purchase.IsChecked=true;
            page.UpdateLayout();
            var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
                (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
            Console.WriteLine($"PHYSICAL_TAB {tab} document={document} ready_ms={open.Elapsed.TotalMilliseconds:F1} rows={grid.Items.Count} utc={DateTime.UtcNow:O}");
            string? Field(DataGridColumn c)=>RuntimeInputBurstChecks.NativeField(tab,
                string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath) ??
                RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"");
            var columns=grid.Columns.Where(c=>c.Visibility==Visibility.Visible && !c.IsReadOnly)
                .Select(c=>(Column:c,Field:Field(c))).Where(c=>c.Field is not null)
                .GroupBy(c=>c.Field!).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Column);
            var roots=grid.Items.Cast<object>().Select(r=>(Id:PhysicalId(r),Row:r)).Where(r=>r.Id>0)
                .GroupBy(r=>r.Id).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();
            var known=document==20066 && tab=="Estimate" ? new Dictionary<string,Queue<long>>
                {["price"]=new([57957L,57973L,58124L])} :
                document==20066 && tab=="Materials" ? new Dictionary<string,Queue<long>>
                {["purchase_price"]=new([57545L,57173L,58123L])} : new Dictionary<string,Queue<long>>();
            var reserved=known.Values.SelectMany(q=>q).ToHashSet();
            var used=new HashSet<long>();var slots=new List<Slot>();
            void Plan(string field)
            {
                bool exact=known.TryGetValue(field,out var queue) && queue.Count>0;
                long id=exact?queue!.Dequeue():0;
                if(!exact)
                {
                    if(slots.Count==0 && columns.TryGetValue(field,out var first))
                        id=roots.FirstOrDefault(r=>!used.Contains(r.Id) && !reserved.Contains(r.Id) &&
                            ScopedEnterHarness.VisibleCell(grid,r.Row,first) is not null).Id;
                    if(id<=0)id=roots.FirstOrDefault(r=>!used.Contains(r.Id)&&!reserved.Contains(r.Id)).Id;
                }
                if(id>0&&!used.Add(id))throw new InvalidOperationException("Repeated physical input root");
                slots.Add(new(slots.Count+1,field,id,exact));
            }
            for(int i=0;i<NumericQuota;i++)
            {
                Plan(NumericFields[i%NumericFields.Length]);
                if((i+1)%5==0)Plan((i/5)%2==0?"name":"unit");
            }
            Console.WriteLine($"PHYSICAL_PLAN {tab} numeric={NumericQuota} text={TextQuota} unique_roots={used.Count} actual_candidates={roots.Length} columns={string.Join('|',columns.Keys)}");
            // Native baseline/verification SQL is explicitly outside the timed UI
            // loop; existing NULL-fact procurement and formulas do not filter rows.
            var before=ReadNative(connection,nonce,document,used);
            var samples=new List<Sample>(slots.Count);
            long previousEnter=0;
            string stamp=DateTime.UtcNow.ToString("HHmmssfff",CultureInfo.InvariantCulture);
            foreach(var slot in slots)
            {
                var sample=new Sample(slot);samples.Add(sample);
                if(Unsafe())
                {sample.Reason="unresolved_prior_write_never_replay";Log(tab,sample);continue;}
                if(slot.Id<=0 || !columns.TryGetValue(slot.Field,out var column) ||
                    !before.TryGetValue((slot.Id,slot.Field),out var prior))
                {sample.Reason="missing_distinct_root_column_or_native_baseline";Log(tab,sample);continue;}
                sample.Input=InputFor(slot,prior,stamp);
                Console.WriteLine($"PHYSICAL_REQUEST {tab} index={slot.Index} row={slot.Id} field={slot.Field} numeric={slot.Numeric} known_repro={slot.Known} utc={DateTime.UtcNow:O}");
                long requested=Stopwatch.GetTimestamp();
                // One normal dispatcher Input turn, allowing queued write/read
                // continuations to run exactly as they would between user gestures.
                // No time delay and no retry of a denied input.
                grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                {
                    sample.QueueMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                    if(Unsafe()){sample.Reason="unresolved_before_gesture";return;}
                    var matches=grid.Items.Cast<object>().Where(r=>PhysicalId(r)==slot.Id).Take(2).ToArray();
                    if(matches is not [var row]){sample.Reason="target_projection_missing_or_ambiguous";return;}
                    var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                    sample.InitiallyVisible=cell is not null;
                    if(cell is null)
                    {
                        var scroll=Stopwatch.StartNew();
                        grid.ScrollIntoView(row,column);grid.UpdateLayout();
                        sample.ScrollMs=scroll.Elapsed.TotalMilliseconds;
                        cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                    }
                    if(cell is null){sample.Reason="target_not_actually_visible_after_scroll";return;}
                    sample.VisibleAtInput=true;
                    var source=grid.ItemsSource;
                    bool Current()=>ReferenceEquals(grid.ItemsSource,source) && ReferenceEquals(grid.CurrentCell.Item,row) &&
                        ReferenceEquals(grid.CurrentCell.Column,column) && ReferenceEquals(cell.DataContext,row);
                    void CancelDraft()
                    {
                        if(GridEditInteraction.EditingCellContent(grid) is not null || GridEditInteraction.HasPendingEdit(grid))
                        {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    }

                    var input=Stopwatch.StartNew();
                    sample.Clicked=true;GridEditingChecks.Click(cell,1);
                    sample.ClickMs=input.Elapsed.TotalMilliseconds;
                    sample.ClickClean=Current() && cell.IsKeyboardFocusWithin && !cell.IsEditing &&
                        GridEditInteraction.EditingCellContent(grid) is null;
                    if(!sample.ClickClean)
                    {
                        sample.Reason="single_click_did_not_select_or_opened_editor";CancelDraft();return;
                    }
                    // Route the actual first text composition to the focused
                    // passive cell. No direct BeginEdit and no assignment to Text.
                    string first=sample.Input[..1];
                    sample.Attempted=true;sample.AttemptUtc=DateTime.UtcNow;
                    var symbol=Stopwatch.StartNew();
                    var firstEvent=GridEditingChecks.TypeAtCell(cell,first);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    sample.FirstSymbolMs=symbol.Elapsed.TotalMilliseconds;
                    sample.InputMs=input.Elapsed.TotalMilliseconds;
                    sample.NextMs=previousEnter==0?double.NaN:Stopwatch.GetElapsedTime(previousEnter).TotalMilliseconds;
                    sample.Ready=firstEvent.Handled && Current() && cell.IsEditing &&
                        editor is {IsKeyboardFocusWithin:true,IsReadOnly:false} && editor.Text==first;
                    if(!sample.Ready)
                    {sample.Reason="first_symbol_or_editor_blocked";CancelDraft();return;}
                    if(sample.Input.Length>1)
                        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
                    if(!Current() || !ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))) ||
                        !MatchesText(slot.Field,editor!.Text,sample.Input))
                    {sample.Reason="rest_of_composition_lost";CancelDraft();return;}

                    bool canceled=false;
                    void ObserveCommit(object? _,DataGridCellEditEndingEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit)
                        {sample.CommitEvents++;canceled|=e.Cancel;}
                    }
                    grid.CellEditEnding+=ObserveCommit;
                    try
                    {
                        sample.CommitAttempted=true;sample.CommitUtc=DateTime.UtcNow;previousEnter=Stopwatch.GetTimestamp();
                        ScopedEnterHarness.Enter(grid);
                        sample.EnterMs=Stopwatch.GetElapsedTime(previousEnter).TotalMilliseconds;
                    }
                    finally{grid.CellEditEnding-=ObserveCommit;}
                    sample.Committed=sample.CommitEvents==1&&!canceled&&!cell.IsEditing &&
                        GridEditInteraction.EditingCellContent(grid) is null;
                    if(!sample.Committed){sample.Reason="commit_rejected_or_editor_retained";CancelDraft();return;}
                    sample.Immediate=MatchesText(slot.Field,Displayed(row,slot.Field),sample.Input);
                    sample.Reason=sample.Immediate?"entered":"visible_value_not_immediate";
                }));
                if(slot.Index==1)
                    Console.WriteLine($"FIRST_VISIBLE_CLICK {tab} initially_visible={sample.InitiallyVisible} click_only={sample.ClickClean} first_symbol={sample.Ready}");
                Log(tab,sample);
            }
            var settle=Stopwatch.StartNew();
            try{Program.PumpUntil(Idle,tab+" physical mixed SQL/readback settle");}
            catch(TimeoutException ex)
            {
                Console.WriteLine($"PHYSICAL_TIMEOUT {tab} phase=settle ms={settle.Elapsed.TotalMilliseconds:F1} failure={ex.Message}");
                Result(tab,samples,settled:false);return 1;
            }
            Console.WriteLine($"PHYSICAL_SETTLE {tab} ms={settle.Elapsed.TotalMilliseconds:F1} committed={samples.Count(s=>s.Committed)} unsafe={Unsafe()} utc={DateTime.UtcNow:O}");
            var after=ReadNative(connection,nonce,document,samples.Where(s=>s.Committed).Select(s=>s.Slot.Id));
            foreach(var sample in samples.Where(s=>s.Committed))
            {
                sample.Verified=after.TryGetValue((sample.Slot.Id,sample.Slot.Field),out var observed) &&
                    MatchesNative(sample.Slot.Field,observed,sample.Input);
                Console.WriteLine($"PHYSICAL_SQL {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} verified={sample.Verified}");
            }
            if(!Result(tab,samples,settled:!Unsafe()))failed=true;
            if(Unsafe())return 1; // no retry, no write after unknown/refused owner
        }
        return failed?1:0;
    }

    private static long PhysicalId(object row)=>row switch
    {
        EditableEstimateRow {IsSystem:false,IsGroup:false,IsVirtual:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null} r=>r.Id,
        EstimateView.MaterialsRow {IsSystemHeader:false,IsGroup:false,IsSub:false,IsWork:false,Source.ParentId:null} r=>r.PositionId,
        EstimateView.SummaryRow {Kind:"pos",IsWork:false,IsTransport:false,MemberIds:[var pos]} r when r.PositionId==pos=>pos,
        _=>0
    };
    private static string Displayed(object row,string field)=>row switch
    {
        EditableEstimateRow r=>field switch
        { "qty"=>r.PreviewQtyText,"price"=>r.PreviewPriceText,"purchase_price"=>r.PreviewPurchaseText,"name"=>r.Name,"unit"=>r.Unit,_=>"" },
        EstimateView.MaterialsRow r=>field switch
        { "qty"=>r.PreviewQtyText,"price"=>r.PendingSaleText,"purchase_price"=>r.PendingCostText,"name"=>r.PreviewIdentityName,"unit"=>r.PreviewIdentityUnit,_=>"" },
        EstimateView.SummaryRow r=>field switch
        { "qty"=>r.PreviewQtyText,"price"=>r.PreviewSalePriceText,"purchase_price"=>r.PreviewCostText,"name"=>r.PreviewIdentityName,"unit"=>r.PreviewIdentityUnit,_=>"" },
        _=>""
    };
    private static string InputFor(Slot slot,object? old,string stamp)
    {
        if(slot.Field=="name")return $"S01 physical {stamp}-{slot.Index}";
        if(slot.Field=="unit")return Equals(old,"\u0448\u0442")?"\u043c":"\u0448\u0442";
        double prior=old is double d&&double.IsFinite(d)?d:0;
        double next=prior+1.25;
        if(!double.IsFinite(next)||next<=0||next==prior||next>1e12)next=slot.Index+17.25;
        return next.ToString("0.00",CultureInfo.InvariantCulture);
    }
    private static bool MatchesText(string field,string shown,string expected)
    {
        if(field is "name" or "unit")return shown==expected;
        return decimal.TryParse(shown.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),
            NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var actual) &&
            decimal.TryParse(expected,NumberStyles.Number,CultureInfo.InvariantCulture,out var desired) && actual==desired;
    }
    private static bool MatchesNative(string field,object? actual,string expected)=>
        field is "name" or "unit"?Equals(actual,expected):
        actual is double d && double.TryParse(expected,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) &&
        Math.Abs(d-n)<0.00001;

    private static Dictionary<(long Id,string Field),object?> ReadNative(string connection,string nonce,int document,IEnumerable<long> ids)
    {
        var unique=ids.Where(id=>id>0).Distinct().ToArray();
        var result=new Dictionary<(long,string),object?>();
        if(unique.Length==0)return result;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        var parameters=unique.Select((_,i)=>"@id"+i).ToArray();
        using var cmd=new SqlCommand("SELECT p.id,p.name,p.unit,p.qty,p.price,p.purchase_price FROM dbo.positions p "+
            "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.parent_id IS NULL AND p.id IN ("+string.Join(',',parameters)+")",conn);
        cmd.Parameters.AddWithValue("@doc",document);
        for(int i=0;i<unique.Length;i++)cmd.Parameters.Add(parameters[i],SqlDbType.BigInt).Value=unique[i];
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            long id=Convert.ToInt64(reader.GetValue(0));
            for(int i=0;i<NativeFields.Length;i++)result.Add((id,NativeFields[i]),reader.IsDBNull(i+1)?null:reader.GetValue(i+1));
        }
        return result;
    }
    private static void Log(string tab,Sample s)=>
        Console.WriteLine($"PHYSICAL_INPUT {tab} index={s.Slot.Index} row={s.Slot.Id} field={s.Slot.Field} numeric={s.Slot.Numeric} "+
            $"clicked={s.Clicked} click_clean={s.ClickClean} initially_visible={s.InitiallyVisible} visible_at_input={s.VisibleAtInput} "+
            $"attempted={s.Attempted} editor_ready={s.Ready} commit_attempted={s.CommitAttempted} commit_events={s.CommitEvents} committed={s.Committed} immediate={s.Immediate} "+
            $"queue_ms={s.QueueMs:F1} scroll_ms={s.ScrollMs:F1} click_ms={s.ClickMs:F1} first_symbol_ms={s.FirstSymbolMs:F1} input_ms={s.InputMs:F1} visible_response_ms={s.QueueMs+s.InputMs:F1} next_ms={s.NextMs:F1} enter_ms={s.EnterMs:F1} attempt_utc={s.AttemptUtc:O} commit_utc={s.CommitUtc:O} reason={s.Reason}");
    private static bool Result(string tab,List<Sample> samples,bool settled)
    {
        int Tot(Func<Sample,bool> test)=>samples.Count(test);
        var numeric=samples.Where(s=>s.Slot.Numeric).ToArray();
        var ready=numeric.Where(s=>s.Ready&&s.VisibleAtInput).Select(s=>s.QueueMs+s.InputMs).Order().ToArray();
        var transitions=numeric.Where(s=>s.InitiallyVisible&&s.Ready&&!double.IsNaN(s.NextMs)).Select(s=>s.NextMs).Order().ToArray();
        var scroll=samples.Where(s=>s.ScrollMs>0).Select(s=>s.ScrollMs).Order().ToArray();
        double P95(double[] a)=>a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];
        bool pass=settled && numeric.Length==NumericQuota && numeric.All(s=>s.Attempted&&s.Fast&&s.Immediate&&s.Verified) &&
            samples.Count==NumericQuota+TextQuota && samples.Where(s=>!s.Slot.Numeric).All(s=>s.Attempted&&s.Ready&&s.Committed&&s.Immediate&&s.Verified);
        Console.WriteLine($"PHYSICAL_RESULT {tab} pass={pass} settled={settled} planned={NumericQuota+TextQuota} "+
            $"attempted={Tot(s=>s.Attempted)} editor_ready={Tot(s=>s.Ready)} commit_attempted={Tot(s=>s.CommitAttempted)} "+
            $"committed={Tot(s=>s.Committed)} verified={Tot(s=>s.Verified)} "+
            $"numeric_attempted={numeric.Count(s=>s.Attempted)}/{NumericQuota} numeric_editor_ready={numeric.Count(s=>s.Ready&&s.VisibleAtInput)}/{NumericQuota} "+
            $"numeric_committed={numeric.Count(s=>s.Committed)}/{NumericQuota} numeric_visible_fast={numeric.Count(s=>s.Fast)}/{NumericQuota} "+
            $"visible_response_p95_ms={P95(ready):F1} visible_next_p95_ms={P95(transitions):F1} scroll_count={scroll.Length} scroll_p95_ms={P95(scroll):F1} budget_ms={Budget}");
        return pass;
    }
}
