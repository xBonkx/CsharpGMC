using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class VisibleTotalsTransportSubmitTests
{
    [Fact]
    public void OriginalFromFirstEditSurvivesOnlyToAdmissionOfThatExactCell()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
        var edit = App("EstimateView.CostTotals.cs");
        var helper = App("EstimateView.CostTotals.Queue.cs");
        var submit = App("EstimateView.ScopedDiscount.cs");
        Assert.Contains("_totalsTransportInput = CaptureTotalsTransportInput(grid, row, e.Column)", edit);
        Assert.Contains("e.EditingElement.Tag = _totalsTransportInput", edit);
        Assert.Contains("_scopedReadNonce is not null || transport is not null", edit);
        Assert.Contains("ReferenceEquals(transport.Column, e.Column)", edit);
        Assert.Contains("ReferenceEquals(transport.Row, row)", edit);
        Assert.Contains("transport.Current()", edit);
        Assert.Contains("transport.Original", helper);
        Assert.Contains("ownerBeforeAdmission:", helper);
        Assert.Contains("ReferenceEquals(transport, _totalsTransportInput) && transport.Current()", helper);
        Assert.DoesNotContain("TotalsSnapshotReady", helper[helper.IndexOf("bool CurrentOwner() =>", StringComparison.Ordinal)..helper.IndexOf("private Task TotalsCommitAsync", StringComparison.Ordinal)]);
        foreach (var fence in new[] { "ReferenceEquals(row, grid.CurrentCell.Item)", "ReferenceEquals(column, grid.CurrentCell.Column)",
            "ReferenceEquals(original, _scopedTotalsGridOriginal)", "visit == _totalsFeedVisit", "load == _totalsLoadVersion" })
            Assert.Contains(fence, helper);
        Assert.True(submit.IndexOf("if (ownerBeforeAdmission?.Invoke() == false)", StringComparison.Ordinal) <
            submit.LastIndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal));
    }

    [Fact]
    public void PendingValueBelongsOnlyToDisplayedCellAndNeverBecomesSqlInput()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var view = AppResourceSource.ReadSource("EstimateTotalsPanel.xaml");
        Assert.Contains("""Text="{Binding CostDisplay}" """.TrimEnd(), view);
        Assert.Contains("""Text="{Binding SellDisplay}" """.TrimEnd(), view);
        Assert.Contains("{Binding CostRaw, Mode=OneTime}", view);
        Assert.Contains("{Binding SellRaw, Mode=OneTime}", view);
        Assert.Contains("transport.Original", helper);
        Assert.Contains("if (!IsOwned() || !transport.Current()) return;", helper);
        Assert.Contains("await save(IsOwned, Complete);", helper);
        Assert.Contains("outcome == PendingCellOutcome.Rejected) ClearTotalsPendingDisplay(pending)", helper);
        Assert.Contains("outcome == PendingCellOutcome.Uncertain", helper);
        Assert.Contains("_totalsPendingDisplay is { Outcome: not null } settled", pane);
        var publication = pane[pane.IndexOf("private void PublishScopedTotals", StringComparison.Ordinal)..];
        Assert.True(publication.IndexOf("_totalsRevision = revision", StringComparison.Ordinal) <
            publication.IndexOf("ClearTotalsPendingDisplay(pendingDisplay)", StringComparison.Ordinal));
        Assert.Contains("if (!ReferenceEquals(_totalsPendingDisplay, pending)) return;", helper);
        Assert.Contains("if (!view.TotalsGrid.IsVisible) ClearTotalsPendingDisplay", pane);
        Assert.Contains("if (pendingDisplay is not null) ClearTotalsPendingDisplay(pendingDisplay);", pane);
        Assert.Contains("""CostDisplay => _pendingColumn == "cost" ? _pendingDisplay : CostText""", helper);
        Assert.Contains("""SellDisplay => _pendingColumn == "sell" ? _pendingDisplay : SellText""", helper);
    }

    [Fact]
    public void Every_admitted_totals_article_displays_only_entered_value_before_sql_path()
    {
        var helper = AppResourceSource.ReadSource("EstimateView.CostTotals.Queue.cs");
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var shared = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        var show = helper.IndexOf("transport.Row.SetPendingDisplay(column, display);", StringComparison.Ordinal);
        var dispatch = helper.IndexOf("await save(IsOwned, Complete);", StringComparison.Ordinal);
        Assert.True(show >= 0 && dispatch > show);
        Assert.Contains("SqlTotalsArticlePolicy.TryFind(TotalsField(row.Key, column.SortMemberPath), out var article)", helper);
        Assert.Contains("!ScopedArticleAvailable(original, article)", helper);
        Assert.Contains("ApplyScopedArticleAsync(transport.Original", helper);
        Assert.Contains("CurrentOwner()", helper);
        Assert.Contains("cellOutcome: complete", helper);
        Assert.Contains("_totalsPendingDisplay is not null || _totalsBindingIncomplete", pane);
        Assert.Contains("cellOutcome: outcomeCallback", shared);
        Assert.DoesNotContain("⏳", helper);
    }

    [Fact]
    public void Settled_value_can_still_be_published_after_the_first_read_met_an_active_row_editor()
    {
        var pane = AppResourceSource.ReadSource("EstimateView.CostTotals.cs");
        var poll = pane[pane.IndexOf("private bool CanPollScopedTotals()", StringComparison.Ordinal)..
            pane.IndexOf("// ------------------------------------------------------------------ show", StringComparison.Ordinal)];
        Assert.Contains("_totalsPendingDisplay is not { Outcome: null }", poll);
        Assert.Contains("var pendingDisplay = CaptureTotalsPendingReadback();", poll);
        Assert.Contains("var canReuse = pendingDisplay is null &&", poll);
        Assert.Contains("ReferenceEquals(pendingDisplay, _totalsPendingDisplay)", poll);
        Assert.Contains("PublishScopedTotals(financial, owner, revision, pendingDisplay);", poll);
    }

    [Theory]
    [InlineData(123.45)]
    [InlineData(null)]
    public void ClearingManualTransportSendsZeroAndItsInverseRetainsTheNativePreimage(double? before)
    {
        var values = Enum.GetValues<SqlTotalsArticle>().Select(_ => SqlWriteValue.From(null)).ToArray();
        values[(int)SqlTotalsArticle.TransportAmount] = SqlWriteValue.From(before);
        values[(int)SqlTotalsArticle.PnrAmount] = SqlWriteValue.From(40.75d);
        var original = (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().Invoke(
                [10L, 20L, Guid.NewGuid(), SqlWriteValue.From(""), values, SqlWriteValue.From(false),
                 SqlWriteValue.From("sum"), true, null, null, false, false, false, false]);
        var owner = Guid.NewGuid();
        var command = SqlTotalsArticleCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"), original,
            Guid.NewGuid(), owner, new Dictionary<SqlTotalsArticle, decimal?> { [SqlTotalsArticle.TransportAmount] = 0m });
        var change = Assert.Single(SqlWriteExecutor.Prepare(command.Intent, command).Intent.Changes);
        Assert.Equal("transport_amount", change.Target.Field);
        Assert.Equal(SqlWriteValue.From(before), change.Expected);
        Assert.Equal(SqlWriteValue.From(0d), change.Desired);
        var receipt = new SqlWriteReceipt(command.Intent, [new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)]);
        var inverse = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true), Guid.NewGuid());
        var undo = Assert.Single(inverse.Intent.Changes);
        Assert.Equal(change.Target, undo.Target);
        Assert.Equal(change.Desired, undo.Expected);
        Assert.Equal(change.Expected, undo.Desired);
    }
}
