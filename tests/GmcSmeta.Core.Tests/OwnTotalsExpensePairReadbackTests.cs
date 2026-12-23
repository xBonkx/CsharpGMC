using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsExpensePairReadbackTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.TransportCost, SqlTotalsArticle.ConsumablesCost)]
    [InlineData(SqlTotalsArticle.OtherCost, SqlTotalsArticle.PnrCost)]
    [InlineData(SqlTotalsArticle.ReserveCost, SqlTotalsArticle.TransportCost)]
    public void TwoIndependentReceiptsRequireOneCompleteWindowAndTheEntireNativePostimage(
        SqlTotalsArticle left, SqlTotalsArticle right)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var published = new SqlWriteFeedCursor(epoch, 10, 1, 7); var end = new SqlWriteFeedCursor(epoch, 12, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        var before = SqlTotalsArticlePolicy.Articles.Select(a => SqlWriteValue.From((double)(int)a + .125)).ToArray();
        before[(int)left] = SqlWriteValue.From(null);
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, Guid? generation = null, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, generation ?? epoch, SqlWriteValue.From(""), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var document = new ContractTotals(10, "kp", "", 20m, 27.315m, 2.013m, 44m, 47.72m, 8.8m, 5, DiscountPercent: 9.619m);
        CostTotalsData Full(SqlWriteValue[] values)
        {
            decimal V(SqlTotalsArticle a) => values[(int)a].Value is double d ? Money.FromDouble(d) : 0m;
            return SqlServerCostTotals.ProjectTotals(new(11.459m, 0m, 4.321m, 0m, 0m, 0m, document.Materials, document.Smr),
                document, 3, true, false, true, V(SqlTotalsArticle.PnrCost), V(SqlTotalsArticle.PnrAmount),
                V(SqlTotalsArticle.TransportCost), V(SqlTotalsArticle.TransportAmount), V(SqlTotalsArticle.ConsumablesCost),
                V(SqlTotalsArticle.OtherCost), V(SqlTotalsArticle.ReserveCost));
        }
        var original = Capture(before); var data = Full(before);
        SqlServerCostTotals.OwnExpense Write(SqlTotalsArticle a, decimal? desired)
        {
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                new Dictionary<SqlTotalsArticle, decimal?> { [a] = desired });
            var ch = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(ch.Target, ch.Expected, ch.Desired)]);
            return new(data, original, published, kinds, cmd, new(SqlWriteExecutionState.ConfirmedApplied, receipt), session)
                { Document = document };
        }
        SqlWriteNotification Event(SqlServerCostTotals.OwnExpense e, long version)
        {
            var r = e.Result.Receipt!;
            return new(r.OperationId, session, epoch, r.RequestFingerprint, version, [Assert.Single(r.Changes).Target]);
        }
        SqlFeedSnapshot.OwnedProjectionCheckpoint Window(params SqlWriteNotification[] events) =>
            new(end, kinds, false, false) { Window = new(end, events) };

        var first = Write(left, 17.1234567m); var second = Write(right, null);
        var pair = Assert.IsType<SqlServerCostTotals.OwnExpense>(first.PairWith(second));
        Assert.Equal(2, pair.ReceiptCount);
        var own1 = Event(first, 11); var own2 = Event(second, 12);
        var checkpoint = Window(own1, own2);
        Assert.True(pair.CanProbe(nonce, 10, published, end));
        var field = SqlTotalsArticlePolicy.Column(left);
        Assert.Equal(field, pair.ProvenField(checkpoint));
        // A prefix is never evidence for a pair; a pair is never evidence for one operation.
        Assert.Null(pair.ProvenField(Window(own1)));
        Assert.Null(pair.ProvenField(Window(own2)));
        Assert.Null(first.ProvenField(checkpoint));
        Assert.Null(pair.ProvenField(Window(own1, Event(Write(right, 7m), 12))));
        Assert.Null(pair.ProvenField(Window(own1, own2, Event(Write(left, 9m), 12))));
        Assert.Null(pair.ProvenField(checkpoint with { HistoryLost = true }));
        Assert.Null(pair.ProvenField(checkpoint with { Window = new(end, [own1, own2], reason: "CompleteWindowBudgetExceeded") }));
        Assert.Null(first.PairWith(second with { Result = new(SqlWriteExecutionState.Unconfirmed) }));
        Assert.Null(first.PairWith(second with { Result = new(SqlWriteExecutionState.ConfirmedApplied, second.Result.Receipt, alreadyRecorded: true) }));
        Assert.Null(first.PairWith(second with { Before = Capture(before) })); // equal but independently published native owner
        Assert.Null(first.PairWith(second with { Data = Full(before) }));
        Assert.Null(first.PairWith(Write(left, 7m)));
        var mixed = Assert.IsType<SqlServerCostTotals.OwnExpense>(first.PairWith(Write(SqlTotalsArticle.SmrAmount, 10m)));
        Assert.Null(mixed.Project(field, Capture(before))); // no native SMR postimage
        Assert.Null(pair.PairWith(second));
        var after = (SqlWriteValue[])before.Clone();
        after[(int)left] = first.Command.Intent.Changes[0].Desired;
        Assert.Null(pair.Project(field, Capture(after))); // second SQL cell still shows the preimage
        after[(int)right] = SqlWriteValue.From(0d);
        Assert.Null(pair.Project(field, Capture(after))); // same display as NULL, different native postimage
        after[(int)right] = second.Command.Intent.Changes[0].Desired;
        var post = Assert.IsType<CostTotalsData>(pair.Project(field, Capture(after), out var retained));
        Assert.Same(document, retained);
        Assert.True(Full(after).SameTotals(post));
        Assert.Equal(Full(after).ArticleSubtotals(), post.ArticleSubtotals());
        Assert.Null(pair.Project(field, Capture(after, Guid.NewGuid())));
        Assert.Null(pair.Project(field, Capture(after, locked: true)));
        after[(int)SqlTotalsArticle.TransportAmount] = SqlWriteValue.From(0d);
        Assert.Null(pair.Project(field, Capture(after)));
        foreach (var e in new[] { first, second })
            Assert.Equal(e.Command.Intent.Changes[0].Desired, Assert.Single(e.Command.CreateInverse(session, e.Result, Guid.NewGuid()).Intent.Changes).Expected);
    }
}
