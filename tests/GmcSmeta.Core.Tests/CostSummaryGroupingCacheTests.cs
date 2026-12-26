using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

// The separate CostSummaryGroupingCache is gone. The embedded Summary uses
// the immutable search index below; WPF SummaryRowSequenceChecks exercises the
// actual rendered KP group cache (snapshot/marks/order/filter/collapse).
public sealed class CostSummaryGroupingCacheTests
{
    [Fact]
    public void EmbeddedIndexReusesExactRowsAndLabelsWithoutResurrectingStaleMembership()
    {
        var row=new CostSummaryRow(1,1,"Node","ea",2m,"Supplier",
            5m,10m,0m,0m,false,false,true,true,2.5m,5m,null,null,false,2.5m,false,false);
        var rows=SqlServerCostSummary.OwnFinancialRows([row],default);
        var labels=new Dictionary<long,string>{{1,"Alpha"}};
        var first=new CostSummarySearchIndex(rows,labels);
        Assert.Same(first,first.Refresh(rows,labels,out var same));
        Assert.True(same);
        Assert.Same(row,Assert.Single(first.Filter("Alpha",null,false,CostMissingPrice.None)));
        labels[1]="Beta";
        var renamed=first.Refresh(rows,labels,out same);
        Assert.True(same);
        Assert.NotSame(first,renamed);
        Assert.Empty(renamed.Filter("Alpha",null,false,CostMissingPrice.None));
        Assert.Same(row,Assert.Single(renamed.Filter("Beta",null,false,CostMissingPrice.None)));
        Assert.Same(row,Assert.Single(first.Filter("Alpha",null,false,CostMissingPrice.None)));

        var changed=row with {Name="Changed",Supplier="Other"};
        var next=SqlServerCostSummary.OwnFinancialRows([changed],default);
        var updated=renamed.Refresh(next,labels,out same);
        Assert.True(same);
        Assert.NotSame(renamed,updated);
        Assert.Same(changed,Assert.Single(updated.Filter("Changed",null,false,CostMissingPrice.None)));
        Assert.Empty(updated.Filter("Node",null,false,CostMissingPrice.None));
        Assert.Same(row,Assert.Single(renamed.Filter("Node",null,false,CostMissingPrice.None)));
    }
}
