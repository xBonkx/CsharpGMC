namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryAckIdleReadbackTests
{
    [Fact]
    public void ConfirmedSummaryInputLetsOnlyItsCapturedIdleRowSettleBeforeImmediateReadback()
    {
        var submit = AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs")
            .Split("private async Task SubmitScopedEstimateAsync(", StringSplitOptions.None)[1]
            .Split("private bool ScopedQueueIntentCurrent(", StringSplitOptions.None)[0];
        var capture = submit.IndexOf("CaptureScopedSummaryAckIdleRow(", StringComparison.Ordinal);
        var dispatch = submit.IndexOf("await DispatchScopedEstimateAsync(", StringComparison.Ordinal);
        var confirmed = submit.IndexOf("if (confirmed is null)", StringComparison.Ordinal);
        var idle = submit.IndexOf("await Dispatcher.InvokeAsync(", StringComparison.Ordinal);
        var reload = submit.IndexOf("await ReloadDocumentAsync();", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < dispatch && dispatch < confirmed &&
            confirmed < idle && idle < reload);
        Assert.Contains("DispatcherPriority.Background", submit[idle..reload]);
        Assert.Contains("ReferenceEquals(current.Receipt, acknowledged.Receipt)", submit[confirmed..idle]);
        Assert.Contains("if (SameAcknowledgement()) summaryIdleRow();", submit[idle..reload]);
        var deferred = submit[idle..reload];
        var replaced = deferred.IndexOf("if (!SameAcknowledgement())", StringComparison.Ordinal);
        var active = deferred.IndexOf("if (_reloadCancellation is not null)", StringComparison.Ordinal);
        var watchdog = deferred.IndexOf("_reloadTimer.Start();", StringComparison.Ordinal);
        Assert.True(replaced >= 0 && active > replaced && watchdog > active);
        Assert.Contains("if (_scopedConfirmedReadback is not null) _reloadTimer.Start();", submit[reload..]);
    }

    [Fact]
    public void IdleCleanupCannotCommitANewCellOrAnotherGridOwner()
    {
        var file = AppResourceSource.ReadSource("EstimateView.ScopedSummaryAckReadback.cs");
        Assert.Contains("ReferenceEquals(grid, SummaryGrid)", file);
        Assert.Contains("ReferenceEquals(grid.ItemsSource, source)", file);
        Assert.Contains("ReferenceEquals(items.CurrentEditItem, row)", file);
        Assert.Contains("grid.CurrentCell.Equals(cell)", file);
        Assert.Contains("visit == _summaryFeedVisit", file);
        Assert.Contains("load == _summaryLoadVersion", file);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", file);
        Assert.Contains("ReferenceEquals(document, _estimate)", file);
        Assert.Contains("GridEditInteraction.EditingCellContent(grid) is null", file);
        Assert.Contains("GridEditInteraction.FinishIdleRowEdit(grid, OwnsIdleRow)", file);
        Assert.DoesNotContain("TryCommitEditor", file);
        Assert.DoesNotContain("CancelEdit", file);
        Assert.DoesNotContain("EnqueueScoped", file);
    }
}
