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

// Native actual header export menu only. No menu item is invoked, no file
// picker opens and no document or filesystem export is created.
internal static class RuntimeFinalQaKpExportGateChecks
{
    private const int Document=39,Owner=13,LockedDocument=4,LockedOwner=4;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_KP_EXPORT_GATE: "+why);
    }

    private static T Named<T>(FrameworkElement root,string name) where T:class =>
        root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    private sealed record Native(DocRow Kp,DocRow Locked,SqlLinkedFinancialGraph.Snapshot KpGraph,
        SqlLinkedFinancialGraph.Snapshot LockedGraph,SqlWriteFeedCursor Cursor,long Journal);

    private static Native ReadNative(string cs,string nonce,SqlWriteFeedCursor floor)
    {
        return Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            var kp=Workspace.ReadDocumentMetadata(conn,Document,ct,tx);
            var locked=Workspace.ReadDocumentMetadata(conn,LockedDocument,ct,tx);
            Need(kp is {Id:Document,ObjectId:Owner,CompanyId:2,Kind:"kp",Locked:false,IsStage:false,
                StageRest:false,IsKpArchived:false,BaseContractId:null,LegalIdentity.AgreementId:null} &&
                locked is {Id:LockedDocument,ObjectId:LockedOwner,CompanyId:2,Kind:"main",Locked:true,
                IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,LegalIdentity.AgreementId:2},
                "exact ordinary and locked native document owners differ");
            // Metadata is intentionally header-only; independently prove the
            // original physical position count in this same native snapshot.
            using(var size=conn.CreateCommand())
            {
                size.Transaction=tx;
                size.CommandText="SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc";
                var parameter=size.CreateParameter();
                parameter.ParameterName="@doc";
                parameter.DbType=System.Data.DbType.Int32;
                parameter.Value=Document;
                size.Parameters.Add(parameter);
                Need((long)size.ExecuteScalar()! ==16,"ordinary native physical positions differ");
            }
            var kpGraph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
            var lockedGraph=SqlLinkedFinancialGraph.Read(conn,tx,LockedDocument);
            Need(kpGraph.HasCompleteNativeSnapshot && !kpGraph.HasOtherContract && lockedGraph.HasCompleteNativeSnapshot,
                "complete native document graph required");
            using var journal=conn.CreateCommand();
            journal.Transaction=tx;
            journal.CommandText="SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations";
            return new Native(kp!,locked!,kpGraph,lockedGraph,cursor,(long)journal.ExecuteScalar()!);
        },CancellationToken.None));
    }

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
        var phase="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_KP_EXPORT_EXPECT");
            Need(expectation is "old-enabled" or "fixed-disabled","explicit old/fixed expectation required");
            var old=expectation=="old-enabled";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16},
                "exact supplied opening card position count differs");
            var cs=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var before=ReadNative(cs,nonce,lease.Cursor);
            Need(before.Journal==0 && before.Cursor.IsCompletedContinuationOf(lease.Cursor),
                "pristine supplied A native snapshot required");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-export-"+Guid.NewGuid().ToString("N"));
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
                Need(button.IsVisible&&button.IsEnabled,"actual header export is inaccessible");
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            }

            void Menu(EstimateView page,Button button,bool kp)
            {
                Idle();
                CommandManager.InvalidateRequerySuggested();
                Program.PumpUntil(()=>button.IsEnabled,"settled actual export availability");
                Need(old?button.Command is null:CommandState(button)==true,"actual command admission differs from requested expectation");
                watch=button;opened=null;var previous=count;
                Invoke(button);
                Program.PumpUntil(()=>opened is not null,"actual export popup Opened");
                Need(opened is {IsOpen:true} && count==previous+1 && ReferenceEquals(opened.PlacementTarget,button),
                    "actual export popup placement/duplicate menu differs");
                var items=opened!.Items.OfType<MenuItem>().ToArray();
                var snapshot=(EstimateDocument)F(page,"_estimate")!;
                Need(items.Length==(kp?6:4) && items.Take(items.Length-1).All(i=>i.IsEnabled) &&
                    items[^1].IsEnabled==(snapshot.SmrMode=="pos") &&
                    items[0].Header is string excel && excel.StartsWith("Excel",StringComparison.Ordinal) &&
                    items[1].Header is string pdf && pdf.StartsWith("PDF",StringComparison.Ordinal),
                    "actual current export menu modes/availability differ");
                opened.IsOpen=false;opened=null;watch=null;
                Idle();
            }

            phase="ordinary_idle";
            var estimate=Open(Document);
            var button=Named<Button>(estimate,"ExportButton");
            Menu(estimate,button,true);
            Console.WriteLine("FINAL_QA_KP_EXPORT_IDLE actual_menu=true items=6 no_picker=true");

            grid=Named<DataGrid>(estimate,"EstimateGrid");
            var row=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp);
            var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&c.SortMemberPath=="qty");
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
            if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
            Need(cell is not null,"actual quantity cell not realized");
            phase="ordinary_active_editor";
            GridEditingChecks.Click(cell!,1);
            Need(!cell!.IsEditing,"single click opened editor unexpectedly");
            GridEditingChecks.Click(cell,2);
            Program.PumpUntil(()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is
                {IsReadOnly:false}&&!estimate.CanTransferDocument,"actual double-click quantity editor");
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
                "actual active editor export availability differs");
            var previousCount=count;
            var blockedClick=false;
            if(old)
            {
                watch=button;opened=null;
                Invoke(button);
                Program.PumpUntil(()=>opened is not null || status.Text=="Дождитесь сохранения и сверки перед экспортом КП.",
                    "actual old enabled inert export click");
                Need(opened is null && count==previousCount,"active editor export unexpectedly opened a menu");
                blockedClick=true;
                watch=null;
            }
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                editor.Text==original&&!estimate.CanTransferDocument&&!estimate.HasUnsettledCacheWrites,
                "active editor changed by export availability/click");
            Console.WriteLine($"FINAL_QA_KP_EXPORT_ACTIVE transfer=false natural_button={natural} queried_button={requeried} command={command} old_enabled_inert_click={blockedClick} raw_unchanged=true menu_opened=false");

            phase="ordinary_cancel";
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
            Idle();
            var cancelNatural=button.IsEnabled;
            Need(cancelNatural,"Cancel did not naturally restore header export availability");
            Program.PumpUntil(()=>Ready(Document)&&!GridEditInteraction.HasLayoutBlockingEdit(grid),"actual clean cancelled editor");
            Menu(estimate,button,true);
            grid=null;
            Console.WriteLine("FINAL_QA_KP_EXPORT_CANCEL natural_button=true actual_menu=true items=6 no_picker=true");

            phase="locked_readonly";
            var locked=Open(LockedDocument);
            Need(F(locked,"_doc") is DocRow {Id:LockedDocument,Locked:true} &&
                F(locked,"_estimate") is EstimateDocument {Locked:true},"exact actual locked editor owner missing");
            var lockedButton=Named<Button>(locked,"ExportButton");
            Menu(locked,lockedButton,false);
            Console.WriteLine("FINAL_QA_KP_EXPORT_LOCKED actual_menu=true native_locked=true items=4 no_picker=true");

            var after=ReadNative(cs,nonce,before.Cursor);
            Need(after.Journal==before.Journal && after.Cursor.IsSameCompletedCheckpoint(before.Cursor) &&
                after.Kp==before.Kp && after.Locked==before.Locked &&
                SqlLinkedFinancialGraph.Same(before.KpGraph,after.KpGraph) &&
                SqlLinkedFinancialGraph.Same(before.LockedGraph,after.LockedGraph) &&
                !File.Exists(meta.ReportPath) && F(main,"_kpExportInProgress") is false,
                "actual export menu or cancelled editor changed native originals");
            Console.WriteLine("FINAL_QA_KP_EXPORT_GATE_RESULT actual_menus=3 ordinary_locked_preserved=true actual_file_picker=0 export_writes=0 native_originals_exact=true meta_rev=0 journal=0->0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_KP_EXPORT_GATE FAIL phase="+phase+" "+ex);return 1;}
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
