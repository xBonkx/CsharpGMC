using System.Collections;
using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeProcurementFirstReceiptChecks
{
    private const string ManufacturedRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-manufactured-next-fixture-3012";
    private const string ManufacturedDatabase="GmcSmetaPilot_Test_Dot_ProcurementManufacturedNext_20261230";
    private static readonly Guid ManufacturedDatabaseId=Guid.Parse("BBDA342A-5BFC-4E74-B86C-8E7DC57B6106");
    private const int ManufacturedObject=10019,ManufacturedDocument=20069,ManufacturedSystem=32768;
    private const long ManufacturedPosition=58635,ManufacturedProcurement=4217,ManufacturedPeer=58634,ManufacturedPeerProcurement=4215;
    private const decimal ManufacturedPlanned=9m,ManufacturedFirst=3.25m,ManufacturedSecond=2m;
    private const string ManufacturedFirstDocument="QA manufacturing partial first";
    private const string ManufacturedFirstNote="QA actual manufacturing first receipt";
    private const string ManufacturedSecondDocument="из цеха";
    private const string ManufacturedSecondNote="QA actual manufacturing second receipt";
    private const string ManufacturedStageMenu="В изготовлении (цех)";
    private const string ManufacturedReceiptMenu="Изготовлено → на склад…";
    private static readonly NativeScope ManufacturedScope=new(ManufacturedObject,ManufacturedDocument,ManufacturedSystem,
        WholeDocument:true,AuditProcurementPosition:ManufacturedPosition,AllowScalarJournal:true);

    private static SqlWriteValue[] ReadManufacturedTarget(string cs)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,Deployment);
        using var cmd=new SqlCommand("""
            SELECT pr.id,pr.position_id,pr.supplier_id,pr.source,pr.stage,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,
                pr.cost_price,pr.responsible,pr.replacement,pr.direct_to_site,pr.note,pr.updated_at,pr.updated_by,pr.buy_name
            FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id
            WHERE pr.id=@procurement AND p.id=@position AND s.contract_id=@doc;
            """,conn,tx);
        cmd.Parameters.Add("@procurement",SqlDbType.BigInt).Value=ManufacturedProcurement;
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=ManufacturedPosition;
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=ManufacturedDocument;
        using var reader=cmd.ExecuteReader();
        Need(reader.Read()&&reader.FieldCount==17,"natural manufactured target native image absent");
        var result=Enumerable.Range(0,reader.FieldCount).Select(j=>SqlWriteValue.From(reader.IsDBNull(j)?null:reader.GetValue(j))).ToArray();
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous manufactured target");
        reader.Close();tx.Commit();
        return result;
    }

    private static void VerifyManufacturedStage(object entry,Guid session,Native before,Native after,
        SqlWriteValue[] targetBefore,SqlWriteValue[] targetAfter)
    {
        // Only the two native Stage/source fields are owned by this actual
        // typed status action. Audit and writer-maintained stamps are the
        // expected companions; every other exact target column is retained.
        var prepared=Member<SqlWritePreparedCommand>(entry,"Command");
        var result=Member<SqlWriteExecutionResult>(entry,"Result");
        Need(prepared.Adapter is SqlProcurementFieldCommand stage&&stage.Field==SqlProcurementField.Stage,
            "manufactured setup must use the existing typed stage writer");
        var receipt=SqlWriteReceipt.RequireConfirmed(session,prepared.Intent,result);
        SqlWriteAppliedChange[] expected=
        [
            new(new(SqlWriteEntity.Procurement,ManufacturedProcurement,"source"),SqlWriteValue.From("buy"),SqlWriteValue.From("shop")),
            new(new(SqlWriteEntity.Procurement,ManufacturedProcurement,"stage"),SqlWriteValue.From("plan"),SqlWriteValue.From("shop_work"))
        ];
        Need(receipt.Changes.Count==2&&expected.All(x=>receipt.Changes.Contains(x)),
            "manufactured stage receipt does not own exactly source/stage");
        var journal=after.Journal.Single();
        Need(journal.Operation==prepared.Intent.OperationId&&journal.Session==session&&journal.Generated.Length==0&&
            journal.Hash.SequenceEqual(Convert.FromHexString(prepared.Intent.RequestFingerprint))&&
            journal.Payload.SequenceEqual(SqlWriteReceiptCodec.Encode(receipt))&&
            journal.Notification.SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,prepared.Intent.ProtocolEpoch)),
            "manufactured setup exact first typed J1 absent");
        Need(before.Movements.Length==0&&after.Movements.Length==0&&before.Audit.Length==172&&after.Audit.Length==173&&
            before.Audit.Zip(after.Audit).All(p=>p.First.SequenceEqual(p.Second)),
            "manufactured setup modified stock or historical audit");
        var audit=after.Audit[^1];
        Need(audit[3].Equals(SqlWriteValue.From("procurement"))&&audit[4].Equals(SqlWriteValue.From(ManufacturedPosition))&&
            audit[5].Equals(SqlWriteValue.From("update"))&&targetBefore.Length==17&&targetAfter.Length==17&&
            targetBefore[3].Equals(SqlWriteValue.From("buy"))&&targetBefore[4].Equals(SqlWriteValue.From("plan"))&&
            targetAfter[3].Equals(SqlWriteValue.From("shop"))&&targetAfter[4].Equals(SqlWriteValue.From("shop_work"))&&
            targetAfter[14].Value is DateTime&&!targetAfter[14].Equals(targetBefore[14])&&targetAfter[15].Equals(audit[2])&&
            Enumerable.Range(0,17).Except([3,4,14,15]).All(i=>targetBefore[i].Equals(targetAfter[i])),
            "manufactured state was not established by the exact stage/source action");
    }

    // P2.3: this is an existing real historical material (not seeded
    // shop state). Establish manufacturing with its real status action,
    // then use the exact same first/next warehouse route and own inverse.
    internal static int RunManufactured(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null;ProcurementWindow? window=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            FixtureForRun=ReadNextBinding(manifest,Scenario.Manufactured);
            var cs=ExactConnection(manifest);
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),
                "manufactured exact installed runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&
                lease.Objects.Any(o=>o.Id==ManufacturedObject&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==ManufacturedDocument&&d.ObjectId==ManufacturedObject&&d.Kind=="kp"&&
                    !d.Locked&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived&&d.BaseContractId is null),
                "natural ordinary historical owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            var baseline=Read(cs,Deployment,ManufacturedScope);
            var baselineRest=Read(cs,Deployment,ManufacturedScope with {ExcludedProcurement=ManufacturedProcurement});
            var originalTarget=ReadManufacturedTarget(cs);
            Need(baseline.Journal.Length==0&&baseline.Movements.Length==0&&baseline.Audit.Length==172&&
                originalTarget[0].Equals(SqlWriteValue.From(ManufacturedProcurement))&&
                originalTarget[1].Equals(SqlWriteValue.From(ManufacturedPosition))&&
                originalTarget[3].Equals(SqlWriteValue.From("buy"))&&originalTarget[4].Equals(SqlWriteValue.From("plan")),
                "fresh real material must be buy/plan J0, never seed shop");
            using(var marker=new FileStream(Path.Combine(Root,AttemptFile),FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,Position=ManufacturedPosition,StartedUtc=DateTime.UtcNow});
            using var diagnostic=new FirstReceiptDiagnostic();
            var profile=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,ManufacturedDocument,"QA actual manufacturing receipt",Deployment,floor,
                reportObjectId:ManufacturedObject,scopedReportOwner:()=>lease.Cursor)
                {ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1366,Height=820};
            window=Open(lease.Cursor);
            var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Member<bool>(pane,"ScopedBuyReportReady");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlServerProcurement.BuyRow Row(long id)=>Basis().Snapshot.Rows.Single(r=>r.PositionId==id);
            ProcurementPreviewRow Shown(long id)=>Named<DataGrid>(pane,"BuyGrid").Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            void Select()=>SelectActualPosition(pane,Ready,Shown(ManufacturedPosition));
            Guid Session()=>Member<Guid>(pane,"_scopedBuySession");
            var statusButton=Named<Button>(pane,"ProcurementStatusButton");
            ContextMenu? opened=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{
                if(sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,statusButton))opened=menu;
            }),true);
            MenuItem Offer(string caption)
            {
                opened=null;Click(statusButton);Program.PumpUntil(()=>opened is {IsOpen:true},"actual manufactured procurement status menu");
                return opened!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,caption));
            }
            void Gesture(MenuItem item)=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
            void Reopen(string label)
            {
                var old=Session();var floor=Basis().Cursor;
                CloseForReopen(window!,pane,Ready,label);
                window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;
                statusButton=Named<Button>(pane,"ProcurementStatusButton");window.Show();
                Program.PumpUntil(Ready,label+" authoritative reopen");
                Need(Session()!=old&&History(true).Count==0&&History(false).Count==0,"manufactured reopen inherited local history");
            }
            void PeerUnchanged()
            {
                Need(Row(ManufacturedPeer) is {ProcurementId:ManufacturedPeerProcurement,Qty:3m,Source:"buy",Stage:"plan",Received:0m,Issued:0m},
                    "natural peer changed");
            }
            Program.PumpUntil(Ready,"complete actual natural KP procurement");
            Need(Basis().ContractId==ManufacturedDocument&&Basis().ProjectionAdmitted&&Basis().NextReceiptRegistered&&
                Row(ManufacturedPosition) is {ProcurementId:ManufacturedProcurement,Qty:ManufacturedPlanned,Source:"buy",
                    Stage:"plan",Received:0m,Issued:0m,Work:false,OutOfKp:false,ParentPositionId:null}&&
                SqlServerProcurement.CanSelectFirstReceipt(Basis(),ManufacturedPosition),
                "historical material not admitted by ordinary reviewed procurement route");
            PeerUnchanged();
            var stageSession=Session();
            Select();var stageMenu=Offer(ManufacturedStageMenu);
            Need(stageMenu.IsEnabled,"actual В изготовлении (цех) denied; do not bypass normal route");
            try{Gesture(stageMenu);}finally{opened!.IsOpen=false;}
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&
                Row(ManufacturedPosition).Stage=="shop_work"&&Row(ManufacturedPosition).Source=="shop",
                "actual manufacturing stage protected write");
            var staged=Read(cs,Deployment,ManufacturedScope);
            VerifyManufacturedStage(History(true)[0]!,stageSession,baseline,staged,originalTarget,ReadManufacturedTarget(cs));
            Need(Read(cs,Deployment,ManufacturedScope with {ExcludedProcurement=ManufacturedProcurement}).Graph==baselineRest.Graph,
                "manufacturing stage altered unrelated native graph");
            PeerUnchanged();
            Console.WriteLine("OWNED_MANUFACTURED typed actual stage buy/plan -> shop/shop_work J1, no seeded workshop state");
            Reopen("manufacturing stage J1");
            var firstSession=Session();
            Need(firstSession!=stageSession&&Row(ManufacturedPosition).Source=="shop"&&Row(ManufacturedPosition).Stage=="shop_work",
                "genuine manufacturing status lost at reopen");
            Select();var item=Offer("Пришло на склад…");Need(item.IsEnabled,"first partial of actual shop material denied");
            var day=DateTime.Today;
            try
            {
                FillMovement(window!,()=>Gesture(item),day,editedQuantity:ManufacturedFirst,position:ManufacturedPosition,
                    planned:ManufacturedPlanned,defaultDocument:"",documentOverride:ManufacturedFirstDocument,noteOverride:ManufacturedFirstNote);
            }
            finally{opened!.IsOpen=false;}
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(ManufacturedPosition).Received==ManufacturedFirst,
                "actual partial manufacturing first arrival");
            var first=Read(cs,Deployment,ManufacturedScope);
            var firstProof=VerifyReceipt(cs,Deployment,firstSession,History(true)[0]!,first,false,position:ManufacturedPosition);
            var firstMovement=first.Movements.Single();
            void VerifyMovement(Native state,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement proof,decimal quantity,string document,string note)
            {
                var row=state.Movements.Single(x=>x[0].Equals(SqlWriteValue.From(proof.MovementId)));
                Need(row[1].Equals(SqlWriteValue.From(ManufacturedPosition))&&row[2].Equals(SqlWriteValue.From("in"))&&
                    row[3].Equals(SqlWriteValue.From(DateTime.SpecifyKind(day,DateTimeKind.Unspecified)))&&
                    row[4].Equals(SqlWriteValue.From((double)quantity))&&row[5].Equals(SqlWriteValue.From(document))&&
                    row[6].Value is null&&row[7].Equals(SqlWriteValue.From(note))&&row[8].Value is string&&row[9].Value is DateTime&&
                    state.Audit[^1][0].Equals(SqlWriteValue.From(proof.Proof.AuditId))&&
                    state.Audit[^1][3].Equals(SqlWriteValue.From("movement"))&&
                    state.Audit[^1][4].Equals(SqlWriteValue.From(ManufacturedPosition))&&state.Audit[^1][5].Equals(SqlWriteValue.From("in")),
                    "manufactured exact native stock movement/audit mismatch");
            }
            VerifyMovement(first,firstProof,ManufacturedFirst,ManufacturedFirstDocument,ManufacturedFirstNote);
            Need(first.Graph==staged.Graph&&first.Journal.Length==2&&first.Audit.Length==174&&
                staged.Audit.Zip(first.Audit).All(p=>p.First.SequenceEqual(p.Second))&&first.Journal.Any(x=>SameJournal(x,staged.Journal[0]))&&
                Row(ManufacturedPosition).Stage=="shop_work"&&Row(ManufacturedPosition).Source=="shop"&&Row(ManufacturedPosition).Status=="part_stock",
                "first arrival modified genuine manufacturing stage or historical graph");
            PeerUnchanged();
            Console.WriteLine($"OWNED_MANUFACTURED first partial through ordinary stock J2 qty={ManufacturedFirst} movement={firstProof.MovementId}");
            Reopen("manufacturing first J2");
            var nextSession=Session();
            Need(nextSession!=firstSession&&nextSession!=stageSession&&Row(ManufacturedPosition).Received==ManufacturedFirst&&
                Row(ManufacturedPosition).Stage=="shop_work"&&Row(ManufacturedPosition).Source=="shop"&&
                SqlServerProcurement.CanSelectNextReceipt(Basis(),ManufacturedPosition)&&!SqlServerProcurement.CanSelectFirstReceipt(Basis(),ManufacturedPosition),
                "actual manufacturing next must be admitted only with independent partial");
            Select();item=Offer(ManufacturedReceiptMenu);Need(item.IsEnabled,"actual Изготовлено → на склад following partial denied");
            try
            {
                FillMovement(window!,()=>Gesture(item),day,received:ManufacturedFirst,editedQuantity:ManufacturedSecond,
                    position:ManufacturedPosition,planned:ManufacturedPlanned,defaultDocument:ManufacturedSecondDocument,
                    documentOverride:ManufacturedSecondDocument,noteOverride:ManufacturedSecondNote);
            }
            finally{opened!.IsOpen=false;}
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(ManufacturedPosition).Received==ManufacturedFirst+ManufacturedSecond,
                "actual manufactured second received");
            Native VerifyState(int count,decimal received,Native previous)
            {
                var n=Read(cs,Deployment,ManufacturedScope);
                Need(n.Graph==staged.Graph&&n.Movements.Length==(received==ManufacturedFirst?1:2)&&
                    n.Journal.Length==count&&n.Audit.Length==baseline.Audit.Length+count&&
                    n.Journal.Count(x=>x.Session==stageSession)==1&&n.Journal.Count(x=>x.Session==firstSession)==1&&
                    n.Journal.Count(x=>x.Session==nextSession)==count-2&&
                    previous.Journal.All(a=>n.Journal.Any(b=>SameJournal(a,b)))&&previous.Audit.Zip(n.Audit).All(p=>p.First.SequenceEqual(p.Second))&&
                    n.Movements.Single(x=>x[0].Equals(firstMovement[0])).SequenceEqual(firstMovement)&&
                    Row(ManufacturedPosition).Received==received&&Shown(ManufacturedPosition).ReceivedValue==received&&
                    Row(ManufacturedPosition).Source=="shop"&&Row(ManufacturedPosition).Stage=="shop_work"&&
                    Row(ManufacturedPosition).Status=="part_stock"&&!File.Exists(guard.ReportPath),
                    "manufactured stage/first receipt/native peer/history changed");
                PeerUnchanged();return n;
            }
            var second=VerifyState(3,ManufacturedFirst+ManufacturedSecond,first);
            var secondProof=VerifyReceipt(cs,Deployment,nextSession,History(true)[0]!,second,false,next:true,position:ManufacturedPosition);
            VerifyMovement(second,secondProof,ManufacturedSecond,ManufacturedSecondDocument,ManufacturedSecondNote);
            Need(firstProof.MovementId!=secondProof.MovementId,"second manufacturing stock row must have a new identity");
            Console.WriteLine($"OWNED_MANUFACTURED actual menu defaults из цеха J3 qty={ManufacturedSecond} movement={secondProof.MovementId}");
            Select();item=Offer(ManufacturedReceiptMenu);Need(!item.IsEnabled,"third manufacturing arrival unexpectedly enabled");opened!.IsOpen=false;
            Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
            var movementGrid=Named<DataGrid>(pane,"MovementHistoryGrid");
            Program.PumpUntil(()=>movementGrid.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==secondProof.MovementId),
                "actual manufacturing owned movement history");
            var selectedMovement=movementGrid.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==secondProof.MovementId);
            movementGrid.SelectedItem=selectedMovement;var remove=Named<Button>(pane,"MovementDeleteButton");
            Program.PumpUntil(()=>remove.IsEnabled,"manufactured own cancellation enabled");
            RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window!,()=>Click(remove),"Отмена своего прихода",
                $"Отменить свой приход на {selectedMovement.Qty:0.###} {Shown(ManufacturedPosition).Unit}?\n"+
                $"Позиция: {Shown(ManufacturedPosition).EstimateName}\nДата: {selectedMovement.Date:dd.MM.yyyy}\nОстаток и статус будут пересчитаны.");
            Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(ManufacturedPosition).Received==ManufacturedFirst,
                "manufacturing own second receipt cancellation");
            var undo=VerifyState(4,ManufacturedFirst,second);
            var undone=VerifyReceipt(cs,Deployment,nextSession,History(false)[0]!,undo,true,next:true,position:ManufacturedPosition);
            void VerifyUndo(Native n,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement proof,long movement)
            {
                Need(proof.MovementId==movement&&n.Audit[^1][0].Equals(SqlWriteValue.From(proof.Proof.AuditId))&&
                    n.Audit[^1][4].Equals(SqlWriteValue.From(movement))&&n.Audit[^1][5].Equals(SqlWriteValue.From("delete")),
                    "manufacturing inverse targeted wrong physical movement");
            }
            VerifyUndo(undo,undone,secondProof.MovementId);
            window!.Activate();Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(false),"manufacturing host own redo");
            pane.UseOwnHistoryToolbar(false);
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&History(false).Count==0&&
                Row(ManufacturedPosition).Received==ManufacturedFirst+ManufacturedSecond,"manufacturing own redo");
            var redo=VerifyState(5,ManufacturedFirst+ManufacturedSecond,undo);
            var redone=VerifyReceipt(cs,Deployment,nextSession,History(true)[0]!,redo,false,next:true,position:ManufacturedPosition);
            VerifyMovement(redo,redone,ManufacturedSecond,ManufacturedSecondDocument,ManufacturedSecondNote);
            Need(redone.MovementId!=secondProof.MovementId,"redo reused deleted manufacturing movement ID");
            Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(true),"manufacturing host own final undo");
            pane.UseOwnHistoryToolbar(true);
            Program.PumpUntil(()=>Ready()&&History(false).Count==1&&Row(ManufacturedPosition).Received==ManufacturedFirst,"manufacturing final undo");
            var final=VerifyState(6,ManufacturedFirst,redo);
            var finalProof=VerifyReceipt(cs,Deployment,nextSession,History(false)[0]!,final,true,next:true,position:ManufacturedPosition);
            VerifyUndo(final,finalProof,redone.MovementId);
            Reopen("manufacturing final own cancellation J6");
            VerifyState(6,ManufacturedFirst,final);
            Need(History(true).Count==0&&History(false).Count==0,"manufacturing reopen unexpectedly retained history");
            Console.WriteLine("PASS P2.3 natural historical material, actual shop stage J1, first partial J2, Изготовлено → на склад J3, own undo/redo/final undo J4-6, genuine shop stage and original A/history/peer preserved, meta.rev=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{EstimateUiSettings.CheckProfileDirectory=previousProfile;app?.Shutdown();}
    }
}
