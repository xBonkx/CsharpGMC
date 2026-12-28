using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native TVINS company Summary Same one-shot: one complete retained sale
// group, two distinct positive retained qty singletons, one proven vacant qty
// singleton. The separately pinned Thirty scenario shares this runner only.
// No alternate writer, no fake editor/receipt, no fixture DML.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySamePresentQtyFourFlag="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_FOUR";
    internal const string SummarySamePresentQtyFourManifest="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_FOUR_MANIFEST";
    private const string SummaryFourDb="GmcSmetaPilot_Test_Dot_FinalQA_KsVolume_20261227A";
    private static readonly Guid SummaryFourGuid=Guid.Parse("2afa0711-4ca8-4930-82c2-a6c5965d16ca");
    private const string SummaryFourDeployment="511d6db71c1541d6908efa7eaa475116";
    private static readonly Guid SummaryFourEpoch=Guid.Parse("0f47699f-2cb4-44a1-abd2-5e256ae943cc");
    private const int SummaryFourDoc=20066,SummaryFourCount=4;
    private static readonly long[] SummaryFourA=[81191,81192];
    private static readonly long[] SummaryFourSingletonOrder=[71171,81227,68663];
    private sealed record SummaryFourRole(long Id,long System,long Catalog,long? Procurement,long? Supplier,
        string KeySha,double Qty,double? Sale,double? Plan,double? WorkCost,double? WorkSell,double? WorkPrice,string? NameHex,string? UnitHex,string? SupplierHex,int? ExtraBytes=null,string? ExtraSha=null,bool ExtraNull=false,string? NameSha=null,string? UnitSha=null,string? SupplierSha=null,double? Target=null);
    // Exact independent role witness from the original restored, unmodified native document.
    private static readonly SummaryFourRole[] SummaryFourReviewed=[
        new(81191,32559,65205,4618,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,"27043004410442043E0442043D044B04390420003F04400435043E0431044004300437043E0432043004420435043B044C0420004E003500350032005400340042002D0031003500300025003B00200035002C0035006B0057002C0020003300380030005600","48044204","18041F0418042104"),
        new(81192,32560,65205,4619,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,"27043004410442043E0442043D044B04390420003F04400435043E0431044004300437043E0432043004420435043B044C0420004E003500350032005400340042002D0031003500300025003B00200035002C0035006B0057002C0020003300380030005600","48044204","18041F0418042104"),
        new(71171,32594,55175,4604,12,"E0DF85D3C398D108BAA18D5084D6B3D2AF0553C5C276135A64A2C02C5F6C80AC",1d,5496d,3297.6d,null,null,null,"1C043E043D044204300436043D0430044F0420003E043F043E0440043004200056004F002D003900300030002D003200","48044204","1D0435043204300442043E043C04"),
        // C's supplier display and V's raw UTF16 strings were not independently
        // returned. Do not invent them: native exact whole-owner digest + key
        // pin + positive witness equality/extra supplier raw digest prove them.
        new(81227,52969,733,4654,9,"695F483DE91D3260183B280FDCBBFB308B93C62A1BB2D1F2569FE8849DE31E7D",1d,4830d,3200d,null,null,null,"1A0430043D0430043B044C043D044B0439042000320435043D04420438043B044F0442043E044004200012041F041A042000310032003500","48044204",null),
        new(68663,32647,161,null,null,"D05AA0AF897B6A29BA009E206C88DDD69C0A60256E5244FA2D4BDE0EFB7AE626",1d,0d,1000000d,null,null,null,null,null,null)
    ];
    private sealed record SummaryFourStep(bool Group,long[] Ids,string Field,string Input,double Next,EstimateView.SummaryRow Row,DataGridColumn Column,SqlWriteChange[] Changes);
    private readonly record struct SummaryFourQuad(decimal MC,decimal MS,decimal WC,decimal WS)
    {
        public static SummaryFourQuad operator +(SummaryFourQuad a,SummaryFourQuad b)=>new(a.MC+b.MC,a.MS+b.MS,a.WC+b.WC,a.WS+b.WS);
        public static SummaryFourQuad operator -(SummaryFourQuad a,SummaryFourQuad b)=>new(a.MC-b.MC,a.MS-b.MS,a.WC-b.WC,a.WS-b.WS);
    }
    // Both campaigns share the runner, but never a fixture/selector/marker.
    private sealed record SummarySamePresentPlan(string Tag,SummaryFourRole[] Roles,long[] Group,long[] Singletons,int[] TopIndices,int[] GroupIndices,long[] ExtraSuppliers,int MaxHoldInputMs,long[]? NativeTopOrder=null,long[][]? NativePartition=null,bool HistoryContour=false)
    {
        internal int Count=>Singletons.Length+1;
        internal bool Long=>Count!=SummaryFourCount;
        internal bool Extended=>Long||HistoryContour;
    }
    private static SummarySamePresentPlan SummaryFourPlan()=>new("SUMMARY_SAME_PRESENT_FOUR",SummaryFourReviewed,SummaryFourA,SummaryFourSingletonOrder,
        [7,17,185,135,430],[7,97,59,168],[9],0);
    private sealed record SummaryFourFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch,string MarkerPrefix="summary-same-present-four-")
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225",MarkerPrefix+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummaryFourNative(SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor,long Journal,string Digest,string ExtraSupplierDigest);
    private static void SummaryFourNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_PRESENT_FOUR "+why+"; no replay");}
    private static SummaryFourFixture SummaryFourTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var expectedPath=Path.Combine(root,"summarySamePresentQtyFourKsVolumeA20261229-reviewed-manifest.json");
        var requested=E(SummarySamePresentQtyFourManifest);
        var path=Path.IsPathFullyQualified(requested)?Path.GetFullPath(requested):"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySamePresentQtyFourFlag,SummarySamePresentQtyFourManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummaryFourNeed(E(SummarySamePresentQtyFourFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==SummaryFourDoc&&E("GMC_COST_DOCUMENT")=="20066"&&
            string.Equals(path,expectedPath,StringComparison.OrdinalIgnoreCase)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact reviewed fixture and mutually exclusive selector");
        var original=File.ReadAllBytes(Path.Combine(root,"finalQAKsVolumeA-target.json"));
        SummaryFourNeed(original.Length==483&&Convert.ToHexString(SHA256.HashData(original))==
            "E8C3506D800FC68CC8D05209EAD15B26D77003A9E088FE657BB3231681722353","original reviewed exact official setup target");
        using var target=JsonDocument.Parse(original);
        var reviewedBytes=File.ReadAllBytes(path);
        SummaryFourNeed(Convert.ToHexString(SHA256.HashData(reviewedBytes))=="A776BCFC3D585A4E7640E5CCFAF42E12E0C311FDBE6E68E8CDE8E4608DF6A7F1","exact reviewed manifest bytes");
        using var manifest=JsonDocument.Parse(reviewedBytes);string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var f=new SummaryFourFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")));
        var cs=new SqlConnectionStringBuilder(connection);var source=new SqlConnectionStringBuilder(target.RootElement.GetProperty("ConnectionString").GetString());
        var expected=new SummaryFourFixture(SummaryFourDb,"localhost",SummaryFourGuid,SummaryFourDeployment,SummaryFourEpoch);
        SummaryFourNeed(f==expected&&Pin("Document")=="20066"&&f.Database==target.RootElement.GetProperty("Database").GetString()&&
            f.DatabaseGuid==target.RootElement.GetProperty("DatabaseGuid").GetGuid()&&f.Database==source.InitialCatalog&&f.DataSource==source.DataSource&&
            f.Database==cs.InitialCatalog&&f.DataSource==cs.DataSource&&cs.IntegratedSecurity&&f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&
            f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&f.Deployment==E("GMC_COST_DEPLOYMENT")&&!File.Exists(f.Marker),
            "exact unused dedicated manifest/native target");
        return f;
    }
    internal static void RequireSummarySamePresentQtyFourTarget(string connection,int document)=>_ = SummaryFourTarget(connection,document);
    internal static int RunSummarySamePresentQtyFour(EstimateView page,string connection,string nonce,int document)=>
        RunSummarySamePresentQtyPlan(page,connection,nonce,document,SummaryFourTarget(connection,document),SummaryFourPlan());
    private static int RunSummarySamePresentQtyPlan(EstimateView page,string connection,string nonce,int document,
        SummaryFourFixture fixture,SummarySamePresentPlan plan)
    {
        var tag=plan.Tag;var groupIds=plan.Group;var singletons=plan.Singletons;var reviewedRoles=plan.Roles;int campaignCount=plan.Count;
        void Need(bool ok,string why){if(!ok)throw new InvalidOperationException(tag+" "+why+"; no replay");}
        Need(groupIds.SequenceEqual(SummaryFourA)&&campaignCount is 4 or 30&&reviewedRoles.Select(r=>r.Id).SequenceEqual(groupIds.Concat(singletons))&&
            reviewedRoles.Length==campaignCount+1&&reviewedRoles.Select(r=>r.Id).Distinct().Count()==reviewedRoles.Length&&
            plan.TopIndices.Length==reviewedRoles.Length&&plan.GroupIndices.Length==campaignCount&&plan.ExtraSuppliers.SequenceEqual(plan.ExtraSuppliers.Distinct().Order())&&
            reviewedRoles.Take(2).All(r=>r.Procurement is >0&&r.Supplier==30)&&(!plan.Extended||plan.MaxHoldInputMs is >0 and <=12000),
            "exact immutable reviewed complete group and singleton plan");
        if(plan.HistoryContour)
            Need(campaignCount==4&&singletons.SequenceEqual(SummarySameQtyHistoryIds)&&tag=="SUMMARY_SAME_PRESENT_HISTORY"&&
                StartupTrace.Enabled&&Path.IsPathFullyQualified(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")??""),
                "separate exact retained Same qty history diagnostic plan and startup trace required");
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
            "official exact startup lease and actual async-phase trace");
        object? M(object? o,string n)=>o is null?null:Member(o,n);
        object? S(string n)=>M(page,n);
        bool Failed()=>S("_saveError") is not null||S("_scopedUnresolved") is not null||S("_serverConflict") is true||page.HasCellRecovery||M(S("_scopedQueue"),"Blocked") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Ready()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("SummarySnapshotReady") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&
            S("_summaryDeferredRows") is null&&S("_summaryPendingView") is null&&S("_costSummaryData") is CostSummaryData data&&
            S("_summaryAggregateBaseline") is EstimateView.SummaryProjection {Filtered:false} published&&published.Shown==data.Rows.Count&&
            ReferenceEquals(published.AmountSnapshot.Data,data)&&ReferenceEquals(published.AmountSnapshot,S("_summaryPublishedAmounts"));
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            S(stack) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        string ReadyBits()
        {
            var data=S("_costSummaryData") as CostSummaryData;var publication=S("_summaryAggregateBaseline") as EstimateView.SummaryProjection;
            return $"idle={Idle()} old_ready={Ready()} failed={Failed()} readwrite={page.CacheReadOrWriteInProgress} unsettled={page.HasUnsettledCacheWrites} nested={page.NestedCacheAsyncInProgress} "+
                $"visible={S("_visibleEstimateMode")} mode={S("_summaryMode")} sort={S("_summarySort")} snapshot={S("SummarySnapshotReady")} "+
                $"projection={M(S("_summaryProjection"),"IsPending")} search_projection={M(S("_summarySearchProjection"),"IsPending")} deferred={S("_summaryDeferredRows") is not null} pending_view={S("_summaryPendingView") is not null} "+
                $"data_rows={data?.Rows.Count} shown={publication?.Shown} filtered={publication?.Filtered} baseline_data_ref={ReferenceEquals(publication?.AmountSnapshot.Data,data)} published_ref={ReferenceEquals(publication?.AmountSnapshot,S("_summaryPublishedAmounts"))} "+
                $"undo={History().Length} redo={History("_scopedRedo").Length} undo_enabled={(page.FindName("UndoButton") is Button {IsEnabled:true})} conflict={S("_serverConflict")} "+
                $"read_error={S("_saveError") is not null} unresolved={S("_scopedUnresolved") is not null} recovery={page.HasCellRecovery} blocked={M(S("_scopedQueue"),"Blocked")}";
        }
        void Wait(Func<bool> done,string operation)
        {
            var timer=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||done()||timer.ElapsedMilliseconds>(plan.Long?55000:25000),operation);
            if(Failed()||!done())Console.WriteLine(tag+"_WAIT_FAILURE "+operation.Replace(' ','_')+" "+ReadyBits());
            Need(!Failed()&&done(),operation+" settled owner is not proved");
        }
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var edited=reviewedRoles.ToDictionary(role=>role.Id,role=>groupIds.Contains(role.Id)?"price":"qty");
        var roleIndex=reviewedRoles.ToDictionary(role=>role.Id);
        bool LiteralExtraMatches(SummaryFourRole role,object? raw)
        {
            if(!plan.Extended)return Area.EmptyExtra(raw as string);
            // Independent fixture assertion, not a bypass of the real product
            // CompleteRetained/VacantMembers guard. Never log src contents.
            if(role.ExtraNull)return raw is null&&role.ExtraBytes is null&&role.ExtraSha is null;
            if(raw is not string value||role.ExtraBytes is not int bytes||role.ExtraSha is not {Length:64} sha)return false;
            var rawBytes=Encoding.Unicode.GetBytes(value);
            if(rawBytes.Length!=bytes||Convert.ToHexString(SHA256.HashData(rawBytes))!=sha)return false;
            if(value.Length==0)return true;
            if(groupIds.Contains(role.Id)||role.Procurement is null)return false;
            try
            {
                using var j=JsonDocument.Parse(value);if(j.RootElement.ValueKind!=JsonValueKind.Object)return false;
                var properties=j.RootElement.EnumerateObject().ToArray();
                return properties is [var src]&&src.NameEquals("src")&&src.Value.ValueKind==JsonValueKind.String&&
                    src.Value.GetString() is {Length:>0 and <=80}&&bytes<=710;
            }
            catch(JsonException){return false;}
        }
        SummaryFourNative Native(bool allRaw=false)
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,c,tx);
            check.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=fixture.Database;
            check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
            check.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=fixture.Deployment;
            check.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
            Need(check.ExecuteScalar() is true,"actual SQL pin");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            Need(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch,"native owned checkpoint");
            var graph=SqlLinkedFinancialGraph.Read(c,tx,document);
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            long j=Convert.ToInt64(journal.ExecuteScalar());
            using var raw=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
                SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY pr.id;
                SELECT sup.* FROM dbo.suppliers sup WHERE sup.id IN (12,30) ORDER BY sup.id;
                """,c,tx);
            raw.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            using var reader=raw.ExecuteReader();int[] counts=new int[5];
            string digest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                for(int table=0;table<5;table++)
                {
                    w.Write(table);w.Write(reader.FieldCount);
                    while(reader.Read())
                    {
                        counts[table]++;w.Write(true);
                        if(plan.Extended&&table==2&&roleIndex.TryGetValue(Convert.ToInt64(reader["id"]),out var role))
                        {
                            object? extra=reader["extra_json"];if(extra is DBNull)extra=null;
                            Need(LiteralExtraMatches(role,extra),"exact original raw extra bytes preserved at "+role.Id);
                        }
                        string? omit=!allRaw&&table==2?edited.GetValueOrDefault(Convert.ToInt64(reader["id"])):null;
                        for(int k=0;k<reader.FieldCount;k++)
                        {string field=reader.GetName(k);w.Write(field);bool skip=field==omit;w.Write(skip);if(!skip)SqlNativeValueWitness.WriteEvidence(w,reader,k);}
                    }
                    w.Write(false);if(table<4)Need(reader.NextResult(),"raw collateral packet");
                }
                Need(!reader.NextResult(),"no extra collateral result");
            });
            reader.Close();Need(counts.SequenceEqual([1,90,1248,430,2]),"exact native full owner/raw position/procurement/selected supplier counts");
            // Match the existing allRaw digest over the 12/30 packet exactly;
            // independently preserve every supplier-9 native field too.
            string supplierIds=plan.Extended?string.Join(",",plan.ExtraSuppliers.Select((_,i)=>"@supplier"+i)):"9";
            using var supplier=new SqlCommand(plan.Extended?"SELECT * FROM dbo.suppliers WHERE id IN ("+supplierIds+") ORDER BY id":"SELECT * FROM dbo.suppliers WHERE id=9",c,tx);
            if(plan.Extended)for(int i=0;i<plan.ExtraSuppliers.Length;i++)supplier.Parameters.Add("@supplier"+i,SqlDbType.BigInt).Value=plan.ExtraSuppliers[i];
            using var extraReader=supplier.ExecuteReader();string extraDigest;
            if(!plan.Extended)
            {
                Need(extraReader.Read()&&Convert.ToInt64(extraReader["id"])==9,"exact additional retained supplier");
                extraDigest=SqlWriteFingerprint.ComputeEvidence(w=>
                {
                    w.Write(extraReader.FieldCount);
                    for(int k=0;k<extraReader.FieldCount;k++){w.Write(extraReader.GetName(k));SqlNativeValueWitness.WriteEvidence(w,extraReader,k);}
                });
                Need(!extraReader.Read()&&!extraReader.NextResult(),"exact one extra native supplier");
            }
            else
            {
                var seenSuppliers=new List<long>();
                extraDigest=SqlWriteFingerprint.ComputeEvidence(w=>
                {
                    w.Write(extraReader.FieldCount);
                    while(extraReader.Read())
                    {
                        seenSuppliers.Add(Convert.ToInt64(extraReader["id"]));w.Write(true);
                        for(int k=0;k<extraReader.FieldCount;k++){w.Write(extraReader.GetName(k));SqlNativeValueWitness.WriteEvidence(w,extraReader,k);}
                    }
                    w.Write(false);
                });
                Need(seenSuppliers.SequenceEqual(plan.ExtraSuppliers)&&!extraReader.NextResult(),"exact reviewed additional native supplier packet");
            }
            extraReader.Close();tx.Commit();return new(graph,cp.Cursor,j,digest,extraDigest);
        }
        Wait(Idle,"idle original page");
        SqlFinancialGraphOriginal opening;SqlEstimateIdentityOriginal nativeIdentity;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            Need(opening.Identity is {ContractId:20066,ObjectId:10016,CompanyId:2,Kind:"kp",Form:"" or "kp",Locked:false,BaseContractId:null,StageOf:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract,"exact reviewed ordinary company owner");
            nativeIdentity=SqlEstimateIdentityOriginal.Capture(c,tx,nonce,opening.Identity,default,estimateCells:true);tx.Commit();
        }
        var initial=Native();var initialAll=Native(allRaw:true);var session=(Guid)S("_scopedSession")!;
        Need(initial.Journal==0&&initialAll.Journal==0&&initial.Cursor.Version==0&&SqlLinkedFinancialGraph.Same(initial.Graph,opening.Graph)&&session!=Guid.Empty&&
            History().Length==0&&History("_scopedRedo").Length==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(initial.Cursor)&&
            nativeIdentity.Rows.Count==1248&&initial.Graph.Cells.Count==16599&&initial.ExtraSupplierDigest==initialAll.ExtraSupplierDigest&&
            initialAll.Digest=="645B5B8ACC3CDD222055BC8ED8F8689BCBDBCA852CD2EB76B8E37639D507E3BE",
            "fresh J0 native graph and exact reviewed raw preimage");
        Need(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary toolbar");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait(Ready,"Summary default mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        Need(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp"),"exact native default order");
        CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>Ready()&&Equals(S("_summaryMode"),"same")&&S("ScopedSummaryUnfiltered") is true,"actual complete Same projection");
        var owned=(CostSummaryData)S("_costSummaryData")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        var topOrder=owned.Rows.Select(r=>r.Id).ToArray();
        var partition=owned.Rows.GroupBy(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)).Select(g=>g.Select(r=>r.Id).ToArray()).ToArray();
        string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string Ids(IEnumerable<long> ids)=>string.Join(",",ids.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
        Need(Sha(Ids(topOrder))=="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"&&
            Sha(string.Join(";",partition.Select(Ids)))=="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530",
            "exact reviewed native top/group order digests");
        if(plan.Extended)Need(plan.NativeTopOrder is {} reviewedTop&&plan.NativePartition is {} reviewedPartition&&
            reviewedTop.SequenceEqual(topOrder)&&reviewedPartition.Length==partition.Length&&
            reviewedPartition.Select((ids,i)=>ids.SequenceEqual(partition[i])).All(ok=>ok),"exact reviewed complete top/group arrays");
        bool Partition()=>Rows().Length==partition.Length&&Rows().Select((r,i)=>r.MemberIds.SequenceEqual(partition[i])&&
            r.PositionId==(r.MemberIds.Length==1?r.MemberIds[0]:0)&&r.IsMerged==(r.MemberIds.Length>1)).All(x=>x)&&
            !grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="system");
        var keys=owned.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var nativeKeys=nativeIdentity.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        Need(topOrder.Length==431&&topOrder.Distinct().Count()==431&&keys.Count==169&&nativeKeys.Count==169&&Partition()&&
            keys.All(g=>nativeKeys[g.Key].Select(r=>r.Id).Order().SequenceEqual(g.Select(r=>r.Id).Order()))&&
            Rows().All(r=>keys[MaterialsMerge.IdentityKey(r.Name,r.Unit)].Select(p=>p.Id).SequenceEqual(r.MemberIds)),"exact mounted full 431 tops/169 Same keys and native partition");
        // Terminal sparse publication need not retain the opening view/amount
        // reference, but it MUST retain the actual complete view, native owner,
        // checkpoint and history. No pending editor/read, no fake undo.
        bool TerminalReady(int left,int redo)=>Idle()&&!Failed()&&S("SummarySnapshotReady") is true&&Equals(S("_visibleEstimateMode"),"summary")&&
            Equals(S("_summaryMode"),"same")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true&&
            M(S("_summaryProjection"),"IsPending") is false&&M(S("_summarySearchProjection"),"IsPending") is false&&S("_summaryDeferredRows") is null&&
            GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid)&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Select(r=>r.Id).SequenceEqual(topOrder)&&Partition()&&
            S("_scopedCursor") is SqlWriteFeedCursor terminalFloor&&S("_scopedSummaryCursor") is SqlWriteFeedCursor terminalSummary&&
            terminalFloor.IsSameCompletedCheckpoint(terminalSummary)&&ReferenceEquals(terminalFloor,S("_scopedSummaryOwner"))&&ReferenceEquals(terminalFloor,S("_scopedIdentityCursor"))&&
            History().Length==left&&History("_scopedRedo").Length==redo;

        var shownRows=Rows();
        var groupRow=shownRows.Single(r=>r.IsMerged&&r.PositionId==0&&r.MemberIds.SequenceEqual(groupIds));
        var qtyRows=singletons.Select(id=>shownRows.Single(r=>!r.IsMerged&&r.PositionId==id&&r.MemberIds.SequenceEqual([id]))).ToArray();
        var targetRows=new[]{groupRow}.Concat(qtyRows).ToArray();
        Need(qtyRows.Length==campaignCount-1&&targetRows.Select(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)).Distinct().Count()==campaignCount&&
            groupRow.SupplierMixed==false&&qtyRows.All(r=>!r.SupplierMixed)&&
            targetRows.Select(row=>Array.IndexOf(shownRows,row)).SequenceEqual(plan.GroupIndices)&&
            plan.TopIndices.Select(index=>topOrder[index]).SequenceEqual(reviewedRoles.Select(role=>role.Id)),
            "exact complete mounted group and distinct true singleton targets");
        string KeySha(string name,string unit)
        {
            var (n,u)=MaterialsMerge.IdentityKey(name,unit);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(n.Length.ToString(CultureInfo.InvariantCulture)+":"+n+u)));
        }
        string Hex(object? value)=>value is string text?Convert.ToHexString(Encoding.Unicode.GetBytes(text)):"";
        string? NativeStringSha(object? value)=>value is string text?Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text))):null;
        var parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        var tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        var suppliers=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
        Need(parent is {EstimateCells:true}&&tab is {EstimateCells:false}&&parent.Identity==opening.Identity&&tab.Identity==opening.Identity&&
            !parent.Graph.HasOtherContract&&!tab.Graph.HasOtherContract&&parentRoots is not null&&roots is not null&&identity is not null&&identity.Owner==opening.Identity&&
            numbers is not null&&suppliers is not null&&identity.Rows.Count==1248&&SqlLinkedFinancialGraph.Same(parent.Graph,opening.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(initial.Cursor)&&S("_scopedCursor") is SqlWriteFeedCursor parentCursor&&
            cursor.IsSameCompletedCheckpoint(parentCursor)&&ReferenceEquals(parentCursor,S("_scopedIdentityCursor")),"both actual native root publications and positive supplier witnesses");
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        var reviewed=reviewedRoles.ToDictionary(r=>r.Id);var physical=owned.Rows.ToDictionary(r=>r.Id);
        Need(reviewed.Keys.Order().SequenceEqual(groupIds.Concat(singletons).Order()),"exact reviewed native roles");
        // Read exact positive/absent procurement slots in the same Snapshot.
        // SQL NULL fact is not zero or missing, and all four positive IDs
        // must be distinct; V's absence cannot borrow A/B/C's witnesses.
        var procurement=new Dictionary<long,(long Id,long Supplier,string Source,string Name)>();
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            string roleParams=plan.Extended?string.Join(",",reviewedRoles.Select((_,i)=>"@role"+i)):"81191,81192,71171,81227,68663";
            using var q=new SqlCommand($"""
                SELECT p.id,pr.id,pr.supplier_id,pr.source,sup.name,pr.cost_price,pr.stage
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
                LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
                WHERE sy.contract_id=@doc AND p.id IN ({roleParams}) ORDER BY p.id;
                """,c,tx);
            q.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            if(plan.Extended)for(int i=0;i<reviewedRoles.Length;i++)q.Parameters.Add("@role"+i,SqlDbType.BigInt).Value=reviewedRoles[i].Id;
            using var rr=q.ExecuteReader();var ids=new HashSet<long>();int vacant=0;
            while(rr.Read())
            {
                long id=Convert.ToInt64(rr.GetValue(0));
                Need(ids.Add(id)&&reviewed.ContainsKey(id)&&rr.IsDBNull(5),"actual one original physical slot and SQL NULL fact");
                if(reviewed[id].Procurement is null)
                {
                    Need(rr.IsDBNull(1)&&rr.IsDBNull(2)&&rr.IsDBNull(3)&&rr.IsDBNull(4)&&rr.IsDBNull(6),"true absent native procurement and supplier V");
                    vacant++;continue;
                }
                Need(!rr.IsDBNull(1)&&!rr.IsDBNull(2)&&!rr.IsDBNull(3)&&!rr.IsDBNull(4)&&!rr.IsDBNull(6)&&rr.GetString(6)=="plan"&&
                    procurement.TryAdd(id,(Convert.ToInt64(rr.GetValue(1)),Convert.ToInt64(rr.GetValue(2)),rr.GetString(3),rr.GetString(4))),
                    "exact retained procurement packet");
            }
            rr.Close();tx.Commit();
            Need(ids.Order().SequenceEqual(reviewed.Keys.Order())&&vacant==reviewedRoles.Count(r=>r.Procurement is null)&&procurement.Count==reviewedRoles.Count(r=>r.Procurement is not null)&&
                procurement.Values.Select(p=>p.Id).Distinct().Count()==procurement.Count,"exact reviewed retained distinct positive procurement slots and vacant slots");
        }
        foreach(var record in reviewedRoles)
        {
            var id=record.Id;var raw=nativeIdentity.Rows[id];var r=physical[id];bool group=groupIds.Contains(id);var field=group?"price":"qty";
            bool present=record.Procurement.HasValue;
            Need(raw==identity!.Rows[id]&&raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&raw.System==record.System&&
                raw.Catalog.MatchesNative(record.Catalog)&&raw.Manual.Value is null&&raw.Quantity.MatchesNative(record.Qty)&&raw.Formulas.Value is "{}"&&
                LiteralExtraMatches(record,raw.Extra.Value)&&Area.AutoArea(r.Name,r.Unit).Value is null&&!EstimateStatistics.IsWorkName(r.Name)&&!identity.HasChildren(id)&&
                r is {Work:false,Kids:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeComponents:{Complete:true,Count:0}}&&
                r.NativeProcurementId==record.Procurement&&r.NativeCostValues is {SupplierKnown:true} costs&&costs.SupplierId==record.Supplier&&
                r.SystemId==raw.System&&raw.Name.MatchesNative(r.Name)&&raw.Unit.MatchesNative(r.Unit)&&KeySha(r.Name,r.Unit)==record.KeySha&&
                (record.NameHex is null||Hex(raw.Name.Value)==record.NameHex)&&(record.UnitHex is null||Hex(raw.Unit.Value)==record.UnitHex)&&
                (!plan.Extended||NativeStringSha(raw.Name.Value)==record.NameSha&&NativeStringSha(raw.Unit.Value)==record.UnitSha)&&
                double.IsFinite(record.Qty)&&record.Qty>=0d&&r.Qty==Money.FromDouble(record.Qty)&&
                Raw(id,"price").MatchesNative(record.Sale)&&Raw(id,"purchase_price").MatchesNative(record.Plan)&&
                Raw(id,"work_cost").MatchesNative(record.WorkCost)&&Raw(id,"work_sell").MatchesNative(record.WorkSell)&&Raw(id,"work_price").MatchesNative(record.WorkPrice)&&
                roots!.Operands.TryGetValue(id,out var operand)&&parentRoots!.Operands.TryGetValue(id,out var parentOperand)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)&&
                operand.ProcurementId==record.Procurement&&operand.Fact.Value is null&&operand.Quantity?.Equals(Raw(id,"qty"))==true&&
                parent!.IndependentCompanyQuantities?.Contains(id)==!present&&tab!.IndependentCompanyQuantities?.Contains(id)==!present&&
                operand.Sale.Price.Equals(Raw(id,"price"))&&operand.Plan.Price.Equals(Raw(id,"purchase_price"))&&operand.Plan.Formulas.Equals(Raw(id,"formulas"))&&
                r.NativeSaleValues is {} sale&&sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&sale.MatchesSaleBefore("price",Raw(id,"price"))&&
                costs.MatchesBefore("purchase_price",operand.Plan.Price)&&costs.MatchesBefore("cost_price",SqlWriteValue.From(null))&&
                roots.CanReserve(tab!,id,field)&&parentRoots.CanReserve(parent!,id,field)&&
                (!group||numbers!.TryGetValue((id,"price"),out var n)&&n.GroupMaterialPriceOnly&&n.Value.Equals(Raw(id,"price"))&&
                    n.Identity.NumericOwner==opening.Identity&&SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(n)),
                "reviewed initial exact raw owner/financial role "+id);
            if(present)
            {
                Need(procurement.TryGetValue(id,out var pr)&&pr.Id==record.Procurement&&pr.Supplier==record.Supplier&&
                    pr.Source=="buy"&&pr.Name.Length>0&&(record.SupplierHex is null||Hex(pr.Name)==record.SupplierHex)&&
                    (!plan.Extended||NativeStringSha(pr.Name)==record.SupplierSha)&&suppliers!.TryGetValue(id,out var witness)&&
                    witness is {IsProcurementAbsent:false,NativeInvoiceFact:null}&&witness.ProcurementId==record.Procurement&&witness.SupplierId==record.Supplier&&
                    witness.Source==pr.Source&&witness.SupplierName==pr.Name&&witness.ObjectId==opening.Identity.ObjectId&&
                    witness.SystemId==record.System&&witness.CatalogId==record.Catalog&&witness.Form==opening.Identity.Form&&
                    witness.MatchesPublishedRow(r)&&raw.Name.MatchesNative(witness.PositionName)&&raw.Unit.MatchesNative(witness.Unit),
                    "exact particular retained supplier/fact witness "+id);
            }
            else Need(!procurement.ContainsKey(id)&&r.Supplier.Length==0,"vacant physical/native supplier slot "+id);
        }
        foreach(var row in new[]{groupRow}.Concat(qtyRows))
        {
            var expected=row.MemberIds.Order().ToArray();
            var complete=reviewed[row.MemberIds[0]].Procurement is null?SqlSummarySameNumericSelection.CompleteVacantMembers(identity!,owned,row.MemberIds,row.Name,row.Unit):
                SqlSummarySameNumericSelection.CompleteRetainedMembers(identity!,owned,row.MemberIds,row.Name,row.Unit,row.SupplierRaw,suppliers!,
                    sourceOnlyQuantity:plan.Extended&&!row.IsMerged&&reviewed[row.MemberIds[0]].ExtraBytes>0);
            Need(complete is not null&&complete.Select(x=>x.Id).SequenceEqual(expected),"actual separate complete retained/vacant selection proof "+row.MemberIds[0]);
        }
        bool SourceMetadataMatches(SqlFinancialGraphCommand.FinancialRootSeries.Reservation token,long id)
        {
            var role=reviewed[id];var source=token.SameSourceQuantity;
            if(!plan.Extended||!(role.ExtraBytes>0))return source is null;
            return source is not null&&source.Owner==opening.Identity&&source.Nonce==nonce&&
                source.IsFrom(identity!)&&ReferenceEquals(source.Row,identity!.Rows[id])&&source.Row.Extra.Equals(nativeIdentity.Rows[id].Extra)&&
                source.Row.Manual.Value is null&&LiteralExtraMatches(role,source.Row.Extra.Value);
        }
        var colPrice=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        var colQty=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="qty");
        Need(!plan.Extended||reviewedRoles.Take(2).All(role=>role.Target==18191d),"exact reviewed A literal target");
        var steps=new List<SummaryFourStep>{new(true,groupIds,"price","18191",18191d,groupRow,colPrice,
            groupIds.Select(id=>new SqlWriteChange(Target(id,"price"),Raw(id,"price"),SqlWriteValue.From(18191d))).ToArray())};
        var scopes=new List<SqlWriteScopePlan>();
        foreach(var row in qtyRows)
        {
            long id=row.PositionId;decimal next=plan.Extended?Money.FromDouble(reviewed[id].Target!.Value):Money.FromDouble(reviewed[id].Qty)+1m;var input=next.ToString("0.############################",CultureInfo.InvariantCulture);double nativeNext=(double)next;
            Need(!plan.Extended||nativeNext==reviewed[id].Target&&next==Money.FromDouble(reviewed[id].Qty)+1m,"exact reviewed literal target "+id);
            var change=new SqlWriteChange(Target(id,"qty"),Raw(id,"qty"),SqlWriteValue.From(nativeNext));
            // Pure issuing-series eligibility only, no WPF admission bypass or
            // pre-prepared native writer. Actual clicks/Enter own the real tickets.
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation? ticket=null;
            bool projected=next>0m&&next<=NumberText.MaxNumber&&(plan.Extended&&reviewed[id].ExtraBytes>0
                ? suppliers!.TryGetValue(id,out var witness)&&roots!.TryProjectSummarySourceQuantity(tab!,identity!,id,input,physical[id],witness,out ticket)
                : roots!.TryProject(tab!,id,"qty",input,null,out ticket));
            if(!projected||ticket is null||ticket.Previous is not null||!SourceMetadataMatches(ticket,id)||
                ticket.PriceFormulaKey||ticket.Change!=change||!roots.OwnsReservation(tab!,ticket,null)||ticket.Before.ProcurementId!=reviewed[id].Procurement||ticket.Before.Fact.Value is not null||
                ticket.After.ProcurementId!=ticket.Before.ProcurementId||ticket.After.Fact.Value is not null||
                !ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas)||roots.ReservationScope(tab!,ticket) is not {} scope||scopes.Any(s=>s.ConflictsWith(scope)))
            {Console.WriteLine($"{tag}_UNSUPPORTED singleton={id} native_typed_qty=false no_test_write=True");return 3;}
            scopes.Add(scope);steps.Add(new(false,[id],"qty",input,nativeNext,row,colQty,[change]));
        }
        Need(steps.Count==campaignCount&&steps.SelectMany(s=>s.Ids).Distinct().Count()==campaignCount+1&&steps.Skip(1).All(s=>!s.Group&&s.Field=="qty"),"one complete group plus exact independent typed quantities");
        SummaryFourQuad Canonical(CostSummaryRow r)=>new(r.MCost,r.MSell,r.WCost,r.WSell);
        decimal? Amount(string text)
        {
            if(text=="")return 0m; // only the native formatter's exact zero representation
            return decimal.TryParse(text.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var amount)?amount:null;
        }
        SummaryFourQuad? DisplayMoney(EstimateView.SummaryRow row)
        {
            var shown=row.ShownMoney.Value;
            return Amount(shown.MCostText) is {} mc&&Amount(shown.MSellText) is {} ms&&Amount(shown.WCostText) is {} wc&&Amount(shown.WSellText) is {} ws?new(mc,ms,wc,ws):null;
        }
        EstimateView.SummaryRow Footer()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var baselineFooter=DisplayMoney(Footer());Need(baselineFooter==new SummaryFourQuad(13434250.06m,21239976.46m,7553151.18m,0m),"exact reviewed original mounted footer");
        var post=new Dictionary<long,CostSummaryRow>();
        foreach(var step in steps)
        {
            var projected=SqlServerCostSummary.PreparedMoneyRows(owned,step.Ids,step.Changes);
            Need(projected.Count==step.Ids.Length,"exact selected native projected money");
            foreach(var id in step.Ids)
            {
                var before=physical[id];var next=projected[id];var q=step.Group?before.Qty:Money.FromDouble(step.Next);var sale=step.Group?Money.FromDouble(step.Next):before.UPrice;
                if(plan.Extended)
                {
                    var role=reviewed[id];decimal? D(double? value)=>value is double n?Money.FromDouble(n):null;
                    var originalQty=Money.FromDouble(role.Qty);var originalSale=D(role.Sale)??0m;var unitCost=D(role.Plan);
                    var workCost=D(role.WorkCost);var workSell=D(role.WorkSell);
                    var old=new SummaryFourQuad(decimal.Round(originalQty*(unitCost??0m),2,MidpointRounding.ToEven),
                        decimal.Round(originalQty*originalSale,2,owned.RoundClientRows?MidpointRounding.AwayFromZero:MidpointRounding.ToEven),
                        decimal.Round(originalQty*(workCost??0m),2,MidpointRounding.ToEven),decimal.Round(originalQty*(workSell??0m),2,MidpointRounding.ToEven));
                    Need(before.Qty==originalQty&&before.UPrice==originalSale&&before.UCost==unitCost&&before.UWcost==workCost&&before.UWsell==workSell&&
                        Canonical(before)==old,"independent pinned original literal amount "+id);
                }
                var expected=new SummaryFourQuad(decimal.Round(q*(before.UCost??0m),2,MidpointRounding.ToEven),
                    decimal.Round(q*sale,2,owned.RoundClientRows?MidpointRounding.AwayFromZero:MidpointRounding.ToEven),
                    decimal.Round(q*(before.UWcost??0m),2,MidpointRounding.ToEven),decimal.Round(q*(before.UWsell??0m),2,MidpointRounding.ToEven));
                Need(Canonical(next)==expected&&next.Qty==q&&next.UPrice==sale&&post.TryAdd(id,next),"independent exact native rate/qty money arithmetic");
            }
        }
        static string Quartet(SummaryFourQuad? q)=>q is {} value
            ? FormattableString.Invariant($"({value.MC:F2},{value.MS:F2},{value.WC:F2},{value.WS:F2})")
            : "unreadable";
        bool ExactMoney(int accepted,bool report=false)
        {
            var changed=steps.Take(accepted).SelectMany(s=>s.Ids).ToHashSet();var rows=Rows();if(!Partition())return false;
            SummaryFourQuad delta=default;bool ok=true;
            foreach(var row in rows.Where(row=>steps.Any(step=>step.Ids.SequenceEqual(row.MemberIds))))
            {
                SummaryFourQuad expected=default;
                foreach(var id in row.MemberIds)
                {
                    var original=Canonical(physical[id]);var actual=changed.Contains(id)?Canonical(post[id]):original;
                    expected+=actual;delta+=actual-original;
                }
                var displayed=DisplayMoney(row);
                bool match=displayed==expected;
                if(report)Console.WriteLine($"{tag}_PAINT id={row.MemberIds[0]} members={row.MemberIds.Length} exact={match} expected_mc_ms_wc_ws={Quartet(expected)} actual_mc_ms_wc_ws={Quartet(displayed)}");
                ok&=match;
            }
            var expectedFooter=baselineFooter!.Value+delta;
            var shownFooter=DisplayMoney(Footer());
            bool footer=shownFooter==expectedFooter;
            if(report)Console.WriteLine($"{tag}_PAINT footer=True exact={footer} expected_mc_ms_wc_ws={Quartet(expectedFooter)} actual_mc_ms_wc_ws={Quartet(shownFooter)}");
            return ok&&footer;
        }
        if(!plan.Extended)
        {
        var oldA=groupIds.Select(id=>Canonical(physical[id])).Aggregate((a,b)=>a+b);
        var newA=groupIds.Select(id=>Canonical(post[id])).Aggregate((a,b)=>a+b);
        Need(oldA==new SummaryFourQuad(20896m,36360m,7200m,0m)&&newA==new SummaryFourQuad(20896m,36382m,7200m,0m)&&
            Canonical(physical[71171])==new SummaryFourQuad(3297.6m,5496m,0m,0m)&&Canonical(post[71171])==new SummaryFourQuad(6595.2m,10992m,0m,0m)&&
            Canonical(physical[81227])==new SummaryFourQuad(3200m,4830m,0m,0m)&&Canonical(post[81227])==new SummaryFourQuad(6400m,9660m,0m,0m)&&
            Canonical(physical[68663])==new SummaryFourQuad(1000000m,0m,0m,0m)&&Canonical(post[68663])==new SummaryFourQuad(2000000m,0m,0m,0m),"independently reviewed exact selected money arithmetic");
        }
        Need(ExactMoney(0),"original selected mounted four amounts/footer match exact native data");
        bool ExactFields(int count)
        {
            if(!Partition())return false;
            var rows=Rows();
            return steps.Select((step,i)=>MatchesText(step.Field,
                Displayed(rows.Single(row=>row.MemberIds.SequenceEqual(step.Ids)),step.Field),
                (i<count?step.Next:(double)step.Changes[0].Expected.Value!).ToString("R",CultureInfo.InvariantCulture))).All(x=>x);
        }
        Need(ExactFields(0),"all reviewed original displayed fields");
        var pre=Native(allRaw:true);Need(pre.Journal==0&&SqlLinkedFinancialGraph.Same(pre.Graph,initial.Graph)&&pre.Digest==initialAll.Digest&&pre.ExtraSupplierDigest==initialAll.ExtraSupplierDigest,"grouping J0 unchanged");
        Console.WriteLine($"{tag}_PLAN input={campaignCount} groups=1 singleton={campaignCount-1} physical={campaignCount+1} J=0 cells={initial.Graph.Cells.Count} raw_all_sha={initialAll.Digest} collateral_sha={initial.Digest} extra_supplier_sha={initial.ExtraSupplierDigest}");
        (long[] Ids,string Field)[] Reservations()
        {
            var lane=M(S("_scopedCellBurst"),"GroupLane");
            return M(lane,"Reservations") is System.Collections.IEnumerable slots?slots.Cast<object>().Select(r=>((long[])M(r,"MemberIds")!,(string)M(r,"Field")!)).ToArray():[];
        }
        bool ExactPrefix(int count)
        {
            var slots=Reservations();return slots.Length==count&&slots.Select((r,i)=>r.Field==steps[i].Field&&r.Ids.SequenceEqual(steps[i].Ids)).All(x=>x);
        }
        // Observe the actual entered typed tokens, including pending worker
        // preparation tails that cannot have a positive SQL receipt yet.
        bool TypedPrefix(int count,bool latestOnly=false)
        {
            var lane=M(S("_scopedCellBurst"),"GroupLane");
            if(count==0)return lane is null;
            if(M(lane,"Reservations") is not System.Collections.IList slots||
                count>1&&!ReferenceEquals(M(lane,"CompanyBasis"),S("_scopedSummaryFinancial")))return false;
            if(slots.Count!=count||!latestOnly&&!ExactPrefix(count)||M(M(slots[0],"Key"),"Mode") is not SqlCostGroupMode.Same||
                M(slots[0],"FinancialReservation") is not null||M(slots[0],"MemberIds") is not long[] firstIds||!firstIds.SequenceEqual(groupIds)||
                !Equals(M(slots[0],"Field"),"price"))return false;
            for(int i=latestOnly?Math.Max(1,count-1):1;i<count;i++)
                if(M(slots[i],"Key") is not null||M(slots[i],"MemberIds") is not long[] ids||!ids.SequenceEqual(steps[i].Ids)||!Equals(M(slots[i],"Field"),steps[i].Field)||M(slots[i],"FinancialReservation") is not SqlFinancialGraphCommand.FinancialRootSeries.Reservation t||
                    t.Position!=steps[i].Ids[0]||t.Field!="qty"||t.Input!=steps[i].Input||t.Previous is not null||t.Label is not null||
                    t.Before.ProcurementId!=reviewed[t.Position].Procurement||t.Before.Fact.Value is not null||
                    t.After.ProcurementId!=t.Before.ProcurementId||t.After.Fact.Value is not null||
                    !t.Before.Plan.Formulas.Equals(t.After.Plan.Formulas)||t.PriceFormulaKey||t.PendingLabel is not null||
                    !ReferenceEquals(M(slots[i],"FinancialBasis"),S("_scopedSummaryFinancial"))||!roots!.OwnsReservation(tab!,t,null)||t.Change!=steps[i].Changes[0]||
                    !SourceMetadataMatches(t,t.Position))return false;
            return true;
        }
        var samples=steps.Select((step,i)=>new Sample(new Slot(i+1,step.Field,step.Ids[0],true)){Input=step.Input}).ToArray();
        var starts=new long[campaignCount];var readyAt=new long[campaignCount];var enters=new long[campaignCount];var returned=new long[campaignCount];
        var navInitiallyVisible=new bool[campaignCount];var readyViewport=new bool[campaignCount];var navScroll=new double[campaignCount];
        var navLayout=new double[campaignCount];var navDispatch=new double[campaignCount];var navTotal=new double[campaignCount];
        var vBefore=new double[campaignCount];var vAfter=new double[campaignCount];var hBefore=new double[campaignCount];var hAfter=new double[campaignCount];
        var requests=new int[campaignCount];var publishedSource=grid.ItemsSource;
        bool ExactViewportOwner(SummaryFourStep step)=>ReferenceEquals(grid.ItemsSource,publishedSource)&&grid.Items.Contains(step.Row)&&
            step.Column.Visibility==Visibility.Visible&&step.Row.MemberIds.SequenceEqual(step.Ids)&&
            (step.Group?step.Row.IsMerged&&step.Row.PositionId==0:!step.Row.IsMerged&&step.Row.PositionId==step.Ids[0]);
        bool Locate(int i)
        {
            var step=steps[i];var total=Stopwatch.StartNew();var scroller=GridViewportOffsets.FindScrollViewer(grid);
            vBefore[i]=scroller?.VerticalOffset??double.NaN;hBefore[i]=scroller?.HorizontalOffset??double.NaN;
            try
            {
                if(!ExactViewportOwner(step))return false;
                navInitiallyVisible[i]=ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null;
                if(navInitiallyVisible[i])return readyViewport[i]=true;
                for(int pass=0;pass<3&&total.ElapsedMilliseconds<=250&&!Failed()&&ExactViewportOwner(step);pass++)
                {
                    requests[i]++;long begun=Stopwatch.GetTimestamp();
                    if(pass>0&&grid.ItemContainerGenerator.ContainerFromItem(step.Row) is DataGridRow actual&&ReferenceEquals(actual.Item,step.Row))actual.BringIntoView();
                    grid.ScrollIntoView(step.Row,step.Column);navScroll[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    begun=Stopwatch.GetTimestamp();grid.UpdateLayout();navLayout[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)return readyViewport[i]=true;
                    if(pass==2||total.ElapsedMilliseconds>250)break;
                    begun=Stopwatch.GetTimestamp();var frame=new DispatcherFrame();var timer=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
                    timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
                    navDispatch[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)return readyViewport[i]=true;
                }
                return false;
            }
            finally{navTotal[i]=total.Elapsed.TotalMilliseconds;vAfter[i]=scroller?.VerticalOffset??double.NaN;hAfter[i]=scroller?.HorizontalOffset??double.NaN;}
        }
        int attempted=0,accepted=0,locatorFailed=0;bool blocked=false,preAckMoney=false,dwellLimit=false;long fenceStarted=0,fenceEnded=0,release=0,holdStarted=0;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@doc
                    AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0
                    AND EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id AND pr.id=@pr
                        AND pr.supplier_id=@supplier AND pr.cost_price IS NULL);
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                var sys=hold.Parameters.Add("@sys",SqlDbType.BigInt);var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                var proc=hold.Parameters.Add("@pr",SqlDbType.BigInt);var supplier=hold.Parameters.Add("@supplier",SqlDbType.BigInt);
                foreach(var id in groupIds)
                {var role=reviewed[id];idParam.Value=id;sys.Value=role.System;proc.Value=role.Procurement!.Value;supplier.Value=role.Supplier!.Value;Need(Convert.ToInt64(hold.ExecuteScalar())==id,"exact first retained group native held row");}
                using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,Session=session,Plan=steps.Select(s=>new{s.Group,s.Ids,s.Field}).ToArray()});marker.Flush(true);}
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                holdStarted=Stopwatch.GetTimestamp();
                for(int i=0;i<steps.Count;i++)
                {
                    if(Failed())break;
                    if(plan.Extended&&Stopwatch.GetElapsedTime(holdStarted).TotalMilliseconds>=plan.MaxHoldInputMs){dwellLimit=true;break;}
                    starts[i]=Stopwatch.GetTimestamp();if(!Locate(i)){locatorFailed=i+1;break;}
                    int k=i;attempted++;
                    bool ok=Gesture(grid,steps[k].Row,steps[k].Column,samples[k],()=>readyAt[k]=Stopwatch.GetTimestamp(),requireVisible:true,enterStarting:()=>enters[k]=Stopwatch.GetTimestamp());
                    returned[k]=Stopwatch.GetTimestamp();
                    int n=plan.Long&&M(M(S("_scopedCellBurst"),"GroupLane"),"Reservations") is System.Collections.ICollection heldSlots?heldSlots.Count:Reservations().Length;
                    if(!ok){Need(n==accepted&&ExactPrefix(accepted),"refused input did not create an unknown reservation");break;}
                    accepted++;Need(n==accepted&&TypedPrefix(accepted,latestOnly:plan.Long)&&History().Length==0,"exact actual entered typed reservation prefix "+accepted);
                    if(i==0)
                    {
                        // Deliberate first real SQL fence only. Later applications
                        // are all actual Enter gestures, never per-cell idle waits.
                        fenceStarted=Stopwatch.GetTimestamp();var fence=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,"first actual native group SQL blocked");
                        fenceEnded=Stopwatch.GetTimestamp();
                        var slots=(M(M(S("_scopedCellBurst"),"GroupLane"),"Reservations") as System.Collections.IEnumerable)?.Cast<object>().ToArray();
                        Need(blocked&&!Failed()&&TypedPrefix(1)&&History().Length==0&&slots is [var firstSlot]&&
                            M(firstSlot,"Prepared") is SqlWritePreparedCommand aw&&
                            aw.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(groupIds)&&
                            aw.Intent.Changes.Count==4&&aw.Intent.Changes.Where(c=>c.Target.Field=="price").OrderBy(c=>c.Target.Id).SequenceEqual(steps[0].Changes.OrderBy(c=>c.Target.Id))&&
                            aw.Intent.Changes.Where(c=>c.Target.Field=="formula_price").All(c=>c.Expected.Value is null&&c.Desired.Value is null),
                            "real already issued held native A group writer before next editor");
                    }
                }
                if(accepted==0)
                {Need(!Failed()&&Idle()&&S("_scopedCellBurst") is null&&S("_scopedWritePending") is false&&History().Length==0&&Native(allRaw:true) is var untouched&&untouched.Journal==0&&untouched.Digest==initialAll.Digest&&untouched.ExtraSupplierDigest==initialAll.ExtraSupplierDigest,"first not admitted and no unknown SQL");Console.WriteLine($"{tag}_NOT_EXERCISED attempts={attempted} locator={locatorFailed} first_reason={samples[0].Reason} J0");return 3;}
                Need(blocked&&!Failed()&&ExactPrefix(accepted)&&TypedPrefix(accepted)&&History().Length==0,"known complete entered prefix while held");
                // Post-input money verification is measured separately, never
                // a wait inserted between consecutive user inputs.
                var paint=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||(preAckMoney=ExactMoney(accepted)&&ExactFields(accepted))||paint.ElapsedMilliseconds>3000||plan.Extended&&Stopwatch.GetElapsedTime(holdStarted).TotalMilliseconds>=plan.MaxHoldInputMs+3000,"actual held entered group and all singleton money");
                // Numeric evidence only AFTER all timed user gestures. Recheck
                // actual merged/footer and any mismatching singleton while J0.
                preAckMoney&=ExactMoney(accepted,report:true)&&ExactFields(accepted);
                var pendingSlots=(M(M(S("_scopedCellBurst"),"GroupLane"),"Reservations") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
                var issued=(M(S("_scopedCellBurst"),"Accepted") as System.Collections.IEnumerable)?.Cast<object>().Count()??0;
                Console.WriteLine($"{tag}_HELD_MONEY exact={preAckMoney} elapsed_ms={paint.Elapsed.TotalMilliseconds:F2} local_reservations={pendingSlots.Length} prepared={pendingSlots.Count(slot=>M(slot,"Prepared") is SqlWritePreparedCommand)} issued={issued}");
                var heldNative=Native(allRaw:true);Need(Convert.ToInt32(inspect.ExecuteScalar())>0&&heldNative.Journal==0&&SqlLinkedFinancialGraph.Same(heldNative.Graph,initial.Graph)&&
                    heldNative.Digest==initialAll.Digest&&heldNative.ExtraSupplierDigest==initialAll.ExtraSupplierDigest&&ExactPrefix(accepted)&&TypedPrefix(accepted)&&History().Length==0&&!Failed(),"real J0 exact known preACK typed reservations and native graph");
            }
            finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        double Ms(long a0,long a1)=>a0>0&&a1>=a0?Stopwatch.GetElapsedTime(a0,a1).TotalMilliseconds:double.NaN;
        for(int i=0;i<attempted;i++)
        {
            var sample=samples[i];Console.WriteLine($"{tag}_INPUT index={i+1} field={sample.Slot.Field} ready={sample.Ready} committed={sample.Committed} reason={sample.Reason} initial_visible={navInitiallyVisible[i]} viewport_ready={readyViewport[i]} requests={requests[i]} scroll_ms={navScroll[i]:F2} layout_ms={navLayout[i]:F2} dispatcher_ms={navDispatch[i]:F2} nav_total_ms={navTotal[i]:F2} v_before={vBefore[i]:F2} v_after={vAfter[i]:F2} h_before={hBefore[i]:F2} h_after={hAfter[i]:F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2} previous_enter_to_editor_ms={(i>0?Ms(enters[i-1],readyAt[i]):double.NaN):F2} previous_return_to_editor_ms={(i>0?Ms(returned[i-1],readyAt[i]):double.NaN):F2}");
        }
        if(plan.Extended)Console.WriteLine($"{tag}_HELD_DURATION total_ms={Ms(holdStarted,release):F2} dwell_limit={dwellLimit}");
        Console.WriteLine($"{tag}_PREACK actual_sql_wait={blocked} attempted={attempted} accepted={accepted} locator_failed={locatorFailed} J=0 explicit_fence_ms={Ms(fenceStarted,fenceEnded):F2}");
        Wait(()=>TerminalReady(accepted,0),"exact admitted forward prefix");long settled=Stopwatch.GetTimestamp();Console.WriteLine(tag+"_TERMINAL "+ReadyBits());
        SqlLinkedFinancialGraph.Snapshot Expected(int count)
        {var image=initial.Graph;foreach(var change in steps.Take(count).SelectMany(s=>s.Changes))image=image.ProjectCell(change);return image;}
        var seen=new HashSet<Guid>();long lastCommitVersion=0;
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var step=steps[i];var intent=h.Command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,h.Result);
            var expected=step.Changes.OrderBy(c=>c.Target.Id).SelectMany(change=>
            {
                var id=change.Target.Id;var map=Raw(id,"formulas");var formula=step.Group?SqlFormulaKeyEvidence.Read(map,step.Field):map;
                return new[]{new SqlWriteAppliedChange(Target(id,step.Group?"formula_price":"formulas"),formula,formula),
                    new SqlWriteAppliedChange(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)};
            }).ToArray();
            Need(seen.Add(intent.OperationId)&&!h.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(intent.AtomicGroupId is not null)==step.Group&&
                (step.Group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(step.Ids):
                    h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&receipt.Changes.SequenceEqual(expected),"exact typed own operation receipt");
            // A src-only quantity has exact native expected metadata under the
            // existing writer lock, in both forward and inverse. It never writes
            // extra_json or area_manual, and the raw owner packet below verifies
            // unchanged bytes for every reviewed role after each inverse.
            if(plan.Extended&&!step.Group&&reviewed[step.Ids[0]].ExtraBytes>0)
            {
                var id=step.Ids[0];var raw=nativeIdentity.Rows[id];
                Need(intent.Expectations.Any(x=>x.Target==Target(id,"extra_json")&&x.Expected.Equals(raw.Extra))&&
                    intent.Expectations.Any(x=>x.Target==Target(id,"area_manual")&&x.Expected.Value is null)&&
                    intent.Changes.Count==2&&intent.Changes.All(x=>x.Target.Id==id&&(x.Target.Field is "qty" or "formulas")&&x.Target.Entity==SqlWriteEntity.Position),
                    "actual exact source-only qty guarded metadata (not a write target) "+id);
            }
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,intent,h.Result);
            // Authoritative native CT order, not a local stack order or timestamp.
            using var ordered=new SqlCommand("""
                SELECT SYS_CHANGE_VERSION,SYS_CHANGE_OPERATION FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,0) c
                WHERE c.operation_id=@op;
                """,conn,tx);
            ordered.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
            using var feed=ordered.ExecuteReader();
            Need(feed.Read()&&feed.GetInt64(0)>lastCommitVersion&&feed.GetString(1)=="I","actual own strictly ascending SQL commit order");
            lastCommitVersion=feed.GetInt64(0);Need(!feed.Read(),"exact single CT journal key");feed.Close();tx.Commit();
        }
        bool MountedSuppliers()
        {
            if(S("_costSummaryData") is not CostSummaryData current||S("_scopedSummarySuppliers") is not IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> now)return false;
            if(plan.Extended&&(S("_scopedEstimateIdentity") is not SqlEstimateIdentityOriginal currentIdentity||
                currentIdentity.Owner!=opening.Identity||reviewedRoles.Any(role=>!currentIdentity.Rows.TryGetValue(role.Id,out var row)||
                    row.Manual.Value is not null||!row.Extra.Equals(nativeIdentity.Rows[role.Id].Extra)||!LiteralExtraMatches(role,row.Extra.Value))))return false;
            var byId=current.Rows.ToDictionary(r=>r.Id);
            return reviewedRoles.All(role=>byId.TryGetValue(role.Id,out var row)&&row.NativeProcurementId==role.Procurement&&
                row.NativeCostValues is {SupplierKnown:true} costs&&costs.SupplierId==role.Supplier&&!row.Fact&&row.FactPrice is null&&
                (role.Procurement is null?row.Supplier.Length==0:now.TryGetValue(role.Id,out var witness)&&
                    witness.MatchesPublishedRow(row)&&witness.ProcurementId==role.Procurement&&witness.SupplierId==role.Supplier&&
                    witness.Source==procurement[role.Id].Source&&witness.SupplierName==procurement[role.Id].Name&&witness.NativeInvoiceFact is null));
        }
        // P1 native-vs-mounted oracle detail only AFTER that exact operation
        // settles. A rounded amount match cannot hide a missing native cost or
        // supplier sidecar. Never loosen MountedSuppliers/ExactFields/ExactMoney.
        void ReportHistoryMounted(SummaryFourNative native,int left,int journal,bool suppliersExact,bool fieldsExact,bool moneyExact)
        {
            var current=S("_costSummaryData") as CostSummaryData;
            var witnessSet=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
            var currentIdentity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            var currentPlans=S("_scopedSummaryPlans") as IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>;
            var tabSeries=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            var parentSeries=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
            var tabOriginal=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
            var parentOriginal=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
            bool ownerExact=currentIdentity?.Owner==opening.Identity;
            Console.WriteLine($"{tag}_MOUNT_ORACLE J={journal} remaining={left} data={current is not null} supplier_set={witnessSet is not null} identity_owner={ownerExact} suppliers_exact={suppliersExact} fields_exact={fieldsExact} money_exact={moneyExact}");
            var displayedRows=Rows();
            foreach(var role in reviewedRoles)
            {
                long id=role.Id;var copies=current?.Rows.Where(r=>r.Id==id).Take(2).ToArray()??[];
                var row=copies.Length==1?copies[0]:null;var costs=row?.NativeCostValues;var sale=row?.NativeSaleValues;
                var witness=witnessSet?.GetValueOrDefault(id);var nativeRow=currentIdentity?.Rows.GetValueOrDefault(id);
                bool extraExact=ownerExact&&nativeRow is not null&&nativeRow.Extra.Equals(nativeIdentity.Rows[id].Extra)&&LiteralExtraMatches(role,nativeRow.Extra.Value);
                bool manualNull=nativeRow is {Manual.Value:null};
                var step=steps.Single(x=>x.Ids.Contains(id));
                var mounted=displayedRows.SingleOrDefault(r=>r.MemberIds.SequenceEqual(step.Ids));
                bool fieldExact=mounted is not null&&native.Graph.Cells[Target(id,step.Field)].Value is double shownValue&&
                    MatchesText(step.Field,Displayed(mounted,step.Field),shownValue.ToString("R",CultureInfo.InvariantCulture));
                bool qtyExact=sale is {} sa&&sa.MatchesSaleBefore("qty",native.Graph.Cells[Target(id,"qty")]);
                bool retailExact=sale is {} sb&&sb.MatchesSaleBefore("price",native.Graph.Cells[Target(id,"price")]);
                bool planExact=costs is {} cp&&cp.MatchesBefore("purchase_price",native.Graph.Cells[Target(id,"purchase_price")]);
                bool factExact=costs is {} cf&&cf.MatchesBefore("cost_price",SqlWriteValue.From(null));
                bool workExact=costs is {} cw&&cw.MatchesBefore("work_cost",native.Graph.Cells[Target(id,"work_cost")])&&
                    cw.MatchesBefore("work_sell",native.Graph.Cells[Target(id,"work_sell")]);
                bool procurementExact=row is not null&&row.ProcurementIdentityKnown&&row.NativeProcurementId==role.Procurement;
                bool supplierKnown=costs is {SupplierKnown:true};bool supplierIdExact=costs is {} cs&&cs.SupplierId==role.Supplier;
                bool rowFactNull=row is {Fact:false,FactPrice:null};bool componentsExact=row?.NativeComponents is {Complete:true,Count:0};
                bool witnessMatches=row is not null&&witness?.MatchesPublishedRow(row)==true;
                bool witnessRefExact=role.Procurement is null?row?.Supplier.Length==0:
                    witness is not null&&witness.ProcurementId==role.Procurement&&witness.SupplierId==role.Supplier&&
                    witness.Source==procurement[id].Source&&witness.SupplierName==procurement[id].Name&&witness.NativeInvoiceFact is null;
                var tabOperand=tabSeries?.Operands.GetValueOrDefault(id);var parentOperand=parentSeries?.Operands.GetValueOrDefault(id);
                bool rootOperandsExact=tabOperand is not null&&parentOperand is not null&&SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,tabOperand);
                bool planReferenceExact=tabOperand is not null&&ReferenceEquals(currentPlans?.GetValueOrDefault(id),tabOperand);
                bool tabCan=tabOriginal is not null&&tabSeries?.CanReserve(tabOriginal,id,step.Field)==true;
                bool parentCan=parentOriginal is not null&&parentSeries?.CanReserve(parentOriginal,id,step.Field)==true;
                Console.WriteLine($"{tag}_MOUNT_ROLE J={journal} id={id} field={step.Field} row_exact={row is not null} field_exact={fieldExact} native_sale={sale is not null} native_qty={qtyExact} native_retail={retailExact} native_cost={costs is not null} cost_plan={planExact} cost_fact={factExact} cost_work={workExact} components={componentsExact} procurement_exact={procurementExact} supplier_known={supplierKnown} supplier_id_exact={supplierIdExact} fact_null={rowFactNull} witness_required={role.Procurement.HasValue} witness_present={witness is not null} witness_matches={witnessMatches} witness_role_exact={witnessRefExact} identity_row={nativeRow is not null} identity_extra={extraExact} identity_manual_null={manualNull} root_operands={rootOperandsExact} plans_ref={planReferenceExact} tab_can={tabCan} parent_can={parentCan}");
            }
        }
        bool allMountedExact=true;
        void Readback(int left,int journal)
        {
            var native=Native();bool fields=ExactFields(left);
            Need(native.Journal==journal&&native.Digest==initial.Digest&&SqlLinkedFinancialGraph.Same(Expected(left),native.Graph)&&
                native.ExtraSupplierDigest==initial.ExtraSupplierDigest&&native.Cursor.Version>=lastCommitVersion&&S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(native.Cursor)&&Partition(),
                "full graph/collateral and completed mounted owner");
            bool mounted;
            if(plan.HistoryContour)
            {
                bool suppliers=MountedSuppliers(),money=ExactMoney(left);
                mounted=suppliers&&fields&&money;
                try { ReportHistoryMounted(native,left,journal,suppliers,fields,money); }
                catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or KeyNotFoundException or OverflowException)
                {
                    // A read-only diagnostic cannot strand a known native
                    // history prefix. Keep restoring and mark the oracle RED.
                    Console.WriteLine($"{tag}_MOUNT_ORACLE_DETAIL_UNAVAILABLE J={journal} type={ex.GetType().Name}");
                    mounted=false;
                }
            }
            else mounted=MountedSuppliers()&&fields&&ExactMoney(left);
            allMountedExact&=mounted;
            if(!mounted)ExactMoney(left,report:true);
            // Exact known native receipts/full graph allow only our toolbar Undo
            // if display is wrong; final result never passes a mismounted frame.
            Console.WriteLine($"{tag}_NATIVE remaining={left} J={journal} cells={native.Graph.Cells.Count} collateral=True mounted_exact={mounted} retained_proc={procurement.Count} vacant={reviewedRoles.Count(r=>r.Procurement is null)}");
        }
        var forward=History();for(int i=0;i<accepted;i++)VerifyReceipt(forward[i],i,false);Readback(accepted,accepted);
        int expectedJournal=2*accepted,ownUndo=accepted,ownRedo=0;
        bool fullHistoryContour=plan.HistoryContour&&accepted==campaignCount&&attempted==campaignCount&&!dwellLimit&&
            locatorFailed==0&&preAckMoney&&allMountedExact;
        var historyWindows=new List<SummarySameQtyHistoryWindow>();
        if(fullHistoryContour)
        {
            int journal=accepted,left=accepted;
            ownUndo=0;
            void HistoryStep(int stepIndex,bool inverse,bool expectSparse)
            {
                var step=steps[stepIndex];var buttonName=inverse?"UndoButton":"RedoButton";int after=inverse?left-1:left+1;
                Need(TerminalReady(left,accepted-left)&&after>=0&&after<=accepted&&
                    stepIndex==(inverse?left-1:left)&&page.FindName(buttonName) is Button {IsEnabled:true,IsVisible:true}&&
                    GridEditInteraction.EditingCellContent(grid) is null,"actual own settled matching toolbar history action");
                var source=History(inverse?"_scopedUndo":"_scopedRedo");
                Need(source.Length>0,"own real history source");
                var previous=source[^1];var confirmed=SqlWriteReceipt.RequireConfirmed(session,previous.Command.Intent,previous.Result);
                var nonFormula=confirmed.Changes.Where(c=>c.Target.Field==step.Field).OrderBy(c=>c.Target.Id).ToArray();
                var expected=step.Changes.OrderBy(c=>c.Target.Id).Select(change=>
                    new SqlWriteAppliedChange(change.Target,inverse?change.Expected:change.Desired,inverse?change.Desired:change.Expected)).ToArray();
                Need(nonFormula.SequenceEqual(expected),"actual current top history receipt owns exactly this direction and selector");
                long started=Stopwatch.GetTimestamp();
                ((Button)page.FindName(buttonName)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(()=>TerminalReady(after,accepted-after),"exact own toolbar "+(inverse?"Undo":"Redo")+" "+(journal+1));
                long settledHistory=Stopwatch.GetTimestamp();
                var destination=History(inverse?"_scopedRedo":"_scopedUndo");
                Need(destination.Length>0,"actual own receipt destination");
                VerifyReceipt(destination[^1],stepIndex,inverse);
                journal++;left=after;if(inverse)ownUndo++;else ownRedo++;
                Readback(left,journal);long oracleEnd=Stopwatch.GetTimestamp();
                historyWindows.Add(new(journal,step.Ids[0],inverse,expectSparse,started,settledHistory,oracleEnd));
                Console.WriteLine($"{tag}_HISTORY J={journal} field={step.Field} target={step.Ids[0]} undo={inverse} expect_sparse={expectSparse} start_qpc={started} terminal_qpc={settledHistory} oracle_end_qpc={oracleEnd} frequency={Stopwatch.Frequency} terminal_ms={Ms(started,settledHistory):F2} independent_oracle_ms={Ms(settledHistory,oracleEnd):F2}");
            }
            // Only own legal stack actions. All active state remains a prefix,
            // so the exact existing native graph oracle also covers Redo.
            HistoryStep(3,true,false);  // V vacant: existing full history fallback
            HistoryStep(2,true,true);HistoryStep(2,false,true);HistoryStep(2,true,true); // E retained, no src
            HistoryStep(1,true,true);HistoryStep(1,false,true);HistoryStep(1,true,true); // S retained source metadata
            HistoryStep(0,true,false); // A actual complete group: existing full fallback
            Need(left==0&&journal==12&&ownUndo==6&&ownRedo==2,"exact complete own history action contour");
            expectedJournal=journal;
        }
        else
        {
            // A failed/partial forward contour NEVER executes another input or
            // a speculative redo. Restore only the known exact admitted prefix.
            for(int i=accepted-1;i>=0;i--)
            {
                Need(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
                ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                int left=i;Wait(()=>TerminalReady(left,accepted-left),"exact own toolbar Undo "+(accepted-left));
                VerifyReceipt(History("_scopedRedo")[^1],i,true);Readback(i,2*accepted-i);
            }
        }
        var restored=Native(allRaw:true);Need(restored.Journal==expectedJournal&&restored.Cursor.Version>=lastCommitVersion&&seen.Count==expectedJournal&&restored.Digest==initialAll.Digest&&restored.ExtraSupplierDigest==initialAll.ExtraSupplierDigest&&SqlLinkedFinancialGraph.Same(restored.Graph,initial.Graph),"full exact raw and financial restoration");
        // Marker checking cannot prevent the known native restoration above.
        // No positive result based solely on a successful amount roundtrip.
        bool historyTraceExact=!plan.HistoryContour||fullHistoryContour&&VerifySummarySameQtyHistoryTrace(historyWindows);
        if(plan.HistoryContour)Console.WriteLine($"{tag}_TRACE_VERDICT exact={historyTraceExact} history_windows={historyWindows.Count} native_exact_restoration=True");
        string Stat(IEnumerable<double> numbers){var v=numbers.Where(double.IsFinite).Order().ToArray();return v.Length==0?"n=0":$"n={v.Length} p50={v[(int)Math.Ceiling(v.Length*.50)-1]:F2} p95={v[(int)Math.Ceiling(v.Length*.95)-1]:F2} max={v[^1]:F2}";}
        var indices=Enumerable.Range(0,accepted).ToArray();var warm=indices.Skip(2).ToArray(); // first->second deliberate fence excluded
        Console.WriteLine(tag+"_TIMING warm_enter "+Stat(indices.Skip(1).Select(i=>samples[i].EnterMs))+" next_enter_to_editor "+Stat(warm.Select(i=>Ms(enters[i-1],readyAt[i])))+
            " next_return_to_editor "+Stat(warm.Select(i=>Ms(returned[i-1],readyAt[i])))+" visible_next "+Stat(warm.Where(i=>navInitiallyVisible[i]).Select(i=>Ms(enters[i-1],readyAt[i])))+
            " offscreen_next "+Stat(warm.Where(i=>!navInitiallyVisible[i]).Select(i=>Ms(enters[i-1],readyAt[i])))+" vertical_changed="+indices.Count(i=>vAfter[i]!=vBefore[i])+" horizontal_changed="+indices.Count(i=>hAfter[i]!=hBefore[i]));
        string result=accepted==campaignCount&&attempted==campaignCount&&locatorFailed==0&&!dwellLimit&&preAckMoney&&allMountedExact&&historyTraceExact?"PASS":
            plan.HistoryContour&&fullHistoryContour&&!historyTraceExact?"RED_HISTORY_TRACE":accepted<campaignCount&&attempted>accepted&&samples[attempted-1].Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED";
        if(plan.HistoryContour)Console.WriteLine($"{result} {tag} attempted={attempted} accepted={accepted} total={campaignCount} J={restored.Journal} own_undo={ownUndo} own_redo={ownRedo} history_trace={historyTraceExact} full_raw_restored=True all_mounted_exact={allMountedExact} preack_money={preAckMoney} settle_after_release_ms={Ms(release,settled):F2}");
        else Console.WriteLine($"{result} {tag} attempted={attempted} accepted={accepted} total={campaignCount} J={restored.Journal} own_undo={accepted} full_raw_restored=True all_mounted_exact={allMountedExact} preack_money={preAckMoney} settle_after_release_ms={Ms(release,settled):F2}");
        return result=="PASS"?0:1;
    }
}
