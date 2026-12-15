namespace GmcSmeta.Core.Tests;

public sealed class SharedGridRowSequenceSourceTests
{
    [Fact]
    public void UnchangedEstimateSkipsSelectionAndViewportCapture()
    {
        var source = AppResourceSource.ReadSource("EstimateGridRowUpdates.cs");
        var start = source.IndexOf("internal static void PublishFull", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = source[start..];
        var noOp = body.IndexOf("GridRowSequence.SameReferences(reusable, next)) return;", StringComparison.Ordinal);
        var capture = body.IndexOf("GridViewportOffsets.Capture(grid)", StringComparison.Ordinal);
        var map = body.IndexOf("EstimateSelectionRestore.Find(next", StringComparison.Ordinal);
        Assert.True(noOp >= 0 && capture > noOp && map > capture);
        Assert.Contains("grid.Items.Filter is null && !GridEditInteraction.HasLayoutBlockingEdit(grid)", body);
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
