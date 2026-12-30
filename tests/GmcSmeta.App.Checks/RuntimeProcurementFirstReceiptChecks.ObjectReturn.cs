using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// R33: real ordinary back editor and default-No confirmations, then exact
// native independent issue/return receipts and same-session inverse. The
// runner cannot enter a database until a later reviewed fresh GUID is pinned.
internal static partial class RuntimeProcurementFirstReceiptChecks
{
    private const string ReturnRoot=@"D:\GMC-S01-Dot-Cache-20261226\procurement-object-return-fixture-3012b";
    private const string ReturnDatabase="GmcSmetaPilot_Test_Dot_ProcurementObjectReturn_20261230B";
    // Fresh B only, after consumed A's real native witness refusal. Exact
    // independent checksummed source and 40 original table hashes; no replay A.
    private static readonly Guid ReturnDatabaseId=Guid.Parse("301745b5-05e1-4546-9452-2599f40fb2c5");
    private const string ReturnOriginalCanonicalSha="DEA16E397BA04701456EA296D727DCBCA545437A917E49110A7E2D4DFE478714";
    private const string ReturnSourceBackupSha="018C4420EF316C37C77345A41126FBE99FA464536D7381CF3124D15D4C4CCF72";
    private const string ReturnDoc="QA independent object return R33",ReturnNote="QA own return note";
    private const string PeerReturnDoc="QA stale independent peer return",PeerReturnNote="QA peer return only";
    private const string ReturnRefusal="Не подтверждены единственные независимые приход и выдача или доступный возврат с объекта. Обновите закупки.";
    private const decimal OriginalReceived=12.5m,OriginalIssued=7.25m,ReturnQuantity=2.125m,PeerReturnQuantity=1.25m;
    private static readonly DateTime SeedArrivalDay=new(2026,12,20),SeedIssueDay=new(2026,12,21);

