using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OwnTotalsClientArticleReadbackTests
{
    [Theory]
    [InlineData(SqlTotalsArticle.PnrAmount, true, "percent")]
    [InlineData(SqlTotalsArticle.TransportAmount, false, "pos")]
    [InlineData(SqlTotalsArticle.PnrAmount, false, "sum")]
    [InlineData(SqlTotalsArticle.TransportAmount, true, "systems")]
    public void OwnClientArticleMatchesCanonicalDocumentAndEveryGridLine(
        SqlTotalsArticle article, bool vatTop, string mode)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        using var tags = new DataTable();
        tags.Columns.Add("key", typeof(string)); tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add("kp", vatTop ? "{\"vat_top\":true,\"round_rows\":true}" : "{}");
        using var reader = tags.CreateDataReader();
        var rules = TagRules.Read(reader);
        var owner = new TotalsContract(10, "kp", "kp", 20m, mode, 11.005m, 4.015m, 10.505m, 7.124m, 3.125m);
        (ContractTotals Document, CostTotalsData Grid) Full(TotalsContract c)
        {
            var d = Totals.CalculateOne(rules, c, [new(5, 23.385m)],
                [new(5, 3m, 25.225m, 1.53m, false, false), new(5, 2.5m, 15.125m, 2.337m, false, false)], 2);
            return (d, SqlServerCostTotals.ProjectTotals(new(12.005m, 0m, 4.337m, 0m, 0m, 0m, d.Materials, d.Smr),
                d, 2, vatTop, false, mode == "sum", 2m, c.Pnr, 1m, c.Transport, 0m, 1m, 1m));
        }
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From(mode), true, null, null, false, false, false, false]);

        var (document, grid) = Full(owner);
        var before = new[] { 2d, 1d, 0d, 1d, 1d, (double)owner.Pnr, (double)owner.Transport,
            (double)owner.SmrAmount, (double)owner.SmrPercent }.Select(v => SqlWriteValue.From(v)).ToArray();
        var original = Capture(before);
        var published = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        foreach (var desired in new decimal?[] { 20.1250055m, null, 0m })
        {
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = desired });
            var change = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(change.Target, change.Expected, change.Desired)]);
            var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
            var evidence = new SqlServerCostTotals.OwnExpense(grid, original, published, kinds, cmd, result, session)
                { Document = document };
            var own = new SqlWriteNotification(receipt.OperationId, session, epoch, receipt.RequestFingerprint, 11, [change.Target]);
            var checkpoint = new SqlFeedSnapshot.OwnedProjectionCheckpoint(end, kinds, false, false) { Window = new(end, [own]) };
            var field = change.Target.Field;
            Assert.True(evidence.CanProbe(nonce, 10, published, end));
            Assert.Equal(field, evidence.ProvenField(checkpoint));
            var after = before.ToArray();
            after[(int)article] = change.Desired;
            var fresh = Capture(after);
            var cost = change.Desired.Value is double n ? Money.FromDouble(n) : 0m;
            var expected = Full(article == SqlTotalsArticle.TransportAmount ? owner with { Transport = cost } : owner with { Pnr = cost });
            var gridAfter = Assert.IsType<CostTotalsData>(evidence.Project(field, fresh, out var documentAfter));
            Assert.Equal(expected.Document, documentAfter); // includes VAT inside price, discount amount, net and positions
            Assert.True(expected.Grid.SameTotals(gridAfter));
            Assert.Equal(expected.Grid.ArticleSubtotals(), gridAfter.ArticleSubtotals());
            Assert.Equal(change.Desired, Assert.Single(cmd.CreateInverse(session, result, Guid.NewGuid()).Intent.Changes).Expected);

            Assert.Null((evidence with { Document = null }).ProvenField(checkpoint));
            Assert.Null((evidence with { Document = document with { Net = document.Net + .01m } }).Project(field, fresh));
            Assert.Null((evidence with { Data = grid with { DiscountPercent = 0m } }).Project(field, fresh));
            Assert.Null(evidence.Project(field, Capture(after, locked: true)));
            Assert.Null(evidence.ProvenField(checkpoint with { HistoryLost = true }));
            var foreign = new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), epoch, receipt.RequestFingerprint, 11, [change.Target]);
            Assert.Null(evidence.ProvenField(checkpoint with { Window = new(end, [own, foreign]) }));
            Assert.Null((evidence with { Result = new(SqlWriteExecutionState.Unconfirmed) }).ProvenField(checkpoint));
            after[(int)SqlTotalsArticle.OtherCost] = SqlWriteValue.From(9d);
            Assert.Null(evidence.Project(field, Capture(after)));
        }
    }

    [Theory]
    [InlineData(SqlTotalsArticle.SmrPercent, true, "percent")]
    [InlineData(SqlTotalsArticle.SmrPercent, false, "percent")]
    public void OwnPercentClientArticleMatchesCanonicalDocumentAndEveryGridLine(
        SqlTotalsArticle article, bool vatTop, string mode)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        using var tags = new DataTable();
        tags.Columns.Add("key", typeof(string)); tags.Columns.Add("rules", typeof(string));
        tags.Rows.Add("kp", vatTop ? "{\"vat_top\":true,\"round_rows\":true}" : "{}");
        using var reader = tags.CreateDataReader();
        var rules = TagRules.Read(reader);
        var owner = new TotalsContract(10, "kp", "kp", 20m, mode, 1.17m, 5m, 10.505m, 7.124m, 3.125m);
        (ContractTotals Document, CostTotalsData Grid) Full(TotalsContract c)
        {
            var d = Totals.CalculateOne(rules, c, [new(5, 23.385m)],
                [new(5, 3m, 25.225m, 1.53m, false, false), new(5, 2.5m, 15.125m, 2.337m, false, false)], 2);
            return (d, SqlServerCostTotals.ProjectTotals(new(12.005m, 0m, 4.337m, 0m, 0m, 0m, d.Materials, d.Smr),
                d, 2, vatTop, false, mode == "sum", 2m, c.Pnr, 1m, c.Transport, 0m, 1m, 1m));
        }
        SqlTotalsArticleOriginal Capture(SqlWriteValue[] values, bool locked = false) =>
            (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single().Invoke([10L, 20L, epoch, SqlWriteValue.From("kp"), values, SqlWriteValue.From(locked),
                    SqlWriteValue.From(mode), true, null, null, false, false, false, false]);

        var (document, grid) = Full(owner);
        var before = new[] { 2d, 1d, 0d, 1d, 1d, (double)owner.Pnr, (double)owner.Transport,
            (double)owner.SmrAmount, (double)owner.SmrPercent }.Select(v => SqlWriteValue.From(v)).ToArray();
        var original = Capture(before);
        var published = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        IReadOnlySet<string> kinds = new HashSet<string> { SqlTotalsArticleCommand.FixtureKind };
        foreach (var desired in new decimal?[] { 20.1250055m, null, 0m })
        {
            var cmd = SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = desired });
            var change = Assert.Single(cmd.Intent.Changes);
            var receipt = new SqlWriteReceipt(cmd.Intent, [new(change.Target, change.Expected, change.Desired)]);
            var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
            var evidence = new SqlServerCostTotals.OwnExpense(grid, original, published, kinds, cmd, result, session)
                { Document = document };
            var own = new SqlWriteNotification(receipt.OperationId, session, epoch, receipt.RequestFingerprint, 11, [change.Target]);
            var checkpoint = new SqlFeedSnapshot.OwnedProjectionCheckpoint(end, kinds, false, false) { Window = new(end, [own]) };
            var field = change.Target.Field;
            Assert.True(evidence.CanProbe(nonce, 10, published, end));
            Assert.Equal(field, evidence.ProvenField(checkpoint));
            var after = before.ToArray();
            after[(int)article] = change.Desired;
            var fresh = Capture(after);
            var cost = change.Desired.Value is double n ? Money.FromDouble(n) : 0m;
            var expected = Full(owner with { SmrPercent = cost });
            var gridAfter = Assert.IsType<CostTotalsData>(evidence.Project(field, fresh, out var documentAfter));
            Assert.Equal(expected.Document, documentAfter);
            Assert.True(expected.Grid.SameTotals(gridAfter));
            Assert.Equal(expected.Grid.ArticleSubtotals(), gridAfter.ArticleSubtotals());
            Assert.Equal(change.Desired, Assert.Single(cmd.CreateInverse(session, result, Guid.NewGuid()).Intent.Changes).Expected);

            Assert.Null((evidence with { Document = null }).ProvenField(checkpoint));
            Assert.Null((evidence with { Data = grid with { DiscountPercent = 0m } }).Project(field, fresh));
            Assert.Null(evidence.Project(field, Capture(after, locked: true)));
            Assert.Null(evidence.ProvenField(checkpoint with { HistoryLost = true }));
            var foreign = new SqlWriteNotification(Guid.NewGuid(), Guid.NewGuid(), epoch, receipt.RequestFingerprint, 11, [change.Target]);
            Assert.Null(evidence.ProvenField(checkpoint with { Window = new(end, [own, foreign]) }));
            Assert.Null((evidence with { Result = new(SqlWriteExecutionState.Unconfirmed) }).ProvenField(checkpoint));
            after[(int)SqlTotalsArticle.OtherCost] = SqlWriteValue.From(9d);
            Assert.Null(evidence.Project(field, Capture(after)));
        }
    }
}
