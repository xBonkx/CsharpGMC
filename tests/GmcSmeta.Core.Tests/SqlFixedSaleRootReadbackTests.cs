using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Sale=GmcSmeta.Core.Db.SqlFinancialGraphCommand.AddressedLinkedSale;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFixedSaleRootReadbackTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OneGuardedPositionIdSelectionPerFixedSalePacket(int count)
    {
        var (basis,_,_)=SqlLinkedLiteralPriceSeriesTests.Basis(fixedOnly:true);
        using var conn=new SqlConnection();
        var ids=new long[]{20,10}[..count];
        using var purchase=SqlFinancialGraphCommand.AddressedPurchase.SeriesCommand(conn,null!,basis,ids);
        using var sale=Sale.FixedSeriesCommand(conn,null!,basis,ids);
        // Same complete root absence predicates + canonical linked headers and tags;
        // precisely three projected fields are added, never another root SELECT.
        Assert.StartsWith(purchase.CommandText.Replace("s.contract_id,c.name","s.contract_id,c.name,p.price,p.qty,p.extra_json"),sale.CommandText);
        Assert.Single(Regex.Matches(sale.CommandText,@"\bp\.id\s+IN\s*\(").Cast<Match>());
        Assert.Contains("WHERE p.stage_src IN(",sale.CommandText);
        Assert.Contains("WHERE parent_id IN(",sale.CommandText);
        Assert.Equal(purchase.Parameters.Count,sale.Parameters.Count);
        for(int i=0;i<ids.Length;i++)Assert.Equal(ids[i],(long)sale.Parameters["@rb"+i].Value);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("null-inverse")]
    [InlineData("price-ulp")]
    [InlineData("qty-null-to-zero")]
    [InlineData("name")]
    [InlineData("map")]
    [InlineData("area")]
    [InlineData("malformed-extra")]
    [InlineData("missing-root")]
    [InlineData("duplicate-root")]
    [InlineData("unknown-root")]
    [InlineData("missing-operand")]
    [InlineData("stage-lock")]
    [InlineData("missing-copy")]
    [InlineData("child")]
    [InlineData("extra-result")]
    public void FusedRootReadbackRequiresEveryNativeOperandAndMembership(string mode)
    {
        const SqlWriteEntity C=SqlWriteEntity.Contract,P=SqlWriteEntity.Position;
        static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var (original,_,_)=SqlLinkedLiteralPriceSeriesTests.Basis(fixedOnly:true);
        var cells=original.Graph.Cells.ToDictionary();
        long[] stages=[1,4,5,6,7];
        string[] header=["id","name","object_id","kind","stage_of","stage_rest","stage_sum","locked","form","smr_mode",
            "smr_percent","smr_amount","transport_amount","pnr_amount","material_tag_id"];
        foreach(long id in stages)
            foreach(string field in header[1..])cells.TryAdd(new(C,id,field),V(null));
        cells[new(P,20,"qty")]=V(null);
        cells[new(P,20,"price")]=V(null);
        var basis=original with{Graph=new(1,cells)};
        var indexes=SqlLinkedLiteralPriceSeriesTests.Indexes();
        var posts=new Dictionary<long,Sale>();
        foreach(long id in new[]{10L,20L})
        {
            var target=new SqlWriteTarget(P,id,"price");
            var change=new SqlWriteChange(target,cells[target],V(id==10?8d:9d));
            var proof=Sale.TryCreate(basis,indexes,id,change)!;
            Assert.True(proof.FixedOnly);
            posts.Add(id,mode=="null-inverse"?proof:proof.Advance(basis.Graph.ProjectCell(change)));
        }

        string[] names=["id","system_id","parent_id","stage_src","out_of_kp","name","unit","catalog_item_id",
            "purchase_price","formulas","name","contract_id","name","price","qty","extra_json"];
        object?[] root(long id,object? price,object? qty)=>[id,3L,null,null,false,"A","m",null,3d,"{}","S",1L,"KP",price,qty,"{}"];
        var a=root(10,mode=="null-inverse"?7d:8d,2d);
        var b=root(20,mode=="null-inverse"?null:9d,null);
        if(mode=="price-ulp")a[13]=Math.BitIncrement(8d);
        if(mode=="qty-null-to-zero")b[14]=0d;
        if(mode=="map")b[9]="{ }";
        if(mode=="name")a[5]=" A";
        if(mode=="area")a[15]="{\"m2\":true}";
        if(mode=="malformed-extra")a[15]="{";
        if(mode=="unknown-root")b[0]=30L;
        var heads=stages.Select(id=>new object?[]{id}.Concat(header[1..].Select(field=>cells[new(C,id,field)].Value)).ToArray()).ToArray();
        if(mode=="stage-lock")heads[1][7]=false;
        // Root output need not arrive in ID order: exact row membership is keyed.
        object?[][] roots=mode switch {"missing-root"=>[a],"duplicate-root"=>[b,b],_=>[b,a]};
        object?[][] copies=[[10L,110L,60L,6L,null,false],[20L,120L,60L,6L,null,false]];
        var sets=new List<(string[],object?[][])>{(mode=="missing-operand"?names[..^1]:names,roots),
            (header,heads),(["id","key","rules"],[]),
            (["stage_src","id","system_id","contract_id","parent_id","out_of_kp"],mode=="missing-copy"?copies[..1]:copies),
            (["none"],[[mode=="child"?0:1]])};
        if(mode=="extra-result")sets.Add((["extra"],[]));
        using var reader=ScriptedReader.Of(sets.ToArray());
        Assert.Equal(mode is "exact" or "null-inverse",Sale.MatchesFixedSeries(reader,basis,posts,default));
    }
}