    // Independent preinstall seed proof and after-install native canonical
    // comparison belong to the approved fixture, not to the app's own result.
    private sealed record ReturnSeedPin(Guid DatabaseId,Guid Epoch,string Deployment,string SourceBackupSha256,
        string InstalledCanonicalSha256,long ArrivalId,long IssueId,DateTime ArrivalCreatedAt,DateTime IssueCreatedAt);
    private static (string Connection,ReturnSeedPin Seed) ExactReturnTarget(string manifest)
    {
        Need(ReturnDatabaseId!=Guid.Empty&&ReturnDatabaseId!=Full.DatabaseId&&ReturnDatabaseId!=Partial.DatabaseId&&
            Path.GetFullPath(manifest)==Path.Combine(ReturnRoot,"approved-target.json")&&
            Environment.MachineName=="WIN-03810OJ4GLM"&&Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&!File.Exists(Path.Combine(ReturnRoot,"wpf-attempt.json")),
            "R33 exact fresh private fixture not pinned or used; no replay");
        using var original=JsonDocument.Parse(File.ReadAllText(Path.Combine(ReturnRoot,"fresh-original-evidence.json")));
        var originalProof=original.RootElement;
        using(var stream=File.OpenRead(Path.Combine(ReturnRoot,"native-original40.log")))
            Need(originalProof.GetProperty("DatabaseGuid").GetGuid()==ReturnDatabaseId&&
                originalProof.GetProperty("Database").GetString()==ReturnDatabase&&
                originalProof.GetProperty("SourceBackupSha256").GetString()==ReturnSourceBackupSha&&
                originalProof.GetProperty("OriginalCanonicalSha256").GetString()==ReturnOriginalCanonicalSha&&
                originalProof.GetProperty("NativeTableCount").GetInt32()==40&&originalProof.GetProperty("RuntimeEmpty").GetBoolean()&&
                originalProof.GetProperty("JournalTableAbsent").GetBoolean()&&
                originalProof.GetProperty("NativeDocumentMovements").GetInt32()==0&&
                originalProof.GetProperty("NativeShipmentLines").GetInt32()==0&&originalProof.GetProperty("NativeDocumentAudit").GetInt32()==0&&
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))==ReturnOriginalCanonicalSha,
                "R33 exact fresh 40-table preinstall native proof changed");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(ReturnRoot,"runtime-evidence","installation-status.json")));
        using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(ReturnRoot,"return-activation.log")));
        using var status=JsonDocument.Parse(File.ReadAllText(Path.Combine(ReturnRoot,"return-status.json")));
        var seed=JsonSerializer.Deserialize<ReturnSeedPin>(File.ReadAllText(Path.Combine(ReturnRoot,"return-approved-binding.json")))
            ??throw new InvalidOperationException("R33 native seed binding missing");
        var t=target.RootElement;var i=install.RootElement;var a=activation.RootElement;var s=status.RootElement;
        string Text(JsonElement json,string key)=>json.GetProperty(key).GetString()??"";
        var kind=s.GetProperty("Kinds").EnumerateArray().Single();
        Need(seed.DatabaseId==ReturnDatabaseId&&seed.Epoch!=Guid.Empty&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(seed.Deployment)&&seed.SourceBackupSha256==ReturnSourceBackupSha&&
            seed.InstalledCanonicalSha256 is {Length:64} canonical&&canonical.All(char.IsAsciiHexDigitUpper)&&
            seed.ArrivalId>0&&seed.IssueId>0&&seed.ArrivalId!=seed.IssueId&&
            seed.ArrivalCreatedAt.Date==SeedArrivalDay&&seed.IssueCreatedAt.Date==SeedIssueDay&&seed.ArrivalCreatedAt<seed.IssueCreatedAt&&
            Text(t,"Database")==ReturnDatabase&&Text(t,"Server")==Environment.MachineName&&t.GetProperty("DatabaseGuid").GetGuid()==ReturnDatabaseId&&
            Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==ReturnDatabase&&i.GetProperty("DatabaseGuid").GetGuid()==ReturnDatabaseId&&
            Text(i,"Deployment")==seed.Deployment&&i.GetProperty("Epoch").GetGuid()==seed.Epoch&&i.GetProperty("ContractVersion").GetInt32()==1&&
            i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean()&&
            Text(a,"Status")=="ADAPTER_ENABLED"&&Text(a,"Operation")=="--enable-procurement-object-return"&&Text(a,"Database")==ReturnDatabase&&
            Text(a,"Scope")=="DATABASE_METADATA_ONLY"&&a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
            a.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&!a.GetProperty("OwnerGraphVerified").GetBoolean()&&
            !a.GetProperty("RuntimeStartupVerified").GetBoolean()&&
            Text(s,"Scope")=="DATABASE_METADATA_ONLY"&&!s.GetProperty("RuntimeStartupVerified").GetBoolean()&&
            !s.GetProperty("OwnerGraphVerified").GetBoolean()&&s.GetProperty("GeneratedIdentitySlotVerified").GetBoolean()&&s.GetProperty("NativeRangesVerified").GetBoolean()&&
            Text(s,"LiveActivation")==SqlRuntimeOptionalAdapterStatus.LiveActivation&&
            Text(kind,"Kind")==SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind&&Text(kind,"Status")=="READY"&&
            Text(kind,"Reason")=="METADATA_ONLY"&&kind.GetProperty("TypedAdapterRegistered").GetBoolean(),
            "R33 exact seed/official install/explicit metadata opt-in proof mismatch");
        FixtureForRun=new(ReturnRoot,ReturnDatabase,seed.Deployment,ReturnDatabaseId,seed.Epoch,true);
        var cs=Text(t,"ConnectionString");var exact=new SqlRuntimeInstallTarget(cs,Environment.MachineName,ReturnDatabase,ReturnDatabaseId);
        using var conn=new Microsoft.Data.SqlClient.SqlConnection(exact.ConnectionString);conn.Open();exact.RequireIdentity(conn);
        return (cs,seed);
    }

    private static void RequireReturnSeed(Native native,ReturnSeedPin seed)
    {
        Need(native.Journal.Length==0&&native.Audit.Length==0&&native.Movements.Length==2,"R33 fresh two-row seeded native J0 required");
        void Original(long id,string kind,double quantity,DateTime date,DateTime created,string document,string note)
        {
            var row=native.Movements.Single(x=>x[0].MatchesNative(id));
            Need(row.Length==10&&row[1].MatchesNative(Position)&&row[2].MatchesNative(kind)&&
                row[3].MatchesNative(date)&&row[4].MatchesNative(quantity)&&row[5].MatchesNative(document)&&row[6].Value is null&&
                row[7].MatchesNative(note)&&row[8].MatchesNative("QA-R33-SEED")&&
                row[9].MatchesNative(DateTime.SpecifyKind(created,DateTimeKind.Unspecified)),"R33 exact seeded source native row mismatch");
        }
        Original(seed.ArrivalId,"in",12.5d,SeedArrivalDay,seed.ArrivalCreatedAt,"QA R33 incoming source","QA native arrival");
        Original(seed.IssueId,"out",7.25d,SeedIssueDay,seed.IssueCreatedAt,"QA R33 outgoing source","QA native independent issue");
    }

    private static void CheckReturnSource(SqlWriteIntent inverse,SqlWriteIntent original,SqlServerProcurement.OwnedFirstReceipt.Proof proof)
    {
        var source=inverse.Expectations.Single(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"procurement_receipt_source"));
        Need(inverse.ClientSessionId==original.ClientSessionId&&inverse.OperationId!=original.OperationId&&
            source.Expected.MatchesNative(SqlWriteFingerprint.ComputeJsonEvidence(new SqlServerProcurement.OwnedFirstReceipt.Source(new(original),proof))),
            "R33 inverse/redo did not bind exact own preceding durable source");
    }

    private static (SqlWriteIntent Intent,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement Ack)
        VerifyPeerReturn(string cs,SqlServerProcurement.OwnedFirstReceipt command,SqlWriteExecutionResult result,SqlWriteFeedCursor floor,Native state)
    {
        var intent=command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,result);
        Need(command.MovementKind=="back"&&command.PositionId==Position&&command.Kind==SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind&&
            receipt.Changes.Count==1&&receipt.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Position,Position,"procurement_object_return"),
            "wrong exact independent peer route");
        var journal=state.Journal.Single(x=>x.Operation==intent.OperationId);
        var ack=Wait(command.ConfirmAsync(cs,result,floor),"protected independent return acknowledgement");
        Need(ack.MatchesCurrent&&ack.OperationId==intent.OperationId&&journal.Session==intent.ClientSessionId&&
            journal.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            SqlWriteReceiptCodec.Encode(receipt).SequenceEqual(journal.Payload)&&
            SqlWriteNotificationCodec.Encode(receipt,intent.ProtocolEpoch).SequenceEqual(journal.Notification)&&
            SqlServerProcurement.OwnedFirstReceipt.EncodeProof(intent,Deployment,ack.Proof).SequenceEqual(journal.Generated)&&
            command.VerifyGeneratedProof(journal.Generated,new(intent))==ack.Proof,
            "peer exact return durable journal/notification/readback mismatch");
        return (intent,ack);
    }

    private static void VerifyReturnNative(Native state,SqlServerProcurement.OwnedFirstReceipt.Acknowledgement ack,
        bool undo,DateTime day,decimal quantity,string document,string note,long? original=null)
    {
        var audit=state.Audit[^1];
        Need(audit[0].MatchesNative(ack.Proof.AuditId)&&
            audit[4].MatchesNative(undo?ack.MovementId:Position)&&audit[5].MatchesNative(undo?"delete":"back"),
            "R33 exact own native audit mismatch");
        if(undo)
        {
            Need(original==ack.MovementId&&state.Movements.All(x=>!x[0].MatchesNative(ack.MovementId)),
                "R33 inverse did not remove exact owned return");
            return;
        }
        var movement=state.Movements.Single(x=>x[0].MatchesNative(ack.MovementId));
        Need(movement[1].MatchesNative(Position)&&movement[2].MatchesNative("back")&&
            movement[3].MatchesNative(DateTime.SpecifyKind(day,DateTimeKind.Unspecified))&&
            movement[4].MatchesNative((double)quantity)&&movement[5].MatchesNative(document)&&movement[6].Value is null&&
            movement[7].MatchesNative(note)&&movement[8].Value is string {Length:>0}&&movement[9].Value is DateTime,
            "R33 exact generated native back document/qty/date/actor/created_at mismatch");
    }

    internal static int RunObjectReturn(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        Application? app=null;ProcurementWindow? window=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            var (cs,seed)=ExactReturnTarget(manifest);
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"R33 exact admitted runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="kp"&&!d.Locked&&!d.IsStage&&!d.StageRest&&
                    !d.IsKpArchived&&d.BaseContractId is null),"R33 exact ordinary owner unavailable");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            Native NativeRead()=>Read(cs,Deployment,new(ObjectId,DocumentId,SystemId,WholeDocument:true,ObjectReturn:true));
            var baseline=NativeRead();RequireReturnSeed(baseline,seed);
            using(var marker=new FileStream(Path.Combine(Root,"wpf-attempt.json"),FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,Position,seed.ArrivalId,seed.IssueId,
                    seed.InstalledCanonicalSha256,NativeBaselineDigest=SnapshotDigest(baseline),StartedUtc=DateTime.UtcNow});
            using var diagnostic=new FirstReceiptDiagnostic();
            var profile=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA R33 independent object return",Deployment,floor,
                reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor)
                {ShowActivated=true,ShowInTaskbar=false,WindowState=WindowState.Normal,Width=1366,Height=820};
            window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&
                Member<bool>(pane,"ScopedBuyReportReady")&&!Member<bool>(pane,"_openingScopedReceipt");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Member<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlWriteFeedCursor Observed()=>Member<SqlWriteFeedCursor>(pane,"_scopedBuyHistoryCursor");
            SqlServerProcurement.BuyRow Row(long id)=>Basis().Snapshot.Rows.Single(r=>r.PositionId==id);
            IList History(bool undo)=>Member<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            ProcurementPreviewRow Shown(long id)=>Named<DataGrid>(pane,"BuyGrid").Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id);
            void Select(long id)=>SelectActualPosition(pane,Ready,Shown(id));
            Program.PumpUntil(Ready,"R33 complete actual procurement");
            var ownerSession=Member<Guid>(pane,"_scopedBuySession");var staleSession=ownerSession;
            var day=DateTime.Today;
            Need(day>=SeedIssueDay&&ownerSession!=Guid.Empty,"R33 valid actual date/session required");
            void CheckUi(decimal issued)
            {
                Need(Basis().ContractId==DocumentId&&Row(Position) is {ProcurementId:Procurement,Qty:15m,Received:OriginalReceived,Work:false,OutOfKp:false}&&
                    Row(Position).Issued==issued&&Shown(Position).ReceivedValue==OriginalReceived&&Shown(Position).IssuedValue==issued&&
                    Row(Peer) is {ProcurementId:PeerProcurement,Received:0m,Issued:0m,Stage:"paid"}&&
                    Shown(Peer).IssuedValue==0m,"R33 actual owner/peer/visible net quantity mismatch");
            }
            CheckUi(OriginalIssued);
            Need(SqlServerProcurement.CanSelectObjectReturn(Basis(),Position)&&History(true).Count==0&&History(false).Count==0,
                "R33 exact ordinary display candidate or history mismatch");
            var statusBefore=Row(Position).Status;
            var status=Named<Button>(pane,"ProcurementStatusButton");ContextMenu? opened=null;bool? initialDisabled=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{
                if(sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,status))
                {
                    opened=menu;
                    initialDisabled=menu.Items.OfType<MenuItem>().SingleOrDefault(m=>Equals(m.Header,"Возврат с объекта…")) is {IsEnabled:false};
                }
            }),true);
            MenuItem ReturnMenu(bool allowed=true)
            {
                Select(Position);opened=null;initialDisabled=null;Click(status);
                Program.PumpUntil(()=>opened is {IsOpen:true},"R33 actual procurement popup");
                var item=opened!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Возврат с объекта…"));
                Need(initialDisabled==true,"R33 menu enabled before exact witness capture");
                if(allowed)Program.PumpUntil(()=>opened.IsOpen&&item.IsEnabled,"R33 native offer enabled only after exact probe");
                return item;
            }
            void Fill(MenuItem item,decimal amount,bool cancel=false,string? warning=null,string warningTitle="Проверка")=>
                FillMovement(window!,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),day,OriginalReceived,amount,cancel:cancel,
                    defaultDocument:"",documentOverride:ReturnDoc,noteOverride:ReturnNote,objectReturn:true,issued:OriginalIssued,
                    warningText:warning,warningTitle:warningTitle);
            void ShowReturn(decimal amount,bool yes,Action? beforeAnswer=null,Action? offerReady=null)
            {
                var item=ReturnMenu();
                offerReady?.Invoke();
                var body=$"{SqlServerProcurement.MovementKindLabel("back")}: 1 позиций, дата {day:dd.MM.yyyy}.\n"+
                    $"Количество по строкам: {Position}: {amount:0.######}\nИзменятся остатки и статусы выбранных позиций. Провести возврат?";
                try
                {
                    RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window!,()=>Fill(item,amount),"Подтверждение возврата",body,
                        answerYes:yes,beforeAnswer:beforeAnswer,expectedIntermediate:w=>w is ProcurementMovementDialog&&
                            ReferenceEquals(w.Owner,window)&&w.Title==SqlServerProcurement.MovementKindLabel("back"));
                }
                finally{opened!.IsOpen=false;}
            }
            void OriginalHistoryCannotDelete(params long[] ids)
            {
                Select(Position);Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
                var history=Named<DataGrid>(pane,"MovementHistoryGrid");
                Program.PumpUntil(()=>ids.All(id=>history.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==id)),
                    "R33 actual exact original/peer movement history");
                foreach(var id in ids)
                {
                    history.SelectedItem=history.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==id);
                    Need(!Named<Button>(pane,"MovementDeleteButton").IsEnabled&&!Named<Button>(pane,"MovementEditButton").IsEnabled&&
                        !pane.CanUseOwnHistoryToolbar(true),"R33 foreign/original movement unexpectedly mutable");
                }
            }
            Native CheckState(Native previous,int count,long? ownId=null)
            {
                var state=NativeRead();
                Need(state.Graph==baseline.Graph&&state.Movements.Length==(ownId is null?2:3)&&
                    baseline.Movements.All(old=>state.Movements.Single(r=>r[0].Equals(old[0])).SequenceEqual(old))&&
                    (ownId is null||state.Movements.Any(r=>r[0].MatchesNative(ownId.Value)))&&
                    state.Audit.Length==count&&state.Journal.Length==count&&state.Journal.Select(j=>j.Operation).Distinct().Count()==count&&
                    previous.Audit.Zip(state.Audit).All(p=>p.First.SequenceEqual(p.Second))&&
                    previous.Journal.All(a=>state.Journal.Any(b=>SameJournal(a,b)))&&!File.Exists(guard.ReportPath),
                    "R33 exact preimage/peer/native receipt changed");
                return state;
            }
            void NoWrite(string label)
            {
                Program.PumpUntil(Ready,label);
                var state=CheckState(baseline,0);CheckUi(OriginalIssued);
                Need(SnapshotDigest(state)==SnapshotDigest(baseline)&&History(true).Count==0&&History(false).Count==0,label+" wrote or fabricated own history");
            }
            OriginalHistoryCannotDelete(seed.ArrivalId,seed.IssueId);
            var menu=ReturnMenu();
            try{Fill(menu,ReturnQuantity,cancel:true);}finally{opened!.IsOpen=false;}
            NoWrite("R33 real editor Cancel");
            menu=ReturnMenu();
            try{Fill(menu,0m,warning:"Не выбраны позиции для движения.",warningTitle:"Движение");}finally{opened!.IsOpen=false;}
            NoWrite("R33 zero refusal");
            menu=ReturnMenu();
            try{Fill(menu,7.250001m,warning:"Количество возврата не может превышать выданное.");}finally{opened!.IsOpen=false;}
            NoWrite("R33 over-issued refusal");
            ShowReturn(ReturnQuantity,false);
            NoWrite("R33 real default No");

            // Commit a separately prepared typed return from a different
            // session while the owner's exact real confirmation remains held.
            var peerSession=Guid.NewGuid();
            SqlServerProcurement.OwnedFirstReceipt? peerCommand=null;
            SqlWriteExecutionResult? peerResult=null;
            Native? peerState=null;
            SqlServerProcurement.OwnedFirstReceipt.Acknowledgement? peerAck=null;
            SqlServerProcurement.ScopedBuySnapshot? heldBasis=null;SqlWriteFeedCursor? heldObserved=null;
            var footer=Named<TextBlock>(pane,"FooterText");
            var descriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))
                ??throw new InvalidOperationException("R33 actual footer observer missing");
            string? refusal=null;
            EventHandler observe=(_,_)=>{
                if(footer.Text is "Выбор или данные изменились. Возврат не отправлен." or
                    "Возврат с объекта не выполнен. Строка или её движения не прошли проверку SQL; обновите закупки." ||
                    footer.Text=="Возврат не отправлен: "+ReturnRefusal)refusal=footer.Text;
            };
            descriptor.AddValueChanged(footer,observe);
            try
            {
                ShowReturn(ReturnQuantity,true,beforeAnswer:()=>{
                    Need(heldBasis is not null&&heldObserved is not null&&peerSession!=ownerSession&&
                        ReferenceEquals(heldBasis,Basis())&&ReferenceEquals(heldObserved,Observed()),
                        "R33 owner frozen context changed before typed peer");
                    var offer=Wait(SqlServerProcurement.CaptureObjectReturnOfferAsync(cs,Deployment,heldBasis!,heldObserved!,Position),"peer exact native issue capture");
                    peerCommand=offer.CreateCommand(Deployment,heldBasis!,heldObserved!,new(Position,PeerReturnQuantity),day,PeerReturnDoc,PeerReturnNote,peerSession);
                    var prepared=SqlWriteExecutor.Prepare(peerCommand.Intent,peerCommand);
                    peerResult=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)),"peer exact return; no replay");
                    peerState=NativeRead();
                    (_,peerAck)=VerifyPeerReturn(cs,peerCommand,peerResult,heldObserved!,peerState);
                    Need(SnapshotDigest(CheckState(baseline,1,peerAck.MovementId))==SnapshotDigest(peerState),"peer native J1 not exact");
                    VerifyReturnNative(peerState,peerAck,false,day,PeerReturnQuantity,PeerReturnDoc,PeerReturnNote);
                    Console.WriteLine($"R33 peer confirmed while real owner Yes held J1 movement={peerAck.MovementId} operation={peerAck.OperationId}");
                },offerReady:()=>{heldBasis=Basis();heldObserved=Observed();});
                Program.PumpUntil(()=>Ready()&&refusal is not null,"R33 real stale owner terminal refusal");
            }
            finally{descriptor.RemoveValueChanged(footer,observe);}
            Need(peerState is not null&&peerCommand is not null&&peerResult is not null&&peerAck is not null&&
                refusal is not null&&SnapshotDigest(NativeRead())==SnapshotDigest(peerState)&&History(true).Count==0&&History(false).Count==0,
                "R33 stale owner changed peer or created own write/history");
            var savedPeer=peerState!;var savedAck=peerAck!;
            CloseForReopen(window,pane,Ready,"R33 stale owner closed");
            window=Open(savedAck.Cursor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            Program.PumpUntil(Ready,"R33 truthful peer state on reopen");status=Named<Button>(pane,"ProcurementStatusButton");
            ownerSession=Member<Guid>(pane,"_scopedBuySession");
            Need(ownerSession!=staleSession&&ownerSession!=peerSession&&History(true).Count==0&&History(false).Count==0,"R33 independent reopen inherited history");
            CheckUi(OriginalIssued-PeerReturnQuantity);
            OriginalHistoryCannotDelete(seed.ArrivalId,seed.IssueId,savedAck.MovementId);
            // Existing return witness deliberately refuses multiple returns;
            // current native prior set contains the peer's back.
            menu=ReturnMenu(allowed:false);
            Program.PumpUntil(()=>menu.ToolTip is string text&&text==ReturnRefusal,"R33 exact second-return proof refusal");
            Need(!menu.IsEnabled,"R33 second return unexpectedly admitted");opened!.IsOpen=false;
            var peerUndo=peerCommand!.CreateInverse(peerSession,peerResult!,savedAck,Guid.NewGuid());
            CheckReturnSource(peerUndo.Intent,peerCommand.Intent,savedAck.Proof);
            var preparedUndo=SqlWriteExecutor.Prepare(peerUndo.Intent,peerUndo);
            var undonePeerResult=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,preparedUndo)),"peer exact own inverse; no replay");
            var restoredPeer=CheckState(savedPeer,2);
            var (_,peerUndoAck)=VerifyPeerReturn(cs,peerUndo,undonePeerResult,savedAck.Cursor,restoredPeer);
            VerifyReturnNative(restoredPeer,peerUndoAck,true,day,PeerReturnQuantity,PeerReturnDoc,PeerReturnNote,savedAck.MovementId);
            CloseForReopen(window,pane,Ready,"R33 peer own inverse verified");
            window=Open(peerUndoAck.Cursor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            Program.PumpUntil(Ready,"R33 fresh owner after peer inverse");status=Named<Button>(pane,"ProcurementStatusButton");
            ownerSession=Member<Guid>(pane,"_scopedBuySession");
            Need(ownerSession!=staleSession&&ownerSession!=peerSession&&History(true).Count==0&&History(false).Count==0,"R33 fresh owner inherited history");
            CheckUi(OriginalIssued);
            ShowReturn(ReturnQuantity,true);
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&Row(Position).Issued==OriginalIssued-ReturnQuantity,"R33 actual own return confirmed");
            var nativeApplied=NativeRead();
            var ownAck=VerifyReceipt(cs,Deployment,ownerSession,History(true)[0]!,nativeApplied,false,objectReturn:true);
            var ownIntent=Member<SqlWritePreparedCommand>(History(true)[0]!,"Command").Intent;
            Need(!ownIntent.Expectations.Any(x=>x.Target.Field=="procurement_receipt_source")&&
                ownAck.MovementId!=savedAck.MovementId&&ownAck.MovementId!=seed.ArrivalId&&ownAck.MovementId!=seed.IssueId,
                "R33 actual original return guessed/reused source identity");
            Need(SnapshotDigest(CheckState(restoredPeer,3,ownAck.MovementId))==SnapshotDigest(nativeApplied),"R33 actual J3 exact peer preservation");
            VerifyReturnNative(nativeApplied,ownAck,false,day,ReturnQuantity,ReturnDoc,ReturnNote);CheckUi(OriginalIssued-ReturnQuantity);

            Select(Position);Named<Expander>(pane,"MovementHistoryExpander").IsExpanded=true;
            var ownHistory=Named<DataGrid>(pane,"MovementHistoryGrid");
            Program.PumpUntil(()=>ownHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Any(r=>r.Id==ownAck.MovementId),
                "R33 real own back history");
            foreach(var id in new[]{seed.ArrivalId,seed.IssueId})
            {
                ownHistory.SelectedItem=ownHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==id);
                Need(!Named<Button>(pane,"MovementDeleteButton").IsEnabled,"R33 old source may not be canceled");
            }
            var ownMove=ownHistory.Items.OfType<SqlServerProcurement.MovementHistoryRow>().Single(r=>r.Id==ownAck.MovementId);
            ownHistory.SelectedItem=ownMove;var remove=Named<Button>(pane,"MovementDeleteButton");
            Program.PumpUntil(()=>remove.IsEnabled,"R33 actual own back inverse enabled");
            Need(!Named<Button>(pane,"MovementEditButton").IsEnabled,"R33 unsupported historical mutation enabled");
            var undoBody=$"Отменить свой возврат на {ownMove.Qty:0.###} {Shown(Position).Unit}?\n"+
                $"Позиция: {Shown(Position).EstimateName}\nДата: {ownMove.Date:dd.MM.yyyy}\nОстаток и статус будут пересчитаны.";
            RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>Click(remove),"Отмена своего возврата",undoBody,answerYes:false);
            Need(SnapshotDigest(NativeRead())==SnapshotDigest(nativeApplied)&&History(true).Count==1&&History(false).Count==0,"R33 own inverse No wrote");
            RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>Click(remove),"Отмена своего возврата",undoBody);
            Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(Position).Issued==OriginalIssued,
                "R33 actual own history Undo");
            var nativeUndone=CheckState(nativeApplied,4);
            var ownUndo=VerifyReceipt(cs,Deployment,ownerSession,History(false)[0]!,nativeUndone,true,objectReturn:true);
            var ownUndoIntent=Member<SqlWritePreparedCommand>(History(false)[0]!,"Command").Intent;
            CheckReturnSource(ownUndoIntent,ownIntent,ownAck.Proof);
            VerifyReturnNative(nativeUndone,ownUndo,true,day,ReturnQuantity,ReturnDoc,ReturnNote,ownAck.MovementId);CheckUi(OriginalIssued);
            window.Activate();Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(false),"R33 actual bound host Redo route");
            pane.UseOwnHistoryToolbar(false);
            Program.PumpUntil(()=>Ready()&&History(true).Count==1&&History(false).Count==0&&Row(Position).Issued==OriginalIssued-ReturnQuantity,"R33 own Redo");
            var nativeRedo=NativeRead();var ownRedo=VerifyReceipt(cs,Deployment,ownerSession,History(true)[0]!,nativeRedo,false,objectReturn:true);
            var ownRedoIntent=Member<SqlWritePreparedCommand>(History(true)[0]!,"Command").Intent;
            CheckReturnSource(ownRedoIntent,ownUndoIntent,ownUndo.Proof);
            Need(ownRedo.MovementId!=ownAck.MovementId&&ownRedo.MovementId!=savedAck.MovementId&&
                SnapshotDigest(CheckState(nativeUndone,5,ownRedo.MovementId))==SnapshotDigest(nativeRedo),"R33 Redo reused old physical ID or changed peer");
            VerifyReturnNative(nativeRedo,ownRedo,false,day,ReturnQuantity,ReturnDoc,ReturnNote);CheckUi(OriginalIssued-ReturnQuantity);
            Program.PumpUntil(()=>window.IsActive&&pane.CanUseOwnHistoryToolbar(true),"R33 actual bound host final Undo route");
            pane.UseOwnHistoryToolbar(true);
            Program.PumpUntil(()=>Ready()&&History(false).Count==1&&History(true).Count==0&&Row(Position).Issued==OriginalIssued,"R33 own final Undo");
            var terminal=CheckState(nativeRedo,6);var finalUndo=VerifyReceipt(cs,Deployment,ownerSession,History(false)[0]!,terminal,true,objectReturn:true);
            CheckReturnSource(Member<SqlWritePreparedCommand>(History(false)[0]!,"Command").Intent,ownRedoIntent,ownRedo.Proof);
            VerifyReturnNative(terminal,finalUndo,true,day,ReturnQuantity,ReturnDoc,ReturnNote,ownRedo.MovementId);CheckUi(OriginalIssued);
            Need(terminal.Journal.Count(j=>j.Session==peerSession)==2&&terminal.Journal.Count(j=>j.Session==ownerSession)==4&&
                terminal.Journal.All(j=>j.Session!=staleSession)&&terminal.Movements.Zip(baseline.Movements).All(p=>p.First.SequenceEqual(p.Second))&&
                Row(Position).Status==statusBefore,"R33 exact terminal stock/status and distinct own sessions mismatch");
            var floor=Basis().Cursor;CloseForReopen(window,pane,Ready,"R33 after own final Undo");
            window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            Program.PumpUntil(Ready,"R33 authoritative terminal reopen");CheckUi(OriginalIssued);
            Need(SnapshotDigest(NativeRead())==SnapshotDigest(terminal)&&History(true).Count==0&&History(false).Count==0&&
                Row(Position).Status==statusBefore&&!File.Exists(guard.ReportPath),"R33 terminal reopen changed native/history/meta.rev");
            using(var evidence=new FileStream(Path.Combine(Root,"wpf-return-confirmed.json"),FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(evidence,new{Database,DatabaseId,Deployment,Epoch,Position,seed.ArrivalId,seed.IssueId,
                    PeerSession=peerSession,OwnerSession=ownerSession,StaleSession=staleSession,
                    BaselineGraph=baseline.Graph,TerminalGraph=terminal.Graph,NativeTerminalDigest=SnapshotDigest(terminal),
                    Receipts=terminal.Journal.Select(j=>new{j.Operation,j.Session,Hash=Convert.ToHexString(j.Hash),GeneratedBytes=j.Generated.Length}),
                    AuditIds=terminal.Audit.Select(a=>a[0].Value),MetaRevBlocks=0});
            Console.WriteLine($"PASS R33 real back Cancel/zero/overflow/No J0; peer J1, stale owner refusal J1, peer own inverse J2; actual owner back J3, own inverse No J3, history Undo J4/Redo J5/final Undo J6; source IDs {seed.ArrivalId},{seed.IssueId}, peer and native graph restored, meta.rev0.");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally
        {
            window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
