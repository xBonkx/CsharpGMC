namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryBulkMarkupOwnershipTests
{
    [Fact]
    public void FillEmptyWorkRetailIsScopedToOriginallySelectedNativeNullsBeforeTheExistingMarkupHandoff()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var helpers = AppResourceSource.ReadSource("EstimateView.CostSummary.Markup.cs");
        var menu = source[source.IndexOf("internal void SummaryGrid_ContextMenuOpening(", StringComparison.Ordinal)..
            source.IndexOf("private long[] SummarySupplierIds()", StringComparison.Ordinal)];
        Assert.Contains("Заполнить пустую розницу СМР", menu);
        Assert.Contains("ApplyScopedSummaryMarkupAsync(ids, allRows: false, onlyEmpty: true)", menu);
        Assert.Contains("MenuCurrent() && new HashSet<long>(ids).SetEquals(SummarySelectedIds())", menu);
        Assert.Contains("original.Graph.Cells[new(SqlWriteEntity.Position, id, \"work_sell\")].Value is null", helpers);
        Assert.Contains("SqlFinancialGraphCommand.SupportsSummaryWork(original, row.PositionId, \"work_sell\")", helpers);
        var owner = BulkMarkup();
        var capture = owner.IndexOf("var selectedIds = planIds.ToHashSet()", StringComparison.Ordinal);
        var filter = owner.IndexOf("planIds = EmptySummaryWorkSellTargets(financial.Original, planIds).ToArray()", StringComparison.Ordinal);
        var prompt = owner.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var compute = owner.IndexOf("CreateSummaryMarkup(financial.Original, planIds, percent", StringComparison.Ordinal);
        var fifo = owner.IndexOf("SubmitScopedCellAsync(prepared, planIds", StringComparison.Ordinal);
        Assert.True(capture >= 0 && filter > capture && prompt > filter && compute > prompt && fifo > compute);
        Assert.Contains("selectedIds.SetEquals(SummarySelectedIds())", owner[filter..fifo]);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial)", owner[filter..fifo]);
        Assert.Contains("onlyEmpty && prepared.Intent.Changes.All", owner[compute..fifo]);
        Assert.DoesNotContain("ApplySmrMarkupWithRevision", owner);
    }

    [Fact]
    public void ConfirmedMarkupReservesEditorDuringWorkerPreparationAndReleasesItBeforeOneFifoWrite()
    {
        var owner = BulkMarkup();
        var accepted = owner.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        var reserve = owner.IndexOf("Interlocked.Increment(ref _pendingWrites)", StringComparison.Ordinal);
        var worker = owner.IndexOf("await Task.Run", StringComparison.Ordinal);
        var prepare = owner.IndexOf("SqlFinancialGraphCommand.CreateSummaryMarkup(financial.Original, planIds, percent", StringComparison.Ordinal);
        var release = owner.IndexOf("Interlocked.Decrement(ref _pendingWrites)", StringComparison.Ordinal);
        var queue = owner.IndexOf("SubmitScopedCellAsync(prepared, planIds", StringComparison.Ordinal);
        Assert.True(accepted >= 0 && accepted < reserve && reserve < worker && worker < prepare &&
            prepare < release && release < queue);
        Assert.Contains("AttachSaveCloseGuard();", owner[accepted..reserve]);
        Assert.Contains("_scopedWritePending = true;", owner[accepted..reserve]);
        Assert.Contains("finally", owner[prepare..release]);
        Assert.Contains("_scopedWritePending = false;", owner[prepare..release]);
        Assert.Contains("if (!Ready())", owner[release..queue]);
        Assert.Single(owner.Split("SubmitScopedCellAsync(", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void RecreatedObserverAtSameWatermarkIsHarmlessButPeerOrSelectionChangeDoesNotPass()
    {
        var markup = BulkMarkup();
        var start = markup.IndexOf("bool OwnerCurrent()", StringComparison.Ordinal);
        var end = markup.IndexOf("bool Ready()", StringComparison.Ordinal);
        var owner = markup[start..end];
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", owner);
        Assert.Contains("currentObserved.Version == observed.Version", owner);
        Assert.Contains("currentObserved.IsCompletedContinuationOf(observed)", owner);
        Assert.Contains("ReferenceEquals(financial, _scopedSummaryFinancial)", owner);
        Assert.Contains("ReferenceEquals(cursor, _scopedSummaryCursor)", owner);
        Assert.Contains("ReferenceEquals(owner, _scopedSummaryOwner)", owner);
        Assert.Contains("ReferenceEquals(data, _costSummaryData)", owner);
        Assert.Contains("selectedIds.SetEquals(SummarySelectedIds())", owner);
        Assert.DoesNotContain("ScopedSummaryInputReady", owner);
    }

    private static string BulkMarkup()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.CostSummary.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var summary = File.ReadAllText(Path.Combine(root!.FullName, relative));
        return summary[summary.IndexOf("private async Task ApplyScopedSummaryMarkupAsync(", StringComparison.Ordinal)..
            summary.IndexOf("private async Task SummaryMarkupAsync(", StringComparison.Ordinal)];
    }
}
