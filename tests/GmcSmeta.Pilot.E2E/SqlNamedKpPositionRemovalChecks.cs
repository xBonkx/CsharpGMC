using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>One protected native Del and its exact own inverse in the
/// isolated StageTrash runner. All business setup precedes guard installation.</summary>
internal static class SqlNamedKpPositionRemovalChecks
{
    internal const string WpfExportFlag="GMC_S01_NAMED_KP_DEL_BULK_WPF_EXPORT";
    internal sealed record SeedInfo(long Contract,long System,long Parent,long Child,long Sibling,long Peer,long? Second,
        long? OtherParent,long? OtherSibling,long? OtherSystem,long? SingleRoot,long? BulkRoot,long? BulkPeer);
    private sealed record NativeRow(long Id,long? Parent,int Order,Dictionary<string,SqlWriteValue> Cells);
    private static void Need(bool condition,string context)
    {
        if(condition)return;
        // The outer Pilot deliberately reports exception types only. These
        // fixed check labels contain no database values or credentials.
        Console.WriteLine("FAIL NAMED_KP_DEL: "+context);
        throw new InvalidOperationException("NAMED_KP_DEL: "+context);
    }

    private static T Phase<T>(string phase,Func<T> body)
    {
        try{return body();}
        catch(SqlException error)
        {
            Console.WriteLine($"FAIL NAMED_KP_DEL phase={phase} sql_number={error.Number} line={error.LineNumber}");
            throw;
        }
        catch(Exception error)
        {
            Console.WriteLine($"FAIL NAMED_KP_DEL phase={phase} error_type={error.GetType().Name}");
            throw;
        }
    }

    internal static SeedInfo Seed(SqlConnection conn,SqlTransaction tx,string nonce,long contract,long parent)=>
        Phase("seed",()=>SeedCore(conn,tx,nonce,contract,parent));

