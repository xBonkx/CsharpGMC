using GmcSmeta.Core.Db;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySameNumericSelectionTests
{
    [Fact]
    public void CompleteVacantSameSelectionRequiresBothFullMembershipsAndNativeRoles()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55,null,null,"",null,"1","0",false,true);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var a=new Row(17,11,null,null,false,V("Panel"),V("pcs"),V(6L),V(2d),V(null),V(null),V("{}"));
        var b=a with {Id=18,Name=V(" PANEL "),Unit=V("PCS")};
        var c=a with {Id=19,Name=V("Valve")};
        SqlEstimateIdentityOriginal Original(params Row[] rows)=>new(nonce,owner,rows){EstimateCells=true};
        CostSummaryRow Visible(Row r)=>new(r.Id,r.System,(string)r.Name.Value!,(string)r.Unit.Value!,2m,"",0m,0m,0m,0m,
            false,false,false,false,null,0m,null,null,false,null,false,false){ProcurementIdentityKnown=true,NativeProcurementId=null};
        var data=new CostSummaryData([], [Visible(a),Visible(b),Visible(c)], [], [], 0m){Origin=new(12,"qa","pilot","",true)};
        var original=Original(a,b,c);
        CostSummaryRow[]? Selection(SqlEstimateIdentityOriginal source,CostSummaryData shown,long[] ids,string name="Panel")=>
            SqlSummarySameNumericSelection.CompleteVacantMembers(source,shown,ids,name,"pcs");
        Assert.Equal(new long[]{17,18},Selection(original,data,[17,18])!.Select(r=>r.Id));
        Assert.Equal(new long[]{19},Selection(original,data,[19],"Valve")!.Select(r=>r.Id));
        Assert.Null(Selection(original,data,[17]));
        Assert.Null(Selection(original,data,[17,17]));
        Assert.Null(Selection(original,data,[17,19]));
        Assert.Null(Selection(Original(a,b,c with {Name=V("Panel")}),data,[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(c)]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b),Visible(c) with {Name="panel"}]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b) with {NativeProcurementId=71L},Visible(c)]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b) with {ProcurementIdentityKnown=false},Visible(c)]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b) with {FactPrice=0m},Visible(c)]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b) with {Kids=true},Visible(c)]},[17,18]));
        Assert.Null(Selection(original,data with {Rows=[Visible(a),Visible(b) with {Qty=3m},Visible(c)]},[17,18]));
        Assert.Null(Selection(Original(a,b with {Outside=null},c),data,[17,18]));
        Assert.Null(Selection(Original(a,b with {Manual=V(0d)},c),data,[17,18]));
        Assert.Null(Selection(Original(a,b,c with {Parent=17}),data,[17,18]));
        Assert.Null(Selection(new(nonce,owner with {Locked=true},[a,b,c]){EstimateCells=true},data,[17,18]));
        Assert.Null(Selection(new(nonce,owner with {StageOf=2L},[a,b,c]){EstimateCells=true},data,[17,18]));
    }
}
