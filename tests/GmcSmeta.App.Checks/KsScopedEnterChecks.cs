using System.Collections;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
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

namespace GmcSmeta.App.Checks;

// A real KS page, template editors, routed Enter and the production FIFO. Native
// write and read boundaries are controlled separately. No connection is opened.
internal static class KsScopedEnterChecks
{
    private const BindingFlags Fields=BindingFlags.Instance|BindingFlags.NonPublic;
    private static readonly Type Page=typeof(ActsEditorView);

    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_A1347_KS_DRAFT") == "1")
        {
            ScopedEstimateEnterChecks.RunA1347Isolated(()=>
            {
                Exercise(false,workspaceReturn:true,workspaceDraft:"grid");
                Exercise(false,workspaceReturn:true,workspaceDraft:"charge");
            });
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_KS2_WORKSPACE_RETURN_CHECK") == "1")
        {
            Exercise(false,precision:true,workspaceReturn:true);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_KS2_POPUP_CHECK") == "1")
        {
            Exercise(false,exact:true,popupOnly:true);
            return;
        }
        foreach(var superseded in new[]{false,true}) Exercise(superseded);
        Exercise(false,exact:true);
        Exercise(false,precision:true);
        Exercise(false,discardDraft:true);
        Exercise(false,unknownPrefix:true);
        Exercise(false,precision:true,workspaceReturn:true);
        Console.WriteLine("КС-2: 2500 точных строк, независимый ПНР без повторного обхода; Enter A→B при удержанном SQL, C при удержанной сверке; точный общий снимок и чужой постобраз (без БД).");
    }

    private sealed class Reader(Func<object> snapshot)
    {
        internal int Calls,Earlier;
        internal CancellationToken LastToken;
        internal readonly TaskCompletionSource Open=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal async Task<TResult> Read<TPending,TProof,TResult>(TPending pending,TProof proof,CancellationToken token)
        {
            Calls++;
            LastToken=token;
            Earlier=((Array)typeof(TProof).GetProperty("Earlier")!.GetValue(proof)!).Length;
            await Open.Task.WaitAsync(token);
            return (TResult)snapshot();
        }
    }

    private sealed class Journal
    {
        internal int Calls;
        internal readonly TaskCompletionSource<SqlWriteExecutionResult> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<SqlWriteExecutionResult> Read<TPending>(TPending pending)
        {
            Calls++;
            return Result.Task;
        }
    }

    private static object Record(Type type,params (string Name,object? Value)[] values)
    {
        var ctor=type.GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            .Single(c=>c.GetParameters().Length>1);
        var map=values.ToDictionary(v=>v.Name,v=>v.Value);
        return ctor.Invoke(ctor.GetParameters().Select(p=>map.TryGetValue(p.Name!,out var value)?value:
            p.HasDefaultValue?p.DefaultValue:p.ParameterType.IsValueType?Activator.CreateInstance(p.ParameterType):null).ToArray());
    }

    private sealed class CountedRows<T>(IReadOnlyList<T> rows) : IReadOnlyList<T>
    {
        private int enumerations;
        internal int Passes => Volatile.Read(ref enumerations);
        public int Count => rows.Count;
        public T this[int index] => rows[index];
        public IEnumerator<T> GetEnumerator() { Interlocked.Increment(ref enumerations); return rows.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void Exercise(bool superseded,bool exact=false,bool precision=false,bool discardDraft=false,bool unknownPrefix=false,
        bool workspaceReturn=false,bool popupOnly=false,string? workspaceDraft=null)
    {
        // Use the real main-document radios and the existing mounted workspace,
        // not an independently hidden ActsEditorView when testing tab return.
        var estimate=new EstimateDocument(2,"Договор","Договор","","","",0m,false,false,"",0,0,[],[],
            new(2,"main","",0,0,0,0,0,0,0)){SmrMode="sum"};
        using var shell=workspaceReturn ? new ScopedEnterHarness(estimate,
            new DocRow(2,1,"main","Договор","Договор","","MAIN","",false,0,0,0,0)
                {LegalIdentity=new(3,true,"MAIN","",null,"")}) : null;
        var workspace=workspaceReturn ? new ContractActsWorkspace() : null;
        var view=workspace?.FindName("EmbeddedEditor") as ActsEditorView ?? new ActsEditorView();
        var win=shell?.Window ?? new Window{Content=view,Width=1250,Height=820,ShowInTaskbar=false};
        var c=shell?.Cursor ?? new SqlWriteFeedCursor(Guid.NewGuid(),19,1,7); var day=new DateTime(2026,1,1);
        var snapshotCursor=c;
        SemaphoreSlim? parentReadGate=null;
        AllContractActsWindow? inertTree=null;
        void WorkspaceField(string name,object? value)=>typeof(ContractActsWorkspace).GetField(name,Fields)!.SetValue(workspace,value);
        void SelectTab(string name)
        {
            var tab=(RadioButton)shell!.Page.FindName(name);
            tab.IsChecked=true; // production Checked handler / RestorePinnedEditorTab
            win.UpdateLayout();
        }
        var scope=new SqlActChargeOriginal.Scope(c.ProtocolEpoch,1,2,3,"v","MAIN","","1",day,day,day,"sum","main",null,"",null,false);
        decimal initialPnr=workspaceDraft=="charge"?2m:0m;
        var head=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(Fields).Single()
            .Invoke([scope,10L,SqlActChargeField.Pnr,SqlWriteValue.From((double)initialPnr),true,Array.Empty<SqlWriteValue>(),null,null]);
        var nonce=shell?.Nonce ?? Guid.NewGuid().ToString("N");
        var connection=workspaceReturn
            ? $@"Data Source=(localdb)\GmcSqlConcur_{nonce[..8]};Initial Catalog=GmcSmetaPilot_SqlConcur_{nonce[..12]};Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0"
            : @"Data Source=np:\.\pipe\gmc-enter-no-db-"+nonce+";Initial Catalog=master;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0";
        var session=(Guid)Page.GetField("_scopedSession",Fields)!.GetValue(view)!;
        var held=new ConcurrentQueue<(SqlWritePreparedCommand Command,TaskCompletionSource<SqlWriteExecutionResult> Done)>();
        var fifo=new ContractCellSaveQueue(new SqlWriteQueueMode(session,c.ProtocolEpoch,cmd=>
        {
            var done=new TaskCompletionSource<SqlWriteExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            held.Enqueue((cmd,done));return done.Task;
        }));
        void Set(string key,object? value)=>Page.GetField(key,Fields)!.SetValue(view,value);
        object? Get(string key)=>Page.GetField(key,Fields)!.GetValue(view);
        void Ack(string field)
        {
            Program.PumpUntil(()=>!held.IsEmpty,"КС: FIFO dispatch");
            if(!held.TryDequeue(out var h) || !h.Command.Intent.Changes.Any(x=>x.Target.Field==field))
                throw new Exception("КС: wrong native intent/order.");
            h.Done.SetResult(new(SqlWriteExecutionState.ConfirmedApplied,new(h.Command.Intent,
                h.Command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))));
        }
        var grid=(DataGrid)view.FindName("ActGrid"); var col=grid.Columns.Single(c=>Equals(c.Header,"В этом акте"));
        (SqlServerActs.ActSheetData Sheet,SqlServerActs.ActInfo Act,SqlServerActs.ActDetails Details,
            ObservableCollection<KsRowVm> Rows,object Inputs) Data(int[] quantities,double? firstQty=null)
        {
            var positions=quantities.Select((q,i)=>new SqlServerActs.ActSheetRow(31+i,3,(i+1).ToString(),"Позиция "+i,
                "шт",10,10,0,false,"",31+i,Money.FromDouble(i==0 ? firstQty??q : q),"",10,0,0,0,false){NativeLineBits=(BitConverter.DoubleToInt64Bits(i==0 ? firstQty??q : q),
                    BitConverter.DoubleToInt64Bits(10d),0)}).ToArray();
            var sheet=new SqlServerActs.ActSheetData([new(3,"Раздел",false,0)],positions,new Dictionary<long,string>(),
                new Dictionary<long,string>(),false,""){NativeOwner=(2,10)};
            var data=new SqlServerActs.ActDetails(10,2,"1",day,day,day,false,false,0,0,0,false,"sum") with {Pnr=initialPnr};
            var sum=positions.Sum(p=>p.LineQty)*10m;
            var act=new SqlServerActs.ActInfo(10,"1",day,day,day,false,quantities.Length,sum+initialPnr,2,Materials:sum,RowsExact:exact)
                {Pnr=initialPnr};
            var plain=positions.ToDictionary(p=>p.PositionId,p=>new SqlActQuantityCommand.Original(head,
                [new(10,p.PositionId,3,SqlWriteValue.From(BitConverter.Int64BitsToDouble(p.NativeLineBits!.Value.Qty)),SqlWriteValue.From(10d),
                    SqlWriteValue.From(10d),SqlWriteValue.From(0d),"",precision ? null : 10d,precision ? null : 0d)],[]));
            var inputType=Page.GetNestedType("ScopedActInputs",BindingFlags.NonPublic)!;
            var type=inputType.GetProperty("Charges")!.PropertyType;
            var charges=(IDictionary)Activator.CreateInstance(type)!;
            charges.Add(Enum.Parse(type.GenericTypeArguments[0],"Pnr"),head);
            var inputs=Record(inputType,("Charges",charges),("Quantities",plain));
            return (sheet,act,data,new(ActsEditorView.PrepareActGridRows(sheet,data,false,default)),inputs);
        }
        var quantities=Enumerable.Repeat(1,exact?2500:4).ToArray();
        var start=Data(quantities,precision ? 2.67500049d : null);
        var source=new CountedRows<SqlServerActs.ActSheetRow>(start.Sheet.Positions);
        start.Sheet=start.Sheet with {Positions=source};
        var initial=start.Act.Materials;
        if(unknownPrefix || workspaceDraft is "grid" or "charge") quantities[0]=2;
        else if(!precision) { quantities[0]=superseded?9:2; quantities[1]=3; quantities[2]=4; }
        var after=Data(quantities,precision ? 2.675d : null);
        if(workspaceDraft=="charge" || workspaceDraft is null && !precision && !unknownPrefix)
        {
            after.Act=after.Act with {Pnr=5m,Total=after.Act.Total+5m-after.Act.Pnr};
            after.Details=after.Details with {Pnr=5m};
            var freshCharges=(IDictionary)after.Inputs.GetType().GetProperty("Charges")!.GetValue(after.Inputs)!;
            freshCharges[freshCharges.Keys.Cast<object>().Single()]=head.Advance(SqlWriteValue.From(5d));
        }
        var reader=new Reader(()=>Record(Page.GetNestedType("ActLoadSnapshot",BindingFlags.NonPublic)!,
            ("Acts",new List<SqlServerActs.ActInfo>{after.Act}),("ActId",10L),("Revision",""),("Sheet",after.Sheet),
            ("Details",after.Details),("SharedExtraIds",new HashSet<long>()),("Rules",new TagRules()),("ScopedCursor",snapshotCursor),
            ("ScopedInputs",after.Inputs),("ScopedAgreementId",3L),("ConfirmedTargetsMatch",!superseded),("PreparedRows",after.Rows)));
        var read=Page.GetField("_readActCellSnapshot",Fields)!;
        var args=read.FieldType.GenericTypeArguments;
        var closed=typeof(Reader).GetMethod(nameof(Reader.Read),Fields)!.MakeGenericMethod(args[0],args[1],args[3].GenericTypeArguments[0]);
        read.SetValue(view,closed.CreateDelegate(read.FieldType,reader));
        var journal=new Journal();
        var reconcile=Page.GetField("_reconcileScopedAct",Fields)!;
        var journalMethod=typeof(Journal).GetMethod(nameof(Journal.Read),Fields)!.MakeGenericMethod(reconcile.FieldType.GenericTypeArguments[0]);
        reconcile.SetValue(view,journalMethod.CreateDelegate(reconcile.FieldType,journal));
        try
        {
            if(workspaceReturn)
            {
                // The parent estimate's normal tab refresh is held before SQL
                // at its existing read semaphore. Fixture-shaped connection
                // only passes the production owner admission; no DB is opened.
                var gate=(SemaphoreSlim)shell!.Get("_reloadLock")!;
                if(!gate.Wait(0)) throw new Exception("КС: parent read gate is not idle.");
                parentReadGate=gate;
                shell.Set("_sqlConnectionString",connection);
                WorkspaceField("_bound",true); WorkspaceField("_ownedKs2Nonce",nonce);
                WorkspaceField("_ownedKs2LaunchCursor",c); WorkspaceField("_contractId",2);
                WorkspaceField("_connectionString",connection); WorkspaceField("_title","Договор");
                inertTree=new AllContractActsWindow(connection,2,"Договор") {CanReadOverview=()=>false};
                WorkspaceField("_allActs",inertTree); // not mounted; no overview SQL
                ((Border)shell.Page.FindName("ContractActsPanel")).Child=workspace;
                SelectTab("ContractActsTab");
                if(!workspace!.IsVisible || !ReferenceEquals(workspace.ActiveActTabEditor,view))
                    throw new Exception("КС: actual workspace radio did not open the embedded editor.");
                // WPF can arrange and even focus a newly mounted visual before
                // it raises Loaded. A real user edit must reach the loaded
                // workspace; wait for its actual event while the parent read
                // gate is held and before publishing the local act fixture.
                Program.PumpUntil(()=>workspace.IsLoaded && view.IsLoaded && grid.IsLoaded &&
                    workspace.IsVisible && view.IsVisible && ReferenceEquals(workspace.ActiveActTabEditor,view) &&
                    ReferenceEquals(Window.GetWindow(view),win),"actual embedded KS2 Loaded");
                if(gate.CurrentCount!=0 || !ReferenceEquals(typeof(ContractActsWorkspace).GetField("_allActs",Fields)!.GetValue(workspace),inertTree) ||
                    inertTree.CanReadOverview?.Invoke()!=false || Get("_scopedReadNonce") is not null)
                    throw new Exception("KS workspace fixture lost its held read gate or published an unexpected owner during mounting.");
            }
            else win.Show();
            win.Activate();
            Set("_scopedReadNonce",nonce);Set("_scopedEditable",true);Set("_contractId",2);Set("_actId",10L);
            Set("_publishedActId",10L);Set("_scopedActAgreementId",3L);Set("_scopedActFeedCursor",c);
            Set("_scopedHistoryCursor",c);Set("_scopedHistoryActId",10L);Set("_scopedQueue",fifo);
            Set("_connectionString",connection);
            if(workspaceReturn) Set("_scopedActLaunchCursor",c);
            Page.GetProperty("ScopedReadCursor",Fields)!.SetValue(view,c);
            Set("_sheet",start.Sheet);Set("_details",start.Details);Set("_scopedInputs",start.Inputs);
            if(workspaceDraft=="charge")
            {
                // A coherent full-document totals source: the act quantity
                // starts at 1 of 10 for each 10-ruble row; contract PNR
                // allows the actual admitted change from 2 to 5.
                decimal materials=quantities.Length*100m;
                Set("_totals",new ContractTotals(2,"main","",0m,materials,0m,materials+20m,
                    materials+20m,0m,quantities.Length,Pnr:20m));
            }
            Set("_acts",new List<SqlServerActs.ActInfo>{start.Act});Set("_rows",start.Rows);grid.ItemsSource=start.Rows;
            ((FrameworkElement)view.FindName("EmptyPanel")).Visibility=Visibility.Collapsed;
            var editorRoot=(FrameworkElement)view.FindName("EditorRoot");editorRoot.Visibility=Visibility.Visible;editorRoot.IsEnabled=true;
            win.UpdateLayout();
            var rows=start.Rows.Where(x=>!x.IsSection).ToArray();
            if(popupOnly)
            {
                Ks2SelectionPopupChecks.Run(view,grid,rows[0],col,start.Sheet,()=>source.Passes);
                if(fifo.PendingCount!=0 || !held.IsEmpty || reader.Calls!=0)
                    throw new Exception("KS-2 popup: stale click attempted to execute a write or readback.");
                return;
            }
            bool diagnoseWorkspace=workspaceReturn && Environment.GetEnvironmentVariable("GMC_KS2_WORKSPACE_RETURN_CHECK")=="1";
            DataGridBeginningEditEventArgs? nativeBegin=null;
            bool nativePrepared=false;
            EventHandler<DataGridBeginningEditEventArgs> beginObserved=(_,e)=>nativeBegin=e;
            EventHandler<DataGridPreparingCellForEditEventArgs> prepareObserved=(_,_)=>nativePrepared=true;
            void Diagnostic(string phase)
            {
                if(!diagnoseWorkspace)return;
                object? Property(string name)=>Page.GetProperty(name,Fields)!.GetValue(view);
                var shown=Property("ScopedReadCursor") as SqlWriteFeedCursor;
                var observed=Get("_scopedActFeedCursor") as SqlWriteFeedCursor;
                var launch=Get("_scopedActLaunchCursor") as SqlWriteFeedCursor;
                var current=Property("Current") as SqlServerActs.ActInfo;
                var canOpen=Page.GetMethod("CanOpenScopedQuantity",Fields)!.Invoke(view,[rows[0]]);
                bool Ready(string name)=>Property(name) is true;
                Console.WriteLine($"KS2_WORKSPACE {phase}: workspaceLoaded={workspace!.IsLoaded}; workspaceVisible={workspace.IsVisible}; currentEditor={ReferenceEquals(workspace.ActiveActTabEditor,view)}; ownerWindow={ReferenceEquals(Window.GetWindow(view),win)}; viewLoaded={view.IsLoaded}; viewVisible={view.IsVisible}; viewEnabled={view.IsEnabled}; gridLoaded={grid.IsLoaded}; gridVisible={grid.IsVisible}; gridEnabled={grid.IsEnabled}; gridReadonly={grid.IsReadOnly}; columnReadonly={col.IsReadOnly}; gridSource={ReferenceEquals(grid.ItemsSource,start.Rows)}; mountedRow={grid.ItemContainerGenerator.ContainerFromItem(rows[0]) is DataGridRow}; currentCell={ReferenceEquals(grid.CurrentCell.Item,rows[0]) && ReferenceEquals(grid.CurrentCell.Column,col)}; gridFocus={grid.IsKeyboardFocusWithin}; viewFocus={view.IsKeyboardFocusWithin}; showingEditor={GridEditInteraction.EditingCellContent(grid) is not null}; beginSeen={nativeBegin is not null}; beginCanceled={nativeBegin?.Cancel}; prepared={nativePrepared}; canOpen={canOpen}; scopedSubmit={Ready("ScopedCanSubmit")}; commandContext={Ready("ScopedCommandContextReady")}; scopedEditable={Get("_scopedEditable")}; actLoadRequired={Get("_actLoadRequired")}; building={Get("_building")}; loadingAct={Get("_loadingAct")}; loadFailed={Get("_loadFailed")}; signed={Get("_signed")}; actWritePending={Ready("ActWritePending")}; export={Get("_exportInProgress")}; historyReadback={Get("_scopedHistoryReadback") is not null}; scopedPending={Get("_scopedPending") is not null}; actCells={Get("_actCells") is not null}; queue={fifo.PendingCount}; blocked={fifo.Blocked}; cursor={ReferenceEquals(shown,c)}; observed={ReferenceEquals(observed,c)}; launch={ReferenceEquals(launch,c)}; launchCovered={shown?.IsCompletedContinuationOf(launch)==true}; act={current?.Id==10L && current.ContractId==2}; sheet={ReferenceEquals(Get("_sheet"),start.Sheet)}; inputs={ReferenceEquals(Get("_scopedInputs"),start.Inputs)}; ownerNonce={Equals(Get("_scopedReadNonce"),nonce)}; publishedAct={Equals(Get("_publishedActId"),10L)}");
            }
            Diagnostic("before");
            if(diagnoseWorkspace)
            {
                grid.BeginningEdit+=beginObserved;
                grid.PreparingCellForEdit+=prepareObserved;
            }
            TextBox? first;
            try
            {
                first=ScopedEnterHarness.Begin(grid,rows[0],col);
                Diagnostic("after-native-begin");
            }
            finally
            {
                if(diagnoseWorkspace)
                {
                    grid.BeginningEdit-=beginObserved;
                    grid.PreparingCellForEdit-=prepareObserved;
                }
            }
            if(first is null)throw new Exception("КС: first WPF editor refused.");
            if(precision)
            {
                if(first.Text!="2.67500049") throw new Exception("КС: F2 открыл округлённый объём.");
                first.Focus();ScopedEnterHarness.Enter(grid);grid.UpdateLayout();
                if(fifo.PendingCount!=0 || !held.IsEmpty || ((IList)Get("_scopedUndo")!).Count!=0)
                    throw new Exception("КС: Enter без правки отправил объём или записал Undo.");

                grid.CurrentCell=new(rows[0],col);
                DependencyObject? target=col.GetCellContent(rows[0]);
                while(target is not null && target is not DataGridCell) target=VisualTreeHelper.GetParent(target);
                if(target is not DataGridCell cell || !cell.Focus()) throw new Exception("КС: нет фокуса на ячейке.");
                var input=new TextCompositionEventArgs(Keyboard.PrimaryDevice,new TextComposition(InputManager.Current,cell,"2,675"))
                    { RoutedEvent=TextCompositionManager.PreviewTextInputEvent };
                cell.RaiseEvent(input);grid.UpdateLayout();
                if(!input.Handled || GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))?.Text!="2,675")
                    throw new Exception("КС: начало ввода потеряло текст.");
                ScopedEnterHarness.Enter(grid);
                Program.PumpUntil(()=>!held.IsEmpty,"КС: намеренное округление не отправлено");
                if(!held.TryPeek(out var posted) || fifo.PendingCount!=1 || posted.Command.Adapter is not SqlActQuantityCommand qty)
                    throw new Exception("КС: число вызовов или маршрут изменения объёма.");
                var receipt=new SqlWriteReceipt(qty.Intent,qty.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
                var forward=receipt.Changes.Single(x=>x.Target.Field=="position_31_qty");
                var undo=qty.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
                var inverse=undo.Intent.Changes.Single(x=>x.Target==forward.Target);
                if(!forward.Before.MatchesNative(2.67500049d) || !forward.After.MatchesNative(2.675d) ||
                    !inverse.Expected.Equals(forward.After) || !inverse.Desired.Equals(forward.Before))
                    throw new Exception("КС: ввод или собственный Undo потерял точный FLOAT.");
                Ack("position_31_qty");
                Program.PumpUntil(()=>reader.Calls==1,"КС: сверка точного объёма");
                if(workspaceReturn)
                {
                    var tab=(RadioButton)shell!.Page.FindName("ContractEstimateTab");
                    SelectTab("ContractEstimateTab");
                    if(tab.IsChecked!=true || workspace!.IsVisible ||
                        !((FrameworkElement)shell.Page.FindName("EstimateTablePanel")).IsVisible ||
                        view.ScopedWriteCompletion?.IsCompleted==true || !held.IsEmpty)
                        throw new Exception("КС: actual KS→KP radio waited for confirmed native readback.");
                    reader.Open.SetResult();
                    Program.PumpUntil(()=>Get("_confirmedActAttachmentWait") is not null,"КС: exact readback parked on its owner");
                    snapshotCursor=new(c.ProtocolEpoch,c.Version+1,c.TrackingStartVersion,c.JournalTableObjectId);
                    shell.Set("_scopedCursor",snapshotCursor); shell.Set("_scopedFeedCursor",snapshotCursor);
                    // A newer but compatible KP floor must not refuse the
                    // return radio while this same receipt awaits attachment.
                    SelectTab("ContractActsTab");
                    if(!workspace.IsVisible || !ReferenceEquals(workspace.ActiveActTabEditor,view) ||
                        !ReferenceEquals(Get("_scopedActLaunchCursor"),snapshotCursor))
                        throw new Exception("КС: parent checkpoint forced a return-radio rollback/deadlock.");
                    Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"КС: readback after actual tab return");
                    if(reader.Calls!=2 || !ReferenceEquals(view.ScopedReadCursor,snapshotCursor) ||
                        !ReferenceEquals(grid.ItemsSource,after.Rows) || ((IList)Get("_scopedUndo")!).Count!=1 ||
                        !held.IsEmpty || journal.Calls!=0)
                        throw new Exception("КС: old snapshot published, own receipt lost, or SQL replayed.");

                    // Linked KS-2 is a separate read-only group presentation.
                    // A defensive unexpected barrier must pin its host; a
                    // genuinely read-only presentation can be discarded on hide.
                    var linked=new ActsEditorView(); var host=(ContentControl)workspace.FindName("EditorGroupHost");
                    host.Content=linked; host.Visibility=Visibility.Visible; view.Visibility=Visibility.Collapsed;
                    Page.GetField("_scopedReadNonce",Fields)!.SetValue(linked,nonce);
                    Page.GetField("_actLoadRequired",Fields)!.SetValue(linked,true);
                    win.UpdateLayout();
                    SelectTab("ContractEstimateTab");
                    if(tab.IsChecked==true || !ReferenceEquals(host.Content,linked))
                        throw new Exception("КС: detached outcome lost through main radio.");
                    typeof(ContractActsWorkspace).GetMethod("CloseEditorGroupReport",Fields,null,[typeof(bool)],null)!.Invoke(workspace,[false]);
                    if(!ReferenceEquals(host.Content,linked)) throw new Exception("КС: host close discarded unexpectedly pending outcome.");
                    Page.GetField("_actLoadRequired",Fields)!.SetValue(linked,false);
                    SelectTab("ContractEstimateTab");
                    if(tab.IsChecked!=true || host.Content is not null)
                        throw new Exception("КС: settled linked read-only host kept the estimate pinned.");
                    return;
                }
                reader.Open.SetResult();
                Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"КС: завершение точной сверки");
                if(((IList)Get("_scopedUndo")!).Count!=1) throw new Exception("КС: нет собственного Undo после сверки.");
                return;
            }
            first.Focus();first.Text="2";ScopedEnterHarness.Enter(grid);
            TextBox Active(KsRowVm row)
            {
                Program.PumpUntil(()=>ReferenceEquals(grid.CurrentCell.Item,row) &&
                    GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is {IsKeyboardFocusWithin:true},
                    "КС: Enter должен открыть и сфокусировать следующий редактор");
                return (TextBox)Get("_qtyEditor")!;
            }
            var second=Active(rows[1]);
            if(workspaceDraft is "grid" or "charge")
            {
                void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("A1347 KS "+workspaceDraft+": "+why);}
                var initialSource=grid.ItemsSource;
                var parentTab=(RadioButton)shell!.Page.FindName("ContractEstimateTab");
                var originalOwner=workspace!.ActiveActTabEditor;
                Need(ReferenceEquals(originalOwner,view)&&fifo.PendingCount==1&&NumberText.Parse(rows[0].DisplayNow)==2m,
                    "actual workspace or admitted first quantity absent");
                if(workspaceDraft=="grid")
                {
                    var accepted=Get("_actCells");second.Text="незавершённый ввод";
                    var preview=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                        {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=parentTab};
                    parentTab.RaiseEvent(preview);
                    Need(!preview.Handled&&GridEditInteraction.EditingCellContent(grid) is null&&
                        ReferenceEquals(grid.ItemsSource,initialSource)&&ReferenceEquals(accepted,Get("_actCells"))&&
                        fifo.PendingCount==1&&NumberText.Parse(rows[0].DisplayNow)==2m&&NumberText.Parse(rows[1].DisplayNow)==1m,
                        "actual contract preview did not cancel only the physical ActGrid draft");
                    SelectTab("ContractEstimateTab");
                    Need(parentTab.IsChecked==true&&!workspace.IsVisible&&
                        ReferenceEquals(grid.ItemsSource,initialSource)&&ReferenceEquals(accepted,Get("_actCells"))&&fifo.PendingCount==1,
                        "ordinary physical act tab discarded admitted quantity");
                    SelectTab("ContractActsTab");
                    Need(workspace.IsVisible&&ReferenceEquals(workspace.ActiveActTabEditor,originalOwner)&&
                        ReferenceEquals(grid.ItemsSource,initialSource)&&NumberText.Parse(rows[0].DisplayNow)==2m,
                        "actual act return lost owned physical draft context");
                    Ack("position_31_qty");
                    Program.PumpUntil(()=>reader.Calls==1,"A1347 physical quantity readback held");
                    reader.Open.SetResult();
                    Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"A1347 physical readback complete");
                    Need(((IList)Get("_scopedUndo")!).Count==1&&ReferenceEquals(grid.ItemsSource,after.Rows)&&
                        held.IsEmpty&&journal.Calls==0&&fifo.PendingCount==0,
                        "actual tab/readback lost own quantity receipt or replayed");
                    Console.WriteLine("A1347_KS_GRID_PASS actual_contract_preview=true accepted_qty=2 draft_discarded=true own_undo=1");
                    return;
                }

