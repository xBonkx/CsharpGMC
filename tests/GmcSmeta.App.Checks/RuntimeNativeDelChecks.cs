using System.Data;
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

// Real routed Del and own Undo/Redo on one separately reviewed local test family.
// This diagnostic neither discovers nor seeds candidates, injects a writer, retries
// a command, or changes any runtime-admission decision. A consumed marker survives
// every outcome (including failures) so no uncertain gesture can be repeated.
internal static class RuntimeNativeDelChecks
{
    private const string Database = "GmcSmetaPilot_Test_Dot_FreshLinkedMixed_20261226";
    private static readonly Guid DatabaseGuid = new("0a8509a2-f57a-4c5f-9f95-21e9d5d7a516");
    private static readonly Guid Epoch = new("d00b2641-02b6-49b3-9b6d-e37cb754198d");
    private const string Deployment = "949fa3f092154359ae7cc3d5181783cd";
    private const string Evidence = @"D:\GMC-S01-Dot-Cache-20261226\release-native-del-evidence";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private sealed record Scope(int Document,long Parent,long Target,long Peer,long System,long Procurement)
    { internal bool Child => Parent!=0; }
    private sealed record Journal(byte[] Hash, int Version, byte Outcome, byte[]? Receipt, byte[]? Artifact);
    private sealed record Image(SqlWriteFeedCursor Cursor, Dictionary<long, Dictionary<string, object?>> Rows,
        Dictionary<long, Dictionary<string, object?>> Procurement, Dictionary<Guid, Journal> Journal);

    private static void Need(bool condition, string phase)
    {
        if (!condition) throw new InvalidOperationException("NATIVE_DEL refused_phase=" + phase + " no_replay=true");
    }

    private static string Env(string name) => Environment.GetEnvironmentVariable(name) ??
        throw new InvalidOperationException("NATIVE_DEL missing " + name);

