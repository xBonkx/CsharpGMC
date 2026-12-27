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

// Read-only differential for the existing three Materials cell role readers.
// This neither grants a new original nor publishes a projection.
internal static class RuntimeMaterialsCompanyExclusionChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228NativeConcurrent1",
        Deployment="49b2a1c7f7364b05ae49f4644044c92c";
    private static readonly Guid DatabaseGuid=Guid.Parse("952ef77f-7146-4494-8b45-ed2749ad8498"),
        Epoch=Guid.Parse("c3bc1539-ff81-4ecc-b0a5-15b21705a105");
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
                Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")=="20066","exact reviewed NativeConcurrent1 fixture required");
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
                long journal=Journal();Need(journal==13,"reviewed fixture journal required");
                var articles=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,Document,"kp",ct,includeTransportNote:true);
                Need(articles.Schema32Fixture&&articles.ContractId==Document&&articles.ProtocolEpoch==Epoch&&
                    articles.LegalOwner is {CompanyId:2,Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null},"exact article legal owner required");
                var owner=articles.LegalOwner!;
                var exclusion=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
                conn.StatisticsEnabled=true;
                try
                {
                    T Measure<T>(string reader,Func<T> read)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();var result=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        Console.WriteLine($"MATERIAL_COMPANY_PHASE reader={reader} ms={watch.Elapsed.TotalMilliseconds:F3} roundtrips={stats["ServerRoundtrips"]} selects={stats["SelectCount"]}");
                        return result;
                    }
                    SqlMaterialsSnapshotRead.Result Common()=>SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,
                        captureProcurementIdentity:true,graphAndMarkup:true,captureRootExtras:true,
                        openingSales:SqlOrdinarySaleOpening.Begin(tx,Document,lease.Nonce,cursor,false));
                    var common=Common();var data=common.Data;
                    Need(!data.Locked&&data.Positions.Count==1248&&data.Positions.Select(p=>p.Id).Distinct().Count()==1248&&
                        common.Graph is {HasOtherContract:false} graph&&graph.OwnerId==Document,"complete exact current material membership required");
                    phase="actual_cells";
                    var actual=Measure("actual_material_cells",()=>typeof(EstimateView).GetMethod("ReadScopedMaterialsCells",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[conn,tx,lease.Nonce,Document,common,cursor,ct,true,null,null,null]));
                    long oldTrips=Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
                    Need(actual is not null,"actual Materials reader missing");
                    var actualText=Property<IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline>>(actual!,"AdditionalText");
                    var actualNumbers=Property<IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell>>(actual!,"Numbers");
                    var actualNotes=Property<IReadOnlyDictionary<long,SqlNoteWriteBaseline>>(actual!,"Notes");
                    // Read a fresh common object in the same Snapshot because its original root transport is one-use.
                    common=Common();data=common.Data;
                    var parents=data.Positions.Where(p=>p.ParentId is not null).Select(p=>p.ParentId!.Value).ToHashSet();
                    var rootRows=data.Positions.Where(p=>p.ParentId is null&&!p.Work&&!p.IsAreaSummary).ToArray();
                    var parentIds=rootRows.Where(p=>parents.Contains(p.Id)).Select(p=>p.Id).ToArray();
                    var componentIds=data.Positions.Where(p=>p.ParentId is not null&&!p.Work&&!p.IsAreaSummary).Select(p=>p.Id).ToHashSet();
                    var costIds=data.Positions.Where(p=>p.ParentId is not null&&!p.Work&&!p.IsAreaSummary).Select(p=>p.Id).Concat(parentIds).Concat(componentIds).Distinct().ToArray();
                    var materialIds=data.Positions.Select(p=>p.Id).Distinct().ToArray();
                    var fields=SqlPositionFeedProjection.MaterialsDraftFields;
                    var review=new SqlPlainPositionRead.MaterialRootReview(tx,Document,cursor);
                    var ids=rootRows.Select(p=>review.Observe(p,parents.Contains(p.Id))).Distinct().ToArray();
                    Need(ids.Length>0&&ids.Length<=SqlFeedSnapshot.MaxLargeRows&&costIds.Length<=SqlFeedSnapshot.MaxLargeRows&&materialIds.Length<=SqlFeedSnapshot.MaxLargeRows,
                        "actual selected candidate budget required");
                    Need(SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,fields|SqlPositionFeedFields.Note,ct),"actual primary admission required");
                    var targets=ids.Select(id=>((long)Document,id)).ToArray();
                    var reviewed=SqlPlainPositionRead.PrepareReviewTargets(conn,tx,lease.Nonce,targets,ct,review);
                    Need(review.IsCurrent(conn,tx,Document,Epoch)&&reviewed.Count>0&&exclusion.Excludes(conn,tx,Epoch,reviewed),"exact same-Snapshot owner exclusion required");
                    var eligible=reviewed.Select(t=>t.PositionId).ToArray();
                    phase="strict_roots";
                    var budget=new SqlFeedProjectionBudget();
                    var roots=Measure("strict_root",()=>
                    {
                        var shared=common.NativeRoots?.Read(conn,tx,Document,fields,Epoch,ids,eligible,budget,ct);
                        if(shared is {} prepared){budget=prepared.Budget;Console.WriteLine("MATERIAL_COMPANY_ROOT_PATH shared_id_proof=true");return new[]{prepared.Projection};}
                        Console.WriteLine("MATERIAL_COMPANY_ROOT_PATH shared_id_proof=false");
                        return eligible.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Select(chunk=>SqlPositionFeedProjection.Read(conn,tx,Document,
                            chunk.Select(id=>(id,fields)).ToArray(),ct,budget,schema32Fixture:true,includeCostNote:true,ownedRoots:OwnedRootProjection.Materials)).ToArray();
                    });
                    Need(roots.All(p=>p.ProjectedRows==0&&p.Numbers.Count==0&&p.Notes.Count==0&&p.AdditionalText.Count==0)&&budget.Bytes==0,"strict company root returned a native original");
                    phase="strict_components";
                    var components=Measure("strict_components",()=>costIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>
                        SqlPlainPositionRead.ReadSchema32ComponentValues(conn,tx,chunk.Select(id=>((long)Document,id)).ToArray(),ct,budget,
                            includeQuantity:true,includeNumeric:chunk.Any(componentIds.Contains))).ToArray());
                    Need(components.Length==0&&budget.Bytes==0,"strict company component returned a native original");
                    phase="old_notes";
                    var oldBudget=budget.Fork();
                    var old=Measure("old_material_notes",()=>materialIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>
                        SqlPlainPositionRead.ReadSchema32Notes(conn,tx,chunk.Select(id=>((long)Document,id)).ToArray(),ct,oldBudget,field:"cost_note",allowIneligible:true)).ToArray());
                    phase="direct_legal_notes";
                    var legalBudget=budget.Fork();
                    var legal=Measure("direct_legal_material_notes",()=>materialIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).SelectMany(chunk=>
                        SqlPlainPositionRead.ReadSchema32Notes(conn,tx,chunk.Select(id=>((long)Document,id)).ToArray(),ct,legalBudget,field:"cost_note",estimateScalarOnly:true,allowIneligible:true)).ToArray());
                    Need(old.Length>0&&old.Length==legal.Length&&old.Zip(legal,SameField).All(x=>x)&&oldBudget.Bytes==legalBudget.Bytes&&
                        old.All(n=>n.IsIndependentCompanyRootMaterialNote&&n.NoteOwner==owner&&n.ProtocolEpoch==Epoch&&n.ContractId==Document)&&
                        old.Select(n=>n.PositionId).Distinct().Count()==old.Length&&actualNumbers.Count==0&&actualNotes.Count==0&&
                        actualText.Count==old.Length&&old.All(n=>actualText.TryGetValue((n.PositionId,n.Field),out var published)&&SameField(n,published)),
                        "actual old/new typed materials note membership, order, native value, budget or owner differs");
                    phase="product_cells";
                    common=Common();
                    var proof=typeof(EstimateView).GetMethod("CaptureMaterialsCompanyRootExclusion",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[tx,Document,"kp",checkpoint,common,articles,(false,false)]);
                    Need(proof is SqlPlainPositionRead.CompanyRootExclusion,"current exact product proof refused");
                    var optimized=Measure("product_material_cells",()=>typeof(EstimateView).GetMethod("ReadScopedMaterialsCells",BindingFlags.NonPublic|BindingFlags.Static)!
                        .Invoke(null,[conn,tx,lease.Nonce,Document,common,cursor,ct,true,null,null,proof]));
                    long optimizedTrips=Convert.ToInt64(conn.RetrieveStatistics()["ServerRoundtrips"]);
                    Need(optimized is not null,"optimized native Materials cells absent");
                    var optimizedText=Property<IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline>>(optimized!,"AdditionalText");
                    Need(optimizedText.Count==actualText.Count&&optimizedText.Keys.SequenceEqual(actualText.Keys)&&
                        optimizedText.All(x=>actualText.TryGetValue(x.Key,out var original)&&SameField(x.Value,original))&&
                        Property<IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell>>(optimized!,"Numbers").Count==actualNumbers.Count&&
                        Property<IReadOnlyDictionary<long,SqlNoteWriteBaseline>>(optimized!,"Notes").Count==actualNotes.Count&&
                        oldTrips-optimizedTrips==10,"product native role parity/expected exact roundtrip savings differ");
                    Console.WriteLine($"MATERIAL_COMPANY_PRODUCT old_roundtrips={oldTrips} optimized_roundtrips={optimizedTrips} exact_typed_ordered_cells=True");
                    phase="terminal";
                    var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                    Need(after.Cursor.IsSameCompletedCheckpoint(cursor)&&!after.HistoryLost&&after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal,"native checkpoint/journal changed");
                    Console.WriteLine($"PASS MATERIAL_COMPANY_EXCLUSION doc={Document} rows={data.Positions.Count} roots={ids.Length} reviewed={eligible.Length} strict_roots=0 component_candidates={costIds.Length} strict_components=0 note_candidates={materialIds.Length} notes={old.Length} native_bytes={oldBudget.Bytes} exact_order_raw_roles=True actual_cells_match=True cursor={cursor.Version} checkpoint_unchanged=True journal={journal} no_dml=True");
                    return 0;
                }
                finally{conn.StatisticsEnabled=false;}
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            var error=ex is TargetInvocationException {InnerException:{ } inner}?inner:ex;
            Console.WriteLine($"FAIL MATERIAL_COMPANY_EXCLUSION phase={phase} error={error.GetType().Name}"+(error is CheckFailure?" reason="+error.Message:""));return 1;
        }
    }
}
