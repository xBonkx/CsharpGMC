using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // Diagnostic only. Observe the actual outer Border enable edge after
    // the production joint image and cover have been retired. Post one
    // ordinary Input operation; never call an edit inside that setter.
    private sealed class CrossActivationPhases:IDisposable
    {
        private readonly Border panel;
        private readonly DataGrid grid;
        private readonly Func<bool> exactActive,unsafeState;
        private readonly Stopwatch clock;
        private readonly DispatcherFrame frame=new();
        private readonly DispatcherWaitPhases dispatcher;
        private readonly Sample activationWait,inputWait;
        private readonly TaskEdge sourcePreparation,parentProjection;
        private readonly long financialCrossEdgeSequence;
        private readonly bool financialCrossEdgeTrace;
        private readonly DispatcherOperation? sourceKickoff;
        private readonly bool exactKickoffPinned;
        private readonly DispatcherPriority? kickoffPriorityBefore;
        private readonly DispatcherOperationStatus? kickoffStatusBefore;
        private DispatcherPriority? kickoffPriorityAfterSelect;
        private DispatcherOperationStatus? kickoffStatusAfterSelect;
        private readonly ScrollViewer? viewport;
        private readonly ScrollChangedEventHandler scroll;
        private Action? nextInput;
        private DispatcherOperation? posted;
        private Exception? inputFailure;
        private long ready,post,dispatch,selectReturn;
        private bool selectCompleted,finished,disposed,waitingActivation;
        private int layoutBefore,layoutToInput,layoutDuringInput,sizeChanges,selectionChanges,currentCellChanges,scrollChanges;
        private double scrollDistance;
        private int disabledEdges,enabledEdges,visibleEdges;
        private double visibleMs=double.NaN,disabledMs=double.NaN;
        internal double OracleMs=double.NaN;
        internal string Outcome="not_started";
        internal double ReadyMs=>SinceRequest(ready);
        private double SinceRequest(long timestamp)=>timestamp==0||Started==0?double.NaN:
            Stopwatch.GetElapsedTime(Started,timestamp).TotalMilliseconds;
        private long Started;

        internal CrossActivationPhases(Border panel,DataGrid grid,Func<bool> exactActive,Func<bool> unsafeState,
            Stopwatch clock,Sample next,object burst)
        {
            this.panel=panel;this.grid=grid;this.exactActive=exactActive;this.unsafeState=unsafeState;this.clock=clock;
            activationWait=new(next.Slot);inputWait=new(next.Slot);
            dispatcher=new(grid.Dispatcher,cpu:true);dispatcher.Prepare(activationWait);dispatcher.Prepare(inputWait);
            sourcePreparation=new(Member(burst,"Preparation") as Task);
            financialCrossEdgeTrace=Environment.GetEnvironmentVariable(TvinsCrossEdgeTraceFlag)=="1";
            if(financialCrossEdgeTrace)
            {
                if(Member(burst,"FinancialCrossEdgeSequence") is long sequence)financialCrossEdgeSequence=sequence;
                if(Member(burst,"FinancialRootKickoff") is {} kickoff && Member(kickoff,"Operation") is DispatcherOperation operation)
                {
                    sourceKickoff=operation;
                    exactKickoffPinned=ReferenceEquals(Member(kickoff,"Tail"),Member(burst,"Preparation")) &&
                        ReferenceEquals(operation.Dispatcher,grid.Dispatcher);
                    kickoffPriorityBefore=operation.Priority;
                    kickoffStatusBefore=operation.Status;
                }
            }
            parentProjection=new(Member(burst,"FinancialParentProof") is {} proof?Member(proof,"Projection") as Task:null);
            viewport=GridViewportOffsets.FindScrollViewer(grid);scroll=Scroll;
            panel.IsEnabledChanged+=Enabled;panel.IsVisibleChanged+=Visible;
            grid.LayoutUpdated+=Layout;grid.SizeChanged+=Size;grid.SelectionChanged+=Selection;grid.CurrentCellChanged+=Cell;
            grid.AddHandler(ScrollViewer.ScrollChangedEvent,scroll);
        }
        private sealed class TaskEdge
        {
            private readonly Task? task;
            private long observed;
            internal readonly bool AlreadyComplete;
            internal TaskEdge(Task? task)
            {
                this.task=task;AlreadyComplete=task?.IsCompleted==true;
                if(task is null||AlreadyComplete)return;
                _=task.ContinueWith((_,state)=>
                {
                    var edge=(TaskEdge)state!;Interlocked.Exchange(ref edge.observed,Stopwatch.GetTimestamp());
                },this,CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
            internal string Report(long started)
            {
                var ticks=Interlocked.Read(ref observed);
                return AlreadyComplete?"complete_before_observation":ticks==0?task is null?"not_available":"not_observed":
                    $"{Stopwatch.GetElapsedTime(started,ticks).TotalMilliseconds:F2}";
            }
            internal string State=>task?.Status.ToString()??"missing";
        }
        private void Visible(object sender,DependencyPropertyChangedEventArgs e)
        {if(finished)return;if(panel.IsVisible){visibleEdges++;if(double.IsNaN(visibleMs))visibleMs=clock.Elapsed.TotalMilliseconds;}}
        private void Layout(object? sender,EventArgs e)
        {if(finished||!panel.IsVisible)return;if(ready==0)layoutBefore++;else if(dispatch==0)layoutToInput++;else layoutDuringInput++;}
        private void Size(object sender,SizeChangedEventArgs e){if(!finished&&panel.IsVisible)sizeChanges++;}
        private void Selection(object sender,SelectionChangedEventArgs e){if(!finished&&ReferenceEquals(e.OriginalSource,grid))selectionChanges++;}
        private void Cell(object? sender,EventArgs e){if(!finished)currentCellChanges++;}
        private void Scroll(object sender,ScrollChangedEventArgs e)
        {
            if(finished||viewport is null||!ReferenceEquals(e.OriginalSource,viewport))return;
            scrollChanges++;scrollDistance+=Math.Abs(e.HorizontalChange)+Math.Abs(e.VerticalChange);
        }
        private void Enabled(object sender,DependencyPropertyChangedEventArgs e)
        {
            if(finished||Started==0)return;
            if(!panel.IsEnabled){disabledEdges++;if(double.IsNaN(disabledMs))disabledMs=clock.Elapsed.TotalMilliseconds;return;}
            enabledEdges++;
            var observed=Stopwatch.GetTimestamp();
            if(ready!=0||disabledEdges!=1||!panel.IsVisible||unsafeState()||!exactActive())return;
            ready=observed;
            if(waitingActivation){dispatcher.End();waitingActivation=false;}
            if(clock.Elapsed>=TimeSpan.FromSeconds(3))
            {Outcome="activation_deadline";finished=true;frame.Continue=false;return;}
            post=Stopwatch.GetTimestamp();dispatcher.Begin(inputWait,post);
            posted=grid.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(() =>
            {
                dispatch=Stopwatch.GetTimestamp();dispatcher.End();
                if(finished)return;
                try
                {
                    if(clock.Elapsed>=TimeSpan.FromSeconds(3))
                    {Outcome="input_dispatch_deadline";return;}
                    if(!selectCompleted||!panel.IsEnabled||!panel.IsVisible||unsafeState()||!exactActive())
                    {Outcome="input_dispatch_owner_changed";return;}
                    Outcome="input_dispatched";
                    nextInput?.Invoke();
                }
                catch(Exception ex){Outcome="input_exception_"+ex.GetType().Name;inputFailure=ex;}
                finally{finished=true;frame.Continue=false;}
            }));
        }
        internal void Run(Action select,Action input)
        {
            if(!panel.IsEnabled||panel.IsVisible)throw new InvalidOperationException("Diagnostic needs a warm hidden enabled target panel.");
            nextInput=input;
            Started=Stopwatch.GetTimestamp();clock.Start();
            select();selectReturn=Stopwatch.GetTimestamp();selectCompleted=true;
            // Observe the SAME already posted dispatcher operation only. No
            // operation is posted/promoted/aborted by the diagnostic itself.
            if(sourceKickoff is not null)
            {kickoffPriorityAfterSelect=sourceKickoff.Priority;kickoffStatusAfterSelect=sourceKickoff.Status;}
            if(ready==0&&!finished){dispatcher.Begin(activationWait,selectReturn);waitingActivation=true;}
            // Single deadline, not a readiness poll. A missing actual enable
            // edge remains a failed measurement and never attempts input.
            var remaining=TimeSpan.FromSeconds(3)-clock.Elapsed;
            if(remaining<=TimeSpan.Zero){Outcome="activation_deadline";finished=true;}
            var timeout=new DispatcherTimer(DispatcherPriority.Background,grid.Dispatcher)
                {Interval=remaining>TimeSpan.Zero?remaining:TimeSpan.FromMilliseconds(1)};
            timeout.Tick+=(_,_)=>{Outcome=ready==0?"activation_deadline":"input_dispatch_deadline";finished=true;frame.Continue=false;};
            if(!finished)
            {
                timeout.Start();try{Dispatcher.PushFrame(frame);}finally{timeout.Stop();}
            }
            dispatcher.End();
            if(posted?.Status==DispatcherOperationStatus.Pending)posted.Abort();
            if(inputFailure is {} failure)throw new InvalidOperationException("The single routed cross input failed.",failure);
        }
        internal void Log(string target,Sample sample)
        {
            string Wait(Sample wait)
            {
                if(wait.WaitTicks is not {} ticks||wait.WaitOperations is not {} ops)return "none";
                string Bucket(int i)=>i==11?"unclassified":((DispatcherPriority)i).ToString();
                return string.Join(',',Enumerable.Range(0,ticks.Length).Where(i=>ticks[i]>0||ops[i]>0)
                    .Select(i=>$"{Bucket(i)}:{1000d*ticks[i]/Stopwatch.Frequency:F2}ms/{ops[i]}"));
            }
            Console.WriteLine($"PHYSICAL_CROSS_PHASE target={target} semantics=enabled_edge outcome={Outcome} select_return_ms={SinceRequest(selectReturn):F2} "+
                $"panel_visible_ms={visibleMs:F2} panel_disable_ms={disabledMs:F2} cover_ready_ms={ReadyMs:F2} input_post_ms={SinceRequest(post):F2} input_dispatch_ms={SinceRequest(dispatch):F2} "+
                $"post_ready_queue_ms={(post!=0&&dispatch!=0?Stopwatch.GetElapsedTime(post,dispatch).TotalMilliseconds:double.NaN):F2} oracle_ms={OracleMs:F2} "+
                $"locate_cell_ms={sample.LocateEditorMs:F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2} "+
                $"source_prepare_seen_ms={sourcePreparation.Report(Started)} source_prepare_state={sourcePreparation.State} parent_projection_seen_ms={parentProjection.Report(Started)} parent_projection_state={parentProjection.State} "+
                $"disable_edges={disabledEdges} enable_edges={enabledEdges} visible_edges={visibleEdges} layout_before_ready={layoutBefore} layout_ready_to_input={layoutToInput} layout_during_input={layoutDuringInput} "+
                $"size_changes={sizeChanges} current_cell_changes={currentCellChanges} selection_changes={selectionChanges} scroll_changes={scrollChanges} scroll_distance={scrollDistance:F2}");
            if(financialCrossEdgeTrace)
            {
                Console.WriteLine($"PHYSICAL_CROSS_QPC target={target} sequence={financialCrossEdgeSequence} frequency={Stopwatch.Frequency} request_tick={Started} select_return_tick={selectReturn} enabled_edge_tick={ready} input_post_tick={post} input_dispatch_tick={dispatch} diagnostic_sequence_present={financialCrossEdgeSequence>0}");
                var expected=exactKickoffPinned && kickoffPriorityBefore==DispatcherPriority.Background && kickoffStatusBefore==DispatcherOperationStatus.Pending;
                var result=!expected?"not_exercised":kickoffPriorityAfterSelect==DispatcherPriority.Input?"promoted_same_operation":
                    kickoffStatusAfterSelect==DispatcherOperationStatus.Pending?"pending_not_promoted":"started_or_finished_during_selection";
                Console.WriteLine($"PHYSICAL_CROSS_PROMOTION target={target} sequence={financialCrossEdgeSequence} exact_pin={exactKickoffPinned} before={kickoffPriorityBefore?.ToString()??"none"}/{kickoffStatusBefore?.ToString()??"none"} after_select={kickoffPriorityAfterSelect?.ToString()??"none"}/{kickoffStatusAfterSelect?.ToString()??"none"} outcome={result}");
            }
            Console.WriteLine($"PHYSICAL_CROSS_DISPATCHER target={target} select_return_to_cover_ready={Wait(activationWait)} activation_ui_cpu_ms={activationWait.WaitCpuMs:F2} activation_ui_cycles={activationWait.WaitCpuCycles?.ToString()??"unavailable"} "+
                $"enabled_edge_to_input={Wait(inputWait)} input_ui_cpu_ms={inputWait.WaitCpuMs:F2} input_ui_cycles={inputWait.WaitCpuCycles?.ToString()??"unavailable"}");
            if(sample.EditorPhases is {} editor)Console.WriteLine($"PHYSICAL_CROSS_EDITOR_PHASE target={target} "+
                string.Join(' ',editor.Select(p=>$"{p.Key}_ms={p.Value.Ms:F2} {p.Key}_count={p.Value.Count}")));
        }
        public void Dispose()
        {
            if(disposed)return;disposed=true;finished=true;
            if(posted?.Status==DispatcherOperationStatus.Pending)posted.Abort();
            dispatcher.Dispose();panel.IsEnabledChanged-=Enabled;panel.IsVisibleChanged-=Visible;
            grid.LayoutUpdated-=Layout;grid.SizeChanged-=Size;grid.SelectionChanged-=Selection;grid.CurrentCellChanged-=Cell;
            grid.RemoveHandler(ScrollViewer.ScrollChangedEvent,scroll);
        }
    }
}
