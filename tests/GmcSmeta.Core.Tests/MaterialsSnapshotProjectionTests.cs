using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSnapshotProjectionTests
{
    private static Dictionary<string, object?> Position(long id, long system, int order) => new()
    {
        ["id"]=id,["system_id"]=system,["order"]=order,["parent_id"]=null,["out_of_kp"]=false,
        ["name"]="Материал "+id,["unit"]="м",["qty"]=2.5d,["price"]=12.75d,["purchase_price"]=10d,
        ["cost_color"]="#abc",["cost_note"]="пометка",["extra_json"]=""
    };
    private static string Context(string suppliers,string tags="[]") => JsonSerializer.Serialize(
        Enumerable.Range(0,13).Select(i=>i==3?suppliers:i==1?tags:"[]").ToArray());
    private static CellWriteBaseline Image(bool sql=true, string? context=null, bool duplicateProcurement=false)
    {
        var tables=new Dictionary<string,List<Dictionary<string,object?>>>
        {
            ["contract"]=[new(){["id"]=1L,["form"]="",["transport_amount"]=125.5d,["transport_cost"]=88.75d,["transport_note"]="transport",["locked"]=true}],
            ["systems"]=[new(){["id"]=50L,["contract_id"]=1L,["order"]=2,["name"]="B",["parent_id"]=null},
                new(){["id"]=10L,["contract_id"]=1L,["order"]=1,["name"]="A",["parent_id"]=50L}],
            ["positions"]=[Position(9,50,1),Position(8,10,2),Position(7,10,1)],
            ["procurement"]=[new(){["position_id"]=8L,["cost_price"]=7.5d,["supplier_id"]=42L}]
        };
        tables["positions"][1]["parent_id"]=7L;
        if (duplicateProcurement)
            tables["procurement"].Add(new(tables["procurement"][0]));
        return new CellWriteBaseline(new UndoSnapshot(1,tables,sql),context??Context("[{\"id\":42,\"name\":\"Поставщик\"}]"));
    }
    private static CostMaterialsData? Project(CellWriteBaseline image) =>
        SqlServerCostSummary.TryMaterialsFromPublishedBaseline(image,1,"rev","rev");

    [Fact]
    public void ReconstructsSqlOrderJoinsMoneyAndTransportWithoutChangingSnapshot()
    {
        var image=Image();var before=image.Snapshot.Canonical;var data=Project(image)!;
        Assert.NotNull(data);Assert.Equal(new long[]{10,50},data.Systems.Select(s=>s.Id));
        Assert.True(data.Systems[0].IsSub);Assert.Equal(50L,data.Systems[0].ParentId);
        Assert.Equal(new long[]{7,8,9},data.Positions.Select(p=>p.Id));
        var p=data.Positions[1];Assert.Equal(7L,p.ParentId);Assert.Equal(2.5m,p.Qty);Assert.Equal(12.75m,p.Price);
        Assert.Equal(10m,p.Plan);Assert.Equal(7.5m,p.Fact);Assert.Equal(7.5m,p.UnitCost);Assert.Equal("Поставщик",p.Supplier);
        Assert.Equal("#abc",p.CostColor);Assert.Equal("пометка",p.CostNote);Assert.False(p.Work);
        Assert.Equal(125.5m,data.TransportAmount);Assert.Equal(88.75m,data.TransportCost);Assert.True(data.Locked);
        Assert.Equal("transport",data.TransportNoteJson);Assert.Equal(before,image.Snapshot.Canonical);
    }
    [Theory]
    [InlineData("""{"round_rows":false}""",(int)TagRules.RoundRowsRule.Disabled)]
    [InlineData("""{"round_rows":true}""",(int)TagRules.RoundRowsRule.Enabled)]
    [InlineData("{}",(int)TagRules.RoundRowsRule.Absent)]
    public void ExistingNativeBaselineCarriesRuleAndPhysicalFloatBitsWithoutAnotherRead(string json,int rule)
    {
        var tag=JsonSerializer.Serialize(new[]{new{key="kp",rules=json}});
        var image=Image(context:Context("""[{"id":42,"name":"a"}]""",tag));
        image.Snapshot.Rows("contract")[0]["form"]="kp";
        var row=image.Snapshot.Rows("positions")[1];row["qty"]=2.67499951d;row["price"]=2.67500049d;
        var data=Assert.IsType<CostMaterialsData>(Project(image));
        Assert.Equal((TagRules.RoundRowsRule)rule,data.RowRounding!.Value.Rule);
        Assert.Equal("kp",data.NativeRowRounding!.Form);
        var leaf=data.Positions.Single(p=>p.Id==8);
        Assert.Equal(Totals.NativeClientValues.Read(2.67499951d,2.67500049d,null),leaf.NativeReadValues);
        Assert.Null(leaf.NativeSaleValues); // component is evidence, not ordinary sale admission
    }

    [Fact]
    public void OutOfKpAndNullableFinancialValuesMatchReaderSemantics()
    {
        var image=Image();var rows=image.Snapshot.Rows("positions");
        rows[0]["out_of_kp"]=1;rows[2]["qty"]=null;rows[2]["price"]=null;rows[2]["purchase_price"]=null;rows[2]["name"]=null;
        var data=Project(image)!;Assert.Equal(new long[]{7,8},data.Positions.Select(p=>p.Id));
        Assert.Equal(0m,data.Positions[0].Qty);Assert.Equal(0m,data.Positions[0].Price);
        Assert.Null(data.Positions[0].Plan);Assert.Null(data.Positions[0].Fact);Assert.Equal("",data.Positions[0].Supplier);
        Assert.Equal("",data.Positions[0].Name);
    }
    [Fact]
    public void ZeroFactOverridesPlanAndMissingSupplierHasLeftJoinEmptyName()
    {
        var image=Image();var p=image.Snapshot.Rows("procurement")[0];p["cost_price"]=0d;p["supplier_id"]=99L;
        var row=Project(image)!.Positions.Single(x=>x.Id==8);Assert.Equal(0m,row.UnitCost);Assert.Equal("",row.Supplier);
    }
    [Fact]
    public void NullSupplierNameAndNullFactKeepPlan()
    {
        var image=Image(context:Context("[{\"id\":42,\"name\":null}]"));
        image.Snapshot.Rows("procurement")[0]["cost_price"]=null;
        var row=Project(image)!.Positions.Single(x=>x.Id==8);Assert.Equal("",row.Supplier);Assert.Equal(10m,row.UnitCost);
    }
    [Theory]
    [InlineData("", "rev")][InlineData(null,"rev")][InlineData("rev","other")][InlineData("rev","REV")]
    public void RevisionDoubtNeverUsesSnapshot(string? expected,string? observed) =>
        Assert.Null(SqlServerCostSummary.TryMaterialsFromPublishedBaseline(Image(),1,expected,observed));
    [Fact]
    public void MissingHistoricalOrOtherDocumentImageFallsBack()
    {
        Assert.Null(SqlServerCostSummary.TryMaterialsFromPublishedBaseline(null,1,"rev","rev"));
        Assert.Null(Project(Image(sql:false)));
        Assert.Null(SqlServerCostSummary.TryMaterialsFromPublishedBaseline(Image(),2,"rev","rev"));
    }
    [Theory]
    [InlineData("positions","cost_color")][InlineData("positions","order")]
    [InlineData("procurement","cost_price")][InlineData("contract","locked")]
    public void MissingColumnFallsBackInsteadOfInventingValue(string table,string column)
    { var image=Image();image.Snapshot.Rows(table)[0].Remove(column);Assert.Null(Project(image)); }
    [Theory]
    [InlineData("not json")][InlineData("[]")][InlineData("[null]")]
    public void UnsupportedContextFallsBack(string value) => Assert.Null(Project(Image(context:value)));
    [Fact]
    public void AmbiguousProcurementOrSupplierFallsBack()
    {
        Assert.Null(Project(Image(duplicateProcurement:true)));
        Assert.Null(Project(Image(context:Context("[{\"id\":42,\"name\":\"a\"},{\"id\":42,\"name\":\"b\"}]"))));
    }
    [Fact]
    public void SqlIntegerWidthsAndNullOrderingArePreserved()
    {
        var image=Image();image.Snapshot.Rows("systems")[0]["id"]=50;image.Snapshot.Rows("systems")[0]["order"]=null;
        Assert.Equal(new long[]{50,10},Project(image)!.Systems.Select(s=>s.Id));
        image.Snapshot.Rows("positions")[0]["id"]=9d;Assert.Null(Project(image));
    }
    [Fact]
    public void CancellationIsNotSwallowedAsFallback()
    {
        Assert.Throws<OperationCanceledException>(()=>SqlServerCostSummary.TryMaterialsFromPublishedBaseline(Image(),1,"rev","rev",new CancellationToken(true)));
    }

    [Fact]
    public void WorkAreaAndSixDecimalRoundingUseTheReaderRules()
    {
        var image=Image();var p=image.Snapshot.Rows("positions")[2];
        p["name"]="Пусконаладочные работы";p["extra_json"]="{\"m2\":{}}";p["qty"]=1.2345675d;
        var result=Project(image)!.Positions.Single(x=>x.Id==7);
        Assert.True(result.Work);Assert.True(result.IsAreaSummary);Assert.Equal(1.234568m,result.Qty);
    }

    [Fact]
    public void ContractDefaultsAndLegacyFlagsPreserveNullSemantics()
    {
        var image=Image();var c=image.Snapshot.Rows("contract")[0];
        c["transport_amount"]=null;c["transport_cost"]=null;c["transport_note"]=null;c["locked"]=1;
        var result=Project(image)!;Assert.Equal(0m,result.TransportAmount);Assert.Null(result.TransportCost);
        Assert.Equal("",result.TransportNoteJson);Assert.True(result.Locked);
    }
}
