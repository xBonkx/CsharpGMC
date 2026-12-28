using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Actual TVINS Summary Same: standalone source-provenance singleton qty,
// own Undo, then distinct source-provenance qty -> merged price before ACK.
// One fresh image, no old selector replay; all six own receipts and raw restoration.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySameSrcIdleReverseFlag="GMC_INPUT_SUMMARY_SAME_SRC_IDLE_REVERSE";
    internal const string SummarySameSrcIdleReverseManifest="GMC_INPUT_SUMMARY_SAME_SRC_IDLE_REVERSE_MANIFEST";
    private const int SummarySrcIdleReverseDoc=20066;
    // Independent fresh official target, native J0/CT0 and original graph
    // verified after normalization/setup; no prior consumed fixture is valid.
    private const string SummarySrcIdleReverseDb="GmcSmetaPilot_Test_Dot_SummarySameSrcSnapshot_20261229A";
    private static readonly Guid SummarySrcIdleReverseGuid=Guid.Parse("5fa4bc35-ec0e-4738-b7ea-2f3315f01185");
    private const string SummarySrcIdleReverseDeployment="9cd3c95c4cd04c14b5f13bf76c5a60dc";
    private static readonly Guid SummarySrcIdleReverseEpoch=Guid.Parse("360c9671-c169-46f9-9eb4-11e62483bb81");
    private const string SummarySrcIdleReverseTargetFile="summarySameSrcSnapshot20261229A-target.json";
    private const string SummarySrcIdleReverseTargetSha="997172447881250CEF3DAB606652EF3AA4DD45ECA37EC23D5F4DF1BECF1B9D85";
    private const string SummarySrcIdleReverseManifestSha="E8DB091D6350B841D9C5AE27406F9240A2FBD8B9B2A183A4277723BBB8653423";
    private static readonly long[] SummarySrcIdleReverseA=[81191,81192];
    private const long SummarySrcIdleReverseB=57969, SummarySrcIdleReverseC=57966;
    private const double SummarySrcIdleReverseSaleBefore=18180d,SummarySrcIdleReverseSaleAfter=18191d;
    private sealed record SrcIdleReverseReviewed(long Id,long System,long Catalog,long Procurement,long Supplier,
        string KeySha,double Qty,double Sale,double Plan,double? WorkCost,double? WorkSell,double? WorkPrice,
        string NameSha,string SupplierSha,int ExtraBytes,string ExtraSha);
    private const string SrcUnitSha="16AC2A6104B1D574AE708935212F4B7CB58B94E35343D0D321EA0C9CBFAD59A6";
    // Independently reviewed original archive owner, complete Same keys and
    // raw UTF16 SHA. Both distinct src positions previously eligible through
    // the group-first thirty-input native route; neither is an invented row.
    private static readonly SrcIdleReverseReviewed[] SrcIdleReverseReviewedRoles=[
        new(81191,32559,65205,4618,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,"DCDCDB44167CBEBEBBD14BBFC5C560B1224B8F8914075F8268CD0B4DFA28284F","46E1A3BF641898749BC562BD60F24C91316E49913970E05AD3833D666EBE0A48",0,"E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855"),
        new(81192,32560,65205,4619,30,"E64E9102F35AD5B53FDF401B2AADB545352BCE05F4EB9C3337B8BEA8E5B09095",1d,18180d,10448d,3600d,null,null,"DCDCDB44167CBEBEBBD14BBFC5C560B1224B8F8914075F8268CD0B4DFA28284F","46E1A3BF641898749BC562BD60F24C91316E49913970E05AD3833D666EBE0A48",0,"E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855"),
        new(57969,32562,55181,4271,3,"1449D0136E6D7DDA27B7F01D67B94CA6A55CAA44970F9B07F566181BD71E21FD",1d,1648d,824d,500d,null,null,"5828C2AAE292D61975A44E3A36026602C1A265DEDAE1F0ADDC02C1B80613B796","E910B947C848B32F87A02633DF96093D019F1F7D7762AC09E60836C6F934165E",476,"9A097DCDF8E97883F3CB43A351ACCB821482B04EA9357E5224818945919C2AF0"),
        new(57966,32562,55190,4270,3,"A655E77B1CE60B77510CCEFACCA04E595FA303110BEB9C5DDF92D79147E0508C",3d,1120d,560d,500d,null,null,"CE776526F4B004BAFDAC313DA8C13B765C3DCCEFE8EBB4707E2203CDE4D76451","E910B947C848B32F87A02633DF96093D019F1F7D7762AC09E60836C6F934165E",476,"A671022DB44D14B0E5CE4043C54AFB3AC0B8D6F4598AB68074D0A407A1B1FFC5")
    ];
    private sealed record SummarySrcIdleReverseFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","summary-same-src-idle-reverse-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummarySrcIdleReverseNative(SqlLinkedFinancialGraph.Snapshot Graph,SqlWriteFeedCursor Cursor,long Journal,string Digest,string ExtraSupplierDigest);
    private static void SummarySrcIdleReverseNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_SRC_IDLE_REVERSE "+why+"; no replay");}
    private static SummarySrcIdleReverseFixture SummarySrcIdleReverseTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var path=Path.Combine(root,"summarySameSrcIdleReverseFresh-reviewed-manifest.json");
        var requested=E(SummarySameSrcIdleReverseManifest);
        var expected=new SummarySrcIdleReverseFixture(SummarySrcIdleReverseDb,"localhost",SummarySrcIdleReverseGuid,SummarySrcIdleReverseDeployment,SummarySrcIdleReverseEpoch);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameSrcIdleReverseFlag,SummarySameSrcIdleReverseManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummarySrcIdleReverseNeed(expected.Database.Length>0&&expected.DatabaseGuid!=Guid.Empty&&expected.Epoch!=Guid.Empty&&
            expected.Deployment.Length==32&&SrcIdleReverseReviewedRoles.Length==4&&SummarySrcIdleReverseTargetSha.Length==64&&
            E(SummarySameSrcIdleReverseFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==SummarySrcIdleReverseDoc&&E("GMC_COST_DOCUMENT")=="20066"&&
            Path.IsPathFullyQualified(requested)&&string.Equals(Path.GetFullPath(requested),path,StringComparison.OrdinalIgnoreCase)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact independently pinned fixture and selector");
        var descriptor=File.ReadAllBytes(Path.Combine(root,SummarySrcIdleReverseTargetFile));
        SummarySrcIdleReverseNeed(descriptor.Length==508&&Convert.ToHexString(SHA256.HashData(descriptor))==SummarySrcIdleReverseTargetSha,"exact official fresh target bytes");
        using var target=JsonDocument.Parse(descriptor);
        var manifestBytes=File.ReadAllBytes(path);
        SummarySrcIdleReverseNeed(manifestBytes.Length==1485&&Convert.ToHexString(SHA256.HashData(manifestBytes))==SummarySrcIdleReverseManifestSha,
            "exact independently reviewed fresh manifest bytes");
        using var manifest=JsonDocument.Parse(manifestBytes);string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var f=new SummarySrcIdleReverseFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")));
        var cs=new SqlConnectionStringBuilder(connection);
        var sourceConnection=new SqlConnectionStringBuilder(target.RootElement.GetProperty("ConnectionString").GetString());
        SummarySrcIdleReverseNeed(f==expected&&f.Database==cs.InitialCatalog&&f.DataSource=="localhost"&&f.DataSource==cs.DataSource&&
            f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&
            cs.IntegratedSecurity&&f.Deployment==E("GMC_COST_DEPLOYMENT")&&
            target.RootElement.GetProperty("Database").GetString()==f.Database&&target.RootElement.GetProperty("DatabaseGuid").GetGuid()==f.DatabaseGuid&&
            sourceConnection.InitialCatalog==f.Database&&sourceConnection.DataSource==f.DataSource&&sourceConnection.IntegratedSecurity&&
            Pin("TargetSha")==SummarySrcIdleReverseTargetSha&&Pin("TargetDescriptor")==SummarySrcIdleReverseTargetFile&&
            Pin("RawGraphSha")=="3B36C98ED26729EEF1D53D53A2B1010615AFF38F0E562CE4EBDC86BF766E18E5"&&Pin("SourceBakSha")=="4415A67C349CEC64AC6B35FCE3A2A004D5057C5F2498BB9569B1E03B763BD1AB"&&
            manifest.RootElement.GetProperty("Document").GetInt32()==20066&&manifest.RootElement.GetProperty("Object").GetInt64()==10016&&
            manifest.RootElement.GetProperty("Company").GetInt64()==2&&manifest.RootElement.GetProperty("Journal").GetInt64()==0&&
            manifest.RootElement.GetProperty("CT").GetInt64()==0&&
            manifest.RootElement.GetProperty("Standalone").GetInt64()==SummarySrcIdleReverseC&&
            manifest.RootElement.GetProperty("Reverse").GetInt64()==SummarySrcIdleReverseB&&
            manifest.RootElement.GetProperty("Group").EnumerateArray().Select(e=>e.GetInt64()).SequenceEqual(SummarySrcIdleReverseA)&&
            !File.Exists(f.Marker),"exact unused dedicated fresh manifest");
        return f;
    }
    internal static void RequireSummarySameSrcIdleReverseTarget(string connection,int document)=>_ = SummarySrcIdleReverseTarget(connection,document);
    internal static int RunSummarySameSrcIdleReverse(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SummarySrcIdleReverseTarget(connection,document);
        SummarySrcIdleReverseNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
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
            var timer=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||done()||timer.ElapsedMilliseconds>25000,operation);
            if(Failed()||!done())Console.WriteLine("SUMMARY_SAME_SRC_IDLE_REVERSE_WAIT_FAILURE "+operation.Replace(' ','_')+" "+ReadyBits());
            SummarySrcIdleReverseNeed(!Failed()&&done(),operation+" settled owner is not proved");
        }
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var edited=SummarySrcIdleReverseA.ToDictionary(id=>id,_=>"price");edited.Add(SummarySrcIdleReverseB,"qty");edited.Add(SummarySrcIdleReverseC,"qty");
        var reviewed=SrcIdleReverseReviewedRoles.ToDictionary(role=>role.Id);
        string RawSha(object? value)=>value is string text?Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text))):"";
        bool ExtraMatches(SrcIdleReverseReviewed role,object? value)=>
            value is string text&&Encoding.Unicode.GetByteCount(text)==role.ExtraBytes&&RawSha(text)==role.ExtraSha&&
            (role.ExtraBytes==0?Area.EmptyExtra(text):SqlSummarySameNumericSelection.SourceOnlyQuantityExtra(SqlWriteValue.From(text)));
        SummarySrcIdleReverseNative Native(bool allRaw=false)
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
            SummarySrcIdleReverseNeed(check.ExecuteScalar() is true,"actual SQL pin");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            SummarySrcIdleReverseNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==fixture.Epoch,"native owned checkpoint");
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
                        if(table==2&&reviewed.TryGetValue(Convert.ToInt64(reader["id"]),out var role))
                            SummarySrcIdleReverseNeed(!reader.IsDBNull(reader.GetOrdinal("extra_json"))&&ExtraMatches(role,reader["extra_json"]),"exact src raw original bytes remain "+role.Id);
                        string? omit=!allRaw&&table==2?edited.GetValueOrDefault(Convert.ToInt64(reader["id"])):null;
                        for(int k=0;k<reader.FieldCount;k++)
                        {string field=reader.GetName(k);w.Write(field);bool skip=field==omit;w.Write(skip);if(!skip)SqlNativeValueWitness.WriteEvidence(w,reader,k);}
                    }
                    w.Write(false);if(table<4)SummarySrcIdleReverseNeed(reader.NextResult(),"raw collateral packet");
                }
                SummarySrcIdleReverseNeed(!reader.NextResult(),"no extra collateral result");
            });
            reader.Close();SummarySrcIdleReverseNeed(counts.SequenceEqual([1,90,1248,430,2]),"exact native full owner/raw position/procurement/selected supplier counts");
            using var supplier3=new SqlCommand("SELECT * FROM dbo.suppliers WHERE id=3",c,tx);
            using var supplier3Reader=supplier3.ExecuteReader();
            SummarySrcIdleReverseNeed(supplier3Reader.Read()&&Convert.ToInt64(supplier3Reader["id"])==3&&
                RawSha(supplier3Reader["name"])==reviewed[SummarySrcIdleReverseB].SupplierSha,"exact additional supplier3 row");
            string extraSupplierDigest=SqlWriteFingerprint.ComputeEvidence(w=>
            {
                w.Write(supplier3Reader.FieldCount);
                for(int k=0;k<supplier3Reader.FieldCount;k++){w.Write(supplier3Reader.GetName(k));SqlNativeValueWitness.WriteEvidence(w,supplier3Reader,k);}
            });
            SummarySrcIdleReverseNeed(!supplier3Reader.Read()&&!supplier3Reader.NextResult(),"exact one additional supplier");
            supplier3Reader.Close();tx.Commit();return new(graph,cp.Cursor,j,digest,extraSupplierDigest);
        }
        Wait(Idle,"idle original page");
        SqlFinancialGraphOriginal opening;SqlEstimateIdentityOriginal nativeIdentity;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SummarySrcIdleReverseNeed(opening.Identity is {ContractId:20066,ObjectId:10016,CompanyId:2,Kind:"kp",Form:"" or "kp",Locked:false,BaseContractId:null,StageOf:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract,"exact reviewed ordinary company owner");
            nativeIdentity=SqlEstimateIdentityOriginal.Capture(c,tx,nonce,opening.Identity,default,estimateCells:true);tx.Commit();
        }
        var initial=Native();var initialAll=Native(allRaw:true);var session=(Guid)S("_scopedSession")!;
        SummarySrcIdleReverseNeed(initial.Journal==0&&initialAll.Journal==0&&initial.Cursor.Version==0&&SqlLinkedFinancialGraph.Same(initial.Graph,opening.Graph)&&session!=Guid.Empty&&
            History().Length==0&&History("_scopedRedo").Length==0&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(initial.Cursor)&&
            nativeIdentity.Rows.Count==1248&&initial.Graph.Cells.Count==16599&&initial.ExtraSupplierDigest==initialAll.ExtraSupplierDigest&&
            initialAll.Digest=="645B5B8ACC3CDD222055BC8ED8F8689BCBDBCA852CD2EB76B8E37639D507E3BE",
            "fresh J0 native graph and exact reviewed raw preimage");
        SummarySrcIdleReverseNeed(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary toolbar");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait(Ready,"Summary default mounted");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"SummaryGrid");
        SummarySrcIdleReverseNeed(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp"),"exact native default order");
        CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"SummaryGroupButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(()=>Ready()&&Equals(S("_summaryMode"),"same")&&S("ScopedSummaryUnfiltered") is true,"actual complete Same projection");
        var owned=(CostSummaryData)S("_costSummaryData")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        var topOrder=owned.Rows.Select(r=>r.Id).ToArray();
        var partition=owned.Rows.GroupBy(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)).Select(g=>g.Select(r=>r.Id).ToArray()).ToArray();
        string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string Ids(IEnumerable<long> ids)=>string.Join(",",ids.Select(id=>id.ToString(CultureInfo.InvariantCulture)));
        SummarySrcIdleReverseNeed(Sha(Ids(topOrder))=="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"&&
            Sha(string.Join(";",partition.Select(Ids)))=="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530",
            "exact reviewed native top/group order digests");
        bool Partition()=>Rows().Length==partition.Length&&Rows().Select((r,i)=>r.MemberIds.SequenceEqual(partition[i])&&
            r.PositionId==(r.MemberIds.Length==1?r.MemberIds[0]:0)&&r.IsMerged==(r.MemberIds.Length>1)).All(x=>x)&&
            !grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="system");
        var keys=owned.Rows.ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var nativeKeys=nativeIdentity.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        SummarySrcIdleReverseNeed(topOrder.Length==431&&topOrder.Distinct().Count()==431&&keys.Count==169&&nativeKeys.Count==169&&Partition()&&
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

        var a=Rows()[7];var b=Rows()[16];var idleRow=Rows()[15];
        bool RowsExact()=>topOrder[7]==SummarySrcIdleReverseA[0]&&topOrder[17]==SummarySrcIdleReverseA[1]&&topOrder[25]==SummarySrcIdleReverseB&&topOrder[24]==SummarySrcIdleReverseC&&
            a is {IsMerged:true,PositionId:0,SupplierMixed:false}&&a.MemberIds.SequenceEqual(SummarySrcIdleReverseA)&&
            b is {IsMerged:false,SupplierMixed:false}&&b.PositionId==SummarySrcIdleReverseB&&b.MemberIds.SequenceEqual([SummarySrcIdleReverseB])&&
            idleRow is {IsMerged:false,SupplierMixed:false}&&idleRow.PositionId==SummarySrcIdleReverseC&&idleRow.MemberIds.SequenceEqual([SummarySrcIdleReverseC])&&
            new[]{a,b,idleRow}.Select(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)).Distinct().Count()==3;
        SummarySrcIdleReverseNeed(RowsExact(),"exact reviewed A group8 and independent B/C singleton17/16");
        string KeySha(string name,string unit)
        {
            var (n,u)=MaterialsMerge.IdentityKey(name,unit);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(n.Length.ToString(CultureInfo.InvariantCulture)+":"+n+u)));
        }
        var parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        var tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        var suppliers=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
        void VerifyBindings(SqlWriteFeedCursor expectedCursor)
        {
        SummarySrcIdleReverseNeed(parent is {EstimateCells:true}&&tab is {EstimateCells:false}&&parent.Identity==opening.Identity&&tab.Identity==opening.Identity&&
            !parent.Graph.HasOtherContract&&!tab.Graph.HasOtherContract&&parentRoots is not null&&roots is not null&&identity is not null&&identity.Owner==opening.Identity&&
            numbers is not null&&suppliers is not null&&identity.Rows.Count==1248&&SqlLinkedFinancialGraph.Same(parent.Graph,opening.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(expectedCursor)&&S("_scopedCursor") is SqlWriteFeedCursor parentCursor&&
            cursor.IsSameCompletedCheckpoint(parentCursor)&&ReferenceEquals(parentCursor,S("_scopedIdentityCursor")),"both actual native root publications and positive supplier witnesses");
        }
        VerifyBindings(initial.Cursor);
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        var physical=owned.Rows.ToDictionary(r=>r.Id);
        SummarySrcIdleReverseNeed(reviewed.Keys.Order().SequenceEqual(SummarySrcIdleReverseA.Append(SummarySrcIdleReverseB).Append(SummarySrcIdleReverseC).Order()),"exact four reviewed native roles");
        // Positive procurement identity and fact/source are natively read in
        // the same completed Snapshot, not inferred from supplier caption.
        var procurement=new Dictionary<long,(long Id,long Supplier,string Source,string Name)>();
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            using var q=new SqlCommand("""
                SELECT p.id,pr.id,pr.supplier_id,pr.source,sup.name,pr.cost_price
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.procurement pr ON pr.position_id=p.id
                JOIN dbo.suppliers sup ON sup.id=pr.supplier_id
                WHERE sy.contract_id=@doc AND p.id IN (81191,81192,57966,57969) ORDER BY p.id;
                """,c,tx);
            q.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            using var r=q.ExecuteReader();
            while(r.Read())
            {
                SummarySrcIdleReverseNeed(r.IsDBNull(5)&&!r.IsDBNull(3)&&!r.IsDBNull(4),"positive procurement actual fact SQL NULL/name/source");
                SummarySrcIdleReverseNeed(procurement.TryAdd(Convert.ToInt64(r.GetValue(0)),(Convert.ToInt64(r.GetValue(1)),Convert.ToInt64(r.GetValue(2)),r.GetString(3),r.GetString(4))),"one actual procurement per selected row");
            }
            r.Close();tx.Commit();
        }
        SummarySrcIdleReverseNeed(procurement.Count==4,"exact positive opening procurement packet");
        void VerifyRoles()
        {
        foreach(var record in SrcIdleReverseReviewedRoles)
        {
            var id=record.Id;var raw=nativeIdentity.Rows[id];var r=physical[id];bool group=SummarySrcIdleReverseA.Contains(id);var field=group?"price":"qty";
            SummarySrcIdleReverseNeed(procurement.TryGetValue(id,out var pr)&&pr.Id==record.Procurement&&pr.Supplier==record.Supplier&&
                pr.Source=="buy"&&RawSha(pr.Name)==record.SupplierSha&&RawSha(raw.Name.Value)==record.NameSha&&RawSha(raw.Unit.Value)==SrcUnitSha&&
                suppliers!.TryGetValue(id,out var witness)&&witness is {IsProcurementAbsent:false,NativeInvoiceFact:null}&&
                witness.ProcurementId==record.Procurement&&witness.SupplierId==record.Supplier&&
                witness.Source==pr.Source&&witness.SupplierName==pr.Name&&witness.ObjectId==opening.Identity.ObjectId&&
                witness.SystemId==record.System&&witness.CatalogId==record.Catalog&&witness.Form==opening.Identity.Form&&
                witness.MatchesPublishedRow(r)&&raw.Name.MatchesNative(witness.PositionName)&&raw.Unit.MatchesNative(witness.Unit)&&
                raw==identity!.Rows[id]&&raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false}&&raw.System==record.System&&
                raw.Catalog.MatchesNative(record.Catalog)&&raw.Manual.Value is null&&raw.Quantity.MatchesNative(record.Qty)&&raw.Formulas.Value is "{}"&&
                ExtraMatches(record,raw.Extra.Value)&&Area.AutoArea(r.Name,r.Unit).Value is null&&!EstimateStatistics.IsWorkName(r.Name)&&!identity.HasChildren(id)&&
                r is {Work:false,Kids:false,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeComponents:{Complete:true,Count:0}}&&
                r.NativeProcurementId==record.Procurement&&r.NativeCostValues is {SupplierKnown:true} costs&&costs.SupplierId==record.Supplier&&
                r.SystemId==raw.System&&raw.Name.MatchesNative(r.Name)&&raw.Unit.MatchesNative(r.Unit)&&KeySha(r.Name,r.Unit)==record.KeySha&&
                r.Qty==Money.FromDouble(record.Qty)&&Raw(id,"price").MatchesNative(record.Sale)&&Raw(id,"purchase_price").MatchesNative(record.Plan)&&
                Raw(id,"work_cost").MatchesNative(record.WorkCost)&&Raw(id,"work_sell").MatchesNative(record.WorkSell)&&Raw(id,"work_price").MatchesNative(record.WorkPrice)&&
                roots!.Operands.TryGetValue(id,out var operand)&&parentRoots!.Operands.TryGetValue(id,out var parentOperand)&&
                SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)&&
                operand.ProcurementId==record.Procurement&&operand.Fact.Value is null&&operand.Quantity?.Equals(Raw(id,"qty"))==true&&
                parent!.IndependentCompanyQuantities?.Contains(id)==false&&tab!.IndependentCompanyQuantities?.Contains(id)==false&&
                operand.Sale.Price.Equals(Raw(id,"price"))&&operand.Plan.Price.Equals(Raw(id,"purchase_price"))&&operand.Plan.Formulas.Equals(Raw(id,"formulas"))&&
                r.NativeSaleValues is {} sale&&sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&sale.MatchesSaleBefore("price",Raw(id,"price"))&&
                costs.MatchesBefore("purchase_price",operand.Plan.Price)&&costs.MatchesBefore("cost_price",SqlWriteValue.From(null))&&
                roots.CanReserve(tab!,id,field)&&parentRoots.CanReserve(parent!,id,field)&&
                (!group?(!numbers!.TryGetValue((id,"qty"),out var competing)||competing.GroupMaterialPriceOnly):
                    numbers!.TryGetValue((id,"price"),out var n)&&n.GroupMaterialPriceOnly&&n.Value.Equals(Raw(id,"price"))&&
                    n.Identity.NumericOwner==opening.Identity&&SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(n)),
                "reviewed exact positive procurement/fact NULL and native role "+id);
        }
        SummarySrcIdleReverseNeed(a.SupplierRaw==procurement[SummarySrcIdleReverseA[0]].Name&&a.SupplierRaw==procurement[SummarySrcIdleReverseA[1]].Name&&
            b.SupplierRaw==procurement[SummarySrcIdleReverseB].Name&&idleRow.SupplierRaw==procurement[SummarySrcIdleReverseC].Name,"exact visible supplier names, not selection by caption");
        foreach(var mounted in new[]{a,b,idleRow})
        {
            var members=SqlSummarySameNumericSelection.CompleteRetainedMembers(identity!,owned,mounted.MemberIds,mounted.Name,mounted.Unit,
                mounted.SupplierRaw,suppliers!,sourceOnlyQuantity:!mounted.IsMerged);
            SummarySrcIdleReverseNeed(members is not null&&members.Select(x=>x.Id).SequenceEqual(mounted.MemberIds.Order())&&
                members.All(x=>ReferenceEquals(x,physical[x.Id])),"actual complete normalized retained native membership "+mounted.MemberIds[0]);
        }
        }
        VerifyRoles();
        var colA=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        var colB=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="qty");
        var changeA=SummarySrcIdleReverseA.Select(id=>new SqlWriteChange(Target(id,"price"),Raw(id,"price"),SqlWriteValue.From(SummarySrcIdleReverseSaleAfter))).ToArray();
        SqlWriteChange Quantity(long id)=>new(Target(id,"qty"),Raw(id,"qty"),SqlWriteValue.From(reviewed[id].Qty+1d));
        var changeB=Quantity(SummarySrcIdleReverseB);var changeC=Quantity(SummarySrcIdleReverseC);
        bool ExactQuantity(SqlFinancialGraphCommand.FinancialRootSeries.Reservation t,SqlWriteChange change)=>
            t.Position==change.Target.Id&&t.Field=="qty"&&t.Previous is null&&t.Change==change&&
            t.Before.ProcurementId==reviewed[t.Position].Procurement&&t.After.ProcurementId==t.Before.ProcurementId&&
            t.Before.Fact.Value is null&&t.After.Fact.Value is null&&t.Before.Plan.Formulas.Equals(t.After.Plan.Formulas)&&
            t.SameSourceQuantity is {} metadata&&metadata.Owner==opening.Identity&&metadata.Nonce==nonce&&
            metadata.IsFrom(identity!)&&ReferenceEquals(metadata.Row,identity!.Rows[t.Position])&&
            metadata.Row.Extra.Equals(nativeIdentity.Rows[t.Position].Extra)&&metadata.Row.Manual.Value is null&&
            ExtraMatches(reviewed[t.Position],metadata.Row.Extra.Value)&&roots!.OwnsReservation(tab!,t,null)&&
            roots.OwnsSummarySourceQuantityMetadata(tab!,t,identity!)&&
            SqlSummarySamePendingMoney.RetainedQuantityLiteral(tab!,roots,t,physical[t.Position],suppliers![t.Position])==change;
        bool MetadataWriter(SqlWritePreparedCommand command,long id)
        {
            var raw=nativeIdentity.Rows[id];var extra=Target(id,"extra_json");var manual=Target(id,"area_manual");
            return command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true}&&
                command.Intent.Expectations.Where(e=>e.Target==extra).ToArray() is [var x]&&x.Expected.Equals(raw.Extra)&&
                command.Intent.Expectations.Where(e=>e.Target==manual).ToArray() is [var m]&&m.Expected.Value is null&&
                command.Intent.Changes.All(c=>c.Target!=extra&&c.Target!=manual)&&
                command.DomainScope.Requests.Contains(SqlPlainPositionRead.FieldScope(extra,SqlWriteLockMode.Shared))&&
                command.DomainScope.Requests.Contains(SqlPlainPositionRead.FieldScope(manual,SqlWriteLockMode.Shared))&&
                !command.DomainScope.Requests.Contains(SqlPlainPositionRead.FieldScope(extra,SqlWriteLockMode.Exclusive));
        }
        void PureEligibility(SqlWriteChange change)
        {
            var id=change.Target.Id;var input=((double)change.Desired.Value!).ToString(CultureInfo.InvariantCulture);
            SummarySrcIdleReverseNeed(roots!.TryProjectSummarySourceQuantity(tab!,identity!,id,input,physical[id],suppliers![id],out var ticket)&&ticket is not null&&
                ExactQuantity(ticket,change),"pure exact source-only qty eligibility; no actual admission claim "+id);
        }
        PureEligibility(changeB);PureEligibility(changeC);
        decimal? Amount(string text)
        {
            if(text=="")return 0m;
            return decimal.TryParse(text.Replace(" ","").Replace("\u00a0","").Replace("\u202f","").Replace(',','.'),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var amount)?amount:null;
        }
        (decimal MC,decimal MS,decimal WC,decimal WS)? DisplayMoney(EstimateView.SummaryRow row)
        {
            var shown=row.ShownMoney.Value;
            return Amount(shown.MCostText) is {} mc&&Amount(shown.MSellText) is {} ms&&Amount(shown.WCostText) is {} wc&&Amount(shown.WSellText) is {} ws?(mc,ms,wc,ws):null;
        }
        string Quad((decimal MC,decimal MS,decimal WC,decimal WS)? q)=>q is {} v?FormattableString.Invariant($"({v.MC:F2},{v.MS:F2},{v.WC:F2},{v.WS:F2})"):"unreadable";
        (decimal MC,decimal MS,decimal WC,decimal WS) Sum(IEnumerable<CostSummaryRow> rows)=>(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell));
        var oldA=Sum(SummarySrcIdleReverseA.Select(id=>physical[id]));var oldB=Sum([physical[SummarySrcIdleReverseB]]);var oldC=Sum([physical[SummarySrcIdleReverseC]]);
        var postA=SqlServerCostSummary.PreparedMoneyRows(owned,SummarySrcIdleReverseA,changeA);
        var postB=SqlServerCostSummary.PreparedMoneyRows(owned,[SummarySrcIdleReverseB],[changeB]);
        var postC=SqlServerCostSummary.PreparedMoneyRows(owned,[SummarySrcIdleReverseC],[changeC]);
        SummarySrcIdleReverseNeed(postA.Count==2&&postB.Count==1&&postC.Count==1,"canonical independent quantity/group prices");
        var newA=Sum(postA.Values);var newB=Sum(postB.Values);var newC=Sum(postC.Values);
        SummarySrcIdleReverseNeed(oldA==(20896m,36360m,7200m,0m)&&newA==(20896m,36382m,7200m,0m)&&
            oldB==(824m,1648m,500m,0m)&&newB==(1648m,3296m,1000m,0m)&&
            oldC==(1680m,3360m,1500m,0m)&&newC==(2240m,4480m,2000m,0m),"independent exact native monetary operands");
        EstimateView.SummaryRow Footer()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var footer=DisplayMoney(Footer());SummarySrcIdleReverseNeed(footer is not null,"mounted native footer");
        bool ExactMoney(bool reverse,int count,bool report=false)
        {
            if(!Partition())return false;
            var rows=Rows();var shownA=DisplayMoney(rows[7]);var shownB=DisplayMoney(rows[16]);var shownC=DisplayMoney(rows[15]);var shownFooter=DisplayMoney(Footer());
            var expectedA=reverse&&count>=2?newA:oldA;var expectedB=reverse&&count>=1?newB:oldB;var expectedC=!reverse&&count>=1?newC:oldC;
            var total=footer!.Value;var expectedFooter=(total.MC+(expectedB.MC-oldB.MC)+(expectedC.MC-oldC.MC),
                total.MS+(expectedA.MS-oldA.MS)+(expectedB.MS-oldB.MS)+(expectedC.MS-oldC.MS),
                total.WC+(expectedB.WC-oldB.WC)+(expectedC.WC-oldC.WC),total.WS);
            if(report)Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_MONEY reverse={reverse} count={count} A={shownA==expectedA} expected={Quad(expectedA)} actual={Quad(shownA)} B={shownB==expectedB} expected={Quad(expectedB)} actual={Quad(shownB)} C={shownC==expectedC} expected={Quad(expectedC)} actual={Quad(shownC)} footer={shownFooter==expectedFooter} expected={Quad(expectedFooter)} actual={Quad(shownFooter)}");
            return shownA==expectedA&&shownB==expectedB&&shownC==expectedC&&shownFooter==expectedFooter;
        }
        bool RawRestored(SummarySrcIdleReverseNative read,long journal)=>
            read.Journal==journal&&read.Cursor.Version==journal&&read.Digest==initialAll.Digest&&read.ExtraSupplierDigest==initialAll.ExtraSupplierDigest&&
            SqlLinkedFinancialGraph.Same(read.Graph,initial.Graph);
        SummarySrcIdleReverseNeed(ExactMoney(false,0)&&RawRestored(Native(allRaw:true),0),"reviewed original mounted money and actual grouping no write J0");
        Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_OPENING J0 cells={initial.Graph.Cells.Count} raw_all_sha={initialAll.Digest} collateral_sha={initial.Digest} group=2 positive_proc=4 fact_null=4 src=2");
        object[] Slots()=>M(M(S("_scopedCellBurst"),"GroupLane"),"Reservations") is System.Collections.IEnumerable slots?slots.Cast<object>().ToArray():[];
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation[] ScalarSlots()=>
            M(S("_scopedCellBurst"),"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> scalar?
                scalar.ToArray():[];
        object[] Accepted()=>M(S("_scopedCellBurst"),"Accepted") is System.Collections.IEnumerable accepted?accepted.Cast<object>().ToArray():[];
        int ReservationCount()=>M(S("_scopedCellBurst"),"GroupLane") is null?ScalarSlots().Length:Slots().Length;
        var seen=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,SqlWriteChange[] changes,bool group,bool inverse)
        {
            var intent=h.Command.Intent;var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,h.Result);
            var expected=changes.OrderBy(c=>c.Target.Id).SelectMany(change=>
            {
                var id=change.Target.Id;var map=Raw(id,"formulas");var formula=group?SqlFormulaKeyEvidence.Read(map,"price"):map;
                return new[]{new SqlWriteAppliedChange(Target(id,group?"formula_price":"formulas"),formula,formula),
                    new SqlWriteAppliedChange(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)};
            }).ToArray();
            SummarySrcIdleReverseNeed(seen.Add(intent.OperationId)&&!h.Result.AlreadyRecorded&&receipt.GeneratedIdentity is null&&(intent.AtomicGroupId is not null)==group&&
                (group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(SummarySrcIdleReverseA):
                    changes.Length==1&&MetadataWriter(h.Command,changes[0].Target.Id))&&receipt.Changes.SequenceEqual(expected),"actual exact own operation receipt and retained metadata shared scope");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,intent,h.Result);tx.Commit();
        }
        bool MountedPositiveSuppliers()
        {
            if(S("_costSummaryData") is not CostSummaryData current||S("_scopedSummarySuppliers") is not IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> now)return false;
            var byId=current.Rows.ToDictionary(r=>r.Id);return SrcIdleReverseReviewedRoles.All(role=>byId.TryGetValue(role.Id,out var row)&&now.TryGetValue(role.Id,out var witness)&&
                witness.MatchesPublishedRow(row)&&witness.ProcurementId==role.Procurement&&witness.SupplierId==role.Supplier&&
                witness.Source==procurement[role.Id].Source&&witness.SupplierName==procurement[role.Id].Name&&witness.NativeInvoiceFact is null);
        }
        (bool Ready,bool InitiallyVisible,double Ms,double ScrollMs,double LayoutMs,double DispatchMs,int Requests) Locate(EstimateView.SummaryRow row,DataGridColumn col)
        {
            var timer=Stopwatch.StartNew();var items=grid.ItemsSource;
            bool Own()=>ReferenceEquals(items,grid.ItemsSource)&&grid.Items.Contains(row)&&col.Visibility==Visibility.Visible;
            bool initialVisible=Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null;
            if(initialVisible)return (true,true,timer.Elapsed.TotalMilliseconds,0,0,0,0);
            double scroll=0,layout=0,dispatch=0;int attempts=0;
            for(int i=0;i<3&&timer.ElapsedMilliseconds<=250&&Own()&&!Failed();i++)
            {
                attempts++;long begun=Stopwatch.GetTimestamp();
                if(i>0&&grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow actual&&ReferenceEquals(actual.Item,row))actual.BringIntoView();
                grid.ScrollIntoView(row,col);scroll+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                begun=Stopwatch.GetTimestamp();grid.UpdateLayout();layout+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                if(Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null)return (true,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
                if(i==2||timer.ElapsedMilliseconds>250)break;
                begun=Stopwatch.GetTimestamp();var frame=new DispatcherFrame();var tick=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
                tick.Tick+=(_,_)=>{tick.Stop();frame.Continue=false;};tick.Start();try{Dispatcher.PushFrame(frame);}finally{tick.Stop();}
                dispatch+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                if(Own()&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null)return (true,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
            }
            return (false,false,timer.Elapsed.TotalMilliseconds,scroll,layout,dispatch,attempts);
        }
        bool RunPhase(bool reverse,int floor,SqlWriteChange change,EstimateView.SummaryRow row)
        {
            long id=change.Target.Id;string input=((double)change.Desired.Value!).ToString(CultureInfo.InvariantCulture);
            string original=((double)change.Expected.Value!).ToString(CultureInfo.InvariantCulture);
            string tag=reverse?"REVERSE":"STANDALONE";
            SummarySrcIdleReverseNeed(TerminalReady(0,floor==0?0:1)&&RawRestored(Native(allRaw:true),floor)&&ExactMoney(reverse,0),
                "exact independent opening of "+tag);
            if(!Locate(row,colB).Ready){Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_NOT_EXERCISED {tag} viewport absent J={floor}");return false;}
            var idleCell=ScopedEnterHarness.VisibleCell(grid,row,colB);
            SummarySrcIdleReverseNeed(idleCell is not null,"actual focused source viewport");
            if(floor==0)
            {
                using var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,Session=session,
                    Group=SummarySrcIdleReverseA,Standalone=SummarySrcIdleReverseC,Reverse=SummarySrcIdleReverseB});marker.Flush(true);
            }
            else SummarySrcIdleReverseNeed(File.Exists(fixture.Marker)&&seen.Count==2,"same one-shot campaign with two actual prior own receipts");
            var idleItems=grid.ItemsSource;GridEditingChecks.Click(idleCell!,1);
            bool IdleCellCurrent()=>ReferenceEquals(grid.ItemsSource,idleItems)&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,colB)&&ReferenceEquals(idleCell!.DataContext,row);
            SummarySrcIdleReverseNeed(IdleCellCurrent()&&idleCell!.IsKeyboardFocusWithin&&!idleCell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,"actual idle focused source cell");
            DataGridBeginningEditEventArgs? begunIdle=null;
            void ObserveIdle(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,colB))begunIdle=e;}
            grid.BeginningEdit+=ObserveIdle;TextCompositionEventArgs typed;
            try{typed=GridEditingChecks.TypeAtCell(idleCell,input);}finally{grid.BeginningEdit-=ObserveIdle;}
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool idleAdmitted=begunIdle is {Cancel:false}&&typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input&&IdleCellCurrent();
            bool idleDenied=begunIdle is {Cancel:true}&&editor is null&&!idleCell.IsEditing&&IdleCellCurrent();
            if(idleAdmitted)
            {
                var visual=PresentationSource.FromVisual(editor!)??throw new InvalidOperationException("idle editor not mounted");
                var escape=new KeyEventArgs(Keyboard.PrimaryDevice,visual,Environment.TickCount,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                editor!.RaiseEvent(escape);if(!escape.Handled){escape.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(escape);}
            }
            SummarySrcIdleReverseNeed((idleAdmitted||idleDenied)&&!idleCell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null&&
                MatchesText("qty",Displayed(row,"qty"),original)&&!Failed()&&S("_scopedCellBurst") is null&&History().Length==0&&
                RawRestored(Native(allRaw:true),floor),"actual source first symbol and Escape exact original");
            Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_IDLE {tag} id={id} begin_seen={begunIdle is not null} canceled={begunIdle?.Cancel} admitted={idleAdmitted} returned_to_original=True J={floor}");
            if(!idleAdmitted)return false;
            if(!Locate(row,colB).Ready){Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_NOT_EXERCISED {tag} first viewport absent J={floor}");return false;}
            var first=new Sample(new Slot(reverse?2:1,"qty",id,true)){Input=input};
            var second=new Sample(new Slot(3,"price",SummarySrcIdleReverseA[0],true)){Input="18191"};
            object? firstBurst=null;SqlFinancialGraphCommand.FinancialRootSeries.Reservation? firstTicket=null;
            SqlWritePreparedCommand? firstWriter=null;
            bool ExactPrefix(int count)
            {
                if(count==0)return ReservationCount()==0&&S("_scopedCellBurst") is null;
                var burst=S("_scopedCellBurst");
                if(burst is null||firstBurst is not null&&!ReferenceEquals(burst,firstBurst))return false;
                if(count==1)return M(burst,"GroupLane") is null&&ReferenceEquals(M(burst,"FinancialRootBasis"),S("_scopedSummaryFinancial"))&&
                    ScalarSlots() is [var scalar]&&ExactQuantity(scalar,change)&&(firstTicket is null||ReferenceEquals(scalar,firstTicket));
                if(!reverse||count!=2||M(burst,"GroupLane") is not {} lane||!ReferenceEquals(M(lane,"CompanyBasis"),S("_scopedSummaryFinancial"))||
                    !ReferenceEquals(M(lane,"RetainedSameSuppliers"),suppliers)||Slots() is not [var prior,var grouped]||
                    M(prior,"MemberIds") is not long[] bid||!bid.SequenceEqual([id])||M(prior,"Key") is not null||
                    !Equals(M(prior,"Field"),"qty")||M(prior,"FinancialReservation") is not SqlFinancialGraphCommand.FinancialRootSeries.Reservation retained||
                    !ExactQuantity(retained,change)||!ReferenceEquals(retained,firstTicket)||!ReferenceEquals(M(prior,"Prepared"),firstWriter)||
                    M(grouped,"MemberIds") is not long[] ids||!ids.SequenceEqual(SummarySrcIdleReverseA)||
                    !Equals(M(grouped,"Field"),"price")||M(M(grouped,"Key"),"Mode") is not SqlCostGroupMode.Same||M(grouped,"FinancialReservation") is not null)return false;
                return true;
            }
            bool ActualFirstWriter()
            {
                if(firstTicket is null||Accepted() is not [var entry]||M(entry,"Command") is not SqlWritePreparedCommand scalar||
                    scalar.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} writer||
                    !roots!.OwnsCommand(writer,tab!,id,"qty",firstTicket)||!MetadataWriter(scalar,id)||
                    !roots.ReservationScope(tab!,firstTicket)!.Requests.SequenceEqual(scalar.DomainScope.Requests)||
                    scalar.Intent.Changes.Count!=2||!scalar.Intent.Changes.Contains(change)||
                    scalar.Intent.Changes.Count(c=>c.Target==Target(id,"formulas")&&c.Expected.Equals(Raw(id,"formulas"))&&c.Desired.Equals(c.Expected))!=1)return false;
                if(firstWriter is not null&&!ReferenceEquals(firstWriter,scalar))return false;
                firstWriter=scalar;return true;
            }
            bool ActualPreparedPair()=>
                ExactPrefix(2)&&Accepted() is [var firstEntry,var secondEntry]&&ReferenceEquals(M(firstEntry,"Command"),firstWriter)&&
                Slots() is [_,var slot]&&M(slot,"Prepared") is SqlWritePreparedCommand aw&&ReferenceEquals(M(secondEntry,"Command"),aw)&&
                M(slot,"FullMembership") is long[] full&&full.SequenceEqual(SummarySrcIdleReverseA)&&
                aw.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(SummarySrcIdleReverseA)&&
                aw.Intent.Changes.Count==4&&aw.Intent.Changes.Where(c=>c.Target.Field=="price").OrderBy(c=>c.Target.Id).SequenceEqual(changeA.OrderBy(c=>c.Target.Id))&&
                aw.Intent.Changes.Where(c=>c.Target.Field=="formula_price").All(c=>c.Expected.Value is null&&c.Desired.Value is null)&&
                firstWriter is not null&&!firstWriter.DomainScope.ConflictsWith(aw.DomainScope);
            bool firstCommitted=false,secondCommitted=false,blocked=false,preAckMoney=false,secondLocated=false;
            int accepted=0;long firstEnter=0,secondStarted=0,secondReady=0,release=0;double explicitFence=0;
            using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                try
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
                    using var hold=new SqlCommand("""
                        SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                        JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@doc
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
                        AND DATALENGTH(p.extra_json)=DATALENGTH(@extra) AND CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),@extra)
                        AND EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id AND pr.id=@pr
                            AND pr.supplier_id=@supplier AND pr.cost_price IS NULL);
                        """,c,tx){CommandTimeout=3};
                    var role=reviewed[id];hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                    hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=role.System;hold.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
                    hold.Parameters.Add("@pr",SqlDbType.BigInt).Value=role.Procurement;hold.Parameters.Add("@supplier",SqlDbType.BigInt).Value=role.Supplier;
                    hold.Parameters.Add("@extra",SqlDbType.NVarChar,-1).Value=(string)nativeIdentity.Rows[id].Extra.Value!;
                    SummarySrcIdleReverseNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"exact source physical native row lock");
                    firstCommitted=Gesture(grid,row,colB,first,editorReady:()=>{},requireVisible:true,enterStarting:()=>firstEnter=Stopwatch.GetTimestamp());
                    if(!firstCommitted&&ExactPrefix(0))
                    {
                        SummarySrcIdleReverseNeed(!Failed()&&Idle()&&S("_scopedWritePending") is false&&History().Length==0&&RawRestored(Native(allRaw:true),floor),"first not admitted no native write");
                        Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_NOT_EXERCISED {tag} actual first_reason={first.Reason} J={floor}");return false;
                    }
                    SummarySrcIdleReverseNeed(firstCommitted&&ExactPrefix(1)&&History().Length==0,"actual independent source qty reservation");
                    firstBurst=S("_scopedCellBurst");firstTicket=ScalarSlots().Single();
                    using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                    var fence=Stopwatch.StartNew();Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>5000,"real src qty native SQL held");
                    explicitFence=fence.Elapsed.TotalMilliseconds;
                    SummarySrcIdleReverseNeed(blocked&&!Failed()&&ExactPrefix(1)&&History().Length==0&&ActualFirstWriter(),"held actual src qty writer exact metadata and reservation scope");
                    if(reverse)
                    {
                        secondStarted=Stopwatch.GetTimestamp();var navA=Locate(a,colA);secondLocated=navA.Ready;
                        if(secondLocated)secondCommitted=Gesture(grid,a,colA,second,editorReady:()=>secondReady=Stopwatch.GetTimestamp(),requireVisible:true);
                        Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_NAV locator={secondLocated} scroll_ms={navA.ScrollMs:F2} layout_ms={navA.LayoutMs:F2} dispatch_ms={navA.DispatchMs:F2} requests={navA.Requests}");
                    }
                    accepted=ReservationCount();
                    SummarySrcIdleReverseNeed(accepted is 1 or 2&&ExactPrefix(accepted)&&(secondCommitted==(accepted==2))&&History().Length==0,"exact known entered prefix");
                    var paint=Stopwatch.StartNew();
                    Program.PumpUntil(()=>Failed()||((preAckMoney=ExactMoney(reverse,accepted))&&(accepted!=2||ActualPreparedPair()))||paint.ElapsedMilliseconds>2500,
                        "held source typed and group exact mounted money");
                    preAckMoney&=ExactMoney(reverse,accepted,report:true);
                    if(accepted==2)SummarySrcIdleReverseNeed(ActualPreparedPair(),"actual original sealed source writer retained and exact independent group prepared before ACK");
                    SummarySrcIdleReverseNeed(ExactPrefix(accepted)&&History().Length==0&&Convert.ToInt32(inspect.ExecuteScalar())>0&&
                        RawRestored(Native(allRaw:true),floor)&&!Failed(),"actual held SQL no journal/CT change and exact known prefix");
                    Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_HELD {tag} money={preAckMoney} actual_wait=True accepted={accepted} J={floor} metadata_scope=True actual_prepared={(accepted==2?2:1)}");
                }
                finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
            }
            double Ms(long begin,long end)=>begin>0&&end>=begin?Stopwatch.GetElapsedTime(begin,end).TotalMilliseconds:double.NaN;
            foreach(var sample in reverse?new[]{first,second}:new[]{first})
                Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_PHASE {tag} index={sample.Slot.Index} field={sample.Slot.Field} reason={sample.Reason} ready={sample.Ready} committed={sample.Committed} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2}");
            Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_PREACK {tag} actual_sql_wait={blocked} accepted={accepted} J={floor} explicit_fence_ms={explicitFence:F2} second_editor_gesture_with_scroll_ms={Ms(secondStarted,secondReady):F2} first_enter_to_second_with_fence_ms={Ms(firstEnter,secondReady):F2}");
            Wait(()=>TerminalReady(accepted,0),"exact admitted forward prefix "+tag);long settled=Stopwatch.GetTimestamp();
            SqlLinkedFinancialGraph.Snapshot Expected(int count)
            {
                var graph=initial.Graph;
                if(count>=1)graph=graph.ProjectCell(change);
                if(count>=2)foreach(var x in changeA)graph=graph.ProjectCell(x);
                return graph;
            }
            bool allMountedExact=true;
            void Readback(int left,int journal)
            {
                var native=Native();var ui=Rows();
                SummarySrcIdleReverseNeed(native.Journal==journal&&native.Cursor.Version==journal&&native.Digest==initial.Digest&&
                    native.ExtraSupplierDigest==initial.ExtraSupplierDigest&&SqlLinkedFinancialGraph.Same(Expected(left),native.Graph)&&
                    S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(native.Cursor)&&Partition(),
                    "full graph/collateral and completed mounted owner "+tag);
                bool mounted=MountedPositiveSuppliers()&&MatchesText("price",Displayed(ui[7],"price"),reverse&&left>=2?"18191":"18180")&&
                    MatchesText("qty",Displayed(ui[16],"qty"),reverse&&left>=1?"2":"1")&&
                    MatchesText("qty",Displayed(ui[15],"qty"),!reverse&&left>=1?"4":"3")&&ExactMoney(reverse,left);
                allMountedExact&=mounted;
                if(!mounted)ExactMoney(reverse,left,report:true);
                Console.WriteLine($"SUMMARY_SAME_SRC_IDLE_REVERSE_NATIVE {tag} remaining={left} J={journal} cells={native.Graph.Cells.Count} collateral=True src_raw=True mounted_exact={mounted} positive_proc=4 fact_null=4");
            }
            var forward=History();for(int i=0;i<accepted;i++)VerifyReceipt(forward[i],i==0?[change]:changeA,i!=0,false);
            Readback(accepted,floor+accepted);
            for(int i=accepted-1;i>=0;i--)
            {
                SummarySrcIdleReverseNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
                ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                int left=i;Wait(()=>TerminalReady(left,accepted-left),"actual own toolbar Undo "+tag);
                VerifyReceipt(History("_scopedRedo")[^1],i==0?[change]:changeA,i!=0,true);Readback(i,floor+2*accepted-i);
            }
            var restored=Native(allRaw:true);SummarySrcIdleReverseNeed(RawRestored(restored,floor+2*accepted),"actual exact raw and financial restoration "+tag);
            bool pass=idleAdmitted&&firstCommitted&&(!reverse||secondCommitted)&&accepted==(reverse?2:1)&&preAckMoney&&allMountedExact;
            Console.WriteLine($"{(pass?"PASS":"RED_OR_NOT_EXERCISED")} SUMMARY_SAME_SRC_IDLE_REVERSE {tag} id={id} accepted={accepted} J={restored.Journal} own_undo={accepted} exact_raw=True mounted={allMountedExact} preack_money={preAckMoney} settle_ms={Ms(release,settled):F2} second_locator={secondLocated} second_reason={second.Reason}");
            return pass;
        }
        if(!RunPhase(false,0,changeC,idleRow))return 1;
        var afterStandalone=Native(allRaw:true);
        SummarySrcIdleReverseNeed(RawRestored(afterStandalone,2)&&seen.Count==2&&TerminalReady(0,1)&&ExactMoney(false,0),
            "standalone source forward and own inverse fully settled and restored before separate reverse");
        // Natural authoritative readback owner/collections; never reset
        // history, reuse the old token or synthesize native rows.
        // Re-capture the actual mounted current owner; a retained row reference alone is not authority.
        owned=(CostSummaryData)S("_costSummaryData")!;a=Rows()[7];b=Rows()[16];idleRow=Rows()[15];
        parent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
        tab=M(S("_scopedSummaryFinancial"),"Original") as SqlFinancialGraphOriginal;
        parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        roots=M(S("_scopedSummaryFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        suppliers=S("_scopedSummarySuppliers") as IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>;
        physical=owned.Rows.ToDictionary(x=>x.Id);
        SummarySrcIdleReverseNeed(RowsExact()&&Partition(),"actual current identity publication after own Undo, original partition");
        VerifyBindings(afterStandalone.Cursor);VerifyRoles();PureEligibility(changeB);
        if(!RunPhase(true,2,changeB,b))return 1;
        SummarySrcIdleReverseNeed(seen.Count==6&&RawRestored(Native(allRaw:true),6)&&TerminalReady(0,2)&&ExactMoney(true,0),
            "all six distinct own durable receipts, raw source bytes/graph/visible owner exactly restored J6");
        Console.WriteLine("PASS SUMMARY_SAME_SRC_IDLE_REVERSE standalone=True reverse=True J=6 own_receipts=6 own_undo=3 full_raw_restored=True");
        return 0;
    }
}
