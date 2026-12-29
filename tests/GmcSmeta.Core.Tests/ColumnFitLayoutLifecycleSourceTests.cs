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
        Assert.Contains("if (!TotalsSnapshotReady) { e.Cancel = !(RecoverOwnerChange() || RecoverTerminal()); return; }", code);
        Assert.Contains("origin is { Standalone: true } &&", code);
        Assert.Contains("!TotalsEditorSnapshotCurrent(origin) && RecoverRetired(", code);
        Assert.Contains("origin is not null && editor is not null && CompleteIdleTotalsArticleLane(origin)", code);
        Assert.Contains("TryReadTotalsInput(editor.Text, SqlTotalsArticlePolicy.Column(origin.Article), out _, out _)", code);
        Assert.Contains("!ResolveRetiredTotalsEditor(origin, editor.Text, reason)", code);
        var queue = Source("EstimateView.CostTotals.Queue.cs");
        var recovery = queue[queue.IndexOf("private bool ResolveRetiredTotalsEditor(", StringComparison.Ordinal)..
            queue.IndexOf("private bool CompleteIdleTotalsArticleLane(", StringComparison.Ordinal)];
        Assert.Contains("!TotalsEditorRecoveryOwner(edit) || edit.OpenInput is null", recovery);
        Assert.Contains("_cellRecovery.RecordFailure(_cellRecovery.BeginContract(_contractId, field, raw", recovery);
        Assert.Contains("edit.RecoveredInput = raw;", recovery);
        Assert.DoesNotContain("SubmitScopedEstimateAsync", recovery);
        Assert.DoesNotContain("ExecutePrepared", recovery);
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
        Assert.Contains("var fitted = Calculate(inputs, viewport, dpi, _priorityKey());", summary);
        Assert.Contains("Preferred = Math.Round(c.Preferred * dpi)", summary);
        Assert.Contains("Minimum = Math.Ceiling(c.Minimum * dpi)", summary);
        Assert.Contains("EstimateColumnLayout.Fit(pixels, Math.Max(0, Math.Floor(viewport * dpi) - 1), priorityKey: priorityKey)", summary);
        Assert.Contains("UserPreferred: preferred.HasValue", summary);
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
        Assert.Contains("new SummaryColumnFit(grid, SummaryPreferred, OwnsSummaryFit, SummaryWidthPriority)", menu);
        Assert.Contains("_prefs.Widths.TryGetValue(entry.Id, out var width)", menu);
        Assert.Contains("double.IsFinite(width) && width is >= 36 and <= 2000 ? width : null", menu);
        Assert.Contains("e.Id == _prefs.SummaryWidthPriority && e.Column.Visibility == Visibility.Visible", menu);
        Assert.DoesNotContain("OwnsLegacyFit", menu);
        Assert.Contains("DocumentPreferred, OwnsDocumentFit", menu);
        var fit = Source("SummaryColumnFit.cs");
        Assert.Contains("var preferred = _preferred(c);", fit);
        Assert.Contains("preferred ?? DefaultPreferred(key)", fit);
        Assert.Contains("UserPreferred: preferred.HasValue", fit);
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
        var queued = schedule[schedule.IndexOf("_grid.Dispatcher.BeginInvoke(", StringComparison.Ordinal)..];
        var recheck = queued.IndexOf("if (NeedsFit())", StringComparison.Ordinal);
        var apply = queued.IndexOf("_apply();", StringComparison.Ordinal);
        Assert.True(recheck >= 0 && apply > recheck);
        Assert.Contains("_queued = false;", queued[..recheck]);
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
        var queued = schedule[schedule.IndexOf("_grid.Dispatcher.BeginInvoke(", StringComparison.Ordinal)..];
        var recheck = queued.IndexOf("if (NeedsFit())", StringComparison.Ordinal);
        var apply = queued.IndexOf("_apply();", StringComparison.Ordinal);
        Assert.True(recheck >= 0 && apply > recheck);
        Assert.Contains("_queued = false;", queued[..recheck]);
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
            // Scrollbar width can change without grid SizeChanged. Row scrolling
            // is still prohibited from requesting a fit or invalidating measurements.
            var scroll = lifecycle[lifecycle.IndexOf("grid.AddHandler(ScrollViewer.ScrollChangedEvent", StringComparison.Ordinal)..
                lifecycle.IndexOf("grid.Columns.CollectionChanged", StringComparison.Ordinal)];
            Assert.Contains("if (Math.Abs(e.ViewportWidthChange) > .1 && ReferenceEquals(e.OriginalSource, Viewer()))", scroll);
            Assert.Single(scroll.Split("Request();", StringSplitOptions.None).Skip(1));
            Assert.DoesNotContain("VerticalChange", scroll);
            Assert.DoesNotContain("HorizontalChange", scroll);
            Assert.DoesNotContain("InvalidateMeasurements", scroll);
            Assert.Contains("if (OwnsSummaryFit()) InvalidateSummaryFit();", Source("TableColumnMenu.cs"));
        }
        else
        {
            var handler = lifecycle.Split("CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>")[1]
                .Split("grid.CellEditEnding +=")[0];
            Assert.Contains("retainViewportFrame?.Invoke()==true", handler);
            Assert.Contains("e.Action == NotifyCollectionChangedAction.Add", handler);
            Assert.Contains("e.NewStartingIndex + added.Count == grid.Items.Count) return;", handler);
            Assert.Contains(invalidate + ";", handler);
            Assert.Contains("if (retainViewportFrame?.Invoke()!=true) Invalidate();", lifecycle);
            Assert.Contains("retainViewportFrame: () => key == \"estimate-materials\"", Source("TableColumnMenu.cs"));
        }
        // The shared dirty-row scheduler samples the final Cancel flag after
        // all native edit handlers, instead of invalidating the entire frame.
        var dirty = Source("GridColumnFitSchedule.cs");
        Assert.Contains("e.EditAction!=DataGridEditAction.Commit", dirty);
        Assert.Contains("ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row),row)", dirty);
        Assert.Contains("_commits.Add((row,e,", dirty);
        Assert.Contains("foreach(var (row,e,fullFit) in _commits)", dirty);
        Assert.Contains("if(!e.Cancel)", dirty);
        Assert.Contains("else _rows.Add(row);", dirty);
        Assert.Contains("_grid.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Run))", dirty);
        Assert.Contains("if(batch.Length!=0)await _measure(batch);", dirty);
        Assert.Contains(file == "SummaryColumnFit.cs" ? "GrowDirtyMinimums" : "MeasureDirtyRows", code);
        Assert.Contains("new GridColumnEditWidths(grid,", code);
        Assert.Contains("WeakReference<object>", code);
        Assert.Contains("DispatcherPriority.Loaded", lifecycle);
    }
}
