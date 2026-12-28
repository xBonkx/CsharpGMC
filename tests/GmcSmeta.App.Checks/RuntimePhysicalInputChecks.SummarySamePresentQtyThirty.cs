using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.App;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The 30-entry extension is one explicit independent copy and one actual
// ordered native role packet. It does not choose fixture rows at runtime.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummarySamePresentQtyThirtyFlag="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_THIRTY";
    internal const string SummarySamePresentQtyThirtyManifest="GMC_INPUT_SUMMARY_SAME_PRESENT_QTY_THIRTY_MANIFEST";
    private const string SummaryThirtyDatabase="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid SummaryThirtyGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41");
    private const string SummaryThirtyDeployment="f760f0006bf9444e812ea1c1b722ccd9";
    private static readonly Guid SummaryThirtyEpoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const string SummaryThirtyPlanSha="E6B2574AB3D7F581066A2451527E4FA36C91D5069F0F0CE359E89929348B2B75";
    private const string SummaryThirtyRolePacketSha="561BEBE0F710390A881697D3AACC850CA973AC47CE1BC5424FCFD4FC4F93B99C";
    private const string SummaryThirtyManifestFile="summarySameGroupQtySrcThirty20261229A-reviewed-native-roles.json";
    private const string SummaryThirtyManifestSha="1C57AF2C79E9A4BC64AA39880564873BDC161382EA6DD20700AD1B445DE64B1C";
    private static readonly long[] SummaryThirtyIds=[
        57966,57969,57976,58067,57328,81227,81228,81229,56959,58093,56962,57651,58066,58069,57649,
        57650,58071,56961,71171,57552,56960,71172,57648,71173,58076,57963,57962,57366,68663
    ];
    private static void SummaryThirtyNeed(bool ok,string why)
    {if(!ok)throw new InvalidOperationException("SUMMARY_SAME_PRESENT_THIRTY "+why+"; no replay");}
    private static (SummaryFourFixture Fixture,SummarySamePresentPlan Plan) SummaryThirtyTarget(string connection,int document)
    {
        string E(string name)=>Environment.GetEnvironmentVariable(name)??"";
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var expectedPath=Path.Combine(root,SummaryThirtyManifestFile);
        var requested=E(SummarySamePresentQtyThirtyManifest);
        var path=Path.IsPathFullyQualified(requested)?Path.GetFullPath(requested):"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){SummarySamePresentQtyThirtyFlag,SummarySamePresentQtyThirtyManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        SummaryThirtyNeed(E(SummarySamePresentQtyThirtyFlag)=="1"&&E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&document==20066&&E("GMC_COST_DOCUMENT")=="20066"&&
            string.Equals(path,expectedPath,StringComparison.OrdinalIgnoreCase)&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&E(k)!=""),
            "only exact reviewed independent 30 fixture and mutually exclusive selector");
        var original=File.ReadAllBytes(Path.Combine(root,"finalQAA-target.json"));
        SummaryThirtyNeed(original.Length==457&&Convert.ToHexString(SHA256.HashData(original))==
            "0B1878EE381E6DF60EE8874C5F1807DAE2CE228232100FB54E3642B43D8FF28D","exact official setup target bytes");
        using var target=JsonDocument.Parse(original);
        var raw=File.ReadAllBytes(path);
        SummaryThirtyNeed(raw.Length==81385&&Convert.ToHexString(SHA256.HashData(raw))==SummaryThirtyManifestSha,"exact independently reviewed role/runtime manifest bytes");
        using var manifest=JsonDocument.Parse(raw);var m=manifest.RootElement;
        string Pin(string key)=>m.GetProperty(key).GetString()??"";
        var f=new SummaryFourFixture(Pin("Database"),Pin("DataSource"),Guid.Parse(Pin("DatabaseGuid")),Pin("Deployment"),Guid.Parse(Pin("Epoch")),"summary-same-present-thirty-");
        var expected=new SummaryFourFixture(SummaryThirtyDatabase,"localhost",SummaryThirtyGuid,SummaryThirtyDeployment,SummaryThirtyEpoch,"summary-same-present-thirty-");
        var cs=new SqlConnectionStringBuilder(connection);var source=new SqlConnectionStringBuilder(target.RootElement.GetProperty("ConnectionString").GetString());
        SummaryThirtyNeed(f==expected&&m.GetProperty("Document").GetInt32()==20066&&m.GetProperty("Object").GetInt64()==10016&&m.GetProperty("Company").GetInt64()==2&&
            m.GetProperty("Version").GetInt32()==1&&Pin("Mode")=="summary-same-sale-then-qty30-src-only-reviewed"&&
            m.GetProperty("InputCount").GetInt32()==30&&m.GetProperty("PhysicalCount").GetInt32()==31&&
            m.GetProperty("JournalBefore").GetInt64()==0&&m.GetProperty("JournalAfter").GetInt64()==0&&m.GetProperty("CTBefore").GetInt64()==0&&m.GetProperty("CTAfter").GetInt64()==0&&
            m.GetProperty("PositionCount").GetInt32()==1248&&m.GetProperty("SystemCount").GetInt32()==90&&m.GetProperty("ProcurementCount").GetInt32()==430&&
            m.GetProperty("CanonicalCells").GetInt32()==16599&&m.GetProperty("TopCount").GetInt32()==431&&m.GetProperty("GroupCount").GetInt32()==169&&
            Pin("TopSha")=="BA15EB682E60F05A977D89D2AC84D51D9231334B08B171878E41FD9663A2ACAF"&&
            Pin("GroupOrderSha")=="EB7A4367653C4AE97769ED118F4251A03DEF943D972C7E77438E0BB64CB94530"&&
            Pin("RawGraphSha")=="3B36C98ED26729EEF1D53D53A2B1010615AFF38F0E562CE4EBDC86BF766E18E5"&&m.GetProperty("RawGraphBytes").GetInt32()==3004532&&
            Pin("SourceBakSha")=="4415A67C349CEC64AC6B35FCE3A2A004D5057C5F2498BB9569B1E03B763BD1AB"&&
            Pin("TargetSha")=="0B1878EE381E6DF60EE8874C5F1807DAE2CE228232100FB54E3642B43D8FF28D"&&
            Pin("TargetDescriptor")=="finalQAA-target.json"&&
            Pin("PlanSha")==SummaryThirtyPlanSha&&Pin("RolePacketSha")==SummaryThirtyRolePacketSha&&
            f.Database==target.RootElement.GetProperty("Database").GetString()&&f.DatabaseGuid==target.RootElement.GetProperty("DatabaseGuid").GetGuid()&&
            f.Database==source.InitialCatalog&&f.DataSource==source.DataSource&&f.Database==cs.InitialCatalog&&f.DataSource==cs.DataSource&&cs.IntegratedSecurity&&
            f.DatabaseGuid==Guid.Parse(E("GMC_INPUT_DATABASE_GUID"))&&f.Epoch==Guid.Parse(E("GMC_COST_EPOCH"))&&f.Deployment==E("GMC_COST_DEPLOYMENT")&&
            !File.Exists(f.Marker),"exact dedicated J0 manifest target and unused marker");
        int I(JsonElement row,string key)=>row.GetProperty(key).GetInt32();
        long L(JsonElement row,string key)=>row.GetProperty(key).GetInt64();
        long? OptionalLong(JsonElement row,string key)=>row.GetProperty(key).ValueKind==JsonValueKind.Null?null:L(row,key);
        int? OptionalInt(JsonElement row,string key)=>row.GetProperty(key).ValueKind==JsonValueKind.Null?null:I(row,key);
        string? OptionalString(JsonElement row,string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind!=JsonValueKind.Null?v.GetString():null;
        double? NativeNumber(JsonElement row,string key)
        {
            var v=row.GetProperty(key);
            if(v.ValueKind==JsonValueKind.Null)
            {SummaryThirtyNeed(row.GetProperty(key+"Bits").ValueKind==JsonValueKind.Null,"exact reviewed null bit marker");return null;}
            var d=v.ValueKind==JsonValueKind.String?double.Parse(v.GetString()!,NumberStyles.Float,CultureInfo.InvariantCulture):v.GetDouble();
            SummaryThirtyNeed(double.IsFinite(d)&&BitConverter.DoubleToInt64Bits(d).ToString("X16",CultureInfo.InvariantCulture)==row.GetProperty(key+"Bits").GetString(),
                "finite reviewed native literal exact IEEE bits "+L(row,"Id"));
            return d;
        }
        long[] Ids(JsonElement array)=>array.EnumerateArray().Select(id=>id.GetInt64()).ToArray();
        var top=Ids(m.GetProperty("TopOrder"));var groups=m.GetProperty("Groups").EnumerateArray().Select(Ids).ToArray();
        SummaryThirtyNeed(Ids(m.GetProperty("AIds")).SequenceEqual(SummaryFourA)&&Ids(m.GetProperty("QtyIds")).SequenceEqual(SummaryThirtyIds)&&
            top.Length==431&&groups.Length==169&&top.Distinct().Count()==431&&groups.SelectMany(ids=>ids).Distinct().Count()==431&&
            groups[7].SequenceEqual(SummaryFourA),"exact fixed reviewed role roster and whole selector partition");
        var rs=m.GetProperty("Rows").EnumerateArray().ToArray();
        SummaryThirtyNeed(rs.Length==31&&rs.Select(row=>L(row,"Id")).SequenceEqual(SummaryFourA.Concat(SummaryThirtyIds))&&
            I(rs[0],"GroupIndex")==8&&I(rs[1],"GroupIndex")==8&&I(rs[0],"TopIndex")==8&&I(rs[1],"TopIndex")==18&&
            rs.Skip(2).Select(row=>I(row,"GroupIndex")).SequenceEqual(rs.Skip(2).Select(row=>I(row,"GroupIndex")).Distinct().Order())&&
            rs.Skip(2).Select(row=>I(row,"GroupIndex")).Distinct().Count()==29&&rs.Skip(2).All(row=>I(row,"GroupIndex") is >8 and <=169)&&
            rs.All(row=>I(row,"TopIndex") is >0 and <=431&&I(row,"GroupIndex") is >0 and <=169&&
                top[I(row,"TopIndex")-1]==L(row,"Id")&&groups[I(row,"GroupIndex")-1].Contains(L(row,"Id"))&&
                row.GetProperty("FormulaHex").GetString()=="7B007D00"&&I(row,"FormulaBytes")==4&&
                row.GetProperty("FormulaSha").GetString()=="BBAA971BC41901DB6F76AEA6EC5F59B97567AA1FCAE8B7ABC2533F1375BC61BE"&&
                row.GetProperty("Parent").ValueKind==JsonValueKind.Null&&row.GetProperty("StageSource").ValueKind==JsonValueKind.Null&&
                row.GetProperty("SystemStageSource").ValueKind==JsonValueKind.Null&&row.GetProperty("AreaManual").ValueKind==JsonValueKind.Null&&
                row.GetProperty("Fact").ValueKind==JsonValueKind.Null&&I(row,"Outside")==0&&row.GetProperty("DependencyFree").GetBoolean()&&
                I(row,"OwnerDocument")==20066&&I(row,"OwnerObject")==10016&&I(row,"OwnerCompany")==2&&
                row.GetProperty("RowPacketSha").GetString() is {Length:64})&&
            rs.Skip(2).All(row=>groups[I(row,"GroupIndex")-1].SequenceEqual(new[]{L(row,"Id")})),
            "fixed exact 31 physical roles/30 displayed selectors in native monotonic order");
        var roles=rs.Select(row=>new SummaryFourRole(L(row,"Id"),L(row,"System"),L(row,"Catalog"),OptionalLong(row,"Procurement"),OptionalLong(row,"Supplier"),
            row.GetProperty("KeySha").GetString()!,NativeNumber(row,"Qty")!.Value,NativeNumber(row,"Sale"),NativeNumber(row,"Plan"),
            NativeNumber(row,"WorkCost"),NativeNumber(row,"WorkSell"),NativeNumber(row,"WorkPrice"),OptionalString(row,"NameHex"),OptionalString(row,"UnitHex"),
            OptionalString(row,"SupplierHex"),OptionalInt(row,"ExtraBytes"),OptionalString(row,"ExtraSha"),row.GetProperty("ExtraNull").GetBoolean(),
            OptionalString(row,"NameSha"),OptionalString(row,"UnitSha"),OptionalString(row,"SupplierSha"),NativeNumber(row,"Target"))).ToArray();
        SummaryThirtyNeed(roles.All(r=>r.Id>0&&r.System>0&&r.Catalog>0&&r.KeySha is {Length:64}&&r.NameSha is {Length:64}&&r.UnitSha is {Length:64}&&r.Qty>=0d&&
            r.Procurement.HasValue==r.Supplier.HasValue&&(!r.Procurement.HasValue?r.SupplierSha is null:r.Procurement>0&&r.Supplier>0&&r.SupplierSha is {Length:64})&&
            (r.ExtraNull?r.ExtraBytes is null&&r.ExtraSha is null:r.ExtraBytes is >=0&&r.ExtraSha is {Length:64}))&&
            roles.Where(r=>r.Procurement.HasValue).Select(r=>r.Procurement).Distinct().Count()==30&&
            roles.Take(2).All(r=>r.Supplier==30&&r.Sale==18180d&&r.Qty==1d&&r.ExtraBytes==0&&r.Target==18191d)&&
            roles.Skip(2).All(r=>r.Target==r.Qty+1d&&r.ExtraBytes is >=0 and <=710)&&
            rs.Take(2).All(row=>row.GetProperty("TargetField").GetString()=="Sale")&&rs.Skip(2).All(row=>row.GetProperty("TargetField").GetString()=="Qty")&&
            rs.All(row=>OptionalLong(row,"Procurement") is long ? I(row,"ProcurementCount")==1&&L(row,"SupplierRowId")==L(row,"Supplier")&&
                row.GetProperty("Source").GetString()=="buy"&&row.GetProperty("Stage").GetString()=="plan"&&
                row.GetProperty("ProcurementSourceSha").GetString()=="AE7E47C4835AB0C2E2389EF431EA1B14C6A10F68F2FC74EF427C00E49C2822E2"&&
                row.GetProperty("ProcurementStageSha").GetString()=="3E414D88A740A846382C46E7CC67B7427DFB0406ABA8C02CDFFF8D0B284CF9DD"&&
                row.GetProperty("Kind").GetString()=="retained":I(row,"ProcurementCount")==0&&row.GetProperty("SupplierRowId").ValueKind==JsonValueKind.Null&&
                row.GetProperty("Source").ValueKind==JsonValueKind.Null&&row.GetProperty("Stage").ValueKind==JsonValueKind.Null&&row.GetProperty("Kind").GetString()=="vacant")&&
            rs.All(row=>I(row,"ExtraBytes")==0?row.GetProperty("ExtraShape").GetString()=="EMPTY":row.GetProperty("ExtraShape").GetString()=="src:String")&&
            roles.Skip(2).Count(r=>r.Procurement.HasValue&&r.ExtraBytes>0)==22&&
            roles.Skip(2).Count(r=>r.Procurement.HasValue&&r.ExtraBytes==0)==6&&roles[^1] is {Id:68663,Procurement:null,Supplier:null,ExtraBytes:0},
            "exact reviewed 22 src-only retained, 6 empty retained, 1 vacant literal quantities");
        var extraSuppliers=roles.Where(r=>r.Supplier.HasValue&&r.Supplier is not (12 or 30)).Select(r=>r.Supplier!.Value).Append(9L).Distinct().Order().ToArray();
        // Input dwell bound only stops the known prefix. It never simulates
        // a product refusal or causes a partial unknown retry.
        var plan=new SummarySamePresentPlan("SUMMARY_SAME_PRESENT_THIRTY",roles,SummaryFourA,SummaryThirtyIds,
            rs.Select(row=>I(row,"TopIndex")-1).ToArray(),
            new[]{I(rs[0],"GroupIndex")-1}.Concat(rs.Skip(2).Select(row=>I(row,"GroupIndex")-1)).ToArray(),extraSuppliers,10000,top,groups);
        return (f,plan);
    }
    internal static void RequireSummarySamePresentQtyThirtyTarget(string connection,int document)=>_ = SummaryThirtyTarget(connection,document);
    internal static int RunSummarySamePresentQtyThirty(EstimateView page,string connection,string nonce,int document)
    {
        var (fixture,plan)=SummaryThirtyTarget(connection,document);
        return RunSummarySamePresentQtyPlan(page,connection,nonce,document,fixture,plan);
    }
}
