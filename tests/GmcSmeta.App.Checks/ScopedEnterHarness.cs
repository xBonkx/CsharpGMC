using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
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

// A real WPF page and ordinary production FIFO. Replace only the SQL execute delegate:
// while command A is held, tests can drive routed Enter, open B and observe both receipts.
internal sealed class ScopedEnterHarness : IDisposable
{
    internal EstimateView Page { get; }
    internal Window Window { get; }
    internal SqlWriteFeedCursor Cursor { get; } = new(Guid.NewGuid(),19,1,7);
    internal string Nonce { get; } = Guid.NewGuid().ToString("N");
    internal Guid Session => (Guid)Get("_scopedSession")!;
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    internal void Set(string key,object? value) => typeof(EstimateView).GetField(key,Private)!.SetValue(Page,value);
    internal object? Get(string key) => typeof(EstimateView).GetField(key,Private)!.GetValue(Page);
    private readonly ConcurrentQueue<SqlWritePreparedCommand> submitted=new();
    private readonly ConcurrentQueue<(SqlWritePreparedCommand Command,TaskCompletionSource<SqlWriteExecutionResult> Done)> pending=new();
    internal SqlWritePreparedCommand[] Submitted => submitted.ToArray();
    private readonly string? oldProfile=EstimateUiSettings.CheckProfileDirectory;
    private readonly string profile=Path.Combine(Path.GetTempPath(),"gmc-enter-"+Guid.NewGuid().ToString("N"));
    private readonly SynchronizationContext? previous=SynchronizationContext.Current;
    private readonly SqlConnection connection;
    private readonly ContractCellSaveQueue fifo;
    private readonly Dictionary<CancellationTokenSource,Task> readers=new();

