using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only actual shell import command admission, one exact standard disposable Pilot.
// Open the real editor by the same routed single/double click as existing input checks,
// do not type or commit, do not invoke the file picker or any native writer.
internal static class RuntimeFinalQaExcelAdmissionChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A", Deployment="f760f0006bf9444e812ea1c1b722ccd9";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const int Document=39,Owner=13,Positions=16;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_EXCEL_GATE: "+why);}
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Wait<T>(Task<T> task,string why){Program.PumpUntil(()=>task.IsCompleted,why);return task.GetAwaiter().GetResult();}

    internal static int Run()
    {
        Application? app=null;MainWindow? main=null;DataGrid? grid=null;string phase="preflight";
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try
        {
            var expectation=Env("GMC_FINALQA_EXCEL_GATE_EXPECT_ACTIVE");
            Need(expectation is "old-enabled" or "fixed-disabled","diagnostic expectation must be explicit");
            bool expectedActive=expectation=="old-enabled";
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseGuid&&
                Env("GMC_COST_DEPLOYMENT")==Deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==Epoch,"wrong exact approved read-only target");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");var install=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseGuid);
            using(var check=new SqlConnection(install.ConnectionString)){check.Open();install.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default).GetAwaiter().GetResult();
            var source=lease.Documents.Single(d=>d.Id==Document);
            Need(source is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:2,Positions:Positions,LegalIdentity.AgreementId:null}&&
                source.ObjectId==Owner&&lease.Objects.Any(o=>o.Id==Owner&&!o.Archived)&&
                !lease.Documents.Any(d=>d.StageOf==Document||d.BaseContractId==Document),"exact ordinary source differs");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            main.InitializeWorkspaceNavigation();main.Show();Need(Wait(main.InitializeWorkspaceAsync(offerRetry:false),"actual runtime startup"),"startup failed");
            main.RetentionOpen(Document);var host=Named<ContentControl>(main,"PageHost");
            bool Ready()=>F(main,"_openDocumentId") is int open&&open==Document&&host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&
                !p.HasCellRecovery&&!p.HasUnsettledCacheWrites&&F(p,"_materialsPrewarmScheduled") is false&&F(p,"_estimate") is EstimateDocument d&&d.ContractId==Document;
            phase="idle";Program.PumpUntil(Ready,"actual current settled ordinary KP");
            var page=(EstimateView)host.Content;var button=Named<Button>(main,"SidebarImportButton");
            Need(button.Command is RoutedCommand&&ReferenceEquals(button.Command,main.FindResource("ShellExcelImportCommand"))&&button.IsVisible,
                "actual sidebar and shared routed command absent");
            var command=(RoutedCommand)button.Command!;
            bool CanExecute()=>command.CanExecute(button.CommandParameter,button.CommandTarget??button);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,lease.Nonce,Database,DatabaseGuid,Epoch,
                document:Document,objectId:Owner,positions:Positions,includeNumberAdmission:true);
            SqlExcelCreateCommand.Basis Capture(long owner=Owner)=>Wait(SqlExcelCreateCommand.CaptureAsync(cs,lease.Nonce,owner,
                (SqlWriteFeedCursor)F(main,"ScopedShellCursor")!),"exact read-only Excel owner/capability capture");
            var before=Native();var basis=Capture();
            Need(before.Journal==0&&before.IncomingBase==0&&basis.ObjectId==Owner&&basis.Cursor.ProtocolEpoch==Epoch&&basis.Members.Any(m=>m.Id==Document)&&
                basis.Legal.Count==0&&basis.Bases.Count==0&&F(main,"_excelCreatePending") is null&&F(main,"_excelCreateBusy") is false&&
                F(main,"SqlWritesEnabled") is false,"native default Excel kind/owner or pristine basis differs");
            // The supplied v32 fixture has no eligible legal cards in the
            // actual open object's folder, but its existing object 1/card 1
            // exercises the native timestamp, exact locked reread and common
            // AgreementCard directory mapping without issuing a document.
            phase="legal_capture";const long LegalOwner=1,LegalId=1;
            var legalBasis=Capture(LegalOwner);
            Need(legalBasis.ObjectId==LegalOwner&&legalBasis.Cursor.ProtocolEpoch==Epoch&&legalBasis.Legal is [var card]&&
                card.Target.Id==LegalId,"exact nonempty legal control is absent");
            var expected=legalBasis.Legal.Single();
            var legalProof=Wait(SqlFeedSnapshot.RunOwnedSchema32Async(cs,lease.Nonce,(conn,tx,token)=>
            {
                if(!SqlExcelCreateCommand.ReviewedLegalShape(conn,tx,token))return false;
                var unlocked=SqlExcelCreateCommand.ReadLegal(conn,tx,LegalOwner,LegalId,locked:false,token);
                var locked=SqlExcelCreateCommand.ReadLegal(conn,tx,LegalOwner,LegalId,locked:true,token);
                var other=SqlExcelCreateCommand.ReadLegal(conn,tx,Owner,LegalId,locked:true,token);
                var shared=SqlServerAgreements.Read(conn,LegalOwner,tx,token);
                return SqlExcelCreateCommand.MatchesLegal(expected,unlocked)&&
                    SqlExcelCreateCommand.MatchesLegal(expected,locked)&&other.Length==0&&
                    shared is [var same]&&same.Id==expected.Target.Id&&same.ObjectId==LegalOwner&&
                    same.Number==expected.Target.Number&&same.Date==expected.Target.Date&&same.CompanyId==expected.Target.CompanyId;
            },default),"exact native legal proof/control");
            Need(legalProof,"legal timestamp digest, native owner or shared agreement identity differs");
            var legalAgain=Capture(LegalOwner);
            Need(legalAgain.Legal.SequenceEqual(legalBasis.Legal)&&legalAgain.Members.SequenceEqual(legalBasis.Members),
                "legal native digest or owner members changed");
            Console.WriteLine("FINAL_QA_EXCEL_LEGAL PASS owner13_empty=true owner1_card1_exact=true locked_reread=true cross_owner_denied=true shared_card_exact=true repeat_digest_exact=true");
            CommandManager.InvalidateRequerySuggested();Program.PumpUntil(()=>CanExecute()&&button.IsEnabled,"idle command availability");
            Console.WriteLine("FINAL_QA_EXCEL_GATE_IDLE command=true button=true exact_native_picker_basis=true journal=0");
            grid=Named<DataGrid>(page,"EstimateGrid");
            var row=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp);
            var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&c.SortMemberPath=="qty");
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
            if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
            Need(cell is not null,"actual quantity cell not realized");
            phase="active_editor";GridEditingChecks.Click(cell!,1);
            Need(!cell!.IsEditing,"single click opened editor unexpectedly");
            GridEditingChecks.Click(cell,2);
            Program.PumpUntil(()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is {IsReadOnly:false}&&!page.CanTransferDocument,
                "actual double-click quantity editor");
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))!;
            var original=editor.Text;
            Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&!page.HasUnsettledCacheWrites&&
                F(main,"_excelCreatePending") is null&&F(main,"_excelCreateBusy") is false,"active editor owner changed or unexpected write");
            var activeCan=CanExecute();
            // Drain the already scheduled WPF input/focus requery once before
            // the explicit shared CommandManager requery. No polling/typing.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var naturalButton=button.IsEnabled;
            // Exercise the real WPF requery; no Execute and no global input.
            CommandManager.InvalidateRequerySuggested();Program.PumpUntil(()=>button.IsEnabled==activeCan,"routed availability requery");
            var queriedButton=button.IsEnabled;
            Console.WriteLine($"FINAL_QA_EXCEL_GATE_ACTIVE transfer={page.CanTransferDocument} command={activeCan} natural_button={naturalButton} queried_button={queriedButton} expected={expectedActive} raw_unchanged={editor.Text==original}");
            Need(editor.Text==original,"editor was changed by command query");
            phase="cancel_editor";grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { },System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var cancelledNatural=button.IsEnabled;
            CommandManager.InvalidateRequerySuggested();Program.PumpUntil(()=>Ready()&&CanExecute()&&button.IsEnabled&&!GridEditInteraction.HasLayoutBlockingEdit(grid),"cancelled editor re-enables routed command");
            Console.WriteLine($"FINAL_QA_EXCEL_GATE_CANCEL transfer={page.CanTransferDocument} command={CanExecute()} natural_button={cancelledNatural} queried_button={button.IsEnabled}");
            var after=Native();var final=Capture();
            Need(after.Journal==before.Journal&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&after.Metadata==before.Metadata&&
                after.Basis.Identity.SameNative(before.Basis.Identity)&&after.Basis.Row==before.Basis.Row&&after.Basis.Controls==before.Basis.Controls&&
                SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&final.ObjectNative==basis.ObjectNative&&final.VatNative==basis.VatNative&&
                final.Members.SequenceEqual(basis.Members)&&F(main,"_excelCreatePending") is null&&F(main,"_excelCreateBusy") is false,
                "read-only editor cancellation, exact folder or native graph changed");
            Need(activeCan==expectedActive&&naturalButton==expectedActive&&queriedButton==expectedActive&&cancelledNatural,
                "actual active/cancel editor import command or naturally requeried button differs from requested expectation");
            Console.WriteLine("FINAL_QA_EXCEL_GATE PASS actual idle/active/cancel, picker=0, writes=0, journal unchanged, original exact");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_EXCEL_GATE FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(grid is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            main?.Close();app?.Shutdown();
        }
    }
}
