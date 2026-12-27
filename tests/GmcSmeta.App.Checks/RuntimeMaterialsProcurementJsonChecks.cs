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

// Read-only transport differential for the actual existing Materials procurement
// Supplier|FactCost opening. No new Fact authority and no writer invocation.
internal static class RuntimeMaterialsProcurementJsonChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228MaterialsProcurementJsonDiff1",Deployment="fe2e750d2fbd463abebc13121b57eae2";
    private static readonly Guid DatabaseGuid=Guid.Parse("5a8ba6f1-89ab-40ae-9cd5-9b1e4b69a565"),
        Epoch=Guid.Parse("c440e765-5886-4446-9889-ff33bea74504");
    private sealed class CheckFailure(string reason):Exception(reason) {}
    private static void Need(bool condition,string why)
    { if(!condition)throw new CheckFailure(why); }
    private static object? Member(object source,string name)=>(source.GetType().GetProperty(name,
        BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)??throw new InvalidOperationException("Missing exact native role property")).GetValue(source);
    private static T Property<T>(object source,string name)=>(T)(Member(source,name)??throw new InvalidOperationException("Null exact native role property"));
    private static bool SameIdentity(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.Field==b.Field&&a.OriginalNote.Equals(b.OriginalNote)&&
        a.ContractName==b.ContractName&&a.SystemName==b.SystemName;
    private static bool SameEvidence(SqlProcurementFieldOriginal a,SqlProcurementFieldOriginal b)=>
        a.SameEvidence(b)&&SameIdentity(a.Identity,b.Identity);
    private static bool SameNumber(SqlScopedNumericCell a,SqlScopedNumericCell b)=>
        a.Field==b.Field&&a.Value.Equals(b.Value)&&a.FormulaEvidence.Equals(b.FormulaEvidence)&&
        a.GroupMaterialPriceOnly==b.GroupMaterialPriceOnly&&SameIdentity(a.Identity,b.Identity);
    private static bool SameNumbers(IReadOnlyDictionary<long,SqlScopedNumericCell>? a,IReadOnlyDictionary<long,SqlScopedNumericCell>? b)=>
        a is null?b is null:b is not null&&a.Count==b.Count&&a.Keys.SequenceEqual(b.Keys)&&
        a.All(x=>b.TryGetValue(x.Key,out var value)&&SameNumber(x.Value,value));
    private static bool SameRoles(IReadOnlyDictionary<long,SqlProcurementFieldOriginal> a,IReadOnlyDictionary<long,SqlProcurementFieldOriginal> b)=>
        a.Count==b.Count&&a.Keys.SequenceEqual(b.Keys)&&a.All(x=>b.TryGetValue(x.Key,out var value)&&SameEvidence(x.Value,value));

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
                    checkpoint.EnabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)&&checkpoint.EnabledKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind),"complete native procurement snapshot required");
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
                phase="targets";
                // The exact current product selection and mask. Work roots
                // use their separate supplier-only reader and are not batched
                // into the optional invoice/markup role.
                var eligible=data.Positions.Where(p=>p.NativeProcurementId is >0&&!p.Work&&!p.IsAreaSummary);
                var ids=eligible.Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                if(ids.Length>SqlFeedSnapshot.MaxLargeRows)
                    ids=eligible.Where(p=>p.ParentId is null).Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                var positions=ids.Length is >=1 and <=SqlFeedSnapshot.MaxLargeRows?ids:[];
                var targets=positions.Select(id=>(ContractId:(long)Document,PositionId:id)).ToArray();
                var existingWork=data.Positions.Where(p=>p is {ParentId:null,NativeProcurementId:>0,Work:true,IsAreaSummary:false})
                    .Select(p=>p.Id).Take(SqlFeedSnapshot.MaxLargeRows+1).ToArray();
                if(existingWork.Length+positions.Length>SqlFeedSnapshot.MaxLargeRows)existingWork=[];
                var byId=data.Positions.ToDictionary(p=>p.Id);
                const SqlPositionFeedFields fields=SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost;
                Need(positions.Length==421&&positions.Distinct().Count()==positions.Length&&
                    exclusion.ExcludesMaterials(conn,tx,Epoch,targets)&&SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,fields,ct),"exact 421 native procurement role candidates required");
                bool capturePlan=eligible.Any(p=>p.ParentId is null&&p.Fact is null),
                    captureFact=eligible.Any(p=>p.ParentId is null&&p.Fact.HasValue);
                (Dictionary<long,SqlScopedNumericCell> Sales,SqlFeedProjectionBudget Budget,
                    Dictionary<long,SqlScopedNumericCell>? Plans,SqlFeedProjectionBudget? PlanBudget,SqlFeedProjectionBudget DirectBudget,HashSet<long> DirectRoots)? CreateMarkup()=>
                    capturePlan||captureFact?(new(),new(),capturePlan?new():null,capturePlan?new():null,new(),new()):null;
                conn.StatisticsEnabled=true;
                try
                {
                    long Trips()=>Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
                    T Measure<T>(string reader,Func<T> read)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();var result=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        Console.WriteLine($"PROCUREMENT_JSON_PHASE reader={reader} ms={watch.Elapsed.TotalMilliseconds:F3} roundtrips={stats["ServerRoundtrips"]} selects={stats["SelectCount"]} select_rows={stats["SelectRows"]}");
                        return result;
                    }
                    var oldMarkup=CreateMarkup();var newMarkup=CreateMarkup();
                    var oldBudget=new SqlFeedProjectionBudget();var jsonBudget=new SqlFeedProjectionBudget();
                    phase="old_values";
                    var old=Measure("old_values",()=>positions.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                        .SelectMany(chunk=>SqlProcurementFeedProjection.CaptureEligibleOwned(conn,tx,Document,chunk,ct,oldBudget,
                            fields,materialSupplier:true,materialMarkup:oldMarkup)).ToArray());
                    long oldTrips=Trips();
                    phase="new_json";
                    var json=Measure("new_json",()=>SqlProcurementFeedProjection.CaptureCompanyMaterialsOpening(
                        conn,tx,Document,positions,ct,jsonBudget,fields,exclusion,Epoch,materialMarkup:newMarkup).ToArray());
                    long jsonTrips=Trips();
                    var oldKeys=old.Select(n=>(n.PositionId,n.Field)).ToArray();var newKeys=json.Select(n=>(n.PositionId,n.Field)).ToArray();
                    var requestedKeys=positions.SelectMany(id=>new[]{(id,SqlProcurementField.FactCost),(id,SqlProcurementField.Supplier)}).ToArray();
                    var oldMissing=requestedKeys.Except(oldKeys).ToArray();var newMissing=requestedKeys.Except(newKeys).ToArray();
                    Need(old.Length>0&&old.Length==json.Length&&oldKeys.Distinct().Count()==old.Length&&
                        oldKeys.SequenceEqual(newKeys)&&oldMissing.SequenceEqual(newMissing)&&oldMissing.Length+old.Length==requestedKeys.Length&&
                        old.Zip(json,SameEvidence).All(x=>x)&&oldBudget.Bytes==jsonBudget.Bytes&&
                        old.All(n=>n.ContractId==Document&&n.ProtocolEpoch==Epoch&&n.Identity.ObjectId==articles.ObjectId&&
                            byId.TryGetValue(n.PositionId,out var p)&&p.NativeProcurementId==n.ProcurementId&&p.SystemId==n.Identity.SystemId&&p.ParentId==n.NativeParentId),
                        "typed supplier/fact role, omitted mask, owner/identity or text budget differs");
                    Need(oldTrips==2&&jsonTrips==1,"expected actual 2 to 1 procurement packets not measured");
                    if(oldMarkup is {} oldM&&newMarkup is {} newM)
                        Need(SameNumbers(oldM.Sales,newM.Sales)&&SameNumbers(oldM.Plans,newM.Plans)&&oldM.DirectRoots.SetEquals(newM.DirectRoots)&&
                            oldM.Budget.Bytes==newM.Budget.Bytes&&oldM.PlanBudget?.Bytes==newM.PlanBudget?.Bytes&&oldM.DirectBudget.Bytes==newM.DirectBudget.Bytes,
                            "optional markup operand/role/budget differs");
                    else Need(oldMarkup is null&&newMarkup is null,"optional markup presence differs");
                    var oldSuppliers=old.Where(n=>n.Field==SqlProcurementField.Supplier).ToDictionary(n=>n.PositionId);
                    var oldFacts=old.Where(n=>n.Field==SqlProcurementField.FactCost).ToDictionary(n=>n.PositionId);
                    Console.WriteLine($"PROCUREMENT_JSON_PARITY candidates={positions.Length} requested_roles={requestedKeys.Length} supplier={oldSuppliers.Count} facts={oldFacts.Count} omitted_roles={oldMissing.Length} markup_sales={oldMarkup?.Sales.Count??0} markup_plans={oldMarkup?.Plans?.Count??0} budget_bytes={oldBudget.Bytes} old_roundtrips={oldTrips} new_roundtrips={jsonTrips} exact_order_raw_roles=True");
                    phase="product_roles";
                    object? ReadProduct(object? openingProof)=>typeof(EstimateView).GetMethod("ReadScopedMaterialsSuppliers",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[conn,tx,Document,data,cursor,checkpoint.EnabledKinds,ct,true,openingProof]);
                    var oldProduct=Measure("production_old_fallback",()=>ReadProduct(null));
                    var newProduct=Measure("production_new_opening",()=>ReadProduct(proof));
                    Need(oldProduct is not null&&newProduct is not null,"actual Materials supplier/fact reader missing");
                    var oldActual=Property<IReadOnlyDictionary<long,SqlProcurementFieldOriginal>>(oldProduct!,"Originals");
                    var newActual=Property<IReadOnlyDictionary<long,SqlProcurementFieldOriginal>>(newProduct!,"Originals");
                    Need(SameRoles(oldActual,newActual)&&oldSuppliers.All(n=>newActual.TryGetValue(n.Key,out var value)&&SameEvidence(n.Value,value))&&
                        newActual.Keys.All(id=>oldSuppliers.ContainsKey(id)||existingWork.Contains(id))&&
                        ReferenceEquals(Property<SqlWriteFeedCursor>(newProduct!,"Cursor"),cursor),"production supplier roles/Work fallback differ");
                    var oldFact=Member(oldProduct!,"InvoiceFact");var newFact=Member(newProduct!,"InvoiceFact");
                    if(oldFacts.Count==0) Need(oldFact is null&&newFact is null,"product enabled an absent invoice Fact role");
                    else
                    {
                        Need(oldFact is not null&&newFact is not null&&
                            SameRoles(oldFacts,Property<IReadOnlyDictionary<long,SqlProcurementFieldOriginal>>(oldFact!,"Originals"))&&
                            SameRoles(oldFacts,Property<IReadOnlyDictionary<long,SqlProcurementFieldOriginal>>(newFact!,"Originals")),"product invoice Fact role differs");
                        Need(SameNumbers(oldMarkup?.Sales,(IReadOnlyDictionary<long,SqlScopedNumericCell>?)Member(newFact!,"MarkupSales"))&&
                            SameNumbers(oldMarkup?.Plans,(IReadOnlyDictionary<long,SqlScopedNumericCell>?)Member(newFact!,"MarkupPlans")),"product markup operands differ");
                        var actualRoots=(IReadOnlySet<long>?)Member(newFact!,"DirectRoots");
                        Need(oldMarkup?.DirectRoots is {} direct?actualRoots is not null&&direct.SetEquals(actualRoots):actualRoots is null,"product direct markup eligibility differs");
                    }
                    phase="budget_refusal";
                    var parentBudget=new SqlFeedProjectionBudget();long remain=SqlWriteBinaryCodec.MaxPayloadBytes/2;
                    while(remain>0){long count=Math.Min(remain,SqlWriteBinaryCodec.MaxTextLength);parentBudget.Charge(count);remain-=count;}
                    bool Refused(Func<SqlFeedProjectionBudget,SqlProcurementFieldOriginal[]> read)
                    {
                        var fork=parentBudget.Fork();
                        try{_ = read(fork);return false;}catch(SqlWriteDependencyException){return true;}
                    }
                    Need(Refused(b=>positions.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>
                            SqlProcurementFeedProjection.CaptureEligibleOwned(conn,tx,Document,chunk,ct,b,fields,materialSupplier:true,materialMarkup:CreateMarkup())).ToArray())&&
                        Refused(b=>SqlProcurementFeedProjection.CaptureCompanyMaterialsOpening(conn,tx,Document,positions,ct,b,fields,exclusion,Epoch,materialMarkup:CreateMarkup()).ToArray())&&
                        parentBudget.Bytes==SqlWriteBinaryCodec.MaxPayloadBytes,"procurement budget refusal/fork parity differs");
                    phase="terminal";
                    var terminal=SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,captureProcurementIdentity:true,graphAndMarkup:true);
                    Need(terminal.Graph is {} currentGraph&&SqlLinkedFinancialGraph.Snapshot.SameMembership(graphBefore,currentGraph)&&
                        graphBefore.Cells.All(x=>currentGraph.Cells.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"re-read native graph changed");
                    var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                    Need(after.Cursor.IsSameCompletedCheckpoint(cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal,"native checkpoint/journal changed");
                    Console.WriteLine($"PASS PROCUREMENT_JSON doc={Document} candidates={positions.Length} supplier={oldSuppliers.Count} facts={oldFacts.Count} omitted_roles={oldMissing.Length} old_roundtrips={oldTrips} new_roundtrips={jsonTrips} exact_order_raw_roles=True production_roles_match=True budget_refused_both=True native_graph_cells={graphBefore.Cells.Count} cursor={cursor.Version} checkpoint_unchanged=True journal={journal} no_dml=True");
                    return 0;
                }
                finally{conn.StatisticsEnabled=false;}
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            var error=ex is TargetInvocationException {InnerException:{ } inner}?inner:ex;
            Console.WriteLine($"FAIL PROCUREMENT_JSON phase={phase} error={error.GetType().Name}"+(error is CheckFailure?" reason="+error.Message:""));return 1;
        }
    }
}
