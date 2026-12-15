namespace GmcSmeta.Core.Tests;

public sealed class SharedGridRowSequenceSourceTests
{
    [Fact]
    public void UnchangedEstimateSkipsSelectionAndViewportCapture()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf("internal static bool PublishFull", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = source[start..];
        var noOp = body.IndexOf("GridRowSequence.SameReferences(reusable, next)) return true;", StringComparison.Ordinal);
        var capture = body.IndexOf("GridViewportOffsets.Capture(grid)", StringComparison.Ordinal);
        var map = body.IndexOf("EstimateSelectionRestore.Find(next", StringComparison.Ordinal);
        Assert.True(noOp >= 0 && capture > noOp && map > capture);
        Assert.Contains("grid.Items.Filter is null && !GridEditInteraction.HasLayoutBlockingEdit(grid)", body);
    }

    [Fact]
    public void FullEstimateFallbackRejectsLiveEditorBeforeAnyRebind()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf("internal static bool PublishFull", StringComparison.Ordinal);
        var end = source.IndexOf("// Prefer the next surviving row", start, StringComparison.Ordinal);
        var body = source[start..end];
        var guard = body.IndexOf("if (GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;", StringComparison.Ordinal);
        var capture = body.IndexOf("GridViewportOffsets.Capture(grid)", StringComparison.Ordinal);
        var recheck = body.IndexOf("if (generation != version.Value || !ReferenceEquals(grid.ItemsSource, previousSource)", StringComparison.Ordinal);
        var reset = body.IndexOf("reusable.ReplaceSnapshot(next);", StringComparison.Ordinal);
        var rebind = body.IndexOf("grid.ItemsSource = expected;", StringComparison.Ordinal);
        Assert.True(guard >= 0 && capture > guard && recheck > capture && reset > recheck && rebind > reset);
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(grid)) return false;", body[recheck..reset]);
        Assert.Contains("return ReferenceEquals(grid.ItemsSource, expected) && version.Value == generation + 1", body[rebind..]);
    }

    [Theory]
    [InlineData("internal static bool TryReplace", "var replacements =")]
    [InlineData("internal static bool TryRemove", "var remove =")]
    public void EstimateDeltaRejectsRealizedEditorBeforeMutation(string method, string nextStep)
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf(method, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = source[start..];
        var guard = body.IndexOf("GridEditInteraction.HasLayoutBlockingEdit(grid)", StringComparison.Ordinal);
        var mutationPlan = body.IndexOf(nextStep, StringComparison.Ordinal);
        Assert.True(guard >= 0 && mutationPlan > guard);
        Assert.Contains("return false;", body[guard..mutationPlan]);
    }

    [Theory]
    [InlineData("ProcurementPane.Incremental.cs")]
    [InlineData("ProcurementPane.Filtering.cs")]
    [InlineData("ShipmentsPane.xaml.cs")]
    public void AuthoritativeRowIndexUsesSharedUniqueIdentityCheck(string file)
    {
        Assert.Contains("GridRowSequence.UniqueIndices(", AppResourceSource.ReadSource(file));
        Assert.Contains("if (!index.TryAdd(identity(rows[i]), i)) return null;",
            AppResourceSource.ReadSource("GridRowSequence.cs"));
    }
}