                // Keep the first committed quantity's exact reader parked.
                // Its next, untouched physical editor remains available just
                // as in the standard mounted KS prefix scenario; do not close
                // the row transaction by hand before the user's focus move.
                Ack("position_31_qty");
                Program.PumpUntil(()=>reader.Calls==1,"A1347 quantity readback held before PNR");
                var chargeEditor=(TextBox)view.FindName("PnrInput");
                // Nonzero native PNR makes the tile legitimately visible
                // through the production renderer and actual totals toggle.
                ((System.Windows.Controls.Primitives.ToggleButton)view.FindName("TilesToggle")).IsChecked=true;
                Page.GetMethod("FillTiles",Fields)!.Invoke(view,null);
                win.UpdateLayout();
                var nativeTotals=Get("_totals") as ContractTotals;
                var nativeAct=Page.GetProperty("Current",Fields)!.GetValue(view) as SqlServerActs.ActInfo;
                var tile=(FrameworkElement)view.FindName("PnrTile");
                var tiles=(FrameworkElement)view.FindName("TilesPanel");
                bool focus=chargeEditor.IsVisible&&chargeEditor.IsEnabled&&!chargeEditor.IsReadOnly&&chargeEditor.Focus();
                Console.WriteLine($"A1347_KS_CHARGE_ADMISSION contract_pnr={nativeTotals?.Pnr} act_pnr={nativeAct?.Pnr} tile={tile.Visibility} tiles={tiles.Visibility} loaded={chargeEditor.IsLoaded} visible={chargeEditor.IsVisible} enabled={chargeEditor.IsEnabled} read_only={chargeEditor.IsReadOnly} text={chargeEditor.Text} focused={focus}");
                Need(nativeTotals?.Pnr==20m&&nativeAct?.Pnr==initialPnr&&chargeEditor.IsVisible&&chargeEditor.IsEnabled&&!chargeEditor.IsReadOnly&&
                    NumberText.Parse(chargeEditor.Text)==initialPnr&&focus&&chargeEditor.IsKeyboardFocusWithin,"natural independent PNR field unavailable");
                // The embedded ActGrid is the neutral real focus target:
                // Enter's Next traversal can instead reach a parent radio.
                // This first charge is a normal user commit via actual
                // LostFocus, not the later draft-cancelling tab navigation.
                var drafts=(IDictionary)Get("_ownedChargeDrafts")!;
                var draft=drafts.Values.Cast<object>().SingleOrDefault(value=>
                    ReferenceEquals(value.GetType().GetField("Editor",Fields)!.GetValue(value),chargeEditor));
                var draftOwner=draft?.GetType().GetField("Owner",Fields)!.GetValue(draft);
                bool ownerCurrent=draftOwner is not null&&Page.GetMethod("ActInputOwnerCurrent",Fields)!
                    .Invoke(view,[draftOwner,true]) is true;
                var canAdmit=Page.GetMethod("CanAdmitActCell",Fields)!.Invoke(view,[head,SqlActChargeCommand.Target(head)]);
                var canSubmit=Page.GetProperty("ScopedCanSubmit",Fields)!.GetValue(view);
                var neutralRow=rows[2];
                var neutral=col.GetCellContent(neutralRow);
                DataGridCell? neutralCell=null;
                for(DependencyObject? node=neutral;node is not null;node=VisualTreeHelper.GetParent(node))
                    if(node is DataGridCell actual){neutralCell=actual;break;}
                Console.WriteLine($"A1347_KS_CHARGE_BEFORE_COMMIT draft={draft is not null} owner_current={ownerCurrent} can_admit={canAdmit} can_submit={canSubmit} neutral_mounted={neutralCell is not null} fifo={fifo.PendingCount} held={held.Count}");
                Need(ownerCurrent&&(canSubmit is true||canAdmit is true)&&neutralCell is not null&&
                    ReferenceEquals(neutralCell.DataContext,neutralRow)&&ReferenceEquals(neutralCell.Column,col),
                    "actual PNR draft owner/admission or neutral ActGrid cell unavailable");
                int firstLost=0,firstKeyboardLost=0;
                RoutedEventHandler firstLostHandler=(_,_)=>firstLost++;
                KeyboardFocusChangedEventHandler firstKeyboardHandler=(_,_)=>firstKeyboardLost++;
                chargeEditor.LostFocus+=firstLostHandler;chargeEditor.LostKeyboardFocus+=firstKeyboardHandler;
                try
                {
                    chargeEditor.Text="5";
                    grid.CurrentCell=new DataGridCellInfo(neutralRow,col);
                    bool neutralFocused=neutralCell!.Focus();
                    Need((neutralFocused||neutralCell.IsKeyboardFocusWithin)&&grid.IsKeyboardFocusWithin&&
                        !chargeEditor.IsKeyboardFocusWithin&&ReferenceEquals(grid.ItemsSource,initialSource)&&
                        ReferenceEquals(grid.CurrentCell.Item,neutralRow)&&ReferenceEquals(workspace.ActiveActTabEditor,view)&&workspace.IsVisible,
                        "first charge did not leave focus for the same actual mounted owner");
                    Program.PumpUntil(()=>firstLost>0&&firstKeyboardLost>0&&fifo.PendingCount==1&&!held.IsEmpty,
                        "A1347 real neutral LostFocus admitted PNR");
                }
                finally
                {
                    chargeEditor.LostFocus-=firstLostHandler;chargeEditor.LostKeyboardFocus-=firstKeyboardHandler;
                    Console.WriteLine($"A1347_KS_CHARGE_FIRST_COMMIT lost_focus={firstLost} lost_keyboard={firstKeyboardLost} text={chargeEditor.Text} drafts={drafts.Count} fifo={fifo.PendingCount} held={held.Count} source_exact={ReferenceEquals(grid.ItemsSource,initialSource)}");
                }
                Need(held.TryPeek(out var acceptedCharge)&&acceptedCharge.Command.Intent.Changes.Any(x=>
                    x.Target.Field=="pnr_amount"&&x.Desired.Value is double amount&&amount==5d),
                    "exact accepted PNR write missing");
                var pending=Get("_actCells");
                Need(chargeEditor.IsVisible&&chargeEditor.IsEnabled&&!chargeEditor.IsReadOnly&&chargeEditor.Focus()&&chargeEditor.IsKeyboardFocusWithin,
                    "actual same-charge draft cannot be admitted while PNR held");
                chargeEditor.Text="777";
                int chargeLost=0,chargeKeyboardLost=0;
                RoutedEventHandler lost=(_,_)=>chargeLost++;
                KeyboardFocusChangedEventHandler keyboardLost=(_,_)=>chargeKeyboardLost++;
                chargeEditor.LostFocus+=lost;chargeEditor.LostKeyboardFocus+=keyboardLost;
                try
                {
                    SelectTab("ContractEstimateTab"); // direct Checked, not a private discard helper
                    // If WPF retained the old logical focus on hide, complete
                    // the actual user focus move on the now selected radio.
                    if(chargeLost==0||chargeEditor.IsKeyboardFocusWithin)parentTab.Focus();
                    Need(parentTab.IsChecked==true&&!workspace.IsVisible&&!chargeEditor.IsKeyboardFocusWithin&&
                        chargeLost>0&&chargeKeyboardLost>0&&NumberText.Parse(chargeEditor.Text)==5m&&
                        ReferenceEquals(Get("_actCells"),pending)&&ReferenceEquals(grid.ItemsSource,initialSource)&&fifo.PendingCount==1&&
                        held.TryPeek(out var stillPending)&&ReferenceEquals(stillPending.Command,acceptedCharge.Command),
                        "actual contract LostFocus restored stale confirmed PNR, replayed draft, or lost accepted writer");
                }
                finally{chargeEditor.LostFocus-=lost;chargeEditor.LostKeyboardFocus-=keyboardLost;}
                SelectTab("ContractActsTab");
                Need(workspace.IsVisible&&ReferenceEquals(workspace.ActiveActTabEditor,originalOwner)&&
                    ReferenceEquals(grid.ItemsSource,initialSource)&&NumberText.Parse(chargeEditor.Text)==5m&&fifo.PendingCount==1,
                    "actual return did not preserve accepted PNR afterimage");
                Ack("pnr_amount");
                Program.PumpUntil(()=>reader.Calls>=2,"A1347 accepted PNR native readback held");
                reader.Open.SetResult();
                Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"A1347 exact charge readback complete");
                Need(((IList)Get("_scopedUndo")!).Count==2&&ReferenceEquals(grid.ItemsSource,after.Rows)&&
                    held.IsEmpty&&journal.Calls==0&&fifo.PendingCount==0,
                    "physical act charge readback lost ordered own receipts or replayed");
                Console.WriteLine($"A1347_KS_CHARGE_PASS actual_contract_checked=true natural_PNR={initialPnr} pending_PNR=5 draft=777 restored=5 lost_focus={chargeLost} lost_keyboard={chargeKeyboardLost} own_undo=2");
                return;
            }
            if(discardDraft)
            {
                var pending=Get("_actCells");
                second.Text="незавершённое";
                if(!GridEditInteraction.TryCancelTabEditor(grid,()=>ReferenceEquals(grid,view.ActTabGrid)) ||
                    GridEditInteraction.EditingCellContent(grid) is not null || fifo.PendingCount!=1 ||
                    !ReferenceEquals(pending,Get("_actCells")) || NumberText.Parse(rows[0].DisplayNow)!=2m ||
                    NumberText.Parse(rows[1].DisplayNow)!=1m)
                    throw new Exception("КС: tab draft discard changed accepted quantity or submitted another write.");
                return;
            }
            second.Text="3";ScopedEnterHarness.Enter(grid);
            var third=Active(rows[2]);
            if(unknownPrefix)
            {
                third.Text="неотправленная формула";
                Program.PumpUntil(()=>!held.IsEmpty,"КС: held first dispatch");
                if(!held.TryDequeue(out var firstWrite)) throw new Exception("КС: missing first pending intent.");
                var receipt=new SqlWriteReceipt(firstWrite.Command.Intent,firstWrite.Command.Intent.Changes.Select(x=>
                    new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
                firstWrite.Done.SetResult(new(SqlWriteExecutionState.Unconfirmed));
                Program.PumpUntil(()=>journal.Calls==1,"КС: journal-only reconciliation");
                var unknownRecovery=(MenuItem)view.FindName("LastRejectedQuantity");
                if(NumberText.Parse(rows[0].DisplayNow)!=1m || NumberText.Parse(rows[1].DisplayNow)!=1m ||
                    NumberText.Parse(start.Rows[0].Amount)!=initial ||
                    NumberText.Parse(((TextBlock)view.FindName("TotalValue")).Text)!=initial ||
                    editorRoot.IsEnabled || Get("_scopedPending") is null ||
                    unknownRecovery.Tag is not string saved || !saved.Contains("неотправленная формула") || !held.IsEmpty)
                    throw new Exception("КС: speculative financial/section values or lost raw draft while journal held.");
                journal.Result.SetResult(new(SqlWriteExecutionState.ConfirmedApplied,receipt));
                Program.PumpUntil(()=>reader.Calls==1,"КС: confirmed predecessor owns readback despite stopped tail");
                // The inline tab can be hidden during required readback. A
                // fresh attached snapshot (not a replay) must publish on return.
                view.Visibility=Visibility.Collapsed;
                if(view.ScopedWriteCompletion?.IsCompleted==true || !held.IsEmpty)
                    throw new Exception("КС: hidden readback lost or repeated the pending write.");
                view.Visibility=Visibility.Visible;
                win.UpdateLayout();
                var closer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                closer.Tick+=(_,_)=>win.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.Title.Contains("неподтверждённый ввод"))?.Close();
                closer.Start();
                try
                {
                    reader.Open.SetResult();
                    Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"КС: authoritative recovery after journal");
                }
                finally { closer.Stop(); }
                if(!ReferenceEquals(grid.ItemsSource,after.Rows) || Get("_scopedPending") is not null ||
                    ((IList)Get("_scopedUndo")!).Count!=1 || !held.IsEmpty || journal.Calls!=1)
                    throw new Exception("КС: lost own confirmed Undo or replayed stopped tail.");
                return;
            }
            decimal? ShownTotal()=>NumberText.Parse(((TextBlock)view.FindName("TotalValue")).Text);
            if(exact) Program.PumpUntil(()=>ShownTotal()==initial+30m,"КС: exact native quantities preview");
            if(fifo.PendingCount!=2 || NumberText.Parse(rows[0].DisplayNow)!=2m ||
                NumberText.Parse(rows[1].DisplayNow)!=3m || NumberText.Parse(start.Rows[0].Amount)!=initial+30m ||
                ShownTotal()!=initial+30m ||
                !editorRoot.IsEnabled || view.CanNavigateWorkspace)
                throw new Exception("КС: second direct input or visible sums waited on first SQL.");
            Ack("position_31_qty");Ack("position_32_qty");
            Program.PumpUntil(()=>reader.Calls==1,"КС: held receipt readback");
            if(reader.Earlier!=1 || !third.IsKeyboardFocusWithin) throw new Exception("КС: initial shared proofs/focus lost.");
            var oldRead=reader.LastToken;
            third.Text="4";ScopedEnterHarness.Enter(grid);
            _=Active(rows[3]);
            if(exact) Program.PumpUntil(()=>ShownTotal()==initial+60m,"КС: next exact preview");
            if(!oldRead.IsCancellationRequested || ShownTotal()!=initial+60m)
                throw new Exception("КС: C could not replace the parked read.");
            Ack("position_33_qty");
            Program.PumpUntil(()=>reader.Calls==2,"КС: next native read");
            if(reader.Earlier!=2) throw new Exception("КС: omitted earlier confirmed targets.");
            var pnr=(TextBox)view.FindName("PnrInput");
            ((FrameworkElement)view.FindName("PnrTile")).Visibility=Visibility.Visible;
            ((FrameworkElement)view.FindName("TilesPanel")).Visibility=Visibility.Visible;
            win.UpdateLayout();
            if(!pnr.IsEnabled || !pnr.Focus()) throw new Exception("КС: independent PNR editor refused during readback.");
            var passes=source.Passes;
            pnr.Text="5";
            pnr.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(pnr)!,
                Environment.TickCount,Key.Enter){RoutedEvent=Keyboard.KeyDownEvent});
            if(exact && (ShownTotal()!=initial+65m || source.Passes!=passes || fifo.PendingCount!=1))
                throw new Exception("КС: independent PNR did not use the already priced exact prefix before ACK.");
            Ack("pnr_amount");
            Program.PumpUntil(()=>reader.Calls==3,"КС: protected header and quantity readback");
            if(reader.Earlier!=3 || ShownTotal()!=initial+65m || exact && source.Passes!=passes)
                throw new Exception("КС: lost earlier line receipts or incorrect provisional PNR.");
            var recovery=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            var sawRecovery=false;
            recovery.Tick+=(_,_)=>{
                var dialog=win.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.Title.Contains("неподтверждённый ввод"));
                if(dialog is not null) { sawRecovery=true;dialog.Close(); }
            };
            recovery.Start();
            try
            {
                reader.Open.SetResult();
                Program.PumpUntil(()=>view.ScopedWriteCompletion?.IsCompleted==true,"КС: publish actual readback");
            }
            finally { recovery.Stop(); }
            if(sawRecovery!=superseded) throw new Exception("КС: superseded receipt recovery mismatch.");
            if(!ReferenceEquals(grid.ItemsSource,after.Rows) || ((IList)Get("_scopedUndo")!).Count!=(superseded?0:4) ||
                ((IList)Get("_scopedRedo")!).Count!=0 || Get("_scopedPending") is not null || fifo.PendingCount!=0)
                throw new Exception("КС: native publication or ordered own history failed.");
        }
        finally
        {
            // A failed assertion must not hang a real modal close guard or start a recovery
            // against a database. Fix the fixture owner identity before draining synthetic ACKs.
            Set("_scopedReadNonce",null); Set("_actCells",null);
            Page.GetMethod("DetachScopedWriteCloseGuards",Fields)!.Invoke(view,null);
            journal.Result.TrySetResult(new(SqlWriteExecutionState.Unconfirmed));
            reader.Open.TrySetResult();
            if(shell is not null)
            {
                shell.Set("_detached",true);
                ((EstimateRefreshScheduler)shell.Get("_reloadTimer")!).Stop();
                var reload=shell.Get("_reloadCancellation") as CancellationTokenSource;
                reload?.Cancel();
                parentReadGate?.Release();
                if(reload is not null) Program.PumpUntil(()=>shell.Get("_reloadCancellation") is null,"КС: cancel held parent read before SQL");
                inertTree?.Dispose();
            }
            else { win.Content=null;win.Close(); }
            while(held.TryDequeue(out var h)) h.Done.TrySetResult(new(SqlWriteExecutionState.Rejected));
        }
    }
}
