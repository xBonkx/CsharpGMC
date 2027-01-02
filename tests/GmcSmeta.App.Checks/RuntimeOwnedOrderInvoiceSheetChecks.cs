using System.Collections;
using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// R46 #744 / #746 / #753 / #760 / #764, exact fresh four-row synthetic LocalDB. The reviewed private
// workbook replaces only the OS file chooser; actual parser, native preview,
// positive owned review, shared protected queue and own history are exercised.
internal static class RuntimeOwnedOrderInvoiceSheetChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string NewA="000201",NewB="000302",NewOrderC="ORD-003",NewInvoiceC="000303";
    private const string OriginalPeer="S1 peer initial note",ChangedPeer="S1 peer changed independently";
    private const string NewNoteA="S1 note A\nline A",NewNoteC="S1 note C \"quoted\"\nline C",ManualNoteB="S1-MANUAL-NOTE-B\r\nline B";
    private const string ReviewNoteA="S1 note A\\u000Aline A",ReviewNoteC="S1 note C \\\"quoted\\\"\\u000Aline C";
    private const decimal NewCostA=123.45m,NewCostC=0m,ManualCostD=19.75m;
    private static string CostLabel(double? cost)=>cost is double amount?((decimal)amount).ToString("0.######",CultureInfo.CurrentCulture):"";
    private static readonly DateTime DateA=new(2026,12,21),DateB=new(2026,12,24),DateC=new(2027,1,15),DateD=new(2027,2,15);
    private static string DateLabel(DateTime? date)=>date?.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture)??"";
    private static string OwnerTitle(string nonce,bool sameSet,bool duePair,bool notePair,bool costPair)=>"S1 bulk "+(costPair?"cost-invoice-sheet":notePair?"note-invoice-sheet":duePair?"due-invoice-sheet":sameSet?"order-invoice-same-sheet":"order-invoice-sheet")+" KP "+nonce;
    private static void Need(bool condition,string why)
    { if(!condition)throw new InvalidOperationException("ORDER INVOICE SHEET: "+why); }
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException("Missing "+key);
    private static long[] Ids(string key)=>Env(key).Split(',').Select(long.Parse).ToArray();
    private static T Member<T>(object target,string name)=>(T)(target.GetType().GetField(name,Members)?.GetValue(target)
        ??target.GetType().GetProperty(name,Members)?.GetValue(target)??throw new InvalidOperationException("Missing "+name));
    private static object? Invoke(object target,string method,params object?[] args)=>target.GetType().GetMethod(method,Members)!.Invoke(target,args);
    private static void InvokeButton(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual button unavailable");
        // IsCancel uses Button.OnClick, not just a synthetic routed Click.
        ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static void Phase(string label)
    { Console.WriteLine("ORDER_INVOICE_SHEET_PHASE "+label);Console.Out.Flush(); }
    private static void StopReview(string reason)
    { Console.Error.WriteLine("ORDER_INVOICE_SHEET review stopped: "+reason+"; no replay");Console.Error.Flush();Environment.Exit(3); }
    private static T Await<T>(Task<T> task,string label)
    { Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult(); }

    private sealed record Native(long Journal,long AuditA,long AuditB,long AuditC,long AuditD,
        string OrderA,string InvoiceA,string InvoiceB,string OrderC,string InvoiceC,string PeerNote,
        string NoteA,string NoteB,string NoteC,
        DateTime? DueA,DateTime? DueB,DateTime? DueC,DateTime? DueD,
        double? CostA,double? CostB,double? CostC,double? CostD,
        string Protected,string Positions,string Systems,string Document,string Object,string Movements,string Shipments,string Acts);

    private static Native ReadNative(string cs,string nonce,Guid epoch,Guid database,int document,long owner,
        long[] positions,long[] procurements,bool sameSet,bool duePair,bool notePair,bool costPair,bool ignorePeerMutable=false)
        =>SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,nonce,(conn,tx,ct)=>
        {
            using var sql=new SqlCommand("""
                SELECT p.id,pr.id,pr.order_ref,pr.invoice_ref,pr.stage,pr.note,pr.due_date,pr.cost_price,p.purchase_price FROM dbo.positions p
                 JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.procurement pr ON pr.position_id=p.id
                 WHERE sy.contract_id=@doc ORDER BY p.[order],p.id;
                SELECT CONVERT(int,SERVERPROPERTY('IsLocalDB')),rs.database_guid,protocol.epoch,
                    (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p0),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p1),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p2),
                    (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'procurement' AND entity_id=@p3),
                    (SELECT pr.id,pr.position_id,pr.supplier_id,pr.source,pr.stage,
                        CASE WHEN @due=0 AND @note=0 AND @cost=0 AND pr.id IN (@r0,@r2) THEN NULL ELSE pr.order_ref END order_ref,
                        CASE WHEN pr.id=@r2 OR (@same=1 AND pr.id=@r0) OR (@same=0 AND pr.id=@r1) THEN NULL ELSE pr.invoice_ref END invoice_ref,
                        pr.paid_date,CASE WHEN @due=1 AND pr.id IN (@r0,@r2) THEN NULL ELSE pr.due_date END due_date,
                        CASE WHEN @cost=1 AND pr.id IN (@r0,@r2) THEN NULL ELSE CONVERT(binary(8),pr.cost_price) END AS cost_price,pr.responsible,
                        pr.replacement,pr.direct_to_site,
                        CASE WHEN (@note=1 AND pr.id IN (@r0,@r2)) OR (@ignorePeer=1 AND pr.id=@r3) THEN NULL ELSE pr.note END note,pr.buy_name,
                        CASE WHEN pr.id IN (@r0,@r2) OR (@same=0 AND pr.id=@r1) OR (@ignorePeer=1 AND pr.id=@r3) THEN NULL ELSE pr.updated_at END updated_at,
                        CASE WHEN pr.id IN (@r0,@r2) OR (@same=0 AND pr.id=@r1) OR (@ignorePeer=1 AND pr.id=@r3) THEN NULL ELSE pr.updated_by END updated_by
                     FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                     WHERE sy.contract_id=@doc ORDER BY pr.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT p.*,CONVERT(binary(8),p.qty) native_qty,CONVERT(binary(8),p.price) native_price,
                         CONVERT(binary(8),p.purchase_price) native_purchase_price FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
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
            sql.Parameters.Add("@title",SqlDbType.NVarChar,255).Value=OwnerTitle(nonce,sameSet,duePair,notePair,costPair);
            sql.Parameters.Add("@cost",SqlDbType.Bit).Value=costPair;
            sql.Parameters.Add("@note",SqlDbType.Bit).Value=notePair;
            sql.Parameters.Add("@due",SqlDbType.Bit).Value=duePair;
            sql.Parameters.Add("@same",SqlDbType.Bit).Value=sameSet;
            sql.Parameters.Add("@ignorePeer",SqlDbType.Bit).Value=ignorePeerMutable;
            for(var i=0;i<4;i++){sql.Parameters.Add("@p"+i,SqlDbType.BigInt).Value=positions[i];
                sql.Parameters.Add("@r"+i,SqlDbType.BigInt).Value=procurements[i];}
            using var r=SqlReadCancellation.ExecuteReader(sql,ct);
            string[] orders=new string[4],invoices=new string[4],notes=new string[4],stages=["plan","paid","skip","ordered"];
            var dates=new DateTime?[4];var costs=new double?[4];
            double?[] positional=costPair?[null,88.25d,null,91.25d]:[null,null,null,null];
            for(var i=0;i<4;i++)
            {
                Need(r.Read()&&r.GetInt64(0)==positions[i]&&r.GetInt64(1)==procurements[i]&&r.GetString(4)==stages[i],
                    "native physical identity or retained stage changed");
                orders[i]=r.GetString(2);invoices[i]=r.GetString(3);notes[i]=r.GetString(5);
                dates[i]=r.IsDBNull(6)?null:r.GetDateTime(6);
                costs[i]=r.IsDBNull(7)?null:r.GetDouble(7);
                Need(SqlWriteValue.From(positional[i]).MatchesNative(r.IsDBNull(8)?null:r.GetDouble(8)),"native position.purchase_price sentinel changed");
            }
            Need((sameSet?invoices[1]=="S1-MANUAL-INVOICE-B":invoices[0]=="S1-MANUAL-INVOICE-A")&&orders[1]=="S1-MANUAL-ORDER-B"&&
                orders[3]=="S1-PEER-ORDER"&&invoices[3]=="S1-PEER-INVOICE","manual or retained references changed");
            Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&r.GetGuid(1)==database&&r.GetGuid(2)==epoch,
                "unexpected exact native GUID/epoch/owner");
            var state=new Native(r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7),
                orders[0],invoices[0],invoices[1],orders[2],invoices[2],notes[3],notes[0],notes[1],notes[2],dates[0],dates[1],dates[2],dates[3],costs[0],costs[1],costs[2],costs[3],r.GetString(8),r.GetString(9),r.GetString(10),r.GetString(11),
                r.GetString(12),r.GetString(13),r.GetString(14),r.GetString(15));
            Need(!r.Read()&&!r.NextResult(),"unexpected native shape");return state;
        },default);

    private static List<SqlServerProcurement.SheetRow> Workbook(string path,SqlServerProcurement.BuyRow[] rows,bool sameSet,bool duePair,bool notePair,bool costPair)
    {
        Need(!File.Exists(path)&&rows.Length==4,"fresh private workbook required");
        string[] orders=duePair||notePair||costPair?["","","",""]:[NewA,"",NewOrderC,"S1-PEER-ORDER"];
        DateTime?[] dates=duePair?[DateA,null,DateC,DateD]:[null,null,null,null];
        string[] notes=notePair?[NewNoteA,"",NewNoteC,""]:["","","",""];
        decimal?[] costs=costPair?[NewCostA,null,NewCostC,ManualCostD]:[null,null,null,null];
        string[] invoices=sameSet?[NewB,"",NewInvoiceC,"S1-PEER-INVOICE"]:["",NewB,NewInvoiceC,"S1-PEER-INVOICE"];
        using(var book=new XLWorkbook())
        {
            var sheet=book.AddWorksheet("S01 order invoice pair");
            string[] headers=["position_id","system","name","unit","qty",costPair?"Закупочная цена":notePair?"Примечание":duePair?"Срок поставки":"order_ref","invoice_ref"];
            for(var i=0;i<headers.Length;i++)sheet.Cell(4,i+2).Value=headers[i];
            for(var i=0;i<rows.Length;i++)
            {
                int row=6+3*i;var source=rows[i];
                sheet.Cell(row,2).Value=source.PositionId.ToString(CultureInfo.InvariantCulture);
                sheet.Cell(row,3).Value=source.SystemName;sheet.Cell(row,4).Value=source.Name;
                sheet.Cell(row,5).Value=source.Unit;sheet.Cell(row,6).Value=source.Qty.ToString(CultureInfo.InvariantCulture);
                sheet.Cell(row,7).Value=costPair?(i==0?"123,45":costs[i]?.ToString(CultureInfo.InvariantCulture)??""):notePair?notes[i]:duePair?(i==0?DateLabel(dates[i])+" 14:30":DateLabel(dates[i])):orders[i];
                sheet.Cell(row,8).Value=invoices[i];
            }
            book.SaveAs(path);
        }
        using var saved=new XLWorkbook(path);
        var parsed=ProcurementPane.ParseProcurementSheet(saved.Worksheets.Single(),scoped:true);
        Need(parsed.Count==4&&parsed.Select(r=>r.PositionId).SequenceEqual(rows.Select(r=>(long?)r.PositionId))&&
            parsed.Select(r=>r.SourceRow).SequenceEqual(new[]{6,9,12,15})&&
            parsed.Select(r=>r.OrderRef).SequenceEqual(orders)&&parsed.Select(r=>r.DueDate).SequenceEqual(dates)&&
            parsed.Select(r=>r.InvoiceRef).SequenceEqual(invoices)&&parsed.Select(r=>r.Note).SequenceEqual(notes)&&
            parsed.Select(r=>r.CostPrice).SequenceEqual(costs),
            "actual XLSX parser lost exact ID/source row or reference text");
        return parsed;
    }

    private static SqlWriteReceipt VerifyDurable(string cs,string nonce,Guid session,SqlWriteIntent intent,SqlWriteExecutionResult result)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);Need(!result.AlreadyRecorded,"no replay");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var sql=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
        sql.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var r=sql.ExecuteReader();Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"exact durable confirmed receipt");
        Need(SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable receipt changed");
        return receipt;
    }

    internal static int Run(bool sameSet=false,bool duePair=false,bool notePair=false,bool costPair=false)
    {
        Application? app=null;ProcurementWindow? window=null;var profile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&new[]{sameSet,duePair,notePair,costPair}.Count(v=>v)<=1,"isolated exact test only");
            var primary=costPair?SqlProcurementField.FactCost:notePair?SqlProcurementField.Note:duePair?SqlProcurementField.DueDate:SqlProcurementField.OrderRef;
            var receiptCount=duePair||notePair||costPair?4:6;
            var cs=Env("GMC_SMETA_SQL_CONNECTION");var nonce=Env("GMC_S01_TAB_NONCE");
            var epoch=Guid.Parse(Env("GMC_S01_TAB_EPOCH"));var guid=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"));
            var document=int.Parse(Env("GMC_SHEET_PAIR_DOCUMENT"));var owner=long.Parse(Env("GMC_SHEET_PAIR_OBJECT"));
            var pos=Ids("GMC_SHEET_PAIR_ROWS");var procs=Ids("GMC_SHEET_PAIR_PROCUREMENTS");
            Need(document>0&&owner>0&&pos.Length==4&&procs.Length==4&&pos.Distinct().Count()==4&&procs.Distinct().Count()==4&&
                pos.All(i=>i>0)&&procs.All(i=>i>0)&&epoch!=Guid.Empty&&guid!=Guid.Empty,"exact fixture identities");
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Native NativeState(bool peerMask=false)=>ReadNative(cs,nonce,epoch,guid,document,owner,pos,procs,sameSet,duePair,notePair,costPair,peerMask);
            var initial=NativeState(true);
            var initialInvoiceA=sameSet?"":"S1-MANUAL-INVOICE-A";var initialInvoiceB=sameSet?"S1-MANUAL-INVOICE-B":"";
            var initialNote=notePair?"":"S1 retained note";var initialNoteB=notePair?ManualNoteB:"S1 retained note";
            Need(initial is {Journal:0,AuditA:0,AuditB:0,AuditC:0,AuditD:0,OrderA:"",OrderC:"",InvoiceC:"",PeerNote:OriginalPeer}&&
                initial.InvoiceA==initialInvoiceA&&initial.InvoiceB==initialInvoiceB&&initial.DueA is null&&initial.DueC is null&&
                initial.DueB==(duePair?DateB:(DateTime?)null)&&initial.DueD==(duePair?DateD:(DateTime?)null)&&
                initial.NoteA==initialNote&&initial.NoteB==initialNoteB&&initial.NoteC==initialNote&&
                initial.CostA is null&&initial.CostC is null&&SqlWriteValue.From(costPair?0d:(double?)null).MatchesNative(initial.CostB)&&
                SqlWriteValue.From(costPair?(double)ManualCostD:(double?)null).MatchesNative(initial.CostD),
                "fresh J0 workbook preimages");
            var marker=Path.GetFullPath(Env("GMC_SHEET_PAIR_ONCE"));
            Need(string.Equals(Path.GetPathRoot(marker),@"D:\",StringComparison.OrdinalIgnoreCase)&&Directory.Exists(Path.GetDirectoryName(marker))&&
                !File.Exists(marker),"fresh one-shot marker required");
            using(var once=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { using var writer=new StreamWriter(once);writer.Write($"{guid:D} {nonce} {epoch:D} {document}"); }
            var basis0=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,document).GetAwaiter().GetResult();
            Need(basis0 is {WriteScope:true,ProjectionAdmitted:true,ReviewedRows:null}&&!basis0.Cursor.IsPartial&&
                basis0.Cursor.ProtocolEpoch==epoch&&basis0.Snapshot.Rows.Count==4,"exact seed projection");
            var rows=Workbook(Path.Combine(Path.GetDirectoryName(marker)!,"order-invoice-exact.xlsx"),
                pos.Select(id=>basis0.Snapshot.Rows.Single(r=>r.PositionId==id)).ToArray(),sameSet,duePair,notePair,costPair);
            SqlServerProcurement.OwnedSheetPlan InitialPreview(IReadOnlyList<SqlServerProcurement.SheetRow> input)=>
                SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,document,input,basis0.Cursor,default).GetAwaiter().GetResult();
            var reviewSession=Guid.NewGuid();
            SqlServerProcurement.OwnedSheetInvoiceWrite InitialPrepare(SqlServerProcurement.OwnedSheetPlan plan)=>
                SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(cs,nonce,plan,Guid.NewGuid(),reviewSession,Guid.NewGuid()).GetAwaiter().GetResult();
            void Refuse(string label,SqlServerProcurement.SheetRow[] invalid)
            {
                try{_=InitialPrepare(InitialPreview(invalid));throw new InvalidOperationException("unsafe workbook admitted: "+label);}
                catch(SqlWriteDependencyException){Console.WriteLine("ORDER_INVOICE_SHEET_REFUSED "+label+" no_submission=true");}
                Need(NativeState(true)==initial,"refused sheet mutated target");
            }
            Refuse("missing_id",[rows[0],rows[1],rows[2] with {PositionId=long.MaxValue},rows[3]]);
            Refuse("duplicate_id",[rows[0],rows[1],rows[0],rows[3]]);
            Refuse("manual_invoice",sameSet?[rows[0],rows[1] with {InvoiceRef="forbidden"},rows[2],rows[3]]:
                [rows[0] with {InvoiceRef="forbidden"},rows[1],rows[2],rows[3]]);
            if(costPair)
            {
                Refuse("manual_zero_cost",[rows[0],rows[1] with {CostPrice=1m},rows[2],rows[3]]);
                Refuse("manual_nonzero_cost",[rows[0],rows[1],rows[2],rows[3] with {CostPrice=20m}]);
            }
            else if(notePair)Refuse("manual_note",[rows[0],rows[1] with {Note="forbidden"},rows[2],rows[3]]);
            else if(duePair)Refuse("manual_date",[rows[0],rows[1] with {DueDate=DateA},rows[2],rows[3]]);
            else Refuse("manual_order",[rows[0],rows[1] with {OrderRef="forbidden"},rows[2],rows[3]]);
            var stale=InitialPreview(rows);
            void ExactPlan(SqlServerProcurement.OwnedSheetPlan plan,SqlServerProcurement.OwnedSheetInvoiceWrite command)
            {
                var pair=SqlServerProcurement.ReviewPairedInvoice(plan,primary);
                Need(pair is {} p&&p.Primary.Keys.ToHashSet().SetEquals([pos[0],pos[2]])&&p.Invoices.Keys.ToHashSet().SetEquals([pos[sameSet?0:1],pos[2]])&&
                    plan.Decisions.Select(x=>x.State).SequenceEqual(["READY",sameSet?"UNCHANGED":"READY","READY","UNCHANGED"])&&
                    command.Field==primary&&command.HasPairedInvoice&&command.WrittenIds.SetEquals(sameSet?[pos[0],pos[2]]:pos.Take(3))&&
                    p.Primary[pos[0]]==(costPair?NewCostA.ToString(CultureInfo.InvariantCulture):notePair?NewNoteA:duePair?DateLabel(DateA):NewA)&&
                    p.Primary[pos[2]]==(costPair?NewCostC.ToString(CultureInfo.InvariantCulture):notePair?NewNoteC:duePair?DateLabel(DateC):NewOrderC)&&
                    command.Intent.Changes.Count==receiptCount,"exact reviewed paired sheet plan");
            }
            ExactPlan(stale,InitialPrepare(stale));
            // One genuine independent peer note edit through the existing guarded
            // typed executor. Neither the stale sheet nor its prepared result is
            // submitted. The peer remains in the final baseline, not our Undo.
            var peerSession=Guid.NewGuid();var peerOriginal=basis0.Originals[(pos[3],SqlProcurementField.Note)];
            Need(peerOriginal.ProcurementId==procs[3]&&peerOriginal.Value.MatchesNative(OriginalPeer),"exact owned peer preimage");
            var peer=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,peerOriginal,Guid.NewGuid(),peerSession,ChangedPeer,DateTime.Today);
            var peerResult=SqlWriteExecutor.Execute(cs,peer.Intent,peer);
            var peerReceipt=VerifyDurable(cs,nonce,peerSession,peer.Intent,peerResult);
            Need(peerReceipt.Changes.Count==1&&peerReceipt.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.Procurement,procs[3],"note")&&
                peerReceipt.Changes.Single().Before.MatchesNative(OriginalPeer)&&peerReceipt.Changes.Single().After.MatchesNative(ChangedPeer),
                "exact independent peer receipt");
            var afterPeer=NativeState(true);
            Need(afterPeer==(initial with {Journal=1,AuditD=1,PeerNote=ChangedPeer}),"peer touched another business field");
            try{_=InitialPrepare(stale);throw new InvalidOperationException("stale reviewed peer sheet admitted");}
            catch(SqlWriteDependencyException){Console.WriteLine("ORDER_INVOICE_SHEET_REFUSED stale_peer confirmed_peer_receipt=true no_submission=true");}
            Need(NativeState(true)==afterPeer,"stale prepare changed native state");
            var before=NativeState();Phase("peer_refusal_exact_J1_before_fresh_lease");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.ObjectId==owner&&d.Kind=="kp"&&d.CompanyId is null&&
                d.Name==OwnerTitle(nonce,sameSet,duePair,notePair,costPair)&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&!d.Locked&&
                d.BaseContractId is null&&d.LegalIdentity?.AgreementId is null),"exact ordinary owner");
            Phase("fresh_owner_lease");
            IsolatedProfile.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Path.GetTempPath(),"order-invoice-sheet-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            app=Program.CreateApplication();GridEditInteraction.Install();Phase("application_created");
            window=new ProcurementWindow(cs,document,"S01 exact order invoice sheet",lease.Nonce,lease.Cursor,reportObjectId:checked((int)owner),
                scopedReportOwner:()=>lease.Cursor){ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1250,Height=820};
            var pane=(ProcurementPane)((ContentControl)window.FindName("InlinePaneHost")).Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Member<bool>(pane,"ScopedBuyReportReady");
            Program.PumpUntil(Ready,"complete exact procurement view");Phase("actual_pane_ready");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlWriteFeedCursor Floor()=>Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor");
            var basis=Basis();var floor=Floor();var session=Member<Guid>(pane,"_scopedBuySession");
            Need(session!=peerSession&&basis.Snapshot.Rows.Count==4&&basis.Snapshot.Rows.Single(r=>r.PositionId==pos[3]).Note==ChangedPeer,
                "native current pane missed peer change");
            var preview=Await(SqlServerProcurement.PreviewOwnedSheetAsync(cs,nonce,document,rows,floor,default),"actual native workbook preview");
            var command=Await(SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(cs,nonce,preview,Guid.NewGuid(),session,Guid.NewGuid()),"reviewed native command");
            ExactPlan(preview,command);
            Need(preview.Cursor.IsCompletedContinuationOf(floor)&&ReferenceEquals(basis,Basis())&&ReferenceEquals(floor,Floor()),"preview owner changed");
            Phase("fresh_exact_review_prepared");
            string[] expectedLines=costPair?[
                $"Строка 6, ID {pos[0]}: закупочная цена \"123.45\"",
                $"Строка 9, ID {pos[1]}: счёт \"{NewB}\"",
                $"Строка 12, ID {pos[2]}: закупочная цена \"0\", счёт \"{NewInvoiceC}\"",
                $"Строка 15, ID {pos[3]}: без изменений (\"19.75\")"]:notePair?[
                $"Строка 6, ID {pos[0]}: примечание \"{ReviewNoteA}\"",
                $"Строка 9, ID {pos[1]}: счёт \"{NewB}\"",
                $"Строка 12, ID {pos[2]}: примечание \"{ReviewNoteC}\", счёт \"{NewInvoiceC}\"",
                $"Строка 15, ID {pos[3]}: без изменений (\"{ChangedPeer}\")"]:duePair?[
                $"Строка 6, ID {pos[0]}: срок поставки \"{DateLabel(DateA)}\"",
                $"Строка 9, ID {pos[1]}: счёт \"{NewB}\"",
                $"Строка 12, ID {pos[2]}: срок поставки \"{DateLabel(DateC)}\", счёт \"{NewInvoiceC}\"",
                $"Строка 15, ID {pos[3]}: без изменений (\"{DateLabel(DateD)}\")"]:[
                sameSet?$"Строка 6, ID {pos[0]}: заказ \"{NewA}\", счёт \"{NewB}\"":$"Строка 6, ID {pos[0]}: заказ \"{NewA}\"",
                sameSet?$"Строка 9, ID {pos[1]}: без изменений (\"S1-MANUAL-ORDER-B\")":$"Строка 9, ID {pos[1]}: счёт \"{NewB}\"",
                $"Строка 12, ID {pos[2]}: заказ \"{NewOrderC}\", счёт \"{NewInvoiceC}\"",
                $"Строка 15, ID {pos[3]}: без изменений (\"S1-PEER-ORDER\")"];
            void Review(bool apply)
            {
                bool? result=null;Exception? failure=null;int settled=0;
                var action=apply?"apply":"cancel";
                using var watchdog=new System.Threading.Timer(_=>
                {
                    if(Interlocked.CompareExchange(ref settled,1,0)==0)StopReview(action+" exact owned modal timed out");
                },null,TimeSpan.FromSeconds(30),Timeout.InfiniteTimeSpan);
                Phase("review_open_"+action);
                try
                {
                    CostTabToolbarChecks.OpenModal<Window>(()=>result=(bool)Invoke(pane,"ConfirmOwnedInvoiceApply","S01 order invoice pair",preview,primary,true)!,
                        dialog=>
                        {
                            if(dialog.GetType()!=typeof(Window)||dialog.Owner!=window||dialog.Title!=(costPair?"Импорт закупочных цен и счетов":notePair?"Импорт примечаний и счетов":duePair?"Импорт сроков поставки и счетов":"Импорт заказов и счетов"))
                            { StopReview("unknown review modal; no response");return; }
                            try
                            {
                                var text=CostTabToolbarChecks.Walk<TextBox>(dialog).Single(b=>b.IsReadOnly);
                                Need(text.Text.Split(Environment.NewLine).SequenceEqual(expectedLines),"actual workbook review lines differ");
                                var confirm=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,duePair||notePair||costPair?"Заполнить реквизиты":"Заполнить номера"));
                                var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,"Отмена")&&b.IsCancel);
                                Need(confirm.IsEnabled&&!confirm.IsDefault&&cancel.IsEnabled&&!cancel.IsDefault,"explicit group confirmation required");
                                Phase("review_exact_"+action);
                                InvokeButton(apply?confirm:cancel);
                                Phase("review_action_invoked_"+action);
                            }
                            catch(Exception ex){failure=ex;dialog.DialogResult=false;}
                        });
                    Phase("review_closed_"+action);
                }
                finally{Interlocked.Exchange(ref settled,1);}
                if(failure is not null)throw new InvalidOperationException("actual reviewed dialog differs",failure);
                Need(result==apply&&NativeState()==before&&Ready()&&ReferenceEquals(basis,Basis())&&ReferenceEquals(floor,Floor()),"review mutated or changed owner");
                Phase("review_unchanged_"+action);
            }
            Review(false);Review(true);Phase("before_single_import_submission");
            Need(Invoke(pane,"SubmitScopedBuyPrepared",SqlWriteExecutor.Prepare(command.Intent,command),basis,0,null,false,false,null,null) is true,
                "actual protected queue refused reviewed workbook");
            Phase("import_admitted");
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            var operations=new HashSet<Guid>();
            void Check(string label,int writes,bool applied)
            {
                Program.PumpUntil(()=>Ready()&&History(applied).Count==1&&History(!applied).Count==0&&pane.CanUseOwnHistoryToolbar(applied),label+" exact terminal history");
                var entry=History(applied)[0]!;var cmd=Member<SqlWritePreparedCommand>(entry,"Command");
                var result=Member<SqlWriteExecutionResult>(entry,"Result");
                var receipt=VerifyDurable(cs,nonce,session,cmd.Intent,result);
                Need(operations.Add(cmd.Intent.OperationId)&&cmd.Adapter is SqlServerProcurement.OwnedSheetInvoiceWrite {HasPairedInvoice:true} written&&written.Field==primary&&
                    cmd.Intent.AtomicGroupId is not null&&receipt.Changes.Count==receiptCount,"one own outer paired receipt required");
                (long Id,string Field,object? Old,object? New)[] expectedChanges=costPair?[
                    (procs[0],"cost_price",null,(double)NewCostA),(procs[1],"invoice_ref","",NewB),
                    (procs[2],"cost_price",null,(double)NewCostC),(procs[2],"invoice_ref","",NewInvoiceC)]:notePair?[
                    (procs[0],"note","",NewNoteA),(procs[1],"invoice_ref","",NewB),
                    (procs[2],"note","",NewNoteC),(procs[2],"invoice_ref","",NewInvoiceC)]:duePair?[
                    (procs[0],"due_date",null,DateA),(procs[1],"invoice_ref","",NewB),
                    (procs[2],"due_date",null,DateC),(procs[2],"invoice_ref","",NewInvoiceC)]:[
                    (procs[0],"order_ref","",NewA),(procs[0],"stage","plan","plan"),
                    (procs[sameSet?0:1],"invoice_ref","",NewB),(procs[2],"order_ref","",NewOrderC),
                    (procs[2],"stage","skip","skip"),(procs[2],"invoice_ref","",NewInvoiceC)];
                foreach(var (id,field,old,newValue) in expectedChanges)
                {
                    var change=receipt.Changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,id,field));
                    Need(change.Before.MatchesNative(applied?old:newValue)&&change.After.MatchesNative(applied?newValue:old),"exact paired native field "+field);
                }
                var actual=NativeState();
                Need(actual==(before with {Journal=1+writes,AuditA=sameSet?2*writes:writes,AuditB=sameSet?0:writes,AuditC=2*writes,
                    OrderA=!duePair&&!notePair&&!costPair&&applied?NewA:"",InvoiceA=sameSet&&applied?NewB:initialInvoiceA,InvoiceB=!sameSet&&applied?NewB:initialInvoiceB,
                    OrderC=!duePair&&!notePair&&!costPair&&applied?NewOrderC:"",InvoiceC=applied?NewInvoiceC:"",
                    DueA=duePair&&applied?DateA:null,DueC=duePair&&applied?DateC:null,
                    NoteA=notePair&&applied?NewNoteA:initialNote,NoteC=notePair&&applied?NewNoteC:initialNote,
                    CostA=costPair&&applied?(double)NewCostA:null,CostC=costPair&&applied?(double)NewCostC:null}),
                    "paired edit or own inverse changed native retained peer/stage/collateral");
                Need(SqlWriteValue.From(costPair&&applied?(double)NewCostA:(double?)null).MatchesNative(actual.CostA)&&
                    SqlWriteValue.From(costPair&&applied?(double)NewCostC:(double?)null).MatchesNative(actual.CostC),
                    "exact native floating-point bits and SQL NULL");
                var grid=(DataGrid)pane.FindName("BuyGrid");
                ProcurementPreviewRow Row(int i)=>grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==pos[i]);
                Need(Row(0).OrderRef==actual.OrderA&&Row(0).InvoiceRef==actual.InvoiceA&&Row(0).Stage=="plan"&&
                    Row(1).OrderRef=="S1-MANUAL-ORDER-B"&&Row(1).InvoiceRef==actual.InvoiceB&&Row(1).Stage=="paid"&&
                    Row(2).OrderRef==actual.OrderC&&Row(2).InvoiceRef==actual.InvoiceC&&Row(2).Stage=="skip"&&
                    Row(3).Note==ChangedPeer&&Row(3).OrderRef=="S1-PEER-ORDER"&&Row(3).InvoiceRef=="S1-PEER-INVOICE"&&Row(3).Stage=="ordered"&&
                    Row(0).DueDate==DateLabel(actual.DueA)&&Row(1).DueDate==DateLabel(actual.DueB)&&
                    Row(2).DueDate==DateLabel(actual.DueC)&&Row(3).DueDate==DateLabel(actual.DueD)&&
                    Row(0).Note==actual.NoteA&&Row(1).Note==actual.NoteB&&Row(2).Note==actual.NoteC&&
                    Row(0).CostValue==(decimal?)actual.CostA&&Row(1).CostValue==(decimal?)actual.CostB&&
                    Row(2).CostValue==(decimal?)actual.CostC&&Row(3).CostValue==(decimal?)actual.CostD&&
                    Row(0).CostPrice==CostLabel(actual.CostA)&&Row(1).CostPrice==CostLabel(actual.CostB)&&
                    Row(2).CostPrice==CostLabel(actual.CostC)&&Row(3).CostPrice==CostLabel(actual.CostD),
                    "actual WPF rows differ from exact confirmed native image");
                Console.WriteLine($"ORDER_INVOICE_SHEET action={label} journal={1+writes} exact_pair=true retained_peer=true unchanged_stage=true");
            }
            Check("save",1,true);
            var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));
            void HistoryClick(bool undo)=>CostTabToolbarChecks.Choose(more,undo?"Отменить мою правку закупок":"Повторить мою правку закупок");
            HistoryClick(true);Check("undo",2,false);HistoryClick(false);Check("redo",3,true);HistoryClick(true);Check("restore",4,false);
            Need(operations.Count==4&&!File.Exists(guard.ReportPath),"duplicate operation or legacy meta.rev");
            window.Close();Need(!window.IsVisible,"settled window did not close");
            Console.WriteLine($"ORDER_INVOICE_SHEET_RESULT actual_xlsx=true actual_review=true primary={primary} pair_shape={(sameSet?"same_set":"split_overlap")} stale_peer_refused=true one_outer_receipt=true own_undo_redo=true native_restore=true retained_foreign_peer=true journal=0->5 meta_rev=0 file_chooser_bypassed_test_only=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally {EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}
