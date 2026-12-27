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
            "SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var changedArticle)",
            "SqlTotalsArticlePolicy.IsOwnReadbackArticle(changedArticle)",
            "SqlTotalsArticlePolicy.RequiredMode(changedArticle) is not { } mode || original.SmrMode.MatchesNative(mode)",
            "IsVisibleTotalsTransportHistory(step.Command, includeFooterPercent: true)",
            "includeFooterPercent && change.Field == SqlTotalsArticlePolicy.Column(SqlTotalsArticle.SmrPercent)",
            "original.Locked.Value is false || !SqlTotalsArticlePolicy.IsClient(changedArticle)",
            "change.After.Equals(original.Value(changedArticle))",
            "visit == _totalsFeedVisit", "ReferenceEquals(original, _scopedTotalsGridOriginal)",
            "ReferenceEquals(steps[^1].Result, step.Result)" })
            Assert.Contains(fence, helper);
        // The reused policy, not a second embedded whitelist, now guards the
        // same exact native fields. Footer percentage is SINGLE readback only;
        // the ruble grid's existing selection/admission below is unchanged.
        foreach (var article in new[] { SqlTotalsArticle.TransportAmount, SqlTotalsArticle.PnrAmount, SqlTotalsArticle.SmrAmount,
            SqlTotalsArticle.PnrCost, SqlTotalsArticle.TransportCost, SqlTotalsArticle.ConsumablesCost,
            SqlTotalsArticle.OtherCost, SqlTotalsArticle.ReserveCost })
            Assert.True(SqlTotalsArticlePolicy.IsOwnReadbackArticle(article));
        Assert.True(SqlTotalsArticlePolicy.IsOwnReadbackArticle(SqlTotalsArticle.SmrPercent,1));
        Assert.False(SqlTotalsArticlePolicy.IsOwnReadbackArticle(SqlTotalsArticle.SmrPercent,2));
        Assert.False(SqlTotalsArticlePolicy.IsOwnReadbackArticle((SqlTotalsArticle)int.MaxValue));
        Assert.Equal("sum",SqlTotalsArticlePolicy.RequiredMode(SqlTotalsArticle.SmrAmount));
        Assert.Equal("percent",SqlTotalsArticlePolicy.RequiredMode(SqlTotalsArticle.SmrPercent));
        Assert.Contains("if (nonce is not null) UpdateUndoButtons();", view);
        // Plain client amounts in ordinary KP Totals share the visit owner and
        // exact article dictionary entry for both transport and direct PNR.
        Assert.Contains("(\"trans\", \"sell\") => SqlTotalsArticle.TransportAmount", helper);
        Assert.Contains("(\"pnr\", \"sell\") => SqlTotalsArticle.PnrAmount", helper);
        Assert.Contains("(\"smr\", \"sell\") when _scopedTotalsGridOriginal?.SmrMode.Value is \"sum\" => SqlTotalsArticle.SmrAmount", helper);
        foreach (var cost in new[] { "(\"pnr\", \"cost\") => SqlTotalsArticle.PnrCost", "(\"trans\", \"cost\") => SqlTotalsArticle.TransportCost",
            "(\"consumables\", \"cost\") => SqlTotalsArticle.ConsumablesCost", "(\"other\", \"cost\") => SqlTotalsArticle.OtherCost",
            "(\"reserve\", \"cost\") => SqlTotalsArticle.ReserveCost" }) Assert.Contains(cost, helper);
        Assert.Contains("\"smr_amount\" => (\"smr\", \"sell\")", helper);
        Assert.DoesNotContain("(\"smr\", \"sell\") => SqlTotalsArticle.SmrAmount,", helper);
        Assert.Contains("[transport.Article] = value", helper);
        Assert.Contains("PlainTotalsCell(change.Field) is { } cell && PlainTotalsArticle(cell.Key, cell.Column) is not null", helper);
        var ending = view[view.IndexOf("private void TotalsGrid_CellEditEnding", StringComparison.Ordinal)..];
        Assert.Contains("if (_scopedReadNonce is not null || transport is not null || _totalsEditorOrigins.Contains(editor) ||\n            e.EditingElement.Tag is TotalsTransportInput)", ending.ReplaceLineEndings("\n"));
        Assert.Contains("transport is null || !ReferenceEquals(transport, _totalsTransportInput)", ending);
        Assert.Contains("!ReferenceEquals(transport.Row, row) || !ReferenceEquals(transport.Column, e.Column)", ending);
        Assert.Contains("!ReferenceEquals(e.Column.GetCellContent(row), e.EditingElement) || !transport.Current()", ending);
        Assert.Contains("e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return;", ending);
        Assert.Contains("PlainTotalsArticle(row, column.SortMemberPath) == article", helper);
    }

    [Fact]
    public void PlainKpHeaderFieldsCaptureVisitAndVerifyOwnHistoryBeforeUndo()
    {
        var header = App("EstimateView.Header.cs");
        var route = App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("IsPlainHeaderTotalsField(string field, out SqlTotalsArticle article)", header);
        Assert.Contains("_scopedArticleOriginal is not { LegalOwner: null, StageGroup: false } original", header);
        foreach (var field in new[] { "case \"transport_amount\": article = SqlTotalsArticle.TransportAmount; return true;",
            "case \"pnr_amount\": article = SqlTotalsArticle.PnrAmount; return true;",
            "case \"smr_amount\": article = SqlTotalsArticle.SmrAmount; return original.SmrMode.Value is \"sum\";",
            "case \"smr_percent\": article = SqlTotalsArticle.SmrPercent; return original.SmrMode.Value is \"percent\";" })
            Assert.Contains(field, header);
        foreach (var fence in new[] { "TotalsFooterPanel.IsVisible", "_visibleEstimateMode == \"estimate\"",
            "visit == _scopedEstimateVisit", "ReferenceEquals(cursor, _scopedCursor)",
            "ReferenceEquals(original, _scopedArticleOriginal)",
            "_scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true",
            "_scopedFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true",
            "box.IsVisible && !box.IsReadOnly",
            "article.MatchesReadbackOwner(original)",
            "change.After.Equals(original.Value(changedArticle))",
            "visit == _scopedEstimateVisit &&\r\n            ReferenceEquals(document, _estimate) && ReferenceEquals(original, _scopedArticleOriginal)",
            "ReferenceEquals(steps[^1].Result, step.Result)" })
            Assert.Contains(fence.Replace("\r\n", "\n").Replace("\n", header.Contains("\r\n") ? "\r\n" : "\n"), header);
        Assert.Contains("_headerTotalsInput = header", header);
        Assert.Contains("ReferenceEquals(header, _headerTotalsInput) && header.Current()", header);
        Assert.Contains("ownerBeforeAdmission: ownerBeforeAdmission", route);
        Assert.Contains("IsVisibleHeaderTotalsHistory(steps[^1].Command) && !HeaderTotalsHistoryPublished(steps[^1])", route);
        Assert.Contains("var visibleHeaderHistory = IsVisibleHeaderTotalsHistory(previous.Command);", route);
        Assert.Contains("CaptureHeaderTotalsHistoryOwner(undo, previous, prepared)", route);
        Assert.Contains("if ((visibleHeaderHistory || visibleModeHistory) && headerHistory is null)", route);
        Assert.Contains("headerHistory: headerHistory", route);
        Assert.Contains("!ReferenceEquals(header.Source,historySource) || !ReferenceEquals(header.Inverse,prepared)", route);
        Assert.Contains("ownerBeforeAdmission is not null || !header.Idle()", route);
        Assert.Contains("ownerBeforeAdmission = header.BeforeAdmission;", route);
        Assert.Contains("ownDispatch ? _scopedWritePending && Volatile.Read(ref _pendingWrites) == 1", header);
        Assert.Contains("!_scopedWritePending && Volatile.Read(ref _pendingWrites) == 0) && ScopedQueuePending == 0", header);
        Assert.Contains("HeaderTotalsHistoryPublished(step,ownDispatch)", header);
        Assert.Contains("SqlWriteReceipt.IsConfirmed(_scopedSession, step.Command.Intent, step.Result)", header);
        Assert.Contains("!inverseChange.Expected.Equals(originalChange.After) || !inverseChange.Desired.Equals(originalChange.Before)", header);
        Assert.Contains("ReferenceEquals(receipt, step.Result.Receipt) && ScopedQueueIntentCurrent(inverse,connection,nonce,floor.ProtocolEpoch)", header);
        Assert.Contains("Current(false) ? new(undo,step.Command,inverse,()=>Current(false),()=>Current(true)) : null", header);
    }

    [Fact]
    public void PlainKpSmrModeSwitchCapturesVisitAndVerifiesOwnHistoryBeforeUndo()
    {
        var header = App("EstimateView.Header.cs");
        var route = App("EstimateView.ScopedDiscount.cs");
        foreach (var headerFence in new[] { "IsVisibleSmrModeHistory(SqlWritePreparedCommand command)",
            "_scopedModeOriginal is not null && command.Adapter is SqlSmrModeCommand",
            "Target: { Entity: SqlWriteEntity.Contract, Field: \"smr_mode\" }",
            "IsVisibleSmrModeHistory(step.Command) && !_detached", "EstimateTablePanel.IsVisible",
            "mode.ProtocolEpoch == cursor.ProtocolEpoch", "_scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true",
            "_scopedFeedKinds?.Contains(step.Command.Adapter.Kind) == true",
            "modeCommand.MatchesPublishedMode(mode,articles,change)",
            "SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result)",
            "mirror.Expected.Equals(changed.After)", "mirror.Desired.Equals(changed.Before)",
            "ReferenceEquals(steps[^1].Result,step.Result)" })
            Assert.Contains(headerFence, header);
        foreach (var routeFence in new[] { "IsVisibleSmrModeHistory(steps[^1].Command) && !SmrModeHistoryPublished(steps[^1])",
            "var visibleModeHistory=IsVisibleSmrModeHistory(previous.Command);",
            "visibleModeHistory ? CaptureSmrModeHistoryOwner(undo,previous,prepared)",
            "ReferenceEquals(original, _scopedModeOriginal) && cursor is { IsPartial: false }",
            "visit == _scopedEstimateVisit && ReferenceEquals(document, _estimate)",
            "SmrModeCombo.SelectedItem is ComboBoxItem { Tag: string selected } && selected == mode;",
            "ownerBeforeAdmission: Current" })
            Assert.Contains(routeFence, route);
    }

    [Fact]
    public void JournalConfirmedManualSmrPercentInvertsOnlyItsNativeValue()
    {
        var owner = Guid.NewGuid();
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.SmrPercent] = SqlWriteValue.From(25d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("percent"), true, null, null, false, false, false, false]);
        var write = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.SmrPercent] = 30m });
        static SqlWriteExecutionResult Confirm(SqlTotalsArticleCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(cmd.Intent,
                cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))), alreadyRecorded: true);
        var undo = write.CreateInverse(owner, Confirm(write), Guid.NewGuid());
        var changed = Assert.Single(write.Intent.Changes);
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal("smr_percent", changed.Target.Field);
        Assert.Equal(SqlWriteValue.From(25d), inverse.Desired);
        Assert.Equal(changed.Desired, inverse.Expected);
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

    [Theory]
    [InlineData(nameof(SqlTotalsArticle.PnrCost), "pnr_cost")]
    [InlineData(nameof(SqlTotalsArticle.TransportCost), "transport_cost")]
    [InlineData(nameof(SqlTotalsArticle.ConsumablesCost), "consumables_cost")]
    [InlineData(nameof(SqlTotalsArticle.OtherCost), "other_cost")]
    [InlineData(nameof(SqlTotalsArticle.ReserveCost), "reserve_cost")]
    public void JournalConfirmedManualCostInvertsItsNativeArticleEvenWhenLocked(string name, string field)
    {
        var article = Enum.Parse<SqlTotalsArticle>(name);
        var owner = Guid.NewGuid();
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)article] = SqlWriteValue.From(5d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(true),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var write = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [article] = 7m });
        static SqlWriteExecutionResult Confirm(SqlTotalsArticleCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(cmd.Intent,
                cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))), alreadyRecorded: true);
        var undo = write.CreateInverse(owner, Confirm(write), Guid.NewGuid());
        var changed = Assert.Single(write.Intent.Changes);
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal(field, changed.Target.Field);
        Assert.Equal(SqlWriteValue.From(5d), inverse.Desired);
        Assert.Equal(changed.Desired, inverse.Expected);
    }
}
