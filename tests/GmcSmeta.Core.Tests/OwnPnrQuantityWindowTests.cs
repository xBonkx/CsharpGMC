using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnPnrQuantityWindowTests
{
    [Fact]
    public void ReturnToTotalsReusesOnlyTheCurrentAcceptedPair()
    {
        var app = AppResourceSource.ReadSource("EstimateView.AcceptedMoney.cs");
        var start = app.IndexOf("if (burst.PnrPrefix is {} mixed", StringComparison.Ordinal);
        var branch = app[start..app.IndexOf("if (mode==\"totals\" && TotalsCurrent()", start, StringComparison.Ordinal)];
        var guard = branch.IndexOf("!TotalsCurrent() || !OwnsPnrPublication(burst,mixed.Read)", StringComparison.Ordinal);
        var reuse = branch.IndexOf("tab.SummaryAmounts ?? await", StringComparison.Ordinal);
        var calculate = branch.IndexOf("delta.ProjectSummary(", StringComparison.Ordinal);
        var check = branch.IndexOf("!Current() || !TotalsCurrent() || !OwnsPnrPublication", StringComparison.Ordinal);
        var match = branch.IndexOf("sums.Data.DocumentTotals != image.Totals", StringComparison.Ordinal);
        var retain = branch.IndexOf("tab.SummaryAmounts = sums", StringComparison.Ordinal);
        Assert.True(guard >= 0 && reuse > guard && calculate > reuse && check > calculate && match > check &&
            retain > match && branch.IndexOf("PaintWarmTotals(", StringComparison.Ordinal) > retain);
    }

    private readonly Guid session=Guid.NewGuid(),epoch=Guid.NewGuid();
    private SqlWriteFeedCursor Basis => new(epoch,10,1,7);

    private SqlWriteReceipt Receipt(bool header,Guid? owner=null,long? id=null,string? formula=null,double after=3,SqlPositionNumericField field=SqlPositionNumericField.Quantity)
    {
        SqlWriteTarget Target(string name)=>new(header?SqlWriteEntity.Contract:SqlWriteEntity.Position,id??(header?5:42),name);
        var changes=new List<SqlWriteChange>{new(Target(header?"pnr_amount":SqlPositionNumericPolicy.Column(field)),SqlWriteValue.From(1d),SqlWriteValue.From(after))};
        if(!header) changes.Add(new(Target(SqlPositionNumericPolicy.FormulaTarget(field)),SqlWriteValue.From(null),SqlWriteValue.From(formula)));
        var intent=new SqlWriteIntent(Guid.NewGuid(),owner??session,header?SqlTotalsArticleCommand.FixtureKind:SqlPurchasePriceKeyCommand.FixtureKind,changes,protocolEpoch:epoch);
        return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
    }

    private SqlWriteNotification Event(SqlWriteReceipt r,long version) =>
        SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(r,epoch),r.OperationId,r.ClientSessionId,epoch,r.RequestFingerprint,version);

    [Fact]
    public void StandalonePnrInverseRequiresItsOwnNativeArticleAndCannotChangeTheEditorOwner()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var mode=app.IndexOf("if (mode is not null && !transportReadback) articles = mode.Identity;",StringComparison.Ordinal);
        var capture=app.IndexOf("Guid? directPnrInverseOperation = null;",StringComparison.Ordinal);
        var end=app.IndexOf("// Section identity is independent",capture,StringComparison.Ordinal);
        Assert.True(mode>=0 && capture>mode && end>capture);
        var proof=app[capture..end];
        var optIn=proof.IndexOf("directPnr.IsIndependentArticle(\"pnr_amount\")",StringComparison.Ordinal);
        var mismatch=proof.IndexOf("direct is null || !directPnr.MatchesReadbackOwner(direct)",StringComparison.Ordinal);
        var native=proof.IndexOf("SqlTotalsArticleOriginal.Read(conn,tx,_contractId,ct,schema32Fixture:true)",StringComparison.Ordinal);
        var receipt=proof.IndexOf("directPnr.MatchesIndependentArticle(ownPnr.Receipt,direct)",StringComparison.Ordinal);
        var witness=proof.IndexOf("directPnrInverseOperation=ownPnr.Receipt.OperationId",StringComparison.Ordinal);
        Assert.True(optIn>=0 && mismatch>optIn && native>mismatch && receipt>native && witness>receipt);
        Assert.Contains("HistoryOwnerCurrent:true",proof);
        Assert.Contains("IsDirectOwnInverse:true",proof);
        Assert.DoesNotContain("articles =",proof);
        Assert.DoesNotContain("mode =",proof);
        var terminal=app[app.IndexOf("bool Matches(SqlWriteAppliedChange change)",StringComparison.Ordinal)..];
        Assert.Contains("return loaded.DirectPnrInverseOperation==pending.Command.Intent.OperationId;",terminal);
        Assert.Contains("DirectPnrInverseOperation: directPnrInverseOperation",app);
    }

    [Theory]
    [InlineData(SqlPositionNumericField.Quantity,true)]
    [InlineData(SqlPositionNumericField.SalePrice,true)]
    [InlineData(SqlPositionNumericField.Quantity,false)]
    [InlineData(SqlPositionNumericField.SalePrice,false)]
    public void OnlyTheTwoOrderedOwnLiteralReceiptsCanEstablishTheMixedCut(SqlPositionNumericField field,bool pnrFirst)
    {
        var a=Receipt(true); var b=Receipt(false,field:field);
        var first=Event(pnrFirst ? a : b,11); var last=Event(pnrFirst ? b : a,12);
        var cursor=new SqlWriteFeedCursor(epoch,12,1,7);
        var page=new SqlWriteFeedPage(cursor,[first,last]);
        bool Exact(SqlWriteFeedPage p)=>p.ProvesPnrRootWrites(Basis,session,5,42,a,b,field,pnrFirst);
        Assert.True(Exact(page));
        Assert.False(page.ProvesPnrRootWrites(Basis,session,5,42,a,b,field,!pnrFirst));
        var other=field==SqlPositionNumericField.Quantity ? SqlPositionNumericField.SalePrice : SqlPositionNumericField.Quantity;
        Assert.False(page.ProvesPnrRootWrites(Basis,session,5,42,a,b,other,pnrFirst));
        Assert.False(page.ProvesPnrRootWrites(Basis,session,5,42,a,b,SqlPositionNumericField.WorkPrice,pnrFirst));
        Assert.False(page.ProvesCellWrites(Basis,[a,b])); // general gate is still cells only
        Assert.False(page.ProvesPnrRootWrites(Basis,session,6,42,a,b,field,pnrFirst));
        Assert.False(page.ProvesPnrRootWrites(Basis,session,5,43,a,b,field,pnrFirst));
        Assert.False(page.ProvesPnrRootWrites(Basis,Guid.NewGuid(),5,42,a,b,field,pnrFirst));
        Assert.False(Exact(new(cursor,[first,last],silentJournalEntries:true))); // a third fence or no-op
        Assert.False(Exact(new(cursor,[first,last],more:true)));
        Assert.False(Exact(new(cursor,[first,last],reason:"HistoryLost")));
        Assert.False(Exact(new(cursor,[last,first])));
        Assert.False(Exact(new(cursor,[first,Event(pnrFirst ? b : a,11)]))); // a tied commit version proves no strict FIFO order
        Assert.False(Exact(new(cursor,[first,last,Event(Receipt(false,id:43,field:field),12)])));
        Assert.False(Exact(new(cursor,[first])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,epoch,last.RequestFingerprint,12,first.Targets.ToArray())])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,epoch,first.RequestFingerprint,12,last.Targets.ToArray())])));
        Assert.False(Exact(new(cursor,[first,new(last.OperationId,session,Guid.NewGuid(),last.RequestFingerprint,12,last.Targets.ToArray())])));
        foreach(var invalid in new[]{Receipt(false,owner:Guid.NewGuid(),field:field),Receipt(false,formula:"=2+1",field:field),Receipt(false,id:43,field:field),Receipt(false,after:1,field:field)})
            Assert.False(new SqlWriteFeedPage(cursor,[first,Event(invalid,12)]).ProvesPnrRootWrites(Basis,session,5,42,a,invalid,field,pnrFirst));
        Assert.False(page.ProvesPnrRootWrites(Basis,session,5,42,a,Receipt(false,field:field),field,pnrFirst));
    }
}
