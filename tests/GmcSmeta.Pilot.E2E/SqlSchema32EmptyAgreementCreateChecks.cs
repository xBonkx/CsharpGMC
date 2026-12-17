using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32EmptyAgreementCreateChecks
{
    private const string Good="S1 empty legal success";
    private const string Bad="S1 empty legal duplicate witness";
    private const string Mutated="S1 empty legal changed native row";

    internal static void SeedBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var seed=new SqlCommand("""
            INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
            SELECT n,N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N''
            FROM (VALUES(@good),(@bad),(@mutated)) v(n);
            """,conn,tx))
        {
            seed.Parameters.Add("@good",SqlDbType.NVarChar,255).Value=Good;
            seed.Parameters.Add("@bad",SqlDbType.NVarChar,255).Value=Bad;
            seed.Parameters.Add("@mutated",SqlDbType.NVarChar,255).Value=Mutated;
            Check(seed.ExecuteNonQuery()==3,"Agreement probe objects were not seeded.");
        }

    }

    internal static string Run(string cs,string nonce,Guid session,Guid peer)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var ids=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id,name FROM dbo.objects WHERE name IN (@good,@bad,@mutated)",conn,tx);
            cmd.Parameters.Add("@good",SqlDbType.NVarChar,255).Value=Good;
            cmd.Parameters.Add("@bad",SqlDbType.NVarChar,255).Value=Bad;
            cmd.Parameters.Add("@mutated",SqlDbType.NVarChar,255).Value=Mutated;
            using var r=cmd.ExecuteReader();
            var map=new Dictionary<string,long>(StringComparer.Ordinal);
            while(r.Read()) map.Add(r.GetString(1),SqlInteger.ReadInt64(r,0));
            return map;
        },default));
        SqlOwnedEmptyAgreementCreate Command(string key)
        {
            var id=ids[key];
            var snapshot=Await(SqlOwnedEmptyAgreementCreate.CaptureAsync(cs,nonce,id));
            var print=new SqlServerKsRequisites.Values(id,key,"Customer","","","","","","","","","","","");
            var desired=new SqlServerAgreements.Values(0,id,"A-R42","14.12.2026",null,"Exact agreement","","","","","",print);
            return new(nonce,snapshot,desired,Guid.NewGuid(),session);
        }
        var active=Command(Good);
        var disabledProbe=Command(Good);
        Check(SqlWriteExecutor.Execute(cs,disabledProbe.Intent,disabledProbe).State==SqlWriteExecutionState.Rejected,
            "Owned agreement adapter must be installed disabled.");
        SetEnabled(true);
        try
        {
            var bad=Command(Bad);
            RefuseInjected<InvalidDataException>(bad,"Неоднозначная квитанция нового договора.");
            Check(Count(ids[Bad],bad.Intent.OperationId)==(0L,0L,0L),
                "Rejected agreement leaked its row, marker or terminal journal.");

            var mutation=Command(Mutated);
            RefuseInjected<DBConcurrencyException>(mutation,"Записанные реквизиты или состав юридических договоров изменились.");
            Check(Count(ids[Mutated],mutation.Intent.OperationId)==(0L,0L,0L),
                "Rejected native mutation leaked its row, marker or terminal journal.");

            var result=SqlWriteExecutor.Execute(cs,active.Intent,active);
            var receipt=SqlWriteReceipt.RequireConfirmed(session,active.Intent,result);
            var id=Await(active.ReadConfirmedIdAsync(cs,session,result));
            var identity=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>(
                Installed:SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,ct),
                Payload:SqlWriteGeneratedIds.Read(conn,tx,active.Intent,count:1,ct)),default));
            Check(identity.Installed
                ? receipt.GeneratedIdentity is { } emitted && active.VerifyProtectedId(identity.Payload,emitted,id)==id
                : receipt.GeneratedIdentity is null && identity.Payload is null,
                "The installed generated ID slot must persist the exact agreement key.");
            Check(id>0,"Generated agreement ID was not recovered.");
            var card=Await(active.ReadConfirmedCardAsync(cs,session,result,displayed:null));
            Check(card.SelectedLegal is { } selected && selected.Id==id && selected.ObjectId==ids[Good] &&
                card.ScopedCursor is { IsPartial:false } cursor && cursor.ProtocolEpoch==active.Intent.ProtocolEpoch &&
                card.LegalCards.Count==1 && card.Documents.Count==0,
                "Same-snapshot proof must publish the exact created standalone agreement.");
            try
            {
                _=Await(active.ReadConfirmedIdAsync(cs,peer,result));
                throw new DataException("Another owner received the created agreement ID.");
            }
            catch(InvalidOperationException) { }
            var replay=SqlWriteExecutor.Execute(cs,active.Intent,active);
            Check(replay.State==SqlWriteExecutionState.ConfirmedApplied && replay.AlreadyRecorded &&
                Await(active.ReadConfirmedIdAsync(cs,session,replay))==id &&
                Count(ids[Good],active.Intent.OperationId)==(1L,1L,1L),
                "Replay duplicated the legal agreement or returned another ID.");
        }
        finally { SetEnabled(false); }
        return "s1_schema32_empty_legal_create_owned_id_replay_duplicate_witness_rollback";

        void RefuseInjected<T>(SqlOwnedEmptyAgreementCreate adapter,string reason) where T:Exception
        {
            var prepared=SqlWriteExecutor.Prepare(adapter.Intent,adapter);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Agreement fault probe needs a new exact operation.");
            // Inject only after normal admission. Roll back the trigger and all DML,
            // so another owned operation never sees an extra installed guard.
            using var poison=new SqlCommand("""
                CREATE TRIGGER dbo.pilot_r42_duplicate_legal_marker ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.pilot_r42_duplicate_legal_marker'))>1 RETURN;
                    INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                    SELECT i.ts,i.[user],i.entity,i.entity_id,i.action,i.details,i.contract_id,i.object_id
                    FROM inserted i JOIN dbo.objects o ON o.id=i.object_id
                    WHERE o.name=N'S1 empty legal duplicate witness' AND i.entity=N'agreement' AND i.action=N'create';
                    UPDATE a SET subject=N'Trigger changed native subject'
                    FROM dbo.agreements a JOIN inserted i ON i.entity_id=a.id AND i.object_id=a.object_id
                    JOIN dbo.objects o ON o.id=i.object_id
                    WHERE o.name=N'S1 empty legal changed native row' AND i.entity=N'agreement' AND i.action=N'create';
                END;
                """,conn,fault);
            poison.ExecuteNonQuery();
            var refused=false;
            try { _=adapter.ApplyAndRecord(conn,fault,adapter.Intent); }
            catch(T error) when(error.Message==reason)
            {
                Check(SqlWriteReceiptStore.Lookup(conn,fault,adapter.Intent).State==SqlWriteJournalState.Recorded,
                    "Expected the fault to be caught after the provisional journal insert.");
                refused=true;
            }
            finally { fault.Rollback(); }
            Check(refused,"Injected native agreement mutation was not rejected by the adapter.");
        }

        (long Agreements,long Audit,long Journal) Count(long objectId,Guid operation)=>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                using var cmd=new SqlCommand("""
                    SELECT (SELECT COUNT_BIG(*) FROM dbo.agreements WHERE object_id=@object),
                        (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE object_id=@object AND entity=N'agreement' AND action=N'create'),
                        (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation);
                    """,conn,tx);
                cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
                cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=operation;
                using var r=cmd.ExecuteReader();
                Check(r.Read(),"No agreement rollback proof.");
                return (r.GetInt64(0),r.GetInt64(1),r.GetInt64(2));
            },default));
        void SetEnabled(bool value)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE protocol_version=2 AND kind=@kind AND enabled<>@enabled",conn,tx);
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlOwnedEmptyAgreementCreate.FixtureKind;
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=value;
            Check(cmd.ExecuteNonQuery()==1,"Exact owned agreement adapter registration is missing.");
            tx.Commit();
        }
    }

    private static T Await<T>(Task<T> task)=>task.GetAwaiter().GetResult();
    private static void Check(bool success,string detail)
    {
        if(!success) throw new InvalidOperationException(detail);
    }
}
