using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native read-only provider differential. No UI, no writer, no test seed or DML.
// This is pinned to the already restored WorkLabel A4 test copy, not a production catalog.
internal static class RuntimeGeneratedSlotOwnerPacketChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228WorkLabelA4",
        Deployment="ead827a7f1b94c1d86e22ff6c9419349";
    private static readonly Guid DatabaseGuid=new("e69d3440-fdd1-48b3-b4a7-095dcf768fe2"),
        Epoch=new("a1470e0f-3d88-41e3-a821-d8384733dd3e");
    private const long ExpectedJournal=4;
    private sealed class CheckFailure(string reason):Exception(reason){}
    private static void Need(bool condition,string why){if(!condition)throw new CheckFailure(why);}
    private sealed record Measurement(string Route,int Pair,double ElapsedMs,long Roundtrips,long Selects,long Rows,
        SqlSectionIdentity Owner);

    internal static int Run(string manifestPath)
    {
        var phase="target";
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","exact disposable copy flag");
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
            string Get(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
            Need(Get("Database")==Database&&Guid.Parse(Get("DatabaseGuid"))==DatabaseGuid&&
                Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")=="20066"&&
                Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
                Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")??"")==Epoch,
                "exact reviewed WorkLabelA4 manifest required");
            var target=new SqlRuntimeInstallTarget(Get("ConnectionString"),Get("Server"),Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                target.ConnectionString,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest&&!d.Locked),
                "ordinary Twin owner required");
            return SqlFeedSnapshot.RunOwnedSchema32Async(target.ConnectionString,lease.Nonce,(conn,tx,ct)=>
            {
                phase="snapshot";target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var cursor=checkpoint.Cursor;
                Need(!cursor.IsPartial&&!checkpoint.HistoryLost&&cursor.ProtocolEpoch==Epoch&&
                    tx.IsolationLevel==IsolationLevel.Snapshot,"exact same completed Snapshot required");

                long Journal()
                {
                    using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);
                    return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
                }
                var journal=Journal();
                Need(journal==ExpectedJournal,"expected restored four-receipt journal before read-only check");

                // These exact existing readers define the baseline; the new reader must
                // prove identical typed owner and slot state, not just displayed names.
                SqlSectionIdentity? Separate()
                {
                    if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,ct))return null;
                    return SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Document,ct,renameAndOrder:true);
                }
                SqlSectionIdentity? Batched()=>SqlSectionOrderOriginal.ReadRenameOrderIdentityWithGeneratedSlot(conn,tx,Document,ct);

                // Neither the graph nor the raw-row witness is part of the timing.
                // Keep all provider measurements inside the same active Snapshot.
                var opening=SqlLinkedFinancialGraph.Read(conn,tx,Document);
                SqlWriteValue P(string field)=>opening.Cells[new(SqlWriteEntity.Position,68663,field)];
                Need(P("qty").MatchesNative(1d)&&P("price").MatchesNative(0d)&&
                    P("purchase_price").MatchesNative(1000000d)&&P("work_cost").Value is null&&
                    P("work_sell").Value is null&&P("formulas").MatchesNative("{}"),
                    "restored exact test row required");
                using(var absence=new SqlCommand("""
                    SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=68663;
                    """,conn,tx))
                    Need(Convert.ToInt64(absence.ExecuteScalar(),CultureInfo.InvariantCulture)==0,"test row procurement absence changed");

                var measures=new List<Measurement>();
                conn.StatisticsEnabled=true;
                try
                {
                    Measurement Measure(string route,int pair,Func<SqlSectionIdentity?> read,long expectedTrips)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();
                        var owner=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        var trips=Convert.ToInt64(stats["ServerRoundtrips"],CultureInfo.InvariantCulture);
                        var selects=Convert.ToInt64(stats["SelectCount"],CultureInfo.InvariantCulture);
                        var rows=Convert.ToInt64(stats["SelectRows"],CultureInfo.InvariantCulture);
                        Need(owner is {ContractId:Document,ObjectId:10016,ProtocolEpoch:var e,CompanyId:2,
                            Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&e==Epoch,
                            route+" exact typed owner/slot missing");
                        Need(trips==expectedTrips,route+" unexpected provider roundtrip count");
                        var sample=new Measurement(route,pair,watch.Elapsed.TotalMilliseconds,trips,selects,rows,owner!);
                        measures.Add(sample);
                        Console.WriteLine(FormattableString.Invariant(
                            $"GENERATED_SLOT_OWNER_PACKET route={route} pair={pair} condition={(pair==0?"first_use_of_route_cache_uncontrolled":"warm_same_snapshot")} elapsed_ms={sample.ElapsedMs:F3} roundtrips={trips} selects={selects} select_rows={rows}"));
                        return sample;
                    }

                    // Pair 0 records each route's first use, NOT cold SQL pages.
                    // Alternate the order thereafter to balance shared warm SQL caches.
                    // No DBCC, plan-cache clearing or server setting changes.
                    phase="measure";
                    SqlSectionIdentity? exact=null;
                    for(int i=0;i<12;i++)
                    {
                        Measurement old,next;
                        if(i%2==0){old=Measure("separate",i,Separate,2);next=Measure("batched",i,Batched,1);}
                        else{next=Measure("batched",i,Batched,1);old=Measure("separate",i,Separate,2);}
                        exact??=old.Owner;
                        Need(old.Owner==exact&&next.Owner==exact&&old.Selects==next.Selects&&old.Rows==next.Rows,
                            "typed owner or provider SELECT/row count differs between routes");
                    }

                    // Compare the exact provider result sets independently of the
                    // production decoder and its timing, including native types,
                    // nulls, column names/order, one row and no trailing result.
                    phase="raw_result_parity";
                    SqlCommand Create(string sql,bool needsId)
                    {
                        var cmd=new SqlCommand(sql,conn,tx);
                        if(needsId)cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=(long)Document;
                        return cmd;
                    }
                    string Single(DbDataReader r,int shape)
                    {
                        Need(r.FieldCount==shape&&r.Read(),"missing raw result row or wrong shape");
                        var evidence=SqlWriteFingerprint.ComputeEvidence(w=>
                        {
                            w.Write(r.FieldCount);
                            for(int i=0;i<r.FieldCount;i++)
                            {
                                w.Write(r.GetName(i));w.Write(r.GetFieldType(i).FullName??"");
                                SqlNativeValueWitness.WriteEvidence(w,r,i,ct);
                            }
                        });
                        Need(!r.Read(),"duplicate raw result row");
                        return evidence;
                    }
                    string ReadOne(string sql,bool needsId,int shape)
                    {
                        using var cmd=Create(sql,needsId);
                        using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
                        var value=Single(r,shape);
                        Need(!r.NextResult(),"unexpected standalone trailing result");
                        return value;
                    }
                    var probe=ReadOne(SqlWriteGeneratedIds.FixtureColumnProbeSql,false,1);
                    var owner=ReadOne(SqlSectionOrderOriginal.RenameOrderIdentitySql,true,15);
                    using(var batch=Create(SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n"+
                        SqlSectionOrderOriginal.RenameOrderIdentitySql,true))
                    using(var r=SqlReadCancellation.ExecuteReader(batch,ct))
                    {
                        Need(Single(r,1)==probe&&r.NextResult()&&Single(r,15)==owner&&!r.NextResult(),
                            "raw 1+15 result shape/types/values differ");
                    }

                    phase="summary";
                    double Median(string route)
                    {
                        var samples=measures.Where(m=>m.Route==route&&m.Pair>0).Select(m=>m.ElapsedMs).Order().ToArray();
                        return samples[samples.Length/2];
                    }
                    var separate=measures.Where(m=>m.Route=="separate").ToArray();
                    var batched=measures.Where(m=>m.Route=="batched").ToArray();
                    Console.WriteLine(FormattableString.Invariant(
                        $"GENERATED_SLOT_OWNER_SUMMARY pairs=12 first_use_separate_ms={separate[0].ElapsedMs:F3} first_use_batched_ms={batched[0].ElapsedMs:F3} warm_separate_median_ms={Median("separate"):F3} warm_batched_median_ms={Median("batched"):F3} separate_roundtrips={separate.Sum(x=>x.Roundtrips)} batched_roundtrips={batched.Sum(x=>x.Roundtrips)} select_count_parity=True select_rows_parity=True raw_1_plus_15_parity=True exact_typed_owner=True"));
                }
                finally{conn.StatisticsEnabled=false;}

                phase="terminal";
                var terminal=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
                Need(terminal.Cursor.IsSameCompletedCheckpoint(cursor)&&!terminal.HistoryLost&&
                    terminal.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal&&
                    SqlLinkedFinancialGraph.Snapshot.SameMembership(opening,graph)&&
                    opening.Cells.All(x=>graph.Cells.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),
                    "checkpoint, journal, native financial graph changed");
                Console.WriteLine($"PASS GENERATED_SLOT_OWNER_PACKET doc={Document} journal={journal} native_graph_cells={opening.Cells.Count} checkpoint_same=True no_dml=True");
                return 0;
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            Console.WriteLine($"FAIL GENERATED_SLOT_OWNER_PACKET phase={phase} error={ex.GetType().Name}"+
                (ex is CheckFailure?" reason="+ex.Message:""));
            return 1;
        }
    }
}
