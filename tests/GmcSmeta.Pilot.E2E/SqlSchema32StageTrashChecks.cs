using System.Data;
using System.Text.Json;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32StageTrashChecks
{
    internal const string Flag="GMC_S01_STAGE_TRASH_FIXTURE";
    private const string NamedDelOnlyFlag="GMC_S01_NAMED_KP_DEL_ONLY";
    internal sealed record Family(long Object,long Full,long? Agreement,long Source);
    internal sealed record Fixture(Family Forward,Family Backward,Family ChainFamily,long[] ChainStages,long ForgetA,long ForgetB,
        long ProtectedTrash,long RetainedMetalObject,SqlNamedKpPositionRemovalChecks.SeedInfo? NamedRemoval);
    private static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException("STAGE_TRASH: "+message);}
    private static T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();

    // All seed changes occur only in the nonce-owned, unpublished fixture
    // transaction before any writer is admitted. Production paths never DDL.
    internal static Fixture Seed(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var index=new SqlCommand(SqlRuntimeInstaller.LegalIndexDdl,conn,tx)) index.ExecuteNonQuery();
        // The small Pilot schema also omits four leading native incoming
        // ranges (systems.contract_id, act_lines.position_id and positions
        // parent/stage). Use the same reviewed admin preparation as runtime.
        SqlCatalogPurchaseIndexes.Ensure(conn,tx);
        SqlGeneratedSystemRanges.Ensure(conn,tx);
        SqlDocumentLifecycleRanges.Ensure(conn,tx);
        // PilotSchema intentionally has no legacy metal table. Object trash
        // does read its real incoming object link, so use the reviewed shape
        // in schema_reference.sql (native bigint IDs / nvarchar on SQL
        // Server) only in this owned fixture; no production reader fallback.
        using(var metalDdl=new SqlCommand("""
            IF OBJECT_ID(N'dbo.metal_entries',N'U') IS NULL
            CREATE TABLE dbo.metal_entries(
                id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
                category nvarchar(32) NOT NULL,material nvarchar(80) NOT NULL,kind nvarchar(24) NOT NULL,
                quantity bigint NOT NULL,pieces bigint NOT NULL,reservation bigint NOT NULL,
                lot_id bigint NULL REFERENCES dbo.metal_entries(id),
                supplier nvarchar(255) NOT NULL,invoice nvarchar(120) NOT NULL,
                source nvarchar(80) NOT NULL,destination nvarchar(80) NOT NULL,object_name nvarchar(255) NOT NULL,
                object_id bigint NULL REFERENCES dbo.objects(id) ON DELETE SET NULL,
                note nvarchar(max) NOT NULL,[user] nvarchar(64) NOT NULL,created_at datetime2 NOT NULL
            );
            """,conn,tx)) metalDdl.ExecuteNonQuery();
        Family Create(string title,bool legal)
        {
            using var seed=new SqlCommand("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,archived_on,works_start)
                VALUES(@title,N'customer',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'Монтаж',0,N'',NULL,N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY()),@agreement bigint=NULL,@company bigint=NULL;
                IF @legal=1 BEGIN
                    INSERT dbo.companies(name) VALUES(@title);
                    SET @company=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.agreements(object_id,company_id,number,subject)
                        VALUES(@obj,@company,@title,N'S1 exact restored stage family');
                    SET @agreement=CONVERT(bigint,SCOPE_IDENTITY());
                END;
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@obj,N'kp',@title,N'',N'',N'',22,10,0,N'',N'',0,SYSUTCDATETIME(),N'percent',10,N'',N'',0,N'kp',N'',0,N'',0,N'',@company,@agreement,N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,N'S1 source section',0,N'',N'');
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@sys,N'S1 native source',10,10,4,0);
                DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,parent_id,name,qty,price,work_price,[order])
                    VALUES(@sys,@root,N'S1 native component',2,1,0,1);
                SELECT @obj,@doc,@agreement,@root;
                """,conn,tx);
            seed.Parameters.Add("@title",SqlDbType.NVarChar,100).Value=title;
            seed.Parameters.Add("@legal",SqlDbType.Bit).Value=legal;
            using var r=seed.ExecuteReader();
            Check(r.Read(),"missing family seed");
            var result=new Family(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),SqlInteger.ReadInt64(r,3));
            Check(!r.Read()&&!r.NextResult(),"ambiguous family seed");
            return result;
        }
        var a=Create("S1 batch forward",true);
        var b=Create("S1 batch backward",true);
        var chainFamily=Create("S1 independent stage deletion chain",false);
        var chainStages=new List<long>();
        using(var setup=new SqlCommand("""
            UPDATE dbo.contracts SET smr_mode=N'sum',smr_amount=0,smr_percent=0,transport_amount=0
            WHERE id=@full;
            """,conn,tx))
        {
            setup.Parameters.Add("@full",SqlDbType.BigInt).Value=chainFamily.Full;
            Check(SqlDmlCount.Execute(setup)==1,"missing neutral full stage family");
        }
        // Independent, *unlinked* rows like the actual StageForget UI
        // witness, with ordinary nonzero native quantity. No manufactured
        // trash payload or deletion receipt; the guarded stage writer will
        // perform every deletion below.
        for(int number=1;number<=4;number++)
        {
            using var seed=new SqlCommand("""
                INSERT dbo.contracts(object_id,kind,name,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,company_id,smr_mode,smr_percent,note,stage_of,stage_no,
                    m2_mode,pnr_amount,locked,locked_by,stage_rest,form,kp_phase,ks_site_part,discount_percent,annex_number,transport_note)
                VALUES(@object,N'kp',N'S1 independent stage '+CONVERT(nvarchar(8),@number),N'',N'',22,0,0,
                    N'',N'',@number,SYSUTCDATETIME(),NULL,N'sum',0,N'',@full,@number,N'',0,0,N'',0,N'kp',N'',N'',0,N'',N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,stage_sys_src,heading,source_num)
                VALUES(@doc,N'S1 independent section',1,NULL,0,NULL,N'',N'');
                DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,parent_id,catalog_item_id,num,name,unit,qty,price,purchase_price,note,
                    extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,work_price,work_sell,work_cost)
                VALUES(@system,NULL,NULL,N'1',N'S1 independent row',N'шт',@number,10,NULL,N'',N'{}',NULL,1,0,N'{}',NULL,NULL,NULL,NULL,NULL);
                SELECT @doc;
                """,conn,tx);
            seed.Parameters.Add("@object",SqlDbType.BigInt).Value=chainFamily.Object;
            seed.Parameters.Add("@full",SqlDbType.BigInt).Value=chainFamily.Full;
            seed.Parameters.Add("@number",SqlDbType.Int).Value=number;
            chainStages.Add(SqlInteger.RequireInt64(seed.ExecuteScalar()));
        }
        // A separate opt-in within the nonce-owned StageTrash runner.
        // Leave the original stage-trash seed and enabled kinds unchanged
        // when this flag is absent.
        SqlNamedKpPositionRemovalChecks.SeedInfo? namedRemoval=null;
        if(Environment.GetEnvironmentVariable(NamedDelOnlyFlag)=="1")
        {
            var namedKp=Create("S1 isolated named КП direct child Del",false);
            namedRemoval=SqlNamedKpPositionRemovalChecks.Seed(conn,tx,nonce,namedKp.Full,namedKp.Source);
        }
        var forgetA=Create("S1 ordinary discard document",false);
        var forgetB=Create("S1 ordinary discard object",false);
        // Real KeepObject captures two independently owned KP roots, including
        // one populated native tree. No hand-authored positive JSON.
        using(var extra=new SqlCommand("""
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,annex_number)
            VALUES(@object,N'kp',N'S1 second independent root',N'',N'',N'',22,0,0,N'',N'',1,
                SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'kp',N'',0,N'',0,N'',N'');
            """,conn,tx))
        {
            extra.Parameters.Add("@object",SqlDbType.BigInt).Value=forgetB.Object;
            Check(SqlDmlCount.Execute(extra)==1,"missing second root");
        }
        SqlTrashStoreEnvelopeChecks.RequirePostInsertMetadata(conn,tx,nonce,forgetB.Object);
        var trashA=SqlServerTrash.KeepContract(conn,tx,forgetA.Full,expectedObjectId:forgetA.Object);
        var trashB=SqlServerTrash.KeepObject(conn,tx,forgetB.Object);
        foreach(var f in new[]{forgetA,forgetB})
        {
            using var remove=new SqlCommand("""
                DELETE p FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc;
                IF @@ROWCOUNT<>2 THROW 51007,'Missing exact retired fixture positions',1;
                DELETE dbo.systems WHERE contract_id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact retired fixture section',1;
                DELETE dbo.contracts WHERE id=@doc OR (@whole=1 AND object_id=@object);
                IF @@ROWCOUNT<>CASE WHEN @whole=1 THEN 2 ELSE 1 END THROW 51007,'Missing exact retired root',1;
                IF @whole=1 DELETE dbo.objects WHERE id=@object;
                """,conn,tx);
            remove.Parameters.Add("@doc",SqlDbType.BigInt).Value=f.Full;
            remove.Parameters.Add("@object",SqlDbType.BigInt).Value=f.Object;
            remove.Parameters.Add("@whole",SqlDbType.Bit).Value=f==forgetB;
            remove.ExecuteNonQuery();
        }
        // The standalone retired document does not own its live object.
        // An actual unrelated legacy metal row on that object must remain,
        // and a whole-object dump with the live link must be refused.
        using(var metal=new SqlCommand("""
            INSERT dbo.metal_entries(category,material,kind,quantity,pieces,reservation,supplier,invoice,source,destination,
                object_name,object_id,note,[user],created_at)
            VALUES(N'fixture',N'fixture',N'fixture',10,1,0,N'',N'',N'',N'',N'S1 ordinary discard document',@object,
                N'Keep exact live metal link',N'fixture',SYSUTCDATETIME());
            """,conn,tx))
        {
            metal.Parameters.Add("@object",SqlDbType.BigInt).Value=forgetA.Object;
            Check(SqlDmlCount.Execute(metal)==1,"missing live legacy link");
        }
        var linkedObjectRefused=false;
        try{_=SqlServerTrash.KeepObject(conn,tx,forgetA.Object);}
        catch(InvalidOperationException){linkedObjectRefused=true;}
        Check(linkedObjectRefused,"object snapshot ignored a live legacy metal link");
        using var rejected=new SqlCommand("""
            DECLARE @ids TABLE(id bigint);
            INSERT dbo.trash(kind,title,object_name,[rows],deleted_at,deleted_by,data) OUTPUT inserted.id INTO @ids
            VALUES(N'contract',N'Old protected fixture',N'Only test',0,SYSUTCDATETIME(),N'fixture',
                N'{"contracts":[{"id":900000004,"object_id":900000003,"kind":"kp","locked":false}],"acts":[{"id":1}]}');
            SELECT id FROM @ids;
            """,conn,tx);
        return new(a,b,chainFamily,chainStages.ToArray(),trashA,trashB,SqlInteger.RequireInt64(rejected.ExecuteScalar()),forgetA.Object,namedRemoval);
    }

    private static void AdmitDrift(SqlConnection conn,SqlTransaction tx,string nonce,Guid epoch,Guid peer,string kind,long owner)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var operation=Guid.NewGuid();
        var intent=new SqlWriteIntent(operation,peer,kind,
            [new(new(SqlWriteEntity.Contract,owner,"fixture_drift"),SqlWriteValue.From(null),SqlWriteValue.From(true))],protocolEpoch:epoch);
        SqlWriteScopeLocks.Acquire(conn,tx,new([
            new(SqlWriteScopeKey.ForOperation(operation),SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,owner,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)]));
        using var admission=new SqlCommand{Connection=conn,Transaction=tx};
        SqlWriteProtocolAdmission.AppendEnter(admission,intent,schema32FixtureNonce:nonce);
        admission.ExecuteNonQuery();
    }

    internal static string[] Run(string cs,string nonce,Guid epoch,Fixture fixture)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var results=new List<string>();var session=Guid.NewGuid();var peer=Guid.NewGuid();
        void Pass(string name){results.Add(name);Console.WriteLine("PASS "+name);}
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var kinds=fixture.NamedRemoval is null
                ? new[]{SqlStageCreationCommand.FixtureKind,SqlStageAllocationCommand.FixtureKind,
                    SqlStageTargetCommand.FixtureKind,SqlStageDeleteCommand.FixtureKind,SqlStageRestoreCommand.FixtureKind,
                    SqlTrashForgetCommand.FixtureKind}
                : new[]{SqlSchema32NoteCommand.CommandKind};
            // Unlike the native Del test's direct Snapshot capture, the
            // real WPF page reads its financial basis only while the normal
            // numeric kind is enabled. Install both reviewed fixture kinds
            // for the explicit, fresh WPF handoff; do not bypass admission.
            if(fixture.NamedRemoval is {BulkRoot:>0,BulkPeer:>0,SingleRoot:>0} &&
                Environment.GetEnvironmentVariable(SqlNamedKpPositionRemovalChecks.WpfExportFlag) is {Length:>0})
                kinds=[..kinds,SqlPurchasePriceKeyCommand.FixtureKind];
            foreach(var kind in kinds)
            {
                using var enable=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=@kind AND enabled=0 AND protocol_version=2;",conn,tx);
                enable.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
                Check(SqlDmlCount.Execute(enable)==1,"missing guarded kind "+kind);
            }
            tx.Commit();
        }
        if(fixture.NamedRemoval is { } namedRemoval)
        {
            Pass(SqlNamedKpPositionRemovalChecks.Run(cs,nonce,epoch,namedRemoval));
            return results.ToArray();
        }
        SqlWriteExecutionResult Execute(ISqlWriteAdapter adapter,SqlWriteIntent intent)=>SqlWriteExecutor.Execute(cs,intent,adapter);
        SqlWriteExecutionResult Applied(ISqlWriteAdapter adapter,SqlWriteIntent intent)
        {
            var result=Execute(adapter,intent);
            var confirmed=SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result);
            // The outer Pilot deliberately reports exception types only.
            // Retain safe executor classification, never conflict values,
            // SQL text, connection data or any second submission.
            if(!confirmed)
                Console.WriteLine($"FAIL STAGE_TRASH kind={intent.Kind} state={result.State} error_type={result.ErrorType} sql_number={result.SqlErrorNumber} recorded={result.AlreadyRecorded} conflict={result.Conflict is not null}");
            Check(confirmed,$"operation {intent.Kind} rejected: {result.ErrorType}/{result.SqlErrorNumber}");
            return result;
        }
        void Drift(long full,string kind,Action<SqlConnection,SqlTransaction> action)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            AdmitDrift(conn,tx,nonce,epoch,peer,kind,full);
            action(conn,tx);tx.Commit();
        }
        T Read<T>(Func<SqlConnection,SqlTransaction,CancellationToken,T> action)=>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,action,default));
        string[] Payloads(long[] ids)=>Read((conn,tx,ct)=>
        {
            var digests=new List<string>();
            foreach(var id in ids)
            {
                using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,id,token:ct,allowObject:true);
                digests.Add(record.Digest);
            }
            return digests.ToArray();
        });
        (IReadOnlyList<SqlServerTrash.TrashEntry> Entries,SqlWriteFeedCursor Cursor) Trash()=>
            Await(SqlServerTrash.ReadOwnedStageListAsync(cs,nonce,0,epoch,default,includeStandalone:true,displayed:null));
        long Number(long id)=>Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("SELECT stage_no FROM dbo.contracts WHERE id=@id;",conn,tx);
            q.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            return Convert.ToInt64(SqlReadCancellation.Scalar(q,ct));
        });
        string NativeStage(long id)=>Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("""
                SELECT c.name,c.stage_no,c.stage_of,c.company_id,c.agreement_id,c.smr_mode,c.smr_amount,c.transport_amount,c.pnr_amount,c.stage_sum,c.locked
                    FROM dbo.contracts c WHERE c.id=@id;
                SELECT s.name,s.stage_sys_src,s.[order],s.smr_amount,p.name,p.stage_src,CASE WHEN p.parent_id IS NULL THEN 1 ELSE 0 END,
                    ancestor.stage_src,p.qty,p.price,p.work_price,p.purchase_price,p.[order]
                    FROM dbo.systems s LEFT JOIN dbo.positions p ON p.system_id=s.id
                    LEFT JOIN dbo.positions ancestor ON ancestor.id=p.parent_id WHERE s.contract_id=@id
                    ORDER BY s.[order],s.id,p.[order],p.id;
                """,conn,tx);
            q.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            var rows=new List<object[]>();
            using var r=SqlReadCancellation.ExecuteReader(q,ct);
            do
            {
                while(r.Read())
                {
                    var fields=new object[r.FieldCount];r.GetValues(fields);
                    rows.Add(fields.Select(v=>v is DBNull?null!:v).ToArray());
                }
            }while(r.NextResult());
            Check(rows.Count>1,"missing native stage rows");
            return SqlActSignatureCommand.Digest(rows);
        });
        long JournalCount()=>Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(q,ct));
        });
        string ParentMoney(long full)=>Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("SELECT smr_mode,smr_amount,transport_amount,pnr_amount,smr_percent FROM dbo.contracts WHERE id=@id;",conn,tx);
            q.Parameters.Add("@id",SqlDbType.BigInt).Value=full;
            using var r=SqlReadCancellation.ExecuteReader(q,ct);
            Check(r.Read(),"missing parent");
            var values=new object[r.FieldCount];r.GetValues(values);
            return SqlActSignatureCommand.Digest(values.Select(v=>v is DBNull?null:v).ToArray());
        });
        long DeleteStage(long full,long stage)
        {
            var command=SqlStageDeleteCommand.CreateOwnedSchema32(nonce,
                Await(SqlStageDeleteCommand.CaptureOwnedSchema32Async(cs,nonce,full,stage)),Guid.NewGuid(),session);
            Applied(command,command.Intent);
            var (entries,_)=Trash();
            return entries.Single(e=>e.StageOf==full&&Read((conn,tx,ct)=>
            {
                using var r=SqlServerTrash.ReadStageRestoreRecord(conn,tx,e.Id,token:ct);
                return r.Document.RootElement.GetProperty("contracts")[0].GetProperty("id").GetInt64()==stage;
            })).Id;
        }
        void RunFamily(Family family,bool reverse,bool faults)
        {
            var createOrdinal=0;
            long Create(bool rest)
            {
                var ordinal=++createOrdinal;
                var phase="capture";
                try
                {
                    var command=SqlStageCreationCommand.CreateOwnedSchema32(nonce,
                        Await(SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,family.Full,rest)),Guid.NewGuid(),session);
                    phase="execute";
                    var result=Applied(command,command.Intent);
                    phase="confirmed_readback";
                    return Await(command.ReadConfirmedCreatedIdAsync(cs,session,result));
                }
                catch(Exception error)
                {
                    // Ordinal and direction describe only this synthetic
                    // scenario. No IDs, business values or exception text.
                    var number=error is SqlException sql?sql.Number:(int?)null;
                    Console.WriteLine($"FAIL STAGE_TRASH create_ordinal={ordinal} rest={rest} reverse={reverse} phase={phase} error_type={error.GetType().Name} sql_number={number}");
                    throw;
                }
            }
            void Allocate(long stage,decimal qty)
            {
                var command=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,
                    Await(SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,family.Full,stage,[family.Source])),
                    [new(stage,family.Source,qty,null)],Guid.NewGuid(),session);
                Applied(command,command.Intent);
            }
            var stageA=Create(false);Allocate(stageA,2m);
            var stageB=Create(false);Allocate(stageB,3m);
            var retained=Create(false);Allocate(retained,1m);
            var rest=Create(true);
            // Real protected target changes parent aggregation; calculated Rest
            // keeps its common percent projection after both restores.
            var target=SqlStageTargetCommand.CreateOwnedSchema32(nonce,
                Await(SqlStageTargetCommand.CaptureOwnedSchema32Async(cs,nonce,family.Full,retained)),100m,Guid.NewGuid(),session);
            Applied(target,target.Intent);
            var originals=new Dictionary<long,(long Number,string Fingerprint)>
            {
                [stageA]=(Number(stageA),NativeStage(stageA)),
                [stageB]=(Number(stageB),NativeStage(stageB))
            };
            var retainedBefore=NativeStage(retained);var restBefore=NativeStage(rest);var parentBefore=ParentMoney(family.Full);
            var trashA=DeleteStage(family.Full,stageA);var trashB=DeleteStage(family.Full,stageB);
            long[] trashIds=[trashA,trashB];
            var before=Payloads(trashIds);var retired=new HashSet<long>{stageA,stageB};
            var parentDeleted=ParentMoney(family.Full);var restDeleted=NativeStage(rest);var retainedDeleted=NativeStage(retained);
            bool UnchangedAfterRefusal()=>before.SequenceEqual(Payloads(trashIds))&&
                ParentMoney(family.Full)==parentDeleted&&NativeStage(rest)==restDeleted&&NativeStage(retained)==retainedDeleted;
            (SqlStageRestoreCommand Command,SqlStageRestoreCommand.BatchOriginal Basis) Capture(Guid owner)
            {
                var (entries,cursor)=Trash();
                var selection=entries.Where(e=>trashIds.Contains(e.Id)).OrderBy(e=>reverse?-e.Id:e.Id).ToArray();
                var basis=Await(SqlStageRestoreCommand.CaptureOwnedEntriesAsync(cs,nonce,selection,epoch,default,cursor));
                Check(basis.Members.Select(m=>m.Snapshot.TrashId).SequenceEqual(trashIds.Order())&&
                    basis.Members.Select(m=>m.Snapshot.OldId).ToHashSet().SetEquals(retired),"unstable exact old/trash order");
                return (SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,basis,Guid.NewGuid(),owner),basis);
            }
            if(faults)
            {
                var stale=Capture(session).Command;var ledger=SqlServerKsExplicitGroups.Key(family.Agreement!.Value);
                var ledgerValue=JsonSerializer.Serialize(new KsExplicitGroups(1,[new("1",[new(821000001,stageB)])]));
                void SetLedger(bool set)=>Drift(family.Full,SqlStageRestoreCommand.FixtureKind,(conn,tx)=>
                {
                    using var q=new SqlCommand(set?"INSERT dbo.meta([key],[value]) VALUES(@key,@value);":
                        "DELETE dbo.meta WHERE [key]=@key AND CONVERT(varbinary(max),[value])=CONVERT(varbinary(max),@value);",conn,tx);
                    q.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=ledger;
                    q.Parameters.Add("@value",SqlDbType.NVarChar,-1).Value=ledgerValue;
                    Check(SqlDmlCount.Execute(q)==1,"exact KS3 change");
                });
                SetLedger(true);
                try
                {
                    bool refused=false;
                    try{_=Capture(peer);}catch(SqlWriteDependencyException){refused=true;}
                    Check(refused&&Execute(stale,stale.Intent).State==SqlWriteExecutionState.Rejected&&
                        UnchangedAfterRefusal(),"KS3 second old root accepted");
                }
                finally{SetLedger(false);}
                var signed=Capture(session).Command;long act=0;
                Drift(family.Full,SqlStageRestoreCommand.FixtureKind,(conn,tx)=>
                {
                    using var q=new SqlCommand("""
                        INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                        VALUES(@doc,N'S1 protected',CONVERT(date,'20261226'),CONVERT(date,'20261201'),CONVERT(date,'20261226'),1);
                        SELECT CONVERT(bigint,SCOPE_IDENTITY());
                        """,conn,tx);
                    q.Parameters.Add("@doc",SqlDbType.BigInt).Value=retained;
                    act=SqlInteger.RequireInt64(q.ExecuteScalar());
                });
                try
                {
                    bool refused=false;
                    try{_=Capture(peer);}catch(SqlWriteDependencyException){refused=true;}
                    Check(refused&&Execute(signed,signed.Intent).State==SqlWriteExecutionState.Rejected&&
                        UnchangedAfterRefusal(),"foreign signed act accepted");
                }
                finally{Drift(family.Full,SqlStageRestoreCommand.FixtureKind,(conn,tx)=>
                {
                    using var q=new SqlCommand("DELETE dbo.acts WHERE id=@id AND contract_id=@doc AND signed=1;",conn,tx);
                    q.Parameters.Add("@id",SqlDbType.BigInt).Value=act;
                    q.Parameters.Add("@doc",SqlDbType.BigInt).Value=retained;
                    Check(SqlDmlCount.Execute(q)==1,"missing private signed fault");
                });}
                var (fault,basis)=Capture(peer);
                var journalBeforeFault=JournalCount();
                var firstNumber=basis.Members[0].Snapshot.Number;var secondNumber=basis.Members[1].Snapshot.Number;
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    try
                    {
                        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                        var prepared=SqlWriteExecutor.Prepare(fault.Intent,fault);
                        var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,fault.Intent,
                            admitMissing:true,schema32FixtureNonce:nonce);
                        Check(prior.State==SqlWriteJournalState.NotRecorded,"fresh batch fault intent missing");
                        using var trigger=new SqlCommand($"""
                            CREATE TRIGGER dbo.s1_stage_batch_second_fail ON dbo.contracts AFTER INSERT AS
                            BEGIN
                                SET NOCOUNT ON;
                                IF EXISTS(SELECT 1 FROM inserted WHERE stage_of={family.Full} AND stage_no={secondNumber})
                                BEGIN
                                    IF EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of={family.Full} AND stage_no={firstNumber})
                                        THROW 51007,'Exact second insert after first stage',1;
                                    THROW 51006,'First stage was not inserted',1;
                                END
                            END;
                            """,conn,tx);
                        trigger.ExecuteNonQuery();
                        bool rejected=false;
                        try{_=fault.ApplyAndRecord(conn,tx,fault.Intent);}catch(SqlException e)when(e.Number==51007){rejected=true;}
                        Check(rejected,"second native insert fault not reached");
                    }
                    finally{tx.Rollback();SqlWriteProtocolAdmission.Clear(conn);}
                }
                Check(UnchangedAfterRefusal()&&JournalCount()==journalBeforeFault&&
                    SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,fault.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
                    "both exact payloads or durable receipt lost after second insert fault");
                var absence=Read((conn,tx,ct)=>
                {
                    using var q=new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM dbo.contracts WHERE stage_of=@full AND stage_no IN(@first,@second);
                        SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'contract' AND action=N'restore' AND details LIKE @marker;
                        """,conn,tx);
                    q.Parameters.Add("@full",SqlDbType.BigInt).Value=family.Full;
                    q.Parameters.Add("@first",SqlDbType.Int).Value=firstNumber;
                    q.Parameters.Add("@second",SqlDbType.Int).Value=secondNumber;
                    q.Parameters.Add("@marker",SqlDbType.NVarChar,80).Value=$"% | S1:{fault.Intent.OperationId:N}:trash:%";
                    using var r=SqlReadCancellation.ExecuteReader(q,ct);
                    return r.Read()&&SqlInteger.ReadInt64(r,0)==0&&r.NextResult()&&r.Read()&&SqlInteger.ReadInt64(r,0)==0;
                });
                Check(absence,"durable members or audit survived rollback");
                Pass("s1_stage_batch_restore_exact_second_insert_rollback_and_signed_ledger_refusal");
            }
            var (command,selected)=Capture(session);
            var journalBefore=JournalCount();
            var ack=Applied(command,command.Intent);
            Check(JournalCount()==journalBefore+1,"restore must add one durable receipt, not one per member");
            var identities=Await(command.ReadConfirmedRestoredIdsAsync(cs,session,ack));
            Check(identities.Count==2&&ack.Receipt!.Changes.Count>=3,"complete receipt missing");
            var after=Await(SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,family.Full));
            var distribution=after.Rows.Single();
            foreach(var pair in selected.Members.Zip(identities))
            {
                var source=pair.First.Snapshot;var actual=pair.Second;
                Check(actual.ObjectId==family.Object&&!retired.Contains(actual.RootId)&&
                    Number(actual.RootId)==originals[source.OldId].Number&&NativeStage(actual.RootId)==originals[source.OldId].Fingerprint,
                    "old/trash/new mapping or native attached rows changed");
                var index=Array.FindIndex(after.Stages.ToArray(),stage=>stage.Id==actual.RootId);
                Check(index>=0&&distribution.PerStage[index]==(source.OldId==stageA?2m:3m),"wrong stage allocation");
                var nativeAudit=Read((conn,tx,ct)=>
                {
                    using var q=new SqlCommand("""
                        SELECT COUNT_BIG(*) FROM dbo.change_log WHERE id=@audit AND entity=N'contract' AND action=N'restore'
                        AND entity_id=@root AND contract_id=@root AND object_id=@object
                        AND DATALENGTH(details)=DATALENGTH(@details) AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@details);
                        """,conn,tx);
                    q.Parameters.Add("@audit",SqlDbType.BigInt).Value=actual.AuditId;
                    q.Parameters.Add("@root",SqlDbType.BigInt).Value=actual.RootId;
                    q.Parameters.Add("@object",SqlDbType.BigInt).Value=family.Object;
                    q.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=SqlStandaloneTrashRestoreCommand.AuditPrefix(pair.First.Title,command.Intent.OperationId,source.TrashId)+
                        FormattableString.Invariant($":root:{actual.RootId}:owner:{actual.ObjectId}");
                    return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(q,ct));
                });
                Check(nativeAudit==1,"wrong generated audit");
            }
            Check(distribution.Rest==4m&&NativeStage(retained)==retainedBefore&&NativeStage(rest)==restBefore&&
                ParentMoney(family.Full)==parentBefore&&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,command.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
                "parent, retained stage, computed Rest or exact receipt differs");
            Check(!Trash().Entries.Any(e=>trashIds.Contains(e.Id)),"restored trash remains");
            Pass(reverse?"s1_stage_batch_restore_reverse_order_native_identity_and_rest":"s1_stage_batch_restore_forward_order_native_identity_and_rest");
        }
        RunFamily(fixture.Forward,false,true);
        RunFamily(fixture.Backward,true,false);
        // A genuine old-stage chain with a retained independent member.
        // Each source receipt is generated by the normal scoped stage delete.
        var chainFull=fixture.ChainFamily.Full;
        var keep=fixture.ChainStages[3];
        var retainedBeforeChain=NativeStage(keep);var parentBeforeChain=NativeStage(chainFull);
        var chainIds=fixture.ChainStages.Take(3).Select(id=>DeleteStage(chainFull,id)).ToArray();
        Check(NativeStage(keep)==retainedBeforeChain&&NativeStage(chainFull)==parentBeforeChain,"stage deletion changed unrelated native family");
        var chainPayloads=Payloads(chainIds);
        (SqlTrashForgetCommand Command,IReadOnlyList<SqlTrashForgetCommand.Original> Original) Chain(Guid owner,long[] ids)
        {
            var (entries,cursor)=Trash();
            var shown=ids.Select(id=>entries.Single(e=>e.Id==id)).ToArray();
            var source=Await(SqlTrashForgetCommand.CaptureOwnedEntriesAsync(cs,nonce,shown,epoch,default,cursor));
            return (SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,source,Guid.NewGuid(),owner),source);
        }
        bool gap=false;
        try{_=Chain(peer,[chainIds[0],chainIds[2]]);}catch(SqlWriteDependencyException){gap=true;}
        Check(gap&&chainPayloads.SequenceEqual(Payloads(chainIds)),"missing middle deletion receipt accepted");
        var staleChain=Chain(session,chainIds).Command;
        Drift(chainFull,SqlTrashForgetCommand.FixtureKind,(conn,tx)=>
        {
            using var q=new SqlCommand("UPDATE dbo.contracts SET name=name+N' peer' WHERE id=@keep AND stage_of=@full;",conn,tx);
            q.Parameters.Add("@keep",SqlDbType.BigInt).Value=keep;
            q.Parameters.Add("@full",SqlDbType.BigInt).Value=chainFull;
            Check(SqlDmlCount.Execute(q)==1,"missing retained peer change");
        });
        var retainedPeer=NativeStage(keep);
        Check(Execute(staleChain,staleChain.Intent).State==SqlWriteExecutionState.Rejected&&
            chainPayloads.SequenceEqual(Payloads(chainIds))&&NativeStage(keep)==retainedPeer&&NativeStage(chainFull)==parentBeforeChain&&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleChain.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "stale retained family or chain lost snapshots");
        var late=Chain(peer,chainIds).Command;
        var journalBeforeChainFault=JournalCount();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var prepared=SqlWriteExecutor.Prepare(late.Intent,late);
                var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,late.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(prior.State==SqlWriteJournalState.NotRecorded,"fresh chain fault admission missing");
                using var trigger=new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_stage_chain_second_fail ON dbo.trash AFTER DELETE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM deleted WHERE id={chainIds[1]})
                        BEGIN
                            IF NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id={chainIds[0]})
                                THROW 51007,'Exact second chain deletion after first',1;
                            THROW 51006,'First chain snapshot was not removed',1;
                        END
                    END;
                    """,conn,tx);
                trigger.ExecuteNonQuery();
                bool rejected=false;
                try{_=late.Apply(conn,tx,late.Intent);}catch(SqlException e)when(e.Number==51007){rejected=true;}
                Check(rejected,"second native chain delete fault not reached");
            }
            finally{tx.Rollback();SqlWriteProtocolAdmission.Clear(conn);}
        }
        var auditAfterFault=Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'trash' AND action=N'forget' AND details LIKE @marker;",conn,tx);
            q.Parameters.Add("@marker",SqlDbType.NVarChar,100).Value=$"S1:{late.Intent.OperationId:N}:trash:%";
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(q,ct));
        });
        Check(auditAfterFault==0&&journalBeforeChainFault==JournalCount()&&chainPayloads.SequenceEqual(Payloads(chainIds))&&
            NativeStage(keep)==retainedPeer&&NativeStage(chainFull)==parentBeforeChain&&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,late.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "second chain delete left a partial audit/receipt or changed live rows");
        var (chain,chainOriginal)=Chain(peer,chainIds.Reverse().ToArray());
        var proofKeys=chainOriginal.Select(o=>o.Stage!).ToArray();
        Check(proofKeys.Select(k=>k.Stage.Snapshot.OldId).SequenceEqual(fixture.ChainStages.Take(3))&&
            proofKeys.Select(k=>k.Stage.Snapshot.TrashId).SequenceEqual(chainIds)&&
            proofKeys.Select(k=>k.DeleteOperation).Distinct().Count()==3&&
            proofKeys.All(k=>k.DeleteAuditId is >0)&&proofKeys.Select(k=>k.DeleteAuditId).Distinct().Count()==3,
            "exact native deletion chain keys missing");
        var beforeChainJournal=JournalCount();
        var chainAck=Applied(chain,chain.Intent);
        var chainValues=Read((conn,tx,ct)=>chain.ReadReceiptValues(conn,tx,ct));
        Check(JournalCount()==beforeChainJournal+1&&chainValues.Count==3&&chainAck.Receipt!.Changes.Count==3&&
            chainAck.Receipt.Changes.All(c=>SqlTrashForgetCommand.IsTrashOnlyTarget(c.Target)&&chainValues.TryGetValue(c.Target,out var value)&&value.Equals(c.After))&&
            !Trash().Entries.Any(e=>chainIds.Contains(e.Id))&&NativeStage(keep)==retainedPeer&&NativeStage(chainFull)==parentBeforeChain&&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,chain.Intent).State==SqlWriteExecutionState.ConfirmedApplied,
            "chain forget must change only all reviewed old snapshots and write one receipt");
        Pass("s1_stage_forget_native_receipt_chain_gap_stale_and_second_delete_rollback");
        // Independent old snapshots use the same atomic Forget command. A
        // protected companion is rejected at capture; native stale second
        // after successful capture rolls back the first exact snapshot.
        long[] discardIds=[fixture.ForgetA,fixture.ForgetB];
        SqlTrashForgetCommand Forget(Guid owner,long[] ids)
        {
            var (entries,cursor)=Trash();
            var selected=entries.Where(e=>ids.Contains(e.Id)).ToArray();
            return SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,
                Await(SqlTrashForgetCommand.CaptureOwnedEntriesAsync(cs,nonce,selected,epoch,default,cursor)),Guid.NewGuid(),owner);
        }
        bool protectedRefused=false;
        try{_=Forget(peer,[fixture.ForgetA,fixture.ProtectedTrash]);}catch(InvalidOperationException){protectedRefused=true;}
        Check(protectedRefused,"protected snapshot joined batch");
        var staleDiscard=Forget(session,discardIds);
        Drift(fixture.Forward.Full,SqlTrashForgetCommand.FixtureKind,(conn,tx)=>
        {
            using var q=new SqlCommand("UPDATE dbo.trash SET title=title+N' peer' WHERE id=@id;",conn,tx);
            q.Parameters.Add("@id",SqlDbType.BigInt).Value=fixture.ForgetB;
            Check(SqlDmlCount.Execute(q)==1,"missing stale second discard");
        });
        var beforeDiscard=Payloads(discardIds);
        Check(Execute(staleDiscard,staleDiscard.Intent).State==SqlWriteExecutionState.Rejected&&
            beforeDiscard.SequenceEqual(Payloads(discardIds))&&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,staleDiscard.Intent).State==SqlWriteExecutionState.ConfirmedFenced,
            "discard lost first snapshot when second changed");
        var discard=Forget(peer,discardIds);var discardAck=Applied(discard,discard.Intent);
        var values=Read((conn,tx,ct)=>discard.ReadReceiptValues(conn,tx,ct));
        Check(values.Count==2&&discardAck.Receipt!.Changes.Count==2&&
            discardAck.Receipt.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.After))&&
            !Trash().Entries.Any(e=>discardIds.Contains(e.Id))&&Trash().Entries.Any(e=>e.Id==fixture.ProtectedTrash),
            "discard did not preserve protected snapshot or complete receipt");
        var retainedMetal=Read((conn,tx,ct)=>
        {
            using var q=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.metal_entries m JOIN dbo.objects o ON o.id=m.object_id
                WHERE m.object_id=@object AND m.quantity=10 AND m.pieces=1 AND m.reservation=0
                AND m.note=N'Keep exact live metal link' AND o.archived=0;
                """,conn,tx);
            q.Parameters.Add("@object",SqlDbType.BigInt).Value=fixture.RetainedMetalObject;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(q,ct));
        });
        Check(retainedMetal==1,"discard modified unrelated live metal link or object");
        Pass("s1_trash_forget_atomic_batch_positive_and_second_rollback");
        return results.ToArray();
    }
}
