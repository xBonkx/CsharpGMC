using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryLegalTransportExchangeTests
{
    private static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
    private static SqlTotalsArticleOriginal Original(SqlSectionIdentity owner,bool acts=true,bool stage=false,bool allocated=false)
    {
        var values=SqlTotalsArticlePolicy.Articles.Select(_=>V(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportCost]=V(11d);
        values[(int)SqlTotalsArticle.TransportAmount]=V(14d);
        return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single().Invoke([owner.ContractId,owner.ObjectId,owner.ProtocolEpoch,V(owner.Form),values,V(owner.Locked),
                V("sum"),true,V("Расчёт"),owner,acts,stage,allocated,false]);
    }
    private static readonly CostSummaryData Summary=new([],[],[("Транспорт",11m,14m,"trans")],[],0m);
    private static readonly IReadOnlyDictionary<long,string> Prices=new Dictionary<long,string>
    {
        [(long)SqlTotalsArticle.TransportCost]="",[(long)SqlTotalsArticle.TransportAmount]="20"
    };

    [Theory]
    [InlineData("main","")]
    [InlineData("dop","dns")]
    [InlineData("main","special")]
    public void LegalTransportWithActsSharesOneNativeTerminalJournalAndOwnInverse(string kind,string form)
    {
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var owner=new SqlSectionIdentity(7,92,epoch,form,kind,30,31,kind=="dop"?6L:null,kind=="main"?"":"2",
            "0000000000000001","C",kind=="dop"?"C":null,false,true);
        var original=Original(owner);
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(SqlSummaryPriceExchange.CaptureTransport(original,Summary,cursor,"server","db",nonce));
        var prepared=SqlSummaryPriceExchange.PrepareTransportCommand(source,Prices,nonce,session);
        var command=Assert.IsType<SqlTotalsArticleCommand>(prepared.Adapter);
        Assert.True(command.RequiresLegalTransportJournalProof);
        Assert.Equal(3,command.Intent.Changes.Count);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.All(command.Intent.Changes,c=>Assert.Equal(7L,c.Target.Id));
        Assert.False(SqlSummaryPriceExchange.MatchesTransportSource(original,Original(owner with {AgreementVersion="0000000000000002"})));
        Assert.False(SqlSummaryPriceExchange.MatchesTransportSource(original,Original(owner,acts:false)));
        Assert.Null(SqlSummaryPriceExchange.CaptureTransport(Original(owner with {Locked=true}),Summary,cursor,"server","db",nonce));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(inverse.RequiresLegalTransportJournalProof);
        Assert.All(inverse.Intent.Changes,c=>Assert.Contains(receipt.Changes,r=>r.Target==c.Target &&
            r.Before.Equals(c.Desired) && r.After.Equals(c.Expected)));
    }

    [Fact]
    public void ParentBookUsesExistingGroupReceiptAndMaterialSharesNotTwoWriters()
    {
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        var owner=new SqlSectionIdentity(7,92,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var original=Original(owner,acts:false,stage:true);
        var money=new SqlStageTargetCommand.NativeMoney(V("sum"),V(null),V(14d),
            [new(11,false,false,"",V(null),V("sum"),V(null),V(null),V(4.2d),V(null)),
             new(12,true,false,"",V(null),V("sum"),V(null),V(null),V(9.8d),V(0d))],false);
        var parent=new SqlStageTargetCommand.ParentArticleOriginal(original,money,[],
            [new(7,10m,"full"),new(11,3m,"one"),new(12,7m,"rest")],"original");
        var group=new SqlSummaryPriceExchange.TransportStageBasis(null,parent);
        Assert.Null(SqlSummaryPriceExchange.CaptureTransport(original,Summary,cursor,"server","db",nonce));
        var source=Assert.IsType<SqlSummaryPriceExchange.Source>(
            SqlSummaryPriceExchange.CaptureTransport(original,Summary,cursor,"server","db",nonce,group));
        var command=Assert.IsType<SqlStageTargetCommand>(SqlSummaryPriceExchange.PrepareTransportCommand(source,Prices,nonce,session).Adapter);
        Assert.Contains(command.Intent.Changes,c=>c.Target.Id==11 && c.Target.Field=="transport_amount" && c.Desired.MatchesNative(6d));
        Assert.Contains(command.Intent.Changes,c=>c.Target.Id==12 && c.Target.Field=="transport_amount" && c.Desired.MatchesNative(14d));
        Assert.Contains(command.Intent.Changes,c=>c.Target.Id==7 && c.Target.Field=="transport_cost" && c.Desired.Value is null);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        // Transport's group inverse requires the real terminal snapshot
        // assigned by ParentArticlePlan.Apply after all DML and the journal.
        // Unlike the separately reviewed PNR scalar, an invented journal-only
        // receipt cannot restore a transport note or construct that snapshot.
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied,receipt,alreadyRecorded:true),Guid.NewGuid()));
        Assert.False(SqlSummaryPriceExchange.MatchesTransportGroup(group,group with {Parent=parent with {Digest="another"}}));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlSummaryPriceExchange.TransportCommand(source,Prices,nonce,session));
    }
}
