using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Witness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.App.Checks;

// Read-only evidence on exactly one separately reviewed test copy. No WPF
// gesture, command preparation, writer, receipt, inverse or lane admission.
internal static class RuntimeLinkedRestCopyWitnessChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_LinkedRestWitnessNight_20261227";
    private static readonly Guid DatabaseGuid=new("41a5d615-2fcf-4e91-b4dd-6159fa1e1d82");
    private const string Deployment="927a4cac751d45dd859bed9d044575bc";
    private static readonly Guid Epoch=new("8e3008b8-e65e-4fb7-8441-e86463aac350");
    private const string GlobalDatabase="GmcSmetaPilot_Test_Dot_LinkedRestGlobalNight_20261227";
    private static readonly Guid GlobalGuid=new("e378145b-c8df-49e8-b3e8-fcfcd254ed65");
    private const string GlobalDeployment="53596870c1634279b12164963944179a";
    private static readonly Guid GlobalEpoch=new("befa34c3-a943-496a-be02-9205fd7f5171");
    private static readonly long[] Roots=[4496,4489];
    private const long Document=13;
    private static void Need(bool condition,string phase)
    {
        if(!condition)throw new InvalidOperationException("Linked rest-copy witness refused: "+phase);
    }
    private static long Journal(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        return (long)cmd.ExecuteScalar()!;
    }
    private static long Roundtrips(SqlConnection conn)=>Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static void Exact(Witness witness,SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,
        long root,long copy,long system,long copySystem,double quantity,double price)
    {
        Need(witness.IsFor(basis,floor,root)&&witness.Root==root&&witness.Copy==copy&&witness.RestStage==17&&
            witness.FixedStage==14&&witness.FixedSum==9670296.05,"exact_rest_fixed_identity");
        var native=witness.NativeValues;
        Need(native[P(root,"system_id")].MatchesNative(system)&&native[P(copy,"system_id")].MatchesNative(copySystem)&&
            native[P(root,"stage_src")].MatchesNative(null)&&native[P(copy,"stage_src")].MatchesNative(root)&&
            native[P(root,"qty")].MatchesNative(quantity)&&native[P(copy,"qty")].MatchesNative(quantity)&&
            native[P(root,"price")].MatchesNative(price)&&native[P(copy,"price")].MatchesNative(price)&&
            native[P(root,"area_manual")].MatchesNative(null)&&native[P(copy,"area_manual")].MatchesNative(null)&&
            native.ContainsKey(P(root,"extra_json"))&&native.ContainsKey(P(copy,"extra_json")),"exact_native_pair");
        Console.WriteLine($"LINKED_REST_NATIVE root={root} copy={copy} system={system} copy_system={copySystem} qty={quantity:R} price={price:R} native_values={native.Count} rest_stage=17 fixed_stage=14 fixed_sum={witness.FixedSum:R}");
    }
    internal static int Run()
    {
        try
        {
            string Env(string n)=>Environment.GetEnvironmentVariable(n)??throw new InvalidOperationException("Missing "+n);
            string? mode=Environment.GetEnvironmentVariable("GMC_LINKED_REST_GLOBAL");Need(mode is null or "" or "YES","exact_variant");
            bool global=mode=="YES";
            string database=global?GlobalDatabase:Database, deployment=global?GlobalDeployment:Deployment;
            Guid guid=global?GlobalGuid:DatabaseGuid, epoch=global?GlobalEpoch:Epoch;
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==guid&&
                Env("GMC_COST_DEPLOYMENT")==deployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==epoch&&Env("GMC_COST_DOCUMENT")=="13","explicit_target");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");var builder=new SqlConnectionStringBuilder(cs);
            Need(builder.InitialCatalog==database,"catalog");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest),"exact_owner");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
            conn.StatisticsEnabled=true;
            SqlFinancialGraphOriginal basis;SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint;Witness[] retained;
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                Need(Journal(conn,tx)==0,"pristine_journal");
                checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
                Need(checkpoint.Cursor.ProtocolEpoch==epoch&&checkpoint.IsLinkedReadIn(tx),"exact_checkpoint_seal");
                basis=SqlFinancialGraphOriginal.Capture(conn,tx,Document,lease.Nonce,estimateCells:true,sealLinkedRead:true);
                Need(basis.Identity.ContractId==Document&&basis.Identity.CompanyId==2&&basis.Identity.ProtocolEpoch==epoch&&
                    basis.Graph.HasCompleteNativeSnapshot&&basis.Graph.HasLinkedWarmTerms&&basis.Graph.IsLinkedReadIn(tx)&&basis.IsLinkedReadIn(tx),"native_graph_seal");
                var floor=checkpoint.Cursor;
                var equalCursor=new SqlWriteFeedCursor(floor.ProtocolEpoch,floor.Version,floor.TrackingStartVersion,floor.JournalTableObjectId);
                Need(equalCursor.IsSameCompletedCheckpoint(floor),"equal_cursor_control");
                var current=basis.Graph.Cells[P(Roots[0],"qty")];
                var projected=basis.Graph.ProjectCell(new(P(Roots[0],"qty"),current,current));
                Need(projected.Cells[P(Roots[0],"qty")].Equals(current)&&projected.Cells.Count==basis.Graph.Cells.Count&&
                    !projected.HasCompleteNativeSnapshot&&!projected.IsLinkedReadIn(tx),"equal_projected_control");
                conn.ResetStatistics();
                Need(Witness.Capture(conn,tx,basis with {},checkpoint,Roots,default) is null&&
                    Witness.Capture(conn,tx,basis with {Graph=projected},checkpoint,Roots,default) is null&&
                    Witness.Capture(conn,tx,basis,new(floor,checkpoint.EnabledKinds,false,false),Roots,default) is null&&
                    Witness.Capture(conn,tx,basis,checkpoint with {},Roots,default) is null&&
                    Witness.Capture(conn,tx,basis,checkpoint with {Cursor=equalCursor},Roots,default) is null,"unsealed_equal_rejected");
                var refusals=Roundtrips(conn);Need(refusals==0,"refused_before_auxiliary_sql");
                conn.ResetStatistics();var watch=Stopwatch.StartNew();
                var proof=Witness.Capture(conn,tx,basis,checkpoint,Roots,default);watch.Stop();
                var trips=Roundtrips(conn);
                Need(proof is {Length:2}&&trips==1,"one_native_four_row_batch");
                Exact(proof![0],basis,floor,4496,7852,591,831,1,1325);
                Exact(proof[1],basis,floor,4489,7849,590,830,2,533);retained=proof;
                Console.WriteLine($"LINKED_REST_SEAL owner={Document} epoch={epoch:D} checkpoint={floor.Version} graph_cells={basis.Graph.Cells.Count} native_batch_roundtrips={trips} refused_before_sql={refusals} auxiliary_elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} roots={proof.Length} native_rows=4 global_incoming=1/0 children=0 references=0 named_indexes=8 metadata_same_packet=true");
                tx.Commit();
            }
            // Old graph/checkpoint are still equal as values, but once their
            // physical Snapshot retires they cannot be loaned to a new one.
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                conn.ResetStatistics();
                Need(!basis.IsLinkedReadIn(tx)&&!checkpoint.IsLinkedReadIn(tx)&&Witness.Capture(conn,tx,basis,checkpoint,Roots,default) is null,
                    "retired_snapshot_refused");
                Need(Roundtrips(conn)==0,"retired_refused_before_sql");
                Need(Journal(conn,tx)==0,"no_journal_effect");tx.Commit();
            }
            if(global)
            {
                // No DML. Hold A's current native shared ranges through a
                // second physical ReadCommitted connection's independent proof.
                using var first=conn.BeginTransaction(IsolationLevel.ReadCommitted);
                var watch=Stopwatch.StartNew();
                Need(Witness.ReadLockedCurrent(conn,first,[retained[0]],default),"A_current_ranges");
                var aMs=watch.Elapsed.TotalMilliseconds;
                long held;
                using(var locks=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_tran_locks WHERE request_session_id=@@SPID AND resource_database_id=DB_ID() AND request_mode=N'RangeS-S' AND request_status=N'GRANT'",conn,first))
                    held=(long)locks.ExecuteScalar()!;
                Need(held>0,"A_actual_shared_key_ranges");
                using var peer=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var second=peer.BeginTransaction(IsolationLevel.ReadCommitted);
                watch.Restart();Need(Witness.ReadLockedCurrent(peer,second,[retained[1]],default),"B_current_ranges_while_A_held");
                var bMs=watch.Elapsed.TotalMilliseconds;
                Need(Journal(peer,second)==0,"held_range_read_has_no_journal");
                second.Rollback();first.Rollback();
                using var final=conn.BeginTransaction(IsolationLevel.Snapshot);
                Need(Journal(conn,final)==0,"global_final_journal");final.Commit();
                Console.WriteLine($"LINKED_REST_GLOBAL A_range_locks={held} A_lock_read_ms={aMs:F3} B_lock_read_ms={bMs:F3} A_held=true independent_read=true journal=0 no_dml=true");
            }
            Console.WriteLine("PASS native linked rest-copy witness: 2 exact pairs, 5 same-Snapshot and 1 retired-Snapshot refusals before SQL, one bounded auxiliary read, journal=0, no admission or DML");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
