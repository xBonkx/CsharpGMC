using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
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
        string FirstStage,string SecondStage,string PeerStage,string Procurements,string Positions,string Systems,string Document,string Object,string Movements,string Shipments,string Acts);

    private static Native ReadNative(string cs,string nonce,Guid epoch,Guid database,int document,long owner,long[] positions,long[] procurements,SqlProcurementField field,string kind)
        =>SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
        {
            using var sql=new SqlCommand("""
                SELECT p.id,pr.id,CASE WHEN @replacement=1 THEN pr.replacement WHEN @note=1 THEN pr.note WHEN @order=1 THEN pr.order_ref WHEN @invoice=1 THEN pr.invoice_ref ELSE pr.responsible END,pr.stage FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN dbo.procurement pr ON pr.position_id=p.id WHERE sy.contract_id=@doc ORDER BY p.[order],p.id;
                SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),rs.database_guid,protocol.epoch,
                    (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p0),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p1),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p2),
                    (SELECT pr.id,pr.position_id,pr.supplier_id,pr.source,
                        CASE WHEN @order=1 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.stage END stage,
                        CASE WHEN @order=1 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.order_ref END order_ref,
                        CASE WHEN @invoice=1 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.invoice_ref END invoice_ref,pr.paid_date,pr.due_date,
                        CONVERT(binary(8),pr.cost_price) AS cost_price,
                        CASE WHEN @invoice=0 AND @order=0 AND @note=0 AND @replacement=0 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.responsible END responsible,
                        CASE WHEN @replacement=1 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.replacement END replacement,pr.direct_to_site,
                        CASE WHEN @note=1 AND pr.id IN (@r0,@r1) THEN NULL ELSE pr.note END note,pr.buy_name,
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
            sql.Parameters.Add("@title",SqlDbType.NVarChar,255).Value=$"S1 bulk {kind.ToLowerInvariant()} KP "+nonce;
            sql.Parameters.Add("@invoice",SqlDbType.Bit).Value=field==SqlProcurementField.InvoiceRef;
            sql.Parameters.Add("@order",SqlDbType.Bit).Value=field==SqlProcurementField.OrderRef;
            sql.Parameters.Add("@note",SqlDbType.Bit).Value=field==SqlProcurementField.Note;
            sql.Parameters.Add("@replacement",SqlDbType.Bit).Value=field==SqlProcurementField.Replacement;
            for(var i=0;i<3;i++){sql.Parameters.Add("@p"+i,SqlDbType.BigInt).Value=positions[i];
                sql.Parameters.Add("@r"+i,SqlDbType.BigInt).Value=procurements[i];}
            using var r=SqlReadCancellation.ExecuteReader(sql,ct);var values=new string[3];var stages=new string[3];
            for(var i=0;i<3;i++)
            {Need(r.Read()&&r.GetInt64(0)==positions[i]&&r.GetInt64(1)==procurements[i],"native row/physical procurement identity changed");
                values[i]=r.GetString(2);stages[i]=r.GetString(3);}
            Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&r.GetGuid(1)==database&&r.GetGuid(2)==epoch,
                "unexpected native GUID/epoch/owner");
            var state=new Native(r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),values[0],values[1],values[2],
                stages[0],stages[1],stages[2],r.GetString(7),r.GetString(8),r.GetString(9),r.GetString(10),r.GetString(11),r.GetString(12),r.GetString(13),r.GetString(14));
            Need(!r.Read()&&!r.NextResult(),"unexpected native shape");return state;
        },default);

    private static void VerifyReceipt(string cs,string nonce,Guid session,SqlWritePreparedCommand prepared,
        SqlWriteExecutionResult result,long[] ids,string[] before,string[] after,SqlProcurementField field,string[] stagesBefore,string[] stagesAfter)
    {
        var intent=prepared.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
        Need(!result.AlreadyRecorded&&prepared.Adapter is SqlProcurementFieldCommand command&&command.Field==field&&
            intent.AtomicGroupId is not null&&receipt.Changes.Count==(field==SqlProcurementField.OrderRef?4:2),"one exact group receipt required");
        for(var i=0;i<2;i++)
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Procurement,ids[i],SqlProcurementFieldPolicy.Column(field));
            var change=receipt.Changes.Single(c=>c.Target==target);
            Need(change.Before.MatchesNative(before[i])&&change.After.MatchesNative(after[i]),"exact individual native receipt values");
            if(field==SqlProcurementField.OrderRef)
            {
                var stage=receipt.Changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,ids[i],"stage"));
                Need(stage.Before.MatchesNative(stagesBefore[i])&&stage.After.MatchesNative(stagesAfter[i]),
                    "exact order companion stage receipt");
            }
        }
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
        sql.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=sql.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"exact durable own receipt");
        Need(SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable receipt changed");
    }

    internal static int Run(SqlProcurementField field=SqlProcurementField.Responsible)
    {
        Application? app=null;ProcurementWindow? window=null;
        var profile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES","isolated test only");
            var cs=Env("GMC_SMETA_SQL_CONNECTION");var nonce=Env("GMC_S01_TAB_NONCE");
            var epoch=Guid.Parse(Env("GMC_S01_TAB_EPOCH"));var guid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
            var kind=field switch
            {
                SqlProcurementField.OrderRef=>"ORDER",SqlProcurementField.InvoiceRef=>"INVOICE",
                SqlProcurementField.Responsible=>"RESPONSIBLE",SqlProcurementField.Note=>"NOTE",SqlProcurementField.Replacement=>"REPLACEMENT",_=>throw new ArgumentOutOfRangeException(nameof(field))
            };
            var order=field==SqlProcurementField.OrderRef;var invoice=field==SqlProcurementField.InvoiceRef;
            var note=field==SqlProcurementField.Note;var replacement=field==SqlProcurementField.Replacement;
            var multiline=note||replacement;var useContext=order||invoice||multiline;var prefix="GMC_"+kind+"_";
            var caption=replacement?"Замена":note?"Примечание закупки":order?"Номер заказа":invoice?"Номер счёта":"Ответственный";
            var setTitle=caption+" для выделенных…";
            var clearTitle=replacement?"Очистить замену…":note?"Очистить примечание закупки…":order?"Очистить номер заказа…":invoice?"Очистить номер счёта…":"Снять ответственного…";
            var clearBody=replacement?"Очистить замену у выбранных 2 позиций? Заполнено: 2. Примечание останется без изменений.":note?"Очистить примечание закупки у выбранных 2 позиций? Заполнено: 2. Замена останется без изменений.":
                order?"Очистить номер заказа у выбранных 2 позиций? Заполнено: 2. Этапы закупок не изменятся.":
                invoice?"Очистить номер счёта у выбранных 2 позиций? Заполнено: 2.":
                "Снять ответственного у выбранных 2 позиций? Назначено: 2.";
            var value=replacement?"S1 assigned replacement\r\n"+new string('R',160)+"\r\nAlternative":note?"S1 assigned note\r\nЗаявка\r\nNext line":"S1 assigned "+kind.ToLowerInvariant();
            var document=int.Parse(Env(prefix+"DOCUMENT"));var owner=long.Parse(Env(prefix+"OBJECT"));
            var positions=Ids(prefix+"ROWS");var procurements=Ids(prefix+"PROCUREMENTS");
            Need(document>0&&owner>0&&positions.Length==3&&procurements.Length==3&&positions.Distinct().Count()==3&&
                procurements.Distinct().Count()==3&&positions.All(id=>id>0)&&procurements.All(id=>id>0)&&epoch!=Guid.Empty&&guid!=Guid.Empty,
                "exact seed identities required");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.ObjectId==owner&&d.Kind=="kp"&&d.CompanyId is null&&
                d.Name==$"S1 bulk {kind.ToLowerInvariant()} KP "+nonce&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&!d.Locked&&d.BaseContractId is null&&
                d.LegalIdentity?.AgreementId is null),"exact ordinary owner");
            Native Read()=>ReadNative(cs,nonce,epoch,guid,document,owner,positions,procurements,field,kind);
            var initial=Read();
            Need(initial is {Journal:0,FirstAudit:0,SecondAudit:0,PeerAudit:0}&&
                initial.First==(replacement?" Old REPL A \nline A \r\n tail A ":note?" Old NOTE A \nline A \r\n tail A ":order?" Old ORD A ":invoice?" Old INV A ":" Old A ")&&
                initial.Second==(replacement?"Old REPL B\r\nline B":note?"Old NOTE B\r\nline B":order?"Old ORD B":invoice?"Old INV B":"Old B")&&
                initial.Peer==(replacement?"Independent peer replacement\r\nretained line":note?"Independent peer note\r\nretained line":order?"Independent peer order":invoice?"Independent peer invoice":"Independent peer")&&
                initial.FirstStage=="plan"&&initial.SecondStage==(order?"paid":"plan")&&initial.PeerStage==(order?"skip":"plan"),
                "fresh unconsumed J0 three exact native text values");
            var marker=Path.GetFullPath(Env(prefix+"ONCE"));
            Need(string.Equals(Path.GetPathRoot(marker),@"D:\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(Path.GetDirectoryName(marker))&&
                !File.Exists(marker),"fresh one-shot marker required");
            using(var once=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { using var writer=new StreamWriter(once);writer.Write($"{guid:D} {nonce} {epoch:D} {document}"); }
            IsolatedProfile.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Path.GetTempPath(),kind.ToLowerInvariant()+"-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new ProcurementWindow(cs,document,"S01 bulk "+kind,lease.Nonce,lease.Cursor,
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
                positions.Select((id,i)=>basis.Originals[(id,field)].ProcurementId==procurements[i]).All(x=>x),
                "actual visible captured native three rows");

            void ChooseItem(ContextMenu menu,FrameworkElement target,string title,Action<Action>? around)
            {
                var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,title));
                Need(item.IsEnabled&&ReferenceEquals(menu.PlacementTarget,target),"actual menu action not admitted: "+title);
                menu.IsOpen=false;
                void Fire()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
                if(around is null)Fire();else around(Fire);
            }
            void Choose(Button button,string title,Action<Action>? around=null)=>
                ChooseItem(CostTabToolbarChecks.OpenMenu(button,()=>Click(button)),button,title,around);
            void SelectPair()
            {
                Need(GridSelectionScope.SelectRows(grid,positions.Take(2).Select(Row)),"actual pair selection");
                Program.PumpUntil(()=>status.IsEnabled&&GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>()
                    .Select(r=>r.PositionId).Order().SequenceEqual(positions.Take(2).Order()),"current selected ordinary pair");
            }
            void ChooseBulk(string title,Action<Action> around,bool context)
            {
                if(!context){Choose(status,title,around);return;}
                var row=Row(positions[0]);var column=grid.Columns.First(c=>c.Visibility==Visibility.Visible);
                grid.ScrollIntoView(row,column);grid.UpdateLayout();
                grid.CurrentCell=new DataGridCellInfo(row,column);grid.Focus();SelectPair();
                var current=ContextMenuTarget.KeyboardCell(grid);
                Need(current.IsValid&&ReferenceEquals(current.Item,row),"exact selected cell keyboard context target");
                var menu=Member<ContextMenu>(pane,"MovementMenu");
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
                    null,[grid,true,-1d,-1d],null)!;
                grid.RaiseEvent(args);Need(args.Handled,"actual BuyGrid ContextMenuOpening did not reach pane");
                Program.PumpUntil(()=>menu.IsOpen,"actual selected row context menu");
                Need(GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>().Select(r=>r.PositionId).Order()
                    .SequenceEqual(positions.Take(2).Order()),"context menu changed exact selected pair");
                Console.WriteLine($"{kind}_MENU actual_grid_context=true exact_pair=true");
                ChooseItem(menu,grid,title,around);
            }
            void Set(string? input,bool save,bool context=false)
            {
                SelectPair();
                ChooseBulk(setTitle,open=>CostTabToolbarChecks.OpenModal<PromptDialog>(open,dialog=>
                {
                    Need(dialog.Owner==window&&dialog.Title==caption,"exact own prompt");
                    if(order)Need(CostTabToolbarChecks.Walk<TextBlock>(dialog).Any(t=>
                        t.Text.Contains("остальные этапы сохранятся.",StringComparison.Ordinal)),
                        "actual order prompt omitted the existing automatic stage rule");
                    var editor=CostTabToolbarChecks.Walk<TextBox>(dialog).Single();
                    if(multiline)Need(editor.AcceptsReturn&&editor.TextWrapping==TextWrapping.Wrap&&
                        editor.VerticalScrollBarVisibility==ScrollBarVisibility.Auto&&
                        CostTabToolbarChecks.Walk<TextBlock>(dialog).Any(t=>t.Text.Contains(replacement?"Примечание и другие реквизиты не изменятся.":"Замена и другие реквизиты не меняются.",StringComparison.Ordinal)),
                        "actual multi-line input or scope notice differs");
                    if(input is not null)editor.Text=input;
                    else Need(editor.Text==value,"exact previously published note/input differs; no edit");
                    if(multiline&&input==value)Need(editor.Text==value,"actual multiline input differs before Save");
                    var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,save?"Сохранить":"Отмена"));
                    Need(!save||!button.IsDefault,"bulk default action must remain disabled");Click(button);
                }),context);
            }
            void Clear(bool yes)
            {
                SelectPair();
                ChooseBulk(clearTitle,open=>RuntimeFinalQaBlankTagSaveChecks.ActWithPrompt(window,open,
                    caption,clearBody,yes?"Да":"Нет",defaultAnswer:"Нет"),useContext);
                Console.WriteLine($"{kind}_MENU actual_owned_styled_prompt=true clear_confirmation={(yes?"yes":"no")} default_no=true");
            }
            void Check(string label,int journal,int undo,int redo,bool historyUndo,string[] before,string[] after,string[] stagesBefore,string[] stagesAfter)
            {
                Program.PumpUntil(()=>Ready()&&History(true).Count==undo&&History(false).Count==redo&&pane.CanUseOwnHistoryToolbar(historyUndo),
                    label+" exact receipt/readback/history");
                var step=History(historyUndo)[History(historyUndo).Count-1]!;
                var prepared=Member<SqlWritePreparedCommand>(step,"Command");var result=Member<SqlWriteExecutionResult>(step,"Result");
                VerifyReceipt(cs,nonce,session,prepared,result,procurements,before,after,field,stagesBefore,stagesAfter);
                Need(operations.Add(prepared.Intent.OperationId),"duplicate operation; do not replay");
                var actual=Read();
                Need(actual==(initial with {Journal=journal,FirstAudit=journal,SecondAudit=journal,First=after[0],Second=after[1],
                    FirstStage=stagesAfter[0],SecondStage=stagesAfter[1]}),
                    "native selected/peer or collateral evidence changed: "+label);
                string Value(long id)=>replacement?Row(id).Replacement:note?Row(id).Note:order?Row(id).OrderRef:invoice?Row(id).InvoiceRef:Row(id).Responsible;
                Need(Value(positions[0])==after[0]&&Value(positions[1])==after[1]&&Value(positions[2])==initial.Peer&&
                    Row(positions[0]).Stage==stagesAfter[0]&&Row(positions[1]).Stage==stagesAfter[1]&&Row(positions[2]).Stage==initial.PeerStage,
                    "actual WPF row values not exact after confirmed readback");
                Console.WriteLine($"{kind}_MENU action={label} journal={journal} native_exact=true own_receipt=true peer_retained=true stage={stagesAfter[0]}/{stagesAfter[1]}");
            }
            void HistoryAction(bool undo)=>Choose(more,undo?"Отменить мою правку закупок":"Повторить мою правку закупок");
            string[] old=[initial.First,initial.Second], assigned=[value,value], empty=["",""];
            string[] oldStage=[initial.FirstStage,initial.SecondStage], assignedStage=order?["ordered","paid"]:oldStage;
            Native Assigned(int journal)=>initial with {Journal=journal,FirstAudit=journal,SecondAudit=journal,First=value,Second=value,
                FirstStage=assignedStage[0],SecondStage=assignedStage[1]};
            if(useContext)
            {
                Need(GridSelectionScope.SelectRows(grid,new[]{Row(positions[2])}),"actual lone peer selection");
                Program.PumpUntil(()=>status.IsEnabled,"single selected ordinary row");
                var lone=CostTabToolbarChecks.OpenMenu(status,()=>Click(status));
                Need(!lone.Items.OfType<MenuItem>().Any(item=>item.IsEnabled&&
                    (Equals(item.Header,setTitle)||Equals(item.Header,clearTitle))),"bulk text action offered for one row");
                lone.IsOpen=false;Need(Read()==initial,"single-row menu wrote");
                Console.WriteLine($"{kind}_MENU lone_bulk_refused=true journal=0");
                if(replacement)
                {
                    var detail=(TextBox)pane.FindName("ReplacementDetail");
                    Program.PumpUntil(()=>detail.IsEnabled&&detail.Text==initial.Peer,"exact single-row replacement card");
                    var published=detail.Text;detail.Text="S1 unsaved replacement draft";
                    Need((bool)pane.GetType().GetMethod("HasUnsubmittedBuyDetails",Members)!.Invoke(pane,null)!,
                        "actual manual replacement draft not tracked");
                    if(status.IsEnabled)
                    {
                        Click(status);
                        status.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        var dirty=(ContextMenu?)typeof(CostTabToolbarChecks).GetMethod("ActiveMenu",BindingFlags.Static|BindingFlags.NonPublic)!
                            .Invoke(null,[status]);
                        if(dirty is not null)
                        {
                            Need(!dirty.Items.OfType<MenuItem>().Any(item=>item.IsEnabled&&
                                (Equals(item.Header,setTitle)||Equals(item.Header,clearTitle))),"bulk replacement admitted over a manual draft");
                            dirty.IsOpen=false;
                        }
                    }
                    Need(detail.Text=="S1 unsaved replacement draft"&&Read()==initial,"menu discarded or saved unsent detail");
                    detail.Text=published;
                    Need(!(bool)pane.GetType().GetMethod("HasUnsubmittedBuyDetails",Members)!.Invoke(pane,null)!,
                        "draft restoration did not settle");
                    Console.WriteLine("REPLACEMENT_MENU manual_draft_retained=true journal=0");
                }
            }
            Set("Cancel this draft",false,context:useContext);Need(Read()==initial&&Ready(),"cancelled draft wrote");
            Set("",true);Need(Read()==initial&&Ready(),"blank set wrote");
            Set(value,true);Check("set",1,1,0,true,old,assigned,oldStage,assignedStage);
            Set(value,true);Need(Read()==Assigned(1)&&Ready(),"unchanged set wrote");
            Set(null,true);Need(Read()==Assigned(1)&&Ready(),"untouched displayed value wrote");
            HistoryAction(true);Check("undo-set",2,0,1,false,assigned,old,assignedStage,oldStage);
            HistoryAction(false);Check("redo-set",3,1,0,true,old,assigned,oldStage,assignedStage);
            Clear(false);Need(Read()==Assigned(3)&&Ready(),
                "cancelled clear wrote or changed native evidence");
            Clear(true);Check("clear",4,2,0,true,assigned,empty,assignedStage,assignedStage);
            HistoryAction(true);Check("undo-clear",5,1,1,false,empty,assigned,assignedStage,assignedStage);
            HistoryAction(true);Check("restore",6,0,2,false,assigned,old,assignedStage,oldStage);
            Need(operations.Count==6&&!File.Exists(guard.ReportPath),"legacy meta.rev or missing unique operations");
            window.Close();Need(!window.IsVisible,"settled window did not close");
            Console.WriteLine($"{kind}_MENU_RESULT real_mounted_wpf=true actual_set_clear=true cancel_blank_noop=true own_undo_redo=true native_restore=true retained_peer=true journal=0->6 meta_rev=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally {EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}
