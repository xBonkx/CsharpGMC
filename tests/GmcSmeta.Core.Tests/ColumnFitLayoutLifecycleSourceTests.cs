namespace GmcSmeta.Core.Tests;

public sealed class ColumnFitLayoutLifecycleSourceTests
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
    public void HeaderReuseKeepsOriginWidthsFontAndDpiInItsIdentity()
    {
        var code = Source("SummaryHeaderBands.cs");
        Assert.Contains("_lastOrigin == origin", code);
        Assert.Contains("ColumnsMatch(visible, _lastColumns)", code);
        Assert.Contains("visible.Clear();", code);
        Assert.Contains("visible.Sort(static (left, right)", code);
        Assert.Contains("ColumnGeometry(visible[i]) != previous[i]", code);
        Assert.True(code.IndexOf("ColumnsMatch(visible, _lastColumns)", StringComparison.Ordinal) <
                    code.IndexOf("new SummaryHeaderLayout.Column[visible.Count]", StringComparison.Ordinal));
        Assert.Contains("SetGeometry(viewport, _runs);", code);
        Assert.Contains("_dpi == dpi && Equals(_renderFamily, family)", code);
        Assert.Contains("_lastColumns = [];", code);
        Assert.Contains("pen.Freeze();", code);
        Assert.Contains("GlyphPens[run.Group]", code);
        Assert.DoesNotContain("new Pen(design.Icon", code);
    }

    [Fact]
    public void HiddenTotalsDoNotPollOnUnrelatedLayoutAndVisibleGuardIsPreserved()
    {
        var code = Source("EstimateView.CostTotals.cs");
        Assert.Contains("if (view.TotalsGrid.IsVisible) SyncTotalsEditAvailability();", code);
        var visibilityHandler = code.Split("view.TotalsGrid.IsVisibleChanged += (_, _) =>")[1].Split("};")[0];
        Assert.Contains("SyncTotalsEditAvailability();", visibilityHandler);
        Assert.Contains("var ready = TotalsSnapshotReady;", code);
        Assert.Contains("grid.Tag is not bool current || current != ready", code);
        Assert.Contains("grid.Tag = ready;", code);
        Assert.Contains("if (!TotalsSnapshotReady || e.Row.Item is not TotalsRow row)", code);
        Assert.Contains("if (!TotalsSnapshotReady) { e.Cancel = true; return; }", code);
    }

    [Fact]
    public void DocumentFitDoesNotResolveClrDescriptorsForDataRowView()
    {
        var code = Source("DocumentColumnFit.cs");
        Assert.Contains("if (item is not DataRowView)", code);
        Assert.Contains("var tableOrdinals = new Dictionary<DataTable, int[]>();", code);
        Assert.Contains("table.Columns.Contains(c.Path) ? table.Columns[c.Path]!.Ordinal : -1", code);
        Assert.Contains("if (ordinals is null || ordinals[i] < 0) continue;", code);
        Assert.Contains("value = row[ordinals[i]];", code);
        Assert.Contains("else if (properties?[i] is { } property)", code);
    }

    [Fact]
    public void SummarySharesBoundedMeasurementWithoutChangingItsInsetsOrDpi()
    {
        var summary = Source("SummaryColumnFit.cs");
        var measure = Source("GridDisplayWidthMeasure.cs");
        Assert.Contains("new GridDisplayWidthMeasure(grid, dpi)", summary);
        Assert.Contains("HeaderText(column).Split('\\n')", summary);
        Assert.Contains("Math.Ceiling(_measure.Text(line.TrimEnd('\\r')) + 10)", summary);
        Assert.Contains("Math.Ceiling(_measure.Text(value) + 14)", summary);
        Assert.DoesNotContain("new FormattedText", summary);
        Assert.Contains("var minimums = await ReadMinimumsInSlicesAsync(_grid, input.PixelsPerDip, Current, visible);", summary);
        Assert.Contains("var fitted = Calculate(inputs, viewport, dpi);", summary);
        Assert.DoesNotContain("manual: true", summary);
        Assert.Contains("pixelsPerDip ?? VisualTreeHelper.GetDpi(grid).PixelsPerDip", measure);
        Assert.Contains("_headerWords.Count < 256", measure);
        Assert.Contains("_texts.Count < 4096", measure);
        Assert.Contains("Math.Ceiling(shaped + inset)", measure);
    }

    [Fact]
    public void DocumentFitSkipsCurrentMeasurementsAndEmptyColumnScans()
    {
        var code = Source("DocumentColumnFit.cs");
        var schedule = Source("GridColumnFitSchedule.cs");
        Assert.Contains("grid.LayoutUpdated += (_, _) => Request();", schedule);
        Assert.Contains("if (!NeedsFit()) return;", schedule);
        Assert.Contains("new GridColumnFitSchedule(grid, active, Current,", code);
        Assert.Contains("if (inputs.Length == 0) return widths;", code);
        Assert.Contains("GridViewportOffsets.VisibleItems(grid)", code);
    }

    [Fact]
    public void ReusedGridHasOnlyOneActiveFitterForItsCurrentProfile()
    {
        var menu = Source("TableColumnMenu.cs");
        Assert.Contains("OwnsSummaryFit() => _initialized && key == \"estimate-summary\"", menu);
        Assert.Contains("OwnsDocumentFit() => _initialized && key != \"estimate-summary\"", menu);
        Assert.Contains("SummaryColumnFit.DefaultPreferred(c.SortMemberPath)", menu);
        Assert.Contains("() => OwnsSummaryFit() && _prefs.Widths.Count == 0", menu);
        Assert.DoesNotContain("OwnsLegacyFit", menu);
        Assert.Contains("DocumentPreferred, OwnsDocumentFit", menu);
        var fit = Source("SummaryColumnFit.cs");
        Assert.Contains("private bool FitOwnerActive() => _active() && !Suspended && _grid.IsLoaded && _grid.IsVisible;", fit);
        Assert.Contains("private bool CanFit() => FitOwnerActive() && !GridEditInteraction.HasLayoutBlockingEdit(_grid);", fit);
        Assert.Contains("if (!CanFit()) { _requestAfterEdit = true; return; }", fit);
        Assert.Contains("if (_requestAfterEdit) return;", fit);
        Assert.Contains("if (retry || _requestDuringFit || (FitOwnerActive() && !CanFit())) Request();", fit);
        Assert.Contains("if (CanFit()) Apply(_minimums!);", fit);
    }

    [Fact]
    public void SharedLayoutGuardProtectsARealizedEditorBeforeQueuedAndSlicedWidthChanges()
    {
        var editor = Source("GridEditInteraction.cs");
        Assert.Contains("HasPendingEdit(grid) || EditingCellContent(grid) is not null", editor);
        var schedule = Source("GridColumnFitSchedule.cs");
        Assert.Contains("NeedsFit() => Ready() && !_current() && !GridEditInteraction.HasLayoutBlockingEdit(_grid)", schedule);
        Assert.Contains("if (!NeedsFit()) return;", schedule);
        Assert.Contains("if (NeedsFit()) _apply();", schedule);
        var summary = Source("SummaryColumnFit.cs");
        Assert.Contains("CanFit() => FitOwnerActive() && !GridEditInteraction.HasLayoutBlockingEdit(_grid)", summary);
        Assert.Contains("bool Current() => CanFit() && version == _measurementVersion", summary);
        Assert.Contains("if (CanFit()) Apply(_minimums!);", summary);
        Assert.Contains("grid.IsEnabled && !GridEditInteraction.HasLayoutBlockingEdit(grid)", Source("TableColumnMenu.cs"));
    }

    [Theory]
    [InlineData("DocumentColumnFit.cs")]
    public void InactiveFitterCannotRunQueuedMeasurement(string file)
    {
        var code = Source(file);
        var schedule = Source("GridColumnFitSchedule.cs");
        Assert.Contains("new GridColumnFitSchedule(grid, active, Current,", code);
        Assert.Contains("Ready() => _active() && !Suspended && !_queued", schedule);
        Assert.Contains("_queued = false;", schedule);
        Assert.Contains("_active = active ?? (() => true);", schedule);
        Assert.Contains("if (NeedsFit()) _apply();", schedule);
        Assert.Contains("!GridEditInteraction.HasPendingEdit(_grid)", schedule);
    }

    [Theory]
    [InlineData("SummaryColumnFit.cs", "InvalidateMeasurements()")]
    [InlineData("DocumentColumnFit.cs", "Invalidate()")]
    public void ChangedCollectionOrCommittedEditInvalidatesWidths(string file, string invalidate)
    {
        var code = Source(file);
        var lifecycle = file == "DocumentColumnFit.cs" ? Source("GridColumnFitSchedule.cs") : code;
        if (file == "SummaryColumnFit.cs")
        {
            var handler = lifecycle.Split("CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>")[1]
                .Split("grid.CellEditEnding +=")[0];
            Assert.Contains("e.Action == NotifyCollectionChangedAction.Add", handler);
            Assert.Contains("e.NewStartingIndex + added.Count == grid.Items.Count) return;", handler);
            Assert.Contains("InvalidateMeasurements();", handler);
            Assert.Contains("grid.LoadingRow += (_, _) => { if (_minimums is null) Request(); };", lifecycle);
            Assert.DoesNotContain("ObserveVisibleRows(", lifecycle);
            Assert.DoesNotContain("ScrollChangedEvent", lifecycle);
            Assert.Contains("if (OwnsSummaryFit()) InvalidateSummaryFit();", Source("TableColumnMenu.cs"));
        }
        else Assert.Contains("CollectionChangedEventManager.AddHandler(grid.Items, (_, _) => " + invalidate + ")", lifecycle);
        Assert.Contains("if (e.EditAction == DataGridEditAction.Commit) " + invalidate, lifecycle);
        Assert.Contains("WeakReference<object>", code);
        Assert.Contains("DispatcherPriority.Loaded", lifecycle);
    }
}
