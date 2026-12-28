using GmcSmeta.Core.Db;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySameSingletonLabelTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    [Theory]
    [InlineData("name", null)]
    [InlineData("unit", null)]
    [InlineData("name", 73L)]
    [InlineData("unit", 73L)]
    public void RequiresTrueNormalizedSingletonAcrossBothImmutableSources(string field,long? procurement)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55,null,null,"",null,"1","0",false,true);
        var native=new Row(17,11,null,null,false,V("Panel"),V("pcs"),V(6L),V(2d),V(null),V(null),V(null));
        SqlEstimateIdentityOriginal Original(params Row[] rows)=>new(nonce,owner,rows){EstimateCells=true};
        var a=new CostSummaryRow(17,11,"Panel","pcs",2m,"",0m,0m,0m,0m,false,false,false,false,null,0m,null,null,false,null,false,false)
            {ProcurementIdentityKnown=true,NativeProcurementId=procurement};
        var data=new CostSummaryData([], [a], [], [], 0m){Origin=new(12,"qa","pilot","",true)};
        var original=Original(native);
        bool Can(SqlEstimateIdentityOriginal s,CostSummaryData d,string? f=null)=>
            SqlEstimateIdentityCommand.SupportsSummarySameSingletonText(s,d,17,11,"Panel","pcs",f??field,procurement);
        Assert.True(Can(original,data));
        var unrelated=native with {Id=18,Name=V("Other")};
        Assert.True(Can(Original(native,unrelated),data with {Rows=[a,a with {Id=18,Name="Other"}]}));
        Assert.False(Can(Original(native,unrelated with {Name=V("PANEL ") }),data));
        Assert.False(Can(original,data with {Rows=[a,a with {Id=18,Unit=" PCS"}]}));
        Assert.False(Can(original,data with {Rows=[]}));
        Assert.False(Can(original,data with {Rows=[a with {Id=18}]}));
        Assert.False(Can(original,data with {Rows=[a with {SystemId=12}]}));
        Assert.False(Can(original,data with {Rows=[a with {Unit="PCS"}]}));
        Assert.False(Can(original,data with {Rows=[a with {Fact=true,FactPrice=0m}]}));
        Assert.False(Can(original,data with {Rows=[a with {FactPrice=0m}]}));
        Assert.False(Can(original,data with {Rows=[a with {Work=true}]}));
        Assert.False(Can(original,data with {Rows=[a with {Kids=true}]}));
        Assert.False(Can(original,data with {Rows=[a with {ProcurementIdentityKnown=false}]}));
        Assert.False(Can(original,data with {Rows=[a with {NativeProcurementId=procurement is null?73L:null}]}));
        Assert.False(Can(original,data with {Origin=new(13,"qa","pilot","",true)}));
        Assert.False(Can(Original(native,unrelated with {Parent=17}),data));
        Assert.False(Can(Original(native with {StageSource=2,SourceOwner=3}),data));
        Assert.False(Can(Original(native with {Outside=null}),data));
        Assert.False(Can(Original(native with {Manual=V(0d)}),data));
        Assert.False(Can(new(nonce,owner with {Locked=true},[native]){EstimateCells=true},data));
        Assert.False(Can(original,data,"qty"));
    }
}
