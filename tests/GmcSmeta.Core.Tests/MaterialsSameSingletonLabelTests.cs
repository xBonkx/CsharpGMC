using GmcSmeta.Core.Db;
using Row=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSameSingletonLabelTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    [Theory]
    [InlineData("name",null)]
    [InlineData("unit",null)]
    [InlineData("name",73L)]
    [InlineData("unit",73L)]
    public void FullTopAndNativeSingletonAndDestinationMustAgree(string field,long? procurement)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55,null,null,"",null,"1","0",false,true);
        var first=new Row(17,11,null,null,false,V("Panel"),V("pcs"),V(6L),V(2d),V(null),V(null),V(null));
        var second=first with {Id=18,Catalog=V(7L),Name=V("Valve")};
        var extra=first with {Id=19,Catalog=V(8L),Name=V("Fan")};
        SqlEstimateIdentityOriginal Original(params Row[] rows)=>new(nonce,owner,rows){EstimateCells=true};
        CostMaterialsPosition Visible(Row r,long? pr)=>new CostMaterialsPosition(r.Id,r.System,r.Parent,(string)r.Name.Value!,
            (string)r.Unit.Value!,2m,3m,4m,null,pr is null?"":"Supplier","","",false){NativeProcurementId=pr}
            .CaptureNativeSaleInputs(2d,3d).CaptureNativeCostInputs(4d,null,true,pr is null?null:12L);
        var source=Original(first,second);
        var a=Visible(first,procurement);var b=Visible(second,73L);
        var data=new CostMaterialsData([], [a,b], 0m,null,false);
        bool Can(SqlEstimateIdentityOriginal s,CostMaterialsData d,CostMaterialsPosition p,long? pr=73L)=>
            SqlEstimateIdentityCommand.SupportsMaterialsSameSingletonText(s,d,p,field,pr);
        Assert.True(Can(source,data,a,procurement));
        Assert.False(Can(source,data,a with {},procurement)); // identity of actual mounted source
        Assert.False(Can(source,data with {Positions=[a,b,Visible(extra with {Name=V(" PANEL ")},null)]},a,procurement));
        Assert.False(Can(Original(first,second,extra with {Name=V(" PANEL ")}),data,a,procurement));
        Assert.False(Can(source,data with {Locked=true},a,procurement));
        Assert.False(Can(source,data,a,procurement is null?73L:null));
        Assert.False(Can(source,data with {Positions=[b]},a,procurement));
        Assert.False(Can(Original(first,second with {Parent=17}),data,a,procurement));
        Assert.False(Can(Original(first with {StageSource=2,SourceOwner=3},second),data,a,procurement));
        Assert.False(Can(Original(first with {Manual=V(0d)},second),data,a,procurement));
        var fact=a with {Fact=0m};
        Assert.False(Can(source,data with {Positions=[fact,b]},fact,procurement));
        var session=Guid.NewGuid();
        SqlEstimateIdentityCommand Label(SqlEstimateIdentityOriginal original,long id,string f,string input,Guid? actor=null)=>
            SqlEstimateIdentityCommand.CreateCostTabRootText(original,id,f,input,Guid.NewGuid(),actor??session);
        bool Destination(SqlEstimateIdentityOriginal original,CostMaterialsData view,CostMaterialsPosition p,string f,
            SqlEstimateIdentityCommand label,params SqlEstimateIdentityCommand[] prior)=>
            SqlEstimateIdentityCommand.KeepsMaterialsSameSingletonDestination(original,view,p,f,label,prior);
        var rename=Label(source,17,"name","Air diffuser");var unit=Label(source,18,"unit","piece");
        Assert.True(Destination(source,data,a,"name",rename));
        Assert.True(Destination(source,data,b,"unit",unit,rename));
        Assert.True(Destination(source,data,a,"name",Label(source,17,"name","PANEL")));
        Assert.False(Destination(source,data,a,"name",Label(source,17,"name","Valve")));
        Assert.False(Destination(source,data,b,"name",Label(source,18,"name"," Air DIFFUSER "),rename));
        Assert.False(Destination(source,data,a,"unit",Label(source,17,"unit","piece"),rename));
        Assert.False(Destination(source,data with {Positions=[a,b,Visible(extra with {Name=V("Air diffuser")},null)]},a,"name",rename));
        var hidden=Original(first,second,extra with {Name=V("Air diffuser")});
        Assert.False(Destination(hidden,data,a,"name",Label(hidden,17,"name","Air diffuser")));
        Assert.False(Destination(source,data,b,"unit",unit,Label(source,17,"name","Air diffuser",Guid.NewGuid())));
    }
}
