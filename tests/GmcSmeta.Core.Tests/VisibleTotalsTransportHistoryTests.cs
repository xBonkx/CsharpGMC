using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class VisibleTotalsTransportHistoryTests
{
    private static string App(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void FullVisiblePublicationAndTheSameHistoryStepGuardKeyboardAndQueueAdmission()
    {
        var route = App("EstimateView.ScopedDiscount.cs");
        var helper = App("EstimateView.CostTotals.Queue.cs");
        var view = App("EstimateView.CostTotals.cs");
        Assert.Contains("IsVisibleTotalsTransportHistory(steps[^1].Command) && !TotalsTransportHistoryPublished(steps[^1])", route);
        Assert.Contains("CaptureTotalsTransportHistoryOwner(undo, previous)", route);
        Assert.Contains("ownerBeforeAdmission: numericOwner ?? identityOwner", route);
        Assert.Contains("if (ownerBeforeAdmission?.Invoke() == false)", route);
        foreach (var fence in new[] { "!_totalsBindingIncomplete", "!_totalsLoading", "TotalsPanel.IsVisible",
            "_totalsRevision == _serverRevision", "published.IsCompletedContinuationOf(_scopedCursor)",
            "ReferenceEquals(_totalsFeedOwner, _scopedCursor)", "article.MatchesReadbackOwner(original)",
            "changedArticle is SqlTotalsArticle.TransportAmount or SqlTotalsArticle.PnrAmount or SqlTotalsArticle.SmrAmount",
            "original.SmrMode.Value is \"sum\"",
            "change.After.Equals(original.Value(changedArticle))",
            "visit == _totalsFeedVisit", "ReferenceEquals(original, _scopedTotalsGridOriginal)",
            "ReferenceEquals(steps[^1].Result, step.Result)" })
            Assert.Contains(fence, helper);
        Assert.Contains("if (nonce is not null) UpdateUndoButtons();", view);
        // Plain client amounts in ordinary KP Totals share the visit owner and
        // exact article dictionary entry for both transport and direct PNR.
        Assert.Contains("\"trans\" => SqlTotalsArticle.TransportAmount", helper);
        Assert.Contains("\"pnr\" => SqlTotalsArticle.PnrAmount", helper);
        Assert.Contains("\"smr\" when _scopedTotalsGridOriginal?.SmrMode.Value is \"sum\" => SqlTotalsArticle.SmrAmount", helper);
        Assert.Contains("\"smr_amount\" => \"smr\"", helper);
        Assert.DoesNotContain("\"smr\" => SqlTotalsArticle.SmrAmount,", helper);
        Assert.Contains("[transport.Article] = value", helper);
        Assert.Contains("\"transport_amount\" or \"pnr_amount\"", helper);
        Assert.Contains("IsPlainTotalsClientAmount(row, column)", App("EstimateView.CostTotals.cs"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    public void JournalConfirmedManualTransportInvertsOnlyItsNativeValue(double? before)
    {
        var owner = Guid.NewGuid();
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportAmount] = SqlWriteValue.From(before);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var write = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.TransportAmount] = 123.45m });
        static SqlWriteExecutionResult Confirm(SqlTotalsArticleCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(cmd.Intent,
                cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))), alreadyRecorded: true);
        var ack = Confirm(write);
        var undo = write.CreateInverse(owner, ack, Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        var changed = Assert.Single(write.Intent.Changes);
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal("transport_amount", changed.Target.Field);
        Assert.Equal(changed.Target, inverse.Target);
        Assert.Equal(changed.Desired, inverse.Expected);
        Assert.Equal(SqlWriteValue.From(before), inverse.Desired);
        Assert.Equal(changed, Assert.Single(redo.Intent.Changes));
        Assert.Throws<InvalidOperationException>(() => write.CreateInverse(Guid.NewGuid(), ack, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => write.CreateInverse(owner, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }

    [Fact]
    public void JournalConfirmedManualPnrInvertsOnlyItsNativeValue()
    {
        var owner = Guid.NewGuid();
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.PnrAmount] = SqlWriteValue.From(7.25d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var write = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.PnrAmount] = 140m });
        static SqlWriteExecutionResult Confirm(SqlTotalsArticleCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(cmd.Intent,
                cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))), alreadyRecorded: true);
        var ack = Confirm(write);
        var undo = write.CreateInverse(owner, ack, Guid.NewGuid());
        var redo = undo.CreateInverse(owner, Confirm(undo), Guid.NewGuid());
        var changed = Assert.Single(write.Intent.Changes);
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal("pnr_amount", changed.Target.Field);
        Assert.Equal(SqlWriteValue.From(7.25d), inverse.Desired);
        Assert.Equal(changed.Desired, inverse.Expected);
        Assert.Equal(changed, Assert.Single(redo.Intent.Changes));
        Assert.Throws<InvalidOperationException>(() => write.CreateInverse(owner, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }

    [Fact]
    public void JournalConfirmedManualSmrSumUsesItsNativeArticleAndMode()
    {
        var owner = Guid.NewGuid();
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.SmrAmount] = SqlWriteValue.From(12.5d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var write = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.SmrAmount] = 100m });
        static SqlWriteExecutionResult Confirm(SqlTotalsArticleCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(cmd.Intent,
                cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))), alreadyRecorded: true);
        var undo = write.CreateInverse(owner, Confirm(write), Guid.NewGuid());
        var changed = Assert.Single(write.Intent.Changes);
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal("smr_amount", changed.Target.Field);
        Assert.Equal(SqlWriteValue.From(12.5d), inverse.Desired);
        Assert.Equal(changed.Desired, inverse.Expected);
    }
}
