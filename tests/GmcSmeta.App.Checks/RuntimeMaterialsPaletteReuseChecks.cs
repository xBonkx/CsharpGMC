using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Read-only comparison of the actual existing Estimate/Materials native
// role readers at one exact completed cursor. No application publication or DML.
internal static class RuntimeMaterialsPaletteReuseChecks
{
    private const int Document=20066;
    private const string Database="GmcSmetaPilot_TxMeasure_20261228NativeConcurrent1",
        Deployment="49b2a1c7f7364b05ae49f4644044c92c";
    private static readonly Guid DatabaseGuid=Guid.Parse("952ef77f-7146-4494-8b45-ed2749ad8498"),
        Epoch=Guid.Parse("c3bc1539-ff81-4ecc-b0a5-15b21705a105");
    private const BindingFlags Members=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    private sealed class CheckFailure(string reason):Exception(reason) {}
    private static void Need(bool condition,string why)
    { if(!condition)throw new CheckFailure(why); }
    private static object? Invoke(string method,params object?[] args)=>
        (typeof(EstimateView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static)
            ??throw new InvalidOperationException("Missing exact native role reader")).Invoke(null,args);
    private static T Property<T>(object source,string name)=>
        (T)(source.GetType().GetProperty(name,Members)?.GetValue(source)
            ??throw new InvalidOperationException("Missing exact native role property"));
    private static bool SameField(SqlNoteWriteBaseline a,SqlNoteWriteBaseline b)=>
        SqlPlainPositionRead.SameIdentity(a,b)&&a.Field==b.Field&&a.OriginalNote.Equals(b.OriginalNote)&&
        a.ContractName==b.ContractName&&a.SystemName==b.SystemName;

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
                phase="snapshot";
                target.RequireIdentity(conn,tx);
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var cursor=checkpoint.Cursor;
                Need(!cursor.IsPartial&&!checkpoint.HistoryLost&&cursor.ProtocolEpoch==Epoch&&
                    tx.IsolationLevel==IsolationLevel.Snapshot&&checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)&&
                    checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),"complete native snapshot required");
                long Journal(){using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn,tx);return Convert.ToInt64(cmd.ExecuteScalar());}
                long journal=Journal();
                Need(journal==13,"reviewed native concurrency fixture journal 12+1 required");
                var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Document,ct,renameAndOrder:true);
                Need(owner.CompanyId==2&&owner.ProtocolEpoch==Epoch&&SqlNoteWriteBaseline.IsIndependentNumericOwner(owner),"exact native company role required");
                var exclusion=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
                conn.StatisticsEnabled=true;
                try
                {
                    T Measure<T>(string reader,Func<T> read)
                    {
                        conn.ResetStatistics();var watch=Stopwatch.StartNew();
                        var result=read();watch.Stop();var stats=conn.RetrieveStatistics();
                        Console.WriteLine($"MATERIAL_PALETTE_PHASE reader={reader} ms={watch.Elapsed.TotalMilliseconds:F3} roundtrips={stats["ServerRoundtrips"]} selects={stats["SelectCount"]}");
                        return result;
                    }
                    phase="estimate_document";
                    var (document,metadata)=Measure("estimate_document",()=>EstimateReader.ReadSqlDocumentAsync(conn,Document,ct,tx,
                        includeDiscount:true,captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult());
                    Need(metadata is {Kind:"kp",CompanyId:2,IsStage:false,StageRest:false,Locked:false,BaseContractId:null}&&
                        metadata.Id==Document&&document.ContractId==Document&&!document.Locked&&!document.MoneyFromStages,
                        "exact native Estimate document required");
                    // Workspace's legal company comes from the joined agreement,
                    // not the current contract. Prove the actual native fixture
                    // has a positive contract company and no active legal card.
                    phase="workspace_legal_owner";
                    var workspace=Workspace.ReadDocumentMetadata(conn,Document,ct,tx);
                    Need(workspace is not null&&workspace.Id==metadata!.Id&&workspace.ObjectId==metadata.ObjectId&&
                        workspace.CompanyId==metadata.CompanyId&&workspace.LegalIdentity==metadata.LegalIdentity,
                        "Workspace and Estimate metadata roles differ");
                    var card=workspace!.LegalIdentity;
                    bool FitsLegal(DocRow doc)=>(bool)Invoke("CompanyMaterialsLegalMetadataMatches",doc)!;
                    Need(workspace.CompanyId==owner.CompanyId&&owner.AgreementId is null&&owner.BaseContractId is null&&owner.StageOf is null&&
                        (card is null||card is {AgreementId:null,ActiveCard:false,Number:"",Date:"",CompanyId:null,AnnexNumber:""})&&
                        FitsLegal(workspace)&&FitsLegal(workspace with {LegalIdentity=null}),"actual Workspace unlinked agreement metadata differs");
                    var emptyCard=card??new DocumentLegalIdentity(null,false,"","",null,"");
                    Need(FitsLegal(workspace with {LegalIdentity=emptyCard})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {AgreementId=1}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {ActiveCard=true}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {CompanyId=owner.CompanyId}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {CompanyId=owner.CompanyId+1}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {AnnexNumber="1"}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {Number="1"}})&&
                        !FitsLegal(workspace with {LegalIdentity=emptyCard with {Date="1"}})&&
                        !FitsLegal(workspace with {Locked=true})&&!FitsLegal(workspace with {BaseContractId=1})&&
                        !FitsLegal(workspace with {StageOf=1})&&!FitsLegal(workspace with {StageRest=true})&&
                        !FitsLegal(workspace with {CompanyId=null})&&!FitsLegal(workspace with {CompanyId=0})&&
                        !FitsLegal(workspace with {Kind="main"})&&!FitsLegal(workspace with {KpArchivedOn="1"}),
                        "conflicting visible legal owner was admitted");
                    Console.WriteLine($"MATERIAL_PALETTE_WORKSPACE_LEGAL metadata_present={card is not null} contract_company_present=True agreement_company_absent=True inactive_unlinked=True conflicting_legal_rejected=True");
                    var estimateIds=document.Rows.Where(r=>!r.IsSystem&&!r.OutOfKp&&r.Id>0).Select(r=>(long)r.Id).Distinct().ToArray();
                    Need(estimateIds.Length==1248&&document.NativePositionOrders?.Count==1248,"exact native Estimate membership required");
                    phase="estimate_cells";
                    var estimateCells=Measure("estimate_cells",()=>Invoke("ReadScopedCells",conn,tx,lease.Nonce,Document,document,ct,
                        false,Epoch,false,null,true,true,null,true,exclusion));
                    Need(estimateCells is not null,"actual parent cell role absent");
                    var estimateText=Property<IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline>>(estimateCells!,"AdditionalText");
                    var estimateColors=estimateText.Where(x=>x.Key.Field=="cost_color").ToDictionary(x=>x.Key.Id,x=>x.Value);
                    // The company's ordinary combined root projection is excluded in
                    // this Snapshot; the paired color route uses all missing notes.
                    // Measure that reader separately and verify its decoded colors
                    // against the actual parent publication, not just against itself.
                    phase="estimate_paired_palette";
                    var paired=Measure("estimate_paired_palette",()=>SqlPlainPositionRead.ReadSchema32EstimateColors(conn,tx,
                        estimateIds.Select(id=>((long)Document,id)).ToArray(),estimateIds.ToHashSet(),new SqlFeedProjectionBudget(),ct,exclusion,Epoch)
                        .ToDictionary(x=>x.Color.PositionId,x=>x.Color));
                    Need(estimateColors.Count>0&&estimateColors.Count==paired.Count&&estimateColors.All(x=>
                        paired.TryGetValue(x.Key,out var value)&&SameField(x.Value,value)),"actual parent vs paired color role differs");

                    phase="materials_native_snapshot";
                    var common=Measure("materials_native_snapshot",()=>SqlMaterialsSnapshotRead.Read(conn,tx,Document,ct,
                        captureProcurementIdentity:true,graphAndMarkup:true,captureRootExtras:true,
                        openingSales:SqlOrdinarySaleOpening.Begin(tx,Document,lease.Nonce,cursor,false)));
                    var data=common.Data;
                    Need(!data.Locked&&data.Positions.Count>0,"current Materials source unavailable");
                    phase="materials_cells";
                    var materialsCells=Measure("materials_cells",()=>Invoke("ReadScopedMaterialsCells",
                        conn,tx,lease.Nonce,Document,common,cursor,ct,true,null,null,null));
                    var materialsText=materialsCells is null?null:
                        Property<IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline>>(materialsCells,"AdditionalText");
                    var candidates=data.Positions.Where(p=>p.ParentId is null&&!p.IsAreaSummary&&
                        materialsText?.ContainsKey((p.Id,"cost_color"))!=true).ToArray();
                    Need(candidates.Length>0&&candidates.Select(x=>x.Id).Distinct().Count()==candidates.Length,
                        "actual unique Materials palette candidates required");
                    phase="materials_palette";
                    var palette=Measure("materials_palette",()=>Invoke("ReadMaterialsPalette",
                        conn,tx,Document,"kp",data,materialsCells,cursor,checkpoint.EnabledKinds,ct,false,null,null));
                    Need(palette is not null&&ReferenceEquals(Property<SqlWriteFeedCursor>(palette!,"Cursor"),cursor),
                        "actual palette absent or stale");
                    var fresh=Property<IReadOnlyDictionary<long,SqlNoteWriteBaseline>>(palette!,"Originals");
                    var candidateIds=candidates.Select(x=>x.Id).ToHashSet();
                    Need(fresh.Count>0&&fresh.Keys.All(candidateIds.Contains),"unexpected current palette membership");
                    int eligible=0,unresolved=0,unresolvedFresh=0,missingParent=0,roleMismatch=0,displayMismatch=0;
                    var unresolvedIds=new List<long>();
                    foreach(var p in candidates)
                    {
                        if(!estimateColors.TryGetValue(p.Id,out var prior))missingParent++;
                        else if(!prior.IsIndependentCompanyRootColor||prior.NoteOwner!=owner||prior.ProtocolEpoch!=Epoch||
                            prior.ContractId!=Document||prior.PositionId!=p.Id||prior.SystemId!=p.SystemId)roleMismatch++;
                        else if(!string.Equals(prior.Name.Value as string??"",p.Name,StringComparison.Ordinal)||
                            !string.Equals(prior.Unit.Value as string??"",p.Unit,StringComparison.Ordinal)||
                            !string.Equals(prior.OriginalNote.Value as string??"",p.CostColor,StringComparison.Ordinal))displayMismatch++;
                        else
                        {
                            Need(fresh.TryGetValue(p.Id,out var actual)&&SameField(prior,actual)&&
                                actual.IsIndependentCompanyRootColor&&actual.NoteOwner==owner,
                                "positive borrowed native field/owner/role differs from existing Materials");
                            eligible++;continue;
                        }
                        unresolved++;unresolvedIds.Add(p.Id);
                        if(fresh.ContainsKey(p.Id))unresolvedFresh++;
                    }
                    // Measure the exact same missing-only old per-packet reader.
                    // This is a read-only experiment, never a new write admission.
                    phase="unresolved_palette";
                    var unresolvedRead=Measure("unresolved_palette",()=>
                    {
                        var budget=new SqlFeedProjectionBudget();var colors=new Dictionary<long,SqlNoteWriteBaseline>();
                        var noNotes=new HashSet<long>();
                        foreach(var chunk in unresolvedIds.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                            foreach(var pair in SqlPlainPositionRead.ReadSchema32EstimateColors(conn,tx,
                                chunk.Select(id=>((long)Document,id)).ToArray(),noNotes,budget,ct))
                            {
                                var color=pair.Color;
                                if(color.ProtocolEpoch!=cursor.ProtocolEpoch||color.ContractId!=Document||
                                    color.NoteOwner is not {Kind:"kp",CompanyId:>0,AgreementId:null,BaseContractId:null,StageOf:null,Locked:false}||
                                    color.ParentId is not null||color.StageSourceId is not null)continue;
                                colors.Add(color.PositionId,color);
                            }
                        return colors;
                    });
                    Need(unresolvedRead.Count==unresolvedFresh&&unresolvedRead.All(x=>fresh.TryGetValue(x.Key,out var actual)&&SameField(x.Value,actual))&&
                        fresh.Count==eligible+unresolvedFresh,"missing-only parity differs");
                    // Exercise the product's exact role matching and budget
                    // directly against independently read native originals.
                    phase="product_role";
                    Need(common.Graph is {HasOtherContract:false},"actual materials graph unavailable");
                    var graph=common.Graph!;
                    var nativeBudget=new SqlFeedProjectionBudget();
                    var borrowedBudget=new SqlFeedProjectionBudget();
                    int productEligible=0;
                    foreach(var chunk in candidates.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                        foreach(var pair in SqlPlainPositionRead.ReadSchema32EstimateColors(conn,tx,
                            chunk.Select(p=>((long)Document,p.Id)).ToArray(),new HashSet<long>(),nativeBudget,ct))
                        {
                            var row=candidates.Single(p=>p.Id==pair.Color.PositionId);
                            if(!estimateColors.TryGetValue(row.Id,out var prior))continue;
                            bool Fits(SqlNoteWriteBaseline value,SqlSectionIdentity identity,SqlLinkedFinancialGraph.Snapshot basis,CostMaterialsPosition display)=>
                                (bool)Invoke("MatchesMaterialsPaletteRoot",value,identity,basis,display)!;
                            if(!Fits(prior,owner,graph,row))continue;
                            productEligible++;
                            Invoke("ChargeBorrowedPaletteColor",borrowedBudget,prior);
                            Need(!Fits(prior,owner with {CompanyId=owner.CompanyId+1},graph,row)&&
                                !Fits(prior,owner,graph,row with {Name=row.Name+" "})&&
                                !Fits(prior,owner,graph,row with {Unit=row.Unit+" "})&&
                                !Fits(prior,owner,graph,row with {CostColor=row.CostColor+" "})&&
                                !Fits(prior,owner,graph,row with {SystemId=row.SystemId+1})&&
                                !Fits(prior,owner,graph,row with {IsAreaSummary=true})&&
                                !Fits(prior,owner,graph,row with {ParentId=row.Id}),"product accepted a wrong owner/root/display");
                        }
                    Need(productEligible==eligible&&productEligible==candidates.Length&&borrowedBudget.Bytes==nativeBudget.Bytes,
                        "product root/raw graph or native budget parity differs");
                    var sample=candidates[0];var sampleOriginal=estimateColors[sample.Id];
                    var wrongCells=new Dictionary<SqlWriteTarget,SqlWriteValue>(graph.Cells);
                    wrongCells[new(SqlWriteEntity.Position,sample.Id,"name")]=SqlWriteValue.From("nonmatching");
                    var wrongGraph=new SqlLinkedFinancialGraph.Snapshot(graph.OwnerId,wrongCells);
                    Need(!(bool)Invoke("MatchesMaterialsPaletteRoot",sampleOriginal,owner,wrongGraph,sample)!,
                        "product accepted wrong raw native name");
                    phase="product_reader";
                    var articles=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,Document,"kp",ct,includeTransportNote:true);
                    Need(articles.LegalOwner==owner,"actual current Materials article owner differs from exact parent");
                    var loanType=typeof(EstimateView).GetNestedType("MaterialsPaletteLoan",BindingFlags.NonPublic)
                        ??throw new InvalidOperationException("Missing product palette loan");
                    var loan=Activator.CreateInstance(loanType,Members,null,new object?[]{cursor,checkpoint.EnabledKinds,owner,estimateCells},null);
                    Need(loan is not null&&checkpoint.MatchesDisplayFloor(cursor,checkpoint.EnabledKinds),"complete same checkpoint loan required");
                    var reused=Measure("materials_palette_product",()=>Invoke("ReadMaterialsPalette",
                        conn,tx,Document,"kp",data,materialsCells,cursor,checkpoint.EnabledKinds,ct,false,loan,graph));
                    var reusedOriginals=Property<IReadOnlyDictionary<long,SqlNoteWriteBaseline>>(reused!,"Originals");
                    Need(reusedOriginals.Count==fresh.Count&&reusedOriginals.All(x=>fresh.TryGetValue(x.Key,out var actual)&&
                        SameField(x.Value,actual)&&ReferenceEquals(x.Value,estimateColors[x.Key]))&&
                        ReferenceEquals(Property<SqlWriteFeedCursor>(reused!,"Cursor"),cursor),"product did not retain the exact parent native objects");
                    Console.WriteLine($"MATERIAL_PALETTE_PRODUCT eligible={productEligible} exact_native_budget={borrowedBudget.Bytes} negative_owner_display_raw=True");
                    phase="terminal";
                    var after=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                    Need(after.Cursor.IsSameCompletedCheckpoint(cursor)&&!after.HistoryLost&&
                        after.EnabledKinds.SetEquals(checkpoint.EnabledKinds)&&Journal()==journal,"native checkpoint/journal changed");
                    Need(eligible>0,"no positive same owner color eligible for reuse");
                    Console.WriteLine($"PASS MATERIAL_PALETTE_REUSE doc={Document} estimate_rows={estimateIds.Length} estimate_colors={estimateColors.Count} materials_rows={data.Positions.Count} candidates={candidates.Length} fresh={fresh.Count} eligible={eligible} unresolved={unresolved} unresolved_returned={unresolvedFresh} missing_parent={missingParent} role_mismatch={roleMismatch} display_mismatch={displayMismatch} exact_typed_fields=True same_native_owner=True cursor={cursor.Version} checkpoint_unchanged=True journal={journal} no_dml=True");
                    return 0;
                }
                finally{conn.StatisticsEnabled=false;}
            },default).GetAwaiter().GetResult();
        }
        catch(Exception ex)
        {
            var error=ex is TargetInvocationException {InnerException:{ } inner}?inner:ex;
            Console.WriteLine($"FAIL MATERIAL_PALETTE_REUSE phase={phase} error={error.GetType().Name}"+
                (error is CheckFailure ? " reason="+error.Message : ""));
            return 1;
        }
    }
}