    private static (string Connection,Scope Scope) VerifyRequest(bool readOnly)
    {
        Need(Env("GMC_NATIVE_DEL") == "1" && Env("GMC_INPUT_DISPOSABLE_COPY") == "YES" &&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"), out var guid) && guid == DatabaseGuid &&
            Guid.TryParse(Env("GMC_COST_EPOCH"), out var epoch) && epoch == Epoch &&
            Env("GMC_COST_DEPLOYMENT") == Deployment, "exact_disposable_target");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GMC_INPUT_DISPOSABLE_COPY", "GMC_INPUT_DATABASE_GUID" };
        Need(!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name =>
            name.StartsWith("GMC_INPUT_", StringComparison.OrdinalIgnoreCase) && !allowed.Contains(name) &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))), "exclusive_opt_in");
        long Read(string suffix,bool allowAbsent=false)
        {
            Need(long.TryParse(Env("GMC_NATIVE_DEL_" + suffix), NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                id >= (allowAbsent?0:1) && id <= int.MaxValue, "reviewed_" + suffix);
            return id;
        }
        Scope scope;
        switch(Env("GMC_NATIVE_DEL_MODE"))
        {
            case "root":
                // Reviewed on this exact clone: a single ordinary root with a
                // procurement row and a retained neighboring root/control.
                scope=new(6,0,Read("ROOT"),Read("CONTROL"),Read("SYSTEM"),Read("PROCUREMENT"));
                Need(scope is {Target:3211, Peer:3212, System:307, Procurement:1005} or {Target:3213, Peer:3214, System:307, Procurement:1007} or {Target:3215, Peer:3216, System:307, Procurement:1009} or {Target:3217, Peer:3218, System:307, Procurement:1011},"reviewed_root_fixture");
                break;
            case "child":
                // Separate explicit mode; not asserted as an available fixture.
                scope=new(1,Read("ROOT"),Read("CHILD"),Read("SIBLING"),Read("SYSTEM"),Read("PROCUREMENT",allowAbsent:true));
                Need(new[]{scope.Parent,scope.Target,scope.Peer}.Distinct().Count()==3,"distinct_position_ids");
                break;
            default: throw new InvalidOperationException("NATIVE_DEL mode must be root or child");
        }
        Need(Env("GMC_COST_DOCUMENT")==scope.Document.ToString(CultureInfo.InvariantCulture),"reviewed_document");
        var cs = Env("GMC_SMETA_SQL_CONNECTION");
        var builder = new SqlConnectionStringBuilder(cs);
        Need(builder.InitialCatalog == Database && builder.IntegratedSecurity && !builder.TrustServerCertificate,
            "verified_test_connection");
        Need(readOnly ? File.Exists(Marker(scope)) && scope is {Document:6,Target:3213,Peer:3214,System:307,Procurement:1007} : !File.Exists(Marker(scope)), readOnly?"read_only_consumed_fixture":"gesture_already_consumed");
        return (cs, scope);
    }

    private static string Marker(Scope scope) => Path.Combine(Evidence,$"{DatabaseGuid:N}-{Epoch:N}-{scope.Document}-{scope.Target}.consumed");
    private static void Consume(Scope scope, Guid session)
    {
        Directory.CreateDirectory(Evidence);
        using var file = new FileStream(Marker(scope), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var bytes = System.Text.Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"doc={scope.Document} parent={scope.Parent} target={scope.Target} peer={scope.Peer} system={scope.System} procurement={scope.Procurement} session={session:D}\n"));
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    internal static int Run(bool readOnly=false)
    {
        var previousProfile = EstimateUiSettings.CheckProfileDirectory;
        Application? app = null;
        MainWindow? window = null;
        try
        {
            var (connection, scope) = VerifyRequest(readOnly);
            var target = new SqlRuntimeInstallTarget(connection,Environment.MachineName,Database,DatabaseGuid);
            using (var check = new SqlConnection(target.ConnectionString))
            { check.Open(); target.RequireIdentity(check); }
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(connection,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.SingleOrDefault(d => d.Id == scope.Document) is { Kind:"kp", Locked:false, IsStage:false, StageRest:false, IsKpArchived:false, BaseContractId:null },
                "exact_ordinary_document");
            var profile = Path.Combine(Path.GetTempPath(), "gmc-native-del-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile); EstimateUiSettings.CheckProfileDirectory = profile;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app = Program.CreateApplication(); GridEditInteraction.Install();
            window = new MainWindow(lease) {WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,
                Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation(); window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native Del workspace"); Need(init.GetAwaiter().GetResult(),"workspace");
            window.RetentionOpen(scope.Document);
            var host=(ContentControl)window.FindName("PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p && p.IsLoaded && !p.CacheReadOrWriteInProgress &&
                !p.HasUnsettledCacheWrites && !p.NestedCacheAsyncInProgress && p.CacheRowWeight>0 &&
                typeof(EstimateView).GetField("_initialEstimateOpening",Private)!.GetValue(p) is null,"native Del document");
            RunFamily((EstimateView)host.Content,window,connection,lease.Nonce,scope,readOnly);
            return 0;
        }
        catch (Exception ex)
        {
            // No fallback, no retry and no inverse if the tested action did not
            // produce exact own terminal evidence. Leave the marker in place.
            if(readOnly) Console.Error.WriteLine("NATIVE_DEL_READ_ONLY failed_type="+ex.GetType().Name); else Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            try { window?.Close(); app?.Shutdown(); }
            finally { EstimateUiSettings.CheckProfileDirectory = previousProfile; }
        }
    }

    private static void RunFamily(EstimateView page,Window window,string connection,string nonce,Scope scope,bool readOnly)
    {
        object? Field(string name)=>typeof(EstimateView).GetField(name,Private)!.GetValue(page);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        void ReportPreflight(string phase)
        {
            Console.WriteLine($"NATIVE_DEL_PREFLIGHT phase={phase} materials_loading={Field("_materialsLoading")} materials_prewarm={Field("_materialsLoadingAsPrewarm")} materials_prewarm_scheduled={Field("_materialsPrewarmScheduled")} nested_async={page.NestedCacheAsyncInProgress} nested_activity={page.HasNestedCacheActivity} cache_busy={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} idle={Idle()} unsafe={Unsafe()}");
            Console.Out.Flush();
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name) =>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)Field(name)!).ToArray();
        var session=(Guid)Field("_scopedSession")!;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var floor=Field("_scopedCursor") as SqlWriteFeedCursor;
        ReportPreflight("initial_state");
        Need(session!=Guid.Empty && !Unsafe() && Idle() && Field("_estimate") is EstimateDocument {Locked:false,MoneyFromStages:false,NativePositionOrders:not null} doc && doc.ContractId==scope.Document &&
            floor is {IsPartial:false} && floor.ProtocolEpoch==Epoch && Field("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal tree &&
            tree.Nonce==nonce && tree.Owner is {Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""} && tree.Owner.ContractId==scope.Document &&
            History("_scopedUndo").Length==0 && History("_scopedRedo").Length==0,"clean_mounted_owner");
        var before=ReadImage(connection,nonce,scope,session);
        Need(floor!.IsSameCompletedCheckpoint(before.Cursor) && before.Journal.Count==0,"exact_initial_checkpoint");
        RequireInitialFamily(before,scope);
        EditableEstimateRow Selected()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>!r.IsSystem && r.Id==scope.Target);
        bool Visible(long id)=>grid.Items.OfType<EditableEstimateRow>().Any(r=>!r.IsSystem&&r.Id==id);
        bool RetainedVisible()=>Visible(scope.Peer)&&(!scope.Child||Visible(scope.Parent));
        var targetRow=Selected();
        Need(targetRow.IsSub==scope.Child && (scope.Child?targetRow.Source.ParentPositionId==scope.Parent:targetRow.Source.ParentPositionId is null) &&
            targetRow.Source.SystemId==scope.System && RetainedVisible()&&!GridEditInteraction.HasPendingEdit(grid),"exact_visible_family");
        var exactIdentity=(SqlEstimateIdentityOriginal)Field("_scopedEstimateIdentity")!;
        foreach(var id in scope.Child?new[]{scope.Parent,scope.Target,scope.Peer}:new[]{scope.Target,scope.Peer})
        {
            var native=before.Rows[id];
            Need(exactIdentity.Rows.TryGetValue(id,out var selected) && selected.System==scope.System &&
                selected.Parent==(native["parent_id"] is null?(long?)null:Number(native,"parent_id")) &&
                selected.Name.MatchesNative(native["name"]) && selected.Quantity.MatchesNative(native["qty"]) &&
                selected.Formulas.MatchesNative(native["formulas"]),"exact_native_UI_owner_basis");
        }
        string name=string.IsNullOrWhiteSpace(targetRow.Source.Name)?"(без названия)":targetRow.Source.Name.Trim();
        window.Activate();
        FocusPosition();
        RequireAdmission();
        if(readOnly){ReadOnlyPreparation();return;}
        Consume(scope,session); // persistent before the first destructive gesture, even the canceled one

        void FocusPosition()
        {
            var row=Selected();var number=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible&&c.IsReadOnly);
            grid.ScrollIntoView(row,number); grid.UpdateLayout();
            grid.CurrentCell=new DataGridCellInfo(row,number);grid.SelectedItems.Clear();grid.SelectedItem=row;
            var cell=ScopedEnterHarness.VisibleCell(grid,row,number)??throw new InvalidOperationException("Native Del selected cell not realized");
            cell.Focus(); Keyboard.Focus(cell);
            var target=ContextMenuTarget.KeyboardCell(grid);
            Need(target.IsValid && ReferenceEquals(target.Item,row) && grid.SelectedItems.Count==1 &&
                ReferenceEquals(grid.SelectedItem,row) && !GridEditInteraction.HasPendingEdit(grid) && Keyboard.Modifiers==ModifierKeys.None,
                "actual_keyboard_target");
        }

        void RequireAdmission()
        {
            var selection=grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            bool RemoveReady()=> (bool)typeof(EstimateView).GetMethod("CanRemoveScopedPosition",Private)!.Invoke(page,new object[]{selection})!;
            bool KeyboardReady()=> (bool)typeof(EstimateView).GetMethod("CanRunEditingClipboardShortcut",Private)!.Invoke(page,new object?[]{Key.Delete,ModifierKeys.None,null})!;
            var opening=Field("_initialEstimateOpening") is not null;
            var focus=grid.IsKeyboardFocusWithin;
            var activeEditor=GridEditInteraction.HasActiveCellEditor(grid);
            ReportPreflight("before_production_admission");
            var remove=RemoveReady();
            var keyboard=KeyboardReady();
            Console.WriteLine($"NATIVE_DEL_ADMISSION opening={opening} focus={focus} active_editor={activeEditor} remove={remove} keyboard={keyboard}");
            Console.Out.Flush();
            // The real PreviewKeyDown may deliberately consume Del without running a writer.
            // No marker/gesture until the exact current production gate permits it.
            Need(!opening && focus && !activeEditor && remove && keyboard && Idle() && !Unsafe(),"production_delete_admission");
        }

        void ReadOnlyPreparation()
        {
            // This mode is mutually exclusive with the gesture route and only
            // admitted for an already-consumed exact root. Same production
            // preparation snapshot, but NO command submission, modal or inverse.
            var snapshot=(EstimateDocument)Field("_estimate")!;
            var cursor=(SqlWriteFeedCursor)Field("_scopedCursor")!;
            var identity=(SqlEstimateIdentityOriginal)Field("_scopedEstimateIdentity")!;
            var money=Field("_scopedEstimateFinancial")!;
            var original=(SqlFinancialGraphOriginal)money.GetType().GetProperty("Original",BindingFlags.Public|Private)!.GetValue(money)!;
            var row=Selected();var source=row.Source;
            var visit=Field("_scopedEstimateVisit");
            var status=(TextBlock)window.FindName("StatusText");
            string statusBefore=status.Text;
            bool selectionChanged=false,itemsChanged=false;
            SelectionChangedEventHandler selectionWatch=(_,e)=>{if(ReferenceEquals(e.OriginalSource,grid))selectionChanged=true;};
            System.Collections.Specialized.NotifyCollectionChangedEventHandler itemsWatch=(_,_)=>itemsChanged=true;
            void Observe(string phase)
            {
                var feed=Field("_scopedFeedCursor") as SqlWriteFeedCursor;
                bool sameOwner=ReferenceEquals(window,Window.GetWindow(page)) && ReferenceEquals(snapshot,Field("_estimate")) &&
                    ReferenceEquals(cursor,Field("_scopedCursor")) && ReferenceEquals(identity,Field("_scopedEstimateIdentity")) &&
                    ReferenceEquals(money,Field("_scopedEstimateFinancial")) && Equals(visit,Field("_scopedEstimateVisit")) &&
                    Equals(session,Field("_scopedSession")) && Equals(nonce,Field("_scopedReadNonce"));
                bool sameSelection=ReferenceEquals(row,grid.SelectedItem) && ReferenceEquals(source,row.Source) && grid.SelectedItems.Count==1;
                bool ready=(bool)typeof(EstimateView).GetMethod("ScopedEstimateReady",Private)!.Invoke(page,new object[]{snapshot})!;
                Console.WriteLine($"NATIVE_DEL_READ_ONLY phase={phase} same_owner={sameOwner} same_selection={sameSelection} selection_event={selectionChanged} items_event={itemsChanged} feed_present={feed is not null} feed_same={cursor.IsSameCompletedCheckpoint(feed)} ready={ready} idle={Idle()} unsafe={Unsafe()} status_changed={statusBefore!=status.Text}");
                Console.Out.Flush();
            }
            grid.SelectionChanged+=selectionWatch;((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged+=itemsWatch;
            bool preparationPassed=false;
            try
            {
                Observe("before");
                // RunOwnedSchema32Async -> Snapshot read -> SqlWriteExecutor.Prepare.
                // The prepared object stays local, is never executed or persisted.
                var task=SqlEstimateIdentityCommand.PreparePositionRemovalAsync(connection,identity,original,snapshot,new[]{source},cursor,session);
                Program.PumpUntil(()=>task.IsCompleted,"native Del read-only preparation");
                try
                {
                    var prepared=task.GetAwaiter().GetResult();
                    preparationPassed=prepared.Adapter is SqlEstimateIdentityCommand {IsPositionRemoval:true} &&
                        prepared.Intent.Changes.Count==1 && prepared.Intent.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Position,scope.Target,"position_deletion");
                    Console.WriteLine($"NATIVE_DEL_READ_ONLY preparation_exact={preparationPassed}");
                }
                catch(Exception ex)
                {
                    // Error type/SQL number only, no connection or business data.
                    Console.WriteLine($"NATIVE_DEL_READ_ONLY preparation_error={ex.GetType().Name} sql_number={(ex is SqlException sql?sql.Number:0)}");
                }
                Observe("after");
            }
            finally
            {
                grid.SelectionChanged-=selectionWatch;((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged-=itemsWatch;
            }
            var after=ReadImage(connection,nonce,scope,session);
            Need(before.Cursor.IsSameCompletedCheckpoint(after.Cursor) && SameRows(before.Rows,after.Rows) &&
                SameRows(before.Procurement,after.Procurement) && after.Journal.Count==0 && History("_scopedUndo").Length==0 &&
                History("_scopedRedo").Length==0,"read_only_no_write");
            Console.WriteLine("NATIVE_DEL_READ_ONLY exact_no_write=true no_gesture=true no_submit=true");
            Need(preparationPassed,"read_only_preparation_refused");
        }
        void Gesture(bool confirm)
        {
            FocusPosition(); RequireAdmission();
            var selected=Selected();var cell=ScopedEnterHarness.VisibleCell(grid,selected,grid.CurrentCell.Column)??throw new Exception("Del cell lost");
            var presentation=PresentationSource.FromVisual(cell)??throw new Exception("Del presentation source missing");
            bool answered=false; Exception? modalError=null;
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(20)};
            void Refuse(string reason)
            {
                modalError??=new InvalidOperationException("NATIVE_DEL "+reason+"; no_replay=true");
                Console.Error.WriteLine(modalError.Message);
            }
            void CloseOwned(DeletePositionsDialog dialog)
            {
                // Never answer a foreign modal, and never confirm on mismatch/timeout.
                if(ReferenceEquals(dialog.Owner,window) && dialog.IsVisible) dialog.Close();
            }
            timer.Tick += (_,_)=>
            {
                var dialogs=Application.Current.Windows.OfType<DeletePositionsDialog>().Where(d=>d.IsVisible).ToArray();
                var owned=dialogs.Where(d=>ReferenceEquals(d.Owner,window)).ToArray();
                if(elapsed.Elapsed>TimeSpan.FromSeconds(15) && !answered)
                    Refuse("confirmation deadline elapsed");
                if(modalError is not null)
                {
                    foreach(var dialog in owned) CloseOwned(dialog);
                    return;
                }
                if(dialogs.Length==0)return;
                Console.WriteLine($"NATIVE_DEL_MODAL count={dialogs.Length} owned={owned.Length} confirm={confirm}");
                Console.Out.Flush();
                if(dialogs.Length!=1 || owned.Length!=1 || answered)
                {
                    Refuse("unexpected deletion confirmation");
                    foreach(var dialog in owned) CloseOwned(dialog);
                    return;
                }
                var modal=owned[0];
                try
                {
                    var cancel=modal.FindName("CancelButton") as Button;
                    var delete=(Button)modal.FindName("DeleteButton");
                    var names=((ItemsControl)modal.FindName("NamesList")).Items.Cast<object>().Select(x=>x as string).ToArray();
                    Need(names.SequenceEqual(new[]{name}) && cancel is {IsDefault:true,IsCancel:true,IsEnabled:true,IsVisible:true} &&
                        !delete.IsDefault && delete.IsEnabled && delete.IsVisible,"exact_nondefault_confirmation");
                    answered=true;CostTabToolbarChecks.Click(confirm?delete:cancel!);
                    Console.WriteLine($"NATIVE_DEL_MODAL_ANSWER confirm={confirm}");
                    Console.Out.Flush();
                }
                catch(Exception ex)
                {
                    modalError=ex;
                    CloseOwned(modal);
                }
            };
            timer.Start();
            try
            {
                Console.WriteLine($"NATIVE_DEL_GESTURE confirm={confirm}");
                Console.Out.Flush();
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Delete) {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                cell.RaiseEvent(key);
                Console.WriteLine($"NATIVE_DEL_ROUTED handled={key.Handled} answered={answered}");
                Console.Out.Flush();
                Need(key.Handled,"production_Del_route");
                Program.PumpUntil(()=>modalError is not null || Unsafe() || answered && Idle() &&
                    !Application.Current.Windows.OfType<DeletePositionsDialog>().Any(d=>d.IsVisible) &&
                    (!confirm || History("_scopedUndo").Length==1),confirm?"confirmed Del receipt/readback":"cancel native Del");
                if(modalError is not null)throw modalError;
                Need(answered && Idle() && !Unsafe(),"settled_confirmation");
            }
            finally
            {
                timer.Stop();
                foreach(var dialog in Application.Current.Windows.OfType<DeletePositionsDialog>().Where(d=>d.IsVisible).ToArray())
                    CloseOwned(dialog);
            }
        }
        Gesture(false);
        var canceled=ReadImage(connection,nonce,scope,session);
        Need(before.Cursor.IsSameCompletedCheckpoint(canceled.Cursor) && SameRows(before.Rows,canceled.Rows) &&
            SameRows(before.Procurement,canceled.Procurement) && canceled.Journal.Count==0 && History("_scopedUndo").Length==0 &&
            History("_scopedRedo").Length==0 && Visible(scope.Target),"cancel_no_write");
        Console.WriteLine("NATIVE_DEL_CANCEL exact_no_write=true nondefault_confirm=true");

        var operations=new HashSet<Guid>();
        void Terminal(bool deleted,int count,string history)
        {
            Need(Idle()&&!Unsafe(),"settled_native_history");
            var steps=History(history);
            Need(steps.Length==1,"one_owned_history_step");
            var (prepared,result)=steps[0];
            var command=prepared.Intent;
            Need(prepared.Adapter is SqlEstimateIdentityCommand {IsPositionRemoval:true} &&
                SqlWriteReceipt.IsConfirmed(session,command,result) && !result.AlreadyRecorded && command.ProtocolEpoch==Epoch &&
                command.Changes.Count==1 && command.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Position,scope.Target,"position_deletion") &&
                operations.Add(command.OperationId),"exact_unique_own_receipt");
            var receipt=result.Receipt!;
            var artifact=receipt.GeneratedIdentity;
            var length=SqlWriteGeneratedIds.PayloadBytes(1);
            Need(artifact is not null && artifact.Length==length+33 && artifact[^1]==(deleted?0:1) &&
                SqlWriteGeneratedIds.Decode(artifact[..length],new SqlWriteGeneratedIds.RequestIdentity(command),nonce,1).SequenceEqual(new[]{scope.Target}),
                "receipt_artifact_native_id_and_state");
            var actual=ReadImage(connection,nonce,scope,session);
            Need(actual.Journal.Count==count && operations.SetEquals(actual.Journal.Keys) &&
                actual.Journal.TryGetValue(command.OperationId,out var stored) && stored.Version==1 && stored.Outcome==1 &&
                stored.Hash.SequenceEqual(Convert.FromHexString(command.RequestFingerprint)) && stored.Receipt is not null &&
                stored.Receipt.SequenceEqual(SqlWriteReceiptCodec.Encode(receipt)) && stored.Artifact is not null && stored.Artifact.SequenceEqual(artifact!),
                "durable_exact_receipt_and_artifact");
            var expectedRows=deleted?RemovedRows(before.Rows,scope.Target):before.Rows;
            var expectedProc=deleted&&scope.Procurement!=0?before.Procurement.Where(p=>p.Key!=scope.Procurement).ToDictionary():before.Procurement;
            Need(Field("_scopedCursor") is SqlWriteFeedCursor afterCursor && afterCursor.IsSameCompletedCheckpoint(actual.Cursor) &&
                SameRows(expectedRows,actual.Rows)&&SameRows(expectedProc,actual.Procurement) &&
                RetainedVisible()&&Visible(scope.Target)==!deleted,"native_order_family_procurement_and_UI");
            Console.WriteLine($"NATIVE_DEL_TERMINAL pass=true deleted={deleted} own_receipts={count} operation={command.OperationId:D} native_exact=true");
        }
        Gesture(true); Terminal(true,1,"_scopedUndo");
        void Inverse(bool undo,int count)
        {
            string history=undo?"_scopedRedo":"_scopedUndo";
            var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");
            var status=(TextBlock)window.FindName("StatusText");
            void ReportInverse(string phase)
            {
                bool ready=(bool)typeof(EstimateView).GetMethod("ScopedHistoryReady",Private)!.Invoke(page,new object[]{undo,false})!;
                Console.WriteLine($"NATIVE_DEL_INVERSE phase={phase} undo={undo} button_enabled={button.IsEnabled} history_ready={ready} undo_steps={History("_scopedUndo").Length} redo_steps={History("_scopedRedo").Length} prewarm_scheduled={Field("_materialsPrewarmScheduled")} status={status.Text}");
                ReportPreflight(phase);
            }
            ReportInverse("before_inverse_click");
            CostTabToolbarChecks.Click(button);
            ReportInverse("after_inverse_click");
            Program.PumpUntil(()=>Unsafe() || Idle()&&History(history).Length==1,"native Del own "+(undo?"Undo":"Redo"));
            Terminal(!undo,count,history);
            Need(History(undo?"_scopedUndo":"_scopedRedo").Length==0,"opposite_history_empty");
        }
        Inverse(true,2); Inverse(false,3); Inverse(true,4);
        Console.WriteLine($"PASS native routed Del, canceled confirmation no write, retained system peers/order and exact native rows after Undo/Redo/Undo. Procurement proof={(scope.Procurement==0?"explicitly absent":"exact original PK restored")}. No replay.");
    }

    // Only the affected system's native order/position rows, all procurement rows in that system, and this UI session's bounded journal. Never write SQL.
    private static Image ReadImage(string connection,string nonce,Scope scope,Guid session)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        using var cmd=new SqlCommand("""
            SELECT contract_id FROM dbo.systems WHERE id=@system;
            SELECT TOP(10001) p.* FROM dbo.positions p WHERE p.system_id=@system OR p.id IN(@root,@child,@sibling)
                OR p.parent_id IN(@root,@child,@sibling) ORDER BY p.system_id,p.[order],p.id;
            SELECT TOP(10001) q.* FROM dbo.procurement q WHERE q.position_id IN(@root,@child,@sibling) OR q.id=@procurement
                OR EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id=q.position_id AND p.system_id=@system) ORDER BY q.id;
            SELECT TOP(5) operation_id,request_hash,receipt_version,outcome,
                CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END,
                CASE WHEN DATALENGTH(generated_identity)=@artifact THEN generated_identity END
            FROM dbo.gmc_write_operations WHERE client_session_id=@session;
            """,conn,tx){CommandTimeout=15};
        foreach(var (name,value) in new[]{("@system",scope.System),("@root",scope.Parent),("@child",scope.Target),("@sibling",scope.Peer),("@procurement",scope.Procurement)})
            cmd.Parameters.Add(name,SqlDbType.BigInt).Value=value;
        cmd.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
        cmd.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
        cmd.Parameters.Add("@artifact",SqlDbType.Int).Value=SqlWriteGeneratedIds.PayloadBytes(1)+33;
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&Convert.ToInt64(r.GetValue(0))==scope.Document&&!r.Read()&&r.NextResult(),"native_system_owner");
        Dictionary<long,Dictionary<string,object?>> Rows()
        {
            var result=new Dictionary<long,Dictionary<string,object?>>();
            while(r.Read())
            {
                var fields=Enumerable.Range(0,r.FieldCount).ToDictionary(r.GetName,i=>r.IsDBNull(i)?null:r.GetValue(i));
                Need(result.TryAdd(Convert.ToInt64(fields["id"]),fields)&&result.Count<=10000,"bounded_native_rows");
            }
            Need(r.NextResult(),"native_result_shape");return result;
        }
        var rows=Rows();var procurement=Rows();var journal=new Dictionary<Guid,Journal>();
        while(r.Read())Need(journal.TryAdd(r.GetGuid(0),new((byte[])r.GetValue(1),r.GetInt32(2),r.GetByte(3),
            r.IsDBNull(4)?null:(byte[])r.GetValue(4),r.IsDBNull(5)?null:(byte[])r.GetValue(5)))&&journal.Count<=4,"bounded_session_journal");
        Need(!r.NextResult(),"exact_results");r.Close();tx.Commit();return new(cursor,rows,procurement,journal);
    }

    private static long Number(Dictionary<string,object?> row,string field)=>Convert.ToInt64(row[field]);
    private static void RequireInitialFamily(Image before,Scope scope)
    {
        var rows=before.Rows;
        var ids=scope.Child?new[]{scope.Parent,scope.Target,scope.Peer}:new[]{scope.Target,scope.Peer};
        Need(ids.All(rows.ContainsKey)&&rows.Values.All(p=>Number(p,"system_id")==scope.System) &&
            ids.All(id=>rows[id]["stage_src"] is null&&!Convert.ToBoolean(rows[id]["out_of_kp"])) &&
            !rows.Values.Any(row=>row["parent_id"] is not null && Number(row,"parent_id")==scope.Target),"reviewed_ordinary_scope");
        if(scope.Child)
            Need(rows[scope.Parent]["parent_id"] is null &&
                new[]{scope.Target,scope.Peer}.All(id=>rows[id]["parent_id"] is not null&&Number(rows[id],"parent_id")==scope.Parent) &&
                rows.Values.Where(row=>row["parent_id"] is not null&&Number(row,"parent_id")==scope.Parent).Select(row=>Number(row,"id")).ToHashSet().SetEquals(new[]{scope.Target,scope.Peer}) &&
                !rows.Values.Any(row=>row["parent_id"] is not null&&Number(row,"parent_id")==scope.Peer),"reviewed_two_child_family");
        else
            Need(rows[scope.Target]["parent_id"] is null&&rows[scope.Peer]["parent_id"] is null &&
                before.Procurement.TryGetValue(scope.Target switch {3211=>1006L,3213=>1008L,3215=>1010L,3217=>1012L,_=>throw new InvalidOperationException("NATIVE_DEL unreviewed root control")},out var control)&&Number(control,"position_id")==scope.Peer,"reviewed_root_control_procurement");
        var targetPurchases=before.Procurement.Values.Where(q=>Number(q,"position_id")==scope.Target).ToArray();
        Need(scope.Procurement==0?targetPurchases.Length==0:
            targetPurchases.Length==1&&before.Procurement.TryGetValue(scope.Procurement,out var purchase)&&Number(purchase,"position_id")==scope.Target,
            "exact_target_procurement_or_explicit_absence");
    }

    private static Dictionary<long,Dictionary<string,object?>> RemovedRows(Dictionary<long,Dictionary<string,object?>> before,long child)
    {
        var result=new Dictionary<long,Dictionary<string,object?>>();
        int order=0;
        foreach(var pair in before.Where(p=>p.Key!=child).OrderBy(p=>Number(p.Value,"order")).ThenBy(p=>p.Key))
        {
            var row=new Dictionary<string,object?>(pair.Value) { ["order"]=order++ }; // actual common native compaction
            result.Add(pair.Key,row);
        }
        return result;
    }
    private static bool SameRows(Dictionary<long,Dictionary<string,object?>> expected,Dictionary<long,Dictionary<string,object?>> actual)=>
        expected.Count==actual.Count&&expected.All(pair=>actual.TryGetValue(pair.Key,out var row)&&pair.Value.Count==row.Count&&
            pair.Value.All(cell=>row.TryGetValue(cell.Key,out var value)&&SameScalar(cell.Value,value)));
    private static bool SameScalar(object? before,object? after)=>before switch
    {
        double d=>after is double x&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(x),
        float f=>after is float x&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(x),
        byte[] bytes=>after is byte[] other&&bytes.SequenceEqual(other),
        _=>Equals(before,after)
    };
}
