using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedTotalsOpeningHeaderTests
{
    private static DataTable Native(params object?[][] input)
    {
        var table=new DataTable();
        for (int i=0;i<input[0].Length;i++) table.Columns.Add("c"+i,typeof(object));
        foreach(var row in input) table.Rows.Add(row.Select(v=>v??DBNull.Value).ToArray());
        return table;
    }

    [Theory]
    [InlineData(null,false,false)]
    [InlineData("sum",true,false)]
    [InlineData("systems",false,true)]
    [InlineData("percent",true,true)]
    public void OneOwnerRowHasTheExactOldArticleAndCanonicalTermsValues(string? mode,bool locked,bool allocated)
    {
        object?[] metadata=[locked,allocated ? 23L : null,mode,mode is null ? null : "КП",mode is null ? null : -0d,
            mode is null ? null : 0.000000123d,-2.015d,4.125d,null,0d,3.015d,allocated ? 1L : 0L];
        object?[] terms=[17L,"kp",metadata[3],mode is null ? null : 20.25d,mode,
            mode is null ? null : 137d,mode is null ? null : 2.125d,metadata[7],metadata[5],
            mode is null ? null : 2.12345678901234d];
        using var mt=Native(metadata); using var mr=mt.CreateDataReader();Assert.True(mr.Read());
        using var ct=Native(terms); using var cr=ct.CreateDataReader();
        var oldMetadata=SqlServerCostTotals.ReadDisplayMetadata(mr,default);
        var oldTerms=Totals.ReadOwnedContractTerms(cr);
        using var table=Native([..metadata,..terms,true]);using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        var result=SqlServerCostTotals.ReadOpeningHeader(reader,17,default);
        Assert.Equal(oldMetadata,result.Metadata);Assert.Equal(oldTerms,result.Terms);
        Assert.Equal(allocated,result.Metadata.FromStages);Assert.Equal(locked,result.Metadata.Locked);
        Assert.Equal(mode??"sum",result.Metadata.SmrMode);Assert.Equal(mode??"",result.Terms!.Value.SmrMode);
        if(mode is not null) Assert.Equal(2.12345678901234m,result.Terms.Value.DiscountPercent);
    }

    [Theory]
    [InlineData(false,17)]
    [InlineData(true,18)]
    public void UnknownPhysicalTableOrDifferentOwnerDoesNotSupplyCanonicalTerms(bool sameTable,int id)
    {
        object?[] row=[false,null,"sum","",null,null,null,null,null,null,null,0L,
            id,"kp","",sameTable ? 20d : "must not decode a foreign VAT rate","sum",0d,0d,0d,0d,0d,sameTable];
        using var table=Native(row);using var reader=table.CreateDataReader();Assert.True(reader.Read());
        var result=SqlServerCostTotals.ReadOpeningHeader(reader,17,default);
        Assert.False(result.Metadata.Locked);Assert.Null(result.Terms);
        Assert.Null(new SqlServerCostSummary.OpeningClientInputs().Finish(17,result.Terms,new TagRules(),[],default));
    }

    [Fact]
    public void DuplicateHeaderStillRejectsPublication()
    {
        object?[] row=[false,null,"sum","",null,null,null,null,null,null,null,0L,
            17L,"kp","",null,"sum",0d,0d,0d,0d,0d,true];
        using var table=Native(row,row);using var reader=table.CreateDataReader();Assert.True(reader.Read());
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerCostTotals.ReadOpeningHeader(reader,17,default));
    }
}
