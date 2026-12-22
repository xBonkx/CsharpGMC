using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsMixedPairReadbackTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount, SqlTotalsArticle.PnrCost, true)]
    [InlineData(SqlTotalsArticle.TransportAmount, SqlTotalsArticle.TransportCost, false)]
    [InlineData(SqlTotalsArticle.PnrAmount, SqlTotalsArticle.OtherCost, false)]
    [InlineData(SqlTotalsArticle.TransportAmount, SqlTotalsArticle.ConsumablesCost, true)]
    public void MixedFifoOrdersMatchOneCanonicalRead(SqlTotalsArticle sale, SqlTotalsArticle cost, bool vatTop)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var published = new SqlWriteFeedCursor(epoch, 10, 1, 7); var end = new SqlWriteFeedCursor(epoch, 12, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        using var tags = new DataTable(); tags.Columns.Add("key", typeof(string)); tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add("kp", vatTop ? "{\"vat_top\":true,\"round_rows\":true}" : "{}");
        using var reader = tags.CreateDataReader(); var rules = TagRules.Read(reader);
        var before = new[] { 2.337d, 1.125d, 5d, 10d, 1d, 7.124d, 10.505d, 11.005d, 4.015d }
            .Select(v => SqlWriteValue.From(v)).ToArray();
        before[(int)cost] = SqlWriteValue.From(null);
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        (ContractTotals Document, CostTotalsData Grid) Full(SqlWriteValue[] values)
        {
            decimal V(SqlTotalsArticle a) => values[(int)a].Value is double n ? Money.FromDouble(n) : 0m;
            var c = new TotalsContract(10, "kp", "kp", 20m, "sum", V(SqlTotalsArticle.SmrAmount), V(SqlTotalsArticle.SmrPercent),
                V(SqlTotalsArticle.TransportAmount), V(SqlTotalsArticle.PnrAmount), 3.125m);
            var d = Totals.CalculateOne(rules, c, [new(5, 23.385m)],
                [new(5, 3m, 25.225m, 1.53m, false, false), new(5, 2.5m, 15.125m, 2.337m, false, false)], 2);
            return (d, SqlServerCostTotals.ProjectTotals(new(12.005m, 0m, 4.337m, 0m, 0m, 0m, d.Materials, d.Smr),
                d, 2, vatTop, false, true, V(SqlTotalsArticle.PnrCost), c.Pnr, V(SqlTotalsArticle.TransportCost), c.Transport,
                V(SqlTotalsArticle.ConsumablesCost), V(SqlTotalsArticle.OtherCost), V(SqlTotalsArticle.ReserveCost)));
        }
        var original = Capture(before); var (document, grid) = Full(before);
        SqlServerCostTotals.OwnExpense Write(SqlTotalsArticle a, decimal? desired)
        {
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                new Dictionary<SqlTotalsArticle, decimal?> { [a] = desired });
            var ch = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(ch.Target, ch.Expected, ch.Desired)]);
            return new(grid, original, published, kinds, cmd, new(SqlWriteExecutionState.ConfirmedApplied, receipt), session)
                { Document = document };
        }
        SqlWriteNotification Event(SqlServerCostTotals.OwnExpense e, long version)
        {
            var r = e.Result.Receipt!;
            return new(r.OperationId, session, epoch, r.RequestFingerprint, version, [Assert.Single(r.Changes).Target]);
        }
        SqlFeedSnapshot.OwnedProjectionCheckpoint Window(params SqlWriteNotification[] events) =>
            new(end, kinds, false, false) { Window = new(end, events) };

        foreach (var reverse in new[] { false, true })
        foreach (var clear in new[] { false, true })
        {
            var expense = Write(cost, clear ? 0m : 3.2154165m); var client = Write(sale, clear ? null : 51.1250055m);
            var (first, last) = reverse ? (client, expense) : (expense, client);
            var firstEvent = Event(first, 11); var lastEvent = Event(last, 12); var checkpoint = Window(firstEvent, lastEvent);
            var field = first.Command.Intent.Changes[0].Target.Field;
            var pair = Assert.IsType<SqlServerCostTotals.OwnExpense>(first.PairWith(last));
            Assert.Equal(field, pair.ProvenField(checkpoint));
            var after = before.ToArray();
            after[(int)cost] = expense.Command.Intent.Changes[0].Desired;
            Assert.Null(pair.Project(field, Capture(after))); // no client postimage
            after[(int)sale] = client.Command.Intent.Changes[0].Desired;
            var post = Assert.IsType<CostTotalsData>(pair.Project(field, Capture(after), out var header));
            var expected = Full(after);
            Assert.Equal(expected.Document, header);
            Assert.True(expected.Grid.SameTotals(post));
            Assert.Equal(expected.Grid.ArticleSubtotals(), post.ArticleSubtotals());
            if (clear)
            {
                var visiblyEqual = after.ToArray(); visiblyEqual[(int)cost] = SqlWriteValue.From(null);
                Assert.True(expected.Grid.SameTotals(Full(visiblyEqual).Grid));
                Assert.Null(pair.Project(field, Capture(visiblyEqual))); // NULL and explicit zero are different evidence
            }
            Assert.Null(pair.Project(field, Capture(after, locked: true)));
            after[(int)SqlTotalsArticle.ReserveCost] = SqlWriteValue.From(0d);
            Assert.Null(pair.Project(field, Capture(after)));
            Assert.Null(pair.ProvenField(Window(firstEvent)));
            Assert.Null(pair.ProvenField(Window(lastEvent)));
            Assert.Null(pair.ProvenField(checkpoint with { HistoryLost = true }));
            Assert.Null(pair.ProvenField(Window(firstEvent, lastEvent, Event(Write(cost, 6m), 12))));
            Assert.Null(first.PairWith(last with { Result = new(SqlWriteExecutionState.Unconfirmed) }));
            Assert.Null(expense.PairWith(client with { Document = null }));
            Assert.Null(client.PairWith(Write(sale == SqlTotalsArticle.PnrAmount ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount, 99m)));
            Assert.Null(expense.PairWith(Write(SqlTotalsArticle.SmrAmount, 45m)));
            foreach (var e in new[] { first, last })
                Assert.Equal(e.Command.Intent.Changes[0].Desired, Assert.Single(e.Command.CreateInverse(session, e.Result, Guid.NewGuid()).Intent.Changes).Expected);
        }
    }
}
