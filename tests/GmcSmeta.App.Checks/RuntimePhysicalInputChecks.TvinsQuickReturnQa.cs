using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

// A single actual covered Materials -> KP return, deliberately before the
// existing first preparation callback can start. The next Input operation is
// an ordinary WPF gesture, not a forced editor/lease or a second SQL route.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TvinsQuickReturnFlag="GMC_INPUT_TVINS_QUICK_RETURN";
    internal const string TvinsQuickReturnManifest="GMC_TVINS_QUICK_RETURN_MANIFEST";
    private const string QuickReturnDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextViewport_20261229A";
    private const string QuickReturnEvidenceStem="tvins-quick-return-C-20261229";
    // This exact prior viewport-only fixture was independently re-reviewed
    // with its original full native graph and J0/CT0 intact. It has never
    // received a business write. A new QuickReturn C marker is independent
    // of that read-only investigation and the spent A/B input diagnostics.
    private static readonly Guid QuickReturnGuid=new("62979c87-903d-4b23-a68f-0bd512874ec3");
    private static readonly Guid QuickReturnEpoch=new("1c65b1df-ec53-4a78-ab9c-2de3328ccdd1");
    private const string QuickReturnDeployment="a08584e0edc84955afde74af3a7dda1e";
    private static string QuickReturnEvidenceDirectory(string kind)=>Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225",QuickReturnEvidenceStem+kind);

    private static CrossHeldFixture RequireTvinsQuickReturn(string connection,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var wire=new SqlConnectionStringBuilder(connection);var manifest=Env(TvinsQuickReturnManifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){TvinsQuickReturnFlag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_FINANCIAL_MIXED",
            "GMC_INPUT_PHYSICAL_NATIVE_PHASES","GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        CrossHeldNeed(QuickReturnGuid!=Guid.Empty&&QuickReturnEpoch!=Guid.Empty&&QuickReturnDeployment.Length==32&&
            Env(TvinsQuickReturnFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_FINANCIAL_MIXED")=="1"&&
            Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&Env("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1"&&manifest.Length==5&&
            wire.InitialCatalog==QuickReturnDb&&manifest[0]==QuickReturnDb&&manifest[1]==wire.DataSource&&wire.DataSource=="localhost"&&
            document==CrossHeldDoc&&Env("GMC_COST_DOCUMENT")=="20066"&&
            Env(TvinsCrossEdgeTraceFlag)=="1"&&StartupTrace.LiveInputEnabled&&StartupTrace.Enabled&&
            StringComparer.OrdinalIgnoreCase.Equals(Env("GMC_SMETA_TEST_DIAGNOSTICS_DIR"),QuickReturnEvidenceDirectory("-live-input"))&&
            StringComparer.OrdinalIgnoreCase.Equals(Env("GMC_SMETA_STARTUP_TRACE_DIR"),QuickReturnEvidenceDirectory("-trace"))&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!=""),
            "exclusive fresh quick-return manifest and tracing");
        if(!Guid.TryParse(manifest[2],out var guid)||!Guid.TryParse(manifest[4],out var epoch))
            throw new InvalidOperationException("TVINS_QUICK_RETURN missing exact identity");
        var fixture=new CrossHeldFixture(manifest[0],manifest[1],guid,manifest[3],epoch,"tvins-quick-return-C-");
        CrossHeldNeed(fixture.DatabaseGuid==QuickReturnGuid&&fixture.Epoch==QuickReturnEpoch&&fixture.Deployment==QuickReturnDeployment&&
            fixture.Deployment==Env("GMC_COST_DEPLOYMENT")&&Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==fixture.DatabaseGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==fixture.Epoch&&!File.Exists(fixture.Marker),
            "fresh reviewed quick-return copy only; no replay");
        return fixture;
    }

    internal static void ValidateTvinsQuickReturnSelector(string connection,int document)
    {
        _=RequireTvinsQuickReturn(connection,document);
        foreach(var dir in new[]{QuickReturnEvidenceDirectory("-live-input"),QuickReturnEvidenceDirectory("-trace")})
            CrossHeldNeed(!File.Exists(dir)&&(!Directory.Exists(dir)||!Directory.EnumerateFileSystemEntries(dir).Any()),
                "fresh independent quick-return trace directory required");
    }

    private static int RunTvinsCrossQuickReturn(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        _=RequireTvinsQuickReturn(connection,document);
        var acceptance=new CrossHeldAcceptance(page,connection,nonce,document,state,idle,unsafeState,quickReturn:true);
        const long a=57957,b=57973;
        const string field="price";
        var kpRadio=(RadioButton)page.FindName("EstimateModeTab");
        var matRadio=(RadioButton)page.FindName("MaterialsModeTab");
        var kpPanel=(Border)page.FindName("EstimateTablePanel");
        var matPanel=(Border)page.FindName("MaterialsPanel");
        var source=(DataGrid)page.FindName("EstimateGrid");
        // Use the actual mounted radio's Checked route (including
        // RestorePinnedEditorTab), never the private mode/owner setters.
        bool Request(RadioButton radio,string mode)
        {
            if(!radio.IsVisible||!radio.IsEnabled)return false;
            radio.IsChecked=true;
            return radio.IsChecked==true&&Equals(state("_visibleEstimateMode"),mode);
        }
        CrossHeldNeed(Request(matRadio,"materials"),"warm Materials radio refused before native input");
        Program.PumpUntil(()=>unsafeState()||idle()&&Equals(state("_visibleEstimateMode"),"materials")&&
            state("_scopedMaterialsFinancial") is not null,"quick return warm actual Materials");
        CrossHeldNeed(!unsafeState()&&idle(),"warm Materials not authoritative");
        page.UpdateLayout(); // setup only, before source Enter
        var matGrid=(DataGrid)((FrameworkElement)matPanel.Child).FindName("MaterialsGrid");
        var matItems=matGrid.ItemsSource;var matBasis=state("_scopedMaterialsFinancial");
        var matRows=matGrid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>r.PositionId is a or b).ToArray();
        CrossHeldNeed(matRows.Length==2&&matRows.Select(r=>r.PositionId).Order().SequenceEqual(new long[]{a,b})&&
            matRows.All(r=>!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source is not null),
            "exact physical warm rows; no substitute");
        CrossHeldNeed(Request(kpRadio,"estimate"),"warm parent return refused before native input");
        Program.PumpUntil(()=>unsafeState()||idle()&&Equals(state("_visibleEstimateMode"),"estimate"),"quick return prewarm KP");
        CrossHeldNeed(!unsafeState()&&idle(),"initial parent is not settled");
        page.UpdateLayout();
        var parent=state("_estimate");var basis=state("_scopedEstimateFinancial");var cursor=state("_scopedCursor");
        var items=source.ItemsSource;
        var parentOriginal=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
        var materialOriginal=matBasis is null?null:Member(matBasis,"Original") as SqlFinancialGraphOriginal;
        var parentSeries=basis is null?null:Member(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var materialSeries=matBasis is null?null:Member(matBasis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        CrossHeldNeed(parentOriginal is not null&&materialOriginal is not null&&parentOriginal.Identity==materialOriginal.Identity&&
            parentSeries is not null&&materialSeries is not null&&cursor is SqlWriteFeedCursor floor&&
            Member(matBasis!,"Cursor") is SqlWriteFeedCursor materialCursor&&materialCursor.IsSameCompletedCheckpoint(floor)&&
            new[]{a,b}.All(id=>parentSeries.Operands.TryGetValue(id,out var p)&&materialSeries.Operands.TryGetValue(id,out var q)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(p,q))&&
            ReferenceEquals(matItems,matGrid.ItemsSource)&&ReferenceEquals(matBasis,state("_scopedMaterialsFinancial")),
            "shared exact warm physical owners, checkpoint and original operands");
        var col=source.Columns.FirstOrDefault(c=>c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)==field||
             RuntimeInputBurstChecks.NativeField("Estimate",c.Header?.ToString()??"")==field));
        EditableEstimateRow Row(long id)
        {
            var rows=source.Items.OfType<EditableEstimateRow>().Where(r=>r.Id==id).Take(2).ToArray();
            if(rows is not [var row])throw new InvalidOperationException("TVINS_QUICK_RETURN exact parent physical row missing");
            return row;
        }
        var firstRow=Row(a);var secondRow=Row(b);
        CrossHeldNeed(col is not null&&new[]{firstRow,secondRow}.All(r=>!r.IsVirtual&&!r.IsGroup&&!r.IsSub&&!r.IsSystem&&!r.IsAreaSummary&&!r.OutOfKp),
            "actual ordinary sale column and exact pair");
        DataGridCell? Cell(EditableEstimateRow row)=>ScopedEnterHarness.VisibleCell(source,row,col!);
        // Pre-realize both rows outside the measured interval; never force
        // either container, scroll or layout after the quick return.
        if(Cell(secondRow) is null){source.ScrollIntoView(secondRow,col!);source.UpdateLayout();}
        if(Cell(firstRow) is null){source.ScrollIntoView(firstRow,col!);source.UpdateLayout();}
        CrossHeldNeed(Cell(firstRow) is not null&&Cell(secondRow) is not null&&ReferenceEquals(items,source.ItemsSource),
            "both exact KP cells warm/hit-testable before any input");
        var waitingProperty=typeof(EstimateView).GetField("WaitingTextProperty",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) as DependencyProperty;
        CrossHeldNeed(waitingProperty is not null&&source.GetValue(waitingProperty) is null,"no prior waiting draft");
        object? Waiting()=>source.GetValue(waitingProperty!);

        var before=ReadNative(connection,nonce,document,[a,b]);
        var first=new Sample(new(1,field,a,true)){NativeBefore=before[(a,field)],Input="840001"};
        var second=new Sample(new(2,field,b,true)){NativeBefore=before[(b,field)],Input="840002"};
        SqlWriteChange Change(Sample s)=>new(new(SqlWriteEntity.Position,s.Slot.Id,s.Slot.Field),
            SqlWriteValue.From(s.NativeBefore),SqlWriteValue.From(double.Parse(s.Input,CultureInfo.InvariantCulture)));
        SqlWriteChange[] expected=[Change(first),Change(second)];
        acceptance.BeginPair("Materials",first,second);
        var nextWait=new Sample(second.Slot); // only the existing explicit diagnostic input request
        long inputWaitEnd=0,lastLayoutTick=0;
        int observedLayoutUpdates=0;
        DispatcherWaitPhases? nextDispatcherPhases=null;
        bool observingLayout=false;

        object? burst=null,queue=null,lease=null;
        DispatcherOperation? kickoff=null;
        DispatcherPriority? priorityBefore=null,priorityAfterSelect=null,priorityAfterReturn=null,actualPriority=null;
        long correlation=0,selectStart=0,selectReturn=0,returnStart=0,returnReturn=0,kickoffStarted=0,kickoffCompleted=0,
            inputPost=0,inputDispatch=0,inputReady=0,inputDone=0;
        bool selected=false,covered=false,returned=false,pendingAtReturn=false,typed=false,safePrefix=false,exactHeld=false,
            waitingSeen=false,waitingCanceled=false,passiveRetired=false,sourceOwnerRetained=false;
        long? originBefore=null,originAfter=null,observedVisit=null;
        string outcome="not_exercised";
        Exception? inputFailure=null;
        string PassiveState()=>state("_financialRootPassive") is {} p?
            $"present=true active={Member(p,"Active")} sealed={Member(p,"Sealed")} paint_attempted={Member(p,"PaintAttempted")} returned_parent={Member(p,"ReturnedParent") is not null}":"present=false";
        string beforeReturnState="not_observed",afterReturnState="not_observed",inputState="not_observed";
        uint nativeFlagsAtAttempt=0;
        bool Prefix(int count)
        {
            if(burst is null||!ReferenceEquals(state("_scopedCellBurst"),burst)||!ReferenceEquals(state("_scopedQueue"),queue)||
                queue is not ContractCellSaveQueue {Blocked:false}||!ReferenceEquals(Member(burst,"FinancialRootBasis"),basis)||
                !ReferenceEquals(Member(burst,"Document"),parent)||!ReferenceEquals(Member(burst,"Cursor"),cursor)||
                Member(burst,"GroupLane") is not null||Member(burst,"CompanyRows") is not HashSet<long> ids||
                Member(burst,"FinancialReservations") is not IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> tickets)return false;
            return ids.SetEquals(expected.Take(count).Select(c=>c.Target.Id))&&tickets.Select(r=>r.Change).SequenceEqual(expected.Take(count));
        }
        bool PendingPrefix(int count)
        {
            var accepted=(Member(burst!,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
            return Prefix(count)&&!unsafeState()&&accepted is not null&&accepted.Length<=count&&
                accepted.All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&
                state("_scopedUndo") is System.Collections.ICollection {Count:0};
        }
        bool ParentCurrent()=>!unsafeState()&&returned&&kpRadio.IsChecked==true&&Equals(state("_visibleEstimateMode"),"estimate")&&
            kpPanel.IsVisible&&kpPanel.IsEnabled&&source.IsVisible&&source.IsEnabled&&state("_financialRootPassiveCover") is null&&
            ReferenceEquals(state("_estimate"),parent)&&ReferenceEquals(state("_scopedEstimateFinancial"),basis)&&
            ReferenceEquals(state("_scopedCursor"),cursor)&&ReferenceEquals(source.ItemsSource,items)&&
            GridSelectionScope.IsCurrentRow(source,secondRow)&&Prefix(1);
        bool Immediate(EditableEstimateRow row,Sample sample)=>row.DisplayAmountText==
            EstimateVisualPolicy.AmountText(Money.Amount(row.Source.Qty,Money.FromDouble(double.Parse(sample.Input,CultureInfo.InvariantCulture))));
        void ObserveStart(object? _,DispatcherHookEventArgs e)
        {if(ReferenceEquals(e.Operation,kickoff)){kickoffStarted=Stopwatch.GetTimestamp();actualPriority=e.Operation.Priority;}}
        void ObserveComplete(object? _,DispatcherHookEventArgs e)
        {if(ReferenceEquals(e.Operation,kickoff))kickoffCompleted=Stopwatch.GetTimestamp();}
        // LayoutUpdated is an observation of WPF layout notification, not
        // exclusive grid layout CPU. No traversal, resize, or forced layout.
        void ObserveLayout(object? _,EventArgs __)
        {
            if(inputPost==0||inputWaitEnd!=0||inputDispatch!=0)return;
            observedLayoutUpdates++;lastLayoutTick=Stopwatch.GetTimestamp();
        }
        void EndInputWait()
        {
            if(inputPost!=0&&inputWaitEnd==0)inputWaitEnd=Stopwatch.GetTimestamp();
            nextDispatcherPhases?.End();
        }
        var hooks=source.Dispatcher.Hooks;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            bool observing=false;
            try
            {
                using(var lockRow=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                    "JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx))
                {
                    lockRow.CommandTimeout=5;lockRow.Parameters.AddWithValue("@id",a);lockRow.Parameters.AddWithValue("@doc",document);
                    CrossHeldNeed(Convert.ToInt64(lockRow.ExecuteScalar())==a,"actual read-only held first root");
                }
                CrossHeldNeed(Gesture(source,firstRow,col!,first,()=>{},requireVisible:true),"source actual literal Enter failed; never replay");
                first.FinancialMoney=Immediate(firstRow,first);burst=state("_scopedCellBurst");queue=state("_scopedQueue");
                first.FinancialLane=Prefix(1);safePrefix=first.FinancialLane&&PendingPrefix(1);
                CrossHeldNeed(safePrefix,"source reservation not retained; never replay");
                if(Member(burst!,"FinancialCrossEdgeSequence") is long sequence)correlation=sequence;
                if(Member(burst!,"FinancialRootKickoff") is {} pin&&Member(pin,"Operation") is DispatcherOperation op&&
                    ReferenceEquals(Member(pin,"Tail"),Member(burst!,"Preparation"))&&ReferenceEquals(op.Dispatcher,source.Dispatcher)&&
                    op.Status==DispatcherOperationStatus.Pending&&op.Priority==DispatcherPriority.Background&&
                    Member(burst!,"Accepted") is System.Collections.ICollection {Count:0})
                {
                    kickoff=op;priorityBefore=op.Priority;
                    var originalTail=Member(pin,"Tail");var originalProof=Member(burst!,"FinancialParentProof");
                    var originRows=Member(burst!,"FinancialRootOriginRows");
                    originBefore=Member(burst!,"FinancialRootOriginVisit") is long originalVisit?originalVisit:null;
                    hooks.OperationStarted+=ObserveStart;hooks.OperationCompleted+=ObserveComplete;observing=true;
                    selectStart=Stopwatch.GetTimestamp();selected=Request(matRadio,"materials");selectReturn=Stopwatch.GetTimestamp();
                    priorityAfterSelect=op.Priority;lease=state("_financialRootPassive");
                    covered=selected&&matPanel.IsVisible&&!matPanel.IsEnabled&&state("_financialRootPassiveCover") is Border {IsVisible:true}&&
                        lease is not null&&ReferenceEquals(Member(lease,"Burst"),burst)&&Member(lease,"Active") is false&&Member(lease,"PaintAttempted") is false&&
                        ReferenceEquals(matItems,matGrid.ItemsSource)&&ReferenceEquals(matBasis,state("_scopedMaterialsFinancial"))&&
                        Prefix(1)&&op.Status==DispatcherOperationStatus.Pending&&kickoffStarted==0;
                    beforeReturnState=PassiveState();
                    if(covered)
                    {
                        returnStart=Stopwatch.GetTimestamp();returned=Request(kpRadio,"estimate");returnReturn=Stopwatch.GetTimestamp();
                        priorityAfterReturn=op.Priority;
                        pendingAtReturn=op.Status==DispatcherOperationStatus.Pending&&kickoffStarted==0&&PendingPrefix(1);
                        afterReturnState=PassiveState();
                        passiveRetired=state("_financialRootPassive") is null&&state("_financialRootPassiveCover") is null;
                        originAfter=Member(burst!,"FinancialRootOriginVisit") is long reboundVisit?reboundVisit:null;
                        observedVisit=state("_scopedEstimateVisit") is long actualVisit?actualVisit:null;
                        sourceOwnerRetained=ParentCurrent()&&originalTail is not null&&ReferenceEquals(Member(burst!,"Preparation"),originalTail)&&
                            originalProof is not null&&ReferenceEquals(Member(burst!,"FinancialParentProof"),originalProof)&&
                            ReferenceEquals(Member(burst!,"FinancialRootOriginRows"),originRows)&&ReferenceEquals(originRows,items)&&
                            originBefore is long previous&&originAfter==unchecked(previous+2)&&originAfter==observedVisit;
                        if(returned&&pendingAtReturn&&ParentCurrent())
                        {
                            var frame=new DispatcherFrame();DispatcherOperation? nextInput=null;
                            var timeout=new DispatcherTimer(DispatcherPriority.Background,source.Dispatcher){Interval=TimeSpan.FromSeconds(3)};
                            timeout.Tick+=(_,_)=>{outcome="not_exercised_input_deadline";frame.Continue=false;};
                            nextDispatcherPhases=new DispatcherWaitPhases(source.Dispatcher,cpu:true);
                            nextDispatcherPhases.Prepare(nextWait);
                            source.LayoutUpdated+=ObserveLayout;observingLayout=true;
                            inputPost=Stopwatch.GetTimestamp();
                            nextDispatcherPhases.Begin(nextWait,inputPost);
                            nextInput=source.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
                            {
                                inputDispatch=Stopwatch.GetTimestamp();
                                inputWaitEnd=inputDispatch;
                                EndInputWait();
                                try
                                {
                                    if(Stopwatch.GetElapsedTime(inputPost)>=TimeSpan.FromSeconds(3)){outcome="not_exercised_input_dispatch_deadline";return;}
                                    inputState=PassiveState();
                                    if(!ParentCurrent()||!PendingPrefix(1)){outcome="not_exercised_input_owner_changed";return;}
                                    var cell=Cell(secondRow);
                                    if(cell is null){outcome="not_exercised_returned_cell_not_visible";return;}
                                    typed=true;
                                    bool committed=Gesture(source,secondRow,col!,second,()=>inputReady=Stopwatch.GetTimestamp(),requireVisible:true);
                                    inputDone=Stopwatch.GetTimestamp();
                                    nativeFlagsAtAttempt=GridEditInteraction.NativeReadbackEditorFlags(source,GridEditInteraction.EditingCellContent(source));
                                    if(committed)
                                    {
                                        second.FinancialLane=Prefix(2);second.FinancialMoney=Immediate(secondRow,second);
                                        safePrefix=second.FinancialLane&&PendingPrefix(2);
                                        outcome=safePrefix?"returned_next_committed":"uncertain_second_reservation";
                                    }
                                    else
                                    {
                                        waitingSeen=Waiting() is not null;
                                        // Only an exact refused unsubmitted draft may be canceled;
                                        // never re-enter or retry a possibly accepted operation.
                                        safePrefix=second.CommitEvents==0&&PendingPrefix(1);
                                        if(safePrefix&&waitingSeen&&ReferenceEquals(source.CurrentCell.Item,secondRow)&&ReferenceEquals(source.CurrentCell.Column,col))
                                        {
                                            var p=PresentationSource.FromVisual(cell);
                                            if(p is not null)
                                            {
                                                var key=new KeyEventArgs(Keyboard.PrimaryDevice,p,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                                                cell.RaiseEvent(key);
                                                if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;cell.RaiseEvent(key);}
                                                waitingCanceled=Waiting() is null;
                                            }
                                        }
                                        safePrefix&=Waiting() is null&&!GridEditInteraction.HasPendingEdit(source)&&
                                            GridEditInteraction.EditingCellContent(source) is null&&PendingPrefix(1);
                                        outcome=!safePrefix?"uncertain_second_refusal":
                                            second.Reason=="native_begin_canceled"||second.Reason=="first_symbol_not_ready"?
                                            "returned_editor_refused_"+second.Reason:"not_exercised_"+second.Reason;
                                    }
                                }
                                catch(Exception ex){inputFailure=ex;safePrefix=false;outcome="uncertain_input_exception";}
                                finally{frame.Continue=false;}
                            }));
                            timeout.Start();try{Dispatcher.PushFrame(frame);}finally{timeout.Stop();EndInputWait();}
                            if(nextInput.Status==DispatcherOperationStatus.Pending)nextInput.Abort(); // diagnostic only
                        }
                        else outcome=!returned?"return_refused":!pendingAtReturn?"not_exercised_kickoff_before_return":"not_exercised_return_owner_changed";
                    }
                    else outcome=!selected?"covered_tab_selection_refused":"not_exercised_no_pending_cover";
                }
                else outcome="not_exercised_initial_kickoff_not_pending";
                if(safePrefix&&inputFailure is null&&PendingPrefix(second.Committed?2:1))
                    exactHeld=acceptance.ObservePreAck(conn,tx,"Materials",burst,second.Committed);
                else safePrefix=false;
            }
            finally
            {
                EndInputWait();nextDispatcherPhases?.Dispose();
                if(observingLayout)source.LayoutUpdated-=ObserveLayout;
                if(observing){hooks.OperationStarted-=ObserveStart;hooks.OperationCompleted-=ObserveComplete;}
                tx.Rollback(); // exact held read only, release once
            }
        }
        Console.WriteLine($"QUICK_RETURN_QPC sequence={correlation} frequency={Stopwatch.Frequency} select_start={selectStart} select_return={selectReturn} return_start={returnStart} return_return={returnReturn} kickoff_started={kickoffStarted} kickoff_completed={kickoffCompleted} input_post={inputPost} input_dispatch={inputDispatch} input_ready={inputReady} input_done={inputDone}"+
            $" kickoff_before={priorityBefore?.ToString()??"none"} after_select={priorityAfterSelect?.ToString()??"none"} after_return={priorityAfterReturn?.ToString()??"none"} actual_started_priority={actualPriority?.ToString()??"none"}");
        // Add no logging until the actual gesture and held-read cleanup end.
        // Exclusive dispatcher priority buckets deliberately retain unknown /
        // message-pump time; the CPU/cycle delta describes the whole wait.
        if(inputPost!=0&&inputWaitEnd!=0&&nextWait.WaitTicks is {} ticks&&nextWait.WaitOperations is {} ops)
        {
            string Bucket(int i)=>i==11?"unclassified":((DispatcherPriority)i).ToString();
            string phases=string.Join(' ',Enumerable.Range(0,ticks.Length).Where(i=>ticks[i]>0||ops[i]>0)
                .Select(i=>$"{Bucket(i)}_ms={1000d*ticks[i]/Stopwatch.Frequency:F2} {Bucket(i)}_ops={ops[i]}"));
            double lastLayoutMs=lastLayoutTick==0?double.NaN:Stopwatch.GetElapsedTime(inputPost,lastLayoutTick).TotalMilliseconds;
            Console.WriteLine($"QUICK_RETURN_DISPATCHER sequence={correlation} actual_input_dispatch={inputDispatch!=0} " +
                $"input_post_tick={inputPost} wait_end_tick={inputWaitEnd} wait_ms={Stopwatch.GetElapsedTime(inputPost,inputWaitEnd).TotalMilliseconds:F2} " +
                $"accounted_ms={1000d*ticks.Sum()/Stopwatch.Frequency:F2} wait_ui_cpu_ms={nextWait.WaitCpuMs:F2} wait_ui_cycles={nextWait.WaitCpuCycles?.ToString()??"unavailable"} " +
                $"observed_layout_updates={observedLayoutUpdates} last_layout_tick={lastLayoutTick} last_layout_from_post_ms={lastLayoutMs:F2} {phases}");
        }
        else Console.WriteLine("QUICK_RETURN_DISPATCHER outcome=not_exercised_no_input_post");
        Console.WriteLine($"QUICK_RETURN_HANDBACK passive_retired={passiveRetired} exact_source_owner_tail_proof={sourceOwnerRetained} origin_before={originBefore} origin_after={originAfter} observed_visit={observedVisit}");
        Console.WriteLine($"QUICK_RETURN_ATTEMPT outcome={outcome} selected={selected} covered={covered} returned={returned} pending_at_return={pendingAtReturn} typed={typed} second_ready={second.Ready} second_committed={second.Committed} second_commit_events={second.CommitEvents} reason={second.Reason} waiting_seen={waitingSeen} waiting_canceled={waitingCanceled} native_flags_at_attempt={nativeFlagsAtAttempt:X4} exact_known_prefix={safePrefix} actual_held={exactHeld} before_return=[{beforeReturnState}] after_return=[{afterReturnState}] at_input=[{inputState}]");
        if(!safePrefix||inputFailure is not null||unsafeState())
        {
            Console.WriteLine("QUICK_RETURN_TERMINAL uncertain=true no_inverse=true no_replay=true");
            return 1;
        }
        Program.PumpUntil(()=>unsafeState()||idle()&&state("_financialRootPassive") is null&&state("_financialRootPassiveCover") is null,
            "quick return authoritative settlement of known prefix");
        if(unsafeState()||!idle())return 1;
        var final=ReadNative(connection,nonce,document,[a,b]);
        first.Verified=MatchesNative(field,final.GetValueOrDefault((a,field)),first.Input);
        second.Verified=second.Committed&&MatchesNative(field,final.GetValueOrDefault((b,field)),second.Input);
        if(!second.Committed&&!SqlWriteValue.From(second.NativeBefore).MatchesNative(final.GetValueOrDefault((b,field))))return 1;
        var samples=second.Committed?new List<Sample>{first,second}:new List<Sample>{first};
        VerifyFinancialReceipts("QuickReturn",samples,new HashSet<object>(ReferenceEqualityComparer.Instance){burst!},1,connection,nonce,before,final,
            (Guid)(state("_scopedSession")??throw new InvalidOperationException("Missing scoped session")));
        bool both=acceptance.FinishPair("Materials",samples);
        bool restored=acceptance.LastRestoredForward==samples.Count;
        bool pass=selected&&covered&&returned&&pendingAtReturn&&passiveRetired&&sourceOwnerRetained&&typed&&exactHeld&&both&&restored&&first.FinancialMoney&&second.FinancialMoney&&
            first.FinancialReceipt&&second.FinancialReceipt&&correlation>0&&kickoffStarted>returnReturn&&kickoffCompleted>=kickoffStarted;
        Console.WriteLine($"QUICK_RETURN_TERMINAL outcome={outcome} pass={pass} exact_held={exactHeld} own_forward={acceptance.LastRestoredForward} own_undo={acceptance.LastRestoredForward} graph_restored={restored} journal={(restored?acceptance.LastRestoredForward*2:-1)} no_replay=true");
        return pass?0:1; // Known refused prefix restored is RED, not a hidden pass.
    }
}
