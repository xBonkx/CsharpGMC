using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryLegalTransportWorkbookLinkTests
{
    [Theory]
    [InlineData("main","7")]
    [InlineData("dop","")]
    [InlineData("kp","")]
    public void ExactDirectLegalLinkOwnsTypedTransportAndReversesOnlyFromConfirmedChild(string kind,string annex)
    {
        var owner=Owner(kind,annex);var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var articles=Original(owner);
        var command=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,articles,Guid.NewGuid(),session,12.5m,16m,"",[],Guid.NewGuid());
        var before=new SqlTotalsArticleCommand.StageTransportPostimage(articles,SqlWriteValue.From(2d));
        Assert.True(command.CanUseDirectLegalWorkbookTransport(owner,before));
        Assert.Equal(kind!="kp",command.RequiresLegalTransportJournalProof);
        // Production obtains the retained peer digest through the typed SQL
        // reader; this isolated test only exercises exact native link shape
        // and the proven inverse, not actual SQL authorization.
        var link=(SqlSummaryWorkbookLegalTransportLink)typeof(SqlSummaryWorkbookLegalTransportLink)
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single()
            .Invoke([command,owner,before,new string('A',64)]);
        var part=command.AsLegalWorkbookTransportPart(link);
        Assert.True(link.Matches(part));
        Assert.Same(link,Assert.IsAssignableFrom<ISqlSummaryWorkbookLegalTransportPart>(part).LegalTransportLink);
        Assert.Same(command,part.NativeAdapter);
        Assert.Equal(14d,link.Amount.Expected.Value);
        Assert.Equal(16d,link.Amount.Desired.Value);
        Assert.Equal(12.5d,link.After.Articles.Value(SqlTotalsArticle.TransportCost).Value);
        Assert.Equal("",link.After.Articles.TransportNote!.Value);
        Assert.Equal(before.Discount,link.After.Discount);
        Assert.Equal(before.Articles.Value(SqlTotalsArticle.SmrAmount),link.After.Articles.Value(SqlTotalsArticle.SmrAmount));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var operation=Guid.NewGuid();
        var undo=part.CreateInverse(session,result,operation);
        var reversed=Assert.IsAssignableFrom<ISqlSummaryWorkbookLegalTransportPart>(undo).LegalTransportLink;
        Assert.True(reversed.Matches(undo));
        Assert.Equal(operation,reversed.NativeTransport.Intent.OperationId);
        Assert.Equal(link.MaskedPeerDigest,reversed.MaskedPeerDigest);
        Assert.NotEqual(link.Digest,reversed.Digest);
        Assert.Equal(link.Amount.Expected,reversed.Amount.Desired);
        Assert.Equal(link.Amount.Desired,reversed.Amount.Expected);
        Assert.True(SqlTotalsArticleCommand.SameLegalMixedTransportHeader(link.Before,reversed.After));
        Assert.Throws<InvalidOperationException>(()=>part.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>part.CreateInverse(session,
            new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var other=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,articles,Guid.NewGuid(),session,12.5m,16m,"",[],Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(()=>other.AsLegalWorkbookTransportPart(link));
    }

    [Fact]
    public void ActsOrStageGroupCannotUseIndependentLegalWorkbookTransport()
    {
        var owner=Owner("main","7");var nonce=Guid.NewGuid().ToString("N");
        var articles=Original(owner,acts:true);
        var command=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,articles,Guid.NewGuid(),Guid.NewGuid(),12m,16m,"",[],Guid.NewGuid());
        Assert.False(command.CanUseDirectLegalWorkbookTransport(owner,new(articles,SqlWriteValue.From(null))));
        var parent=Original(owner,stageGroup:true);
        var part=SqlTotalsArticleCommand.CreateParentTransportPart(nonce,parent,Guid.NewGuid(),Guid.NewGuid(),12m,16m,"",[],Guid.NewGuid(),false);
        Assert.False(part.CanUseDirectLegalWorkbookTransport(owner,new(parent,SqlWriteValue.From(null))));
    }

    [Fact]
    public void CompanyWorkbookRejectsNonIndependentOwnerOrArtificialScalarTransport()
    {
        var owner=Owner("kp","");
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var articles=Original(owner);
        var command=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,articles,Guid.NewGuid(),session,12m,16m,"",[],Guid.NewGuid());
        var before=new SqlTotalsArticleCommand.StageTransportPostimage(articles,SqlWriteValue.From(null));
        Assert.True(command.CanUseDirectLegalWorkbookTransport(owner,before));
        Assert.False(command.CanUseDirectLegalWorkbookTransport(owner with {CompanyId=null},before));
        Assert.False(command.CanUseDirectLegalWorkbookTransport(owner with {ParentKind="main"},before));
        var linked=Original(owner with {BaseContractId=6});
        var linkedCommand=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,linked,Guid.NewGuid(),session,12m,16m,"",[],Guid.NewGuid());
        Assert.False(linkedCommand.CanUseDirectLegalWorkbookTransport(linked.LegalOwner!,new(linked,SqlWriteValue.From(null))));
        var acts=Original(owner,acts:true);
        var actsCommand=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,acts,Guid.NewGuid(),session,12m,16m,"",[],Guid.NewGuid());
        Assert.False(actsCommand.CanUseDirectLegalWorkbookTransport(owner,new(acts,SqlWriteValue.From(null))));
        var single=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,articles,Guid.NewGuid(),session,
            new Dictionary<SqlTotalsArticle,decimal?>{{SqlTotalsArticle.TransportAmount,16m}});
        Assert.False(single.CanUseDirectLegalWorkbookTransport(owner,before));
    }

    private static SqlSectionIdentity Owner(string kind,string annex)=>
        kind=="kp"?new(7,92,Guid.NewGuid(),"kp","kp",30,null,null,"",null,null,null,false,true):
        new(7,92,Guid.NewGuid(),"special",kind,30,4,kind=="dop"?6L:null,annex,"0000000000000001",
            kind=="dop"?"ДС-2":"Д-1",kind=="dop"?"Д-1":null,false,true);

    private static SqlTotalsArticleOriginal Original(SqlSectionIdentity owner,bool acts=false,bool stageGroup=false)
    {
        var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
        values[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(14d);
        values[(int)SqlTotalsArticle.SmrAmount]=SqlWriteValue.From(5d);
        return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
            .Single().Invoke([7L,92L,owner.ProtocolEpoch,SqlWriteValue.From(owner.Form),values,SqlWriteValue.From(false),
                SqlWriteValue.From("sum"),true,SqlWriteValue.From("точная заметка"),owner,acts,stageGroup,false,false]);
    }
}
