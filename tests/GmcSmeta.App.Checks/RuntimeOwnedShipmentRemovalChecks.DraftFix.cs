using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeOwnedShipmentRemovalChecks
{
    // One fresh H clone, original native rows retained and separate synthetic
    // stock-sufficient ordinary positions/drafts. Never rerun or reset after marker.
    private const string DraftFixRoot=@"D:\GMC-S01-Dot-Cache-20261226\shipment-draft-fix-fixture-3012e";
    private const string DraftFixDatabase="GmcSmetaPilot_Test_Dot_ShipmentDraftFix_20261230E";
    private static readonly Guid DraftFixDatabaseId=Guid.Parse("ad83bd89-9040-4dd7-956c-458b71581512");
    private const long FixPeer=4,FixOwner=5,FixA=81366,FixB=81367;
    private static Fixture DraftFixFixtureFromEvidence(string manifest)
    {
        Need(Path.GetFullPath(manifest)==Path.Combine(DraftFixRoot,"approved-target.json"),"exact Fix manifest required");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var installation=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftFixRoot,"runtime-evidence","installation-status.json")));
        using var add=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftFixRoot,"activation-add.log")));
        using var pair=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftFixRoot,"activation-fix-pair.log")));
        using var seed=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftFixRoot,"fresh-fix-evidence.json")));
        var t=target.RootElement;var i=installation.RootElement;var a=add.RootElement;var p=pair.RootElement;var s=seed.RootElement;
        var nonce=i.GetProperty("Deployment").GetString()!;var epoch=i.GetProperty("Epoch").GetGuid();
        Need(t.GetProperty("DatabaseGuid").GetGuid()==DraftFixDatabaseId&&t.GetProperty("Database").GetString()==DraftFixDatabase&&
            t.GetProperty("Server").GetString()==Server&&i.GetProperty("DatabaseGuid").GetGuid()==DraftFixDatabaseId&&
            i.GetProperty("Database").GetString()==DraftFixDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&epoch!=Guid.Empty&&
            a.GetProperty("Status").GetString()=="ADAPTER_ENABLED"&&a.GetProperty("Operation").GetString()=="--enable-shipment-draft-add"&&
            a.GetProperty("Database").GetString()==DraftFixDatabase&&a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
            a.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&
            p.GetProperty("Status").GetString()=="ADAPTER_PAIR_ENABLED"&&p.GetProperty("Operation").GetString()=="--enable-shipment-fix-pair"&&
            p.GetProperty("Database").GetString()==DraftFixDatabase&&p.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
            p.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&p.GetProperty("BothLifecycleAdaptersVerifiedBeforeCommit").GetBoolean()&&
            s.GetProperty("DatabaseGuid").GetGuid()==DraftFixDatabaseId&&s.GetProperty("OriginalNativeRowsVerified").GetBoolean()&&
            s.GetProperty("OwnerShipment").GetInt64()==FixOwner&&s.GetProperty("PeerShipment").GetInt64()==FixPeer&&
            s.GetProperty("SeedScriptSha256").GetString()=="B08FDDF11E12538F2A49B85E8CBA6B3980C49C1076BA8D9E5BB9AF2E104127DA",
            "exact fresh E seed and atomic opt-in evidence mismatch");
        return new(DraftFixRoot,DraftFixDatabase,nonce,DraftFixDatabaseId,epoch,false);
    }

    private sealed record FixJournal(Journal Receipt,byte[] Generated);
    private sealed record FixNative(SqlWriteFeedCursor Cursor,SqlServerShipments.ShipmentInfo[] Shipments,
        Dictionary<string,Dictionary<long,SqlWriteValue[]>> Graph,FixJournal[] Journal);
    private static FixNative ReadFixNative(string cs,SqlWriteFeedCursor floor)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,Deployment);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlShipmentFixAdmission.FixKind)&&kinds.Contains(SqlShipmentFixAdmission.UnfixKind),"pair absent");
        SqlServerShipments.RequireOwnedFixNativeRanges(conn,tx);
        var shipments=SqlServerShipments.ShipmentsOf(conn,ObjectId,transaction:tx).ToArray();
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=30021 ORDER BY id;
            SELECT * FROM dbo.contracts WHERE id=40075 ORDER BY id;
            SELECT * FROM dbo.systems WHERE contract_id=40075 ORDER BY id;
            SELECT * FROM dbo.positions WHERE system_id=52991 ORDER BY id;
            SELECT id,object_id,number,[date],recipient,issued_by,note,CONVERT(bit,fixed),fixed_at,fixed_by,created_at
              FROM dbo.shipments WHERE object_id=30021 ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.shipments sh ON sh.id=sl.shipment_id
              WHERE sh.object_id=30021 ORDER BY sl.id;
            SELECT id,position_id,kind,[date],qty,doc,shipment_id,note,[user],created_at FROM dbo.movements ORDER BY id;
            SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
              FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        var graph=new Dictionary<string,Dictionary<long,SqlWriteValue[]>>(StringComparer.Ordinal);
        using var r=cmd.ExecuteReader();
        foreach(var table in new[]{"objects","contracts","systems","positions","shipments","shipment_lines","movements","change_log"})
        {
            var rows=new Dictionary<long,SqlWriteValue[]>();
            while(r.Read())rows.Add(SqlInteger.ReadInt64(r,0),Enumerable.Range(0,r.FieldCount)
                .Select(i=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i))).ToArray());
            graph.Add(table,rows);Need(r.NextResult(),"native Fix result shape");
        }
        var journal=new List<FixJournal>();
        while(r.Read())
        {
            Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&!r.IsDBNull(6),"non-ordinary or missing durable proof");
            journal.Add(new(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5)),(byte[])r.GetValue(6)));
        }
        Need(!r.NextResult(),"extra Fix native result");r.Close();tx.Commit();
        return new(cursor,shipments,graph,journal.ToArray());
    }
    private static bool SameFixJournal(FixJournal a,FixJournal b)=>a.Receipt.Operation==b.Receipt.Operation&&
        a.Receipt.Session==b.Receipt.Session&&a.Receipt.Hash.SequenceEqual(b.Receipt.Hash)&&
        a.Receipt.Payload.SequenceEqual(b.Receipt.Payload)&&a.Generated.SequenceEqual(b.Generated);
    private static FixJournal NewFixJournal(FixNative prior,FixNative after,Guid session)
    {
        Need(after.Journal.Length==prior.Journal.Length+1&&prior.Journal.All(a=>after.Journal.Any(b=>SameFixJournal(a,b))),
            "unexpected J count or prior receipt changed");
        var added=after.Journal.Single(a=>prior.Journal.All(b=>a.Receipt.Operation!=b.Receipt.Operation));
        Need(added.Receipt.Session==session,"different journal owner");return added;
    }
    private static void FixGraphEqual(FixNative before,FixNative after,long? shipment=null,
        IReadOnlyCollection<long>? moves=null,long? audit=null)
    {
        foreach(var (table,rows) in before.Graph)
        {
            bool Other(long id)=>!(table=="shipments"&&id==shipment)&&!(table=="movements"&&moves?.Contains(id)==true)&&
                !(table=="change_log"&&id==audit);
            var expected=rows.Where(p=>Other(p.Key)).OrderBy(p=>p.Key).ToArray();
            var actual=after.Graph[table].Where(p=>Other(p.Key)).OrderBy(p=>p.Key).ToArray();
            Need(expected.Length==actual.Length&&expected.Zip(actual).All(p=>p.First.Key==p.Second.Key&&
                p.First.Value.SequenceEqual(p.Second.Value)), "unaddressed native graph changed: "+table);
        }
    }
    private static (SqlWriteExecutionResult Result,SqlServerShipments.FixGeneratedProof Proof) FixReceipt(
        FixNative before,FixNative after,SqlWriteIntent intent,long shipment,string number,string recipient,string actor,
        (long Position,double Quantity)[] selected,bool inverse,SqlServerShipments.FixGeneratedProof? source=null)
    {
        var entry=NewFixJournal(before,after,intent.ClientSessionId);
        var result=ConfirmNative(entry.Receipt,intent);
        var receipt=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,result);
        Need(receipt.Changes.Count==1,"wrong fixed field receipt count");
        var proof=SqlServerShipments.OwnedDraftFixPlan.DecodeProof(entry.Generated,intent,Deployment,selected.Length);
        FixGraphEqual(before,after,shipment,proof.MovementIds,proof.AuditId);
        var old=before.Graph["shipments"][shipment];var header=after.Graph["shipments"][shipment];
        Need(old.Length==11&&header.Length==11&&old.Take(7).SequenceEqual(header.Take(7))&&old[10].Equals(header[10])&&
            header[7].MatchesNative(!inverse)&&old[7].MatchesNative(inverse),"native header changed outside Fix fields");
        if(inverse)
        {
            Need(source is not null&&source.MovementIds.SequenceEqual(proof.MovementIds)&&header[8].Value is null&&header[9].MatchesNative("")&&
                proof.MovementIds.All(id=>before.Graph["movements"].ContainsKey(id)&&!after.Graph["movements"].ContainsKey(id)),
                "Unfix did not remove precisely its own physical generated movements");
        }
        else
        {
            Need(old[8].Value is null&&old[9].MatchesNative("")&&header[8].Value is DateTime&&header[9].MatchesNative(actor),"native Fix timestamp/author absent");
            foreach(var pair in selected.Zip(proof.MovementIds))
            {
                Need(!before.Graph["movements"].ContainsKey(pair.Second)&&after.Graph["movements"].TryGetValue(pair.Second,out _),"generated movement not new");
                var m=after.Graph["movements"][pair.Second];
                Need(m[1].MatchesNative(pair.First.Position)&&m[2].MatchesNative("out")&&m[3].MatchesNative(new DateTime(2026,12,30))&&
                    m[4].MatchesNative(pair.First.Quantity)&&m[5].MatchesNative("Ведомость № "+number)&&m[6].MatchesNative(shipment)&&
                    m[7].MatchesNative(recipient)&&m[8].MatchesNative(actor)&&m[9].Value is DateTime,"exact native stock output differs");
            }
        }
        Need(!before.Graph["change_log"].ContainsKey(proof.AuditId)&&after.Graph["change_log"].TryGetValue(proof.AuditId,out _),"generated audit not new");
        var log=after.Graph["change_log"][proof.AuditId];
        Need(log[1].Value is DateTime&&log[2].MatchesNative(actor)&&log[3].MatchesNative("shipment")&&log[4].MatchesNative(shipment)&&
            log[5].MatchesNative(inverse?"unfix":"fix")&&log[6].MatchesNative("DOT QA Shipment 1981 H: Ведомость № "+number+(inverse?"":", строк "+selected.Length))&&
            log[7].Value is null&&log[8].MatchesNative((long)ObjectId),"exact native audit output differs");
        return(new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,receipt.Changes){GeneratedIdentity=entry.Generated},result.AlreadyRecorded),proof);
    }

    private static SqlServerShipments.DraftFixOffer PublishedFixOffer(ShipmentsPane pane)
    {
        var published=Field<object?>(pane,"_publishedScopedFix")??throw new InvalidOperationException("Fix native offer not published");
        return published.GetType().GetProperty("Offer",Members)?.GetValue(published) as SqlServerShipments.DraftFixOffer
            ??throw new InvalidOperationException("No admissible Fix offer: "+Named<CheckBox>(pane,"FixedCheck").ToolTip);
    }
    private static void PickFix(ShipmentsPane pane,long id,int count)
    {
        Program.PumpUntil(()=>!Field<bool>(pane,"_building")&&Field<List<SqlServerShipments.ShipmentInfo>>(pane,"_shipments").Count==5,"exact five drafts");
        var list=Named<ListBox>(pane,"ShipmentCombo");
        list.SelectedIndex=Field<List<SqlServerShipments.ShipmentInfo>>(pane,"_shipments").FindIndex(s=>s.Id==id);
        Program.PumpUntil(()=>Ready(pane,count,id),"exact selected shipment "+id);
    }

    private static int RunDraftFixFixture(string manifest)
    {
        Application? app=null;ShipmentsWindow? owner=null,peerWindow=null,foreign=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            fixture=DraftFixFixtureFromEvidence(manifest);var cs=ExactConnection(manifest);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,timeout.Token),"exact admitted E runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived),"exact ordinary owner");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            var initial=ReadFixNative(cs,lease.Cursor);
            Need(initial.Journal.Length==0&&initial.Shipments.Select(s=>s.Id).SequenceEqual(new long[]{1,2,3,FixPeer,FixOwner})&&
                initial.Shipments.All(s=>!s.Fixed)&&initial.Shipments.Single(s=>s.Id==FixPeer) is {Lines:1,Number:"QA-FIX-PEER"}&&
                initial.Shipments.Single(s=>s.Id==FixOwner) is {Lines:2,Number:"QA-FIX-OWNER"}&&
                initial.Graph["positions"].Keys.SequenceEqual(new long[]{81362,81363,81364,81365,FixA,FixB})&&
                initial.Graph["shipment_lines"].Count==10&&initial.Graph["movements"].Count==8&&
                initial.Graph["movements"][8][1].MatchesNative(FixA)&&initial.Graph["movements"][8][4].MatchesNative(8d)&&
                initial.Graph["movements"][9][1].MatchesNative(FixB)&&initial.Graph["movements"][9][4].MatchesNative(9d),"wrong fresh seed/native J0");
            using(var marker=new FileStream(Attempt,FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,FixOwner,FixPeer,StartedUtc=DateTime.UtcNow});
            var profile=Path.Combine(Root,"private-profile");Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            peerWindow=Open(lease,initial.Cursor);var peer=Pane(peerWindow);PickFix(peer,FixPeer,1);
            var peerSession=Field<Guid>(peer,"_scopedShipmentSession");
            var peerOffer=PublishedFixOffer(peer);
            var actor=ChangeLog.CurrentUser;
            var peerCommand=new SqlServerShipments.OwnedShipmentFix(peerOffer.Plan,Deployment,Guid.NewGuid(),peerSession,actor,peerOffer.ObjectName);
            owner=Open(lease,initial.Cursor);var pane=Pane(owner);PickFix(pane,FixOwner,2);
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            Need(session!=peerSession,"distinct client sessions required");
            var check=Named<CheckBox>(pane,"FixedCheck");
            Need(check.IsEnabled&&check.IsChecked==false,"ordinary native Fix checkbox unavailable: "+check.ToolTip);
            const string fixTitle="Выдать на объект";
            const string fixBody="Выдать на объект 2 поз. (30.12.2026)?\n\nПозиции спишутся со склада и отразятся в закупках.";
            const string unfixTitle="Отменить выдачу";
            const string unfixBody="Отменить выдачу по этой ведомости?\n\nПозиции вернутся на склад.";
            ConfirmAction(owner,()=>check.IsChecked=true,fixTitle,fixBody,answerYes:false);
            var cancelled=ReadFixNative(cs,initial.Cursor);FixGraphEqual(initial,cancelled);
            Need(cancelled.Journal.Length==0&&check.IsChecked==false,"default No mutated or checked native draft");
            FixNative? peerFixed=null;SqlWriteExecutionResult? peerResult=null;
            ConfirmAction(owner,()=>check.IsChecked=true,fixTitle,fixBody,beforeAnswer:()=>
            {
                // Real compiled typed peer command on a separate session/connection while
                // the owner's actual confirmation holds its original native stock offer.
                // Do not pump the owner's Dispatcher during the independent commit.
                peerResult=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(peerCommand.Intent,peerCommand))).GetAwaiter().GetResult();
                _=SqlWriteReceipt.RequireConfirmed(peerSession,peerCommand.Intent,peerResult);
                peerFixed=ReadFixNative(cs,cancelled.Cursor);
                _=FixReceipt(cancelled,peerFixed,peerCommand.Intent,FixPeer,"QA-FIX-PEER","QA peer recipient",actor,[(FixA,1.25)],false);
            });
            Need(peerFixed is not null&&peerResult is not null,"peer typed Fix not confirmed");
            Program.PumpUntil(()=>Ready(pane,2,FixOwner)&&check.IsChecked==false&&
                Named<TextBlock>(pane,"FooterText").Text.Contains("Запись не выполнена",StringComparison.Ordinal),"stale owner stock request refused");
            var refused=ReadFixNative(cs,peerFixed!.Cursor);FixGraphEqual(peerFixed,refused);
            Need(refused.Journal.Length==1&&SameFixJournal(peerFixed.Journal.Single(),refused.Journal.Single()),"stale owner changed native graph or journal");
            var peerProof=SqlServerShipments.OwnedDraftFixPlan.DecodeProof(refused.Journal[0].Generated,peerCommand.Intent,Deployment,1);
            // Same existing protected Snapshot/ack read, not an alternative product API.
            var peerAck=Wait(SqlFeedSnapshot.RunOwnedSchema32Async(cs,Deployment,(conn,tx,ct)=>
                peerCommand.ReadAcknowledgement(conn,tx,peerResult!,SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,refused.Cursor),ct),default),"exact peer acknowledgement");
            Need(peerAck.MatchesCurrent,"peer Fix native receipt not current");
            var peerUndo=peerCommand.CreateUnfixFromAcknowledgement(peerAck,peerAck.Cursor,Guid.NewGuid(),peerSession);
            var peerUndoResult=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(peerUndo.Intent,peerUndo))),"peer exact own Unfix");
            _=SqlWriteReceipt.RequireConfirmed(peerSession,peerUndo.Intent,peerUndoResult);
            var restored=ReadFixNative(cs,refused.Cursor);
            var (_,peerUndoProof)=FixReceipt(refused,restored,peerUndo.Intent,FixPeer,"QA-FIX-PEER","QA peer recipient",actor,[(FixA,1.25)],true,peerProof);
            // New real owner view after peer inverse; old owner receipt was never applied.
            owner.Close();owner=null;peerWindow.Close();peerWindow=null;
            owner=Open(lease,restored.Cursor);pane=Pane(owner);PickFix(pane,FixOwner,2);
            check=Named<CheckBox>(pane,"FixedCheck");session=Field<Guid>(pane,"_scopedShipmentSession");
            var offer=PublishedFixOffer(pane);
            Need(check.IsEnabled&&check.IsChecked==false,"fresh actual owner Fix not admitted");
            ConfirmAction(owner,()=>check.IsChecked=true,fixTitle,fixBody);
            AwaitConfirmedReadback(pane,2,FixOwner,"Ведомость проведена.");
            Need(check.IsChecked==true&&check.IsEnabled,"confirmed own Fix did not enable exact inverse");
            var fixedNative=ReadFixNative(cs,restored.Cursor);
            var ownFixIntent=offer.Plan.CreateIntent(NewFixJournal(restored,fixedNative,session).Receipt.Operation,session,actor,offer.ObjectName);
            var (ownResult,ownProof)=FixReceipt(restored,fixedNative,ownFixIntent,FixOwner,"QA-FIX-OWNER","QA owner recipient",actor,[(FixA,2.5),(FixB,3.125)],false);
            var ownCommand=new SqlServerShipments.OwnedShipmentFix(offer.Plan,Deployment,ownFixIntent.OperationId,session,actor,offer.ObjectName);
            foreign=Open(lease,fixedNative.Cursor);var foreignPane=Pane(foreign);PickFix(foreignPane,FixOwner,2);
            var foreignCheck=Named<CheckBox>(foreignPane,"FixedCheck");
            Need(foreignCheck.IsChecked==true&&!foreignCheck.IsEnabled,"foreign session inverse unexpectedly enabled");
            foreign.Close();foreign=null;owner.Activate();
            var current=ReadFixNative(cs,fixedNative.Cursor);
            FixGraphEqual(fixedNative,current);Need(current.Journal.Length==3,"foreign read changed journal");
            var ownAck=Wait(SqlFeedSnapshot.RunOwnedSchema32Async(cs,Deployment,(conn,tx,ct)=>
                ownCommand.ReadAcknowledgement(conn,tx,ownResult,SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,current.Cursor),ct),default),"exact own read-only proof");
            Need(ownAck.MatchesCurrent,"own published Fix not current");
            ConfirmAction(owner,()=>check.IsChecked=false,unfixTitle,unfixBody,answerYes:false);
            var noUndo=ReadFixNative(cs,current.Cursor);FixGraphEqual(current,noUndo);Need(noUndo.Journal.Length==3&&check.IsChecked==true,"Unfix No wrote");
            ConfirmAction(owner,()=>check.IsChecked=false,unfixTitle,unfixBody);
            AwaitConfirmedReadback(pane,2,FixOwner,"Выдача отменена: позиции возвращены на склад.");
            var terminal=ReadFixNative(cs,noUndo.Cursor);
            var ownInverse=ownCommand.CreateUnfixFromAcknowledgement(ownAck,ownAck.Cursor,NewFixJournal(noUndo,terminal,session).Receipt.Operation,session);
            var (_,ownUndoProof)=FixReceipt(noUndo,terminal,ownInverse.Intent,FixOwner,"QA-FIX-OWNER","QA owner recipient",actor,[(FixA,2.5),(FixB,3.125)],true,ownProof);
            // Compare every original native row and exact four newly generated audit rows.
            var addedAudits=new[]{peerProof.AuditId,peerUndoProof.AuditId,ownProof.AuditId,ownUndoProof.AuditId};
            Need(addedAudits.Distinct().Count()==4&&terminal.Graph["change_log"].Count==initial.Graph["change_log"].Count+4&&terminal.Journal.Length==4,
                "unexpected audit or receipt cardinality");
            var originalAudit=terminal.Graph["change_log"];foreach(var id in addedAudits)Need(originalAudit.Remove(id),"missing terminal audit");
            FixGraphEqual(initial,terminal);Need(check.IsChecked==false&&!File.Exists(guard.ReportPath),"terminal header or meta.rev");
            Console.WriteLine($"PASS R34 actual No J0; typed distinct peer Fix J1 {peerCommand.Intent.OperationId}, stale owner denied J1, peer own Unfix J2 {peerUndo.Intent.OperationId}; actual owner Fix J3 {ownFixIntent.OperationId}, foreign inverse disabled and own No J3, actual own Unfix J4 {ownInverse.Intent.OperationId}; exact restored native stock/composition, generated physical IDs {string.Join(',',peerProof.MovementIds.Concat(ownProof.MovementIds))}, audit IDs {string.Join(',',addedAudits)}, meta.rev0.");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{foreign?.Close();peerWindow?.Close();owner?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }
}
