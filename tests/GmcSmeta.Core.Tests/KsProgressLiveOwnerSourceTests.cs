using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsProgressLiveOwnerSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name)).ReplaceLineEndings("\n");
    }

    [Fact]
    public void EmbeddedProgressPinsParentAfterTheGateAndRechecksLiveParentThroughPublication()
    {
        var owned = Source("ContractActsWorkspace.OwnedKs2.cs");
        var gate = owned.IndexOf("await _ownedProgressReadGate.WaitAsync(token)", StringComparison.Ordinal);
        var pin = owned.IndexOf("CurrentParentFloor() is not { } requiredFloor", StringComparison.Ordinal);
        var read = owned.IndexOf("SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce", StringComparison.Ordinal);
        var floors = owned.IndexOf("!cursor.IsCompletedContinuationOf(requiredFloor)", StringComparison.Ordinal);
        var totals = owned.IndexOf("Totals.ReadOneWithRules(conn, contract, ct", StringComparison.Ordinal);
        var postRead = owned.IndexOf("!ReachesLiveParent(result.Checkpoint.Cursor)", StringComparison.Ordinal);
        var bind = owned.IndexOf("PublishProgress(summary, result.Extras!, result.Totals, \"\", CanContinuePublication, prepared)", StringComparison.Ordinal);
        var project = owned.IndexOf("await Task.Run(() => PrepareProgressRows(sheet, onlyRest, token), token)", StringComparison.Ordinal);
        var revalidate = owned.IndexOf("if (!Current() || !ReachesLiveParent(result.Checkpoint.Cursor) || !UiReady()) return;", project, StringComparison.Ordinal);
        Assert.True(project > postRead && revalidate > project && revalidate < bind);
        var final = owned.LastIndexOf("if (!CanContinuePublication())", StringComparison.Ordinal);
        var admit = owned.IndexOf("_ownedProgressCursor = result.Checkpoint.Cursor;", StringComparison.Ordinal);
        Assert.True(gate >= 0 && pin > gate && read > pin && floors > read && totals > floors && postRead > totals && bind > postRead && final > bind && admit > final);
        Assert.Contains("ReferenceEquals(parent.Document, live.Document)", owned);
        Assert.Contains("live.Cursor.IsCompletedContinuationOf(parent.Cursor)", owned);
        Assert.Contains("cursor.IsCompletedContinuationOf(CurrentParentFloor());", owned);
    }

    [Fact]
    public void ReentrantStagesKeepGuardAndOnlyClearAttemptThatStillOwnsTheVisit()
    {
        var owned = Source("ContractActsWorkspace.OwnedKs2.cs");
        var discard = owned[owned.IndexOf("void DiscardOwnPartialTable()", StringComparison.Ordinal)..
            owned.IndexOf("var bound =", StringComparison.Ordinal)];
        Assert.Contains("result.Summary is not null && SameVisit()", discard);
        Assert.Contains("ReferenceEquals(_ownedProgressObserved, result.Checkpoint.Cursor)", discard);
        Assert.Contains("ClearSummarySnapshot(SameVisit)", discard);
        Assert.Contains("ReferenceEquals(cancellation, _summaryCancellation) && OwnedProgressVisible", owned);
        var code = Source("ContractActsWorkspace.xaml.cs");
        var clear = code[code.IndexOf("private bool ClearSummarySnapshot(", StringComparison.Ordinal)..
            code.IndexOf("private async Task RefreshSummaryAsync", StringComparison.Ordinal)];
        var clearStages = clear.Split("if (canContinue?.Invoke() == false) return false;", StringSplitOptions.None);
        Assert.Equal(5, clearStages.Length);
        Assert.Contains("SummaryGrid.ItemsSource = null", clearStages[1]);
        Assert.Contains("ExtraGrid.ItemsSource = null", clearStages[2]);
        Assert.Contains("ExtraBox.Visibility = Visibility.Collapsed", clearStages[3]);
        var method = code[code.IndexOf("private bool PublishProgress(", StringComparison.Ordinal)..
            code.IndexOf("private void BuildSummaryColumns()", StringComparison.Ordinal)];
        var stages = method.Split("if (canContinue?.Invoke() == false) return false;", StringSplitOptions.None);
        Assert.Equal(4, stages.Length);
        Assert.Contains("if (!ClearSummarySnapshot(canContinue)) return false;", stages[0]);
        Assert.Contains("BuildSummaryColumns();", stages[0]);
        Assert.Contains("FillSummaryTiles();", stages[1]);
        Assert.Contains("ApplySummaryFilter();", stages[2]);
        Assert.Contains("BuildExtra();", stages[3]);
        Assert.Contains("return canContinue?.Invoke() != false;", stages[3]);
        Assert.Contains("PublishProgress(summary, extras!, totals, revision);", code);
    }

    [Fact]
    public void HidingRevokesOnlyTheSynchronousOwnedBindWithoutClearingANewerVisitOrSettledRows()
    {
        var owned = Source("ContractActsWorkspace.OwnedKs2.cs");
        var bind = owned.IndexOf("_ownedProgressBinding = new(cancellation);", StringComparison.Ordinal);
        var publish = owned.IndexOf("PublishProgress(summary, result.Extras!", StringComparison.Ordinal);
        var after = owned.IndexOf("if (_ownedProgressBinding is { } binding && ReferenceEquals(binding.Request, cancellation))", StringComparison.Ordinal);
        var deferred = owned.IndexOf("if (binding.ClearWhenUnwound is { } clear) ClearSummarySnapshot(clear);", StringComparison.Ordinal);
        Assert.True(bind >= 0 && publish > bind && after > publish && deferred > after);
        var code = Source("ContractActsWorkspace.xaml.cs");
        var lifecycle = code[code.IndexOf("private void CancelSummaryRead()", StringComparison.Ordinal)..
            code.IndexOf("private bool ClearSummarySnapshot(", StringComparison.Ordinal)];
        var capture = lifecycle.IndexOf("var cancelledVisit = ++_summaryVersion;", StringComparison.Ordinal);
        var partial = lifecycle.IndexOf("cancellation is not null && _ownedProgressBinding is { } binding && ReferenceEquals(cancellation, binding.Request)", StringComparison.Ordinal);
        var mark = lifecycle.IndexOf("binding.ClearWhenUnwound = () => cancelledVisit == _summaryVersion && _summaryCancellation is null", StringComparison.Ordinal);
        var cancel = lifecycle.IndexOf("cancellation?.Cancel();", StringComparison.Ordinal);
        Assert.True(capture >= 0 && partial > capture && mark > partial && cancel > mark);
        Assert.Contains("_ownedProgressCursor is null && ReferenceEquals(readOwner, _readProgressExportOwner)", lifecycle);
        Assert.DoesNotContain("ClearSummarySnapshot(", lifecycle[..cancel]);
        Assert.Contains("CancelSummaryRead();\n        ClearSummarySnapshot();", lifecycle);
    }

    [Theory]
    [InlineData(11, 12, 12, true, false)]
    [InlineData(13, 12, 13, false, false)]
    [InlineData(12, 12, 13, false, false)]
    [InlineData(11, 12, 12, false, true)]
    public void CapturedAndLiveParentWatermarksRequireOneCompletedGeneration(int gate, int sql, int live,
        bool accepted, bool foreign = false)
    {
        var epoch = Guid.NewGuid();
        var entry = new SqlWriteFeedCursor(epoch, 10, 5, 6);
        var pinned = new SqlWriteFeedCursor(epoch, gate, 5, 6);
        var result = new SqlWriteFeedCursor(epoch, sql, 5, 6);
        var finalParent = new SqlWriteFeedCursor(epoch, live, 5, foreign ? 66 : 6);
        Assert.True(pinned.IsCompletedContinuationOf(entry));
        Assert.Equal(accepted, result.IsCompletedContinuationOf(pinned) && result.IsCompletedContinuationOf(finalParent));
    }

}
