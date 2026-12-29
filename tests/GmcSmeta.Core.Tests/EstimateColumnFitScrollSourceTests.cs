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
        var loading = code.Split("EstimateGrid.LoadingRow +=")[1].Split("CollectionChangedEventManager")[0];
        Assert.Contains("if (_uiSettings.ColumnWidths.Count == 0 && _estimateMeasuredMinimums is null) RequestEstimateColumnFit();", loading);
        var scroll = code.Split("private void EstimateGridViewportChanged")[1]
            .Split("private ScrollViewer? EstimateScrollViewer")[0];
        Assert.Contains("if (Math.Abs(e.ViewportWidthChange) > 0.1) RequestEstimateColumnFit();", scroll);
        Assert.DoesNotContain("InvalidateEstimateMeasurements", scroll);
        Assert.DoesNotContain("_estimateMeasuredMinimums", scroll);
        Assert.Contains("RefreshDragMarkerAfterScroll();", scroll);
        Assert.Contains("RefreshEstimateFormulaHighlightsAfterScroll();", scroll);
    }

    [Fact]
    public void LinkedScrollDiagnosisUsesOnlyTheExistingBufferedGestureObserver()
    {
        var layout = Source("EstimateView.ColumnLayout.cs");
        var viewport = Source("GridViewportOffsets.cs");
        foreach (var phase in new[]
        {
            "kp_viewport_layout_updated", "kp_viewport_scroll_changed", "kp_viewport_width_identity",
            "kp_viewport_width_cache_miss", "kp_viewport_fit_columns"
        })
            Assert.Contains($"GridEditInteraction.MeasureInputPhase(EstimateGrid, \"{phase}\")", layout);
        Assert.Contains("string timingPhase = \"kp_viewport_measure_columns\"", layout);
        Assert.Contains("GridEditInteraction.MeasureInputPhase(EstimateGrid, timingPhase)", layout);
        var visible = viewport.Split("internal static IEnumerable<object> VisibleItems(DataGrid grid)")[1]
            .Split("internal static void ObserveVisibleRows")[0];
        Assert.Contains("GridEditInteraction.MeasureInputPhase(grid, \"viewport_visible_items\")", visible);
        Assert.DoesNotContain("UpdateLayout()", visible);
        Assert.DoesNotContain("ScrollIntoView(", visible);
        Assert.DoesNotContain("StartupTrace", visible);
        Assert.DoesNotContain("StartupTrace", layout);
        var observer=Source("GridEditInteraction.cs");
        Assert.Contains("var observed=InputObservation(grid) is {} observation?new InputPhaseTiming(observation,phase):null;", observer);
    }

    [Fact]
    public void FirstRealizedFrameAndActualDataChangesStillDetermineWidths()
    {
        var code = Source("EstimateView.ColumnLayout.cs");
        var changes = code.Split("CollectionChangedEventManager.AddHandler(EstimateGrid.Items, (_, e) =>")[1]
            .Split("EstimateGrid.SizeChanged")[0];
        Assert.Contains("e.NewStartingIndex + added.Count == EstimateGrid.Items.Count) return;", changes);
        Assert.Contains("InvalidateEstimateMeasurements();", changes);
        Assert.Contains("_estimateDirtyWidths = new GridColumnEditWidths(EstimateGrid,", changes);
        Assert.Contains("fullFit:InvalidateEstimateMeasurementsAfterCellCommit", changes);
        var dirty = Source("GridColumnFitSchedule.cs");
        Assert.Contains("e.EditAction!=DataGridEditAction.Commit", dirty);
        Assert.Contains("foreach(var (row,e,fullFit) in _commits)", dirty);
        Assert.Contains("if(!e.Cancel)", dirty);
        Assert.Contains("if(full) { _rows.Clear(); _fullFit!(); return; }", dirty);
        Assert.Contains("if (rows.Length == 0 && EstimateGrid.Items.Count != 0) return null;", code);
        Assert.Contains("if (!manual && measured is null) return;", code);
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredSource, EstimateGrid.ItemsSource)", code);
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredRows, _rows)", code);
        Assert.Contains("_estimateMeasuredFont.Equals(EstimateMeasurementFont())", code);
        Assert.Contains("_estimateMeasuredStageVersion != _inlineStagesVersion", code);
        Assert.Contains("column.Header?.ToString()", code);
        Assert.Contains("if (HasActiveEstimateEdit()) return;", code);
    }

    [Fact]
    public void ReuseOnlyRawBoundedShapesForTheSameMeasuredFontAndProjection()
    {
        var code = Source("EstimateView.ColumnLayout.cs");
        var normal = code.Split("private void InvalidateEstimateMeasurementsAfterCellCommit()")[1]
            .Split("private void RequestEstimateColumnFit(")[0];
        Assert.Contains("_estimateMinimums = null;", normal); // still refit actual new content
        Assert.Contains("RequestEstimateColumnFit(DispatcherPriority.Background);", normal);
        Assert.DoesNotContain("_estimateWidthMeasure = null;", normal);
        var explicitReset = code.Split("private Dictionary<DataGridColumn, double>? _estimateMeasuredMinimums")[1]
            .Split("private long _estimateMeasuredStageVersion")[0];
        Assert.Matches(@"if \(value is null\)\s*\{\s*_estimateWidthMeasure = null;\s*_estimateDirtyWidths\?\.Invalidate\(\);", explicitReset);
        var identity = code.Split("private bool EstimateMeasurementIdentityCurrent()")[1]
            .Split("private IReadOnlyDictionary<DataGridColumn, double>? EstimateMeasuredMinimums()")[0];
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredSource, EstimateGrid.ItemsSource)", identity);
        Assert.Contains("IsMeasuredIdentity(_estimateMeasuredRows, _rows)", identity);
        Assert.Contains("_estimateMeasuredFont.Equals(EstimateMeasurementFont())", identity);
        Assert.Contains("_estimateMeasuredStageVersion != _inlineStagesVersion", identity);
        Assert.Contains("ReferenceEquals(_estimateMeasuredColumns[index].Column, column)", identity);
        Assert.Contains("_estimateMeasuredColumns[index].Header !=", identity);
        var recalc = code.Split("private IReadOnlyDictionary<DataGridColumn, double>? EstimateMeasuredMinimums()")[1]
            .Split("private Dictionary<DataGridColumn, double> MeasureEstimateColumns(")[0];
        const string guard = "if (_estimateWidthMeasure is not null && !EstimateMeasurementIdentityCurrent())";
        Assert.Contains(guard, recalc);
        Assert.True(recalc.IndexOf(guard, StringComparison.Ordinal) <
            recalc.IndexOf("_estimateMeasuredSource =", StringComparison.Ordinal));
        Assert.Contains("new GridDisplayWidthMeasure(EstimateGrid, _estimateMeasuredFont.Pixels)", recalc);
        Assert.Contains("MeasureEstimateColumns(visible, rows, measure: _estimateWidthMeasure)", recalc);
        Assert.Contains("measure ??= new GridDisplayWidthMeasure(EstimateGrid);", code);
        var shapes = Source("GridDisplayWidthMeasure.cs");
        Assert.Contains("MaxCachedTextLength = 256", shapes);
        Assert.Contains("_texts.Count < 4096 && text.Length <= MaxCachedTextLength", shapes);
        Assert.Contains("_headerWords.Count < 256 && word.Length <= MaxCachedTextLength", shapes);
        Assert.Contains("Math.Ceiling(shaped + inset)", shapes);
        Assert.Contains("Math.Ceiling(Text(text) + 12 + extra)", shapes);
    }
}
