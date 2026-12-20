namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummaryPriceFeedbackSourceTests
{
    [Fact]
    public void ActualRateEditShowsOnlyTheEditedCellBeforeBackgroundPreparation()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var preview = Source("EstimateView.CostSummary.SalePreview.cs");
        Assert.Contains("IsScopedSummaryRate(column)", source);
        Assert.DoesNotContain("edit.Mode != \"kp\"", preview);
        Assert.Contains("row.Kind is not (\"pos\" or \"system\")", preview);
        var immediate = source.IndexOf("pricePreview = BeginScopedSummarySalePreview(edit, input)", StringComparison.Ordinal);
        var prepare = source.IndexOf("await Task.Run", immediate, StringComparison.Ordinal);
        var writer = source.IndexOf("PrepareScopedSummaryRateCommand", prepare, StringComparison.Ordinal);
        Assert.True(immediate >= 0 && prepare > immediate && writer > prepare);
    }

    [Fact]
    public void EqualWatermarkCanAdvanceObserverInstanceButQuietIsNotNoRecovery()
    {
        var source = Source("EstimateView.CostSummary.cs");
        var writer = Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("observed.Version == edit.Observed.Version", source);
        Assert.Contains("observed.IsCompletedContinuationOf(edit.Observed)", source);
        Assert.DoesNotContain("Подготовка цены Сводной…", source);
        Assert.DoesNotContain("ToolTip=\"{Binding PreviewSalePriceStatus}\"", Source("EstimateSummaryPanel.xaml"));
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(", writer);
        Assert.Contains("PendingCellOutcome.Uncertain", writer);
    }

    private static string Source(string name)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, name));
    }
}
