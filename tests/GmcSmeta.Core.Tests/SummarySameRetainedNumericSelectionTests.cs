using GmcSmeta.Core.Db;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySameRetainedNumericSelectionTests
{
    [Fact]
    public void CompleteRetainedSameSelectionRequiresDistinctActualProcurementsAndExactPositiveSupplier()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55,null,null,"",null,"1","0",false,true);
        SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
        var a=new Row(17,11,null,null,false,V("Panel"),V("pcs"),V(6L),V(2d),V(null),V(null),V("{}"));
        var b=a with {Id=18,System=12,Name=V(" PANEL "),Unit=V("PCS")};
        var c=a with {Id=19,Name=V("Valve"),Catalog=V(7L)};
        SqlEstimateIdentityOriginal Original(params Row[] rows)=>new(nonce,owner,rows){EstimateCells=true};
        CostSummaryRow Visible(Row r,long? proc,long? supplierId,string supplier,double? fact=null)=>
            SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(r.Id,r.System,
                (string)r.Name.Value!,(string)r.Unit.Value!,2d,12d,4d,3d,4d,fact,supplier,null,null,true,proc,true,supplierId))
                .CaptureNativeComponents(NativeSummaryComponents.Empty);
        SqlServerCostSummary.SummarySupplierWitness Witness(Row r,long proc,long? supplierId,string supplier)=>
            new(proc,supplierId,"buy",supplier,r.System,owner.ObjectId,(string)r.Name.Value!,(string)r.Unit.Value!,owner.Form,
                (long?)r.Catalog.Value){NativeInvoiceFact=null};
        var sa=Visible(a,71,91,"A");var sb=Visible(b,72,91,"A");var sc=Visible(c,73,92,"B");
        var wa=Witness(a,71,91,"A");var wb=Witness(b,72,91,"A");var wc=Witness(c,73,92,"B");
        var map=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{17,wa},{18,wb},{19,wc}};
        var data=new CostSummaryData([], [sa,sb,sc], [], [], 0m){Origin=new(12,"qa","pilot","",true)};
        var original=Original(a,b,c);
        CostSummaryRow[]? Select(SqlEstimateIdentityOriginal source,CostSummaryData shown,long[] ids,
            IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? witnesses=null,string name="Panel",string supplier="A")=>
            SqlSummarySameNumericSelection.CompleteRetainedMembers(source,shown,ids,name,"pcs",supplier,witnesses??map);
        Dictionary<long,SqlServerCostSummary.SummarySupplierWitness> With(SqlServerCostSummary.SummarySupplierWitness second)=>
            new(){{17,wa},{18,second},{19,wc}};
        Assert.Same(sa,Select(original,data,[17,18])![0]);Assert.Same(sb,Select(original,data,[17,18])![1]);
        Assert.Same(sc,Assert.Single(Select(original,data,[19],name:"Valve",supplier:"B")!));
        Assert.True(SqlSummarySameNumericSelection.DisjointRetainedProcurements(map,[17,18],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(map,[17,19],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(map,[17,17],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(map,[17,18],19,74));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(With(wb with {ProcurementId=73}),[17,18],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(With(wb with {ProcurementId=71}),[17,18],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(With(wb with {NativeInvoiceFact=0d}),[17,18],19,73));
        Assert.False(SqlSummarySameNumericSelection.DisjointRetainedProcurements(With(wb with {Source=""}),[17,18],19,73));
        Assert.Null(SqlSummarySameNumericSelection.CompleteVacantMembers(original,data,[17,18],"Panel","pcs"));
        Assert.Null(Select(original,data,[17]));
        Assert.Null(Select(original,data,[17,17]));
        Assert.Null(Select(original,data,[17,19]));
        Assert.Null(Select(Original(a,b,c with {Name=V("Panel")}),data,[17,18]));
        Assert.Null(Select(original,data with {Rows=[sa,sc]},[17,18]));
        Assert.Null(Select(original,data with {Rows=[sa,sb,sa,sc]},[17,18]));
        Assert.Null(Select(original,data,[17,18],supplier:"B"));
        Assert.Null(Select(original,data,[17,18],new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{{17,wa}}));
        Assert.Null(Select(original,data,[17,18],With(wb with {Source=""})));
        Assert.Null(Select(original,data,[17,18],With(wb with {ObjectId=owner.ObjectId+1})));
        Assert.Null(Select(original,data,[17,18],With(wb with {SystemId=b.System+1})));
        Assert.Null(Select(original,data,[17,18],With(wb with {Form="other"})));
        Assert.Null(Select(original,data,[17,18],With(wb with {CatalogId=7})));
        Assert.Null(Select(original,data,[17,18],With(wb with {PositionName="Panel"})));
        Assert.Null(Select(original,data,[17,18],With(wb with {NativeInvoiceFact=0d})));
        Assert.Null(Select(original,data with {Rows=[sa,Visible(b,72,91,"A",0d),sc]},[17,18],With(wb with {NativeInvoiceFact=0d})));
        // A shared supplier caption is not a shared native supplier, and
        // a native procurement ID must be positive and distinct.
        Assert.Null(Select(original,data with {Rows=[sa,Visible(b,72,92,"A"),sc]},[17,18],With(wb with {SupplierId=92})));
        Assert.Null(Select(original,data with {Rows=[sa,Visible(b,72,91,"B"),sc]},[17,18],With(wb with {SupplierName="B"})));
        Assert.Null(Select(original,data with {Rows=[sa,Visible(b,71,91,"A"),sc]},[17,18],With(wb with {ProcurementId=71})));
        Assert.Null(Select(original,data with {Rows=[sa,Visible(b,null,null,""),sc]},[17,18],With(wb with {ProcurementId=0,SupplierId=null,SupplierName=null})));
        Assert.Null(Select(original,data with {Rows=[sa,sb with {Kids=true},sc]},[17,18]));
        Assert.Null(Select(original,data with {Rows=[sa,sb with {},sc]},[17,18])); // no copied reader-bound native evidence
        Assert.Null(Select(Original(a,b with {Outside=null},c),data,[17,18]));
        Assert.Null(Select(Original(a,b with {Manual=V(0d)},c),data,[17,18]));
        Assert.Null(Select(Original(a,b,c with {Parent=17}),data,[17,18]));
        Assert.Null(Select(new(nonce,owner with {Locked=true},[a,b,c]){EstimateCells=true},data,[17,18]));
    }
}
