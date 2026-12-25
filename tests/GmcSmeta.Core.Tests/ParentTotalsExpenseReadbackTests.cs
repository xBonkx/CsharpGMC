using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ParentTotalsExpenseReadbackTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.TransportCost)]
    [InlineData(SqlTotalsArticle.PnrCost)]
    [InlineData(SqlTotalsArticle.ConsumablesCost)]
    [InlineData(SqlTotalsArticle.OtherCost)]
    [InlineData(SqlTotalsArticle.ReserveCost)]
    public void ParentNeedsOneDirectExpenseSameFinancialPublicationCompleteWindowAndNativeRow(SqlTotalsArticle cost)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var floor = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        var before = SqlTotalsArticlePolicy.Articles.Select(_ => SqlWriteValue.From(null)).ToArray();
        before[(int)SqlTotalsArticle.PnrAmount] = SqlWriteValue.From(1d);
        before[(int)SqlTotalsArticle.TransportAmount] = SqlWriteValue.From(2d);
        before[(int)SqlTotalsArticle.SmrAmount] = SqlWriteValue.From(10d);
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var original = Capture(before);
        var header = new ContractTotals(10, "kp", "kp", 0m, 25m, 10m, 38m, 38m, 0m, 1, Transport: 2m, Pnr: 1m);
        var grid = SqlServerCostTotals.ProjectTotals(new(17.25m, 0m, 3.125m, 0m, 0m, 0m, 25m, 10m),
            header, 0, false, false, true, 0m, 1m, 0m, 2m, 0m, 0m, 0m);
        var row = new EstimateRow(RowKind.Position, 1, 1, 25, false, "1", "x", "pcs", 1m, 25m, 25m, 17.25m, false, "");
        var parent = new EstimateDocument(10, "", "", "", "", "kp", 0m, false, false, "", 1, 1, [row], [row], header)
            { RoundRows = false, SmrMode = "sum" };
        SqlServerCostTotals.OwnExpense Write(SqlTotalsArticle article)
        {
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = 9.1250064m });
            var ch = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(ch.Target, ch.Expected, ch.Desired)]);
            return new(grid, original, floor, kinds, cmd, new(SqlWriteExecutionState.ConfirmedApplied, receipt), session) { Document = header };
        }
        var e = Write(cost); var own = e.Result.Receipt!; var change = e.Command.Intent.Changes[0];
        var notification = new SqlWriteNotification(own.OperationId, session, epoch, own.RequestFingerprint, 11, [change.Target]);
        SqlFeedSnapshot.OwnedProjectionCheckpoint Window(params SqlWriteNotification[] events) =>
            new(end, kinds, false, false) { Window = new(end, events) };
        bool Retains(SqlServerCostTotals.OwnExpense w, EstimateDocument d) =>
            w.CanRetainParent(d, floor, nonce, [(w.Command, w.Result.Receipt!)]);
        Assert.True(Retains(e, parent));
        Assert.True(e.CanRetainParent(parent, new(epoch, 10, 1, 7), nonce, [(e.Command, own)]));
        Assert.False(e.CanRetainParent(parent, new(epoch, 9, 1, 7), nonce, [(e.Command, own)]));
        Assert.False(e.CanRetainParent(parent, end, nonce, [(e.Command, own)]));
        Assert.False(e.CanRetainParent(parent, new(epoch, 10, 1, 8), nonce, [(e.Command, own)]));
        Assert.False(e.CanRetainParent(parent, floor, "different", [(e.Command, own)]));
        Assert.False(e.CanRetainParent(parent, floor, nonce, [(Write(cost).Command, own)]));
        Assert.False(e.CanRetainParent(parent, floor, nonce, [(e.Command, Write(cost).Result.Receipt!)]));
        Assert.False(Retains(e, parent with { Locked = true }));
        Assert.False(Retains(e, parent with { MoneyFromStages = true }));
        Assert.False(Retains(e, parent with { SmrMode = "pos" }));
        Assert.False(Retains(e, parent with { Totals = header with { Total = 39m } }));
        Assert.False(Retains(e, parent with { VatTop = true }));
        Assert.False(Retains(Write(SqlTotalsArticle.PnrAmount), parent)); // synthetic parent has no matching published material/SMR statistics
        Assert.False(Retains(e with { Result = new(SqlWriteExecutionState.ConfirmedApplied, own, alreadyRecorded: true) }, parent));
        Assert.False((e with { Result = new(SqlWriteExecutionState.Unconfirmed) }).CanRetainParent(parent, floor, nonce, [(e.Command, own)]));
        var pair = Assert.IsType<SqlServerCostTotals.OwnExpense>(e.PairWith(Write(cost == SqlTotalsArticle.PnrCost ? SqlTotalsArticle.OtherCost : SqlTotalsArticle.PnrCost)));
        Assert.False(Retains(pair, parent));

        Assert.Equal(change.Target.Field, e.ProvenField(Window(notification)));
        Assert.Null(e.ProvenField(Window()));
        Assert.Null(e.ProvenField(Window(notification) with { HistoryLost = true }));
        Assert.Null(e.ProvenField(Window(notification, new(Guid.NewGuid(), Guid.NewGuid(), epoch, own.RequestFingerprint, 11, [change.Target]))));
        var after = before.ToArray(); after[(int)cost] = change.Desired;
        Assert.NotNull(e.Project(change.Target.Field, Capture(after), out var retainedHeader));
        Assert.Same(header, retainedHeader);
        Assert.Null(e.Project(change.Target.Field, Capture(before)));
        Assert.Null(e.Project(change.Target.Field, Capture(after, locked: true)));
        after[(int)SqlTotalsArticle.SmrAmount] = SqlWriteValue.From(2d);
        Assert.Null(e.Project(change.Target.Field, Capture(after)));
        Assert.Equal(change.Desired, Assert.Single(e.Command.CreateInverse(session, e.Result, Guid.NewGuid()).Intent.Changes).Expected);
    }

    [Fact]
    public void ParentReusesOnlyAfterNativeReadAndKeepsWriterAuthoritySeparate()
    {
        var app = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var start = app.IndexOf("SqlServerCostTotals.TryReadOwnArticle(conn, tx, _contractId, expense, checkpoint, ct,", StringComparison.Ordinal);
        var metadata = app.IndexOf("Workspace.ReadDocumentMetadata(conn, _contractId, ct, tx)", start, StringComparison.Ordinal);
        var reuse = app.IndexOf("document = verifiedParent", metadata, StringComparison.Ordinal);
        var cells = app.IndexOf("sparseCells = sparse.Cells", reuse, StringComparison.Ordinal);
        var fallback = app.IndexOf("EstimateReader.ReadSqlDocumentAsync", cells, StringComparison.Ordinal);
        Assert.True(start > 0 && metadata > start && reuse > metadata && cells > reuse && fallback > cells);
        Assert.Contains("if (mode is not null && !transportReadback)", app);
        Assert.Contains("articles = document.SmrMode==\"sum\" ? mode.OrdinaryDirectArticle ?? mode.Identity : mode.Identity;", app);
        Assert.Contains("parent.Writes.Length == _scopedCellReadbacks.Count", app);
        Assert.Contains("ReferenceEquals(w.Adapter,cell.Adapter) && ReferenceEquals(w.Receipt,cell.Receipt)", app);
        Assert.Contains("article.MatchesIndependentArticle(cell.Receipt, observed)", app);
    }
}
