using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Data;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinarySaleGraphSourceTests
{
    private static SqlFinancialGraphOriginal Native(string? rules = "{\"round_rows\":false}", string key = "plain",
        string kind = "kp", string field = "formulas", object? value = null)
    {
        var c = new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Add(SqlWriteEntity e,long id,string f,object? raw) => c[new(e,id,f)] = SqlWriteValue.From(raw);
        void Header(string f,object? raw) => Add(SqlWriteEntity.Contract,1,f,raw);
        void Row(string f,object? raw) => Add(SqlWriteEntity.Position,4,f,raw);
        Header("object_id",2L); Header("kind","kp"); Header("locked",false); Header("stage_rest",false);
        Header("stage_of",null); Header("stage_sum",null); Header("form","plain"); Header("smr_mode","sum");
        Header("material_tag_id",7L); Add(SqlWriteEntity.Tag,7,"key",key); Add(SqlWriteEntity.Tag,7,"rules",rules);
        Add(SqlWriteEntity.Object,2,"archived",false); Add(SqlWriteEntity.System,3,"contract_id",1L);
        Row("system_id",3L); Row("parent_id",null); Row("stage_src",null); Row("out_of_kp",false); Row("formulas",null);
        Row("name","Материал"); Row("qty",1d); Row("price",2.67500049d); Row(field,value);
        var owner = new SqlSectionIdentity(1,2,Guid.NewGuid(),"plain",kind,null,null,null,"",null,null,null,false,true);
        return new(Guid.NewGuid().ToString("N"),owner,new(1,c));
    }

    [Theory]
    [InlineData(null,"Absent",false)]
    [InlineData("{}","Absent",false)]
    [InlineData("{\"round_rows\":true}","Enabled",true)]
    [InlineData("{\"round_rows\":false}","Disabled",false)]
    [InlineData("{broken","Malformed",false)]
    [InlineData("{\"round_rows\":null}","Malformed",false)]
    [InlineData("{\"round_rows\":0}","Malformed",false)]
    [InlineData("{\"round_rows\":false,\"round_rows\":false}","Malformed",false)]
    [InlineData("{\"round_rows\":true,\"round_rows\":false}","Malformed",true)]
    public void FullTagAndNativeGraphReadersShareExactDecision(string? json,string state,bool effective)
    {
        using var table=new DataTable();table.Columns.Add("key",typeof(string));table.Columns.Add("rules",typeof(string));
        table.Rows.Add("plain",(object?)json??DBNull.Value);
        using var reader=table.CreateDataReader();var tags=TagRules.Read(reader);
        var decision=tags.RowRounding("plain");
        Assert.Equal(state,decision.Rule.ToString());
        Assert.Equal(effective,tags.Has("plain","round_rows"));
        Assert.Equal(effective,decision.Effective);
        var summary=SqlServerCostSummary.ClientRowRounding(1,new(1,"kp","plain",0,0,0,0,0,0,1),tags);
        Assert.Equal(decision,summary);
        Assert.Equal(decision,Native(json).Graph.RowRounding("plain"));
        Assert.Null(Native(json,key:"Plain").Graph.RowRounding("plain"));
        Assert.Null(Native(json).Graph.RowRounding("another"));
    }

    [Theory]
    [InlineData("{\"round_rows\":false}","plain","kp",true)]
    [InlineData("{\"round_rows\":true}","plain","kp",false)]
    [InlineData("{}","plain","kp",false)]
    [InlineData(null,"plain","kp",false)]
    [InlineData("","plain","kp",false)]
    [InlineData("{broken","plain","kp",false)]
    [InlineData("{\"round_rows\":false,\"round_rows\":false}","plain","kp",false)]
    [InlineData("{\"round_rows\":false}","Plain","kp",false)]
    [InlineData("{\"round_rows\":false}","plain","main",false)]
    public void ExactOwnerAndTagAreRequired(string? rules,string key,string kind,bool allowed)
    {
        var native = Native(rules,key,kind);
        Assert.Equal(allowed,SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesOwner(native));
        // A synthetically assembled/projected graph has no read transaction,
        // even if its identity, rules, coordinates and all values happen to agree.
        Assert.Null(SqlLinkedFinancialGraph.OrdinarySaleSource(null!,native));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesOwner(native with
            { Identity = native.Identity with { Locked = true } }));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesOwner(native with
            { Identity = native.Identity with { CompanyId = 123 } }));
    }

    [Theory]
    [InlineData("formulas",null,3,4,2.67500049d,true)]
    [InlineData("formulas","{}",3,4,2.67500049d,true)]
    [InlineData("formulas","{\"price\":\"=2.67500049\"}",3,4,2.67500049d,false)]
    [InlineData("formulas",null,4,4,2.67500049d,false)]
    [InlineData("formulas",null,3,3,2.67500049d,false)]
    [InlineData("formulas",null,3,4,2.67499951d,false)]
    [InlineData("qty",8d,3,4,2.67500049d,false)]
    [InlineData("name","Работы по монтажу",3,4,2.67500049d,false)]
    [InlineData("parent_id",5L,3,4,2.67500049d,false)]
    [InlineData("out_of_kp",true,3,4,2.67500049d,false)]
    public void NoDisplayConversionRowSubstitutionOrFormulaCanProveNativePair(string field,object? data,
        int system,int id,double price,bool allowed)
    {
        var graph = Native(field:field,value:data).Graph;
        Assert.Equal(allowed,SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesRow(graph,system,id,1d,price));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesRow(graph,system,id,1m,price));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.MatchesRow(graph,system,id,1d,Math.BitIncrement(price)));
    }

    [Theory]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(false,true,false)]
    [InlineData(true,true,false)]
    public void MembershipProofUsesNativeOrdinalsAndRejectsLinks(bool materials,bool hasParent,bool eligible)
    {
        int[]? map = materials ? SqlMaterialsSnapshotRead.PositionGraphOrdinals : null;
        int n = (map?.Max() ?? 6) + 1;
        var row = new object?[n]; row[map?[5] ?? 5] = hasParent ? 17L : null;
        using var r = ScriptedReader.Of((Enumerable.Repeat("",n).ToArray(),[row])); r.Read();
        Assert.Equal(eligible,SqlLinkedFinancialGraph.OrdinarySaleRows.IndependentMember(SqlWriteEntity.Position,1,4,r,map));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.IndependentMember(SqlWriteEntity.Contract,1,100,r,null));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.IndependentMember(SqlWriteEntity.Act,1,4,r,null));
        Assert.False(SqlLinkedFinancialGraph.OrdinarySaleRows.IndependentMember(SqlWriteEntity.ActLine,1,4,r,null));
    }
}
