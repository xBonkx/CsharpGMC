using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A separate read-only diagnostic; no product query changes. Reuse the
// reviewed prior plan parser, typed row/NULL witness, and native J60 proof.
internal static partial class RuntimePaletteWorktablePlanChecks
{
    internal const string ParentJoinFlag="GMC_INPUT_PALETTE_PARENT_JOIN_DIFFERENTIAL";
    internal const string ParentJoinManifestFlag="GMC_INPUT_PALETTE_PARENT_JOIN_MANIFEST";
    internal static bool ParentJoinRequested=>Env(ParentJoinFlag)=="1";
    private static string ParentJoinMarker(int doc)=>Path.Combine(DirectoryPath,
        GuidPin.ToString("N")+$".palette-parent-join-doc{doc}.readonly.consumed");
    private static readonly (int Doc,string MarkerSha,string LogSha)[] PriorPlans=
    [
        (13,"BA1E3B7706D80B321560467EB20C699F678C9F21E2EE1782889A33FFE1A69FB0","4CF0F08145D09AF03C8C64854083DA21D46A0EB23999CA3399B5811884C1902C"),
        (27,"588B3F03E55B8740872512BF9E9E3E23A8DF88B3DCDA366D48128C57E1A5C412","7F9DDCBDF986112EEB415A8C3873FECA69E682DA975E71FDEAC08B928BB6FBAF")
    ];
    private static void PJNeed(bool condition,string cause){if(!condition)throw new InvalidOperationException("PALETTE_PARENT_JOIN "+cause);}
    private static void RequirePriorPlans()
    {
        RequirePriorReads();
        foreach(var prior in PriorPlans)
        {
            string marker=Path.Combine(DirectoryPath,GuidPin.ToString("N")+$".palette-worktable-plan-doc{prior.Doc}.readonly.consumed");
            string log=Path.Combine(DirectoryPath,$"linkedQty30C-palette-worktable-plan-doc{prior.Doc}-runtime.log");
            PJNeed(File.Exists(marker)&&File.Exists(log)&&Hash(File.ReadAllBytes(marker))==prior.MarkerSha&&
                Hash(File.ReadAllBytes(log))==prior.LogSha,"previous independently completed plan evidence changed");
        }
    }

    internal static void ValidateParentJoinSelector()
    {
        if(Environment.GetEnvironmentVariable(ParentJoinFlag) is not null||Environment.GetEnvironmentVariable(ParentJoinManifestFlag) is not null)
            RequireParentJoin(Env("GMC_SMETA_SQL_CONNECTION"),int.Parse(Env("GMC_COST_DOCUMENT"),CultureInfo.InvariantCulture));
    }

