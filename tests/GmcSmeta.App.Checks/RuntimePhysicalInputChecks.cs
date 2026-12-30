using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real test-copy document, with native routed mouse/text/Enter events rather
// than BeginEdit or assignments to editor.Text. No private admission probes.
internal static partial class RuntimePhysicalInputChecks
{
    private const int NumericQuota=30, TextQuota=6;
    private const double Budget=50;
    internal const string StrictBurstFlag="GMC_INPUT_PHYSICAL_STRICT_01_5";
    internal static bool StrictBurst=>Environment.GetEnvironmentVariable(StrictBurstFlag)=="1";
    private static readonly string[] NumericFields=["qty","price","purchase_price"];
    private static readonly string[] NativeFields=["name","unit","qty","price","purchase_price","formulas"];
    private sealed record Slot(int Index,string Field,long Id,bool Known)
    {
        internal bool Numeric=>NumericFields.Contains(Field);
    }
    private readonly record struct ScrollRow(bool Realized,bool Template,bool MeasureValid,bool ArrangeValid);
    private sealed record ScrollObservation(double NativeMs,double LayoutMs,ScrollRow BeforeLayout,ScrollRow AfterLayout,
        bool GridTemplate,bool RowsEnabled,bool ColumnsEnabled,bool Virtualizing,VirtualizationMode Mode,ScrollUnit Unit);
    private sealed class Sample(Slot slot)
    {
        internal readonly Slot Slot=slot;
        internal string Input="",Reason="not_dispatched";
        internal bool InitiallyVisible,VisibleAtInput,Clicked,ClickClean,Attempted,Ready,CommitAttempted,Committed,Immediate,Verified;
        internal bool FinancialLane,FinancialMoney,FinancialReceipt;
        internal bool ChaosComposedQuantity,ChaosSimpleQuantity,ChaosSimpleQuantityHasHint,ChaosDeniedNoOwnReceipt;
        internal bool ChaosAnchorPending,ChaosAnchorBeforeAck,ChaosAnchorCatalogExact;
        internal ChaosRefusal? ChaosEditorRefusal;
        internal string? ChaosEditorEvidence;
        internal ChaosQuantityShape? ChaosSummaryQuantityShape;
        internal Guid OperationId;
        internal PriceSeriesObservation? RowPrice;
        internal PriceSeriesPhases? RowPricePhases;
        internal object? NativeBefore;
        internal int CommitEvents,PreviousEnterIndex;
        internal double QueueMs,ScrollMs,ClickMs=double.NaN,FirstSymbolMs=double.NaN,InputMs=double.NaN,NextMs=double.NaN,EnterMs=double.NaN;
        internal DateTime? AttemptUtc,CommitUtc;
        internal ScrollObservation? ScrollPhase;
        internal bool ViewportFitObserved;
        internal int QueueViewportFitCount,ScrollViewportFitCount;
        internal double QueueViewportFitMs,ScrollViewportFitMs;
        internal void QueueViewportFit(string name,double ms)
        {
            if(name=="document_viewport_fit"){QueueViewportFitCount++;QueueViewportFitMs+=ms;}
        }
        internal void ScrollViewportFit(string name,double ms)
        {
            if(name=="document_viewport_fit"){ScrollViewportFitCount++;ScrollViewportFitMs+=ms;}
        }
        // Allocated only for the explicit diagnostic run, not the normal budget run.
        internal long[]? WaitTicks;
        internal double WaitCpuMs=double.NaN,EnterCpuMs=double.NaN;
        internal ulong? WaitCpuCycles,EnterCpuCycles;
        internal Dictionary<string,(double Ms,int Count)>? EditorPhases;
        internal void ColdEditorPhase(string name,double milliseconds)
        {
            EditorPhases??=new(StringComparer.Ordinal);
            var prior=EditorPhases.GetValueOrDefault(name);
            EditorPhases[name]=(prior.Ms+milliseconds,prior.Count+1);
        }
        internal int EnterCurrentCellChanges,EnterSelectionChanges,EnterLayoutUpdates,EnterScrollChanges;
        internal double EnterScrollDistance;
        internal double CellEndingOffsetMs=double.NaN,RowEndingOffsetMs=double.NaN,
            CurrentCellOffsetMs=double.NaN,SelectionOffsetMs=double.NaN,LastLayoutOffsetMs=double.NaN;
        internal int[]? WaitOperations;
        internal double LocateEditorMs=double.NaN,PreviewKeyMs=double.NaN,BubbleKeyMs=double.NaN;
        internal void EnterPhase(string phase,double milliseconds)
        {
            switch(phase)
            {
                case "locate_editor":LocateEditorMs=milliseconds;break;
                case "preview_key":PreviewKeyMs=milliseconds;break;
                case "bubble_key":BubbleKeyMs=milliseconds;break;
            }
        }
        internal bool Fast=>Ready && VisibleAtInput && QueueMs+InputMs<=Budget &&
            (!InitiallyVisible || double.IsNaN(NextMs) || NextMs<=Budget) && Committed && EnterMs<=Budget;
    }

    // Observe the actual higher-priority operations WPF executes before an Input
    // gesture. Exclusive time buckets (including nested dispatcher operations) sum
    // to the measured wait; the unclassified bucket is message pump/other time,
    // not evidence of SQL or rendering. Priority is not a callback identity.
    // No OperationPosted handler, reflection, per-operation I/O or dispatcher posts.
    // Opt-in Windows thread CPU clock. Two native calls per measured span,
    // no background sampling, messages, writes, or assumptions about unclassified
    // wall time. CPU is for the whole span, not a single Dispatcher bucket.
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(IntPtr thread,out ulong cycles);
    private static ulong? ThreadCycles()=>QueryThreadCycleTime(GetCurrentThread(),out var cycles)?cycles:null;
    // Raw cycle counter only. Frequency and scheduling vary; never convert to ms.
    private static ulong? CycleDelta(ulong? before)=>
        before is ulong start&&ThreadCycles() is ulong end&&end>=start?end-start:null;
    private static long ThreadCpuTicks()=>GetThreadTimes(GetCurrentThread(),out _,out _,out long kernel,out long user)?kernel+user:-1;
    private static double ThreadCpuElapsed(long before)
    {
        long after=ThreadCpuTicks();
        return before<0||after<before?double.NaN:(after-before)/10000d;
    }

    private sealed class NativeEnterObservation:IDisposable
    {
        private readonly DataGrid grid;
        private readonly Sample sample;
        private readonly ScrollChangedEventHandler scroll;
        private readonly ScrollViewer? viewport;
        private readonly long started;
        private readonly ulong? startedCycles;
        private readonly long wallStarted;
        internal NativeEnterObservation(DataGrid grid,Sample sample)
        {
            this.grid=grid;this.sample=sample;
            scroll=Scroll;viewport=GridViewportOffsets.FindScrollViewer(grid);
            grid.CurrentCellChanged+=Cell;
            grid.SelectionChanged+=Selection;
            grid.LayoutUpdated+=Layout;
            grid.CellEditEnding+=CellEnding;
            grid.RowEditEnding+=RowEnding;
            grid.AddHandler(ScrollViewer.ScrollChangedEvent,scroll,true);
            started=ThreadCpuTicks();startedCycles=ThreadCycles();wallStarted=Stopwatch.GetTimestamp();
        }
        private double Offset()=>Stopwatch.GetElapsedTime(wallStarted).TotalMilliseconds;
        // Test subscriptions are after the production handlers. These offsets
        // describe the observed native event order, not exclusive handler CPU.
        private void CellEnding(object? sender,DataGridCellEditEndingEventArgs e)=>sample.CellEndingOffsetMs=Offset();
        private void RowEnding(object? sender,DataGridRowEditEndingEventArgs e)=>sample.RowEndingOffsetMs=Offset();
        private void Cell(object? sender,EventArgs e){sample.EnterCurrentCellChanges++;sample.CurrentCellOffsetMs=Offset();}
        private void Selection(object sender,SelectionChangedEventArgs e){sample.EnterSelectionChanges++;sample.SelectionOffsetMs=Offset();}
        private void Layout(object? sender,EventArgs e){sample.EnterLayoutUpdates++;sample.LastLayoutOffsetMs=Offset();}
        private void Scroll(object sender,ScrollChangedEventArgs e)
        {
            if(viewport is null||!ReferenceEquals(e.OriginalSource,viewport))return;
            sample.EnterScrollChanges++;
            sample.EnterScrollDistance+=Math.Abs(e.HorizontalChange)+Math.Abs(e.VerticalChange);
        }
        public void Dispose()
        {
            sample.EnterCpuMs=ThreadCpuElapsed(started);sample.EnterCpuCycles=CycleDelta(startedCycles);
            grid.CurrentCellChanged-=Cell;
            grid.SelectionChanged-=Selection;
            grid.LayoutUpdated-=Layout;
            grid.CellEditEnding-=CellEnding;
            grid.RowEditEnding-=RowEnding;
            grid.RemoveHandler(ScrollViewer.ScrollChangedEvent,scroll);
        }
    }

    private sealed class DispatcherWaitPhases:IDisposable
    {
        private const int Unclassified=11;
        private readonly DispatcherHooks _hooks;
        private readonly List<(DispatcherOperation Operation,int Priority)> _stack=new(16);
        private Sample? _sample;
        private long _last;
        private bool _disposed;
        private readonly bool _cpu;
        private long _cpuStart;
        private ulong? _cycleStart;
        internal DispatcherWaitPhases(Dispatcher dispatcher,bool cpu)
        {
            _hooks=dispatcher.Hooks;
            _cpu=cpu;
            _hooks.OperationStarted+=Started;
            _hooks.OperationCompleted+=Completed;
        }
        internal void Prepare(Sample sample)
        {
            sample.WaitTicks=new long[Unclassified+1];
            sample.WaitOperations=new int[Unclassified+1];
        }
        internal void Begin(Sample sample,long requested)
        {
            _stack.Clear();_sample=sample;_last=requested;
            if(_cpu){_cpuStart=ThreadCpuTicks();_cycleStart=ThreadCycles();}
        }
        private void Charge(long now)
        {
            if(_sample is not {} sample)return;
            int bucket=_stack.Count==0?Unclassified:_stack[^1].Priority;
            sample.WaitTicks![bucket]+=now-_last;_last=now;
        }
        private void Started(object? sender,DispatcherHookEventArgs e)
        {
            if(_sample is not {} sample)return;
            Charge(Stopwatch.GetTimestamp());
            int priority=(int)e.Operation.Priority;
            int bucket=priority>=0&&priority<Unclassified?priority:Unclassified;
            sample.WaitOperations![bucket]++;
            _stack.Add((e.Operation,bucket));
        }
        private void Completed(object? sender,DispatcherHookEventArgs e)
        {
            if(_sample is null)return;
            Charge(Stopwatch.GetTimestamp());
            for(int i=_stack.Count-1;i>=0;i--)
                if(ReferenceEquals(_stack[i].Operation,e.Operation)){_stack.RemoveAt(i);break;}
        }
        internal void End()
        {
            if(_sample is null)return;
            Charge(Stopwatch.GetTimestamp());
            if(_cpu){_sample.WaitCpuMs=ThreadCpuElapsed(_cpuStart);_sample.WaitCpuCycles=CycleDelta(_cycleStart);}
            _sample=null;_stack.Clear();
        }
        internal static void Log(string tab,Sample sample)
        {
            if(sample.WaitTicks is not {} ticks||sample.WaitOperations is not {} count)return;
            string Bucket(int i)=>i==Unclassified?"unclassified":((DispatcherPriority)i).ToString();
            string phases=string.Join(' ',Enumerable.Range(0,ticks.Length).Where(i=>ticks[i]>0||count[i]>0)
                .Select(i=>$"{Bucket(i)}_ms={1000d*ticks[i]/Stopwatch.Frequency:F2} {Bucket(i)}_ops={count[i]}"));
            Console.WriteLine($"PHYSICAL_DISPATCHER {tab} index={sample.Slot.Index} initially_visible={sample.InitiallyVisible} queue_ms={sample.QueueMs:F2} "+
                $"accounted_ms={1000d*ticks.Sum()/Stopwatch.Frequency:F2} wait_ui_cpu_ms={sample.WaitCpuMs:F2} wait_ui_raw_cycles={sample.WaitCpuCycles?.ToString()??"unavailable"} {phases}");
            Console.WriteLine($"PHYSICAL_ENTER_PHASE {tab} index={sample.Slot.Index} enter_ms={sample.EnterMs:F2} "+
                $"locate_editor_ms={sample.LocateEditorMs:F2} preview_key_ms={sample.PreviewKeyMs:F2} bubble_key_ms={sample.BubbleKeyMs:F2} "+
                $"enter_ui_cpu_ms={sample.EnterCpuMs:F2} enter_ui_raw_cycles={sample.EnterCpuCycles?.ToString()??"unavailable"} current_cell_changes={sample.EnterCurrentCellChanges} selection_changes={sample.EnterSelectionChanges} "+
                $"layout_updates={sample.EnterLayoutUpdates} scroll_changes={sample.EnterScrollChanges} scroll_distance={sample.EnterScrollDistance:F2} "+
                $"after_cell_ending_offset_ms={sample.CellEndingOffsetMs:F2} after_row_ending_offset_ms={sample.RowEndingOffsetMs:F2} "+
                $"current_cell_offset_ms={sample.CurrentCellOffsetMs:F2} selection_offset_ms={sample.SelectionOffsetMs:F2} last_layout_offset_ms={sample.LastLayoutOffsetMs:F2}");
            if(sample.EditorPhases is {} editor)
                Console.WriteLine($"PHYSICAL_EDITOR_PHASE {tab} index={sample.Slot.Index} first_symbol_ms={sample.FirstSymbolMs:F2} inclusive_spans=true includes_first_and_commit=true "+
                    string.Join(' ',editor.Select(p=>$"{p.Key}_ms={p.Value.Ms:F2} {p.Key}_count={p.Value.Count}")));
        }
        public void Dispose()
        {
            if(_disposed)return;_disposed=true;End();
            _hooks.OperationStarted-=Started;
            _hooks.OperationCompleted-=Completed;
        }
    }

