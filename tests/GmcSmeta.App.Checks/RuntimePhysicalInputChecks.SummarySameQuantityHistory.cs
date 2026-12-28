using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A fresh independent fixture for own retained Same quantity history. The
// previous 30-entry role manifest is immutable read-only source evidence,
// never a connection target or a way to reuse the consumed General A.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySameQtyHistoryFlag="GMC_INPUT_SUMMARY_SAME_QTY_HISTORY";
    internal const string SummarySameQtyHistoryManifest="GMC_INPUT_SUMMARY_SAME_QTY_HISTORY_MANIFEST";
    private const string SummarySameQtyHistoryDb="GmcSmetaPilot_Test_Dot_SummarySameQtyHistory_20261229A";
    private static readonly Guid SummarySameQtyHistoryGuid=Guid.Parse("05ce98f0-3eb5-47bf-afbb-47d6b6195572");
    private const string SummarySameQtyHistoryDeployment="3ad080085e814f4591f4491072b4a42b";
    private static readonly Guid SummarySameQtyHistoryEpoch=Guid.Parse("04621951-001e-4ad0-bcd4-c05ab96b80e5");
    private const string SummarySameQtyHistoryTargetFile="summarySameQtyHistory20261229A-target.json";
    private const string SummarySameQtyHistoryTargetSha="B83C5B60668F97148C040F1B952BA6256778B45D72F2B2B9CE248B8B3D5284AC";
    private const string SummarySameQtyHistoryManifestFile="summarySameQtyHistory20261229A-reviewed-manifest.json";
    private const string SummarySameQtyHistoryManifestSha="4BCBBDDF5C5214D2C1998B8CEFA2FAB7D2678722A93AD05E7E65275A189BEEEF";
    private const string SummarySameQtyHistoryBDb="GmcSmetaPilot_Test_Dot_SummarySameQtyHistory_20261229B";
    private static readonly Guid SummarySameQtyHistoryBGuid=Guid.Parse("a13fde24-6022-4643-a82f-6fdea78863d4");
    private const string SummarySameQtyHistoryBDeployment="d26c4799fa3546c59120d707a564b538";
    private static readonly Guid SummarySameQtyHistoryBEpoch=Guid.Parse("691c0505-7e01-4f14-995e-36d091105c3c");
    private const int SummarySameQtyHistoryBDatabaseId=307;
    private const string SummarySameQtyHistoryBTargetFile="summarySameQtyHistory20261229B-target.json";
    private const string SummarySameQtyHistoryBTargetSha="0ED4FF036C91722E364C8A115DC94D61D757450D98CC113E6EE84991872FE448";
    private const int SummarySameQtyHistoryBTargetBytes=505;
    private const string SummarySameQtyHistoryBManifestFile="summarySameQtyHistory20261229B-reviewed-manifest.json";
    private const string SummarySameQtyHistoryBManifestSha="63E07F7843AE088D749CF05474AF44C622C53DE5448D92847734C806FAC0D8B1";
    private const int SummarySameQtyHistoryBManifestBytes=1772;
    private const string SummarySameQtyHistoryOriginalRoleFile="summarySameGroupQtySrcThirty20261229A-reviewed-native-roles.json";
    private const string SummarySameQtyHistoryOriginalRoleSha="1C57AF2C79E9A4BC64AA39880564873BDC161382EA6DD20700AD1B445DE64B1C";
    private static readonly string[] SummarySameQtyHistoryRoleRowSha=[
        "5CE60662CD1D79A32FA25E8DB52B3ED4AC50BC6791AD9610A70D22174074F39C",
        "8E5C72BC2A1D2146E116701F1D5E7FBAB48ED26D10E209A23EB9FA39E637A389",
        "D979AC83B37285CBE4AA9C97C9B7EBBFDDC0E25B26C4CDB81A45CB09C0C0A825",
        "9C22B20211512A2D2007EF81BE5639370A5932E913BAAFFC6E9AF35E97BCD476",
        "93820A8E2AD5F6880AA260A10F1FC8DC758A3723F54268CC22A70A411518840A"
    ];
    private static void SummarySameQtyHistoryNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_PRESENT_HISTORY "+why+"; no replay");}
    private static (SummaryFourFixture Fixture,SummarySamePresentPlan Plan) SummarySameQtyHistoryTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var requested=E(SummarySameQtyHistoryManifest);
        var path=Path.IsPathFullyQualified(requested)?Path.GetFullPath(requested):"";
        var isB=string.Equals(path,Path.Combine(root,SummarySameQtyHistoryBManifestFile),StringComparison.OrdinalIgnoreCase);
        var expectedPath=Path.Combine(root,isB?SummarySameQtyHistoryBManifestFile:SummarySameQtyHistoryManifestFile);
        var targetFile=isB?SummarySameQtyHistoryBTargetFile:SummarySameQtyHistoryTargetFile;
        var targetSha=isB?SummarySameQtyHistoryBTargetSha:SummarySameQtyHistoryTargetSha;
        var expectedDatabaseId=isB?SummarySameQtyHistoryBDatabaseId:285;
        var expectedTargetBytes=isB?SummarySameQtyHistoryBTargetBytes:505;
        var expectedManifestSha=isB?SummarySameQtyHistoryBManifestSha:SummarySameQtyHistoryManifestSha;
        var expectedManifestBytes=isB?SummarySameQtyHistoryBManifestBytes:1772;
        bool ExactDirectory(string key,string leaf)=>Path.IsPathFullyQualified(E(key))&&
            string.Equals(Path.GetFullPath(E(key)),Path.Combine(root,leaf),StringComparison.OrdinalIgnoreCase);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySameQtyHistoryFlag,SummarySameQtyHistoryManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummarySameQtyHistoryNeed(E(SummarySameQtyHistoryFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==20066&&E("GMC_COST_DOCUMENT")=="20066"&&
            string.Equals(path,expectedPath,StringComparison.OrdinalIgnoreCase)&&
            ExactDirectory("GMC_SMETA_STARTUP_TRACE_DIR",isB?"summarySameQtyHistory20261229B-startup-trace":"summarySameQtyHistory20261229A-startup-trace")&&
            ExactDirectory("GMC_SMETA_TEST_DIAGNOSTICS_DIR",isB?"summarySameQtyHistory20261229B-native-trace":"summarySameQtyHistory20261229A-native-trace")&&
            E("GMC_SMETA_TEST_DIAGNOSTICS_SHA").Length==40&&E("GMC_SMETA_TEST_DIAGNOSTICS_SHA").All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact independent P1 fixture, startup+live trace and mutually exclusive selector");
        var targetBytes=File.ReadAllBytes(Path.Combine(root,targetFile));
        SummarySameQtyHistoryNeed(targetBytes.Length==expectedTargetBytes&&Convert.ToHexString(SHA256.HashData(targetBytes))==targetSha,"exact fresh official setup target bytes");
        using var target=JsonDocument.Parse(targetBytes);
        var bytes=File.ReadAllBytes(path);
        SummarySameQtyHistoryNeed(bytes.Length==expectedManifestBytes&&Convert.ToHexString(SHA256.HashData(bytes))==expectedManifestSha,"exact independently reviewed fresh runtime manifest");
        using var manifest=JsonDocument.Parse(bytes);var m=manifest.RootElement;
        string Pin(string key)=>m.GetProperty(key).GetString()??"";
        var f=new SummaryFourFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")),"summary-same-present-history-");
        var expected=isB?new SummaryFourFixture(SummarySameQtyHistoryBDb,"localhost",SummarySameQtyHistoryBGuid,SummarySameQtyHistoryBDeployment,SummarySameQtyHistoryBEpoch,"summary-same-present-history-"):
            new SummaryFourFixture(SummarySameQtyHistoryDb,"localhost",SummarySameQtyHistoryGuid,SummarySameQtyHistoryDeployment,SummarySameQtyHistoryEpoch,"summary-same-present-history-");
        var cs=new SqlConnectionStringBuilder(connection);var source=new SqlConnectionStringBuilder(target.RootElement.GetProperty("ConnectionString").GetString());
        long[] Ids(JsonElement array)=>array.EnumerateArray().Select(id=>id.GetInt64()).ToArray();
        SummarySameQtyHistoryNeed(f==expected&&m.GetProperty("Document").GetInt32()==20066&&m.GetProperty("ObjectId").GetInt64()==10016&&m.GetProperty("CompanyId").GetInt64()==2&&
            Pin("TargetDescriptor")==targetFile&&Pin("TargetSha")==targetSha&&
            Pin("OriginalRoleManifest")==SummarySameQtyHistoryOriginalRoleFile&&Pin("OriginalRoleManifestSha")==SummarySameQtyHistoryOriginalRoleSha&&
            Pin("RawGraphSha")=="3B36C98ED26729EEF1D53D53A2B1010615AFF38F0E562CE4EBDC86BF766E18E5"&&
            m.GetProperty("DatabaseId").GetInt32()==expectedDatabaseId&&m.GetProperty("RawGraphBytes").GetInt32()==3004532&&
            m.GetProperty("GuardCount").GetInt32()==41&&m.GetProperty("AdapterCount").GetInt32()==72&&m.GetProperty("Tables").GetInt32()==40&&m.GetProperty("BusinessRows").GetInt32()==72711&&
            m.GetProperty("NormalizedColumns").GetInt32()==17&&m.GetProperty("NormalizedCells").GetInt32()==6268&&
            m.GetProperty("RoleRowSha").EnumerateArray().Select(r=>r.GetString()).SequenceEqual(SummarySameQtyHistoryRoleRowSha)&&Pin("TopSha")=="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"&&
            Pin("GroupOrderSha")=="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530"&&
            m.GetProperty("Journal").GetInt64()==0&&m.GetProperty("CT").GetInt64()==0&&m.GetProperty("FinancialCells").GetInt32()==16599&&
            m.GetProperty("PositionCount").GetInt32()==1248&&m.GetProperty("SystemCount").GetInt32()==90&&m.GetProperty("ProcurementCount").GetInt32()==430&&
            Ids(m.GetProperty("Ids")).SequenceEqual(SummaryFourA.Concat(SummarySameQtyHistoryIds))&&
            f.Database==target.RootElement.GetProperty("Database").GetString()&&f.DatabaseGuid==target.RootElement.GetProperty("DatabaseGuid").GetGuid()&&
            f.Database==source.InitialCatalog&&f.DataSource==source.DataSource&&source.IntegratedSecurity&&f.Database==cs.InitialCatalog&&f.DataSource==cs.DataSource&&cs.IntegratedSecurity&&
            f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&f.Deployment==E("GMC_COST_DEPLOYMENT")&&!File.Exists(f.Marker),
            "exact unused dedicated fresh fixture/native roles and original owner");
        var roleBytes=File.ReadAllBytes(Path.Combine(root,SummarySameQtyHistoryOriginalRoleFile));
        SummarySameQtyHistoryNeed(roleBytes.Length==81385&&Convert.ToHexString(SHA256.HashData(roleBytes))==SummarySameQtyHistoryOriginalRoleSha,
            "exact read-only original source role evidence; not the old target");
        using var original=JsonDocument.Parse(roleBytes);var old=original.RootElement;
        SummarySameQtyHistoryNeed(old.GetProperty("RolePacketSha").GetString()=="561BEBE0F710390A881697D3AACC850CA973AC47CE1BC5424FCFD4FC4F93B99C"&&
            old.GetProperty("PlanSha").GetString()=="E6B2574AB3D7F581066A2451527E4FA36C91D5069F0F0CE359E89929348B2B75",
            "exact prior reviewed role source proof");
        var originalRows=old.GetProperty("Rows").EnumerateArray().ToArray();
        SummarySameQtyHistoryNeed(SummaryFourA.Concat(SummarySameQtyHistoryIds).Select(id=>originalRows.Single(row=>row.GetProperty("Id").GetInt64()==id)
            .GetProperty("RowPacketSha").GetString()).SequenceEqual(SummarySameQtyHistoryRoleRowSha),
            "fresh five independently reviewed native roles are exactly the immutable original proof");
        var top=Ids(old.GetProperty("TopOrder"));var groups=old.GetProperty("Groups").EnumerateArray().Select(Ids).ToArray();
        return (f,SummarySameQtyHistoryPlan(top,groups));
    }
    internal static void RequireSummarySameQtyHistoryTarget(string connection,int document)=>_ = SummarySameQtyHistoryTarget(connection,document);
    internal static int RunSummarySameQtyHistory(EstimateView page,string connection,string nonce,int document)
    {
        var (fixture,plan)=SummarySameQtyHistoryTarget(connection,document);
        return RunSummarySamePresentQtyPlan(page,connection,nonce,document,fixture,plan);
    }
}
