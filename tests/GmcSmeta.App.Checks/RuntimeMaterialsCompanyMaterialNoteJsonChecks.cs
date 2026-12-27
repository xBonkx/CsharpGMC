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

// Read-only transport differential for the full native company Materials note
// candidate set. All readers run inside one exact admitted Snapshot. This
// neither grants a new original nor publishes a projection or executes DML.
internal static class RuntimeMaterialsCompanyMaterialNoteJsonChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228MaterialsNoteJsonDiff1",Deployment="f3ee91ea2ffe408dbe83d0964bcc142c";
    private static readonly Guid DatabaseGuid=Guid.Parse("8418f8b2-1899-43d5-a5c6-0ece46760b7d"),
        Epoch=Guid.Parse("060abe66-127e-4cc3-9ea5-6bf7af605c82");
    private sealed class CheckFailure(string reason):Exception(reason) {}
    private static void Need(bool condition,string why)
    { if(!condition)throw new CheckFailure(why); }
    private static bool SameField(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.Field==b.Field&&a.OriginalNote.Equals(b.OriginalNote)&&
        a.ContractName==b.ContractName&&a.SystemName==b.SystemName&&a.NoteOwner==b.NoteOwner&&
        a.StageSourceId==b.StageSourceId&&a.EstimateScalarOnly==b.EstimateScalarOnly&&a.ComponentNumeric==b.ComponentNumeric&&
        a.NumericOwner==b.NumericOwner&&a.Schema32Fixture==b.Schema32Fixture&&a.ProtocolEpoch==b.ProtocolEpoch;
    private static T Property<T>(object source,string name)=>(T)(source.GetType().GetProperty(name,
        BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(source)
        ??throw new InvalidOperationException("Missing exact native role property"));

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
                Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")=="20066","exact reviewed disposable Twin fixture required");
            var target=new SqlRuntimeInstallTarget(Get("ConnectionString"),Get("Server"),Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(target.ConnectionString,Deployment,Epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==Document&&d.Kind=="kp"&&!d.IsStage&&!d.StageRest&&!d.Locked),"ordinary Twin owner required");
            return SqlFeedSnapshot.RunOwnedSchema32Async(target.ConnectionString,lease.Nonce,(conn,tx,ct)=>
            {
                phase="snapshot";target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var cursor=checkpoint.Cursor;
                Need(!cursor.IsPartial&&!checkpoint.HistoryLost&&cursor.ProtocolEpoch==Epoch&&tx.IsolationLevel==IsolationLevel.Snapshot&&
                    checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)&&checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),"complete native snapshot required");
                long Journal(){using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long journal=Journal();Need(journal==0,"fresh read-only fixture journal required");
                var articles=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,Document,"kp",ct,includeTransportNote:true);
                Need(articles.Schema32Fixture&&articles.ContractId==Document&&articles.ProtocolEpoch==Epoch&&
                    articles.LegalOwner is {CompanyId:2,Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null},"exact article legal owner required");
                var owner=articles.LegalOwner!;
                var common=SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,
                    captureProcurementIdentity:true,graphAndMarkup:true,captureRootExtras:true,
                    openingSales:SqlOrdinarySaleOpening.Begin(tx,Document,lease.Nonce,cursor,false));
                var data=common.Data;
                Need(!data.Locked&&data.Positions.Count==1248&&data.Positions.Select(p=>p.Id).Distinct().Count()==1248&&
                    common.Graph is {HasOtherContract:false} graph&&graph.OwnerId==Document,"complete native Twin Materials membership required");
                var targets=data.Positions.Select(p=>(ContractId:(long)Document,PositionId:p.Id)).ToArray();
                // Obtain the exact production exclusion witness; no hand-made
                // positive eligibility or broadened role is used for JSON.
                var proof=typeof(EstimateView).GetMethod("CaptureMaterialsCompanyRootExclusion",BindingFlags.NonPublic|BindingFlags.Static)!
                    .Invoke(null,[tx,Document,"kp",checkpoint,common,articles,(false,false)]);
                Need(proof is SqlPlainPositionRead.CompanyRootExclusion,"current exact product proof refused");
                var exclusion=(SqlPlainPositionRead.CompanyRootExclusion)proof!;
                Need(exclusion.ExcludesMaterials(conn,tx,Epoch,targets)&&
                    SqlPlainPositionRead.CanReadCompanyMaterialNotes(conn,tx,Epoch,targets,exclusion),"full legal-only target witness refused");
                var graphBefore=common.Graph!;
                conn.StatisticsEnabled=true;
                try
                {
                    long Trips()=>Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
                    T Measure<T>(string reader,Func<T> read)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();
                        var result=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        Console.WriteLine($"COMPANY_NOTE_JSON_PHASE reader={reader} ms={watch.Elapsed.TotalMilliseconds:F3} roundtrips={stats["ServerRoundtrips"]} selects={stats["SelectCount"]} select_rows={stats["SelectRows"]}");
                        return result;
                    }
                    SqlNoteWriteBaseline[] Old(SqlFeedProjectionBudget budget)=>targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                        .SelectMany(chunk=>SqlPlainPositionRead.ReadSchema32Notes(conn,tx,chunk,ct,budget,
                            field:"cost_note",estimateScalarOnly:true,allowIneligible:true)).ToArray();
                    SqlNoteWriteBaseline[] New(SqlFeedProjectionBudget budget)=>SqlPlainPositionRead.ReadSchema32CompanyMaterialNotes(
                        conn,tx,targets,budget,ct,exclusion,Epoch).ToArray();
                    phase="old_legal_only";
                    var oldBudget=new SqlFeedProjectionBudget();
                    var old=Measure("old_values",()=>Old(oldBudget));long oldTrips=Trips();
                    phase="new_legal_only";
                    var jsonBudget=new SqlFeedProjectionBudget();
                    var json=Measure("new_mixed_json_values",()=>New(jsonBudget));long jsonTrips=Trips();
                    var oldIds=old.Select(n=>n.PositionId).ToArray();var jsonIds=json.Select(n=>n.PositionId).ToArray();
                    var oldMissing=targets.Select(t=>t.PositionId).Except(oldIds).ToArray();
                    var jsonMissing=targets.Select(t=>t.PositionId).Except(jsonIds).ToArray();
                    Need(old.Length>0&&old.Length==json.Length&&oldIds.Distinct().Count()==old.Length&&
                        oldIds.SequenceEqual(jsonIds)&&oldMissing.SequenceEqual(jsonMissing)&&oldMissing.Length+old.Length==targets.Length&&
                        old.Zip(json,SameField).All(x=>x)&&oldBudget.Bytes==jsonBudget.Bytes&&
                        old.All(n=>n.IsIndependentCompanyRootMaterialNote&&n.NoteOwner==owner&&n.ProtocolEpoch==Epoch&&n.ContractId==Document),
                        "typed legal note set/order/raw values/omitted IDs/owner/budget parity differs");
                    Need(oldTrips-jsonTrips==3,"expected 5 chunk reads to 2 packets (delta 3) was not measured");
                    Console.WriteLine($"COMPANY_NOTE_JSON_PARITY candidates={targets.Length} returned={old.Length} omitted={oldMissing.Length} null_notes={old.Count(n=>n.OriginalNote.Value is null)} empty_notes={old.Count(n=>n.OriginalNote.Value is string s&&s.Length==0)} budget_bytes={oldBudget.Bytes} old_roundtrips={oldTrips} new_roundtrips={jsonTrips} exact_order_raw_roles=True");
                    phase="product_cells";
                    var actual=Measure("production_material_cells",()=>typeof(EstimateView).GetMethod("ReadScopedMaterialsCells",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[conn,tx,lease.Nonce,Document,common,cursor,ct,true,null,null,proof]));
                    Need(actual is not null,"actual Materials reader missing");
                    var actualText=Property<IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline>>(actual!,"AdditionalText");
                    Need(actualText.Count==old.Length&&actualText.Keys.SequenceEqual(old.Select(n=>(n.PositionId,n.Field)))&&
                        old.All(n=>actualText.TryGetValue((n.PositionId,n.Field),out var current)&&SameField(n,current))&&
                        Property<IReadOnlyDictionary<long,SqlNoteWriteBaseline>>(actual!,"Notes").Count==0&&
                        Property<IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell>>(actual!,"Numbers").Count==0,
                        "production legal-only missing population or other roles differ");
                    // Test the same existing optional-read budget failure using
                    // separate forks; neither may publish a partial array.
                    phase="budget_refusal";
                    var parentBudget=new SqlFeedProjectionBudget();
                    long remain=SqlWriteBinaryCodec.MaxPayloadBytes/2;
                    while(remain>0){long count=Math.Min(remain,SqlWriteBinaryCodec.MaxTextLength);parentBudget.Charge(count);remain-=count;}
                    bool Refused(Func<SqlFeedProjectionBudget,SqlNoteWriteBaseline[]> read)
                    {
                        var fork=parentBudget.Fork();
                        try{_ = read(fork);return false;}catch(SqlWriteDependencyException){return true;}
                    }
                    Need(Refused(Old)&&Refused(New)&&parentBudget.Bytes==SqlWriteBinaryCodec.MaxPayloadBytes,"optional note budget refusal/fork parity differs");
                    phase="terminal";
                    var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                    Need(after.Cursor.IsSameCompletedCheckpoint(cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal,"native checkpoint/journal changed");
                    var terminal=SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,captureProcurementIdentity:true,graphAndMarkup:true);
                    Need(terminal.Graph is {} currentGraph&&SqlLinkedFinancialGraph.Snapshot.SameMembership(graphBefore,currentGraph)&&
                        graphBefore.Cells.All(x=>currentGraph.Cells.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"re-read native graph changed");
                    Console.WriteLine($"PASS COMPANY_NOTE_JSON doc={Document} candidates={targets.Length} returned={old.Length} omitted={oldMissing.Length} old_roundtrips={oldTrips} new_roundtrips={jsonTrips} exact_typed_ordered_cells=True production_cells_match=True budget_refused_both=True native_graph_cells={graphBefore.Cells.Count} cursor={cursor.Version} checkpoint_unchanged=True journal={journal} no_dml=True");
                    return 0;
                }
                finally{conn.StatisticsEnabled=false;}
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            var error=ex is TargetInvocationException {InnerException:{ } inner}?inner:ex;
            Console.WriteLine($"FAIL COMPANY_NOTE_JSON phase={phase} error={error.GetType().Name}"+(error is CheckFailure?" reason="+error.Message:""));return 1;
        }
    }
}
