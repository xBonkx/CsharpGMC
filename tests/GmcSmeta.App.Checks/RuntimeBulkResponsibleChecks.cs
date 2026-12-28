using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real mounted procurement Status/More menus on one newly seeded LocalDB.
// No direct business write: every operation comes from the actual UI handler.
internal static class RuntimeBulkResponsibleChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    { if(!condition)throw new InvalidOperationException("RESPONSIBLE MENU: "+why); }
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException("Missing "+key);
    private static T Member<T>(object target,string name)=>(T)(target.GetType().GetField(name,Members)?.GetValue(target)
        ??target.GetType().GetProperty(name,Members)?.GetValue(target)??throw new InvalidOperationException("Missing "+name));
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"actual button disabled");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
    private static long[] Ids(string key)=>Env(key).Split(',').Select(long.Parse).ToArray();
    private sealed record Native(long Journal,long FirstAudit,long SecondAudit,long PeerAudit,string First,string Second,string Peer,
        string Procurements,string Positions,string Systems,string Document,string Object,string Movements,string Shipments,string Acts);

    private static Native ReadNative(string cs,string nonce,Guid epoch,Guid database,int document,long owner,long[] positions,long[] procurements)
        =>SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
        {
            using var sql=new SqlCommand("""
                SELECT p.id,pr.id,pr.responsible FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN dbo.procurement pr ON pr.position_id=p.id WHERE sy.contract_id=@doc ORDER BY p.[order],p.id;
                SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),rs.database_guid,protocol.epoch,
                    (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p0),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p1),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p2),
                    (SELECT pr.id,pr.position_id,pr.supplier_id,pr.source,pr.stage,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,
                        CONVERT(binary(8),pr.cost_price) AS cost_price,
                        CASE WHEN pr.id IN (@r0,@r1) THEN NULL ELSE pr.responsible END responsible,
                        pr.replacement,pr.direct_to_site,pr.note,pr.buy_name,
                        CASE WHEN pr.id IN (@r0,@r1) THEN NULL ELSE pr.updated_at END updated_at,
                        CASE WHEN pr.id IN (@r0,@r1) THEN NULL ELSE pr.updated_by END updated_by
                     FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                     WHERE sy.contract_id=@doc ORDER BY pr.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@doc ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT c.* FROM dbo.contracts c WHERE c.id=@doc FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT o.* FROM dbo.objects o WHERE o.id=@obj FOR JSON PATH,INCLUDE_NULL_VALUES),
                    COALESCE((SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@doc ORDER BY m.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'),
                    COALESCE((SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@doc ORDER BY sl.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'),
                    COALESCE((SELECT al.* FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@doc ORDER BY al.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')
                FROM dbo.gmc_write_protocol protocol,sys.database_recovery_status rs
                WHERE protocol.id=1 AND rs.database_id=DB_ID() AND EXISTS(
                     SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                     WHERE c.id=@doc AND o.id=@obj AND c.name=@title AND c.kind=N'kp' AND c.locked=0
                       AND c.company_id IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                       AND c.stage_of IS NULL AND o.archived=0);
                """,conn,tx);
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            sql.Parameters.Add("@obj",SqlDbType.BigInt).Value=owner;
            sql.Parameters.Add("@title",SqlDbType.NVarChar,255).Value="S1 bulk responsible KP "+nonce;
            for(var i=0;i<3;i++){sql.Parameters.Add("@p"+i,SqlDbType.BigInt).Value=positions[i];
                sql.Parameters.Add("@r"+i,SqlDbType.BigInt).Value=procurements[i];}
            using var r=SqlReadCancellation.ExecuteReader(sql,ct);var values=new string[3];
            for(var i=0;i<3;i++)
            {Need(r.Read()&&r.GetInt64(0)==positions[i]&&r.GetInt64(1)==procurements[i],"native row/physical procurement identity changed");
                values[i]=r.GetString(2);}
            Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&r.GetGuid(1)==database&&r.GetGuid(2)==epoch,
                "unexpected native GUID/epoch/owner");
            var state=new Native(r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),values[0],values[1],values[2],
                r.GetString(7),r.GetString(8),r.GetString(9),r.GetString(10),r.GetString(11),r.GetString(12),r.GetString(13),r.GetString(14));
            Need(!r.Read()&&!r.NextResult(),"unexpected native shape");return state;
        },default);

    private static void VerifyReceipt(string cs,string nonce,Guid session,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult result,long[] ids,string[] before,string[] after)
    {
        var intent=prepared.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
        Need(!result.AlreadyRecorded&&prepared.Adapter is SqlProcurementFieldCommand {Field:SqlProcurementField.Responsible}&&
            intent.AtomicGroupId is not null&&receipt.Changes.Count==2,"one new exact responsible group receipt required");
        for(var i=0;i<2;i++)
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Procurement,ids[i],"responsible");
            var change=receipt.Changes.Single(c=>c.Target==target);
            Need(change.Before.MatchesNative(before[i])&&change.After.MatchesNative(after[i]),"exact individual native receipt values");
        }
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
        sql.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=sql.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"exact durable own receipt");
        Need(SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable receipt changed");
    }

    private delegate bool WindowVisitor(nint window,nint state);
    [DllImport("kernel32.dll")]private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")]private static extern bool EnumThreadWindows(uint thread,WindowVisitor visitor,nint state);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")]private static extern nint GetDlgItem(nint window,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint window,StringBuilder title,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint window,StringBuilder name,int capacity);
    [DllImport("user32.dll")]private static extern bool PostMessage(nint window,uint message,nint wParam,nint lParam);

    private static void ConfirmClear(Window owner,Action open,bool yes)
    {
        var ownerHandle=new WindowInteropHelper(owner).Handle;var thread=GetCurrentThreadId();bool handled=false;
        var timer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(35)};
        timer.Tick+=(_,_)=>EnumThreadWindows(thread,(window,_)=>
        {
            var title=new StringBuilder(128);var kind=new StringBuilder(32);
            if(!IsWindowVisible(window)||GetWindow(window,4)!=ownerHandle||
                GetWindowText(window,title,title.Capacity)==0||title.ToString()!="Ответственный"||
                GetClassName(window,kind,kind.Capacity)==0||kind.ToString()!="#32770")return true;
            int id=yes?6:7;var button=GetDlgItem(window,id);
            Need(button!=0&&IsWindowVisible(button),"reviewed confirmation button missing");
            handled=PostMessage(window,0x0111,id,button);timer.Stop();return false;
        },0);
        timer.Start();
        try {open();Need(handled,"actual exact owned confirmation did not open");}
        finally {timer.Stop();}
    }

    internal static int Run()
    {
        Application? app=null;ProcurementWindow? window=null;
        var profile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES","isolated test only");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");var nonce=Env("GMC_S01_TAB_NONCE");
            var epoch=Guid.Parse(Env("GMC_S01_TAB_EPOCH"));var guid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
            var document=int.Parse(Env("GMC_RESPONSIBLE_DOCUMENT"));var owner=long.Parse(Env("GMC_RESPONSIBLE_OBJECT"));
            var positions=Ids("GMC_RESPONSIBLE_ROWS");var procurements=Ids("GMC_RESPONSIBLE_PROCUREMENTS");
            Need(document>0&&owner>0&&positions.Length==3&&procurements.Length==3&&positions.Distinct().Count()==3&&
                procurements.Distinct().Count()==3&&positions.All(id=>id>0)&&procurements.All(id=>id>0)&&epoch!=Guid.Empty&&guid!=Guid.Empty,
                "exact seed identities required");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.ObjectId==owner&&d.Kind=="kp"&&d.CompanyId is null&&
                d.Name=="S1 bulk responsible KP "+nonce&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&!d.Locked&&d.BaseContractId is null&&
                d.LegalIdentity?.AgreementId is null),"exact ordinary owner");
            Native Read()=>ReadNative(cs,nonce,epoch,guid,document,owner,positions,procurements);
            var initial=Read();
            Need(initial is {Journal:0,FirstAudit:0,SecondAudit:0,PeerAudit:0,First:" Old A ",Second:"Old B",Peer:"Independent peer"},
                "fresh unconsumed J0 three exact responsible values");
            var marker=Path.GetFullPath(Env("GMC_RESPONSIBLE_ONCE"));
            Need(string.Equals(Path.GetPathRoot(marker),@"D:\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(Path.GetDirectoryName(marker))&&
                !File.Exists(marker),"fresh one-shot marker required");
            using(var once=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { using var writer=new StreamWriter(once);writer.Write($"{guid:D} {nonce} {epoch:D} {document}"); }
            DemoMode.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Path.GetTempPath(),"responsible-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new ProcurementWindow(cs,document,"S01 bulk responsible",lease.Nonce,lease.Cursor,
                reportObjectId:checked((int)owner),scopedReportOwner:()=>lease.Cursor)
                {ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1250,Height=820};
            var pane=(ProcurementPane)((ContentControl)window.FindName("InlinePaneHost")).Content;
            window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Member<bool>(pane,"ScopedBuyReportReady");
            Program.PumpUntil(Ready,"complete exact procurement view");
            var grid=(DataGrid)pane.FindName("BuyGrid");var status=(Button)pane.FindName("ProcurementStatusButton");
            var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            ProcurementPreviewRow Row(long id)=>grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            var session=Member<Guid>(pane,"_scopedBuySession");var operations=new HashSet<Guid>();
            Need(Basis() is {WriteScope:true,ProjectionAdmitted:true,ReviewedRows:null} basis&&basis.Snapshot.Rows.Count==3&&
                positions.Select((id,i)=>basis.Originals[(id,SqlProcurementField.Responsible)].ProcurementId==procurements[i]).All(x=>x),
                "actual visible captured native three rows");

            void Choose(Button button,string title,Action<Action>? around=null)
            {
                var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
                var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,title));
                Need(item.IsEnabled&&ReferenceEquals(menu.PlacementTarget,button),"actual menu action not admitted: "+title);
                menu.IsOpen=false;
                void Fire()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
                if(around is null)Fire();else around(Fire);
            }
            void SelectPair()
            {
                Need(GridSelectionScope.SelectRows(grid,positions.Take(2).Select(Row)),"actual pair selection");
                Program.PumpUntil(()=>status.IsEnabled&&GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>()
                    .Select(r=>r.PositionId).Order().SequenceEqual(positions.Take(2).Order()),"current selected ordinary pair");
            }
            void Set(string input,bool save)
            {
                SelectPair();
                Choose(status,"Ответственный для выделенных…",open=>CostTabToolbarChecks.OpenModal<PromptDialog>(open,dialog=>
                {
                    Need(dialog.Owner==window&&dialog.Title=="Ответственный","exact own prompt");
                    CostTabToolbarChecks.Walk<TextBox>(dialog).Single().Text=input;
                    var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,save?"Сохранить":"Отмена"));
                    Need(!save||!button.IsDefault,"bulk default action must remain disabled");Click(button);
                }));
            }
            void Clear(bool yes)
            {
                SelectPair();
                Choose(status,"Снять ответственного…",open=>ConfirmClear(window,open,yes));
            }
            void Check(string label,int journal,int undo,int redo,bool historyUndo,string[] before,string[] after)
            {
                Program.PumpUntil(()=>Ready()&&History(true).Count==undo&&History(false).Count==redo&&pane.CanUseOwnHistoryToolbar(historyUndo),
                    label+" exact receipt/readback/history");
                var step=History(historyUndo)[History(historyUndo).Count-1]!;
                var prepared=Member<SqlWritePreparedCommand>(step,"Command");var result=Member<SqlWriteExecutionResult>(step,"Result");
                VerifyReceipt(cs,nonce,session,prepared,result,procurements,before,after);
                Need(operations.Add(prepared.Intent.OperationId),"duplicate operation; do not replay");
                var actual=Read();
                Need(actual==(initial with {Journal=journal,FirstAudit=journal,SecondAudit=journal,First=after[0],Second=after[1]}),
                    "native selected/peer or collateral evidence changed: "+label);
                Need(Row(positions[0]).Responsible==after[0]&&Row(positions[1]).Responsible==after[1]&&Row(positions[2]).Responsible==initial.Peer,
                    "actual WPF row values not exact after confirmed readback");
                Console.WriteLine($"RESPONSIBLE_MENU action={label} journal={journal} native_exact=true own_receipt=true peer_retained=true");
            }
            void HistoryAction(bool undo)=>Choose(more,undo?"Отменить мою правку закупок":"Повторить мою правку закупок");
            string[] old=[initial.First,initial.Second], assigned=["S1 assigned responsible","S1 assigned responsible"], empty=["",""];
            Set("Cancel this draft",false);Need(Read()==initial&&Ready(),"cancelled draft wrote");
            Set("",true);Need(Read()==initial&&Ready(),"blank set wrote");
            Set("S1 assigned responsible",true);Check("set",1,1,0,true,old,assigned);
            Set("S1 assigned responsible",true);Need(Read().Journal==1&&Ready(),"unchanged set wrote");
            HistoryAction(true);Check("undo-set",2,0,1,false,assigned,old);
            HistoryAction(false);Check("redo-set",3,1,0,true,old,assigned);
            Clear(false);Need(Read().Journal==3&&Ready(),"cancelled clear wrote");
            Clear(true);Check("clear",4,2,0,true,assigned,empty);
            HistoryAction(true);Check("undo-clear",5,1,1,false,empty,assigned);
            HistoryAction(true);Check("restore",6,0,2,false,assigned,old);
            Need(operations.Count==6&&!File.Exists(guard.ReportPath),"legacy meta.rev or missing unique operations");
            window.Close();Need(!window.IsVisible,"settled window did not close");
            Console.WriteLine("RESPONSIBLE_MENU_RESULT real_mounted_wpf=true actual_set_clear=true cancel_blank_noop=true own_undo_redo=true native_restore=true retained_peer=true journal=0->6 meta_rev=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally {EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}