    private static void RequireParentJoin(string connection,int document)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){ParentJoinFlag,ParentJoinManifestFlag,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID"};
        var cs=new SqlConnectionStringBuilder(connection);
        var path=Path.GetFullPath(Env(ParentJoinManifestFlag));
        var expected=Path.Combine(DirectoryPath,"linkedQty30C-palette-parent-join-readonly-manifest.json");
        PJNeed(ParentJoinRequested&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&cs.DataSource=="localhost"&&cs.InitialCatalog==Database&&
            cs.IntegratedSecurity&&!cs.TrustServerCertificate&&document is 13 or 27&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==GuidPin&&Env("GMC_COST_DEPLOYMENT")==Deployment&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==Epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="")&&string.Equals(path,expected,StringComparison.OrdinalIgnoreCase)&&
            File.Exists(PriorMarker)&&!File.Exists(ParentJoinMarker(document)),"exact fresh independent reviewed parent-join read-only selector");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));var m=manifest.RootElement;
        string M(string field)=>m.GetProperty(field).GetString()??"";
        var priorBytes=File.ReadAllBytes(PriorMarker);
        using var prior=JsonDocument.Parse(priorBytes);var p=prior.RootElement;
        (int,string,string)[] Proofs(string field)=>m.GetProperty(field).EnumerateArray().Select(x=>(x.GetProperty("Document").GetInt32(),
            x.GetProperty("MarkerSha256").GetString()!,x.GetProperty("LogSha256").GetString()!)).ToArray();
        PJNeed(M("Mode")=="palette-parent-join-readonly"&&M("Database")==Database&&M("DataSource")=="localhost"&&
            Guid.Parse(M("DatabaseGuid"))==GuidPin&&Guid.Parse(M("Epoch"))==Epoch&&M("Deployment")==Deployment&&
            Guid.Parse(M("PriorWriteSession"))==PriorSession&&m.GetProperty("PriorJournal").GetInt32()==60&&
            m.GetProperty("Documents").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([13,27])&&
            m.GetProperty("PriorTracking").GetInt64()==60&&Proofs("PriorReadProofs").SequenceEqual(PriorReads)&&
            Proofs("PriorPlanProofs").SequenceEqual(PriorPlans)&&M("PriorWriteMarkerSha256")==PriorMarkerSha256&&
            Hash(priorBytes)==PriorMarkerSha256&&Guid.Parse(p.GetProperty("guid").GetString()!)==GuidPin&&
            Guid.Parse(p.GetProperty("epoch").GetString()!)==Epoch&&p.GetProperty("deployment").GetString()==Deployment&&
            Guid.Parse(p.GetProperty("session").GetString()!)==PriorSession&&p.GetProperty("mode").GetString()=="linked-rest-qty30-held"&&
            p.GetProperty("document").GetInt32()==13&&p.GetProperty("ids").GetArrayLength()==30,
            "prior consumed native and read-only evidence is exact and unchanged");
        RequirePriorPlans();
    }

    // LEFT JOIN and the original semi-existence guard have identical
    // cardinality only with a real, nonnullable, single-column unique key.
    // Read the actual restored database catalog in this same Snapshot.
    private static bool ParentIdUniqueKey(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        PJNeed(ReferenceEquals(tx.Connection,conn)&&tx.IsolationLevel==IsolationLevel.Snapshot,"native PK Snapshot");
        using var command=new SqlCommand("""
            SELECT COUNT_BIG(*)
            FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.positions',N'U') AND i.is_primary_key=1 AND i.is_unique=1
                AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND k.is_included_column=0
                AND c.name=N'id' AND c.is_nullable=0 AND c.system_type_id IN(56,127)
                AND NOT EXISTS(SELECT 1 FROM sys.index_columns extra
                    WHERE extra.object_id=i.object_id AND extra.index_id=i.index_id AND extra.key_ordinal>1);
            """,conn,tx);
        using var cancel=SqlReadCancellation.Register(command,token);
        return SqlReadCancellation.Scalar(command,token) is long count&&count==1;
    }

    private sealed class ParentJoinProof
    {
        private readonly SqlConnection conn;private readonly SqlTransaction tx;private readonly SqlWriteFeedCursor floor;
        private readonly SqlSectionIdentity owner;private readonly OwnerProof originalProof;
        private readonly string original,joined;
        private ParentJoinProof(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity o,
            OwnerProof proof,string baseline,string candidate)
        {(conn,tx,floor,owner,originalProof,original,joined)=(c,t,f,o,proof,baseline,candidate);}
        internal static ParentJoinProof Capture(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,
            SqlSectionIdentity owner,IReadOnlyList<long> ids,CancellationToken token)
        {
            PJNeed(ParentIdUniqueKey(conn,tx,token),"actual single-column nonnullable positions PK not proved");
            var proof=OwnerProof.Capture(conn,tx,cursor,owner,ids,token);
            var baseline=proof.Sql(conn,tx,cursor,owner,new[]{(owner.ContractId,ids[0])});
            // Only the paired cost_color+note JSON reader. All owner/head/tail,
            // stage-source/foreign-act/schema eligibility and SELECT fields
            // remain exactly byte-identical after reversal of these two edits.
            const string join="JOIN dbo.positions p ON p.system_id=sy.id AND p.id=requested.position_id";
            const string extraJoin="\nLEFT JOIN dbo.positions paletteParent ON paletteParent.id=p.parent_id AND paletteParent.system_id=p.system_id AND paletteParent.parent_id IS NULL AND ISNULL(paletteParent.out_of_kp,0)=0";
            const string begin="AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np";
            const string end="AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))";
            const string expected="AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np WHERE np.id=p.parent_id AND np.system_id=p.system_id AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))";
            const string replacement="AND (p.parent_id IS NULL OR paletteParent.id IS NOT NULL)";
            int Once(string text,string needle)
            {
                int index=text.IndexOf(needle,StringComparison.Ordinal);
                PJNeed(index>=0&&index==text.LastIndexOf(needle,StringComparison.Ordinal),"exact unique reviewed query fragment required");
                return index;
            }
            int start=Once(baseline,begin),finish=Once(baseline,end)+end.Length;
            PJNeed(finish>start&&!baseline.Contains("paletteParent",StringComparison.Ordinal)&&
                baseline.Contains("AND c.stage_of IS NULL AND p.stage_src IS NULL",StringComparison.Ordinal),"current paired palette role");
            var oldParent=baseline[start..finish];
            PJNeed(Regex.Replace(oldParent,@"\s+"," ")==expected,"exact original parent existence predicate");
            _=Once(baseline,join);
            var candidate=baseline.Replace(join,join+extraJoin,StringComparison.Ordinal)
                .Replace(oldParent,replacement,StringComparison.Ordinal);
            _=Once(candidate,join+extraJoin);_=Once(candidate,replacement);
            PJNeed(candidate.Replace(join+extraJoin,join,StringComparison.Ordinal).Replace(replacement,oldParent,StringComparison.Ordinal)==baseline,
                "parent join transformation must roundtrip byte-identically");
            return new(conn,tx,cursor,owner,proof,baseline,candidate);
        }
        internal string ForPacket(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity o,
            IReadOnlyList<(long,long)> targets,bool useJoin)
        {
            PJNeed(originalProof.CanRead(c,t,f,o,targets),"exact same native Snapshot owner/selection");
            return useJoin?joined:original;
        }
        internal string ForNegativeProbe(SqlConnection c,SqlTransaction t,SqlWriteFeedCursor f,SqlSectionIdentity o,bool useJoin)
        {
            // The caller supplies only the explicit native negative controls
            // discovered in this Snapshot below. This is diagnostic only;
            // both queries retain all original owner and row eligibility.
            PJNeed(ReferenceEquals(c,conn)&&ReferenceEquals(t,tx)&&ReferenceEquals(f,floor)&&ReferenceEquals(tx.Connection,conn)&&
                tx.IsolationLevel==IsolationLevel.Snapshot&&o==owner,"exact same native negative-probe Snapshot");
            return useJoin?joined:original;
        }
        internal (int Baseline,int Candidate) TextLengths=>(original.Length,joined.Length);
    }

    private sealed record ParentRun(Image Image,List<Metric> Metrics,List<Plan> Plans);
    private sealed record WarmMetric(bool Known,long Reads,long Worktable,long Lob,long Cpu,long Elapsed,long CompileCpu,long CompileElapsed,double Client);
    private static WarmMetric ParentTotals(IReadOnlyList<Metric> metrics)=>new(metrics.Count==3&&metrics.All(m=>m.Known),
        metrics.Sum(m=>m.Reads),metrics.Sum(m=>m.WorktableReads),metrics.Sum(m=>m.Lob),metrics.Sum(m=>m.Cpu),
        metrics.Sum(m=>m.Elapsed),metrics.Sum(m=>m.CompileCpu),metrics.Sum(m=>m.CompileElapsed),metrics.Sum(m=>m.Client));
    private static double Median(IEnumerable<double> values)
    {
        var v=values.OrderBy(x=>x).ToArray();PJNeed(v.Length==4,"exact four warm samples per side");
        return (v[1]+v[2])/2;
    }
    private static bool ParentWarmThreshold(int document,string scenario,IReadOnlyList<WarmMetric> baseline,IReadOnlyList<WarmMetric> candidate)
    {
        PJNeed(baseline.Count==4&&candidate.Count==4,"exact four genuine warm samples per side");
        bool known=baseline.Concat(candidate).All(m=>m.Known);
        double bTime=Median(baseline.Select(m=>(double)m.Elapsed)),cTime=Median(candidate.Select(m=>(double)m.Elapsed));
        double bCpu=Median(baseline.Select(m=>(double)m.Cpu)),cCpu=Median(candidate.Select(m=>(double)m.Cpu));
        double bReads=Median(baseline.Select(m=>(double)m.Reads)),cReads=Median(candidate.Select(m=>(double)m.Reads));
        double bClient=Median(baseline.Select(m=>m.Client)),cClient=Median(candidate.Select(m=>m.Client));
        bool warmed=baseline.Concat(candidate).All(m=>m.CompileCpu==0&&m.CompileElapsed==0);
        bool pass=known&&warmed&&bTime>0&&bTime-cTime>=30&&cTime<=bTime*.85&&candidate.Max(m=>m.Elapsed)<=baseline.Max(m=>m.Elapsed)*1.10&&
            cCpu<=bCpu&&cReads<bReads&&candidate.Max(m=>m.Reads)<=baseline.Min(m=>m.Reads)&&candidate.Max(m=>m.Lob)<=baseline.Min(m=>m.Lob);
        Console.WriteLine(FormattableString.Invariant($"PALETTE_PARENT_WARM doc={document} mask={scenario} paired=4 known_native_metrics={known} no_recompile={warmed} baseline_ms={bTime:F2} candidate_ms={cTime:F2} baseline_max_ms={baseline.Max(m=>m.Elapsed)} candidate_max_ms={candidate.Max(m=>m.Elapsed)} baseline_cpu={bCpu:F2} candidate_cpu={cCpu:F2} baseline_reads={bReads:F0} candidate_reads={cReads:F0} baseline_worktable={Median(baseline.Select(m=>(double)m.Worktable)):F0} candidate_worktable={Median(candidate.Select(m=>(double)m.Worktable)):F0} baseline_client_ms={bClient:F2} candidate_client_ms={cClient:F2} threshold_pass={pass} plan_instrumentation_excluded=True"));
        return pass;
    }
    internal static int RunParentJoin(string connection,string nonce,int document)
    {
        RequireParentJoin(connection,document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned read-only lease");
        Journal? firstJournal=null;SqlWriteFeedCursor? firstCursor=null;IReadOnlySet<string>? firstKinds=null;
        int result;
        try
        {
        result=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            using(var target=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND @@SERVERNAME=@server AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                target.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=Database;
                target.Parameters.Add("@server",SqlDbType.NVarChar,128).Value=Environment.MachineName;
                target.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=GuidPin;
                target.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=Deployment;
                target.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=Epoch;
                Need(target.ExecuteScalar() is true,"exact native restored C target");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);var before=ReadJournal(conn,tx,token);
            Need(!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&checkpoint.Cursor.ProtocolEpoch==Epoch&&checkpoint.Cursor.Version==before.Tracking&&
                checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind),"restored C complete read-only checkpoint");
            (firstJournal,firstCursor,firstKinds)=(before,checkpoint.Cursor,checkpoint.EnabledKinds);
            var (dto,metadata)=EstimateReader.ReadSqlDocumentAsync(conn,document,token,tx,includeDiscount:true,captureNativeSectionOrders:true,withMetadata:true).GetAwaiter().GetResult();
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,document,token,renameAndOrder:true);
            Need(metadata is {Kind:"kp",CompanyId:2,IsStage:false,StageRest:false,Locked:false,BaseContractId:null}&&
                metadata.Id==document&&dto.ContractId==document&&!dto.Locked&&owner.ContractId==document&&owner.ObjectId==metadata.ObjectId,
                "actual displayed unsigned company owner");
            var ids=dto.Rows.Where(r=>!r.IsSystem&&!r.OutOfKp&&r.Id>0).Select(r=>(long)r.Id).Distinct().ToArray();
            int expected=document==13?2698:2323;
            Need(ids.Length==expected&&dto.NativePositionOrders?.Count==expected&&ids.All(id=>id<=int.MaxValue&&dto.NativePositionOrders.ContainsKey((int)id)),
                "actual full native displayed target selector");
            var proof=ParentJoinProof.Capture(conn,tx,checkpoint.Cursor,owner,ids,token);
            using(var marker=new FileStream(ParentJoinMarker(document),FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(marker,new{mode="read-only-parent-join",document,guid=GuidPin,epoch=Epoch,priorJournal=60,tracking=before.Tracking,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
            var lengths=proof.TextLengths;
            Console.WriteLine($"PALETTE_PARENT_OWNER doc={document} company=2 targets={ids.Length} same_snapshot=True actual_unique_id_pk=True exact_query_roundtrip=True baseline_chars={lengths.Baseline} candidate_chars={lengths.Candidate} journal=60 ct=60");
            CheckControls();
            var all=ids.ToHashSet();var mixed=ids.Where((_,i)=>i%3!=0).ToHashSet();
            long allBudget=document==13?551616:439350,mixedBudget=document==13?543726:434490;
            bool allFast,mixedFast,physicalPlanProof;
            using(var enable=new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;",conn,tx))enable.ExecuteNonQuery();
            try
            {
                allFast=Compare("all",all,allBudget,baselineFirst:document==13);
                mixedFast=Compare("mixed",mixed,mixedBudget,baselineFirst:document==27);
                // One separate actual plan packet per query; no showplan
                // instrumentation contaminates the four warm pair samples.
                var packet=ids.Take(Packet).ToArray();
                var aPlan=Side("all_plan",packet,all,false,wantPlan:true);
                var bPlan=Side("all_plan",packet,all,true,wantPlan:true);
                ExactParity(aPlan.Image,bPlan.Image,Packet,expectedBudget:null);
                PJNeed(aPlan.Metrics.Count==1&&bPlan.Metrics.Count==1&&aPlan.Plans.Count==1&&bPlan.Plans.Count==1,"one independent native plan packet");
                PlanSummary(false,aPlan.Metrics[0],aPlan.Plans[0]);
                PlanSummary(true,bPlan.Metrics[0],bPlan.Plans[0]);
                physicalPlanProof=aPlan.Metrics[0].Known&&bPlan.Metrics[0].Known&&aPlan.Plans[0].HasActualCounters&&bPlan.Plans[0].HasActualCounters&&
                    aPlan.Metrics[0].WorktableReads==57_126&&aPlan.Metrics[0].WorktableScans==7_349&&
                    aPlan.Plans[0].Nodes.Count(n=>n.Physical=="Index Spool"&&n.Logical=="Eager Spool"&&n.Counter("ActualLogicalReads")==57_126&&n.Counter("ActualExecutions")==7_349)==1&&
                    bPlan.Metrics[0].WorktableReads<aPlan.Metrics[0].WorktableReads;
            }
            finally
            {
                using var disable=new SqlCommand("SET STATISTICS XML OFF; SET STATISTICS IO OFF; SET STATISTICS TIME OFF;",conn,tx);
                disable.ExecuteNonQuery();
            }
            PJNeed(ParentIdUniqueKey(conn,tx,token),"actual parent key proof changed in Snapshot");
            var after=ReadJournal(conn,tx,token);var afterCheckpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
            PJNeed(after==before&&afterCheckpoint.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor)&&!afterCheckpoint.HistoryLost&&
                afterCheckpoint.EnabledKinds.SetEquals(checkpoint.EnabledKinds),"read-only journal/CT/epoch changed");
            Console.WriteLine($"PALETTE_PARENT_RESULT doc={document} both_masks_exact=True warm_pairs=8 all_threshold={allFast} mixed_threshold={mixedFast} physical_plan_evidence={physicalPlanProof} candidate_worth_followup={allFast&&mixedFast&&physicalPlanProof} no_product_query_change=True");
            return 0;

            void CheckControls()
            {
                long roots=0,children=0,checkedRows=0;
                foreach(var chunk in ids.Chunk(Packet))
                {
                    using var command=new SqlCommand("""
                        SELECT requested.ordinal,p.id,CONVERT(bit,CASE WHEN p.parent_id IS NULL THEN 1 ELSE 0 END),
                          CONVERT(bit,CASE WHEN p.parent_id IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.positions np
                            WHERE np.id=p.parent_id AND np.system_id=p.system_id AND np.parent_id IS NULL
                              AND ISNULL(np.out_of_kp,0)=0) THEN 1 ELSE 0 END)
                        FROM OPENJSON(@palette) WITH(position_id bigint 'strict $.position_id',ordinal int 'strict $.ordinal') requested
                        JOIN dbo.positions p ON p.id=requested.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                        WHERE sy.contract_id=@contract AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                        ORDER BY requested.ordinal;
                        """,conn,tx);
                    SqlPlainPositionRead.BindEstimatePaletteJson(command,chunk.Select(id=>((long)document,id)).ToArray(),new int[chunk.Length]);
                    using var cancel=SqlReadCancellation.Register(command,token);
                    using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
                    int count=0;
                    while(reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        PJNeed(count<chunk.Length&&reader.GetInt32(0)==count&&
                            Convert.ToInt64(reader.GetValue(1),CultureInfo.InvariantCulture)==chunk[count],"exact native branch target ordinal/id");
                        bool root=reader.GetBoolean(2),child=reader.GetBoolean(3);
                        PJNeed(root!=child,"native row must have exactly the original eligible root or valid-parent branch");
                        if(root)roots++;else children++;
                        count++;
                    }
                    PJNeed(count==chunk.Length&&!reader.NextResult(),"native all eligible root/valid-child branches");
                    checkedRows+=count;
                }
                PJNeed(roots>0&&children>0&&checkedRows==expected,"both actual native root+valid-child branches");
                long foreign,missing;long? invalid=null; (long Stage,long Copy)? stage=null;
                using(var query=new SqlCommand("""
                    SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                        WHERE s.contract_id=@other ORDER BY p.id;
                    SELECT MAX(CONVERT(bigint,id)) FROM dbo.positions;
                    SELECT TOP(1) p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                        WHERE s.contract_id=@doc AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                            AND p.parent_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions np
                                WHERE np.id=p.parent_id AND np.system_id=p.system_id AND np.parent_id IS NULL
                                  AND ISNULL(np.out_of_kp,0)=0) ORDER BY p.id;
                    SELECT TOP(1) c.id,p.id FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id
                        JOIN dbo.positions p ON p.system_id=s.id WHERE c.stage_of=@doc AND p.stage_src IS NOT NULL
                        ORDER BY c.stage_rest DESC,c.id,p.id;
                    """,conn,tx))
                {
                    query.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                    query.Parameters.Add("@other",SqlDbType.BigInt).Value=document==13?27:13;
                    using var cancel=SqlReadCancellation.Register(query,token);
                    using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(query,token);
                    long Id(int i)=>Convert.ToInt64(reader.GetValue(i),CultureInfo.InvariantCulture);
                    PJNeed(reader.Read(),"actual foreign native negative control");foreign=Id(0);
                    PJNeed(!reader.Read()&&reader.NextResult()&&reader.Read(),"actual unused above-max native control");
                    missing=checked(Id(0)+1);
                    PJNeed(!reader.Read()&&reader.NextResult(),"actual invalid-parent negative selection");
                    if(reader.Read()){invalid=Id(0);PJNeed(!reader.Read(),"single invalid-parent control");}
                    PJNeed(reader.NextResult(),"actual stage/copy negative selection");
                    if(reader.Read()){stage=(Id(0),Id(1));PJNeed(!reader.Read(),"single stage/copy control");}
                    PJNeed(!reader.NextResult(),"negative-control native shape");
                }
                PJNeed(foreign>0&&missing>0&&foreign!=missing&&!ids.Contains(foreign)&&!ids.Contains(missing)&&
                    (invalid is not long invalidId||invalidId>0&&!ids.Contains(invalidId)&&invalidId!=foreign&&invalidId!=missing)&&
                    (stage is null||stage.Value.Stage!=document&&stage.Value.Stage>0&&stage.Value.Copy>0&&!ids.Contains(stage.Value.Copy)),
                    "exact no overlap of discovered native negative controls");
                var negatives=new List<(long,long)>{(document,foreign),(document,missing)};
                if(invalid is long malformed)negatives.Add((document,malformed));
                foreach(bool useJoin in new[]{false,true})
                {
                    NegativeProbe(negatives,useJoin);
                    if(stage is {} copy)NegativeProbe(new[]{(copy.Stage,copy.Copy)},useJoin);
                }
                Console.WriteLine($"PALETTE_PARENT_CONTROLS doc={document} native_roots={roots} native_valid_children={children} foreign_refused=True missing_refused=True invalid_parent={(invalid.HasValue?"refused":"not_present")} stage_copy={(stage.HasValue?"refused":"not_present")} synthetic_business_rows=False");
            }

            void NegativeProbe(IReadOnlyList<(long,long)> targets,bool useJoin)
            {
                using var command=new SqlCommand(proof.ForNegativeProbe(conn,tx,checkpoint.Cursor,owner,useJoin),conn,tx){CommandTimeout=30};
                SqlPlainPositionRead.BindEstimatePaletteJson(command,targets,targets.Select((_,i)=>i%2).ToArray());
                using var cancel=SqlReadCancellation.Register(command,token);
                using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
                PJNeed(reader.FieldCount==PaletteFields&&!reader.Read()&&!reader.NextResult(),"exact original and candidate must omit native negative controls");
            }

            static void ExactParity(Image a,Image b,int count,long? expectedBudget)
            {
                PJNeed(a.Columns.SequenceEqual(b.Columns)&&a.Rows.Count==count&&b.Rows.Count==count&&
                    a.Rows.Zip(b.Rows,SameRow).All(equal=>equal)&&a.BudgetBytes==b.BudgetBytes&&
                    (expectedBudget is null||a.BudgetBytes==expectedBudget.Value)&&a.Packets==b.Packets,
                    "typed native shape/order/masks/NULL/decoder/budget parity");
            }

            bool Compare(string scenario,IReadOnlySet<long> masks,long expectedBudget,bool baselineFirst)
            {
                PJNeed(masks.Count==(scenario=="all"?expected:expected-((expected+2)/3)),"exact previous mask order");
                // Warm both query texts before any timed comparison. Alternate
                // paired AB BA BA AB; the other document/mask reverses order.
                var warmA=Side(scenario,ids,masks,!baselineFirst,false);
                var warmB=Side(scenario,ids,masks,baselineFirst,false);
                ExactParity(warmA.Image,warmB.Image,expected,expectedBudget);
                WarmMetric coldA=ParentTotals(warmA.Metrics),coldB=ParentTotals(warmB.Metrics);
                Console.WriteLine(FormattableString.Invariant($"PALETTE_PARENT_WARMUP doc={document} mask={scenario} first_side={(baselineFirst?"baseline":"candidate")} first_compile_cpu={coldA.CompileCpu} first_compile_ms={coldA.CompileElapsed} second_compile_cpu={coldB.CompileCpu} second_compile_ms={coldB.CompileElapsed} first_native_metrics={coldA.Known} second_native_metrics={coldB.Known} excluded_from_warm=True"));
                var reference=warmA.Image;
                bool[] order=[false,true,true,false,true,false,false,true];
                if(!baselineFirst)order=order.Select(x=>!x).ToArray();
                var baseline=new List<WarmMetric>();var candidate=new List<WarmMetric>();
                for(int i=0;i<order.Length;i++)
                {
                    bool useJoin=order[i];var measured=Side(scenario,ids,masks,useJoin,false);
                    ExactParity(reference,measured.Image,expected,expectedBudget);
                    var metric=ParentTotals(measured.Metrics);
                    (useJoin?candidate:baseline).Add(metric);
                    Console.WriteLine(FormattableString.Invariant($"PALETTE_PARENT_SAMPLE doc={document} mask={scenario} order={i+1} pair={i/2+1} side={(useJoin?"candidate":"baseline")} rows={expected} raw_parity=True native_metrics={metric.Known} reads={metric.Reads} worktable={metric.Worktable} lob={metric.Lob} cpu={metric.Cpu} elapsed_ms={metric.Elapsed} compile_cpu={metric.CompileCpu} compile_ms={metric.CompileElapsed} client_ms={metric.Client:F3}"));
                }
                return ParentWarmThreshold(document,scenario,baseline,candidate);
            }

            ParentRun Side(string scenario,long[] selection,IReadOnlySet<long> missing,bool useJoin,bool wantPlan)
            {
                PJNeed(selection.Length>0&&selection.Distinct().Count()==selection.Length,"exact bounded native selection");
                var rows=new List<Row>(selection.Length);var metrics=new List<Metric>();var plans=new List<Plan>();
                var budget=new SqlFeedProjectionBudget();Column[]? shape=null;int offset=0,packets=0;
                if(wantPlan){using var on=new SqlCommand("SET STATISTICS XML ON;",conn,tx);on.ExecuteNonQuery();}
                try
                {
                    foreach(var chunk in selection.Chunk(Packet))
                    {
                        token.ThrowIfCancellationRequested();SqlWriteClientAdmission.RequireScopedPilot(conn);
                        PJNeed(SqlPlainPositionRead.EstimatePaletteUsesJson(Packet,chunk.Length),"exact production full-company JSON packet");
                        var targets=chunk.Select(id=>((long)document,id)).ToArray();var masks=chunk.Select(id=>missing.Contains(id)?1:0).ToArray();
                        using var command=new SqlCommand(proof.ForPacket(conn,tx,checkpoint.Cursor,owner,targets,useJoin),conn,tx){CommandTimeout=30};
                        SqlPlainPositionRead.BindEstimatePaletteJson(command,targets,masks);
                        var messages=new List<string>();
                        void Message(object sender,SqlInfoMessageEventArgs args){foreach(SqlError e in args.Errors)messages.Add(e.Message);}
                        conn.InfoMessage+=Message;
                        var watch=Stopwatch.StartNew();int previous=-1,returned=0;
                        try
                        {
                            using var cancel=SqlReadCancellation.Register(command,token);
                            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
                            PJNeed(reader.FieldCount==PaletteFields,"native paired field shape changed");
                            var columns=Enumerable.Range(0,PaletteFields).Select(i=>new Column(reader.GetName(i),reader.GetDataTypeName(i),reader.GetFieldType(i))).ToArray();
                            if(shape is null)shape=columns;else PJNeed(shape.SequenceEqual(columns),"packet field types");
                            while(reader.Read())
                            {
                                token.ThrowIfCancellationRequested();
                                int local=reader.GetInt32(OrdinalColumn);PJNeed(local>previous&&local<chunk.Length,"native ordered ordinal");
                                previous=local;long id=chunk[local];int ordinal=offset+local;bool wantNote=masks[local]==1;
                                PJNeed(reader.GetGuid(0)==Epoch&&(wantNote||reader.IsDBNull(NoteColumn)),"native epoch/mask");
                                string raw=SqlWriteFingerprint.ComputeEvidence(writer=>
                                {
                                    writer.Write(id);writer.Write(ordinal);writer.Write(wantNote);
                                    for(int i=0;i<PaletteFields;i++)SqlNativeValueWitness.WriteEvidence(writer,reader,i,token);
                                });
                                var pair=SqlPlainPositionRead.DecodeEstimatePaletteRow(reader,document,id,budget,wantNote);
                                PJNeed(pair.Color.ProtocolEpoch==Epoch&&pair.Color.PositionId==id&&pair.Color.Field=="cost_color"&&pair.Color.NoteOwner==owner&&
                                    (wantNote?pair.Note is {Field:"note"}&&pair.Note.PositionId==id&&pair.Note.NoteOwner==owner:pair.Note is null),"canonical decoded pair");
                                rows.Add(new(ordinal,id,raw,pair.Color,pair.Note));returned++;
                            }
                            PJNeed(returned==chunk.Length,"every exact requested native row must be returned");
                            if(wantPlan)
                            {
                                bool hasPlan=reader.NextResult();
                                Plan plan=hasPlan?ReadPlanResult(reader,token):Plan.Unknown("native_plan_result_absent");
                                if(hasPlan&&reader.NextResult())
                                {
                                    do{while(reader.Read())token.ThrowIfCancellationRequested();}while(reader.NextResult());
                                    plan=Plan.Unknown("extra_native_plan_results");
                                }
                                plans.Add(plan);
                            }
                            else PJNeed(!reader.NextResult(),"unexpected native result");
                        }
                        catch(SqlException ex)
                        {throw new InvalidOperationException("PALETTE_PARENT_JOIN native diagnostic unavailable, SQL error "+ex.Number.ToString(CultureInfo.InvariantCulture));}
                        finally{conn.InfoMessage-=Message;}
                        metrics.Add(NativeStatistics(messages,watch.Elapsed.TotalMilliseconds));offset+=chunk.Length;packets++;
                    }
                }
                finally
                {
                    if(wantPlan){using var off=new SqlCommand("SET STATISTICS XML OFF;",conn,tx);off.ExecuteNonQuery();}
                }
                return new(new(shape??throw new InvalidDataException("missing native shape"),rows,budget.Bytes,packets),metrics,plans);
            }

            void PlanSummary(bool useJoin,Metric metric,Plan plan)
            {
                string side=useJoin?"candidate":"baseline";
                Console.WriteLine($"PALETTE_PARENT_PLAN doc={document} side={side} known_native_metrics={metric.Known} logical_reads={(metric.Known?metric.Reads:-1)} worktable_reads={(metric.Known?metric.WorktableReads:-1)} worktable_scans={(metric.Known?metric.WorktableScans:-1)} actual_counters={plan.HasActualCounters} plan_nodes={plan.Nodes.Count} status={plan.Status} not_a_warm_speed_sample=True");
                foreach(var node in plan.Nodes)
                {
                    string values=string.Join(" ",CounterNames.Select(name=>name+"="+N(node.Counter(name))));
                    Console.WriteLine($"PALETTE_PARENT_PLAN_NODE doc={document} side={side} node={node.Id} parent={node.Parent?.ToString(CultureInfo.InvariantCulture)??"none"} primary={node.Primary?.ToString(CultureInfo.InvariantCulture)??"none"} physical={JsonSerializer.Serialize(node.Physical)} logical={JsonSerializer.Serialize(node.Logical)} threads={node.Threads.Count} unrecognized_counters={node.UnrecognizedCounters} {values}");
                }
            }
        },default).GetAwaiter().GetResult();
        }
        finally
        {
            if(firstJournal is not null&&firstCursor is not null&&firstKinds is not null)
            {
                var terminal=SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
                {
                    var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,token);
                    var journal=ReadJournal(conn,tx,token);
                    return (Journal:journal,Cursor:cp.Cursor,Kinds:cp.EnabledKinds,cp.HistoryLost,Pk:ParentIdUniqueKey(conn,tx,token));
                },default).GetAwaiter().GetResult();
                PJNeed(terminal.Pk&&!terminal.HistoryLost&&terminal.Journal==firstJournal&&terminal.Cursor.IsSameCompletedCheckpoint(firstCursor)&&
                    terminal.Kinds.SetEquals(firstKinds),"independent postflight journal/CT/epoch/PK changed");
                PJNeed(Hash(File.ReadAllBytes(PriorMarker))==PriorMarkerSha256,"prior consumed write marker changed");
                RequirePriorPlans();
                Console.WriteLine($"PALETTE_PARENT_POSTFLIGHT doc={document} journal=60 ct=60 unchanged=True independent_snapshot=True prior_markers_unchanged=True actual_unique_id_pk=True");
            }
        }
        Console.WriteLine($"PASS PALETTE_PARENT_JOIN doc={document} exact_native_read_parity=True no_raw_plan_or_parameters_saved=True no_product_query_change=True");
        return result;
    }
}
