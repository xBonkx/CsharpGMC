namespace GmcSmeta.Core.Tests;

public sealed class EstimateColumnFitScrollSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void VerticalScrollingAndRecyclingDoNotInvalidateTheMeasuredColumnMinimums()
    {
        var code = Source("EstimateView.ColumnLayout.cs");
        Assert.DoesNotContain("ObserveVisibleRows(", code);
        Assert.DoesNotContain("EstimateGrid.UnloadingRow", code);
        Assert.Contains("EstimateGrid.LoadingRow += (_, _) => { if (_estimateMeasuredMinimums is null) RequestEstimateColumnFit(); };", code);
        var scroll = code.Split("private void EstimateGridViewportChanged")[1]
            .Split("private ScrollViewer? EstimateScrollViewer")[0];
        Assert.Contains("if (Math.Abs(e.ViewportWidthChange) > 0.1) RequestEstimateColumnFit();", scroll);
        Assert.DoesNotContain("InvalidateEstimateMeasurements", scroll);
        Assert.DoesNotContain("_estimateMeasuredMinimums", scroll);
        Assert.Contains("RefreshDragMarkerAfterScroll();", scroll);
        Assert.Contains("RefreshEstimateFormulaHighlightsAfterScroll();", scroll);
    }

    [Fact]
    public void FirstRealizedFrameAndActualDataChangesStillDetermineWidths()
    {
        var code = Source("EstimateView.ColumnLayout.cs");
        var changes = code.Split("CollectionChangedEventManager.AddHandler(EstimateGrid.Items, (_, e) =>")[1]
            .Split("EstimateGrid.SizeChanged")[0];
        Assert.Contains("e.NewStartingIndex + added.Count == EstimateGrid.Items.Count) return;", changes);
        Assert.Contains("InvalidateEstimateMeasurements();", changes);
        Assert.Contains("if (e.EditAction == DataGridEditAction.Commit && !e.Cancel) InvalidateEstimateMeasurements();", changes);
        Assert.Contains("if (rows.Length == 0 && EstimateGrid.Items.Count != 0) return null;", code);
        Assert.Contains("if (!manual && measured is null) return;", code);
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredSource, EstimateGrid.ItemsSource)", code);
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredRows, _rows)", code);
        Assert.Contains("_estimateMeasuredFont.Equals(EstimateMeasurementFont())", code);
        Assert.Contains("_estimateMeasuredStageVersion != _inlineStagesVersion", code);
        Assert.Contains("column.Header?.ToString()", code);
        Assert.Contains("if (HasActiveEstimateEdit()) return;", code);
    }
}
