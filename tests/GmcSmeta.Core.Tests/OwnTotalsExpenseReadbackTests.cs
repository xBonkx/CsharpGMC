using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsExpenseReadbackTests
{
    private sealed class Fixture
    {
        internal readonly Guid Epoch = Guid.NewGuid(), Session = Guid.NewGuid();
        internal readonly string Nonce = Guid.NewGuid().ToString("N");
        internal readonly IReadOnlySet<string> Kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        internal readonly SqlWriteFeedCursor Basis, End;
        internal readonly SqlWriteValue[] Before, After;
        internal readonly SqlServerCostTotals.OwnExpense Evidence;
        internal readonly SqlWriteNotification Own;
        internal readonly SqlTotalsArticle Article;
        internal Fixture(SqlTotalsArticle article = SqlTotalsArticle.TransportCost, double? before = null, decimal? desired = 54.123456m)
        {
            Article = article;
            Basis = new(Epoch, 10, 1, 7);
            End = new(Epoch, 11, 1, 7);
            Before = SqlTotalsArticlePolicy.Articles.Select(a => SqlWriteValue.From((double)(int)a + 0.125)).ToArray();
            Before[(int)article] = SqlWriteValue.From(before);
            var original = Native(Before);
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(Nonce, original, Guid.NewGuid(), Session,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = desired });
            var change = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(change.Target, change.Expected, change.Desired)]);
            After = (SqlWriteValue[])Before.Clone();
            After[(int)article] = change.Desired;
            Evidence = new(Full(Before), original, Basis, Kinds, cmd, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Session);
            Own = new(receipt.OperationId, Session, Epoch, receipt.RequestFingerprint, 11, [change.Target]);
        }
        internal SqlTotalsArticleOriginal Native(SqlWriteValue[] values, Guid? epoch = null, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch ?? Epoch, SqlWriteValue.From(""), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        internal static CostTotalsData Full(SqlWriteValue[] values)
        {
            decimal V(SqlTotalsArticle a) => values[(int)a].Value is double n ? Money.FromDouble(n) : 0m;
            var document = new ContractTotals(10, "kp", "", 20m, 27.315m, 2.013m, 44m, 47.72m, 8.8m, 5,
                DiscountPercent: 9.619m);
            return SqlServerCostTotals.ProjectTotals(new(11.459m, 0m, 4.321m, 0m, 0m, 0m, 27.315m, 2.013m),
                document, 3, true, false, true, V(SqlTotalsArticle.PnrCost), V(SqlTotalsArticle.PnrAmount),
                V(SqlTotalsArticle.TransportCost), V(SqlTotalsArticle.TransportAmount), V(SqlTotalsArticle.ConsumablesCost),
                V(SqlTotalsArticle.OtherCost), V(SqlTotalsArticle.ReserveCost));
        }
        internal SqlFeedSnapshot.OwnedProjectionCheckpoint Check(params SqlWriteNotification[] events) =>
            new(End, Kinds, false, false) { Window = new(End, events) };
    }

    [Theory]
    [InlineData(SqlTotalsArticle.PnrCost)]
    [InlineData(SqlTotalsArticle.TransportCost)]
    [InlineData(SqlTotalsArticle.ConsumablesCost)]
    [InlineData(SqlTotalsArticle.OtherCost)]
    [InlineData(SqlTotalsArticle.ReserveCost)]
    public void ConfirmedNativeCostMatchesEveryCanonicalLineAndTile(SqlTotalsArticle article)
    {
        foreach (var (before, desired) in new (double?, decimal?)[] { (null, 54.123456m), (99.87, null), (null, 0m) })
        {
            var f = new Fixture(article, before, desired);
            var e = f.Evidence;
            Assert.True(e.CanProbe(f.Nonce, 10, f.Basis, f.End));
            var field = e.ProvenField(f.Check(f.Own));
            Assert.Equal(SqlTotalsArticlePolicy.Column(article), field);
            var actual = Assert.IsType<CostTotalsData>(e.Project(field!, f.Native(f.After)));
            var full = Fixture.Full(f.After);
            Assert.True(full.SameTotals(actual));
            Assert.Equal(full.ArticleSubtotals(), actual.ArticleSubtotals());
            Assert.Equal(f.After[(int)article], Assert.Single(e.Command.CreateInverse(f.Session, e.Result, Guid.NewGuid()).Intent.Changes).Expected);
        }
    }

    [Fact]
    public void RequiresOnlyOwnCompleteWindowAndExactNativeReadback()
    {
        var f = new Fixture();
        var e = f.Evidence;
        var checkpoint = f.Check(f.Own);
        var field = SqlTotalsArticlePolicy.Column(f.Article);
        var target = Assert.Single(f.Own.Targets);
        var foreign = new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), f.Epoch, f.Own.RequestFingerprint, 11, [target]);
        Assert.Null(e.ProvenField(f.Check(f.Own, foreign)));
        Assert.Null(e.ProvenField(f.Check(foreign)));
        Assert.Null(e.ProvenField(f.Check()));
        Assert.Null(e.ProvenField(checkpoint with { HistoryLost = true }));
        Assert.Null(e.ProvenField(checkpoint with { EnabledKinds = new HashSet<string>() }));
        Assert.Null(e.ProvenField(checkpoint with { Window = new(f.End, [f.Own], reason: "CompleteWindowBudgetExceeded") }));
        Assert.False(checkpoint.Window!.ProvesCellWrites(f.Basis, [e.Result.Receipt!]));
        Assert.False(e.CanProbe(f.Nonce, 11, f.Basis, f.End));
        Assert.False(e.CanProbe(Guid.NewGuid().ToString("N"), 10, f.Basis, f.End));
        Assert.False(e.CanProbe(f.Nonce, 10, f.End, f.End));
        Assert.False(e.CanProbe(f.Nonce, 10, f.Basis, new(Guid.NewGuid(), 11, 1, 7)));
        Assert.Null((e with { Session = Guid.NewGuid() }).ProvenField(checkpoint));
        Assert.Null((e with { Result = new(SqlWriteExecutionState.Unconfirmed, null) }).ProvenField(checkpoint));
        Assert.Null((e with { Result = new(SqlWriteExecutionState.ConfirmedApplied, e.Result.Receipt, alreadyRecorded: true) }).ProvenField(checkpoint));
        Assert.Null(e.Project(field, f.Native(f.After, Guid.NewGuid())));
        Assert.Null(e.Project(field, f.Native(f.After, locked: true)));
        Assert.Null(e.Project(field, f.Native(f.Before)));
        var altered = f.After.ToArray();
        altered[(int)SqlTotalsArticle.OtherCost] = SqlWriteValue.From(7d);
        Assert.Null(e.Project(field, f.Native(altered)));
        altered = f.After.ToArray();
        altered[(int)f.Article] = SqlWriteValue.From(Math.BitIncrement((double)altered[(int)f.Article].Value!));
        Assert.Null(e.Project(field, f.Native(altered)));
        Assert.Null((e with { Data = Fixture.Full(f.After) }).Project(field, f.Native(f.After)));
        var sell = new Fixture(SqlTotalsArticle.TransportAmount);
        Assert.Null(sell.Evidence.ProvenField(sell.Check(sell.Own)));
    }
}
