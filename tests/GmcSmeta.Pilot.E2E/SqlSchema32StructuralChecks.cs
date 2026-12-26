using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Owned synthetic structural and SAFE SMR rehearsals. No ordinary
/// application activation, no actual migrated database, no legacy fallback.</summary>
internal static partial class SqlSchema32StructuralChecks
{
    internal sealed record RecoveryPair(SqlWriteIntent ConfirmedIntent, SqlWriteIntent DelayedIntent, ISqlWriteAdapter DelayedAdapter);
    internal sealed record Result(string[] Outcomes, RecoveryPair[] Recovery);

    internal static Result Run(string cs,string nonce,Guid epoch,Guid session,Guid peer,
        int contract,long row,int foreignContract,long foreignRow,int signedContract,long signedRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlSmrModeOriginal Mode()=>Await(SqlSmrModeOriginal.CaptureOwnedSchema32Async(cs,nonce,contract));
        SqlSystemSmrTransferOriginal Transfer()=>Await(SqlSystemSmrTransferOriginal.CaptureOwnedSchema32Async(cs,nonce,contract));
        SqlSectionRenameOriginal Section(long doc,long position)
        {
            var system=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                using var cmd=new SqlCommand("SELECT system_id FROM dbo.positions WHERE id=@position",conn,tx);
                cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position;
                return Convert.ToInt64(cmd.ExecuteScalar());
            },default));
            return Await(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,nonce,doc,system));
        }
        SqlSectionRenameOriginal RenameOriginal()=>Section(contract,row);
        SqlSmrModeCommand SetMode(SqlSmrModeOriginal original,string mode)=>
            SqlSmrModeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,mode);
        SqlSystemSmrTransferCommand Move(SqlSystemSmrTransferOriginal original)=>
            SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,Guid.NewGuid());
        SqlSectionRenameCommand Rename(SqlSectionRenameOriginal original,string name)=>
            SqlSectionRenameCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,name);
        // Only this isolated synthetic fixture deliberately introduces malformed
        // or out-of-band evidence. After installing the business guards, even
        // test DML needs owned provenance, a fresh operation and the shared
        // protocol barrier. Never disable a trigger or manufacture an ACK.
        void AdmitFixtureDrift(SqlConnection conn,SqlTransaction tx,string kind,long owner)
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var operation=Guid.NewGuid();
            var intent=new SqlWriteIntent(operation,peer,kind,
                [new(new(SqlWriteEntity.Contract,owner,"fixture_drift"),SqlWriteValue.From(null),SqlWriteValue.From(true))],
                protocolEpoch:epoch);
            SqlWriteScopeLocks.Acquire(conn,tx,new([
                new(SqlWriteScopeKey.ForOperation(operation),SqlWriteLockMode.Exclusive),
                new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,owner,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)
            ]));
            using var admission=new SqlCommand { Connection=conn,Transaction=tx };
            SqlWriteProtocolAdmission.AppendEnter(admission,intent,schema32FixtureNonce:nonce);
            admission.ExecuteNonQuery();
        }
        SqlWriteExecutionResult Execute(SqlWriteIntent i,ISqlWriteAdapter a)=>SqlWriteExecutor.Execute(cs,i,a);
        SqlWriteExecutionResult Applied(SqlWriteIntent i,ISqlWriteAdapter a)
        {
            var result=Execute(i,a);
            Check(SqlWriteReceipt.IsConfirmed(i.ClientSessionId,i,result),"Structural write failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void Numeric(string input)
        {
            var o=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,row)],SqlPositionNumericField.WorkSell)[0];
            var cmd=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,o,Guid.NewGuid(),peer,input);
            Applied(cmd.Intent,cmd);
        }
        void Article(decimal value)
        {
            var o=Await(SqlTotalsArticleOriginal.CaptureOwnedSchema32Async(cs,nonce,contract));
            var cmd=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,o,Guid.NewGuid(),peer,
                new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.SmrAmount]=value});
            Applied(cmd.Intent,cmd);
        }

        var basis=Mode();
        Check(basis.ProtocolEpoch==epoch && basis.Snapshot.CurrentMode=="sum" && basis.Preview("pos").Allowed,
            "Expected zero-money SAFE fixture.");
        var mode=SetMode(basis,"pos");
        var renameBasis=RenameOriginal();
        var rename=Rename(renameBasis,"S1 renamed");
        Check(Execute(mode.Intent,mode).State==SqlWriteExecutionState.Rejected &&
            Execute(rename.Intent,rename).State==SqlWriteExecutionState.Rejected,"Disabled structural kind executed.");
        Numeric("12.5");
        var transfer=Move(Transfer());
        Check(Execute(transfer.Intent,transfer).State==SqlWriteExecutionState.Rejected,"Disabled system transfer executed.");
        Numeric("");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE protocol_version=2 AND enabled=0
                AND kind IN (N'fixture32_smr_mode_safe',N'fixture32_smr_system_transfer',N'fixture32_section_rename');
                """,conn,tx);
            Check(enable.ExecuteNonQuery()==3,"Missing structural fixture registrations.");
            tx.Commit();
        }
        // Recreate from the exact current original; no implicit retry of a rejected intent.
        basis=Mode();
        mode=SetMode(basis,"pos");
        var same=SqlSchema32NoteCommand.Create(nonce,SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row)])[0],
            Guid.NewGuid(),peer,"structural scope same");
        var foreign=SqlSchema32NoteCommand.Create(nonce,SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)foreignContract,foreignRow)])[0],
            Guid.NewGuid(),peer,"structural scope foreign");
        var scope=mode.PrepareScope(mode.Intent);
        Check(scope.ConflictsWith(same.PrepareScope(same.Intent)) && !scope.ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "SMR mode scope not contract-local.");
        Applied(same.Intent,same);
        var snap=Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,contract));
        var gate=new SqlNoteFeedPublicationGate(snap.View,snap.Cursor);
        // Fault injection stays inside an admitted owned transaction and
        // is rolled back, including trigger DDL. Keep the aggregate unchanged
        // in one case to prove exact root evidence, not just totals.
        SqlSmrModeOriginal ModeCollateral()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlSmrModeOriginal.Read(conn,tx,contract,ct,schema32Fixture:true,captureCollateral:true),default));
        foreach(var faultKind in new[]{"mode","formula","article","note","journal-mode","journal-note","journal-system"})
        {
            var faultBasis=ModeCollateral();
            var faultMode=SetMode(faultBasis,"pos");
            var prepared=SqlWriteExecutor.Prepare(faultMode.Intent,faultMode);
            using(var faultConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var fault=faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn,fault,nonce);
                var prior=SqlWritePreparation.Read(faultConn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"SAFE mode fault requires fresh intent.");
                var journalFault=faultKind.StartsWith("journal-",StringComparison.Ordinal);
                var mutation=faultKind switch
                {
                    "mode" => "UPDATE c SET smr_mode=N'sum' FROM dbo.contracts c JOIN inserted i ON i.contract_id=c.id WHERE i.entity=N'contract';",
                    "formula" => "UPDATE p SET formulas=CASE WHEN DATALENGTH(p.formulas)=6 AND p.formulas=N'{ }' THEN N'{}' ELSE N'{ }' END FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN inserted i ON i.contract_id=sy.contract_id WHERE i.entity=N'contract' AND p.parent_id IS NULL AND p.out_of_kp=0;",
                    "note" => "UPDATE c SET transport_note=COALESCE(c.transport_note,N'')+N' ' FROM dbo.contracts c JOIN inserted i ON i.contract_id=c.id WHERE i.entity=N'contract';",
                    "article" => "UPDATE c SET other_cost=CASE WHEN c.other_cost=999 THEN 998 ELSE 999 END FROM dbo.contracts c JOIN inserted i ON i.contract_id=c.id WHERE i.entity=N'contract';",
                    "journal-mode" => FormattableString.Invariant($"UPDATE dbo.contracts SET smr_mode=N'sum' WHERE id={contract};"),
                    "journal-note" => FormattableString.Invariant($"UPDATE dbo.contracts SET transport_note=COALESCE(transport_note,N'')+N' ' WHERE id={contract};"),
                    "journal-system" => FormattableString.Invariant($"UPDATE dbo.systems SET smr_amount=ISNULL(smr_amount,0)+1 WHERE contract_id={contract};"),
                    _ => throw new InvalidOperationException("Unknown mode fault.")
                };
                var triggerTable=journalFault?"dbo.gmc_write_operations":"dbo.change_log";
                var operationGuard=journalFault?FormattableString.Invariant($"IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{faultMode.Intent.OperationId:D}') BEGIN "):"";
                using var trigger=new SqlCommand("CREATE TRIGGER dbo.s1_fixture_safe_mode_fault ON "+triggerTable+
                    " AFTER INSERT AS BEGIN SET NOCOUNT ON; "+operationGuard+mutation+(journalFault?" END;":"")+" END;",faultConn,fault);
                trigger.ExecuteNonQuery();
                var refused=false;
                try { _=faultMode.ApplyAndRecord(faultConn,fault,faultMode.Intent); }
                catch(SqlWriteDependencyException ex) when(ex.Message=="SAFE SMR verification changed native mode or protected financial evidence.")
                {
                    refused=SqlWriteReceiptStore.Lookup(faultConn,fault,faultMode.Intent).State==SqlWriteJournalState.Recorded;
                }
                finally { fault.Rollback(); }
                Check(refused,"SAFE mode accepted post-audit "+faultKind+" mutation.");
            }
            var restored=ModeCollateral();
            Check(faultBasis.SameEvidence(restored) && faultBasis.SameCollateral(restored) &&
                faultBasis.Identity.TransportNote!.Equals(restored.Identity.TransportNote) &&
                SqlTotalsArticlePolicy.Articles.All(a=>faultBasis.Identity.Value(a).Equals(restored.Identity.Value(a))),
                "Faulted SAFE mode retained business changes.");
        }
        Pass("s1_schema32_safe_mode_rejects_post_audit_native_financial_drift");
        Pass("s1_schema32_safe_mode_rejects_terminal_journal_native_financial_drift");
        var ack=Applied(mode.Intent,mode);
        Check(Mode().Snapshot.CurrentMode=="pos" && ack.Receipt?.Changes.Count==1,"SAFE mode did not persist.");
        var refresh=Await(snap.ReadNextOwnedSchema32Async(cs,nonce,gate.TryBegin()!));
        Check(refresh.Next is null && refresh.Readback.State==SqlNoteFeedRefreshState.RequiresResync && gate.Reject(refresh.Readback),
            "Mode switch must invalidate old financial context.");
        gate.Close();
        var undo=mode.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(undo.Intent,undo);
        var redo=undo.CreateInverse(session,undone,Guid.NewGuid());
        Applied(redo.Intent,redo);
        Check(Mode().Snapshot.CurrentMode=="pos","SAFE mode redo failed.");
        var restore=SetMode(Mode(),"sum");
        Applied(restore.Intent,restore);
        var stale=SetMode(Mode(),"pos");
        Article(99m);
        Check(Execute(stale.Intent,stale).State==SqlWriteExecutionState.Rejected,"Stale mode evidence accepted.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "Stale mode evidence was not fenced.");
        Article(0m);
        Check(Execute(stale.Intent,stale).State==SqlWriteExecutionState.ConfirmedFenced,"Fenced mode replayed.");
        Pass("s1_schema32_safe_mode_exact_history_scope_and_financial_resync");
        // Prepare the delayed SAFE operation while the zero-money proof is
        // still valid. Later work_sell changes intentionally invalidate it.
        var delayedMode=SetMode(Mode(),"pos");

        Numeric("12.5");
        var transferBasis=Transfer();
        transfer=Move(transferBasis);
        Check(transferBasis.Systems==1 && transferBasis.Total==25m,"Unexpected transfer source.");
        // Audit triggers run after the system UPDATE and mode OUTPUT. They
        // must not be able to create a successful but false transfer receipt.
        var transferFault=Move(transferBasis);
        var transferPrepared=SqlWriteExecutor.Prepare(transferFault.Intent,transferFault);
        using(var transferConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=transferConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(transferConn,fault,nonce);
            var prior=SqlWritePreparation.Read(transferConn,fault,transferPrepared.ExecutionScope,transferPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Transfer fault requires fresh intent.");
            using var trigger=new SqlCommand("""
                CREATE TRIGGER dbo.s1_fixture_transfer_after_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE sy SET smr_amount=999 FROM dbo.systems sy
                    WHERE sy.smr_amount=25 AND EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=sy.contract_id AND i.entity=N'contract');
                END;
                """,transferConn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=transferFault.Apply(transferConn,fault,transferFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="SMR transfer verification changed a selected system amount.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"SMR transfer accepted post-audit changed system amount.");
        }
        var restoredTransfer=Transfer();
        Check(restoredTransfer.Identity.SmrMode.Equals(transferBasis.Identity.SmrMode) &&
            restoredTransfer.Entries.Select(entry=>entry.Original).SequenceEqual(transferBasis.Entries.Select(entry=>entry.Original)),
            "Faulted transfer changed mode or system amount.");
        Pass("s1_schema32_system_smr_transfer_rejects_post_audit_amount");
        snap=Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,contract));
        gate=new SqlNoteFeedPublicationGate(snap.View,snap.Cursor);
        var transferAck=Applied(transfer.Intent,transfer);
        Check(transferAck.Receipt?.Changes.Count==2 && Transfer().Identity.SmrMode.Value as string=="systems",
            "System transfer lost mode or system amount.");
        var current=Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,contract));
        Check(current.Summary.DocumentTotals?.Smr==25m,"System transfer not in canonical totals.");
        refresh=Await(snap.ReadNextOwnedSchema32Async(cs,nonce,gate.TryBegin()!));
        Check(refresh.Next is null && refresh.Readback.State==SqlNoteFeedRefreshState.RequiresResync && gate.Reject(refresh.Readback),
            "Transfer must invalidate financial context.");
        gate.Close();
        // Manual system amounts use the same admitted adapter and native
        // scalar DML, including an unpriced system not selected by transfer.
        // Fixture setup/cleanup remains under the owned protocol guard.
        long unpricedSystem;
        using(var setup=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=setup.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(setup,tx,SqlSystemSmrTransferCommand.FixtureKind,contract);
            using var insert=new SqlCommand("""
                SET NOCOUNT ON;
                DECLARE @actual TABLE(id bigint PRIMARY KEY);
                INSERT dbo.systems(contract_id,name,[order],smr_amount,heading,source_num)
                    OUTPUT inserted.id INTO @actual VALUES(@doc,N'S1 direct unpriced system',999,NULL,N'',N'');
                SELECT id FROM @actual;
                """,setup,tx);
            insert.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            unpricedSystem=Convert.ToInt64(insert.ExecuteScalar());
            tx.Commit();
        }
        var pricedSystem=transferBasis.Entries.Single().Id;
        SqlSystemSmrTransferOriginal Direct(long id)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlSystemSmrTransferOriginal.Read(conn,tx,contract,ct,
                schema32Fixture:true,directSystemId:id),default));
        SqlSystemSmrTransferCommand DirectEdit(SqlSystemSmrTransferOriginal original,decimal? value,Guid owner)=>
            SqlSystemSmrTransferCommand.CreateOwnedDirect(nonce,original,Guid.NewGuid(),owner,value);
        var pricedOriginal=Direct(pricedSystem);
        var unpricedOriginal=Direct(unpricedSystem);
        Check(pricedOriginal.Entries.Single().Original.Equals(SqlWriteValue.From(25d)) &&
            unpricedOriginal.Entries.Single().Original.Value is null &&
            Transfer().Entries.All(entry=>entry.Id!=unpricedSystem),
            "Direct original lost native amount or unpriced system.");
        var directEdit=DirectEdit(pricedOriginal,31.25m,session);
        // An independent ordinary system must not hide a foreign act line
        // or a position-level stage edge behind an unchanged system header.
        foreach(var link in new[]{"incoming-stage","outgoing-stage","foreign-act"})
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlSystemSmrTransferCommand.FixtureKind,contract);
            using var seed=new SqlCommand(link switch
            {
                "incoming-stage"=>"UPDATE dbo.positions SET stage_src=@source WHERE id=@foreignRow;",
                "outgoing-stage"=>"UPDATE dbo.positions SET stage_src=@foreignRow WHERE id=@source;",
                _=>"""
                    INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                        VALUES(@foreignContract,N'S1 direct amount foreign act','20261215','20261201','20261215',1);
                    INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                        VALUES(CONVERT(bigint,SCOPE_IDENTITY()),@source,1,2,3);
                    """
            },conn,tx);
            seed.Parameters.Add("@source",SqlDbType.BigInt).Value=row;
            seed.Parameters.Add("@foreignRow",SqlDbType.BigInt).Value=foreignRow;
            seed.Parameters.Add("@foreignContract",SqlDbType.BigInt).Value=foreignContract;
            seed.ExecuteNonQuery();
            var unrelated=SqlSystemSmrTransferOriginal.Read(conn,tx,contract,
                schema32Fixture:true,directSystemId:unpricedSystem);
            Check(unrelated.Entries.Single().Original.Value is null,"Unrelated direct system was refused.");
            var refused=false;
            try { _=directEdit.Apply(conn,tx,directEdit.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Система отсутствует или изменила принадлежность.")
            { refused=true; }
            Check(refused,"Direct SMR amount admitted a position-level dependency: "+link);
            tx.Rollback();
        }
        Check(Direct(pricedSystem).Entries.Single().Original.Equals(pricedOriginal.Entries.Single().Original),
            "Rollback-only position links changed the system amount.");
        var peerEdit=DirectEdit(unpricedOriginal,7.5m,peer);
        Check(directEdit.Intent.Changes.Count==1 &&
            directEdit.Intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.System,pricedSystem,"smr_amount") &&
            !directEdit.PrepareScope(directEdit.Intent).ConflictsWith(peerEdit.PrepareScope(peerEdit.Intent)) &&
            !directEdit.PrepareScope(directEdit.Intent).ConflictsWith(same.PrepareScope(same.Intent)),
            "Direct system scopes are not independent or own a mode write.");
        var staleDirect=DirectEdit(pricedOriginal,55m,peer);
        var directSnapshot=Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,contract));
        var directGate=new SqlNoteFeedPublicationGate(directSnapshot.View,directSnapshot.Cursor);
        var directAck=Applied(directEdit.Intent,directEdit);
        var peerAck=Applied(peerEdit.Intent,peerEdit);
        Check(directAck.Receipt?.Changes.Count==1 &&
            Execute(staleDirect.Intent,staleDirect).State==SqlWriteExecutionState.Rejected &&
            Direct(pricedSystem).Entries.Single().Original.Equals(SqlWriteValue.From(31.25d)) &&
            Direct(unpricedSystem).Entries.Single().Original.Equals(SqlWriteValue.From(7.5d)),
            "Direct system CAS or independent unpriced write failed.");
        var directRefresh=Await(directSnapshot.ReadNextOwnedSchema32Async(cs,nonce,directGate.TryBegin()!));
        Check(directRefresh.Next is null && directRefresh.Readback.State==SqlNoteFeedRefreshState.RequiresResync &&
            directGate.Reject(directRefresh.Readback),"System-only notification did not invalidate financial context.");
        directGate.Close();
        current=Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,contract));
        Check(current.Summary.DocumentTotals?.Smr==38.75m &&
            Transfer().Identity.SmrMode.Equals(SqlWriteValue.From("systems")),
            "Direct amounts did not feed canonical system totals.");
        var directUndo=directEdit.CreateInverse(session,directAck,Guid.NewGuid());
        var directUndone=Applied(directUndo.Intent,directUndo);
        Check(Direct(pricedSystem).Entries.Single().Original.Equals(pricedOriginal.Entries.Single().Original) &&
            Direct(unpricedSystem).Entries.Single().Original.Equals(SqlWriteValue.From(7.5d)),
            "Direct Undo changed peer system amount.");
        var directRedo=directUndo.CreateInverse(session,directUndone,Guid.NewGuid());
        var directRedone=Applied(directRedo.Intent,directRedo);
        var directRestore=directRedo.CreateInverse(session,directRedone,Guid.NewGuid());
        Applied(directRestore.Intent,directRestore);
        var peerUndo=peerEdit.CreateInverse(peer,peerAck,Guid.NewGuid());
        Applied(peerUndo.Intent,peerUndo);
        Check(Direct(unpricedSystem).Entries.Single().Original.Value is null &&
            Direct(pricedSystem).Entries.Single().Original.Equals(pricedOriginal.Entries.Single().Original),
            "Direct history did not restore native NULL/float.");
        // Clear is SQL NULL, not zero. A peer can independently replace it;
        // the original owner's stale inverse must never overwrite that peer.
        var directClear=DirectEdit(Direct(pricedSystem),null,session);
        var directCleared=Applied(directClear.Intent,directClear);
        Check(directCleared.Receipt is { } clearReceipt &&
            clearReceipt.Changes.Single().After.Value is null &&
            Direct(pricedSystem).Entries.Single().Original.Value is null,
            "Direct clear did not preserve SQL NULL.");
        var directZero=DirectEdit(Direct(pricedSystem),0m,peer);
        var directZeroed=Applied(directZero.Intent,directZero);
        Check(directZeroed.Receipt is { } zeroReceipt &&
            zeroReceipt.Changes.Single().Before.Value is null &&
            zeroReceipt.Changes.Single().After.Equals(SqlWriteValue.From(0d)) &&
            Direct(pricedSystem).Entries.Single().Original.Equals(SqlWriteValue.From(0d)),
            "Direct zero was not distinguished from SQL NULL.");
        var staleClearUndo=directClear.CreateInverse(session,directCleared,Guid.NewGuid());
        Check(Execute(staleClearUndo.Intent,staleClearUndo).State==SqlWriteExecutionState.Rejected &&
            Direct(pricedSystem).Entries.Single().Original.Equals(SqlWriteValue.From(0d)),
            "Direct stale inverse overwrote the peer amount.");
        var directZeroNoOp=DirectEdit(Direct(pricedSystem),0m,session);
        var directZeroNoOpAck=Applied(directZeroNoOp.Intent,directZeroNoOp);
        Check(directZeroNoOpAck.Receipt is { } noOpReceipt &&
            noOpReceipt.Changes.Single().Before.Equals(noOpReceipt.Changes.Single().After),
            "Direct zero no-op changed the native amount.");
        var directZeroUndo=directZero.CreateInverse(peer,directZeroed,Guid.NewGuid());
        Applied(directZeroUndo.Intent,directZeroUndo);
        var directClearUndo=directClear.CreateInverse(session,directCleared,Guid.NewGuid());
        Applied(directClearUndo.Intent,directClearUndo);
        Check(Direct(pricedSystem).Entries.Single().Original.Equals(pricedOriginal.Entries.Single().Original) &&
            Direct(unpricedSystem).Entries.Single().Original.Value is null &&
            Transfer().Identity.SmrMode.Equals(SqlWriteValue.From("systems")),
            "Direct clear/zero inverses changed another system or mode.");
        // A discount committed after the displayed snapshot is independent
        // of a direct system amount. Neither the write nor its inverse owns it.
        var beforePeerDiscount=Direct(pricedSystem);
        var originalDiscount=beforePeerDiscount.Entries.Single().DirectDiscount ??
            throw new InvalidDataException("Missing direct discount witness.");
        var peerDiscount=SqlWriteValue.From(originalDiscount.Value is double rate && rate==17d ? 18d : 17d);
        void SetFixtureDiscount(SqlWriteValue value)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlSystemSmrTransferCommand.FixtureKind,contract);
            using var cmd=new SqlCommand("UPDATE dbo.contracts SET discount_percent=@discount WHERE id=@doc;",conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            cmd.Parameters.Add("@discount",SqlDbType.Float).Value=value.Value??DBNull.Value;
            Check(cmd.ExecuteNonQuery()==1,"Direct discount fixture drift failed.");
            tx.Commit();
        }
        var independentDirect=DirectEdit(beforePeerDiscount,43m,session);
        SetFixtureDiscount(peerDiscount);
        try
        {
            var independentAck=Applied(independentDirect.Intent,independentDirect);
            var independentAfter=Direct(pricedSystem).Entries.Single();
            Check(independentAfter.Original.Equals(SqlWriteValue.From(43d)) &&
                peerDiscount.Equals(independentAfter.DirectDiscount),"Direct write replaced independent discount.");
            var independentUndo=independentDirect.CreateInverse(session,independentAck,Guid.NewGuid());
            Applied(independentUndo.Intent,independentUndo);
            var independentRestored=Direct(pricedSystem).Entries.Single();
            Check(independentRestored.Original.Equals(beforePeerDiscount.Entries.Single().Original) &&
                peerDiscount.Equals(independentRestored.DirectDiscount),"Direct inverse replaced independent discount.");
        }
        finally { SetFixtureDiscount(originalDiscount); }
        // Audit fault must not manufacture a correct receipt before triggers.
        var discountBeforeFault=Direct(pricedSystem).Entries.Single().DirectDiscount;
        foreach(var (corruptDiscount,terminal,noOp,corruptLink) in new[]{
            (false,false,false,false),(true,false,false,false),(false,true,false,false),(false,true,true,false),
            (false,true,false,true),(false,true,true,true)})
        {
            var directFault=DirectEdit(Direct(pricedSystem),noOp ? 25m : 42m,session);
            var directPrepared=SqlWriteExecutor.Prepare(directFault.Intent,directFault);
            using(var faultConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var fault=faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn,fault,nonce);
                var prior=SqlWritePreparation.Read(faultConn,fault,directPrepared.ExecutionScope,directPrepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"Direct amount fault requires fresh intent.");
                using var trigger=new SqlCommand(corruptLink ? $"""
                    CREATE TRIGGER dbo.s1_fixture_direct_system_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.positions SET stage_src={row.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                        WHERE id={foreignRow.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                    END;
                    """ : terminal ? $"""
                    CREATE TRIGGER dbo.s1_fixture_direct_system_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.systems SET smr_amount=999 WHERE id={pricedSystem.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                    END;
                    """ : corruptDiscount ? """
                    CREATE TRIGGER dbo.s1_fixture_direct_system_after_audit ON dbo.change_log AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE c SET discount_percent=CASE WHEN c.discount_percent=17 THEN 18 ELSE 17 END
                        FROM dbo.contracts c
                        WHERE EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=c.id AND i.entity=N'contract');
                    END;
                    """ : """
                    CREATE TRIGGER dbo.s1_fixture_direct_system_after_audit ON dbo.change_log AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE sy SET smr_amount=999 FROM dbo.systems sy
                        WHERE sy.smr_amount=42 AND EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=sy.contract_id AND i.entity=N'contract');
                    END;
                    """,faultConn,fault);
                trigger.ExecuteNonQuery();
                var refused=false;
                try
                {
                    _=terminal ? directFault.ApplyAndRecordDirect(faultConn,fault,directFault.Intent) :
                        directFault.Apply(faultConn,fault,directFault.Intent);
                }
                catch(SqlWriteDependencyException ex) when(ex.Message==(corruptLink
                    ? "Система отсутствует или изменила принадлежность."
                    : "Direct system amount verification changed identity, amount or unrelated articles."))
                { refused=true; }
                finally { fault.Rollback(); }
                Check(refused,corruptLink ? "Direct system accepted a post-journal incoming stage position (including no-op)." :
                    terminal ? "Direct system accepted post-journal changed amount (including no-op)." :
                    corruptDiscount ? "Direct system accepted post-audit changed discount." :
                    "Direct system accepted post-audit changed amount.");
            }
            var afterFault=Direct(pricedSystem).Entries.Single();
            Check(afterFault.Original.Equals(pricedOriginal.Entries.Single().Original) &&
                discountBeforeFault is not null && discountBeforeFault.Equals(afterFault.DirectDiscount),
                "Faulted direct edit modified the original or discount.");
        }
        using(var cleanup=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=cleanup.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(cleanup,tx,SqlSystemSmrTransferCommand.FixtureKind,contract);
            using var delete=new SqlCommand("DELETE dbo.systems WHERE id=@system AND contract_id=@doc AND smr_amount IS NULL;",cleanup,tx);
            delete.Parameters.Add("@system",SqlDbType.BigInt).Value=unpricedSystem;
            delete.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
            Check(delete.ExecuteNonQuery()==1,"Direct system fixture cleanup failed.");
            tx.Commit();
        }
        var transferUndo=transfer.CreateInverse(session,transferAck,Guid.NewGuid());
        var transferUndone=Applied(transferUndo.Intent,transferUndo);
        var transferRedo=transferUndo.CreateInverse(session,transferUndone,Guid.NewGuid());
        var transferRedone=Applied(transferRedo.Intent,transferRedo);
        var transferRestore=transferRedo.CreateInverse(session,transferRedone,Guid.NewGuid());
        Applied(transferRestore.Intent,transferRestore);
        Check(Transfer().Identity.SmrMode.Value as string=="sum" && Transfer().Entries[0].Original.Equals(transferBasis.Entries[0].Original),
            "Transfer inverse did not restore exact system amount.");
        var staleTransfer=Move(Transfer());
        Numeric("13");
        Check(Execute(staleTransfer.Intent,staleTransfer).State==SqlWriteExecutionState.Rejected,
            "Changed transfer source accepted.");
        Numeric("12.5");
        Pass("s1_schema32_system_smr_transfer_exact_atomic_history_source_guard_and_resync");

        renameBasis=RenameOriginal();
        rename=Rename(renameBasis,"S1 renamed");
        var renameAck=Applied(rename.Intent,rename);
        Check(RenameOriginal().Name=="S1 renamed" && renameAck.Receipt?.Changes.Count==1,"Rename did not persist exact name.");
        var renameUndo=rename.CreateInverse(session,renameAck,Guid.NewGuid());
        Numeric("13");
        var renameUndone=Applied(renameUndo.Intent,renameUndo);
        var independentPeerValue=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,
            [((long)contract,row)],SqlPositionNumericField.WorkSell)[0].NumericValue;
        Check(independentPeerValue.Equals(SqlWriteValue.From(13d)),
            "Section rename inverse overwrote the peer's independent value.");
        Numeric("12.5");
        Check(RenameOriginal().Name==renameBasis.Name,"Rename undo lost original name.");
        var renameRedo=renameUndo.CreateInverse(session,renameUndone,Guid.NewGuid());
        var renameRedone=Applied(renameRedo.Intent,renameRedo);
        var staleRenameUndo=renameRedo.CreateInverse(session,renameRedone,Guid.NewGuid());
        var staleRenameChange=staleRenameUndo.Intent.Changes.Single();
        Check(staleRenameChange.Expected.Equals(SqlWriteValue.From("S1 renamed")) &&
            staleRenameChange.Desired.Equals(SqlWriteValue.From(renameBasis.Name)),
            "Stale inverse must still use the original own receipt values.");
        var staleRename=Rename(RenameOriginal(),"stale name");
        var peerRename=SqlSectionRenameCommand.CreateOwnedSchema32(nonce,RenameOriginal(),Guid.NewGuid(),peer,"peer name");
        Applied(peerRename.Intent,peerRename);
        Check(Execute(staleRename.Intent,staleRename).State==SqlWriteExecutionState.Rejected && RenameOriginal().Name=="peer name",
            "Stale rename overwrote peer name.");
        Check(Execute(staleRenameUndo.Intent,staleRenameUndo).State==SqlWriteExecutionState.Rejected &&
            RenameOriginal().Name=="peer name","Stale own rename inverse overwrote the peer's name.");
        try { _=Section(signedContract,signedRow); throw new Exception("Signed section rename admitted."); }
        catch(SqlWriteDependencyException) { }
        Pass("s1_schema32_section_rename_exact_history_peer_conflict_signed_guard");

        var healthyRenameNoop = Rename(RenameOriginal(), "peer name");
        Check(Applied(healthyRenameNoop.Intent, healthyRenameNoop).Receipt!.Changes.All(c => c.Before.Equals(c.After)),
            "Owned section rename no-op changed the native name.");
        foreach (var nextName in new[] { "candidate section name", "peer name" })
        {
            var faultBasis = RenameOriginal();
            var journalFault = Rename(faultBasis, nextName);
            var renamePlan = SqlWriteExecutor.Prepare(journalFault.Intent, journalFault);
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn, faultTx, nonce);
                var prior = SqlWritePreparation.Read(faultConn, faultTx, renamePlan.ExecutionScope, renamePlan.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce);
                Check(prior.State == SqlWriteJournalState.NotRecorded, "Section fault requires a fresh intent.");
                using var fault = new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_section_rename_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.systems SET name=N'journal peer drift'
                        WHERE id={faultBasis.SystemId.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                        IF @@ROWCOUNT<>1 THROW 51007,'Missing exact section fault row',1;
                    END;
                    """, faultConn, faultTx);
                fault.ExecuteNonQuery();
                var refused = false;
                try { _ = journalFault.ApplyAndRecordOwned(faultConn, faultTx, journalFault.Intent); }
                catch (SqlWriteDependencyException ex) when (ex.Message == "Exact section rename readback failed.")
                {
                    refused = SqlWriteReceiptStore.Lookup(faultConn, faultTx, journalFault.Intent).State ==
                        SqlWriteJournalState.Recorded;
                }
                finally { faultTx.Rollback(); }
                Check(refused, "Owned section rename accepted native drift after the provisional journal INSERT.");
            }
            var rolledBack = RenameOriginal();
            Check(faultBasis.SameScope(rolledBack) && rolledBack.Name == faultBasis.Name &&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, journalFault.Intent).State == SqlWriteExecutionState.ConfirmedFenced,
                "Faulted rename or provisional receipt survived rollback.");
        }
        Pass("s1_schema32_section_rename_changed_and_noop_reject_post_journal_name_drift");
        // Stage rename uses the existing stage DML, not a document snapshot.
        var stages=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT f.id,s.id,s.stage_no FROM dbo.contracts f JOIN dbo.contracts s ON s.stage_of=f.id
                WHERE f.name=N'S1 stage parent' ORDER BY s.stage_no
                """,conn,tx);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            var result=new List<(long Full,long Stage,int No)>();
            while(reader.Read()) result.Add((SqlInteger.ReadInt64(reader,0),SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt32(reader,2)));
            return result.ToArray();
        },default));
        Check(stages.Length==4,"Missing stage fixture.");
        var distribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,stages[0].Full));
        Check(distribution.Cursor.ProtocolEpoch==epoch && distribution.FullName=="S1 stage parent" &&
            distribution.Stages.Count==3 && distribution.Remaining?.Id==stages[3].Stage &&
            distribution.Rows.Count==1 && distribution.Rows[0].Qty==10m &&
            distribution.Rows[0].PerStage.SequenceEqual(new[]{2m,3m,0m}) && distribution.Rows[0].Rest==5m &&
            distribution.Totals.Count==4 &&
            distribution.Totals.Single(t=>t.Id==stages[0].Stage).Materials==4m &&
            distribution.Totals.Single(t=>t.Id==stages[3].Stage).Materials==10m,
            "Scoped distribution lost allocations, remainder or canonical totals.");
        var ownedMoneyCards=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            stages.Select(stage=>SqlServerStages.ReadStageMoneyCore(conn,tx,stage.Stage,ct)).ToArray(),default));
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            // The owned fixture has no concurrent writer at this point.
            // Compare the unchanged separate-reader route against Snapshot batching.
            var separate=SqlServerStages.ReadStageDistributionCore(conn,stages[0].Full,tx,default);
            Check(separate.Stages.SequenceEqual(distribution.Stages) && separate.Remaining==distribution.Remaining &&
                separate.Rows.Count==distribution.Rows.Count &&
                separate.Rows.Zip(distribution.Rows).All(pair=>
                    pair.First.PerStage.SequenceEqual(pair.Second.PerStage) &&
                    pair.First.StageFormulas.SequenceEqual(pair.Second.StageFormulas) &&
                    (pair.First with { PerStage=pair.Second.PerStage,StageFormulas=pair.Second.StageFormulas })==pair.Second),
                "Batched stage distribution changed membership, formulas, order or allocation.");
            Check(stages.Select(stage=>SqlServerStages.ReadStageMoneyCore(conn,tx,stage.Stage))
                .SequenceEqual(ownedMoneyCards),
                "Snapshot stage money header changed sibling-signature state or financial presentation.");
            tx.Commit();
        }
        Pass("s1_schema32_stage_distribution_snapshot_batch_parity");
        SqlStageRenameCommand.Original Stage(int index)=>Await(SqlStageRenameCommand.CaptureOwnedSchema32Async(
            cs,nonce,stages[index].Full,stages[index].Stage));
        SqlStageRenameCommand StageRename(int index,string name,Guid owner)=>SqlStageRenameCommand.CreateOwnedSchema32(
            nonce,Stage(index),name,Guid.NewGuid(),owner);
        var disabledStage=StageRename(0,"disabled",session);
        SqlStageTargetCommand.Original StageTargetBasis(int index)=>Await(SqlStageTargetCommand.CaptureOwnedSchema32Async(
            cs,nonce,stages[index].Full,stages[index].Stage));
        SqlStageTargetCommand StageTarget(int index,decimal? sum,Guid owner)=>SqlStageTargetCommand.CreateOwnedSchema32(
            nonce,StageTargetBasis(index),sum,Guid.NewGuid(),owner);
        var disabledTarget=StageTarget(0,123m,session);
        Check(Execute(disabledStage.Intent,disabledStage).State==SqlWriteExecutionState.Rejected &&
            Execute(disabledTarget.Intent,disabledTarget).State==SqlWriteExecutionState.Rejected,
            "Disabled stage property adapter executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN (@rename,@target) AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@rename",SqlDbType.NVarChar,64).Value=SqlStageRenameCommand.FixtureKind;
            enable.Parameters.Add("@target",SqlDbType.NVarChar,64).Value=SqlStageTargetCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==2,"Missing stage property registrations.");
            tx.Commit();
        }
        var stageBasis=Stage(0);
        var stageRename=StageRename(0,"First renamed",session);
        var sibling=StageRename(1,"Second renamed",peer);
        var staleStage=StageRename(0,"stale",peer);
        Check(!stageRename.PrepareScope(stageRename.Intent).ConflictsWith(sibling.PrepareScope(sibling.Intent)) &&
            stageRename.PrepareScope(stageRename.Intent).ConflictsWith(staleStage.PrepareScope(staleStage.Intent)),
            "Stage rename scope is not sibling-independent.");
        Applied(sibling.Intent,sibling);
        var stageAck=Applied(stageRename.Intent,stageRename);
        Check(Stage(0).Name=="S1 stage parent — First renamed" && Stage(1).Name=="S1 stage parent — Second renamed" &&
            stageAck.Receipt?.Changes.Count==1,"Stage rename overwrote sibling or lost receipt.");
        Check(Execute(staleStage.Intent,staleStage).State==SqlWriteExecutionState.Rejected,"Stale stage rename applied.");
        var stageUndo=stageRename.CreateInverse(session,stageAck,Guid.NewGuid());
        var stageUndone=Applied(stageUndo.Intent,stageUndo);
        Check(Stage(0).Name==stageBasis.Name && Stage(1).Name=="S1 stage parent — Second renamed","Stage inverse restored foreign name.");
        var stageRedo=stageUndo.CreateInverse(session,stageUndone,Guid.NewGuid());
        var stageRedone=Applied(stageRedo.Intent,stageRedo);
        // Only the owner of the actual receipt can invert a stage rename.
        try
        {
            _=stageRedo.CreateInverse(peer,stageRedone,Guid.NewGuid());
            throw new Exception("Peer accepted own-stage rename receipt.");
        }
        catch(InvalidOperationException) { }
        var delayedRenameUndo=stageRedo.CreateInverse(session,stageRedone,Guid.NewGuid());
        var historyPeerStageRename=StageRename(0,"Peer renamed",peer);
        var historyPeerStageRenameAck=Applied(historyPeerStageRename.Intent,historyPeerStageRename);
        Check(Execute(delayedRenameUndo.Intent,delayedRenameUndo).State==SqlWriteExecutionState.Rejected &&
            Stage(0).Name=="S1 stage parent — Peer renamed" &&
            Stage(1).Name=="S1 stage parent — Second renamed",
            "Stale stage rename inverse overwrote the peer's name.");
        var historyPeerStageRenameUndo=historyPeerStageRename.CreateInverse(peer,historyPeerStageRenameAck,Guid.NewGuid());
        Applied(historyPeerStageRenameUndo.Intent,historyPeerStageRenameUndo);
        Check(Stage(0).Name=="S1 stage parent — First renamed",
            "Peer rename inverse did not preserve the previous own rename.");
        foreach(var index in new[]{2,3})
        {
            try { _=Stage(index); throw new Exception("Locked or automatic rest rename admitted."); }
            catch(SqlWriteDependencyException) { }
        }
        Pass("s1_schema32_stage_rename_exact_inverse_sibling_scope_and_guard");
        var nativeStage=Stage(0);
        var nativePeer=Stage(1);
        var nativeRename=StageRename(0,"physical rename proof",session);
        var nativePrepared=SqlWriteExecutor.Prepare(nativeRename.Intent,nativeRename);
        void ProbeNativeRename(Action<SqlConnection,SqlTransaction> probe)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,nativePrepared.ExecutionScope,nativePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Stage fault required exact admitted operation.");
            try { probe(conn,fault); }
            finally { fault.Rollback(); }
            Check(Stage(0)==nativeStage && Stage(1)==nativePeer,"Stage fault leaked changes.");
        }
        ProbeNativeRename((conn,fault)=>
        {
            // Exercise the real UPDATE predicate after the original has gone
            // stale, without relying on process timing or app-level checks.
            using var bump=new SqlCommand("UPDATE dbo.contracts SET name=name+N' ' WHERE id=@id;",conn,fault);
            bump.Parameters.Add("@id",SqlDbType.BigInt).Value=nativeStage.StageId;
            Check(bump.ExecuteNonQuery()==1,"Missing stage for exact name CAS.");
            try
            {
                SqlServerStages.WriteStageName(conn,fault,nativeStage.FullId,nativeStage.StageId,
                    "must not overwrite",expectedName:nativeStage.Name);
                throw new InvalidOperationException("SQL name CAS ignored a trailing space.");
            }
            catch(DBConcurrencyException ex) when(ex.Message=="Этап изменил принадлежность или исходное название.") { }
            var inside=SqlStageRenameCommand.Read(conn,fault,nativeStage.FullId,nativeStage.StageId);
            Check(inside.Name==nativeStage.Name+" ","Exact SQL CAS overwrote the new original.");
        });
        ProbeNativeRename((conn,fault)=>
        {
            var stageId=nativeStage.StageId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_stage_rename_parent_fault ON dbo.contracts AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 RETURN;
                    IF NOT UPDATE(name) RETURN;
                    UPDATE f SET name=N'Injected parent rename'
                    FROM dbo.contracts f JOIN inserted i ON i.stage_of=f.id WHERE i.id={stageId};
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            nativeRename.Validate(conn,fault,nativePrepared.Intent);
            try
            {
                _=nativeRename.Apply(conn,fault,nativePrepared.Intent);
                throw new InvalidOperationException("Stage receipt ignored parent name changed by trigger.");
            }
            catch(InvalidDataException ex) when(ex.Message=="Переименование этапа не подтверждено.") { }
        });
        Pass("s1_schema32_stage_rename_native_cas_and_post_dml_parent_readback");
        var delayedStage=StageRename(1,"delayed stage",session);
        // First signed target must preview the same parent amounts as legacy
        // SyncParentMoney, without actually assigning it in the read transaction.
        var beforeAllocation=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,stages[0].Stage,"kp",ct,
                stageGroupHint:true),default));
        Check(beforeAllocation.StageGroup && !beforeAllocation.StageGroupAllocated,
            "Unallocated stage acquired independent money mode.");
        try
        {
            _=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,beforeAllocation,Guid.NewGuid(),session,
                new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.PnrAmount]=11m});
            throw new Exception("Proportional stage PNR admitted as independent.");
        }
        catch(SqlWriteDependencyException) { }
        var percentParentBasis=Await(SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(cs,nonce,
            stages[0].Full,SqlTotalsArticle.SmrPercent));
        var parentPercent=SqlStageTargetCommand.CreateParentArticleOwnedSchema32(nonce,percentParentBasis,
            percentParentBasis.Articles,SqlTotalsArticle.SmrPercent,35m,Guid.NewGuid(),session);
        var parentPercentAck=Applied(parentPercent.Intent,parentPercent);
        var percentParentAfter=Await(SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(cs,nonce,
            stages[0].Full,SqlTotalsArticle.SmrPercent));
        Check(parentPercentAck.Receipt?.Changes.Count==1 &&
            percentParentAfter.Articles.Value(SqlTotalsArticle.SmrPercent).Equals(SqlWriteValue.From(35d)) &&
            percentParentAfter.Money.Stages.SequenceEqual(percentParentBasis.Money.Stages),
            "Parent percent incorrectly overwrote the stage's own calculation.");
        var percentUndo=parentPercent.CreateInverse(session,parentPercentAck,Guid.NewGuid());
        Applied(percentUndo.Intent,percentUndo);
        Check(Await(SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(cs,nonce,
            stages[0].Full,SqlTotalsArticle.SmrPercent)).Digest==percentParentBasis.Digest,
            "Parent percent inverse did not restore native source.");
        var targetBasis=StageTargetBasis(0);
        Check(targetBasis.Money.Mode.Equals(SqlWriteValue.From("percent")) &&
            targetBasis.ParentSmr==100m && targetBasis.ParentTransport==14m,"Incorrect prospective stage parent money.");
        var emptyTarget=StageTarget(0,null,session);
        var emptyAck=Applied(emptyTarget.Intent,emptyTarget);
        Check(emptyAck.Receipt?.Changes.Count==1 && StageTargetBasis(0).Money.Mode.Equals(SqlWriteValue.From("percent")),
            "NULL target unexpectedly recalculated unsigned parent.");
        try
        {
            _=emptyTarget.CreateInverse(session,emptyAck,Guid.NewGuid());
            throw new Exception("Unchanged stage target became a history step.");
        }
        catch(InvalidOperationException) { }
        var assignTarget=StageTarget(0,123m,session);
        var staleTarget=StageTarget(1,456m,peer);
        Check(assignTarget.PrepareScope(assignTarget.Intent).ConflictsWith(delayedStage.PrepareScope(delayedStage.Intent)) &&
            !assignTarget.PrepareScope(assignTarget.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Stage target aggregate scope not local to the parent group.");
        var targetAck=Applied(assignTarget.Intent,assignTarget);
        var afterTarget=StageTargetBasis(1);
        var allocatedParent=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,stages[0].Full,"kp",ct,
                stageGroupHint:true),default));
        Check(!allocatedParent.CanUseParentMoneyArticle(SqlTotalsArticle.SmrAmount) &&
            !allocatedParent.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount),
            "Derived allocated full KP acquired a source article capability.");
        Check(targetAck.Receipt?.Changes.Count==4 && afterTarget.Money.Mode.Equals(SqlWriteValue.From("sum")) &&
            afterTarget.Money.Smr.Equals(SqlWriteValue.From(100d)) && afterTarget.Money.Transport.Equals(SqlWriteValue.From(14d)) &&
            afterTarget.Money.Stages.Single(s=>s.Id==stages[0].Stage).Target.Equals(SqlWriteValue.From(123d)) &&
            afterTarget.Money.Stages.Single(s=>s.Id==stages[1].Stage).Target.Value is null,
            "Stage target and parent money not confirmed atomically.");
        Check(Execute(staleTarget.Intent,staleTarget).State==SqlWriteExecutionState.Rejected,
            "Stale stage-group target accepted.");
        try
        {
            _=assignTarget.CreateInverse(session,targetAck,Guid.NewGuid());
            throw new Exception("Signed stage target became a reversible cell edit.");
        }
        catch(InvalidOperationException) { }
        try { _=StageTargetBasis(0); throw new Exception("Signed stage target editable."); }
        catch(SqlWriteDependencyException) { }
        try { _=Stage(0); throw new Exception("Signed stage name editable."); }
        catch(SqlWriteDependencyException) { }
        var recompute=StageTarget(1,null,session);
        Applied(recompute.Intent,recompute);
        var currentDistribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(
            cs,nonce,stages[0].Full,distribution.Cursor));
        Check(currentDistribution.Cursor.ProtocolEpoch==epoch &&
            currentDistribution.Cursor.Version>=distribution.Cursor.Version &&
            currentDistribution.Stages[0].Name=="S1 stage parent — First renamed" &&
            currentDistribution.Stages[0].StageSum==123m &&
            currentDistribution.Rows[0].PerStage.SequenceEqual(distribution.Rows[0].PerStage) &&
            currentDistribution.Rows[0].Rest==distribution.Rows[0].Rest,
            "Scoped distribution did not converge to confirmed stage changes.");
        Pass("s1_schema32_stage_distribution_coherent_cursor_allocations_and_totals");
        Pass("s1_schema32_stage_target_atomic_parent_money_and_signed_barrier");
        SqlStageTargetCommand.Original StageMoneyBasis()=>Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(
            cs,nonce,stages[1].Full,stages[1].Stage));
        SqlStageTargetCommand SetStageMoney(decimal smr,decimal transport,Guid owner)=>
            SqlStageTargetCommand.CreateMoneyOwnedSchema32(nonce,StageMoneyBasis(),smr,transport,null,Guid.NewGuid(),owner);
        var dialogBasis=Await(SqlStageTargetCommand.CaptureOwnedDialogAsync(cs,nonce,stages[1].Full,stages[1].Stage));
        Check(dialogBasis.Cursor.ProtocolEpoch==epoch && dialogBasis.CanSubmit &&
            dialogBasis.Money.StageId==stages[1].Stage && dialogBasis.Money.Smr==20m &&
            dialogBasis.Money.Transport==3m && dialogBasis.Money.Materials==6m &&
            dialogBasis.Systems.Count==1 && dialogBasis.Systems[0].Name=="S1 stage system",
            "Stage dialog did not use the exact scoped money snapshot.");
        // Direct internal articles belong to individual documents, not the
        // parent client-money aggregate. Use the existing stage group after
        // the first allocated target and retain signed internal cost policy.
        SqlTotalsArticleOriginal StageArticles(long id)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,id,"kp",ct,
                includeTransportNote:true,stageGroupHint:true),default));
        SqlTotalsArticleCommand StageExpense(SqlTotalsArticleOriginal basis,SqlTotalsArticle article,decimal? value,Guid owner)=>
            SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner,
                new Dictionary<SqlTotalsArticle,decimal?>{[article]=value});
        var stageCostBasis=StageArticles(stages[1].Stage);
        var fullCostBasis=StageArticles(stages[1].Full);
        var signedCostBasis=StageArticles(stages[2].Stage);
        Check(stageCostBasis.StageGroup && fullCostBasis.StageGroup &&
            stageCostBasis.LegalOwner?.StageOf==stages[1].Full &&
            fullCostBasis.LegalOwner?.StageOf is null &&
            signedCostBasis.Locked.Value is true,"Stage direct expense ownership or signature policy is not exact.");
        try { _=StageArticles(stages[3].Stage); throw new Exception("Automatic rest cost editor admitted."); }
        catch(SqlWriteDependencyException) { }
        var allocatedTargetBasis=StageArticles(stages[0].Stage);
        Check(stageCostBasis.StageGroupAllocated && fullCostBasis.StageGroupAllocated &&
            allocatedTargetBasis.StageHasTarget && !stageCostBasis.StageHasTarget,"Missing exact stage allocation flags.");
        foreach(var blockedArticleBasis in new[]{stageCostBasis,fullCostBasis,signedCostBasis,allocatedTargetBasis})
        foreach(var article in SqlTotalsArticlePolicy.Articles.Where(a=>SqlTotalsArticlePolicy.IsClient(a) &&
            (a!=SqlTotalsArticle.PnrAmount || blockedArticleBasis.Locked.Value is true || blockedArticleBasis.StageHasTarget)))
        {
            try { _=StageExpense(blockedArticleBasis,article,100m,session); throw new Exception("Stage derived client article admitted as independent scalar."); }
            catch(SqlWriteDependencyException) { }
        }
        var stageCost=StageExpense(stageCostBasis,SqlTotalsArticle.PnrCost,42.5m,session);
        var fullCost=StageExpense(fullCostBasis,SqlTotalsArticle.PnrCost,17.5m,peer);
        var signedCost=StageExpense(signedCostBasis,SqlTotalsArticle.ReserveCost,23m,peer);
        Check(!stageCost.PrepareScope(stageCost.Intent).ConflictsWith(fullCost.PrepareScope(fullCost.Intent)) &&
            !stageCost.PrepareScope(stageCost.Intent).ConflictsWith(signedCost.PrepareScope(signedCost.Intent)),
            "Independent stage expenses acquired an exclusive group scope.");
        var fullCostAck=Applied(fullCost.Intent,fullCost);
        var signedCostAck=Applied(signedCost.Intent,signedCost);
        var stageCostAck=Applied(stageCost.Intent,stageCost);
        Check(StageArticles(stages[1].Stage).Value(SqlTotalsArticle.PnrCost).Equals(SqlWriteValue.From(42.5d)) &&
            StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrCost).Equals(SqlWriteValue.From(17.5d)) &&
            StageArticles(stages[2].Stage).Value(SqlTotalsArticle.ReserveCost).Equals(SqlWriteValue.From(23d)) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,
            "Stage expense changed another document or a derived client-money aggregate.");
        var stageCostUndo=stageCost.CreateInverse(session,stageCostAck,Guid.NewGuid());
        var stageCostUndoAck=Applied(stageCostUndo.Intent,stageCostUndo);
        Check(StageArticles(stages[1].Stage).Value(SqlTotalsArticle.PnrCost).Equals(stageCostBasis.Value(SqlTotalsArticle.PnrCost)) &&
            StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrCost).Equals(SqlWriteValue.From(17.5d)),
            "Stage expense inverse overwrote the parent's expense.");
        var stageCostRedo=stageCostUndo.CreateInverse(session,stageCostUndoAck,Guid.NewGuid());
        var stageCostRedoAck=Applied(stageCostRedo.Intent,stageCostRedo);
        var stageCostReset=stageCostRedo.CreateInverse(session,stageCostRedoAck,Guid.NewGuid());
        Applied(stageCostReset.Intent,stageCostReset);
        var fullCostReset=fullCost.CreateInverse(peer,fullCostAck,Guid.NewGuid());
        Applied(fullCostReset.Intent,fullCostReset);
        var signedCostReset=signedCost.CreateInverse(peer,signedCostAck,Guid.NewGuid());
        Applied(signedCostReset.Intent,signedCostReset);
        Check(StageArticles(stages[1].Stage).Value(SqlTotalsArticle.PnrCost).Equals(stageCostBasis.Value(SqlTotalsArticle.PnrCost)) &&
            StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrCost).Equals(fullCostBasis.Value(SqlTotalsArticle.PnrCost)) &&
            StageArticles(stages[2].Stage).Value(SqlTotalsArticle.ReserveCost).Equals(signedCostBasis.Value(SqlTotalsArticle.ReserveCost)) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,"Stage expense history did not restore native values.");
        // After the first target the existing proportional refresh no longer
        // rewrites PNR, and the parent aggregate sums only SMR/transport.
        var stagePnr=StageExpense(StageArticles(stages[1].Stage),SqlTotalsArticle.PnrAmount,45m,session);
        var fullPnr=StageExpense(StageArticles(stages[1].Full),SqlTotalsArticle.PnrAmount,19m,peer);
        Check(!stagePnr.PrepareScope(stagePnr.Intent).ConflictsWith(fullPnr.PrepareScope(fullPnr.Intent)),
            "Independent PNR fields in allocated stage group have conflicting scopes.");
        var fullPnrAck=Applied(fullPnr.Intent,fullPnr);
        var stagePnrAck=Applied(stagePnr.Intent,stagePnr);
        var afterPnr=StageMoneyBasis();
        Check(StageArticles(stages[1].Stage).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(45d)) &&
            StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(19d)) &&
            afterPnr.Money.Smr.Equals(dialogBasis.Original.Money.Smr) &&
            afterPnr.Money.Transport.Equals(dialogBasis.Original.Money.Transport),
            "Independent PNR altered parent aggregate or sibling amount.");
        var stagePnrReset=stagePnr.CreateInverse(session,stagePnrAck,Guid.NewGuid());
        Applied(stagePnrReset.Intent,stagePnrReset);
        Check(StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(19d)),
            "Stage PNR history touched parent PNR.");
        var fullPnrReset=fullPnr.CreateInverse(peer,fullPnrAck,Guid.NewGuid());
        Applied(fullPnrReset.Intent,fullPnrReset);
        Check(StageArticles(stages[1].Stage).Value(SqlTotalsArticle.PnrAmount).Equals(stageCostBasis.Value(SqlTotalsArticle.PnrAmount)) &&
            StageArticles(stages[1].Full).Value(SqlTotalsArticle.PnrAmount).Equals(fullCostBasis.Value(SqlTotalsArticle.PnrAmount)) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,"Independent PNR history did not restore native evidence.");
        // Header/Totals single-article input must not round the other
        // native amount or change SMR mode. The same stage group receipt
        // proves the parent and preserves the exact own inverse.
        var directStageBasis=StageArticles(stages[1].Stage);
        SqlStageTargetCommand DirectStage(SqlTotalsArticleOriginal shown, SqlTotalsArticle article, decimal? value)=>
            SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce,StageMoneyBasis(),shown,
                article,value,Guid.NewGuid(),session);
        Check(directStageBasis.CanUseStageMoneyArticle(SqlTotalsArticle.SmrAmount) &&
            directStageBasis.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) &&
            !fullCostBasis.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) &&
            !allocatedTargetBasis.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount),
            "Direct stage aggregate article capability is not local to an editable allocated stage.");
        var directSmr=DirectStage(directStageBasis,SqlTotalsArticle.SmrAmount,43.123456m);
        var directSmrAck=Applied(directSmr.Intent,directSmr);
        var afterDirectSmr=StageArticles(stages[1].Stage);
        Check(afterDirectSmr.Value(SqlTotalsArticle.SmrAmount).Equals(SqlWriteValue.From(43.123456d)) &&
            afterDirectSmr.Value(SqlTotalsArticle.TransportAmount).Equals(directStageBasis.Value(SqlTotalsArticle.TransportAmount)) &&
            afterDirectSmr.SmrMode.Equals(directStageBasis.SmrMode),
            "Single SMR input rounded another article or changed mode.");
        try
        {
            _=DirectStage(directStageBasis,SqlTotalsArticle.TransportAmount,7m);
            throw new Exception("Stale displayed stage money accepted.");
        }
        catch(SqlWriteDependencyException) { }
        var directTransport=DirectStage(afterDirectSmr,SqlTotalsArticle.TransportAmount,null);
        var directTransportAck=Applied(directTransport.Intent,directTransport);
        var directAfter=StageArticles(stages[1].Stage);
        var directParent=StageMoneyBasis();
        Check(directAfter.Value(SqlTotalsArticle.TransportAmount).Value is null &&
            directAfter.Value(SqlTotalsArticle.SmrAmount).Equals(afterDirectSmr.Value(SqlTotalsArticle.SmrAmount)) &&
            directParent.Money.Smr.Equals(SqlWriteValue.From((double)directParent.ParentSmr)) &&
            directParent.Money.Transport.Equals(SqlWriteValue.From((double)directParent.ParentTransport)),
            "Direct nullable transport or parent totals not confirmed.");
        var directReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>directTransport.ReadReceiptValues(conn,tx,ct),default));
        Check(directTransportAck.Receipt!.Changes.All(c=>directReadback.TryGetValue(c.Target,out var v)&&v.Equals(c.After)),
            "Direct stage receipt failed exact parent readback.");
        Check(directParent.Money.Stages.All(s=>s.Mode.Value is "sum"),
            "Missing sum-only stage readback fixture.");
        using(var sumConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var sumDrift=sumConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(sumConn,sumDrift,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var change=new SqlCommand("UPDATE dbo.contracts SET pnr_amount=ISNULL(pnr_amount,0)+10 WHERE id=@rest;",sumConn,sumDrift);
            change.Parameters.Add("@rest",SqlDbType.BigInt).Value=stages[3].Stage;
            Check(SqlDmlCount.Execute(change)==1,"Missing independent stage article fixture.");
            var independentReadback=directTransport.ReadReceiptValues(sumConn,sumDrift,default);
            Check(directTransportAck.Receipt!.Changes.All(c=>independentReadback[c.Target].Equals(c.After)),
                "Independent sibling PNR invalidated the stage money receipt.");
            change.CommandText="UPDATE dbo.contracts SET smr_amount=ISNULL(smr_amount,0)+10 WHERE id=@rest;";
            Check(SqlDmlCount.Execute(change)==1,"Missing sum-only sibling drift fixture.");
            try
            {
                _=directTransport.ReadReceiptValues(sumConn,sumDrift,default);
                throw new InvalidOperationException("Sum-only readback accepted stale derived parent money.");
            }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Денежные итоги полного КП не совпадают с расчётом этапов.") { }
            finally { sumDrift.Rollback(); }
        }
        Check(StageMoneyBasis().Digest==directParent.Digest,"Rollback-only sum drift escaped its transaction.");
        var directTransportUndo=directTransport.CreateInverse(session,directTransportAck,Guid.NewGuid());
        var directTransportUndoAck=Applied(directTransportUndo.Intent,directTransportUndo);
        var directTransportRedo=directTransportUndo.CreateInverse(session,directTransportUndoAck,Guid.NewGuid());
        var directTransportRedoAck=Applied(directTransportRedo.Intent,directTransportRedo);
        var directTransportReset=directTransportRedo.CreateInverse(session,directTransportRedoAck,Guid.NewGuid());
        Applied(directTransportReset.Intent,directTransportReset);
        var directSmrReset=directSmr.CreateInverse(session,directSmrAck,Guid.NewGuid());
        Applied(directSmrReset.Intent,directSmrReset);
        Check(StageMoneyBasis().Digest==dialogBasis.Original.Digest,
            "Direct stage article history did not restore the original group.");
        // One calculator action owns cost, sale, note and the parent
        // transport, with exact native undo/redo.
        SqlTotalsArticleOriginal StageTransportBasis()=>StageArticles(stages[1].Stage);
        const string combinedNote="{\"percent\":5,\"total\":19.25}";
        var combinedSuppliers=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlServerCostOperations.ReadSupplierCosts(conn,tx,stages[1].Stage,false,ct),default));
        SqlStageTargetCommand CombinedTransport()=>SqlStageTargetCommand.CreateTransportOwnedSchema32(nonce,StageMoneyBasis(),
            StageTransportBasis(),19.25m,17.5m,combinedNote,combinedSuppliers,
            Guid.NewGuid(),session,Guid.NewGuid(),false);
        var transportOriginal=StageTransportBasis();
        var combined=CombinedTransport();
        var staleCombined=CombinedTransport();
        var combinedAck=Applied(combined.Intent,combined);
        Check(Execute(staleCombined.Intent,staleCombined).State==SqlWriteExecutionState.Rejected,
            "Stale combined stage transport applied.");
        var combinedAfter=StageTransportBasis();
        var combinedParent=StageMoneyBasis();
        Check(combinedAck.Receipt!.Changes.Count==8 &&
            combinedAfter.Value(SqlTotalsArticle.TransportCost).Equals(SqlWriteValue.From(19.25d)) &&
            combinedAfter.Value(SqlTotalsArticle.TransportAmount).Equals(SqlWriteValue.From(17.5d)) &&
            combinedAfter.TransportNote!.Equals(SqlWriteValue.From(combinedNote)) &&
            combinedParent.Money.Transport.Equals(SqlWriteValue.From((double)combinedParent.ParentTransport)),
            "Combined stage transport or canonical parent not confirmed.");
        var combinedReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>combined.ReadReceiptValues(conn,tx,ct),default));
        Check(combinedAck.Receipt.Changes.All(c=>combinedReadback.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),
            "Combined transport receipt did not include native cost/note and parent money.");
        var combinedUndo=combined.CreateInverse(session,combinedAck,Guid.NewGuid());
        var combinedUndoAck=Applied(combinedUndo.Intent,combinedUndo);
        Check(StageTransportBasis().SameTransportEvidence(transportOriginal) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,"Combined transport inverse did not restore native evidence.");
        var combinedRedo=combinedUndo.CreateInverse(session,combinedUndoAck,Guid.NewGuid());
        var combinedRedoAck=Applied(combinedRedo.Intent,combinedRedo);
        Check(StageTransportBasis().SameTransportEvidence(combinedAfter),"Combined transport redo changed native evidence.");
        var combinedReset=combinedRedo.CreateInverse(session,combinedRedoAck,Guid.NewGuid());
        Applied(combinedReset.Intent,combinedReset);
        Check(StageTransportBasis().SameTransportEvidence(transportOriginal) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,"Combined transport reset did not restore native evidence.");
        // A part is never independently dispatchable, even with a valid
        // stage original: the parent total and single journal are mandatory.
        var detachedPart=SqlTotalsArticleCommand.CreateStageTransportPart(nonce,StageTransportBasis(),
            Guid.NewGuid(),session,19.25m,17.5m,combinedNote,combinedSuppliers,Guid.NewGuid(),false);
        try
        {
            _=detachedPart.Apply(null!,null!,detachedPart.Intent);
            throw new Exception("Stage transport part escaped its group.");
        }
        catch(InvalidOperationException ex) when(ex.Message=="Транспорт этапа требует атомарного пересчёта полного КП.") { }
        var combinedFault=CombinedTransport();
        var combinedPrepared=SqlWriteExecutor.Prepare(combinedFault.Intent,combinedFault);
        using(var combinedConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var combinedTx=combinedConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(combinedConn,combinedTx,nonce);
            var priorCombined=SqlWritePreparation.Read(combinedConn,combinedTx,combinedPrepared.ExecutionScope,
                combinedPrepared.Intent,admitMissing:true,schema32FixtureNonce:nonce);
            Check(priorCombined.State==SqlWriteJournalState.NotRecorded,"Combined transport fault requires fresh intent.");
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_stage_transport_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.contracts SET transport_cost=ISNULL(transport_cost,0)+1
                    WHERE id={stages[1].Stage.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                END;
                """,combinedConn,combinedTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=combinedFault.ApplyAndRecord(combinedConn,combinedTx,combinedFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Транспорт этапа или его финансовые данные изменились после записи полного КП.")
            {
                refused=SqlWriteReceiptStore.Lookup(combinedConn,combinedTx,combinedFault.Intent).State==SqlWriteJournalState.Recorded;
            }
            finally { combinedTx.Rollback(); }
            Check(refused,"Combined stage transport accepted collateral journal mutation.");
        }
        Check(StageTransportBasis().SameTransportEvidence(transportOriginal) &&
            StageMoneyBasis().Digest==dialogBasis.Original.Digest,"Faulted combined stage transport escaped rollback.");
        Pass("s1_schema32_stage_combined_transport_and_undo_journal_rollback");
        var explicitBasis=dialogBasis.Original;
        var explicitMoney=SqlStageTargetCommand.CreateMoneyOwnedSchema32(nonce,explicitBasis,41.25m,8.75m,null,Guid.NewGuid(),session);
        var staleMoney=SetStageMoney(99m,99m,peer);
        var explicitAck=Applied(explicitMoney.Intent,explicitMoney);
        var moneyReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>explicitMoney.ReadReceiptValues(conn,tx,ct),default));
        Check(explicitAck.Receipt!.Changes.All(c=>moneyReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)),
            "Native stage money readback differs from confirmed receipt.");
        var explicitAfter=StageMoneyBasis();
        var savedMoney=explicitAfter.Money.Stages.Single(s=>s.Id==stages[1].Stage);
        Check(explicitAck.Receipt?.Changes.Count==7 &&
            savedMoney.Smr.Equals(SqlWriteValue.From(41.25d)) && savedMoney.Transport.Equals(SqlWriteValue.From(8.75d)) &&
            explicitAfter.Money.Smr.Equals(SqlWriteValue.From((double)explicitAfter.ParentSmr)) &&
            explicitAfter.Money.Transport.Equals(SqlWriteValue.From((double)explicitAfter.ParentTransport)),
            "Explicit stage money or parent aggregate not confirmed.");
        Check(Execute(staleMoney.Intent,staleMoney).State==SqlWriteExecutionState.Rejected,
            "Stale explicit stage money applied.");
        var moneyUndo=explicitMoney.CreateInverse(session,explicitAck,Guid.NewGuid());
        var moneyUndoAck=Applied(moneyUndo.Intent,moneyUndo);
        Check(StageMoneyBasis().Digest==explicitBasis.Digest,"Own stage money inverse did not restore exact native amounts.");
        var moneyRedo=moneyUndo.CreateInverse(session,moneyUndoAck,Guid.NewGuid());
        var moneyRedoAck=Applied(moneyRedo.Intent,moneyRedo);
        Check(StageMoneyBasis().Digest==explicitAfter.Digest,"Own stage money redo did not restore exact native amounts.");
        var delayedMoneyUndo=moneyRedo.CreateInverse(session,moneyRedoAck,Guid.NewGuid());
        var systemBasis=StageMoneyBasis();
        var systemAmounts=systemBasis.Finance!.Systems.ToDictionary(s=>s.Id,_=>12.5m);
        Check(systemAmounts.Count>0,"Missing stage system fixture.");
        var systemMoney=SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce,systemBasis,systemAmounts,Guid.NewGuid(),session);
        var systemAck=Applied(systemMoney.Intent,systemMoney);
        var systemAfter=StageMoneyBasis();
        Check(systemAck.Receipt?.Changes.Count==7+systemAmounts.Count &&
            systemAfter.Money.Stages.Single(s=>s.Id==stages[1].Stage).Mode.Equals(SqlWriteValue.From("systems")) &&
            systemAfter.Finance!.Systems.All(s=>s.Amount.Equals(SqlWriteValue.From(12.5d))) &&
            systemAfter.Money.Smr.Equals(SqlWriteValue.From((double)systemAfter.ParentSmr)),
            "Stage system money and parent aggregate not confirmed.");
        Check(Execute(delayedMoneyUndo.Intent,delayedMoneyUndo).State==SqlWriteExecutionState.Rejected,
            "Stage money inverse overwrote a later system-mode change.");
        var modeUndo=systemMoney.CreateInverse(session,systemAck,Guid.NewGuid());
        var modeUndoAck=Applied(modeUndo.Intent,modeUndo);
        Check(StageMoneyBasis().Digest==systemBasis.Digest,"Own mode conversion inverse lost the old native mode or system values.");
        var modeRedo=modeUndo.CreateInverse(session,modeUndoAck,Guid.NewGuid());
        Applied(modeRedo.Intent,modeRedo);
        Check(StageMoneyBasis().Digest==systemAfter.Digest,"Own mode conversion redo did not restore the system mode.");
        var nextSystems=SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce,systemAfter,
            systemAmounts.ToDictionary(p=>p.Key,_=>23.75m),Guid.NewGuid(),peer);
        var nextSystemsAck=Applied(nextSystems.Intent,nextSystems);
        var nextSystemsUndo=nextSystems.CreateInverse(peer,nextSystemsAck,Guid.NewGuid());
        var nextSystemsUndoAck=Applied(nextSystemsUndo.Intent,nextSystemsUndo);
        Check(StageMoneyBasis().Digest==systemAfter.Digest,"Own systems inverse did not restore exact native amounts.");
        var nextSystemsRedo=nextSystemsUndo.CreateInverse(peer,nextSystemsUndoAck,Guid.NewGuid());
        Applied(nextSystemsRedo.Intent,nextSystemsRedo);
        Check(StageMoneyBasis().Finance!.Systems.All(s=>s.Amount.Equals(SqlWriteValue.From(23.75d))),
            "Own systems redo did not restore exact native amounts.");
        Pass("s1_schema32_stage_independent_money_and_systems_atomic_receipt");

        // Stage-system money already owns the exclusive parent/member State
        // fences. Increasing the exact native system list must not allocate a
        // separate app-lock or exceed the executor's SQL parameter budget.
        var maxFinance = StageMoneyBasis();
        var maxSystems = Enumerable.Range(1, SqlStageTargetCommand.MaxSystems)
            .Select(i => new SqlServerStages.StageSystemMoneyOriginal(10000000L+i, "S"+i, SqlWriteValue.From(0d))).ToArray();
        var maxBasis = maxFinance with { Finance = maxFinance.Finance! with { Systems = maxSystems } };
        var maxCommand = SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce,maxBasis,
            maxSystems.ToDictionary(s=>s.Id,_=>1m),Guid.NewGuid(),session);
        var maxScope = maxCommand.PrepareScope(maxCommand.Intent);
        Check(maxCommand.Intent.Changes.Count==SqlStageTargetCommand.MaxSystems+7 &&
            maxScope.Requests.Count==systemMoney.PrepareScope(systemMoney.Intent).Requests.Count &&
            maxScope.Requests.Count+2<=SqlWriteScopeLocks.MaxRequests &&
            maxScope.ConflictsWith(stageRename.PrepareScope(stageRename.Intent)) &&
            !maxScope.ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Maximum stage-system money widened the local fence or lost receipt targets.");

        const int extraSystemCount=1001;
        var extraTag="S1 stage money batch "+Guid.NewGuid().ToString("N");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var seed=new SqlCommand("""
                WITH numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<@count)
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,smr_amount)
                SELECT @stage,@tag,10000+n,N'',N'',CASE WHEN n%2=0 THEN NULL ELSE 0 END
                FROM numbers OPTION(MAXRECURSION 0);
                """,conn,tx);
            seed.Parameters.Add("@count",SqlDbType.Int).Value=extraSystemCount;
            seed.Parameters.Add("@stage",SqlDbType.BigInt).Value=stages[1].Stage;
            seed.Parameters.Add("@tag",SqlDbType.NVarChar,100).Value=extraTag;
            Check(seed.ExecuteNonQuery()==extraSystemCount,"Missing large stage-system fixture.");
            tx.Commit();
        }
        var largeBasis=StageMoneyBasis();
        var largeAmounts=largeBasis.Finance!.Systems.ToDictionary(s=>s.Id,
            s=>s.Name==extraTag?0.25m:s.Presentation.Amount);
        Check(largeAmounts.Count==systemAmounts.Count+extraSystemCount &&
            largeBasis.Finance!.Systems.Count(s=>s.Name==extraTag && s.Amount.Value is null)==extraSystemCount/2,
            "Incomplete large native stage system capture (including SQL NULL).");
        var large=SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce,largeBasis,largeAmounts,Guid.NewGuid(),session);
        var largeStale=SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce,largeBasis,largeAmounts,Guid.NewGuid(),peer);
        var largeAck=Applied(large.Intent,large);
        var largeReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>large.ReadReceiptValues(conn,tx,ct),default));
        var largeAfter=StageMoneyBasis();
        Check(largeAck.Receipt!.Changes.Count==largeAmounts.Count+7 &&
            largeAck.Receipt.Changes.All(c=>largeReadback.TryGetValue(c.Target,out var value)&&value.Equals(c.After)) &&
            largeAfter.Money.Stages.Where(s=>s.Id!=stages[1].Stage)
                .SequenceEqual(largeBasis.Money.Stages.Where(s=>s.Id!=stages[1].Stage)) &&
            largeAfter.ParentSmr==largeBasis.ParentSmr+extraSystemCount*0.25m &&
            Execute(largeStale.Intent,largeStale).State==SqlWriteExecutionState.Rejected,
            "Multi-batch stage-system money lost native receipt, changed a sibling, or accepted stale input.");
        var largeUndo=large.CreateInverse(session,largeAck,Guid.NewGuid());
        Applied(largeUndo.Intent,largeUndo);
        Check(StageMoneyBasis().Digest==largeBasis.Digest,"Large system inverse did not restore native amounts.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var remove=new SqlCommand("DELETE dbo.systems WHERE contract_id=@stage AND name=@tag AND (smr_amount=0 OR smr_amount IS NULL)",conn,tx);
            remove.Parameters.Add("@stage",SqlDbType.BigInt).Value=stages[1].Stage;
            remove.Parameters.Add("@tag",SqlDbType.NVarChar,100).Value=extraTag;
            Check(remove.ExecuteNonQuery()==extraSystemCount,"Large stage-system fixture cleanup failed.");
            tx.Commit();
        }
        Pass("s1_schema32_stage_systems_bounded_large_atomic_native_receipt_and_inverse");

        // A signed sibling act is historical and must not prevent unrelated
        // own-stage money. A malformed line from that act into the edited
        // stage is a different dependency and must reject a stale intent.
        long siblingActId, siblingLineId, siblingPosition, editedPosition;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var seed=new SqlCommand("""
                DECLARE @old bigint=(SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@sibling AND p.parent_id IS NULL ORDER BY p.id);
                DECLARE @edited bigint=(SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@stage AND p.parent_id IS NULL ORDER BY p.id);
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@sibling,N'S1 money sibling','20261214','20261201','20261214',1);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price) VALUES(@act,@old,1,2,3);
                SELECT @act,CONVERT(bigint,SCOPE_IDENTITY()),@old,@edited;
                """,conn,tx);
            seed.Parameters.Add("@sibling",SqlDbType.BigInt).Value=stages[0].Stage;
            seed.Parameters.Add("@stage",SqlDbType.BigInt).Value=stages[1].Stage;
            using(var rr=seed.ExecuteReader())
            {
                Check(rr.Read(),"Missing signed sibling act fixture.");
                siblingActId=SqlInteger.ReadInt64(rr,0); siblingLineId=SqlInteger.ReadInt64(rr,1);
                siblingPosition=SqlInteger.ReadInt64(rr,2); editedPosition=SqlInteger.ReadInt64(rr,3);
            }
            tx.Commit();
        }
        var siblingSafeBasis=StageMoneyBasis();
        Check(!siblingSafeBasis.Money.HasProtectedDocuments,"Local signed sibling wrongly blocks own stage money.");
        var ownMoney=SetStageMoney(31m,4m,session);
        var ownMoneyAck=Applied(ownMoney.Intent,ownMoney);
        var ownMoneyUndo=ownMoney.CreateInverse(session,ownMoneyAck,Guid.NewGuid());
        Applied(ownMoneyUndo.Intent,ownMoneyUndo);
        Check(StageMoneyBasis().Digest==siblingSafeBasis.Digest,"Own money inverse changed signed sibling amounts.");
        var crossOwnerStale=SetStageMoney(70m,5m,session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var point=new SqlCommand("""
                UPDATE dbo.act_lines SET position_id=@edited
                WHERE id=@line AND act_id=@act AND position_id=@old AND qty=1 AND price=2 AND work_price=3
                    AND EXISTS(SELECT 1 FROM dbo.acts WHERE id=@act AND signed=1);
                """,conn,tx);
            point.Parameters.Add("@edited",SqlDbType.BigInt).Value=editedPosition;
            point.Parameters.Add("@line",SqlDbType.BigInt).Value=siblingLineId;
            point.Parameters.Add("@act",SqlDbType.BigInt).Value=siblingActId;
            point.Parameters.Add("@old",SqlDbType.BigInt).Value=siblingPosition;
            Check(point.ExecuteNonQuery()==1,"Own money changed signed sibling line or fixture missing.");
            tx.Commit();
        }
        Check(!Await(SqlStageTargetCommand.CaptureOwnedDialogAsync(cs,nonce,stages[1].Full,stages[1].Stage)).CanSubmit &&
            Execute(crossOwnerStale.Intent,crossOwnerStale).State==SqlWriteExecutionState.Rejected,
            "Cross-owner act line did not block own-stage money.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var cleanup=new SqlCommand("""
                DELETE dbo.act_lines WHERE id=@line AND act_id=@act AND position_id=@edited
                    AND qty=1 AND price=2 AND work_price=3;
                IF @@ROWCOUNT<>1 THROW 51007,'Unexpected sibling line',1;
                DELETE dbo.acts WHERE id=@act AND signed=1;
                IF @@ROWCOUNT<>1 THROW 51007,'Unexpected sibling act',1;
                """,conn,tx);
            cleanup.Parameters.Add("@line",SqlDbType.BigInt).Value=siblingLineId;
            cleanup.Parameters.Add("@act",SqlDbType.BigInt).Value=siblingActId;
            cleanup.Parameters.Add("@edited",SqlDbType.BigInt).Value=editedPosition;
            cleanup.ExecuteNonQuery();
            tx.Commit();
        }
        Check(StageMoneyBasis().Digest==siblingSafeBasis.Digest,"Rejected cross-owner money changed the group.");
        Pass("s1_schema32_stage_money_signed_sibling_and_cross_owner_guard");
        var beforeAct=SetStageMoney(70m,5m,session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var draftAct=new SqlCommand("""
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                VALUES(@stage,N'S1 guard','20261214','20261201','20261214',0)
                """,conn,tx);
            draftAct.Parameters.Add("@stage",SqlDbType.BigInt).Value=stages[1].Stage;
            Check(draftAct.ExecuteNonQuery()==1,"Missing owned draft guard fixture.");
            tx.Commit();
        }
        var blockedDialog=Await(SqlStageTargetCommand.CaptureOwnedDialogAsync(cs,nonce,stages[1].Full,stages[1].Stage));
        Check(!blockedDialog.CanSubmit && Execute(beforeAct.Intent,beforeAct).State==SqlWriteExecutionState.Rejected,
            "A new dependent draft KS did not block the earlier money intent.");
        try { _=StageTarget(1,222m,session); throw new Exception("Target with dependent draft KS admitted."); }
        catch(SqlWriteDependencyException) { }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,stages[1].Full);
            using var removeAct=new SqlCommand("DELETE dbo.acts WHERE contract_id=@stage AND number=N'S1 guard' AND signed=0",conn,tx);
            removeAct.Parameters.Add("@stage",SqlDbType.BigInt).Value=stages[1].Stage;
            Check(removeAct.ExecuteNonQuery()==1,"Missing owned draft guard cleanup.");
            tx.Commit();
        }
        var delayedTarget=StageTarget(1,222m,session);
        var creationParent=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.contracts WHERE name=N'S1 creation parent'",conn,tx);
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        var emptyStageDistribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(emptyStageDistribution.Stages.Count==0 && emptyStageDistribution.Remaining is null &&
            emptyStageDistribution.Totals.Count==0 && emptyStageDistribution.Rows.Single().Qty==10m &&
            emptyStageDistribution.Rows.Single().Rest==10m &&
            emptyStageDistribution.Rows.Single().PerStage.Length==0 &&
            emptyStageDistribution.Rows.Single().StageFormulas.Count==0,
            "Empty stage batch lost full KP roots or fabricated a remainder document.");
        // Repeated external directory references must survive deletion and
        // restoration without losing the root/component source relationships.
        long creationCatalog;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                INSERT dbo.catalog_items([key],name,unit) VALUES(@key,N'S1 restore reference',N'шт');
                DECLARE @catalog bigint=CONVERT(bigint,SCOPE_IDENTITY());
                UPDATE p SET catalog_item_id=@catalog FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@full;
                IF @@ROWCOUNT<>2 THROW 51007,'Unexpected stage source fixture',1;
                SELECT @catalog;
                """,conn,tx);
            seed.Parameters.Add("@key",SqlDbType.NVarChar,600).Value="S1 restore "+Guid.NewGuid().ToString("N");
            seed.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
            creationCatalog=SqlInteger.RequireInt64(seed.ExecuteScalar());
            tx.Commit();
        }
        SqlStageCreationCommand CreateStage(bool rest,Guid owner)=>SqlStageCreationCommand.CreateOwnedSchema32(
            nonce,Await(SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,rest)),Guid.NewGuid(),owner);
        var disabledCreation=CreateStage(false,session);
        Check(Execute(disabledCreation.Intent,disabledCreation).State==SqlWriteExecutionState.Rejected,
            "Disabled stage creation executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlStageCreationCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing stage creation registration.");
            tx.Commit();
        }
        var createStage=CreateStage(false,session);
        var staleCreate=CreateStage(false,peer);
        Check(!createStage.PrepareScope(createStage.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Stage creation scope is not object-local.");
        var createAck=Applied(createStage.Intent,createStage);
        var createdId=Await(createStage.ReadConfirmedCreatedIdAsync(cs,session,createAck));
        Check(Execute(staleCreate.Intent,staleCreate).State==SqlWriteExecutionState.Rejected,
            "Stale stage numbering accepted.");
        foreach(var restFault in new[]{"tag rules","component quantity","root area NULL to zero"})
        using(var tagConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tagTx=tagConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(tagConn,tagTx,SqlStageCreationCommand.FixtureKind,creationParent);
            using var seedTag=new SqlCommand("""
                INSERT dbo.tags([key],name,rules) VALUES(N's1-rest-tag-proof',N'Rest tag proof',N'{}');
                UPDATE dbo.contracts SET form=N's1-rest-tag-proof' WHERE id=@full;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing remainder parent',1;
                """,tagConn,tagTx);
            seedTag.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
            seedTag.ExecuteNonQuery();
            var taggedOriginal=SqlStageCreationCommand.Read(tagConn,tagTx,creationParent,true);
            var taggedRest=SqlStageCreationCommand.CreateOwnedSchema32(nonce,taggedOriginal,Guid.NewGuid(),session);
            var preparedRest=SqlWriteExecutor.Prepare(taggedRest.Intent,taggedRest);
            var priorRest=SqlWritePreparation.Read(tagConn,tagTx,preparedRest.ExecutionScope,preparedRest.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(priorRest.State==SqlWriteJournalState.NotRecorded,"Rest tag fault requires fresh intent.");
            var fault=restFault switch
            {
                "tag rules" => """UPDATE dbo.tags SET rules=N'{"round_rows":true}' WHERE [key]=N's1-rest-tag-proof';""",
                _ => $"""
                    UPDATE p SET {(restFault=="component quantity"?"qty=p.qty+1":"area_manual=0")} FROM dbo.positions p
                    JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
                    WHERE c.stage_of={creationParent.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                      AND c.stage_rest=1 AND p.stage_src IS NOT NULL
                      AND {(restFault=="component quantity"?"p.parent_id IS NOT NULL":"p.parent_id IS NULL AND p.area_manual IS NULL")};
                    IF @@ROWCOUNT<>1 THROW 51007,'Missing exact remainder fault target',1;
                    """
            };
            using var tagTrigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_rest_tag_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    {fault}
                END;
                """,tagConn,tagTx);
            tagTrigger.ExecuteNonQuery();
            var expectedFault=restFault switch
            {
                "tag rules" => "Изменены формы полного КП или созданного остатка.",
                "component quantity" => "Итоговый состав и количества остатка не подтверждены после пересчёта сумм.",
                _ => "Изменились исходные формулы или расценки корня остатка."
            };
            var refusedRest=false;
            try { _=taggedRest.ApplyAndRecord(tagConn,tagTx,taggedRest.Intent); }
            catch(InvalidDataException ex) when(ex.Message==expectedFault)
            {
                refusedRest=SqlWriteReceiptStore.Lookup(tagConn,tagTx,taggedRest.Intent).State==
                    SqlWriteJournalState.Recorded;
            }
            finally { tagTx.Rollback(); }
            Check(refusedRest,"Rest creation accepted changed "+restFault+" after provisional journal INSERT.");
        }
        var createRest=CreateStage(true,session);
        var staleRest=CreateStage(true,peer);
        var restAck=Applied(createRest.Intent,createRest);
        var restId=Await(createRest.ReadConfirmedCreatedIdAsync(cs,session,restAck));
        var createdDistribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(createdDistribution.Stages.Count==1 && createdDistribution.Stages[0].Id==createdId &&
            createdDistribution.Remaining?.Id==restId && createdDistribution.Remaining.Locked &&
            createdDistribution.Rows.Single().Rest==10m &&
            createdDistribution.Totals.Single(t=>t.Id==restId).Materials==20m &&
            createdDistribution.Totals.Single(t=>t.Id==restId).Smr==100m &&
            createdDistribution.Totals.Single(t=>t.Id==restId).Transport==20m &&
            createdDistribution.Totals.Single(t=>t.Id==restId).Pnr==10m,
            "Created stage/rest membership or totals not confirmed.");
        var component=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.positions parent ON parent.id=p.parent_id
                WHERE sy.contract_id=@rest AND p.name=N'S1 creation component' AND parent.name=N'S1 creation source'
                """,conn,tx);
            cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            return SqlReadCancellation.Scalar(cmd,ct);
        },default));
        Check(Equals(component,4d),"Created rest lost exact scaled component.");
        Check(Execute(staleRest.Intent,staleRest).State==SqlWriteExecutionState.Rejected,
            "Second computed rest accepted.");
        Check(Await(createRest.ReadConfirmedCreatedIdAsync(cs,session,
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,createRest.Intent)))==restId,
            "Rest identity lost after journal reconciliation.");
        Pass("s1_schema32_stage_creation_exact_number_rest_and_reconciliation");
        // Exact roots/components and the existing derived rest are exercised
        // on the separate creation group, not on the signed target scenario.
        var allocationSource=createdDistribution.Rows.Single().SrcId;
        SqlStageAllocationCommand Allocation(decimal qty,string? formula,Guid owner)=>
            SqlStageAllocationCommand.CreateOwnedSchema32(nonce,
                Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,createdId,[allocationSource])),
                [new(createdId,allocationSource,qty,formula)],Guid.NewGuid(),owner);
        var disabledAllocation=Allocation(3m,"=1+2",session);
        Check(Execute(disabledAllocation.Intent,disabledAllocation).State==SqlWriteExecutionState.Rejected,
            "Disabled stage allocation executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlStageAllocationCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing stage allocation registration.");
            tx.Commit();
        }
        var allocate=Allocation(3m,"=1+2",session);
        var staleAllocation=Allocation(4m,null,peer);
        var displayed=createdDistribution.Cursor;
        var broken=new SqlWriteFeedCursor(displayed.ProtocolEpoch,displayed.Version,
            displayed.TrackingStartVersion,displayed.JournalTableObjectId==int.MaxValue ? 1 : displayed.JournalTableObjectId+1);
        try
        {
            _=Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,createdId,
                [allocationSource],displayed:broken));
            throw new InvalidOperationException("Stage capture accepted a replaced journal in the same epoch.");
        }
        catch(InvalidOperationException ex) when(ex.Message=="S-01: недоступен согласованный снимок. Обновите данные.") { }
        Check(!allocate.PrepareScope(allocate.Intent).ConflictsWith(foreign.PrepareScope(foreign.Intent)),
            "Stage allocation scope is not parent-local.");
        var allocated=Applied(allocate.Intent,allocate);
        var distributionAfter=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(allocated.Receipt?.Changes.Count==4 && distributionAfter.Rows.Single().PerStage.Single()==3m &&
            distributionAfter.Rows.Single().Rest==7m &&
            distributionAfter.Rows.Single().StageFormulas.Single()=="=1+2" &&
            distributionAfter.Totals.Single(t=>t.Id==createdId).Smr==30m &&
            distributionAfter.Totals.Single(t=>t.Id==restId).Smr==70m,
            "Allocation, components, formula or derived money not confirmed.");
        Check(Execute(staleAllocation.Intent,staleAllocation).State==SqlWriteExecutionState.Rejected,
            "Stale stage allocation applied.");

        // A journal trigger clears only the stage formula after the ordinary writer.
        // Keep quantity and all financial values identical: totals alone cannot detect it.
        var inlineFault=Allocation(3m,"=2+1",session);
        var inlinePlan=SqlWriteExecutor.Prepare(inlineFault.Intent,inlineFault);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var prior=SqlWritePreparation.Read(conn,tx,inlinePlan.ExecutionScope,inlineFault.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Inline journal fault requires a fresh intent.");
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_inline_stage_formula_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE p SET formulas=N'' FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id={createdId.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                      AND p.stage_src={allocationSource.ToString(System.Globalization.CultureInfo.InvariantCulture)}
                      AND p.parent_id IS NULL;
                    IF @@ROWCOUNT<>1 THROW 51007,'Missing inline fixture target',1;
                END;
                """,conn,tx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=inlineFault.ApplyAndRecord(conn,tx,inlineFault.Intent); }
            catch(InvalidOperationException ex) when(ex.Message=="Actual receipt does not match the exact submitted command.")
            {
                refused=SqlWriteReceiptStore.Lookup(conn,tx,inlineFault.Intent).State==SqlWriteJournalState.Recorded;
            }
            finally { tx.Rollback(); }
            Check(refused,"Inline allocation acknowledged a changed native formula after the journal INSERT.");
        }
        var rolledBackInline=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(rolledBackInline.Rows.Single().StageFormulas.Single()=="=1+2" &&
            rolledBackInline.Rows.Single().PerStage.Single()==3m && rolledBackInline.Rows.Single().Rest==7m &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,inlineFault.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "Faulted inline formula or provisional receipt escaped rollback.");
        Pass("s1_schema32_inline_allocation_formula_journal_trigger_rollback");

        // A note on the full KP is the existing scalar business operation.
        // Allocation holds an exclusive state fence for the full document;
        // it must not copy a racing source note into stage/rest.
        var linkedOriginal=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(creationParent,allocationSource)],estimateScalarOnly:true).Single();
        var linkedEdit=SqlSchema32NoteCommand.Create(nonce,linkedOriginal,Guid.NewGuid(),peer,"S1 linked source note");
        Check(allocate.PrepareScope(allocate.Intent).ConflictsWith(linkedEdit.PrepareScope(linkedEdit.Intent)),
            "Stage allocation and source note lacked a shared transaction fence.");
        string LinkedStageNotes()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT (SELECT p.id,p.note FROM dbo.positions p
                    JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id IN(@stage,@rest)
                    ORDER BY p.id FOR JSON PATH, INCLUDE_NULL_VALUES);
                """,conn,tx);
            cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            return (string)SqlReadCancellation.Scalar(cmd,ct)!;
        },default));
        var linkedBefore=LinkedStageNotes();
        var linkedAck=Applied(linkedEdit.Intent,linkedEdit);
        Check(LinkedStageNotes()==linkedBefore &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
                [(creationParent,allocationSource)],estimateScalarOnly:true).Single().OriginalNote.Value,"S1 linked source note"),
            "Source note changed stage/rest or was not confirmed.");
        var linkedInverse=linkedEdit.CreateInverse(peer,linkedAck,Guid.NewGuid());
        Applied(linkedInverse.Intent,linkedInverse);
        Check(LinkedStageNotes()==linkedBefore &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
                [(creationParent,allocationSource)],estimateScalarOnly:true).Single().OriginalNote.Equals(linkedOriginal.OriginalNote),
            "Source note inverse changed stage/rest or lost native evidence.");
        Pass("s1_schema32_estimate_note_stage_source_fence_and_history");

        // A direct stage edit owns that physical row, not its source or
        // computed remainder; allocation's state fence must still conflict.
        var directStageRow=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@stage AND p.stage_src=@source AND p.parent_id IS NULL;
                """,conn,tx);
            cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=allocationSource;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        SqlNoteWriteBaseline DirectStageNote() =>
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(createdId,directStageRow)],estimateScalarOnly:true).Single();
        var directStageOriginal=DirectStageNote();
        Check(directStageOriginal.NoteOwner?.StageOf==creationParent &&
            directStageOriginal.StageSourceId==allocationSource,"Missing exact stage/source note identity.");
        var directStageWrite=SqlSchema32NoteCommand.Create(nonce,directStageOriginal,Guid.NewGuid(),session,"S1 direct stage note");
        Check(allocate.PrepareScope(allocate.Intent).ConflictsWith(directStageWrite.PrepareScope(directStageWrite.Intent)),
            "Direct stage note does not share the allocation fence.");
        var directStageAck=Applied(directStageWrite.Intent,directStageWrite);
        Check(Equals(DirectStageNote().OriginalNote.Value,"S1 direct stage note") &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(creationParent,allocationSource)],
                estimateScalarOnly:true).Single().OriginalNote.Equals(linkedOriginal.OriginalNote),
            "Direct stage note overwrote its source.");
        var directStageUndo=directStageWrite.CreateInverse(session,directStageAck,Guid.NewGuid());
        Applied(directStageUndo.Intent,directStageUndo);
        Check(LinkedStageNotes()==linkedBefore && DirectStageNote().OriginalNote.Equals(directStageOriginal.OriginalNote),
            "Direct stage note inverse failed to restore exact values.");
        Pass("s1_schema32_estimate_note_direct_stage_owner_and_inverse");
        SqlStageTargetCommand Proportional(Guid owner)=>SqlStageTargetCommand.CreateMoneyOwnedSchema32(
            nonce,Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,creationParent,createdId)),
            999m,999m,null,Guid.NewGuid(),owner);
        var staleProportional=Proportional(peer);
        // Deliberate owned-fixture drift of derived money, not a legacy writer.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageTargetCommand.FixtureKind,creationParent);
            using var driftMoney=new SqlCommand(
                "UPDATE dbo.contracts SET smr_amount=99,transport_amount=99,pnr_amount=99 WHERE id=@stage",conn,tx);
            driftMoney.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            Check(driftMoney.ExecuteNonQuery()==1,"Missing owned proportional stage.");
            tx.Commit();
        }
        Check(Execute(staleProportional.Intent,staleProportional).State==SqlWriteExecutionState.Rejected,
            "Stale proportional money command applied.");
        var proportional=Proportional(session);
        var proportionalAck=Applied(proportional.Intent,proportional);
        var proportionalAfter=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,creationParent,createdId));
        var proportionalStage=proportionalAfter.Money.Stages.Single(s=>s.Id==createdId);
        Check(proportionalAck.Receipt?.Changes.Count==5 &&
            proportionalStage.Smr.Equals(SqlWriteValue.From(30d)) &&
            proportionalStage.Transport.Equals(SqlWriteValue.From(6d)) &&
            proportionalStage.Pnr.Equals(SqlWriteValue.From(3d)) &&
            proportionalAfter.Money.Smr.Equals(SqlWriteValue.From(100d)),
            "Unsigned proportional refresh used manual values or changed parent.");
        Pass("s1_schema32_stage_unsigned_proportional_exact_receipt");
        // Parent source edits update only the selected proportional share.
        // Exact undo restores the previously confirmed native group.
        SqlStageTargetCommand.ParentArticleOriginal ParentArticleBasis(SqlTotalsArticle article)=>
            Await(SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(cs,nonce,creationParent,article));
        SqlStageTargetCommand ParentArticle(SqlTotalsArticle article,decimal amount,Guid owner)
        {
            var basis=ParentArticleBasis(article);
            return SqlStageTargetCommand.CreateParentArticleOwnedSchema32(nonce,basis,basis.Articles,
                article,amount,Guid.NewGuid(),owner);
        }
        foreach(var (article,value,stageValue) in new[]{
            (SqlTotalsArticle.SmrAmount,150m,45d),
            (SqlTotalsArticle.TransportAmount,50m,15d),
            (SqlTotalsArticle.PnrAmount,20m,6d)})
        {
            var parentOriginal=ParentArticleBasis(article);
            Check(parentOriginal.Articles.CanUseParentMoneyArticle(article),"Missing parent source article capability.");
            var parentArticle=ParentArticle(article,value,session);
            var staleParentArticle=ParentArticle(article,value+1m,peer);
            var parentAck=Applied(parentArticle.Intent,parentArticle);
            var parentAfter=ParentArticleBasis(article);
            var selectedStage=parentAfter.Money.Stages.Single(s=>s.Id==createdId);
            var observed=article switch{
                SqlTotalsArticle.SmrAmount=>selectedStage.Smr,
                SqlTotalsArticle.TransportAmount=>selectedStage.Transport,
                _=>selectedStage.Pnr};
            Check(parentAfter.Articles.Value(article).Equals(SqlWriteValue.From((double)value)) &&
                observed.Equals(SqlWriteValue.From(stageValue)),"Source article did not propagate the canonical share.");
            Check(Execute(staleParentArticle.Intent,staleParentArticle).State==SqlWriteExecutionState.Rejected,
                "Stale parent article applied.");
            var parentReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>parentArticle.ReadReceiptValues(conn,tx,ct),default));
            Check(parentAck.Receipt!.Changes.All(c=>parentReadback.TryGetValue(c.Target,out var v)&&v.Equals(c.After)),
                "Parent article receipt did not confirm dependent shares.");
            var parentUndo=parentArticle.CreateInverse(session,parentAck,Guid.NewGuid());
            var parentUndoAck=Applied(parentUndo.Intent,parentUndo);
            Check(ParentArticleBasis(article).Digest==parentOriginal.Digest,"Parent article inverse did not restore native group.");
            var parentRedo=parentUndo.CreateInverse(session,parentUndoAck,Guid.NewGuid());
            var parentRedoAck=Applied(parentRedo.Intent,parentRedo);
            Check(ParentArticleBasis(article).Digest==parentAfter.Digest,"Parent article redo did not restore native group.");
            var parentReset=parentRedo.CreateInverse(session,parentRedoAck,Guid.NewGuid());
            Applied(parentReset.Intent,parentReset);
            Check(ParentArticleBasis(article).Digest==parentOriginal.Digest,"Parent article reset did not restore native group.");
        }
        // A prior independent PNR commit must not invalidate an already
        // displayed transport input or be overwritten by its own inverse.
        var sourcePnr=ParentArticleBasis(SqlTotalsArticle.PnrAmount);
        var sourceTransport=ParentArticleBasis(SqlTotalsArticle.TransportAmount);
        var pendingTransport=ParentArticle(SqlTotalsArticle.TransportAmount,50m,session);
        var peerPnr=ParentArticle(SqlTotalsArticle.PnrAmount,20m,peer);
        var peerPnrAck=Applied(peerPnr.Intent,peerPnr);
        var peerPnrAfter=ParentArticleBasis(SqlTotalsArticle.PnrAmount);
        var pendingTransportAck=Applied(pendingTransport.Intent,pendingTransport);
        Check(ParentArticleBasis(SqlTotalsArticle.PnrAmount).Digest==peerPnrAfter.Digest,
            "Independent PNR changed during a transport article save.");
        var transportUndo=pendingTransport.CreateInverse(session,pendingTransportAck,Guid.NewGuid());
        Applied(transportUndo.Intent,transportUndo);
        Check(ParentArticleBasis(SqlTotalsArticle.PnrAmount).Digest==peerPnrAfter.Digest &&
            ParentArticleBasis(SqlTotalsArticle.TransportAmount).Digest==sourceTransport.Digest,
            "Own transport inverse overwrote another user's PNR.");
        var peerPnrUndo=peerPnr.CreateInverse(peer,peerPnrAck,Guid.NewGuid());
        Applied(peerPnrUndo.Intent,peerPnrUndo);
        Check(ParentArticleBasis(SqlTotalsArticle.PnrAmount).Digest==sourcePnr.Digest,
            "Peer PNR inverse did not restore source.");
        var parentCalculatorBefore=ParentArticleBasis(SqlTotalsArticle.TransportAmount);
        const string parentCalculatorNote="{\"percent\":5,\"total\":19.25}";
        var parentCalculatorSuppliers=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlServerCostOperations.ReadSupplierCosts(conn,tx,creationParent,false,ct),default));
        var parentCalculator=SqlStageTargetCommand.CreateParentTransportOwnedSchema32(nonce,parentCalculatorBefore,
            parentCalculatorBefore.Articles,19.25m,50m,parentCalculatorNote,parentCalculatorSuppliers,
            Guid.NewGuid(),session,Guid.NewGuid(),false);
        var parentCalculatorAck=Applied(parentCalculator.Intent,parentCalculator);
        var parentCalculatorAfter=ParentArticleBasis(SqlTotalsArticle.TransportAmount);
        Check(parentCalculatorAfter.Articles.Value(SqlTotalsArticle.TransportCost).Equals(SqlWriteValue.From(19.25d)) &&
            parentCalculatorAfter.Articles.Value(SqlTotalsArticle.TransportAmount).Equals(SqlWriteValue.From(50d)) &&
            parentCalculatorAfter.Articles.TransportNote!.Equals(SqlWriteValue.From(parentCalculatorNote)) &&
            parentCalculatorAfter.Money.Stages.Single(s=>s.Id==createdId).Transport.Equals(SqlWriteValue.From(15d)),
            "Parent transport calculator did not confirm cost/note and proportional shares.");
        var parentCalculatorReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>parentCalculator.ReadReceiptValues(conn,tx,ct),default));
        Check(parentCalculatorAck.Receipt!.Changes.All(c=>parentCalculatorReadback.TryGetValue(c.Target,out var v)&&v.Equals(c.After)),
            "Parent transport calculator receipt lost a native field.");
        var parentCalculatorUndo=parentCalculator.CreateInverse(session,parentCalculatorAck,Guid.NewGuid());
        var parentCalculatorUndoAck=Applied(parentCalculatorUndo.Intent,parentCalculatorUndo);
        var parentCalculatorUndone=ParentArticleBasis(SqlTotalsArticle.TransportAmount);
        Check(parentCalculatorUndone.Digest==parentCalculatorBefore.Digest &&
            parentCalculatorUndone.Articles.SameTransportEvidence(parentCalculatorBefore.Articles),
            "Parent calculator inverse did not restore native cost/note and shares.");
        var parentCalculatorRedo=parentCalculatorUndo.CreateInverse(session,parentCalculatorUndoAck,Guid.NewGuid());
        var parentCalculatorRedoAck=Applied(parentCalculatorRedo.Intent,parentCalculatorRedo);
        Check(ParentArticleBasis(SqlTotalsArticle.TransportAmount).Articles.SameTransportEvidence(parentCalculatorAfter.Articles),
            "Parent calculator redo did not restore native cost/note.");
        var parentCalculatorReset=parentCalculatorRedo.CreateInverse(session,parentCalculatorRedoAck,Guid.NewGuid());
        Applied(parentCalculatorReset.Intent,parentCalculatorReset);
        Check(ParentArticleBasis(SqlTotalsArticle.TransportAmount).Digest==parentCalculatorBefore.Digest,
            "Parent calculator reset did not restore shares.");
        var parentFaultBasis=ParentArticleBasis(SqlTotalsArticle.TransportAmount);
        var parentFault=ParentArticle(SqlTotalsArticle.TransportAmount,50m,session);
        var parentPrepared=SqlWriteExecutor.Prepare(parentFault.Intent,parentFault);
        using(var parentConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var parentTx=parentConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(parentConn,parentTx,nonce);
            var priorParent=SqlWritePreparation.Read(parentConn,parentTx,parentPrepared.ExecutionScope,
                parentPrepared.Intent,admitMissing:true,schema32FixtureNonce:nonce);
            Check(priorParent.State==SqlWriteJournalState.NotRecorded,"Parent article fault requires fresh intent.");
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_parent_article_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.contracts SET transport_amount=ISNULL(transport_amount,0)+1
                    WHERE id={createdId.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                END;
                """,parentConn,parentTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=parentFault.ApplyAndRecord(parentConn,parentTx,parentFault.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Пропорциональные суммы или материальная база полного КП изменились после записи.")
            {
                refused=SqlWriteReceiptStore.Lookup(parentConn,parentTx,parentFault.Intent).State==SqlWriteJournalState.Recorded;
            }
            finally { parentTx.Rollback(); }
            Check(refused,"Parent article accepted a mutated dependent share after journal.");
        }
        Check(ParentArticleBasis(SqlTotalsArticle.TransportAmount).Digest==parentFaultBasis.Digest,
            "Faulted parent article escaped rollback.");
        Pass("s1_schema32_parent_source_articles_proportional_undo_journal_rollback");
        // The journal trigger changes two native inputs while retaining their
        // displayed material product; only the terminal exact basis sees it.
        var stageJournalCommand=Proportional(session);
        var stageJournalPrepared=SqlWriteExecutor.Prepare(stageJournalCommand.Intent,stageJournalCommand);
        using(var stageJournalConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var stageJournalTx=stageJournalConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(stageJournalConn,stageJournalTx,nonce);
            var priorStageJournal=SqlWritePreparation.Read(stageJournalConn,stageJournalTx,
                stageJournalPrepared.ExecutionScope,stageJournalPrepared.Intent,admitMissing:true,schema32FixtureNonce:nonce);
            Check(priorStageJournal.State==SqlWriteJournalState.NotRecorded,"Stage journal fault needs a fresh intent.");
            using var stageJournalTrigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_stage_material_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.positions SET qty=qty*2,price=price/2
                    WHERE id={allocationSource.ToString(System.Globalization.CultureInfo.InvariantCulture)};
                END;
                """,stageJournalConn,stageJournalTx);
            stageJournalTrigger.ExecuteNonQuery();
            var refusedStageJournal=false;
            try { _=stageJournalCommand.ApplyAndRecord(stageJournalConn,stageJournalTx,stageJournalCommand.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Материальная база этапа или полного КП изменилась после пересчёта.")
            {
                refusedStageJournal=SqlWriteReceiptStore.Lookup(stageJournalConn,stageJournalTx,stageJournalCommand.Intent)
                    .State==SqlWriteJournalState.Recorded;
            }
            finally { stageJournalTx.Rollback(); }
            Check(refusedStageJournal,"Proportional stage accepted equal-total raw material drift after the journal INSERT.");
        }
        Check(Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,creationParent,createdId))
            .Digest==proportionalAfter.Digest,"Faulted stage journal verification left partial effects.");
        Pass("s1_schema32_stage_proportional_post_journal_material_rollback");
        // Owned fixture only: simulate a drifted derived component whose
        // parent quantity remains correct. The one-ULP drift is invisible
        // at displayed precision. A formula-only edit must repair
        // it in the same transaction, without a second allocation writer.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var drift=new SqlCommand("""
                UPDATE p SET qty=@qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@rest AND p.parent_id IS NOT NULL AND p.name=N'S1 creation component'
                """,conn,tx);
            drift.Parameters.Add("@qty",SqlDbType.Float).Value=Math.BitIncrement(2.8d);
            drift.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            Check(drift.ExecuteNonQuery()==1,"Missing owned rest component.");
            tx.Commit();
        }
        var repairRestComponent=Allocation(3m,"=2+1",session);
        Applied(repairRestComponent.Intent,repairRestComponent);
        var repaired=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@rest AND p.parent_id IS NOT NULL AND p.name=N'S1 creation component'
                """,conn,tx);
            cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            return SqlReadCancellation.Scalar(cmd,ct);
        },default));
        Check(Equals(repaired,2.8d),"Existing rest component was not repaired when root quantity stayed unchanged.");
        // A derived root that differs by one native ULP must also be repaired,
        // even though its decimal/display quantity still equals the expected rest.
        (long Id,double Qty) ReadRestRoot()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT p.id,p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@rest AND p.parent_id IS NULL AND p.name=N'S1 creation source'
                """,conn,tx);
            cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            using var read=SqlReadCancellation.ExecuteReader(cmd,ct);
            if(!read.Read()) throw new InvalidDataException("Missing derived rest root.");
            var value=(SqlInteger.ReadInt64(read,0),read.GetDouble(1));
            if(read.Read() || read.NextResult()) throw new InvalidDataException("Ambiguous derived rest root.");
            return value;
        },default));
        var restRootBefore=ReadRestRoot();
        Check(restRootBefore.Qty==7d,"Unexpected rest root fixture quantity.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var drift=new SqlCommand("UPDATE dbo.positions SET qty=@qty WHERE id=@id",conn,tx);
            drift.Parameters.Add("@qty",SqlDbType.Float).Value=Math.BitIncrement(restRootBefore.Qty);
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=restRootBefore.Id;
            Check(drift.ExecuteNonQuery()==1,"Missing owned rest root.");
            tx.Commit();
        }
        Check(ReadRestRoot().Qty==Math.BitIncrement(restRootBefore.Qty),"Root drift fixture did not persist.");
        var repairRestRoot=Allocation(3m,"=1+2",session);
        Applied(repairRestRoot.Intent,repairRestRoot);
        Check(ReadRestRoot()==restRootBefore,
            "Hidden native rest quantity drift was not repaired in place.");
        Pass("s1_schema32_stage_existing_rest_exact_root_and_component_refresh");
        // Malformed derived formulas must reject even if all displayed quantities
        // were already correct. Use an owned-fixture drift, never a business bypass.
        string? ReplaceRestFormula(string? value)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var patch=new SqlCommand("""
                DECLARE @old TABLE(formulas nvarchar(max) NULL);
                UPDATE p SET formulas=@f OUTPUT DELETED.formulas INTO @old
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@rest AND p.parent_id IS NOT NULL AND p.name=N'S1 creation component';
                IF (SELECT COUNT(*) FROM @old)<>1 THROW 51000,N'Expected one synthetic rest child',1;
                SELECT formulas FROM @old;
                """,conn,tx);
            patch.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            patch.Parameters.Add("@f",SqlDbType.NVarChar,-1).Value=(object?)value??DBNull.Value;
            var old=patch.ExecuteScalar() as string;
            tx.Commit();
            return old;
        }
        string AllocationRollbackEvidence()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var snapshot=new SqlCommand("""
                SELECT (SELECT c.id,c.smr_amount,c.transport_amount,c.pnr_amount
                    FROM dbo.contracts c WHERE c.id IN(@full,@stage,@rest)
                    ORDER BY c.id FOR JSON PATH, INCLUDE_NULL_VALUES) AS amounts,
                    (SELECT p.id,p.qty,p.formulas,p.parent_id,p.stage_src,p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,p.area_manual
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id IN(@full,@stage,@rest)
                    ORDER BY p.id FOR JSON PATH, INCLUDE_NULL_VALUES) AS positions,
                    (SELECT COUNT_BIG(*) FROM dbo.change_log
                    WHERE contract_id IN(@full,@stage,@rest)) AS audits;
                """,conn,tx);
            snapshot.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
            snapshot.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            snapshot.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
            using var read=SqlReadCancellation.ExecuteReader(snapshot,ct);
            if(!read.Read()) throw new InvalidDataException("Missing owned rollback evidence.");
            return read.GetString(0)+"\n"+read.GetString(1)+"\n"+read.GetInt64(2).ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        },default));
        // Use the existing lifecycle callback to simulate late financial
        // drift after rest and parent money DML, in a rollback-only owned
        // transaction. A valid JSON formula is not enough: it must be exact.
        foreach (var (field, child) in new[] { ("formulas", false), ("purchase_price", false), ("work_sell", false), ("work_cost", true),
            ("area_manual", true) })
        {
            var beforeFault = AllocationRollbackEvidence();
            var reached = false;
            var refused = false;
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    AdmitFixtureDrift(faultConn,faultTx,SqlStageAllocationCommand.FixtureKind,creationParent);
                    try
                    {
                        SqlServerStages.RefreshStageGroup(faultConn,faultTx,creationParent,verifyMoney:true,
                            afterRefresh: () =>
                            {
                                var set = field == "formulas" ? "formulas=@formula" : field + "=ISNULL(p." + field + ",0)+1";
                                using var patch = new SqlCommand("UPDATE p SET " + set +
                                    " FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id" +
                                    " WHERE sy.contract_id=@rest AND p.name=@name" +
                                    (child ? " AND p.parent_id IS NOT NULL" : " AND p.parent_id IS NULL"),faultConn,faultTx);
                                patch.Parameters.Add("@rest",SqlDbType.BigInt).Value=restId;
                                patch.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=child
                                    ? "S1 creation component" : "S1 creation source";
                                if (field == "formulas")
                                    patch.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value="{\"price\":\"=987+1\"}";
                                Check(SqlDmlCount.Execute(patch)==1,"Missing owned rest financial fault target.");
                                reached=true;
                            });
                    }
                    catch (InvalidDataException ex) when (ex.Message ==
                        (child ? "Изменились состав, формула, расценки или площадь комплектующего остатка." :
                            "Изменились исходные формулы или расценки корня остатка."))
                    { refused=true; }
                    Check(reached && refused,"Rest final financial witness accepted late drift.");
                }
                finally
                {
                    if(faultTx.Connection is not null) faultTx.Rollback();
                    SqlWriteProtocolAdmission.Clear(faultConn);
                }
            }
            Check(beforeFault==AllocationRollbackEvidence(),"Rest financial fault rollback changed owned stage group.");
        }
        Pass("s1_schema32_stage_rest_final_formula_and_internal_rate_fault_rollback");
        // Preserve the established SQL NULL/zero no-op, but copy the exact
        // native source price when another synchronized field selects UPDATE.
        var beforeRateForecast = AllocationRollbackEvidence();
        using (var rateConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var rateTx=rateConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                AdmitFixtureDrift(rateConn,rateTx,SqlStageAllocationCommand.FixtureKind,creationParent);
                using (var seedRate=new SqlCommand("""
                    UPDATE dbo.positions SET purchase_price=0 WHERE id=@source;
                    UPDATE dbo.positions SET purchase_price=NULL WHERE id=@rest;
                    """,rateConn,rateTx))
                {
                    seedRate.Parameters.Add("@source",SqlDbType.BigInt).Value=allocationSource;
                    seedRate.Parameters.Add("@rest",SqlDbType.BigInt).Value=restRootBefore.Id;
                    seedRate.ExecuteNonQuery();
                }
                object? Rate()
                {
                    using var readRate=new SqlCommand("SELECT purchase_price FROM dbo.positions WHERE id=@id",rateConn,rateTx);
                    readRate.Parameters.Add("@id",SqlDbType.BigInt).Value=restRootBefore.Id;
                    return readRate.ExecuteScalar();
                }
                SqlServerStages.RefreshStageGroup(rateConn,rateTx,creationParent,verifyMoney:true);
                Check(Rate() is DBNull,"Legacy NULL/zero no-op changed the native rest price.");
                using (var selectCopy=new SqlCommand("UPDATE dbo.positions SET name=N'S1 forecast temporary drift' WHERE id=@id",rateConn,rateTx))
                {
                    selectCopy.Parameters.Add("@id",SqlDbType.BigInt).Value=restRootBefore.Id;
                    Check(SqlDmlCount.Execute(selectCopy)==1,"Missing rest root for field-sync forecast.");
                }
                SqlServerStages.RefreshStageGroup(rateConn,rateTx,creationParent,verifyMoney:true);
                Check(Equals(Rate(),0d),"Field synchronization did not copy the exact native source purchase price.");
            }
            finally
            {
                if(rateTx.Connection is not null) rateTx.Rollback();
                SqlWriteProtocolAdmission.Clear(rateConn);
            }
        }
        Check(beforeRateForecast==AllocationRollbackEvidence(),"Owned native forecast fixture was not rolled back.");
        Pass("s1_schema32_stage_rest_native_rate_forecast_retains_or_copies_by_existing_predicate");
        var preservedRestFormula=ReplaceRestFormula("{");
        try
        {
            // Same quantity skips SetQtyCore for the rest: proves the new verifier.
            ExpectMalformedRollback(3m,"=3+0",nameof(InvalidDataException));
            // Changed quantity also reaches the old strict child normalizer:
            // stage quantities/money are already being refreshed in this transaction.
            ExpectMalformedRollback(4m,"=2+2",nameof(InvalidOperationException));

            void ExpectMalformedRollback(decimal qty,string formula,string errorType)
            {
                var rejectedAllocation=Allocation(qty,formula,session);
                var expectedRollback=AllocationRollbackEvidence();
                var rejected=Execute(rejectedAllocation.Intent,rejectedAllocation);
                Check(rejected.State==SqlWriteExecutionState.Rejected &&
                    rejected.ErrorType==errorType && rejected.Receipt is null &&
                    expectedRollback==AllocationRollbackEvidence(),
                    "Malformed derived formula did not roll back allocation, money and audit together.");
                Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,rejectedAllocation.Intent).State==
                    SqlWriteExecutionState.ConfirmedFenced &&
                    expectedRollback==AllocationRollbackEvidence(),
                    "Rejected allocation left an applied receipt or replayed DML.");
            }
        }
        finally { ReplaceRestFormula(preservedRestFormula); }
        Pass("s1_schema32_stage_bad_rest_formula_rolls_back_amounts_and_receipt");

        // A signed component is also a commitment of its root. A native
        // change by a single displayed unit used to bypass the epsilon guard.
        var tinyBasis=Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(
            cs,nonce,creationParent,createdId,[allocationSource]));
        var tinyRoot=tinyBasis.Rows.Single().Destination(createdId)[0];
        var tinyChild=tinyBasis.Rows.Single().Destination(createdId)[1];
        var tinyEdit=Allocation(3.000001m,null,session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                INSERT dbo.acts(contract_id) VALUES(@stage);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty) VALUES(@act,@child,1);
                UPDATE dbo.acts SET signed=1 WHERE id=@act;
                """,conn,tx);
            seed.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            seed.Parameters.Add("@child",SqlDbType.BigInt).Value=tinyChild.Id;
            seed.ExecuteNonQuery();
            var refused=false;
            try
            {
                _=tinyEdit.Apply(conn,tx,tinyEdit.Intent);
            }
            catch(InvalidOperationException ex) when(ex.Message.Contains("подписанном КС-2",StringComparison.Ordinal))
            {
                refused=true;
            }
            finally { tx.Rollback(); }
            Check(refused,"One-unit native allocation change bypassed the signed component guard.");
        }

        tinyEdit=Allocation(3.000001m,null,session);
        var tinyAck=Applied(tinyEdit.Intent,tinyEdit);
        var tinyAfter=Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(
            cs,nonce,creationParent,createdId,[allocationSource])).Rows.Single().Destination(createdId);
        Check(tinyAfter[0].Id==tinyRoot.Id && tinyAfter[0].DisplayQuantity==3.000001m &&
            tinyAfter[1].Id==tinyChild.Id && tinyAfter[1].Quantity.Equals(tinyChild.Quantity),
            "One-unit edit did not preserve the exact root/component identities and scaled component.");
        var undoTiny=tinyEdit.CreateInverse(session,tinyAck,Guid.NewGuid());
        Applied(undoTiny.Intent,undoTiny);
        var formulaOnly=Allocation(3m,"=6/2",session);
        var formulaOnlyAck=Applied(formulaOnly.Intent,formulaOnly);
        var formulaOnlyAfter=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(formulaOnlyAfter.Rows.Single().PerStage.Single()==3m &&
            formulaOnlyAfter.Rows.Single().StageFormulas.Single()=="=6/2" &&
            formulaOnlyAck.Receipt!.Changes.Where(x=>x.Target.Field.EndsWith("_qty",StringComparison.Ordinal))
                .All(x=>x.Before.Equals(x.After)), "Same-quantity formula change altered native quantities.");
        var undoFormulaOnly=formulaOnly.CreateInverse(session,formulaOnlyAck,Guid.NewGuid());
        Applied(undoFormulaOnly.Intent,undoFormulaOnly);
        Check(Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
            .Rows.Single().StageFormulas.Single()=="=1+2", "Exact formula-only inverse lost original text.");
        Pass("s1_schema32_stage_single_native_unit_commitment_and_formula_only_inverse");

        // The visible allocation is still 3, but its exact native quantity,
        // JSON spelling and child's historical quantity cannot be re-parsed.
        const string historyFormula=" { \"qty\":\"=1+2\" } ";
        var historyRootQuantity=Math.BitIncrement(3d);
        if(tinyChild.Quantity.Value is not double childQuantity)
            throw new InvalidDataException("Missing native history child quantity.");
        var historyChildQuantity=Math.BitIncrement(childQuantity);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                UPDATE dbo.positions SET qty=@rootQty,formulas=@formula WHERE id=@root;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact history root',1;
                UPDATE dbo.positions SET qty=@childQty WHERE id=@child AND parent_id=@root;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact history child',1;
                """,conn,tx);
            seed.Parameters.Add("@root",SqlDbType.BigInt).Value=tinyRoot.Id;
            seed.Parameters.Add("@child",SqlDbType.BigInt).Value=tinyChild.Id;
            seed.Parameters.Add("@rootQty",SqlDbType.Float).Value=historyRootQuantity;
            seed.Parameters.Add("@childQty",SqlDbType.Float).Value=historyChildQuantity;
            seed.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value=historyFormula;
            seed.ExecuteNonQuery();
            tx.Commit();
        }
        var historyBefore=CaptureHistoryCells();
        Check(historyBefore.Length==2 && historyBefore[0].Quantity.Equals(SqlWriteValue.From(historyRootQuantity)) &&
            historyBefore[0].Formulas.Equals(SqlWriteValue.From(historyFormula)) &&
            historyBefore[1].Quantity.Equals(SqlWriteValue.From(historyChildQuantity)),
            "Exact inline history fixture did not persist.");
        var editAllocation=Allocation(5m,"=2+3",session);
        var editAck=Applied(editAllocation.Intent,editAllocation);
        var historyAfter=CaptureHistoryCells();

        (long Id,SqlWriteValue Quantity,SqlWriteValue Formulas)[] CaptureHistoryCells() =>
            Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,createdId,[allocationSource]))
                .Rows.Single().Destination(createdId).Select(n=>(n.Id,n.Quantity,n.Formulas)).ToArray();
        var staleInverse=editAllocation.CreateInverse(session,editAck,Guid.NewGuid());
        var foreignAllocation=Allocation(4m,"=2+2",peer);
        var foreignAllocationAck=Applied(foreignAllocation.Intent,foreignAllocation);
        Check(Execute(staleInverse.Intent,staleInverse).State==SqlWriteExecutionState.Rejected,
            "Own stage inverse overwrote the peer's quantity/formula.");
        var foreignStage=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(foreignStage.Rows.Single().PerStage.Single()==4m &&
            foreignStage.Rows.Single().StageFormulas.Single()=="=2+2" &&
            foreignStage.Rows.Single().Rest==6m,"Rejected inverse changed the peer allocation or remainder.");
        var foreignAllocationUndo=foreignAllocation.CreateInverse(peer,foreignAllocationAck,Guid.NewGuid());
        Applied(foreignAllocationUndo.Intent,foreignAllocationUndo);

        // A confirmed peer note on the physical destination is not a
        // quantity/formula dependency of an in-place inverse. Preserve it.
        var peerHistoryNote=SqlSchema32NoteCommand.Create(nonce,DirectStageNote(),
            Guid.NewGuid(),peer,"S1 peer note during allocation history");
        var peerHistoryNoteAck=Applied(peerHistoryNote.Intent,peerHistoryNote);
        var inverseAllocation=editAllocation.CreateInverse(session,editAck,Guid.NewGuid());
        var inverseAck=Applied(inverseAllocation.Intent,inverseAllocation);
        var ownUndone=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(ownUndone.Rows.Single().PerStage.Single()==3m &&
            ownUndone.Rows.Single().StageFormulas.Single()=="=1+2" &&
            ownUndone.Rows.Single().Rest==7m &&
            historyBefore.SequenceEqual(CaptureHistoryCells()) &&
            Equals(DirectStageNote().OriginalNote.Value,"S1 peer note during allocation history"),
            "Own stage inverse lost its original formula or overwrote an independent peer note.");
        var redoAllocation=inverseAllocation.CreateInverse(session,inverseAck,Guid.NewGuid());
        Applied(redoAllocation.Intent,redoAllocation);
        var ownRedone=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(ownRedone.Rows.Single().PerStage.Single()==5m &&
            ownRedone.Rows.Single().StageFormulas.Single()=="=2+3" &&
            ownRedone.Rows.Single().Rest==5m &&
            historyAfter.SequenceEqual(CaptureHistoryCells()) &&
            Equals(DirectStageNote().OriginalNote.Value,"S1 peer note during allocation history"),
            "Own stage redo overwrote the peer note or failed to restore exact allocation.");
        var peerHistoryNoteUndo=peerHistoryNote.CreateInverse(peer,peerHistoryNoteAck,Guid.NewGuid());
        Applied(peerHistoryNoteUndo.Intent,peerHistoryNoteUndo);
        Check(DirectStageNote().OriginalNote.Equals(directStageOriginal.OriginalNote),
            "Peer note inverse failed to restore its own exact original.");
        // Clear only the quantity formula, not its positive allocation or components.
        var formulaBefore=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        var clearFormula=Allocation(5m,null,session);
        var clearFormulaAck=Applied(clearFormula.Intent,clearFormula);
        var formulaCleared=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(formulaCleared.Rows.Single().PerStage.Single()==5m &&
            formulaCleared.Rows.Single().StageFormulas.Single()=="" &&
            formulaCleared.Rows.Single().Rest==formulaBefore.Rows.Single().Rest &&
            clearFormulaAck.Receipt?.Changes.Count==4 &&
            clearFormulaAck.Receipt.Changes.Where(x=>x.Target.Field.EndsWith("_qty",StringComparison.Ordinal))
                .All(x=>x.Before.Equals(x.After)), "Formula clear changed allocation or failed to clear formula.");
        var undoClearFormula=clearFormula.CreateInverse(session,clearFormulaAck,Guid.NewGuid());
        var undoClearAck=Applied(undoClearFormula.Intent,undoClearFormula);
        Check(Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
            .Rows.Single().StageFormulas.Single()=="=2+3","Formula clear inverse did not restore formula.");
        var redoClearFormula=undoClearFormula.CreateInverse(session,undoClearAck,Guid.NewGuid());
        Applied(redoClearFormula.Intent,redoClearFormula);
        Check(Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
            .Rows.Single().StageFormulas.Single()=="","Formula clear redo did not clear formula.");
        Pass("s1_schema32_stage_formula_clear_preserves_quantity_and_own_history");
        long unrelatedSystem;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                DECLARE @ids TABLE(id bigint NOT NULL);
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                OUTPUT INSERTED.id INTO @ids VALUES(@full,N'S1 unrelated section',99,N'',N'');
                DECLARE @source bigint=(SELECT id FROM @ids); DELETE FROM @ids;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src,smr_amount)
                OUTPUT INSERTED.id INTO @ids VALUES(@stage,N'S1 peer section',99,N'',N'',@source,42);
                SELECT id FROM @ids;
                """,conn,tx);
            seed.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
            seed.Parameters.Add("@stage",SqlDbType.BigInt).Value=createdId;
            unrelatedSystem=SqlInteger.RequireInt64(seed.ExecuteScalar());
            tx.Commit();
        }
        // An ordinary canonical row can carry legacy exact native values
        // that are not round-trippable from the displayed quantity/formula.
        const string zeroRootFormula=" { \"qty\":\"=2+3\" } ";
        var zeroRootQty=Math.BitIncrement(5d);
        var zeroChildQty=Math.BitIncrement(2d);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                UPDATE dbo.positions SET qty=@rootQty,formulas=@formula WHERE id=@root;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact zero root',1;
                UPDATE dbo.positions SET qty=@childQty WHERE id=@child AND parent_id=@root;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact zero child',1;
                """,conn,tx);
            seed.Parameters.Add("@root",SqlDbType.BigInt).Value=tinyRoot.Id;
            seed.Parameters.Add("@child",SqlDbType.BigInt).Value=tinyChild.Id;
            seed.Parameters.Add("@rootQty",SqlDbType.Float).Value=zeroRootQty;
            seed.Parameters.Add("@childQty",SqlDbType.Float).Value=zeroChildQty;
            seed.Parameters.Add("@formula",SqlDbType.NVarChar,-1).Value=zeroRootFormula;
            seed.ExecuteNonQuery();
            tx.Commit();
        }
        var zeroBefore=CaptureHistoryCells();
        Check(zeroBefore.Length==2 && zeroBefore[0].Quantity.Equals(SqlWriteValue.From(zeroRootQty)) &&
            zeroBefore[0].Formulas.Equals(SqlWriteValue.From(zeroRootFormula)) &&
            zeroBefore[1].Quantity.Equals(SqlWriteValue.From(zeroChildQty)),
            "Exact inline zero fixture did not persist.");
        var clearAllocation=Allocation(0m,null,session);
        var clearAck=Applied(clearAllocation.Intent,clearAllocation);
        var preservedSection=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT smr_amount FROM dbo.systems WHERE id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=unrelatedSystem;
            return SqlReadCancellation.Scalar(cmd,ct);
        },default));
        Check(Equals(preservedSection,42d),"Inline allocation clear removed an unrelated empty peer section.");
        var cleared=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(clearAck.Receipt?.Changes.Count==4 && cleared.Rows.Single().PerStage.Single()==0m &&
            cleared.Rows.Single().Rest==10m && cleared.Totals.Single(t=>t.Id==restId).Smr==100m,
            "Allocation clear did not synchronize the remainder.");
        // Direct inline deletion has its own confirmed structural inverse;
        // it must recreate only the canonical allocation, not resurrect IDs.
        var undoInlineClear=clearAllocation.CreateInverse(session,clearAck,Guid.NewGuid());
        var undoInlineClearAck=Applied(undoInlineClear.Intent,undoInlineClear);
        var restoredInline=Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(
            cs,nonce,creationParent,createdId,[allocationSource])).Rows.Single().Destination(createdId);
        Check(restoredInline.Count==2 && restoredInline[0].DisplayQuantity==5m &&
            restoredInline[0].Id!=directStageRow && restoredInline[1].Id!=zeroBefore[1].Id &&
            restoredInline[1].ParentId==restoredInline[0].Id && restoredInline[1].DisplayQuantity==2m &&
            restoredInline.Select(n=>(n.Quantity,n.Formulas)).SequenceEqual(zeroBefore.Select(n=>(n.Quantity,n.Formulas))),
            "Inline deletion inverse did not recreate the exact ordinary allocation/component.");
        var redoInlineClear=undoInlineClear.CreateInverse(session,undoInlineClearAck,Guid.NewGuid());
        var redoInlineClearAck=Applied(redoInlineClear.Intent,redoInlineClear);
        Check(redoInlineClear.DescribeSingleCellReadback(redoInlineClearAck.Receipt!).RemovedPhysicalIds
            .SequenceEqual(restoredInline.Select(n=>n.Id).OrderBy(id=>id)),
            "Inline deletion redo did not prove each fresh physical ID gone.");
        var afterInlineRedo=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(afterInlineRedo.Rows.Single().PerStage.Single()==0m &&
            afterInlineRedo.Rows.Single().Rest==10m &&
            afterInlineRedo.Totals.Single(t=>t.Id==restId).Smr==100m,
            "Inline deletion redo did not restore the exact remainder.");
        var peerSectionAfterHistory=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT smr_amount FROM dbo.systems WHERE id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=unrelatedSystem;
            return SqlReadCancellation.Scalar(cmd,ct);
        },default));
        Check(Equals(peerSectionAfterHistory,42d),"Inline deletion inverse/redo changed the independent peer section.");
        Pass("s1_schema32_stage_allocation_components_formula_own_inverse_and_rest");
        var secondStage=CreateStage(false,peer);
        var secondAck=Applied(secondStage.Intent,secondStage);
        var secondId=Await(secondStage.ReadConfirmedCreatedIdAsync(cs,peer,secondAck));
        var left=Allocation(3m,null,session);
        var leftAck=Applied(left.Intent,left);
        var leftCell=left.DescribeSingleCellReadback(leftAck.Receipt!);
        SqlStageAllocationCommand.Original Selection(long[] targets)=>Await(
            SqlStageAllocationCommand.CaptureOwnedSelectionAsync(cs,nonce,creationParent,targets,[allocationSource]));
        var putBasis=Selection([secondId]);
        var sourceSystemForPut=putBasis.Rows.Single().Source[0].SystemId;
        Check(putBasis.SectionFor(secondId,sourceSystemForPut) is null,
            "Expected absent target section before transfer.");
        var put=SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce,putBasis,
            StageBatchPlanner.Action.PutRemaining,secondId,Guid.NewGuid(),peer)
            ?? throw new InvalidOperationException("Missing positive remaining batch.");
        var putAck=Applied(put.Intent,put);
        var createdPath=Selection([secondId]);
        var ownedSystem=createdPath.SectionFor(secondId,sourceSystemForPut)?.Id
            ?? throw new InvalidOperationException("Missing newly allocated section.");
        var undoPut=put.CreateInverse(peer,putAck,Guid.NewGuid());
        // A peer independent row in the new section must block structural
        // undo, even though its selected allocation quantities are unchanged.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("INSERT dbo.positions(system_id,name,qty,price) VALUES(@system,N'peer independent row',1,1);",conn,tx);
            seed.Parameters.Add("@system",SqlDbType.BigInt).Value=ownedSystem;
            seed.ExecuteNonQuery();
            var refused=false;
            try { _=undoPut.Apply(conn,tx,undoPut.Intent); }
            catch(SqlException ex) when(ex.Number==51007 &&
                ex.Message.Contains("Owned section contains peer rows or links",StringComparison.Ordinal))
            { refused=true; }
            finally { tx.Rollback(); }
            Check(refused,"Section inverse removed a section containing a peer row.");
        }
        // Rebuild the inverse after the isolated, explicitly rolled-back fault.
        undoPut=put.CreateInverse(peer,putAck,Guid.NewGuid());
        var undoPutAck=Applied(undoPut.Intent,undoPut);
        Check(Selection([secondId]).SectionFor(secondId,sourceSystemForPut) is null &&
            Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
                .Rows.Single().PerStage.SequenceEqual(new[]{3m,0m}),
            "Undo of positive transfer left its own new section or changed the peer allocation.");
        var redoPut=undoPut.CreateInverse(peer,undoPutAck,Guid.NewGuid());
        var redoPutAck=Applied(redoPut.Intent,redoPut);
        Check(Selection([secondId]).SectionFor(secondId,sourceSystemForPut) is { } recreated &&
            recreated.Id!=ownedSystem &&
            Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
                .Rows.Single().PerStage.SequenceEqual(new[]{3m,7m}),
            "Redo did not create an exact new section and restore the allocation.");
        Pass("s1_schema32_stage_transfer_own_section_undo_redo_and_peer_protection");
        var rightCell=redoPut.DescribeSingleCellReadback(redoPutAck.Receipt!);
        bool VerifyCells(params SqlStageAllocationCommand.ReadbackCell[] cells)=>Await(
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>SqlStageAllocationCommand.VerifyReadbackCells(conn,tx,creationParent,cells,ct),default));
        Check(VerifyCells(leftCell,rightCell),"Merged native proof lost one stage of the same source.");
        var repeatedLeft=Allocation(3m,"=1+2",session);
        var repeatedAck=Applied(repeatedLeft.Intent,repeatedLeft);
        var repeatedCell=repeatedLeft.DescribeSingleCellReadback(repeatedAck.Receipt!);
        Check(!VerifyCells(leftCell,rightCell) && VerifyCells(repeatedCell,rightCell),
            "Latest own receipt must replace only the repeated cell; another stage stays in the proof.");
        Check(!leftCell.Matches(Selection([createdId]),requireNativeIdentity:true) &&
            repeatedCell.Matches(Selection([createdId]),requireNativeIdentity:true),
            "Repeated input adopted a stale native predecessor.");
        var undoRepeated=repeatedLeft.CreateInverse(session,repeatedAck,Guid.NewGuid());
        var undoRepeatedAck=Applied(undoRepeated.Intent,undoRepeated);
        Check(VerifyCells(undoRepeated.DescribeSingleCellReadback(undoRepeatedAck.Receipt!),rightCell),
            "Own inverse failed merged proof or changed the other stage.");
        Pass("s1_schema32_stage_burst_merged_native_receipts_repeated_cell_and_inverse");
        var fullAllocation=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(fullAllocation.Rows.Single().PerStage.SequenceEqual(new[]{3m,7m}) &&
            fullAllocation.Rows.Single().Rest==0m,"Batch transfer did not use remaining quantity.");
        // A bulk return retains existing sections. Its exact own inverse may
        // recreate ordinary copies with new IDs, without restoring a snapshot.
        var removalBasis=Selection([]);
        var physicalIds=removalBasis.Rows.SelectMany(r=>r.Destinations.Values)
            .SelectMany(nodes=>nodes).Select(n=>n.Id).OrderBy(id=>id).ToArray();
        // A protected dependency on the last stage/component must block the
        // entire two-stage return, before any earlier root can be removed.
        var protectedId=removalBasis.Rows.Single().Destination(secondId).Last().Id;
        var blockedReturn=SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce,removalBasis,
            StageBatchPlanner.Action.ReturnSelected,null,Guid.NewGuid(),session)
            ?? throw new InvalidOperationException("Missing protected return batch.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("INSERT dbo.procurement(position_id,cost_price,note) VALUES(@id,7,N'peer protected allocation');",conn,tx);
            seed.Parameters.Add("@id",SqlDbType.BigInt).Value=protectedId;
            seed.ExecuteNonQuery();
            var refused=false;
            try { _=blockedReturn.Apply(conn,tx,blockedReturn.Intent); }
            catch(SqlException ex) when(ex.Number==51007 && ex.Message.Contains("Stage deletion has dependent data",StringComparison.Ordinal))
            { refused=true; }
            finally { tx.Rollback(); }
            Check(refused,"Bulk stage return admitted protected auxiliary data.");
        }
        Check(Selection([]).Rows.SelectMany(r=>r.Destinations.Values).SelectMany(nodes=>nodes)
            .Select(n=>n.Id).OrderBy(id=>id).SequenceEqual(physicalIds),
            "Rejected bulk return changed the original physical allocation graph.");

        // Logical absence of a stage link is not physical deletion.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            using var detach=new SqlCommand("UPDATE dbo.positions SET stage_src=NULL WHERE id=@id",conn,tx);
            detach.Parameters.Add("@id",SqlDbType.BigInt).Value=protectedId;
            Check(detach.ExecuteNonQuery()==1,"Missing synthetic allocation component.");
            var refused=false;
            try { SqlServerStages.VerifyScopedRemovedAllocationRows(conn,tx,[protectedId]); }
            catch(SqlWriteDependencyException) { refused=true; }
            finally { tx.Rollback(); }
            Check(refused,"Physical readback accepted a detached but surviving stage component.");
        }
        var returning=SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce,Selection([]),
            StageBatchPlanner.Action.ReturnSelected,null,Guid.NewGuid(),session)
            ?? throw new InvalidOperationException("Missing multi-stage return batch.");
        var staleReturn=SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce,Selection([]),
            StageBatchPlanner.Action.ReturnSelected,null,Guid.NewGuid(),peer)
            ?? throw new InvalidOperationException("Missing stale return batch.");
        var returnAck=Applied(returning.Intent,returning);
        var returnReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            SqlServerStages.VerifyScopedRemovedAllocationRows(conn,tx,physicalIds,ct);
            return returning.ReadReceiptValues(conn,tx,ct);
        },default));
        Check(returnAck.Receipt!.Changes.All(c=>returnReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)),
            "Native stage batch readback differs from confirmed receipt.");
        var returned=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(returnAck.Receipt?.Changes.Count==8 && returned.Rows.Single().PerStage.SequenceEqual(new[]{0m,0m}) &&
            returned.Rows.Single().Rest==10m && returned.Totals.Single(t=>t.Id==restId).Smr==100m,
            "Multi-stage return did not confirm the entire group and derived money.");
        Check(Execute(staleReturn.Intent,staleReturn).State==SqlWriteExecutionState.Rejected,
            "Stale multi-stage return applied.");
        var undoReturn=returning.CreateInverse(session,returnAck,Guid.NewGuid());
        var undoReturnAck=Applied(undoReturn.Intent,undoReturn);
        Check(Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
            .Rows.Single().PerStage.SequenceEqual(new[]{3m,7m}),
            "Structural return undo did not recreate both original allocations.");
        var redoReturn=undoReturn.CreateInverse(session,undoReturnAck,Guid.NewGuid());
        Applied(redoReturn.Intent,redoReturn);
        Check(Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
            .Rows.Single().PerStage.SequenceEqual(new[]{0m,0m}),
            "Structural return redo did not clear both allocations.");
        Pass("s1_schema32_stage_batch_transfer_multi_stage_return_and_atomic_receipt");
        var forClear=Allocation(2m,null,session);
        Applied(forClear.Intent,forClear);
        var wholeStage=Await(SqlStageAllocationCommand.CaptureOwnedSelectionAsync(
            cs,nonce,creationParent,[createdId],null));
        var clearWhole=SqlStageAllocationCommand.CreateClearOwnedSchema32(
            nonce,wholeStage,createdId,Guid.NewGuid(),session)
            ?? throw new InvalidOperationException("Missing whole-stage clear.");
        var clearWholeAck=Applied(clearWhole.Intent,clearWhole);
        Check(clearWholeAck.Receipt?.Changes.Count==4 &&
            Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent))
                .Rows.Single().PerStage.SequenceEqual(new[]{0m,0m}),
            "Whole-stage clear did not preserve the linked-allocation boundary.");
        // Provider proof with stock non-null columns, only inside this
        // rolled-back synthetic transaction. Own history/nullable forms
        // are exercised without inventing a COMMIT ACK in Core.Tests.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                SqlWriteReceipt RunAllocation(SqlStageAllocationCommand command)
                {
                    var plan=SqlWriteExecutor.Prepare(command.Intent,command);
                    Check(SqlWritePreparation.Read(conn,tx,plan.ExecutionScope,command.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                        "Native quantity fixture requires fresh stage intents.");
                    return command.ApplyAndRecord(conn,tx,command.Intent);
                }
                var blank=SqlStageAllocationCommand.Read(conn,tx,creationParent,[createdId],[allocationSource]);
                var seed=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,blank,
                    [new(createdId,allocationSource,2m)],Guid.NewGuid(),session);
                _=RunAllocation(seed);
                var planted=SqlStageAllocationCommand.Read(conn,tx,creationParent,[createdId],[allocationSource])
                    .Rows.Single().Destination(createdId);
                Check(planted.Count==2,"Native quantity fixture must have one root and direct child.");
                AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
                const double tiny=0.000000073d;
                const string rawFormulas=" { } ";
                using(var drift=new SqlCommand("""
                    UPDATE dbo.positions SET qty=CASE WHEN id=@root THEN @zero ELSE @tiny END,formulas=@formulas
                    WHERE id IN (@root,@child);
                    """,conn,tx))
                {
                    drift.Parameters.Add("@root",SqlDbType.BigInt).Value=planted[0].Id;
                    drift.Parameters.Add("@child",SqlDbType.BigInt).Value=planted[1].Id;
                    drift.Parameters.Add("@zero",SqlDbType.Float).Value=0d;
                    drift.Parameters.Add("@tiny",SqlDbType.Float).Value=tiny;
                    drift.Parameters.Add("@formulas",SqlDbType.NVarChar,-1).Value=rawFormulas;
                    Check(SqlDmlCount.Execute(drift)==2,"Native quantity fixture did not seed both exact values.");
                }
                var nativeBasis=SqlStageAllocationCommand.Read(conn,tx,creationParent,[createdId],null);
                var nativeClear=SqlStageAllocationCommand.CreateClearOwnedSchema32(nonce,nativeBasis,
                    createdId,Guid.NewGuid(),session) ?? throw new InvalidOperationException("Physical zero is not absence.");
                var receipt=RunAllocation(nativeClear);
                Check(receipt.Changes.Count==4 && receipt.Changes.Any(c=>c.Target.Id==allocationSource &&
                    c.Before.Equals(SqlWriteValue.From(0d))) &&
                    receipt.Changes.Any(c=>c.Target.Id==planted[1].SourceId && c.Before.Equals(SqlWriteValue.From(tiny))) &&
                    receipt.Changes.Count(c=>c.Before.Equals(SqlWriteValue.From(rawFormulas)))==2 &&
                    receipt.Changes.All(c=>c.After.Value is null),
                    "Whole clear did not preserve the exact native before-image in its receipt.");
                var resolved=nativeClear.ReadReceiptValues(conn,tx,default);
                Check(receipt.Changes.All(c=>resolved.TryGetValue(c.Target,out var value) && value.Equals(c.After)) &&
                    SqlWriteReceiptStore.Lookup(conn,tx,nativeClear.Intent).State==SqlWriteJournalState.Recorded,
                    "Native zero/tiny clear did not witness exact absence before rollback.");
            }
            finally { tx.Rollback(); }
        }
        Pass("s1_schema32_stage_clear_native_zero_tiny_exact_receipt_before_rollback");
        // Real SQL bulk fixture, without a calculated remainder document:
        // isolate the large delete/receipt from the separate rest-clone cost.
        // Everything, including seed, DML and audit, rolls back in this tx.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageAllocationCommand.FixtureKind,creationParent);
            const int largeRoots=2500;
            try
            {
                using var seed=new SqlCommand("""
                    INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,
                        smr_amount,transport_amount,source_file,source_sheet,[order],created_at,
                        company_id,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                        pnr_amount,transport_note,locked,locked_by)
                    SELECT object_id,N'kp',N'S1 large allocation return',N'',N'',N'',vat_rate,
                        0,0,N'',N'',0,SYSUTCDATETIME(),company_id,N'sum',0,N'',N'',0,form,m2_mode,0,N'',0,N''
                    FROM dbo.contracts WHERE id=@full;
                    DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,N'S1 large source',0,N'',N'');
                    DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    WITH seq(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM seq WHERE n<@roots)
                    INSERT dbo.positions(system_id,name,qty,price,[order])
                    SELECT @sys,N'S1 bulk root',10,1,2*n FROM seq OPTION(MAXRECURSION 0);
                    INSERT dbo.positions(system_id,parent_id,name,qty,price,[order])
                    SELECT @sys,id,N'S1 bulk component',5,1,[order]+1 FROM dbo.positions
                    WHERE system_id=@sys AND parent_id IS NULL;
                    SELECT @doc,@sys;
                    """,conn,tx);
                seed.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
                seed.Parameters.Add("@roots",SqlDbType.Int).Value=largeRoots;
                long doc,sourceSystem;
                using(var reader=seed.ExecuteReader())
                {
                    Check(reader.Read(),"Missing bulk source fixture.");
                    doc=SqlInteger.ReadInt64(reader,0);sourceSystem=SqlInteger.ReadInt64(reader,1);
                    Check(!reader.Read()&&!reader.NextResult(),"Ambiguous bulk source fixture.");
                }
                var largeStage=SqlServerStages.ApplyCreateStage(conn,tx,doc);
                using(var allocateLargeFixture=new SqlCommand("""
                    INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    SELECT @stage,name,[order],heading,N'',id FROM dbo.systems WHERE id=@system;
                    DECLARE @target bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.positions(system_id,stage_src,name,qty,price,[order])
                    SELECT @target,id,name,4,price,[order] FROM dbo.positions
                    WHERE system_id=@system AND parent_id IS NULL;
                    INSERT dbo.positions(system_id,parent_id,stage_src,name,qty,price,[order])
                    SELECT @target,d.id,c.id,c.name,2,c.price,c.[order] FROM dbo.positions c
                    JOIN dbo.positions d ON d.system_id=@target AND d.stage_src=c.parent_id
                    WHERE c.system_id=@system AND c.parent_id IS NOT NULL;
                    """,conn,tx))
                {
                    allocateLargeFixture.Parameters.Add("@stage",SqlDbType.BigInt).Value=largeStage;
                    allocateLargeFixture.Parameters.Add("@system",SqlDbType.BigInt).Value=sourceSystem;
                    allocateLargeFixture.ExecuteNonQuery();
                }
                var largeClearBasis=SqlStageAllocationCommand.Read(conn,tx,doc,[largeStage],null);
                Check(largeClearBasis.Rows.Count==largeRoots && largeClearBasis.Rows.All(r=>
                    r.Source.Count==2 && r.Destination(largeStage).Count==2),
                    "Missing native bulk root/component fixture.");
                var largeClear=SqlStageAllocationCommand.CreateClearOwnedSchema32(
                    nonce,largeClearBasis,largeStage,Guid.NewGuid(),session)
                    ?? throw new InvalidOperationException("Missing large clear command.");
                var largePlan=SqlWriteExecutor.Prepare(largeClear.Intent,largeClear);
                Check(SqlWritePreparation.Read(conn,tx,largePlan.ExecutionScope,largeClear.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Large clear requires a fresh intent.");
                var largeReceipt=largeClear.ApplyAndRecord(conn,tx,largeClear.Intent);
                Check(SqlWriteReceiptStore.Lookup(conn,tx,largeClear.Intent) is
                    { State: SqlWriteJournalState.Recorded, Receipt: { } journalReceipt } &&
                    journalReceipt.Changes.SequenceEqual(largeReceipt.Changes),
                    "Large clear lacks its single transaction-local journal receipt.");
                var largeClearReadback=largeClear.ReadReceiptValues(conn,tx,default);
                var largeDistribution=SqlServerStages.ReadStageDistributionCore(conn,doc,tx,default);
                Check(largeReceipt.Changes.Count==4*largeRoots && largeReceipt.Changes.All(c=>
                    largeClearReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)) &&
                    largeDistribution.Rows.Count==largeRoots &&
                    largeDistribution.Rows.All(r=>r.PerStage.Single()==0m && r.Rest==10m),
                    "Large clear lost a root, component, receipt or derived remainder.");
                Check(SqlStageAllocationCommand.Read(conn,tx,doc,[largeStage],null).Sections.Count==2,
                    "Bulk clear removed a section that must survive.");
            }
            finally { tx.Rollback(); }
        }
        Pass("s1_schema32_stage_large_atomic_clear_exact_receipt");
        // A populated stage must be removed with its exact restorable trash
        // snapshot, while all derived remainder quantities return atomically.
        var deleteAllocation=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,secondId,[allocationSource])),
            [new(secondId,allocationSource,2m)],Guid.NewGuid(),session);
        Applied(deleteAllocation.Intent,deleteAllocation);
        SqlStageDeleteCommand DeleteStage(Guid owner)=>SqlStageDeleteCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageDeleteCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,secondId)),Guid.NewGuid(),owner);
        var disabledDelete=DeleteStage(session);
        Check(Execute(disabledDelete.Intent,disabledDelete).State==SqlWriteExecutionState.Rejected,
            "Disabled stage deletion executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlStageDeleteCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing stage deletion registration.");
            tx.Commit();
        }
        var staleDelete=DeleteStage(session);
        var peerStageRename=SqlStageRenameCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageRenameCommand.CaptureOwnedSchema32Async(cs,nonce,creationParent,secondId)),
            "Peer changed deletion target",Guid.NewGuid(),peer);
        Applied(peerStageRename.Intent,peerStageRename);
        Check(Execute(staleDelete.Intent,staleDelete).State==SqlWriteExecutionState.Rejected,
            "Stale stage deletion removed a peer change.");
        var deleteStage=DeleteStage(session);
        var deleteAck=Applied(deleteStage.Intent,deleteStage);
        var deleteReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>deleteStage.ReadReceiptValues(conn,tx,ct),default));
        Check(deleteAck.Receipt!.Changes.All(c=>deleteReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)),
            "Stage deletion readback did not confirm the exact operation trash and parent values.");
        var afterDelete=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        var trash=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT id,[rows] FROM dbo.trash WHERE kind=N'contract'
                AND JSON_VALUE(data,'$.contracts[0].id')=CONVERT(nvarchar(32),@id)
                """,conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=secondId;
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            Check(reader.Read(),"Missing stage trash.");
            var entry=(Id:SqlInteger.ReadInt64(reader,0),Rows:SqlInteger.ReadInt64(reader,1));
            Check(!reader.Read(),"Ambiguous stage trash.");
            return entry;
        },default));
        Check(deleteAck.Receipt?.Changes.Count==3 && afterDelete.Stages.Count==1 &&
            afterDelete.Stages[0].Id==createdId && afterDelete.Rows.Single().Rest==10m &&
            trash.Rows==2 &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,deleteStage.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
            "Stage deletion, trash, remainder or journal not confirmed.");
        // Whitespace is still part of the exact committed snapshot. Verify
        // the streamed receipt rejects it without damaging the saved record.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageDeleteCommand.FixtureKind,creationParent);
            using var drift=new SqlCommand("UPDATE dbo.trash SET data=data+N' ' WHERE id=@id",conn,tx);
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=trash.Id;
            Check(drift.ExecuteNonQuery()==1,"Missing owned stage trash for digest check.");
            var rejected=false;
            try { _=deleteStage.ReadReceiptValues(conn,tx,default); }
            catch(SqlWriteDependencyException) { rejected=true; }
            Check(rejected,"Stage deletion readback accepted modified payload bytes.");
            tx.Rollback();
        }
        Pass("s1_schema32_stage_deletion_exact_trash_rest_and_stale_peer_guard");
        var shownTrash=Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,creationParent,epoch))
            .Single(e=>e.Id==trash.Id);
        Check(shownTrash.Rows==trash.Rows &&
            !Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,foreignContract,epoch)).Any(e=>e.Id==trash.Id),
            "Scoped trash listing mixed parent documents.");
        void RejectSelection(SqlServerTrash.TrashEntry entry,long parent,Guid selectedEpoch)
        {
            var rejected=false;
            try { _=Await(SqlStageRestoreCommand.CaptureOwnedEntryAsync(cs,nonce,entry,parent,selectedEpoch)); }
            catch(SqlWriteDependencyException) { rejected=true; }
            Check(rejected,"Stale or foreign scoped trash selection was accepted.");
        }
        RejectSelection(shownTrash with { Title=shownTrash.Title+" changed" },creationParent,epoch);
        RejectSelection(shownTrash with { DeletedBy=shownTrash.DeletedBy+" changed" },creationParent,epoch);
        RejectSelection(shownTrash,foreignContract,epoch);
        RejectSelection(shownTrash,creationParent,Guid.NewGuid());
        try
        {
            _=Await(SqlTrashForgetCommand.CaptureOwnedEntryAsync(cs,nonce,shownTrash,epoch));
            throw new Exception("Protected stage snapshot admitted for permanent deletion.");
        }
        catch(InvalidOperationException) { }
        SqlStageRestoreCommand RestoreStage(Guid owner)=>SqlStageRestoreCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageRestoreCommand.CaptureOwnedEntryAsync(cs,nonce,shownTrash,creationParent,epoch)),Guid.NewGuid(),owner);
        var disabledRestore=RestoreStage(session);
        Check(Execute(disabledRestore.Intent,disabledRestore).State==SqlWriteExecutionState.Rejected,
            "Disabled stage restore executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlStageRestoreCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing stage restoration registration.");
            tx.Commit();
        }
        var staleStageRestore=RestoreStage(session);
        var occupyRest=Allocation(9m,null,peer);
        Applied(occupyRest.Intent,occupyRest);
        Check(Execute(staleStageRestore.Intent,staleStageRestore).State==SqlWriteExecutionState.Rejected,
            "Stale stage restoration ignored a peer allocation.");
        var overrunRestore=RestoreStage(session);
        Check(Execute(overrunRestore.Intent,overrunRestore).State==SqlWriteExecutionState.Rejected,
            "Stage restore consumed more than the available remainder.");
        var releaseRest=Allocation(0m,null,peer);
        Applied(releaseRest.Intent,releaseRest);
        // The last audit INSERT used to run after the remainder proof.
        // Reuse the admitted restore scenario and roll back both fault DDL
        // and all business rows, then run the ordinary restore below.
        var restoreFaultBasis=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,creationParent,createdId));
        string RestoreRestEvidence()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlStageCreationCommand.ReadRestDigest(conn,tx,creationParent,ct,includeExistingRest:true),default));
        var restoreRestEvidence=RestoreRestEvidence();
        var faultRestKey=restId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach(var restoreFaultCase in new (string Mutation,string Error)[]
        {
            ($"UPDATE p SET qty=qty+1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id={faultRestKey} AND p.parent_id IS NULL;",
                "Не подтверждены точное количество или формулы остатка."),
            ($"UPDATE dbo.contracts SET pnr_amount=ISNULL(pnr_amount,0)+1 WHERE id={faultRestKey};",
                "Суммы этапа не подтверждены после пересчёта.")
        })
        {
            var restoreFault=RestoreStage(session);
            var restoreFaultPrepared=SqlWriteExecutor.Prepare(restoreFault.Intent,restoreFault);
            using(var faultConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var faultTx=faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn,faultTx,nonce);
                var restoreFaultPrior=SqlWritePreparation.Read(faultConn,faultTx,restoreFaultPrepared.ExecutionScope,
                    restoreFaultPrepared.Intent,admitMissing:true,schema32FixtureNonce:nonce);
                Check(restoreFaultPrior.State==SqlWriteJournalState.NotRecorded,"Restore fault requires admitted operation.");
                using var faultTrigger=new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_stage_restore_after_audit ON dbo.change_log AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE action=N'restore' AND entity=N'contract')
                        BEGIN
                            {restoreFaultCase.Mutation}
                        END;
                    END;
                    """,faultConn,faultTx);
                faultTrigger.ExecuteNonQuery();
                try
                {
                    restoreFault.Validate(faultConn,faultTx,restoreFaultPrepared.Intent);
                    _=restoreFault.Apply(faultConn,faultTx,restoreFaultPrepared.Intent);
                    throw new InvalidOperationException("Stage restore accepted drift after its audit.");
                }
                catch(InvalidDataException ex) when(ex.Message==restoreFaultCase.Error) { }
                finally { faultTx.Rollback(); }
            }
            var restoredFaultMoney=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,creationParent,createdId));
            Check(restoredFaultMoney.Digest==restoreFaultBasis.Digest &&
                RestoreRestEvidence()==restoreRestEvidence &&
                Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,creationParent,epoch)).Any(e=>e.Id==trash.Id),
                "Rejected restore leaked changed remainder, money or consumed trash.");
        }
        // Existing isolated lifecycle scenario also covers the former 16 Mi
        // character ceiling. Whitespace changes native evidence, not the
        // decoded business rows; create it server-side without a client copy.
        var beforePadding=RestoreStage(session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,creationParent);
            using var pad=new SqlCommand("""
                UPDATE dbo.trash SET data=data+REPLICATE(CONVERT(nvarchar(max),N' '),16777217) WHERE id=@id;
                SELECT DATALENGTH(data) FROM dbo.trash WHERE id=@id;
                """,conn,tx);
            pad.Parameters.Add("@id",SqlDbType.BigInt).Value=trash.Id;
            Check(SqlInteger.RequireInt64(pad.ExecuteScalar())>33554432L,"Missing oversized trash fixture.");
            tx.Commit();
        }
        Check(Execute(beforePadding.Intent,beforePadding).State==SqlWriteExecutionState.Rejected,
            "Restore accepted changed native payload evidence.");
        var restoreStage=RestoreStage(session);
        var concurrentRestore=RestoreStage(peer);
        var beforeRestoreFeed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct),default));
        var restoreStageAck=Applied(restoreStage.Intent,restoreStage);
        var restoreFeed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,beforeRestoreFeed,token:ct),default));
        Check(!restoreFeed.RequiresResync && !restoreFeed.MoreInWindow &&
            restoreFeed.Notifications.Single(n=>n.OperationId==restoreStage.Intent.OperationId).Targets
                .Contains(new SqlWriteTarget(SqlWriteEntity.Contract,creationParent,"stage_restored")),
            "Restore did not invalidate the live parent document for peer readers.");
        var restoreReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>restoreStage.ReadReceiptValues(conn,tx,ct),default));
        Check(restoreStageAck.Receipt!.Changes.All(c=>restoreReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)),
            "Scoped restore readback did not match the confirmed receipt.");
        Check(Execute(concurrentRestore.Intent,concurrentRestore).State==SqlWriteExecutionState.Rejected &&
            !Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,creationParent,epoch)).Any(e=>e.Id==trash.Id),
            "Concurrent restore reused a consumed trash entry.");
        var restoredStageId=Await(restoreStage.ReadConfirmedRestoredIdAsync(cs,session,restoreStageAck));
        var afterStageRestore=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,creationParent));
        Check(restoreStageAck.Receipt?.Changes.Count==2 && restoredStageId!=secondId &&
            afterStageRestore.Stages.Count==2 && afterStageRestore.Stages[1].Id==restoredStageId &&
            afterStageRestore.Rows.Single().PerStage.SequenceEqual(new[]{0m,2m}) &&
            afterStageRestore.Rows.Single().Rest==8m &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,restoreStage.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
            "Stage restoration, new identity, remainder or journal not confirmed.");
        var restoredLinks=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.positions src ON src.id=p.stage_src
                JOIN dbo.systems sourceSystem ON sourceSystem.id=src.system_id
                WHERE sy.contract_id=@stage AND sourceSystem.contract_id=@full
                  AND p.catalog_item_id=@catalog AND src.catalog_item_id=@catalog
                  AND (p.parent_id IS NULL AND src.parent_id IS NULL OR EXISTS(
                      SELECT 1 FROM dbo.positions root WHERE root.id=p.parent_id AND root.stage_src=src.parent_id));
                """,conn,tx);
            cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=restoredStageId;
            cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=creationParent;
            cmd.Parameters.Add("@catalog",SqlDbType.BigInt).Value=creationCatalog;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(restoredLinks==2,"Restore lost a shared catalog reference or exact root/component source link.");
        Pass("s1_schema32_stage_restore_exact_snapshot_new_ids_and_overrun_rollback");
        // Independent, already-deleted records are the only permanent-discard
        // candidates. Seed them as explicit synthetic fixture evidence.
        var discardedContract=SeedRestore(false,true);
        var discardedObject=SeedRestore(true,true,multiRoot:true);
        var discardId=discardedContract.Trash;
        var objectDiscardId=discardedObject.Trash;
        long incompleteDiscardId,protectedDiscardId;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,creationParent);
            long Seed(string kind,string payload)
            {
                using var cmd=new SqlCommand("""
                    DECLARE @ids TABLE(id bigint NOT NULL);
                    INSERT dbo.trash(kind,title,object_name,[rows],deleted_at,deleted_by,data)
                    OUTPUT INSERTED.id INTO @ids
                    VALUES(@kind,N'S1 discard',N'S1 fixture',0,SYSUTCDATETIME(),N'fixture',@payload);
                    SELECT id FROM @ids;
                    """,conn,tx);
                cmd.Parameters.Add("@kind",SqlDbType.NVarChar,16).Value=kind;
                cmd.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=payload;
                return SqlInteger.RequireInt64(cmd.ExecuteScalar());
            }
            incompleteDiscardId=Seed("contract","""
                {"contracts":[{"id":900000001,"object_id":900000003,"kind":"kp","locked":false}]}
                """);
            protectedDiscardId=Seed("contract","""
                {"contracts":[{"id":900000002,"object_id":900000003,"kind":"kp","locked":false}],"acts":[{"id":1}]}
                """);
            tx.Commit();
        }
        SqlServerTrash.TrashEntry Shown(long id)=>Await(SqlServerTrash.ReadOwnedStageEntriesAsync(
            cs,nonce,creationParent,epoch,includeStandalone:true)).Single(e=>e.Id==id);
        SqlTrashForgetCommand Forget(long id,Guid owner)=>SqlTrashForgetCommand.CreateOwnedSchema32(nonce,
            Await(SqlTrashForgetCommand.CaptureOwnedEntryAsync(cs,nonce,Shown(id),epoch)),Guid.NewGuid(),owner);
        try
        {
            _=Forget(protectedDiscardId,session);
            throw new Exception("Protected act snapshot admitted for permanent deletion.");
        }
        catch(InvalidOperationException) { }
        try
        {
            _=Forget(incompleteDiscardId,session);
            throw new Exception("Historical payload with missing protected tables admitted for discard.");
        }
        catch(SqlWriteDependencyException) { }
        var disabledForget=Forget(discardId,session);
        Check(Execute(disabledForget.Intent,disabledForget).State==SqlWriteExecutionState.Rejected,
            "Disabled permanent discard executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlTrashForgetCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing permanent discard registration.");
            tx.Commit();
        }
        var staleForget=Forget(discardId,session);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlTrashForgetCommand.FixtureKind,creationParent);
            using var drift=new SqlCommand("UPDATE dbo.trash SET title=title+N' peer' WHERE id=@id",conn,tx);
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=discardId;
            Check(SqlDmlCount.Execute(drift)==1,"Missing standalone trash.");
            tx.Commit();
        }
        Check(Execute(staleForget.Intent,staleForget).State==SqlWriteExecutionState.Rejected,
            "Stale permanent discard ignored changed metadata.");
        var discardBeforeFault=Shown(discardId);
        foreach (var restorePhysicalId in new[] { true, false })
        {
            var fault=Forget(discardId,session);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                    var prepared=SqlWriteExecutor.Prepare(fault.Intent,fault);
                    var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,fault.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce);
                    Check(prior.State==SqlWriteJournalState.NotRecorded,"Discard fault requires a fresh intent.");
                    using(var original=new SqlCommand("""
                        SELECT id,kind,title,object_name,[rows],deleted_at,deleted_by,data INTO #discard_fault_original
                        FROM dbo.trash WHERE id=@id;
                        """,conn,tx))
                    {
                        original.Parameters.Add("@id",SqlDbType.BigInt).Value=discardId;
                        Check(original.ExecuteNonQuery()==1,"Missing discard fault original.");
                    }
                    var provisional=fault.Apply(conn,tx,fault.Intent);
                    SqlWriteReceiptStore.Record(conn,tx,fault.Intent,provisional);

                    // Synthetic transaction-local drift at the post-Record boundary.
                    // Keep the real business guards enabled; a separate fresh intent
                    // admits the fault, without modifying the recorded operation.
                    AdmitFixtureDrift(conn,tx,SqlTrashForgetCommand.FixtureKind,creationParent);
                    using var drift=new SqlCommand(restorePhysicalId ? """
                        SET IDENTITY_INSERT dbo.trash ON;
                        BEGIN TRY
                          INSERT dbo.trash(id,kind,title,object_name,[rows],deleted_at,deleted_by,data)
                          SELECT id,kind,title,object_name,[rows],deleted_at,deleted_by,data FROM #discard_fault_original;
                        END TRY
                        BEGIN CATCH
                          SET IDENTITY_INSERT dbo.trash OFF;
                          THROW;
                        END CATCH;
                        SET IDENTITY_INSERT dbo.trash OFF;
                        """ : """
                        UPDATE dbo.change_log SET details=details+N' '
                        WHERE entity=N'trash' AND entity_id=@id AND action=N'forget';
                        """,conn,tx);
                    drift.Parameters.Add("@id",SqlDbType.BigInt).Value=discardId;
                    Check(drift.ExecuteNonQuery()==1,"Did not inject a single discard fault.");
                    Check(SqlWriteReceiptStore.Lookup(conn,tx,fault.Intent).State==SqlWriteJournalState.Recorded,
                        "Discard fault did not reach the post-journal boundary.");
                    var rejected=false;
                    try { fault.VerifyTerminalForget(conn,tx,default); }
                    catch(SqlWriteDependencyException) { rejected=true; }
                    Check(rejected,"Discard terminal proof accepted reappearance or altered audit marker.");
                }
                finally
                {
                    tx.Rollback();
                    SqlWriteProtocolAdmission.Clear(conn);
                }
            }
            Check(SqlServerTrash.SameTrashMetadata(discardBeforeFault,Shown(discardId)),
                "Discard fault rollback changed the original physical entry.");
            Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,fault.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
                "Faulted discard left a durable receipt.");
        }
        Pass("s1_schema32_trash_forget_post_journal_physical_absence_and_exact_audit");
        var forget=Forget(discardId,session);
        var duplicateForget=Forget(discardId,peer);
        var forgetObject=Forget(objectDiscardId,peer);
        var allRoots=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,objectDiscardId,token:ct,allowObject:true);
            return SqlServerTrash.ReadOrdinaryForgetRows(record.Document.RootElement,"object",record.Entry.Rows);
        },default));
        Check(allRoots.Object==discardedObject.Object && allRoots.Documents.Length==3 && allRoots.Documents.Contains(discardedObject.Contract)
            && allRoots.Systems.Length==1 && allRoots.Positions.Length==2,"Positive discard must cover real independent native roots and rows.");
        Check(!forget.PrepareScope(forget.Intent).ConflictsWith(forgetObject.PrepareScope(forgetObject.Intent)),
            "Independent trash records acquired the same logical scope.");
        var forgetAck=Applied(forget.Intent,forget);
        var forgetReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>forget.ReadReceiptValues(conn,tx,ct),default));
        Check(forgetAck.Receipt!.Changes.All(c=>forgetReadback.TryGetValue(c.Target,out var value) && value.Equals(c.After)) &&
            Execute(duplicateForget.Intent,duplicateForget).State==SqlWriteExecutionState.Rejected &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,forget.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
            "Permanent discard receipt, duplicate exclusion or journal reconciliation failed.");
        Applied(forgetObject.Intent,forgetObject);
        var remainingTrash=Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,creationParent,epoch,includeStandalone:true));
        Check(!remainingTrash.Any(e=>e.Id==discardId || e.Id==objectDiscardId) &&
            remainingTrash.Any(e=>e.Id==protectedDiscardId) && remainingTrash.Any(e=>e.Id==incompleteDiscardId),
            "Permanent discard changed another protected or historical snapshot.");
        Pass("s1_schema32_trash_forget_exact_standalone_receipt_and_protected_snapshot");
        Pass("s1_schema32_trash_forget_native_three_roots_retain_protected_and_incomplete");
        // A fresh two-root selection goes through a single read checkpoint,
        // then a single typed intent. Drift only the second root after the
        // prompt, so the first member's DELETE and audit must roll back.
        var batchA=SeedRestore(false,true);
        var batchB=SeedRestore(false,true);
        SqlTrashForgetCommand BatchForget(Guid owner)
        {
            var (entries,cursor)=Await(SqlServerTrash.ReadOwnedStageListAsync(cs,nonce,0,epoch,default,
                includeStandalone:true,displayed:null));
            var selected=entries.Where(e=>e.Id==batchA.Trash || e.Id==batchB.Trash).ToArray();
            var originals=Await(SqlTrashForgetCommand.CaptureOwnedEntriesAsync(cs,nonce,selected,epoch,default,cursor));
            return SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,originals,Guid.NewGuid(),owner);
        }
        var staleBatch=BatchForget(session);
        Check(staleBatch.Intent.Changes.Count==2 && staleBatch.Intent.Changes[0].Target.Id==batchA.Trash &&
            staleBatch.Intent.Changes[1].Target.Id==batchB.Trash,"Batch does not address both native entries.");
        var firstBefore=Shown(batchA.Trash);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlTrashForgetCommand.FixtureKind,creationParent);
            using var drift=new SqlCommand("UPDATE dbo.trash SET title=title+N' peer' WHERE id=@id",conn,tx);
            drift.Parameters.Add("@id",SqlDbType.BigInt).Value=batchB.Trash;
            Check(SqlDmlCount.Execute(drift)==1,"Missing second root drift.");
            tx.Commit();
        }
        var secondBefore=Shown(batchB.Trash);
        string[] BatchPayloads()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var values=new List<string>();
            foreach(var id in new[]{batchA.Trash,batchB.Trash})
            {
                using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,id,token:ct,allowObject:true);
                values.Add(record.Digest);
            }
            return values.ToArray();
        },default));
        var payloadsBefore=BatchPayloads();
        Check(Execute(staleBatch.Intent,staleBatch).State==SqlWriteExecutionState.Rejected,
            "Stale second root accepted or partial first deletion committed.");
        Check(SqlServerTrash.SameTrashMetadata(firstBefore,Shown(batchA.Trash)) &&
            SqlServerTrash.SameTrashMetadata(secondBefore,Shown(batchB.Trash)) &&
            payloadsBefore.SequenceEqual(BatchPayloads()) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleBatch.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "Rejected batch failed exact rollback of both snapshots.");
        var staleAuditCount=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'trash' AND action=N'forget' AND details LIKE @marker;",conn,tx);
            cmd.Parameters.Add("@marker",SqlDbType.NVarChar,100).Value=$"S1:{staleBatch.Intent.OperationId:N}:trash:%";
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(staleAuditCount==0,"Failed batch left a partial native forget audit.");
        var freshBatch=BatchForget(peer);
        var batchAck=Applied(freshBatch.Intent,freshBatch);
        var batchReceipt=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var removed=freshBatch.ReadReceiptValues(conn,tx,ct);
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation;",conn,tx);
            cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=freshBatch.Intent.OperationId;
            Check(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct))==1,"Batch did not write precisely one immutable journal operation.");
            return removed;
        },default));
        Check(batchReceipt.Count==2 && batchAck.Receipt!.Changes.Count==2 &&
            batchAck.Receipt.Changes.All(c=>batchReceipt.TryGetValue(c.Target,out var value) && value.Equals(c.After)),
            "Batch receipt has no exact per-entry terminal native proof.");
        Pass("s1_schema32_trash_forget_atomic_batch_rolls_back_first_on_stale_second");
        // Use the real trash capture on isolated synthetic rows rather than a
        // shortened hand-authored JSON; exact restore requires every column.
        (long Trash,long Object,long Contract,long Agreement,long Company) SeedRestore(bool wholeObject,bool removeObject,bool multiRoot=false)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,creationParent);
            using var seed=new SqlCommand("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,archived_on,works_start)
                VALUES(N'S1 restore object',N'customer',N'',N'',N'object note',SYSUTCDATETIME(),N'',N'',
                    N'',N'',N'',N'',N'',N'',N'',N'Монтаж',0,N'',NULL,N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.companies(name) VALUES(N'S1 restore organization');
                DECLARE @company bigint=CONVERT(bigint,SCOPE_IDENTITY()), @legal bigint=0;
                IF @whole=1 AND @multi=0 BEGIN
                    INSERT dbo.agreements(object_id,company_id,number,agreement_date,subject,contractor_full,works_start,works_end)
                    VALUES(@obj,@company,N'S1-LEGAL',CONVERT(date,'20260115',112),N'Юридические реквизиты',N'Организация',
                        CONVERT(date,'20260201',112),CONVERT(date,'20261201',112));
                    SET @legal=CONVERT(bigint,SCOPE_IDENTITY());
                END;
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id)
                VALUES(@obj,N'kp',N'S1 standalone restore',N'',N'',N'',22,100,20,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'contract note',N'',0,N'',N'',10,N'',0,N'',@company);
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                IF @linked=1 OR @multi=1 BEGIN
                    INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                        source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                        pnr_amount,transport_note,locked,locked_by,company_id,base_contract_id)
                    SELECT @obj,N'kp',N'S1 derived '+CONVERT(nvarchar(10),v.n),N'',N'',N'',22,0,0,N'',N'',v.n,
                        SYSUTCDATETIME(),N'sum',0,N'unchanged derived',N'',0,N'',N'',0,N'',0,N'',@company,CASE WHEN @multi=0 THEN @doc END
                    FROM (VALUES(1),(2)) v(n);
                END;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@doc,N'S1 restore system',0,N'',N'');
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                VALUES(@sys,N'S1 restore root',10,2,0,0);
                DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,parent_id,name,qty,price,work_price,[order])
                VALUES(@sys,@root,N'S1 restore component',4,1,0,1);
                SELECT @obj,@doc,@legal,@company;
                """,conn,tx);
            seed.Parameters.Add("@whole",SqlDbType.Bit).Value=wholeObject;
            seed.Parameters.Add("@multi",SqlDbType.Bit).Value=multiRoot;
            seed.Parameters.Add("@linked",SqlDbType.Bit).Value=!wholeObject&&!removeObject;
            long obj,doc,legal,company;
            using(var reader=seed.ExecuteReader())
            {
                Check(reader.Read(),"Missing standalone restore fixture.");
                obj=SqlInteger.ReadInt64(reader,0);doc=SqlInteger.ReadInt64(reader,1);
                legal=SqlInteger.ReadInt64(reader,2);company=SqlInteger.ReadInt64(reader,3);
                Check(!reader.Read()&&!reader.NextResult(),"Ambiguous standalone restore fixture.");
            }
            var trash=wholeObject ? SqlServerTrash.KeepObject(conn,tx,obj) : SqlServerTrash.KeepContract(conn,tx,doc,expectedObjectId:obj);
            if(!wholeObject&&!removeObject) SqlServerTrash.DetachKpSourceLinks(conn,tx,doc);
            using var delete=new SqlCommand("""
                DELETE p FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc;
                IF @@ROWCOUNT<>2 THROW 51007,'Missing owned restore positions',1;
                DELETE dbo.systems WHERE contract_id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing owned restore system',1;
                IF @multi=1 BEGIN
                    DELETE dbo.contracts WHERE object_id=@obj AND id<>@doc AND base_contract_id IS NULL;
                    IF @@ROWCOUNT<>2 THROW 51007,'Missing independent roots in retained whole-object fixture',1;
                END;
                DELETE dbo.contracts WHERE id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing owned restore document',1;
                IF @legal<>0 BEGIN
                    DELETE dbo.agreements WHERE id=@legal AND object_id=@obj;
                    IF @@ROWCOUNT<>1 THROW 51007,'Missing owned restore agreement',1;
                END;
                IF @remove=1 BEGIN
                    DELETE dbo.objects WHERE id=@obj;
                    IF @@ROWCOUNT<>1 THROW 51007,'Missing owned restore object',1;
                END;
                """,conn,tx);
            delete.Parameters.Add("@doc",SqlDbType.BigInt).Value=doc;
            delete.Parameters.Add("@obj",SqlDbType.BigInt).Value=obj;
            delete.Parameters.Add("@multi",SqlDbType.Bit).Value=multiRoot;
            delete.Parameters.Add("@remove",SqlDbType.Bit).Value=wholeObject||removeObject;
            delete.Parameters.Add("@legal",SqlDbType.BigInt).Value=legal;
            delete.ExecuteNonQuery();
            tx.Commit();
            return (trash,obj,doc,legal,company);
        }
        var standaloneFixture=SeedRestore(false,false);
        var objectFixture=SeedRestore(true,true);
        var missingDestination=SeedRestore(false,true);
        SqlStandaloneTrashRestoreCommand RestoreStandalone(long id,Guid owner)=>SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(
            nonce,Await(SqlStandaloneTrashRestoreCommand.CaptureOwnedEntryAsync(cs,nonce,Shown(id),epoch)),Guid.NewGuid(),owner);
        var disabledStandalone=RestoreStandalone(standaloneFixture.Trash,session);
        Check(Execute(disabledStandalone.Intent,disabledStandalone).State==SqlWriteExecutionState.Rejected,
            "Disabled standalone restore executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2",conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlStandaloneTrashRestoreCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Missing standalone restore registration.");
            tx.Commit();
        }
        var standaloneRestore=RestoreStandalone(standaloneFixture.Trash,session);
        var duplicateRestore=RestoreStandalone(standaloneFixture.Trash,peer);
        var competingDiscard=Forget(standaloneFixture.Trash,peer);
        Check(standaloneRestore.PrepareScope(standaloneRestore.Intent).ConflictsWith(competingDiscard.PrepareScope(competingDiscard.Intent)),
            "Restore and permanent discard did not fence the same trash record.");
        // A peer may protect one detached document after confirmation.
        // Neither the other derived link nor the trash may be consumed.
        void SetDerivedLock(bool locked)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,creationParent);
            using var cmd=new SqlCommand("UPDATE dbo.contracts SET locked=@locked WHERE object_id=@obj AND name=N'S1 derived 2'",conn,tx);
            cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=standaloneFixture.Object;
            cmd.Parameters.Add("@locked",SqlDbType.Bit).Value=locked;
            Check(SqlDmlCount.Execute(cmd)==1,"Missing derived document.");
            tx.Commit();
        }
        SetDerivedLock(true);
        var blockedRestore=RestoreStandalone(standaloneFixture.Trash,peer);
        Check(Execute(blockedRestore.Intent,blockedRestore).State==SqlWriteExecutionState.Rejected,
            "Restore rewrote a protected derived document.");
        Check(Shown(standaloneFixture.Trash).Id==standaloneFixture.Trash,"Rejected relink consumed the trash.");
        var detachedAfterRejection=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts
                WHERE object_id=@object AND name IN(N'S1 derived 1',N'S1 derived 2')
                  AND base_contract_id IS NULL AND note=N'unchanged derived'
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=standaloneFixture.Object;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(detachedAfterRejection==2,"Rejected restore changed a detached peer document.");
        SetDerivedLock(false);
        var postJournalFault=RestoreStandalone(standaloneFixture.Trash,peer);
        using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(postJournalFault.Intent,postJournalFault);
                var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,postJournalFault.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"Restore fault requires a fresh intent.");
                using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,standaloneFixture.Trash,
                    forWrite:true,allowObject:true);
                var refused=false;
                try
                {
                    _=SqlServerTrash.RestoreCore(conn,tx,record,standaloneFixture.Object,postJournalFault.Intent.OperationId,
                        recordStandalone:(root,owner,audit)=>
                        {
                            Check(owner==standaloneFixture.Object && audit>0,"Restore fault lost its native IDs.");
                            var provisional=new SqlWriteReceipt(postJournalFault.Intent,postJournalFault.Intent.Changes
                                .Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
                            SqlWriteReceiptStore.Record(conn,tx,postJournalFault.Intent,provisional);
                            var recorded=SqlWriteReceiptStore.Lookup(conn,tx,postJournalFault.Intent);
                            Check(recorded.State==SqlWriteJournalState.Recorded,"Restore fault did not reach post-journal.");
                            AdmitFixtureDrift(conn,tx,SqlStandaloneTrashRestoreCommand.FixtureKind,creationParent);
                            using var drift=new SqlCommand("UPDATE dbo.contracts SET note=note+N' drift' WHERE id=@root",conn,tx);
                            drift.Parameters.Add("@root",SqlDbType.BigInt).Value=root;
                            Check(SqlDmlCount.Execute(drift)==1,"Restore fault did not modify the exact restored root.");
                        });
                }
                catch (InvalidDataException ex) when (ex.Message=="Не подтверждено восстановленное поле: contracts.note")
                {
                    refused=true;
                }
                Check(refused,"Post-journal drift bypassed the common exact restored-row check.");
            }
            finally
            {
                tx.Rollback();
                SqlWriteProtocolAdmission.Clear(conn);
            }
        }
        Check(Shown(standaloneFixture.Trash).Id==standaloneFixture.Trash &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,postJournalFault.Intent).State==
                SqlWriteExecutionState.ConfirmedFenced,"Post-journal restore fault was not rolled back.");
        var standaloneAck=Applied(standaloneRestore.Intent,standaloneRestore);
        var restoredStandalone=Await(standaloneRestore.ReadConfirmedRestoredIdAsync(cs,session,standaloneAck));
        var standaloneRecovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,standaloneRestore.Intent);
        Check(restoredStandalone!=standaloneFixture.Contract &&
            Await(standaloneRestore.ReadConfirmedRestoredIdAsync(cs,session,standaloneRecovered))==restoredStandalone &&
            Execute(duplicateRestore.Intent,duplicateRestore).State==SqlWriteExecutionState.Rejected &&
            Execute(competingDiscard.Intent,competingDiscard).State==SqlWriteExecutionState.Rejected,
            "Standalone restore identity, competing writer or journal recovery failed.");
        try
        {
            _=Forget(objectFixture.Trash,peer);
            throw new Exception("Object with legal card admitted for permanent deletion.");
        }
        catch(InvalidOperationException) { }
        var objectRestore=RestoreStandalone(objectFixture.Trash,peer);
        var objectAck=Applied(objectRestore.Intent,objectRestore);
        var restoredObject=Await(objectRestore.ReadConfirmedRestoredIdAsync(cs,peer,objectAck));
        var replacementRestore=RestoreStandalone(missingDestination.Trash,session);
        var replacementAck=Applied(replacementRestore.Intent,replacementRestore);
        var replacementContract=Await(replacementRestore.ReadConfirmedRestoredIdAsync(cs,session,replacementAck));
        foreach (var (command, owner, root) in new[]
        {
            (objectRestore, peer, restoredObject), (replacementRestore, session, replacementContract)
        })
        {
            var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,command.Intent);
            Check(Await(command.ReadConfirmedRestoredIdAsync(cs,owner,recovered))==root,
                "Journal-only recovery lost the exact physical root/owner.");
        }
        // A later mismatching audit must not resolve an otherwise-confirmed
        // operation to the visible row. Keep this synthetic drift rollback-only.
        using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                AdmitFixtureDrift(conn,tx,SqlStandaloneTrashRestoreCommand.FixtureKind,creationParent);
                using var fault=new SqlCommand("""
                    UPDATE dbo.change_log SET details=details+N' '
                    WHERE entity=N'contract' AND entity_id=@root AND action=N'restore'
                      AND details LIKE @marker+N'%';
                    """,conn,tx);
                fault.Parameters.Add("@root",SqlDbType.BigInt).Value=restoredStandalone;
                fault.Parameters.Add("@marker",SqlDbType.NVarChar,100).Value=
                    "%"+FormattableString.Invariant($" | S1:{standaloneRestore.Intent.OperationId:N}:trash:{standaloneFixture.Trash}");
                Check(SqlDmlCount.Execute(fault)==1,"Exact restore marker was not found for the recovery fault.");
                var refused=false;
                try { _=standaloneRestore.ReadReceiptValues(conn,tx,default); }
                catch (SqlWriteDependencyException) { refused=true; }
                Check(refused,"Stale audit bytes were accepted by standalone recovery.");
            }
            finally
            {
                tx.Rollback();
                SqlWriteProtocolAdmission.Clear(conn);
            }
        }
        // Read receipt and navigation from the same authoritative Snapshot,
        // including a replacement object whose ID did not exist in the intent.
        GmcSmeta.Core.Domain.Workspace.ScopedObjectNavigation Navigation(SqlStandaloneTrashRestoreCommand command,
            SqlWriteExecutionResult ack)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var values=command.ReadReceiptValues(conn,tx,ct,out var objectId,out var documentId);
            Check(ack.Receipt!.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),
                "Restored navigation was not tied to exact receipt.");
            return GmcSmeta.Core.Domain.Workspace.ReadScopedObjectNavigation(conn,tx,checked((int)objectId),
                documentId is long id ? checked((int)id) : null,cursor,ct);
        },default));
        var standaloneNav=Navigation(standaloneRestore,standaloneAck);
        var objectNav=Navigation(objectRestore,objectAck);
        Check(objectNav.Cards is { } restoredCards && restoredCards.Cards.Count==1 &&
            restoredCards.Cards.Single().Document.ObjectId==restoredObject &&
            restoredCards.Cards.Single().Estimate.Totals.Materials==objectNav.Documents.Single().Materials,
            "Restored object card was not captured with its authoritative navigation.");
        var replacementNav=Navigation(replacementRestore,replacementAck);
        Check(standaloneNav.Object.Id==standaloneFixture.Object && standaloneNav.RestoredDocumentId==restoredStandalone &&
            standaloneNav.Documents.Count==3 && standaloneNav.Documents.All(d=>d.ObjectId==standaloneNav.Object.Id) &&
            objectNav.Object.Id==restoredObject && objectNav.RestoredDocumentId is null && objectNav.Documents.Count==1 &&
            replacementNav.Object.Id!=missingDestination.Object && replacementNav.RestoredDocumentId==replacementContract &&
            replacementNav.Documents.Single().Id==replacementContract &&
            replacementNav.Documents.Single().Materials==20m,
            "Restored navigation lost exact object/document membership or totals.");
        var verifiedStandalone=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions root ON root.system_id=sy.id
                JOIN dbo.positions child ON child.system_id=sy.id AND child.parent_id=root.id
                WHERE ((c.id=@doc AND o.id=@originalObject) OR o.id=@restoredObject OR
                       (c.id=@replacement AND o.id<>@missingObject))
                  AND c.note=N'contract note' AND o.archived=0 AND root.name=N'S1 restore root'
                  AND child.name=N'S1 restore component' AND root.qty=10 AND child.qty=4
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=restoredStandalone;
            cmd.Parameters.Add("@originalObject",SqlDbType.BigInt).Value=standaloneFixture.Object;
            cmd.Parameters.Add("@restoredObject",SqlDbType.BigInt).Value=restoredObject;
            cmd.Parameters.Add("@replacement",SqlDbType.BigInt).Value=replacementContract;
            cmd.Parameters.Add("@missingObject",SqlDbType.BigInt).Value=missingDestination.Object;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(restoredObject!=objectFixture.Object && verifiedStandalone==3,
            "Standalone restore lost destination or exact root/component relationships.");
        var legalReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.agreements a
                JOIN dbo.contracts c ON c.object_id=a.object_id AND c.company_id=a.company_id
                WHERE a.object_id=@object AND a.id<>@old AND a.company_id=@company AND c.agreement_id IS NULL
                  AND a.number=N'S1-LEGAL' AND a.agreement_date=CONVERT(date,'20260115',112)
                  AND a.subject=N'Юридические реквизиты' AND a.contractor_full=N'Организация'
                  AND a.works_start=CONVERT(date,'20260201',112) AND a.works_end=CONVERT(date,'20261201',112)
                  AND a.archived=0 AND DATALENGTH(a.row_version)=8
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=restoredObject;
            cmd.Parameters.Add("@old",SqlDbType.BigInt).Value=objectFixture.Agreement;
            cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=objectFixture.Company;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(legalReadback==1,"Independent legal card, directory ID or restored dates were lost.");
        var derivedReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts
                WHERE object_id=@object AND base_contract_id=@source AND name IN(N'S1 derived 1',N'S1 derived 2')
                  AND note=N'unchanged derived' AND locked=0
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=standaloneFixture.Object;
            cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=restoredStandalone;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(derivedReadback==2,"Restore did not relink both derived documents exactly.");
        Pass("s1_schema32_trash_restore_standalone_object_kp_and_missing_destination");
        // Attach the restored independent card to its own full KP, then run
        // the same real scoped create/allocate/delete/restore route. Keep the
        // ordinary-stage scenario above unchanged.
        long legalParent, legalAgreement;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,creationParent);
            using var cmd=new SqlCommand("""
                DECLARE @agreement bigint=(SELECT id FROM dbo.agreements WHERE object_id=@object);
                UPDATE dbo.contracts SET agreement_id=@agreement WHERE object_id=@object AND kind=N'kp';
                IF @@ROWCOUNT<>1 THROW 51007,'Unexpected legal stage parent',1;
                SELECT id,@agreement FROM dbo.contracts WHERE object_id=@object AND kind=N'kp';
                """,conn,tx);
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=restoredObject;
            using(var reader=cmd.ExecuteReader())
            {
                Check(reader.Read(),"Missing legal stage parent.");
                legalParent=SqlInteger.ReadInt64(reader,0);
                legalAgreement=SqlInteger.ReadInt64(reader,1);
                Check(!reader.Read()&&!reader.NextResult(),"Ambiguous legal stage parent.");
            }
            tx.Commit();
        }
        var legalCreate=SqlStageCreationCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,false)),Guid.NewGuid(),session);
        var legalCreateAck=Applied(legalCreate.Intent,legalCreate);
        var legalStage=Await(legalCreate.ReadConfirmedCreatedIdAsync(cs,session,legalCreateAck));
        var legalDistribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,legalParent));
        var legalSource=legalDistribution.Rows.Single().SrcId;
        var legalAllocation=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,legalStage,[legalSource])),
            [new(legalStage,legalSource,3m,null)],Guid.NewGuid(),session);
        Applied(legalAllocation.Intent,legalAllocation);
        var legalDelete=SqlStageDeleteCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageDeleteCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,legalStage)),Guid.NewGuid(),session);
        var legalMembership=new SqlWriteScopePlan([
            new(new(SqlWriteEntity.Agreement,legalAgreement,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)]);
        Check(legalDelete.PrepareScope(legalDelete.Intent).ConflictsWith(legalMembership),
            "Legal stage deletion missed agreement membership.");
        Applied(legalDelete.Intent,legalDelete);
        var legalTrash=Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,legalParent,epoch)).Single();
        var globalTrash=Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,0,epoch,includeStandalone:true));
        Check(globalTrash.Single(e=>e.Id==legalTrash.Id).StageOf==legalParent &&
            globalTrash.Any(e=>e.Id==protectedDiscardId && e.StageOf is null),
            "Global owned trash omitted a stage or a protected standalone entry.");
        SqlStageRestoreCommand RestoreLegal(Guid owner)=>SqlStageRestoreCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageRestoreCommand.CaptureOwnedEntryAsync(cs,nonce,legalTrash,legalParent,epoch)),Guid.NewGuid(),owner);
        // The KS-3 ledger is independent storage and can outlive an old
        // physical stage. Inject a same-card peer change after capture: both
        // fresh capture and the stale writer must refuse without mutation.
        var staleLedger=RestoreLegal(session);
        var ledgerKey=SqlServerKsExplicitGroups.Key(legalAgreement);
        var illegalLedger=System.Text.Json.JsonSerializer.Serialize(new KsExplicitGroups(1,
            [new("1",[new(821000001,legalStage)])]));
        void SetFixtureLedger(bool add)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,legalParent);
            using var cmd=new SqlCommand(add
                ? "INSERT dbo.meta([key],[value]) SELECT @key,@value WHERE NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=@key)"
                : "DELETE dbo.meta WHERE [key]=@key AND CONVERT(varbinary(max),[value])=CONVERT(varbinary(max),@value)",conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=ledgerKey;
            cmd.Parameters.Add("@value",SqlDbType.NVarChar,-1).Value=illegalLedger;
            Check(SqlDmlCount.Execute(cmd)==1,"Exact fixture ledger change missing.");
            tx.Commit();
        }
        SetFixtureLedger(true);
        try
        {
            var refused=false;
            try{ _=RestoreLegal(peer); }catch(SqlWriteDependencyException){refused=true;}
            Check(refused && Execute(staleLedger.Intent,staleLedger).State==SqlWriteExecutionState.Rejected,
                "Restore accepted the retired stage in a stored KS-3 membership.");
            Check(SqlServerTrash.SameTrashMetadata(legalTrash,Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,legalParent,epoch)).Single(e=>e.Id==legalTrash.Id)) &&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleLedger.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
                "Rejected KS-3 stage restore consumed the snapshot or left a receipt.");
        }
        finally { SetFixtureLedger(false); }
        var staleLegal=RestoreLegal(session);
        // A no-op card UPDATE still increments native rowversion. Its
        // reviewed version must not be silently rebased at the next write.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            AdmitFixtureDrift(conn,tx,SqlStageRestoreCommand.FixtureKind,legalParent);
            using var cmd=new SqlCommand("UPDATE dbo.agreements SET subject=subject WHERE id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=legalAgreement;
            Check(SqlDmlCount.Execute(cmd)==1,"Missing legal card version drift.");
            tx.Commit();
        }
        Check(Execute(staleLegal.Intent,staleLegal).State==SqlWriteExecutionState.Rejected,
            "Legal stage restore silently rebased the card version.");
        Check(Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,legalParent,epoch)).Any(e=>e.Id==legalTrash.Id),
            "Stale legal restore consumed its only snapshot.");
        var legalRestore=RestoreLegal(peer);
        Check(legalRestore.PrepareScope(legalRestore.Intent).ConflictsWith(legalMembership),
            "Legal stage restore missed agreement membership.");
        var legalRestoreAck=Applied(legalRestore.Intent,legalRestore);
        var restoredLegalStage=Await(legalRestore.ReadConfirmedRestoredIdAsync(cs,peer,legalRestoreAck));
        var stageNav=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var values=legalRestore.ReadReceiptValues(conn,tx,ct,out var id);
            Check(legalRestoreAck.Receipt!.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),
                "Legal stage navigation lost receipt evidence.");
            return GmcSmeta.Core.Domain.Workspace.ReadScopedObjectNavigation(conn,tx,checked((int)legalRestore.ObjectId),
                checked((int)id),cursor,ct);
        },default));
        Check(stageNav.RestoredDocumentId==restoredLegalStage && stageNav.Documents.Single(d=>d.Id==restoredLegalStage).StageOf==legalParent,
            "Restored legal stage missing from authoritative navigation.");
        var stageEntry=Await(Workspace.ReadOwnedDocumentLinkMetadataAsync(cs,nonce,stageNav.Object.Id,
            checked((int)restoredLegalStage),stageNav.Cursor,checked((int)legalParent)));
        Check(stageEntry.Object==stageNav.Object && stageEntry.Document?.StageOf==legalParent &&
            stageEntry.FullDocument?.Id==legalParent &&
            stageEntry.FullDocument.ObjectId==stageNav.Object.Id &&
            stageEntry.Cursor.IsCompletedContinuationOf(stageNav.Cursor),
            "Owned tree entry lost exact restored legal stage/parent membership.");
        var parentEntry=Await(Workspace.ReadOwnedDocumentLinkMetadataAsync(cs,nonce,stageNav.Object.Id,
            checked((int)legalParent),stageEntry.Cursor,checked((int)legalParent)));
        Check(parentEntry.Document is not null && ReferenceEquals(parentEntry.Document,parentEntry.FullDocument),
            "Full KP tree entry did not reuse its own metadata.");
        var wrongParent=Await(Workspace.ReadOwnedDocumentLinkMetadataAsync(cs,nonce,stageNav.Object.Id,
            checked((int)restoredLegalStage),stageEntry.Cursor,checked((int)restoredLegalStage)));
        Check(wrongParent.FullDocument is null,"Owned tree entry accepted a stage as the full KP.");
        var legalRestoredDistribution=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,legalParent));
        var legalStageLinks=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts s
                JOIN dbo.contracts f ON f.id=s.stage_of AND f.object_id=s.object_id
                JOIN dbo.agreements a ON a.id=s.agreement_id AND a.id=f.agreement_id AND a.object_id=f.object_id
                WHERE s.id=@stage AND f.id=@full AND a.id=@agreement AND a.archived=0
                  AND a.subject=N'Юридические реквизиты' AND s.annex_number=N''
                  AND s.company_id=f.company_id AND s.locked=0 AND s.stage_sum IS NULL;
                """,conn,tx);
            cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=restoredLegalStage;
            cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=legalParent;
            cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=legalAgreement;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,ct));
        },default));
        Check(restoredLegalStage!=legalStage && legalStageLinks==1 &&
            legalRestoredDistribution.Rows.Single().PerStage.Single()==3m &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,legalRestore.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
            "Legal stage restore lost membership, allocated quantities or journal evidence.");
        Pass("s1_schema32_legal_stage_trash_restore_exact_agreement_and_stale_version");
        // A signed sibling does not make an otherwise independent unsigned
        // stage immutable. The remainder's calculated contribution must move
        // with quantities, not retain the pre-delete parent SMR.
        var legalRestCommand=SqlStageCreationCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,true)),Guid.NewGuid(),session);
        var legalRest=Await(legalRestCommand.ReadConfirmedCreatedIdAsync(cs,session,
            Applied(legalRestCommand.Intent,legalRestCommand)));
        var signedSibling=SqlStageCreationCommand.CreateOwnedSchema32(nonce,
            Await(SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,false)),Guid.NewGuid(),session);
        var signedSiblingId=Await(signedSibling.ReadConfirmedCreatedIdAsync(cs,session,
            Applied(signedSibling.Intent,signedSibling)));
        var lifecycleStage=restoredLegalStage;
        foreach(var lifecycleMode in new[]{ "percent", "pos", "systems" })
        {
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                AdmitFixtureDrift(conn,tx,SqlStageDeleteCommand.FixtureKind,legalParent);
                using var cmd=new SqlCommand("""
                    UPDATE dbo.contracts SET stage_sum=100,smr_mode=N'sum',smr_amount=11,transport_amount=0 WHERE id=@signed;
                    UPDATE dbo.contracts SET smr_mode=@mode,smr_percent=10,transport_amount=0 WHERE id=@rest;
                    UPDATE dbo.contracts SET smr_mode=@mode,smr_percent=20,transport_amount=0 WHERE id=@stage;
                    UPDATE p SET work_price=CASE WHEN sy.contract_id=@stage THEN 5 ELSE 4 END
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id IN(@full,@rest,@stage) AND p.parent_id IS NULL;
                    UPDATE dbo.systems SET smr_amount=9 WHERE contract_id=@rest;
                    UPDATE dbo.systems SET smr_amount=12 WHERE contract_id=@stage;
                    """,conn,tx);
                cmd.Parameters.Add("@signed",SqlDbType.BigInt).Value=signedSiblingId;
                cmd.Parameters.Add("@rest",SqlDbType.BigInt).Value=legalRest;
                cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=lifecycleStage;
                cmd.Parameters.Add("@full",SqlDbType.BigInt).Value=legalParent;
                cmd.Parameters.Add("@mode",SqlDbType.NVarChar,16).Value=lifecycleMode;
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            var calculatedDelete=SqlStageDeleteCommand.CreateOwnedSchema32(nonce,
                Await(SqlStageDeleteCommand.CaptureOwnedSchema32Async(cs,nonce,legalParent,lifecycleStage)),Guid.NewGuid(),session);
            var calculatedAck=Applied(calculatedDelete.Intent,calculatedDelete);
            var calculatedValues=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>calculatedDelete.ReadReceiptValues(conn,tx,ct),default));
            var parentSmr=new SqlWriteTarget(SqlWriteEntity.Contract,legalParent,"smr_amount");
            var expectedDeleted=lifecycleMode switch { "percent"=>13d, "pos"=>51d, _=>20d };
            Check(calculatedAck.Receipt!.Changes.All(c=>calculatedValues[c.Target].Equals(c.After)) &&
                calculatedValues[parentSmr].Equals(SqlWriteValue.From(expectedDeleted)),
                "Calculated remainder deletion failed exact parent money receipt: "+lifecycleMode);
            var calculatedTrash=Await(SqlServerTrash.ReadOwnedStageEntriesAsync(cs,nonce,legalParent,epoch)).Single();
            var calculatedRestore=SqlStageRestoreCommand.CreateOwnedSchema32(nonce,
                Await(SqlStageRestoreCommand.CaptureOwnedEntryAsync(cs,nonce,calculatedTrash,legalParent,epoch)),Guid.NewGuid(),peer);
            var calculatedRestoreAck=Applied(calculatedRestore.Intent,calculatedRestore);
            var calculatedRestored=Await(calculatedRestore.ReadConfirmedRestoredIdAsync(cs,peer,calculatedRestoreAck));
            var calculatedRestoreValues=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>calculatedRestore.ReadReceiptValues(conn,tx,ct),default));
            var expectedRestored=lifecycleMode switch { "percent"=>13.6d, "pos"=>54d, _=>32d };
            Check(calculatedRestored!=lifecycleStage &&
                calculatedRestoreAck.Receipt!.Changes.All(c=>calculatedRestoreValues[c.Target].Equals(c.After)) &&
                calculatedRestoreValues[parentSmr].Equals(SqlWriteValue.From(expectedRestored)) &&
                Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,legalParent)).Rows.Single().PerStage.Sum()==3m,
                "Calculated remainder restoration failed exact parent money or quantity receipt: "+lifecycleMode);
            // The restored stage already has a canonical parent aggregate
            // in each calculated mode. Reuse it to check direct article
            // input without introducing another fixture or money formula.
            var calcStage=StageArticles(calculatedRestored);
            var calcGroup=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,legalParent,calculatedRestored));
            var calcArticle=lifecycleMode=="percent" ? SqlTotalsArticle.SmrPercent : SqlTotalsArticle.TransportAmount;
            var calcAmount=lifecycleMode=="percent" ? 33.333333m : 7.123456m;
            Check(calcStage.CanUseStageMoneyArticle(calcArticle) &&
                !calcStage.CanUseStageMoneyArticle(SqlTotalsArticle.SmrAmount),
                "Calculated stage direct input acquired an invalid mode capability.");
            var calcEdit=SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce,calcGroup,calcStage,
                calcArticle,calcAmount,Guid.NewGuid(),session);
            var calcEditAck=Applied(calcEdit.Intent,calcEdit);
            var calcAfter=StageArticles(calculatedRestored);
            var calcParent=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,legalParent,calculatedRestored));
            Check(calcAfter.Value(calcArticle).Equals(SqlWriteValue.From((double)calcAmount)) &&
                calcAfter.SmrMode.Equals(calcStage.SmrMode) &&
                calcAfter.Value(SqlTotalsArticle.SmrAmount).Equals(calcStage.Value(SqlTotalsArticle.SmrAmount)) &&
                calcParent.Money.Smr.Equals(SqlWriteValue.From((double)calcParent.ParentSmr)) &&
                calcParent.Money.Transport.Equals(SqlWriteValue.From((double)calcParent.ParentTransport)),
                "Calculated stage article changed mode/native SMR or left a stale parent.");
            var calcReadback=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>calcEdit.ReadReceiptValues(conn,tx,ct),default));
            Check(calcEditAck.Receipt!.Changes.All(c=>calcReadback.TryGetValue(c.Target,out var v)&&v.Equals(c.After)),
                "Calculated stage article failed authoritative receipt readback.");
            // Receipt fields alone can still match if a later malformed write
            // changes a sibling's calculated contribution without its parent.
            // Keep the synthetic drift inside a rollback-only owned transaction.
            using(var driftConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var drift=driftConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                AdmitFixtureDrift(driftConn,drift,SqlStageTargetCommand.FixtureKind,legalParent);
                var sql=lifecycleMode=="systems"
                    ? "UPDATE dbo.systems SET smr_amount=ISNULL(smr_amount,0)+10 WHERE contract_id=@rest;"
                    : "UPDATE p SET qty=ISNULL(p.qty,0)+10 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@rest AND p.parent_id IS NULL;";
                using var change=new SqlCommand(sql,driftConn,drift);
                change.Parameters.Add("@rest",SqlDbType.BigInt).Value=legalRest;
                Check(SqlDmlCount.Execute(change)>0,"Missing calculated sibling drift fixture.");
                try
                {
                    _=calcEdit.ReadReceiptValues(driftConn,drift,default);
                    throw new InvalidOperationException("Receipt readback accepted stale derived parent money.");
                }
                catch(SqlWriteDependencyException ex) when(ex.Message=="Денежные итоги полного КП не совпадают с расчётом этапов.") { }
                finally { drift.Rollback(); }
            }
            Check(Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,legalParent,calculatedRestored)).Digest==calcParent.Digest,
                "Rollback-only readback drift escaped its transaction.");
            var calcUndo=calcEdit.CreateInverse(session,calcEditAck,Guid.NewGuid());
            Applied(calcUndo.Intent,calcUndo);
            Check(Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,legalParent,calculatedRestored)).Digest==calcGroup.Digest,
                "Calculated stage article inverse lost exact mode or percent.");
            // The parent UPDATE happens after the first canonical calculation.
            // A trigger can invalidate a different calculated stage without
            // changing any header or the edited stage's system list.
            var faultParentId=legalParent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var faultRestId=legalRest.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var mutation=lifecycleMode=="systems"
                ? $"UPDATE dbo.systems SET smr_amount=ISNULL(smr_amount,0)+10 WHERE contract_id={faultRestId};"
                : $"UPDATE p SET qty=ISNULL(p.qty,0)+10 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id={faultRestId} AND p.parent_id IS NULL;";
            var faultCases=new List<(string Mutation,string Error)>
            {
                (mutation,"Зависимые суммы этапов изменились после пересчёта полного КП.")
            };
            if(lifecycleMode=="percent")
                foreach(var field in new[]{"pnr_amount","smr_percent"})
                    faultCases.Add(($"UPDATE dbo.contracts SET {field}=ISNULL({field},0)+10 WHERE id={faultParentId};",
                        "Сумма этапа или пересчёт полного КП не подтверждены."));
            foreach(var faultCase in faultCases)
            {
                var faultEdit=SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(nonce,calcGroup,calcStage,
                    calcArticle,calcAmount,Guid.NewGuid(),session);
                var faultPrepared=SqlWriteExecutor.Prepare(faultEdit.Intent,faultEdit);
                using(var faultConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var fault=faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(faultConn,fault,nonce);
                    var prior=SqlWritePreparation.Read(faultConn,fault,faultPrepared.ExecutionScope,faultPrepared.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce);
                    Check(prior.State==SqlWriteJournalState.NotRecorded,"Stage money fault required admitted operation.");
                    using var trigger=new SqlCommand($"""
                        CREATE TRIGGER dbo.s1_fixture_stage_parent_money_fault ON dbo.contracts AFTER UPDATE AS
                        BEGIN
                            SET NOCOUNT ON;
                            IF NOT UPDATE(smr_amount) RETURN;
                            IF EXISTS(SELECT 1 FROM inserted WHERE id={faultParentId})
                            BEGIN
                                {faultCase.Mutation}
                            END;
                        END;
                        """,faultConn,fault);
                    trigger.ExecuteNonQuery();
                    try
                    {
                        faultEdit.Validate(faultConn,fault,faultPrepared.Intent);
                        _=faultEdit.Apply(faultConn,fault,faultPrepared.Intent);
                        throw new InvalidOperationException("Parent stage money receipt ignored injected drift.");
                    }
                    catch(InvalidDataException ex) when(ex.Message==faultCase.Error) { }
                    finally { fault.Rollback(); }
                }
                var afterFault=Await(SqlStageTargetCommand.CaptureOwnedMoneyAsync(cs,nonce,legalParent,calculatedRestored));
                Check(afterFault.Digest==calcGroup.Digest && afterFault.Money.PreservesIndependentParentMoney(calcGroup.Money),
                    "Rejected parent stage money fault leaked changes.");
            }
            lifecycleStage=calculatedRestored;
        }
        Pass("s1_schema32_signed_sibling_calculated_rest_stage_delete_restore");
        // Each protected dependency must independently stop the same guard
        // used for confirmation and DML. Drift is rolled back in the owned DB.
        foreach(var (sql,expectedMessage) in new (string,string)[]
        {
            ("INSERT dbo.acts(contract_id) VALUES(@stage);","КС-2"),
            ("INSERT dbo.procurement(position_id,cost_price) VALUES(@row,7);","закупки"),
            ("INSERT dbo.movements(position_id,kind,qty) VALUES(@row,N'in',1);","движения"),
            ("""
                INSERT dbo.shipments(object_id) VALUES(@object);
                DECLARE @shipment bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.shipment_lines(shipment_id,position_id,qty) VALUES(@shipment,@row,1);
                ""","выдачи")
        })
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitFixtureDrift(conn,tx,SqlStageDeleteCommand.FixtureKind,legalParent);
            using var cmd=new SqlCommand("""
                DECLARE @row bigint=(SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@stage AND p.parent_id IS NULL);
                """+"\n"+sql,conn,tx);
            cmd.Parameters.Add("@stage",SqlDbType.BigInt).Value=lifecycleStage;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=restoredObject;
            cmd.ExecuteNonQuery();
            var denied=false;
            try { _=SqlServerStages.CaptureScopedStageDeletionProof(conn,tx,legalParent,lifecycleStage); }
            catch(InvalidOperationException ex) when(ex.Message.Contains(expectedMessage,StringComparison.Ordinal))
            { denied=true; }
            Check(denied,"Stage deletion guard admitted dependency: "+expectedMessage);
            tx.Rollback();
        }
        Pass("s1_schema32_stage_deletion_protected_dependencies");
        RunGroupArticleCoverage(cs,nonce,epoch,session,stages[1].Full,stages[1].Stage,AdmitFixtureDrift,Check,Pass);
        var delayedAllocation=Allocation(2m,null,session);
        var delayedCreation=CreateStage(false,session);
        var delayedTransfer=Move(Transfer());
        var delayedRename=Rename(RenameOriginal(),"delayed name");
        return new(outcomes.ToArray(),[
            new(restore.Intent,delayedMode.Intent,delayedMode),
            new(transferRestore.Intent,delayedTransfer.Intent,delayedTransfer),
            new(renameRedo.Intent,delayedRename.Intent,delayedRename),
            new(stageRedo.Intent,delayedStage.Intent,delayedStage),
            new(assignTarget.Intent,delayedTarget.Intent,delayedTarget),
            new(createRest.Intent,delayedCreation.Intent,delayedCreation),
            new(clearWhole.Intent,delayedAllocation.Intent,delayedAllocation)
        ]);
    }
}
