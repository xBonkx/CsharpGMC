namespace GmcSmeta.Core.Tests;

public sealed class EmbeddedCostReadbackProjectionSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void SummaryReadbackPreparesDetachedRowsAndRejectsSupersededOptions()
    {
        var queue = Source("EstimateView.CostSummary.Queue.cs");
        Assert.Contains("var options = CaptureSummaryProjectionOptions();", queue);
        Assert.Contains("Prepared: PrepareSummaryProjection(data, options, CancellationToken.None)", queue);
        Assert.Contains("_summaryCellQueue.Count == 0 ? observed.Prepared : null", queue);
        var projection = Source("EstimateView.CostSummary.Projection.cs");
        Assert.Contains("!ReferenceEquals(prepared.Input.Data, data)", projection);
        foreach (var guard in new[] { "options.Search != old.Search", "options.Mode != old.Mode",
            "options.Sort != old.Sort", "options.MissingOnly != old.MissingOnly",
            "options.MissingMask != old.MissingMask", "!options.MarkKinds.SetEquals(old.MarkKinds)",
            "!options.Systems.SetEquals(old.Systems)", "!options.CollapsedSystems.SetEquals(old.CollapsedSystems)",
            "!options.CollapsedSuppliers.SetEquals(old.CollapsedSuppliers)" })
            Assert.Contains(guard, projection);
        Assert.Contains("private static PreparedSummaryProjection PrepareSummaryProjection", projection);
        Assert.Contains("BuildSummaryProjection(input, token)", projection);
        Assert.Contains("if (TryPublishPreparedSummary(data, forceRebind)) return;", Source("EstimateView.CostSummary.cs"));
    }

    [Fact]
    public void MaterialsStandardViewUsesDetachedProjectionOnlyForExactAcceptedData()
    {
        var queue = Source("EstimateView.CostTabQueue.cs");
        Assert.Contains("prepareKp && snapshot is CostMaterialsData materials", queue);
        Assert.Contains("PrepareMaterialsKp(materials, CancellationToken.None)", queue);
        Assert.Contains("queue.Count == 0 ? observed.Prepared : null", queue);
        var materials = Source("EstimateView.Materials.cs");
        Assert.Contains("Prepared: prepareKp ? PrepareMaterialsKp(data, token) : null", materials);
        Assert.Contains("ReferenceEquals(prepared.Data, data)", materials);
        Assert.Contains("if (!isKp || !ReferenceEquals(prepared?.Data, data)) prepared = null;", materials);
        Assert.Contains("private static MaterialsKpProjection PrepareMaterialsKp", materials);
        Assert.Contains("private static List<MaterialsRow> MaterialsBuildKp", materials);
        Assert.Contains("private static MaterialsRow MaterialsPositionRow", materials);
        var start = materials.IndexOf("private static MaterialsKpProjection PrepareMaterialsKp", StringComparison.Ordinal);
        var end = materials.IndexOf("private void MaterialsComputeSystemLabels", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var worker = materials[start..end];
        foreach (var forbidden in new[] { "MaterialsGrid", "Dispatcher", "_materials", "ItemsSource" })
            Assert.DoesNotContain(forbidden, worker);
        Assert.Contains("token.ThrowIfCancellationRequested();", worker);
    }
}
