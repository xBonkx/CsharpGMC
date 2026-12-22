using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsBothClientReadbackTests
{
    private const SqlTotalsArticle pnr = SqlTotalsArticle.PnrAmount, transport = SqlTotalsArticle.TransportAmount;
    internal delegate SqlTotalsArticleOriginal CaptureRow(SqlWriteValue[] values, bool locked = false);
    internal delegate SqlFeedSnapshot.OwnedProjectionCheckpoint FeedWindow(params SqlWriteNotification[] events);
    internal sealed record Publication(SqlWriteValue[] Before, CostTotalsData Grid, Guid Session, SqlWriteFeedCursor End,
        CaptureRow Capture, Func<SqlWriteValue[],(ContractTotals Document,CostTotalsData Grid)> Full,
        Func<SqlTotalsArticle,decimal?,SqlServerCostTotals.OwnExpense> Write,
        Func<SqlServerCostTotals.OwnExpense,long,SqlWriteNotification> Event, FeedWindow Window);

    internal static Publication Publish(bool vatTop, string mode, int size)
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var nonce = Guid.NewGuid().ToString("N");
        var published = new SqlWriteFeedCursor(epoch, 10, 1, 7); var end = new SqlWriteFeedCursor(epoch, 10 + size, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        using var tags = new DataTable(); tags.Columns.Add("key", typeof(string)); tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add("kp", vatTop ? "{\"vat_top\":true,\"round_rows\":true}" : "{}");
        using var reader = tags.CreateDataReader(); var rules = TagRules.Read(reader);
        var before = new[] { 2.337d, 1.125d, 5d, 10d, 1d, 7.124d, 10.505d, 11.005d, 4.015d }
            .Select(v => SqlWriteValue.From(v)).ToArray();
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From(mode), true, null, null, false, false, false, false]);
        (ContractTotals Document, CostTotalsData Grid) Full(SqlWriteValue[] values)
        {
            decimal V(SqlTotalsArticle a) => values[(int)a].Value is double n ? Money.FromDouble(n) : 0m;
            var c = new TotalsContract(10, "kp", "kp", 20m, mode, V(SqlTotalsArticle.SmrAmount), V(SqlTotalsArticle.SmrPercent),
                V(transport), V(pnr), 3.125m);
            var d = Totals.CalculateOne(rules, c, [new(5, 23.385m)],
                [new(5, 3m, 25.225m, 1.53m, false, false), new(5, 2.5m, 15.125m, 2.337m, false, false)], 2);
            return (d, SqlServerCostTotals.ProjectTotals(new(12.005m, 0m, 4.337m, 0m, 0m, 0m, d.Materials, d.Smr),
                d, 2, vatTop, false, mode == "sum", V(SqlTotalsArticle.PnrCost), c.Pnr, V(SqlTotalsArticle.TransportCost), c.Transport,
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

        return new(before,grid,session,end,Capture,Full,Write,Event,Window);
    }

    [Theory]
    [InlineData(true, "sum")]
    [InlineData(true, "percent")]
    [InlineData(false, "pos")]
    [InlineData(false, "systems")]
    public void OneNativePostimageRepricesBothClientRowsOnce(bool vatTop, string mode)
    {
        var (before, grid, session, end, Capture, Full, Write, Event, Window) = Publish(vatTop, mode, 2);
        foreach (var reverse in new[] { false, true })
        foreach (var clear in new[] { false, true })
        {
            var p = Write(pnr, clear ? null : 51.1250064m); var t = Write(transport, clear ? 0m : 3.2154165m);
            var (first, last) = reverse ? (p, t) : (t, p);
            var pair = Assert.IsType<SqlServerCostTotals.OwnExpense>(first.PairWith(last));
            var e1 = Event(first, 11); var e2 = Event(last, 12); var checkpoint = Window(e1, e2);
            var field = first.Command.Intent.Changes[0].Target.Field;
            Assert.Equal(field, pair.ProvenField(checkpoint));
            var after = before.ToArray(); after[(int)pnr] = p.Command.Intent.Changes[0].Desired;
            Assert.Null(pair.Project(field, Capture(after))); // one matching native amount cannot settle two receipts
            after[(int)transport] = t.Command.Intent.Changes[0].Desired;
            var expected = Full(after);
            var result = Assert.IsType<CostTotalsData>(pair.Project(field, Capture(after), out var header));
            Assert.Equal(expected.Document, header); // canonical net, discount amount, VAT, payable and position count
            Assert.True(expected.Grid.SameTotals(result));
            Assert.Equal(expected.Grid.ArticleSubtotals(), result.ArticleSubtotals());
            foreach (var i in new[] { 0, 1, 4, 5, 6 }) Assert.Same(grid.Lines[i], result.Lines[i]);
            var indistinguishable = after.ToArray();
            indistinguishable[(int)pnr] = clear ? SqlWriteValue.From(0d) :
                SqlWriteValue.From(Math.BitIncrement((double)after[(int)pnr].Value!));
            Assert.True(expected.Grid.SameTotals(Full(indistinguishable).Grid));
            Assert.Null(pair.Project(field, Capture(indistinguishable)));
            Assert.Null(pair.Project(field, Capture(after, locked: true)));
            after[(int)SqlTotalsArticle.OtherCost] = SqlWriteValue.From(null);
            Assert.Null(pair.Project(field, Capture(after)));
            Assert.Null(pair.ProvenField(Window(e1)));
            Assert.Null(pair.ProvenField(Window(e2)));
            Assert.Null(pair.ProvenField(Window(e1, Event(Write(reverse ? transport : pnr, 9m), 12))));
            Assert.Null(pair.ProvenField(checkpoint with { HistoryLost = true }));
            Assert.Null(pair.ProvenField(checkpoint with { Window = new(end, [e1, e2], reason: "CompleteWindowBudgetExceeded") }));
            Assert.Null(first.PairWith(last with { Result = new(SqlWriteExecutionState.Unconfirmed) }));
            Assert.Null(first.PairWith(last with { Document = null }));
            Assert.Null(first.PairWith(Write(reverse ? pnr : transport, 31m)));
            foreach (var e in new[] { first, last })
                Assert.Equal(e.Command.Intent.Changes[0].Desired, Assert.Single(e.Command.CreateInverse(session, e.Result, Guid.NewGuid()).Intent.Changes).Expected);
        }
    }
}
