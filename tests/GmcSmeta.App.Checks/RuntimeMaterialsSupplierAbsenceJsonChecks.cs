using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only transport differential for the actual company Materials absence
// candidates, including the same optional Work roots. No supplier is created,
// no writer is called, and no display projection is published.
internal static class RuntimeMaterialsSupplierAbsenceJsonChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228MaterialsSupplierAbsenceJsonDiff1",Deployment="5e012208d25e4f4faf9ee29877cc9d87";
    private static readonly Guid DatabaseGuid=Guid.Parse("be4a6321-e97c-4018-9d1c-eadb231f66c3"),
        Epoch=Guid.Parse("ffe04d69-d6f5-47a7-b99a-3a2f26e7808d");
    private sealed class CheckFailure(string reason):Exception(reason) {}
    private static void Need(bool condition,string why)
    { if(!condition)throw new CheckFailure(why); }
    private static T Property<T>(object source,string name)=>(T)(source.GetType().GetProperty(name,
        BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(source)
        ??throw new InvalidOperationException("Missing exact native role property"));
    private static bool SameField(SqlMaterialSupplierAbsence a,SqlMaterialSupplierAbsence b)=>
        a==b&&a.OrdinaryRootForm==b.OrdinaryRootForm&&a.MaterialCompanyId==b.MaterialCompanyId&&
        Equals(a.CompanyCatalog,b.CompanyCatalog);

    internal static int Run(string manifestPath)
    {
        var phase="target";
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","explicit disposable copy required");
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
            string Get(string name)=>manifest.RootElement.GetProperty(name).GetString()??throw new InvalidOperationException("Missing manifest identity");
            Need(Get("Database")==Database&&Guid.Parse(Get("DatabaseGuid"))==DatabaseGuid&&
                Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment&&
                Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!)==Epoch&&
                Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")=="20066","exact fresh disposable Twin fixture required");
            var target=new SqlRuntimeInstallTarget(Get("ConnectionString"),Get("Server"),Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(target.ConnectionString,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest&&!d.Locked&&d.CompanyId==2),"ordinary Twin company owner required");
            return SqlFeedSnapshot.RunOwnedSchema32Async(target.ConnectionString,lease.Nonce,(conn,tx,ct)=>
            {
                phase="snapshot";target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var cursor=checkpoint.Cursor;
                Need(!cursor.IsPartial&&!checkpoint.HistoryLost&&cursor.ProtocolEpoch==Epoch&&tx.IsolationLevel==IsolationLevel.Snapshot&&
                    checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)&&checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&
                    checkpoint.EnabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)&&checkpoint.EnabledKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind),"complete native supplier/first-assignment snapshot required");
                long Journal(){using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long journal=Journal();Need(journal==0,"fresh read-only fixture journal required");
                var articles=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,Document,"kp",ct,includeTransportNote:true);
                Need(articles.Schema32Fixture&&articles.ContractId==Document&&articles.ProtocolEpoch==Epoch&&
                    articles.LegalOwner is {CompanyId:2,Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null},"exact article legal owner required");
                var common=SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,
                    captureProcurementIdentity:true,graphAndMarkup:true,captureRootExtras:true,
                    openingSales:SqlOrdinarySaleOpening.Begin(tx,Document,lease.Nonce,cursor,false));
                var data=common.Data;
                Need(!data.Locked&&data.Positions.Count==1248&&data.Positions.Select(p=>p.Id).Distinct().Count()==1248&&
                    common.Graph is {HasOtherContract:false} graph&&graph.OwnerId==Document,"complete native Twin Materials membership required");
                var proof=typeof(EstimateView).GetMethod("CaptureMaterialsCompanyRootExclusion",BindingFlags.NonPublic|BindingFlags.Static)!
                    .Invoke(null,[tx,Document,"kp",checkpoint,common,articles,(false,false)]);
                Need(proof is SqlPlainPositionRead.CompanyRootExclusion,"current exact product proof refused");
                var exclusion=(SqlPlainPositionRead.CompanyRootExclusion)proof!;
                var graphBefore=common.Graph!;
                // The exact current ReadScopedMaterialsSuppliers population:
                // absent procurement, empty visible supplier, ordinary shape,
                // material-only candidates plus optional unlocked Work roots.
                phase="targets";
                var byId=data.Positions.ToDictionary(p=>p.Id);
                bool OrdinaryRootOrComponent(CostMaterialsPosition p)=>p.ParentId is null||
                    byId.TryGetValue(p.ParentId.Value,out var root)&&root.ParentId is null&&root.SystemId==p.SystemId;
                var absentEligible=data.Positions.Where(p=>p.NativeProcurementId is null&&p.Supplier.Length==0&&
                    !p.Work&&!p.IsAreaSummary&&OrdinaryRootOrComponent(p));
                var absentIds=absentEligible.Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                if(absentIds.Length>SqlFeedSnapshot.MaxLargeRows)
                    absentIds=absentEligible.Where(p=>p.ParentId is null).Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                var absentCandidates=absentIds.Length is >=1 and <=SqlFeedSnapshot.MaxLargeRows?absentIds:[];
                var absentWork=data.Positions.Where(p=>p is {ParentId:null,NativeProcurementId:null,Supplier.Length:0,Work:true,IsAreaSummary:false})
                    .Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                if(absentWork.Length+absentCandidates.Length>SqlFeedSnapshot.MaxLargeRows)absentWork=[];
                var positions=absentCandidates.Concat(absentWork).ToArray();
                var targets=positions.Select(id=>(ContractId:(long)Document,PositionId:id)).ToArray();
                Need(positions.Length>SqlNoteWriteBaseline.MaxRefreshPositions&&positions.Distinct().Count()==positions.Length&&
                    exclusion.ExcludesMaterials(conn,tx,Epoch,targets)&&
                    SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost,ct),"actual large admitted absence target set required");
                int packet=SqlPlainPositionRead.MaterialSupplierAbsencePacketSize(conn,tx,Epoch,targets,exclusion,true,true);
                Need(packet==1024,"exact company opening must select bounded JSON packets");
                conn.StatisticsEnabled=true;
                try
                {
                    long Trips()=>Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
                    T Measure<T>(string reader,Func<T> read)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();
                        var result=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        Console.WriteLine($"SUPPLIER_ABSENCE_JSON_PHASE reader={reader} ms={watch.Elapsed.TotalMilliseconds:F3} roundtrips={stats["ServerRoundtrips"]} selects={stats["SelectCount"]} select_rows={stats["SelectRows"]}");
                        return result;
                    }
                    SqlMaterialSupplierAbsence[] Old(SqlFeedProjectionBudget budget)=>positions.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                        .SelectMany(chunk=>SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(conn,tx,Document,chunk,ct,budget,
                            projectFirstAssignment:true,projectFirstComponentAssignment:true,projectFirstCompanyAssignment:true)).ToArray();
                    SqlMaterialSupplierAbsence[] New(SqlFeedProjectionBudget budget)=>SqlProcurementFieldOriginal.ReadMaterialSupplierAbsenceOpening(
                        conn,tx,Document,positions,ct,budget,true,true,true,exclusion,Epoch).ToArray();
                    phase="old_values";
                    var oldBudget=new SqlFeedProjectionBudget();var old=Measure("old_values",()=>Old(oldBudget));long oldTrips=Trips();
                    phase="new_json";
                    var newBudget=new SqlFeedProjectionBudget();var json=Measure("new_mixed_json_values",()=>New(newBudget));long newTrips=Trips();
                    var oldIds=old.Select(n=>n.PositionId).ToArray();var newIds=json.Select(n=>n.PositionId).ToArray();
                    var oldMissing=positions.Except(oldIds).ToArray();var newMissing=positions.Except(newIds).ToArray();
                    Need(old.Length>0&&old.Length==json.Length&&oldIds.Distinct().Count()==old.Length&&
                        oldIds.SequenceEqual(newIds)&&oldMissing.SequenceEqual(newMissing)&&oldMissing.Length+old.Length==positions.Length&&
                        old.Zip(json,SameField).All(x=>x)&&oldBudget.Bytes==newBudget.Bytes&&
                        old.All(n=>n.ContractId==Document&&n.ProtocolEpoch==Epoch&&n.ObjectId==articles.ObjectId&&
                            byId.TryGetValue(n.PositionId,out var p)&&p.NativeProcurementId is null&&p.SystemId==n.SystemId&&p.ParentId==n.ParentId),
                        "typed supplier absence/omitted/native raw identity/budget parity differs");
                    int expectedOld=(positions.Length+SqlNoteWriteBaseline.MaxRefreshPositions-1)/SqlNoteWriteBaseline.MaxRefreshPositions,
                        expectedNew=(positions.Length+packet-1)/packet;
                    Need(oldTrips==expectedOld&&newTrips==expectedNew&&newTrips<oldTrips,"expected exact opening query packet savings not measured");
                    Console.WriteLine($"SUPPLIER_ABSENCE_JSON_PARITY candidates={positions.Length} material_candidates={absentCandidates.Length} work_candidates={absentWork.Length} returned={old.Length} omitted={oldMissing.Length} company_witnesses={old.Count(n=>n.MaterialCompanyId.HasValue)} null_catalog_witnesses={old.Count(n=>n.CompanyCatalog is {Value:null})} missing_catalog_witnesses={old.Count(n=>n.CompanyCatalog is null)} budget_bytes={oldBudget.Bytes} old_roundtrips={oldTrips} new_roundtrips={newTrips} exact_order_raw_roles=True");
                    phase="product_absence";
                    var actual=Measure("production_material_suppliers",()=>typeof(EstimateView).GetMethod("ReadScopedMaterialsSuppliers",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[conn,tx,Document,data,cursor,checkpoint.EnabledKinds,ct,true,proof]));
                    Need(actual is not null,"actual Materials supplier reader missing");
                    var actualAbsent=Property<IReadOnlyDictionary<long,SqlMaterialSupplierAbsence>>(actual!,"Absent");
                    Need(actualAbsent.Count==old.Length&&actualAbsent.Keys.SequenceEqual(oldIds)&&
                        old.All(n=>actualAbsent.TryGetValue(n.PositionId,out var current)&&SameField(n,current)),"production absence candidate/result differs");
                    Need(ReferenceEquals(Property<SqlWriteFeedCursor>(actual!,"Cursor"),cursor)&&
                        Property<bool>(actual!,"CanCreateSupplierRow")==old.Any(n=>n.OrdinaryRootForm is not null)&&
                        Property<bool>(actual!,"CanReassignByName"),"production absence owner/readiness differs");
                    phase="budget_refusal";
                    var parentBudget=new SqlFeedProjectionBudget();long remain=SqlWriteBinaryCodec.MaxPayloadBytes/2;
                    while(remain>0){long count=Math.Min(remain,SqlWriteBinaryCodec.MaxTextLength);parentBudget.Charge(count);remain-=count;}
                    bool Refused(Func<SqlFeedProjectionBudget,SqlMaterialSupplierAbsence[]> read)
                    {
                        var fork=parentBudget.Fork();
                        try{_ = read(fork);return false;}catch(SqlWriteDependencyException){return true;}
                    }
                    Need(Refused(Old)&&Refused(New)&&parentBudget.Bytes==SqlWriteBinaryCodec.MaxPayloadBytes,"absence budget refusal/fork parity differs");
                    phase="terminal";
                    var terminal=SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,captureProcurementIdentity:true,graphAndMarkup:true);
                    Need(terminal.Graph is {} currentGraph&&SqlLinkedFinancialGraph.Snapshot.SameMembership(graphBefore,currentGraph)&&
                        graphBefore.Cells.All(x=>currentGraph.Cells.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"re-read native graph changed");
                    var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                    Need(after.Cursor.IsSameCompletedCheckpoint(cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal,"native checkpoint/journal changed");
                    Console.WriteLine($"PASS SUPPLIER_ABSENCE_JSON doc={Document} candidates={positions.Length} returned={old.Length} omitted={oldMissing.Length} old_roundtrips={oldTrips} new_roundtrips={newTrips} exact_typed_ordered_cells=True production_absence_match=True budget_refused_both=True native_graph_cells={graphBefore.Cells.Count} cursor={cursor.Version} checkpoint_unchanged=True journal={journal} no_dml=True");
                    return 0;
                }
                finally{conn.StatisticsEnabled=false;}
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            var error=ex is TargetInvocationException {InnerException:{ } inner}?inner:ex;
            Console.WriteLine($"FAIL SUPPLIER_ABSENCE_JSON phase={phase} error={error.GetType().Name}"+(error is CheckFailure?" reason="+error.Message:""));return 1;
        }
    }
}
