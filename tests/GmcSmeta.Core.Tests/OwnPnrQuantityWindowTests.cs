using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnPnrQuantityWindowTests
{
    [Fact]
    public void ReturnToTotalsReusesOnlyTheCurrentAcceptedPair()
    {
        var app = AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        var start = app.IndexOf("if (mode==\"totals\" && (burst.ArticlePrefix?.Read ?? burst.FooterMixed?.Read)", StringComparison.Ordinal);
        var branch = app[start..app.IndexOf("if (mode==\"totals\" && TotalsCurrent()", start, StringComparison.Ordinal)];
        var guard = branch.IndexOf("!TotalsCurrent() || !OwnsMixedArticlePublication(burst,mixedRead)", StringComparison.Ordinal);
        var reuse = branch.IndexOf("tab.SummaryAmounts ?? await", StringComparison.Ordinal);
        var calculate = branch.IndexOf("delta.ProjectSummary(", StringComparison.Ordinal);
        var check = branch.IndexOf("!Current() || !TotalsCurrent() || !OwnsMixedArticlePublication", StringComparison.Ordinal);
        var match = branch.IndexOf("sums.Data.DocumentTotals != image.Totals", StringComparison.Ordinal);
        var retain = branch.IndexOf("tab.SummaryAmounts = sums", StringComparison.Ordinal);
        Assert.True(guard >= 0 && reuse > guard && calculate > reuse && check > calculate && match > check &&
            retain > match && branch.IndexOf("PaintWarmTotals(", StringComparison.Ordinal) > retain);
    }

    private readonly Guid session=Guid.NewGuid(),epoch=Guid.NewGuid();
    private SqlWriteFeedCursor Basis => new(epoch,10,1,7);

    private SqlWriteReceipt Receipt(bool header,Guid? owner=null,long? id=null,string? formula=null,double? after=3,SqlPositionNumericField field=SqlPositionNumericField.Quantity,SqlTotalsArticle kind=SqlTotalsArticle.PnrAmount,
        Guid? operation=null,double? before=1)
    {
        SqlWriteTarget Target(string name)=>new(header?SqlWriteEntity.Contract:SqlWriteEntity.Position,id??(header?5:42),name);
        var changes=new List<SqlWriteChange>{new(Target(header?SqlTotalsArticlePolicy.Column(kind):SqlPositionNumericPolicy.Column(field)),SqlWriteValue.From(before),SqlWriteValue.From(after))};
        if(!header) changes.Add(new(Target(SqlPositionNumericPolicy.FormulaTarget(field)),SqlWriteValue.From(null),SqlWriteValue.From(formula)));
        var intent=new SqlWriteIntent(operation??Guid.NewGuid(),owner??session,header?SqlTotalsArticleCommand.FixtureKind:SqlPurchasePriceKeyCommand.FixtureKind,changes,protocolEpoch:epoch);
        return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
    }

    private SqlWriteNotification Event(SqlWriteReceipt r,long version) =>
        SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,r.ClientSessionId,epoch,r.RequestFingerprint,version);

    [Fact]
    public void StandaloneClientArticleInverseRequiresItsOwnNativeArticleAndCannotChangeTheEditorOwner()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var mode=app.IndexOf("if (mode is not null && !transportReadback)",StringComparison.Ordinal);
        var ordinary=app.IndexOf("articles = document.SmrMode==\"sum\" ? mode.OrdinaryDirectArticle ?? mode.Identity : mode.Identity;",StringComparison.Ordinal);
        var capture=app.IndexOf("Guid? directArticleInverseOperation = null;",StringComparison.Ordinal);
        var end=app.IndexOf("// Section identity is independent",capture,StringComparison.Ordinal);
        Assert.True(mode>=0 && ordinary>mode && capture>ordinary && end>capture);
        var proof=app[capture..end];
        var optIn=proof.IndexOf("SqlTotalsArticlePolicy.TryFindMixedRootArticle(inverseChange.Target.Field",StringComparison.Ordinal);
        var mismatch=proof.IndexOf("direct is null || !directArticle.MatchesReadbackOwner(direct)",StringComparison.Ordinal);
        var native=proof.IndexOf("SqlTotalsArticleOriginal.Read(conn,tx,_contractId,ct,schema32Fixture:true)",StringComparison.Ordinal);
        var receipt=proof.IndexOf("directArticle.MatchesIndependentArticle(ownArticle.Receipt,direct)",StringComparison.Ordinal);
        var witness=proof.IndexOf("directArticleInverseOperation=ownArticle.Receipt.OperationId",StringComparison.Ordinal);
        Assert.True(optIn>=0 && mismatch>optIn && native>mismatch && receipt>native && witness>receipt);
        Assert.Contains("HistoryOwnerCurrent:true",proof);
        Assert.Contains("IsDirectOwnInverse:true",proof);
        Assert.DoesNotContain("articles =",proof);
        Assert.DoesNotContain("mode =",proof);
        var terminal=app[app.IndexOf("bool Matches(SqlWriteAppliedChange change)",StringComparison.Ordinal)..];
        Assert.Contains("return loaded.DirectArticleInverseOperation==pending.Command.Intent.OperationId;",terminal);
        Assert.Contains("DirectArticleInverseOperation: directArticleInverseOperation",app);
    }

    [Fact]
    public void MixedArticlesIncludeFiveExpensesThreeClientAmountsAndTheFooterPercent()
    {
        Assert.Equal(new[]{SqlTotalsArticle.PnrCost,SqlTotalsArticle.TransportCost,SqlTotalsArticle.ConsumablesCost,
            SqlTotalsArticle.OtherCost,SqlTotalsArticle.ReserveCost,SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount,SqlTotalsArticle.SmrAmount,SqlTotalsArticle.SmrPercent},
            SqlTotalsArticlePolicy.Articles.Where(SqlTotalsArticlePolicy.IsMixedRootArticle));
        foreach(var a in SqlTotalsArticlePolicy.Articles)
        {
            Assert.Equal(a!=SqlTotalsArticle.SmrPercent,SqlTotalsArticlePolicy.AllowsMixedRootMode(a,"sum"));
            Assert.Equal(a!=SqlTotalsArticle.SmrAmount,SqlTotalsArticlePolicy.AllowsMixedRootMode(a,"percent"));
            Assert.Equal(a is not (SqlTotalsArticle.SmrPercent or SqlTotalsArticle.SmrAmount),SqlTotalsArticlePolicy.AllowsMixedRootMode(a,"pos"));
            Assert.Equal(SqlTotalsArticlePolicy.AllowsMixedRootMode(a,"pos"),SqlTotalsArticlePolicy.AllowsMixedRootMode(a,"systems"));
        }
    }

    public static IEnumerable<object[]> MixedArticleCases =>
        new[]{SqlPositionNumericField.Quantity,SqlPositionNumericField.SalePrice}
            .SelectMany(numericField=>SqlTotalsArticlePolicy.Articles.Where(SqlTotalsArticlePolicy.IsMixedRootArticle)
                .SelectMany(kind=>new[]{new object[]{numericField,kind,true},new object[]{numericField,kind,false}}));

    [Theory]
    [MemberData(nameof(MixedArticleCases))]
    public void OnlyTheTwoOrderedOwnLiteralReceiptsCanEstablishTheMixedCut(SqlPositionNumericField field,SqlTotalsArticle kind,bool articleFirst)
    {
        var a=Receipt(true,kind:kind); var b=Receipt(false,field:field);
        var first=Event(articleFirst ? a : b,11); var last=Event(articleFirst ? b : a,12);
        var cursor=new SqlWriteFeedCursor(epoch,12,1,7);
        var page=new SqlWriteFeedPage(cursor,[first,last]);
        bool Exact(SqlWriteFeedPage p)=>p.ProvesMixedRootWrites(Basis,session,5,42,a,b,field,kind,articleFirst);
        Assert.True(Exact(page));
        var wrongArticle=kind==SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount;
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,b,field,wrongArticle,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,b,field,kind==SqlTotalsArticle.SmrPercent ? SqlTotalsArticle.SmrAmount : SqlTotalsArticle.SmrPercent,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,b,field,kind,!articleFirst));
        var other=field==SqlPositionNumericField.Quantity ? SqlPositionNumericField.SalePrice : SqlPositionNumericField.Quantity;
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,b,other,kind,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,b,SqlPositionNumericField.WorkPrice,kind,articleFirst));
        Assert.False(page.ProvesCellWrites(Basis,[a,b])); // general gate is still cells only
        Assert.False(page.ProvesMixedRootWrites(Basis,session,6,42,a,b,field,kind,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,43,a,b,field,kind,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,Guid.NewGuid(),5,42,a,b,field,kind,articleFirst));
        Assert.False(Exact(new(cursor,[first,last],silentJournalEntries:true))); // a third fence or no-op
        Assert.False(Exact(new(cursor,[first,last],more:true)));
        Assert.False(Exact(new(cursor,[first,last],reason:"HistoryLost")));
        Assert.False(Exact(new(cursor,[last,first])));
        Assert.False(Exact(new(cursor,[first,Event(articleFirst ? b : a,11)]))); // a tied commit version proves no strict FIFO order
        Assert.False(Exact(new(cursor,[first,last,Event(Receipt(false,id:43,field:field),12)])));
        Assert.False(Exact(new(cursor,[first])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,epoch,last.RequestFingerprint,12,first.Targets.ToArray())])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,epoch,first.RequestFingerprint,12,last.Targets.ToArray())])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,Guid.NewGuid(),last.RequestFingerprint,12,last.Targets.ToArray())])));
        foreach(var invalid in new[]{Receipt(false,owner:Guid.NewGuid(),field:field),Receipt(false,formula:"=2+1",field:field),Receipt(false,id:43,field:field),Receipt(false,after:1,field:field)})
            Assert.False(new SqlWriteFeedPage(cursor,[first,Event(invalid,12)]).ProvesMixedRootWrites(Basis,session,5,42,a,invalid,field,kind,articleFirst));
        Assert.False(page.ProvesMixedRootWrites(Basis,session,5,42,a,Receipt(false,field:field),field,kind,articleFirst));
    }
    [Theory]
    [MemberData(nameof(MixedArticleCases))]
    public void NullExpenseAndZeroNeverShareAnOrderedReceipt(SqlPositionNumericField field,SqlTotalsArticle kind,bool articleFirst)
    {
        var clear=Receipt(true,kind:kind,after:null);
        var zero=Receipt(true,kind:kind,after:0,operation:clear.OperationId);
        var root=Receipt(false,field:field);
        var cursor=new SqlWriteFeedCursor(epoch,12,1,7);
        SqlWriteFeedPage Page(SqlWriteReceipt header)=>new(cursor,
            [Event(articleFirst ? header : root,11),Event(articleFirst ? root : header,12)]);
        bool Proof(SqlWriteFeedPage p,SqlWriteReceipt header)=>p.ProvesMixedRootWrites(Basis,session,5,42,header,root,field,kind,articleFirst);
        var expense=SqlTotalsArticlePolicy.ExpenseLine(kind) is not null;
        Assert.Equal(expense,Proof(Page(clear),clear));
        Assert.True(Proof(Page(zero),zero));
        Assert.NotEqual(clear.RequestFingerprint,zero.RequestFingerprint); // same operation, different native postimage
        Assert.False(Proof(Page(clear),zero));
        Assert.False(Proof(Page(zero),clear));
        var clearZero=Receipt(true,kind:kind,before:0,after:null);
        Assert.Equal(expense,Proof(Page(clearZero),clearZero)); // display-identical zero → SQL NULL is still a real write
        var negative=Receipt(true,kind:kind,after:-1);
        Assert.False(Proof(Page(negative),negative));
        var noOp=Receipt(true,kind:kind,before:null,after:null);
        Assert.False(Proof(Page(noOp),noOp));
        var foreign=Receipt(true,kind:kind,after:null,owner:Guid.NewGuid());
        Assert.False(Proof(Page(foreign),foreign));
    }
    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount)]
    [InlineData(SqlPositionNumericField.SalePrice,SqlTotalsArticle.PnrCost,SqlTotalsArticle.TransportCost)]
    [InlineData(SqlPositionNumericField.Quantity,SqlTotalsArticle.SmrAmount,SqlTotalsArticle.OtherCost)]
    public void RootThenTwoDistinctArticlesRequiresCompleteOrderedNativeReceipts(SqlPositionNumericField field,SqlTotalsArticle left,SqlTotalsArticle right)
    {
        var root=Receipt(false,field:field); var a=Receipt(true,kind:left); var b=Receipt(true,kind:right,after:4);
        var cursor=new SqlWriteFeedCursor(epoch,13,1,7);
        var events=new[]{Event(root,11),Event(a,12),Event(b,13)};
        (SqlTotalsArticle Kind,SqlWriteReceipt Receipt)[] articles=[(left,a),(right,b)];
        bool Exact(SqlWriteFeedPage page)=>page.ProvesMixedRootWrites(Basis,session,5,42,articles,root,field,false);
        var cut=new SqlWriteFeedPage(cursor,events);
        Assert.True(Exact(cut));
        Assert.False(cut.ProvesMixedRootWrites(Basis,session,5,42,articles,root,field,true));
        var between=new SqlWriteFeedPage(cursor,[Event(a,11),Event(root,12),Event(b,13)]);
        var last=new SqlWriteFeedPage(cursor,[Event(a,11),Event(b,12),Event(root,13)]);
        for(var i=0;i<3;i++)
        {
            var order=new[]{cut,between,last}[i];
            Assert.True(order.ProvesMixedRootWrites(Basis,session,5,42,articles,root,field,i));
            Assert.False(order.ProvesMixedRootWrites(Basis,session,5,42,articles,root,field,(i+1)%3));
            Assert.False(order.ProvesMixedRootWrites(Basis,session,5,42,[(right,b),(left,a)],root,field,i));
            Assert.False(order.ProvesMixedRootWrites(Basis,session,5,42,articles,root,field,3));
        }
        Assert.False(cut.ProvesMixedRootWrites(Basis,session,5,42,[(right,b),(left,a)],root,field,false));
        Assert.False(Exact(new(cursor,[events[0],events[2],events[1]])));
        Assert.False(Exact(new(cursor,[events[0],events[1],Event(b,12)])));
        Assert.False(Exact(new(cursor,events,silentJournalEntries:true)));
        Assert.False(Exact(new(cursor,events,more:true)));
        Assert.False(Exact(new(cursor,[events[0],events[1]])));
        Assert.False(Exact(new(new SqlWriteFeedCursor(epoch,14,1,7),[..events,Event(Receipt(true,kind:SqlTotalsArticle.ReserveCost),14)])));
        var repeat=Receipt(true,kind:left,after:7);
        Assert.False(new SqlWriteFeedPage(cursor,[events[0],events[1],Event(repeat,13)]).ProvesMixedRootWrites(
            Basis,session,5,42,[(left,a),(left,repeat)],root,field,false));
        var peer=Receipt(true,kind:right,owner:Guid.NewGuid());
        Assert.False(new SqlWriteFeedPage(cursor,[events[0],events[1],Event(peer,13)]).ProvesMixedRootWrites(
            Basis,session,5,42,[(left,a),(right,peer)],root,field,false));
        var replacement=Receipt(true,kind:right,operation:b.OperationId,after:5);
        Assert.False(cut.ProvesMixedRootWrites(Basis,session,5,42,[(left,a),(right,replacement)],root,field,false));
        Assert.False(cut.ProvesMixedRootWrites(Basis,session,5,42,[(left,a)],root,field,false));
    }

    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,SqlPositionNumericField.Quantity)]
    [InlineData(SqlPositionNumericField.SalePrice,SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.Quantity,SqlPositionNumericField.SalePrice)]
    [InlineData(SqlPositionNumericField.SalePrice,SqlPositionNumericField.Quantity)]
    public void TwoIndependentRootsThenArticleProvesEachNativeSlot(SqlPositionNumericField field,SqlPositionNumericField nextField)
    {
        var a=Receipt(false,id:42,field:field); var b=Receipt(false,id:43,field:nextField,after:5);
        var header=Receipt(true);
        var cursor=new SqlWriteFeedCursor(epoch,13,1,7);
        (long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)[] roots=[(42,field,a),(43,nextField,b)];
        (SqlTotalsArticle Kind,SqlWriteReceipt Receipt)[] articles=[(SqlTotalsArticle.PnrAmount,header)];
        var events=new[]{Event(a,11),Event(b,12),Event(header,13)};
        var exact=new SqlWriteFeedPage(cursor,events);
        bool Proof(SqlWriteFeedPage p)=>p.ProvesMixedRootWrites(Basis,session,5,articles,roots,0);
        Assert.True(Proof(exact));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,roots,1));
        var between=new SqlWriteFeedPage(cursor,[Event(a,11),Event(header,12),Event(b,13)]);
        var first=new SqlWriteFeedPage(cursor,[Event(header,11),Event(a,12),Event(b,13)]);
        Assert.True(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[0,2]));
        Assert.True(first.ProvesMixedRootWrites(Basis,session,5,articles,roots,[1,2]));
        Assert.False(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[0,1]));
        Assert.False(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[2,0]));
        Assert.False(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[0,0]));
        Assert.False(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[0,3]));
        Assert.False(between.ProvesMixedRootWrites(Basis,session,5,articles,roots,[0]));
        Assert.False(Proof(new(cursor,[events[0],events[2],events[1]])));
        Assert.False(Proof(new(cursor,events,silentJournalEntries:true)));
        Assert.False(Proof(new(cursor,events,more:true)));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,[(42,field,a),(42,nextField,b)],0));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,[(43,nextField,b),(42,field,a)],0));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,[(42,field,a)],0));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,[(42,field,a),
            (43,nextField==SqlPositionNumericField.Quantity ? SqlPositionNumericField.SalePrice : SqlPositionNumericField.Quantity,b)],0));
        var peer=Receipt(false,id:43,field:nextField,owner:Guid.NewGuid());
        Assert.False(new SqlWriteFeedPage(cursor,[events[0],Event(peer,12),events[2]]).ProvesMixedRootWrites(
            Basis,session,5,articles,[(42,field,a),(43,nextField,peer)],0));
        var replaced=Receipt(false,id:43,field:nextField,after:6,operation:b.OperationId);
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,[(42,field,a),(43,nextField,replaced)],0));
    }

    [Theory]
    [InlineData("raaa")]
    [InlineData("araa")]
    [InlineData("aara")]
    [InlineData("aaar")]
    [InlineData("rraa")]
    [InlineData("rara")]
    [InlineData("raar")]
    [InlineData("arra")]
    [InlineData("arar")]
    [InlineData("aarr")]
    [InlineData("araaa")]
    [InlineData("raraa")]
    [InlineData("aaaaraaaa")]
    [InlineData("raaaaraaaa")]
    [InlineData("aararaaaaa")]
    [InlineData("aaaaaaaarr")]
    public void FourIndependentMixedWritesUseOneCompleteWindow(string order)
    {
        var rootCount=order.Count(c=>c=='r');
        (long Position,SqlPositionNumericField Field,SqlWriteReceipt Receipt)[] roots=
            [(42,SqlPositionNumericField.Quantity,Receipt(false,id:42,field:SqlPositionNumericField.Quantity))];
        if(rootCount==2) roots=[..roots,(43,SqlPositionNumericField.SalePrice,Receipt(false,id:43,field:SqlPositionNumericField.SalePrice))];
        var articles=SqlTotalsArticlePolicy.Articles.Where(a=>a!=SqlTotalsArticle.SmrPercent)
            .Take(order.Length-rootCount).Select(k=>(Kind:k,Receipt:Receipt(true,kind:k))).ToArray();
        var rootSlot=0; var articleSlot=0;
        var ordered=order.Select(c=>c=='r' ? roots[rootSlot++].Receipt : articles[articleSlot++].Receipt).ToArray();
        var slots=Enumerable.Range(0,order.Length).Where(i=>order[i]=='r').ToArray();
        var cursor=new SqlWriteFeedCursor(epoch,10+order.Length,1,7);
        var events=ordered.Select((r,i)=>Event(r,11+i)).ToArray();
        bool Proof(SqlWriteFeedPage page)=>page.ProvesMixedRootWrites(Basis,session,5,articles,roots,slots);
        var exact=new SqlWriteFeedPage(cursor,events);
        Assert.True(Proof(exact));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles,roots,slots.Select(i=>(i+1)%order.Length).Order().ToArray()));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,articles.Reverse().ToArray(),roots,slots));
        Assert.False(Proof(new(cursor,events,silentJournalEntries:true)));
        Assert.False(Proof(new(cursor,events,more:true)));
        Assert.False(Proof(new(cursor,events[..^1])));
        Assert.False(Proof(new(new SqlWriteFeedCursor(epoch,11+order.Length,1,7),[..events,Event(Receipt(true,kind:SqlTotalsArticle.OtherCost),11+order.Length)])));
        Assert.False(exact.ProvesMixedRootWrites(Basis,session,5,[..articles,articles[0]],roots,slots));
        Assert.False(exact.ProvesMixedRootWrites(Basis,Guid.NewGuid(),5,articles,roots,slots));
    }

}
