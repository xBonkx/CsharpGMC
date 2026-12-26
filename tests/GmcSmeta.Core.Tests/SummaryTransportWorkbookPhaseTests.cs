using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryTransportWorkbookPhaseTests
{
    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void OrdinaryTransportUsesTheSameExactNativeReceiptAndOwnInverse(bool buy,bool sell)
    {
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var operation=Guid.NewGuid();var group=Guid.NewGuid();
        var original=Original(epoch);
        var data=new CostSummaryData([],[],[("Транспорт",11m,14m,"trans")],[],0m);
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureTransport(original,data,cursor,"server","db",nonce));
        var changes=new Dictionary<long,string>();
        if(buy)changes.Add((long)SqlTotalsArticle.TransportCost,"12.5");
        if(sell)changes.Add((long)SqlTotalsArticle.TransportAmount,"16");
        var part=SqlSummaryPriceExchange.PrepareTransportWorkbookPart(source,changes,nonce,operation,session,group);
        Assert.Equal(SqlSummaryWorkbookPartKind.Transport,part.PartKind);
        Assert.IsType<SqlTotalsArticleCommand>(part.NativeAdapter);
        Assert.Empty(part.PositionIds);Assert.Equal(0,part.ArtifactBytes);
        Assert.Equal(operation,part.Intent.OperationId);
        Assert.Equal(group,part.Intent.AtomicGroupId);
        var standalone=SqlSummaryPriceExchange.TransportCommand(source,changes,nonce,session,operation,group);
        Assert.Equal(standalone.Intent.RequestFingerprint,part.Intent.RequestFingerprint);
        Assert.Equal(standalone.Intent.Changes,part.Intent.Changes);
        Assert.Equal(3,part.Intent.Changes.Count);
        var receipt=new SqlWriteReceipt(part.Intent,part.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var inverse=part.CreateInverse(session,result,Guid.NewGuid());
        Assert.All(inverse.Intent.Changes,c=>Assert.Contains(receipt.Changes,r=>r.Target==c.Target && r.Before.Equals(c.Desired) && r.After.Equals(c.Expected)));
        Assert.Throws<InvalidOperationException>(()=>part.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
    }

    [Fact]
    public void LinkedCompanyOrStageTransportCannotBeStagedAsOrdinary()
    {
        var epoch=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var company=new SqlSectionIdentity(7,92,epoch,"kp","kp",30,null,null,"",null,null,null,false,true);
        var direct=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,Original(epoch,company),Guid.NewGuid(),Guid.NewGuid(),12m,16m,"",[],Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(()=>direct.AsWorkbookTransportPart());
    }

    private static SqlTotalsArticleOriginal Original(Guid epoch,SqlSectionIdentity? legal=null)
    {
        var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
        values[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(14d);
        return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single().Invoke([7L,92L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),
                SqlWriteValue.From("sum"),true,SqlWriteValue.From("вычисленный транспорт"),legal,false,false,false,false]);
    }
}
