using System.Collections;
using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One reviewed local test copy. Real mounted Buy pane, workbook parser,
// native preview/prepare, actual owned confirmation and protected queue, then
// the existing routed More/Undo/Redo actions. Only the OS file chooser is
// replaced by selection of the new private workbook; no legacy writes.
internal static class RuntimeProcurementSheetPairChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_ProcurementSheetPair2_20261228";
    private static readonly Guid DatabaseId=Guid.Parse("88196417-39d6-4b82-870d-b9b80e14584b");
    private const string FixtureRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-stage-invoice-fixture-2812e";
    private const int Document=39,ObjectId=13;
    private const long Position=16762,Procurement=2364,Peer=16764;
    private const string AppliedStage="ordered",AppliedInvoice="000731",PeerInvoice="S01-QA-KEEP-0001";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why)
    { if(!condition)throw new InvalidOperationException("S01 PROCUREMENT SHEET PAIR: "+why); }
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static T AwaitResult<T>(Task<T> task,string label)
    { Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult(); }
    private static T Member<T>(object target,string name)=>(T)(target.GetType().GetField(name,Members)?.GetValue(target)
        ??target.GetType().GetProperty(name,Members)?.GetValue(target)??throw new InvalidOperationException("Missing "+name));
    private static object? Invoke(object target,string method,params object?[] args)=>target.GetType().GetMethod(method,Members)!.Invoke(target,args);
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button b)
    {Need(b.IsEnabled&&b.IsVisible,"unavailable actual button");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
    private sealed record Native(string Stage,string Invoice,string Source,string Protected,string Positions,string Systems,
        string DocumentOwner,string ObjectOwner,string Movements,string Shipments,string Acts,long Journal);
    private static Native ReadNative(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT stage,invoice_ref,source FROM dbo.procurement WHERE id=@proc AND position_id=@position
                AND supplier_id=3 AND note=N'S01 QA preserved manual note' AND order_ref=N'S01-QA-REQUEST'
                AND replacement=N'S01 QA preserved replacement' AND due_date='20270110' AND cost_price=123.45;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                        JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(
                SELECT pr.id,pr.position_id,pr.supplier_id,pr.source,
                     CASE WHEN pr.id=@proc THEN NULL ELSE pr.stage END AS stage,
                     pr.order_ref,CASE WHEN pr.id=@proc THEN NULL ELSE pr.invoice_ref END AS invoice_ref,
                     pr.paid_date,pr.due_date,CONVERT(binary(8),pr.cost_price) AS cost_price,pr.responsible,
                     pr.replacement,pr.direct_to_site,pr.note,
                     CASE WHEN pr.id=@proc THEN NULL ELSE pr.updated_at END AS updated_at,
                     CASE WHEN pr.id=@proc THEN NULL ELSE pr.updated_by END AS updated_by,pr.buy_name
                FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@doc ORDER BY pr.id FOR JSON PATH,INCLUDE_NULL_VALUES))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT p.*,
                     CONVERT(binary(8),p.qty) AS native_qty,CONVERT(binary(8),p.price) AS native_price,
                     CONVERT(binary(8),p.purchase_price) AS native_purchase_price FROM dbo.positions p
                     JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT sy.* FROM dbo.systems sy
                     WHERE sy.contract_id=@doc ORDER BY sy.id FOR JSON PATH,INCLUDE_NULL_VALUES))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT c.* FROM dbo.contracts c
                     WHERE c.id=@doc ORDER BY c.id FOR JSON PATH,INCLUDE_NULL_VALUES))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),(SELECT o.* FROM dbo.objects o
                     WHERE o.id=@object ORDER BY o.id FOR JSON PATH,INCLUDE_NULL_VALUES))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT m.* FROM dbo.movements m
                     JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                     WHERE sy.contract_id=@doc ORDER BY m.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT sl.* FROM dbo.shipment_lines sl
                     JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                     WHERE sy.contract_id=@doc ORDER BY sl.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',CONVERT(varbinary(max),COALESCE((SELECT al.* FROM dbo.act_lines al
                     JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                     WHERE sy.contract_id=@doc ORDER BY al.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]'))),2),
              (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.procurement WHERE id=2365 AND position_id=16764 AND stage=N'paid'
                  AND invoice_ref=N'S01-QA-KEEP-0001' AND note=N'S01 QA peer manual note' AND source=N'buy');
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=ObjectId;
        cmd.Parameters.Add("@proc",SqlDbType.BigInt).Value=Procurement;cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=Position;
        Native native;
        using(var r=cmd.ExecuteReader())
        {
            Need(r.Read(),"manual target evidence missing");var stage=r.GetString(0);var invoice=r.GetString(1);var source=r.GetString(2);
            Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt64(0)==16&&r.GetInt64(10)==1,"native cohort or reviewed peer differs");
            string Hash(int i){var value=r.GetString(i);Need(value.Length==64&&value.All(Uri.IsHexDigit),"missing native hash");return value;}
            native=new(stage,invoice,source,Hash(1),Hash(2),Hash(3),Hash(4),Hash(5),Hash(6),Hash(7),Hash(8),r.GetInt64(9));
            Need(!r.Read()&&!r.NextResult(),"extra native rows");
        }
        tx.Commit();return native;
    }
    private static List<SqlServerProcurement.SheetRow> Workbook(SqlServerProcurement.BuyRow target,SqlServerProcurement.BuyRow peer)
    {
        var path=Path.Combine(FixtureRoot,"one-shot-control.xlsx");Need(!File.Exists(path),"test workbook already exists; do not replay");
        using(var book=new XLWorkbook())
        {
            var sheet=book.AddWorksheet("S01 procurement pair");
            string[] headers=["position_id","system","name","unit","qty","Статус","invoice_ref"];
            for(int i=0;i<headers.Length;i++)sheet.Cell(4,i+2).Value=headers[i];
            void Row(int index,SqlServerProcurement.BuyRow row,string stage,string invoice)
            {
                sheet.Cell(index,2).Value=row.PositionId.ToString(CultureInfo.InvariantCulture);
                sheet.Cell(index,3).Value=row.SystemName;sheet.Cell(index,4).Value=row.Name;sheet.Cell(index,5).Value=row.Unit;
                sheet.Cell(index,6).Value=row.Qty.ToString(CultureInfo.InvariantCulture);
                sheet.Cell(index,7).Value=stage;sheet.Cell(index,8).Value=invoice;
            }
            Row(6,target,SqlServerProcurement.StatusLabel(AppliedStage),AppliedInvoice);
            Row(9,peer,SqlServerProcurement.StatusLabel("paid"),PeerInvoice);
            book.SaveAs(path);
        }
        using var saved=new XLWorkbook(path);
        var rows=ProcurementPane.ParseProcurementSheet(saved.Worksheets.Single(),scoped:true);
        Need(rows.Count==2&&rows[0].PositionId==Position&&rows[0].SourceRow==6&&rows[0].InvoiceRef==AppliedInvoice&&
            rows[1].PositionId==Peer&&rows[1].SourceRow==9&&rows[1].InvoiceRef==PeerInvoice,"actual xlsx parser lost ID/source row or exact invoice");
        return rows;
    }
    private static void ConfirmReview(ProcurementPane pane,Window owner,SqlServerProcurement.OwnedSheetPlan plan)
    {
        Exception? failure=null;bool actuallyConfirmed=false;int completed=0;
        using var watchdog=new System.Threading.Timer(_=>
        {
            if(Interlocked.CompareExchange(ref completed,1,0)!=0)return;
            Console.Error.WriteLine("S01 PROCUREMENT SHEET PAIR: exact owned preview timed out; inspect only, no retry");Environment.Exit(1);
        },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&w.Owner==owner&&w.Title=="Импорт статусов и счетов");
            if(dialog is null)return;
            try
            {
                var review=Visuals<TextBox>(dialog).Single(b=>b.IsReadOnly);
                var lines=review.Text.Split(Environment.NewLine);
                Need(lines.Length==2&&lines[0].Contains("Строка 6, ID 16762:",StringComparison.Ordinal)&&
                    lines[0].Contains("\""+SqlServerProcurement.StatusLabel(AppliedStage)+"\"",StringComparison.Ordinal)&&
                    lines[0].Contains("\"000731\"",StringComparison.Ordinal)&&lines[1].Contains("Строка 9, ID 16764:",StringComparison.Ordinal)&&
                    lines[1].Contains("без изменений",StringComparison.OrdinalIgnoreCase),"actual confirmation did not show both reviewed values and retained peer");
                var apply=Visuals<Button>(dialog).Single(b=>Equals(b.Content,"Заполнить реквизиты"));
                actuallyConfirmed=true;timer.Stop();Click(apply);
            }
            catch(Exception ex){failure=ex;timer.Stop();dialog.DialogResult=false;}
        };
        timer.Start();
        try
        {
            Need(Invoke(pane,"ConfirmOwnedInvoiceApply","S01 procurement pair",plan,SqlProcurementField.Stage,true) is true&&actuallyConfirmed,
                "actual owned preview was not confirmed");
        }
        finally{Interlocked.Exchange(ref completed,1);timer.Stop();}
        if(failure is not null)throw new InvalidOperationException("Actual review failure",failure);
    }
    private static void VerifyReceipt(string cs,string nonce,Guid session,SqlWritePreparedCommand cmd,SqlWriteExecutionResult result,bool applied)
    {
        var intent=cmd.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
        Need(cmd.Adapter is SqlServerProcurement.OwnedSheetInvoiceWrite {Field:SqlProcurementField.Stage,HasPairedInvoice:true}&&
            intent.Kind==SqlServerProcurement.OwnedSheetInvoiceWrite.FixtureKind&&intent.AtomicGroupId is not null&&
            receipt.Changes.Count==3&&receipt.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Procurement&&c.Target.Id==Procurement),"wrong paired own receipt targets");
        foreach(var (field,before,after) in new[]{("stage","",AppliedStage),("invoice_ref","",AppliedInvoice),("source","buy","buy")})
        {
            var change=receipt.Changes.Single(c=>c.Target.Field==field);
            Need(change.Before.MatchesNative(applied?before:after)&&change.After.MatchesNative(applied?after:before),"wrong exact paired native value: "+field);
        }
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
        sql.Parameters.AddWithValue("@operation",intent.OperationId);
        using var r=sql.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"native journal not exact applied own command");
        var stored=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent);
        Need(stored.Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable paired receipt differs");
    }
    internal static int Run()
    {
        Application? app=null;ProcurementWindow? window=null;var originalProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId,"only the exact new test GUID is allowed");
            string cs=Env("GMC_SMETA_SQL_CONNECTION"),deployment=Env("GMC_COST_DEPLOYMENT");var epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
            using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,lease.Nonce);
            Need(lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==ObjectId&&d.Kind=="kp"&&!d.Locked&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.BaseContractId is null)&&
                lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived),"exact unlocked standalone KP owner missing");
            var initial=ReadNative(cs,lease.Nonce);Need(initial.Journal==0&&initial.Stage==""&&initial.Invoice==""&&initial.Source=="buy","unconsumed native J0/blank fields required");
            var profile=Path.Combine(FixtureRoot,"isolated-wpf-profile");Need(!Directory.Exists(profile),"one-shot profile already exists");
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new ProcurementWindow(cs,Document,"S01 procurement sheet pair",lease.Nonce,lease.Cursor,reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor)
                {ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1250,Height=820};
            var pane=(ProcurementPane)((ContentControl)window.FindName("InlinePaneHost")).Content;
            window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Member<bool>(pane,"ScopedBuyReportReady");
            Program.PumpUntil(Ready,"complete native procurement pane");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlWriteFeedCursor Floor()=>Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor");
            SqlServerProcurement.BuyRow Row(long id)=>Basis().Snapshot.Rows.Single(r=>r.PositionId==id);
            Need(Basis().ContractId==Document&&Basis().Snapshot.Rows.Count==16&&Row(Position) is {Work:false,ProcurementId:Procurement,Stage:"",InvoiceRef:""}&&
                Row(Peer) is {Work:false,ProcurementId:2365,Stage:"paid",InvoiceRef:PeerInvoice},"actual initial native row/peer mismatch");
            var rows=Workbook(Row(Position),Row(Peer));var session=Member<Guid>(pane,"_scopedBuySession");
            SqlServerProcurement.OwnedSheetPlan Preview(IReadOnlyList<SqlServerProcurement.SheetRow> input)=>AwaitResult(
                SqlServerProcurement.PreviewOwnedSheetAsync(cs,lease.Nonce,Document,input,Floor(),default),"native workbook preview");
            SqlServerProcurement.OwnedSheetInvoiceWrite Prepare(SqlServerProcurement.OwnedSheetPlan review)=>AwaitResult(
                SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(cs,lease.Nonce,review,Guid.NewGuid(),session,Guid.NewGuid()),"paired sheet preparation");
            void Refuse(string label,SqlServerProcurement.SheetRow[] input)
            {
                var plan=Preview(input);
                try{_=Prepare(plan);throw new InvalidOperationException("unsafe Excel sheet admitted: "+label);}
                catch(SqlWriteDependencyException){Console.WriteLine("PROCUREMENT_SHEET_PAIR_REFUSED "+label+" no_submission=true");}
                Need(ReadNative(cs,lease.Nonce)==initial,"refused preview changed native state");
            }
            Refuse("stock",[rows[0] with {Stage="stock"},rows[1]]);
            Refuse("manual_invoice",[rows[0],rows[1] with {InvoiceRef="S01 forbidden overwrite"}]);
            var basis=Basis();var floor=Floor();var preview=Preview(rows);var command=Prepare(preview);
            Need(preview.Decisions.Select(x=>x.State).SequenceEqual(["READY","UNCHANGED"])&&command.Field==SqlProcurementField.Stage&&command.HasPairedInvoice&&
                command.WrittenIds.SetEquals([Position])&&preview.Cursor.IsCompletedContinuationOf(floor)&&ReferenceEquals(basis,Basis())&&ReferenceEquals(floor,Floor()),"actual native reviewed paired plan/owner changed");
            ConfirmReview(pane,window,preview);Need(ReadNative(cs,lease.Nonce)==initial&&Ready()&&ReferenceEquals(basis,Basis())&&ReferenceEquals(floor,Floor()),"preview wrote early or owner disappeared");
            // Same production handoff after positive owned preview. The exact
            // immutable prepared command is submitted once; no direct writer.
            Need(Invoke(pane,"SubmitScopedBuyPrepared",SqlWriteExecutor.Prepare(command.Intent,command),basis,0,null,false,false,null,null) is true,
                "actual paired queue submission refused");
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            var operations=new HashSet<Guid>();
            void Check(string label,int journal,bool applied)
            {
                Program.PumpUntil(()=>Ready()&&History(applied).Count==1&&History(!applied).Count==0&&pane.CanUseOwnHistoryToolbar(applied),label+" actual terminal readback/history");
                var entry=History(applied)[0]!;
                var prepared=Member<SqlWritePreparedCommand>(entry,"Command");var result=Member<SqlWriteExecutionResult>(entry,"Result");
                VerifyReceipt(cs,lease.Nonce,session,prepared,result,applied);Need(operations.Add(prepared.Intent.OperationId),"replayed one-shot operation");
                var actual=ReadNative(cs,lease.Nonce);
                Need(actual==(initial with {Stage=applied?AppliedStage:"",Invoice=applied?AppliedInvoice:"",Journal=journal}),"native manual/peer/collateral or exact stage/invoice afterimage mismatch");
                Need(Row(Position).Stage==actual.Stage&&Row(Position).InvoiceRef==actual.Invoice&&Row(Position).Source=="buy"&&
                    Row(Peer).Stage=="paid"&&Row(Peer).InvoiceRef==PeerInvoice,"actual published rows differ from confirmed native values");
                var grid=(DataGrid)pane.FindName("BuyGrid");
                var shown=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==Position);
                var shownPeer=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==Peer);
                Need(shown.Stage==actual.Stage&&shown.InvoiceRef==actual.Invoice&&shown.Source=="buy"&&
                    shownPeer.Stage=="paid"&&shownPeer.InvoiceRef==PeerInvoice,"actual visible row not updated from confirmed native data");
                Console.WriteLine($"PROCUREMENT_SHEET_PAIR action={label} journal={journal} native_exact=true own_receipt=true protected_peers=true");
            }
            Check("save",1,true);
            var more=Visuals<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));ContextMenu? opened=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>
            {if(sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,more))opened=menu;}),true);
            void HistoryClick(bool undo)
            {
                opened=null;Click(more);Program.PumpUntil(()=>opened is {IsOpen:true},"actual procurement More menu");
                var menu=opened!;var caption=undo?"Отменить мою правку закупок":"Повторить мою правку закупок";
                var item=menu.Items.OfType<MenuItem>().Single(x=>Equals(x.Header,caption));
                Need(item.IsEnabled&&ReferenceEquals(menu.PlacementTarget,more),"actual own history menu not admitted");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));menu.IsOpen=false;
            }
            HistoryClick(true);Check("undo",2,false);
            HistoryClick(false);Check("redo",3,true);
            HistoryClick(true);Check("restore",4,false);
            Need(operations.Count==4&&!File.Exists(guard.ReportPath),"legacy meta.rev or missing unique operations");
            window.Close();Need(!window.IsVisible,"settled procurement window did not close");
            Console.WriteLine("PROCUREMENT_SHEET_PAIR_RESULT real_mounted_wpf=true actual_owned_review=true two_values=true actual_undo_redo_menu=true journal=0->4 own_sessions=1 exact_restore=true unchanged_manual_peers=true stock_refused=true manual_overwrite_refused=true meta_rev=0 external_shell=false file_chooser_bypassed_test_only=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            // Do not re-submit, dismiss a pending confirmation, or force-close a
            // pane with unresolved write state on failure.
            EstimateUiSettings.CheckProfileDirectory=originalProfile;
            app?.Shutdown();
        }
    }
}
