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

    [Fact]
    public void SameSingletonLabelsNeverMergeIntoExistingOrPendingNormalizedKey()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55,null,null,"",null,"1","0",false,true);
        var first=new Row(17,11,null,null,false,V("Panel"),V("pcs"),V(6L),V(2d),V(null),V(null),V(null));
        var second=first with {Id=18,Catalog=V(7L),Name=V("Valve")};
        var extra=first with {Id=19,Catalog=V(8L),Name=V("Fan")};
        SqlEstimateIdentityOriginal Original(params Row[] rows)=>new(nonce,owner,rows){EstimateCells=true};
        CostSummaryRow Visible(Row r)=>new(r.Id,r.System,(string)r.Name.Value!,(string)r.Unit.Value!,2m,"",0m,0m,0m,0m,
            false,false,false,false,null,0m,null,null,false,null,false,false){ProcurementIdentityKnown=true,NativeProcurementId=73L+r.Id};
        var source=Original(first,second);
        var data=new CostSummaryData([], [Visible(first),Visible(second)], [], [], 0m){Origin=new(12,"qa","pilot","",true)};
        var session=Guid.NewGuid();
        SqlEstimateIdentityCommand Label(SqlEstimateIdentityOriginal original,long id,string field,string input,Guid? actor=null)=>
            SqlEstimateIdentityCommand.CreateCostTabRootText(original,id,field,input,Guid.NewGuid(),actor??session);
        bool Can(SqlEstimateIdentityOriginal original,CostSummaryData shown,long id,string field,SqlEstimateIdentityCommand next,
            params SqlEstimateIdentityCommand[] prior)=>SqlEstimateIdentityCommand.KeepsSummarySameSingletonDestination(original,shown,id,field,next,prior);
        var a=Label(source,17,"name","Air diffuser");
        var b=Label(source,18,"unit","piece");
        Assert.True(Can(source,data,17,"name",a));
        Assert.True(Can(source,data,18,"unit",b,a));
        Assert.True(Can(source,data,17,"name",Label(source,17,"name","PANEL")));
        Assert.False(Can(source,data,18,"name",Label(source,18,"name"," air DIFFUSER "),a));
        Assert.False(Can(source,data,17,"name",Label(source,17,"name","Valve")));
        Assert.False(Can(source,data,17,"unit",Label(source,17,"unit","piece"),a));
        Assert.False(Can(source,data,17,"name",b));
        Assert.False(Can(source,data with {Rows=[Visible(first),Visible(second),Visible(extra with {Name=V("Air diffuser")})]},17,"name",a));
        Assert.False(Can(source,data with {Rows=[Visible(first),Visible(second),Visible(extra with {Name=V("Panel")})]},17,"name",a));
        Assert.False(Can(source,data with {Rows=[Visible(second)]},17,"name",a));
        var hidden=Original(first,second,extra with {Name=V("Air diffuser")});
        Assert.False(Can(hidden,data,17,"name",Label(hidden,17,"name","Air diffuser")));
        Assert.False(Can(source,data,18,"unit",b,Label(Original(first,second),17,"name","Air diffuser")));
        Assert.False(Can(source,data,18,"unit",b,Label(source,17,"name","Air diffuser",Guid.NewGuid())));
    }
}
