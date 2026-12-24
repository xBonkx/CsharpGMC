using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryCompanyTransportExchangeTests
{
    [Fact]
    public void CompanyTransportBookUsesOneExactOwnerReceiptAndOwnInverse()
    {
        var epoch=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var owner=new SqlSectionIdentity(7,92,epoch,"kp","kp",30,null,null,"",null,null,null,false,true);
        SqlTotalsArticleOriginal Original(SqlSectionIdentity identity,bool acts=false,bool stage=false,bool target=false)
        {
            var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
            values[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
            values[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(14d);
            return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
                .Single().Invoke([7L,92L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),
                    SqlWriteValue.From("sum"),true,SqlWriteValue.From("Расчёт"),identity,acts,stage,false,target]);
        }
        var original=Original(owner);
        var data=new CostSummaryData([],[],[("Транспорт",11m,14m,"trans")],[],0m);
        SqlSummaryPriceExchange.Source? Capture(SqlTotalsArticleOriginal o)=>
            SqlSummaryPriceExchange.CaptureTransport(o,data,cursor,"server","db",nonce);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(Capture(original));
        Assert.Equal(2,source.Rows.Length);
        var changedCompany=Original(owner with {CompanyId=31L});
        Assert.NotEqual(source.Owner,Capture(changedCompany)!.Owner);
        Assert.True(SqlSummaryPriceExchange.MatchesTransportSource(original,Original(owner)));
        Assert.False(SqlSummaryPriceExchange.MatchesTransportSource(original,changedCompany));
        Assert.Null(Capture(Original(owner,acts:true)));
        Assert.Null(Capture(Original(owner,stage:true)));
        Assert.Null(Capture(Original(owner,target:true)));
        Assert.Null(Capture(Original(owner with {AgreementId=5})));
        Assert.Null(Capture(Original(owner with {CompanyId=0})));
        Assert.Null(Capture(Original(owner with {AnnexNumber="1"})));
        Assert.Null(Capture(Original(owner with {StageOf=2})));
        Assert.Null(Capture(Original(owner with {ObjectId=93})));

        var session=Guid.NewGuid();
        var cmd=SqlSummaryPriceExchange.TransportCommand(source,new Dictionary<long,string>
        {
            [(long)SqlTotalsArticle.TransportCost]="",
            [(long)SqlTotalsArticle.TransportAmount]="0"
        },nonce,session);
        Assert.NotNull(cmd.Intent.AtomicGroupId);
        Assert.Equal(3,cmd.Intent.Changes.Count);
        var companyField=new SqlWriteTarget(SqlWriteEntity.Contract,7,"company_id");
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target==companyField && e.Expected.MatchesNative(30L));
        var scope=cmd.PrepareScope(cmd.Intent);
        Assert.Contains(SqlPlainPositionRead.FieldScope(companyField,SqlWriteLockMode.Shared),scope.Requests);
        Assert.True(scope.ConflictsWith(new SqlWriteScopePlan([SqlPlainPositionRead.FieldScope(companyField,SqlWriteLockMode.Exclusive)])));
        Assert.All(scope.Requests.Where(r=>r.Mode==SqlWriteLockMode.Exclusive),r=>
            Assert.Contains(cmd.Intent.Changes,c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive)==r));
        _=SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var actual=original.Advance(receipt);
        Assert.Null(actual.Value(SqlTotalsArticle.TransportCost).Value);
        Assert.True(actual.Value(SqlTotalsArticle.TransportAmount).MatchesNative(0d));
        Assert.True(actual.TransportNote!.MatchesNative(""));
        Assert.Equal(owner,actual.LegalOwner);
        var inverse=cmd.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Contains(inverse.Intent.Expectations,e=>e.Target==companyField && e.Expected.MatchesNative(30L));
        Assert.All(inverse.Intent.Changes,c=>Assert.Contains(receipt.Changes,r=>r.Target==c.Target &&
            r.Before.Equals(c.Desired) && r.After.Equals(c.Expected)));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(()=>SqlSummaryPriceExchange.TransportCommand(
            source with {Transport=Original(owner,acts:true)},new Dictionary<long,string>{{(long)SqlTotalsArticle.TransportAmount,"5"}},
            nonce,session));
    }
}
