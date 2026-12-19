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
        Assert.Contains("transport is not null || IsPlainTotalsAmount(row, column)", edit);
        Assert.Contains("ReferenceEquals(transport.Column, e.Column)", edit);
        Assert.Contains("ReferenceEquals(transport.Row, row)", edit);
        Assert.Contains("transport.Current()", edit);
        Assert.Contains("transport.Original", helper);
        Assert.Contains("ownerBeforeAdmission:", helper);
        Assert.Contains("ReferenceEquals(transport, _totalsTransportInput) && transport.Current()", helper);
        Assert.DoesNotContain("TotalsSnapshotReady", helper[helper.IndexOf("return new(row, column, original, article, () =>", StringComparison.Ordinal)..helper.IndexOf("private Task TotalsCommitAsync", StringComparison.Ordinal)]);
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
        Assert.Contains("if (!save.IsCompleted && transport.Current()", helper);
        Assert.Contains("await save;", helper);
        Assert.Contains("_serverConflict || _saveError is not null", helper);
        Assert.Contains("if (!ReferenceEquals(_totalsPendingDisplay, pending)) return;", helper);
        Assert.Contains("if (!view.TotalsGrid.IsVisible) ClearTotalsPendingDisplay", pane);
        Assert.Contains("if (pendingDisplay is not null) ClearTotalsPendingDisplay(pendingDisplay);", pane);
        Assert.Contains("""CostDisplay => _pendingColumn == "cost" ? _pendingDisplay : CostText""", helper);
        Assert.Contains("""SellDisplay => _pendingColumn == "sell" ? _pendingDisplay : SellText""", helper);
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
