using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryOpeningNonSumSourceTests
{
    [Fact]
    public void MissingOrSyntheticModeNeverDisprovesNativeOrdinaryOpening()
    {
        Guid epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var floor=new SqlWriteFeedCursor(epoch,100,1,2);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind};
        var current=new SqlFeedSnapshot.OwnedProjectionCheckpoint(floor,kinds,true,false);
        Assert.False(SqlServerCostSummary.CanOmitOrdinarySaleOpening(null,nonce,7,current));
        var identity=new SqlSectionIdentity(7,8,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var graph=new SqlLinkedFinancialGraph.Snapshot(7,new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Contract,7,"smr_mode")]=SqlWriteValue.From("pos")
        });
        var original=new SqlFinancialGraphOriginal(nonce,identity,graph){EstimateCells=true};
        var source=new SqlFinancialGraphOriginal.UnchangedSummarySource(original,floor,kinds);
        // Caller-created maps/estimates never possess the native graph seal.
        Assert.False(SqlServerCostSummary.CanOmitOrdinarySaleOpening(source,nonce,7,current));
        Assert.False(SqlServerCostSummary.CanOmitOrdinarySaleOpening(source,nonce,7,current with
        {Cursor=new SqlWriteFeedCursor(epoch,101,1,2)}));
    }

    [Fact]
    public void BothOpeningsUseExactNativeNegativeAndKeepTheExistingDiagnosticRoute()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null && !Directory.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.Core")))dir=dir.Parent;
        Assert.NotNull(dir);
        string Source(string path)=>File.ReadAllText(Path.Combine(dir!.FullName,"src",path));
        var core=Source("GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        int begin=core.IndexOf("internal static bool CanOmitOrdinarySaleOpening",StringComparison.Ordinal);
        int end=core.IndexOf("internal readonly record struct NativeRoot",begin,StringComparison.Ordinal);
        Assert.True(begin>=0&&end>begin);
        var proof=core[begin..end];
        Assert.Contains("MatchesWarmNativeSummary(source,nonce,contract,current)",proof);
        Assert.Contains("Graph is {HasOtherContract:false,HasLinkedWarmTerms:false}",proof);
        Assert.Contains("graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,contract,\"smr_mode\")",proof);
        Assert.Contains("nativeMode.Value is \"pos\" or \"percent\" or \"systems\"",proof);
        Assert.Contains("GMC_S01_DIAGNOSTIC_CASE_ID",proof);
        Assert.Contains("CanOmitOrdinarySaleOpening(ordinaryOpeningSource,nonce,contractId,current)",
            Source("GmcSmeta.Core/Db/SqlServerCostTotals.cs"));
        Assert.Contains("CanOmitOrdinarySaleOpening(retainedFinancial,nonce,contract,checkpoint)",
            Source("GmcSmeta.App/EstimateView.ScopedSummaryFeed.cs"));
    }
}
