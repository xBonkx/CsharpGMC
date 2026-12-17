namespace GmcSmeta.Core.Tests;

public sealed class ScopedHistoryContextSourceTests
{
    [Fact]
    public void StaleHistoryContextCannotReadOrRebindOldRows()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/HistoryWindow.xaml.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var entry = source.IndexOf("private async Task LoadHistoryAsync", StringComparison.Ordinal);
        var before = source.IndexOf("!CheckHistoryOwner()", entry, StringComparison.Ordinal);
        var worker = source.IndexOf("await Task.Run", before, StringComparison.Ordinal);
        Assert.True(entry >= 0 && before > entry && worker > before);
        var after = source.IndexOf("if (!PublicationCurrent()) return;", worker, StringComparison.Ordinal);
        var publish = source.IndexOf("_all = snapshot.Rows;", after, StringComparison.Ordinal);
        var missing = source.IndexOf("if (contractId.HasValue && scope is null)", after, StringComparison.Ordinal);
        Assert.True(after > worker && publish > missing && missing > after);
        Assert.Contains("if (!RequestCurrent() || !CheckHistoryOwner()) return false;", source);
        Assert.Contains("ReadOwnedSchema32OnWorker(connectionString, nonce, contractId, expectedObjectId, displayed", source);
        Assert.Contains("if (!snapshot.Cursor.IsCompletedContinuationOf(liveFloor))", source);
        Assert.Contains("return RejectStaleHistory(snapshot.Cursor, liveFloor);", source);
        Assert.Contains("_contextRevoked = true;", source[missing..publish]);
        Assert.Contains("_acceptedHistoryCursor = null;", source[missing..publish]);
        Assert.Contains("if (!_historyLoaded || !CheckHistoryContext()) return;", source);
        Assert.Contains("HistoryGrid.ItemsSource = null;", source);
        Assert.Contains("if (_scopedContextCurrent?.Invoke() == false) return RevokeHistoryContext();", source);
    }
    [Fact]
    public void OnlyExactDirectInverseConflictRetiresTheCurrentLocalHistory()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/EstimateView.ScopedDiscount.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var submit = source.IndexOf("private async Task SubmitScopedEstimateAsync", StringComparison.Ordinal);
        var capture = source.IndexOf("var historySource =", submit, StringComparison.Ordinal);
        Assert.True(capture > submit);
        var dispatch = source.IndexOf("await DispatchScopedEstimateAsync", capture, StringComparison.Ordinal);
        var retire = source.IndexOf("if (!unknown && directConflict && historySource is not null", dispatch, StringComparison.Ordinal);
        Assert.True(retire > dispatch);
        Assert.Contains("ReferenceEquals(history[^1].Command, historySource)", source);
        Assert.Contains("ClearScopedEstimateHistory();", source[retire..source.IndexOf("if (unknown)", retire, StringComparison.Ordinal)]);
        var assess = source.IndexOf("directConflict = !unknown && execution is { State: SqlWriteExecutionState.Rejected, Conflict: not null }", StringComparison.Ordinal);
        Assert.True(assess > 0);
        var reconcile = source.IndexOf("execution = await Task.Run", assess, StringComparison.Ordinal);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, prepared.Intent, execution, journalOnly: false)", source[assess..reconcile]);
        Assert.DoesNotContain("directConflict =", source[reconcile..source.IndexOf("return new(confirmed", reconcile, StringComparison.Ordinal)]);
    }
}