    internal ScopedEnterHarness(EstimateDocument doc,DocRow? metadata=null)
    {
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory=profile;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        // The owned SQL transport refuses master before Opening. Even an unintended
        // legacy call cannot reach a real instance: this fresh local pipe doesn't exist.
        var cs=@"Data Source=np:\\.\pipe\gmc-no-db-"+Nonce+";Initial Catalog=master;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0";
        connection=new(cs);
        Page=new EstimateView(connection,metadata??new DocRow(doc.ContractId,14,"kp","КП",doc.Title,"","","",false,0,0,0,0)
            {LegalIdentity=new(null,false,"","",null,"")},cs);
        Window=new Window{Content=Page,Width=1250,Height=820,Left=-10000,Top=-10000,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual};
        Window.Show(); Window.UpdateLayout();
        Wait(()=>Get("_refreshing") is false && Get("_reloadCancellation") is null,"closed offline opener");
        Set("_serverConflict",false); Set("_saveError",null);
        Set("_estimate",doc); Set("_rows",doc.Rows.Select(r=>new EditableEstimateRow(r)).ToList());
        Set("_serverRevision","enter-test"); Set("_publishedEstimateRevision","enter-test");
        Set("_scopedReadNonce",Nonce); Set("_scopedCursor",Cursor); Set("_scopedFeedCursor",Cursor);
        Set("_scopedFeedKinds",new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlSchema32NoteCommand.CommandKind});
        fifo=new(new SqlWriteQueueMode(Session,Cursor.ProtocolEpoch,cmd=>{
            var done=new TaskCompletionSource<SqlWriteExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Enqueue((cmd,done)); submitted.Enqueue(cmd); return done.Task;
        }));
        Set("_scopedQueue",fifo);
        ((DataGrid)Page.FindName("EstimateGrid")).ItemsSource=(List<EditableEstimateRow>)Get("_rows")!;
        Window.UpdateLayout();
    }

    internal static void Wait(Func<bool> done,string operation) => Program.PumpUntil(done,operation);

    internal void WaitMountedCostGrid(DataGrid grid)
    {
        if(Get("_estimate") is not null)throw new Exception("A real document must not be published during fixture mounting.");
        Window.UpdateLayout();
        Wait(()=>grid.IsLoaded && grid.IsVisible && ReferenceEquals(System.Windows.Window.GetWindow(grid),Window),"actual cost-tab Loaded");
        if(Get("_estimate") is not null)throw new Exception("Fixture mount unexpectedly published a document.");
    }
    // Do not pump the dispatcher after accepting B: the local money worker
    // has not yet published its canonical image, and SQL A is deliberately held.
    internal void ReturnBeforeLocal(RadioButton radio,FrameworkElement panel,Func<bool> firstExact,bool estimateWorker=true)
    {
        if(Get("_acceptedCellTab") is not {} tab ||
            tab.GetType().GetField("Image",BindingFlags.Instance|BindingFlags.NonPublic) is not {} image || image.GetValue(tab) is not null ||
            estimateWorker && Get("_cellMoneyWaiting") is not true || Submitted.Length!=1)
            throw new InvalidOperationException("Expected a real accepted pair before local calculation");
        radio.IsChecked=true;
        if(!panel.IsVisible || !firstExact() || Submitted.Length!=1)
            throw new InvalidOperationException("Tab switch waited for local work/SQL or fabricated incomplete money");
    }

    internal void DiscardGridDraftAndSwitch(DataGrid grid, string radio, string mode, Func<bool> pendingPaint, bool preview)
    {
        var burst=Get("_scopedCellBurst"); var first=Submitted.Single();
        if (GridEditInteraction.EditingCellContent(grid) is null || burst is null || !pendingPaint())
            throw new Exception("Expected real unsubmitted editor after one admitted command.");
        var tab=(RadioButton)Page.FindName(radio);
        var sourceMode=(string?)Get("_visibleEstimateMode");
        var sourceName=sourceMode switch
        {
            "estimate"=>"EstimateModeTab", "materials"=>"MaterialsModeTab",
            "summary"=>"SummaryModeTab", "totals"=>"TotalsModeTab", _=>throw new Exception("Unexpected source mode.")
        };
        var sourceRadio=(RadioButton)Page.FindName(sourceName);
        if(sourceRadio.IsChecked!=true || tab.IsChecked!=false)
            throw new Exception("Fixture must mount the actual source radio before switching to an unchecked target.");
        bool diagnosing=Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK")=="1";
        var source=grid.ItemsSource;
        var cell=grid.CurrentCell;
        var phases=new List<string>();
        var editView=(System.ComponentModel.IEditableCollectionView)grid.Items;
        var rowOwner=editView.CurrentEditItem;
        const BindingFlags privateInstance=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Prop(string name) => typeof(EstimateView).GetProperty(name,privateInstance)!.GetValue(Page);
        bool Blocked() => (bool)typeof(EstimateView).GetMethod("HasPendingTabWrite",privateInstance)!.Invoke(Page,[tab])!;
        void Diagnostic(string phase,bool? handled=null)
        {
            if(!diagnosing)return;
            if(grid.Name=="SummaryGrid") DiagnoseSummaryDraftOwner(phase,burst);
            string Radios()=>string.Join(",",new[]{"EstimateModeTab","MaterialsModeTab","SummaryModeTab","TotalsModeTab"}
                .Select(name=>$"{name}={((RadioButton)Page.FindName(name)).IsChecked}"));
            Console.WriteLine($"TAB_DRAFT {grid.Name}/{phase}: checked={tab.IsChecked}; handled={handled}; mode={Get("_visibleEstimateMode")}; radios={Radios()}; blocked={Blocked()}; currentAccepted={Prop("CurrentAcceptedCellTab") is not null}; navigable={Prop("NavigableCellTab") is not null}; barrier={Prop("HasScopedCloseBarrier")}; saving={Get("_costTabSavingMode")}; editor={GridEditInteraction.EditingCellContent(grid) is not null}; rowEdit={editView.IsEditingItem}; sameRowOwner={ReferenceEquals(rowOwner,editView.CurrentEditItem)}; source={ReferenceEquals(source,grid.ItemsSource)}; sameCell={cell.Equals(grid.CurrentCell)}; focus={grid.IsKeyboardFocusWithin}; burst={ReferenceEquals(burst,Get("_scopedCellBurst"))}; submitted={Submitted.Length}; paint={pendingPaint()}; events={string.Join(";",phases)}");
        }
        EventHandler<DataGridCellEditEndingEventArgs> cellEnding=(_,e)=>phases.Add($"CellEnd/{e.EditAction}/Cancel={e.Cancel}");
        EventHandler<DataGridRowEditEndingEventArgs> rowEnding=(_,e)=>phases.Add($"RowEnd/{e.EditAction}/Cancel={e.Cancel}");
        RoutedEventHandler checkedEvent=(_,_)=>phases.Add("Checked");
        if(diagnosing)
        {
            grid.CellEditEnding+=cellEnding;
            grid.RowEditEnding+=rowEnding;
            tab.Checked+=checkedEvent;
        }
        Diagnostic("before");
        if(diagnosing && GridEditInteraction.EditingCellContent(grid) is {} actualEditor)
        {
            T? Ancestor<T>(DependencyObject child) where T:DependencyObject
            {
                for(var node=child; node is not null; node=VisualTreeHelper.GetParent(node))
                    if(node is T value)return value;
                return null;
            }
            var actualCell=Ancestor<DataGridCell>(actualEditor);
            var mounted=actualCell is null ? null : Ancestor<DataGridRow>(actualCell);
            var generated=mounted is null ? null : grid.ItemContainerGenerator.ItemFromContainer(mounted);
            var exact=typeof(GridEditInteraction).GetMethod("EditingCellContent",BindingFlags.Static|BindingFlags.NonPublic,
                null,[typeof(DataGrid),typeof(DataGridRow),typeof(DataGridCell)],null)!.Invoke(null,[grid,mounted,actualCell]);
            Console.WriteLine($"TAB_DRAFT_MOUNT {grid.Name}: loaded={grid.IsLoaded}; visible={grid.IsVisible}; itemsIdentity={ReferenceEquals(grid.Items,editView)}; adding={editView.IsAddingNew}; sameEditOwner={ReferenceEquals(rowOwner,editView.CurrentEditItem)}; cellFound={actualCell is not null}; rowFound={mounted is not null}; rowItem={ReferenceEquals(mounted?.Item,cell.Item)}; generatorItem={ReferenceEquals(generated,cell.Item)}; generatorUnset={ReferenceEquals(generated,DependencyProperty.UnsetValue)}; generatorContainer={ReferenceEquals(grid.ItemContainerGenerator.ContainerFromItem(cell.Item),mounted)}; controlOwner={mounted is not null && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(mounted),grid)}; gridAncestor={actualCell is not null && ReferenceEquals(Ancestor<DataGrid>(actualCell),grid)}; column={ReferenceEquals(actualCell?.Column,cell.Column)}; dataContext={ReferenceEquals(actualCell?.DataContext,cell.Item)}; mountedExact={ReferenceEquals(exact,actualEditor)}");
        }
        using var observation=diagnosing ? GridEditInteraction.ObserveInputPhases(grid,(phase,_)=>phases.Add(phase)) : null;
        try
        {
        if(preview)
        {
            var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {
                RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent, Source=tab
            };
            tab.RaiseEvent(args);
            Diagnostic("after-preview",args.Handled);
            if(args.Handled || GridEditInteraction.EditingCellContent(grid) is not null)
                throw new Exception("Preview focus did not discard only the draft before WPF LostFocus.");
        }
        tab.IsChecked=true;
        Diagnostic("after-checked");
        if((string?)Get("_visibleEstimateMode")!=mode || GridEditInteraction.EditingCellContent(grid) is not null ||
            Submitted.Length!=1 || !ReferenceEquals(burst,Get("_scopedCellBurst")) || !ReferenceEquals(first,Submitted[0]) || !pendingPaint())
            throw new Exception("Tab switch submitted the draft, pinned navigation or damaged the accepted prefix.");
        // The cold target need not admit a fresh editor. Return through the
        // actual original radio while the original command remains held, then
        // test its original strict owned-input readback. No view is rebound.
        if(sourceRadio.IsChecked!=false || tab.IsChecked!=true)
            throw new Exception("Cold target did not become the real selected radio.");
        sourceRadio.IsChecked=true;
        Diagnostic("after-return");
        if((string?)Get("_visibleEstimateMode")!=sourceMode || sourceRadio.IsChecked!=true || tab.IsChecked!=false ||
            !grid.IsVisible || !ReferenceEquals(source,grid.ItemsSource) || GridEditInteraction.EditingCellContent(grid) is not null ||
            GridEditInteraction.HasPendingEdit(grid) || Submitted.Length!=1 || !ReferenceEquals(burst,Get("_scopedCellBurst")) ||
            !ReferenceEquals(first,Submitted[0]) || !pendingPaint())
            throw new Exception("Returning to the source retained a draft, moved its owner or damaged the accepted prefix.");
        }
        finally
        {
            if(diagnosing)
            {
                grid.CellEditEnding-=cellEnding;
                grid.RowEditEnding-=rowEnding;
                tab.Checked-=checkedEvent;
            }
        }
        if(sourceMode=="summary") VerifyReturnedSummaryReader(first,acknowledged:false);
        AckNext();
        _=HoldConfirmedReadback(first);
        if(Submitted.Length!=1 || Get("_saveAwaitingReadback") is not true)
            throw new Exception("Discarding draft lost the original command's required receipt readback.");
        if(sourceMode=="summary") VerifyReturnedSummaryReader(first,acknowledged:true);
    }

    private void VerifyReturnedSummaryReader(SqlWritePreparedCommand first,bool acknowledged)
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var burst=Get("_scopedCellBurst")!;
        var oldOwner=(Func<bool>?)burst.GetType().GetProperty("CostTabOwner",members)!.GetValue(burst);
        var readerOwner=(Func<bool>?)burst.GetType().GetProperty("CostTabReadOwner",members)!.GetValue(burst);
        if(oldOwner is null || oldOwner() || readerOwner is null || readerOwner()!=acknowledged)
            throw new Exception("Summary reader re-admission revived a retired write owner, admitted before ACK or missed the exact return.");
        if(!acknowledged)return;
        var lease=Get("_inputReadback") ?? throw new Exception("Summary exact reader has no lease.");
        var cancellation=Get("_reloadCancellation");
        void Refuse(string label)
        {
            if(readerOwner())throw new Exception("Summary read owner accepted " + label);
        }
        void RetireField(string name,object value)
        {
            var previous=Get(name);
            Set(name,value);
            try{Refuse(name);}
            finally{Set(name,previous);}
        }
        var doc=(EstimateDocument)Get("_estimate")!;
        RetireField("_estimate",doc with {Locked=true});
        RetireField("_scopedReadNonce",Guid.NewGuid().ToString("N"));
        var cursor=(SqlWriteFeedCursor)Get("_scopedCursor")!;
        RetireField("_scopedCursor",new SqlWriteFeedCursor(cursor.ProtocolEpoch,cursor.Version,cursor.TrackingStartVersion,cursor.JournalTableObjectId));
        var data=(CostSummaryData)Get("_costSummaryData")!;
        RetireField("_costSummaryData",data with {});
        RetireField("_serverConflict",true);
        var tab=Get("_acceptedCellTab")!;
        var originField=tab.GetType().GetField("SummaryOriginReturn",members)!;
        var origin=originField.GetValue(tab);
        originField.SetValue(tab,null);
        try{Refuse("retired Summary origin");}
        finally{originField.SetValue(tab,origin);}
        var receipts=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)Get("_scopedCellReadbacks")!;
        var own=receipts.Single();
        if(!ReferenceEquals(own.Value.Adapter,first.Adapter) || own.Value.Receipt.OperationId!=first.Intent.OperationId ||
            own.Value.Receipt.RequestFingerprint!=first.Intent.RequestFingerprint)
            throw new Exception("Summary read owner has no exact own receipt.");
        receipts.Remove(own.Key);
        try{Refuse("missing receipt");}
        finally{receipts.Add(own.Key,own.Value);}
        if(!readerOwner() || oldOwner() || Submitted.Length!=1 || !ReferenceEquals(first,Submitted[0]) ||
            !ReferenceEquals(lease,Get("_inputReadback")) || !ReferenceEquals(cancellation,Get("_reloadCancellation")) ||
            !ReferenceEquals(own.Value.Receipt,receipts.Single().Value.Receipt))
            throw new Exception("Summary negative probes replaced its owner, receipt, lease or command.");
        Console.WriteLine("Summary qty exact returned reader: original writer retired, pre-ACK denied, locked/foreign/cursor/data/conflict/origin/receipt refusals PASS.");
    }

    private void DiagnoseSummaryDraftOwner(string phase,object? burst)
    {
        if(burst is null)return;
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        object? Member(object owner,string name)=>owner.GetType().GetField(name,members)?.GetValue(owner) ??
            owner.GetType().GetProperty(name,members)?.GetValue(owner);
        object? FindCapturedEdit(object? closure,int depth=0)
        {
            if(closure is null || depth>3)return null;
            if(closure.GetType().Name=="ScopedSummaryInlineEdit")return closure;
            if(!closure.GetType().Name.Contains("DisplayClass",StringComparison.Ordinal))return null;
            foreach(var field in closure.GetType().GetFields(members))
                if(FindCapturedEdit(field.GetValue(closure),depth+1) is {} edit)return edit;
            return null;
        }
        var owner=Member(burst,"CostTabOwner") as Func<bool>;
        var tab=Get("_acceptedCellTab");
        var origin=tab is null ? null : Member(tab,"SummaryOriginReturn") as Func<bool>;
        if(FindCapturedEdit(owner?.Target) is not {} captured)
        {
            Console.WriteLine($"TAB_DRAFT_SUMMARY_OWNER {phase}: closureMissing=true; owner={owner is not null}; feed={Get("_scopedEstimatePollTimer") is not null}; origin={origin is not null}");
            return;
        }
        var row=Member(captured,"Row"); var column=Member(captured,"Column");
        var publication=typeof(EstimateView).GetMethod("ScopedSummaryInlinePublicationCurrent",members)!.Invoke(Page,[captured,row,column]);
        var admission=typeof(EstimateView).GetMethod("ScopedSummaryInlineAdmissionCurrent",members)!.Invoke(Page,[captured]);
        var inlineText=typeof(EstimateView).GetMethod("SummaryInlineText",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[row,Member(captured,"Field")]);
        Console.WriteLine($"TAB_DRAFT_SUMMARY_OWNER {phase}: load={Member(captured,"LoadVersion")}/{Get("_summaryLoadVersion")}; visit={Member(captured,"Visit")}/{Get("_summaryFeedVisit")}; publication={publication}; admission={admission}; originalText={Equals(Member(captured,"OriginalText"),inlineText)}; native={ReferenceEquals(Member(captured,"NumericOriginals"),Get("_scopedSummaryNumbers"))}; data={ReferenceEquals(Member(captured,"Data"),Get("_costSummaryData"))}; ownerCursor={ReferenceEquals(Member(captured,"Owner"),Get("_scopedCursor"))}; summaryCursor={ReferenceEquals(Member(captured,"Cursor"),Get("_scopedSummaryCursor"))}; observed={ReferenceEquals(Member(captured,"Observed"),Get("_summaryFeedObserved"))}; ownerCurrent={owner?.Invoke()}; feed={Get("_scopedEstimatePollTimer") is not null}; origin={origin is not null}; originCurrent={origin?.Invoke()}; beginMove={tab is not null && Member(tab,"BeginOwnMove") is not null}");
    }

    internal void FailWithUnsubmittedCostDraft(DataGrid grid,long? position,string field,string input,bool unknown)
    {
        if(GridEditInteraction.EditingCellContent(grid) is not {} content ||
            GridEditInteraction.FindTextEditor(content)?.Text!=input || Submitted.Length!=1)
            throw new InvalidOperationException("Expected the next unsent cost editor while first SQL is held");
        RejectNext(unknown);
        Wait(()=>Get("_scopedWritePending") is false && GridEditInteraction.EditingCellContent(grid) is null,
            "failed cost FIFO preserved and closed its actual next draft");
        var ledger=(CellEditRecoveryLedger)Get("_cellRecovery")!;
        var attempts=ledger.Snapshot().Where(e=>e.Edit.Field==field && e.Edit.Input==input &&
            (position is long id?e.Edit.PositionIds.SequenceEqual([id]):e.Edit.ContractId is >0)).ToArray();
        if(attempts.Length!=1 || attempts[0].UnknownCommit || Submitted.Length!=1 || Get("_saveAwaitingReadback") is not true)
            throw new InvalidOperationException("Unsubmitted cost draft was lost, replayed or classified as an unknown COMMIT");
        if(((List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Get("_scopedUndo")!).Count!=0)
            throw new InvalidOperationException("Refused/uncertain first SQL received fabricated Undo");
    }

    internal void AckLinkedQuantity(long catalog)
    {
        if(!pending.TryDequeue(out var held) || held.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true} writer)
            throw new InvalidOperationException("No dispatched linked quantity.");
        var intent=writer.Intent;
        var id=intent.Changes.Single(c=>c.Target.Field=="qty").Target.Id;
        var payload=writer.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(catalog,catalog)}});
        held.Done.SetResult(new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,
            intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=payload}));
    }

    internal void AckIdentityText(SqlEstimateIdentityOriginal source,long id,string field,long beforeCatalog,long afterCatalog)
    {
        if(!pending.TryDequeue(out var held) || held.Command.Adapter is not SqlEstimateIdentityCommand writer ||
            !writer.MatchesOrdinaryTextQueueOriginal(source,id,field))
            throw new InvalidOperationException("No dispatched independent linked text.");
        var intent=writer.Intent;
        var payload=writer.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(beforeCatalog,afterCatalog)}});
        held.Done.SetResult(new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,
            intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=payload}));
    }

    // Complete the actual held known-directory supplier command using its own
    // generated native identity codec. Only the transport is synthetic.
    internal void AckKnownFirstSupplier(SqlSupplierChoice choice,long procurementId)
    {
        if(!pending.TryDequeue(out var held) || held.Command.Adapter is not SqlMaterialSupplierCreateCommand {IsKnownFirstMaterialRoot:true} writer ||
            held.Command.Intent.Changes is not [var delta] || !delta.Desired.MatchesNative(choice.Id))
            throw new InvalidOperationException("No dispatched known first material supplier.");
        var intent=held.Command.Intent;
        var payload=writer.EncodeProof(intent,new(procurementId,new DateTime(2026,1,1),"test",
            new SqlServerSuppliers.Identity(choice.Id,choice.Name)));
        held.Done.SetResult(new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,
            intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=payload}));
    }

    internal void AckNext() => Finish(true,false);
    internal void RejectNext(bool unknown=false,bool isolated=false) => Finish(false,unknown,isolated);
    private void Finish(bool ack,bool unknown,bool isolated=false)
    {
        if(!pending.TryDequeue(out var held)) throw new InvalidOperationException("No dispatched SQL command to finish");
        var intent=held.Command.Intent;
        if(isolated)
        {
            var delta=intent.Changes.Single(d=>d.Target.Field is "qty" or "price");
            held.Done.SetResult(new(SqlWriteExecutionState.Rejected,
                conflict:new SqlWriteConflict(delta.Target,delta.Expected,SqlWriteValue.From(99d),delta.Desired,true)));
            return;
        }
        held.Done.SetResult(ack?new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,
            intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))) :
            new(unknown?SqlWriteExecutionState.Unconfirmed:SqlWriteExecutionState.Rejected,errorType:"HeldTest"));
    }

    internal void FinishCrossTab(int expected,bool unknown,bool rejectMiddle,bool isolated=false)
    {
        void Check(bool ok,string detail) { if(!ok) throw new InvalidOperationException(detail); }
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Get("_scopedUndo")!;
        if(unknown)
        {
            RejectNext(unknown:!rejectMiddle && !isolated,isolated:isolated); Wait(()=>Get("_scopedWritePending") is false,"cross-tab failure collected");
            Check(Submitted.Length==expected && Get("_serverConflict") is true && history.Select(e=>e.Command.Intent.OperationId).SequenceEqual(Submitted.Take(expected-1).Select(c=>c.Intent.OperationId)),
                "Rejected/unknown step gained Undo, was retried, or dispatched its tail");
        }
        else
        {
            AckNext();
            // Observe the actual collector before the queued background reload begins.
            var watch=System.Diagnostics.Stopwatch.StartNew(); var frame=new DispatcherFrame();
            void Poll()
            {
                if(Get("_scopedWritePending") is false || watch.Elapsed>TimeSpan.FromSeconds(5)) frame.Continue=false;
                else Page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll);
            }
            Page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll); Dispatcher.PushFrame(frame);
            Check(Get("_saveAwaitingReadback") is true && Get("_scopedCellReadbacks") is System.Collections.IDictionary proofs && proofs.Count==expected &&
                history.Select(e=>e.Command.Intent.OperationId).SequenceEqual(Submitted.Select(c=>c.Intent.OperationId)),
                "Exact native receipts, own Undo stack and mandatory reconciliation must all remain in FIFO order");
            var step=history[^1]; var number=(SqlPurchasePriceKeyCommand)step.Command.Adapter;
            Check(number.CreateInverse(Session,step.Result,Guid.NewGuid()).Intent.Changes.SequenceEqual(
                step.Result.Receipt!.Changes.Select(d=>new SqlWriteChange(d.Target,d.After,d.Before))),
                "Own Undo must restore precisely the tail cell native preimage");
            bool refused=false;
            try { number.CreateInverse(Guid.NewGuid(),step.Result,Guid.NewGuid()); }
            catch(InvalidOperationException) { refused=true; }
            Check(refused,"Foreign session acquired local Undo");
        }
    }

    internal void CheckOpposingPairTailReadback()
    {
        var proof=typeof(EstimateView).GetMethod("CaptureCellReadback",Private)!.Invoke(Page,null);
        if(proof is null || proof.GetType().GetProperty("Journal",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?
                .GetValue(proof) is not IEnumerable<SqlWriteReceipt> journal ||
            !journal.Select(r=>r.OperationId).SequenceEqual(Submitted.Select(w=>w.Intent.OperationId)))
            throw new InvalidOperationException("Opposing pair and disjoint tail lost their exact native FIFO readback");
    }

    // Call directly after the last AckNext, before pumping at Background priority.
    // The real collector publishes the ACK. Stop immediately afterwards, before its
    // scheduled Background refresh, then hold the exact same reader generation as Reload.
    internal CancellationTokenSource HoldConfirmedReadback(SqlWritePreparedCommand? diagnosticCommand=null)
    {
        var (read,reload)=HoldConfirmedReadback(Page,diagnosticCommand);
        readers.Add(read,reload);
        return read;
    }

    // Reach the exact frozen receipt boundary before queued Background refresh.
    // Not all valid terminal readers authorize a new editor to supersede them.
    internal static void AwaitSettledReceiptFence(EstimateView page)
    {
        object? Get(string name)=>typeof(EstimateView).GetField(name,Private)!.GetValue(page);
        var stop=System.Diagnostics.Stopwatch.StartNew();
        var frame=new DispatcherFrame();
        void Poll()
        {
            if(Get("_saveAwaitingReadback") is true && Get("_scopedWritePending") is false ||
                stop.Elapsed>TimeSpan.FromSeconds(5)) frame.Continue=false;
            else page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll);
        }
        page.Dispatcher.BeginInvoke(DispatcherPriority.Input,(Action)Poll);
        Dispatcher.PushFrame(frame);
        if(Get("_saveAwaitingReadback") is not true || Get("_scopedWritePending") is not false ||
            Get("_refreshing") is true || Get("_reloadCancellation") is not null)
            throw new Exception("Own confirmed readback could not be held before publication");
        ((EstimateRefreshScheduler)Get("_reloadTimer")!).Stop();
    }

    internal static (CancellationTokenSource Read,Task Reload) HoldConfirmedReadback(EstimateView page,SqlWritePreparedCommand? diagnosticCommand=null)
    {
        AwaitSettledReceiptFence(page);
        object? Get(string name)=>typeof(EstimateView).GetField(name,Private)!.GetValue(page);
        if(diagnosticCommand is {} expected && Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK")=="1" && Get("_scopedCellBurst") is {} burst)
        {
            var held=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)Get("_scopedCellReadbacks")!;
            bool Own(SqlWriteReceipt receipt)=>receipt.OperationId==expected.Intent.OperationId &&
                receipt.ClientSessionId==expected.Intent.ClientSessionId && receipt.RequestFingerprint==expected.Intent.RequestFingerprint &&
                receipt.Changes.SequenceEqual(expected.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            var ledgerExact=held.Values.Any(v=>ReferenceEquals(v.Adapter,expected.Adapter) && Own(v.Receipt));
            var frozen=typeof(EstimateView).GetMethod("CaptureCellReadback",Private)!.Invoke(page,null);
            string? mode=(string?)Get("_visibleEstimateMode");
            var burstCurrent=typeof(EstimateView).GetMethod("ScopedCellBurstCurrent",Private)!.Invoke(page,[burst,mode=="estimate" ? null : mode,true,false,null]);
            object? Member(string name)=>burst.GetType().GetField(name,Private)?.GetValue(burst) ?? burst.GetType().GetProperty(name,Private)?.GetValue(burst);
            Console.WriteLine($"TAB_DRAFT_FENCE mode={mode}; ledgerExact={ledgerExact}; receiptCount={held.Count}; captured={frozen is not null}; scopedBurstCurrentForMode={burstCurrent}; primaryOwner={Member("CostTabOwner") is not null}; readOwner={Member("CostTabReadOwner") is not null}; cellBarrier={Get("_saveAwaitingReadback") is true}; published={Equals(Get("_publishedEstimateRevision"),Get("_serverRevision"))}");
        }
        bool atSnapshot=false;
        Task Pause(CancellationToken token)
        {
            atSnapshot=true;
            return Task.Delay(Timeout.Infinite,token);
        }
        // Drive the real private reload (including its semaphore, frozen receipt map,
        // generation, prepublication checks and finally). The hook only delays before
        // SQL opens; it cannot fabricate either data or an ACK.
        var reload=(Task)typeof(EstimateView).GetMethod("ReloadDocumentAsync",Private)!.Invoke(page,
            [false,false,null,CancellationToken.None,(Func<CancellationToken,Task>)Pause])!;
        Wait(()=>atSnapshot || reload.IsCompleted,"real reload reached its frozen snapshot");
        if(reload.IsCompleted) reload.GetAwaiter().GetResult();
        if(Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK")=="1")
        {
            var held=(Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>)Get("_scopedCellReadbacks")!;
            Console.WriteLine($"TAB_DRAFT_READBACK snapshot={atSnapshot}; reloadCompleted={reload.IsCompleted}; inputLease={Get("_inputReadback") is not null}; reloadToken={Get("_reloadCancellation") is CancellationTokenSource}; receipts={held.Count}; epochKnown={Get("_scopedCellReadbackEpoch") is Guid}; pending={Get("_scopedWritePending")}; awaiting={Get("_saveAwaitingReadback")}; receiptChanges={string.Join(",",held.Values.Select(v=>v.Receipt.Changes.Count))}");
        }
        if(!atSnapshot || Get("_inputReadback") is null || Get("_reloadCancellation") is not CancellationTokenSource read)
            throw new Exception("Retained receipts did not authorize this reader");
        return (read,reload);
    }

    internal void FinishObsoleteRead(CancellationTokenSource read)
    {
        if(!read.IsCancellationRequested || ReferenceEquals(Get("_reloadCancellation"),read) || !readers.Remove(read,out var reload))
            throw new Exception("Superseded reader is still entitled to publish");
        Wait(()=>reload.IsCompleted,"superseded reload relinquished its native worker and semaphore");
        reload.GetAwaiter().GetResult();
    }

    // Begin with a freshly published native original and a rounded row DTO.
    // The following Enter must distinguish an untouched cell from intentionally shortening it.
    internal void CheckCostLiteral(DataGrid grid,object row,DataGridColumn column,string cursorField,string field,string shown,double desired)
    {
        double raw=field=="qty" ? 2.67543249d : 2.67500049d;
        string literal=raw.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
        TextBox Open()
        {
            var editor=Begin(grid,row,column);
            if(editor?.Text!=literal) throw new Exception($"Missing fresh SQL literal in {grid.Name}: {editor?.Text}");
            return editor;
        }
        if(NumberText.Parse(shown)!=(decimal)desired || desired==raw) throw new Exception("Test requires a precision-losing display");
        Open(); Enter(grid);
        var second=Open(); second.Text=literal.Replace('.',',')+"0"; Enter(grid);
        var stale=Open(); stale.Text=shown;
        Set(cursorField, new SqlWriteFeedCursor(Guid.NewGuid(),19,1,7));
        try
        {
            if(grid.CommitEdit(DataGridEditingUnit.Cell,true)) throw new Exception("Replaced owner accepted an obsolete numeric editor");
            grid.CancelEdit(DataGridEditingUnit.Cell); grid.CancelEdit(DataGridEditingUnit.Row);
        }
        finally { Set(cursorField,Cursor); }
        if(Submitted.Length!=0) throw new Exception("Unchanged or retired editor wrote a SQL command");
        var next=Open(); next.Text=shown; Enter(grid);
        Wait(()=>Submitted.Length==1,$"{grid.Name} intentionally shortens {field}");
        var cmd=Submitted.Single();
        var c=cmd.Intent.Changes.Single(d=>d.Target.Field==field);
        if(c.Target.Id!=1 || !c.Expected.MatchesNative(raw) || !c.Desired.MatchesNative(desired) ||
            cmd.Intent.ProtocolEpoch!=Cursor.ProtocolEpoch || cmd.Intent.ClientSessionId!=Session)
            throw new Exception("Wrong native before/desired pair or editor owner");
        AckNext();
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Get("_scopedUndo")!;
        Wait(()=>history.Count==1,"native numeric receipt");
        var step=history.Single();
        if(step.Result.Receipt?.OperationId!=cmd.Intent.OperationId ||
            ((SqlPurchasePriceKeyCommand)step.Command.Adapter).CreateInverse(Session,step.Result,Guid.NewGuid()).Intent.Changes
                .Single(x=>x.Target==c.Target) != new SqlWriteChange(c.Target,c.Desired,c.Expected))
            throw new Exception("Own receipt cannot restore the original precision");
        Console.WriteLine($"PASS {grid.Name}: exact native {field}, unchanged Enter, retired owner, deliberate precision change and own inverse.");
    }

    // A cached container alone does not mean that a person can click it. Test
    // the actual mounted cell/content against the scroll viewport and its hit
    // test, including horizontal clipping and frozen-column occlusion.
    internal static DataGridCell? VisibleCell(DataGrid grid, object item, DataGridColumn column)
    {
        if (!grid.IsVisible || column.Visibility != Visibility.Visible ||
            grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row ||
            !ReferenceEquals(row.Item, item) || !row.IsVisible ||
            GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid)) is not { } viewport ||
            GridViewportOffsets.RowY(row, viewport, requireIntersection: true) is null ||
            column.GetCellContent(item) is not { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } content ||
            !viewport.IsAncestorOf(content) ||
            OwningCell(content) is not { IsVisible: true } cell || !ReferenceEquals(cell.Column, column) ||
            !ReferenceEquals(cell.DataContext, item) || !row.IsAncestorOf(cell)) return null;

        var hitArea = content.TransformToAncestor(viewport).TransformBounds(new Rect(content.RenderSize));
        if (!double.IsFinite(hitArea.X) || !double.IsFinite(hitArea.Y)) return null;
        hitArea.Intersect(new Rect(viewport.RenderSize));
        if (hitArea.IsEmpty || hitArea.Width <= 0 || hitArea.Height <= 0) return null;
        var point = new Point(hitArea.X + hitArea.Width / 2, hitArea.Y + hitArea.Height / 2);
        return ReferenceEquals(OwningCell(viewport.InputHitTest(point) as DependencyObject), cell)?cell:null;
    }

    private static DataGridCell? OwningCell(DependencyObject? node)
    {
        for (; node is not null; node = node switch
        {
            Visual visual => VisualTreeHelper.GetParent(visual),
            FrameworkContentElement content => content.Parent,
            ContentElement content => ContentOperations.GetParent(content),
            _ => null
        })
        {
            if (node is DataGridCell cell) return cell;
            if (node is DataGridRow or DataGrid) return null;
        }
        return null;
    }

    internal void CheckWaitingInput(DataGrid grid,object row,DataGridColumn column)
    {
        Window.Activate();
        Set("_refreshing",true);
        Set("_saveAwaitingReadback",true);
        if(Begin(grid,row,column) is not null)throw new Exception("Test requires a blocked editor.");
        var content=column.GetCellContent(row)!;
        bool Type(string text)
        {
            var input=new TextCompositionEventArgs(Keyboard.PrimaryDevice,new TextComposition(InputManager.Current,content,text))
                {RoutedEvent=TextCompositionManager.PreviewTextInputEvent};
            content.RaiseEvent(input);
            return input.Handled;
        }
        Set("_serverConflict",true);
        if(Type("9"))throw new Exception("Conflict captured stale input.");
        Set("_serverConflict",false);
        void KeyPress(Key key)
        {
            var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(content)!,Environment.TickCount,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            content.RaiseEvent(args);
            if(!args.Handled)throw new Exception("Waiting input missed "+key);
        }
        if(!Type("8"))throw new Exception("Waiting input unavailable.");
        KeyPress(Key.Escape);
        if(!Type("1") || !Type("2"))throw new Exception(grid.Name+" dropped input during readback.");
        if(Submitted.Length!=0 || GridEditInteraction.EditingCellContent(grid)!=null)
            throw new Exception("Draft bypassed admission.");
        Set("_refreshing",false);
        Set("_saveAwaitingReadback",false);
        Wait(()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))?.Text=="12",
            grid.Name+" waiting text reaches original editor");
        if(Submitted.Length!=0 || grid.CurrentCell.Column!=column || !ReferenceEquals(grid.CurrentCell.Item,row))
            throw new Exception("Draft changed target or wrote without Enter.");
        grid.CancelEdit(DataGridEditingUnit.Cell);
        grid.CancelEdit(DataGridEditingUnit.Row);
        Set("_refreshing",true);
        Set("_saveAwaitingReadback",true);
        var following=row;
        int previous=grid.Items.IndexOf(following)-1;
        if(previous<0)throw new Exception("Test requires two consecutive editable positions.");
        row=grid.Items[previous];
        if(Begin(grid,row,column) is not null)throw new Exception("Expected a second blocked editor.");
        content=column.GetCellContent(row)!;
        if(!Type("31"))throw new Exception("Missing queued input.");
        KeyPress(Key.Back);
        if(!Type("5"))throw new Exception("Missing replacement digit.");
        KeyPress(Key.Enter);
        // No dispatcher turn or ACK between Enter and the next physical character.
        if(!Type("7"))throw new Exception("Post-Enter input was dropped.");
        if(Submitted.Length!=0 || !ReferenceEquals(grid.CurrentCell.Item,row))
            throw new Exception("Submitted or advanced before the real editor accepted Enter.");
        Set("_refreshing",false);
        Set("_saveAwaitingReadback",false);
        Wait(()=>Submitted.Length==1,grid.Name+" sealed first input submitted");
        if(!Submitted.Single().Intent.Changes.Any(c=>c.Target.Field=="price" && c.Desired.Value is double value && value==35))
            throw new Exception("Wrong pending input committed. "+string.Join(",",Submitted.Single().Intent.Changes.Select(c=>$"{c.Target.Field}={c.Desired.Value} ({c.Desired.Value?.GetType().Name})")));
        if(!ReferenceEquals(grid.CurrentCell.Item,following) || grid.CurrentCell.Column!=column ||
            GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))?.Text!="7")
            throw new Exception(grid.Name+" next digit did not reach the native next editor.");
        grid.CancelEdit(DataGridEditingUnit.Cell);
        grid.CancelEdit(DataGridEditingUnit.Row);
        RejectNext();
        Wait(()=>Get("_scopedWritePending") is false,"collect rejected input");
        Console.WriteLine("PASS "+grid.Name+" conflict, Escape, draft, Backspace, Enter and single submission");
    }

    internal static TextBox? Begin(DataGrid grid,object row,DataGridColumn column,Action<string,double>? measure=null)
    {
        long mark=measure is null?0:System.Diagnostics.Stopwatch.GetTimestamp();
        void Phase(string name)
        {
            if(measure is null)return;
            var end=System.Diagnostics.Stopwatch.GetTimestamp();
            measure(name,System.Diagnostics.Stopwatch.GetElapsedTime(mark,end).TotalMilliseconds);
            mark=System.Diagnostics.Stopwatch.GetTimestamp();
        }
        // Keep the original route for existing callers. Only the diagnostic
        // path distinguishes a real visible click target from a scroll target.
        var source=grid.ItemsSource;
        bool CurrentTarget() => ReferenceEquals(grid.ItemsSource,source) &&
            ReferenceEquals(grid.CurrentCell.Item,row) && ReferenceEquals(grid.CurrentCell.Column,column);
        var visible=measure is not null && VisibleCell(grid,row,column) is not null;
        Phase(visible?"target_visible":"target_scroll");
        if(!visible)
        {
            grid.ScrollIntoView(row,column);Phase("scroll_into_view");
            grid.UpdateLayout();Phase("scroll_forced_layout");
        }
        grid.CurrentCell=new(row,column);
        if(grid.SelectionUnit==DataGridSelectionUnit.Cell)
        {grid.SelectedCells.Clear();grid.SelectedCells.Add(grid.CurrentCell);}
        else grid.SelectedItem=row;
        grid.Focus();Phase("selection_focus");
        if(measure is not null && !CurrentTarget())return null;
        var opened=grid.BeginEdit();Phase("begin_edit");if(!opened)return null;
        if(!visible)
        {
            grid.UpdateLayout();Phase("editor_layout");
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));Phase("find_editor");
            return measure is null || CurrentTarget() ? editor : null;
        }

        // Like native typing, realize just the editor template first. Do not
        // force the entire window through layout if a real editor is ready.
        TextBox? FindCurrentEditor()
        {
            if(!CurrentTarget() || GridEditInteraction.EditingCellContent(grid) is not { } content) return null;
            if(content is ContentPresenter presenter) presenter.ApplyTemplate();
            return CurrentTarget() && ReferenceEquals(content,GridEditInteraction.EditingCellContent(grid))
                ? GridEditInteraction.FindTextEditor(content) : null;
        }
        var current=FindCurrentEditor();Phase("find_editor");
        if(current is { IsVisible:true, IsEnabled:true, IsReadOnly:false }) return current;
        if(!CurrentTarget()) return null;
        grid.UpdateLayout();Phase("editor_layout");
        current=FindCurrentEditor();Phase("find_editor_after_layout");
        return current is { IsVisible:true, IsEnabled:true, IsReadOnly:false } ? current : null;
    }
    internal static void Enter(DataGrid grid,Action<string,double>? measure=null)
    {
        long phase=measure is null?0:Stopwatch.GetTimestamp();
        void Phase(string name)
        {
            if(measure is null)return;
            long now=Stopwatch.GetTimestamp();
            measure(name,Stopwatch.GetElapsedTime(phase,now).TotalMilliseconds);
            phase=Stopwatch.GetTimestamp();
        }
        var box=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))
            ?? throw new Exception("Enter requires a real editor");
        var source=PresentationSource.FromVisual(box)??throw new Exception("Editor is not on screen");
        var args=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.PreviewKeyDownEvent};
        Phase("locate_editor");
        box.RaiseEvent(args);
        Phase("preview_key");
        if(!args.Handled) {args.RoutedEvent=Keyboard.KeyDownEvent;box.RaiseEvent(args);Phase("bubble_key");}
    }

    internal static SqlScopedNumericCell Number(SqlWriteFeedCursor c,long contract,long obj,EstimateRow r,string field,double? value,bool noCatalog=false,string form="")
    {
        using var table=new DataTable();
        object[] cells=[c.ProtocolEpoch,(long)r.SystemId,obj,r.Name,r.Unit,(long)r.Id+100,"","КП","Раздел",form];
        foreach(var cell in cells) table.Columns.Add("c"+table.Columns.Count,cell.GetType());
        if(noCatalog) cells[5]=DBNull.Value;
        table.Rows.Add(cells);
        using var reader=table.CreateDataReader();reader.Read();
        var key=field switch{"qty"=>SqlPositionNumericField.Quantity,"price"=>SqlPositionNumericField.SalePrice,
            "purchase_price"=>SqlPositionNumericField.PurchasePrice,"work_price"=>SqlPositionNumericField.WorkPrice,
            "area_manual"=>SqlPositionNumericField.ManualArea,_=>throw new ArgumentOutOfRangeException(nameof(field))};
        return new(new SqlNoteWriteBaseline(reader,contract,r.Id,true),key,SqlWriteValue.From(value),SqlWriteValue.From(null));
    }

    // Called ONLY after the isolated WPF check has reported its assertions.
    // The test owns a deliberately nonexistent SQL transport and its entire
    // local ledger; do not ask for user confirmation to abandon that fixture.
    internal void FinishLinkedQuantityFixture()
    {
        Set("_detached",true);
        ((EstimateRefreshScheduler)Get("_reloadTimer")!).Stop();
        // Cancel every existing test reader before the fixture window unloads.
        foreach(var read in readers.Keys)
            if(!read.IsCancellationRequested)read.Cancel();
        if(Get("_reloadCancellation") is CancellationTokenSource active && !active.IsCancellationRequested)
            active.Cancel();
        // Release only this in-memory fake transport. This does not claim
        // human data or a real SQL transaction was committed.
        while(pending.TryDequeue(out var held))
            held.Done.TrySetResult(new(SqlWriteExecutionState.Rejected,errorType:"LinkedQtyFixtureDisposed"));
        if(Get("_cellRecovery") is CellEditRecoveryLedger ledger)ledger.Acknowledge(ledger.Snapshot());
        typeof(EstimateView).GetMethod("DetachSaveCloseGuard",Private)!.Invoke(Page,[true]);
    }

    public void Dispose()
    {
        // No real connection or user data: suppress pending test layout work and
        // unblock any controlled writer if an assertion interrupted the sequence.
        Set("_detached",true);
        foreach(var (read,reload) in readers)
        {
            if(!reload.IsCompleted) read.Cancel();
            Wait(()=>reload.IsCompleted,"offline reader cleanup");
        }
        ((EstimateRefreshScheduler)Get("_reloadTimer")!).Stop();
        Window.Content=null; Window.Close();
        while(pending.TryDequeue(out var held)) held.Done.TrySetResult(new(SqlWriteExecutionState.Unconfirmed));
        connection.Dispose(); EstimateUiSettings.CheckProfileDirectory=oldProfile;
        SynchronizationContext.SetSynchronizationContext(previous);
        if(Directory.Exists(profile)) Directory.Delete(profile,true);
    }
}
