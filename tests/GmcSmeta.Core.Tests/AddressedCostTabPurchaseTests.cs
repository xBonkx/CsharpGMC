using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AddressedCostTabPurchaseTests
{
    // One sparse source row, exactly the path used by the synchronous Summary paint.
    // The projected amounts are not SQL evidence, and a mismatched native price paints nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SummaryLiteralPaintRequiresMatchingPlanAndKeepsRetail(bool matches)
    {
        const long id=18;
        var original=new CostSummaryRow(id,2,"A","m",3,"",12,24,0,0,false,false,true,true,4,8,null,null,
            false,4,false,false) {ProcurementIdentityKnown=true};
        var data=new CostSummaryData([], [original], [], [], 0);
        var target=new SqlWriteTarget(SqlWriteEntity.Position,id,"purchase_price");
        var change=new SqlWriteChange(target,SqlWriteValue.From(matches ? 4d : 5d),SqlWriteValue.From(6d));
        var projected=SqlServerCostSummary.PreparedMoneyRows(data,[id],[change]);
        if (!matches) { Assert.Empty(projected); return; }
        var shown=projected[id];
        Assert.Equal(6m,shown.Plan);
        Assert.Equal(18m,shown.MCost);
        Assert.Equal(6m,shown.MatMargin);
        Assert.Equal(original.MSell,shown.MSell);
        Assert.Equal(4m,data.Rows[0].Plan);
    }

    [Fact]
    public void RealCostEditorsReuseOneNativeLaneAndKeepTheirOldFallback()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App"))) root=root.Parent;
        Assert.NotNull(root);
        string Source(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App","EstimateView."+file+".cs"));
        var adapters=Source("AddressedPurchaseCostTabs");
        Assert.Contains("QueueCompanyRow(edit.Row",adapters);
        Assert.DoesNotContain("GetOrCreateScopedQueue",adapters);
        Assert.DoesNotContain("CreateAddressedPurchase(",adapters);
        foreach (var (file,tab) in new[]{("Materials","Materials"),("CostSummary","Summary")})
        {
            var editor=Source(file);
            Assert.Contains("Capture"+tab+"Purchase(e)",editor);
            Assert.Contains("EndCostPurchase(purchase,e)",editor);
        }
    }
}
