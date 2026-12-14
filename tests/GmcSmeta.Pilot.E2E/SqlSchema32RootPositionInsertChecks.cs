using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32RootPositionInsertChecks
{
    private const string Good="S1 R36 blank root success";
    private const string Poison="S1 R36 collateral audit";
    private const string Trigger="pilot_r36_root_audit_collateral";

    internal static void SeedBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        foreach(var name in new[]{Good,Poison})
        {
            using var seed=new SqlCommand("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(@name,N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@obj,N'kp',@name,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,N'Empty R36 system',0,N'',N'');
                """,conn,tx);
            seed.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=name;
            seed.ExecuteNonQuery();
        }

    }

    internal static string Run(string cs,string nonce,Guid owner,Guid peer)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        T Await<T>(Task<T> t)=>t.GetAwaiter().GetResult();
        var ids=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT c.name,c.id,s.id FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id
                WHERE c.name IN (@good,@poison);
                """,conn,tx);
            cmd.Parameters.Add("@good",SqlDbType.NVarChar,255).Value=Good;
            cmd.Parameters.Add("@poison",SqlDbType.NVarChar,255).Value=Poison;
            using var reader=cmd.ExecuteReader();
            var map=new Dictionary<string,(long Contract,long Section)>(StringComparer.Ordinal);
            while(reader.Read()) map.Add(reader.GetString(0),(SqlInteger.ReadInt64(reader,1),SqlInteger.ReadInt64(reader,2)));
            if(map.Count!=2 || reader.NextResult()) throw new InvalidOperationException("Missing separate R36 owned fixtures.");
            return map;
        },default));
        SqlRootPositionInsertCommand Command(string key,Guid session)
        {
            var id=ids[key];
            return SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,
                Await(SqlRootPositionInsertCommand.CaptureOwnedSchema32Async(cs,nonce,id.Contract,id.Section)),Guid.NewGuid(),session);
        }
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        SqlWriteExecutionResult Execute(SqlRootPositionInsertCommand c)=>SqlWriteExecutor.Execute(cs,c.Intent,c);
        Check(Execute(Command(Good,owner)).State==SqlWriteExecutionState.Rejected,"Disabled R36 route executed.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND protocol_version=2 AND enabled=0;
                """,conn,tx);
            enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlRootPositionInsertCommand.FixtureKind;
            Check(enable.ExecuteNonQuery()==1,"Exact disabled R36 registration missing.");
            tx.Commit();
        }
        var displayed=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct),default));
        var target=ids[Good];
        var basis=Await(SqlRootPositionInsertCommand.CaptureForDisplayedAsync(cs,nonce,target.Contract,target.Section,displayed));
        var good=SqlRootPositionInsertCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),owner);
        var stale=Command(Good,peer);
        Check(good.PrepareScope(good.Intent).ConflictsWith(stale.PrepareScope(stale.Intent)),"Root structural fence missing.");
        var committed=Execute(good);
        Check(SqlWriteReceipt.IsConfirmed(owner,good.Intent,committed) &&
            !SqlWriteReceipt.IsConfirmed(peer,good.Intent,committed) && Execute(good).AlreadyRecorded,"Root receipt/owner/replay failed.");
        var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,good.Intent);
        Check(SqlWriteReceipt.IsConfirmed(owner,good.Intent,recovered),"Committed root receipt not recoverable.");
        var id=Await(good.ResolveConfirmedNativeIdAsync(cs,owner,recovered,displayed));
        Check(id>0,"Durable root ID missing.");
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected &&
              SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
              "Peer empty-section original was not fenced.");
        var peerUndoAccepted=false;
        try { _=good.CreateUndo(peer,committed,Guid.NewGuid(),id); peerUndoAccepted=true; }
        catch(InvalidOperationException) { }
        Check(!peerUndoAccepted,"Peer obtained own root inverse.");
        var wrong=good.CreateUndo(owner,committed,Guid.NewGuid(),checked(id+1));
        var wrongResult=Execute(wrong);
        Check(wrongResult.State==SqlWriteExecutionState.Rejected && wrongResult.Receipt is null,
            "Undo accepted an unrelated root identity.");
        var undo=good.CreateUndo(owner,committed,Guid.NewGuid(),id);
        var removed=Execute(undo);
        Check(SqlWriteReceipt.IsConfirmed(owner,undo.Intent,removed) && Execute(undo).AlreadyRecorded &&
            Await(undo.ResolveConfirmedNativeIdAsync(cs,owner,removed,displayed))==id,
            "Own root removal/readback or replay failed.");
        var redo=undo.CreateRedo(owner,removed,Guid.NewGuid());
        var redone=Execute(redo);
        Check(SqlWriteReceipt.IsConfirmed(owner,redo.Intent,redone) && Execute(redo).AlreadyRecorded,
            "Own root redo failed.");
        var newId=Await(redo.ResolveConfirmedNativeIdAsync(cs,owner,redone,displayed));
        Check(newId>0 && newId!=id,"Redo reused the prior generated ID.");
        var retired=good.CreateUndo(owner,committed,Guid.NewGuid(),id);
        Check(Execute(retired).State==SqlWriteExecutionState.Rejected &&
              Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>redo.ReadCreatedId(conn,tx,ct),default))==newId,
              "Old inverse affected the regenerated own root.");
        var poisonId=ids[Poison];
        var poisonBaseline=Await(SqlRootPositionInsertCommand.CaptureOwnedSchema32Async(cs,nonce,poisonId.Contract,poisonId.Section));
        var poisoned=Command(Poison,owner);
        var prepared=SqlWriteExecutor.Prepare(poisoned.Intent,poisoned);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        {
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var journal=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(journal.State==SqlWriteJournalState.NotRecorded,"Fault test required a new exact insertion.");
            // Admit first; keep the injected protected-table trigger and all DML
            // inside a rollback-only transaction, never in the shared fixture.
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.[{Trigger}] ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE c SET transport_amount=19
                    FROM dbo.contracts c JOIN inserted i ON i.contract_id=c.id AND i.object_id=c.object_id
                    WHERE c.name=N'S1 R36 collateral audit' AND i.entity=N'position' AND i.action=N'create';
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=poisoned.Apply(conn,fault,poisoned.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="The root owner changed after insertion.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Post-audit collateral write escaped native verification.");
        }
        // Reuse the untouched poison section in a separate rollback-only
        // transaction: the duplicated witness is not a surviving live row.
        var duplicate=Command(Poison,owner);
        var duplicatePrepared=SqlWriteExecutor.Prepare(duplicate.Intent,duplicate);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var journal=SqlWritePreparation.Read(conn,fault,duplicatePrepared.ExecutionScope,duplicatePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(journal.State==SqlWriteJournalState.NotRecorded,"Marker test required a new exact insertion.");
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.[{Trigger}] ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.{Trigger}'))>1 RETURN;
                    INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                    SELECT i.ts,i.[user],i.entity,CONVERT(bigint,9000000000000),i.action,i.details,i.contract_id,i.object_id
                    FROM inserted i JOIN dbo.contracts c ON c.id=i.contract_id AND c.object_id=i.object_id
                    WHERE c.name=N'S1 R36 collateral audit' AND i.entity=N'position' AND i.action=N'create';
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=duplicate.Apply(conn,fault,duplicate.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Ambiguous root insertion ID.") { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Duplicate audit marker was hidden by the join to a native root.");
        }

        var after=Await(SqlRootPositionInsertCommand.CaptureOwnedSchema32Async(cs,nonce,poisonId.Contract,poisonId.Section));
        Check(after==poisonBaseline,"Poisoned header amount survived rollback.");
        var audit=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id=@id AND entity=N'position' AND action=N'create'",conn,tx);
            count.Parameters.Add("@id",SqlDbType.BigInt).Value=poisonId.Contract;
            return Convert.ToInt64(SqlReadCancellation.Scalar(count,ct));
        },default));
        Check(audit==0,"Poisoned insertion audit survived rollback.");
        return "s1_schema32_r36_owned_root_receipt_stale_replay_and_post_audit_rollback";
    }
}