    // Observations after a failed gesture / terminal wait, outside the measured input span.
    // Never dump the connection, native text/value or error detail; only owner-state flags and counts.
    private static void PrintGuardState(EstimateView page,Func<string,object?> State,string tab,string phase,int index)
    {
        var scoped=State("_scopedQueue") as ContractCellSaveQueue;
        var legacy=State("_cellSaveQueue") as ContractCellSaveQueue;
        var burst=State("_scopedCellBurst");
        var accepted=burst is null?null:Member(burst,"Accepted") as System.Collections.ICollection;
        var failure=scoped?.FirstFailure??legacy?.FirstFailure;
        Console.WriteLine($"PHYSICAL_GUARD_STATE {tab} phase={phase} index={index} cache_busy={page.CacheReadOrWriteInProgress} " +
            $"unsettled={page.HasUnsettledCacheWrites} nested_busy={page.NestedCacheAsyncInProgress} " +
            $"refreshing={State("_refreshing") is true} reload={State("_reloadCancellation") is not null} pending_writes={State("_pendingWrites")??0} " +
            $"scoped_pending={scoped?.PendingCount??0} scoped_blocked={scoped?.Blocked==true} legacy_pending={legacy?.PendingCount??0} legacy_blocked={legacy?.Blocked==true} " +
            $"burst_present={burst is not null} accepted={accepted?.Count??0} stage_readback={State("_stageReadbackRequired") is true} " +
            $"awaiting_readback={State("_saveAwaitingReadback") is true} save_error={State("_saveError") is not null} " +
            $"unresolved={State("_scopedUnresolved") is not null} server_conflict={State("_serverConflict") is true} " +
            $"queue_failure={failure is not null} unknown_commit={failure?.UnknownCommit==true}");
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable(SummarySameSrcIdleReverseFlag)=="1")
            return RunSummarySameSrcIdleReverse(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySamePresentQtyReverseFlag)=="1")
            return RunSummarySamePresentQtyReverse(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySamePresentQtyFourFlag)=="1")
            return RunSummarySamePresentQtyFour(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySamePresentQtyThirtyFlag)=="1")
            return RunSummarySamePresentQtyThirty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySameQtyHistoryFlag)=="1")
            return RunSummarySameQtyHistory(page,connection,nonce,document);
        if(MaterialsSameSingletonHeldRequested)
            return RunMaterialsSameSingletonHeldQa(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(LinkedQtyThirtyFlag) is not null)
            return RunLinkedQtyThirty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummaryPriceThirtyFlag) is {Length:>0})
            return RunSummaryPriceThirty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(MaterialsSameThirtyFlag) is {Length:>0})
            return RunMaterialsSameThirty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(MaterialsSameSaleHistoryFlag) is not null)
            return RunMaterialsSameSaleHistory(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySamePresentQtyFlag)=="1")
            return RunSummarySamePresentQty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySameGroupQtyTwelveFlag)=="1")
            return RunSummarySameGroupQtyTwelve(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySameGroupQtyFlag)=="1")
            return RunSummarySameGroupQty(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(MaterialsSameGroupQtyFlag) is {Length:>0})
            return RunMaterialsSameGroupQty(page,connection,nonce,document);
        var chaos=ReadChaosSeed();
        var rowPrices=ReadPriceSeriesFixture(connection,nonce,document);
        bool verifiedCampaign=chaos.HasValue||rowPrices is not null;
        bool rowPriceDiagnostic=rowPrices?.Diagnostic==true;
        bool anchoredChaos=chaos==ChaosAnchorSeed,visibleOnly=chaos is ChaosVisibleSeed or ChaosVisiblePhasesSeed;
        if(anchoredChaos&&(document!=20066||
            Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!="853ab4fc-b107-4650-aefd-1768f34b821e"||
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!="5eede4a4811347679caf133d5de113c6"||
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!="67c4cd81-bcfe-47b1-b27f-ed2b4355499b"||
            new SqlConnectionStringBuilder(connection).InitialCatalog!="GmcSmetaPilot_Test_Dot_FinalQA_ChaosTVINS_20261229A"||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)||!SqlRuntimeAdmission.Active))
            throw new InvalidOperationException("Anchored chaos requires exact fresh TVINS fixture");
        var rng=chaos is int seed?new Random(seed):null;
        bool financialSingle=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_ROOTS")=="1";
        bool financialMixed=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_MIXED")=="1";
        bool repeatField=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_REPEAT_FIELD")=="1";
        bool sameRoot=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_SAME_ROOT")=="1" || repeatField;
        bool financialRoots=financialSingle||financialMixed;
        if(sameRoot&&!financialMixed)throw new InvalidOperationException("Same-root check requires mixed financial mode");
        bool strict=StrictBurst;
        bool mixed=strict||Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_MIXED")=="1";
        bool ownHistory=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_FINANCIAL_HISTORY")=="1";
        bool nativeDiagnostic=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1";
        bool dispatcherDiagnostic=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_DISPATCHER_PHASES")=="1" || nativeDiagnostic;
        if(dispatcherDiagnostic)Console.WriteLine($"PHYSICAL_DIAGNOSTICS dispatcher_phases=True native_phases={nativeDiagnostic} startup_trace={StartupTrace.Enabled} no_per_event_io=True");
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            financialSingle&&financialMixed || financialRoots==mixed || ownHistory&&!financialRoots ||
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")!=document.ToString(CultureInfo.InvariantCulture))
            throw new InvalidOperationException("Physical mixed test requires the caller's verified disposable document");
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        // Status observation only: never invoke a private candidate/admission
        // method, change a guard, or re-submit an uncertain write.
        object? State(string key)=>typeof(EstimateView).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(page);
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true ||
            verifiedCampaign&&(State("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null)||
                State("_cellSaveQueue") is ContractCellSaveQueue legacy&&(legacy.Blocked||legacy.FirstFailure is not null));
        void DiagnosticSnapshot(string tab,string phase,int index)=>PrintGuardState(page,State,tab,phase,index);

        if(State("_estimate") is not EstimateDocument owner || owner.ContractId!=document || owner.Locked)
            throw new InvalidOperationException("The mounted document is not the selected editable test KP");

        Guid chaosSession=Guid.Empty;
        if(verifiedCampaign)
        {
            chaosSession=State("_scopedSession") is Guid session?session:Guid.Empty;
            if(chaosSession==Guid.Empty||Unsafe()||!Idle())throw new InvalidOperationException("Chaos preflight has no settled exact owner/session");
            if(rowPrices is not null)
            {
                RequirePriceSeriesFresh(rowPrices,connection,nonce,owner,State,chaosSession);
                ClaimChaos(document,0); // unique existing disposable-campaign consumption marker
                Console.WriteLine($"ROW_PRICE_CAMPAIGN document={document} system={rowPrices.System} native_eligible={rowPrices.Roots.Length} diagnostic={rowPriceDiagnostic} startup_trace={StartupTrace.Enabled} no_retry=True routed=True");
            }
            else if(chaos is int runSeed)
            {
                if(visibleOnly)RequireVisibleChaosFixture(connection,nonce,document,State);
                ClaimChaos(document,runSeed);
                // The exact native target and mounted session were already admitted;
                // this marker joins the actual process to its externally pinned trace.
                var fixtureId=Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var fixtureGuid)&&fixtureGuid!=Guid.Empty?fixtureGuid.ToString("N"):"UNKNOWN";
                var traceSha=Environment.GetEnvironmentVariable("GMC_SMETA_TEST_DIAGNOSTICS_SHA");
                if(traceSha is not {Length:40} || !traceSha.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'))traceSha="UNKNOWN";
                Console.WriteLine(FormattableString.Invariant($"FORGE_PHYSICAL_CAMPAIGN_IDENTITY database_guid={fixtureId} document={document} pid={Environment.ProcessId} trace_sha={traceSha} session={(chaosSession==Guid.Empty?"UNKNOWN":chaosSession.ToString("N"))} seed={runSeed}"));
                Console.WriteLine($"CHAOS_CAMPAIGN seed={runSeed} document={document} no_retry=True routed=True visible_only={visibleOnly}");
            }
        }
        // Only this off-screen fixture window is activated. All input events
        // below are routed to its own WPF cell, never the OS/global input queue.
        Window.GetWindow(page)?.Activate();
        if(Environment.GetEnvironmentVariable(AreaChildManifestFlag) is not null)return RunAreaChildQuantity(page,connection,nonce,document,State,Idle);
        if(Environment.GetEnvironmentVariable(AreaRootPriceManifestFlag) is not null)return RunAreaRootPrice(page,connection,nonce,document,State,Idle);
        if(Environment.GetEnvironmentVariable(Large27DerivedFlag) is not null)return RunLarge27DerivedIdle(page,connection,nonce,document,State,Idle);
        if(Environment.GetEnvironmentVariable(LinkedNoteQaFlag) is not null)return RunLinkedNoteQa(page,connection,nonce,document,State,Idle);
        if(Environment.GetEnvironmentVariable(FinalQaLinkedFlag) is {Length:>0})
            return RunFinalQaLinkedMixed(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaLinkedSequentialFlag) is {Length:>0})
            return RunFinalQaLinkedSequential(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaLinkedDeferredFlag) is {Length:>0}||
            Environment.GetEnvironmentVariable(FinalQaLinkedDeferredDiagnosticFlag) is {Length:>0}||
            Environment.GetEnvironmentVariable(FinalQaLinkedDeferredFixedFlag) is {Length:>0})
            return RunFinalQaLinkedDeferred(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaSearchNoteFlag) is {Length:>0})
            return RunFinalQaSearchNote(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaViewFlag) is {Length:>0})
            return RunFinalQaGroupView(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaMaterialsViewportFlag) is {Length:>0})
            return RunFinalQaMaterialsViewport(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaMaterialsViewRaceFlag) is {Length:>0})
            return RunFinalQaMaterialsViewRace(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaMaterialsViewDeferredFlag) is {Length:>0})
            return RunFinalQaMaterialsViewDeferred(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySameSingletonQaFlag) is {Length:>0})
            return RunSummarySameSingletonQa(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(SummarySameSingletonHeldQaFlag) is {Length:>0})
            return RunSummarySameSingletonHeldQa(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(TvinsWorkLabelFlag) is {Length:>0})
            return RunTvinsWorkLabel(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(TvinsEstimate30Flag) is not null)
            return RunTvinsEstimateHeld30(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(TvinsQuickReturnFlag) is not null)
            return RunTvinsCrossQuickReturn(page,connection,nonce,document,State,Idle,Unsafe);
        if(Environment.GetEnvironmentVariable(FinalQaTvinsChaosFlag) is {Length:>0})
            return RunFinalQaTvinsChaos(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaReadbackFailureFlag) is {Length:>0})
            return RunFinalQaReadbackFailure(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(AbsentIdentityFlag) is {Length:>0})
            return RunAbsentIdentity(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaGroupRenameFlag) is {Length:>0})
            return RunFinalQaGroupRename(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable(FinalQaTvinsUnitFlag) is {Length:>0})
            return RunFinalQaTvinsUnit(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_CLICK_COMMIT_SERIES") is {Length:>0} clickTab)
        {
            if(clickTab is not ("1" or "Estimate" or "Materials" or "Summary"))
                throw new InvalidOperationException("Click-commit tab must be Estimate, Materials or Summary (1 retains the original qty/price check).");
            return RunMixedIndependentSeries(page,connection,nonce,document,State,Idle,Unsafe,clickTab=="1"?"Estimate":clickTab,
                clickCommit:true,clickIncludePlan:clickTab!="1");
        }
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ROOT_SAME_ROW") is {} companyPairTab &&
            companyPairTab is ("Estimate" or "Materials" or "Summary"))
            return RunMixedIdentityMatrix(page,connection,nonce,document,State,Idle,Unsafe,companyPairTab,company:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ROOT_NOTE_IDENTITY") is {} noteIdentityTab && noteIdentityTab is ("Estimate" or "Materials"))
            return RunMixedIndependentSeries(page,connection,nonce,document,State,Idle,Unsafe,noteIdentityTab,financialRootNotes:true,financialRootIdentity:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ROOT_IDENTITY") is {} identityTab &&
            identityTab is ("Estimate" or "Materials" or "Summary"))
            return RunMixedIndependentSeries(page,connection,nonce,document,State,Idle,Unsafe,identityTab,financialRootIdentity:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ROOT_NOTE") is "1" or "Materials")
            return RunMixedIndependentSeries(page,connection,nonce,document,State,Idle,Unsafe,
                Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ROOT_NOTE")=="Materials"?"Materials":"Estimate",financialRootNotes:true);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_INDEPENDENT_SERIES") is {Length:>0} seriesTab)
            return RunMixedIndependentSeries(page,connection,nonce,document,State,Idle,Unsafe,seriesTab);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_IDENTITY_MATRIX") is {Length:>0} mixedTab)
            return RunMixedIdentityMatrix(page,connection,nonce,document,State,Idle,Unsafe,mixedTab);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MATERIAL_QTY_TEXT")=="1")
            return RunMaterialQuantityText(page,connection,nonce,document,State,Idle,Unsafe);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_ACTIVE_CROSS_NAVIGATION")=="1")
        {
            string? reverse=Environment.GetEnvironmentVariable("GMC_INPUT_CROSS_REVERSE");
            if(reverse is not (null or "diagnostic"))throw new InvalidOperationException("Only explicit reverse refusal diagnostic is available.");
            return reverse=="diagnostic"?RunReverseRefusalDiagnostic(page,connection,nonce,document,State,Idle,Unsafe):
                RunActiveCrossNavigation(page,connection,nonce,document,State,Idle,Unsafe);
        }
        if(Environment.GetEnvironmentVariable("GMC_INPUT_FINANCIAL_PASSIVE_NAVIGATION")=="1")
            return RunPassiveNavigation(page,connection,nonce,document,State,Idle,Unsafe);
        if(strict)
        {
            // CacheRowWeight is not a database position count. Prove the size on
            // the already admitted disposable owner before sending any gesture.
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc",conn);
            cmd.Parameters.AddWithValue("@doc",document);
            long positions=Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
            Console.WriteLine($"PHYSICAL_STRICT_SCOPE document={document} positions={positions} minimum=2500 expected_tabs=Estimate|Materials|Summary route=routed_WPF native_SQL=true");
            if(positions<2500)return 1;
        }
        bool failed=false;
        var tabs=rowPriceDiagnostic?new[]{"Estimate"}:financialSingle?new[]{"Estimate","Materials"}:new[]{"Estimate","Materials","Summary"};
        if(visibleOnly){tabs=["Summary","Estimate","Materials"];Console.WriteLine("CHAOS_ORDER "+string.Join('|',tabs));}
        else if(rng is not null){Shuffle(tabs,rng);Console.WriteLine("CHAOS_ORDER "+string.Join('|',tabs));}
        int totalsVisits=0,editTabs=0;
        Dictionary<(long Id,string Field),object?>? previousAnchors=null;
        object?[][]? originalAnchorProcurement=null;
        int rowPriceReceipts=0,rowPriceCompleted=0;
        var rowPriceExpected=rowPrices?.Roots.ToDictionary(id=>id,_=>0d);
        foreach(var tab in tabs)
        {
            if(Unsafe())return 1;
            var open=Stopwatch.StartNew();
            var tabButton=(RadioButton)page.FindName(tab+"ModeTab");
            if(verifiedCampaign&&(!tabButton.IsEnabled||!tabButton.IsVisible))
            {Console.WriteLine($"CHAOS_TAB {tab} ready=False reason=actual_tab_unavailable");failed=true;continue;}
            tabButton.IsChecked=true;
            try
            {
                Program.PumpUntil(()=>Idle() && (tab=="Estimate" ||
                    tab=="Materials"&&State("_materialsData") is not null ||
                    tab=="Summary"&&State("_costSummaryData") is not null),tab+" physical mixed open");
            }
            catch(TimeoutException ex)
            {Console.WriteLine($"PHYSICAL_TIMEOUT {tab} phase=open ms={open.Elapsed.TotalMilliseconds:F1} failure={ex.Message}");return 1;}
            if(Unsafe())return 1;
            editTabs++;
            if(rowPrices is null&&tab=="Estimate" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled)
                purchase.IsChecked=true;
            page.UpdateLayout();
            var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
                (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
            Console.WriteLine($"PHYSICAL_TAB {tab} document={document} ready_ms={open.Elapsed.TotalMilliseconds:F1} rows={grid.Items.Count} utc={DateTime.UtcNow:O}");
            string? Field(DataGridColumn c)=>RuntimeInputBurstChecks.NativeField(tab,
                string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath) ??
                RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"");
            var visibleColumns=grid.Columns.Where(c=>c.Visibility==Visibility.Visible && !c.IsReadOnly)
                .Select(c=>(Column:c,Field:Field(c))).ToArray();
            var hiddenColumns=grid.Columns.Where(c=>c.Visibility!=Visibility.Visible && !c.IsReadOnly).ToArray();
            var columns=visibleColumns.Where(c=>c.Field is not null)
                .GroupBy(c=>c.Field!).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Column);
            var roots=grid.Items.Cast<object>().Select(r=>(Id:PhysicalId(r),Row:r)).Where(r=>r.Id>0)
                .GroupBy(r=>r.Id).Where(g=>g.Count()==1).Select(g=>g.Single()).ToArray();
            var preferred=financialRoots?ReadExistingNullFactRoots(connection,nonce,document):new HashSet<long>();
            if(financialRoots)roots=roots.OrderByDescending(r=>preferred.Contains(r.Id)).ToArray();
            if(rng is not null&&!visibleOnly)Shuffle(roots,rng);
            var known=document==20066 && tab=="Estimate" ? new Dictionary<string,Queue<long>>
                {["price"]=new([57957L,57973L,58124L])} :
                document==20066 && tab=="Materials" ? new Dictionary<string,Queue<long>>
                {["purchase_price"]=new([57545L,57173L,58123L])} : new Dictionary<string,Queue<long>>();
            string anchorLabel=tab=="Materials"?"name":"unit";
            if(anchoredChaos)
            {
                if(!columns.ContainsKey("price")||!columns.ContainsKey(anchorLabel)||
                    !roots.Any(r=>r.Id==ChaosAnchorA)||!roots.Any(r=>r.Id==ChaosAnchorB))
                    throw new InvalidOperationException("Anchored chaos native candidates/columns missing");
                // Reserve exact physical targets before filling the random remaining slots.
                var priorPrices=known.TryGetValue("price",out var plannedPrice)?plannedPrice.AsEnumerable():Enumerable.Empty<long>();
                known["price"]=new(new[]{ChaosAnchorA}.Concat(priorPrices));
                known[anchorLabel]=new([ChaosAnchorB]);
            }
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
            // The note routes already have real display and native SQL oracles.
            // Add only these known fields to the strict mixed plan. Other visible
            // columns are reported as uncovered, never guessed or auto-enabled.
            var noteField=tab=="Estimate"?"note":tab=="Materials"?"cost_note":null;
            bool includeNotes=(strict||chaos.HasValue) && noteField is not null && columns.ContainsKey(noteField);
            PriceSeriesPlan? pricePlan=null;
            if(visibleOnly)
            {
                slots=VisibleChaosPlan(tab,grid,columns,roots,ReadExistingNullFactRoots(connection,nonce,document),State);
                foreach(var slot in slots)if(!used.Add(slot.Id))throw new InvalidOperationException("Visible campaign duplicated a physical root");
                if(slots.Count==0){failed=true;continue;}
            }
            else if(rowPrices is not null)
            {
                pricePlan=PlanPriceSeries(rowPrices,tab,grid,columns,State);
                if(pricePlan is null){failed=true;continue;} // measured longest mounted run reported; no skipped heading or fabricated next row
                for(int i=0;i<NumericQuota;i++)
                {
                    long id=pricePlan.Ids[i];
                    if(!used.Add(id))throw new InvalidOperationException("Repeated contiguous price target");
                    slots.Add(new(i+1,"price",id,true));
                }
            }
            else if(sameRoot)
            {
                // Three successive real editors on each of ten independent roots.
                // Keep the first known reproduced root visible when possible; no
                // admission bypass or preflight into private methods.
                for(int i=0;i<NumericQuota/NumericFields.Length;i++)
                {
                    string field=repeatField?NumericFields[i%NumericFields.Length]:"qty";
                    Plan(field);
                    long id=slots[^1].Id;
                    slots.Add(new(slots.Count+1,repeatField?field:"price",id,false));
                    slots.Add(new(slots.Count+1,repeatField?field:"purchase_price",id,false));
                }
            }
            else for(int i=0;i<NumericQuota;i++)
            {
                Plan(financialSingle?(tab=="Estimate"?"price":"purchase_price"):NumericFields[i%NumericFields.Length]);
                if(!financialRoots&&(i+1)%5==0)Plan((i/5)%2==0?"name":"unit");
                if(includeNotes&&i%10==4)Plan(noteField!);
            }
            if(rng is not null&&!visibleOnly)
            {
                Shuffle(slots,rng);
                if(anchoredChaos)
                {
                    var a=slots.Single(x=>x.Id==ChaosAnchorA&&x.Field=="price");
                    var b=slots.Single(x=>x.Id==ChaosAnchorB&&x.Field==anchorLabel);
                    slots.Remove(a);slots.Remove(b);
                    slots.InsertRange(rng.Next(slots.Count+1),[a,b]);
                }
                for(int i=0;i<slots.Count;i++)slots[i]=slots[i] with{Index=i+1};
                Console.WriteLine("CHAOS_PLAN "+tab+" "+string.Join('|',slots.Select(s=>$"{s.Index}:{s.Id}:{s.Field}")));
            }
            int extraText=includeNotes?3:0;
            Console.WriteLine($"PHYSICAL_PLAN {tab} numeric={(visibleOnly?slots.Count(s=>s.Numeric):NumericQuota)} text={(visibleOnly?slots.Count(s=>!s.Numeric):rowPrices is not null||financialRoots?0:TextQuota+extraText)} financial_roots={financialRoots} same_root={sameRoot} repeat_field={repeatField} unique_roots={used.Count} "+
                $"actual_candidates={roots.Length} existing_null_fact_preferred={used.Count(preferred.Contains)} columns={string.Join('|',columns.Keys)}");
            // Native baseline/verification SQL is explicitly outside the timed UI
            // loop; existing NULL-fact procurement and formulas do not filter rows.
            var before=ReadNative(connection,nonce,document,pricePlan?.Ids.AsEnumerable()??used,includeNotes:includeNotes||rowPrices is not null||visibleOnly,includeCatalog:anchoredChaos||rowPrices is not null||visibleOnly);
            var chaosBefore=verifiedCampaign?ChaosJournal(connection,nonce,chaosSession):null;
            var visibleProcurement=visibleOnly?ClickCommitProcurement(connection,nonce,document,used.ToArray()):null;
            if(visibleOnly&&(visibleProcurement!.Length!=used.Count||!used.SetEquals(visibleProcurement.Select(r=>Convert.ToInt64(r[0],CultureInfo.InvariantCulture)))))
                throw new InvalidOperationException("Visible campaign selected roots do not have one exact retained native procurement each");
            var priceFrame=rowPrices is not null?CapturePriceSeries(rowPrices,pricePlan!,connection,nonce,State,before,rowPriceReceipts,rowPriceExpected!):null;
            if(pricePlan is not null&&!PositionFirstPrice(tab,grid,columns["price"],pricePlan)){failed=true;continue;}
            object?[][]? anchorProcurement=null;
            object? anchorBurst=null;
            if(anchoredChaos)
            {
                anchorProcurement=ClickCommitProcurement(connection,nonce,document,[ChaosAnchorA,ChaosAnchorB]);
                if(!ChaosAnchorOriginal(before,previousAnchors,anchorProcurement,State)||
                    previousAnchors is null&&chaosBefore?.Count!=0||
                    originalAnchorProcurement is not null&&!SameClickProcurement(originalAnchorProcurement,anchorProcurement))
                    throw new InvalidOperationException("Anchored chaos exact native opening/current original changed");
                originalAnchorProcurement??=anchorProcurement;
                Console.WriteLine($"CHAOS_ANCHOR_PLAN {tab} prior={ChaosAnchorA} target={ChaosAnchorB} field={anchorLabel} exact_native=True absent_procurement=True current_catalog={before[(ChaosAnchorB,"catalog_item_id")]}");
            }
            if(verifiedCampaign&&!Equals(State("_scopedSession"),chaosSession))throw new InvalidOperationException("Chaos session changed before gestures");
            var samples=new List<Sample>(slots.Count);
            var priorChanges=new Dictionary<long,List<SqlWriteChange>>();
            var previousReservations=new Dictionary<long,object>();
            var summaryBaseline=State("_costSummaryData") as CostSummaryData;
            decimal Post(long id,string field,object? fallback)
            {
                var value=priorChanges.TryGetValue(id,out var changes)?
                    changes.LastOrDefault(c=>c.Target.Field==field)?.Desired.Value:null;
                return value is double d?Money.FromDouble(d): fallback is decimal m?m:
                    fallback is double n?Money.FromDouble(n):0m;
            }
            var financialBursts=new HashSet<object>(ReferenceEqualityComparer.Instance);
            var financialQueues=new HashSet<object>(ReferenceEqualityComparer.Instance);
            // Keep the actual accepted FIFO references, like the financial proof.
            // A 39-gesture chaos run intentionally exceeds the bounded Undo stack.
            var chaosBursts=verifiedCampaign?new HashSet<object>(ReferenceEqualityComparer.Instance):null;
            long previousEnter=0,previousEnterReturn=0;
            var priceViewport=pricePlan is not null?GridViewportOffsets.FindScrollViewer(grid):null;
            int previousEnterIndex=0;
            bool firstBlockedLogged=false;
            string stamp=DateTime.UtcNow.ToString("HHmmssfff",CultureInfo.InvariantCulture);
            using var dispatchPhases=dispatcherDiagnostic?new DispatcherWaitPhases(grid.Dispatcher,nativeDiagnostic):null;
            foreach(var slot in slots)
            {
                var sample=new Sample(slot);samples.Add(sample);
                if(Unsafe())
                {sample.Reason="unresolved_prior_write_never_replay";if(!verifiedCampaign)Log(tab,sample);if(pricePlan is not null)break;continue;}
                if(slot.Id<=0 || !columns.TryGetValue(slot.Field,out var column) ||
                    !before.TryGetValue((slot.Id,slot.Field),out var prior))
                {sample.Reason="missing_distinct_root_column_or_native_baseline";if(!verifiedCampaign)Log(tab,sample);if(pricePlan is not null)break;continue;}
                if(repeatField&&priorChanges.TryGetValue(slot.Id,out var ownPrior))
                {
                    var sameField=ownPrior.Where(c=>c.Target.Field==slot.Field).ToArray();
                    if(sameField.Length>0)prior=sameField[^1].Desired.Value;
                    // A -> B -> A: actual return to the first accepted literal.
                    // Even a native NULL baseline is supported without fabricating a
                    // clear input; every operation remains a real distinct change.
                    sample.Input=sameField.Length==2&&sameField[0].Desired.Value is double firstValue?
                        firstValue.ToString("0.00",CultureInfo.InvariantCulture):InputFor(slot,prior,stamp);
                }
                else sample.Input=InputFor(slot,prior,stamp);
                sample.NativeBefore=prior;
                if(!verifiedCampaign)Console.WriteLine($"PHYSICAL_REQUEST {tab} index={slot.Index} row={slot.Id} field={slot.Field} numeric={slot.Numeric} known_repro={slot.Known} utc={DateTime.UtcNow:O}");
                dispatchPhases?.Prepare(sample);
                sample.ViewportFitObserved=nativeDiagnostic&&(chaos.HasValue||rowPriceDiagnostic);
                if(rowPriceDiagnostic)sample.RowPricePhases=new();
                // The observer runs only during the already existing queued
                // Input wait, and is disposed before the actual row gesture.
                using var queueFitObserver=sample.ViewportFitObserved?GridEditInteraction.ObserveInputPhases(grid,
                    sample.RowPricePhases is {} pricePhases?(name,ms)=>{sample.QueueViewportFit(name,ms);pricePhases.RecordQueue(name,ms);}:sample.QueueViewportFit):null;
                long requested=Stopwatch.GetTimestamp();
                dispatchPhases?.Begin(sample,requested);
                // One normal dispatcher Input turn, allowing queued write/read
                // continuations to run exactly as they would between user gestures.
                // No time delay and no retry of a denied input.
                grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                {
                    sample.QueueMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                    queueFitObserver?.Dispose();
                    dispatchPhases?.End();
                    if(Unsafe()){sample.Reason="unresolved_before_gesture";return;}
                    if(pricePlan is not null&&!Equals(State("_scopedSession"),chaosSession)){sample.Reason="price_series_owner_retired";return;}
                    var matches=pricePlan is null?grid.Items.Cast<object>().Where(r=>PhysicalId(r)==slot.Id).Take(2).ToArray():
                        PriceSeriesCurrentRow(grid,pricePlan,slot.Index) is {} consecutive?new[]{consecutive}:Array.Empty<object>();
                    if(matches is not [var row]){sample.Reason="target_projection_missing_or_ambiguous";return;}
                    var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                    sample.InitiallyVisible=cell is not null;
                    if(visibleOnly&&cell is null){sample.Reason="previously_visible_target_no_longer_hit_testable_no_scroll";return;}
                    if(pricePlan is not null)sample.RowPrice=new(){BeforeInputV=priceViewport?.VerticalOffset??double.NaN,BeforeInputH=priceViewport?.HorizontalOffset??double.NaN};
                    if(cell is null)
                    {
                        using var scrollFitObserver=sample.ViewportFitObserved?GridEditInteraction.ObserveInputPhases(grid,sample.ScrollViewportFit):null;
                        var scroll=Stopwatch.StartNew();
                        grid.ScrollIntoView(row,column);
                        var nativeMs=sample.ViewportFitObserved?scroll.Elapsed.TotalMilliseconds:double.NaN;
                        ScrollRow InspectRow()=>grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow r&&ReferenceEquals(r.Item,row)
                            ?new(true,r.Template is not null,r.IsMeasureValid,r.IsArrangeValid):default;
                        var before=sample.ViewportFitObserved?InspectRow():default;
                        long layoutStarted=sample.ViewportFitObserved?Stopwatch.GetTimestamp():0;
                        grid.UpdateLayout();
                        var layoutMs=sample.ViewportFitObserved?Stopwatch.GetElapsedTime(layoutStarted).TotalMilliseconds:double.NaN;
                        sample.ScrollMs=scroll.Elapsed.TotalMilliseconds;
                        cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                        if(sample.ViewportFitObserved)sample.ScrollPhase=new(nativeMs,layoutMs,before,InspectRow(),grid.Template is not null,
                            grid.EnableRowVirtualization,grid.EnableColumnVirtualization,VirtualizingPanel.GetIsVirtualizing(grid),
                            VirtualizingPanel.GetVirtualizationMode(grid),VirtualizingPanel.GetScrollUnit(grid));
                    }
                    if(cell is null){sample.Reason="target_not_actually_visible_after_scroll";return;}
                    sample.VisibleAtInput=true;
                    if(sample.RowPrice is {} priceInput)
                    {
                        priceInput.AutoAtInput=slot.Index>1&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&
                            cell.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                    }
                    var source=grid.ItemsSource;
                    bool Current()=>ReferenceEquals(grid.ItemsSource,source) && ReferenceEquals(grid.CurrentCell.Item,row) &&
                        ReferenceEquals(grid.CurrentCell.Column,column) && ReferenceEquals(cell.DataContext,row);
                    void CancelDraft()
                    {
                        if(GridEditInteraction.EditingCellContent(grid) is not null || GridEditInteraction.HasPendingEdit(grid))
                        {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    }

                    // Capture the immutable membership before timing the native
                    // click/text gesture. No product admission helper is invoked.
                    if(chaos.HasValue&&tab=="Summary"&&slot.Field=="qty"&&row is EstimateView.SummaryRow summaryQuantityRow)
                        ObserveChaosQuantityShape(page,summaryQuantityRow,sample,State,document);
                    var input=Stopwatch.StartNew();
                    // Continue with the real native focused cell if Enter advanced naturally.
                    // Otherwise observe a user's adjacent click; never assign CurrentCell.
                    if(sample.RowPrice?.AutoAtInput!=true){sample.Clicked=true;GridEditingChecks.Click(cell,1);}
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
                    if(anchoredChaos&&slot.Id==ChaosAnchorB)
                        ObserveChaosAnchorPending(sample,anchorBurst,page,State);
                    var observation=nativeDiagnostic?GridEditInteraction.ObserveInputPhases(grid,
                        sample.RowPricePhases is {} priceSymbolPhases?priceSymbolPhases.RecordFirst:sample.ColdEditorPhase):null;
                    DataGridBeginningEditEventArgs? beginning=null;int beginningCount=0;
                    void ObserveBeginning(object? sender,DataGridBeginningEditEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)){beginning=e;beginningCount++;}
                    }
                    if(chaos.HasValue)grid.BeginningEdit+=ObserveBeginning;
                    var symbol=Stopwatch.StartNew();
                    TextCompositionEventArgs firstEvent;
                    try{firstEvent=GridEditingChecks.TypeAtCell(cell,first);}
                    finally
                    {
                        if(chaos.HasValue)grid.BeginningEdit-=ObserveBeginning;
                        observation?.Dispose();
                    }
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    sample.FirstSymbolMs=symbol.Elapsed.TotalMilliseconds;
                    sample.InputMs=input.Elapsed.TotalMilliseconds;
                    sample.NextMs=previousEnter==0?double.NaN:Stopwatch.GetElapsedTime(previousEnter).TotalMilliseconds;
                    sample.PreviousEnterIndex=previousEnterIndex;
                    if(sample.RowPrice is {} priceNext)priceNext.AfterEnterReturnMs=previousEnterReturn==0?double.NaN:Stopwatch.GetElapsedTime(previousEnterReturn).TotalMilliseconds;
                    sample.Ready=firstEvent.Handled && Current() && cell.IsEditing &&
                        editor is {IsKeyboardFocusWithin:true,IsReadOnly:false} && editor.Text==first;
                    // Observation only, after the measured first-symbol/next-editor
                    // endpoints. Never wait for a draft, replay input, or bypass a gate.
                    if(chaos.HasValue)sample.ChaosEditorEvidence=CaptureChaosEditorEvidence(tab,page,grid,cell,column,sample,
                        beginningCount,beginning?.Cancel,firstEvent.Handled,Current(),ReferenceEquals(grid.ItemsSource,source),
                        editor,editor?.Text==first,State);
                    if(sample.ChaosSimpleQuantity)sample.ChaosSimpleQuantityHasHint=SummaryQuantityHintDisplayed(page);
                    if(!sample.Ready)
                    {
                        sample.Reason="first_symbol_or_editor_blocked";
                        if(chaos.HasValue)sample.ChaosEditorRefusal=ObserveChaosRefusal(page,cell,sample);
                        CancelDraft();return;
                    }
                    if(sample.Input.Length>1)
                        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
                    if(!Current() || !ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))) ||
                        !MatchesText(slot.Field,editor!.Text,sample.Input))
                    {sample.Reason="rest_of_composition_lost";CancelDraft();return;}

                    object? capturedBasis=null;string[]? expectedMoney=null;
                    if(financialRoots)
                    {
                        var raw=double.Parse(sample.Input,CultureInfo.InvariantCulture);
                        var price=Money.FromDouble(raw);
                        if(tab=="Estimate" && row is EditableEstimateRow estimateRow)
                        {
                            capturedBasis=State("_scopedEstimateFinancial");
                            var qty=slot.Field=="qty"?price:Post(slot.Id,"qty",estimateRow.Source.Qty);
                            var sell=slot.Field=="price"?price:Post(slot.Id,"price",estimateRow.Source.Price);
                            expectedMoney=[EstimateVisualPolicy.AmountText(Money.Amount(qty,sell))];
                        }
                        else if(tab=="Materials" && State("_scopedMaterialsEditor") is {} scope &&
                            (Member(scope,"FinancialRoot")??Member(scope,"FinancialPlan")) is {} plan)
                            capturedBasis=Member(plan,"Item1");
                        else if(tab=="Summary" && State("_scopedSummaryInlineEdit") is {} inline &&
                            Member(inline,"FinancialRoot") is {} offer)
                            capturedBasis=Member(offer,"Basis");
                        // Canonical source-row oracle, never use a pending draft as original.
                        if(tab=="Materials"&&row is EstimateView.MaterialsRow {Source:{} cost})
                        {
                            var priorCost=cost;
                            if(sameRoot&&priorChanges.TryGetValue(slot.Id,out var priorFields))
                                foreach(var c in priorFields)
                                {
                                    var amount=Money.FromDouble((double)c.Desired.Value!);
                                    priorCost=c.Target.Field switch {"qty"=>priorCost with{Qty=amount},
                                        "price"=>priorCost with{Price=amount},_=>priorCost with{Plan=amount}};
                                }
                            var post=slot.Field switch {"qty"=>priorCost with{Qty=price},
                                "price"=>priorCost with{Price=price},_=>priorCost with{Plan=price}};
                            var rendered=MaterialOracle(post);
                            expectedMoney=MaterialPaint(rendered);
                        }
                        else if(tab=="Summary" && (sameRoot?summaryBaseline:State("_costSummaryData")) is CostSummaryData data)
                        {
                            var native=data.Rows.SingleOrDefault(r=>r.Id==slot.Id);
                            if(native is not null)
                            {
                                var change=new SqlWriteChange(new(SqlWriteEntity.Position,slot.Id,slot.Field),
                                    SqlWriteValue.From(prior),SqlWriteValue.From(raw));
                                SqlWriteChange[] prefix=sameRoot&&priorChanges.TryGetValue(slot.Id,out var previous)?
                                    previous.Append(change).GroupBy(c=>c.Target).Select(g=>
                                        new SqlWriteChange(g.Key,g.First().Expected,g.Last().Desired)).ToArray():[change];
                                var post=SqlServerCostSummary.PreparedMoneyRows(data with{Rows=[native]},[slot.Id],prefix).GetValueOrDefault(slot.Id);
                                if(post is not null)
                                    expectedMoney=[SumText(post.MCost),SumText(post.MSell),
                                        SumText(post.MCost+post.WCost),SumText(post.MSell+post.WSell),SummaryMoneyDisplay.Margin(post.MCost,post.MSell).Text];
                            }
                        }
                    }
                    bool canceled=false;
                    void ObserveCommit(object? _,DataGridCellEditEndingEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit)
                        {sample.CommitEvents++;canceled|=e.Cancel;}
                    }
                    grid.CellEditEnding+=ObserveCommit;
                    try
                    {
                        Action<string,double>? enterPhase=dispatcherDiagnostic?sample.EnterPhase:null;
                        using var nativeObserver=nativeDiagnostic?new NativeEnterObservation(grid,sample):null;
                        using var enterObserver=nativeDiagnostic?GridEditInteraction.ObserveInputPhases(grid,
                            sample.RowPricePhases is {} priceEnterPhases?priceEnterPhases.RecordEnter:sample.ColdEditorPhase):null;
                        if(sample.RowPrice is {} priceBeforeEnter)
                        {
                            priceBeforeEnter.BeforeEnterV=priceViewport?.VerticalOffset??double.NaN;priceBeforeEnter.BeforeEnterH=priceViewport?.HorizontalOffset??double.NaN;
                        }
                        sample.CommitAttempted=true;sample.CommitUtc=DateTime.UtcNow;previousEnter=Stopwatch.GetTimestamp();
                        previousEnterIndex=slot.Index;
                        ScopedEnterHarness.Enter(grid,enterPhase);
                        if(sample.RowPrice is null)sample.EnterMs=Stopwatch.GetElapsedTime(previousEnter).TotalMilliseconds;
                        else
                        {
                            previousEnterReturn=Stopwatch.GetTimestamp();
                            sample.EnterMs=Stopwatch.GetElapsedTime(previousEnter,previousEnterReturn).TotalMilliseconds;
                        }
                        if(sample.RowPrice is {} priceEnter)
                        {
                            priceEnter.ExpectedNext=pricePlan!.Ids[slot.Index];
                            priceEnter.CurrentAfterEnter=grid.CurrentCell.Item is {} current?PhysicalId(current):0;
                            priceEnter.SameColumnAfterEnter=ReferenceEquals(grid.CurrentCell.Column,column);
                            priceEnter.AfterEnterV=priceViewport?.VerticalOffset??double.NaN;priceEnter.AfterEnterH=priceViewport?.HorizontalOffset??double.NaN;
                            var actualNext=PriceSeriesCurrentRow(grid,pricePlan,slot.Index+1);
                            var visibleNext=actualNext is null?null:ScopedEnterHarness.VisibleCell(grid,actualNext,column);
                            priceEnter.NextVisibleAfterEnter=visibleNext is not null;
                            priceEnter.NextFocusedAfterEnter=actualNext is not null&&ReferenceEquals(grid.CurrentCell.Item,actualNext)&&visibleNext?.IsKeyboardFocusWithin==true;
                        }
                    }
                    finally{grid.CellEditEnding-=ObserveCommit;}
                    sample.Committed=sample.CommitEvents==1&&!canceled&&!cell.IsEditing &&
                        GridEditInteraction.EditingCellContent(grid) is null;
                    if(!sample.Committed){sample.Reason="commit_rejected_or_editor_retained";CancelDraft();return;}
                    sample.Immediate=MatchesText(slot.Field,Displayed(row,slot.Field),sample.Input);
                    sample.Reason=sample.Immediate?"entered":"visible_value_not_immediate";
                    if(chaosBursts is not null&&State("_scopedCellBurst") is {} chaosBurst)
                    {
                        chaosBursts.Add(chaosBurst);
                        if(anchoredChaos&&slot.Id==ChaosAnchorA)anchorBurst=chaosBurst;
                    }
                    if(financialRoots)
                    {
                        var burst=State("_scopedCellBurst");
                        var queue=State("_scopedQueue");
                        sample.FinancialLane=capturedBasis is not null && burst is not null &&
                            ReferenceEquals(Member(burst,"FinancialRootBasis"),capturedBasis) &&
                            ReferenceEquals(capturedBasis,State(tab=="Estimate"?"_scopedEstimateFinancial":tab=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial")) &&
                            Member(burst,"AddressedPurchaseLane") is false &&
                            Member(burst,"CompanyRows") is HashSet<long> ids && ids.Contains(slot.Id) &&
                            queue is ContractCellSaveQueue {Blocked:false};
                        if(sameRoot)
                        {
                            var reservations=burst is null?null:Member(burst,"FinancialReservations") as System.Collections.IEnumerable;
                            var token=reservations?.Cast<object>().LastOrDefault();
                            previousReservations.TryGetValue(slot.Id,out var previous);
                            sample.FinancialLane &= token is not null &&
                                Equals(Member(token,"Position"),slot.Id) && Equals(Member(token,"Field"),slot.Field) &&
                                Member(token,"Input") is string tokenInput && MatchesText(slot.Field,tokenInput,sample.Input) && ReferenceEquals(Member(token,"Previous"),previous);
                            if(token is not null)previousReservations[slot.Id]=token;
                        }
                        if(burst is not null)financialBursts.Add(burst);
                        if(queue is not null)financialQueues.Add(queue);
                        sample.FinancialMoney=expectedMoney is not null && (row switch
                        {
                            EditableEstimateRow kp=>new[]{kp.DisplayAmountText}.SequenceEqual(expectedMoney),
                            EstimateView.MaterialsRow material=>MaterialPaint(material).SequenceEqual(expectedMoney),
                            EstimateView.SummaryRow summary=>SummaryPaint(summary).SequenceEqual(expectedMoney),
                            _=>false
                        });
                        Console.WriteLine($"FINANCIAL_ROOT {tab} row={slot.Id} exact_captured_basis_and_reserved_fifo={sample.FinancialLane} "+
                            $"money_exact={sample.FinancialMoney} queue_count={financialQueues.Count}");
                        if(!sample.FinancialLane)sample.Reason="financial_root_fallback_never_replay";
                        else if(sameRoot)
                        {
                            if(!priorChanges.TryGetValue(slot.Id,out var changes))priorChanges.Add(slot.Id,changes=[]);
                            changes.Add(new(new(SqlWriteEntity.Position,slot.Id,slot.Field),
                                SqlWriteValue.From(prior),SqlWriteValue.From(double.Parse(sample.Input,CultureInfo.InvariantCulture))));
                        }
                    }
                }));
                if(!verifiedCampaign&&slot.Index==1)
                    Console.WriteLine($"FIRST_VISIBLE_CLICK {tab} initially_visible={sample.InitiallyVisible} click_only={sample.ClickClean} first_symbol={sample.Ready}");
                if(!verifiedCampaign)Log(tab,sample);
                if(pricePlan is not null&&(!sample.Committed||!sample.Immediate))break; // no retry, no hidden skips
                if(strict&&!firstBlockedLogged&&(!sample.Ready || !sample.Committed))
                { DiagnosticSnapshot(tab,"first_failed_input",slot.Index);firstBlockedLogged=true; }
                if(financialRoots&&sample.Committed&&!sample.FinancialLane)break;
            }
            dispatchPhases?.Dispose();
            if(verifiedCampaign)foreach(var sample in samples)Log(tab,sample);
            var settle=Stopwatch.StartNew();
            try{Program.PumpUntil(()=>Idle() || (strict||verifiedCampaign)&&Unsafe(),tab+" physical mixed SQL/readback settle");}
            catch(TimeoutException ex)
            {
                Console.WriteLine($"PHYSICAL_TIMEOUT {tab} phase=settle ms={settle.Elapsed.TotalMilliseconds:F1} failure={ex.Message}");
                if(dispatcherDiagnostic)foreach(var sample in samples)DispatcherWaitPhases.Log(tab,sample);
                if(pricePlan is not null)PriceSeriesResult(tab,samples,false,false,rowPriceDiagnostic);else Result(tab,samples,false,financialRoots,financialQueues.Count,extraText);
                if(strict)DiagnosticSnapshot(tab,"settle_timeout",samples.LastOrDefault()?.Slot.Index??0);
                if(!financialRoots)StrictResult(tab,slots,samples,visibleColumns,hiddenColumns,false);
                return 1;
            }
            if((strict||verifiedCampaign)&&Unsafe())
            {
                DiagnosticSnapshot(tab,"unsafe_terminal",samples.LastOrDefault()?.Slot.Index??0);
                if(pricePlan is not null)PriceSeriesResult(tab,samples,false,false,rowPriceDiagnostic);else Result(tab,samples,false,financialRoots,financialQueues.Count,extraText);
                if(!financialRoots)StrictResult(tab,slots,samples,visibleColumns,hiddenColumns,false);
                return 1;
            }
            Console.WriteLine($"PHYSICAL_SETTLE {tab} ms={settle.Elapsed.TotalMilliseconds:F1} committed={samples.Count(s=>s.Committed)} unsafe={Unsafe()} utc={DateTime.UtcNow:O}");
            if(dispatcherDiagnostic)foreach(var sample in samples)DispatcherWaitPhases.Log(tab,sample);
            var after=ReadNative(connection,nonce,document,pricePlan?.Ids.AsEnumerable()??samples.Where(s=>verifiedCampaign||s.Committed).Select(s=>s.Slot.Id),includeNotes:includeNotes||rowPrices is not null||visibleOnly,includeCatalog:anchoredChaos||rowPrices is not null||visibleOnly);
            var lastInputs=samples.Where(s=>s.Committed).GroupBy(s=>(s.Slot.Id,s.Slot.Field)).ToDictionary(g=>g.Key,g=>g.Last());
            foreach(var sample in samples.Where(s=>s.Committed))
            {
                var terminal=lastInputs[(sample.Slot.Id,sample.Slot.Field)];
                sample.Verified=after.TryGetValue((sample.Slot.Id,sample.Slot.Field),out var observed) &&
                    MatchesNative(sample.Slot.Field,observed,terminal.Input);
                Console.WriteLine($"PHYSICAL_SQL {tab} index={sample.Slot.Index} row={sample.Slot.Id} field={sample.Slot.Field} verified={sample.Verified} terminal_input_index={terminal.Slot.Index}");
            }
            if(rowPrices is not null)
            {
                bool receipts=Equals(State("_scopedSession"),chaosSession)&&ChaosReceipts(tab,samples,connection,nonce,chaosSession,chaosBefore!,chaosBursts!,State);
                rowPriceReceipts+=samples.Count(s=>s.Committed);
                bool native=PriceSeriesTerminal(rowPrices,pricePlan!,connection,nonce,State,priceFrame!,before,after,samples,rowPriceReceipts);
                bool complete=PriceSeriesResult(tab,samples,!Unsafe(),receipts&&native,rowPriceDiagnostic);
                if(!receipts||!native||Unsafe())return 1;
                failed|=!complete;
                if(samples.Count!=NumericQuota||samples.Any(s=>!s.Committed||!s.Immediate||!s.Verified))return 1; // do not hide a missing next edit by a new tab
                foreach(var s in samples)rowPriceExpected![s.Slot.Id]=double.Parse(s.Input,CultureInfo.InvariantCulture);
                rowPriceCompleted++;
                continue; // price-only result is distinct from mixed/text coverage
            }
            if(chaos.HasValue)
            {
                bool deniedExact=samples.Where(s=>!s.Committed&&before.ContainsKey((s.Slot.Id,s.Slot.Field))).All(s=>
                    after.TryGetValue((s.Slot.Id,s.Slot.Field),out var value)&&Equals(before[(s.Slot.Id,s.Slot.Field)],value));
                if(visibleOnly)
                {
                    deniedExact&=samples.Where(s=>!s.Committed).All(s=>before.Where(p=>p.Key.Id==s.Slot.Id).All(p=>
                        after.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value)));
                    deniedExact&=SameClickProcurement(visibleProcurement!,ClickCommitProcurement(connection,nonce,document,used.ToArray()));
                }
                var exact=Equals(State("_scopedSession"),chaosSession)&&ChaosReceipts(tab,samples,connection,nonce,chaosSession,chaosBefore!,chaosBursts!,State,
                    anchoredChaos?before:null,anchoredChaos?after:null);
                Console.WriteLine($"CHAOS_TERMINAL {tab} admitted={samples.Count(s=>s.Committed)} verified={samples.Count(s=>s.Verified)} denied_field_unchanged={deniedExact} receipt_delta_exact={exact}");
                bool composedReason=ChaosDenialEvidence(tab,document,chaos.Value,samples,before,after);
                if(!exact||!deniedExact||!composedReason||samples.Any(s=>s.Committed&&!s.Verified))return 1; // no additional write after mismatched proof
                if(anchoredChaos)
                {
                    var a=samples.Single(x=>x.Slot.Id==ChaosAnchorA&&x.Slot.Field=="price");
                    var b=samples.Single(x=>x.Slot.Id==ChaosAnchorB&&x.Slot.Field==anchorLabel);
                    bool raw=ChaosAnchorTerminal(connection,nonce,a,b,before,after)&&
                        SameClickProcurement(anchorProcurement!,ClickCommitProcurement(connection,nonce,document,[ChaosAnchorA,ChaosAnchorB]));
                    bool complete=a.Committed&&a.Immediate&&a.Verified&&a.FinancialReceipt&&
                        b.Committed&&b.Immediate&&b.Verified&&b.FinancialReceipt&&b.ChaosAnchorCatalogExact&&
                        b.PreviousEnterIndex==a.Slot.Index;
                    Console.WriteLine($"CHAOS_ANCHOR_TERMINAL {tab} adjacent={b.Slot.Index==a.Slot.Index+1} prior_accepted={a.Committed} label_accepted={b.Committed} same_pending_owner={b.ChaosAnchorPending} before_ack={b.ChaosAnchorBeforeAck} native_exact={raw} complete={complete}");
                    if(!raw)return 1; // no more input after a side/identity mismatch
                    failed|=!complete||!b.ChaosAnchorPending||!b.ChaosAnchorBeforeAck;
                    previousAnchors=after.Where(p=>p.Key.Id is ChaosAnchorA or ChaosAnchorB).ToDictionary(p=>p.Key,p=>p.Value);
                }
            }
            if(financialRoots)
                VerifyFinancialReceipts(tab,samples,financialBursts,financialQueues.Count,connection,nonce,before,after,
                    (Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing scoped session")));
            if(visibleOnly)
            {
                if(!VisibleChaosResult(tab,slots,samples,!Unsafe(),exactNative:true))failed=true; // existing exact native/receipt checks above must have passed
            }
            else
            {
                if(!Result(tab,samples,!Unsafe(),financialRoots,financialQueues.Count,extraText))failed=true;
                if(!financialRoots && !StrictResult(tab,slots,samples,visibleColumns,hiddenColumns,!Unsafe()) && strict)failed=true;
            }
            if(ownHistory && !VerifyHistory(tab,page,connection,nonce,document,samples,before,after,State,Idle,Unsafe))failed=true;
            if(Unsafe())return 1; // no retry, no write after unknown/refused owner
            if(chaos.HasValue)
            {
                totalsVisits++;
                if(!ChaosVisitTotals(page,connection,nonce,chaosSession,State,Idle,Unsafe,out bool safe))failed=true;
                if(!safe)return 1;
                if(tab=="Summary"&&document==20066&&chaos.Value==27122026)
                {
                    bool titleRestored=SummaryQuantityTitleRestored(page);
                    Console.WriteLine($"CHAOS_FAMILY_REFUSAL_DISMOUNT title_restored={titleRestored}");
                    if(!titleRestored)failed=true;
                }
            }
        }
        if(rowPrices is not null)Console.WriteLine($"ROW_PRICE_FINISH opened_tabs={editTabs}/{tabs.Length} committed_tabs={rowPriceCompleted}/{tabs.Length} receipts={rowPriceReceipts}/{tabs.Length*NumericQuota} pass={!failed} diagnostic={rowPriceDiagnostic} timing_budget_credit={!rowPriceDiagnostic} group_filter={rowPrices.Filter} no_replay=True");
        if(strict)Console.WriteLine($"PHYSICAL_STRICT_FINISH all_tabs_reported=true scoped_pass={(!failed)} full_acceptance=false");
        if(chaos.HasValue)Console.WriteLine($"CHAOS_FINISH seed={chaos.Value} edit_tabs={editTabs}/3 totals_read_only_visits={totalsVisits} pass={!failed} scope={(visibleOnly?"strictly_current_viewport_no_forced_scroll":"planned_visible_root_fields")} totals_input_not_covered=True no_replay=True");
        return failed?1:0;
    }

    // Actual warm target, real source WPF gesture then ordinary tab selection
    // in the same dispatcher turn. No private admission call, no fake writer
    // or artificial SQL hold. A passive target intentionally cannot edit before
    // its authoritative postimage is published. This is not a cross-tab-input test.
    private static int RunPassiveNavigation(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        DataGrid Grid(string tab)=>tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
            (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
        RadioButton Radio(string tab)=>(RadioButton)page.FindName(tab+"ModeTab");
        string Mode(string tab)=>tab.ToLowerInvariant();
        DataGridColumn? PriceColumn(DataGrid grid,string tab,bool requireEditable=true)=>grid.Columns.FirstOrDefault(c=>
            c.Visibility==Visibility.Visible&&(!requireEditable||!c.IsReadOnly)&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)=="price"||
             RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")=="price"));
        object? Row(DataGrid grid,long id)
        {
            var rows=grid.Items.Cast<object>().Where(r=>PhysicalId(r)==id).Take(2).ToArray();
            return rows is [var row]?row:null;
        }
        bool failed=false;
        foreach(string target in new[]{"Materials","Summary"})
        {
            if(unsafeState())return 1;
            Radio(target).IsChecked=true;
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),Mode(target))&&
                state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial") is not null,
                target+" warm passive navigation");
            page.UpdateLayout();
            var targetGrid=Grid(target);
            var targetId=targetGrid.Items.Cast<object>().Select(PhysicalId).Where(id=>id>0).ToHashSet();
            var preferred=ReadExistingNullFactRoots(connection,nonce,document);
            var warmBasis=state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial");
            var warmSummary=state("_costSummaryData") as CostSummaryData;
            Radio("Estimate").IsChecked=true;
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),"estimate"),target+" return warm KP");
            page.UpdateLayout();
            var source=Grid("Estimate");var sourceColumn=PriceColumn(source,"Estimate");
            var targetColumn=PriceColumn(targetGrid,target,requireEditable:false);
            var known=new[]{57957L,57973L,58124L}.Where(id=>targetId.Contains(id)&&preferred.Contains(id)&&Row(source,id) is not null);
            long id=known.FirstOrDefault();
            if(id<=0)id=source.Items.Cast<object>().Select(PhysicalId).FirstOrDefault(n=>n>0&&targetId.Contains(n)&&preferred.Contains(n));
            if(id<=0||sourceColumn is null||targetColumn is null||Row(source,id) is not EditableEstimateRow sourceRow)
                throw new InvalidOperationException("Warm target has no exact ordinary root/price column");
            var targetWarmRow=Row(targetGrid,id);
            var prior=ReadNative(connection,nonce,document,[id]);
            if(!prior.TryGetValue((id,"price"),out var old))throw new InvalidOperationException("Native price evidence missing");
            var sample=new Sample(new(1,"price",id,true)){NativeBefore=old};
            sample.Input=InputFor(sample.Slot,old,"passive");
            var requested=Money.FromDouble(double.Parse(sample.Input,CultureInfo.InvariantCulture));
            string[]? expected=null;
            if(targetWarmRow is EstimateView.MaterialsRow {Source:{} cost})
            {
                var painted=MaterialOracle(cost with{Price=requested});
                expected=MaterialPaint(painted);
            }
            else if(target=="Summary"&&warmSummary is not null&&warmSummary.Rows.SingleOrDefault(r=>r.Id==id) is {} native)
            {
                var delta=new SqlWriteChange(new(SqlWriteEntity.Position,id,"price"),SqlWriteValue.From(old),SqlWriteValue.From(double.Parse(sample.Input,CultureInfo.InvariantCulture)));
                var post=SqlServerCostSummary.PreparedMoneyRows(warmSummary with{Rows=[native]},[id],[delta]).GetValueOrDefault(id);
                if(post is not null)expected=[SumText(post.MCost),SumText(post.MSell),
                    SumText(post.MCost+post.WCost),SumText(post.MSell+post.WSell),SummaryMoneyDisplay.Margin(post.MCost,post.MSell).Text];
            }
            source.ScrollIntoView(sourceRow,sourceColumn);source.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(source,sourceRow,sourceColumn)??throw new InvalidOperationException("Source price cell not rendered");
            object? basis=state("_scopedEstimateFinancial");
            GridEditingChecks.Click(cell,1);
            var first=GridEditingChecks.TypeAtCell(cell,sample.Input[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(source));
            if(!first.Handled||editor is not {IsKeyboardFocusWithin:true,IsReadOnly:false}||editor.Text!=sample.Input[..1])
                throw new InvalidOperationException("Real passive source did not open price editor");
            if(sample.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor,sample.Input[1..]));
            if(!MatchesText("price",editor.Text,sample.Input))throw new InvalidOperationException("Loss of source price text");
            ScopedEnterHarness.Enter(source);
            sample.Committed=!cell.IsEditing&&GridEditInteraction.EditingCellContent(source) is null&&MatchesText("price",Displayed(sourceRow,"price"),sample.Input);
            sample.FinancialMoney=sourceRow.DisplayAmountText==EstimateVisualPolicy.AmountText(Money.Amount(sourceRow.Source.Qty,requested));
            var burst=state("_scopedCellBurst");var queue=state("_scopedQueue");
            sample.FinancialLane=burst is not null&&basis is not null&&ReferenceEquals(Member(burst,"FinancialRootBasis"),basis)&&
                Member(burst,"CompanyRows") is HashSet<long> roots&&roots.Contains(id)&&queue is ContractCellSaveQueue {Blocked:false};
            if(!sample.Committed||!sample.FinancialLane||unsafeState())throw new InvalidOperationException("Source price was not accepted in exact common FIFO; never replay");
            bool warmRetained=ReferenceEquals(warmBasis,state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial"));
            // The prior writer is live on this turn. Selecting the real radio
            // must not expose the stale destination image or own edit.
            var duration=Stopwatch.StartNew();
            Radio(target).IsChecked=true;
            double selectMs=duration.Elapsed.TotalMilliseconds;
            var cover=state("_financialRootPassiveCover") as Border;
            bool selected=Equals(state("_visibleEstimateMode"),Mode(target))&&Radio(target).IsChecked==true;
            bool covered=state("_financialRootPassive") is not null&&cover is {Visibility:Visibility.Visible,IsVisible:true,IsHitTestVisible:true}&&
                cover.Background is System.Windows.Media.SolidColorBrush {Color.A:255};
            bool retains=ReferenceEquals(burst,state("_scopedCellBurst"));
            bool fenced=true,gateProbed=false;
            if(selected&&covered&&Row(targetGrid,id) is {} targetRow&&ScopedEnterHarness.VisibleCell(targetGrid,targetRow,targetColumn) is {} hiddenCell)
            {
                // A routed test gesture deliberately bypasses hit testing of
                // the opaque cover. If the editor opened, cancel, never commit it.
                gateProbed=true;
                GridEditingChecks.Click(hiddenCell,1);
                _=GridEditingChecks.TypeAtCell(hiddenCell,"9");
                fenced=!hiddenCell.IsEditing&&GridEditInteraction.EditingCellContent(targetGrid) is null;
                if(!fenced){targetGrid.CancelEdit(DataGridEditingUnit.Cell);targetGrid.CancelEdit(DataGridEditingUnit.Row);}
            }
            Console.WriteLine($"PHYSICAL_PASSIVE target={target} row={id} warm_retained={warmRetained} selected={selected} cover={covered} retained_burst={retains} target_fenced={fenced} gate_probed={gateProbed} select_ms={selectMs:F1} source_money_exact={sample.FinancialMoney}");
            Program.PumpUntil(()=>idle()&&state("_financialRootPassive") is null&&
                state("_financialRootPassiveCover") is not Border {Visibility:Visibility.Visible},
                target+" passive authoritative readback");
            if(unsafeState())return 1;
            var final=ReadNative(connection,nonce,document,[id]);
            sample.Verified=final.TryGetValue((id,"price"),out var price)&&MatchesNative("price",price,sample.Input);
            var finalRow=Row(Grid(target),id);
            bool targetExact=Equals(state("_visibleEstimateMode"),Mode(target))&&finalRow is not null&&
                MatchesText("price",Displayed(finalRow,"price"),sample.Input)&&expected is not null&&(finalRow switch
                {
                    EstimateView.MaterialsRow material=>MaterialPaint(material).SequenceEqual(expected),
                    EstimateView.SummaryRow summary=>SummaryPaint(summary).SequenceEqual(expected),
                    _=>false
                });
            VerifyFinancialReceipts("Passive"+target,[sample],new HashSet<object>(ReferenceEqualityComparer.Instance){burst!},1,connection,nonce,prior,final,
                (Guid)(state("_scopedSession")??throw new InvalidOperationException("Missing scoped session")));
            bool history=sample.FinancialReceipt&&VerifyHistory("Passive"+target,page,connection,nonce,document,[sample],prior,final,state,idle,unsafeState,expectedCount:1);
            bool pass=warmRetained&&selected&&covered&&retains&&fenced&&sample.FinancialMoney&&sample.Verified&&sample.FinancialReceipt&&targetExact&&history;
            Console.WriteLine($"PHYSICAL_PASSIVE_RESULT target={target} pass={pass} native={sample.Verified} own_receipt={sample.FinancialReceipt} target_money_exact={targetExact} own_history={history} target_editor_ready_during_pending={!fenced}");
            failed|=!pass;
        }
        return failed?1:0;
    }

    // Actual source writer cannot commit while this exact native row U lock is
    // held by a separate read-only transaction. Target is warm SAME owner, B is
    // a distinct physical root, and both gestures use real WPF routed input.
    // Always release the held read-only transaction even on an unsupported lease.
    private static int RunActiveCrossNavigation(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        bool absent=document is 37 or 38;
        if(!absent && document!=20066)throw new InvalidOperationException("Active cross-navigation requires the exact reviewed disposable KP 37/38 (absent) or 20066 (retained).");
        string sourceField=Environment.GetEnvironmentVariable("GMC_INPUT_CROSS_SOURCE_FIELD")??"price";
        string? onlyTarget=Environment.GetEnvironmentVariable("GMC_INPUT_CROSS_TARGET");
        if(sourceField is not ("qty" or "price") || onlyTarget is not (null or "Materials" or "Summary"))
            throw new InvalidOperationException("Use cross source qty/price and target Materials/Summary.");
        FrameworkElement Panel(string tab)=>(FrameworkElement)((Border)page.FindName(tab+"Panel")).Child;
        DataGrid Grid(string tab)=>tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):(DataGrid)Panel(tab).FindName(tab+"Grid");
        RadioButton Radio(string tab)=>(RadioButton)page.FindName(tab+"ModeTab");
        DataGridColumn? Column(DataGrid grid,string tab,string field)=>grid.Columns.FirstOrDefault(c=>
            c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==field||
             RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==field));
        object? Row(DataGrid grid,long id)
        {
            var rows=grid.Items.Cast<object>().Where(r=>PhysicalId(r)==id).Take(2).ToArray();
            return rows is [var row]?row:null;
        }
        // Read actual WPF geometry without realizing a container, scrolling,
        // focusing, applying templates or forcing layout. I/O is deferred until
        // after the measured held-input callback.
        string HitGeometry(string tab,DataGrid grid,object item,DataGridColumn column)
        {
            static string Bounds(FrameworkElement? element,Visual? ancestor)
            {
                if(element is null||ancestor is null||!ancestor.IsAncestorOf(element))return "missing";
                var rect=element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
                return $"{rect.X:F2},{rect.Y:F2},{rect.Width:F2},{rect.Height:F2}";
            }
            static DataGridCell? Cell(DependencyObject? node)
            {
                for(;node is not null;node=node switch
                {
                    Visual visual=>VisualTreeHelper.GetParent(visual),
                    FrameworkContentElement content=>content.Parent,
                    ContentElement content=>ContentOperations.GetParent(content),
                    _=>null
                })
                {
                    if(node is DataGridCell cell)return cell;
                    if(node is DataGridRow or DataGrid)return null;
                }
                return null;
            }
            var started=Stopwatch.GetTimestamp();
            try
            {
                var viewer=GridViewportOffsets.FindScrollViewer(grid);
                var viewport=GridViewportOffsets.FindViewport(viewer);
                var row=grid.ItemContainerGenerator.ContainerFromItem(item) as DataGridRow;
                var content=column.GetCellContent(item);
                var cell=Cell(content);
                var panel=Panel(tab);
                var footer=panel is System.Windows.Controls.Grid host?host.Children.OfType<FrameworkElement>()
                    .FirstOrDefault(x=>System.Windows.Controls.Grid.GetRow(x)==2):null;
                var preview=panel.FindName("MatContractPreview") as FrameworkElement;
                string reason="hit";
                string hitType="none";
                string clip="missing";
                var owner=row is not null&&ReferenceEquals(row.Item,item);
                bool rowIntersect=viewport is not null&&row is not null&&
                    GridViewportOffsets.RowY(row,viewport,requireIntersection:true) is not null;
                if(!grid.IsVisible||column.Visibility!=Visibility.Visible)reason="grid_or_column_hidden";
                else if(!owner||row?.IsVisible!=true)reason="row_container_missing_or_hidden";
                else if(viewport is null||!rowIntersect)reason="row_outside_viewport";
                else if(content is not {IsVisible:true,ActualWidth:>0,ActualHeight:>0}||!viewport.IsAncestorOf(content))
                    reason="content_missing_hidden_or_detached";
                else if(cell is not {IsVisible:true}||!ReferenceEquals(cell.Column,column)||!ReferenceEquals(cell.DataContext,item)||!row!.IsAncestorOf(cell))
                    reason="cell_owner_missing_or_stale";
                else
                {
                    var rect=content.TransformToAncestor(viewport).TransformBounds(new Rect(content.RenderSize));
                    if(!double.IsFinite(rect.X)||!double.IsFinite(rect.Y))reason="nonfinite_content_bounds";
                    else
                    {
                        rect.Intersect(new Rect(viewport.RenderSize));clip=rect.IsEmpty?"empty":$"{rect.X:F2},{rect.Y:F2},{rect.Width:F2},{rect.Height:F2}";
                        if(rect.IsEmpty||rect.Width<=0||rect.Height<=0)reason="content_clipped";
                        else
                        {
                            var hit=viewport.InputHitTest(new Point(rect.X+rect.Width/2,rect.Y+rect.Height/2)) as DependencyObject;
                            hitType=hit?.GetType().Name??"none";
                            if(!ReferenceEquals(Cell(hit),cell))reason="hit_other_visual";
                        }
                    }
                }
                return $"row={PhysicalId(item)} reason={reason} row_owner={owner} row_visible={row?.IsVisible} row_intersects={rowIntersect} "+
                    $"grid={Bounds(grid,page)} grid_enabled={grid.IsEnabled} grid_measure_valid={grid.IsMeasureValid} grid_arrange_valid={grid.IsArrangeValid} "+
                    $"viewport={Bounds(viewport,page)} viewport_size={viewport?.RenderSize.Width:F2},{viewport?.RenderSize.Height:F2} "+
                    $"row_bounds={Bounds(row,viewport)} content_bounds={Bounds(content,viewport)} cell_bounds={Bounds(cell,viewport)} "+
                    $"content_clip={clip} hit_visual={hitType} col_visibility={column.Visibility} col_width={column.ActualWidth:F2} "+
                    $"horizontal={viewer?.HorizontalOffset:F2} vertical={viewer?.VerticalOffset:F2} "+
                    $"footer={Bounds(footer,page)} preview_visibility={preview?.Visibility} preview_height={preview?.ActualHeight:F2} "+
                    $"snapshot_ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}";
            }
            catch(Exception ex)
            {
                return $"row={PhysicalId(item)} geometry_error={ex.GetType().Name} snapshot_ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2}";
            }
        }
        bool SameMoney(object? row,string[] expected)=>expected.Length>0&&CrossCostPaint(row).SequenceEqual(expected);
        static string ActualHeaderFlags(EstimateView.SummaryRow row)
        {
            var s=row.ShownMoney.Value;
            return string.Join("|",s.CostUnitText,s.CostUnitRaw,s.PriceUnitText,s.PriceUnitRaw,s.WorkCostText,s.WorkCostRaw,
                s.WorkSellText,s.WorkSellRaw,s.NoCost,s.NoPrice,s.NowCost,s.NowSell);
        }
        // Independent legacy full fold for the large native-group delta oracle.
        static string ExpectedHeaderFlags(IEnumerable<CostSummaryRow> rows)
        {
            var a=new SummaryGroupAccumulator();
            foreach(var r in rows)a.Add(r.MCost,r.MSell,r.WCost,r.WSell,r.UCost,r.UPrice,r.UWcost,r.UWsell,
                false,false,false,false,r.NoCost,r.NoPrice,r.NowCost,r.NowSell);
            static string Text(SummaryGroupAccumulator.UniformPrice p)=>p.Value is decimal value&&value!=0m?Money.Format(value):"";
            static string Raw(SummaryGroupAccumulator.UniformPrice p)=>p.Value is decimal value?Money.EditorText(value):"";
            return string.Join("|",Text(a.MaterialUnitCost),Raw(a.MaterialUnitCost),Text(a.MaterialUnitSell),Raw(a.MaterialUnitSell),
                Text(a.WorkUnitCost),Raw(a.WorkUnitCost),Text(a.WorkUnitSell),Raw(a.WorkUnitSell),a.NoCost,a.NoPrice,a.NowCost,a.NowSell);
        }
        // Capture visible group and tile amounts (not preview prose). Authoritative
        // final native+receipt check is separate; these strings must already equal
        // final presentation before the source SQL row lock is released.
        Dictionary<string,string> AggregatePaint(string tab,DataGrid grid,HashSet<long> affected)
        {
            var result=new Dictionary<string,string>();
            foreach(var item in grid.Items)
            {
                switch(item)
                {
                    case EstimateView.MaterialsRow {IsSystemHeader:true} m when affected.Contains(m.SystemId):
                        result.Add("system:"+m.SystemId,string.Join("|",m.PendingAmountText,m.PendingPurchaseAmount,m.PendingMarginText));break;
                    case EstimateView.SummaryRow s when s.IsTotalRow||s.IsSystemHeader&&affected.Contains(s.SystemId):
                        result.Add(s.IsTotalRow?"total":"system:"+s.SystemId,string.Join("|",SummaryPaint(s)));
                        if(absent&&!s.IsTotalRow)result.Add("system-flags:"+s.SystemId,ActualHeaderFlags(s));
                        break;
                }
            }
            string[] names=tab=="Materials"?["MatTileRevValue","MatTileCostValue","MatTileMarginValue"]:
                ["SummaryTileMatValue","SummaryTileWorkValue","SummaryTileCostValue","SummaryTileSellValue","SummaryTileMatMarginValue","SummaryTileWorkMarginValue"];
            foreach(string name in names)if(Panel(tab).FindName(name) is TextBlock value)result.Add(name,value.Text);
            return result;
        }
        // Full canonical group/tile oracle from the immutable WARM native model,
        // not an image derived from either the provisional or final UI.
        Dictionary<string,string> ExpectedAggregate(string tab,CostMaterialsData? materials,CostSummaryData? summary,
            EstimateDocument parent,Sample first,Sample second,HashSet<long> affected)
        {
            var result=new Dictionary<string,string>();
            var sale=Money.FromDouble(double.Parse(first.Input,CultureInfo.InvariantCulture));
            var plan=Money.FromDouble(double.Parse(second.Input,CultureInfo.InvariantCulture));
            if(tab=="Materials"&&materials is not null)
            {
                var rows=materials.Positions.Select(p=>p.Id==first.Slot.Id?first.Slot.Field=="qty"?p with{Qty=sale}:p with{Price=sale}:
                    p.Id==second.Slot.Id?p with{Plan=plan}:p).ToArray();
                var counts=MaterialsTileTotals.CountBySystem(rows);
                foreach(long id in affected)
                {
                    if(!counts.BySystem.TryGetValue(id,out var g))return [];
                    result.Add("system:"+id,string.Join("|",Money.Format(g.Rev),
                        g.Cost!=0m?Money.Format(Money.Round2(g.Cost)):"",
                        g.Cost!=0m?Money.Format(Money.Round2(g.Cov-g.Cost)):""));
                }
                var totals=MaterialsTileTotals.IncludeTransport(counts.Total,materials.TransportAmount,materials.TransportCost);
                result.Add("MatTileRevValue",Money.Format(totals.Rev));
                // This reviewed case has purchased rows. If zero, decline rather
                // than guess translated empty labels.
                if(totals.Cost==0m||totals.Cov==0m)return [];
                result.Add("MatTileCostValue",Money.Format(totals.Cost));
                result.Add("MatTileMarginValue",Money.Format(totals.Cov-totals.Cost)+"  ·  "+
                    ((totals.Cov-totals.Cost)/totals.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%");
                return result;
            }
            if(tab=="Summary"&&summary is not null)
            {
                SqlWriteChange[] changes=new[]{first,second}.Select(x=>new SqlWriteChange(new(SqlWriteEntity.Position,x.Slot.Id,x.Slot.Field),
                    SqlWriteValue.From(x.NativeBefore),SqlWriteValue.From(double.Parse(x.Input,CultureInfo.InvariantCulture)))).ToArray();
                var touched=SqlServerCostSummary.PreparedMoneyRows(summary,[first.Slot.Id,second.Slot.Id],changes);
                if(touched.Count!=2)return [];
                var rows=summary.Rows.Select(r=>touched.TryGetValue(r.Id,out var post)?post:r).ToArray();
                // This is the general canonical full parent preview, not the
                // incremental cross-tab frame or borrowed target projection.
                var expectedParent=EstimateEditPreview.TryCreate(parent,[new(checked((int)first.Slot.Id),first.Slot.Field,first.Input)]);
                if(expectedParent is null)return [];
                var amounts=CostSummaryAmounts.Calculate(summary with{Rows=rows,DocumentTotals=expectedParent.Totals,SmrContract=expectedParent.Totals.Smr});
                string Group(decimal mc,decimal ms,decimal wc,decimal ws,decimal otherCost=0m,decimal otherSell=0m)=>
                    string.Join("|",SumText(mc),SumText(ms),SumText(mc+wc+otherCost),SumText(ms+ws+otherSell),SummaryMoneyDisplay.Margin(mc,ms).Text);
                foreach(long id in affected)
                {
                    var g=rows.Where(r=>r.SystemId==id).ToArray();if(g.Length==0)return [];
                    result.Add("system:"+id,Group(g.Sum(r=>r.MCost),g.Sum(r=>r.MSell),g.Sum(r=>r.WCost),g.Sum(r=>r.WSell)));
                    if(absent)result.Add("system-flags:"+id,ExpectedHeaderFlags(g));
                }
                result.Add("total",Group(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell));
                result.Add("SummaryTileMatValue",Money.Format(amounts.DocumentMaterialSell));
                result.Add("SummaryTileWorkValue",Money.Format(amounts.WorkSell));
                result.Add("SummaryTileCostValue",Money.Format(amounts.TotalCost));
                result.Add("SummaryTileSellValue",Money.Format(amounts.DocumentSell));
                result.Add("SummaryTileMatMarginValue",Money.Format(amounts.MaterialMargin));
                result.Add("SummaryTileWorkMarginValue",Money.Format(amounts.WorkMargin));
            }
            return result;
        }
        long SystemId(object row)=>row switch{EstimateView.MaterialsRow m=>m.SystemId,EstimateView.SummaryRow s=>s.SystemId,_=>0};
        CrossHeldAcceptance? crossHeld=Environment.GetEnvironmentVariable(TvinsCrossHeldFlag) is not null?
            new(page,connection,nonce,document,state,idle,unsafeState):null;
        if(crossHeld is not null && (absent||onlyTarget is not null||sourceField!="price"))
            throw new InvalidOperationException("TVINS held cross exact two warm literal-price branches only.");
        bool failed=false;
        foreach(string target in onlyTarget is not null?new[]{onlyTarget}:new[]{"Materials","Summary"})
        {
            if(unsafeState())return 1;
            Radio(target).IsChecked=true;
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),target.ToLowerInvariant())&&
                state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial") is not null,target+" active warm");
            page.UpdateLayout();
            var targetGrid=Grid(target);
            var warmItems=targetGrid.ItemsSource;
            var targetIds=targetGrid.Items.Cast<object>().Select(PhysicalId).Where(id=>id>0).ToHashSet();
            var warmSummary=state("_costSummaryData") as CostSummaryData;
            var warmMaterials=state("_materialsData") as CostMaterialsData;
            var preferred=absent?null:ReadExistingNullFactRoots(connection,nonce,document);
            var warmBasis=state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial");
            var warmPlanColumn=Column(targetGrid,target,"purchase_price");
            var warmVisible=absent && warmPlanColumn is not null?targetGrid.Items.Cast<object>().Where(row=>PhysicalId(row)>0 &&
                ScopedEnterHarness.VisibleCell(targetGrid,row,warmPlanColumn) is not null).Select(PhysicalId).ToHashSet():new HashSet<long>();
            // Retained Twin candidates were selected from native ItemsSource, not
            // from physically hit-testable cells. Establish the exact second cell
            // while its normal tab is active, before leaving or holding any SQL;
            // this preparation is deliberately outside the measured interval.
            long[]? preparedWarmPair=null;
            if(!absent&&Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1")
            {
                var pinned=new[]{57957L,57973L,58124L}.Where(id=>targetIds.Contains(id)&&preferred!.Contains(id)).ToArray();
                if(pinned.Length<2||warmPlanColumn is null||Row(targetGrid,pinned[1]) is not {} warmTarget)
                    throw new InvalidOperationException("Exact retained warm target unavailable before source write.");
                preparedWarmPair=pinned.Take(2).ToArray();
                bool initiallyVisible=ScopedEnterHarness.VisibleCell(targetGrid,warmTarget,warmPlanColumn) is not null;
                if(!initiallyVisible)
                {
                    targetGrid.ScrollIntoView(warmTarget,warmPlanColumn);
                    targetGrid.UpdateLayout();
                    Program.PumpUntil(()=>unsafeState()||ScopedEnterHarness.VisibleCell(targetGrid,warmTarget,warmPlanColumn) is not null,
                        target+" exact retained warm target visible before source write");
                }
                if(unsafeState()||!idle()||!ReferenceEquals(targetGrid.ItemsSource,warmItems)||
                    !ReferenceEquals(warmBasis,state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial"))||
                    ScopedEnterHarness.VisibleCell(targetGrid,warmTarget,warmPlanColumn) is null)
                    throw new InvalidOperationException("Exact retained warm target not hit-testable before leaving target tab.");
                var viewport=GridViewportOffsets.FindScrollViewer(targetGrid);
                Console.WriteLine($"PHYSICAL_CROSS_WARM_FIXTURE target={target} source={pinned[0]} row={pinned[1]} column={warmPlanColumn.SortMemberPath} initially_visible={initiallyVisible} prepared_visible=true horizontal={viewport?.HorizontalOffset:F2} vertical={viewport?.VerticalOffset:F2}");
                Console.WriteLine($"PHYSICAL_CROSS_GEOMETRY phase=warm target={target} {HitGeometry(target,targetGrid,warmTarget,warmPlanColumn)}");
            }
            Radio("Estimate").IsChecked=true;
            Program.PumpUntil(()=>idle()&&Equals(state("_visibleEstimateMode"),"estimate"),target+" return warm KP");
            page.UpdateLayout();
            var source=Grid("Estimate");var sourceColumn=Column(source,"Estimate",sourceField);
            var sourceBasis=state("_scopedEstimateFinancial");
            long[] candidates;
            if(absent)
            {
                // The two actual warm owners must independently expose the same
                // raw absent procurement and literal native operand. This is
                // selection evidence only; real cell gestures still admit writes.
                if(sourceBasis is null || warmBasis is null || sourceColumn is null || warmPlanColumn is null ||
                    Member(sourceBasis,"Original") is not SqlFinancialGraphOriginal parentGraph ||
                    Member(warmBasis,"Original") is not SqlFinancialGraphOriginal costGraph ||
                    Member(sourceBasis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries parentRoots ||
                    Member(warmBasis,"FinancialRoots") is not SqlFinancialGraphCommand.FinancialRootSeries costRoots ||
                    Member(sourceBasis,"Cursor") is not SqlWriteFeedCursor {IsPartial:false} parentCursor ||
                    Member(warmBasis,"Cursor") is not SqlWriteFeedCursor {IsPartial:false} costCursor ||
                    parentGraph.Identity!=costGraph.Identity || parentGraph.Identity.ContractId!=document ||
                    parentCursor.ProtocolEpoch!=costCursor.ProtocolEpoch || parentCursor.Version!=costCursor.Version)
                    throw new InvalidOperationException("Absent cross-navigation exact warm native owners/checkpoint missing.");
                bool Eligible(long id,string field)=>id>0&&targetIds.Contains(id)&&Row(targetGrid,id) is not null&&Row(source,id) is EditableEstimateRow &&
                    parentRoots.CanReserve(parentGraph,id,field)&&costRoots.CanReserve(costGraph,id,field)&&
                    parentRoots.Operands.TryGetValue(id,out var a)&&costRoots.Operands.TryGetValue(id,out var b)&&
                    a.ProcurementId is null&&b.ProcurementId is null&&a.Fact.Value is null&&b.Fact.Value is null&&
                    SqlFinancialGraphCommand.SameFinancialRootOperands(a,b) &&
                    (field=="qty"?a.Sale.Price.Value is double sale&&sale>0:
                        a.Quantity?.Value is double qty&&qty>0 &&
                            (field!="purchase_price" || a.Sale.Price.Value is double cover&&cover>0));
                var roots=source.Items.Cast<object>().Select(PhysicalId).Where(id=>id>0).Distinct().ToArray();
                long firstId=roots.Where(id=>Eligible(id,sourceField)).OrderByDescending(id=>warmVisible.Contains(id)&&
                    Row(source,id) is {} row&&ScopedEnterHarness.VisibleCell(source,row,sourceColumn) is not null).FirstOrDefault();
                long secondId=roots.Where(id=>id!=firstId&&Eligible(id,"purchase_price")).OrderByDescending(warmVisible.Contains).FirstOrDefault();
                candidates=firstId>0&&secondId>0?[firstId,secondId]:[];
                Console.WriteLine($"PHYSICAL_CROSS_FIXTURE target={target} procurement=absent source_field={sourceField} roots={roots.Length} exact_pair={candidates.Length==2} target_second_initially_visible={warmVisible.Contains(secondId)}");
            }
            else candidates=new[]{57957L,57973L,58124L}.Where(id=>targetIds.Contains(id)&&preferred!.Contains(id)&&Row(source,id) is not null).ToArray();
            if(candidates.Length<2||sourceColumn is null||Row(source,candidates[0]) is not EditableEstimateRow sourceRow)
                throw new InvalidOperationException("Two reviewed warm physical roots not available");
            if(preparedWarmPair is not null&&!candidates.Take(2).SequenceEqual(preparedWarmPair))
                throw new InvalidOperationException("Exact hit-testable warm target differs from source-native pair; no substitution.");
            long a=candidates[0],b=candidates[1];
            var prior=ReadNative(connection,nonce,document,[a,b]);
            var first=new Sample(new(1,sourceField,a,true)){NativeBefore=prior[(a,sourceField)]};
            var second=new Sample(new(2,"purchase_price",b,true)){NativeBefore=prior[(b,"purchase_price")]};
            var procurementBefore=absent?ClickCommitProcurement(connection,nonce,document,[a,b]):null;
            if(absent&&procurementBefore!.Length!=0)throw new InvalidOperationException("Absent native root selection has procurement rows.");
            first.Input=InputFor(first.Slot,first.NativeBefore,"cross");second.Input=InputFor(second.Slot,second.NativeBefore,"cross");
            var warmA=Row(targetGrid,a)??throw new InvalidOperationException("Missing warm source row");var warmB=Row(targetGrid,b)??throw new InvalidOperationException("Missing warm target row");
            var expectedA=CrossCostExpected(target,warmA,warmSummary,first);var expectedB=CrossCostExpected(target,warmB,warmSummary,second);
            var groups=new HashSet<long>{SystemId(warmA),SystemId(warmB)};
            if(expectedA.Length==0||expectedB.Length==0||groups.Contains(0))throw new InvalidOperationException("Missing target canonical money oracle");
            var parent=state("_estimate") as EstimateDocument??throw new InvalidOperationException("Missing warm authoritative parent");
            var expectedGroups=ExpectedAggregate(target,warmMaterials,warmSummary,parent,first,second,groups);
            if(expectedGroups.Count!=groups.Count*(absent&&target=="Summary"?2:1)+(target=="Materials"?3:7))throw new InvalidOperationException("Missing full canonical group/tile oracle");
            crossHeld?.BeginPair(target,first,second);
            // Do not silently substitute a small group for the reported large-system failure.
            long[]? originalHeaderMembers=null;
            if(absent&&target=="Summary")
            {
                if(groups.Count!=1||targetGrid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&groups.Contains(r.SystemId)) is not {} header ||
                    header.MemberIds.Length!=(document==37?616:280)||!header.MemberIds.Contains(a)||!header.MemberIds.Contains(b)||
                    warmSummary is null||!header.MemberIds.Order().SequenceEqual(warmSummary.Rows.Where(r=>groups.Contains(r.SystemId)).Select(r=>r.Id).Order()))
                    throw new InvalidOperationException("Expected exact 616/280-row native Summary system membership.");
                originalHeaderMembers=header.MemberIds.ToArray();
            }
            bool HeaderCurrent()=>originalHeaderMembers is null || Grid(target).Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&groups.Contains(r.SystemId)) is {} h&&
                h.MemberIds.SequenceEqual(originalHeaderMembers);
            object? burst=null,queue=null;
            bool selected=false,active=false,jointA=false,jointB=false,retained=false,held=false,sourcePending=false;
            double selectMs=double.NaN,activationMs=double.NaN,nextEditorMs=double.NaN;
            Dictionary<string,string> precommitGroups=new();
            string? heldGeometry=null;
            bool exactHeldNative=crossHeld is null;
            // The held native read is exact and read-only; the test copy identity
            // was already pinned by RuntimeInputBurstChecks, before any mutation.
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using(var lockRow=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                        "JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx))
                    {
                        lockRow.CommandTimeout=5;lockRow.Parameters.AddWithValue("@id",a);lockRow.Parameters.AddWithValue("@doc",document);
                        held=Convert.ToInt64(lockRow.ExecuteScalar())==a;
                    }
                    if(!held)throw new InvalidOperationException("Could not hold exact independent fixture row");
                    if(!Gesture(source,sourceRow,sourceColumn,first))throw new InvalidOperationException("Source real edit not accepted; never replay");
                    var newValue=Money.FromDouble(double.Parse(first.Input,CultureInfo.InvariantCulture));
                    first.FinancialMoney=sourceRow.DisplayAmountText==EstimateVisualPolicy.AmountText(sourceField=="qty"?
                        Money.Amount(newValue,sourceRow.Source.Price):Money.Amount(sourceRow.Source.Qty,newValue));
                    burst=state("_scopedCellBurst");queue=state("_scopedQueue");
                    first.FinancialLane=burst is not null&&sourceBasis is not null&&ReferenceEquals(Member(burst,"FinancialRootBasis"),sourceBasis)&&
                        Member(burst,"CompanyRows") is HashSet<long> roots&&roots.SetEquals([a])&&queue is ContractCellSaveQueue {Blocked:false};
                    if(!first.FinancialLane||unsafeState())throw new InvalidOperationException("Source reservation not retained; never replay");
                    bool warmRetained=ReferenceEquals(warmBasis,state(target=="Materials"?"_scopedMaterialsFinancial":"_scopedSummaryFinancial"));
                    var clock=new Stopwatch();
                    bool Active()=>state("_financialRootPassive") is {} lease&&Member(lease,"Active") is true&&state("_financialRootPassiveCover") is null&&
                        ReferenceEquals(state("_scopedCellBurst"),burst);
                    var outer=(Border)page.FindName(target+"Panel");
                    bool ActualPending()=>burst is not null&&((Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray() is [var actual] &&
                        Convert.ToInt64(Member(actual,"Id"))==a && Equals(Member(actual,"Field"),sourceField) &&
                        Member(actual,"Completion") is Task {IsCompleted:false});
                    bool ExactActive()=>Active()&&held&&outer.IsVisible&&outer.IsEnabled&&
                        ReferenceEquals(state("_scopedQueue"),queue)&&ReferenceEquals(Member(burst!,"Document"),state("_estimate"))&&
                        ReferenceEquals(Member(burst!,"Cursor"),state("_scopedCursor"))&&
                        ReferenceEquals(Member(burst!,"FinancialRootBasis"),sourceBasis)&&
                        state("_financialRootPassive") is {} lease&&Member(lease,"Target") is {} dest&&
                        ReferenceEquals(Member(dest,"Grid"),targetGrid)&&ReferenceEquals(Member(dest,"Rows"),warmItems)&&
                        ReferenceEquals(Member(dest,"Panel"),outer)&&ReferenceEquals(Member(dest,"Basis"),warmBasis)&&
                        ReferenceEquals(targetGrid.ItemsSource,warmItems)&&ActualPending();
                    void Select()
                    {
                        Radio(target).IsChecked=true;
                        selectMs=clock.Elapsed.TotalMilliseconds;
                        selected=warmRetained&&Equals(state("_visibleEstimateMode"),target.ToLowerInvariant())&&Radio(target).IsChecked==true;
                    }
                    void AttemptTarget(CrossActivationPhases? diagnostic=null)
                    {
                        long validation=diagnostic is null?0:Stopwatch.GetTimestamp();
                        active=selected&&Active()&&!unsafeState();
                        sourcePending=burst is not null&&((Member(burst,"Preparation") is Task {IsCompleted:false})||
                            ((Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().Any(e=>Member(e,"Completion") is Task {IsCompleted:false})==true));
                        var grid=Grid(target);
                        object? sourceInTarget,targetRow;
                        DataGridColumn? targetColumn;
                        if(diagnostic is not null)
                        {
                            // The user targets the already visible warm cells.
                            // No whole-grid identity search in the measured input
                            // callback, and no substituted/reopened native owner.
                            if(!active||!ExactActive()||!ReferenceEquals(grid,targetGrid)||!ReferenceEquals(grid.ItemsSource,warmItems)||
                                warmPlanColumn is null||!ReferenceEquals(Column(grid,target,"purchase_price"),warmPlanColumn)||
                                !GridSelectionScope.IsCurrentRow(grid,warmA)||!GridSelectionScope.IsCurrentRow(grid,warmB))
                            {second.Reason="diagnostic_exact_owner_refused";diagnostic.OracleMs=Stopwatch.GetElapsedTime(validation).TotalMilliseconds;return;}
                            sourceInTarget=warmA;targetRow=warmB;targetColumn=warmPlanColumn;
                        }
                        else
                        {
                            sourceInTarget=active?Row(grid,a):null;targetRow=null;targetColumn=null;
                        }
                        jointA=active&&sourceInTarget is not null&&MatchesText(sourceField,Displayed(sourceInTarget,sourceField),first.Input)&&SameMoney(sourceInTarget,expectedA);
                        if(diagnostic is not null)
                        {
                            if(!ExactActive()||unsafeState()||clock.Elapsed>=TimeSpan.FromSeconds(3))
                            {second.Reason="diagnostic_input_fence_changed";diagnostic.OracleMs=Stopwatch.GetElapsedTime(validation).TotalMilliseconds;return;}
                            diagnostic.OracleMs=Stopwatch.GetElapsedTime(validation).TotalMilliseconds;
                        }
                        if(active&&sourcePending&&jointA)
                        {
                            if(diagnostic is null){targetRow=Row(grid,b);targetColumn=Column(grid,target,"purchase_price");}
                            if(diagnostic is not null&&targetRow is not null&&targetColumn is not null)
                                heldGeometry=HitGeometry(target,grid,targetRow,targetColumn);
                            if(targetRow is not null&&targetColumn is not null&&
                                Gesture(grid,targetRow,targetColumn,second,()=>nextEditorMs=clock.Elapsed.TotalMilliseconds,requireVisible:diagnostic is not null))
                            {
                                retained=ReferenceEquals(burst,state("_scopedCellBurst"))&&ReferenceEquals(queue,state("_scopedQueue"))&&
                                    Member(burst!,"CompanyRows") is HashSet<long> both&&both.SetEquals([a,b])&&
                                    (Member(burst!,"FinancialReservations") as System.Collections.ICollection)?.Count==2&&
                                    ReferenceEquals(Member(burst!,"FinancialRootBasis"),sourceBasis);
                                second.FinancialLane=retained;
                                jointB=SameMoney(targetRow,expectedB)&&SameMoney(diagnostic is null?Row(grid,a):warmA,expectedA)&&HeaderCurrent();
                                second.FinancialMoney=jointB;
                                precommitGroups=AggregatePaint(target,grid,groups);
                            }
                        }
                    }
                    if(Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1")
                    {
                        using var phases=new CrossActivationPhases(outer,targetGrid,ExactActive,unsafeState,clock,second,burst!);
                        phases.Run(Select,()=>AttemptTarget(phases));
                        activationMs=phases.ReadyMs;
                        if(second.Reason=="not_dispatched")second.Reason=phases.Outcome;
                        phases.Log(target,second);
                    }
                    else
                    {
                        clock.Start();Select();
                        Program.PumpUntil(()=>Active()||unsafeState()||clock.Elapsed>=TimeSpan.FromSeconds(3),target+" exact joint activation before held native release");
                        activationMs=clock.Elapsed.TotalMilliseconds;
                        AttemptTarget();
                    }
                    if(crossHeld is not null)
                        exactHeldNative=crossHeld.ObservePreAck(conn,tx,target,burst,second.Committed);
                    if(heldGeometry is not null)Console.WriteLine($"PHYSICAL_CROSS_GEOMETRY phase=held target={target} {heldGeometry}");
                    Console.WriteLine($"PHYSICAL_CROSS_ACTIVE target={target} source={a} target_row={b} held_native={held} source_pending={sourcePending} selected={selected} active={active} source_joint={jointA} target_committed={second.Committed} target_joint={jointB} joint_aggregate_count={precommitGroups.Count} large_header_members={originalHeaderMembers?.Length} header_current={HeaderCurrent()} target_reason={second.Reason} retained_fifo={retained} select_ms={selectMs:F1} activation_ms={activationMs:F1} next_editor_ms={nextEditorMs:F1} next_initially_visible={second.InitiallyVisible} next_scroll_ms={second.ScrollMs:F1}");
                }
                finally{tx.Rollback();}
            }
            Program.PumpUntil(()=>idle()&&state("_financialRootPassive") is null&&state("_financialRootPassiveCover") is not Border {Visibility:Visibility.Visible},target+" active authoritative readback");
            if(unsafeState())return 1;
            var final=ReadNative(connection,nonce,document,[a,b]);
            bool NativeAmount(Sample sample)=>absent?SqlWriteValue.From(double.Parse(sample.Input,CultureInfo.InvariantCulture)).MatchesNative(final.GetValueOrDefault((sample.Slot.Id,sample.Slot.Field))):
                MatchesNative(sample.Slot.Field,final.GetValueOrDefault((sample.Slot.Id,sample.Slot.Field)),sample.Input);
            first.Verified=NativeAmount(first);
            second.Verified=second.Committed&&NativeAmount(second);
            var mounted=Grid(target);
            bool exactTarget=Equals(state("_visibleEstimateMode"),target.ToLowerInvariant())&&SameMoney(Row(mounted,a),expectedA)&&
                SameMoney(Row(mounted,b),expectedB)&&Row(mounted,b) is {} nativeB&&MatchesText("purchase_price",Displayed(nativeB,"purchase_price"),second.Input);
            var finalGroups=AggregatePaint(target,mounted,groups);
            bool aggregateExact=HeaderCurrent()&&expectedGroups.All(p=>precommitGroups.TryGetValue(p.Key,out var early)&&early==p.Value&&
                finalGroups.TryGetValue(p.Key,out var settled)&&settled==p.Value);
            var samples=second.Committed?new List<Sample>{first,second}:new List<Sample>{first};
            if(burst is not null)VerifyFinancialReceipts("Cross"+target,samples,new HashSet<object>(ReferenceEqualityComparer.Instance){burst},1,connection,nonce,prior,final,
                (Guid)(state("_scopedSession")??throw new InvalidOperationException("Missing scoped session")));
            bool history=crossHeld is not null?crossHeld.FinishPair(target,samples):
                second.Committed&&samples.All(s=>s.FinancialReceipt) && (absent?
                VerifyCrossBothOwnHistory(page,connection,nonce,document,samples,prior,final,state,idle,unsafeState,procurementBefore!):
                VerifyHistory("Cross"+target,page,connection,nonce,document,samples,prior,final,state,idle,unsafeState,expectedCount:2));
            bool procurementExact=crossHeld is not null?history:!absent || SameClickProcurement(procurementBefore!,ClickCommitProcurement(connection,nonce,document,[a,b]));
            bool pass=exactHeldNative&&held&&selected&&active&&sourcePending&&jointA&&jointB&&retained&&first.FinancialMoney&&first.Verified&&second.Verified&&
                first.FinancialReceipt&&second.FinancialReceipt&&exactTarget&&aggregateExact&&history&&procurementExact;
            bool budget=double.IsFinite(nextEditorMs)&&nextEditorMs<=Budget;
            Console.WriteLine($"PHYSICAL_CROSS_ACTIVE_RESULT target={target} pass={pass} source_native={first.Verified} second_native={second.Verified} exact_receipts={first.FinancialReceipt&&second.FinancialReceipt} target_money_exact={exactTarget} pre_sql_visible_groups_tiles_exact={aggregateExact} own_history={history} procurement_exact={procurementExact} strict_next_budget={budget} next_editor_ms={nextEditorMs:F1}");
            if(crossHeld is not null&&!pass)return 1; // no second branch after an actual refusal
            failed|=!pass||absent&&!budget;
        }
        return failed?1:0;
    }

    private static bool Gesture(DataGrid grid,object row,DataGridColumn col,Sample sample,Action? editorReady=null,bool requireVisible=false,
        Action? enterStarting=null,string? normalizedExpected=null)
    {
        bool observe=editorReady is not null&&Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1";
        long locateStarted=observe?Stopwatch.GetTimestamp():0;
        var cell=editorReady is null?null:ScopedEnterHarness.VisibleCell(grid,row,col);
        if(editorReady is not null)sample.InitiallyVisible=cell is not null;
        if(cell is null&&requireVisible)
        {
            if(observe)sample.LocateEditorMs=Stopwatch.GetElapsedTime(locateStarted).TotalMilliseconds;
            sample.Reason="warm_cell_not_visible_at_input";
            return false; // diagnostic must not force layout or scroll to manufacture readiness
        }
        if(cell is null)
        {
            var scroll=editorReady is null?null:Stopwatch.StartNew();
            grid.ScrollIntoView(row,col);
            // Diagnose the actual synchronous WPF bring-into-view separately from
            // our explicit layout. Only inspect the target container; never realize
            // another row, apply a template, or add another UpdateLayout.
            var nativeMs=observe?scroll!.Elapsed.TotalMilliseconds:double.NaN;
            ScrollRow InspectRow()=>grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow r&&ReferenceEquals(r.Item,row)
                ?new(true,r.Template is not null,r.IsMeasureValid,r.IsArrangeValid):default;
            var before=observe?InspectRow():default;
            long layoutStarted=observe?Stopwatch.GetTimestamp():0;
            grid.UpdateLayout();
            var layoutMs=observe?Stopwatch.GetElapsedTime(layoutStarted).TotalMilliseconds:double.NaN;
            if(scroll is not null)sample.ScrollMs=scroll.Elapsed.TotalMilliseconds;
            cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            if(observe)sample.ScrollPhase=new(nativeMs,layoutMs,before,InspectRow(),grid.Template is not null,
                grid.EnableRowVirtualization,grid.EnableColumnVirtualization,VirtualizingPanel.GetIsVirtualizing(grid),
                VirtualizingPanel.GetVirtualizationMode(grid),VirtualizingPanel.GetScrollUnit(grid));
        }
        if(observe)sample.LocateEditorMs=Stopwatch.GetElapsedTime(locateStarted).TotalMilliseconds;
        if(cell is null){sample.Reason="not_visible";return false;}
        var source=grid.ItemsSource;
        bool Current()=>ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(grid.CurrentCell.Item,row)&&
            ReferenceEquals(grid.CurrentCell.Column,col)&&ReferenceEquals(cell.DataContext,row);
        long clickStarted=observe?Stopwatch.GetTimestamp():0;
        GridEditingChecks.Click(cell,1);
        if(observe)sample.ClickMs=Stopwatch.GetElapsedTime(clickStarted).TotalMilliseconds;
        if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null)
        {sample.Reason="single_click_selection_or_focus";Cancel();return false;}
        // Observe actual native entry cancellation only in the requested diagnostic run.
        DataGridBeginningEditEventArgs? entered=null;
        void Capture(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))entered=e;}
        if(observe)grid.BeginningEdit+=Capture;
        using var buffered=observe?GridEditInteraction.ObserveInputPhases(grid,sample.ColdEditorPhase):null;
        long symbolStarted=observe?Stopwatch.GetTimestamp():0;
        TextCompositionEventArgs first;
        try{first=GridEditingChecks.TypeAtCell(cell,sample.Input[..1]);}
        finally{if(observe)grid.BeginningEdit-=Capture;}
        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        sample.Ready=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==sample.Input[..1]&&
            ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col);
        if(observe)sample.FirstSymbolMs=Stopwatch.GetElapsedTime(symbolStarted).TotalMilliseconds;
        if(!sample.Ready)
        {
            sample.Reason=entered is {Cancel:true}?"native_begin_canceled":"first_symbol_not_ready";
            if(editorReady is not null)Console.WriteLine($"PHYSICAL_CROSS_EDITOR_BLOCKED row={sample.Slot.Id} field={sample.Slot.Field} begin_seen={entered is not null} canceled={entered?.Cancel} handled={first.Handled} editor={editor is not null} cell_readonly={cell.IsReadOnly} column_readonly={col.IsReadOnly} current={Current()} focus={editor?.IsKeyboardFocusWithin}");
            Cancel();return false;
        }
        editorReady?.Invoke();
        if(sample.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
        var formula=sample.Slot.Field is ("qty" or "price" or "purchase_price")?NumberText.FormulaText(sample.Input):null;
        if(!Current()||!ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))||
            (normalizedExpected is not null && editor!.Text!=sample.Input)||
            !(formula is null?MatchesText(sample.Slot.Field,editor!.Text,normalizedExpected??sample.Input):NumberText.FormulaText(editor!.Text)==formula))
        {sample.Reason="composition_or_owner_lost";Cancel();return false;}
        bool canceled=false;
        void Observe(object? _,DataGridCellEditEndingEventArgs e)
        {
            if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit)
            {sample.CommitEvents++;canceled|=e.Cancel;}
        }
        grid.CellEditEnding+=Observe;
        bool timed=observe||enterStarting is not null;
        using var nativeEnter=observe?new NativeEnterObservation(grid,sample):null;
        Action<string,double>? enterPhase=observe?sample.EnterPhase:null;
        long enterStarted=timed?Stopwatch.GetTimestamp():0;
        try{enterStarting?.Invoke();ScopedEnterHarness.Enter(grid,enterPhase);}
        finally{grid.CellEditEnding-=Observe;if(timed)sample.EnterMs=Stopwatch.GetElapsedTime(enterStarted).TotalMilliseconds;}
        sample.Committed=sample.CommitEvents==1&&!canceled&&!cell.IsEditing&&
            GridEditInteraction.EditingCellContent(grid) is null&&MatchesText(sample.Slot.Field,Displayed(row,sample.Slot.Field),
                formula is null?normalizedExpected??sample.Input:NumberText.Parse(sample.Input)!.Value.ToString(CultureInfo.InvariantCulture));
        sample.Reason=sample.Committed?"committed":"commit_or_immediate_postimage_refused";
        if(!sample.Committed)Cancel();
        return sample.Committed;
        void Cancel()
        {
            if(GridEditInteraction.EditingCellContent(grid) is not null||GridEditInteraction.HasPendingEdit(grid))
            {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
        }
    }

    private static object? Member(object value,string name)=>
        value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(value) ??
        value.GetType().GetProperty(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(value);
    // The fifth/sixth arguments are optional ordinary sale evidence/forecast.
    // The oracle renders the independently computed postimage without a pending stamp.
    private static EstimateView.MaterialsRow MaterialOracle(CostMaterialsPosition position)=>
        (EstimateView.MaterialsRow)typeof(EstimateView).GetMethod("MaterialsPositionRow",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[position,"",null,null,null,null])!;

    private static string[] MaterialPaint(EstimateView.MaterialsRow row)=>
        [row.PendingCostText,row.PendingPurchaseAmount,row.PendingMarginText,row.PendingSaleText];
    private static string SumText(decimal value)=>Math.Abs(value)>=0.005m?Money.Format(value):"";
    private static string[] SummaryPaint(EstimateView.SummaryRow row)=>
        [row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
         row.PreviewTotalCostText,row.PreviewTotalSellText,row.ShownMoney.Value.MatMarginText];

    private static void VerifyFinancialReceipts(string tab,List<Sample> samples,HashSet<object> bursts,int queues,
        string connection,string nonce,Dictionary<(long Id,string Field),object?> before,
        Dictionary<(long Id,string Field),object?> after,Guid session)
    {
        var entries=bursts.SelectMany(b=>((System.Collections.IEnumerable)
            (Member(b,"Accepted")??throw new InvalidOperationException("Lost financial FIFO entries")))
            .Cast<object>().Select(e=>(Burst:b,Entry:e))).ToArray();
        var byId=entries.GroupBy(e=>(Member(e.Entry,"Id") is long id?id:0,Member(e.Entry,"Field") as string??""))
            .ToDictionary(g=>g.Key,g=>new Queue<(object Burst,object Entry)>(g));
        // Follow every raw formula-map receipt in input order. For a quantity
        // change followed by sale/purchase, the final map is not the initial map.
        var maps=before.Where(p=>p.Key.Field=="formulas").ToDictionary(p=>p.Key.Id,p=>p.Value);
        var expected=new Dictionary<Guid,(Sample Sample,SqlWritePreparedCommand Command,SqlWriteReceipt Own)>();
        var prefixes=new Dictionary<object,List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>>(ReferenceEqualityComparer.Instance);
        foreach(var sample in samples.Where(s=>s.Committed))
        {
            bool exact=false;
            if(byId.TryGetValue((sample.Slot.Id,sample.Slot.Field),out var pendingEntries) &&
                pendingEntries.TryDequeue(out var pair) && Equals(Member(pair.Entry,"Field"),sample.Slot.Field) &&
                Member(pair.Burst,"FinancialRootBasis") is {} basis &&
                Member(basis,"FinancialRoots") is SqlFinancialGraphCommand.FinancialRootSeries series &&
                Member(pair.Entry,"Command") is SqlWritePreparedCommand cmd &&
                cmd.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph &&
                Member(pair.Entry,"ConfirmedReceipt") is SqlWriteReceipt own &&
                Member(pair.Entry,"Completion") is Task<ContractCellSaveQueue.Receipt> {IsCompletedSuccessfully:true} task &&
                task.Result.ScopedResult is {} result && SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) &&
                ReferenceEquals(own,result.Receipt))
            {
                var value=graph.OwnFinancialRootValue(own,session);
                if(!prefixes.TryGetValue(pair.Burst,out var prefix))prefixes.Add(pair.Burst,prefix=[]);
                var reservation=(Member(pair.Burst,"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>)?.ElementAtOrDefault(prefix.Count);
                exact=reservation is not null && Member(basis,"Original") is SqlFinancialGraphOriginal original &&
                    series.OwnsCommand(graph,original,sample.Slot.Id,sample.Slot.Field,reservation) &&
                    series.FollowsConfirmedPrefix(graph,prefix,session) && series.OwnsReceipt(graph,own,session) && value is not null &&
                    value.Target.Id==sample.Slot.Id && value.Target.Field==sample.Slot.Field &&
                    Equals(value.Before.Value,sample.NativeBefore) &&
                    MatchesNative(sample.Slot.Field,value.After.Value,sample.Input) &&
                    own.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Field=="formulas").All(c=>
                        c.Target.Id==sample.Slot.Id&&maps.TryGetValue(c.Target.Id,out var map)&&Equals(map,c.Before.Value));
                if(exact)
                    foreach(var c in own.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Field=="formulas"))
                        maps[c.Target.Id]=c.After.Value;
                if(exact)
                {
                    prefix.Add((graph,own));
                    sample.OperationId=cmd.Intent.OperationId;
                    exact=expected.TryAdd(sample.OperationId,(sample,cmd,own));
                }
            }
            sample.FinancialReceipt=exact;
            Console.WriteLine($"FINANCIAL_RECEIPT {tab} row={sample.Slot.Id} exact_own_ack={exact}");
        }
        // One real journal query after all latency samples; compare each
        // persisted receipt with its own accepted command, not a draft.
        var journalIds=new HashSet<Guid>();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var sql=new SqlCommand(
            "SELECT operation_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE client_session_id=@session",conn))
        {
            sql.Parameters.AddWithValue("@session",session);
            using var reader=sql.ExecuteReader();
            while(reader.Read())
            {
                var operation=reader.GetGuid(0);
                if(!expected.TryGetValue(operation,out var item))continue;
                if(((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(item.Command.Intent.RequestFingerprint)) &&
                    reader.GetInt32(2)==SqlWriteReceiptCodec.Version && reader.GetByte(3)==1 && !reader.IsDBNull(4) &&
                    SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),item.Command.Intent).Changes.SequenceEqual(item.Own.Changes))
                    journalIds.Add(operation);
            }
        }
        foreach(var item in expected)
        {
            bool exact=journalIds.Contains(item.Key);
            item.Value.Sample.FinancialReceipt &= exact;
            Console.WriteLine($"FINANCIAL_JOURNAL {tab} row={item.Value.Sample.Slot.Id} exact={exact}");
        }
        // Extra or missing retained commands are not independent successful inputs.
        if(entries.Length!=samples.Count(s=>s.Committed)||queues!=1||
            prefixedCount()!=entries.Length||byId.Values.Any(q=>q.Count!=0)||
            after.Where(p=>p.Key.Field=="formulas").Any(p=>!maps.TryGetValue(p.Key.Id,out var map)||!Equals(map,p.Value)))
            foreach(var sample in samples)sample.FinancialReceipt=false;
        Console.WriteLine($"FINANCIAL_FIFO {tab} entries={entries.Length} committed={samples.Count(s=>s.Committed)} queues={queues} exact_ordered_prefix={prefixedCount()}");
        int prefixedCount()=>prefixes.Values.Sum(p=>p.Count);
    }

    private static bool VerifyHistory(string tab,EstimateView page,string connection,string nonce,int document,
        List<Sample> samples,Dictionary<(long Id,string Field),object?> before,Dictionary<(long Id,string Field),object?> after,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,int expectedCount=NumericQuota)
    {
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>
            state(key) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> history?history.ToArray():[];
        if(unsafeState() || samples.Count!=expectedCount ||
            samples.Any(s=>!s.Committed||!s.Verified||!s.FinancialLane||!s.FinancialReceipt))
        {Console.WriteLine($"FINANCIAL_HISTORY {tab} blocker=incomplete_own_series");return false;}
        var last=samples[^1];var target=(last.Slot.Id,last.Slot.Field);
        var undo=History("_scopedUndo");
        if(undo.Length==0||undo[^1].Command.Intent.OperationId!=last.OperationId||!before.ContainsKey(target))
        {Console.WriteLine($"FINANCIAL_HISTORY {tab} blocker=own_last_step_absent");return false;}
        foreach(bool inverse in new[]{true,false})
        {
            string key=inverse?"_scopedUndo":"_scopedRedo", name=inverse?"UndoButton":"RedoButton";
            int prior=History(key).Length;
            if(unsafeState()||prior==0||page.FindName(name) is not Button {IsEnabled:true} button)
            {Console.WriteLine($"FINANCIAL_HISTORY {tab} blocker={name}_disabled");return false;}
            try
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>idle()&&History(key).Length==prior-1,tab+" "+name+" own history");
            }
            catch(TimeoutException ex)
            {Console.WriteLine($"PHYSICAL_TIMEOUT {tab} phase={name} failure={ex.Message}");return false;}
            var actual=ReadNative(connection,nonce,document,samples.Select(s=>s.Slot.Id));
            var own=undo[^1].Result.Receipt;
            var expected=after.ToDictionary(p=>p.Key,p=>p.Value);
            if(inverse&&own is not null)
                foreach(var c in own.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position))
                    if(expected.ContainsKey((c.Target.Id,c.Target.Field)))expected[(c.Target.Id,c.Target.Field)]=c.Before.Value;
            bool exact=own is not null&&actual.Count==expected.Count&&expected.All(p=>actual.TryGetValue(p.Key,out var value)&&Equals(value,p.Value));
            Console.WriteLine($"FINANCIAL_HISTORY {tab} route={name} row={last.Slot.Id} exact_native_and_other_{expectedCount-1}_unchanged={exact} excluded_from_latency=true");
            if(!exact||unsafeState())return false;
        }
        return true;
    }

    private static HashSet<long> ReadExistingNullFactRoots(string connection,string nonce,int document)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT DISTINCT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id "+
            "JOIN dbo.procurement pr ON pr.position_id=p.id WHERE s.contract_id=@doc AND p.parent_id IS NULL AND pr.cost_price IS NULL",conn);
        cmd.Parameters.AddWithValue("@doc",document);
        using var reader=cmd.ExecuteReader();
        var ids=new HashSet<long>();while(reader.Read())ids.Add(Convert.ToInt64(reader.GetValue(0)));
        return ids;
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
        { "qty"=>r.PreviewQtyText,"price"=>r.PreviewPriceText,"purchase_price"=>r.PreviewPurchaseText,"name"=>r.Name,"unit"=>r.Unit,"note"=>r.Note,_=>"" },
        EstimateView.MaterialsRow r=>field switch
        { "qty"=>r.PreviewQtyText,"price"=>r.PendingSaleText,"purchase_price"=>r.PendingCostText,"name"=>r.PreviewIdentityName,"unit"=>r.PreviewIdentityUnit,"cost_note"=>r.PendingNoteText,_=>"" },
        EstimateView.SummaryRow r=>field switch
        { "qty"=>r.PreviewQtyText,"price"=>r.PreviewSalePriceText,"purchase_price"=>r.PreviewCostText,"name"=>r.PreviewIdentityName,"unit"=>r.PreviewIdentityUnit,_=>"" },
        _=>""
    };
    private static string InputFor(Slot slot,object? old,string stamp)
    {
        if(slot.Field is "name" or "note" or "cost_note")return $"S01 physical {stamp}-{slot.Index}";
        if(slot.Field=="unit")return Equals(old,"\u0448\u0442")?"\u043c":"\u0448\u0442";
        double prior=old is double d&&double.IsFinite(d)?d:0;
        double next=prior+1.25;
        if(!double.IsFinite(next)||next<=0||next==prior||next>1e12)next=slot.Index+17.25;
        return next.ToString("0.00",CultureInfo.InvariantCulture);
    }
    private static bool MatchesText(string field,string shown,string expected)
    {
        if(field is "name" or "unit" or "note" or "cost_note")return shown==expected;
        return decimal.TryParse(shown.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),
            NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var actual) &&
            decimal.TryParse(expected,NumberStyles.Number,CultureInfo.InvariantCulture,out var desired) && actual==desired;
    }
    private static bool MatchesNative(string field,object? actual,string expected)=>
        field is "name" or "unit" or "note" or "cost_note"?Equals(actual,expected):
        actual is double d && double.TryParse(expected,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) &&
        Math.Abs(d-n)<0.00001;

    private static Dictionary<(long Id,string Field),object?> ReadNative(string connection,string nonce,int document,IEnumerable<long> ids,bool includeNotes=false,bool includeCatalog=false)
    {
        var unique=ids.Where(id=>id>0).Distinct().ToArray();
        var result=new Dictionary<(long,string),object?>();
        if(unique.Length==0)return result;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        var parameters=unique.Select((_,i)=>"@id"+i).ToArray();
        var fields=includeNotes?NativeFields.Concat(new[]{"note","cost_note"}).ToArray():NativeFields;
        if(includeCatalog)fields=fields.Append("catalog_item_id").ToArray();
        using var cmd=new SqlCommand("SELECT p.id,"+string.Join(',',fields.Select(f=>"p."+f))+" FROM dbo.positions p "+
            "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.parent_id IS NULL AND p.id IN ("+string.Join(',',parameters)+")",conn);
        cmd.Parameters.AddWithValue("@doc",document);
        for(int i=0;i<unique.Length;i++)cmd.Parameters.Add(parameters[i],SqlDbType.BigInt).Value=unique[i];
        using var reader=cmd.ExecuteReader();
        while(reader.Read())
        {
            long id=Convert.ToInt64(reader.GetValue(0));
            for(int i=0;i<fields.Length;i++)result.Add((id,fields[i]),reader.IsDBNull(i+1)?null:reader.GetValue(i+1));
        }
        return result;
    }
    private static void Log(string tab,Sample s)
    {
        Console.WriteLine($"PHYSICAL_INPUT {tab} index={s.Slot.Index} row={s.Slot.Id} field={s.Slot.Field} numeric={s.Slot.Numeric} "+
            $"clicked={s.Clicked} click_clean={s.ClickClean} initially_visible={s.InitiallyVisible} visible_at_input={s.VisibleAtInput} "+
            $"attempted={s.Attempted} editor_ready={s.Ready} commit_attempted={s.CommitAttempted} commit_events={s.CommitEvents} committed={s.Committed} immediate={s.Immediate} "+
            $"queue_ms={s.QueueMs:F1} scroll_ms={s.ScrollMs:F1} click_ms={s.ClickMs:F1} first_symbol_ms={s.FirstSymbolMs:F1} input_ms={s.InputMs:F1} visible_response_ms={s.QueueMs+s.InputMs:F1} next_ms={s.NextMs:F1} enter_ms={s.EnterMs:F1} previous_enter_index={(s.PreviousEnterIndex>0?s.PreviousEnterIndex.ToString(CultureInfo.InvariantCulture):"UNKNOWN")} attempt_utc={s.AttemptUtc:O} commit_utc={s.CommitUtc:O} reason={s.Reason}");
        if(s.ChaosEditorEvidence is {} editorEvidence)Console.WriteLine(editorEvidence);
        if(s.ScrollPhase is {} phase)
            Console.WriteLine(FormattableString.Invariant(
                $"PHYSICAL_SCROLL_PHASE {tab} index={s.Slot.Index} native_ms={phase.NativeMs:F2} explicit_layout_ms={phase.LayoutMs:F2} aggregate_ms={s.ScrollMs:F2} row_after_scroll={phase.BeforeLayout.Realized} row_template_after_scroll={phase.BeforeLayout.Template} row_measure_after_scroll={phase.BeforeLayout.MeasureValid} row_arrange_after_scroll={phase.BeforeLayout.ArrangeValid} row_after_layout={phase.AfterLayout.Realized} row_template_after_layout={phase.AfterLayout.Template} row_measure_after_layout={phase.AfterLayout.MeasureValid} row_arrange_after_layout={phase.AfterLayout.ArrangeValid} grid_template={phase.GridTemplate} rows_enabled={phase.RowsEnabled} columns_enabled={phase.ColumnsEnabled} virtualizing={phase.Virtualizing} mode={phase.Mode} unit={phase.Unit}"));
        if(s.ViewportFitObserved)
            Console.WriteLine(FormattableString.Invariant(
                $"PHYSICAL_VIEWPORT_FIT {tab} index={s.Slot.Index} queue_fit_count={s.QueueViewportFitCount} queue_fit_ms={s.QueueViewportFitMs:F2} scroll_fit_count={s.ScrollViewportFitCount} scroll_fit_ms={s.ScrollViewportFitMs:F2} inclusive=true"));
    }
    // Distinct from the older visible/numeric-only score. Include cold
    // Enter, text and scrolling. Keep invalid/nonadjacent next times out of
    // the distribution, but make every missing sample fail completeness.
    private static bool StrictResult(string tab,List<Slot> slots,List<Sample> samples,
        (DataGridColumn Column,string? Field)[] visible,DataGridColumn[] hidden,bool settled)
    {
        bool Complete(Sample s)=>s.Attempted&&s.Ready&&s.Committed&&s.Immediate&&s.Verified;
        var enter=samples.Where(s=>s.CommitAttempted&&double.IsFinite(s.EnterMs)).Select(s=>s.EnterMs).Order().ToArray();
        var nextAttempts=samples.Where(s=>s.Slot.Index>1&&s.PreviousEnterIndex==s.Slot.Index-1&&double.IsFinite(s.NextMs)).ToArray();
        var next=nextAttempts.Where(s=>s.Ready).ToArray();
        var nextTimes=next.Select(s=>s.NextMs).Order().ToArray();
        double P95(double[] a)=>a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];
        double Max(double[] a)=>a.Length==0?double.NaN:a[^1];
        int planned=slots.Count,plannedNext=Math.Max(0,planned-1),complete=samples.Count(Complete);
        bool latencyPass=settled&&planned>=NumericQuota&&samples.Count==planned&&complete==planned&&
            enter.Length==planned&&next.Length==plannedNext&&Max(enter)<=Budget&&Max(nextTimes)<=Budget;
        Console.WriteLine(FormattableString.Invariant(
            $"PHYSICAL_STRICT_LATENCY {tab} pass={latencyPass} settled={settled} planned={planned} complete={complete} blocked={samples.Count(s=>!s.Ready)} not_attempted={samples.Count(s=>!s.Attempted)} not_committed={samples.Count(s=>!s.Committed)} not_immediate={samples.Count(s=>!s.Immediate)} not_verified={samples.Count(s=>!s.Verified)} enter_n={enter.Length}/{planned} missing_enter={planned-enter.Length} enter_p95_ms={P95(enter):F1} enter_max_ms={Max(enter):F1} next_n={next.Length}/{plannedNext} next_attempt_n={nextAttempts.Length} next_failed_attempt_n={nextAttempts.Length-next.Length} missing_next={plannedNext-next.Length} next_p95_ms={P95(nextTimes):F1} next_max_ms={Max(nextTimes):F1} text_next_n={next.Count(s=>!s.Slot.Numeric)} scroll_next_n={next.Count(s=>s.ScrollMs>0)} includes_text_scroll=true budget_ms={Budget:F0}"));

        string Label(DataGridColumn c)=>string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"<unknown>":c.SortMemberPath;
        string Join(IEnumerable<string> names)=>string.Join('|',names.DefaultIfEmpty("-"));
        var plannedFields=slots.Select(s=>s.Field).ToHashSet(StringComparer.Ordinal);
        var covered=samples.GroupBy(s=>s.Slot.Field)
            .Where(g=>g.Count()==slots.Count(s=>s.Field==g.Key)&&g.All(Complete)).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        var uncovered=visible.Where(c=>c.Field is null||visible.Count(other=>other.Field==c.Field)!=1||!covered.Contains(c.Field))
            .Select(c=>Label(c.Column)+":"+(c.Field is null?"unmapped":
                visible.Count(other=>other.Field==c.Field)!=1?"ambiguous":
                !plannedFields.Contains(c.Field)?"unplanned":"incomplete")).ToArray();
        bool visibleCoverage=visible.Length>0&&uncovered.Length==0;
        Console.WriteLine($"PHYSICAL_STRICT_COVERAGE {tab} visible_complete={visibleCoverage} planned_fields={Join(plannedFields.Order())} verified_fields={Join(covered.Order())} uncovered_visible={Join(uncovered)} hidden_candidates_unverified={Join(hidden.Select(Label))} scope=visible_single_root_cells conditional_non_root_unverified=true");
        return latencyPass&&visibleCoverage;
    }

    private static bool Result(string tab,List<Sample> samples,bool settled,bool financialRoots=false,int queues=0,int extraText=0)
    {
        int Tot(Func<Sample,bool> test)=>samples.Count(test);
        var numeric=samples.Where(s=>s.Slot.Numeric).ToArray();
        var ready=numeric.Where(s=>s.Ready&&s.VisibleAtInput).Select(s=>s.QueueMs+s.InputMs).Order().ToArray();
        var transitions=numeric.Where(s=>s.InitiallyVisible&&s.Ready&&!double.IsNaN(s.NextMs)).Select(s=>s.NextMs).Order().ToArray();
        var scroll=samples.Where(s=>s.ScrollMs>0).Select(s=>s.ScrollMs).Order().ToArray();
        double P95(double[] a)=>a.Length==0?double.NaN:a[(int)Math.Ceiling(a.Length*.95)-1];
        bool pass=settled && numeric.Length==NumericQuota && numeric.All(s=>s.Attempted&&s.Fast&&s.Immediate&&s.Verified) &&
            samples.Count==NumericQuota+(financialRoots?0:TextQuota+extraText) &&
            (financialRoots?queues==1&&numeric.All(s=>s.FinancialLane&&s.FinancialMoney&&s.FinancialReceipt):
                samples.Where(s=>!s.Slot.Numeric).All(s=>s.Attempted&&s.Ready&&s.Committed&&s.Immediate&&s.Verified));
        Console.WriteLine($"PHYSICAL_RESULT {tab} pass={pass} settled={settled} financial_roots={financialRoots} planned={NumericQuota+(financialRoots?0:TextQuota+extraText)} "+
            $"financial_reserved={numeric.Count(s=>s.FinancialLane)} financial_money={numeric.Count(s=>s.FinancialMoney)} financial_receipts={numeric.Count(s=>s.FinancialReceipt)} queues={queues} "+
            $"attempted={Tot(s=>s.Attempted)} editor_ready={Tot(s=>s.Ready)} commit_attempted={Tot(s=>s.CommitAttempted)} "+
            $"committed={Tot(s=>s.Committed)} verified={Tot(s=>s.Verified)} "+
            $"numeric_attempted={numeric.Count(s=>s.Attempted)}/{NumericQuota} numeric_editor_ready={numeric.Count(s=>s.Ready&&s.VisibleAtInput)}/{NumericQuota} "+
            $"numeric_committed={numeric.Count(s=>s.Committed)}/{NumericQuota} numeric_visible_fast={numeric.Count(s=>s.Fast)}/{NumericQuota} "+
            $"visible_response_p95_ms={P95(ready):F1} visible_next_p95_ms={P95(transitions):F1} scroll_count={scroll.Length} scroll_p95_ms={P95(scroll):F1} budget_ms={Budget}");
        return pass;
    }
}
