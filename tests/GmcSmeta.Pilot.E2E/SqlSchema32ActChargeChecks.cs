using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32ActChargeChecks
{
    internal sealed record Result(string[] Outcomes,SqlActChargeCommand Confirmed,SqlActChargeCommand Delayed,
        SqlActQuantityCommand QuantityConfirmed,SqlActQuantityCommand QuantityDelayed,
        SqlActSignatureCommand SignatureConfirmed,SqlActSignatureCommand SignatureDelayed,
        SqlActLifecycleCommand LifecycleConfirmed,SqlActLifecycleCommand LifecycleDelayed,
        SqlKsGroupCommand GroupConfirmed,SqlKsGroupCommand GroupDelayed,
        SqlActPropertiesCommand PropertiesConfirmed,SqlActPropertiesCommand PropertiesDelayed,
        SqlActAdjustmentCommand AdjustmentConfirmed,SqlActAdjustmentCommand AdjustmentDelayed,
        SqlContractDiscountCommand ContractDiscountConfirmed,SqlContractDiscountCommand ContractDiscountDelayed);
    internal static Result Run(string cs,string nonce,Guid session,Guid peer,int contract,int signedContract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        bool MatchesActReceipt(ISqlWriteAdapter adapter,SqlWriteIntent intent,SqlWriteExecutionResult result,
            long document,long actId,long createdAct=0,long createdPosition=0)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,result);
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            return Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlActReceiptReadback.Matches(conn,tx,document,actId,prepared,receipt,createdAct,createdPosition,ct),default));
        }
        long Act(int doc,string number="1")=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.acts WHERE contract_id=@doc AND number=@number",conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
            cmd.Parameters.Add("@number",SqlDbType.NVarChar,32).Value=number;
            return Convert.ToInt64(cmd.ExecuteScalar());
        },default));
        var act=Act(contract);
        var signed=Act(signedContract);
        var earlierSigned=Act(contract,"0");
        var peerAct=Act(contract,"2");
        SqlActChargeOriginal Capture(SqlActChargeField field)=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,act,field));
        SqlActChargeCommand Make(SqlActChargeOriginal basis,decimal amount,Guid? owner=null)=>
            SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner??session,amount);
        SqlWriteExecutionResult Execute(SqlActChargeCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult Applied(SqlActChargeCommand command)
        {
            var result=Execute(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "KS charge failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void Refuse(Action action)
        {
            try { action(); } catch(SqlWriteDependencyException) { return; }
            throw new InvalidOperationException("Ineligible KS charge original accepted.");
        }
        SqlServerActs.ActInfo ReadAct(long id,int? document=null)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlServerActs.ActsOfVersion(conn,document??contract,tx,32,ct).Single(a=>a.Id==id),default));
        SqlServerActs.ActInfo Canonical()=>ReadAct(act);
        var signedOriginal=ReadAct(earlierSigned);
        var peerOriginal=ReadAct(peerAct);
        var pnr=Capture(SqlActChargeField.Pnr);
        var transport=Capture(SqlActChargeField.Transport);
        var smr=Capture(SqlActChargeField.Smr);
        var baseline=Canonical();
        Check(Execute(Make(pnr,10m)).State==SqlWriteExecutionState.Rejected,"Disabled KS writer executed.");
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,signedContract,signed,SqlActChargeField.Pnr)));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,signedContract,signed,SqlActChargeField.Smr)));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,signed,SqlActChargeField.Transport)));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,earlierSigned,SqlActChargeField.Pnr)));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_act_charge' AND protocol_version=2 AND enabled=0",conn,tx);
            Check(enable.ExecuteNonQuery()==1,"Exact KS charge registration missing.");
            tx.Commit();
        }
        var own=Make(pnr,12.5m);
        var foreign=Make(transport,23.75m,peer);
        Check(!own.PrepareScope(own.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Independent act charge scopes overlap.");
        Applied(foreign);
        var ack=Applied(own);
        Check(MatchesActReceipt(own,own.Intent,ack,contract,act) &&
            !MatchesActReceipt(own,own.Intent,ack,contract,earlierSigned),
            "Exact receipt must match its own current act, not another act.");
        var totals=Canonical();
        Check(ack.Receipt?.Changes.Count==1 && Execute(own).AlreadyRecorded &&
            totals.Pnr==12.5m && totals.Transport==23.75m && totals.Materials==baseline.Materials &&
            totals.Smr==baseline.Smr && totals.Lines==baseline.Lines && totals.Number==baseline.Number,
            "Canonical act totals lost charge or changed another field.");
        Pass("s1_schema32_act_charge_legal_draft_disabled_signed_guard_and_canonical_amounts");

        // Direct charges do not depend on other documents' financial inputs.
        // Explicit legal base/annex identity is checked, but no agreement-wide
        // exclusive lock or write to another act is permitted.
        var linked=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT b.id,c.id,m.id,a.id,z.id,p.id FROM dbo.contracts c
                JOIN dbo.contracts b ON b.id=c.base_contract_id
                JOIN dbo.acts m ON m.contract_id=b.id AND m.number=N'1.1'
                JOIN dbo.acts a ON a.contract_id=c.id AND a.number=N'1.2'
                JOIN dbo.acts z ON z.contract_id=c.id AND z.number=N'0'
                JOIN dbo.act_lines al ON al.act_id=a.id JOIN dbo.positions p ON p.id=al.position_id
                WHERE c.name=N'S1 linked KS annex';
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            Check(reader.Read(),"Missing linked KS fixture.");
            var ids=Enumerable.Range(0,6).Select(i=>SqlInteger.ReadInt64(reader,i)).ToArray();
            Check(!reader.Read(),"Ambiguous linked KS fixture.");
            return ids;
        },default));
        var mainOriginal=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],SqlActChargeField.Pnr));
        var annexOriginal=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Pnr));
        Check(annexOriginal.Identity.BaseContractId==linked[0] &&
            annexOriginal.Identity.AgreementId==mainOriginal.Identity.AgreementId,"Wrong legal annex identity.");
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4],SqlActChargeField.Pnr)));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[3],SqlActChargeField.Pnr)));
        Refuse(()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[3],[linked[5]])));
        var mainEdit=Make(mainOriginal,11m,session);
        var annexEdit=Make(annexOriginal,22m,peer);
        Check(!mainEdit.PrepareScope(mainEdit.Intent).ConflictsWith(annexEdit.PrepareScope(annexEdit.Intent)),
            "Linked direct charges unnecessarily serialize the agreement.");
        var linkedReceipts=Await(Task.WhenAll(Task.Run(()=>Applied(mainEdit)),Task.Run(()=>Applied(annexEdit))));
        var linkedAfter=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Pnr));
        Check(Equals(linkedAfter.Value.Value,22d),"Annex charge was lost.");
        // Losing the physical parent must invalidate the current receipt
        // match even though the annex and its exact PNR still exist.
        var preparedAnnex=SqlWriteExecutor.Prepare(annexEdit.Intent,annexEdit);
        var annexReceipt=SqlWriteReceipt.RequireConfirmed(peer,annexEdit.Intent,linkedReceipts[1]);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            bool Matches()=>SqlActReceiptReadback.Matches(conn,tx,linked[1],linked[3],
                preparedAnnex,annexReceipt,0,0,default);
            Check(Matches(),"Annex did not match its confirmed legal parent and charge.");
            using var detachParent=new SqlCommand(
                "UPDATE dbo.contracts SET base_contract_id=NULL WHERE id=@annex AND base_contract_id=@main;",conn,tx);
            detachParent.Parameters.Add("@annex",SqlDbType.BigInt).Value=linked[1];
            detachParent.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
            Check(detachParent.ExecuteNonQuery()==1,"Rollback-only annex detach did not reach the fixture.");
            Check(!Matches(),"An unchanged charge matched after detaching its legal parent.");
            detachParent.CommandText="UPDATE dbo.contracts SET base_contract_id=@main WHERE id=@annex AND base_contract_id IS NULL;";
            Check(detachParent.ExecuteNonQuery()==1 && Matches(),"The restored legal parent did not match.");
            tx.Rollback();
        }
        // Compare both-result Snapshot batching with the original separate
        // statement route on the same isolated, quiescent linked fixture.
        var linkedActs=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var documents=new[]{linked[0],linked[1]};
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var batch=SqlServerActs.ActsOfDocuments(conn,documents,32,ct,tx);
            var singles=documents.SelectMany(id=>SqlServerActs.ActsOfVersion(conn,id,tx,32,ct))
                .OrderBy(a=>a.Date).ThenBy(a=>a.Id);
            Check(batch.SequenceEqual(singles),"Snapshot multi-document act list changed identity, order or amounts.");
            Check(SqlServerActs.ActsOfVersion(conn,long.MaxValue,tx,32,ct).Count==0,
                "Empty Snapshot act batch did not return an empty projection.");
            var after=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            Check(after.IsCompletedContinuationOf(cursor) && after.Version==cursor.Version,
                "Act list changed the read cursor or left a reader active.");
            return batch;
        },default));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var separate=SqlServerActs.ActsOfDocuments(conn,new[]{linked[0],linked[1]},32,default,tx);
            Check(linkedActs.SequenceEqual(separate),"Batched Snapshot and separate KS statement projections differ.");
            tx.Rollback();
        }
        var linkedCursor=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct),default));
        var linkedPrint=Await(SqlServerKsPrintData.ReadOwnedGroupAsync(cs,nonce,linkedCursor,linked[0],"1"));
        Check(linkedPrint.Report.Acts.Count==2 &&
            linkedPrint.Report.Acts.Single(a=>a.Id==linked[2]).Pnr==11m &&
            linkedPrint.Report.Acts.Single(a=>a.Id==linked[3]).Pnr==22m,
            "Linked group report did not converge to both independent charges.");
        // The second result set must include every selected document section
        // in native order, even a section with no closed lines.
        Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT id,contract_id,name FROM dbo.systems WHERE contract_id IN (@main,@annex)
                ORDER BY contract_id,[order],id;
                """,conn,tx);
            cmd.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
            cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=linked[1];
            var expectedSections=new List<SqlServerKsPrintData.Section>();
            using(var reader=cmd.ExecuteReader())
                while(reader.Read())
                    expectedSections.Add(new(SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),
                        reader.IsDBNull(2)?"":reader.GetString(2)));
            Check(expectedSections.Count>0 && linkedPrint.Sections.SequenceEqual(expectedSections),
                "Batched print section result changed scope or order.");
            using var count=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE al.act_id IN (@main,@annex) AND sy.contract_id=a.contract_id;
                """,conn,tx);
            count.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[2];
            count.Parameters.Add("@annex",SqlDbType.BigInt).Value=linked[3];
            Check(linkedPrint.Lines.Count==Convert.ToInt64(count.ExecuteScalar()) &&
                linkedPrint.Lines.All(l=>expectedSections.Any(s=>s.Id==l.SystemId &&
                    s.ContractId==(l.ActId==linked[2]?linked[0]:linked[1]))),
                "Batched print line result changed membership.");
            return true;
        },default));
        // Both actual KS owners use the same complete-window checkpoint.
        // A no-change probe must retain the original overview reference.
        var overview=Await(SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(cs,nonce,linked[0]));
        var idleOverview=Await(SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(cs,nonce,linked[0],
            previous:overview.Basis,probeCursor:overview.Cursor,probeKinds:overview.EnabledKinds));
        Check(idleOverview.ReusePublished && ReferenceEquals(overview.Basis,idleOverview.Basis) &&
            idleOverview.Cursor.IsCompletedContinuationOf(overview.Cursor),
            "Empty KS overview window rebuilt the published scope.");
        var expiredOverview=Await(SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(cs,nonce,linked[0],
            previous:overview.Basis,probeCursor:new SqlWriteFeedCursor(Guid.NewGuid(),overview.Cursor.Version,
                overview.Cursor.TrackingStartVersion,overview.Cursor.JournalTableObjectId),
            probeKinds:overview.EnabledKinds));
        Check(!expiredOverview.ReusePublished && !ReferenceEquals(overview.Basis,expiredOverview.Basis),
            "Different journal generation reused the KS overview.");
        Applied(mainEdit.CreateInverse(session,linkedReceipts[0],Guid.NewGuid()));
        var changedOverview=Await(SqlKsGroupCommand.CaptureOverviewOwnedSchema32Async(cs,nonce,linked[0],
            previous:idleOverview.Basis,probeCursor:idleOverview.Cursor,probeKinds:idleOverview.EnabledKinds));
        Check(!changedOverview.ReusePublished && !ReferenceEquals(idleOverview.Basis,changedOverview.Basis) &&
            changedOverview.Cursor.Version>idleOverview.Cursor.Version,
            "Confirmed KS mutation was skipped by the complete-window reader.");
        Check(Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
            SqlActChargeField.Pnr)).Value.Value,10d) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Pnr)).Value.Value,22d),"Main undo changed peer annex.");
        Applied(annexEdit.CreateInverse(peer,linkedReceipts[1],Guid.NewGuid()));
        Check(Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Pnr)).Value.Value,20d),"Annex undo did not restore its own amount.");
        Pass("s1_schema32_act_linked_main_annex_independent_charge_and_own_inverse");
        var outsiderBeforeLinkedFault = (Ordinary: Canonical(), Peer: ReadAct(peerAct), Signed: ReadAct(earlierSigned),
            MainPnr: Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],SqlActChargeField.Pnr)).Value);
        SqlSchema32LinkedChargeRollbackChecks.Verify(cs,nonce,linked[1],linked[3],session);
        Check(Canonical()==outsiderBeforeLinkedFault.Ordinary && ReadAct(peerAct)==outsiderBeforeLinkedFault.Peer &&
            ReadAct(earlierSigned)==outsiderBeforeLinkedFault.Signed &&
            Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],SqlActChargeField.Pnr))
                .Value.Equals(outsiderBeforeLinkedFault.MainPnr),
            "Linked charge fault and own inverse changed an outsider act.");
        Pass("s1_schema32_act_linked_native_fault_rollback_and_independent_peer");
        static void InstallPeerPnrJournalFault(SqlConnection conn,SqlTransaction tx,string tag,Guid operation,long peerId)
        {
            using var poison=new SqlCommand($"""
                CREATE TRIGGER dbo.[{tag}] ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{operation:D}')
                        UPDATE dbo.acts SET pnr_amount=pnr_amount+1 WHERE id={peerId};
                END
                """,conn,tx);
            poison.ExecuteNonQuery();
        }
        foreach(var fault in new[] { "none", "stale-peer", "journal-peer" })
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var tag="qa_"+Guid.NewGuid().ToString("N")[..24];
            using var seed=new SqlCommand("""
                INSERT dbo.tags([key],name,rules) VALUES(@tag,N'QA VAT top',N'{"vat_top":true,"round_rows":true}');
                UPDATE dbo.contracts SET form=@tag,smr_mode=N'sum' WHERE id=@annex;
                UPDATE dbo.acts SET smr_by_system=0,smr_amount=121.25 WHERE id=@act;
                UPDATE a SET signed=0 FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE c.id IN (@main,@annex);
                SELECT agreement_id FROM dbo.contracts WHERE id=@annex;
                """,conn,tx);
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,32).Value=tag;
            seed.Parameters.Add("@annex",SqlDbType.BigInt).Value=linked[1];
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=linked[3];
            seed.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
            var agreementId=SqlInteger.RequireInt64(seed.ExecuteScalar());
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,SqlServerKsInitialCosts.Key(agreementId),
                "  {\"Year\":2026,\"StartNet\":101.24,\"YearNet\":1.02}  ");
            SqlActChargeOriginal ReadOpening()=>SqlActChargeOriginal.ReadEditable(conn,tx,linked[1],linked[3],
                [SqlActChargeField.Pnr,SqlActChargeField.Transport,SqlActChargeField.Smr]).Single();
            var opening=ReadOpening();
            Check(opening.Field==SqlActChargeField.Smr && opening.DisplayedOpeningGraph is not null &&
                opening.Identity.SpecialForm?.Key==tag && opening.Value.Equals(SqlWriteValue.From(121.25d)),
                "Linked VAT-top opening-cost fixture must enable only native manual SMR.");
            var unreviewed=SqlActChargeOriginal.ReadGroup(conn,tx,linked[1],linked[3],[SqlActChargeField.Smr],
                allowSpecialForms:true,allowLinkedInitialNet:true).Single();
            Check(unreviewed.Value.Equals(opening.Value) && unreviewed.DisplayedOpeningGraph is null,
                "Non-editor read unexpectedly carried a reviewed opening graph.");
            Refuse(()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,unreviewed,Guid.NewGuid(),session,271.25m));
            var write=SqlActChargeCommand.CreateOwnedSchema32(nonce,opening,Guid.NewGuid(),session,271.25m);
            void PrepareOpening(SqlActChargeCommand command)
            {
                var ready=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,ready.ExecutionScope,ready.Intent,admitMissing:true,
                    schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,"Unexpected prior opening receipt.");
            }
            PrepareOpening(write);
            if(fault=="stale-peer")
            {
                using var openingPeerChange=new SqlCommand("UPDATE dbo.acts SET pnr_amount=pnr_amount+1 WHERE id=@id;",conn,tx);
                openingPeerChange.Parameters.Add("@id",SqlDbType.BigInt).Value=linked[2];
                openingPeerChange.ExecuteNonQuery();
            }
            if(fault=="journal-peer")
                InstallPeerPnrJournalFault(conn,tx,tag,write.Intent.OperationId,linked[2]);
            try
            {
                var receipt=write.ApplyAndRecord(conn,tx,write.Intent);
                Check(fault=="none" && ReadOpening().Value.Equals(SqlWriteValue.From(271.25d)),
                    "Real special-form SMR did not commit its exact native amount, or a peer fault was accepted.");
                var inverse=write.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
                PrepareOpening(inverse);
                _=inverse.ApplyAndRecord(conn,tx,inverse.Intent);
                var restored=ReadOpening();
                Check(restored.Value.Equals(opening.Value) && restored.DisplayedOpeningGraph==opening.DisplayedOpeningGraph,
                    "Own inverse failed to restore special-form SMR without changing linked rows.");
            }
            catch(SqlWriteDependencyException ex) when(fault=="stale-peer" &&
                ex.Message.StartsWith("Изменились исходные суммы",StringComparison.Ordinal) ||
                fault=="journal-peer" && ex.Message.StartsWith("Изменились исторические строки",StringComparison.Ordinal))
            { /* Expected conflict or provisional receipt rollback. */ }
            tx.Rollback();
        }
        Pass("s1_schema32_act_linked_vat_top_opening_smr_forward_inverse_and_peer_faults");
        var undo=own.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(undo);
        var reverted=Canonical();
        Check(reverted.Pnr==baseline.Pnr && reverted.Transport==23.75m &&
            reverted.Materials==baseline.Materials && reverted.Number==baseline.Number,
            "Own charge inverse changed peer amount or act lines.");
        var redo=undo.CreateInverse(session,undone,Guid.NewGuid());
        var redone=Applied(redo);
        Check(Canonical()==totals,"Charge redo did not restore canonical act.");
        var stale=redo.CreateInverse(session,redone,Guid.NewGuid());
        Applied(Make(Capture(SqlActChargeField.Pnr),44m,peer));
        Check(!MatchesActReceipt(redo,redo.Intent,redone,contract,act),
            "Peer supersession was mistaken for own current readback.");
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected && Canonical().Pnr==44m &&
            Canonical().Transport==23.75m &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Stale KS inverse overwrote peer or replayed.");
        Pass("s1_schema32_act_charge_own_history_peer_overlap_and_terminal_fence");

        var beforeSmr=Canonical();
        var ownSmr=Make(smr,37.5m);
        Check(!ownSmr.PrepareScope(ownSmr.Intent).ConflictsWith(own.PrepareScope(own.Intent)) &&
            !ownSmr.PrepareScope(ownSmr.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Direct sum SMR shares a charge field lock.");
        var smrAck=Applied(ownSmr);
        var withSmr=Canonical();
        Check(smrAck.Receipt?.Changes.Single().Target.Field=="smr_amount" &&
            withSmr.Smr==37.5m && withSmr.Pnr==beforeSmr.Pnr && withSmr.Transport==beforeSmr.Transport &&
            withSmr.Materials==beforeSmr.Materials && withSmr.Lines==beforeSmr.Lines,
            "Manual sum SMR changed unrelated charges or rows.");
        var undoSmr=ownSmr.CreateInverse(session,smrAck,Guid.NewGuid());
        Applied(undoSmr);
        Check(Canonical()==beforeSmr,"Manual SMR inverse changed peer amounts or canonical totals.");
        Pass("s1_schema32_act_manual_sum_smr_uses_existing_charge_writer_and_own_inverse");
        // A common Snapshot captures all requested originals in one query.
        SqlActChargeOriginal[] CaptureGroup()=>Await(SqlActChargeOriginal.CaptureGroupOwnedSchema32Async(
            cs,nonce,contract,act,[SqlActChargeField.Pnr,SqlActChargeField.Transport,SqlActChargeField.Smr]));
        SqlActChargeCommand Group(SqlActChargeOriginal[] basis,decimal pnrValue,decimal transportValue,decimal smrValue)=>
            SqlActChargeCommand.CreateGroupOwnedSchema32(nonce,basis.Select(row=>(row,row.Field switch
            {
                SqlActChargeField.Pnr=>pnrValue,SqlActChargeField.Transport=>transportValue,_=>smrValue
            })),Guid.NewGuid(),session,Guid.NewGuid());
        var groupBaseline=Canonical();
        var groupBasis=CaptureGroup();
        var group=Group(groupBasis,81m,92m,103m);
        var groupAck=Applied(group);
        var groupTotals=Canonical();
        Check(groupAck.Receipt?.Changes.Count==3 && groupTotals.Pnr==81m && groupTotals.Transport==92m &&
            groupTotals.Smr==103m && groupTotals.Materials==groupBaseline.Materials && groupTotals.Lines==groupBaseline.Lines &&
            Execute(group).AlreadyRecorded,"Atomic charge group lost exact values or changed lines.");
        var groupUndo=group.CreateInverse(session,groupAck,Guid.NewGuid());
        var groupUndone=Applied(groupUndo);
        Check(Canonical()==groupBaseline,"Atomic charge undo failed.");
        var groupRedo=groupUndo.CreateInverse(session,groupUndone,Guid.NewGuid());
        var groupRedone=Applied(groupRedo);
        Check(Canonical()==groupTotals,"Atomic charge redo failed.");
        Applied(groupRedo.CreateInverse(session,groupRedone,Guid.NewGuid()));
        Pass("s1_schema32_act_atomic_charge_group_exact_receipt_undo_redo");

        // Linked fault probes already exist; exercise the ordinary legal
        // main adapter, where OUTPUT alone used to confirm trigger collateral.
        var mainFaultBasis=Canonical();
        var mainFault=Make(Capture(SqlActChargeField.Pnr),707m);
        var mainPrepared=SqlWriteExecutor.Prepare(mainFault.Intent,mainFault);
        using(var mainConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        {
            using var fault=mainConn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(mainConn,fault,nonce);
            var prior=SqlWritePreparation.Read(mainConn,fault,mainPrepared.ExecutionScope,mainPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Main act charge fault requires exact admission.");
            var actIdLiteral=act.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_main_charge_collateral ON dbo.acts AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 RETURN;
                    IF NOT UPDATE(pnr_amount) RETURN;
                    UPDATE a SET transport_amount=ISNULL(a.transport_amount,0)+1
                    FROM dbo.acts a JOIN inserted i ON i.id=a.id WHERE i.id={actIdLiteral} AND i.pnr_amount=707;
                END;
                """,mainConn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try
            {
                _=mainFault.Apply(mainConn,fault,mainPrepared.Intent);
            }
            catch(InvalidDataException ex) when(ex.Message=="При сохранении КС основного договора изменилась соседняя сумма.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Ordinary main act charge accepted trigger collateral.");
        }
        Check(Canonical()==mainFaultBasis,"Main act charge fault changed canonical amounts or rows.");
        var mainRecovered=Applied(mainFault);
        Check(!mainRecovered.AlreadyRecorded && Canonical().Pnr==707m,"Main charge retry lost exact receipt.");
        Applied(mainFault.CreateInverse(session,mainRecovered,Guid.NewGuid()));
        Check(Canonical()==mainFaultBasis,"Main charge retry inverse changed unrelated values.");
        Pass("s1_schema32_act_main_charge_native_collateral_rollback_and_inverse");

        var staleGroup=Group(CaptureGroup(),111m,122m,133m);
        Applied(Make(Capture(SqlActChargeField.Transport),222m,peer));
        var peerTotals=Canonical();
        Check(Execute(staleGroup).State==SqlWriteExecutionState.Rejected && Canonical()==peerTotals,
            "Stale charge group partially applied.");
        var noChangeGroup=Group(CaptureGroup(),peerTotals.Pnr,233m,peerTotals.Smr);
        var noChangeAck=Applied(noChangeGroup);
        Check(noChangeAck.Receipt?.Changes.Count==3,"Unchanged group guard omitted from receipt.");
        var guardedUndo=noChangeGroup.CreateInverse(session,noChangeAck,Guid.NewGuid());
        Applied(Make(Capture(SqlActChargeField.Pnr),333m,peer));
        var beforeReject=Canonical();
        Check(Execute(guardedUndo).State==SqlWriteExecutionState.Rejected && Canonical()==beforeReject,
            "Group undo lost unchanged peer guard.");
        Pass("s1_schema32_act_atomic_charge_stale_and_unchanged_member_guards");
        var positions=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT position_id FROM dbo.act_lines WHERE act_id=@act ORDER BY position_id",conn,tx);
            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            using var reader=cmd.ExecuteReader();
            var ids=new List<long>();
            while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
            return ids.ToArray();
        },default));
        var quantity=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions));
        SqlActQuantityCommand Quantity(SqlActQuantityCommand.Original basis,decimal value,Guid owner)=>
            SqlActQuantityCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner,
                basis.Rows.ToDictionary(row=>row.PositionId,_=>value),Guid.NewGuid());
        Check(quantity.OtherLines.Length==2 && quantity.ClosedElsewhere(positions.Single())==5m,
            "Previous signed and peer draft quantities missing from baseline.");
        try
        {
            _=Quantity(quantity,5.5m,session);
            throw new InvalidOperationException("Quantity above remaining balance admitted.");
        }
        catch(ArgumentOutOfRangeException) { }
        var qty=Quantity(quantity,0.5m,session);
        Check(SqlWriteExecutor.Execute(cs,qty.Intent,qty).State==SqlWriteExecutionState.Rejected,
            "Disabled quantity writer executed.");
        Refuse(()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,signedContract,signed,positions)));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_act_quantity' AND protocol_version=2 AND enabled=0",conn,tx);
            Check(enable.ExecuteNonQuery()==1,"Exact KS quantity registration missing.");
            tx.Commit();
        }
        // Separate legal annex control. The helper adds/removes only its own
        // stage edge; no canonical linked fixture is changed.
        SqlSchema32LinkedStageBoundaryChecks.Verify(cs,nonce,session);
        Pass("s1_schema32_act_linked_legal_draft_stage_boundary");

        // Both legal documents now reuse the exact same quantity writer.
        // Capture independently, then prove no cross-document conflict or undo.
        var linkedRoots=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT sy.contract_id,p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id IN (@main,@annex) AND p.parent_id IS NULL ORDER BY p.id;
                """,conn,tx);
            cmd.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
            cmd.Parameters.Add("@annex",SqlDbType.BigInt).Value=linked[1];
            using var reader=cmd.ExecuteReader();
            var roots=new List<(long Doc,long Id)>();
            while(reader.Read()) roots.Add((SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1)));
            return roots.ToArray();
        },default));
        var mainRoot=linkedRoots.Single(x=>x.Doc==linked[0]).Id;
        var annexRoots=linkedRoots.Where(x=>x.Doc==linked[1]).Select(x=>x.Id).ToArray();
        var annexMissing=annexRoots.Single(id=>id!=linked[5]);
        Refuse(()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],[mainRoot])));
        Refuse(()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4],[linked[5]])));
        SqlActQuantityCommand.Original LinkedBasis(bool main,bool graph=false)=>Await(
            SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,main?linked[0]:linked[1],
                main ? linked[2] : linked[3],main ? new[]{mainRoot} : graph ? annexRoots : new[]{linked[5]},fullFormulaScope:graph));
        SqlWriteExecutionResult LinkedApply(SqlActQuantityCommand command)
        {
            var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "Linked quantity failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        var linkedMainBasis=LinkedBasis(true);
        var linkedAnnexBasis=LinkedBasis(false);
        Check(linkedMainBasis.Header.Identity.SmrMode=="systems" &&
            linkedAnnexBasis.Header.Identity.SmrMode=="percent","Missing contract SMR modes.");
        var mainSmr=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
            SqlActChargeField.Smr)),17m,session);
        var annexSmr=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Smr)),19m,peer);
        var mainSmrAck=Applied(mainSmr);
        var annexSmrAck=Applied(annexSmr);
        Check(linkedAnnexBasis.ClosedElsewhere(linked[5])==3m && linkedMainBasis.OtherLines.Length==0,
            "Linked document remainder included another document.");
        var mainQty=Quantity(linkedMainBasis,4m,session);
        var annexQty=Quantity(linkedAnnexBasis,2m,peer);
        Check(!mainQty.PrepareScope(mainQty.Intent).ConflictsWith(annexQty.PrepareScope(annexQty.Intent)),
            "Independent linked quantity scopes overlap.");
        var linkedQtyAcks=Await(Task.WhenAll(Task.Run(()=>LinkedApply(mainQty)),Task.Run(()=>LinkedApply(annexQty))));
        LinkedApply(mainQty.CreateInverse(session,linkedQtyAcks[0],Guid.NewGuid()));
        Check(LinkedBasis(true).Rows.SequenceEqual(linkedMainBasis.Rows) &&
            Equals(LinkedBasis(false).Rows.Single().Quantity.Value,2d),"Main quantity undo changed annex.");
        Check(Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
            SqlActChargeField.Smr)).Value.Value,17d) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Smr)).Value.Value,19d),"Non-positional quantity write recalculated manual act SMR.");
        Applied(mainSmr.CreateInverse(session,mainSmrAck,Guid.NewGuid()));
        Applied(annexSmr.CreateInverse(peer,annexSmrAck,Guid.NewGuid()));
        LinkedApply(annexQty.CreateInverse(peer,linkedQtyAcks[1],Guid.NewGuid()));
        Check(LinkedBasis(false).Rows.SequenceEqual(linkedAnnexBasis.Rows),"Annex quantity undo failed.");
        var linkedGraph=LinkedBasis(false,true);
        var linkedFormula=SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,linkedGraph,Guid.NewGuid(),session,
            [new SqlServerActs.ActQuantityEdit(annexMissing,2m,"=@"+linked[5]+"*2",false)],Guid.NewGuid());
        var linkedFormulaAck=LinkedApply(linkedFormula);
        Check(Equals(LinkedBasis(false,true).Rows.Single(row=>row.PositionId==annexMissing).Quantity.Value,2d),
            "Annex formula insertion failed.");
        LinkedApply(linkedFormula.CreateInverse(session,linkedFormulaAck,Guid.NewGuid()));
        Check(LinkedBasis(false,true).Rows.SequenceEqual(linkedGraph.Rows),"Annex formula undo failed.");
        SqlActQuantityCommand LinkedRest(bool main)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var doc=linked[main?0:1];
            var actId=linked[main?2:3];
            var graph=SqlActQuantityCommand.Read(conn,tx,doc,actId,main?new[]{mainRoot}:annexRoots,ct,fullFormulaScope:true);
            var (totals,_)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,checked((int)doc),ct,tx,32);
            var acts=SqlServerActs.ActsOfVersion(conn,doc,tx,32,ct);
            var charges=SqlActChargeOriginal.ReadGroup(conn,tx,doc,actId,Enum.GetValues<SqlActChargeField>(),ct);
            var balance=SqlActQuantityCommand.CaptureFullRest(graph,totals!,acts,charges);
            return SqlActQuantityCommand.CreateFullRestOwnedSchema32(nonce,graph,balance,Guid.NewGuid(),session,Guid.NewGuid());
        },default));
        var mainRest=LinkedRest(true);
        var mainRestAck=LinkedApply(mainRest);
        Check(Equals(LinkedBasis(true).Rows.Single().Quantity.Value,8d) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
                SqlActChargeField.Smr)).Value.Value,30d),"Systems contract full-rest SMR mismatch.");
        LinkedApply(mainRest.CreateInverse(session,mainRestAck,Guid.NewGuid()));
        Check(LinkedBasis(true).Rows.SequenceEqual(linkedMainBasis.Rows) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
                SqlActChargeField.Smr)).Value.Value,0d),"Systems contract full-rest undo failed.");
        var annexRest=LinkedRest(false);
        var annexRestAck=LinkedApply(annexRest);
        var closedAnnex=LinkedBasis(false,true);
        var closedCharges=Await(SqlActChargeOriginal.CaptureGroupOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            Enum.GetValues<SqlActChargeField>())).ToDictionary(c=>c.Field,c=>c.Value.Value);
        Check(Equals(closedCharges[SqlActChargeField.Smr],48d) &&
            Equals(closedCharges[SqlActChargeField.Transport],20d) &&
            Equals(closedCharges[SqlActChargeField.Pnr],45d) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
                SqlActChargeField.Pnr)).Value.Value,10d),"Annex full-rest charge scope mismatch.");
        Check(Equals(closedAnnex.Rows.Single(row=>row.PositionId==linked[5]).Quantity.Value,7d) &&
            Equals(closedAnnex.Rows.Single(row=>row.PositionId==annexMissing).Quantity.Value,4d) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
                SqlActChargeField.Pnr)).Value.Value,45d) &&
            LinkedBasis(true).Rows.SequenceEqual(linkedMainBasis.Rows),"Annex full-rest included main balance.");
        LinkedApply(annexRest.CreateInverse(session,annexRestAck,Guid.NewGuid()));
        Check(LinkedBasis(false,true).Rows.SequenceEqual(linkedGraph.Rows) &&
            Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
                SqlActChargeField.Pnr)).Value.Value,20d),"Annex full-rest undo failed.");
        Pass("s1_schema32_act_linked_main_annex_quantity_formula_full_rest_and_own_inverse");
        Pass("s1_schema32_act_percent_systems_manual_smr_and_canonical_full_rest");
        var qtyBaseline=Canonical();
        var order=new OrderedWriteGate();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,quantity.Header.Identity.Epoch,
            command=>Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,command))));
        SqlWriteExecutionResult Queue(SqlActQuantityCommand command)
        {
            var receipt=Await(queue.EnqueueScoped(SqlWriteExecutor.Prepare(command.Intent,command),order.Reserve()));
            Check(receipt.Saved && receipt.ScopedResult is not null &&
                SqlWriteReceipt.IsConfirmed(session,command.Intent,receipt.ScopedResult),"Quantity FIFO receipt missing.");
            return receipt.ScopedResult!;
        }
        var qtyAck=Queue(qty);
        var qtyChanged=Canonical();
        Check(qtyChanged.Materials<qtyBaseline.Materials && qtyChanged.Smr==qtyBaseline.Smr &&
            qtyChanged.Pnr==qtyBaseline.Pnr && qtyChanged.Transport==qtyBaseline.Transport &&
            qtyChanged.Lines==qtyBaseline.Lines && qtyAck.Receipt?.Changes.Count==positions.Length,
            "Quantity FIFO changed unrelated act fields or lost receipt.");
        var qtyUndo=qty.CreateInverse(session,qtyAck,Guid.NewGuid());
        var qtyUndone=Queue(qtyUndo);
        Check(Canonical()==qtyBaseline,"Quantity inverse did not restore canonical amounts.");
        var qtyRedo=qtyUndo.CreateInverse(session,qtyUndone,Guid.NewGuid());
        var qtyRedone=Queue(qtyRedo);
        Check(Canonical()==qtyChanged,"Quantity redo failed.");
        Queue(qtyRedo.CreateInverse(session,qtyRedone,Guid.NewGuid()));
        // One atomic group removes an existing line and inserts an ordinary
        // missing line; inverse restores logical membership and exact prices.
        var missing=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@cid AND p.name=N'S1 ordinary missing KS line'",conn,tx);
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
            return Convert.ToInt64(cmd.ExecuteScalar());
        },default));
        var both=positions.Append(missing).ToArray();
        SqlActQuantityCommand.Original CaptureBoth()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,both));
        var structuralBasis=CaptureBoth();
        Check(structuralBasis.Rows.Single(r=>r.PositionId==missing).Quantity.Value is null,"Absent line not captured.");
        var structural=SqlActQuantityCommand.CreateOwnedSchema32(nonce,structuralBasis,Guid.NewGuid(),session,
            new Dictionary<long,decimal>{{positions.Single(),0m},{missing,2m}},Guid.NewGuid());
        var structuralAck=Queue(structural);
        var structuralAfter=CaptureBoth();
        Check(structuralAfter.Rows.Single(r=>r.PositionId==positions.Single()).Quantity.Value is null &&
            Equals(structuralAfter.Rows.Single(r=>r.PositionId==missing).Quantity.Value,2d) &&
            Canonical().Materials==35m && structuralAck.Receipt?.Changes.Count==2,
            "Atomic membership replacement failed.");
        var structuralUndo=structural.CreateInverse(session,structuralAck,Guid.NewGuid());
        var structuralUndone=Queue(structuralUndo);
        Check(CaptureBoth().Rows.SequenceEqual(structuralBasis.Rows) && Canonical()==qtyBaseline,
            "Structural inverse did not restore exact logical membership and prices.");
        var structuralRedo=structuralUndo.CreateInverse(session,structuralUndone,Guid.NewGuid());
        var structuralRedone=Queue(structuralRedo);
        Check(CaptureBoth().Rows.SequenceEqual(structuralAfter.Rows),"Structural redo failed.");
        Queue(structuralRedo.CreateInverse(session,structuralRedone,Guid.NewGuid()));
        // A historic draft can retain different line prices from the current KP.
        // Edit keeps both prices; deletion/inverse restores both native values.
        var historicalRoot=positions.Single();
        var ordinary=CaptureBoth().Rows.Single(row=>row.PositionId==historicalRoot);
        void SeedQuantityPrices(double price,double work)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("UPDATE dbo.act_lines SET price=@price,work_price=@work WHERE act_id=@act AND position_id=@pos",conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=historicalRoot;
            seed.Parameters.Add("@price",SqlDbType.Float).Value=price;
            seed.Parameters.Add("@work",SqlDbType.Float).Value=work;
            Check(seed.ExecuteNonQuery()==1,"Missing historical quantity row.");
            tx.Commit();
        }
        SeedQuantityPrices(13.125d,2.875d);
        SqlActQuantityCommand.Original HistoricQuantity()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions));
        var historic=HistoricQuantity();
        Check(historic.Rows.Single().HistoricalPrice==13.125d && historic.Rows.Single().HistoricalWorkPrice==2.875d,
            "Historic native prices missing from quantity original.");
        var historicEdit=Quantity(historic,0.5m,session);
        SeedQuantityPrices(14.125d,2.875d);
        Check(SqlWriteExecutor.Execute(cs,historicEdit.Intent,historicEdit).State==SqlWriteExecutionState.Rejected,
            "Stale quantity overwrote native price.");
        SeedQuantityPrices(13.125d,2.875d);
        const decimal preciseHistoricalQty=0.500000123456m;
        var freshHistoricEdit=Quantity(HistoricQuantity(),preciseHistoricalQty,session);
        var historicEditAck=Queue(freshHistoricEdit);
        Check(MatchesActReceipt(freshHistoricEdit,freshHistoricEdit.Intent,historicEditAck,contract,act),"Native quantity receipt mismatch: historicEditAck.");
        Check(HistoricQuantity().Rows.Single()==(historic.Rows.Single() with {Quantity=SqlWriteValue.From((double)preciseHistoricalQty)}),
            "Quantity edit changed native historical prices.");
        var preciseHistorical=HistoricQuantity();
        var preciseUndo=freshHistoricEdit.CreateInverse(session,historicEditAck,Guid.NewGuid());
        var preciseUndoAck=Queue(preciseUndo);
        Check(HistoricQuantity().Rows.SequenceEqual(historic.Rows),"Precise direct quantity inverse lost native prices.");
        var preciseRedo=preciseUndo.CreateInverse(session,preciseUndoAck,Guid.NewGuid());
        Queue(preciseRedo);
        Check(HistoricQuantity().Rows.SequenceEqual(preciseHistorical.Rows),"Precise direct quantity redo lost native amount.");
        var preciseDelete=Quantity(HistoricQuantity(),0m,session);
        var preciseDeleteAck=Queue(preciseDelete);
        Check(MatchesActReceipt(preciseDelete,preciseDelete.Intent,preciseDeleteAck,contract,act),"Native quantity receipt mismatch: preciseDeleteAck.");
        Queue(preciseDelete.CreateInverse(session,preciseDeleteAck,Guid.NewGuid()));
        Check(HistoricQuantity().Rows.SequenceEqual(preciseHistorical.Rows),"Precise historical deletion inverse lost quantity or prices.");
        Queue(Quantity(HistoricQuantity(),SqlActQuantityCommand.NativeAmount(historic.Rows.Single().Quantity),session));
        Check(HistoricQuantity().Rows.SequenceEqual(historic.Rows),"Precise historical fixture restoration failed.");
        var historicDelete=Quantity(HistoricQuantity(),0m,session);
        var historicDeleteAck=Queue(historicDelete);
        Check(HistoricQuantity().Rows.Single().Quantity.Value is null &&
            historicDeleteAck.Receipt!.Changes.Any(c=>c.Target==historic.Rows.Single().HistoricalPriceTarget &&
                Equals(c.Before.Value,13.125d) && c.After.Value is null),
            "Historic deletion missing exact price receipt.");
        var historicUndo=historicDelete.CreateInverse(session,historicDeleteAck,Guid.NewGuid());
        var historicUndoAck=Queue(historicUndo);
        Check(MatchesActReceipt(historicUndo,historicUndo.Intent,historicUndoAck,contract,act),"Native quantity receipt mismatch: historicUndoAck.");
        Check(HistoricQuantity().Rows.SequenceEqual(historic.Rows),"Historic inverse lost native prices.");
        var historicRedo=historicUndo.CreateInverse(session,historicUndoAck,Guid.NewGuid());
        var historicRedoAck=Queue(historicRedo);
        Queue(historicRedo.CreateInverse(session,historicRedoAck,Guid.NewGuid()));
        Check(HistoricQuantity().Rows.SequenceEqual(historic.Rows),"Historic redo/undo lost native prices.");
        SeedQuantityPrices((double)ordinary.Price.Value!,(double)ordinary.WorkPrice.Value!);
        Check(CaptureBoth().Rows.SequenceEqual(structuralBasis.Rows) && Canonical()==qtyBaseline,
            "Historic fixture restoration failed.");
        Pass("s1_schema32_act_quantity_atomic_insert_delete_and_undo");

        // Both editors capture before either write; their local inverse must
        // preserve the peer's independently inserted logical line.
        var parallelOwn=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,contract,act,positions)),0.5m,session);
        var parallelPeer=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,contract,act,[missing])),2m,peer);
        Check(!parallelOwn.PrepareScope(parallelOwn.Intent).ConflictsWith(parallelPeer.PrepareScope(parallelPeer.Intent)),
            "Independent ordinary quantities share an exclusive application scope.");
        var parallelResults=Await(Task.WhenAll(
            Task.Run(()=>SqlWriteExecutor.Execute(cs,parallelOwn.Intent,parallelOwn)),
            Task.Run(()=>SqlWriteExecutor.Execute(cs,parallelPeer.Intent,parallelPeer))));
        Check(SqlWriteReceipt.IsConfirmed(session,parallelOwn.Intent,parallelResults[0]) &&
            SqlWriteReceipt.IsConfirmed(peer,parallelPeer.Intent,parallelResults[1]),
            "Independent ordinary quantities did not both commit.");
        var parallelAfter=CaptureBoth();
        Check(Equals(parallelAfter.Rows.Single(row=>row.PositionId==positions.Single()).Quantity.Value,0.5d) &&
            Equals(parallelAfter.Rows.Single(row=>row.PositionId==missing).Quantity.Value,2d),
            "Independent ordinary quantity writes lost a peer line.");
        Queue(parallelOwn.CreateInverse(session,parallelResults[0],Guid.NewGuid()));
        var afterOwnInverse=CaptureBoth();
        Check(afterOwnInverse.Rows.Single(row=>row.PositionId==positions.Single())==
            structuralBasis.Rows.Single(row=>row.PositionId==positions.Single()) &&
            afterOwnInverse.Rows.Single(row=>row.PositionId==missing)==
            parallelAfter.Rows.Single(row=>row.PositionId==missing),
            "Local quantity inverse changed independent peer line.");
        var peerInverse=parallelPeer.CreateInverse(peer,parallelResults[1],Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,peerInverse.Intent,SqlWriteExecutor.Execute(cs,peerInverse.Intent,peerInverse)) &&
            CaptureBoth().Rows.SequenceEqual(structuralBasis.Rows) && Canonical()==qtyBaseline,
            "Independent peer inverse did not restore baseline.");
        Pass("s1_schema32_act_independent_quantity_scopes_and_own_inverse");

        var allRoots=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id",conn,tx);
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
            using var reader=cmd.ExecuteReader();
            var ids=new List<long>();
            while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
            return ids.ToArray();
        },default));
        SqlActQuantityCommand.Original Graph()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,contract,act,allRoots,fullFormulaScope:true));
        SqlActQuantityCommand Formula(SqlActQuantityCommand.Original basis,Guid owner,params SqlServerActs.ActQuantityEdit[] edits)=>
            SqlActQuantityCommand.CreateFormulaOwnedSchema32(nonce,basis,Guid.NewGuid(),owner,edits,Guid.NewGuid());
        var graphBefore=Graph();
        // Keep the native peer quantity and rates, but attach that line to
        // a different physical act. Neither direct nor full graph capture
        // may hide this corrupted dependency and expose a larger balance.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var move=new SqlCommand("""
                UPDATE dbo.act_lines SET act_id=@foreign
                WHERE act_id=@peer AND position_id=@pos;
                """,conn,tx);
            move.Parameters.Add("@foreign",SqlDbType.BigInt).Value=signed;
            move.Parameters.Add("@peer",SqlDbType.BigInt).Value=peerAct;
            move.Parameters.Add("@pos",SqlDbType.BigInt).Value=positions.Single();
            Check(move.ExecuteNonQuery()==1,"Missing rollback-only other-act owner fault.");
            foreach(var full in new[]{false,true})
            {
                var refused=false;
                try { _=SqlActQuantityCommand.Read(conn,tx,contract,act,full?allRoots:positions,fullFormulaScope:full); }
                catch(SqlWriteDependencyException ex) when(ex.Message=="Other-act line belongs to a foreign or missing contract.")
                { refused=true; }
                Check(refused,"Foreign peer line was hidden from the exact remaining-balance graph.");
            }
            tx.Rollback();
        }
        Check(Graph().OtherLines.SequenceEqual(graphBefore.OtherLines),"Other-act owner fault escaped rollback.");
        Pass("s1_schema32_act_quantity_rejects_foreign_peer_owner_in_direct_and_full_graph");
        var expression="@"+positions.Single().ToString(System.Globalization.CultureInfo.InvariantCulture)+"*2";
        var formula=Formula(graphBefore,session,new SqlServerActs.ActQuantityEdit(missing,0m,expression,false));
        var plainPeer=Quantity(quantity,0.5m,peer);
        Check(formula.PrepareScope(formula.Intent).ConflictsWith(plainPeer.PrepareScope(plainPeer.Intent)),
            "Formula graph must fence direct quantities.");
        // Planning-only large historical graph: retain every exact native
        // target in the intent without redundant logical field locks.
        var largeGraphRows=Enumerable.Range(0,SqlActQuantityCommand.FineGrainedFormulaRows).Select(i=>
            graphBefore.Rows[0] with { PositionId=1_000_000L+i,Quantity=SqlWriteValue.From(1d),
                Limit=SqlWriteValue.From(10d),Formula="",HistoricalPrice=13.125d,HistoricalWorkPrice=2.875d }).ToArray();
        var largeGraphBasis=graphBefore with { Rows=largeGraphRows,OtherLines=[],ExtraLines=null };
        var largeGraphCommand=Formula(largeGraphBasis,session,
            new SqlServerActs.ActQuantityEdit(largeGraphRows[0].PositionId,2m,"=1+1",false));
        var largeScope=largeGraphCommand.PrepareScope(largeGraphCommand.Intent);
        Check(largeScope.Requests.Count+2<=SqlWriteScopeLocks.MaxRequests &&
            largeGraphRows.All(row=>largeGraphCommand.Intent.Changes.Any(c=>c.Target==row.HistoricalWorkTarget) &&
                largeScope.TryGetMode(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Aggregate),out var mode) &&
                mode==SqlWriteLockMode.Exclusive &&
                largeScope.TryGetMode(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Field,"price"),out var priceMode) &&
                priceMode==SqlWriteLockMode.Shared &&
                !largeScope.TryGetMode(new(SqlWriteEntity.Act,row.ActId,SqlWriteScopeRole.Field,row.FormulaTarget.Field),out _)),
            "Large exact historical graph lost evidence or retained redundant logical locks.");
        var largePeer=Quantity(new(largeGraphBasis.Header,[largeGraphRows[0]],[]),2m,peer);
        Check(largeScope.ConflictsWith(largePeer.PrepareScope(largePeer.Intent)),
            "Compact full graph lost direct quantity fencing.");
        // Actual large SQL graph, not just a synthetic lock-plan check.
        // Seed and exercise it inside the same rollback-only owned fixture
        // transaction so the ordinary scenarios below keep their original rows.
        using(var largeConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var largeTx=largeConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(largeConn,largeTx,nonce);
            using(var seed=new SqlCommand("""
                DECLARE @next int=(SELECT ISNULL(MAX([order]),-1)+1 FROM dbo.positions WHERE system_id=@system);
                WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n)),
                seq AS (SELECT TOP(2500) ROW_NUMBER() OVER(ORDER BY a.n,b.n,c.n,d.n) AS n
                    FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d)
                INSERT dbo.positions(system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,
                    purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
                    work_price,cost_note,cost_color,work_sell,work_cost)
                SELECT @system,NULL,NULL,N'',N'',CONCAT(N'Large graph ',n),N'шт',10,1,
                    NULL,N'',N'',NULL,@next+n,0,N'',NULL,NULL,NULL,N'',N'',NULL,NULL
                FROM seq;
                """,largeConn,largeTx))
            {
                seed.Parameters.Add("@system",SqlDbType.BigInt).Value=graphBefore.Rows[0].SystemId;
                Check(SqlDmlCount.Execute(seed)==2500,"Large graph fixture insert incomplete.");
            }
            long[] largeIds;
            using(var read=new SqlCommand("""
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id;
                """,largeConn,largeTx))
            {
                read.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
                using var reader=read.ExecuteReader();
                var ids=new List<long>();
                while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
                largeIds=ids.ToArray();
            }
            Check(largeIds.Length==allRoots.Length+2500,"Large SQL root membership incomplete.");
            var largeBefore=SqlActQuantityCommand.Read(largeConn,largeTx,contract,act,largeIds,fullFormulaScope:true);
            var addedIds=largeIds.Except(allRoots).ToArray();
            var independentBatch=Formula(largeBefore,session,addedIds.Select(id=>
                new SqlServerActs.ActQuantityEdit(id,1m,"",false)).ToArray());
            var independentTargets=independentBatch.Intent.Changes.Where(change=>!change.Expected.Equals(change.Desired))
                .Select(change=>change.Target).ToHashSet();
            Check(independentTargets.Count==addedIds.Length &&
                largeBefore.Rows.Where(row=>addedIds.Contains(row.PositionId)).All(row=>independentTargets.Contains(row.Target)),
                "Large independent batch lost exact selected quantities.");
            var target=addedIds[^1];
            var largeEdit=Formula(largeBefore,session,new SqlServerActs.ActQuantityEdit(target,0m,expression,false));
            var largePrepared=SqlWriteExecutor.Prepare(largeEdit.Intent,largeEdit);
            var largePlan=largeEdit.PrepareScope(largeEdit.Intent);
            var exactTargets=largeEdit.Intent.Expectations.Select(e=>e.Target).ToHashSet();
            Check(largePlan.Requests.Count<100 &&
                largePlan.TryGetMode(new(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.State),out var contractMode) &&
                contractMode==SqlWriteLockMode.Exclusive &&
                largeBefore.Rows.All(row=>exactTargets.Contains(row.Target) &&
                    exactTargets.Contains(row.FormulaTarget) && exactTargets.Contains(new(SqlWriteEntity.Position,row.PositionId,"price"))) &&
                largePlan.ConflictsWith(plainPeer.PrepareScope(plainPeer.Intent)) &&
                !largePlan.ConflictsWith(annexQty.PrepareScope(annexQty.Intent)),
                "Large graph lost exact scope or blocked an unrelated contract.");
            var admission=SqlWritePreparation.Read(largeConn,largeTx,largePrepared.ExecutionScope,largePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(admission.State==SqlWriteJournalState.NotRecorded,"Large graph exact admission unavailable.");
            var receipt=largeEdit.Apply(largeConn,largeTx,largeEdit.Intent);
            var largeAfter=SqlActQuantityCommand.Read(largeConn,largeTx,contract,act,largeIds,fullFormulaScope:true);
            Check(receipt.Changes.Count==largeEdit.Intent.Changes.Count &&
                largeAfter.Rows.Single(row=>row.PositionId==target) is {Formula:var linkedText,Quantity:var linkedQty} &&
                linkedText==expression && linkedQty.Equals(SqlWriteValue.From(2d)) &&
                largeAfter.Rows.Where(row=>row.PositionId!=target).SequenceEqual(largeBefore.Rows.Where(row=>row.PositionId!=target)) &&
                largeAfter.OtherLines.SequenceEqual(largeBefore.OtherLines),
                "Large SQL graph failed exact mutation/readback.");
            largeTx.Rollback();
        }
        Check(Graph().Rows.SequenceEqual(graphBefore.Rows),"Large graph rollback escaped owned fixture.");
        var formulaAck=Queue(formula);
        var graphAfter=Graph();
        try
        {
            _=Formula(graphAfter,session,new SqlServerActs.ActQuantityEdit(positions.Single(),0m,"@"+missing,false));
            throw new Exception("Cycle was accepted.");
        }
        catch(InvalidOperationException) { }
        Check(graphAfter.Rows.Single(r=>r.PositionId==missing).Formula==expression &&
            Equals(graphAfter.Rows.Single(r=>r.PositionId==missing).Quantity.Value,2d),
            "Linked formula was not calculated by ordinary planner.");
        var changeSource=Formula(graphAfter,session,new SqlServerActs.ActQuantityEdit(positions.Single(),0.5m,"",false));
        var sourceAck=Queue(changeSource);
        Check(Equals(Graph().Rows.Single(r=>r.PositionId==missing).Quantity.Value,1d),
            "Dependent quantity did not follow edited source.");
        var inverseSource=changeSource.CreateInverse(session,sourceAck,Guid.NewGuid());
        Queue(inverseSource);
        Check(Graph().Rows.SequenceEqual(graphAfter.Rows),"Dependent inverse lost exact graph.");
        var inverseFormula=formula.CreateInverse(session,formulaAck,Guid.NewGuid());
        var inverseAck=Queue(inverseFormula);
        Check(Graph().Rows.SequenceEqual(graphBefore.Rows),"Formula undo did not restore absence.");
        var redoFormula=inverseFormula.CreateInverse(session,inverseAck,Guid.NewGuid());
        var redoAck=Queue(redoFormula);
        Check(Graph().Rows.SequenceEqual(graphAfter.Rows),"Formula redo did not restore expression.");
        Queue(redoFormula.CreateInverse(session,redoAck,Guid.NewGuid()));
        Check(Graph().Rows.SequenceEqual(graphBefore.Rows),"Formula restoration failed.");
        // Preserve the actual SQL value, not its six-decimal calculator
        // input, including a separate row that the formula did not edit.
        var preciseSource=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,contract,act,positions)),preciseHistoricalQty,session);
        var preciseSourceAck=Queue(preciseSource);
        var preciseSourceGraph=Graph();
        var independentFormula=Formula(preciseSourceGraph,session,
            new SqlServerActs.ActQuantityEdit(missing,2m,"=1+1",false));
        var independentFormulaAck=Queue(independentFormula);
        var independentFormulaGraph=Graph();
        Check(independentFormulaGraph.Rows.Single(r=>r.PositionId==positions.Single())==
            preciseSourceGraph.Rows.Single(r=>r.PositionId==positions.Single()) &&
            independentFormulaGraph.OtherLines.SequenceEqual(preciseSourceGraph.OtherLines),
            "An ordinary formula rounded or changed an untouched native source.");
        Queue(independentFormula.CreateInverse(session,independentFormulaAck,Guid.NewGuid()));
        Queue(preciseSource.CreateInverse(session,preciseSourceAck,Guid.NewGuid()));
        Check(Graph().Rows.SequenceEqual(graphBefore.Rows),"Independent formula fixture restoration failed.");
        var preciseExpression="@"+positions.Single()+"/3";
        var preciseFormula=Formula(Graph(),session,new SqlServerActs.ActQuantityEdit(missing,0m,preciseExpression,false));
        var preciseFormulaAck=Queue(preciseFormula);
        var preciseGraph=Graph();
        var preciseRow=preciseGraph.Rows.Single(r=>r.PositionId==missing);
        var preciseQty=preciseRow.Quantity;
        Check(preciseRow.Formula==preciseExpression && preciseQty.Equals(SqlWriteValue.From(0.333333333333d)),
            "Formula output lost native precision.");
        var changedExpression="@"+positions.Single()+"/4";
        var changedFormula=Formula(preciseGraph,session,new SqlServerActs.ActQuantityEdit(missing,0m,changedExpression,false));
        var changedFormulaAck=Queue(changedFormula);
        var changedGraph=Graph();
        Check(changedGraph.Rows.Single(r=>r.PositionId==missing) is {Formula:var changedText,Quantity:var changedQty} &&
            changedText==changedExpression && changedQty.Equals(SqlWriteValue.From(0.25d)) &&
            changedGraph.OtherLines.SequenceEqual(preciseGraph.OtherLines),
            "Ordinary formula edit changed foreign line evidence.");
        Queue(changedFormula.CreateInverse(session,changedFormulaAck,Guid.NewGuid()));
        Check(Graph().Rows.SequenceEqual(preciseGraph.Rows),"Exact formula change inverse failed.");
        var preciseClear=Formula(preciseGraph,session,new SqlServerActs.ActQuantityEdit(missing,0.333333333333m,"",false));
        var preciseClearAck=Queue(preciseClear);
        Check(Graph().Rows.Single(r=>r.PositionId==missing) is {Formula:"",Quantity:var clearedQty} &&
            clearedQty.Equals(preciseQty) && Graph().OtherLines.SequenceEqual(preciseGraph.OtherLines),
            "Clearing a formula changed its confirmed quantity or foreign rows.");
        Queue(preciseClear.CreateInverse(session,preciseClearAck,Guid.NewGuid()));
        Check(Graph().Rows.SequenceEqual(preciseGraph.Rows),"Exact formula inverse lost text or native quantity.");
        Queue(preciseFormula.CreateInverse(session,preciseFormulaAck,Guid.NewGuid()));
        Check(Graph().Rows.SequenceEqual(graphBefore.Rows),"Precise graph restoration failed.");
        Pass("s1_schema32_act_formula_graph_atomic_recalculation_and_own_history");
        queue.SealScopedAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

        // A peer can change a source after display; never re-plan against the
        // new value and silently commit the user's stale formula.
        var staleFormula=Formula(Graph(),session,new SqlServerActs.ActQuantityEdit(missing,0m,expression,false));
        var peerSource=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions)),0.75m,peer);
        var peerSourceAck=SqlWriteExecutor.Execute(cs,peerSource.Intent,peerSource);
        Check(SqlWriteReceipt.IsConfirmed(peer,peerSource.Intent,peerSourceAck),"Peer source failed.");
        var peerGraph=Graph();
        Check(SqlWriteExecutor.Execute(cs,staleFormula.Intent,staleFormula).State==SqlWriteExecutionState.Rejected &&
            Graph().Rows.SequenceEqual(peerGraph.Rows),"Stale formula graph overwrote peer or partially inserted.");
        var peerSourceInverse=peerSource.CreateInverse(peer,peerSourceAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,peerSourceInverse.Intent,
            SqlWriteExecutor.Execute(cs,peerSourceInverse.Intent,peerSourceInverse)) &&
            Graph().Rows.SequenceEqual(graphBefore.Rows),"Peer source inverse failed.");
        Pass("s1_schema32_act_formula_graph_rejects_stale_source");

        SqlActQuantityCommand FullRest(Guid owner)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var basis=SqlActQuantityCommand.Read(conn,tx,contract,act,allRoots,ct,fullFormulaScope:true);
            var (totals,_)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,contract,ct,tx,32);
            var acts=SqlServerActs.ActsOfVersion(conn,contract,tx,32,ct);
            var charges=SqlActChargeOriginal.ReadGroup(conn,tx,contract,act,Enum.GetValues<SqlActChargeField>(),ct);
            var rest=SqlActQuantityCommand.CaptureFullRest(basis,totals!,acts,charges);
            return SqlActQuantityCommand.CreateFullRestOwnedSchema32(nonce,basis,rest,Guid.NewGuid(),owner,Guid.NewGuid());
        },default));
        var staleRest=FullRest(session);
        var peerPnr=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,peerAct,SqlActChargeField.Pnr)),5m,peer);
        var peerPnrAck=Applied(peerPnr);
        var beforeRest=Canonical();
        var beforeRestRows=Graph();
        Check(SqlWriteExecutor.Execute(cs,staleRest.Intent,staleRest).State==SqlWriteExecutionState.Rejected &&
            Canonical()==beforeRest && Graph().Rows.SequenceEqual(beforeRestRows.Rows),
            "Stale full-rest group changed quantities or charges.");
        var faultedRest=FullRest(session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prepared=SqlWriteExecutor.Prepare(faultedRest.Intent,faultedRest);
            Check(SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                "Full-rest peer fault requires exact admission.");
            var tag="qa_"+Guid.NewGuid().ToString("N")[..24];
            InstallPeerPnrJournalFault(conn,fault,tag,prepared.Intent.OperationId,peerAct);
            var refused=false;
            try { _=faultedRest.ApplyAndRecord(conn,fault,prepared.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Закрытие остатка изменило суммы договора или соседних КС.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Ordinary full rest accepted a peer PNR change from the provisional journal.");
            using var proof=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn);
            proof.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=prepared.Intent.OperationId;
            Check(SqlInteger.RequireInt64(proof.ExecuteScalar())==0,"Faulted full-rest receipt escaped rollback.");
        }
        Check(Canonical()==beforeRest && Graph().Rows.SequenceEqual(beforeRestRows.Rows) && ReadAct(peerAct).Pnr==5m,
            "Faulted full rest changed own quantities, charges or the peer amount.");
        var restCommand=FullRest(session);
        Check(!restCommand.IsStructural && restCommand.RequiresTerminalGraph,
            "Ordinary full rest bypassed its native post-journal proof.");
        var restAck=SqlWriteExecutor.Execute(cs,restCommand.Intent,restCommand);
        var closedRest=Canonical();
        Check(SqlWriteReceipt.IsConfirmed(session,restCommand.Intent,restAck) &&
            closedRest.Smr==120m && closedRest.Transport==60m && closedRest.Pnr==35m &&
            Graph().Rows.All(r=>Equals(r.Quantity.Value,(object)(double)GmcSmeta.Core.Domain.ActQuantityPolicy.Remaining(
                Convert.ToDecimal(r.Limit.Value),beforeRestRows.ClosedElsewhere(r.PositionId)))),
            "Full rest did not atomically close ordinary quantities and charges.");
        var closedRestRows=Graph().Rows;
        var restNoOp=FullRest(session);
        Check(restNoOp.RequiresTerminalGraph && restNoOp.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)),
            "A repeated full rest should be a no-op with the same terminal witness.");
        var restNoOpAck=SqlWriteExecutor.Execute(cs,restNoOp.Intent,restNoOp);
        var restNoOpRecovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,restNoOp.Intent);
        Check(SqlWriteReceipt.IsConfirmed(session,restNoOp.Intent,restNoOpAck) &&
            SqlWriteReceipt.IsConfirmed(session,restNoOp.Intent,restNoOpRecovered) &&
            restNoOpAck.Receipt!.Changes.SequenceEqual(restNoOpRecovered.Receipt!.Changes) &&
            Canonical()==closedRest && Graph().Rows.SequenceEqual(closedRestRows) && ReadAct(peerAct).Pnr==5m,
            "Full rest no-op/reconciliation changed own or peer data.");
        var restUndo=restCommand.CreateInverse(session,restAck,Guid.NewGuid());
        Check(restUndo.RequiresTerminalGraph,"Full rest Undo bypassed its native post-journal proof.");
        var restUndoAck=SqlWriteExecutor.Execute(cs,restUndo.Intent,restUndo);
        Check(SqlWriteReceipt.IsConfirmed(session,restUndo.Intent,restUndoAck) &&
            Canonical()==beforeRest && Graph().Rows.SequenceEqual(beforeRestRows.Rows) && ReadAct(peerAct).Pnr==5m,
            "Full rest inverse lost exact original or changed peer charge.");
        var restRedo=restUndo.CreateInverse(session,restUndoAck,Guid.NewGuid());
        Check(restRedo.RequiresTerminalGraph,"Full rest Redo bypassed its native post-journal proof.");
        var restRedoAck=SqlWriteExecutor.Execute(cs,restRedo.Intent,restRedo);
        Check(SqlWriteReceipt.IsConfirmed(session,restRedo.Intent,restRedoAck) && Canonical()==closedRest,
            "Full rest redo failed.");
        var restRestore=restRedo.CreateInverse(session,restRedoAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,restRestore.Intent,SqlWriteExecutor.Execute(cs,restRestore.Intent,restRestore)),
            "Full rest restoration failed.");
        Applied(peerPnr.CreateInverse(peer,peerPnrAck,Guid.NewGuid()));
        Pass("s1_schema32_act_full_rest_atomic_quantities_charges_stale_balance_and_history");

        // Positional SMR is calculated by the same SQL sync and exact
        // planner, and is one actual change in the quantity receipt.
        var positionalAct=Act(signedContract,"2");
        // The positional fixture already has derived SMR. Deliberately
        // ask for both fields to exercise the editor reader's native-mode
        // check independently of earlier UI hints. No guarded seed DML.
        var independentBaseline=ReadAct(positionalAct,signedContract);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlActChargeField[] fields=[SqlActChargeField.Pnr,SqlActChargeField.Smr];
            Refuse(()=>SqlActChargeOriginal.ReadGroup(conn,tx,signedContract,positionalAct,fields,allowExtras:true));
            var original=SqlActChargeOriginal.ReadEditable(conn,tx,signedContract,positionalAct,fields).Single();
            Check(original.Field==SqlActChargeField.Pnr,"Independent charge editor admission is incorrect.");
            SqlActChargeOriginal Witness()=>SqlActChargeOriginal.ReadGroup(conn,tx,signedContract,positionalAct,
                [SqlActChargeField.Pnr],allowExtras:true,captureUnselected:true).Single();
            var before=Witness();
            var edit=Make(original,709m);
            var prepared=SqlWriteExecutor.Prepare(edit.Intent,edit);
            var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Independent charge requires exact admission.");
            var receipt=edit.Apply(conn,tx,prepared.Intent);
            Check(receipt.Changes.Count==1 && Equals(receipt.Changes.Single().After.Value,709d) &&
                Witness().UnselectedAmounts.SequenceEqual(before.UnselectedAmounts),
                "Independent PNR write changed derived SMR or transport.");
            tx.Rollback();
        }
        Check(ReadAct(positionalAct,signedContract)==independentBaseline,"Independent editor probe escaped rollback.");
        Pass("s1_schema32_act_charge_independent_editor_admission");
        var posIds=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@cid AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id",conn,tx);
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=signedContract;
            using var reader=cmd.ExecuteReader();
            var ids=new List<long>();
            while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
            return ids.ToArray();
        },default));
        SqlActQuantityCommand.Original PosGraph()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct,posIds,fullFormulaScope:true));
        var posBefore=PosGraph();
        var posRow=posBefore.Rows.Single(row=>row.Quantity.Value is not null);
        Check(Equals(posBefore.PositionalSmr?.Value,7.5d) && posBefore.Rows.Length>32 &&
            posBefore.OtherLines.Length>32,"Missing larger positional original and signed evidence.");
        var posEdit=Formula(posBefore,session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,3m,"=1+2",false));
        var posScope=posEdit.PrepareScope(posEdit.Intent);
        Check(posBefore.OtherLines.All(line=>
            posEdit.Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,line.LineId,"act_id")) &&
            posScope.TryGetMode(new(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Aggregate),out var mode) &&
            mode==SqlWriteLockMode.Exclusive &&
            !posScope.TryGetMode(new(SqlWriteEntity.ActLine,line.LineId,SqlWriteScopeRole.Field,"act_id"),out _)),
            "Other-act exact evidence lost or redundant lock not covered by position aggregate.");
        var posCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,signedContract,
            positionalAct,SqlActChargeField.Pnr)),21m,peer);
        Check(!posEdit.PrepareScope(posEdit.Intent).ConflictsWith(posCharge.PrepareScope(posCharge.Intent)),
            "Independent PNR and positional quantity scope overlap.");
        Applied(posCharge);
        var posAck=SqlWriteExecutor.Execute(cs,posEdit.Intent,posEdit);
        var posAfter=PosGraph();
        Check(SqlWriteReceipt.IsConfirmed(session,posEdit.Intent,posAck) &&
            Equals(posAfter.PositionalSmr?.Value,11.25d) &&
            posAck.Receipt!.Changes.Any(change=>change.Target==posBefore.SmrTarget &&
                Equals(change.Before.Value,7.5d) && Equals(change.After.Value,11.25d)),
            "Calculated SMR missing from atomic quantity receipt.");
        var posUndo=posEdit.CreateInverse(session,posAck,Guid.NewGuid());
        var posUndoAck=SqlWriteExecutor.Execute(cs,posUndo.Intent,posUndo);
        Check(SqlWriteReceipt.IsConfirmed(session,posUndo.Intent,posUndoAck) &&
            PosGraph().Rows.SequenceEqual(posBefore.Rows) &&
            Equals(PosGraph().PositionalSmr?.Value,7.5d) &&
            Equals(PosGraph().Header.Value.Value,21d),"Positional inverse changed peer PNR or lost SMR.");
        var posRedo=posUndo.CreateInverse(session,posUndoAck,Guid.NewGuid());
        var posRedoAck=SqlWriteExecutor.Execute(cs,posRedo.Intent,posRedo);
        Check(SqlWriteReceipt.IsConfirmed(session,posRedo.Intent,posRedoAck) &&
            PosGraph().Rows.SequenceEqual(posAfter.Rows) && Equals(PosGraph().PositionalSmr?.Value,11.25d),
            "Positional redo failed.");
        var posRestore=posRedo.CreateInverse(session,posRedoAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,posRestore.Intent,SqlWriteExecutor.Execute(cs,posRestore.Intent,posRestore)),
            "Positional fixture restoration failed.");
        // Reopened historical positional lines use the native act work price,
        // not the current estimate price, in both planned and actual SMR.
        void SeedPositionalWork(double work)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("UPDATE dbo.act_lines SET work_price=@work WHERE act_id=@act AND position_id=@pos",conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=posRow.PositionId;
            seed.Parameters.Add("@work",SqlDbType.Float).Value=work;
            Check(seed.ExecuteNonQuery()==1,"Missing positional historic line.");
            SqlServerDatabase.SyncActWork(conn,tx,[positionalAct]);
            tx.Commit();
        }
        SeedPositionalWork(6.25d);
        var historicPos=PosGraph();
        var historicFormula=Formula(historicPos,session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,3m,"=1+2",false));
        var historicFormulaAck=SqlWriteExecutor.Execute(cs,historicFormula.Intent,historicFormula);
        Check(SqlWriteReceipt.IsConfirmed(session,historicFormula.Intent,historicFormulaAck) &&
            Equals(PosGraph().PositionalSmr?.Value,18.75d),"Historical positional formula used estimate work price.");
        var historicFormulaInverse=historicFormula.CreateInverse(session,historicFormulaAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,historicFormulaInverse.Intent,
            SqlWriteExecutor.Execute(cs,historicFormulaInverse.Intent,historicFormulaInverse)) &&
            PosGraph().Rows.SequenceEqual(historicPos.Rows) && Equals(PosGraph().PositionalSmr,historicPos.PositionalSmr),
            "Historical positional inverse lost native amount.");
        SeedPositionalWork((double)posRow.WorkPrice.Value!);
        Check(PosGraph().Rows.SequenceEqual(posBefore.Rows) && Equals(PosGraph().PositionalSmr,posBefore.PositionalSmr),
            "Historical positional fixture restoration failed.");
        Pass("s1_schema32_act_positional_smr_atomic_quantity_formula_inverse_and_peer_charge");

        // A rollback-only rehearsal of the same positional graph with a
        // real exact tag and historical work price. The ordinary fixture
        // is restored even if the terminal journal is deliberately faulty.
        foreach(var fault in new[]{"","ds","transport","noop-ds","hidden-line","gross","noop-gross","direct-gross","direct-noop-gross",
            "manual-sum","manual-percent","manual-systems","manual-ds","manual-noop-ds"})
        {
            var setup=Formula(PosGraph(),session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,3m,"=1+2",false));
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void Enter(SqlActQuantityCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Special positional rehearsal requires fresh exact admission.");
            }
            Enter(setup);
            const long specialGross=137;
            using(var seed=new SqlCommand("""
                INSERT dbo.tags([key],name,rules,note) VALUES(@key,@key,N'{"round_rows":true}',N'');
                UPDATE dbo.contracts SET form=@key WHERE id=@doc;
                UPDATE dbo.acts SET ds_no=N'QA ',ds_date=N'',ds_extra=N'QA extra',transport_amount=13,gross_adjustment_cents=@gross
                    WHERE id=@act AND contract_id=@doc;
                UPDATE dbo.act_lines SET work_price=6.25 WHERE act_id=@act AND position_id=@pos;
                """,conn,tx))
            {
                seed.Parameters.Add("@key",SqlDbType.NVarChar,32).Value="qa_pos_"+Guid.NewGuid().ToString("N")[..16];
                seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=signedContract;
                seed.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=posRow.PositionId;
                seed.Parameters.Add("@gross",SqlDbType.BigInt).Value=specialGross;
                seed.ExecuteNonQuery();
            }
            SqlServerDatabase.SyncActWork(conn,tx,[positionalAct]);
            SqlActQuantityCommand.Original SpecialGraph()=>SqlActQuantityCommand.Read(conn,tx,signedContract,
                positionalAct,posIds,fullFormulaScope:true,captureUnselectedCharges:true,
                expectedGrossAdjustmentCents:specialGross);
            if(fault=="hidden-line")
            {
                // A foreign physical line with zero work does not change the
                // rounded SMR. It must still be rejected by complete membership.
                using var hiddenLineInsert=new SqlCommand("""
                    INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                    VALUES(@act,@foreign,1,N'',0,0);
                    """,conn,tx);
                hiddenLineInsert.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                hiddenLineInsert.Parameters.Add("@foreign",SqlDbType.BigInt).Value=positions.Single();
                hiddenLineInsert.ExecuteNonQuery();
                var refused=false;
                try { _=SpecialGraph(); }
                catch(SqlWriteDependencyException ex) when(ex.Message=="Incomplete native special-form work graph.")
                { refused=true; }
                Check(refused,"Zero-work foreign act line was hidden by the positional aggregate.");
                tx.Rollback();
                continue;
            }
            if(fault.StartsWith("manual-",StringComparison.Ordinal))
            {
                var mode=fault is "manual-percent" ? "percent" : fault is "manual-systems" ? "systems" : "sum";
                using(var manualSeed=new SqlCommand("""
                    UPDATE dbo.contracts SET smr_mode=@mode WHERE id=@doc;
                    UPDATE dbo.acts SET smr_amount=19.25 WHERE id=@act;
                    """,conn,tx))
                {
                    manualSeed.Parameters.Add("@mode",SqlDbType.NVarChar,16).Value=mode;
                    manualSeed.Parameters.Add("@doc",SqlDbType.BigInt).Value=signedContract;
                    manualSeed.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                    manualSeed.ExecuteNonQuery();
                }
                SqlActChargeOriginal ManualBasis()=>SqlActChargeOriginal.ReadGroup(conn,tx,signedContract,
                    positionalAct,[SqlActChargeField.Smr],requireUnstaged:true,allowExtras:true,captureUnselected:true,
                    allowSpecialForms:true,captureNativeLineCount:true,expectedGrossAdjustmentCents:specialGross,
                    allowAdjustedSpecialForms:true,captureNativeRequisites:true).Single();
                var manualBefore=ManualBasis();
                var originalLines=SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,positionalAct,manualBefore.NativeLineCount!.Value);
                var manualEdit=SqlActChargeCommand.CreateOwnedSchema32(nonce,manualBefore,Guid.NewGuid(),session,
                    fault=="manual-noop-ds"?19.25m:21.5m);
                SqlWriteReceipt ApplyManual(SqlActChargeCommand command)
                {
                    var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                        "Special manual charge requires exact admission.");
                    return command.ApplyAndRecord(conn,tx,command.Intent);
                }
                void SetDs(string value)
                {
                    using var update=new SqlCommand("UPDATE dbo.acts SET ds_no=@ds WHERE id=@act",conn,tx);
                    update.Parameters.Add("@ds",SqlDbType.NVarChar,32).Value=value;
                    update.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                    Check(SqlDmlCount.Execute(update)==1,"Manual charge DS fixture target missing.");
                }
                if(fault is "manual-ds" or "manual-noop-ds")
                {
                    using var trigger=new SqlCommand(
                        "CREATE TRIGGER dbo.s1_fixture_special_manual_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                        "BEGIN SET NOCOUNT ON; UPDATE dbo.acts SET ds_no=N'QA' WHERE id="+
                        positionalAct.ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx);
                    trigger.ExecuteNonQuery();
                    var refused=false;
                    try { _=ApplyManual(manualEdit); }
                    catch(SqlWriteDependencyException ex) when(ex.Message=="Реквизиты ДС особой формы изменились при записи журнала.")
                    { refused=true; }
                    Check(refused,"Manual charge journal accepted native DS trailing-space loss: "+fault);
                }
                else
                {
                    var manualReceipt=ApplyManual(manualEdit);
                    var manualAfter=ManualBasis();
                    Check(manualAfter.Identity.SameNative(manualBefore.Identity) &&
                        manualAfter.Value.Equals(SqlWriteValue.From(21.5d)) &&
                        manualAfter.UnselectedAmounts.SequenceEqual(manualBefore.UnselectedAmounts) &&
                        SqlActChargeOriginal.SameRequisites(manualBefore.NativeRequisites!,manualAfter.NativeRequisites),
                        "Special manual charge changed protected native header values.");
                    SetDs("Independent ");
                    var independent=ManualBasis();
                    var inverse=manualEdit.CreateInverse(session,
                        new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,manualReceipt),Guid.NewGuid());
                    _=ApplyManual(inverse);
                    var restored=ManualBasis();
                    Check(restored.Value.Equals(manualBefore.Value) &&
                        restored.UnselectedAmounts.SequenceEqual(manualBefore.UnselectedAmounts) &&
                        SqlActChargeOriginal.SameRequisites(independent.NativeRequisites!,restored.NativeRequisites) &&
                        originalLines==SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,positionalAct,restored.NativeLineCount!.Value),
                        "Special manual inverse did not preserve the independent DS, native line graph or amounts.");
                }
                tx.Rollback();
                continue;
            }
            if(fault is "direct-gross" or "direct-noop-gross" or "")
            {
                SqlActChargeOriginal DirectBasis()=>SqlActChargeOriginal.ReadEditable(conn,tx,signedContract,
                    positionalAct,[SqlActChargeField.Pnr],expectedGrossAdjustmentCents:specialGross).Single();
                var basis=DirectBasis();
                var amount=(decimal)(double)basis.Value.Value!;
                var direct=SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,
                    fault=="direct-noop-gross"?amount:amount+1m);
                void EnterDirect(SqlActChargeCommand command)
                {
                    var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                        "Adjusted direct charge requires fresh exact admission.");
                }
                EnterDirect(direct);
                if(fault.Length==0)
                {
                    var directReceipt=direct.ApplyAndRecord(conn,tx,direct.Intent);
                    Check(DirectBasis().Identity.GrossAdjustmentCents==specialGross &&
                        DirectBasis().Value.Equals(SqlWriteValue.From((double)(amount+1m))),
                        "Adjusted direct charge lost native gross or amount.");
                    var directInverse=direct.CreateInverse(session,
                        new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,directReceipt),Guid.NewGuid());
                    EnterDirect(directInverse);
                    _=directInverse.ApplyAndRecord(conn,tx,directInverse.Intent);
                    Check(DirectBasis().Value.Equals(basis.Value),"Adjusted direct inverse lost its own amount.");
                }
                else
                {
                    using var trigger=new SqlCommand(
                        "CREATE TRIGGER dbo.s1_fixture_special_work_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                        "BEGIN SET NOCOUNT ON; UPDATE dbo.acts SET gross_adjustment_cents=138 WHERE id="+
                        positionalAct.ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx);
                    trigger.ExecuteNonQuery();
                    var rejected=false;
                    try { _=direct.ApplyAndRecord(conn,tx,direct.Intent); }
                    catch(SqlWriteDependencyException ex) when(ex.Message=="Act or legal scope is outside the narrow direct charge candidate.")
                    { rejected=true; }
                    Check(rejected,"Adjusted direct journal fault was not rejected: "+fault);
                    tx.Rollback();
                    continue;
                }
            }
            var specialBefore=SpecialGraph();
            Check(specialBefore.Header.Identity.GrossAdjustmentCents==specialGross &&
                specialBefore.Header.Identity.SpecialForm is {Rules:"{\"round_rows\":true}"} &&
                specialBefore.SpecialWork?.DsNo.Equals(SqlWriteValue.From("QA "))==true &&
                specialBefore.Rows.Single(row=>row.PositionId==posRow.PositionId).HistoricalWorkPrice==6.25d,
                "Special positional original lost native rules, DS or historical work price.");
            Refuse(()=>SqlActQuantityCommand.Read(conn,tx,signedContract,positionalAct,[posRow.PositionId],
                expectedGrossAdjustmentCents:specialGross));
            var specialRow=specialBefore.Rows.Single(row=>row.PositionId==posRow.PositionId);
            var special=Formula(specialBefore,session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,
                fault is "noop-ds" or "noop-gross"?SqlActQuantityCommand.NativeAmount(specialRow.Quantity):3m,
                fault is "noop-ds" or "noop-gross"?specialRow.Formula:"=1+2",false));
            Enter(special);
            Check(special.RequiresTerminalGraph &&
                special.PrepareScope(special.Intent).TryGetMode(new(SqlWriteEntity.Tag,
                    specialBefore.Header.Identity.SpecialForm!.Id,SqlWriteScopeRole.Identity),out var formLock) &&
                formLock==SqlWriteLockMode.Shared,"Special positional command bypassed terminal graph or tag fence.");
            if(fault is "noop-ds" or "noop-gross")
                Check(special.Intent.Changes.All(change=>change.Expected.Equals(change.Desired)),
                    "Expected a true positional no-op for the journal fault.");
            if(fault.Length==0)
            {
                // Transaction-local proof must preserve independent DS text
                // written after the displayed graph, not reject it as stale.
                using(var drift=new SqlCommand("UPDATE dbo.acts SET ds_no=N'QA peer ' WHERE id=@act;",conn,tx))
                {
                    drift.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                    drift.ExecuteNonQuery();
                }
                var specialCurrent=SpecialGraph();
                Check(specialCurrent.SpecialWork!=specialBefore.SpecialWork,"Missing independent DS fixture drift.");
                var receipt=special.ApplyAndRecord(conn,tx,special.Intent);
                var after=SpecialGraph();
                Check(after.PositionalSmr?.Equals(SqlWriteValue.From(18.75d))==true &&
                    after.SpecialWork==specialCurrent.SpecialWork &&
                    after.Header.Value.Equals(specialBefore.Header.Value) &&
                    receipt.Changes.Any(change=>change.Target==specialBefore.SmrTarget &&
                        change.After.Equals(SqlWriteValue.From(18.75d))),
                    "Special positional formula lost native historical work or protected requisites.");
                // Model the confirmed result only within this rollback-only
                // fixture; the production executor still requires real COMMIT.
                var inverse=special.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
                Enter(inverse);
                _=inverse.ApplyAndRecord(conn,tx,inverse.Intent);
                var restored=SpecialGraph();
                Check(restored.Rows.SequenceEqual(specialBefore.Rows) &&
                    Equals(restored.PositionalSmr,specialBefore.PositionalSmr) &&
                    restored.SpecialWork==specialCurrent.SpecialWork &&
                    restored.Header.UnselectedAmounts.SequenceEqual(specialCurrent.Header.UnselectedAmounts),
                    "Special positional inverse lost native work, peer charges or DS.");
            }
            else
            {
                using var trigger=new SqlCommand(
                    "CREATE TRIGGER dbo.s1_fixture_special_work_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                    "BEGIN SET NOCOUNT ON; UPDATE dbo.acts SET "+
                    (fault=="transport"?"transport_amount=987":fault is "gross" or "noop-gross"?"gross_adjustment_cents=138":"ds_no=N'corrupt'")+
                    " WHERE id="+positionalAct.ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx);
                trigger.ExecuteNonQuery();
                var rejected=false;
                try { _=special.ApplyAndRecord(conn,tx,special.Intent); }
                catch(SqlWriteDependencyException ex) when((fault is "gross" or "noop-gross") &&
                    ex.Message=="Act or legal scope is outside the narrow direct charge candidate.")
                { rejected=true; }
                catch(SqlWriteDependencyException ex) when(fault!="transport" &&
                    ex.Message=="Special-form work changed native DS requisites.")
                { rejected=true; }
                catch(InvalidDataException ex) when(fault=="transport" &&
                    ex.Message=="Quantity graph changed an unjournaled financial amount.")
                { rejected=true; }
                Check(rejected,"Special positional journal fault was not rejected: "+fault);
            }
            tx.Rollback();
        }
        Check(PosGraph().Header.Identity.Form=="" && PosGraph().Rows.SequenceEqual(posBefore.Rows) &&
            Equals(PosGraph().PositionalSmr,posBefore.PositionalSmr),"Special positional rehearsal escaped rollback.");
        Pass("s1_schema32_act_special_positional_work_terminal_graph_inverse_and_faults");
        var fresh=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions));
        var staleQty=Quantity(fresh,0.75m,session);
        var peerQty=Quantity(fresh,0.25m,peer);
        Check(SqlWriteReceipt.IsConfirmed(peer,peerQty.Intent,SqlWriteExecutor.Execute(cs,peerQty.Intent,peerQty)),
            "Peer quantity failed.");
        var peerQtyTotals=Canonical();
        Check(SqlWriteExecutor.Execute(cs,staleQty.Intent,staleQty).State==SqlWriteExecutionState.Rejected &&
            Canonical()==peerQtyTotals,"Stale quantity overwrote peer.");
        Pass("s1_schema32_act_quantity_existing_lines_shared_batch_fifo_undo_redo_and_peer_cas");
        // Different acts with the same position share the remaining-balance
        // dependency, whereas direct charges in the two acts are independent.
        var crossBasis=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions));
        var peerBasis=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,peerAct,positions));
        var crossStale=Quantity(crossBasis,0.6m,session);
        var crossPeer=Quantity(peerBasis,2.5m,peer);
        Check(crossStale.PrepareScope(crossStale.Intent).ConflictsWith(crossPeer.PrepareScope(crossPeer.Intent)),
            "Other-act shared quantity balance is not fenced.");
        var peerCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract,peerAct,SqlActChargeField.Pnr)),17m,peer);
        var ourCharge=Make(Capture(SqlActChargeField.Pnr),19m);
        Check(!ourCharge.PrepareScope(ourCharge.Intent).ConflictsWith(peerCharge.PrepareScope(peerCharge.Intent)),
            "Different acts' direct charge scopes overlap.");
        Applied(peerCharge);
        Applied(ourCharge);
        var crossBefore=Canonical();
        Check(SqlWriteReceipt.IsConfirmed(peer,crossPeer.Intent,SqlWriteExecutor.Execute(cs,crossPeer.Intent,crossPeer)),
            "Other draft quantity failed.");
        Check(SqlWriteExecutor.Execute(cs,crossStale.Intent,crossStale).State==SqlWriteExecutionState.Rejected &&
            Canonical()==crossBefore && ReadAct(earlierSigned)==signedOriginal &&
            ReadAct(peerAct).Pnr==17m && ReadAct(peerAct).Materials>peerOriginal.Materials,
            "Cross-act dependency overwrote another act or signed history.");
        var newBasis=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions));
        Check(newBasis.ClosedElsewhere(positions.Single())==5.5m,"Updated other-act balance not captured.");
        var delayedQty=Quantity(newBasis,0.5m,session);
        Pass("s1_schema32_act_multi_act_balance_signed_history_and_independent_charges");

        // All canonical readers now accept the very same Snapshot transaction.
        // No legacy revision or document baseline is needed for either sheet.
        var view=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlWriteNotificationFeed.CaptureCursor(conn,tx,ct,requireCompleteGuardCoverage:true);
            Check(SqlFeedSnapshot.IsSchema32ReadAdmitted(conn,tx,ct),"KS read admission unavailable.");
            Check(SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.Note,ct),
                "Enabled quantity kind wrongly disabled other workspace reads.");
            var acts=SqlServerActs.ActsOfVersion(conn,contract,tx,32,ct);
            var (totals,rules)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,contract,ct,tx,32);
            var sheet=SqlServerActs.ActSheet(conn,act,contract,ct,rules,totals!.Form,tx);
            var details=SqlServerActs.ReadDetails(conn,act,ct,tx,32);
            var (summary,extras)=SqlServerActs.SummaryWithExtras(conn,contract,ct,acts,rules,totals.Form,tx,32);
            var standaloneClosed=SqlServerActs.ClosedByActs(conn,contract,act,tx,ct);
            var standaloneIssued=SqlServerActs.ReadIssued(conn,contract,tx,ct);
            Check(sheet.Positions.All(row=>row.ClosedByOthers==standaloneClosed.GetValueOrDefault(row.PositionId) &&
                row.Issued==standaloneIssued.GetValueOrDefault(row.PositionId)) &&
                summary.Positions.All(row=>row.Issued==standaloneIssued.GetValueOrDefault(row.PositionId)),
                "Batched KS reads changed standalone closed or issued quantities.");
            return (cursor,acts,sheet,details,summary,extras);
        },default));
        var displayed=view.sheet.Positions.Single(row=>row.PositionId==positions.Single());
        var summaryRow=view.summary.Positions.Single(row=>row.PositionId==positions.Single());
        Check(view.cursor.ProtocolEpoch==quantity.Header.Identity.Epoch &&
            view.acts.Count==3 && view.details.Id==act && displayed.LineQty==0.25m &&
            displayed.ClosedByOthers==5.5m && summaryRow.Done==5.75m &&
            view.summary.Acts.SequenceEqual(view.acts) && view.extras.Count==0,
            "Scoped KS sheet/header/summary projection differs from canonical state.");
        Pass("s1_schema32_ks_shared_transaction_readers_and_other_tab_admission");
        var printAct=view.acts.Single(a=>a.Id==act);
        // An unrelated contract can commit after the editor snapshot without
        // invalidating this export's identity or forcing a global refresh.
        var unrelatedOriginal=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct,SqlActChargeField.Pnr));
        var unrelated=Make(unrelatedOriginal,22m,peer);
        var unrelatedAck=Applied(unrelated);
        var print=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,view.cursor,contract,act,
            printAct.Number,printAct.Date,single:false));
        var vor=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,view.cursor,contract,act,
            printAct.Number,printAct.Date,single:true));
        var all=Await(SqlServerKsPrintData.ReadOwnedAllAsync(cs,nonce,view.cursor,contract,act,
            printAct.Number,printAct.Date));
        Check(print.Report.Acts.Single().Id==act && vor.Lines.SequenceEqual(print.Lines) &&
            print.Lines.Single().Quantity==displayed.LineQty && all.Count==view.acts.Count &&
            all.SelectMany(p=>p.Report.Acts).Select(a=>a.Id).ToHashSet().SetEquals(view.acts.Select(a=>a.Id)) &&
            all.Single(p=>p.Report.Acts.Single().Id==act).Lines.SequenceEqual(print.Lines),
            "Owned KS print/VOR/all packages differ from canonical snapshot.");
        try
        {
            _=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,view.cursor,contract,act,
                "changed number",printAct.Date,single:true));
            throw new Exception("Stale export identity admitted.");
        }
        catch(InvalidOperationException) { }
        var groupKey=GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(printAct);
        var groupPrint=Await(SqlServerKsPrintData.ReadOwnedGroupAsync(cs,nonce,view.cursor,contract,groupKey));
        var memberGroup=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,view.cursor,contract,act,
            printAct.Number,printAct.Date,single:false,forceGroup:true,expectedGroup:groupKey));
        Check(groupPrint.Report.Key==groupKey && groupPrint.Report.Acts.Any(a=>a.Id==act) &&
            memberGroup.Report.PeriodGross==groupPrint.Report.PeriodGross &&
            memberGroup.Lines.SequenceEqual(groupPrint.Lines),
            "Scoped saved-group and member-based print differ.");
        // Exact member number and date alone are not sufficient: the same
        // act can be reassigned to another KS-3 without changing either.
        var staleGroupRefused=false;
        try
        {
            _=Await(SqlServerKsPrintData.ReadOwnedActAsync(cs,nonce,view.cursor,contract,act,
                printAct.Number,printAct.Date,single:false,forceGroup:true,expectedGroup:groupKey+"-stale"));
        }
        catch(InvalidOperationException ex) when(ex.Message=="КС-2 перенесена в другую КС-3. Обновите список актов.")
        { staleGroupRefused=true; }
        Check(staleGroupRefused,"Member report silently changed its displayed KS-3 group.");
        try
        {
            _=Await(SqlServerKsPrintData.ReadOwnedGroupAsync(cs,nonce,view.cursor,contract,"999",
                [act,earlierSigned]));
            throw new Exception("Signed group preview admitted.");
        }
        catch(InvalidOperationException) { }
        Applied(unrelated.CreateInverse(peer,unrelatedAck,Guid.NewGuid()));
        Pass("s1_schema32_ks_print_vor_all_shared_snapshot_and_exact_target");
        Pass("s1_schema32_ks_saved_group_member_read_and_signed_preview_guard");
        // A signature is tied to the exact reviewed projection, not merely
        // the prior Boolean. A peer can edit before confirmation, but cannot
        // be silently signed over; after signing queued edits are refused.
        SqlActSignatureCommand.Original SignatureBasis()=>Await(
            SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act));
        SqlActSignatureCommand Signature(SqlActSignatureCommand.Original basis,bool desired)=>
            SqlActSignatureCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,desired);
        SqlWriteExecutionResult ExecuteSignature(SqlActSignatureCommand command)=>
            SqlWriteExecutor.Execute(cs,command.Intent,command);
        var signatureDisabled=Signature(SignatureBasis(),true);
        Check(ExecuteSignature(signatureDisabled).State==SqlWriteExecutionState.Rejected,
            "Disabled signature adapter admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActSignatureCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact signature registration missing.");
            tx.Commit();
        }
        var staleSign=Signature(SignatureBasis(),true);
        var peerBeforeSign=Make(Capture(SqlActChargeField.Pnr),66m,peer);
        var peerBeforeSignAck=Applied(peerBeforeSign);
        Check(ExecuteSignature(staleSign).State==SqlWriteExecutionState.Rejected && !Canonical().Signed &&
            Canonical().Pnr==66m &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleSign.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "Stale signature changed a peer's act or was not fenced.");
        Applied(peerBeforeSign.CreateInverse(peer,peerBeforeSignAck,Guid.NewGuid()));
        var staleQtySign=Signature(SignatureBasis(),true);
        var signaturePeerQty=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,
            contract,act,positions)),0.5m,peer);
        var signaturePeerQtyAck=SqlWriteExecutor.Execute(cs,signaturePeerQty.Intent,signaturePeerQty);
        Check(SqlWriteReceipt.IsConfirmed(peer,signaturePeerQty.Intent,signaturePeerQtyAck) &&
            ExecuteSignature(staleQtySign).State==SqlWriteExecutionState.Rejected && !Canonical().Signed,
            "Signature accepted a changed quantity projection.");
        var signaturePeerQtyUndo=signaturePeerQty.CreateInverse(peer,signaturePeerQtyAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,signaturePeerQtyUndo.Intent,
            SqlWriteExecutor.Execute(cs,signaturePeerQtyUndo.Intent,signaturePeerQtyUndo)),
            "Signature peer quantity restoration failed.");
        // The same reviewed act must remain financially unchanged after
        // both signature transitions, including native neighboring charges.
        void RefuseSignatureCollateral(SqlActSignatureCommand command)
        {
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Signature fault requires exact admission.");
            var id=act.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_signature_collateral ON dbo.acts AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 RETURN;
                    IF NOT UPDATE(signed) RETURN;
                    UPDATE a SET transport_amount=ISNULL(a.transport_amount,0)+1
                    FROM dbo.acts a JOIN inserted i ON i.id=a.id WHERE i.id={id};
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=command.Apply(conn,fault,prepared.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Signature changed an unjournaled dependency.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Signature accepted a trigger-modified neighboring amount.");
        }
        var signatureBefore=Canonical();
        var sign=Signature(SignatureBasis(),true);
        RefuseSignatureCollateral(sign);
        Check(Canonical()==signatureBefore,"Rejected sign changed the act.");
        var pendingCharge=Make(Capture(SqlActChargeField.Transport),77m,peer);
        var pendingQuantity=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions)),0.5m,peer);
        Check(sign.PrepareScope(sign.Intent).ConflictsWith(pendingCharge.PrepareScope(pendingCharge.Intent)) &&
            sign.PrepareScope(sign.Intent).ConflictsWith(pendingQuantity.PrepareScope(pendingQuantity.Intent)),
            "Signature did not fence the selected document's editors.");
        var otherSignature=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct)),true);
        Check(!sign.PrepareScope(sign.Intent).ConflictsWith(otherSignature.PrepareScope(otherSignature.Intent)),
            "Independent document signatures share an exclusive scope.");
        var independentSignAck=ExecuteSignature(otherSignature);
        Check(SqlWriteReceipt.IsConfirmed(session,otherSignature.Intent,independentSignAck),
            "Independent signature did not commit.");
        var signAck=ExecuteSignature(sign);
        Check(MatchesActReceipt(sign,sign.Intent,signAck,contract,act),"Signature receipt readback mismatch.");
        Check(SqlWriteReceipt.IsConfirmed(session,sign.Intent,signAck) &&
            Canonical()==(signatureBefore with { Signed=true }) &&
            ExecuteSignature(sign).AlreadyRecorded,"Signature did not preserve the exact act or receipt.");
        Check(Execute(pendingCharge).State==SqlWriteExecutionState.Rejected &&
            SqlWriteExecutor.Execute(cs,pendingQuantity.Intent,pendingQuantity).State==SqlWriteExecutionState.Rejected &&
            Canonical()==(signatureBefore with { Signed=true }),"Signed act admitted delayed edits.");
        Refuse(()=>Capture(SqlActChargeField.Pnr));
        Refuse(()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,contract,act,positions)));
        var unsign=Signature(SignatureBasis(),false);
        RefuseSignatureCollateral(unsign);
        Check(Canonical()==(signatureBefore with { Signed=true }),"Rejected unsign changed the act.");
        var unsignAck=ExecuteSignature(unsign);
        Check(SqlWriteReceipt.IsConfirmed(session,unsign.Intent,unsignAck) && Canonical()==signatureBefore,
            "Explicit signature reversal did not restore original status and amounts.");
        var independentUnsign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct)),false);
        Check(SqlWriteReceipt.IsConfirmed(session,independentUnsign.Intent,ExecuteSignature(independentUnsign)),
            "Independent signature reversal failed.");
        Pass("s1_schema32_act_signature_exact_projection_peer_conflict_status_reversal_and_receipt");
        SqlActLifecycleCommand.CreationOriginal Creation(long doc)=>Await(
            SqlActLifecycleCommand.CaptureCreationAsync(cs,nonce,doc));
        var today=new DateTime(2026,12,14);
        var period=new GmcSmeta.Core.Domain.KsCreationPeriod(today,today.AddDays(-1),today);
        SqlActLifecycleCommand Create(SqlActLifecycleCommand.CreationOriginal basis,Guid owner)=>
            SqlActLifecycleCommand.CreateOwnedSchema32(nonce,basis,period,Guid.NewGuid(),owner);
        SqlWriteExecutionResult Lifecycle(SqlActLifecycleCommand command)=>
            SqlWriteExecutor.Execute(cs,command.Intent,command);
        var createDisabled=Create(Creation(contract),session);
        Check(Lifecycle(createDisabled).State==SqlWriteExecutionState.Rejected,"Disabled lifecycle admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact lifecycle registration missing.");
            tx.Commit();
        }
        void RefuseLifecycleAuditCollateral(ISqlWriteAdapter adapter,SqlWriteIntent intent,string mutation,string error)
        {
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Lifecycle fault requires exact admission.");
            using var trigger=new SqlCommand("""
                CREATE TRIGGER dbo.s1_fixture_lifecycle_audit_collateral ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 RETURN;
                """+mutation+"; END;",conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=adapter.Apply(conn,fault,intent); }
            catch(Exception ex) when(ex.Message==error) { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Lifecycle accepted an audit-trigger modified persisted value.");
        }
        var mainCreation=Creation(linked[0]);
        var annexCreation=Creation(linked[1]);
        var create=Create(mainCreation,session);
        var staleCreate=Create(annexCreation,peer);
        Check(create.PrepareScope(create.Intent).ConflictsWith(staleCreate.PrepareScope(staleCreate.Intent)),
            "One legal numbering sequence was not fenced.");
        var independentCreate=Create(Creation(contract),peer);
        Check(!create.PrepareScope(create.Intent).ConflictsWith(independentCreate.PrepareScope(independentCreate.Intent)),
            "Independent legal creation scopes conflict.");
        RefuseLifecycleAuditCollateral(create,create.Intent,
            "UPDATE a SET number=N'9999' FROM dbo.acts a JOIN inserted i ON i.entity_id=a.id WHERE i.entity=N'act' AND i.action=N'create'",
            "Новая КС не соответствует подтверждённой операции.");
        var creationPeerId=mainCreation.Scope.Acts.First().Id;
        // The overview omits note and can round native FLOAT values. Neither
        // change may escape the transaction-local peer witness.
        RefuseLifecycleAuditCollateral(create,create.Intent,
            $"UPDATE dbo.acts SET note=N'R08 collateral note' WHERE id={creationPeerId} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'act' AND action=N'create')",
            "Создание КС-2 изменило точные строки или реквизиты соседних актов.");
        RefuseLifecycleAuditCollateral(create,create.Intent,
            $"UPDATE dbo.acts SET pnr_amount=ISNULL(pnr_amount,0)+0.0000001 WHERE id={creationPeerId} AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'act' AND action=N'create')",
            "Создание КС-2 изменило точные строки или реквизиты соседних актов.");
        Check(SqlServerKsContractScope.MatchesGroupWrite(mainCreation.Scope,Creation(linked[0]).Scope),
            "Rejected creation changed the legal scope.");
        var created=Lifecycle(create);
        Check(SqlWriteReceipt.IsConfirmed(session,create.Intent,created),"Creation not confirmed: "+created.ErrorType);
        var independentCreated=Lifecycle(independentCreate);
        Check(SqlWriteReceipt.IsConfirmed(peer,independentCreate.Intent,independentCreated),
            "Independent creation was rejected by a different legal agreement.");
        var independentId=Await(independentCreate.ReadConfirmedCreatedIdAsync(cs,peer,independentCreated));
        var independentDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,contract,independentId)),Guid.NewGuid(),peer);
        Check(SqlWriteReceipt.IsConfirmed(peer,independentDelete.Intent,Lifecycle(independentDelete)),
            "Independent creation cleanup failed.");
        var createdId=Await(create.ReadConfirmedCreatedIdAsync(cs,session,created));
        Check(MatchesActReceipt(create,create.Intent,created,linked[0],0,createdId) &&
            !MatchesActReceipt(create,create.Intent,created,linked[0],0,linked[2]),
            "Creation receipt accepted another same-document act instead of its marker.");
        var reconciled=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,create.Intent);
        Check(Lifecycle(create).AlreadyRecorded && Await(create.ReadConfirmedCreatedIdAsync(cs,session,reconciled))==createdId &&
            Lifecycle(staleCreate).State==SqlWriteExecutionState.Rejected,"Creation replay or stale numbering admitted.");
        var createdAct=Creation(linked[0]).Scope.Acts.Single(a=>a.Id==createdId);
        Check(createdAct.ContractId==linked[0] && createdAct.Number=="1.3" && createdAct.Date==today &&
            createdAct.PeriodFrom==period.From && createdAct.PeriodTo==period.To && createdAct.Lines==0 && !createdAct.Signed,
            "Creation did not use canonical numbering/period/identity.");
        var newOriginal=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId));
        var staleDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,newOriginal,Guid.NewGuid(),session);
        var change=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId,
            SqlActChargeField.Pnr)),12m,peer);
        Applied(change);
        Check(Lifecycle(staleDelete).State==SqlWriteExecutionState.Rejected &&
            Creation(linked[0]).Scope.Acts.Single(a=>a.Id==createdId).Pnr==12m,"Stale deletion erased peer input.");
        var newQty=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,
            linked[0],createdId,[mainRoot])),1m,session);
        var newQtyAck=SqlWriteExecutor.Execute(cs,newQty.Intent,newQty);
        Check(SqlWriteReceipt.IsConfirmed(session,newQty.Intent,newQtyAck),"Created act did not accept ordinary volumes.");
        var nativeDeleteBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId));
        var nativeDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,nativeDeleteBasis,Guid.NewGuid(),session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prepared=SqlWriteExecutor.Prepare(nativeDelete.Intent,nativeDelete);
            var prior=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Native deletion fault requires exact admission.");
            using var drift=new SqlCommand("UPDATE dbo.act_lines SET qty=qty+0.00000001 WHERE act_id=@act",conn,fault);
            drift.Parameters.Add("@act",SqlDbType.BigInt).Value=createdId;
            Check(SqlDmlCount.Execute(drift)==1,"Exact native deletion drift missing.");
            var rounded=SqlActSignatureCommand.Read(conn,fault,linked[0],createdId,includeAudit:false);
            Check(rounded.Digest==nativeDeleteBasis.Digest,"Fixture drift must remain invisible in the rounded projection.");
            var refused=false;
            try { _=nativeDelete.Apply(conn,fault,nativeDelete.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Изменились точные исходные строки удаляемой КС-2.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Deletion admitted changed native line hidden by rounding.");
        }
        var newSign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId)),true);
        Check(SqlWriteReceipt.IsConfirmed(session,newSign.Intent,ExecuteSignature(newSign)),"Created act did not sign.");
        try
        {
            _=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
                Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId)),Guid.NewGuid(),session);
            throw new InvalidOperationException("Signed act deletion admitted.");
        }
        catch(ArgumentException) { }
        var newUnsign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId)),false);
        Check(SqlWriteReceipt.IsConfirmed(session,newUnsign.Intent,ExecuteSignature(newUnsign)),"Created act did not reopen.");
        var delete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId)),Guid.NewGuid(),session);
        var delayedDeletedCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],createdId,
            SqlActChargeField.Pnr)),14m,peer);
        var beforeDeleteFault=Creation(linked[0]).Scope;
        RefuseLifecycleAuditCollateral(delete,delete.Intent,
            "UPDATE a SET pnr_amount=ISNULL(a.pnr_amount,0)+1 FROM dbo.acts a WHERE a.id="+
            linked[3].ToString(System.Globalization.CultureInfo.InvariantCulture)+
            " AND EXISTS(SELECT 1 FROM inserted i WHERE i.entity=N'act' AND i.action=N'delete')",
            "Удаление КС-2 изменило соседние акты или юридические связи.");
        // A peer note is native header data, absent from the legal overview
        // and unaffected by a line-only witness.
        RefuseLifecycleAuditCollateral(delete,delete.Intent,
            "UPDATE a SET note=N's1-peer-audit-note' FROM dbo.acts a WHERE a.id="+
            linked[3].ToString(System.Globalization.CultureInfo.InvariantCulture)+
            " AND EXISTS(SELECT 1 FROM inserted i WHERE i.entity=N'act' AND i.action=N'delete')",
            "Удаление КС-2 изменило точные строки или реквизиты соседних актов.");
        Check(SqlServerKsContractScope.MatchesGroupWrite(beforeDeleteFault,Creation(linked[0]).Scope),
            "Rejected deletion changed surviving legal acts.");
        var deleted=Lifecycle(delete);
        Check(SqlWriteReceipt.IsConfirmed(session,delete.Intent,deleted) && Lifecycle(delete).AlreadyRecorded &&
            Creation(linked[0]).Scope.Acts.All(a=>a.Id!=createdId) &&
            LinkedBasis(true).Rows.SequenceEqual(linkedMainBasis.Rows) &&
            LinkedBasis(true).ClosedElsewhere(mainRoot)==0m &&
            Execute(delayedDeletedCharge).State==SqlWriteExecutionState.Rejected,
            "Deletion lost peer quantities, left a balance or replayed.");
        var replacement=Create(Creation(linked[0]),session);
        var replacementAck=Lifecycle(replacement);
        Check(SqlWriteReceipt.IsConfirmed(session,replacement.Intent,replacementAck),"Replacement creation failed.");
        var replacementId=Await(replacement.ReadConfirmedCreatedIdAsync(cs,session,replacementAck));
        Check(replacementId!=createdId && Creation(linked[0]).Scope.Acts.Single(a=>a.Id==replacementId).Number==createdAct.Number,
            "Expected safe reuse of the deleted act number with another ID.");
        Refuse(()=>Await(create.ReadConfirmedCreatedIdAsync(cs,session,reconciled)));
        var removeReplacement=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],replacementId)),Guid.NewGuid(),session);
        Check(SqlWriteReceipt.IsConfirmed(session,removeReplacement.Intent,Lifecycle(removeReplacement)),
            "Replacement cleanup failed.");
        Pass("s1_schema32_act_create_exact_id_replay_numbering_and_delete_peer_guard");
        // Group changes run after ordinary lifecycle checks, then exercise
        // the same native charge, quantity, signature and lifecycle adapters
        // against persisted membership.
        SqlKsGroupCommand.Original GroupBasis(long doc)=>Await(SqlKsGroupCommand.CaptureOwnedSchema32Async(cs,nonce,doc));
        SqlKsGroupCommand GroupEdit(SqlKsGroupCommand.Original basis,SqlServerKsExplicitGroups.GroupOperation op,
            string number,long[] ids,Guid owner,string? from=null,bool rename=false,DateTime? date=null,
            GmcSmeta.Core.Domain.Ks3Deductions? deductions=null)=>
            SqlKsGroupCommand.CreateOwnedSchema32(nonce,basis,op,number,ids,Guid.NewGuid(),owner,from,rename,date,deductions);
        SqlWriteExecutionResult GroupWrite(SqlKsGroupCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult GroupApplied(SqlKsGroupCommand command)
        {
            var result=GroupWrite(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "KS-3 write failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        var delayedCharge=Make(Capture(SqlActChargeField.Pnr),55m);
        var delayedSignature=Signature(SignatureBasis(),true);
        var delayedCreation=Create(Creation(contract),session);
        var members=new[]{linked[2],linked[3]};
        var legalGroupBasis=GroupBasis(linked[0]);
        var disabledGroup=GroupEdit(legalGroupBasis,SqlServerKsExplicitGroups.GroupOperation.Order,"1",
            members.Reverse().ToArray(),session);
        Check(GroupWrite(disabledGroup).State==SqlWriteExecutionState.Rejected,"Disabled KS-3 writer admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlKsGroupCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact KS-3 registration missing.");
            tx.Commit();
        }
        // Ordinary single-main workflow: existing KS-3 -> its real correction
        // writer -> new unsigned draft -> regular quantity / Undo -> sign,
        // reopen and delete. The entire rehearsal belongs to one owned
        // rollback-only transaction and never changes the later fixtures.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void EnterInitial(ISqlWriteAdapter adapter,SqlWriteIntent intent)
            {
                var prepared=SqlWriteExecutor.Prepare(intent,adapter);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Ordinary initial-only workflow requires exact adapter admission.");
                adapter.Validate(conn,tx,intent);
            }
            var openPeer=Signature(SqlActSignatureCommand.Read(conn,tx,contract,earlierSigned),false);
            EnterInitial(openPeer,openPeer.Intent);
            _=openPeer.ApplyAndRecord(conn,tx,openPeer.Intent);

            var basis=SqlKsGroupCommand.Read(conn,tx,contract);
            Check(basis.Scope.Documents.Count==1 && basis.Scope.Acts.All(a=>!a.Signed),
                "Expected one ordinary main agreement with existing unsigned peers.");
            var initialFirstKey=KsWorkspaceProjection.Build(basis.Scope.Acts).First().Key;
            var report=KsGroupReport.Calculate(basis.Scope,initialFirstKey);
            var correct=SqlKsGroupCommand.CorrectInitialOwnedSchema32(nonce,basis,initialFirstKey,
                decimal.Round(report.SinceStartNet,2)+123m,decimal.Round(report.YearNet,2)+123m,
                Guid.NewGuid(),session);
            EnterInitial(correct,correct.Intent);
            _=correct.ApplyAndRecord(conn,tx,correct.Intent);

            // Both native rows existed before the correction. Re-sign the earlier
            // act and sign its ordinary peer via the real signature writer.
            foreach(var historicalId in new[]{earlierSigned,peerAct})
            {
                var historicalBasis=SqlActSignatureCommand.Read(conn,tx,contract,historicalId,captureDeletion:false,
                    captureSignatureLinkedFinancial:true);
                var signPeer=Signature(historicalBasis,true);
                EnterInitial(signPeer,signPeer.Intent);
                _=signPeer.ApplyAndRecord(conn,tx,signPeer.Intent);
            }

            var createBasis=SqlActLifecycleCommand.ReadCreation(conn,tx,contract);
            // Compare actual relative order; the derived display ranks may
            // shift when a new draft appears in a natural group.
            static SqlServerActs.ActInfo NativeOrder(SqlServerActs.ActInfo a)=>
                a with { Ks3OrderGroup=null,Ks3OrderIndex=null };
            var history=createBasis.Scope.Acts.Where(a=>a.Signed).Select(NativeOrder).ToArray();
            var historicalNative=SqlActLifecycleCommand.ReadOrdinaryInitialSignedPeer(
                conn,tx,contract,createBasis.AgreementId,default);
            Check(history.Length==2 && history.Select(a=>a.Id).ToHashSet().SetEquals([earlierSigned,peerAct]) &&
                history.All(a=>a.Lines>0 && a.Total>0m) && historicalNative is not null,
                "This workflow must keep both signed historical quantities and amounts, not empty acts.");
            void HistoricalPreserved()
            {
                var remainingHistory=SqlServerKsContractScope.Read(conn,contract,32,transaction:tx,requireOverview:true)
                    .Acts.Where(a=>a.Signed).Select(NativeOrder);
                Check(remainingHistory.SequenceEqual(history) &&
                    SqlActLifecycleCommand.ReadOrdinaryInitialSignedPeer(
                        conn,tx,contract,createBasis.AgreementId,default)==historicalNative,
                    "A draft operation changed native signed history, its order or its amounts.");
            }
            var raw=SqlServerKsExplicitGroups.ReadMeta(conn,tx,SqlServerKsInitialCosts.Key(createBasis.AgreementId));
            Check(createBasis.RequiresProtectedIdentity && raw is not null &&
                createBasis.Scope.Storage?.Initial==raw && createBasis.Scope.InitialCosts is { StartNet:123m,YearNet:123m } &&
                SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,contract,default),
                "Ordinary creation did not see the existing first KS-3 correction.");
            var newDraft=Create(createBasis,session);
            EnterInitial(newDraft,newDraft.Intent);
            var createdReceipt=newDraft.ApplyAndRecordCreation(conn,tx,newDraft.Intent);
            var draftId=newDraft.ReadReceiptCreatedId(conn,tx,default,createdReceipt.GeneratedIdentity);
            var initialCreated=SqlServerKsContractScope.Read(conn,contract,32,transaction:tx,requireOverview:true);
            Check(initialCreated.Acts.Single(a=>a.Id==draftId) is { Signed:false,Lines:0,Total:0m } &&
                initialCreated.Storage==createBasis.Scope.Storage,"Expected the exact empty draft with unchanged initial costs.");
            HistoricalPreserved();

            var initialQty=SqlActQuantityCommand.Read(conn,tx,contract,draftId,positions,fullFormulaScope:true,
                tryOrdinaryInitialOnly:true);
            var row=initialQty.Rows.Single();
            var remaining=Convert.ToDecimal(row.Limit.Value)-initialQty.ClosedElsewhere(row.PositionId);
            Check(remaining>=0.1m && row.Quantity.Value is null &&
                initialQty.OtherLines.Single(l=>l.ActId==earlierSigned).Quantity.MatchesNative(3d) &&
                initialQty.OtherLines.Single(l=>l.ActId==peerAct).Quantity.MatchesNative(2.5d) &&
                initialQty.ClosedElsewhere(row.PositionId)>=5.5m &&
                initialQty.Header.OrdinaryInitialSignedPeer==historicalNative,
                "The draft must be editable and include the actual signed historical quantity in the remaining balance.");
            var plain=new SqlActQuantityCommand.Original(initialQty.Header,[row],initialQty.OtherLines);
            var set=Quantity(plain,0.1m,session);
            EnterInitial(set,set.Intent);
            var applied=set.ApplyAndRecord(conn,tx,set.Intent);
            Check(applied.Changes.Single(c=>c.Target==row.Target).After.MatchesNative(0.1d),
                "The draft's ordinary quantity was not updated.");
            HistoricalPreserved();
            var initialUndo=set.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,applied),Guid.NewGuid());
            EnterInitial(initialUndo,initialUndo.Intent);
            Check(initialUndo.ApplyAndRecord(conn,tx,initialUndo.Intent).Changes.Single(c=>c.Target==row.Target).After.Value is null,
                "Undo must restore the original absent line, not a persisted zero.");
            HistoricalPreserved();
            var initialRedo=Quantity(plain,0.1m,session);
            EnterInitial(initialRedo,initialRedo.Intent);
            _=initialRedo.ApplyAndRecord(conn,tx,initialRedo.Intent);

            foreach(var desiredSignature in new[] {true,false})
            {
                var signBasis=SqlActSignatureCommand.Read(conn,tx,contract,draftId,captureDeletion:false,
                    captureSignatureLinkedFinancial:true);
                var signCommand=Signature(signBasis,desiredSignature);
                EnterInitial(signCommand,signCommand.Intent);
                _=signCommand.ApplyAndRecord(conn,tx,signCommand.Intent);
            }
            var actStudy=SqlServerActs.ActsOfVersion(conn,contract,tx,32).Single(a=>a.Id==draftId);
            var details=SqlServerActs.ReadDetails(conn,draftId,transaction:tx,rehearsalSchema:32);
            var sheet=SqlServerActs.ActSheet(conn,draftId,contract,transaction:tx);
            var deleteBasis=SqlActLifecycleCommand.CaptureLinkedDeletionEvidence(
                conn,tx,contract,draftId,actStudy,details,sheet,default);
            var remove=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,deleteBasis,Guid.NewGuid(),session);
            EnterInitial(remove,remove.Intent);
            _=remove.ApplyAndRecordDeletion(conn,tx,remove.Intent);
            var after=SqlServerKsContractScope.Read(conn,contract,32,transaction:tx,requireOverview:true);
            Check(SqlServerKsContractScope.MatchesGroupWrite(createBasis.Scope,after) &&
                after.Storage?.Initial==raw,"Creation/edit/deletion must preserve exact initial storage and existing peers.");
            HistoricalPreserved();
            tx.Rollback();
        }
        Pass("s1_schema32_act_ordinary_initial_cost_create_edit_undo_sign_delete");
        // Real two-owner rehearsal with different legal and annex numbers.
        // Sign the historic MAIN through the same command, not by seeding its bit.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void EnterDop(ISqlWriteAdapter adapter,SqlWriteIntent intent)
            {
                var prepared=SqlWriteExecutor.Prepare(intent,adapter);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Linked initial-only workflow requires exact adapter admission.");
                adapter.Validate(conn,tx,intent);
            }
            // Fixture-only setup belongs to an admitted, unrecorded operation.
            // Recapture the real reopen after setup; no seed operation is journaled.
            var seedDop=Signature(SqlActSignatureCommand.Read(conn,tx,linked[1],linked[4],
                captureDeletion:false),false);
            EnterDop(seedDop,seedDop.Intent);
            using(var normal=new SqlCommand("""
                UPDATE dbo.contracts SET smr_mode=N'sum',form=N'' WHERE id IN (@main,@dop);
                UPDATE dbo.acts SET smr_by_system=0 WHERE contract_id IN (@main,@dop);
                """,conn,tx))
            {
                normal.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
                normal.Parameters.Add("@dop",SqlDbType.BigInt).Value=linked[1];
                normal.ExecuteNonQuery();
            }
            void SignDop(long doc,long id,bool desired,bool initial)
            {
                var command=Signature(SqlActSignatureCommand.Read(conn,tx,doc,id,captureDeletion:false,
                    captureSignatureLinkedFinancial:initial),desired);
                EnterDop(command,command.Intent);
                _=command.ApplyAndRecord(conn,tx,command.Intent);
            }
            SignDop(linked[1],linked[4],false,initial:false);
            var baselineDop=SqlKsGroupCommand.Read(conn,tx,linked[1]);
            var firstDop=KsWorkspaceProjection.Build(baselineDop.Scope.Acts).First().Key;
            var priorDop=KsGroupReport.Calculate(baselineDop.Scope,firstDop);
            var correctDop=SqlKsGroupCommand.CorrectInitialOwnedSchema32(nonce,baselineDop,firstDop,
                decimal.Round(priorDop.SinceStartNet,2)+127m,decimal.Round(priorDop.YearNet,2)+127m,
                Guid.NewGuid(),session);
            EnterDop(correctDop,correctDop.Intent);
            _=correctDop.ApplyAndRecord(conn,tx,correctDop.Intent);
            SignDop(linked[0],linked[2],true,initial:true);

            var dopBasis=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(dopBasis.LegalNativeGraph is not null && dopBasis.RequiresProtectedIdentity &&
                dopBasis.Scope.Documents.Count==2 && dopBasis.Scope.Acts.Single(a=>a.Signed) is { Lines:>0 } dopHistoricMain &&
                dopHistoricMain.ContractId==linked[0] && dopHistoricMain.Id==linked[2] &&
                dopBasis.Scope.AgreementNumber!=dopBasis.Scope.Documents.Single(d=>d.Id==linked[1]).Number &&
                SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,linked[1],default),
                "Expected one real signed MAIN history, two owners and distinct legal/annex numbers.");
            var initialDopSigned=SqlActLifecycleCommand.ReadOrdinaryInitialSignedPeer(
                conn,tx,linked[1],dopBasis.AgreementId,default,linked[0]);
            // Native peer notes stream beyond the scalar mutation budget.
            // A stale exact review still cannot silently downgrade its proof.
            var exactSignDopBasis=SqlActSignatureCommand.Read(conn,tx,linked[1],linked[3],
                captureDeletion:false,captureSignatureLinkedFinancial:true);
            Check(exactSignDopBasis.LegalNativeGraph is not null,
                "The pre-drift DOP review must carry exact peer evidence.");
            var exactSignDop=Signature(exactSignDopBasis,true);
            tx.Save("s1_dop_signature_compat");
            EnterDop(exactSignDop,exactSignDop.Intent);
            using(var oversizedPeer=new SqlCommand("""
                UPDATE dbo.acts SET note=REPLICATE(CONVERT(nvarchar(max),N'Ж'),@chars)
                WHERE id=@main;
                """,conn,tx))
            {
                oversizedPeer.Parameters.Add("@chars",SqlDbType.Int).Value=SqlWriteBinaryCodec.MaxTextLength+1;
                oversizedPeer.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[2];
                Check(SqlDmlCount.Execute(oversizedPeer)==1,"Expected a native-only oversized MAIN peer note.");
            }
            Check(SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,linked[1],default),
                "A long peer note must not suppress the supported DOP lifecycle.");
            var exactRefusedDop=false;
            try { _=exactSignDop.ApplyAndRecord(conn,tx,exactSignDop.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Связанные суммы КС-3 изменились после просмотра акта.")
            { exactRefusedDop=true; }
            Check(exactRefusedDop,"An already reviewed exact DOP signature silently downgraded after peer drift.");
            var broadDopBasis=SqlActSignatureCommand.Read(conn,tx,linked[1],linked[3],
                captureDeletion:false,captureSignatureLinkedFinancial:true);
            Check(broadDopBasis.SignatureLegalScope is not null && broadDopBasis.LegalNativeGraph is not null,
                "The broader pre-existing linked signature proof must survive out-of-scope peer evidence.");
            var broadDopSignature=Signature(broadDopBasis,true);
            EnterDop(broadDopSignature,broadDopSignature.Intent);
            _=broadDopSignature.ApplyAndRecord(conn,tx,broadDopSignature.Intent);
            Check(SqlServerActs.ActsOfVersion(conn,linked[1],tx,32).Single(a=>a.Id==linked[3]).Signed,
                "Fresh broader linked review did not sign the actual DOP act.");
            tx.Rollback("s1_dop_signature_compat");

            var dopOpeningKey=SqlServerKsContractScope.OpeningKey(
                dopBasis.Scope.Documents.Single(d=>d.Id==linked[0]).ObjectId,dopBasis.Scope.AgreementNumber);
            var createDop=Create(dopBasis,session);
            EnterDop(createDop,createDop.Intent);
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,dopOpeningKey,"");
            Check(SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,linked[1],default),
                "An empty historical opening marker must retain legacy creation admission.");
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,dopOpeningKey,null);

            (bool Journaled,bool Mutated) DopCheckpoints()
            {
                using var observed=new SqlCommand("""
                    SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@op) THEN 1 ELSE 0 END),
                        CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.acts WHERE id=@mainAct AND note=N'changed MAIN peer after journal') THEN 1 ELSE 0 END);
                    """,conn,tx);
                observed.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=createDop.Intent.OperationId;
                observed.Parameters.Add("@mainAct",SqlDbType.BigInt).Value=linked[2];
                using var reader=observed.ExecuteReader();
                Check(reader.Read(),"DOP fault checkpoint query produced no result.");
                return (reader.GetBoolean(0),reader.GetBoolean(1));
            }
            void RefuseDop(string error,bool postJournal)
            {
                var refused=false;
                try { _=createDop.ApplyAndRecordCreation(conn,tx,createDop.Intent); }
                catch(SqlWriteDependencyException ex) when(ex.Message==error) { refused=true; }
                Check(refused && DopCheckpoints()==(postJournal,postJournal),
                    "DOP fault must reach the exact dependency refusal and expected journal checkpoint.");
            }
            tx.Save("s1_dop_native_owner_drift");
            EnterDop(createDop,createDop.Intent);
            using(var ownerDrift=new SqlCommand("UPDATE dbo.contracts SET vat_rate=vat_rate+0.0000001 WHERE id=@main;",conn,tx))
            {
                ownerDrift.Parameters.Add("@main",SqlDbType.BigInt).Value=linked[0];
                Check(SqlDmlCount.Execute(ownerDrift)==1,"Expected native MAIN VAT drift without a display-level change.");
            }
            RefuseDop("Состав КС изменился после выбора периода.",postJournal:false);
            tx.Rollback("s1_dop_native_owner_drift");

            // Only the rollback-only fault disarms exactly the generated acts guard,
            // after real admission. The fault has to mutate a MAIN peer after the
            // operation INSERT; rollback restores the original guard before success.
            string ActsGuardName()
            {
                using var id=new SqlCommand("SELECT OBJECT_ID(N'dbo.acts');",conn,tx);
                return SqlWriteProtocolSchema.TriggerName(SqlInteger.RequireInt32(id.ExecuteScalar()));
            }
            var actsGuard=ActsGuardName();
            bool ActsGuardEnabled()
            {
                using var checkGuard=new SqlCommand("""
                    SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM sys.triggers
                        WHERE name=@name AND parent_id=OBJECT_ID(N'dbo.acts') AND is_disabled=0) THEN 1 ELSE 0 END);
                    """,conn,tx);
                checkGuard.Parameters.Add("@name",SqlDbType.NVarChar,128).Value=actsGuard;
                return checkGuard.ExecuteScalar() is true;
            }
            Check(ActsGuardEnabled(),"The exact business guard must be enabled before the deliberate journal fault.");
            tx.Save("s1_dop_terminal_peer_drift");
            EnterDop(createDop,createDop.Intent);
            using(var disable=new SqlCommand($"DISABLE TRIGGER dbo.[{actsGuard}] ON dbo.acts;",conn,tx))
                disable.ExecuteNonQuery();
            Check(!ActsGuardEnabled(),"The rollback-only fault did not disarm the exact acts guard.");
            using(var faultDop=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_dop_create_peer ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{createDop.Intent.OperationId:D}')
                        UPDATE dbo.acts SET note=N'changed MAIN peer after journal' WHERE id={linked[2]};
                END;
                """,conn,tx))
                faultDop.ExecuteNonQuery();
            RefuseDop("Изменились точные владельцы или подписанные КС приложения.",postJournal:true);
            tx.Rollback("s1_dop_terminal_peer_drift");
            Check(ActsGuardEnabled() && DopCheckpoints()==(false,false),
                "Rollback must restore the exact guard and clear the provisional journal and peer mutation.");
            EnterDop(createDop,createDop.Intent);
            var receiptDop=createDop.ApplyAndRecordCreation(conn,tx,createDop.Intent);
            var draftDop=createDop.ReadReceiptCreatedId(conn,tx,default,receiptDop.GeneratedIdentity);
            SignDop(linked[1],linked[4],true,initial:true);
            string? NativeDop(long except=0)=>SqlActLifecycleCommand.ReadOrdinaryInitialSignedPeer(
                conn,tx,linked[1],dopBasis.AgreementId,default,linked[0],except);
            var bothBefore=NativeDop(draftDop);
            Check(bothBefore is not null && bothBefore!=initialDopSigned,
                "MAIN-only and two-owner signed histories must have different evidence.");

            var graphDop=SqlActQuantityCommand.Read(conn,tx,linked[1],draftDop,[linked[5]],
                fullFormulaScope:true,tryOrdinaryInitialOnly:true);
            var rowDop=graphDop.Rows.Single();
            var plainDop=new SqlActQuantityCommand.Original(graphDop.Header,[rowDop],graphDop.OtherLines);
            var editDop=Quantity(plainDop,0.1m,session);
            EnterDop(editDop,editDop.Intent);
            var editAckDop=editDop.ApplyAndRecord(conn,tx,editDop.Intent);
            Check(editAckDop.Changes.Single(c=>c.Target==rowDop.Target).After.MatchesNative(0.1d),
                "Linked ordinary quantity did not reach its own confirmed target.");
            var undoDop=editDop.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,editAckDop),Guid.NewGuid());
            EnterDop(undoDop,undoDop.Intent);
            Check(undoDop.ApplyAndRecord(conn,tx,undoDop.Intent).Changes.Single(c=>c.Target==rowDop.Target).After.Value is null,
                "Linked quantity Undo must restore an absent line, not zero.");
            var redoDop=Quantity(plainDop,0.1m,session);
            EnterDop(redoDop,redoDop.Intent);
            _=redoDop.ApplyAndRecord(conn,tx,redoDop.Intent);
            SignDop(linked[1],draftDop,true,initial:true);
            SignDop(linked[1],draftDop,false,initial:true);
            var selectedDop=SqlServerActs.ActsOfVersion(conn,linked[1],tx,32).Single(a=>a.Id==draftDop);
            var detailsDop=SqlServerActs.ReadDetails(conn,draftDop,transaction:tx,rehearsalSchema:32);
            var sheetDop=SqlServerActs.ActSheet(conn,draftDop,linked[1],transaction:tx);
            var deleteDopBasis=SqlActLifecycleCommand.CaptureLinkedDeletionEvidence(
                conn,tx,linked[1],draftDop,selectedDop,detailsDop,sheetDop,default);
            var deleteDop=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,deleteDopBasis,Guid.NewGuid(),session);
            EnterDop(deleteDop,deleteDop.Intent);
            _=deleteDop.ApplyAndRecordDeletion(conn,tx,deleteDop.Intent);
            var afterDop=SqlServerKsContractScope.Read(conn,linked[1],32,transaction:tx,requireOverview:true);
            Check(afterDop.Acts.All(a=>a.Id!=draftDop) && afterDop.Storage==dopBasis.Scope.Storage &&
                afterDop.Documents.SequenceEqual(dopBasis.Scope.Documents) && NativeDop(draftDop)==bothBefore,
                "Linked ordinary lifecycle changed owner or native historical financial evidence.");
            tx.Rollback();
        }
        Pass("s1_schema32_act_linked_ordinary_initial_cost_create_edit_undo_sign_delete");
        // Initial net correction uses the same canonical cumulative report.
        // Explicitly reopen the fixture's earlier signed act, correct, reset
        // and restore its signature before exercising grouping.
        var linkedEarlier=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],linked[4])),false);
        Check(SqlWriteReceipt.IsConfirmed(session,linkedEarlier.Intent,ExecuteSignature(linkedEarlier)),
            "Linked initial correction fixture could not reopen.");
        var initialBasis=GroupBasis(linked[0]);
        var firstKey=GmcSmeta.Core.Domain.KsWorkspaceProjection.Build(initialBasis.Scope.Acts).First().Key;
        var initialReport=GmcSmeta.Core.Domain.KsGroupReport.Calculate(initialBasis.Scope,firstKey);
        var initialStart=decimal.Round(initialReport.SinceStartNet,2);
        var initialYear=decimal.Round(initialReport.YearNet,2);
        var initialEdit=SqlKsGroupCommand.CorrectInitialOwnedSchema32(nonce,initialBasis,firstKey,
            initialStart+123m,initialYear+123m,Guid.NewGuid(),session);
        var initialAck=GroupApplied(initialEdit);
        var correctedBasis=GroupBasis(linked[0]);
        Check(initialEdit.MatchesReadback(session,initialAck,correctedBasis) &&
            !initialEdit.MatchesReadback(peer,initialAck,correctedBasis) &&
            !initialEdit.MatchesReadback(session,initialAck,initialBasis) &&
            !initialEdit.MatchesReadback(session,initialAck,correctedBasis with { Epoch=Guid.NewGuid() }),
            "KS-3 initial readback accepted wrong owner, original values or epoch.");
        var correctedReport=GmcSmeta.Core.Domain.KsGroupReport.Calculate(correctedBasis.Scope,firstKey);
        Check(correctedBasis.Scope.InitialCosts is { StartNet:123m,YearNet:123m } &&
            decimal.Round(correctedReport.SinceStartNet,2)==initialStart+123m &&
            decimal.Round(correctedReport.YearNet,2)==initialYear+123m &&
            correctedReport.PeriodGross==initialReport.PeriodGross,"Initial correction changed the period.");
        var openingSignBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4]));
        Check(openingSignBasis is { SignatureLegalScope.Storage: not null, DeletionLinesDigest: null },
            "An exact linked signing basis must not also admit deletion.");
        var openingSign=Signature(openingSignBasis,true);
        var openingInitialKey=SqlServerKsInitialCosts.Key(openingSignBasis.Header.Identity.AgreementId);
        using(var openingConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var openingTx=openingConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(openingConn,openingTx,nonce);
            var prepared=SqlWriteExecutor.Prepare(openingSign.Intent,openingSign);
            var prior=SqlWritePreparation.Read(openingConn,openingTx,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Linked signature fault requires exact admission.");
            var key=openingInitialKey.Replace("'","''",StringComparison.Ordinal);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_linked_signature_metadata ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{key}';
                END;
                """,openingConn,openingTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=openingSign.ApplyAndRecord(openingConn,openingTx,openingSign.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="После подписи изменился связанный финансовый состав КС-3.")
            { refused=true; }
            finally { openingTx.Rollback(); }
            Check(refused,"Linked signature accepted byte-different initial net after its journal.");
        }
        var openingAck=ExecuteSignature(openingSign);
        var openingLegal=openingSignBasis.SignatureLegalScope!;
        var openingDraft=openingLegal.Acts.Single(a=>a.Id==linked[4]);
        Check(SqlWriteReceipt.IsConfirmed(session,openingSign.Intent,openingAck) &&
            MatchesActReceipt(openingSign,openingSign.Intent,openingAck,linked[1],linked[4]) &&
            SqlServerKsContractScope.MatchesGroupWrite(
                SqlActSignatureCommand.ProjectLinkedSignature(openingLegal,linked[4],true,openingDraft.DiscountPercent),
                GroupBasis(linked[1]).Scope),"Linked signature changed reviewed opening or peer totals.");
        var openingUnsign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],linked[4])),false);
        var openingUnsignAck=ExecuteSignature(openingUnsign);
        Check(SqlWriteReceipt.IsConfirmed(session,openingUnsign.Intent,openingUnsignAck) &&
            MatchesActReceipt(openingUnsign,openingUnsign.Intent,openingUnsignAck,linked[1],linked[4]) &&
            SqlServerKsContractScope.MatchesGroupWrite(openingLegal,GroupBasis(linked[1]).Scope),
            "Reopening an inherited-rate linked act failed to restore the previous legal projection.");
        Pass("s1_schema32_act_signature_linked_initial_net_and_terminal_journal_fault");
        GroupApplied(SqlKsGroupCommand.CorrectInitialOwnedSchema32(nonce,correctedBasis,firstKey,
            initialStart,initialYear,Guid.NewGuid(),session));
        var resetInitialBasis=GroupBasis(linked[0]);
        Check(resetInitialBasis.Initial is null &&
            !initialEdit.MatchesReadback(session,initialAck,resetInitialBasis),
            "Initial net correction did not reset or stale receipt passed readback.");
        var linkedResign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],linked[4])),true);
        Check(SqlWriteReceipt.IsConfirmed(session,linkedResign.Intent,ExecuteSignature(linkedResign)),
            "Linked earlier signature not restored.");
        Pass("s1_schema32_ks_group_initial_net_canonical_period_and_reset");
        var staleLegalGroup=GroupEdit(legalGroupBasis,SqlServerKsExplicitGroups.GroupOperation.Order,"1",
            members.Reverse().ToArray(),peer);
        var groupPeer=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],
            SqlActChargeField.Pnr)),15m,peer);
        var groupPeerAck=Applied(groupPeer);
        Check(staleLegalGroup.PrepareScope(staleLegalGroup.Intent).ConflictsWith(groupPeer.PrepareScope(groupPeer.Intent)) &&
            !staleLegalGroup.PrepareScope(staleLegalGroup.Intent).ConflictsWith(delayedCharge.PrepareScope(delayedCharge.Intent)) &&
            GroupWrite(staleLegalGroup).State==SqlWriteExecutionState.Rejected,"Stale KS-3 confirmation overwrote a peer.");
        Applied(groupPeer.CreateInverse(peer,groupPeerAck,Guid.NewGuid()));
        var orderOriginal=GroupBasis(linked[0]);
        var orderGroup=GroupEdit(orderOriginal,SqlServerKsExplicitGroups.GroupOperation.Order,"1",
            members.Reverse().ToArray(),session);
        using(var groupConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var groupTx=groupConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(groupConn,groupTx,nonce);
            var prepared=SqlWriteExecutor.Prepare(orderGroup.Intent,orderGroup);
            var prior=SqlWritePreparation.Read(groupConn,groupTx,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Group order fault requires exact admission.");
            var key=SqlServerKsExplicitGroups.OrderKey(orderOriginal.AgreementId);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_ks_group_order_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{key}';
                END;
                """,groupConn,groupTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=orderGroup.ApplyAndRecord(groupConn,groupTx,orderGroup.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Запись КС-3 не совпала с подтверждённым изменением.")
            { refused=true; }
            finally { groupTx.Rollback(); }
            Check(refused,"Group order accepted changed raw order after its journal.");
        }
        Check(SqlServerKsContractScope.MatchesGroupWrite(orderOriginal.Scope,GroupBasis(linked[0]).Scope),
            "Rejected journal-trigger group order changed the legal scope.");
        var orderAck=GroupApplied(orderGroup);
        Check(!orderAck.AlreadyRecorded,"Rejected group order left a committed receipt.");
        var orderedBasis=GroupBasis(linked[0]);
        Check(orderGroup.MatchesReadback(session,orderAck,orderedBasis) &&
            GroupWrite(orderGroup).AlreadyRecorded &&
            GmcSmeta.Core.Domain.KsWorkspaceProjection.Build(orderedBasis.Scope.Acts)
                .Single(g=>g.Key=="1").Acts.Select(a=>a.Id).SequenceEqual(members.Reverse()),
            "KS-3 order or replay mismatch.");
        // A natural KS-3 may have order metadata without explicit membership.
        var orderOnlyCreate=Create(Creation(linked[0]),session);
        var orderOnlyAck=Lifecycle(orderOnlyCreate);
        Check(SqlWriteReceipt.IsConfirmed(session,orderOnlyCreate.Intent,orderOnlyAck),"Ordered draft fixture creation failed.");
        var orderOnlyId=Await(orderOnlyCreate.ReadConfirmedCreatedIdAsync(cs,session,orderOnlyAck));
        var orderedIds=members.Reverse().Append(orderOnlyId).ToArray();
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Order,"1",orderedIds,session));
        var orderOnlyBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],orderOnlyId));
        Check(orderOnlyBasis.Header.Identity.ExplicitGroup is null && orderOnlyBasis.LegalScope is not null,
            "Natural ordered draft lacked exact deletion scope.");
        var orderOnlyDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,orderOnlyBasis,Guid.NewGuid(),session);
        var orderOnlyResult=Lifecycle(orderOnlyDelete);
        var orderOnlyAfter=GroupBasis(linked[0]);
        Check(SqlWriteReceipt.IsConfirmed(session,orderOnlyDelete.Intent,orderOnlyResult) &&
            orderOnlyResult.Receipt!.Changes.Count==2 &&
            orderOnlyAfter.Ledger==orderedBasis.Ledger &&
            SqlServerKsExplicitGroups.ParseOrder(orderOnlyAfter.Order)["1"].SequenceEqual(members.Reverse()) &&
            orderOnlyAfter.Scope.Acts.All(a=>a.Id!=orderOnlyId),
            "Order-only deletion rewrote the explicit ledger or left a deleted member.");
        var deductionsGroup=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Deductions,"1",members,
            session,deductions:new(1m,2m));
        var deductionAck=GroupApplied(deductionsGroup);
        var deductionBasis=GroupBasis(linked[0]);
        Check(deductionsGroup.MatchesReadback(session,deductionAck,deductionBasis) &&
            deductionBasis.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="1").Deductions==
            new GmcSmeta.Core.Domain.Ks3Deductions(1m,2m),"KS-3 deductions not saved.");
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Deductions,"1",members,
            session,deductions:new(0m,0m)));
        var renamed=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Reassign,"3",members,
            session,from:"1",rename:true,date:today);
        GroupApplied(renamed);
        var groupAfter=GroupBasis(linked[0]);
        Check(groupAfter.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="3").Members.Select(m=>m.ActId).ToHashSet().SetEquals(members) &&
            groupAfter.Scope.Acts.Single(a=>a.Id==linked[2]).Number=="1.1" &&
            groupAfter.Scope.Acts.Single(a=>a.Id==linked[3]).Number=="1.2","KS-3 rename changed native KS-2 numbers.");
        var dissolveGroup=GroupEdit(groupAfter,SqlServerKsExplicitGroups.GroupOperation.Dissolve,"3",members,session);
        var staleDissolveGroup=GroupEdit(groupAfter,SqlServerKsExplicitGroups.GroupOperation.Dissolve,"3",members,peer);
        var dissolveGroupAck=GroupApplied(dissolveGroup);
        var dissolvedGroupBasis=GroupBasis(linked[0]);
        Check(dissolveGroup.MatchesReadback(session,dissolveGroupAck,dissolvedGroupBasis) &&
            dissolvedGroupBasis.Scope.ExplicitGroups.Groups.Length==0 &&
            dissolvedGroupBasis.Order==groupAfter.Order && dissolvedGroupBasis.Initial==groupAfter.Initial &&
            groupAfter.Scope.Acts.OrderBy(a=>a.Id).Select(a=>(a.Id,a.ContractId,a.Number,a.Date,a.Total,a.Signed))
                .SequenceEqual(dissolvedGroupBasis.Scope.Acts.OrderBy(a=>a.Id)
                    .Select(a=>(a.Id,a.ContractId,a.Number,a.Date,a.Total,a.Signed))) &&
            GroupWrite(dissolveGroup).AlreadyRecorded &&
            GroupWrite(staleDissolveGroup).State==SqlWriteExecutionState.Rejected,
            "KS-3 dissolve lost native acts, accepted stale input or failed exact receipt/readback.");
        // The last dissolved ledger and stored order are not a financial
        // override. Ordinary cell writes must become available again.
        var reopenedCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[0],linked[2],SqlActChargeField.Pnr)),16m,session);
        var reopenedAck=Applied(reopenedCharge);
        Applied(reopenedCharge.CreateInverse(session,reopenedAck,Guid.NewGuid()));
        var beforeMergeCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[0],linked[2],SqlActChargeField.Pnr)),17m,session);
        var beforeMergeQty=Quantity(LinkedBasis(true),3m,session);
        var merged=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Merge,"4",members,session);
        GroupApplied(merged);
        Check(Execute(beforeMergeCharge).State==SqlWriteExecutionState.Rejected &&
            SqlWriteExecutor.Execute(cs,beforeMergeQty.Intent,beforeMergeQty).State==SqlWriteExecutionState.Rejected,
            "Stale pre-group edits admitted.");
        var groupedMain=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],SqlActChargeField.Pnr));
        var groupedAnnex=Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Pnr));
        Check(groupedMain.Identity.ExplicitGroup=="4" && groupedAnnex.Identity.GroupFingerprint==groupedMain.Identity.GroupFingerprint,
            "Group membership evidence missing.");
        var groupedMainWrite=Make(groupedMain,13m,session);
        var groupedAnnexWrite=Make(groupedAnnex,24m,peer);
        Check(!groupedMainWrite.PrepareScope(groupedMainWrite.Intent).ConflictsWith(
            groupedAnnexWrite.PrepareScope(groupedAnnexWrite.Intent)),"Grouped independent edits unnecessarily serialize.");
        var groupedPair=Await(Task.WhenAll(Task.Run(()=>Applied(groupedMainWrite)),Task.Run(()=>Applied(groupedAnnexWrite))));
        Applied(groupedMainWrite.CreateInverse(session,groupedPair[0],Guid.NewGuid()));
        Check(Equals(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Pnr)).Value.Value,24d),"Grouped inverse overwrote the peer.");
        Applied(groupedAnnexWrite.CreateInverse(peer,groupedPair[1],Guid.NewGuid()));
        var groupedQtyBefore=LinkedBasis(true);
        var groupedQty=Quantity(groupedQtyBefore,3m,session);
        var groupedQtyAck=SqlWriteExecutor.Execute(cs,groupedQty.Intent,groupedQty);
        Check(SqlWriteReceipt.IsConfirmed(session,groupedQty.Intent,groupedQtyAck) &&
            Equals(LinkedBasis(true).Rows.Single().Quantity.Value,3d),"Grouped quantity write failed.");
        var groupedQtyUndo=groupedQty.CreateInverse(session,groupedQtyAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,groupedQtyUndo.Intent,
            SqlWriteExecutor.Execute(cs,groupedQtyUndo.Intent,groupedQtyUndo)) &&
            LinkedBasis(true).Rows.SequenceEqual(groupedQtyBefore.Rows),"Grouped quantity inverse failed.");
        var groupedSignBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2]));
        Check(groupedSignBasis.SignatureLegalScope?.Storage?.Ledger is not null &&
            groupedSignBasis.DeletionLinesDigest is null,"Grouped signature must use the exact legal owner, not the delete basis.");
        var groupedSign=Signature(groupedSignBasis,true);
        Check(SqlWriteReceipt.IsConfirmed(session,groupedSign.Intent,ExecuteSignature(groupedSign)),
            "Grouped draft signature failed.");
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2],SqlActChargeField.Pnr)));
        var groupedUnsign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2])),false);
        Check(SqlWriteReceipt.IsConfirmed(session,groupedUnsign.Intent,ExecuteSignature(groupedUnsign)),
            "Grouped explicit reopening failed.");
        var pendingTransferCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),25m,peer);
        var split=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Reassign,"5",[members[1]],
            session,from:"4",date:today);
        GroupApplied(split);
        Check(Execute(pendingTransferCharge).State==SqlWriteExecutionState.Rejected,
            "Delayed charge followed an act to a changed KS-3 group.");
        var splitScope=GroupBasis(linked[0]).Scope;
        Check(splitScope.ExplicitGroups.Groups.Single(g=>g.Number=="4").Members.Single().ActId==members[0] &&
            splitScope.ExplicitGroups.Groups.Single(g=>g.Number=="5").Members.Single().ActId==members[1],
            "KS-3 transfer did not retain the source member.");
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Reassign,"4",[members[1]],
            session,from:"5"));
        // Create with existing explicit groups, then attach the new act and
        // remove it atomically, including the saved intra-group order.
        var groupCreate=Create(Creation(linked[0]),session);
        var groupCreateAck=Lifecycle(groupCreate);
        Check(SqlWriteReceipt.IsConfirmed(session,groupCreate.Intent,groupCreateAck),"Creation with explicit groups failed.");
        var groupCreatedId=Await(groupCreate.ReadConfirmedCreatedIdAsync(cs,session,groupCreateAck));
        var groupCreatedBasis=GroupBasis(linked[0]);
        var createdMember=groupCreatedBasis.Scope.Acts.Single(a=>a.Id==groupCreatedId);
        Check(createdMember.ExplicitKs3Group is null && groupCreatedBasis.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="4")
            .Members.Select(m=>m.ActId).ToHashSet().SetEquals(members),"New act joined a saved group implicitly.");
        var createdMemberKey=GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(createdMember);
        GroupApplied(GroupEdit(groupCreatedBasis,SqlServerKsExplicitGroups.GroupOperation.Reassign,"4",[groupCreatedId],
            session,from:createdMemberKey));
        var groupedMembers=members.Append(groupCreatedId).ToArray();
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Order,"4",
            groupedMembers,session));
        var groupNewQty=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,
            linked[0],groupCreatedId,[mainRoot])),1m,session);
        Check(SqlWriteReceipt.IsConfirmed(session,groupNewQty.Intent,
            SqlWriteExecutor.Execute(cs,groupNewQty.Intent,groupNewQty)),"Grouped new act quantity failed.");
        // Capture deletion by its pre-existing strict route, not via the
        // new explicit-group signature-only legal original.
        SqlActSignatureCommand.Original GroupedDeletionBasis()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(
            cs,nonce,(conn,tx,ct)=>SqlActSignatureCommand.Read(conn,tx,linked[0],groupCreatedId,ct),default));
        var staleGroupDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            GroupedDeletionBasis(),Guid.NewGuid(),session);
        var peerGroupEdit=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],
            SqlActChargeField.Pnr)),27m,peer);
        var peerGroupEditAck=Applied(peerGroupEdit);
        Check(Lifecycle(staleGroupDelete).State==SqlWriteExecutionState.Rejected,
            "Grouped deletion ignored changed peer financial evidence.");
        Applied(peerGroupEdit.CreateInverse(peer,peerGroupEditAck,Guid.NewGuid()));
        var groupDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            GroupedDeletionBasis(),Guid.NewGuid(),session);
        var groupDeleteAck=Lifecycle(groupDelete);
        Check(MatchesActReceipt(groupDelete,groupDelete.Intent,groupDeleteAck,linked[0],groupCreatedId),
            "Grouped deletion receipt mismatch.");
        var groupDeleted=GroupBasis(linked[0]);
        Check(SqlWriteReceipt.IsConfirmed(session,groupDelete.Intent,groupDeleteAck) && Lifecycle(groupDelete).AlreadyRecorded &&
            groupDeleteAck.Receipt!.Changes.Count==3 &&
            groupDeleted.Scope.Acts.All(a=>a.Id!=groupCreatedId) &&
            groupDeleted.Scope.ExplicitGroups.Groups.Single(g=>g.Number=="4").Members.Select(m=>m.ActId).ToHashSet().SetEquals(members) &&
            SqlServerKsExplicitGroups.ParseOrder(groupDeleted.Order)["4"].SequenceEqual(members) &&
            LinkedBasis(true).ClosedElsewhere(mainRoot)==0m,"Grouped delete did not atomically restore quantities/membership/order.");
        Pass("s1_schema32_grouped_acts_charge_quantity_history_signature_creation_atomic_member_delete");
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Dissolve,"4",members,session));
        Check(GroupBasis(linked[0]).Scope.ExplicitGroups.Groups.Length==0,"Merge/transfer cleanup failed.");
        try
        {
            _=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Reassign,"9",[linked[4]],
                session,from:"0",rename:true,date:today);
            throw new Exception("Signed group mutation planned.");
        }
        catch(InvalidOperationException) { }
        SqlActPropertiesCommand.Original PropertiesBasis()=>Await(
            SqlActPropertiesCommand.CaptureOwnedSchema32Async(cs,nonce,linked[0],linked[2]));
        SqlServerActs.ActDraftEdit Draft(SqlActPropertiesCommand.Original basis)
        {
            var n=basis.Native; var h=n.Identity;
            // Financial values passed by the UI are deliberately not written.
            return new(h.ActNumber,h.Date,h.From,h.To,0m,0m,0m,false,n.DsNo,n.DsDate,n.DsExtra);
        }
        SqlActPropertiesCommand Props(SqlActPropertiesCommand.Original basis,SqlServerActs.ActDraftEdit edit)=>
            SqlActPropertiesCommand.CreateOwnedSchema32(nonce,basis,edit,Guid.NewGuid(),session);
        SqlWriteExecutionResult PropsWrite(SqlActPropertiesCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        var propsOriginal=PropertiesBasis();
        var disabledProps=Props(propsOriginal,Draft(propsOriginal) with { DsExtra="S-01 properties" });
        Check(PropsWrite(disabledProps).State==SqlWriteExecutionState.Rejected,"Disabled properties writer admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActPropertiesCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact properties registration missing.");
            tx.Commit();
        }
        var props=Props(propsOriginal,Draft(propsOriginal) with { DsExtra="S-01 properties" });
        var staleProps=Props(propsOriginal,Draft(propsOriginal) with { DsExtra="peer stale" });
        var propsPeerCharge=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[0],linked[2],SqlActChargeField.Pnr)),28m,peer);
        var propsPeerAck=Applied(propsPeerCharge);
        var unrelatedPropsPeer=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),29m,peer);
        Check(!props.PrepareScope(props.Intent).ConflictsWith(unrelatedPropsPeer.PrepareScope(unrelatedPropsPeer.Intent)),
            "DS text change locked the peer document.");
        var propsBeforeFault=PropertiesBasis();
        RefuseLifecycleAuditCollateral(props,props.Intent,
            "UPDATE a SET transport_amount=ISNULL(a.transport_amount,0)+1 FROM dbo.acts a JOIN inserted i ON i.entity_id=a.id WHERE i.entity=N'act' AND i.action=N'edit'",
            "Изменились точные финансовые суммы при сохранении реквизитов КС-2.");
        var propsAfterFault=PropertiesBasis();
        Check(propsAfterFault.Native==propsBeforeFault.Native &&
            SqlServerKsContractScope.MatchesGroupWrite(propsBeforeFault.Scope,propsAfterFault.Scope),
            "Rejected property edit changed the legal scope.");
        using(var propsConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var propsTx=propsConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(propsConn,propsTx,nonce);
            var prepared=SqlWriteExecutor.Prepare(props.Intent,props);
            var prior=SqlWritePreparation.Read(propsConn,propsTx,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Properties journal fault requires exact admission.");
            var actId=linked[2].ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_act_properties_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.acts SET ds_extra=ds_extra+N' ' WHERE id={actId};
                END;
                """,propsConn,propsTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=props.ApplyAndRecord(propsConn,propsTx,props.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Свойства или финансовые поля не совпали с подтверждённой операцией." ||
                ex.Message=="Точные реквизиты КС-2 не подтверждены.")
            { refused=true; }
            finally { propsTx.Rollback(); }
            Check(refused,"Properties accepted changed native DS text after its journal.");
        }
        Check(PropertiesBasis().Native==propsBeforeFault.Native,"Journal fault leaked the property edit.");
        var propsAck=PropsWrite(props);
        Check(MatchesActReceipt(props,props.Intent,propsAck,linked[0],linked[2]),"Properties receipt mismatch.");
        Check(SqlWriteReceipt.IsConfirmed(session,props.Intent,propsAck) && PropsWrite(props).AlreadyRecorded &&
            PropertiesBasis().Native.DsExtra=="S-01 properties" &&
            GroupBasis(linked[0]).Scope.Acts.Single(a=>a.Id==linked[2]).Pnr==28m &&
            PropsWrite(staleProps).State==SqlWriteExecutionState.Rejected,"Properties overwrote a charge or admitted stale DS text.");
        var propsUndo=props.CreateInverse(session,propsAck,Guid.NewGuid());
        var propsUndoAck=PropsWrite(propsUndo);
        Check(SqlWriteReceipt.IsConfirmed(session,propsUndo.Intent,propsUndoAck) &&
            PropertiesBasis().Native.DsExtra==propsOriginal.Native.DsExtra &&
            GroupBasis(linked[0]).Scope.Acts.Single(a=>a.Id==linked[2]).Pnr==28m,
            "Properties inverse overwrote peer charge or failed.");
        var propsRedo=propsUndo.CreateInverse(session,propsUndoAck,Guid.NewGuid());
        var propsRedoAck=PropsWrite(propsRedo);
        Check(SqlWriteReceipt.IsConfirmed(session,propsRedo.Intent,propsRedoAck) &&
            PropertiesBasis().Native.DsExtra=="S-01 properties","Properties redo failed.");
        var propsRestore=propsRedo.CreateInverse(session,propsRedoAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,propsRestore.Intent,PropsWrite(propsRestore)),"Properties restore failed.");
        Applied(propsPeerCharge.CreateInverse(peer,propsPeerAck,Guid.NewGuid()));
        var periodBasis=PropertiesBasis();
        var periodEdit=Props(periodBasis,Draft(periodBasis) with { PeriodFrom=periodBasis.Native.Identity.From.AddDays(-1) });
        var periodPeerAck=Applied(unrelatedPropsPeer);
        Check(PropsWrite(periodEdit).State==SqlWriteExecutionState.Rejected &&
            PropertiesBasis().Native.Identity.From==periodBasis.Native.Identity.From,
            "Structural property confirmation ignored changed group totals.");
        Applied(unrelatedPropsPeer.CreateInverse(peer,periodPeerAck,Guid.NewGuid()));
        var freshPeriod=PropertiesBasis();
        var periodChange=Props(freshPeriod,Draft(freshPeriod) with { PeriodFrom=freshPeriod.Native.Identity.From.AddDays(-1) });
        Check(SqlWriteReceipt.IsConfirmed(session,periodChange.Intent,PropsWrite(periodChange)) &&
            PropertiesBasis().Native.Identity.From==freshPeriod.Native.Identity.From.AddDays(-1),
            "Native period edit not confirmed.");
        var periodRestoreBasis=PropertiesBasis();
        var periodRestore=Props(periodRestoreBasis,Draft(periodRestoreBasis) with { PeriodFrom=freshPeriod.Native.Identity.From });
        Check(SqlWriteReceipt.IsConfirmed(session,periodRestore.Intent,PropsWrite(periodRestore)),"Period restore failed.");
        var moveBasis=PropertiesBasis();
        var moveProps=Props(moveBasis,Draft(moveBasis) with { Number="7.1",
            GroupTransfer=new SqlServerActs.Ks3Transfer("1","7",true,today) });
        var movePropsAck=PropsWrite(moveProps);
        var movedProps=PropertiesBasis();
        Check(SqlWriteReceipt.IsConfirmed(session,moveProps.Intent,movePropsAck) &&
            movedProps.Native.Identity.ActNumber=="7.1" && movedProps.Native.Identity.ExplicitGroup=="7" &&
            movePropsAck.Receipt!.Changes.Any(ch=>ch.Target.Field=="ks3_explicit"),
            "Combined native properties/group move not atomic.");
        var moveBack=Props(movedProps,Draft(movedProps) with { Number=propsOriginal.Native.Identity.ActNumber,
            GroupTransfer=new SqlServerActs.Ks3Transfer("7","1",false) });
        Check(SqlWriteReceipt.IsConfirmed(session,moveBack.Intent,PropsWrite(moveBack)),"Combined move restore failed.");
        GroupApplied(GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Dissolve,"1",members,session));
        // Rollback-owned rehearsal of the existing legacy properties dialog
        // on a manual total + gross-adjusted draft. Never commit its setup.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void Enter(SqlActPropertiesCommand command)
            {
                var ready=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,ready.ExecutionScope,ready.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Adjusted properties rehearsal requires exact admission.");
            }
            Enter(Props(propsOriginal,Draft(propsOriginal) with { DsExtra="adjustment setup" }));
            const long gross=137;
            const long adjustedManual=1500;
            using(var setup=new SqlCommand("""
                UPDATE dbo.acts SET gross_adjustment_cents=@gross,manual_total_cents=@manual,discount_override=1
                WHERE id=@act AND contract_id=@contract AND signed=0;
                """,conn,tx))
            {
                setup.Parameters.Add("@gross",SqlDbType.BigInt).Value=gross;
                setup.Parameters.Add("@manual",SqlDbType.BigInt).Value=adjustedManual;
                setup.Parameters.Add("@act",SqlDbType.BigInt).Value=linked[2];
                setup.Parameters.Add("@contract",SqlDbType.BigInt).Value=linked[0];
                setup.ExecuteNonQuery();
            }
            var displayedAdjusted=SqlServerActs.ActsOfVersion(conn,linked[0],tx,32).Single(a=>a.Id==linked[2]);
            SqlActPropertiesCommand.Native ReadAdjusted()=>
                SqlActPropertiesCommand.ReadNative(conn,tx,linked[0],linked[2],displayedAct:displayedAdjusted);
            var originalAdjusted=ReadAdjusted();
            Check(originalAdjusted.Adjusted is not null && originalAdjusted.Identity.GrossAdjustmentCents==gross &&
                originalAdjusted.Identity.ManualTotalCents==adjustedManual,"Adjusted original was not captured exactly.");
            var basis=propsOriginal with { Native=originalAdjusted };
            var editAdjusted=Props(basis,Draft(basis) with { DsExtra="Реквизиты без смены итога" });
            Enter(editAdjusted);
            var adjReceipt=editAdjusted.ApplyAndRecord(conn,tx,editAdjusted.Intent);
            var afterAdjusted=ReadAdjusted();
            Check(afterAdjusted==originalAdjusted with { DsExtra="Реквизиты без смены итога" },
                "Adjusted requisites changed the financial basis.");
            var undoAdjusted=editAdjusted.CreateInverse(session,
                new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,adjReceipt),Guid.NewGuid());
            Enter(undoAdjusted);
            _=undoAdjusted.ApplyAndRecord(conn,tx,undoAdjusted.Intent);
            Check(ReadAdjusted()==originalAdjusted,"Adjusted requisites Undo changed the financial basis.");
            var fault=Props(basis,Draft(basis) with { DsExtra="must roll back" });
            Enter(fault);
            using(var trigger=new SqlCommand("""
                CREATE TRIGGER dbo.s1_fixture_adjusted_properties_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.acts SET note=N'changed after journal' WHERE id=
                """+linked[2].ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx))
                trigger.ExecuteNonQuery();
            var rejected=false;
            try { _=fault.ApplyAndRecord(conn,tx,fault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Изменились точные финансовые суммы при сохранении реквизитов КС-2.")
            { rejected=true; }
            Check(rejected,"Adjusted properties published a receipt despite a changed protected header.");
            tx.Rollback();
        }
        var delayedPropsBasis=PropertiesBasis();
        var delayedProps=Props(delayedPropsBasis,Draft(delayedPropsBasis) with { DsExtra="delayed properties" });
        Pass("s1_schema32_act_properties_preserve_peer_charges_stale_header_combined_group_move");
        var groupDelayed=GroupEdit(GroupBasis(linked[0]),SqlServerKsExplicitGroups.GroupOperation.Order,"1",members,session);
        SqlActAdjustmentCommand.Original AdjustmentBasis()=>Await(
            SqlActAdjustmentCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3]));
        SqlActAdjustmentCommand Adjustment(SqlActAdjustmentCommand.Original basis,string mode,decimal? value)=>
            SqlActAdjustmentCommand.Discount(nonce,basis,mode,value,Guid.NewGuid(),session);
        SqlWriteExecutionResult Adjust(SqlActAdjustmentCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        var adjustOriginal=AdjustmentBasis();
        var disabledAdjust=Adjustment(adjustOriginal,"percent",10m);
        Check(Adjust(disabledAdjust).State==SqlWriteExecutionState.Rejected,"Disabled adjustment admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActAdjustmentCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact adjustment registration missing.");
            tx.Commit();
        }
        var staleAdjust=Adjustment(adjustOriginal,"percent",10m);
        var adjustPeer=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Pnr)),31m,peer);
        var adjustPeerAck=Applied(adjustPeer);
        Check(Adjust(staleAdjust).State==SqlWriteExecutionState.Rejected,"Stale discount overwrote peer evidence.");
        Applied(adjustPeer.CreateInverse(peer,adjustPeerAck,Guid.NewGuid()));
        var adjust=Adjustment(AdjustmentBasis(),"percent",10m);
        var adjustAck=Adjust(adjust);
        Check(MatchesActReceipt(adjust,adjust.Intent,adjustAck,linked[1],linked[3]),"Discount receipt mismatch.");
        Check(SqlWriteReceipt.IsConfirmed(session,adjust.Intent,adjustAck) && Adjust(adjust).AlreadyRecorded &&
            AdjustmentBasis().Values is { Override:true,Percent:10d,Cents:-1 },"Discount receipt or readback failed.");
        // A new native header must carry the actual financial originals.
        var adjustedPnr=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),33m,session);
        var adjustedPnrAck=Applied(adjustedPnr);
        Check(AdjustmentBasis().Values.Percent==10d,"Charge changed individual discount.");
        Applied(adjustedPnr.CreateInverse(session,adjustedPnrAck,Guid.NewGuid()));
        var discountedQtyBasis=LinkedBasis(false);
        var discountedQty=Quantity(discountedQtyBasis,2m,session);
        var discountedQtyAck=LinkedApply(discountedQty);
        LinkedApply(discountedQty.CreateInverse(session,discountedQtyAck,Guid.NewGuid()));
        Check(LinkedBasis(false).Rows.SequenceEqual(discountedQtyBasis.Rows) &&
            AdjustmentBasis().Values.Percent==10d,"Discounted quantity inverse failed.");

        SqlContractDiscountCommand.Original ContractRateBasis()=>Await(
            SqlContractDiscountCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1]));
        SqlContractDiscountCommand ContractRate(SqlContractDiscountCommand.Original basis,decimal rate)=>
            SqlContractDiscountCommand.CreateOwnedSchema32(nonce,basis,rate,Guid.NewGuid(),session);
        SqlWriteExecutionResult RateWrite(SqlContractDiscountCommand command)=>SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult RateApplied(SqlContractDiscountCommand command)
        {
            var result=RateWrite(command);
            Check(SqlWriteReceipt.IsConfirmed(session,command.Intent,result),"Contract rate failed: "+result.ErrorType);
            return result;
        }
        var rateOriginal=ContractRateBasis();
        var rateDisabled=ContractRate(rateOriginal,7m);
        Check(RateWrite(rateDisabled).State==SqlWriteExecutionState.Rejected,"Disabled contract rate admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlContractDiscountCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact contract discount registration missing.");
            tx.Commit();
        }
        var staleRate=ContractRate(rateOriginal,7m);
        var rateScope=staleRate.PrepareScope(staleRate.Intent);
        Check(rateScope.ConflictsWith(annexEdit.PrepareScope(annexEdit.Intent)) &&
            !rateScope.ConflictsWith(mainEdit.PrepareScope(mainEdit.Intent)),
            "Contract discount must fence its own acts without blocking unrelated main-act charges.");
        var ratePeer=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),34m,peer);
        var ratePeerAck=Applied(ratePeer);
        Check(RateWrite(staleRate).State==SqlWriteExecutionState.Rejected,"Stale contract discount admitted.");
        Applied(ratePeer.CreateInverse(peer,ratePeerAck,Guid.NewGuid()));
        var ownRate=ContractRate(ContractRateBasis(),7m);
        RateApplied(ownRate);
        Check(RateWrite(ownRate).AlreadyRecorded && ContractRateBasis().Rate==7d &&
            AdjustmentBasis().Values.Percent==10d &&
            ContractRateBasis().Acts.Single(a=>a.Id==linked[4])==rateOriginal.Acts.Single(a=>a.Id==linked[4]),
            "Contract rate changed protected acts.");
        var manual=Adjustment(AdjustmentBasis(),"total",123.45m);
        Check(SqlWriteReceipt.IsConfirmed(session,manual.Intent,Adjust(manual)) &&
            AdjustmentBasis().Values.Cents==12345 &&
            GroupBasis(linked[1]).Scope.Acts.Single(a=>a.Id==linked[3]).Total==123.45m,"Manual total not canonical.");
        RateApplied(ContractRate(ContractRateBasis(),8m));
        Check(AdjustmentBasis().Values.Cents==12345,"Contract rate changed manual total.");
        var reset=Adjustment(AdjustmentBasis(),"contract",null);
        Check(SqlWriteReceipt.IsConfirmed(session,reset.Intent,Adjust(reset)) &&
            AdjustmentBasis().Values is { Override:false,Cents:-1,Percent:8d,ContractRate:8d },
            "Discount did not inherit current contract rate.");
        var inheritedDelayed=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),35m,peer);
        var propagated=ContractRate(ContractRateBasis(),9m);
        var propagatedAck=RateApplied(propagated);
        Check(propagatedAck.Receipt!.Changes.Count==2 && AdjustmentBasis().Values.Percent==9d &&
            Execute(inheritedDelayed).State==SqlWriteExecutionState.Rejected,"Inherited draft rate was not atomic.");
        SqlSchema32AdjustmentRollbackChecks.Verify(cs,nonce,linked[1],linked[3],session);
        SqlSchema32AdjustmentRollbackChecks.Verify(cs,nonce,linked[1],linked[3],session);
        var noOpBasis=ContractRateBasis();
        var noOpRate=ContractRate(noOpBasis,9m);
        var noOpAck=RateApplied(noOpRate);
        var noOpAfter=ContractRateBasis();
        Check(noOpAck.Receipt!.Changes.Count==1 && RateWrite(noOpRate).AlreadyRecorded &&
            noOpAfter.Rate==noOpBasis.Rate && noOpAfter.Acts.SequenceEqual(noOpBasis.Acts) &&
            noOpAfter.FinancialDigest==noOpBasis.FinancialDigest,
            "Same-rate confirmation must preserve protected acts and all canonical totals.");
        var inheritedCreation=Create(Creation(linked[1]),session);
        var inheritedCreationAck=Lifecycle(inheritedCreation);
        Check(SqlWriteReceipt.IsConfirmed(session,inheritedCreation.Intent,inheritedCreationAck),
            "Creation with inherited discount failed.");
        var inheritedCreatedId=Await(inheritedCreation.ReadConfirmedCreatedIdAsync(cs,session,inheritedCreationAck));
        var inheritedCreated=ContractRateBasis().Acts.Single(a=>a.Id==inheritedCreatedId);
        Check(inheritedCreated.Inherits && inheritedCreated.Rate==9d,"New KS did not inherit current rate.");
        var inheritedDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,
            Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],inheritedCreatedId)),
            Guid.NewGuid(),session);
        Check(SqlWriteReceipt.IsConfirmed(session,inheritedDelete.Intent,Lifecycle(inheritedDelete)),
            "Inherited act cleanup failed.");
        var earlierBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4]));
        var reopenedRate=Signature(earlierBasis,false);
        var reopenedRateAck=ExecuteSignature(reopenedRate);
        Check(SqlWriteReceipt.IsConfirmed(session,reopenedRate.Intent,reopenedRateAck) &&
            reopenedRateAck.Receipt!.Changes.Any(c=>c.Target.Field=="discount_percent") &&
            ContractRateBasis().Acts.Single(a=>a.Id==linked[4]).Rate==9d,
            "Unsign did not include inherited discount in the receipt.");
        RateApplied(ContractRate(ContractRateBasis(),(decimal)rateOriginal.Rate));
        var restoreSignedRate=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],linked[4])),true);
        Check(SqlWriteReceipt.IsConfirmed(session,restoreSignedRate.Intent,ExecuteSignature(restoreSignedRate)) &&
            AdjustmentBasis().Values==adjustOriginal.Values,"Rate or signed fixture restoration failed.");
        var sectionBasis=Await(SqlActAdjustmentCommand.CaptureSectionsAsync(cs,nonce,linked[1],linked[3]));
        var sectionId=sectionBasis.Sections.Systems.First().Id;
        var sectionAmounts=new GmcSmeta.Core.Domain.KsActAllocation.SectionAmounts(
            new Dictionary<long,decimal>{{sectionId,1m}},new Dictionary<long,decimal>{{sectionId,1m}});
        var staleSection=SqlActAdjustmentCommand.Sections(nonce,sectionBasis,sectionAmounts,Guid.NewGuid(),session);
        var sectionPeer=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),32m,peer);
        var sectionPeerAck=Applied(sectionPeer);
        Check(Adjust(staleSection).State==SqlWriteExecutionState.Rejected &&
            AdjustmentBasis().Values.Json==sectionBasis.Basis.Values.Json,
            "Stale section confirmation admitted.");
        Applied(sectionPeer.CreateInverse(peer,sectionPeerAck,Guid.NewGuid()));
        var freshSectionBasis=Await(SqlActAdjustmentCommand.CaptureSectionsAsync(cs,nonce,linked[1],linked[3]));
        var sectionEdit=SqlActAdjustmentCommand.Sections(nonce,freshSectionBasis,sectionAmounts,Guid.NewGuid(),session);
        var sectionAck=Adjust(sectionEdit);
        Check(MatchesActReceipt(sectionEdit,sectionEdit.Intent,sectionAck,linked[1],linked[3]),"Section receipt mismatch.");
        Check(SqlWriteReceipt.IsConfirmed(session,sectionEdit.Intent,sectionAck) &&
            AdjustmentBasis().Values is { Smr:1d,Transport:1d,BySystem:true } &&
            Adjust(sectionEdit).AlreadyRecorded,"Section allocation not atomic.");
        var sectionReadback=Await(SqlActAdjustmentCommand.CaptureSectionsAsync(cs,nonce,linked[1],linked[3]));
        Check(sectionReadback.Sections.Current.Smr.GetValueOrDefault(sectionId)==1m &&
            sectionReadback.Sections.Current.Transport.GetValueOrDefault(sectionId)==1m,
            "Persisted section allocation did not match the canonical preview.");
        try
        {
            _=SqlActAdjustmentCommand.Sections(nonce,sectionReadback,
                new GmcSmeta.Core.Domain.KsActAllocation.SectionAmounts(
                    new Dictionary<long,decimal>{{sectionId,1_000_000m}},new Dictionary<long,decimal>()),
                Guid.NewGuid(),session);
            throw new InvalidOperationException("Section overrun admitted.");
        }
        catch(ArgumentException) { }
        var allocatedQtyBasis=LinkedBasis(false);
        var allocatedQty=Quantity(allocatedQtyBasis,2m,session);
        var allocatedQtyAck=LinkedApply(allocatedQty);
        LinkedApply(allocatedQty.CreateInverse(session,allocatedQtyAck,Guid.NewGuid()));
        var allocatedPnr=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],linked[3],SqlActChargeField.Pnr)),36m,session);
        var allocatedPnrAck=Applied(allocatedPnr);
        Applied(allocatedPnr.CreateInverse(session,allocatedPnrAck,Guid.NewGuid()));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Smr)));
        Refuse(()=>Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3],SqlActChargeField.Transport)));
        Check(AdjustmentBasis().Values.Json==sectionReadback.Basis.Values.Json,
            "Ordinary quantity or PNR edited manual section allocation.");
        var allocatedSign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3])),true);
        Check(SqlWriteReceipt.IsConfirmed(session,allocatedSign.Intent,ExecuteSignature(allocatedSign)),
            "Allocated act could not be signed.");
        var allocatedUnsign=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[3])),false);
        Check(SqlWriteReceipt.IsConfirmed(session,allocatedUnsign.Intent,ExecuteSignature(allocatedUnsign)),
            "Allocated act could not be reopened.");
        // A real sign -> unsign -> edit -> re-sign sequence on the same
        // owned SQL form. The dedicated setup and all writes roll back.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void Enter(SqlWriteIntent intent,ISqlWriteAdapter adapter)
            {
                var prepared=SqlWriteExecutor.Prepare(intent,adapter);
                var state=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State;
                Check(state==SqlWriteJournalState.NotRecorded,"Special signature rehearsal requires exact admission.");
            }

            // The owned rollback setup needs the same protected-table guard
            // as its subsequent rehearsal writes, not a bypass or trigger change.
            var setup=Signature(SqlActSignatureCommand.Read(conn,tx,linked[1],linked[3]),true);
            Enter(setup.Intent,setup);
            var custom="qa_sign_"+Guid.NewGuid().ToString("N")[..16];
            const long gross=137;
            using(var tag=new SqlCommand("""
                INSERT dbo.tags([key],name,rules,note) VALUES(@key,@key,N'{"round_rows":true}',N'');
                UPDATE dbo.contracts SET form=@key WHERE id=@contract;
                UPDATE dbo.acts SET gross_adjustment_cents=@gross WHERE id=@act AND contract_id=@contract;
                """,conn,tx))
            {
                tag.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=custom;
                tag.Parameters.Add("@contract",SqlDbType.BigInt).Value=linked[1];
                tag.Parameters.Add("@act",SqlDbType.BigInt).Value=linked[3];
                tag.Parameters.Add("@gross",SqlDbType.BigInt).Value=gross;
                tag.ExecuteNonQuery();
            }
            SqlActSignatureCommand.Original Special()=>SqlActSignatureCommand.Read(conn,tx,linked[1],linked[3]);
            SqlActSignatureCommand.Original ToggleSpecial(bool signed)
            {
                var before=Special();
                var cmd=Signature(before,signed);
                Enter(cmd.Intent,cmd);
                cmd.Validate(conn,tx,cmd.Intent);
                var ack=cmd.Apply(conn,tx,cmd.Intent);
                var after=Special();
                Check(after.Header.Identity.Signed==signed && after.GrossAdjustmentCents==gross &&
                    after.Header.Identity.SpecialForm==before.Header.Identity.SpecialForm &&
                    after.NativeLinesDigest==before.NativeLinesDigest &&
                    ack.Changes.Any(c=>c.Target.Field=="signed" && c.After.Equals(SqlWriteValue.From(signed))),
                    "Adjusted special signature failed exact form, native gross, lines or receipt.");
                return after;
            }

            var signedSpecial=ToggleSpecial(true);
            Check(signedSpecial.Header.Identity.SpecialForm is { Rules:"{\"round_rows\":true}" },
                "Adjusted special fixture lost exact rules.");
            var reopened=ToggleSpecial(false);
            var details=SqlServerActs.ReadDetails(conn,linked[3],transaction:tx,rehearsalSchema:32);
            var info=SqlServerActs.ActsOfVersion(conn,linked[1],tx,32).Single(a=>a.Id==linked[3]);
            var sheet=SqlServerActs.ActSheet(conn,linked[3],linked[1],transaction:tx);
            var basis=SqlActAdjustmentCommand.FromProjection(conn,tx,linked[1],linked[3],info,details,sheet);
            var editSpecial=Adjustment(basis,"percent",10.25m);
            Enter(editSpecial.Intent,editSpecial);
            editSpecial.Validate(conn,tx,editSpecial.Intent);
            _=editSpecial.Apply(conn,tx,editSpecial.Intent);
            var resigned=ToggleSpecial(true);
            Check(resigned.Header.Identity.Discount==10.25d &&
                resigned.Header.Identity.SpecialForm==reopened.Header.Identity.SpecialForm &&
                resigned.NativeLinesDigest==reopened.NativeLinesDigest,
                "Legal edit and re-sign lost the special gross or edited discount.");

            // Exercise the same deletion original captured by the editor,
            // including the nonzero native adjustment and exact special tag.
            Refuse(()=>SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,resigned));
            var deletionBasis=SqlActLifecycleCommand.CaptureDeletionEvidence(conn,tx,ToggleSpecial(false));
            var specialDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,deletionBasis,Guid.NewGuid(),session);
            Enter(specialDelete.Intent,specialDelete);
            specialDelete.Validate(conn,tx,specialDelete.Intent);
            var deletionReceipt=specialDelete.Apply(conn,tx,specialDelete.Intent);
            Check(deletionReceipt.Changes.Any(c=>c.Target.Field=="exists" &&
                c.After.Equals(SqlWriteValue.From(false))) &&
                !SqlServerActs.ActsOfVersion(conn,linked[1],tx,32).Any(a=>a.Id==linked[3]),
                "Reviewed special draft deletion was not proved by its native lifecycle receipt.");

            // Creation after removing the previous special act uses the same
            // real owner, exact tag, period, native ID and receipt path.
            Check(SqlActLifecycleCommand.IsCreationAdmitted(conn,tx,linked[1],default),
                "Creation capability refused a reviewed special form.");
            var specialCreation=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(specialCreation.SelectedForm is { Rules:"{\"round_rows\":true}",RowsExact:false },
                "Creation original omitted the native tag or initial rounding bit.");
            var staleCreation=Create(specialCreation,session);
            Enter(staleCreation.Intent,staleCreation);
            void ChangeCreationRules(string rules)
            {
                using var changeTag=new SqlCommand("UPDATE dbo.tags SET rules=@rules WHERE [key]=@key",conn,tx);
                changeTag.Parameters.Add("@rules",SqlDbType.NVarChar,-1).Value=rules;
                changeTag.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=custom;
                Check(SqlDmlCount.Execute(changeTag)==1,"Special creation tag drift setup failed.");
            }
            ChangeCreationRules("{\"round_rows\":false}");
            Refuse(()=>staleCreation.ApplyAndRecordCreation(conn,tx,staleCreation.Intent));
            ChangeCreationRules("{\"round_rows\":true}");
            var freshCreation=Create(SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]),session);
            Enter(freshCreation.Intent,freshCreation);
            freshCreation.Validate(conn,tx,freshCreation.Intent);
            var freshReceipt=freshCreation.ApplyAndRecordCreation(conn,tx,freshCreation.Intent);
            var freshId=freshCreation.ReadReceiptCreatedId(conn,tx,default,freshReceipt.GeneratedIdentity);
            var freshAct=SqlActSignatureCommand.Read(conn,tx,linked[1],freshId);
            Check(freshAct.Header.Identity.SpecialForm==specialCreation.SelectedForm &&
                freshAct.LineCount==0 && !freshAct.Header.Identity.Signed &&
                freshReceipt.Changes.Single().Target.Field=="act_creation",
                "Special creation did not preserve the exact form and empty draft identity.");
            var openingScope=SqlServerKsContractScope.Read(conn,linked[1],32,transaction:tx,requireOverview:true);
            var openingDoc=openingScope.Documents.Single(d=>d.Id==linked[1]);
            var openingKey=SqlServerKsContractScope.OpeningKey(openingDoc.ObjectId,openingScope.AgreementNumber);
            const string rawOpening="""{"gross_cents":123456, "through":"2026-01-31"} """;
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,openingKey,rawOpening);
            var withOpening=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(withOpening.RequiresProtectedIdentity && withOpening.Scope.Storage?.Opening==rawOpening &&
                withOpening.Scope.Opening is { Gross:1234.56m } &&
                withOpening.Scope.InitialCosts is null && withOpening.Scope.OptionalDeductionsActIds.Count==0,
                "Creation did not bind the exact imported opening from the legal owner.");
            tx.Save("with_opening");
            var openingCreate=Create(withOpening,session);
            Enter(openingCreate.Intent,openingCreate);
            var openingReceipt=openingCreate.ApplyAndRecordCreation(conn,tx,openingCreate.Intent);
            var openingActId=openingCreate.ReadReceiptCreatedId(conn,tx,default,openingReceipt.GeneratedIdentity);
            var openingAfter=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(openingAfter.Scope.Storage?.Opening==rawOpening && openingAfter.Scope.Opening==withOpening.Scope.Opening &&
                openingAfter.Scope.Acts.Single(a=>a.Id==openingActId) is { Lines:0, Total:0m },
                "Created act changed the exact imported opening or was not empty.");
            tx.Rollback("with_opening");
            tx.Save("opening_journal_fault");
            var openingFault=Create(SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]),session);
            Enter(openingFault.Intent,openingFault);
            var quotedKey=openingKey.Replace("'","''",StringComparison.Ordinal);
            using(var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_act_opening_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'{quotedKey}';
                END;
                """,conn,tx))
                trigger.ExecuteNonQuery();
            var openingRefused=false;
            try { _=openingFault.ApplyAndRecordCreation(conn,tx,openingFault.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Создание КС изменило предыдущий состав или суммы КС-3.")
            { openingRefused=true; }
            finally { tx.Rollback("opening_journal_fault"); }
            Check(openingRefused,"Creation accepted journal drift in the native opening marker.");
            var openingRestored=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(SqlServerKsContractScope.MatchesGroupWrite(withOpening.Scope,openingRestored.Scope),
                "Rejected creation changed the opening or act list.");
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,openingKey,null);
            var initialKey=SqlServerKsInitialCosts.Key(withOpening.AgreementId);
            var rawInitial=System.Text.Json.JsonSerializer.Serialize(new Ks3InitialCosts(2026,123m,100m));
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,initialKey,rawInitial);
            var withInitial=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(withInitial.RequiresProtectedIdentity && withInitial.Scope.Storage?.Initial==rawInitial &&
                withInitial.Scope.InitialCosts is { StartNet:123m,YearNet:100m } &&
                withInitial.Scope.Opening is null,"Creation did not bind the exact initial net costs.");
            tx.Save("with_initial_costs");
            var initialCreate=Create(withInitial,session);
            Enter(initialCreate.Intent,initialCreate);
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,initialKey,rawInitial+" ");
            Refuse(()=>initialCreate.ApplyAndRecordCreation(conn,tx,initialCreate.Intent));
            SqlServerKsExplicitGroups.WriteMeta(conn,tx,initialKey,rawInitial);
            var initialReceipt=initialCreate.ApplyAndRecordCreation(conn,tx,initialCreate.Intent);
            var initialActId=initialCreate.ReadReceiptCreatedId(conn,tx,default,initialReceipt.GeneratedIdentity);
            var initialAfter=SqlActLifecycleCommand.ReadCreation(conn,tx,linked[1]);
            Check(initialAfter.Scope.Storage?.Initial==rawInitial &&
                initialAfter.Scope.InitialCosts==withInitial.Scope.InitialCosts &&
                initialAfter.Scope.Acts.Single(a=>a.Id==initialActId) is { Lines:0, Total:0m },
                "Created act changed the exact initial costs or was not empty.");
            tx.Rollback("with_initial_costs");
            Enter(initialCreate.Intent,initialCreate);
            tx.Rollback();
        }
        Check(AdjustmentBasis().GrossAdjustmentCents==0 && AdjustmentBasis().Identity.Form=="",
            "Adjusted special form rehearsal escaped rollback.");
        Pass("s1_schema32_act_adjusted_special_form_unsign_edit_resign");
        var extraAct=Create(Creation(linked[1]),session);
        var extraActAck=Lifecycle(extraAct);
        Check(SqlWriteReceipt.IsConfirmed(session,extraAct.Intent,extraActAck),"Extra draft creation failed.");
        var extraActId=Await(extraAct.ReadConfirmedCreatedIdAsync(cs,session,extraActAck));
        SqlActExtraCommand.Original ExtraBasis()=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,sectionId));
        SqlActExtraCommand AddExtra(string title,Guid owner)=>SqlActExtraCommand.Add(nonce,ExtraBasis(),
            title,"шт",2m,10.5m,Guid.NewGuid(),owner);
        SqlWriteExecutionResult ExtraWrite(SqlActExtraCommand cmd)=>SqlWriteExecutor.Execute(cs,cmd.Intent,cmd);
        SqlWriteExecutionResult ExtraApplied(SqlActExtraCommand cmd)
        {
            var result=ExtraWrite(cmd);
            Check(SqlWriteReceipt.IsConfirmed(cmd.Intent.ClientSessionId,cmd.Intent,result),
                "KS extra failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        var extraDisabled=AddExtra("Disabled extra",session);
        Check(ExtraWrite(extraDisabled).State==SqlWriteExecutionState.Rejected,"Disabled extra admitted.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActExtraCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing extra adapter registration.");
            tx.Commit();
        }
        var historyIds=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT c.id,a.id,s.id,p.id FROM dbo.contracts c
                JOIN dbo.acts a ON a.contract_id=c.id AND a.number=N'1'
                JOIN dbo.systems s ON s.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=s.id AND p.out_of_kp=1
                WHERE c.name=N'S1 exact extra history';
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            Check(reader.Read(),"Missing historical native extra fixture.");
            var ids=Enumerable.Range(0,4).Select(i=>SqlInteger.ReadInt64(reader,i)).ToArray();
            Check(!reader.Read(),"Ambiguous historical native extra fixture.");
            return ids;
        },default));
        SqlActExtraCommand.Original History()=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,historyIds[0],historyIds[1],historyIds[2]));
        var beforeHistory=History();
        var historicalExtra=beforeHistory.Positions.Single(p=>p.Id==historyIds[3]);
        Check(historicalExtra.Price==Math.BitIncrement(12.5d) && historicalExtra.Name=="  S1 historical  " &&
            historicalExtra.Unit==" шт " && beforeHistory.Lines.Single().Price==Math.BitIncrement(11.25d),
            "Native extra fixture did not store exact FLOAT prices and labels.");
        var historyEdit=SqlActExtraCommand.Edit(nonce,beforeHistory,historyIds[3],"S1 edited history","шт",23.75m,
            Guid.NewGuid(),session);
        var historyAck=ExtraApplied(historyEdit);
        var afterHistory=History();
        Check(afterHistory.Positions.Single().Price==23.75d && afterHistory.Lines.Single().Price==23.75d,
            "Historical extra edit did not replace both prices.");
        var historyUndo=historyEdit.CreateInverse(session,historyAck,Guid.NewGuid());
        var historyUndoAck=ExtraApplied(historyUndo);
        Check(History().Digest==beforeHistory.Digest,"Own edit inverse lost native extra prices or labels.");
        ExtraApplied(historyUndo.CreateInverse(session,historyUndoAck,Guid.NewGuid()));
        Check(History().Digest==afterHistory.Digest,"Own redo lost the exact confirmed extra edit.");
        // Rehearse the same native extra edit/move on a real tag, without
        // widening add/delete/quantity or changing the ordinary fixture.
        foreach(var scenario in new[]{
            (Special:true,Allocated:false,Gross:0L,Staged:false,Fault:""),
            (Special:true,Allocated:false,Gross:0L,Staged:false,Fault:"ds"),
            (Special:true,Allocated:false,Gross:0L,Staged:false,Fault:"tag"),
            (Special:false,Allocated:true,Gross:0L,Staged:false,Fault:""),
            (Special:true,Allocated:true,Gross:137L,Staged:false,Fault:""),
            (Special:true,Allocated:true,Gross:137L,Staged:false,Fault:"gross"),
            (Special:true,Allocated:true,Gross:137L,Staged:false,Fault:"sections"),
            (Special:true,Allocated:true,Gross:137L,Staged:false,Fault:"manual"),
            (Special:true,Allocated:true,Gross:137L,Staged:false,Fault:"system"),
            (Special:true,Allocated:true,Gross:137L,Staged:true,Fault:""),
            (Special:true,Allocated:true,Gross:137L,Staged:true,Fault:"gross"),
            (Special:true,Allocated:true,Gross:137L,Staged:true,Fault:"sections")})
        {
            var fault=scenario.Fault;
            var setup=SqlActExtraCommand.Edit(nonce,History(),historyIds[3],"S1 special setup","шт",23.75m,
                Guid.NewGuid(),session);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            void EnterExtra(SqlActExtraCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Special extra rehearsal requires exact admission.");
            }
            EnterExtra(setup);
            var custom="qa_extra_"+Guid.NewGuid().ToString("N")[..16];
            using(var seed=new SqlCommand("""
                IF @special=1 BEGIN
                    INSERT dbo.tags([key],name,rules,note) VALUES(@key,@key,N'{"round_rows":true}',N'');
                    UPDATE dbo.contracts SET form=@key WHERE id=@doc;
                END;
                UPDATE dbo.acts SET ds_no=N'QA ',ds_date=N'',ds_extra=N'QA extra',
                    gross_adjustment_cents=@gross,
                    manual_total_cents=CASE WHEN @allocated=1 THEN 1500 ELSE -1 END,
                    discount_override=CASE WHEN @allocated=1 THEN 1 ELSE 0 END,
                    smr_by_system=@allocated,section_amounts_json=@sections
                    WHERE id=@act AND contract_id=@doc;
                INSERT dbo.positions(system_id,parent_id,name,unit,qty,price,out_of_kp,[order])
                    SELECT system_id,NULL,N'R03 special anchor',N'шт',1,1,0,[order]+1
                    FROM dbo.positions WHERE id=@pos;
                """,conn,tx))
            {
                seed.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=custom;
                seed.Parameters.Add("@special",SqlDbType.Bit).Value=scenario.Special;
                seed.Parameters.Add("@allocated",SqlDbType.Bit).Value=scenario.Allocated;
                seed.Parameters.Add("@gross",SqlDbType.BigInt).Value=scenario.Gross;
                seed.Parameters.Add("@sections",SqlDbType.NVarChar,-1).Value=scenario.Allocated?
                    System.Text.Json.JsonSerializer.Serialize(new {
                        smr=new Dictionary<long,decimal>{{historyIds[2],1m}},
                        transport=new Dictionary<long,decimal>{{historyIds[2],2m}} }):"";
                seed.Parameters.Add("@doc",SqlDbType.BigInt).Value=historyIds[0];
                seed.Parameters.Add("@act",SqlDbType.BigInt).Value=historyIds[1];
                seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=historyIds[3];
                seed.ExecuteNonQuery();
            }
            long? stageId=null;
            if(scenario.Staged)
            {
                // Use the existing linked-stage fixture shape. The extra is
                // independent, but the legal document owns a child stage.
                using var stageSeed=new SqlCommand("""
                    INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                        source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                        pnr_amount,transport_note,locked,locked_by,stage_of,stage_no)
                    SELECT object_id,N'kp',N'R03 special child stage',N'',N'',N'',22,0,0,N'',N'',2,
                        SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',id,1
                    FROM dbo.contracts WHERE id=@doc;
                    IF @@ROWCOUNT<>1 THROW 51007,'Missing special stage parent',1;
                    SELECT CONVERT(bigint,SCOPE_IDENTITY());
                    """,conn,tx);
                stageSeed.Parameters.Add("@doc",SqlDbType.BigInt).Value=historyIds[0];
                stageId=SqlInteger.RequireInt64(stageSeed.ExecuteScalar());
            }
            SqlActExtraCommand.Original SpecialExtra()=>SqlActExtraCommand.Read(conn,tx,
                historyIds[0],historyIds[1],historyIds[2],protectedEditTarget:historyIds[3],
                expectedGrossAdjustmentCents:scenario.Gross);
            Refuse(()=>SqlActExtraCommand.Read(conn,tx,historyIds[0],historyIds[1],historyIds[2]));
            var specialBefore=SpecialExtra();
            var financialBefore=specialBefore.Header.Identity;
            Check((scenario.Special?financialBefore.SpecialForm is {Rules:"{\"round_rows\":true}"} &&
                    specialBefore.SpecialRequisites?.DsNo.Equals(SqlWriteValue.From("QA "))==true:
                    financialBefore.SpecialForm is null) &&
                financialBefore.GrossAdjustmentCents==scenario.Gross &&
                financialBefore.ManualTotalCents==(scenario.Allocated?1500L:-1L) &&
                financialBefore.SmrBySystem==scenario.Allocated &&
                (financialBefore.SectionJson.Length!=0)==scenario.Allocated,
                "Special or allocated extra lost native form or financial witness.");
            if(scenario.Gross!=0)
                Refuse(()=>SqlActExtraCommand.Read(conn,tx,historyIds[0],historyIds[1],historyIds[2],
                    protectedEditTarget:historyIds[3]));
            if(scenario.Staged)
            {
                // The exact special/gross opt-in and stage boundary remain
                // distinct. A charge or quantity reader cannot inherit it.
                Refuse(()=>SqlActChargeOriginal.ReadGroup(conn,tx,historyIds[0],historyIds[1],
                    [SqlActChargeField.Pnr],requireUnstaged:true,allowExtras:true,allowSpecialForms:true,
                    expectedGrossAdjustmentCents:scenario.Gross,allowAdjustedSpecialForms:true));
                Refuse(()=>SqlActChargeOriginal.ReadGroup(conn,tx,historyIds[0],historyIds[1],
                    [SqlActChargeField.Pnr],requireUnstaged:false,allowExtras:true,allowSpecialForms:true,
                    expectedGrossAdjustmentCents:scenario.Gross));
                Refuse(()=>SqlActChargeOriginal.ReadEditable(conn,tx,historyIds[0],historyIds[1],
                    [SqlActChargeField.Pnr],expectedGrossAdjustmentCents:scenario.Gross));
                Refuse(()=>SqlActQuantityCommand.Read(conn,tx,historyIds[0],historyIds[1],
                    [historyIds[3]],fullFormulaScope:true,expectedGrossAdjustmentCents:scenario.Gross));
            }
            Refuse(()=>SqlActExtraCommand.Delete(nonce,specialBefore,historyIds[3],Guid.NewGuid(),session));
            if(scenario.Gross!=0 || scenario.Staged)
                Refuse(()=>SqlActExtraCommand.Read(conn,tx,historyIds[0],historyIds[1],historyIds[2],
                    linkedDeletionTarget:historyIds[3]));
            else if(scenario.Allocated)
            {
                var allocatedDelete=SqlActExtraCommand.Read(conn,tx,historyIds[0],historyIds[1],historyIds[2],
                    linkedDeletionTarget:historyIds[3]);
                Check(SqlActExtraCommand.Delete(nonce,allocatedDelete,historyIds[3],Guid.NewGuid(),session).IsDeletion,
                    "Exact manual allocation deletion was not admitted.");
            }
            Refuse(()=>SqlActExtraCommand.Add(nonce,specialBefore,"Forbidden add","шт",1m,1m,Guid.NewGuid(),session));
            Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,specialBefore,historyIds[3],2m,Guid.NewGuid(),session));
            var editSpecial=SqlActExtraCommand.Edit(nonce,specialBefore,historyIds[3],"S1 special edit","шт",24.5m,
                Guid.NewGuid(),session);
            EnterExtra(editSpecial);
            Check(editSpecial.RequiresTerminalEditMove &&
                (!scenario.Special || editSpecial.PrepareScope(editSpecial.Intent).TryGetMode(new(SqlWriteEntity.Tag,
                    specialBefore.Header.Identity.SpecialForm!.Id,SqlWriteScopeRole.Identity),out var tagMode) &&
                    tagMode==SqlWriteLockMode.Shared) &&
                (scenario.Gross==0 || editSpecial.Intent.Expectations.Any(e=>
                    e.Target.Field=="gross_adjustment_cents" && e.Expected.Equals(SqlWriteValue.From(scenario.Gross)))),
                "Special extra edit omitted terminal proof, tag fence or gross expectation.");
            if(fault.Length==0)
            {
                // A pre-existing independent DS write is not the extra editor's
                // operand; only transaction-local collateral changes are refused.
                using(var drift=new SqlCommand("UPDATE dbo.acts SET ds_no=N'QA peer ' WHERE id=@act",conn,tx))
                {
                    drift.Parameters.Add("@act",SqlDbType.BigInt).Value=historyIds[1];
                    drift.ExecuteNonQuery();
                }
                var current=SpecialExtra();
                var receipt=editSpecial.ApplyAndRecordEditMove(conn,tx,editSpecial.Intent);
                var edited=SpecialExtra();
                Check(edited.SpecialRequisites==current.SpecialRequisites &&
                    edited.Header.Identity.SameNative(financialBefore) &&
                    edited.Positions.Single(p=>p.Id==historyIds[3]).Price==24.5d &&
                    edited.Lines.Single(l=>l.PositionId==historyIds[3]).Price==24.5d,
                    "Special extra edit lost an independent DS or native price.");
                var inverse=editSpecial.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
                EnterExtra(inverse);
                _=inverse.ApplyAndRecordEditMove(conn,tx,inverse.Intent);
                var restored=SpecialExtra();
                Check(restored.Digest==current.Digest && restored.SpecialRequisites==current.SpecialRequisites,
                    "Special extra inverse did not restore its own exact native values.");
                var anchor=restored.Positions.Single(p=>p.Name=="R03 special anchor");
                var move=SqlActExtraCommand.Move(nonce,restored,historyIds[3],0,anchor.Id,false,Guid.NewGuid(),session);
                EnterExtra(move);
                var moveReceipt=move.ApplyAndRecordEditMove(conn,tx,move.Intent);
                var moved=SpecialExtra();
                Check(moved.Positions.Single(p=>p.Id==historyIds[3]).Order>
                    moved.Positions.Single(p=>p.Id==anchor.Id).Order &&
                    moved.SpecialRequisites==current.SpecialRequisites &&
                    moved.Header.Identity.SameNative(financialBefore),
                    "Special extra move lost exact root order, DS or financial settings.");
                var moveInverse=move.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,moveReceipt),Guid.NewGuid());
                EnterExtra(moveInverse);
                _=moveInverse.ApplyAndRecordEditMove(conn,tx,moveInverse.Intent);
                Check(SpecialExtra().Digest==current.Digest,"Special extra move inverse lost original order.");
                if(scenario.Special && !scenario.Allocated && scenario.Gross==0 && !scenario.Staged)
                {
                    SqlActExtraCommand.Original DeleteBasis()=>SqlActExtraCommand.Read(conn,tx,
                        historyIds[0],historyIds[1],historyIds[2],linkedDeletionTarget:historyIds[3]);
                    var deleteBefore=DeleteBasis();
                    var lineId=deleteBefore.Lines.Single(l=>l.PositionId==historyIds[3]).Id;
                    tx.Save("r04_special_legacy");
                    SqlServerActs.DeleteExtraLineCore(conn,tx,historyIds[1],historyIds[3],historyIds[0]);
                    var legacyDeleted=DeleteBasis();
                    tx.Rollback("r04_special_legacy");
                    foreach(var deletionRoute in new[]{"menu","zero","journal"})
                    {
                        tx.Save("r04_special_delete");
                        var basis=DeleteBasis();
                        var remove=SqlActExtraCommand.Delete(nonce,basis,historyIds[3],Guid.NewGuid(),session);
                        Refuse(()=>SqlActExtraCommand.Edit(nonce,basis,historyIds[3],"Wrong owner","шт",1m,Guid.NewGuid(),session));
                        Check(remove.PrepareScope(remove.Intent).TryGetMode(new(SqlWriteEntity.Tag,
                            basis.Header.Identity.SpecialForm!.Id,SqlWriteScopeRole.Identity),out var formMode) &&
                            formMode==SqlWriteLockMode.Shared,"Special deletion lost the tag fence.");
                        if(deletionRoute=="zero")
                        {
                            var graph=SqlActQuantityCommand.Read(conn,tx,historyIds[0],historyIds[1],
                                [anchor.Id],fullFormulaScope:true,extraTargets:[historyIds[3]]);
                            var zero=Formula(graph,session,new SqlServerActs.ActQuantityEdit(historyIds[3],0m,"",false));
                            var prepared=SqlWriteExecutor.Prepare(zero.Intent,zero);
                            Check(zero.IsStructural && zero.RequiresTerminalGraph &&
                                SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                                "Special zero requires exact terminal graph admission.");
                            _=zero.ApplyAndRecord(conn,tx,zero.Intent);
                        }
                        else
                        {
                            EnterExtra(remove);
                            if(deletionRoute=="journal")
                            {
                                using var trigger=new SqlCommand(
                                    "CREATE TRIGGER dbo.s1_fixture_special_delete_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                                    "BEGIN SET NOCOUNT ON; UPDATE dbo.acts SET ds_extra=N'corrupt' WHERE id="+
                                    historyIds[1].ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx);
                                trigger.ExecuteNonQuery();
                                var rejected=false;
                                try { _=remove.ApplyAndRecord(conn,tx,remove.Intent); }
                                catch(InvalidDataException) { rejected=true; }
                                Check(rejected,"Special deletion accepted DS collateral after journal.");
                            }
                            else
                            {
                                var removed=remove.ApplyAndRecord(conn,tx,remove.Intent);
                                Check(removed.Changes.Any(change=>change.Target.Id==lineId &&
                                    change.Target.Entity==SqlWriteEntity.ActLine && change.After.Equals(SqlWriteValue.From(false))),
                                    "Special deletion omitted native line removal from receipt.");
                            }
                        }
                        if(deletionRoute!="journal")
                        {
                            var afterDelete=DeleteBasis();
                            Check(afterDelete.Digest==legacyDeleted.Digest &&
                                afterDelete.SpecialRequisites==deleteBefore.SpecialRequisites &&
                                afterDelete.Header.Identity.SameNative(deleteBefore.Header.Identity),
                                "Special extra deletion differs from the legacy core or changed financial requisites.");
                        }
                        tx.Rollback("r04_special_delete");
                        Check(DeleteBasis().Digest==deleteBefore.Digest &&
                            DeleteBasis().SpecialRequisites==deleteBefore.SpecialRequisites,
                            "Special deletion rehearsal escaped rollback.");
                    }
                    // Adjusted special full-rest must reuse the exact same
                    // quantity/charge transaction even if its linked extra
                    // reaches zero while closing an ordinary source.
                    foreach(var rest in new[]{(Mode:"sum",BySystem:false,Manual:-1L,Metadata:false),
                        (Mode:"percent",BySystem:false,Manual:-1L,Metadata:false),(Mode:"systems",BySystem:false,Manual:-1L,Metadata:false),
                        (Mode:"sum",BySystem:true,Manual:-1L,Metadata:false),(Mode:"percent",BySystem:false,Manual:1500L,Metadata:false),
                        (Mode:"systems",BySystem:true,Manual:1500L,Metadata:false),
                        (Mode:"sum",BySystem:false,Manual:-1L,Metadata:true),
                        (Mode:"percent",BySystem:true,Manual:1500L,Metadata:true)})
                    {
                        tx.Save("r04_adjusted_rest");
                        using(var seedRest=new SqlCommand("""
                            UPDATE dbo.contracts SET smr_mode=@mode,smr_amount=12,smr_percent=10,
                                transport_amount=5,pnr_amount=7 WHERE id=@doc;
                            UPDATE dbo.acts SET gross_adjustment_cents=137,smr_by_system=@bySystem,
                                discount_override=CASE WHEN @manual>=0 THEN 1 ELSE 0 END,
                                manual_total_cents=@manual,section_amounts_json=N'' WHERE id=@act;
                            INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                                VALUES(@act,@root,0.5,N'',1,0);
                            UPDATE dbo.positions SET qty=2 WHERE id=@extra;
                            UPDATE dbo.act_lines SET qty=2,qty_formula=@formula WHERE act_id=@act AND position_id=@extra;
                            """,conn,tx))
                        {
                            seedRest.Parameters.Add("@mode",SqlDbType.NVarChar,16).Value=rest.Mode;
                            seedRest.Parameters.Add("@bySystem",SqlDbType.Bit).Value=rest.BySystem;
                            seedRest.Parameters.Add("@manual",SqlDbType.BigInt).Value=rest.Manual;
                            seedRest.Parameters.Add("@doc",SqlDbType.BigInt).Value=historyIds[0];
                            seedRest.Parameters.Add("@act",SqlDbType.BigInt).Value=historyIds[1];
                            seedRest.Parameters.Add("@root",SqlDbType.BigInt).Value=anchor.Id;
                            seedRest.Parameters.Add("@extra",SqlDbType.BigInt).Value=historyIds[3];
                            seedRest.Parameters.Add("@formula",SqlDbType.NVarChar,1024).Value=$"4-@{anchor.Id}*4";
                            seedRest.ExecuteNonQuery();
                        }
                        var restMetaKey=SqlServerKsInitialCosts.Key(deleteBefore.Header.Identity.AgreementId);
                        const string restMetaRaw="  {\"Year\":2026,\"StartNet\":101.24,\"YearNet\":1.02}  ";
                        if(rest.Metadata)
                            SqlServerKsExplicitGroups.WriteMeta(conn,tx,restMetaKey,restMetaRaw);
                        var restGraph=SqlActQuantityCommand.Read(conn,tx,historyIds[0],historyIds[1],
                            [anchor.Id],fullFormulaScope:true,extraTargets:[historyIds[3]],expectedGrossAdjustmentCents:137,
                            tryExtraFinancialMetadata:rest.Metadata);
                        Check(restGraph.AllowExtraFinancialMetadata==rest.Metadata,
                            "Full-rest metadata fixture did not capture its exact graph.");
                        var (restTotals,_)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,checked((int)historyIds[0]),default,tx,32);
                        var restActs=SqlServerActs.ActsOfVersion(conn,historyIds[0],tx,32);
                        var restCharges=rest.Metadata
                            ? SqlActChargeOriginal.ReadGroup(conn,tx,historyIds[0],historyIds[1],
                                SqlActQuantityCommand.FullRestFields(restGraph),requireUnstaged:true,allowExtras:true,
                                allowSpecialForms:true,expectedGrossAdjustmentCents:137,allowAdjustedSpecialForms:true,
                                fullRestGraph:restGraph)
                            : SqlActChargeOriginal.ReadEditable(conn,tx,historyIds[0],historyIds[1],
                                Enum.GetValues<SqlActChargeField>(),expectedGrossAdjustmentCents:137);
                        if(rest.Metadata)
                        {
                            Check(restCharges.All(c=>c.FullRestOnly),"Grouped original leaked into direct charge editor.");
                            var directRefused=false;
                            try { _=SqlActChargeCommand.CreateOwnedSchema32(nonce,restCharges[0],
                                Guid.NewGuid(),session,1m); }
                            catch(ArgumentException) { directRefused=true; }
                            Check(directRefused,"Full-rest-only original admitted by direct charge constructor.");
                        }
                        Check(restGraph.Header.Identity.SmrBySystem==rest.BySystem &&
                            restGraph.Header.Identity.DiscountOverride==(rest.Manual>=0) &&
                            restGraph.Header.Identity.ManualTotalCents==rest.Manual &&
                            restGraph.Header.Identity.SectionJson.Length==0,
                            "Full-rest fixture lost its exact allocation flags.");
                        var restBalance=SqlActQuantityCommand.CaptureFullRest(restGraph,restTotals!,restActs,restCharges);
                        var adjustedRest=SqlActQuantityCommand.CreateFullRestOwnedSchema32(nonce,restGraph,restBalance,
                            Guid.NewGuid(),session,Guid.NewGuid());
                        var restPrepared=SqlWriteExecutor.Prepare(adjustedRest.Intent,adjustedRest);
                        Check(adjustedRest.IsStructural && adjustedRest.RequiresTerminalGraph &&
                            SqlWritePreparation.Read(conn,tx,restPrepared.ExecutionScope,restPrepared.Intent,
                                admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                            "Adjusted special full-rest did not admit its exact structural graph.");
                        if(rest.BySystem || rest.Manual>=0)
                        {
                            tx.Save("r04_rest_stale_flags");
                            using(var driftRest=new SqlCommand(rest.BySystem
                                ? "UPDATE dbo.acts SET smr_by_system=0 WHERE id=@act"
                                : "UPDATE dbo.acts SET manual_total_cents=manual_total_cents+1 WHERE id=@act",conn,tx))
                            {
                                driftRest.Parameters.Add("@act",SqlDbType.BigInt).Value=historyIds[1];
                                driftRest.ExecuteNonQuery();
                            }
                            Refuse(()=>adjustedRest.ApplyAndRecord(conn,tx,adjustedRest.Intent));
                            tx.Rollback("r04_rest_stale_flags");
                        }
                        if(rest.Metadata)
                        {
                            tx.Save("r04_rest_metadata_fault");
                            using(var trigger=new SqlCommand(
                                "CREATE TRIGGER dbo.s1_fixture_rest_meta_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                                "BEGIN SET NOCOUNT ON; UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]=N'"+
                                restMetaKey.Replace("'","''")+"'; END;",conn,tx))
                                trigger.ExecuteNonQuery();
                            var rejected=false;
                            try { _=adjustedRest.ApplyAndRecord(conn,tx,adjustedRest.Intent); }
                            catch(SqlWriteDependencyException) { rejected=true; }
                            Check(rejected,"Full-rest accepted metadata mutation after journal.");
                            tx.Rollback("r04_rest_metadata_fault");
                        }
                        var restResult=adjustedRest.ApplyAndRecord(conn,tx,adjustedRest.Intent);
                        if(rest.Metadata)
                        {
                            var metaAfter=SqlActChargeOriginal.ReadGroup(conn,tx,historyIds[0],historyIds[1],
                                [SqlActChargeField.Pnr],requireUnstaged:true,allowExtras:true,allowSpecialForms:true,
                                expectedGrossAdjustmentCents:137,allowAdjustedSpecialForms:true,
                                allowExtraFinancialMetadata:true).Single();
                            Check(metaAfter.ExtraFinancialStorageDigest==restGraph.Header.ExtraFinancialStorageDigest,
                                "Full-rest changed native KS-3 metadata.");
                            // The legacy fixture's ordinary post-cascade read excludes
                            // metadata once the last extra is gone. Check it only after
                            // the real grouped receipt and metadata have been proved.
                            using var removeMarker=new SqlCommand("DELETE dbo.meta WHERE [key]=@key",conn,tx);
                            removeMarker.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=restMetaKey;
                            removeMarker.ExecuteNonQuery();
                        }
                        var restAfter=SqlActQuantityCommand.Read(conn,tx,historyIds[0],historyIds[1],
                            [anchor.Id],fullFormulaScope:true,expectedGrossAdjustmentCents:137);
                        Check(restAfter.Rows.Single().Quantity.Equals(SqlWriteValue.From(1d)) &&
                            restAfter.FixedExtras.Count==0 && restAfter.Header.Identity.SameNative(restGraph.Header.Identity) &&
                            restAfter.SpecialWork==restGraph.SpecialWork &&
                            restResult.Changes.Any(change=>change.Target.Id==historyIds[3] &&
                                change.Target.Entity==SqlWriteEntity.Position && change.Target.Field=="extra_exists" &&
                                change.After.Equals(SqlWriteValue.From(false))) &&
                            restResult.Changes.All(change=>adjustedRest.Intent.Changes.Any(expected=>
                                expected.Target==change.Target && expected.Desired.Equals(change.After))),
                            "Adjusted special full-rest lost the exact native cascade or charge receipt.");
                        tx.Rollback("r04_adjusted_rest");
                        Check(DeleteBasis().Digest==deleteBefore.Digest &&
                            DeleteBasis().SpecialRequisites==deleteBefore.SpecialRequisites,
                            "Adjusted special full-rest escaped rollback.");
                    }
                }
                if(stageId is long child)
                {
                    using var stageCheck=new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@stage AND stage_of=@doc
                            AND kind=N'kp' AND stage_rest=0 AND smr_amount=0 AND transport_amount=0 AND pnr_amount=0;
                        """,conn,tx);
                    stageCheck.Parameters.Add("@stage",SqlDbType.BigInt).Value=child;
                    stageCheck.Parameters.Add("@doc",SqlDbType.BigInt).Value=historyIds[0];
                    Check(SqlInteger.RequireInt64(stageCheck.ExecuteScalar())==1,
                        "Adjusted extra edit/move or inverse changed its independent child stage.");
                }
            }
            else
            {
                var id=fault=="tag"?specialBefore.Header.Identity.SpecialForm!.Id:historyIds[1];
                var mutation=fault switch
                {
                    "ds"=>"UPDATE dbo.acts SET ds_extra=N'changed by journal' WHERE id=",
                    "tag"=>"UPDATE dbo.tags SET rules=N'{}' WHERE id=",
                    "gross"=>"UPDATE dbo.acts SET gross_adjustment_cents=138 WHERE id=",
                    "sections"=>"UPDATE dbo.acts SET section_amounts_json=N'{}' WHERE id=",
                    "manual"=>"UPDATE dbo.acts SET manual_total_cents=1501 WHERE id=",
                    "system"=>"UPDATE dbo.acts SET smr_by_system=0 WHERE id=",
                    _=>throw new InvalidOperationException("Unknown extra financial fault.")
                };
                using var trigger=new SqlCommand(
                    "CREATE TRIGGER dbo.s1_fixture_special_extra_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                    "BEGIN SET NOCOUNT ON; "+mutation+id.ToString(System.Globalization.CultureInfo.InvariantCulture)+"; END;",conn,tx);
                trigger.ExecuteNonQuery();
                var rejected=false;
                try { _=editSpecial.ApplyAndRecordEditMove(conn,tx,editSpecial.Intent); }
                catch(InvalidDataException) { rejected=true; }
                catch(SqlWriteDependencyException) when(fault=="gross") { rejected=true; }
                Check(rejected,"Special extra journal collateral mutation accepted: "+fault);
            }
            tx.Rollback();
        }
        Check(History().Digest==afterHistory.Digest,"Special extra rehearsal escaped rollback.");
        // Reuse the historical extra and the real KS-3 storage keys. A
        // preceding independent correction is not part of this extra's Undo.
        foreach(var metaCase in new[]{(R4:false,Fault:""),(R4:true,Fault:""),
            (R4:true,Fault:"initial"),(R4:true,Fault:"deductions"),
            (R4:true,Fault:"opening"),(R4:true,Fault:"delete"),(R4:true,Fault:"insert")})
        {
            var metaOriginal=History();
            var metaOwner=metaOriginal.Header.Identity;
            using var metaConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var metaTx=metaConn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(metaConn,metaTx,nonce);
            void EnterMetaExtra(SqlActExtraCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(metaConn,metaTx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "KS-3 extra rehearsal requires exact admission.");
            }
            EnterMetaExtra(SqlActExtraCommand.Edit(nonce,metaOriginal,historyIds[3],"S1 metadata setup","шт",23.75m,
                Guid.NewGuid(),session));
            using(var metaSeed=new SqlCommand("""
                IF @r4=1 BEGIN
                    IF NOT EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=N'r4')
                        INSERT dbo.tags([key],name,rules,note) VALUES(N'r4',N'R4',N'{}',N'');
                    UPDATE dbo.contracts SET form=(SELECT [key] FROM dbo.tags WHERE [key]=N'r4') WHERE id=@doc;
                END;
                INSERT dbo.positions(system_id,parent_id,name,unit,qty,price,out_of_kp,[order])
                    SELECT system_id,NULL,N'R03 metadata anchor',N'шт',1,1,0,[order]+1
                    FROM dbo.positions WHERE id=@pos;
                """,metaConn,metaTx))
            {
                metaSeed.Parameters.Add("@r4",SqlDbType.Bit).Value=metaCase.R4;
                metaSeed.Parameters.Add("@doc",SqlDbType.BigInt).Value=historyIds[0];
                metaSeed.Parameters.Add("@pos",SqlDbType.BigInt).Value=historyIds[3];
                metaSeed.ExecuteNonQuery();
            }
            var metaInitialKey=SqlServerKsInitialCosts.Key(metaOwner.AgreementId);
            var metaDeductionsKey=SqlServerKsExplicitGroups.OptionalDeductionsKey(metaOwner.AgreementId);
            var metaOpeningKey=SqlServerKsContractScope.OpeningKey(metaOwner.ObjectId,
                (metaOwner.BaseNumber??metaOwner.DocumentNumber).Trim());
            var metaMarkers=new Dictionary<string,string?>
            {
                [metaInitialKey]="  {\"Year\":2026,\"StartNet\":101.24,\"YearNet\":1.02}  "
            };
            const string openingRaw="{\"through\":\"2026-01-01\",\"gross_cents\":12345}";
            if(metaCase.R4) metaMarkers[metaDeductionsKey]="["+historyIds[1].ToString(System.Globalization.CultureInfo.InvariantCulture)+"]";
            if(metaCase.Fault!="insert") metaMarkers[metaOpeningKey]=openingRaw;
            foreach(var pair in metaMarkers)
                SqlServerKsExplicitGroups.WriteMeta(metaConn,metaTx,pair.Key,pair.Value);
            SqlActExtraCommand.Original MetaExtra()=>SqlActExtraCommand.Read(metaConn,metaTx,
                historyIds[0],historyIds[1],historyIds[2],protectedEditTarget:historyIds[3]);
            var metaBefore=MetaExtra();
            Check(metaBefore.Header.ExtraFinancialStorageDigest==
                SqlActChargeOriginal.ExtraFinancialStorageFingerprint(metaMarkers) &&
                (!metaCase.R4 || string.Equals(metaBefore.Header.Identity.SpecialForm?.Key,"r4",StringComparison.OrdinalIgnoreCase)),
                "Extra did not capture the exact independent KS-3 storage.");
            Refuse(()=>SqlActExtraCommand.Read(metaConn,metaTx,historyIds[0],historyIds[1],historyIds[2]));
            Refuse(()=>SqlActChargeOriginal.ReadGroup(metaConn,metaTx,historyIds[0],historyIds[1],
                [SqlActChargeField.Pnr],allowExtras:true,allowSpecialForms:true));
            Refuse(()=>SqlActExtraCommand.Add(nonce,metaBefore,"Forbidden add","шт",1m,1m,Guid.NewGuid(),session));
            Refuse(()=>SqlActExtraCommand.Delete(nonce,metaBefore,historyIds[3],Guid.NewGuid(),session));
            Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,metaBefore,historyIds[3],2m,Guid.NewGuid(),session));
            var metaEdit=SqlActExtraCommand.Edit(nonce,metaBefore,historyIds[3],"S1 KS3 metadata edit","шт",24.5m,
                Guid.NewGuid(),session);
            EnterMetaExtra(metaEdit);
            Check(metaEdit.PrepareScope(metaEdit.Intent).TryGetMode(new(SqlWriteEntity.Agreement,
                metaOwner.AgreementId,SqlWriteScopeRole.Aggregate),out var metaLock) && metaLock==SqlWriteLockMode.Shared,
                "Extra lost the existing KS-3 aggregate fence.");
            if(metaCase.Fault.Length==0)
            {
                // Model a correction completed before the extra transaction's
                // real predecessor: the extra must preserve it, not rebase it.
                metaMarkers[metaInitialKey]=metaMarkers[metaInitialKey]+" ";
                SqlServerKsExplicitGroups.WriteMeta(metaConn,metaTx,metaInitialKey,metaMarkers[metaInitialKey]);
                var metaCurrent=MetaExtra();
                metaTx.Save("r03_metadata_legacy");
                Check(SqlServerActs.UpdateExtraLineCore(metaConn,metaTx,historyIds[1],historyIds[3],
                    "S1 KS3 metadata edit","шт",24.5m,historyIds[0])==historyIds[3],
                    "Legacy extra core changed the independent position ID.");
                var metaLegacy=MetaExtra();
                metaTx.Rollback("r03_metadata_legacy");
                var metaReceipt=metaEdit.ApplyAndRecordEditMove(metaConn,metaTx,metaEdit.Intent);
                var metaEdited=MetaExtra();
                Check(metaEdited.Digest==metaLegacy.Digest &&
                    metaEdited.Header.ExtraFinancialStorageDigest==metaCurrent.Header.ExtraFinancialStorageDigest,
                    "Scoped extra differs from legacy or overwrote the independent correction.");
                var metaInverse=metaEdit.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,metaReceipt),Guid.NewGuid());
                EnterMetaExtra(metaInverse);
                metaMarkers[metaOpeningKey]=openingRaw+" ";
                SqlServerKsExplicitGroups.WriteMeta(metaConn,metaTx,metaOpeningKey,metaMarkers[metaOpeningKey]);
                var metaUndoReceipt=metaInverse.ApplyAndRecordEditMove(metaConn,metaTx,metaInverse.Intent);
                var metaRestored=MetaExtra();
                var metaExpected=SqlActChargeOriginal.ExtraFinancialStorageFingerprint(metaMarkers);
                Check(metaRestored.Digest==metaCurrent.Digest && metaRestored.Header.ExtraFinancialStorageDigest==metaExpected,
                    "Extra Undo lost its own prior values or reverted a peer KS-3 correction.");
                var metaRedo=metaInverse.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,metaUndoReceipt),Guid.NewGuid());
                EnterMetaExtra(metaRedo);
                _=metaRedo.ApplyAndRecordEditMove(metaConn,metaTx,metaRedo.Intent);
                var metaRedone=MetaExtra();
                Check(metaRedone.Digest==metaEdited.Digest && metaRedone.Header.ExtraFinancialStorageDigest==metaExpected,
                    "Extra Redo changed KS-3 storage.");
                var metaAnchor=metaRedone.Positions.Single(p=>p.Name=="R03 metadata anchor");
                var metaMove=SqlActExtraCommand.Move(nonce,metaRedone,historyIds[3],0,metaAnchor.Id,false,Guid.NewGuid(),session);
                EnterMetaExtra(metaMove);
                var metaMoveReceipt=metaMove.ApplyAndRecordEditMove(metaConn,metaTx,metaMove.Intent);
                var metaMoved=MetaExtra();
                Check(metaMoved.Positions.Single(p=>p.Id==historyIds[3]).Order>
                    metaMoved.Positions.Single(p=>p.Id==metaAnchor.Id).Order &&
                    metaMoved.Header.ExtraFinancialStorageDigest==metaExpected,"Extra move changed KS-3 storage.");
                var metaMoveUndo=metaMove.CreateInverse(session,
                    new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,metaMoveReceipt),Guid.NewGuid());
                EnterMetaExtra(metaMoveUndo);
                _=metaMoveUndo.ApplyAndRecordEditMove(metaConn,metaTx,metaMoveUndo.Intent);
                Check(MetaExtra().Digest==metaRedone.Digest && MetaExtra().Header.ExtraFinancialStorageDigest==metaExpected,
                    "Extra move inverse did not preserve the exact KS-3 markers.");
            }
            else
            {
                var metaKey=metaCase.Fault=="initial"?metaInitialKey:metaCase.Fault=="deductions"?metaDeductionsKey:metaOpeningKey;
                var metaLiteral="N'"+metaKey.Replace("'","''")+"'";
                var metaMutation=metaCase.Fault switch
                {
                    "delete"=>"DELETE dbo.meta WHERE [key]="+metaLiteral,
                    "insert"=>"INSERT dbo.meta([key],[value]) VALUES("+metaLiteral+",N'"+openingRaw+"')",
                    _=>"UPDATE dbo.meta SET [value]=[value]+N' ' WHERE [key]="+metaLiteral
                };
                using var metaTrigger=new SqlCommand(
                    "CREATE TRIGGER dbo.s1_fixture_meta_extra_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                    "BEGIN SET NOCOUNT ON; "+metaMutation+"; END;",metaConn,metaTx);
                metaTrigger.ExecuteNonQuery();
                var metaRejected=false;
                try { _=metaEdit.ApplyAndRecordEditMove(metaConn,metaTx,metaEdit.Intent); }
                catch(InvalidDataException) { metaRejected=true; }
                Check(metaRejected,"Extra journal collateral KS-3 mutation accepted: "+metaCase.Fault);
            }
            metaTx.Rollback();
        }
        Check(History().Digest==afterHistory.Digest,"Extra financial storage rehearsal escaped rollback.");
        Pass("s1_schema32_act_extra_ks3_metadata_terminal_native_proof");
        Pass("s1_schema32_act_extra_special_edit_move_terminal_native_proof");
        Pass("s1_schema32_act_extra_native_float_and_padded_labels_undo_redo");
        Refuse(()=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4],sectionId)));
        var emptyExtra=ExtraBasis();
        var displayedExtraSheet=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlServerActs.ActSheet(conn,extraActId,linked[1],ct,transaction:tx),default));
        var displayedExtraBasis=Await(SqlActExtraCommand.CaptureForSheetAsync(cs,nonce,linked[1],extraActId,
            sectionId,displayedExtraSheet,emptyExtra.Header.Identity.Epoch));
        Check(displayedExtraBasis.Digest==emptyExtra.Digest,"Displayed extra original differs from native original.");
        var addExtra=SqlActExtraCommand.Add(nonce,displayedExtraBasis,"S1 extra A","шт",2m,10.5m,Guid.NewGuid(),session);
        var addStale=AddExtra("Stale extra",peer);
        var addExtraAck=ExtraApplied(addExtra);
        var extraId=Await(addExtra.ReadConfirmedCreatedIdAsync(cs,session,addExtraAck));
        Check(MatchesActReceipt(addExtra,addExtra.Intent,addExtraAck,linked[1],extraActId,createdPosition:extraId),
            "Extra creation receipt mismatch.");
        Refuse(()=>Await(SqlActExtraCommand.CaptureForSheetAsync(cs,nonce,linked[1],extraActId,sectionId,
            displayedExtraSheet,emptyExtra.Header.Identity.Epoch)));
        var extraTotal=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlServerActs.ActsOfVersion(conn,linked[1],tx,32,ct).Single(a=>a.Id==extraActId),default));
        Check(extraTotal.Materials==21m && extraTotal.Lines==1 &&
            addExtraAck.Receipt!.Changes.Any(c=>c.Target.Field=="extra_qty" && c.After.Equals(SqlWriteValue.From(2d))) &&
            addExtraAck.Receipt.Changes.Any(c=>c.Target.Field=="extra_price" && c.After.Equals(SqlWriteValue.From(10.5d))) &&
            ExtraWrite(addExtra).AlreadyRecorded &&
            ExtraWrite(addStale).State==SqlWriteExecutionState.Rejected &&
            ExtraBasis().Positions.Single(p=>p.Id==extraId).Qty==2d,
            "Extra create identity, replay or stale guard failed.");
        var secondExtra=AddExtra("S1 extra B",peer);
        var secondExtraAck=ExtraApplied(secondExtra);
        var secondExtraId=Await(secondExtra.ReadConfirmedCreatedIdAsync(cs,peer,secondExtraAck));
        var chargeWithExtra=Make(Await(SqlActChargeOriginal.CaptureOwnedSchema32Async(cs,nonce,
            linked[1],extraActId,SqlActChargeField.Pnr)),17m,session);
        var chargeWithExtraAck=Applied(chargeWithExtra);
        Applied(chargeWithExtra.CreateInverse(session,chargeWithExtraAck,Guid.NewGuid()));
        // The presence of unrelated extras must not disable ordinary KP
        // quantities. Full graphs capture fixed native extras separately.
        var extraOrdinaryBasis=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,[annexMissing]));
        var extraOrdinaryBatches=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlActQuantityCommand.ReadPlainBatches(conn,tx,linked[1],extraActId,[annexMissing],ct).ToArray(),default));
        Check(extraOrdinaryBatches.Single().Rows.SequenceEqual(extraOrdinaryBasis.Rows),
            "Ordinary UI capture blocked by unrelated extras.");
        SqlActQuantityCommand.Original ExtraGraph()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,annexRoots,fullFormulaScope:true));
        var fixedExtraGraph=ExtraGraph();
        Check(fixedExtraGraph.FixedExtras.Count==2,"Full graph omitted existing native extra lines.");
        var staleExtraGraph=Formula(fixedExtraGraph,session,new SqlServerActs.ActQuantityEdit(annexMissing,2m,"=1+1",false));
        var extraOrdinary=Quantity(extraOrdinaryBasis,1m,session);
        var extraPeerEdit=SqlActExtraCommand.Edit(nonce,ExtraBasis(),secondExtraId,"S1 extra B","шт",12.5m,Guid.NewGuid(),peer);
        Check(extraOrdinary.PrepareScope(extraOrdinary.Intent).ConflictsWith(extraPeerEdit.PrepareScope(extraPeerEdit.Intent)),
            "Extra structure fence lost against ordinary quantity write.");
        var extraPeerAck=ExtraApplied(extraPeerEdit);
        var afterExtraPeer=ExtraBasis();
        Check(SqlWriteExecutor.Execute(cs,staleExtraGraph.Intent,staleExtraGraph).State==SqlWriteExecutionState.Rejected,
            "Full graph accepted changed fixed extra evidence.");
        var extraOrdinaryAck=LinkedApply(extraOrdinary);
        Check(ExtraBasis().Lines.Single(l=>l.PositionId==annexMissing).Qty==1d &&
            ExtraBasis().Lines.Where(l=>l.PositionId!=annexMissing).SequenceEqual(afterExtraPeer.Lines) &&
            ExtraBasis().Positions.SequenceEqual(afterExtraPeer.Positions),
            "Ordinary quantity changed extra prices, quantities or structure.");
        LinkedApply(extraOrdinary.CreateInverse(session,extraOrdinaryAck,Guid.NewGuid()));
        Check(ExtraBasis().Digest==afterExtraPeer.Digest,"Ordinary inverse changed the peer extra.");
        ExtraApplied(extraPeerEdit.CreateInverse(peer,extraPeerAck,Guid.NewGuid()));
        var literalBefore=ExtraBasis();
        var literalExtra=SqlActExtraCommand.SetQuantity(nonce,literalBefore,extraId,2m,Guid.NewGuid(),session,"=1+1");
        var literalAck=ExtraApplied(literalExtra);
        Check(ExtraBasis().Lines.Single(l=>l.PositionId==extraId).Formula=="=1+1",
            "Same-quantity extra literal formula was lost.");
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,ExtraBasis(),extraId,2m,Guid.NewGuid(),session,"=1+2"));
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,ExtraBasis(),extraId,2m,Guid.NewGuid(),session,"@"+annexMissing));
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,ExtraBasis(),extraId,0m,Guid.NewGuid(),session));
        var freshExtraGraph=ExtraGraph();
        Check(freshExtraGraph.FixedExtras.Single(l=>l.PositionId==extraId).Formula=="=1+1",
            "Full graph omitted the exact independent extra formula.");
        var extraFormula=Formula(freshExtraGraph,session,new SqlServerActs.ActQuantityEdit(annexMissing,2m,"=1+1",false));
        var extraFormulaAck=LinkedApply(extraFormula);
        var afterExtraFormula=ExtraGraph();
        Check(afterExtraFormula.FixedExtras.SequenceEqual(freshExtraGraph.FixedExtras) &&
            afterExtraFormula.Rows.Single(row=>row.PositionId==annexMissing).Formula=="=1+1",
            "Ordinary formula changed fixed extra lines.");
        LinkedApply(extraFormula.CreateInverse(session,extraFormulaAck,Guid.NewGuid()));
        Check(ExtraGraph().Rows.SequenceEqual(freshExtraGraph.Rows) &&
            ExtraGraph().FixedExtras.SequenceEqual(freshExtraGraph.FixedExtras),"Formula inverse changed fixed extras.");
        var literalUndo=literalExtra.CreateInverse(session,literalAck,Guid.NewGuid());
        var literalUndoAck=ExtraApplied(literalUndo);
        Check(ExtraBasis().Digest==literalBefore.Digest,"Literal extra undo failed.");
        var literalRedo=literalUndo.CreateInverse(session,literalUndoAck,Guid.NewGuid());
        var literalRedoAck=ExtraApplied(literalRedo);
        Check(ExtraBasis().Lines.Single(l=>l.PositionId==extraId).Formula=="=1+1","Literal extra redo failed.");
        ExtraApplied(literalRedo.CreateInverse(session,literalRedoAck,Guid.NewGuid()));
        SqlActQuantityCommand.Original ExtraEditGraph(long id)=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,annexRoots,fullFormulaScope:true,extraTargets:[id]));
        string ExtraGraphDigest(SqlActQuantityCommand.Original graph)=>SqlActSignatureCommand.Digest(new
            {graph.Rows,graph.OtherLines,graph.FixedExtras,graph.LinkedExtraEvidence,graph.PositionalSmr});
        SqlActQuantityCommand EditGraphExtra(SqlActQuantityCommand.Original graph,long id,string formula,Guid owner)=>
            Formula(graph,owner,new SqlServerActs.ActQuantityEdit(id,0m,formula,false));
        var displayedNativeGraph=ExtraGraph();
        var displayedNativeSheet=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlServerActs.ActSheet(conn,extraActId,linked[1],ct,transaction:tx),default));
        var narrowDisplayed=ExtraBasis();
        SqlActQuantityCommand.RequireDisplayedExtraLines(displayedNativeGraph,displayedNativeSheet,narrowDisplayed);
        var hiddenNarrowChange=narrowDisplayed with {Lines=narrowDisplayed.Lines.Select(line=>
            line.PositionId==extraId?line with {Qty=line.Qty+0.0000001d}:line).ToArray()};
        Refuse(()=>SqlActQuantityCommand.RequireDisplayedExtraLines(displayedNativeGraph,displayedNativeSheet,hiddenNarrowChange));
        var linkedPrivateBefore=Await(SqlActQuantityCommand.CaptureForExtraSheetAsync(cs,nonce,linked[1],
            extraActId,displayedNativeSheet,displayedNativeGraph,displayedNativeGraph.Header.Identity.Epoch,[extraId]));
        Check(ExtraGraphDigest(linkedPrivateBefore)==ExtraGraphDigest(ExtraEditGraph(extraId)),
            "Displayed native graph did not extend the explicit extra witness.");
        var hiddenStaleGraph=displayedNativeGraph with {Rows=displayedNativeGraph.Rows.Select((row,i)=>
            i==0?row with {HistoricalWorkPrice=123.456d}:row).ToArray()};
        Refuse(()=>Await(SqlActQuantityCommand.CaptureForExtraSheetAsync(cs,nonce,linked[1],
            extraActId,displayedNativeSheet,hiddenStaleGraph,displayedNativeGraph.Header.Identity.Epoch,[extraId])));
        // Synthetic in-memory evidence only: do not assume SQL Server
        // preserves a signed zero on every version/driver. The displayed
        // graph and journal must agree on exact bits if one is observed.
        var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
        var priceZeroGraph=displayedNativeGraph with {Rows=displayedNativeGraph.Rows.Select((row,i)=>
            i==0?row with {HistoricalPrice=0d,HistoricalWorkPrice=0d}:row).ToArray()};
        var negativePriceGraph=priceZeroGraph with {Rows=priceZeroGraph.Rows.Select((row,i)=>
            i==0?row with {HistoricalPrice=negativeZero}:row).ToArray()};
        var negativeWorkGraph=priceZeroGraph with {Rows=priceZeroGraph.Rows.Select((row,i)=>
            i==0?row with {HistoricalWorkPrice=negativeZero}:row).ToArray()};
        SqlActQuantityCommand.RequireDisplayedGraph(priceZeroGraph,priceZeroGraph);
        Refuse(()=>SqlActQuantityCommand.RequireDisplayedGraph(priceZeroGraph,negativePriceGraph));
        Refuse(()=>SqlActQuantityCommand.RequireDisplayedGraph(priceZeroGraph,negativeWorkGraph));
        var zeroExtra=displayedNativeGraph.FixedExtras.Single(l=>l.PositionId==extraId) with
            {Price=SqlWriteValue.From(0d),WorkPrice=SqlWriteValue.From(0d)};
        Check(zeroExtra.MatchesNativeLine(zeroExtra.NativeLine) &&
            !zeroExtra.MatchesNativeLine(zeroExtra.NativeLine with {Price=negativeZero}) &&
            !zeroExtra.MatchesNativeLine(zeroExtra.NativeLine with {WorkPrice=negativeZero}) &&
            !zeroExtra.MatchesNativeLine(zeroExtra.NativeLine with {Id=long.MaxValue}),
            "Exact displayed extra line admitted a different native price or identity.");
        var linkedPrivateFormula="@"+annexMissing+"+3";
        var linkedPrivateStale=EditGraphExtra(linkedPrivateBefore,extraId,linkedPrivateFormula,peer);
        var linkedSourceChange=Quantity(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,[annexMissing])),1m,session);
        var linkedSourceAck=LinkedApply(linkedSourceChange);
        Check(SqlWriteExecutor.Execute(cs,linkedPrivateStale.Intent,linkedPrivateStale).State==SqlWriteExecutionState.Rejected,
            "Linked extra accepted changed source quantity.");
        LinkedApply(linkedSourceChange.CreateInverse(session,linkedSourceAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateBefore),"Linked source restoration changed baseline.");
        try
        {
            _=EditGraphExtra(linkedPrivateBefore,extraId,"@"+secondExtraId+"+3",session);
            throw new Exception("Extra formula accepted another extra as source.");
        }
        catch(InvalidOperationException) { }
        var linkedPrivate=EditGraphExtra(linkedPrivateBefore,extraId,linkedPrivateFormula,session);
        void SetExtraGraphAdapter(bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var set=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2",conn,tx);
            set.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            set.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlActExtraCommand.FixtureKind;
            Check(set.ExecuteNonQuery()==1,"Missing extra graph adapter admission.");
            tx.Commit();
        }
        SetExtraGraphAdapter(false);
        try
        {
            var disabledExtra=EditGraphExtra(linkedPrivateBefore,extraId,linkedPrivateFormula,peer);
            Check(SqlWriteExecutor.Execute(cs,disabledExtra.Intent,disabledExtra).State==SqlWriteExecutionState.Rejected &&
                ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateBefore),
                "Quantity graph bypassed disabled extra writer.");
        }
        finally { SetExtraGraphAdapter(true); }
        var linkedPrivateAck=LinkedApply(linkedPrivate);
        var linkedPrivateAfter=ExtraEditGraph(extraId);
        var privateLine=linkedPrivateAfter.FixedExtras.Single(l=>l.PositionId==extraId);
        Check(privateLine.Quantity.Equals(SqlWriteValue.From(3d)) && privateLine.Formula==linkedPrivateFormula &&
            privateLine.LineId==linkedPrivateBefore.FixedExtras.Single(l=>l.PositionId==extraId).LineId &&
            linkedPrivateAfter.LinkedExtraEvidence!.Positions.Single(p=>p.Id==extraId).Qty==3d &&
            linkedPrivateAck.Receipt!.Changes.Any(c=>c.Target.Field=="qty_formula" && c.Target.Id==privateLine.LineId),
            "Linked private extra formula or exact identity failed.");
        var privateChanged=EditGraphExtra(linkedPrivateAfter,extraId,"@"+annexMissing+"+4.25",session);
        var privateChangedAck=LinkedApply(privateChanged);
        var privateChangedGraph=ExtraEditGraph(extraId);
        Check(privateChangedGraph.FixedExtras.Single(l=>l.PositionId==extraId) is {Formula:var privateText,Quantity:var privateQty} &&
            privateText=="@"+annexMissing+"+4.25" && privateQty.Equals(SqlWriteValue.From(4.25d)) &&
            privateChangedGraph.FixedExtras.Where(l=>l.PositionId!=extraId).SequenceEqual(
                linkedPrivateAfter.FixedExtras.Where(l=>l.PositionId!=extraId)),
            "Direct linked formula change altered another extra.");
        var privateCleared=Formula(privateChangedGraph,session,new SqlServerActs.ActQuantityEdit(extraId,4.25m,"",false));
        var privateClearedAck=LinkedApply(privateCleared);
        Check(ExtraEditGraph(extraId).FixedExtras.Single(l=>l.PositionId==extraId) is {Formula:"",Quantity:var privatePlain} &&
            privatePlain.Equals(SqlWriteValue.From(4.25d)),"Clearing linked private formula lost its exact quantity.");
        LinkedApply(privateCleared.CreateInverse(session,privateClearedAck,Guid.NewGuid()));
        LinkedApply(privateChanged.CreateInverse(session,privateChangedAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateAfter),
            "Direct linked private change/clear inverse lost original evidence.");
        var linkedSourceEdit=Formula(ExtraGraph(),session,new SqlServerActs.ActQuantityEdit(annexMissing,1m,"",false));
        var linkedSourceEditAck=LinkedApply(linkedSourceEdit);
        var linkedPrivateRecalculated=ExtraEditGraph(extraId);
        Check(linkedPrivateRecalculated.FixedExtras.Single(l=>l.PositionId==extraId).Quantity.Equals(SqlWriteValue.From(4d)) &&
            linkedPrivateRecalculated.LinkedExtraEvidence!.Positions.Single(p=>p.Id==extraId).Qty==4d &&
            linkedSourceEditAck.Receipt!.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Id==extraId && c.Target.Field=="qty" && c.After.Equals(SqlWriteValue.From(4d))),
            "Ordinary source edit did not atomically recalculate its dependent extra.");
        var linkedSourceInverse=linkedSourceEdit.CreateInverse(session,linkedSourceEditAck,Guid.NewGuid());
        var linkedSourceInverseAck=LinkedApply(linkedSourceInverse);
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateAfter),
            "Ordinary source inverse did not restore the linked extra.");
        var linkedSourceRedo=linkedSourceInverse.CreateInverse(session,linkedSourceInverseAck,Guid.NewGuid());
        var linkedSourceRedoAck=LinkedApply(linkedSourceRedo);
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateRecalculated),
            "Ordinary source redo did not restore the dependent quantity.");
        LinkedApply(linkedSourceRedo.CreateInverse(session,linkedSourceRedoAck,Guid.NewGuid()));
        var linkedPrivateUndo=linkedPrivate.CreateInverse(session,linkedPrivateAck,Guid.NewGuid());
        var linkedPrivateUndoAck=LinkedApply(linkedPrivateUndo);
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateBefore),"Linked extra undo lost native baseline.");
        var linkedPrivateRedo=linkedPrivateUndo.CreateInverse(session,linkedPrivateUndoAck,Guid.NewGuid());
        var linkedPrivateRedoAck=LinkedApply(linkedPrivateRedo);
        Check(ExtraGraphDigest(ExtraEditGraph(extraId))==ExtraGraphDigest(linkedPrivateAfter),"Linked extra redo lost native result.");
        LinkedApply(linkedPrivateRedo.CreateInverse(session,linkedPrivateRedoAck,Guid.NewGuid()));
        // Positive linked formula whose source becomes zero removes only the
        // dependent private extra, including its globally checked identity.
        var zeroGraphExtra=SqlActExtraCommand.Add(nonce,ExtraBasis(),"R03 linked zero probe","шт",
            preciseHistoricalQty,10.5m,Guid.NewGuid(),session);
        var zeroGraphId=Await(zeroGraphExtra.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(zeroGraphExtra)));
        var rawDirectBefore=ExtraBasis();
        var rawDirectEdit=SqlActExtraCommand.SetQuantity(nonce,rawDirectBefore,zeroGraphId,0.750000123456m,
            Guid.NewGuid(),session,"=0.750000123456");
        var rawDirectAck=ExtraApplied(rawDirectEdit);
        var rawDirectAfter=ExtraBasis();
        Check(rawDirectAfter.Lines.Single(l=>l.PositionId==zeroGraphId) is {Qty:0.750000123456d,Formula:"=0.750000123456"} &&
            rawDirectAfter.Positions.Single(p=>p.Id==zeroGraphId).Qty==0.75d,
            "Direct extra writer lost precise quantity or rounded aggregate.");
        var rawDirectUndo=rawDirectEdit.CreateInverse(session,rawDirectAck,Guid.NewGuid());
        var rawDirectUndoAck=ExtraApplied(rawDirectUndo);
        Check(ExtraBasis().Digest==rawDirectBefore.Digest,"Direct extra inverse lost original native aggregate.");
        var rawDirectRedo=rawDirectUndo.CreateInverse(session,rawDirectUndoAck,Guid.NewGuid());
        var rawDirectRedoAck=ExtraApplied(rawDirectRedo);
        Check(ExtraBasis().Digest==rawDirectAfter.Digest,"Direct extra redo lost native formula or quantity.");
        ExtraApplied(rawDirectRedo.CreateInverse(session,rawDirectRedoAck,Guid.NewGuid()));
        var rawPrivateBefore=ExtraEditGraph(zeroGraphId);
        // Exercise the parameter-bounded SQL witness, not only its planner.
        // Deleted IDs are deliberately absent from the result just as in
        // normal post-DML verification; the existing private row is retained.
        var liveExtraLine=rawPrivateBefore.FixedExtras.Single(l=>l.PositionId==zeroGraphId).NativeLine;
        var wideWitnessLines=new[]{liveExtraLine}.Concat(Enumerable.Range(0,256).Select(i=>
            liveExtraLine with {Id=long.MaxValue-i,PositionId=long.MaxValue-i})).ToArray();
        var wideWitness=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlActExtraCommand.ReadFormulaEvidence(conn,tx,rawPrivateBefore.Header,wideWitnessLines,
                null,ct,annexRoots.ToHashSet()),default));
        Check(SqlActSignatureCommand.Digest(wideWitness)==SqlActSignatureCommand.Digest(rawPrivateBefore.LinkedExtraEvidence),
            "Wide SQL formula witness changed native membership or protected-link evidence.");
        Check(rawPrivateBefore.LinkedExtraEvidence!.Positions.Single(p=>p.Id==zeroGraphId).Qty==(double)preciseHistoricalQty,
            "Private native aggregate fixture was rounded.");
        var rawPrivateEdit=EditGraphExtra(rawPrivateBefore,zeroGraphId,linkedPrivateFormula,session);
        var rawPrivateAck=LinkedApply(rawPrivateEdit);
        LinkedApply(rawPrivateEdit.CreateInverse(session,rawPrivateAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(ExtraEditGraph(zeroGraphId))==ExtraGraphDigest(rawPrivateBefore),
            "Private aggregate inverse rounded its original native Add quantity.");
        var zeroSource=Formula(ExtraGraph(),session,new SqlServerActs.ActQuantityEdit(annexMissing,1m,"",false));
        LinkedApply(zeroSource);
        var mixedExtra=AddExtra("R05 mixed selection",session);
        var mixedExtraId=Await(mixedExtra.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(mixedExtra)));
        var extraOnlyBasis=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,
            annexRoots,fullFormulaScope:true,extraTargets:[zeroGraphId,mixedExtraId])) with {Rows=[],OtherLines=[]};
        var extraOnlyClear=Formula(extraOnlyBasis,session,new SqlServerActs.ActQuantityEdit(zeroGraphId,0m,"",false),
            new SqlServerActs.ActQuantityEdit(mixedExtraId,0m,"",false));
        Check(extraOnlyClear.IsStructural &&
            extraOnlyClear.Intent.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.ActLine && c.Target.Field=="line_exists")==2 &&
            extraOnlyClear.Intent.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Act),
            "Extra-only selection required an artificial ordinary root or split its intent.");
        var zeroFormula=EditGraphExtra(ExtraEditGraph(zeroGraphId),zeroGraphId,"@"+annexMissing,session);
        LinkedApply(zeroFormula);
        var zeroBefore=Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,
            annexRoots,fullFormulaScope:true,extraTargets:[mixedExtraId]));
        var zeroLineId=zeroBefore.FixedExtras.Single(l=>l.PositionId==zeroGraphId).LineId;
        var mixedLineId=zeroBefore.FixedExtras.Single(l=>l.PositionId==mixedExtraId).LineId;
        var zeroSourceEdit=Formula(zeroBefore,session,new SqlServerActs.ActQuantityEdit(annexMissing,0m,"",false),
            new SqlServerActs.ActQuantityEdit(mixedExtraId,0m,"",false));
        var mixedPrepared=SqlWriteExecutor.Prepare(zeroSourceEdit.Intent,zeroSourceEdit);
        var mixedChargeBefore=ReadAct(extraActId,checked((int)linked[1]));
        Check(zeroSourceEdit.IsStructural && zeroSourceEdit.RequiresTerminalGraph,
            "Mixed deletion must use terminal graph admission.");
        foreach(var journalFault in new[]{false,true})
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,mixedPrepared.ExecutionScope,mixedPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Mixed clear fault requires exact admission.");
            var actIdLiteral=extraActId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand(journalFault?$"""
                CREATE TRIGGER dbo.s1_fixture_mixed_delete_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.acts SET pnr_amount=pnr_amount+1 WHERE id={actIdLiteral};
                END;
                """:$"""
                CREATE TRIGGER dbo.s1_fixture_mixed_formula_collateral ON dbo.act_lines AFTER DELETE AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.acts SET pnr_amount=pnr_amount+1
                    WHERE id={actIdLiteral} AND EXISTS(SELECT 1 FROM deleted WHERE act_id={actIdLiteral});
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=zeroSourceEdit.ApplyAndRecord(conn,fault,mixedPrepared.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Quantity graph changed an unjournaled financial amount.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Mixed quantity graph accepted unjournaled financial collateral. Journal fault: "+journalFault);
            Check(ExtraGraphDigest(Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,
                    annexRoots,fullFormulaScope:true,extraTargets:[mixedExtraId])))==ExtraGraphDigest(zeroBefore) &&
                ReadAct(extraActId,checked((int)linked[1]))==mixedChargeBefore,
                "Rollback of mixed clear did not restore complete graph and financial values.");
        }
        var zeroSourceAck=LinkedApply(zeroSourceEdit);
        Check(zeroSourceEdit.IsStructural && ExtraGraph().FixedExtras.All(l=>l.PositionId!=zeroGraphId) &&
            zeroSourceAck.Receipt!.Changes.Any(c=>c.Target.Id==zeroLineId && c.Target.Field=="line_exists" &&
                c.After.Equals(SqlWriteValue.From(false))) &&
            zeroSourceAck.Receipt.Changes.Any(c=>c.Target.Id==zeroGraphId && c.Target.Field=="extra_exists" &&
                c.After.Equals(SqlWriteValue.From(false))),
            "Zero source did not prove dependent extra deletion in the same receipt.");
        var mixedAfter=ExtraGraph();
        Check(mixedAfter.Rows.Single(r=>r.PositionId==annexMissing).Quantity.Value is null &&
            mixedAfter.FixedExtras.All(l=>l.PositionId!=mixedExtraId) &&
            zeroSourceAck.Receipt!.Changes.Any(c=>c.Target.Id==mixedLineId && c.Target.Field=="line_exists" &&
                c.After.Equals(SqlWriteValue.From(false))) &&
            zeroSourceAck.Receipt.Changes.Any(c=>c.Target.Id==mixedExtraId && c.Target.Field=="extra_exists" &&
                c.After.Equals(SqlWriteValue.From(false))),
            "Mixed clear did not commit ordinary, selected extra and linked dependent in one receipt.");
        // Positional SMR includes native work on fixed extras, even though
        // the ordinary graph never changes their membership or amounts.
        SqlActExtraCommand.Original PosExtraBasis()=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct,posRow.SystemId));
        var positionalExtra=SqlActExtraCommand.Add(nonce,PosExtraBasis(),"S1 fixed positional extra","шт",2m,10m,Guid.NewGuid(),session);
        var positionalExtraAck=ExtraApplied(positionalExtra);
        var positionalExtraId=Await(positionalExtra.ReadConfirmedCreatedIdAsync(cs,session,positionalExtraAck));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("UPDATE dbo.act_lines SET work_price=2.5 WHERE act_id=@act AND position_id=@pos",conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=positionalExtraId;
            Check(seed.ExecuteNonQuery()==1,"Missing fixed positional extra.");
            SqlServerDatabase.SyncActWork(conn,tx,[positionalAct]);
            tx.Commit();
        }
        var positionalExtraGraph=PosGraph();
        Check(Equals(positionalExtraGraph.PositionalSmr?.Value,12.5d) &&
            positionalExtraGraph.FixedExtras.Single().PositionId==positionalExtraId,"Fixed positional SMR original incomplete.");
        var positionalExtraFormula=Formula(positionalExtraGraph,session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,3m,"=1+2",false));
        var positionalExtraFormulaAck=LinkedApply(positionalExtraFormula);
        Check(Equals(PosGraph().PositionalSmr?.Value,16.25d) &&
            PosGraph().FixedExtras.SequenceEqual(positionalExtraGraph.FixedExtras),"Positional calculation omitted fixed extra work.");
        LinkedApply(positionalExtraFormula.CreateInverse(session,positionalExtraFormulaAck,Guid.NewGuid()));
        Check(Equals(PosGraph().PositionalSmr?.Value,12.5d) &&
            PosGraph().Rows.SequenceEqual(positionalExtraGraph.Rows),"Positional extra graph inverse failed.");
        // The same positional graph must also recalculate a mutable linked
        // extra and retain historical work prices of both native lines.
        SeedPositionalWork(6.25d);
        SqlActQuantityCommand.Original PosExtraGraph()=>Await(SqlActQuantityCommand.CaptureOwnedSchema32Async(
            cs,nonce,signedContract,positionalAct,posIds,fullFormulaScope:true,extraTargets:[positionalExtraId]));
        var linkedPosBefore=PosExtraGraph();
        Check(Equals(linkedPosBefore.PositionalSmr?.Value,17.5d),"Historical linked positional baseline incomplete.");
        var linkedPosFormula=EditGraphExtra(linkedPosBefore,positionalExtraId,"@"+posRow.PositionId+"+1",session);
        var linkedPosAck=LinkedApply(linkedPosFormula);
        var linkedPosAfter=PosExtraGraph();
        Check(Equals(linkedPosAfter.PositionalSmr?.Value,20d) &&
            linkedPosAfter.FixedExtras.Single().Quantity.Equals(SqlWriteValue.From(3d)) &&
            linkedPosAfter.FixedExtras.Single().WorkPrice.Equals(SqlWriteValue.From(2.5d)) &&
            linkedPosAck.Receipt!.Changes.Any(c=>c.Target==linkedPosBefore.SmrTarget &&
                c.Before.Equals(linkedPosBefore.PositionalSmr) && c.After.Equals(linkedPosAfter.PositionalSmr)),
            "Linked extra formula omitted its native work or exact SMR receipt.");
        var linkedPosSource=Formula(linkedPosAfter,session,new SqlServerActs.ActQuantityEdit(posRow.PositionId,3m,"",false));
        var linkedPosSourceAck=LinkedApply(linkedPosSource);
        var linkedPosRecalc=PosExtraGraph();
        Check(Equals(linkedPosRecalc.PositionalSmr?.Value,28.75d) &&
            linkedPosRecalc.Rows.Single(r=>r.PositionId==posRow.PositionId).HistoricalWorkPrice==6.25d &&
            linkedPosRecalc.FixedExtras.Single().Quantity.Equals(SqlWriteValue.From(4d)) &&
            linkedPosRecalc.OtherLines.SequenceEqual(linkedPosBefore.OtherLines),
            "Linked positional source edit lost native work price or foreign evidence.");
        // Keep the receipt quantity, formula and derived header unchanged:
        // a native historical rate drift alone must prevent publication.
        var linkedPrepared=SqlWriteExecutor.Prepare(linkedPosSource.Intent,linkedPosSource);
        var linkedReceipt=SqlWriteReceipt.RequireConfirmed(session,linkedPosSource.Intent,linkedPosSourceAck);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            bool Matches()=>SqlActReceiptReadback.Matches(conn,tx,signedContract,positionalAct,
                linkedPrepared,linkedReceipt,0,0,default);
            Check(Matches(),"Exact linked positional receipt did not match.");
            foreach(var position in new[]{posRow.PositionId,positionalExtraId})
            foreach(var field in new[]{"price","work_price"})
            {
                using var rateChange=new SqlCommand(
                    $"UPDATE dbo.act_lines SET {field}={field}+1 WHERE act_id=@act AND position_id=@pos;",conn,tx);
                rateChange.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
                rateChange.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
                Check(rateChange.ExecuteNonQuery()==1,"Missing rollback-only historical rate row.");
                Check(!Matches(),"A changed historical rate matched the exact quantity receipt.");
                rateChange.CommandText=$"UPDATE dbo.act_lines SET {field}={field}-1 WHERE act_id=@act AND position_id=@pos;";
                Check(rateChange.ExecuteNonQuery()==1 && Matches(),"Restored native rate did not match the receipt.");
            }
            tx.Rollback();
        }
        Pass("s1_schema32_act_quantity_receipt_rejects_historical_rate_drift");
        var linkedPosSourceUndo=linkedPosSource.CreateInverse(session,linkedPosSourceAck,Guid.NewGuid());
        var linkedPosSourceUndoAck=LinkedApply(linkedPosSourceUndo);
        Check(ExtraGraphDigest(PosExtraGraph())==ExtraGraphDigest(linkedPosAfter),"Linked positional source inverse lost native SMR.");
        var linkedPosSourceRedo=linkedPosSourceUndo.CreateInverse(session,linkedPosSourceUndoAck,Guid.NewGuid());
        var linkedPosSourceRedoAck=LinkedApply(linkedPosSourceRedo);
        Check(ExtraGraphDigest(PosExtraGraph())==ExtraGraphDigest(linkedPosRecalc),"Linked positional source redo lost exact SMR.");
        LinkedApply(linkedPosSourceRedo.CreateInverse(session,linkedPosSourceRedoAck,Guid.NewGuid()));
        LinkedApply(linkedPosFormula.CreateInverse(session,linkedPosAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(PosExtraGraph())==ExtraGraphDigest(linkedPosBefore),"Linked positional formula inverse lost baseline.");
        SeedPositionalWork((double)posRow.WorkPrice.Value!);
        Check(ExtraGraphDigest(PosGraph())==ExtraGraphDigest(positionalExtraGraph),"Linked positional fixture restoration failed.");
        // Numeric zero also removes a dependent extra recalculated to
        // zero and restores positional SMR using historical work prices.
        var positionalDependent=SqlActExtraCommand.Add(nonce,PosExtraBasis(),"R04 positional dependent","шт",1m,10m,Guid.NewGuid(),session);
        var positionalDependentId=Await(positionalDependent.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(positionalDependent)));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                UPDATE dbo.act_lines SET work_price=2.5,qty_formula=@formula WHERE act_id=@act AND position_id=@pos
                """,conn,tx);
            seed.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value="@"+posRow.PositionId+"*0";
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=positionalAct;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=positionalDependentId;
            Check(seed.ExecuteNonQuery()==1,"Missing positional formula dependent.");
            SqlServerDatabase.SyncActWork(conn,tx,[positionalAct]);
            tx.Commit();
        }
        var positionalDeletionBasis=Await(SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,signedContract,
            positionalAct,posRow.SystemId,linkedDeletionTarget:positionalExtraId,captureFormulaEffects:true));
        Check(positionalDeletionBasis.Smr==15d && positionalDeletionBasis.FormulaDeletion is {Edits.Count:1},
            "Numeric zero omitted the positional formula dependent.");
        // Verify the wide parameter route against the exact existing
        // witness. Absent IDs model the post-delete readback shape.
        var existingDependent=positionalDeletionBasis.FormulaDeletion!.Edits.Single().Before;
        var wideDeletionLines=new[]{existingDependent}.Concat(Enumerable.Range(0,256).Select(i=>
            existingDependent with {Id=long.MaxValue-i,PositionId=long.MaxValue-i})).ToArray();
        var wideDeletionWitness=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlActExtraCommand.ReadFormulaEvidence(conn,tx,positionalDeletionBasis.Header,
                wideDeletionLines,null,ct,posIds.ToHashSet()),default));
        Check(SqlActSignatureCommand.Digest(wideDeletionWitness)==
            SqlActSignatureCommand.Digest(positionalDeletionBasis.FormulaDeletion.Evidence),
            "Wide deletion evidence differed from exact inline witness.");
        var positionalDeleteAck=ExtraApplied(SqlActExtraCommand.SetQuantity(nonce,positionalDeletionBasis,
            positionalExtraId,0m,Guid.NewGuid(),session));
        Check(positionalDeleteAck.Receipt!.Changes.Any(c=>c.Target.Field=="smr_amount" &&
            c.Before.Equals(SqlWriteValue.From(15d)) && c.After.Equals(posBefore.PositionalSmr)),
            "Numeric zero did not confirm the exact positional SMR.");
        Check(PosGraph().FixedExtras.Count==0 && PosGraph().Rows.SequenceEqual(posBefore.Rows) &&
            Equals(PosGraph().PositionalSmr,posBefore.PositionalSmr),"Fixed positional extra fixture restoration failed.");
        var beforeExtraSign=ExtraBasis();
        var delayedExtraSign=SqlActExtraCommand.Edit(nonce,beforeExtraSign,extraId,"Blocked signed edit","шт",99m,Guid.NewGuid(),peer);
        var signExtraBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId));
        Check(signExtraBasis.HasExtras,"Signature omitted actual extra lines.");
        Refuse(()=>SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,signExtraBasis,Guid.NewGuid(),session));
        var signExtra=Signature(signExtraBasis,true);
        Check(SqlWriteReceipt.IsConfirmed(session,signExtra.Intent,ExecuteSignature(signExtra)) &&
            ExtraWrite(delayedExtraSign).State==SqlWriteExecutionState.Rejected,
            "Act with extra lines could not be signed or permitted a stale extra edit.");
        var unsignExtra=Signature(Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId)),false);
        Check(SqlWriteReceipt.IsConfirmed(session,unsignExtra.Intent,ExecuteSignature(unsignExtra)) &&
            ExtraBasis().Positions.SequenceEqual(beforeExtraSign.Positions) &&
            ExtraBasis().Lines.SequenceEqual(beforeExtraSign.Lines),
            "Sign/reopen changed extra lines.");
        var beforeExtraEdit=ExtraBasis();
        SqlActExtraCommand EditExtra(string title,string unit,decimal price,Guid owner)=>SqlActExtraCommand.Edit(nonce,ExtraBasis(),
            extraId,title,unit,price,Guid.NewGuid(),owner);
        var editExtra=EditExtra("S1 edited","компл.",23.75m,session);
        var staleExtra=EditExtra("S1 stale edit","м",99m,peer);
        var editExtraAck=ExtraApplied(editExtra);
        Check(ExtraWrite(staleExtra).State==SqlWriteExecutionState.Rejected,"Stale extra edit was accepted.");
        var editedExtra=ExtraBasis();
        var originalPosition=beforeExtraEdit.Positions.Single(p=>p.Id==extraId);
        var originalLine=beforeExtraEdit.Lines.Single(l=>l.PositionId==extraId);
        Check(editedExtra.Positions.SequenceEqual(beforeExtraEdit.Positions.Select(p=>p.Id==extraId
                ? originalPosition with {Name="S1 edited",Unit="компл.",Price=23.75d} : p)) &&
            editedExtra.Lines.SequenceEqual(beforeExtraEdit.Lines.Select(l=>l.Id==originalLine.Id
                ? originalLine with {Price=23.75d} : l)) &&
            editedExtra.PeerLines.SequenceEqual(beforeExtraEdit.PeerLines) &&
            editedExtra.Smr==beforeExtraEdit.Smr && editedExtra.Transport==beforeExtraEdit.Transport,
            "Extra edit changed identities, unrelated values, or financial fields.");
        var extraUndo=editExtra.CreateInverse(session,editExtraAck,Guid.NewGuid());
        var extraUndoAck=ExtraApplied(extraUndo);
        Check(ExtraBasis().Positions.SequenceEqual(beforeExtraEdit.Positions) &&
            ExtraBasis().Lines.SequenceEqual(beforeExtraEdit.Lines),"Own extra undo lost historical native price.");
        var extraRedo=extraUndo.CreateInverse(session,extraUndoAck,Guid.NewGuid());
        ExtraApplied(extraRedo);
        var oldExtraOrder=ExtraBasis();
        Check(oldExtraOrder.Positions.SequenceEqual(editedExtra.Positions) &&
            oldExtraOrder.Lines.SequenceEqual(editedExtra.Lines) &&
            oldExtraOrder.PeerLines.SequenceEqual(editedExtra.PeerLines),
            "Extra edit redo did not restore confirmed name, unit, price and identities.");
        var extraMove=SqlActExtraCommand.Move(nonce,oldExtraOrder,secondExtraId,0,extraId,true,Guid.NewGuid(),peer);
        var competingMove=SqlActExtraCommand.Move(nonce,oldExtraOrder,secondExtraId,0,extraId,true,Guid.NewGuid(),session);
        var extraMoveAck=ExtraApplied(extraMove);
        var movedExtra=ExtraBasis();
        Check(movedExtra.Positions.Single(p=>p.Id==secondExtraId).Order<movedExtra.Positions.Single(p=>p.Id==extraId).Order &&
            movedExtra.Lines.SequenceEqual(oldExtraOrder.Lines),"Extra movement changed order or native line values incorrectly.");
        Check(ExtraWrite(extraMove).AlreadyRecorded,"Replay of confirmed move did not return its existing receipt.");
        Check(ExtraWrite(competingMove).State==SqlWriteExecutionState.Rejected &&
            ExtraBasis().Positions.SequenceEqual(movedExtra.Positions) && ExtraBasis().Lines.SequenceEqual(movedExtra.Lines),
            "A distinct stale move was accepted or altered peer data.");
        var moveUndo=extraMove.CreateInverse(peer,extraMoveAck,Guid.NewGuid());
        var moveUndoAck=ExtraApplied(moveUndo);
        Check(ExtraBasis().Positions.SequenceEqual(oldExtraOrder.Positions) &&
            ExtraBasis().Lines.SequenceEqual(oldExtraOrder.Lines),"Extra order undo lost original numbering or native line values.");
        var moveRedo=moveUndo.CreateInverse(peer,moveUndoAck,Guid.NewGuid());
        var moveRedoAck=ExtraApplied(moveRedo);
        Check(ExtraBasis().Positions.SequenceEqual(movedExtra.Positions) &&
            ExtraBasis().Lines.SequenceEqual(movedExtra.Lines),"Extra move redo did not restore the confirmed result.");
        ExtraApplied(moveRedo.CreateInverse(peer,moveRedoAck,Guid.NewGuid()));
        void SeedExtraFormula(long act,long position,string formula)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand("UPDATE dbo.act_lines SET qty_formula=@formula WHERE act_id=@act AND position_id=@pos",conn,tx);
            cmd.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value=formula;
            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
            cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=position;
            Check(cmd.ExecuteNonQuery()==1,"Synthetic extra formula seed missing line.");
            tx.Commit();
        }
        SqlActExtraCommand.Original LinkedDeleteBasis(long id)=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,sectionId,linkedDeletionTarget:id));
        SeedExtraFormula(extraActId,extraId,"@"+secondExtraId+"*0+2");
        Refuse(()=>LinkedDeleteBasis(extraId)); // Extras cannot be formula sources.
        SeedExtraFormula(extraActId,extraId,"@"+annexMissing+"*0+2");
        var linkedMetadataBefore=ExtraBasis();
        var linkedMetadata=SqlActExtraCommand.Edit(nonce,linkedMetadataBefore,extraId,"Linked metadata","шт",23m,Guid.NewGuid(),session);
        var linkedMetadataAck=ExtraApplied(linkedMetadata);
        Check(ExtraBasis().Lines.Single(l=>l.PositionId==extraId).Formula==
            linkedMetadataBefore.Lines.Single(l=>l.PositionId==extraId).Formula,
            "Linked formula was lost during a metadata edit.");
        ExtraApplied(linkedMetadata.CreateInverse(session,linkedMetadataAck,Guid.NewGuid()));
        Check(ExtraBasis().Digest==linkedMetadataBefore.Digest,"Linked metadata inverse changed native evidence.");
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,ExtraBasis(),extraId,3m,Guid.NewGuid(),session));
        var privateDeleteBasis=LinkedDeleteBasis(extraId);
        Refuse(()=>SqlActExtraCommand.Edit(nonce,privateDeleteBasis,extraId,"wrong","шт",10m,Guid.NewGuid(),session));
        var privateDeleteLine=privateDeleteBasis.Lines.Single(l=>l.PositionId==extraId);
        var privateProof=new SqlActExtraCommand.DeletionProof(extraId,privateDeleteLine.Id,false,0);
        SqlActExtraCommand.Original VerifyDeletedExtra(SqlActExtraCommand.DeletionProof proof) =>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlActExtraCommand.Read(conn,tx,linked[1],extraActId,sectionId,ct,proof,proof.PositionId),default));
        void RefuseDeletionProof(SqlActExtraCommand.DeletionProof proof)
        {
            try { _=VerifyDeletedExtra(proof); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("False global extra-deletion proof accepted.");
        }
        RefuseDeletionProof(privateProof);
        var removeExtra=SqlActExtraCommand.Delete(nonce,privateDeleteBasis,extraId,Guid.NewGuid(),session);
        var removeStale=SqlActExtraCommand.Delete(nonce,privateDeleteBasis,extraId,Guid.NewGuid(),peer);
        var privateDeleteAck=ExtraApplied(removeExtra);
        Check(MatchesActReceipt(removeExtra,removeExtra.Intent,privateDeleteAck,linked[1],extraActId),
            "Private extra deletion receipt mismatch.");
        var privateDeleted=VerifyDeletedExtra(privateProof);
        Check(privateDeleted.Positions.All(p=>p.Id!=extraId) &&
            privateDeleted.Lines.All(l=>l.Id!=privateDeleteLine.Id) &&
            privateDeleteAck.Receipt!.Changes.Count(c=>c.Target.Field=="extra_exists" &&
                Equals(c.Before.Value,true) && Equals(c.After.Value,false))==2 &&
            privateDeleted.Positions.SequenceEqual(privateDeleteBasis.Positions.Where(p=>p.Id!=extraId)) &&
            privateDeleted.Lines.SequenceEqual(privateDeleteBasis.Lines.Where(l=>l.Id!=privateDeleteLine.Id)),
            "Private extra deletion did not preserve all other rows or prove both deleted identities.");
        Check(ExtraWrite(removeExtra).AlreadyRecorded,"Private deletion replay did not recover its existing receipt.");
        Check(ExtraWrite(removeStale).State==SqlWriteExecutionState.Rejected,"Stale extra deletion applied.");
        ExtraApplied(SqlActExtraCommand.Delete(nonce,ExtraBasis(),secondExtraId,Guid.NewGuid(),peer));
        var sharedExtra=AddExtra("S1 shared extra",session);
        var sharedAck=ExtraApplied(sharedExtra);
        var sharedId=Await(sharedExtra.ReadConfirmedCreatedIdAsync(cs,session,sharedAck));
        // Historical signed reference: owned fixture only, no production DML.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                VALUES(@signed,@pos,3,N'',8.5,0);
                UPDATE dbo.positions SET qty=5,note=N'Historical note',basis=N'Historical basis',cost_note=N'Historic cost',
                    purchase_price=6,extra_json=N' { } ',
                    formulas=N'{ "purchase_price" : "=3*2", "qty" : "=2+3", "price" : "=10+0.5" }' WHERE id=@pos;
                """,conn,tx);
            seed.Parameters.Add("@signed",SqlDbType.BigInt).Value=linked[4];
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=sharedId;
            seed.ExecuteNonQuery();
            tx.Commit();
        }
        var sharedBasis=ExtraBasis();
        Check(sharedBasis.Positions.Single(p=>p.Id==sharedId) is {Shared:true,CanonicalNew:false,Copyable:true} &&
            sharedBasis.PeerLines.Single(p=>p.Line.PositionId==sharedId).Signed,
            "Missing shared signed extra fixture.");
        // Both views join the same global position order; a private drag must
        // not renumber that shared row through the order-normalization batch.
        int[] SharedOrders()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT p.[order] FROM dbo.positions p JOIN dbo.act_lines l ON l.position_id=p.id
                WHERE p.id=@position AND l.act_id IN (@draft,@signed) ORDER BY l.act_id;
                """,conn,tx);
            cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=sharedId;
            cmd.Parameters.Add("@draft",SqlDbType.BigInt).Value=extraActId;
            cmd.Parameters.Add("@signed",SqlDbType.BigInt).Value=linked[4];
            using var reader=cmd.ExecuteReader();
            var actual=new List<int>();
            while(reader.Read()) actual.Add(Convert.ToInt32(reader.GetValue(0)));
            return actual.ToArray();
        },default));
        long CreateMovementProbe(string title)
        {
            var add=AddExtra(title,session);
            return Await(add.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(add)));
        }
        var firstPrivateMoveId=CreateMovementProbe("R03 private order A");
        var secondPrivateMoveId=CreateMovementProbe("R03 private order B");
        var sharedMoveBasis=ExtraBasis();
        var sharedOrders=SharedOrders();
        var roots=sharedMoveBasis.Positions.Where(p=>p.Root).OrderBy(p=>p.Order).ThenBy(p=>p.Id).ToArray();
        var currentActPositionIds=sharedMoveBasis.Lines.Select(l=>l.PositionId).ToHashSet();
        var orderInputs=roots.Select(p=>new KsExtraOrdering.Row(p.Id,p.Extra,currentActPositionIds.Contains(p.Id))).ToArray();
        var sharedOrder=roots.Single(p=>p.Id==sharedId).Order;
        Check(sharedOrders.SequenceEqual(new[]{sharedOrder,sharedOrder}),"Shared order not read in both acts.");
        int SharedPlannedIndex(long moving,long anchor)=>KsExtraOrdering.Plan(orderInputs,moving,0,anchor,true)
            .Select((id,index)=>(id,index)).Single(pair=>pair.id==sharedId).index;
        Check(SharedPlannedIndex(firstPrivateMoveId,sharedId)!=sharedOrder &&
            SharedPlannedIndex(secondPrivateMoveId,firstPrivateMoveId)==sharedOrder,
            "Fixture must isolate changed versus untouched shared order.");
        // Legacy forbids moving a shared position in every menu direction,
        // including an otherwise valid explicit anchor in this same section.
        Refuse(()=>SqlActExtraCommand.Move(nonce,sharedMoveBasis,sharedId,-1,null,false,Guid.NewGuid(),session));
        Refuse(()=>SqlActExtraCommand.Move(nonce,sharedMoveBasis,sharedId,1,null,false,Guid.NewGuid(),session));
        Refuse(()=>SqlActExtraCommand.Move(nonce,sharedMoveBasis,sharedId,0,firstPrivateMoveId,false,Guid.NewGuid(),session));
        Refuse(()=>SqlActExtraCommand.Move(nonce,sharedMoveBasis,firstPrivateMoveId,0,sharedId,true,Guid.NewGuid(),session));
        Check(SharedOrders().SequenceEqual(sharedOrders) && ExtraBasis().Digest==sharedMoveBasis.Digest,
            "Refused shared/private move changed the global order or act evidence.");
        var safePrivateMove=SqlActExtraCommand.Move(nonce,sharedMoveBasis,secondPrivateMoveId,0,firstPrivateMoveId,true,Guid.NewGuid(),session);
        var safePrivateMoveAck=ExtraApplied(safePrivateMove);
        var privateMoveAfter=ExtraBasis();
        Check(privateMoveAfter.Positions.Single(p=>p.Id==secondPrivateMoveId).Order<
            privateMoveAfter.Positions.Single(p=>p.Id==firstPrivateMoveId).Order &&
            SharedOrders().SequenceEqual(sharedOrders) && privateMoveAfter.PeerLines.SequenceEqual(sharedMoveBasis.PeerLines),
            "Private move with untouched shared order was not isolated.");
        ExtraApplied(safePrivateMove.CreateInverse(session,safePrivateMoveAck,Guid.NewGuid()));
        Check(ExtraBasis().Digest==sharedMoveBasis.Digest,"Private move inverse did not restore exact state.");
        ExtraApplied(SqlActExtraCommand.Delete(nonce,ExtraBasis(),secondPrivateMoveId,Guid.NewGuid(),session));
        ExtraApplied(SqlActExtraCommand.Delete(nonce,ExtraBasis(),firstPrivateMoveId,Guid.NewGuid(),session));
        sharedBasis=ExtraBasis();
        Check(SharedOrders().SequenceEqual(sharedOrders),"Private probe cleanup changed shared order.");
        Pass("s1_schema32_act_private_extra_move_fences_indirect_shared_order");
        // A shared aggregate must preserve a signed peer, including its
        // native quantity and prices, while the draft changes and undoes its own quantity.
        var sharedQty=SqlActExtraCommand.SetQuantity(nonce,sharedBasis,sharedId,4.125m,Guid.NewGuid(),session,"=3+1.125");
        var staleSharedQty=SqlActExtraCommand.SetQuantity(nonce,sharedBasis,sharedId,6m,Guid.NewGuid(),peer);
        var sharedQtyAck=ExtraApplied(sharedQty);
        var sharedQtyAfter=ExtraBasis();
        Check(sharedQtyAfter.Positions.Single(p=>p.Id==sharedId).Qty==7.125d &&
            sharedQtyAfter.Lines.Single(l=>l.PositionId==sharedId) is {Qty:4.125d,Formula:"=3+1.125"} &&
            sharedQtyAfter.PeerLines.SequenceEqual(sharedBasis.PeerLines) &&
            ExtraWrite(staleSharedQty).State==SqlWriteExecutionState.Rejected,
            "Shared quantity changed signed data or accepted a stale write.");
        var sharedQtyUndo=sharedQty.CreateInverse(session,sharedQtyAck,Guid.NewGuid());
        var sharedQtyUndoAck=ExtraApplied(sharedQtyUndo);
        Check(ExtraBasis().Digest==sharedBasis.Digest,"Shared quantity undo did not restore the exact aggregate.");
        var sharedQtyRedo=sharedQtyUndo.CreateInverse(session,sharedQtyUndoAck,Guid.NewGuid());
        var sharedQtyRedoAck=ExtraApplied(sharedQtyRedo);
        Check(ExtraBasis().Digest==sharedQtyAfter.Digest,"Shared quantity redo did not restore its own change.");
        ExtraApplied(sharedQtyRedo.CreateInverse(session,sharedQtyRedoAck,Guid.NewGuid()));
        var fractionalSharedBefore=ExtraBasis();
        var fractionalShared=SqlActExtraCommand.SetQuantity(nonce,fractionalSharedBefore,sharedId,4.125000123456m,
            Guid.NewGuid(),session,"=4.125000123456");
        var fractionalSharedAck=ExtraApplied(fractionalShared);
        var fractionalSharedAfter=ExtraBasis();
        Check(fractionalSharedAfter.Positions.Single(p=>p.Id==sharedId).Qty==7.125d &&
            fractionalSharedAfter.Lines.Single(l=>l.PositionId==sharedId).Qty==4.125000123456d &&
            fractionalSharedAfter.PeerLines.SequenceEqual(fractionalSharedBefore.PeerLines),
            "Direct fractional shared edit lost native quantity or changed signed peer.");
        ExtraApplied(fractionalShared.CreateInverse(session,fractionalSharedAck,Guid.NewGuid()));
        Check(ExtraBasis().Digest==fractionalSharedBefore.Digest,"Fractional shared inverse lost native evidence.");
        var linkedSharedBefore=ExtraEditGraph(sharedId);
        // Synthetic native evidence only: SQL Server/driver storage of a
        // signed zero is not assumed. The actual post-DML graph guard must
        // still reject a different native position or signed peer value.
        var sharedNativeEvidence=linkedSharedBefore.LinkedExtraEvidence!;
        var zeroNativeEvidence=sharedNativeEvidence with
        {
            Positions=sharedNativeEvidence.Positions.Select(p=>p with {Price=0d}).ToArray(),
            Peers=sharedNativeEvidence.Peers.Select(p=>p with {Line=p.Line with {Price=0d,WorkPrice=0d}}).ToArray()
        };
        Check(zeroNativeEvidence.Peers.Count>0 && zeroNativeEvidence.Positions.Count>0,
            "Shared native graph witness requires a peer and position.");
        var unchangedWitness=new SqlActExtraCommand.FormulaDeletionPlan(
            Array.Empty<SqlActExtraCommand.FormulaDeletionEdit>(),zeroNativeEvidence);
        unchangedWitness.RequireAfter(zeroNativeEvidence);
        void RejectNativeWitness(SqlActExtraCommand.FormulaDeletionEvidence changed)
        {
            var rejected=false;
            try { unchangedWitness.RequireAfter(changed); }
            catch(InvalidDataException) { rejected=true; }
            Check(rejected,"Graph readback accepted different native collateral.");
        }
        RejectNativeWitness(zeroNativeEvidence with {Positions=zeroNativeEvidence.Positions.Select((p,i)=>
            i==0?p with {Price=negativeZero}:p).ToArray()});
        RejectNativeWitness(zeroNativeEvidence with {Peers=zeroNativeEvidence.Peers.Select((p,i)=>
            i==0?p with {Line=p.Line with {Price=negativeZero}}:p).ToArray()});
        RejectNativeWitness(zeroNativeEvidence with {Peers=zeroNativeEvidence.Peers.Select((p,i)=>
            i==0?p with {Line=p.Line with {WorkPrice=negativeZero}}:p).ToArray()});
        RejectNativeWitness(zeroNativeEvidence with {Peers=zeroNativeEvidence.Peers.Skip(1).ToArray()});
        var linkedSharedFormula="@"+annexMissing+"+4.125";
        var linkedShared=EditGraphExtra(linkedSharedBefore,sharedId,linkedSharedFormula,session);
        var linkedSharedAck=LinkedApply(linkedShared);
        var linkedSharedAfter=ExtraEditGraph(sharedId);
        Check(linkedSharedAfter.LinkedExtraEvidence!.Positions.Single(p=>p.Id==sharedId).Qty==7.125d &&
            linkedSharedAfter.FixedExtras.Single(l=>l.PositionId==sharedId).Quantity.Equals(SqlWriteValue.From(4.125d)) &&
            linkedSharedAfter.LinkedExtraEvidence.Peers.SequenceEqual(linkedSharedBefore.LinkedExtraEvidence!.Peers),
            "Linked shared formula changed the signed peer or aggregate.");
        var sharedChanged=EditGraphExtra(linkedSharedAfter,sharedId,"@"+annexMissing+"+4.75",session);
        var sharedChangedAck=LinkedApply(sharedChanged);
        var sharedChangedGraph=ExtraEditGraph(sharedId);
        Check(sharedChangedGraph.LinkedExtraEvidence!.Positions.Single(p=>p.Id==sharedId).Qty==7.75d &&
            sharedChangedGraph.LinkedExtraEvidence.Peers.SequenceEqual(linkedSharedBefore.LinkedExtraEvidence!.Peers),
            "Changing a linked shared formula changed signed peer evidence.");
        var sharedCleared=Formula(sharedChangedGraph,session,new SqlServerActs.ActQuantityEdit(sharedId,4.75m,"",false));
        var sharedClearedAck=LinkedApply(sharedCleared);
        Check(ExtraEditGraph(sharedId).FixedExtras.Single(l=>l.PositionId==sharedId) is {Formula:"",Quantity:var sharedPlain} &&
            sharedPlain.Equals(SqlWriteValue.From(4.75d)) &&
            ExtraEditGraph(sharedId).LinkedExtraEvidence!.Peers.SequenceEqual(sharedNativeEvidence.Peers),
            "Clearing a linked shared formula lost native quantity or signed peer.");
        LinkedApply(sharedCleared.CreateInverse(session,sharedClearedAck,Guid.NewGuid()));
        LinkedApply(sharedChanged.CreateInverse(session,sharedChangedAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(ExtraEditGraph(sharedId))==ExtraGraphDigest(linkedSharedAfter),
            "Direct linked shared change/clear inverse lost native evidence.");
        var sharedSourceEdit=Formula(ExtraGraph(),session,new SqlServerActs.ActQuantityEdit(annexMissing,1m,"",false));
        var sharedSourceAck=LinkedApply(sharedSourceEdit);
        var sharedSourceAfter=ExtraEditGraph(sharedId);
        Check(sharedSourceAfter.LinkedExtraEvidence!.Positions.Single(p=>p.Id==sharedId).Qty==8.125d &&
            sharedSourceAfter.FixedExtras.Single(l=>l.PositionId==sharedId).Quantity.Equals(SqlWriteValue.From(5.125d)) &&
            sharedSourceAfter.LinkedExtraEvidence.Peers.SequenceEqual(sharedNativeEvidence.Peers),
            "Ordinary source edit changed signed shared extra evidence.");
        // Clear an ordinary source and its shared extra in one transaction.
        // The signed peer keeps its original quantity and physical line.
        var sharedMixedLine=sharedSourceAfter.FixedExtras.Single(l=>l.PositionId==sharedId);
        var sharedMixedClear=Formula(sharedSourceAfter,session,
            new SqlServerActs.ActQuantityEdit(annexMissing,0m,"",false),
            new SqlServerActs.ActQuantityEdit(sharedId,0m,"",false));
        var sharedMixedPrepared=SqlWriteExecutor.Prepare(sharedMixedClear.Intent,sharedMixedClear);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var rollback=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,rollback,nonce);
            var prior=SqlWritePreparation.Read(conn,rollback,sharedMixedPrepared.ExecutionScope,sharedMixedPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Mixed shared clear requires exact admission.");
            var receipt=sharedMixedClear.Apply(conn,rollback,sharedMixedPrepared.Intent);
            Check(sharedMixedClear.IsStructural &&
                receipt.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.ActLine &&
                    c.Target.Id==sharedMixedLine.LineId && c.Target.Field=="line_exists" &&
                    c.After.Equals(SqlWriteValue.From(false))) &&
                receipt.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position &&
                    c.Target.Id==sharedId && c.Target.Field=="qty" &&
                    c.After.Equals(SqlWriteValue.From(3d))) &&
                !receipt.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position &&
                    c.Target.Id==sharedId && c.Target.Field=="extra_exists"),
                "Mixed shared clear did not preserve the signed peer in one receipt.");
            rollback.Rollback();
        }
        Check(ExtraGraphDigest(ExtraEditGraph(sharedId))==ExtraGraphDigest(sharedSourceAfter),
            "Mixed shared clear rollback changed the original graph.");
        LinkedApply(sharedSourceEdit.CreateInverse(session,sharedSourceAck,Guid.NewGuid()));
        Check(ExtraGraphDigest(ExtraEditGraph(sharedId))==ExtraGraphDigest(linkedSharedAfter),"Shared source inverse failed.");
        var linkedSharedUndo=linkedShared.CreateInverse(session,linkedSharedAck,Guid.NewGuid());
        var linkedSharedUndoAck=LinkedApply(linkedSharedUndo);
        Check(ExtraGraphDigest(ExtraEditGraph(sharedId))==ExtraGraphDigest(linkedSharedBefore),"Linked shared undo failed.");
        var linkedSharedRedo=linkedSharedUndo.CreateInverse(session,linkedSharedUndoAck,Guid.NewGuid());
        var linkedSharedRedoAck=LinkedApply(linkedSharedRedo);
        Check(ExtraGraphDigest(ExtraEditGraph(sharedId))==ExtraGraphDigest(linkedSharedAfter),"Linked shared redo failed.");
        LinkedApply(linkedSharedRedo.CreateInverse(session,linkedSharedRedoAck,Guid.NewGuid()));
        var inconsistentShared=sharedBasis with {Positions=sharedBasis.Positions.Select(p=>
            p.Id==sharedId?p with {Qty=p.Qty+1d}:p).ToArray()};
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,inconsistentShared,sharedId,4m,Guid.NewGuid(),session));
        var sharedPrice=SqlActExtraCommand.Edit(nonce,sharedBasis,sharedId,"S1 shared extra","шт",19m,Guid.NewGuid(),session);
        var sharedPriceAck=ExtraApplied(sharedPrice);
        var sharedPriceAfter=ExtraBasis();
        Check(sharedPriceAfter.Positions.Single(p=>p.Id==sharedId)==sharedBasis.Positions.Single(p=>p.Id==sharedId) &&
            sharedPriceAfter.PeerLines.SequenceEqual(sharedBasis.PeerLines) &&
            sharedPriceAfter.Lines.Single(l=>l.PositionId==sharedId).Price==19d,
            "Shared price changed the signed line.");
        ExtraApplied(sharedPrice.CreateInverse(session,sharedPriceAck,Guid.NewGuid()));
        ExtraApplied(SqlActExtraCommand.SetQuantity(nonce,ExtraBasis(),sharedId,4.125000123456m,
            Guid.NewGuid(),session,"=4.125000123456"));
        void SharedCloneDependency(string sql,long? positionId=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand(sql,conn,tx);
            cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=positionId??sharedId;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        SqlActExtraCommand.Original ProtectedEditBasis(long id)=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,sectionId,protectedEditTarget:id));
        SharedCloneDependency("""
            INSERT dbo.procurement(position_id,note) VALUES(@pos,N'keep shared clone purchase');
            INSERT dbo.positions(system_id,parent_id,name,qty,out_of_kp,[order])
                SELECT system_id,id,N'R03 shared clone child',1,1,[order]+1 FROM dbo.positions WHERE id=@pos;
            """);
        var cloneBasis=ProtectedEditBasis(sharedId);
        // The stored position qty expression still describes the original
        // aggregate 5; the current native aggregate and both resulting
        // positions differ. KS uses the separate native act_line operands.
        Check(cloneBasis.Positions.Single(p=>p.Id==sharedId) is {Copyable:true,Qty:7.125d},
            "Independent position formula must not block native shared split.");
        var cloneChild=cloneBasis.Positions.Single(p=>!p.Root && p.Name=="R03 shared clone child");
        Check(cloneBasis.ProtectedDeletion is {Count:2} &&
            cloneBasis.Positions.Single(p=>p.Id==sharedId) is {Unsafe:true,RetainOnDelete:true},
            "Shared clone requires exact protected procurement evidence.");
        Refuse(()=>SqlActExtraCommand.Edit(nonce,ExtraBasis(),sharedId,"Without proof","шт",14m,Guid.NewGuid(),session));
        var cloneLine=cloneBasis.Lines.Single(l=>l.PositionId==sharedId);
        Refuse(()=>SqlActExtraCommand.Edit(nonce,cloneBasis with {Positions=cloneBasis.Positions.Select(p=>
            p.Id==sharedId?p with {Qty=p.Qty+1d}:p).ToArray()},sharedId,"S1 private extra","шт",14m,Guid.NewGuid(),session));
        var sharedClone=SqlActExtraCommand.Edit(nonce,cloneBasis,sharedId,"S1 private extra","шт",14m,Guid.NewGuid(),session);
        var staleClone=SqlActExtraCommand.Edit(nonce,cloneBasis,sharedId,"Stale clone","шт",14m,Guid.NewGuid(),peer);
        var sharedCloneAck=ExtraApplied(sharedClone);
        var privateId=Await(sharedClone.ReadConfirmedCreatedIdAsync(cs,session,sharedCloneAck));
        var sharedCloneRecovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,sharedClone.Intent);
        Check(sharedCloneRecovered is {State:SqlWriteExecutionState.ConfirmedApplied,Receipt:{GeneratedIdentity:null}} &&
            Await(sharedClone.ReadConfirmedCreatedIdAsync(cs,session,sharedCloneRecovered))==privateId,
            "Shared clone journal recovery resolved a different ID than direct ACK.");
        Check(MatchesActReceipt(sharedClone,sharedClone.Intent,sharedCloneAck,linked[1],extraActId,createdPosition:privateId) &&
            !MatchesActReceipt(sharedClone,sharedClone.Intent,sharedCloneAck,linked[1],extraActId,createdPosition:sharedId),
            "Extra clone receipt lost its exact created identity.");
        var privateAfter=ProtectedEditBasis(sharedId);
        Check(privateAfter.ProtectedDeletion==cloneBasis.ProtectedDeletion &&
            privateAfter.Positions.Single(p=>p.Id==cloneChild.Id)==cloneChild &&
            privateAfter.Positions.Single(p=>p.Id==privateId) is {Unsafe:false,RetainOnDelete:false} &&
            privateId!=sharedId && privateAfter.Positions.Single(p=>p.Id==sharedId).Qty==3d &&
            BitConverter.DoubleToInt64Bits(privateAfter.Positions.Single(p=>p.Id==privateId).Qty)==
                BitConverter.DoubleToInt64Bits(cloneLine.Qty) &&
            privateAfter.Lines.Single(l=>l.PositionId==privateId)==(cloneLine with {PositionId=privateId,Price=14d}) &&
            privateAfter.Positions.Single(p=>p.Id==privateId).Other==cloneBasis.Positions.Single(p=>p.Id==sharedId).Other &&
            privateAfter.Positions.Single(p=>p.Id==sharedId).Other==cloneBasis.Positions.Single(p=>p.Id==sharedId).Other &&
            privateAfter.Positions.Single(p=>p.Id==privateId).Copyable &&
            privateAfter.Positions.Single(p=>p.Id==sharedId).Copyable &&
            privateAfter.PeerLines.SequenceEqual(cloneBasis.PeerLines) &&
            sharedCloneAck.Receipt!.Changes.Any(c=>c.Target.Field=="extra_qty" &&
                c.After.Equals(SqlWriteValue.From(cloneLine.Qty))) &&
            ExtraWrite(staleClone).State==SqlWriteExecutionState.Rejected,
            "Copy-on-write damaged historic extra, rounded its native quantity or accepted a stale clone.");
        var foreignCloneUndoRefused=false;
        try { _=sharedClone.CreateInverse(peer,sharedCloneAck,Guid.NewGuid()); }
        catch(InvalidOperationException) { foreignCloneUndoRefused=true; }
        Check(foreignCloneUndoRefused,"Another session could undo the shared clone.");
        var undoClone=sharedClone.CreateInverse(session,sharedCloneAck,Guid.NewGuid());
        SharedCloneDependency("INSERT dbo.procurement(position_id,note) VALUES(@pos,N'keep new clone link');",privateId);
        var withNewLink=ProtectedEditBasis(sharedId);
        Check(ExtraWrite(undoClone).State==SqlWriteExecutionState.Rejected &&
            ProtectedEditBasis(sharedId).Digest==withNewLink.Digest,
            "Shared clone inverse deleted a new protected link.");
        SharedCloneDependency("DELETE FROM dbo.procurement WHERE position_id=@pos AND note=N'keep new clone link';",privateId);
        Check(ProtectedEditBasis(sharedId).Digest==privateAfter.Digest,"Clone fixture did not restore the postimage.");
        // A rejected operation is fenced; construct a new own inverse from
        // the unchanged confirmed original, not from a new external snapshot.
        undoClone=sharedClone.CreateInverse(session,sharedCloneRecovered,Guid.NewGuid());
        var undoCloneAck=ExtraApplied(undoClone);
        Check(ProtectedEditBasis(sharedId).Digest==cloneBasis.Digest &&
            MatchesActReceipt(undoClone,undoClone.Intent,undoCloneAck,linked[1],extraActId) &&
            undoCloneAck.Receipt!.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.ActLine &&
                c.Target.Id==cloneLine.Id && c.Target.Field=="position_id" &&
                c.Before.Equals(SqlWriteValue.From(privateId)) && c.After.Equals(SqlWriteValue.From(sharedId))),
            "Shared clone inverse failed to restore exact native original or receipt.");
        var redoClone=undoClone.CreateInverse(session,undoCloneAck,Guid.NewGuid());
        var redoCloneAck=ExtraApplied(redoClone);
        var redoId=Await(redoClone.ReadConfirmedCreatedIdAsync(cs,session,redoCloneAck));
        var redoAfter=ProtectedEditBasis(sharedId);
        Check(redoId!=privateId && redoId!=sharedId &&
            redoAfter.Lines.Single(l=>l.PositionId==redoId)==(cloneLine with {PositionId=redoId,Price=14d}) &&
            redoAfter.PeerLines.SequenceEqual(cloneBasis.PeerLines) &&
            redoAfter.Positions.Single(p=>p.Id==redoId).Other==cloneBasis.Positions.Single(p=>p.Id==sharedId).Other &&
            redoAfter.Positions.Single(p=>p.Id==sharedId).Other==cloneBasis.Positions.Single(p=>p.Id==sharedId).Other &&
            redoAfter.ProtectedDeletion==cloneBasis.ProtectedDeletion &&
            MatchesActReceipt(redoClone,redoClone.Intent,redoCloneAck,linked[1],extraActId,createdPosition:redoId) &&
            ExtraWrite(sharedClone.CreateInverse(session,sharedCloneAck,Guid.NewGuid())).State==SqlWriteExecutionState.Rejected,
            "Shared clone redo reused a deleted ID or accepted a stale inverse.");
        privateId=redoId;
        ExtraApplied(SqlActExtraCommand.Delete(nonce,LinkedDeleteBasis(privateId),privateId,Guid.NewGuid(),session));
        SharedCloneDependency("DELETE FROM dbo.procurement WHERE position_id=@pos; DELETE FROM dbo.positions WHERE parent_id=@pos AND name=N'R03 shared clone child';");
        // Recreate this draft's shared reference to exercise detach without cascade.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                VALUES(@act,@pos,2,N'',10.5,0);
                UPDATE dbo.positions SET qty=5 WHERE id=@pos;
                """,conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=extraActId;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=sharedId;
            seed.ExecuteNonQuery();
            tx.Commit();
        }
        SeedExtraFormula(extraActId,sharedId,"@"+annexMissing+"*0+2");
        SeedExtraFormula(linked[4],sharedId,"@"+annexMissing+"*0+3");
        Refuse(()=>Await(SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],linked[4],sectionId,
            linkedDeletionTarget:sharedId)));
        var detachBasis=LinkedDeleteBasis(sharedId);
        var detachLine=detachBasis.Lines.Single(l=>l.PositionId==sharedId);
        var detachProof=new SqlActExtraCommand.DeletionProof(sharedId,detachLine.Id,true,1);
        RefuseDeletionProof(detachProof);
        var detach=SqlActExtraCommand.SetQuantity(nonce,detachBasis,sharedId,0m,Guid.NewGuid(),session);
        var staleDetach=SqlActExtraCommand.Delete(nonce,detachBasis,sharedId,Guid.NewGuid(),peer);
        var detachAck=ExtraApplied(detach);
        var detached=VerifyDeletedExtra(detachProof);
        RefuseDeletionProof(detachProof with {RetainPosition=false});
        RefuseDeletionProof(detachProof with {RemainingReferences=0});
        Check(detached.Positions.Single(p=>p.Id==sharedId)==
                (detachBasis.Positions.Single(p=>p.Id==sharedId) with {Qty=3d}) &&
            detached.Lines.SequenceEqual(detachBasis.Lines.Where(l=>l.Id!=detachLine.Id)) &&
            detached.PeerLines.SequenceEqual(detachBasis.PeerLines) &&
            detachAck.Receipt!.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.ActLine &&
                c.Target.Id==detachLine.Id && c.Target.Field=="extra_exists" && Equals(c.After.Value,false)) &&
            ExtraWrite(detach).AlreadyRecorded && ExtraWrite(staleDetach).State==SqlWriteExecutionState.Rejected,
            "Shared detach changed signed data, lost exact identity evidence or accepted a stale write.");
        // Restore the synthetic historical formula only after checking that
        // the scoped deletion left the signed reference unchanged.
        SeedExtraFormula(linked[4],sharedId,sharedBasis.PeerLines.Single(p=>p.Line.PositionId==sharedId).Line.Formula);
        var clearedExtra=ExtraBasis();
        Check(clearedExtra.Positions.Where(p=>p.Id!=sharedId).SequenceEqual(emptyExtra.Positions) &&
            clearedExtra.Lines.SequenceEqual(emptyExtra.Lines) && clearedExtra.Smr==emptyExtra.Smr,
            "Extra lifecycle changed other rows or SMR.");
        var retainedExtra=AddExtra("R04 protected linked extra",session);
        var retainedId=Await(retainedExtra.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(retainedExtra)));
        void RetainedFixtureSql(string sql,long? positionId=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand(sql,conn,tx);
            cmd.Parameters.Add("@pos",SqlDbType.BigInt).Value=positionId??retainedId;
            cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=sectionId;
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=linked[1];
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        const string protectedSeed="""
            INSERT dbo.procurement(position_id,note) VALUES(@pos,N'keep purchase');
            DECLARE @shipment bigint;
            INSERT dbo.shipments(object_id,number,fixed)
                SELECT object_id,N'R04 protected',1 FROM dbo.contracts WHERE id=@cid;
            SET @shipment=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.shipment_lines(shipment_id,position_id,qty,note)
                VALUES(@shipment,@pos,1,N'keep fixed shipment');
            INSERT dbo.movements(position_id,kind,qty,shipment_id,note)
                VALUES(@pos,N'out',1,@shipment,N'keep movement');
            INSERT dbo.positions(system_id,parent_id,name,qty,out_of_kp)
                VALUES(@system,@pos,N'keep child',1,1);
            """;
        RetainedFixtureSql(protectedSeed);
        var retainedBasis=LinkedDeleteBasis(retainedId);
        Check(retainedBasis.Positions.Single(p=>p.Id==retainedId) is {Unsafe:true,RetainOnDelete:true} &&
            retainedBasis.ProtectedDeletion is {Count:5},"Missing native protected link and fixed shipment header proof.");
        RetainedFixtureSql("UPDATE dbo.positions SET stage_src=@pos WHERE parent_id=@pos;");
        Refuse(()=>LinkedDeleteBasis(retainedId));
        RetainedFixtureSql("UPDATE dbo.positions SET stage_src=NULL WHERE parent_id=@pos;");
        retainedBasis=LinkedDeleteBasis(retainedId);
        var protectedOrderAnchor=CreateMovementProbe("R03 protected order anchor");
        var protectedMoveBefore=ProtectedEditBasis(retainedId);
        Refuse(()=>SqlActExtraCommand.Move(nonce,ExtraBasis(),retainedId,0,protectedOrderAnchor,false,Guid.NewGuid(),session));
        var protectedMove=SqlActExtraCommand.Move(nonce,protectedMoveBefore,retainedId,0,protectedOrderAnchor,false,
            Guid.NewGuid(),session);
        var protectedMoveAck=ExtraApplied(protectedMove);
        var protectedMoveAfter=ProtectedEditBasis(retainedId);
        Check(protectedMoveAfter.ProtectedDeletion==protectedMoveBefore.ProtectedDeletion &&
            protectedMoveAfter.Positions.Single(p=>p.Id==retainedId).Order>
                protectedMoveAfter.Positions.Single(p=>p.Id==protectedOrderAnchor).Order &&
            protectedMoveAfter.Lines.SequenceEqual(protectedMoveBefore.Lines) &&
            protectedMoveAfter.PeerLines.SequenceEqual(protectedMoveBefore.PeerLines),
            "Protected private move changed dependent rows or another act.");
        var protectedMoveUndo=protectedMove.CreateInverse(session,protectedMoveAck,Guid.NewGuid());
        var protectedMoveUndoAck=ExtraApplied(protectedMoveUndo);
        Check(ProtectedEditBasis(retainedId).Digest==protectedMoveBefore.Digest,"Protected move inverse lost native evidence.");
        var protectedMoveRedo=protectedMoveUndo.CreateInverse(session,protectedMoveUndoAck,Guid.NewGuid());
        var protectedMoveRedoAck=ExtraApplied(protectedMoveRedo);
        Check(ProtectedEditBasis(retainedId).Digest==protectedMoveAfter.Digest,"Protected move redo lost native evidence.");
        ExtraApplied(protectedMoveRedo.CreateInverse(session,protectedMoveRedoAck,Guid.NewGuid()));
        ExtraApplied(SqlActExtraCommand.Delete(nonce,ExtraBasis(),protectedOrderAnchor,Guid.NewGuid(),session));
        retainedBasis=LinkedDeleteBasis(retainedId);
        var protectedEditBefore=ProtectedEditBasis(retainedId);
        var protectedEdit=SqlActExtraCommand.Edit(nonce,protectedEditBefore,retainedId,
            "R03 protected edited","компл",16m,Guid.NewGuid(),session);
        var staleProtectedEdit=SqlActExtraCommand.Edit(nonce,protectedEditBefore,retainedId,
            "R03 stale protected edit","шт",17m,Guid.NewGuid(),peer);
        Refuse(()=>SqlActExtraCommand.Edit(nonce,ExtraBasis(),retainedId,"Without proof","шт",16m,Guid.NewGuid(),session));
        var protectedEditAck=ExtraApplied(protectedEdit);
        var protectedEditAfter=ProtectedEditBasis(retainedId);
        Check(protectedEditAfter.ProtectedDeletion==protectedEditBefore.ProtectedDeletion &&
            protectedEditAfter.Positions.Single(p=>p.Id==retainedId) is {Name:"R03 protected edited",Unit:"компл",Price:16d} &&
            protectedEditAfter.Lines.Single(l=>l.PositionId==retainedId).Price==16d,
            "Protected edit changed a linked native row or lost the requested fields.");
        var protectedUndo=protectedEdit.CreateInverse(session,protectedEditAck,Guid.NewGuid());
        var protectedUndoAck=ExtraApplied(protectedUndo);
        Check(ProtectedEditBasis(retainedId).Digest==protectedEditBefore.Digest,"Protected edit own undo lost evidence.");
        var protectedRedo=protectedUndo.CreateInverse(session,protectedUndoAck,Guid.NewGuid());
        var protectedRedoAck=ExtraApplied(protectedRedo);
        Check(ProtectedEditBasis(retainedId).Digest==protectedEditAfter.Digest,"Protected edit own redo lost evidence.");
        ExtraApplied(protectedRedo.CreateInverse(session,protectedRedoAck,Guid.NewGuid()));
        Refuse(()=>SqlActExtraCommand.Delete(nonce,protectedEditBefore,retainedId,Guid.NewGuid(),session));
        Refuse(()=>SqlActExtraCommand.Edit(nonce,ExtraBasis(),retainedId,"Without proof","шт",16m,Guid.NewGuid(),session));
        Refuse(()=>SqlActExtraCommand.Delete(nonce,ExtraBasis(),retainedId,Guid.NewGuid(),session));
        var retainedStale=SqlActExtraCommand.Delete(nonce,retainedBasis,retainedId,Guid.NewGuid(),session);
        RetainedFixtureSql("UPDATE dbo.procurement SET note=N'peer purchase' WHERE position_id=@pos;");
        Check(ExtraWrite(retainedStale).State==SqlWriteExecutionState.Rejected &&
            ExtraWrite(staleProtectedEdit).State==SqlWriteExecutionState.Rejected,
            "Same-count protected reference change was not rejected.");
        retainedBasis=LinkedDeleteBasis(retainedId);
        var staleHeader=SqlActExtraCommand.Delete(nonce,retainedBasis,retainedId,Guid.NewGuid(),session);
        RetainedFixtureSql("UPDATE dbo.shipments SET fixed_by=N'peer fixed header' WHERE id IN (SELECT shipment_id FROM dbo.shipment_lines WHERE position_id=@pos);");
        Check(ExtraWrite(staleHeader).State==SqlWriteExecutionState.Rejected,
            "Same-count fixed shipment header change was not rejected.");
        retainedBasis=LinkedDeleteBasis(retainedId);
        var retainedLine=retainedBasis.Lines.Single(l=>l.PositionId==retainedId);
        var retainedCommand=SqlActExtraCommand.Delete(nonce,retainedBasis,retainedId,Guid.NewGuid(),session);
        var retainedAck=ExtraApplied(retainedCommand);
        var retainedAfter=VerifyDeletedExtra(new(retainedId,retainedLine.Id,true,0,true));
        RefuseDeletionProof(new(retainedId,retainedLine.Id,true,0,false));
        Check(retainedAfter.ProtectedDeletion==retainedBasis.ProtectedDeletion &&
            retainedAfter.Positions.Single(p=>p.Id==retainedId)==
                (retainedBasis.Positions.Single(p=>p.Id==retainedId) with {Qty=0d}) &&
            retainedAfter.Lines.SequenceEqual(retainedBasis.Lines.Where(l=>l.Id!=retainedLine.Id)) &&
            retainedAck.Receipt!.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Id==retainedId && c.Target.Field=="qty" && Equals(c.After.Value,0d)),
            "Deletion changed linked procurement, fixed shipment, movement or child instead of retaining the position.");
        Pass("s1_schema32_act_extra_retains_protected_native_references");
        const string protectedCleanup="""
            DECLARE @shipment bigint=(SELECT shipment_id FROM dbo.shipment_lines WHERE position_id=@pos);
            DELETE FROM dbo.movements WHERE position_id=@pos;
            DELETE FROM dbo.shipment_lines WHERE position_id=@pos;
            DELETE FROM dbo.shipments WHERE id=@shipment;
            DELETE FROM dbo.procurement WHERE position_id=@pos;
            DELETE FROM dbo.positions WHERE parent_id=@pos;
            DELETE FROM dbo.positions WHERE id=@pos;
            """;
        RetainedFixtureSql(protectedCleanup);
        // A numeric or linked expression evaluating to zero follows the
        // old graph recalculation policy. The explicit menu command does not.
        var graphTarget=CreateMovementProbe("R04 graph target");
        var graphMenuTarget=CreateMovementProbe("R04 explicit menu deletion");
        var graphZero=CreateMovementProbe("R04 graph dependent zero");
        var graphRetain=CreateMovementProbe("R04 graph dependent retained");
        long GraphSection()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand("""
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@cid,N'R04 second section',99,N'',N'');
                SELECT CONVERT(bigint,SCOPE_IDENTITY());
                """,conn,tx);
            cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=linked[1];
            var id=Convert.ToInt64(cmd.ExecuteScalar());
            tx.Commit();
            return id;
        }
        var graphSection=GraphSection();
        var graphOther=SqlActExtraCommand.Add(nonce,Await(SqlActExtraCommand.CaptureOwnedSchema32Async(
            cs,nonce,linked[1],extraActId,graphSection)),"R04 cross-section dependent","шт",2m,10m,Guid.NewGuid(),session);
        var graphOtherId=Await(graphOther.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(graphOther)));
        void GraphFixtureSql(string sql)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var cmd=new SqlCommand(sql,conn,tx);
            cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=extraActId;
            cmd.Parameters.Add("@ordinary",SqlDbType.BigInt).Value=annexMissing;
            cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=linked[5];
            cmd.Parameters.Add("@retained",SqlDbType.BigInt).Value=graphRetain;
            cmd.Parameters.Add("@other",SqlDbType.BigInt).Value=graphOtherId;
            cmd.Parameters.Add("@section",SqlDbType.BigInt).Value=graphSection;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        GraphFixtureSql("""
            INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                VALUES(@act,@ordinary,1,N'',11.125,7.25);
            INSERT dbo.procurement(position_id,note) VALUES(@retained,N'keep graph purchase');
            """);
        SeedExtraFormula(extraActId,graphZero,"@"+annexMissing+"*0");
        SeedExtraFormula(extraActId,graphRetain,"@"+annexMissing+"*0");
        // A linked result can carry twelve native decimal digits while
        // the position aggregate remains rounded once to six places.
        GraphFixtureSql("""
            UPDATE dbo.act_lines SET qty=2.123456499999 WHERE act_id=@act AND position_id=@other;
            UPDATE dbo.positions SET qty=2.123456 WHERE id=@other;
            """);
        SeedExtraFormula(extraActId,graphOtherId,"@"+annexMissing+"*0+3");
        SeedExtraFormula(extraActId,annexMissing,"@"+linked[5]+"*0+1000000000");
        SqlActExtraCommand.Original GraphDeleteBasis(string expression="")=>Await(
            SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,sectionId,
                linkedDeletionTarget:graphTarget,captureFormulaEffects:true,deletionInputFormula:expression));
        Refuse(()=>GraphDeleteBasis()); // Remaining KP blocks the entire graph, not just one dependent row.
        var menuBasis=LinkedDeleteBasis(graphMenuTarget);
        var menuAck=ExtraApplied(SqlActExtraCommand.Delete(nonce,menuBasis,graphMenuTarget,Guid.NewGuid(),session));
        var afterMenu=LinkedDeleteBasis(graphTarget);
        Check(menuAck.Receipt!.Changes.Count==2 &&
            afterMenu.Lines.SequenceEqual(menuBasis.Lines.Where(l=>l.PositionId!=graphMenuTarget)),
            "Explicit deletion unexpectedly recalculated a stale unrelated formula.");
        SeedExtraFormula(extraActId,annexMissing,"@"+linked[5]+"*0+0.5");
        Refuse(()=>GraphDeleteBasis("@"+annexMissing+"*0+1")); // Positive linked quantity is not deletion.
        var graphExpression="@"+annexMissing+"*0";
        var graphBasis=GraphDeleteBasis(graphExpression);
        Check(graphBasis.FormulaDeletion is {Edits.Count:4},"The old calculator's complete dependent plan was not captured.");
        Refuse(()=>SqlActExtraCommand.SetQuantity(nonce,graphBasis,graphTarget,0m,Guid.NewGuid(),session,"@"+annexMissing+"*0+0"));
        var staleGraphDelete=SqlActExtraCommand.SetQuantity(nonce,graphBasis,graphTarget,0m,Guid.NewGuid(),peer,graphExpression);
        GraphFixtureSql("UPDATE dbo.procurement SET note=N'peer graph purchase' WHERE position_id=@retained;");
        Check(ExtraWrite(staleGraphDelete).State==SqlWriteExecutionState.Rejected &&
            LinkedDeleteBasis(graphTarget).Lines.Any(l=>l.PositionId==graphTarget),
            "Stale graph proof partially deleted the requested row.");
        graphBasis=GraphDeleteBasis(graphExpression);
        var graphCommand=SqlActExtraCommand.SetQuantity(nonce,graphBasis,graphTarget,0m,Guid.NewGuid(),session,graphExpression);
        var graphPeer=SqlActExtraCommand.SetQuantity(nonce,graphBasis,graphTarget,0m,Guid.NewGuid(),peer,graphExpression);
        // Rollback-only faults after dependent UPDATE and terminal journal INSERT:
        // the same native readback must reject both same-count price changes.
        var graphPrepared=SqlWriteExecutor.Prepare(graphCommand.Intent,graphCommand);
        foreach(var journalFault in new[]{false,true})
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,graphPrepared.ExecutionScope,graphPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Formula deletion fault requires exact admission.");
            var dependentId=graphBasis.Lines.Single(l=>l.PositionId==annexMissing).Id
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand(journalFault?$"""
                CREATE TRIGGER dbo.s1_fixture_extra_delete_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.act_lines SET price=price+1 WHERE id={dependentId};
                END;
                """:$"""
                CREATE TRIGGER dbo.s1_fixture_extra_formula_collateral ON dbo.act_lines AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 RETURN;
                    IF NOT UPDATE(qty) RETURN;
                    UPDATE l SET price=l.price+1
                    FROM dbo.act_lines l JOIN inserted i ON i.id=l.id WHERE l.id={dependentId};
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=graphCommand.ApplyAndRecord(conn,fault,graphPrepared.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Изменены посторонние строки или финансовые реквизиты КС.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Formula deletion accepted unjournaled native price collateral. Journal fault: "+journalFault);
            Check(GraphDeleteBasis(graphExpression).Digest==graphBasis.Digest,
                "Rollback of formula deletion did not restore all graph rows and protected links.");
        }
        var graphAck=ExtraApplied(graphCommand);
        var deleteGraphAfter=LinkedDeleteBasis(graphTarget);
        var otherAfter=Await(SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,graphSection,
            linkedDeletionTarget:graphOtherId));
        var graphOrdinaryBefore=graphBasis.Lines.Single(l=>l.PositionId==annexMissing);
        Check(deleteGraphAfter.Lines.All(l=>l.PositionId!=graphTarget && l.PositionId!=graphZero && l.PositionId!=graphRetain) &&
            deleteGraphAfter.Positions.All(p=>p.Id!=graphTarget && p.Id!=graphZero) &&
            deleteGraphAfter.Positions.Single(p=>p.Id==graphRetain).Qty==0d &&
            deleteGraphAfter.Lines.Single(l=>l.PositionId==annexMissing)==(graphOrdinaryBefore with {Qty=0.5d}) &&
            otherAfter.Positions.Single(p=>p.Id==graphOtherId).Qty==3d &&
            otherAfter.Lines.Single(l=>l.PositionId==graphOtherId).Qty==3d &&
            deleteGraphAfter.PeerLines.SequenceEqual(graphBasis.PeerLines) &&
            graphAck.Receipt!.Changes.Count==9 &&
            ExtraWrite(graphCommand).AlreadyRecorded && ExtraWrite(graphPeer).State==SqlWriteExecutionState.Rejected,
            "Atomic formula deletion lost ordinary prices, cross-section values, protected rows, exact receipt or replay.");
        Pass("s1_schema32_act_extra_zero_recalculates_complete_exact_formula_graph");
        // The second zero-input batch removes an ordinary formula line but
        // must never delete its estimate position or historical peer rows.
        // Clear the cross-section extra's linked formula before using Add.
        SeedExtraFormula(extraActId,graphOtherId,"");
        var ordinaryZeroTarget=CreateMovementProbe("R04 ordinary zero dependent");
        SeedExtraFormula(extraActId,annexMissing,"@"+linked[5]+"*0");
        var ordinaryZeroBasis=Await(SqlActExtraCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId,
            sectionId,linkedDeletionTarget:ordinaryZeroTarget,captureFormulaEffects:true));
        var ordinaryZeroLine=ordinaryZeroBasis.Lines.Single(l=>l.PositionId==annexMissing);
        var ordinaryZeroAck=ExtraApplied(SqlActExtraCommand.SetQuantity(nonce,ordinaryZeroBasis,
            ordinaryZeroTarget,0m,Guid.NewGuid(),session));
        var ordinaryZeroAfter=ExtraBasis();
        Check(ordinaryZeroAfter.Lines.All(l=>l.Id!=ordinaryZeroLine.Id) &&
            ordinaryZeroAck.Receipt!.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.ActLine &&
                c.Target.Id==ordinaryZeroLine.Id && c.Target.Field=="line_exists" && Equals(c.After.Value,false)) &&
            ordinaryZeroAck.Receipt.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Position || c.Target.Id!=annexMissing),
            "Dependent ordinary zero removed the estimate position or failed to prove line absence.");
        Pass("s1_schema32_act_extra_zero_removes_only_ordinary_act_line");
        // Remove synthetic probes without changing the existing signed peer.
        GraphFixtureSql("""
            DELETE FROM dbo.act_lines WHERE act_id=@act AND position_id IN(@ordinary,@other);
            DELETE FROM dbo.procurement WHERE position_id=@retained;
            DELETE FROM dbo.positions WHERE id IN(@retained,@other);
            DELETE FROM dbo.systems WHERE id=@section;
            """);
        var wholeExtra=AddExtra("Whole act owned extra",session);
        var wholeAck=ExtraApplied(wholeExtra);
        var wholeId=Await(wholeExtra.ReadConfirmedCreatedIdAsync(cs,session,wholeAck));
        var wholeProtected=AddExtra("Whole act protected extra",session);
        var wholeProtectedId=Await(wholeProtected.ReadConfirmedCreatedIdAsync(cs,session,ExtraApplied(wholeProtected)));
        RetainedFixtureSql(protectedSeed,wholeProtectedId);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("""
                INSERT dbo.act_lines(act_id,position_id,qty,qty_formula,price,work_price)
                VALUES(@act,@pos,2,N'',10.5,0);
                UPDATE dbo.positions SET qty=5 WHERE id=@pos;
                """,conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=extraActId;
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=sharedId;
            seed.ExecuteNonQuery();
            tx.Commit();
        }
        var wholeBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId));
        var wholeCascade=Await(SqlActLifecycleCommand.CaptureDeletionExtrasAsync(cs,nonce,wholeBasis));
        Check(wholeCascade.Ids.Count==3 && wholeCascade.Ids.Contains(wholeId) && wholeCascade.Ids.Contains(sharedId) &&
            wholeCascade.Ids.Contains(wholeProtectedId) && wholeCascade.ProtectedLinks is { Count:5 },
            "Whole-act deletion missed extra or protected membership.");
        var wholeDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,wholeBasis,Guid.NewGuid(),session,wholeCascade);
        // A changed signed peer must invalidate the reviewed cascade, even when the current draft is untouched.
        void SeedWholePeerPrice(double price)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var seed=new SqlCommand("UPDATE dbo.act_lines SET price=@price WHERE act_id=@act AND position_id=@pos",conn,tx);
            seed.Parameters.Add("@act",SqlDbType.BigInt).Value=linked[4];
            seed.Parameters.Add("@pos",SqlDbType.BigInt).Value=sharedId;
            seed.Parameters.Add("@price",SqlDbType.Float).Value=price;
            Check(seed.ExecuteNonQuery()==1,"Missing signed peer in whole deletion fixture.");
            tx.Commit();
        }
        RetainedFixtureSql("UPDATE dbo.procurement SET note=N'changed whole purchase' WHERE position_id=@pos;",wholeProtectedId);
        Check(Lifecycle(wholeDelete).State==SqlWriteExecutionState.Rejected,
            "Same-count protected reference change admitted whole-act deletion.");
        RetainedFixtureSql("UPDATE dbo.procurement SET note=N'keep purchase' WHERE position_id=@pos;",wholeProtectedId);
        SeedWholePeerPrice(8.75d);
        Check(Lifecycle(wholeDelete).State==SqlWriteExecutionState.Rejected && ExtraBasis().Positions.Any(p=>p.Id==wholeId),
            "Stale whole-act extra cascade deleted the draft.");
        SeedWholePeerPrice(8.5d);
        // Full-act removal drops own formulas but preserves the signed peer's
        // exact ordinary-source formula and all protected linked rows.
        var wholeOwnFormula="@"+linked[5]+"*0+2";
        var wholePeerFormula="@"+linked[5]+"*0+3";
        SeedExtraFormula(extraActId,wholeProtectedId,wholeOwnFormula);
        SeedExtraFormula(linked[4],sharedId,wholePeerFormula);
        wholeBasis=Await(SqlActSignatureCommand.CaptureOwnedSchema32Async(cs,nonce,linked[1],extraActId));
        wholeCascade=Await(SqlActLifecycleCommand.CaptureDeletionExtrasAsync(cs,nonce,wholeBasis));
        Check(wholeCascade.OwnDeletedLines!.Single(l=>l.PositionId==wholeProtectedId).Formula==wholeOwnFormula &&
            wholeCascade.PeerLines.Single(p=>p.Line.PositionId==sharedId).Line.Formula==wholePeerFormula,
            "Whole-act deletion lost exact linked formula evidence.");
        wholeDelete=SqlActLifecycleCommand.DeleteOwnedSchema32(nonce,wholeBasis,Guid.NewGuid(),session,wholeCascade);
        // The journal itself is part of the transaction. Rehearse late
        // changes to both a retained purchase and the signed peer, then
        // prove rollback restored the exact reviewed cascade before retry.
        var wholePrepared=SqlWriteExecutor.Prepare(wholeDelete.Intent,wholeDelete);
        foreach(var mutation in new[]{
            $"UPDATE dbo.procurement SET note=N'whole journal collateral' WHERE position_id={wholeProtectedId}",
            $"UPDATE dbo.act_lines SET price=price+1 WHERE act_id={linked[4]} AND position_id={sharedId}"})
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            Check(SqlWritePreparation.Read(conn,fault,wholePrepared.ExecutionScope,wholePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                "Whole deletion journal fault requires exact admission.");
            using var trigger=new SqlCommand(
                "CREATE TRIGGER dbo.s1_fixture_whole_delete_journal ON dbo.gmc_write_operations AFTER INSERT AS "+
                "BEGIN SET NOCOUNT ON; "+mutation+"; END;",conn,fault);
            trigger.ExecuteNonQuery();
            var rejected=false;
            try { _=wholeDelete.ApplyAndRecordDeletion(conn,fault,wholeDelete.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Удаление КС изменило связанные доппозиции или чужие строки.")
            { rejected=true; }
            finally { fault.Rollback(); }
            Check(rejected,"Whole deletion accepted late journal collateral.");
            Check(Await(SqlActLifecycleCommand.CaptureDeletionExtrasAsync(cs,nonce,wholeBasis)).Digest==wholeCascade.Digest,
                "Whole deletion rollback did not restore reviewed draft and cascade.");
        }
        var wholeDeleteAck=Lifecycle(wholeDelete);
        Check(MatchesActReceipt(wholeDelete,wholeDelete.Intent,wholeDeleteAck,linked[1],extraActId),
            "Whole-act deletion receipt mismatch.");
        Check(SqlWriteReceipt.IsConfirmed(session,wholeDelete.Intent,wholeDeleteAck),"Whole extra draft deletion failed.");
        var wholeAfter=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlActExtraCommand.ReadDeletionCascade(conn,tx,linked[1],extraActId,wholeCascade.Ids,ct),default));
        wholeCascade.VerifyAfter(wholeAfter);
        Check(wholeAfter.Positions.Count==2 && wholeAfter.Positions.Single(p=>p.Id==sharedId).Qty==3d &&
            wholeAfter.Positions.Single(p=>p.Id==wholeProtectedId) is { Qty:0d,RetainOnDelete:true } &&
            wholeAfter.Positions.All(p=>p.Id!=wholeId) &&
            wholeAfter.PeerLines.SequenceEqual(wholeCascade.PeerLines) &&
            wholeAfter.ProtectedLinks==wholeCascade.ProtectedLinks &&
            wholeDeleteAck.Receipt!.Changes.Any(ch=>ch.Target.Id==wholeProtectedId &&
                ch.Target.Entity==SqlWriteEntity.Position && ch.Target.Field=="qty" && Equals(ch.After.Value,0d)),
            "Whole-act deletion damaged signed history or protected linked rows.");
        RetainedFixtureSql(protectedCleanup,wholeProtectedId);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var clean=new SqlCommand("DELETE dbo.act_lines WHERE position_id=@pos AND act_id=@signed; DELETE dbo.positions WHERE id=@pos",conn,tx);
            clean.Parameters.Add("@signed",SqlDbType.BigInt).Value=linked[4];
            clean.Parameters.Add("@pos",SqlDbType.BigInt).Value=sharedId;
            clean.ExecuteNonQuery();
            tx.Commit();
        }
        Pass("s1_schema32_act_extra_add_edit_order_delete_own_inverse_and_stale_peer");
        var adjustedDelayed=Adjustment(AdjustmentBasis(),"total",1m);
        var delayedRate=ContractRate(ContractRateBasis(),5m);
        Pass("s1_schema32_contract_discount_inheritance_protected_acts_exact_receipts_and_adjusted_editors");
        Pass("s1_schema32_act_adjustments_discount_manual_total_reset_sections_and_peer_conflict");
        Pass("s1_schema32_ks_group_exact_order_deductions_rename_dissolve_merge_transfer_signed_peer_conflict_and_replay");
        SqlSchema32ActLifecycleCoverageChecks.Verify(cs,nonce,session,linked[0],linked[1],linked[2]);
        Pass("s1_schema32_full_legal_act_lifecycle_r4_metadata_native_peers_and_own_properties_inverse");
        return new(outcomes.ToArray(),redo,delayedCharge,qtyRedo,delayedQty,
            sign,delayedSignature,create,delayedCreation,orderGroup,groupDelayed,props,delayedProps,adjust,adjustedDelayed,ownRate,delayedRate);
    }
}
