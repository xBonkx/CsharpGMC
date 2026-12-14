namespace GmcSmeta.Core.Tests;

public sealed class ScopedEstimateHistorySourceTests
{
    [Fact]
    public void ToolbarAndShortcutsRequireOwnCurrentEpochAndRespectSignedNumericPolicy()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");

        var history = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        var start = history.IndexOf("private bool ScopedHistoryReady(bool undo)", StringComparison.Ordinal);
        var end = history.IndexOf("private async Task ScopedUndoRedoAsync(bool undo)", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var guard = history[start..end];
        Assert.Contains("estimate.Locked &&", guard);
        Assert.Contains("SqlPositionNumericPolicy.RequiresUnsigned(number.Field)", guard);
        Assert.Contains("SqlTotalsArticleCommand =>", guard);
        Assert.Contains("SqlTotalsArticlePolicy.IsClient(article)", guard);
        Assert.Contains("!ScopedEstimateReady(estimate)", guard);
        Assert.Contains("_scopedCursor is not { IsPartial: false } cursor", guard);
        Assert.Contains("var steps = undo ? _scopedUndo : _scopedRedo;", guard);
        Assert.Contains("steps.Count == 0", guard);
        Assert.Contains("steps[^1].Command.Intent", guard);
        Assert.Contains("source.ClientSessionId == _scopedSession && source.ProtocolEpoch == cursor.ProtocolEpoch", guard);
        Assert.Contains("if (!ScopedHistoryReady(undo)) return;", history[end..]);

        var ui = File.ReadAllText(Path.Combine(app, "EstimateView.Undo.cs"));
        Assert.Contains("UndoButton.IsEnabled = ScopedHistoryReady(true);", ui);
        Assert.Contains("RedoButton.IsEnabled = ScopedHistoryReady(false);", ui);
        Assert.Contains("await ScopedUndoRedoAsync(undo);", ui);
    }
}
