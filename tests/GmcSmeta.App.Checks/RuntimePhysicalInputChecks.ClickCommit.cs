using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // One routed mouse transition commits the previous editor, selects the
    // next already-visible independent cell, then a routed first symbol edits it.
    // No Enter, BeginEdit, assignment to Text, scroll, waiting for SQL or retry.
    private static bool ClickCommitGestures(string tab,DataGrid grid,object[] rows,DataGridColumn[] columns,
        Sample[] samples,Func<int,bool> pending,out bool withinBudget)
    {
        withinBudget=false;
        var source=grid.ItemsSource;
        bool nativeDiagnostic=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1";
        bool dispatcherDiagnostic=nativeDiagnostic || Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1";
        using var dispatch=dispatcherDiagnostic?new DispatcherWaitPhases(grid.Dispatcher,nativeDiagnostic):null;
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];var column=columns[i];var previous=i==0?null:samples[i-1];
            var sample=i<samples.Length?samples[i]:null;
            bool passed=false;
            double queueMs=double.NaN,clickMs=double.NaN,locateMs=double.NaN,afterClickMs=double.NaN,firstSymbolMs=double.NaN;
            if(sample is not null)dispatch?.Prepare(sample);
            // Request time starts at the next routed gesture, not the time the
            // operator spends composing the previous value.
            var requested=Stopwatch.GetTimestamp();
            if(sample is not null)dispatch?.Begin(sample,requested);
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                var dispatched=Stopwatch.GetTimestamp();
                queueMs=Stopwatch.GetElapsedTime(requested,dispatched).TotalMilliseconds;
                dispatch?.End();
                if(sample is not null)sample.QueueMs=queueMs;
                if(!ReferenceEquals(source,grid.ItemsSource) || ScopedEnterHarness.VisibleCell(grid,row,column) is not {} cell)return;
                bool Current()=>ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(grid.CurrentCell.Item,row) &&
                    ReferenceEquals(grid.CurrentCell.Column,column) && ReferenceEquals(cell.DataContext,row);
                if(previous is not null && (!ReferenceEquals(grid.CurrentCell.Item,rows[i-1]) ||
                    !ReferenceEquals(grid.CurrentCell.Column,columns[i-1]) ||
                    GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is not {IsKeyboardFocusWithin:true}))return;
                bool canceled=false;
                void Observe(object? _,DataGridCellEditEndingEventArgs e)
                {
                    if(previous is not null && ReferenceEquals(e.Row.Item,rows[i-1]) &&
                        ReferenceEquals(e.Column,columns[i-1]) && e.EditAction==DataGridEditAction.Commit)
                    {previous.CommitEvents++;canceled|=e.Cancel;}
                }
                var clickStarted=Stopwatch.GetTimestamp();
                locateMs=Stopwatch.GetElapsedTime(dispatched,clickStarted).TotalMilliseconds;
                grid.CellEditEnding+=Observe;
                try
                {
                    using var nativeObserver=nativeDiagnostic && previous is not null?new NativeEnterObservation(grid,previous):null;
                    var clickProbe=previous??sample;
                    using var observation=nativeDiagnostic && clickProbe is not null?
                        GridEditInteraction.ObserveInputPhases(grid,(phase,ms)=>clickProbe.ColdEditorPhase((previous is null?"initial_click_":"commit_click_")+phase,ms)):null;
                    GridEditingChecks.Click(cell,1);
                }
                finally{grid.CellEditEnding-=Observe;}
                var clicked=Stopwatch.GetTimestamp();
                clickMs=Stopwatch.GetElapsedTime(clickStarted,clicked).TotalMilliseconds;
                if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null)return;
                if(previous is not null)
                {
                    previous.Committed=previous.CommitEvents==1&&!canceled&&MatchesText(previous.Slot.Field,Displayed(rows[i-1],previous.Slot.Field),previous.Input);
                    previous.ClickMs=clickMs;
                    if(!previous.Committed)return;
                }
                if(sample is not null)
                {
                    var symbolStarted=Stopwatch.GetTimestamp();
                    afterClickMs=Stopwatch.GetElapsedTime(clicked,symbolStarted).TotalMilliseconds;
                    TextCompositionEventArgs first;TextBox? editor;
                    using(var observation=nativeDiagnostic?GridEditInteraction.ObserveInputPhases(grid,
                        (phase,ms)=>sample.ColdEditorPhase("symbol_"+phase,ms)):null)
                    {
                        first=GridEditingChecks.TypeAtCell(cell,sample.Input[..1]);
                        editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    }
                    var ready=Stopwatch.GetTimestamp();
                    firstSymbolMs=sample.FirstSymbolMs=Stopwatch.GetElapsedTime(symbolStarted,ready).TotalMilliseconds;
                    sample.NextMs=Stopwatch.GetElapsedTime(requested,ready).TotalMilliseconds;
                    sample.Ready=first.Handled&&Current()&&cell.IsEditing&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==sample.Input[..1];
                    if(!sample.Ready)return;
                    if(sample.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
                    if(!Current()||!ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))||
                        !MatchesText(sample.Slot.Field,editor!.Text,sample.Input))return;
                }
                // Compare exact visible postimages and observe the one queue
                // only after measuring readiness; the first SQL row is still held.
                if(previous is not null && !pending(i))return;
                passed=true;
            }));
            // I/O is outside the routed dispatcher gesture and its wall clock.
            Console.WriteLine($"CLICK_COMMIT_INPUT tab={tab} index={i+1} row={PhysicalId(row)} field={sample?.Slot.Field} previous={previous?.Slot.Id} prior_commit_events={previous?.CommitEvents} queue_ms={queueMs:F1} locate_ms={locateMs:F1} click_ms={clickMs:F1} validate_ms={afterClickMs:F1} first_symbol_ms={firstSymbolMs:F1} next_editor_ms={sample?.NextMs:F1} dispatch_to_ready_ms={sample?.NextMs-queueMs:F1} held_pre_ACK={previous is not null&&passed} ready={sample?.Ready}");
            if(!passed)
            {
                Console.WriteLine($"CLICK_COMMIT_INPUT_FAILED index={i+1} row={PhysicalId(row)} previous={previous?.Slot.Id} prior_commit_events={previous?.CommitEvents}");
                if(GridEditInteraction.EditingCellContent(grid) is not null||GridEditInteraction.HasPendingEdit(grid))
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                LogDiagnostics();
                return false;
            }
        }
        var lat=samples.Skip(1).Select(s=>s.NextMs).Order().ToArray();
        withinBudget=lat.Length>=3 && lat.All(ms=>double.IsFinite(ms)&&ms<=Budget) && samples.All(s=>s.ClickMs<=Budget);
        Console.WriteLine($"CLICK_COMMIT_TIMING tab={tab} next_editors={lat.Length} next_p95_ms={lat[(int)Math.Ceiling(lat.Length*.95)-1]:F1} next_max_ms={lat[^1]:F1} next_dispatch_max_ms={samples.Skip(1).Max(s=>s.QueueMs):F1} next_symbol_max_ms={samples.Skip(1).Max(s=>s.FirstSymbolMs):F1} commit_click_max_ms={samples.Max(s=>s.ClickMs):F1} budget={withinBudget} enter_events=0 diagnostic={dispatcherDiagnostic}");
        LogDiagnostics();
        return samples.All(s=>s.Ready&&s.Committed);

        void LogDiagnostics()
        {
            if(!dispatcherDiagnostic)return;
            foreach(var s in samples)
            {
                if(s.WaitTicks is {} ticks && s.WaitOperations is {} count)
                    Console.WriteLine($"CLICK_COMMIT_DISPATCHER tab={tab} index={s.Slot.Index} queue_ms={s.QueueMs:F2} wait_ui_cpu_ms={s.WaitCpuMs:F2} "+
                        string.Join(' ',Enumerable.Range(0,ticks.Length).Where(i=>ticks[i]>0||count[i]>0)
                            .Select(i=>$"{(i==11?"unclassified":((DispatcherPriority)i).ToString())}_ms={1000d*ticks[i]/Stopwatch.Frequency:F2} ops={count[i]}")));
                if(s.EditorPhases is {} phases)
                    Console.WriteLine($"CLICK_COMMIT_NESTED tab={tab} index={s.Slot.Index} inclusive_spans=True first_symbol_ms={s.FirstSymbolMs:F2} own_commit_click_ms={s.ClickMs:F2} "+
                        string.Join(' ',phases.Select(p=>$"{p.Key}_ms={p.Value.Ms:F2} {p.Key}_count={p.Value.Count}")));
                if(nativeDiagnostic && s.CommitEvents!=0)
                    Console.WriteLine($"CLICK_COMMIT_WPF tab={tab} index={s.Slot.Index} click_ui_cpu_ms={s.EnterCpuMs:F2} click_ui_raw_cycles={s.EnterCpuCycles} "+
                        $"cell_ending_ms={s.CellEndingOffsetMs:F2} row_ending_ms={s.RowEndingOffsetMs:F2} cell_changes={s.EnterCurrentCellChanges} "+
                        $"selection_changes={s.EnterSelectionChanges} layout_updates={s.EnterLayoutUpdates} scroll_changes={s.EnterScrollChanges}");
            }
        }
    }

    // In particular an originally absent procurement row must stay absent.
    // This bounded read is test evidence only, not a second production query.
    private static object?[][] ClickCommitProcurement(string connection,string nonce,int document,long[] ids)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        return ClickCommitProcurement(conn,null,document,ids);
    }

    internal static object?[][] ClickCommitProcurement(SqlConnection conn,SqlTransaction? tx,int document,long[] ids)
    {
        var parameters=ids.Select((_,i)=>"@id"+i).ToArray();
        using var cmd=new SqlCommand("SELECT p.id,pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id "+
            "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.parent_id IS NULL AND p.id IN ("+string.Join(',',parameters)+") ORDER BY p.id,pr.id",conn,tx);
        cmd.Parameters.AddWithValue("@doc",document);
        for(int i=0;i<ids.Length;i++)cmd.Parameters.AddWithValue(parameters[i],ids[i]);
        using var reader=cmd.ExecuteReader();
        var result=new List<object?[]>();
        while(reader.Read())result.Add(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray());
        return result.ToArray();
    }

    internal static bool SameClickProcurement(object?[][] before,object?[][] after)=>before.Length==after.Length &&
        before.Zip(after).All(row=>row.First.Length==row.Second.Length && row.First.Zip(row.Second).All(v=>
            v.First is byte[] bytes?v.Second is byte[] current && bytes.AsSpan().SequenceEqual(current):
            SqlWriteValue.From(v.First).MatchesNative(v.Second)));

    // For the two actual cross-tab tickets, undo/redo each one in reverse/forward
    // order using the mounted normal history buttons. Every other native field
    // and the originally absent procurement relation must be unchanged.
    private static bool VerifyCrossBothOwnHistory(EstimateView page,string connection,string nonce,int document,
        IReadOnlyList<Sample> samples,Dictionary<(long Id,string Field),object?> before,
        Dictionary<(long Id,string Field),object?> after,Func<string,object?> state,Func<bool> idle,
        Func<bool> unsafeState,object?[][] procurementBefore)
    {
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>
            state(key) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> entries?entries.ToArray():[];
        if(samples.Count!=2||state("_scopedSession") is not Guid session)return false;
        var ids=samples.Select(s=>s.Slot.Id).ToArray();
        var expected=before.ToDictionary(p=>p.Key,p=>p.Value);
        var original=History("_scopedUndo");
        if(original.Length<2||!original.TakeLast(2).Select(s=>s.Command.Intent.OperationId).SequenceEqual(samples.Select(s=>s.OperationId)))return false;
        var own=original.TakeLast(2).ToArray();
        for(int i=0;i<own.Length;i++)
        {
            if(!SqlWriteReceipt.IsConfirmed(session,own[i].Command.Intent,own[i].Result) || own[i].Result.Receipt is not {} receipt ||
                !receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,samples[i].Slot.Id,samples[i].Slot.Field)))return false;
            foreach(var c in receipt.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position))
                if(expected.ContainsKey((c.Target.Id,c.Target.Field)))
                    expected[(c.Target.Id,c.Target.Field)]=c.After.Value;
        }
        bool Exact(Dictionary<(long Id,string Field),object?> candidate)=>candidate.Count==expected.Count&&
            expected.All(p=>candidate.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value))&&
            SameClickProcurement(procurementBefore,ClickCommitProcurement(connection,nonce,document,ids));
        if(!Exact(after))return false;
        foreach(bool inverse in new[]{true,false})
        for(int step=0;step<samples.Count;step++)
        {
            int i=inverse?samples.Count-1-step:step;
            string key=inverse?"_scopedUndo":"_scopedRedo", name=inverse?"UndoButton":"RedoButton";
            var stack=History(key);
            if(unsafeState()||stack.Length==0||page.FindName(name) is not Button {IsEnabled:true} button ||
                !SqlWriteReceipt.IsConfirmed(session,stack[^1].Command.Intent,stack[^1].Result) ||
                !stack[^1].Command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,samples[i].Slot.Id,samples[i].Slot.Field)))return false;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>unsafeState()||idle()&&History(key).Length==stack.Length-1,"active cross own "+name);
            foreach(var c in own[i].Result.Receipt!.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position))
                if(expected.ContainsKey((c.Target.Id,c.Target.Field)))
                    expected[(c.Target.Id,c.Target.Field)]=(inverse?c.Before:c.After).Value;
            bool exact=!unsafeState()&&History(key).Length==stack.Length-1&&Exact(ReadNative(connection,nonce,document,ids));
            Console.WriteLine($"PHYSICAL_CROSS_OWN_HISTORY route={name} root={ids[i]} both_exact={exact}");
            if(!exact)return false;
        }
        return true;
    }
}
