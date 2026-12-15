using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

// This target runs only as part of the existing owned schema32 synthetic replay.
internal static class SqlSchema32ObjectHeaderChecks
{
    internal static string Run(string cs,string nonce,Guid session,Guid peer,long fixtureContractId)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var original=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT object_id FROM dbo.contracts WHERE id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=fixtureContractId;
            var id=SqlInteger.RequireInt64(cmd.ExecuteScalar());
            return (Id:id, Display:SqlServerWorkspace.ReadObject(conn,id,tx));
        },default).GetAwaiter().GetResult();
        Command Build(string label,Guid owner)
        {
            var basis=Command.CaptureAsync(cs,nonce,original.Id,original.Display.Form).GetAwaiter().GetResult();
            return Command.Create(nonce,basis,original.Display with {Name=label},Guid.NewGuid(),owner);
        }
        var active=Build("S1 owned object header",session);
        var stale=Build("S1 stale object header",peer);
        var before=active.Intent.Changes.ToDictionary(c=>c.Target,c=>c.Expected);
        bool AtBefore()=>Build("S1 comparison probe",session).Intent.Changes.All(c=>before[c.Target].Equals(c.Expected));
        if(!SqlWriteProtocolAdmission.IsFixture32Kind(Command.FixtureKind) ||
            SqlWriteProtocolAdmission.RequireFixtureNonce(Command.FixtureKind,active)!=nonce)
            throw new InvalidOperationException("Object header exact fixture matcher is missing.");
        MustRefuse(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(Command.FixtureKind,new WrongAdapter()));
        MustRefuse(()=>SqlWriteExecutor.Reconcile(cs,active.Intent));
        using(var sql=new SqlCommand())
            MustRefuse(()=>SqlWriteProtocolAdmission.AppendEnter(sql,active.Intent));

        var disabledProbe=Build("S1 disabled object header",session);
        var disabled=SqlWriteExecutor.Execute(cs,disabledProbe.Intent,disabledProbe);
        if(disabled.State!=SqlWriteExecutionState.Rejected)
            throw new InvalidOperationException("Object header kind was enabled by default.");
        SetEnabled(true);
        var applied=false;
        try
        {
            // Prove physical rollback of own write + associated journal in the
            // same admitted transaction; no committed fixture mutation here.
            var rollsBack=Build("S1 rollback object header",session);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                SqlWriteScopeLocks.Acquire(conn,tx,SqlWriteExecutor.Prepare(rollsBack.Intent,rollsBack).ExecutionScope);
                using(var admit=new SqlCommand {Connection=conn,Transaction=tx})
                {
                    SqlWriteProtocolAdmission.AppendEnter(admit,rollsBack.Intent,schema32FixtureNonce:nonce);
                    admit.ExecuteNonQuery();
                }
                var receipt=rollsBack.Apply(conn,tx,rollsBack.Intent);
                SqlWriteReceiptStore.Record(conn,tx,rollsBack.Intent,receipt);
                if(SqlServerWorkspace.ReadObject(conn,original.Id,tx).Name!="S1 rollback object header")
                    throw new InvalidOperationException("Object header DML was not visible inside its transaction.");
                tx.Rollback();
            }
            Check(AtBefore(),"Object header rollback leaked its write.");
            var rolledBackJournal=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op",conn,tx);
                cmd.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=rollsBack.Intent.OperationId;
                return SqlInteger.RequireInt64(cmd.ExecuteScalar());
            },default).GetAwaiter().GetResult();
            Check(rolledBackJournal==0,"Object header rollback leaked a terminal journal row.");

            var cursor=Command.CaptureDialogAsync(cs,nonce,original.Id).GetAwaiter().GetResult().Cursor;
            var result=SqlWriteExecutor.Execute(cs,active.Intent,active);
            _=SqlWriteReceipt.RequireConfirmed(session,active.Intent,result);
            applied=true;
            Check(active.IsConfirmedCurrentAsync(cs,cursor,session,result).GetAwaiter().GetResult(),
                "Confirmed object header was not found in the same journal generation.");
            MustRefuse(()=>active.CreateInverse(peer,result,Guid.NewGuid()));
            Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,active.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
                "Owned object receipt was not recoverable.");
            var staleResult=SqlWriteExecutor.Execute(cs,stale.Intent,stale);
            Check(staleResult.State==SqlWriteExecutionState.Rejected &&
                staleResult.Conflict?.MatchesIntent(stale.Intent)==true,
                "Stale object original did not return an exact conflict.");
            var undo=active.CreateInverse(session,result,Guid.NewGuid());
            // A separate writer commits between receipt proof and card projection.
            // Both reads must still describe the same Snapshot; a new Snapshot
            // below must observe the superseded receipt instead.
            var undoResult=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var readCursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,cursor);
                Check(active.IsConfirmedCurrent(conn,tx,cursor,readCursor,session,result,ct),
                    "The visible object receipt was not current at the read boundary.");
                var undone=SqlWriteExecutor.Execute(cs,undo.Intent,undo);
                _=SqlWriteReceipt.RequireConfirmed(session,undo.Intent,undone);
                var card=GmcSmeta.Core.Domain.Workspace.ReadScopedObjectNavigation(conn,tx,
                    checked((int)original.Id),null,readCursor,ct,GmcSmeta.Core.Domain.NavigationMode.Kp);
                Check(card.Object.Name=="S1 owned object header" &&
                    active.IsConfirmedCurrent(conn,tx,cursor,readCursor,session,result,ct),
                    "A later committed writer changed the card inside the proven Snapshot.");
                return undone;
            },default).GetAwaiter().GetResult();
            _=SqlWriteReceipt.RequireConfirmed(session,undo.Intent,undoResult);
            Check(undo.IsConfirmedCurrentAsync(cs,cursor,session,undoResult).GetAwaiter().GetResult(),
                "Confirmed undo could not be verified against exact restored fields.");
            Check(!active.IsConfirmedCurrentAsync(cs,cursor,session,result).GetAwaiter().GetResult(),
                "Superseded object header receipt was shown as current.");
            applied=false;
            Check(AtBefore(),"Own undo failed to restore all six exact object fields.");

            // Capture name before a peer edits another header field. A rename
            // must not restore that peer's previous customer or require a rebase.
            var renameBasis=Command.CaptureRenameAsync(cs,nonce,original.Id,cursor).GetAwaiter().GetResult();
            var rename=Command.CreateRename(nonce,renameBasis,"S1 scoped rename",Guid.NewGuid(),session);
            var staleRename=Command.CreateRename(nonce,renameBasis,"S1 stale rename",Guid.NewGuid(),peer);
            var peerBasis=Command.CaptureAsync(cs,nonce,original.Id,original.Display.Form).GetAwaiter().GetResult();
            var peerHeader=Command.Create(nonce,peerBasis,original.Display with {Customer="S1 peer customer"},Guid.NewGuid(),peer,
                preserveUnchangedDisplay:true);
            var peerResult=SqlWriteExecutor.Execute(cs,peerHeader.Intent,peerHeader);
            _=SqlWriteReceipt.RequireConfirmed(peer,peerHeader.Intent,peerResult);
            var renameResult=SqlWriteExecutor.Execute(cs,rename.Intent,rename);
            _=SqlWriteReceipt.RequireConfirmed(session,rename.Intent,renameResult);
            Check(rename.IsConfirmedCurrentAsync(cs,renameBasis.Cursor,session,renameResult).GetAwaiter().GetResult(),
                "Name-only receipt did not survive an independent header edit.");
            var staleNameResult=SqlWriteExecutor.Execute(cs,staleRename.Intent,staleRename);
            Check(staleNameResult.State==SqlWriteExecutionState.Rejected &&
                staleNameResult.Conflict?.MatchesIntent(staleRename.Intent)==true,
                "Stale name-only command did not return an exact conflict.");
            var renameUndo=rename.CreateInverse(session,renameResult,Guid.NewGuid());
            var renameUndoResult=SqlWriteExecutor.Execute(cs,renameUndo.Intent,renameUndo);
            _=SqlWriteReceipt.RequireConfirmed(session,renameUndo.Intent,renameUndoResult);
            var renameRedo=renameUndo.CreateInverse(session,renameUndoResult,Guid.NewGuid());
            var renameRedoResult=SqlWriteExecutor.Execute(cs,renameRedo.Intent,renameRedo);
            _=SqlWriteReceipt.RequireConfirmed(session,renameRedo.Intent,renameRedoResult);
            Check(renameRedo.IsConfirmedCurrentAsync(cs,renameBasis.Cursor,session,renameRedoResult).GetAwaiter().GetResult(),
                "Redo did not restore the exact confirmed name.");
            var finalUndo=renameRedo.CreateInverse(session,renameRedoResult,Guid.NewGuid());
            _=SqlWriteReceipt.RequireConfirmed(session,finalUndo.Intent,SqlWriteExecutor.Execute(cs,finalUndo.Intent,finalUndo));
            var peerUndo=peerHeader.CreateInverse(peer,peerResult,Guid.NewGuid());
            _=SqlWriteReceipt.RequireConfirmed(peer,peerUndo.Intent,SqlWriteExecutor.Execute(cs,peerUndo.Intent,peerUndo));
            Check(AtBefore(),"Name-only write/undo did not preserve the peer's header evidence.");
        }
        finally
        {
            // No live DB; a failed test fixture is disposable, and no
            // additional write is attempted after an uncertain result.
            SetEnabled(false);
        }
        Check(!applied,"Own object mutation was not undone.");
        CheckEmptyMode();
        return "s1_schema32_object_header_disabled_owned_cas_rollback_own_undo";

        void CheckEmptyMode()
        {
            // The synthetic schema32 replay seeds empty legal-object probes
            // before installing the guards. Choose a still-empty object.
            var basis=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                using var pick=new SqlCommand("SELECT TOP(1) o.id FROM dbo.objects o WHERE o.archived=0 "+
                    "AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.object_id=o.id) "+
                    "AND NOT EXISTS(SELECT 1 FROM dbo.agreements a WHERE a.object_id=o.id) "+
                    "AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_empty_object_mode:' + CONVERT(nvarchar(32),o.id)) ORDER BY o.id",conn,tx);
                var id=checked((int)SqlInteger.RequireInt64(pick.ExecuteScalar()));
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
                var card=Workspace.ReadScopedObjectNavigation(conn,tx,id,null,cursor,ct,NavigationMode.Kp);
                Check(card.Object.EmptyModeOriginalKnown && card.Object.EmptyModeOriginal is null,
                    "Empty folder original must represent a missing key.");
                return (card.Object,Cursor:cursor);
            },default).GetAwaiter().GetResult();
            Command Move(Guid owner)=>Command.CreateEmptyMode(nonce,basis.Cursor,basis.Object,
                NavigationMode.Contracts,Guid.NewGuid(),owner);
            var active=Move(session);
            var stale=Move(peer);
            Check(SqlWriteProtocolAdmission.RequireFixtureNonce(Command.EmptyModeFixtureKind,active)==nonce,
                "Empty folder adapter not registered.");
            MustRefuse(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(Command.FixtureKind,active));
            var disabled=Move(session);
            Check(SqlWriteExecutor.Execute(cs,disabled.Intent,disabled).State==SqlWriteExecutionState.Rejected,
                "Empty folder adapter must be installed disabled.");
            SetEnabled(true,Command.EmptyModeFixtureKind);
            try
            {
                // The exact journal row alone does not prove that the metadata
                // survived the terminal INSERT. Inject a rollback-only fault on
                // the authorized synthetic fixture, then retry the same operation.
                var prepared=SqlWriteExecutor.Prepare(active.Intent,active);
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                    var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,active.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce);
                    Check(prior.State==SqlWriteJournalState.NotRecorded,"Empty mode fault requires a fresh operation.");
                    active.Validate(conn,tx,active.Intent);
                    using var trigger=new SqlCommand(FormattableString.Invariant($"""
                        CREATE TRIGGER dbo.s1_fixture_empty_mode_journal ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            DELETE FROM dbo.meta WHERE [key]=N'gmc_empty_object_mode:{basis.Object.Id}'
                                AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{active.Intent.OperationId:D}');
                        END;
                        """),conn,tx);
                    trigger.ExecuteNonQuery();
                    var refused=false;
                    try { _=active.ApplyAndRecordEmptyMode(conn,tx,active.Intent); }
                    catch(SqlWriteDependencyException ex) when(ex.Message=="Не подтверждён итоговый режим пустой папки.")
                    {
                        refused=SqlWriteReceiptStore.Lookup(conn,tx,active.Intent).State==SqlWriteJournalState.Recorded;
                    }
                    finally { tx.Rollback(); }
                    Check(refused,"Empty mode accepted a changed native key after the journal insert.");
                }
                // A journal trigger can change the audit without touching the
                // native key. The same terminal batch must reject that too.
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                    var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,active.Intent,
                        admitMissing:true,schema32FixtureNonce:nonce);
                    Check(prior.State==SqlWriteJournalState.NotRecorded,"Audit fault requires a fresh operation.");
                    active.Validate(conn,tx,active.Intent);
                    using var trigger=new SqlCommand(FormattableString.Invariant($"""
                        CREATE TRIGGER dbo.pilot_r4902_bad_mode_audit ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            UPDATE dbo.change_log SET details=details+N' '
                            WHERE id=(SELECT MAX(id) FROM dbo.change_log
                                WHERE object_id={basis.Object.Id} AND entity=N'object' AND action=N'empty_object_mode')
                                AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{active.Intent.OperationId:D}');
                        END;
                        """),conn,tx);
                    trigger.ExecuteNonQuery();
                    var refused=false;
                    try { _=active.ApplyAndRecordEmptyMode(conn,tx,active.Intent); }
                    catch(DBConcurrencyException e) when(e.Message=="Не подтверждена собственная запись аудита.")
                    {
                        refused=SqlWriteReceiptStore.Lookup(conn,tx,active.Intent).State==SqlWriteJournalState.Recorded;
                    }
                    finally { tx.Rollback(); }
                    Check(refused,"Terminal metadata proof accepted corrupted own audit.");
                }
                var applied=SqlWriteExecutor.Execute(cs,active.Intent,active);
                Check(!applied.AlreadyRecorded,"Faulted empty mode left a durable receipt.");
                _=SqlWriteReceipt.RequireConfirmed(session,active.Intent,applied);
                Check(active.IsConfirmedCurrentAsync(cs,basis.Cursor,session,applied).GetAwaiter().GetResult(),
                    "Empty folder receipt did not match the persisted value.");
                var rejected=SqlWriteExecutor.Execute(cs,stale.Intent,stale);
                Check(rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict?.MatchesIntent(stale.Intent)==true,
                    "Peer stale empty folder command overwrote a confirmed value.");
                var inverse=active.CreateInverse(session,applied,Guid.NewGuid());
                var restored=SqlWriteExecutor.Execute(cs,inverse.Intent,inverse);
                _=SqlWriteReceipt.RequireConfirmed(session,inverse.Intent,restored);
                Check(inverse.IsConfirmedCurrentAsync(cs,basis.Cursor,session,restored).GetAwaiter().GetResult(),
                    "Inverse did not restore the absence of the native key.");
                Check(!active.IsConfirmedCurrentAsync(cs,basis.Cursor,session,applied).GetAwaiter().GetResult(),
                    "Superseded empty folder receipt still appears current.");
                var replay=SqlWriteExecutor.Execute(cs,active.Intent,active);
                Check(replay.State==SqlWriteExecutionState.ConfirmedApplied && replay.AlreadyRecorded &&
                    !active.IsConfirmedCurrentAsync(cs,basis.Cursor,session,replay).GetAwaiter().GetResult(),
                    "Reconciliation replay changed a later inverse.");
            }
            finally { SetEnabled(false,Command.EmptyModeFixtureKind); }
        }

        void SetEnabled(bool value,string kind=Command.FixtureKind)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2 AND enabled<>@enabled",conn,tx);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=value;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
            Check(cmd.ExecuteNonQuery()==1,"Exact object header adapter manifest row was missing.");
            tx.Commit();
        }
    }

    private static void Check(bool success,string detail)
    {
        if(!success) throw new InvalidOperationException(detail);
    }
    private static void MustRefuse(Action action)
    {
        try { action(); }
        catch(ArgumentException) { return; }
        catch(InvalidOperationException) { return; }
        throw new InvalidOperationException("Fixture route unexpectedly admitted an ordinary/foreign request.");
    }
    private sealed class WrongAdapter:ISqlWriteAdapter
    {
        public string Kind=>Command.FixtureKind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)=>throw new NotSupportedException();
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>throw new NotSupportedException();
    }
}
