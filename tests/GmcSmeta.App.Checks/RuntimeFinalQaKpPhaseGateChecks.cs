using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native actual preparation-phase button/menu only. No phase item is selected,
// no header writer is attempted, and the original graph and phase must remain exact.
internal static class RuntimeFinalQaKpPhaseGateChecks
{
    private const int Document=39,Owner=13,LockedDocument=4,LockedOwner=4;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_KP_PHASE_GATE: "+why);
    }

    private static T Named<T>(FrameworkElement root,string name) where T:class =>
        root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record LockedFrame(DocRow Header,SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor);
    private static LockedFrame ReadLocked(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            var header=Workspace.ReadDocumentMetadata(conn,LockedDocument,ct,tx);
            Need(header is {Id:LockedDocument,ObjectId:LockedOwner,CompanyId:2,Kind:"main",Locked:true,
                IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,LegalIdentity.AgreementId:2},
                "exact actual signed control owner unavailable");
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,LockedDocument);
            Need(graph.HasCompleteNativeSnapshot,"complete signed control graph required");
            return new LockedFrame(header!,graph,cursor);
        },CancellationToken.None));

    private static bool HeaderReady(EstimateView page)=>F(page,"_estimate") is EstimateDocument snapshot &&
        (bool)typeof(EstimateView).GetMethod("CanStartScopedContractHeader",Members)!.Invoke(page,[snapshot])!;

    private static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},
        DispatcherPriority.ApplicationIdle);

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? main=null;
        DataGrid? grid=null;
        ContextMenu? opened=null;
        Button? watch=null;
        var count=0;
        var testPhase="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_KP_PHASE_EXPECT");
            Need(expectation is "old-enabled" or "fixed-disabled","explicit old/fixed expectation required");
            var old=expectation=="old-enabled";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(
                cs,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Document,objectId:Owner,positions:16);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16,Locked:false},
                "exact opening card mismatch");
            var before=Native();
            var lockedBefore=ReadLocked(cs,nonce,before.Cursor);
            Need(before.Journal==0 && before.IncomingBase==0 && before.Cursor.IsCompletedContinuationOf(lease.Cursor),
                "pristine standalone native phase owner required");
            var phase=before.Basis.Controls?.KpPhase??throw new InvalidOperationException("Native phase basis absent");
            Need(before.Metadata.KpPhase==phase,"native initial header phase differs");
            var lockedKpCount=lease.Documents.Count(d=>d is {Kind:"kp",Locked:true,IsStage:false,StageRest:false});
            Console.WriteLine($"FINAL_QA_KP_PHASE_BASELINE phase_empty={phase.Length==0} locked_kp_candidates={lockedKpCount} journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-phase-gate-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender,_) =>
                {
                    if(watch is not null && sender is ContextMenu menu && ReferenceEquals(menu.PlacementTarget,watch))
                    {
                        opened=menu;
                        count++;
                    }
                }),true);
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();
            main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual native shell");
            Need(init.GetAwaiter().GetResult(),"actual native shell startup failed");
            var host=Named<ContentControl>(main,"PageHost");

            bool Ready(int document)=>F(main,"_openDocumentId") is int id && id==document &&
                host.Content is EstimateView page && page.IsLoaded && page.IsVisible && page.CanTransferDocument &&
                !page.HasCellRecovery && !page.HasUnsettledCacheWrites &&
                F(page,"_materialsPrewarmScheduled") is false &&
                F(page,"_estimate") is EstimateDocument snapshot && snapshot.ContractId==document;
            EstimateView Open(int document)
            {
                main.RetentionOpen(document);
                Program.PumpUntil(()=>Ready(document),"actual current settled document "+document);
                return (EstimateView)host.Content;
            }

            bool? CommandState(Button button)
            {
                if(button.Command is not RoutedCommand command)return null;
                return command.CanExecute(button.CommandParameter,button.CommandTarget??button);
            }

            void Invoke(Button button)
            {
                Need(button.IsVisible&&button.IsEnabled,"actual phase button inaccessible");
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            }

            void Menu(EstimateView page,Button button)
            {
                Idle();
                CommandManager.InvalidateRequerySuggested();
                Program.PumpUntil(()=>button.IsEnabled&&HeaderReady(page),"settled actual phase availability");
                Need(old?button.Command is null:CommandState(button)==true,"actual command admission differs");
                watch=button;opened=null;var previous=count;
                Invoke(button);
                Program.PumpUntil(()=>opened is not null,"actual phase popup Opened");
                Need(opened is {IsOpen:true} && count==previous+1 && ReferenceEquals(opened.PlacementTarget,button),
                    "actual phase popup placement/duplicate menu differs");
                var items=opened!.Items.OfType<MenuItem>().ToArray();
                var keys=SqlServerWorkspace.KpWorkflowPhases.Keys.Append("").ToArray();
                Need(F(page,"_estimate") is EstimateDocument shown && shown.KpPhase==phase &&
                    F(page,"_doc") is DocRow {Id:Document} doc && doc.KpPhase==phase &&
                    items.Length==keys.Length && items.All(i=>i.IsEnabled&&i.IsCheckable) &&
                    items.Select((i,index)=>i.IsChecked==(keys[index]==phase)).All(match=>match),
                    "actual phase list/checked original differs");
                opened.IsOpen=false;opened=null;watch=null;
                Idle();
            }

            testPhase="ordinary_idle";
            var estimate=Open(Document);
            var button=Named<Button>(estimate,"PhaseButton");
            Menu(estimate,button);
            var phaseLabel=Named<TextBlock>(estimate,"PhaseButtonText").Text;
            Console.WriteLine("FINAL_QA_KP_PHASE_IDLE actual_menu=true items=6 checked_native=true");

            grid=Named<DataGrid>(estimate,"EstimateGrid");
            var row=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp);
            var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&c.SortMemberPath=="qty");
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
            if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
            Need(cell is not null,"actual quantity cell not realized");
            testPhase="ordinary_active_editor";
            GridEditingChecks.Click(cell!,1);
            Need(!cell!.IsEditing,"single click opened editor unexpectedly");
            GridEditingChecks.Click(cell,2);
            Program.PumpUntil(()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is
                {IsReadOnly:false}&&!HeaderReady(estimate),"actual active quantity editor/header guard");
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))!;
            var original=editor.Text;
            var status=Named<TextBlock>(main,"StatusText");
            Idle();
            var natural=button.IsEnabled;
            var command=CommandState(button);
            CommandManager.InvalidateRequerySuggested();
            Idle();
            var requeried=button.IsEnabled;
            Need(natural==old && requeried==old && (old?command is null:command==false),
                "actual active editor phase availability differs");
            var previousCount=count;
            var blockedClick=false;
            if(old)
            {
                watch=button;opened=null;
                Invoke(button);
                Program.PumpUntil(()=>opened is not null ||
                    status.Text=="Изменение этапа подготовки недоступно: проверьте, что КП открыто, не подписано и данные обновлены.",
                    "actual old enabled inert phase click");
                Need(opened is null && count==previousCount,"active editor phase unexpectedly opened menu");
                blockedClick=true;
                watch=null;
            }
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                editor.Text==original&&!HeaderReady(estimate)&&!estimate.HasUnsettledCacheWrites &&
                Named<TextBlock>(estimate,"PhaseButtonText").Text==phaseLabel,
                "active editor or original phase changed by availability/click");
            Console.WriteLine($"FINAL_QA_KP_PHASE_ACTIVE header_ready=false natural_button={natural} queried_button={requeried} command={command} old_enabled_inert_click={blockedClick} raw_unchanged=true menu_opened=false");

            testPhase="ordinary_cancel";
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
            Idle();
            Need(button.IsEnabled,"Cancel did not naturally restore phase availability");
            Program.PumpUntil(()=>Ready(Document)&&HeaderReady(estimate)&&!GridEditInteraction.HasLayoutBlockingEdit(grid),
                "actual clean cancelled editor");
            Menu(estimate,button);
            grid=null;
            Console.WriteLine("FINAL_QA_KP_PHASE_CANCEL natural_button=true actual_menu=true items=6 checked_native=true");

            testPhase="locked_main_control";
            var locked=Open(LockedDocument);
            Need(F(locked,"_doc") is DocRow {Id:LockedDocument,Locked:true} &&
                F(locked,"_estimate") is EstimateDocument {Locked:true} &&
                Named<Button>(locked,"PhaseButton") is {Visibility:Visibility.Collapsed,IsVisible:false},
                "locked signed main incorrectly exposes KP preparation phase");
            Console.WriteLine("FINAL_QA_KP_PHASE_LOCKED_MAIN native_locked=true phase_collapsed=true");

            var after=Native();
            var lockedAfter=ReadLocked(cs,nonce,lockedBefore.Cursor);
            Need(after.Journal==before.Journal && after.Cursor.IsSameCompletedCheckpoint(before.Cursor) &&
                after.Metadata==before.Metadata && after.Basis.Identity.SameNative(before.Basis.Identity) &&
                after.Basis.Controls==before.Basis.Controls && after.Basis.Row==before.Basis.Row &&
                after.IncomingBase==before.IncomingBase && SqlLinkedFinancialGraph.Same(before.Graph,after.Graph) &&
                lockedAfter.Header==lockedBefore.Header && lockedAfter.Cursor.IsSameCompletedCheckpoint(lockedBefore.Cursor) &&
                SqlLinkedFinancialGraph.Same(lockedBefore.Graph,lockedAfter.Graph) && !File.Exists(meta.ReportPath),
                "actual phase menus/cancel altered native header or original graphs");
            Console.WriteLine("FINAL_QA_KP_PHASE_GATE_RESULT actual_menus=2 actual_phase_item_clicks=0 writes=0 native_originals_exact=true meta_rev=0 journal=0->0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_KP_PHASE_GATE FAIL phase="+testPhase+" "+ex);return 1;}
        finally
        {
            if(opened is not null)opened.IsOpen=false;
            watch=null;
            if(grid is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