    private static SeedInfo SeedCore(SqlConnection conn,SqlTransaction tx,string nonce,long contract,long parent)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        // Borrow the fixture's reviewed ordinary object/header/section seed;
        // define only these independent direct families and one unrelated root.
        using var cmd=new SqlCommand("""
            DECLARE @system bigint=(SELECT p.system_id FROM dbo.positions p
              JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@parent AND s.contract_id=@doc
                AND p.parent_id IS NULL);
            DECLARE @child bigint=(SELECT p.id FROM dbo.positions p WHERE p.parent_id=@parent AND p.system_id=@system);
            UPDATE dbo.positions SET formulas=N'{"qty":"=5+5"}',area_manual=2.5
                WHERE id=@parent AND [order]=0 AND qty=10;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact named KP parent seed',1;
            -- StageTrash.Create seeds a component with qty=2, price=1,
            -- work_price=0. The reviewed local formula component requires
            -- zero native sale and NULL work_price instead.
            UPDATE dbo.positions SET qty=6,price=0,purchase_price=3.5,work_price=NULL,area_manual=1.25,
                formulas=N'{ "qty":"=2*3", "purchase_price":"=7/2" }',
                extra_json=N'{ "imported": true }',note=N'seed exact trailing space ',basis=N'S1-native'
              WHERE id=@child AND [order]=1 AND parent_id=@parent AND qty=2 AND price=1 AND work_price=0;
            IF @@ROWCOUNT<>1 THROW 51007,'Missing exact named KP child seed',1;
            INSERT dbo.positions(system_id,parent_id,name,qty,price,purchase_price,[order],formulas,area_manual,work_price)
                VALUES(@system,@parent,N'S1 retained sibling',1.5,0,2.25,2,N'{"qty":"=3/2"}',2.125,NULL);
            DECLARE @sibling bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @second bigint=NULL,@otherRoot bigint=NULL,@otherSibling bigint=NULL,@nextOrder int=3;
            DECLARE @dest bigint=@system;
            IF @twoSections=1
            BEGIN
                INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,stage_sys_src,heading,source_num)
                    VALUES(@doc,N'S1 second independent section',7,NULL,0,NULL,N'',N'');
                SET @dest=CONVERT(bigint,SCOPE_IDENTITY());
                -- Native non-contiguous order must roundtrip, not just displayed indices.
                SET @nextOrder=11;
            END;
            IF @twoRoots=1
            BEGIN
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],formulas,area_manual)
                    VALUES(@dest,N'S1 second retained root',10,10,4,@nextOrder,N'{"qty":"=5+5"}',2.75);
                SET @otherRoot=CONVERT(bigint,SCOPE_IDENTITY());
                SET @nextOrder+=1;
                INSERT dbo.positions(system_id,parent_id,name,qty,price,purchase_price,[order],formulas,area_manual,work_price)
                    VALUES(@dest,@otherRoot,N'S1 second retained sibling',1.5,0,2.25,@nextOrder,N'{"qty":"=3/2"}',2.875,NULL);
                SET @otherSibling=CONVERT(bigint,SCOPE_IDENTITY());
                SET @nextOrder+=1;
            END;
            IF @multi=1 OR @twoRoots=1
            BEGIN
                INSERT dbo.positions(system_id,parent_id,name,qty,price,purchase_price,[order],formulas,area_manual,work_price)
                    VALUES(@dest,COALESCE(@otherRoot,@parent),N'S1 second selected component',2.5,0,1.5,@nextOrder,
                        N'{ "qty":"=5/2" }',3.125,NULL);
                SET @second=CONVERT(bigint,SCOPE_IDENTITY());
                SET @nextOrder+=1;
            END;
            DECLARE @singleRootId bigint=NULL,@bulkRootId bigint=NULL,@bulkPeerId bigint=NULL;
            IF @singleRoot=1
            BEGIN
                INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,[order],formulas,
                    note,extra_json,area_manual,basis)
                    VALUES(@system,N'S1 independent root',N'm',5.5,30.125,7.25,4,8,N'{ "qty":"=11/2" }',
                        N'root exact trailing space ',N'{ "imported": true }',3.125,N'S1-root');
                SET @singleRootId=CONVERT(bigint,SCOPE_IDENTITY());
                SET @nextOrder=10;
                IF @bulkRoots=1
                BEGIN
                    INSERT dbo.positions(system_id,name,qty,price,[order],note)
                        VALUES(@system,N'S1 interleaved retained root',3,20,10,N'untouched between targets');
                    SET @bulkPeerId=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,[order],formulas,area_manual,note)
                        VALUES(@system,N'S1 second independent root',N'm',3.75,18.125,7.25,4,14,N'{"qty":"=15/4"}',
                            2.25,N'second exact trailing space ');
                    SET @bulkRootId=CONVERT(bigint,SCOPE_IDENTITY());
                    SET @nextOrder=18;
                END;
            END;
            INSERT dbo.positions(system_id,name,qty,price,[order],formulas,note)
                VALUES(@dest,N'S1 unrelated peer',4,20,@nextOrder,N'{"qty":"=3+1"}',N'untouched');
            SELECT @system AS system_id,@child AS child_id,@sibling AS sibling_id,
                CONVERT(bigint,SCOPE_IDENTITY()) AS peer_id,@second AS second_id,@otherRoot AS other_root,@otherSibling AS other_sibling,
                NULLIF(@dest,@system) AS other_system,@singleRootId AS single_root,@bulkRootId AS bulk_root,@bulkPeerId AS bulk_peer;
            """,conn,tx);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
        var siblings=Environment.GetEnvironmentVariable("GMC_S01_NAMED_KP_DEL_SIBLINGS")=="1";
        var twoRoots=Environment.GetEnvironmentVariable("GMC_S01_NAMED_KP_DEL_TWO_ROOTS")=="1";
        var twoSections=Environment.GetEnvironmentVariable("GMC_S01_NAMED_KP_DEL_TWO_SECTIONS")=="1";
        var singleRoot=Environment.GetEnvironmentVariable("GMC_S01_NAMED_KP_DEL_SINGLE_ROOT")=="1";
        var bulkRoots=Environment.GetEnvironmentVariable("GMC_S01_NAMED_KP_DEL_BULK_ROOTS")=="1";
        Need((siblings?1:0)+(twoRoots?1:0)+(twoSections?1:0)+(singleRoot?1:0)+(bulkRoots?1:0)<=1,"choose one native removal scenario");
        cmd.Parameters.Add("@singleRoot",SqlDbType.Bit).Value=singleRoot || bulkRoots;
        cmd.Parameters.Add("@bulkRoots",SqlDbType.Bit).Value=bulkRoots;
        cmd.Parameters.Add("@twoSections",SqlDbType.Bit).Value=twoSections;
        cmd.Parameters.Add("@multi",SqlDbType.Bit).Value=siblings;
        cmd.Parameters.Add("@twoRoots",SqlDbType.Bit).Value=twoRoots || twoSections;
        cmd.Parameters.Add("@parent",SqlDbType.BigInt).Value=parent;
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.FieldCount==11,"seed identity");
        var seeded=new SeedInfo(contract,SqlInteger.ReadInt64(r,0),parent,SqlInteger.ReadInt64(r,1),
            SqlInteger.ReadInt64(r,2),SqlInteger.ReadInt64(r,3),r.IsDBNull(4)?null:SqlInteger.ReadInt64(r,4),
            r.IsDBNull(5)?null:SqlInteger.ReadInt64(r,5),r.IsDBNull(6)?null:SqlInteger.ReadInt64(r,6),
            r.IsDBNull(7)?null:SqlInteger.ReadInt64(r,7),r.IsDBNull(8)?null:SqlInteger.ReadInt64(r,8),
            r.IsDBNull(9)?null:SqlInteger.ReadInt64(r,9),r.IsDBNull(10)?null:SqlInteger.ReadInt64(r,10));
        Need(seeded.Second.HasValue==(siblings || twoRoots || twoSections) && seeded.OtherParent.HasValue==(twoRoots || twoSections) &&
            seeded.OtherSibling.HasValue==(twoRoots || twoSections) && seeded.OtherSystem.HasValue==twoSections &&
            seeded.SingleRoot.HasValue==(singleRoot || bulkRoots) && seeded.BulkRoot.HasValue==bulkRoots &&
            seeded.BulkPeer.HasValue==bulkRoots,"exact opt-in seed shape");
        Need(!r.Read()&&!r.NextResult(),"ambiguous seed identity");
        return seeded;
    }

    internal static string Run(string cs,string nonce,Guid epoch,SeedInfo seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var session=Guid.NewGuid();
        long[] targets=seed is {SingleRoot:long first,BulkRoot:long next}?[first,next]:seed.SingleRoot is long solo?[solo]:seed.Second is long second?[seed.Child,second]:[seed.Child];
        long[] expectedMembers=seed is {Second:long child,OtherParent:long root,OtherSibling:long sibling}?
            [seed.Parent,seed.Child,seed.Sibling,root,sibling,child,seed.Peer]:
            seed is {SingleRoot:long a,BulkRoot:long b,BulkPeer:long kept}?[seed.Parent,seed.Child,seed.Sibling,a,kept,b,seed.Peer]:
            seed.SingleRoot is long leaf?[seed.Parent,seed.Child,seed.Sibling,leaf,seed.Peer]:
            seed.Second is long other?[seed.Parent,seed.Child,seed.Sibling,other,seed.Peer]:
            [seed.Parent,seed.Child,seed.Sibling,seed.Peer];
        T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(90)).GetAwaiter().GetResult();
        var phase="capture";
        T Read<T>(Func<SqlConnection,SqlTransaction,CancellationToken,T> read)=>
            Phase(phase,()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,read,default)));

        // Use the ordinary live SQL estimate reader plus its exact native
        // identity/financial graph, all from one actual Snapshot checkpoint.
        var basis=Read((conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
            Need(checkpoint.Cursor.ProtocolEpoch==epoch && !checkpoint.Cursor.IsPartial &&
                checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) &&
                (Environment.GetEnvironmentVariable(WpfExportFlag) is not {Length:>0} ||
                    checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)),"current enabled checkpoint and WPF financial reader kind");
            var financial=SqlFinancialGraphOriginal.Capture(conn,tx,seed.Contract,nonce,estimateCells:true,token:ct);
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,financial.Identity,ct,estimateCells:true);
            var document=EstimateReader.LoadSqlAsync(conn,checked((int)seed.Contract),ct,tx,
                includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
            var before=ReadNative(conn,tx,seed,ct);
            Need(financial.Identity is {Form:"kp",Kind:"kp",Locked:false,StageOf:null,AgreementId:null,
                BaseContractId:null,CompanyId:null} &&
                financial.Graph is {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false,HasOtherContract:false},
                "exact independent native named КП graph");
            Need(document.NativePositionOrders?.Count==expectedMembers.Length && document.Positions==expectedMembers.Length &&
                before.Select(r=>r.Id).SequenceEqual(expectedMembers),"exact displayed physical rows");
            var selectedRows=document.PositionsInOrder.Where(row=>targets.Contains(row.Id)).ToArray();
            Need(selectedRows.Select(row=>(long)row.Id).SequenceEqual(targets),"physical selection in displayed order");
            // A cross-section command cannot borrow its section order from a later SQL read.
            if(seed.OtherSystem is long dest)
            {
                var nested=document with {Rows=document.Rows.Select(row=>row.IsSystem && row.SystemId==dest?
                    row with {ParentSystemId=checked((int)seed.System)}:row).ToArray()};
                Need(SqlSectionOrderOriginal.FromDisplayed(identity.Owner,nested).Entries.Any(e=>e.Id==dest && e.ParentId==seed.System) &&
                    !SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets,nested) &&
                    !SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets) &&
                    !SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets,document with {NativeSectionOrders=null}),
                    "subsection or missing displayed section witness must disable cross-section command");
            }
            var selected=selectedRows[0];
            if(seed.OtherSystem is long otherSystem)
                Need(otherSystem!=seed.System && selectedRows.Length==2 && selectedRows[1].SystemId==otherSystem &&
                    before[3].Order==11 && before[6].Order==14,"independent second section with sparse native orders");
            if(seed.Second is long secondId)
                Need(selectedRows[1] is {IsSub:true,Qty:2.5m,AreaManual:3.125d} &&
                    selectedRows[1].Id==secondId && selectedRows[1].ParentPositionId==(seed.OtherParent??seed.Parent) &&
                    selectedRows[1].Formulas=="""{ "qty":"=5/2" }""" &&
                    before[2].Cells["formulas"].MatchesNative("""{"qty":"=3/2"}""") &&
                    before[2].Cells["area_manual"].MatchesNative(2.125d),"retained and second selected native sibling operands");
            if(seed.OtherParent is long secondRoot)
                Need(secondRoot!=seed.Parent && before[3].Parent is null && before[4].Parent==secondRoot &&
                    before[3].Cells["area_manual"].MatchesNative(2.75d) &&
                    before[4].Cells["area_manual"].MatchesNative(2.875d),"second surviving root and peer");
            if(seed.SingleRoot is long single)
            {
                Need(selected.Id==single && !selected.IsSub && selected.ParentPositionId is null &&
                    !identity.HasChildren(single) && !identity.HasChildren(seed.Peer) && selected.Qty==5.5m &&
                    selected.AreaManual==3.125d && before[3].Order==8 && before[^1].Order==(seed.BulkRoot.HasValue?18:10) &&
                    before[3].Cells["formulas"].MatchesNative("""{ "qty":"=11/2" }""") &&
                    before[3].Cells["note"].MatchesNative("root exact trailing space ") &&
                    before[3].Cells["extra_json"].MatchesNative("""{ "imported": true }""") &&
                    before[^1].Cells["note"].MatchesNative("untouched") &&
                    SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets,document) &&
                    !SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets,document with {NativeSectionOrders=null}),
                    "standalone root, exact displayed section, separate native peer");
                var plan=SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,financial.Graph.Cells,targets);
                var peers=seed.BulkPeer is long middle?new[]{middle,seed.Peer}:new[]{seed.Peer};
                Need(plan is not null && plan.Physical.SetEquals(targets) && plan.Retained.SequenceEqual(peers.Order()),
                    "retain every standalone peer, never include it in the removal vector");
                if(seed.BulkRoot is long bulk)
                    Need(selectedRows.Length==2 && selectedRows[1] is {IsSub:false,ParentPositionId:null,Qty:3.75m} &&
                        selectedRows[1].Id==bulk && before[5].Order==14 && before[4].Order==10 &&
                        before[4].Cells["note"].MatchesNative("untouched between targets") &&
                        before[5].Cells["formulas"].MatchesNative("""{"qty":"=15/4"}""") &&
                        before[5].Cells["note"].MatchesNative("second exact trailing space "),
                        "non-adjacent standalone selected roots separated by a retained peer");
            }
            else Need(selected.IsSub && selected.ParentPositionId==seed.Parent && selected.SystemId==seed.System &&
                selected.AreaManual==1.25d && selected.Qty==6m &&
                selected.Formulas=="""{ "qty":"=2*3", "purchase_price":"=7/2" }""" &&
                before[1].Cells["formulas"].MatchesNative(selected.Formulas) &&
                before[1].Cells["purchase_price"].MatchesNative(3.5d) &&
                before[1].Cells["extra_json"].MatchesNative("""{ "imported": true }""") &&
                before[1].Cells["note"].MatchesNative("seed exact trailing space ") &&
                SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,targets,document),
                "direct child with exact local formula and native area must be offered");
            return (checkpoint.Cursor,identity,financial,document,selectedRows,before);
        });

        // Export only the reviewed, still untouched named bulk fixture for
        // the WPF entry-point check. Never execute the SQL test and the live
        // gesture on the same fixture or manufacture a successful receipt.
        if(Environment.GetEnvironmentVariable(WpfExportFlag) is {Length:>0} manifestPath)
        {
            if(seed is not {SingleRoot:long exportedTarget,BulkRoot:long exportedSecond,BulkPeer:long exportedMiddle})
                throw new InvalidOperationException("NAMED_KP_DEL: WPF export requires named bulk roots only");
            var proof=Read((conn,tx,ct)=>
            {
                Need(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).IsSameCompletedCheckpoint(basis.Cursor),
                    "WPF export checkpoint drift");
                using var q=new SqlCommand("""
                    SELECT CONVERT(nvarchar(128),@@SERVERNAME),database_guid,
                        (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
                    FROM sys.database_recovery_status WHERE database_id=DB_ID();
                    """,conn,tx);
                using var cancel=SqlReadCancellation.Register(q,ct);
                using var r=SqlReadCancellation.ExecuteReader(q,ct);
                Need(r.Read() && !r.IsDBNull(1),"exact WPF fixture identity");
                var value=(Server:r.GetString(0),Guid:r.GetGuid(1),Journal:SqlInteger.ReadInt64(r,2));
                Need(value.Guid!=Guid.Empty && !r.Read() && !r.NextResult(),"unambiguous WPF fixture identity");
                return value;
            });
            var target=new SqlConnectionStringBuilder(cs);
            var manifest=new {
                Status="PASS",FixtureProfile="named-kp-bulk-del-wpf-v1",
                Instance=target.DataSource[@"(localdb)\".Length..],Database=target.InitialCatalog,
                Nonce=nonce,Epoch=epoch.ToString("N"),ServerIdentity=proof.Server,DatabaseGuid=proof.Guid,
                Checkpoint=basis.Cursor.Version,TrackingStart=basis.Cursor.TrackingStartVersion,
                JournalTable=basis.Cursor.JournalTableObjectId,JournalRows=proof.Journal,
                Document=seed.Contract,System=seed.System,Parent=seed.Parent,Child=seed.Child,Sibling=seed.Sibling,
                Target=exportedTarget,SecondTarget=exportedSecond,Peer=seed.Peer,MiddlePeer=exportedMiddle
            };
            RequireJournal();
            using(var file=new FileStream(Path.GetFullPath(manifestPath),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(file,manifest,new JsonSerializerOptions{WriteIndented=true});
                file.Flush(flushToDisk:true);
            }
            return "s1_named_kp_bulk_wpf_fixture_prepared_no_gesture_or_write";
        }
        if(seed.SingleRoot.HasValue)
        {
            var staleOrders=basis.document.NativeSectionOrders!.ToDictionary(k=>k.Key,k=>k.Value);
            staleOrders[checked((int)seed.System)]=7;
            var refusedStale=false;
            try{_=Await(SqlEstimateIdentityCommand.PreparePositionRemovalAsync(cs,basis.identity,basis.financial,
                basis.document with {NativeSectionOrders=staleOrders},basis.selectedRows,basis.Cursor,session));}
            catch(SqlWriteDependencyException){refusedStale=true;}
            Need(refusedStale,"stale displayed section order cannot be adopted during preparation");
            RequireJournal();
        }
        phase="prepare";
        var prepared=Phase(phase,()=>Await(SqlEstimateIdentityCommand.PreparePositionRemovalAsync(cs,basis.identity,basis.financial,
            basis.document,basis.selectedRows,basis.Cursor,session)));
        Need(prepared.Adapter is SqlEstimateIdentityCommand {IsPositionRemoval:true},"native Del writer");
        var command=(SqlEstimateIdentityCommand)prepared.Adapter;
        Need(prepared.Intent.Changes.Count==targets.Length && prepared.Intent.Changes.Select(c=>c.Target).ToHashSet()
            .SetEquals(targets.Select(id=>new SqlWriteTarget(SqlWriteEntity.Position,id,"position_deletion"))),
            "own only selected physical positions");

        // Exactly the common prepared executor. Never retry an unknown
        // COMMIT or construct an inverse from a missing/foreign receipt.
        phase="forward";
        var forward=Phase(phase,()=>SqlWriteExecutor.ExecutePrepared(cs,prepared));
        VerifyReceipt(prepared.Intent,forward,0);
        RequireJournal(prepared.Intent.OperationId);
        var expected=basis.before.Where(row=>!targets.Contains(row.Id)).ToArray();
        Need(CompareRows(expected,Read((conn,tx,ct)=>ReadNative(conn,tx,seed,ct)),compact:true),
            "Del did not preserve every surviving native cell and compact only their order");

        var refusedForeign=false;
        try{_=command.CreateInverse(Guid.NewGuid(),forward,Guid.NewGuid());}
        catch(InvalidOperationException){refusedForeign=true;}
        Need(refusedForeign,"foreign history owner must not create inverse");
        var undo=command.CreateInverse(session,forward,Guid.NewGuid());
        phase="inverse";
        var inverse=Phase(phase,()=>SqlWriteExecutor.Execute(cs,undo.Intent,undo));
        VerifyReceipt(undo.Intent,inverse,1);
        RequireJournal(prepared.Intent.OperationId,undo.Intent.OperationId);
        Need(CompareRows(basis.before,Read((conn,tx,ct)=>ReadNative(conn,tx,seed,ct)),compact:false),
            "Undo did not reproduce exact native identity, hierarchy, order and all raw cells");
        if(seed.SingleRoot.HasValue)
        {
            phase="foreign-retained-peer";
            var foreign=Guid.NewGuid();
            var foreignId=seed.BulkPeer??seed.Peer;
            var peer=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(seed.Contract,foreignId)],estimateScalarOnly:true).Single();
            const string text="independent foreign edit";
            var edit=SqlSchema32NoteCommand.Create(nonce,peer,Guid.NewGuid(),foreign,text);
            var edited=Phase(phase,()=>SqlWriteExecutor.Execute(cs,edit.Intent,edit));
            Need(SqlWriteReceipt.IsConfirmed(foreign,edit.Intent,edited) && !edited.AlreadyRecorded,"foreign peer edit");
            var expectedAfter=basis.before.Select(row=>row.Id!=foreignId?row:row with
                {Cells=new Dictionary<string,SqlWriteValue>(row.Cells){["note"]=SqlWriteValue.From(text)}}).ToArray();
            var redo=undo.CreateInverse(session,inverse,Guid.NewGuid());
            var refused=Phase("stale-redo",()=>SqlWriteExecutor.Execute(cs,redo.Intent,redo));
            Need(refused.State==SqlWriteExecutionState.Rejected && refused.Receipt is null &&
                CompareRows(expectedAfter,Read((conn,tx,ct)=>ReadNative(conn,tx,seed,ct)),compact:false),
                "foreign retained-peer change must survive and stale Redo must not remove the root");
            RequireJournal(prepared.Intent.OperationId,undo.Intent.OperationId);
            return seed.BulkRoot.HasValue?"s1_named_kp_bulk_standalone_roots_native_del_own_undo_foreign_peer_refused":
                "s1_named_kp_standalone_root_native_del_own_undo_foreign_peer_refused";
        }
        return seed.OtherSystem.HasValue?"s1_named_kp_two_sections_native_del_own_undo_exact_receipts":
            seed.OtherParent.HasValue?"s1_named_kp_two_retained_roots_native_del_own_undo_exact_receipts":
            seed.Second.HasValue?"s1_named_kp_direct_siblings_native_del_own_undo_exact_receipts":
            "s1_named_kp_direct_child_native_del_own_undo_exact_receipts";

        void RequireJournal(params Guid[] ids)
        {
            var recorded=Read((conn,tx,ct)=>
            {
                using var q=new SqlCommand("""
                    SELECT operation_id,outcome FROM dbo.gmc_write_operations
                    WHERE client_session_id=@session ORDER BY operation_id;
                    """,conn,tx);
                q.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
                using var registration=SqlReadCancellation.Register(q,ct);
                using var r=SqlReadCancellation.ExecuteReader(q,ct);
                var operations=new HashSet<Guid>();
                while(r.Read())
                    Need(r.GetByte(1)==1 && operations.Add(r.GetGuid(0)),"non-applied or duplicate own journal row");
                Need(!r.NextResult(),"ambiguous operation journal");
                return operations;
            });
            Need(recorded.SetEquals(ids),"expected exactly one durable receipt per Del/Undo");
        }

        void VerifyReceipt(SqlWriteIntent intent,SqlWriteExecutionResult result,byte state)
        {
            Need(SqlWriteReceipt.IsConfirmed(session,intent,result) && !result.AlreadyRecorded,
                $"own operation {intent.OperationId:N} did not confirm: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
            var length=SqlWriteGeneratedIds.PayloadBytes(targets.Length);
            var payload=receipt.GeneratedIdentity??throw new InvalidDataException("Missing protected removal receipt.");
            Need(receipt.Changes.Count==targets.Length && payload.Length==length+33 && payload[^1]==state &&
                SqlWriteGeneratedIds.Decode(payload[..length],intent,nonce,targets.Length).SequenceEqual(targets),
                "protected historical child ID/state");
            var durable=Read((conn,tx,ct)=>SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),length+33,ct));
            Need(durable is not null && durable.SequenceEqual(payload),"durable operation identity differs from own ACK");
        }
    }

    private static NativeRow[] ReadNative(SqlConnection conn,SqlTransaction tx,SeedInfo seed,CancellationToken token)
    {
        // The global PK predicate proves the target did not merely move to
        // another section. All native columns are compared including exact
        // nullable FLOATs, raw formulas, text/spacing and imported JSON.
        using var cmd=new SqlCommand("""
            SELECT p.* FROM dbo.positions p
            WHERE p.system_id IN (@system,@otherSystem) OR p.id IN(@parent,@child,@sibling,@peer,@second,@otherRoot,@otherSibling,@singleRoot,@bulkRoot,@bulkPeer)
            ORDER BY CASE WHEN p.system_id=@system THEN 0 ELSE 1 END,p.[order],p.id;
            SELECT s.id,s.[order],s.parent_id,s.stage_sys_src FROM dbo.systems s
            WHERE s.contract_id=@doc AND s.id IN (@system,@otherSystem) ORDER BY s.[order],s.id;
            """,conn,tx);
        foreach(var (name,value) in new[]{("@doc",seed.Contract),("@system",seed.System),("@otherSystem",seed.OtherSystem??seed.System),("@parent",seed.Parent),
            ("@child",seed.Child),("@sibling",seed.Sibling),("@peer",seed.Peer),("@second",seed.Second??seed.Child),
            ("@otherRoot",seed.OtherParent??seed.Parent),("@otherSibling",seed.OtherSibling??seed.Sibling),
            ("@singleRoot",seed.SingleRoot??seed.Peer),("@bulkRoot",seed.BulkRoot??seed.Peer),("@bulkPeer",seed.BulkPeer??seed.Peer)})
            cmd.Parameters.Add(name,SqlDbType.BigInt).Value=value;
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        var rows=new List<NativeRow>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            var cells=Enumerable.Range(0,r.FieldCount).ToDictionary(r.GetName,index=>
                SqlWriteValue.From(r.IsDBNull(index)?null:r.GetValue(index)));
            rows.Add(new(SqlInteger.RequireInt64(cells["id"].Value),
                cells["parent_id"].Value is null?null:SqlInteger.RequireInt64(cells["parent_id"].Value),
                SqlInteger.RequireInt32(cells["order"].Value),cells));
        }
        Need(r.NextResult() && r.Read() && SqlInteger.ReadInt64(r,0)==seed.System &&
            SqlInteger.ReadInt32(r,1)==0 && r.IsDBNull(2) && r.IsDBNull(3),"first native root section/order");
        if(seed.OtherSystem is long otherSystem)
            Need(r.Read() && SqlInteger.ReadInt64(r,0)==otherSystem && SqlInteger.ReadInt32(r,1)==7 &&
                r.IsDBNull(2) && r.IsDBNull(3),"second unchanged native root section/order");
        Need(!r.Read() && !r.NextResult(),"ambiguous native row read");
        return rows.ToArray();
    }

    private static bool CompareRows(NativeRow[] expected,NativeRow[] actual,bool compact)
    {
        if(expected.Length!=actual.Length)return false;
        var next=new Dictionary<long,int>();
        for(var i=0;i<expected.Length;i++)
        {
            var before=expected[i];var after=actual[i];
            long system=SqlInteger.RequireInt64(before.Cells["system_id"].Value);
            int index=next.GetValueOrDefault(system);
            next[system]=index+1;
            if(before.Id!=after.Id || before.Parent!=after.Parent || after.Order!=(compact?index:before.Order) ||
                before.Cells.Count!=after.Cells.Count || before.Cells.Any(entry=>!after.Cells.TryGetValue(entry.Key,out var value) ||
                    !(compact && entry.Key=="order") && !entry.Value.Equals(value)))return false;
        }
        return true;
    }
}
