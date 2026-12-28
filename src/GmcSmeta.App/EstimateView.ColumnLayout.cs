using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _estimateFitQueued;
    private bool _estimateHeaderResizeActive;
    private long _estimateColumnLayoutVisit;
    private bool _applyingEstimateOrder;
    private Dictionary<DataGridColumn, double>? _estimateResizeStart;
    private WeakReference<object>? _estimateMeasuredSource;
    private WeakReference<object>? _estimateMeasuredRows;
    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Dpi, double Pixels) _estimateMeasuredFont;
    private (DataGridColumn Column, string Header)[] _estimateMeasuredColumns = [];
    private Dictionary<DataGridColumn, double>? _estimateMinimums;
    private GridDisplayWidthMeasure? _estimateWidthMeasure;
    private readonly HashSet<EditableEstimateRow> _estimateWidthDirtyRows = new();
    private object? _estimateWidthDirtySource, _estimateWidthDirtyModels;
    private bool _estimateWidthDirtyQueued, _estimateFitAfterEdit;
    // Existing direct invalidators (new rows, stages, delete and manual reset)
    // discard both the fitted minima and the bounded exact-string shapes.
    // Ordinary edits only grow the minima for affected displayed rows under
    // the same font/source. True layout changes still discard the cache.
    private Dictionary<DataGridColumn, double>? _estimateMeasuredMinimums
    {
        get => _estimateMinimums;
        set
        {
            _estimateMinimums = value;
            if (value is null) _estimateWidthMeasure = null;
        }
    }
    private long _estimateMeasuredStageVersion;

    private void InitializeEstimateColumnLayout()
    {
        // Keep the first measured frame through ordinary scrolling/recycling.
        // Width changes here would make WPF remeasure the rows it just realized.
        EstimateGrid.LoadingRow += (_, _) =>
        {
            // Manual mode deliberately has no measured minima. Recycling a row
            // changes no input to its width calculation (unlike a viewport resize).
            if (_uiSettings.ColumnWidths.Count == 0 && _estimateMeasuredMinimums is null) RequestEstimateColumnFit();
        };
        CollectionChangedEventManager.AddHandler(EstimateGrid.Items, (_, e) =>
        {
            // Opening viewport hydration only appends more rows to the same source.
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex > 0 &&
                e.NewItems is { } added && e.NewStartingIndex + added.Count == EstimateGrid.Items.Count) return;
            InvalidateEstimateMeasurements();
        });
        EstimateGrid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction != DataGridEditAction.Commit || e.Cancel || e.Row.Item is not EditableEstimateRow row) return;
            if (row.IsGroup || row.IsTypeHeader || row.IsAreaSummary || row.IsVirtual || _inlineStageColumns.Contains(e.Column))
                InvalidateEstimateMeasurementsAfterCellCommit();
            else QueueEstimateWidthCheck(row);
        };
        EstimateGrid.SizeChanged += (_, e) => { if (e.WidthChanged) RequestEstimateColumnFit(); };
        EstimateGrid.IsVisibleChanged += (_, _) => RequestEstimateColumnFit();
        EstimateGrid.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(EstimateGridViewportChanged), true);
        EstimateGrid.AddHandler(Thumb.DragStartedEvent,
            new DragStartedEventHandler(EstimateHeaderDragStarted), true);
        EstimateGrid.AddHandler(Thumb.DragCompletedEvent,
            new DragCompletedEventHandler(EstimateHeaderDragCompleted), true);
        EstimateGrid.PreviewMouseLeftButtonDown += EstimateHeaderDoubleClick;
        EstimateGrid.ColumnReordered += (_, _) =>
        {
            if (_applyingEstimateOrder) return;
            // DisplayIndex is visual only: keep the stage list in snapshot/binding order.
            var order = EstimateGrid.Columns.OrderBy(c => c.DisplayIndex)
                .Select(ColumnPreferenceKey).ToList();
            if (_inlineStageColumns.Count > 0)
                _uiSettings.StageColumnOrders[_contractId] = order;
            else
                _uiSettings.ColumnOrder = order;
            SaveEstimateUiSettings();
        };
        EstimateGrid.Loaded += (_, _) => RequestEstimateColumnFit();
        EstimateGrid.LayoutUpdated += (_, _) =>
        {
            using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, "kp_viewport_layout_updated");
            if (!_uiSettingsReady || _uiSettings.ColumnWidths.Count > 0 ||
                !EstimateGrid.IsLoaded || !EstimateGrid.IsVisible || _estimateHeaderResizeActive ||
                _estimateFitQueued) return;
            if ((_estimateFitAfterEdit || !EstimateMeasurementsCurrent()) && !HasActiveEstimateEdit()) RequestEstimateColumnFit();
        };
        EstimateGrid.Unloaded += (_, _) =>
        {
            ++_estimateColumnLayoutVisit;
            _estimateHeaderResizeActive = false;
            _estimateResizeStart = null;
            _estimateWidthMeasure = null;
            _estimateWidthDirtyRows.Clear();
            _estimateWidthDirtySource = _estimateWidthDirtyModels = null;
            _estimateFitAfterEdit = false;
        };
        RequestEstimateColumnFit();
    }

    private void EstimateGridViewportChanged(object sender, ScrollChangedEventArgs e)
    {
        // Ignore nested TextBox scroll viewers.
        if (e.OriginalSource is not ScrollViewer scroll ||
            !ReferenceEquals(scroll, EstimateScrollViewer())) return;
        using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, "kp_viewport_scroll_changed");
        if (Math.Abs(e.ViewportWidthChange) > 0.1) RequestEstimateColumnFit();
        if (e.VerticalChange != 0 || e.HorizontalChange != 0 ||
            e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
        {
            RefreshDragMarkerAfterScroll();
            RefreshEstimateFormulaHighlightsAfterScroll();
        }
    }

    private ScrollViewer? EstimateScrollViewer() => GridViewportOffsets.FindScrollViewer(EstimateGrid);

    private void InvalidateEstimateMeasurements()
    {
        _estimateMeasuredMinimums = null;
        RequestEstimateColumnFit();
    }

    private void InvalidateEstimateMeasurementsAfterCellCommit()
    {
        // Unlike a new/reset projection, the same font and exact row source
        // may reuse raw text widths. Do not retain obsolete fitted minima.
        _estimateMinimums = null;
        RequestEstimateColumnFit(DispatcherPriority.Background);
    }

    // The Materials grid does not refit its entire viewport on every edit.
    // KP retains its fitted widths too, and only grows a minimum when an
    // affected visible value really needs extra room. This runs below Input.
    private void QueueEstimateWidthCheck(EditableEstimateRow row)
    {
        if (!_uiSettingsReady || _uiSettings.ColumnWidths.Count > 0 || !EstimateGrid.IsVisible) return;
        if (!ReferenceEquals(_estimateWidthDirtySource, EstimateGrid.ItemsSource) ||
            !ReferenceEquals(_estimateWidthDirtyModels, _rows))
        {
            _estimateWidthDirtyRows.Clear();
            _estimateWidthDirtySource = EstimateGrid.ItemsSource;
            _estimateWidthDirtyModels = _rows;
        }
        _estimateWidthDirtyRows.Add(row);
        if (_estimateWidthDirtyQueued) return;
        _estimateWidthDirtyQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _estimateWidthDirtyQueued = false;
            var dirty = _estimateWidthDirtyRows.ToArray();
            _estimateWidthDirtyRows.Clear();
            if (_detached || _uiSettings.ColumnWidths.Count > 0 || !EstimateGrid.IsVisible ||
                !ReferenceEquals(_estimateWidthDirtySource, EstimateGrid.ItemsSource) ||
                !ReferenceEquals(_estimateWidthDirtyModels, _rows)) return;
            if (!EstimateMeasurementsCurrent() || _estimateWidthMeasure is not {} measure ||
                _estimateMeasuredMinimums is not {} minima)
            {
                RequestEstimateColumnFit();
                return;
            }
            var index = CurrentMoneyRowIndex;
            var mounted = dirty.Where(r => index is null ? _rows.Contains(r) :
                (r.IsSystem ? ReferenceEquals(index.FindSection(r.Source.SystemId), r) :
                    ReferenceEquals(index.MountedPosition(r.Id), r) || _rows.Contains(r))).ToArray();
            if (mounted.Length == 0) return;
            var visible = _defaultEstimateColumns.Concat(_inlineStageColumns)
                .Where(c => c.Visibility == Visibility.Visible).ToArray();
            var widths = MeasureEstimateColumns(visible, mounted, measure: measure, timingPhase: "kp_viewport_measure_dirty_rows");
            foreach (var (column, width) in widths)
            {
                if (!minima.TryGetValue(column, out var previous) || width <= previous) continue;
                minima[column] = width;
                if (width > column.ActualWidth + .1) _estimateFitAfterEdit = true;
            }
            if (_estimateFitAfterEdit && !HasActiveEstimateEdit()) RequestEstimateColumnFit();
        }), DispatcherPriority.Background);
    }

    private void RequestEstimateColumnFit(DispatcherPriority priority = DispatcherPriority.Loaded)
    {
        if (!_uiSettingsReady || EstimateGrid is null || !EstimateGrid.IsVisible ||
            _estimateFitQueued || _estimateHeaderResizeActive) return;
        _estimateFitQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _estimateFitQueued = false;
            if (EstimateGrid.IsLoaded && EstimateGrid.IsVisible && !_estimateHeaderResizeActive)
                FitEstimateColumns();
        }), priority);
    }

    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Dpi, double Pixels) EstimateMeasurementFont()
    {
        var dpi = VisualTreeHelper.GetDpi(EstimateGrid);
        return (EstimateGrid.FontFamily, EstimateGrid.FontSize, EstimateGrid.FontStyle,
            EstimateGrid.FontStretch, dpi.DpiScaleX, dpi.PixelsPerDip);
    }

    private static bool IsMeasuredIdentity(WeakReference<object>? reference, object? value) =>
        value is null ? reference is null : reference is not null &&
        reference.TryGetTarget(out var target) && ReferenceEquals(target, value);

    private bool EstimateMeasurementsCurrent() => _estimateMeasuredMinimums is not null && EstimateMeasurementIdentityCurrent();

    private bool EstimateMeasurementIdentityCurrent()
    {
        using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, "kp_viewport_width_identity");
        if (!IsMeasuredIdentity(_estimateMeasuredSource, EstimateGrid.ItemsSource) ||
            !IsMeasuredIdentity(_estimateMeasuredRows, _rows) ||
            !_estimateMeasuredFont.Equals(EstimateMeasurementFont()) ||
            _estimateMeasuredStageVersion != _inlineStagesVersion) return false;
        int index = 0;
        foreach (var column in _defaultEstimateColumns.Concat(_inlineStageColumns))
        {
            if (column.Visibility != Visibility.Visible) continue;
            if (index >= _estimateMeasuredColumns.Length ||
                !ReferenceEquals(_estimateMeasuredColumns[index].Column, column) ||
                _estimateMeasuredColumns[index].Header != (column.Header?.ToString() ?? "")) return false;
            index++;
        }
        return index == _estimateMeasuredColumns.Length;
    }

    private IReadOnlyDictionary<DataGridColumn, double>? EstimateMeasuredMinimums()
    {
        if (EstimateMeasurementsCurrent()) return _estimateMeasuredMinimums!;
        using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, "kp_viewport_width_cache_miss");
        var visible = _defaultEstimateColumns.Concat(_inlineStageColumns)
            .Where(c => c.Visibility == Visibility.Visible).ToArray();
        var rows = GridViewportOffsets.VisibleItems(EstimateGrid).OfType<EditableEstimateRow>().ToArray();
        // Loaded may precede the first realized frame. Never cache just the
        // headers for a nonempty document, now that recycling no longer refits.
        if (rows.Length == 0 && EstimateGrid.Items.Count != 0) return null;
        // Prove the old identity before replacing its observed references.
        // Otherwise even a matching string may need a different glyph shape.
        if (_estimateWidthMeasure is not null && !EstimateMeasurementIdentityCurrent())
            _estimateWidthMeasure = null;
        _estimateMeasuredSource = EstimateGrid.ItemsSource is { } source ? new WeakReference<object>(source) : null;
        _estimateMeasuredRows = new WeakReference<object>(_rows);
        _estimateMeasuredFont = EstimateMeasurementFont();
        _estimateMeasuredStageVersion = _inlineStagesVersion;
        _estimateMeasuredColumns = visible.Select(c => (c, c.Header?.ToString() ?? "")).ToArray();
        _estimateWidthMeasure ??= new GridDisplayWidthMeasure(EstimateGrid, _estimateMeasuredFont.Pixels);
        return _estimateMeasuredMinimums = MeasureEstimateColumns(visible, rows, measure: _estimateWidthMeasure);
    }

    private Dictionary<DataGridColumn, double> MeasureEstimateColumns(DataGridColumn[] visible,
        IEnumerable<EditableEstimateRow> rows, string? basisHeader = null, GridDisplayWidthMeasure? measure = null,
        string timingPhase = "kp_viewport_measure_columns")
    {
        using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, timingPhase);
        // Opening/other one-off measurement retains its independent pass.
        measure ??= new GridDisplayWidthMeasure(EstimateGrid);
        var widths = visible.ToDictionary(c => c, c => measure.Header(
            c == BasisColumn && basisHeader != null ? basisHeader : c.Header?.ToString() ?? ""));
        // Name/notes and normative references can be arbitrary prose. Keep
        // their existing wrap/ellipsis and flex policy, not full-text widths.
        var numeric = visible.Where(c => c.SortMemberPath is "number" or "unit" or "qty" or
            "price" or "sum" or "purchase" or "work" or "workTotal" or "areaUnit" or "areaTotal").ToArray();
        var stageColumns = _inlineStageColumns.Select((column, index) => (column, index))
            .Where(x => x.column.Visibility == Visibility.Visible).ToArray();
        foreach (var row in rows)
        {
            foreach (var (column, index) in stageColumns)
                if (index < row.StageDisplay.Count)
                    widths[column] = Math.Max(widths[column], measure.Cell(row.StageDisplay[index]));
            foreach (var column in numeric)
            {
                string value;
                try
                {
                    value = column.SortMemberPath switch
                    {
                    "number" => row.DisplayNum, "unit" => row.Unit, "qty" => row.PreviewQtyText,
                    "price" => row.PreviewPriceText, "sum" => row.DisplayAmountText,
                    "purchase" => row.PreviewPurchaseText, "work" => row.PreviewWorkText,
                    "workTotal" => row.DisplayWorkAmountText, "areaUnit" => row.AreaUnitDisplay,
                        "areaTotal" => row.AreaTotalDisplay, _ => ""
                    };
                }
                catch (OverflowException)
                {
                    // A pending optimistic numeric product can exceed
                    // decimal before server validation. Layout must not
                    // turn a bad input into an application crash.
                    continue;
                }
                widths[column] = Math.Max(widths[column], measure.Cell(value,
                    column == NumberColumn && row.IsExpandable ? 22 : 0));
            }
        }
        return widths;
    }

    private void FitEstimateColumns()
    {
        using var timing = GridEditInteraction.MeasureInputPhase(EstimateGrid, "kp_viewport_fit_columns");
        var scroll = EstimateScrollViewer();
        // WPF's horizontal viewport is measured in DIPs for the DataGrid.
        // Keep 2 DIP for rounding/grid chrome, as in Python common.setup_columns.
        var viewport = scroll?.ViewportWidth ?? 0;
        // A very narrow viewport still uses the readable minima rather than
        // keeping a stale wide layout from before the sidebar was opened.
        if (!double.IsFinite(viewport) || viewport <= 0) return;
        var visible = _defaultEstimateColumns.Where(c => c.Visibility == Visibility.Visible).ToList();
        if (visible.Count == 0) return;

        var widths = _uiSettings.ColumnWidths;
        var manual = widths.Count > 0;
        // Never change a live editor's geometry. The normal readback and the
        // next layout pass will request a fit after it has closed.
        if (HasActiveEstimateEdit()) return;
        var measured = manual ? null : EstimateMeasuredMinimums();
        if (!manual && measured is null) return;
        _estimateFitAfterEdit = false;
        if (!manual)
            foreach (var column in _inlineStageColumns.Where(c => c.Visibility == Visibility.Visible &&
                !_inlineStageManualWidths.ContainsKey(_inlineStageIds[c])))
            {
                var width = Math.Clamp(Math.Max(_inlineStageDefaultWidths[column], measured![column]),
                    column.MinWidth, Math.Max(column.MinWidth, column.MaxWidth));
                if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .1)
                    column.Width = new DataGridLength(width);
            }
        var available = viewport - 2 - _inlineStageColumns.Where(c => c.Visibility == Visibility.Visible)
            .Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth);
        var fitted = FitEstimateColumnWidths(visible, available, measured);
        foreach (var column in visible)
        {
            var width = fitted[ColumnPreferenceKey(column)];
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > 0.1)
                column.Width = new DataGridLength(width);
        }
    }

    private IReadOnlyDictionary<string, double> FitEstimateColumnWidths(IEnumerable<DataGridColumn> visible,
        double available, IReadOnlyDictionary<DataGridColumn, double>? measured)
    {
        var widths = _uiSettings.ColumnWidths;
        var manual = widths.Count > 0;
        var inputs = visible.Select(column =>
        {
            var key = ColumnPreferenceKey(column);
            var fallback = _defaultEstimateWidths[column].Value;
            var preferred = widths.TryGetValue(key, out var stored) ? stored : fallback;
            var role = column == NameColumn ? EstimateColumnLayout.Role.Name :
                column == NoteColumn ? EstimateColumnLayout.Role.Note : EstimateColumnLayout.Role.Fixed;
            var minimum = role == EstimateColumnLayout.Role.Name ? 190 :
                role == EstimateColumnLayout.Role.Note ? 36 : Math.Floor(fallback * 0.75);
            minimum = manual ? Math.Max(36, column.MinWidth) :
                Math.Max(Math.Max(36, column.MinWidth), Math.Max(minimum, measured![column]));
            return new EstimateColumnLayout.Column(key, preferred, minimum, role);
        }).ToList();
        return EstimateColumnLayout.Fit(inputs, available, manual);
    }

    private void ApplyEstimateOrder(IEnumerable<string> preferred)
    {
        var defaults = _defaultEstimateColumns
            .Select((column, index) => (Column: column, Index: _defaultDisplayIndexes[index]))
            .OrderBy(x => x.Index).Select(x => x.Column).Concat(_inlineStageColumns).ToArray();
        var byId = defaults.ToDictionary(ColumnPreferenceKey, StringComparer.Ordinal);
        var fixedIds = defaults.Where(c => !c.CanUserReorder)
            .Select(ColumnPreferenceKey).ToHashSet(StringComparer.Ordinal);
        var ordered = ColumnOrderPolicy.Normalize(defaults.Select(ColumnPreferenceKey).ToArray(), preferred, fixedIds);
        _applyingEstimateOrder = true;
        try
        {
            // Apply one permutation across base and stage columns; never reorder
            // the underlying collection that supplies StageDisplay[i].
            for (int i = 0; i < ordered.Length; i++)
                if (byId[ordered[i]].DisplayIndex != i) byId[ordered[i]].DisplayIndex = i;
        }
        finally { _applyingEstimateOrder = false; }
    }

    private void RestoreEstimateOrder() =>
        ApplyEstimateOrder(_inlineStageColumns.Count > 0 &&
            _uiSettings.StageColumnOrders.TryGetValue(_contractId, out var stageOrder)
            ? stageOrder : _uiSettings.ColumnOrder);

    private void ResetEstimateOrder()
    {
        if (_inlineStageColumns.Count > 0)
            _uiSettings.StageColumnOrders[_contractId] = new();
        else
            _uiSettings.ColumnOrder = new();
        RestoreEstimateOrder();
    }

    // Stable stage identity survives renames, duplicate titles and snapshot rebuilds.
    // Zero is reserved for the computed remainder.
    private string ColumnPreferenceKey(DataGridColumn column) =>
        _inlineStageIds.TryGetValue(column, out var id)
            ? "stage:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : column == BasisColumn ? "Обоснование" : column.Header?.ToString() ?? "";

    private bool IsEstimateHeaderThumb(object? source) =>
        source is DependencyObject hit && VisualAncestor<Thumb>(hit) is not null &&
        VisualAncestor<DataGridColumnHeader>(hit) is not null;

    private Dictionary<DataGridColumn, double> SnapshotEstimateWidths() =>
        _defaultEstimateColumns.Concat(_inlineStageColumns).Where(c => c.Visibility == Visibility.Visible)
            .ToDictionary(c => c, c => c.ActualWidth);

    private void EstimateHeaderDragStarted(object sender, DragStartedEventArgs e)
    {
        if (!IsEstimateHeaderThumb(e.OriginalSource)) return;
        _estimateHeaderResizeActive = true;
        _estimateResizeStart = SnapshotEstimateWidths();
    }

    private void EstimateHeaderDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_estimateHeaderResizeActive) return;
        var before = _estimateResizeStart;
        _estimateResizeStart = null;
        // Wait for the header to finish applying the final drag width.
        CompleteEstimateHeaderResize(e.Canceled ? null : before);
    }

    private void EstimateHeaderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || !IsEstimateHeaderThumb(e.OriginalSource)) return;
        // WPF may set Width=Auto after a divider double click. Capture measured
        // width after layout, then return it to the same fitting policy.
        _estimateHeaderResizeActive = true;
        CompleteEstimateHeaderResize(SnapshotEstimateWidths());
    }

    private void CompleteEstimateHeaderResize(Dictionary<DataGridColumn, double>? before)
    {
        var visit = _estimateColumnLayoutVisit;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // Neither save nor end a newer visit's resize after this grid was reattached.
            if (visit != _estimateColumnLayoutVisit) return;
            try
            {
                if (before is not null && EstimateGrid.IsLoaded)
                {
                    var current = SnapshotEstimateWidths();
                    bool Changed(KeyValuePair<DataGridColumn, double> pair) =>
                        before.TryGetValue(pair.Key, out var previous) && double.IsFinite(pair.Value) &&
                        Math.Abs(pair.Value - previous) > 0.5;
                    foreach (var pair in current.Where(Changed))
                        if (_inlineStageIds.TryGetValue(pair.Key, out var id))
                        {
                            _inlineStageManualWidths[id] = pair.Value;
                            TableColumnMenu.ApplySavedWidth(pair.Key, pair.Value);
                        }
                    if (current.Any(pair => _defaultEstimateWidths.ContainsKey(pair.Key) && Changed(pair)))
                    {
                        // Freeze the visible layout, not just the dragged column:
                        // the next fit must not redistribute space to its neighbours.
                        foreach (var (column, actual) in current)
                            if (_defaultEstimateWidths.ContainsKey(column) && double.IsFinite(actual) && actual >= 36)
                                _uiSettings.ColumnWidths[ColumnPreferenceKey(column)] = Math.Clamp(actual, 36, 1600);
                        SaveEstimateUiSettings();
                    }
                }
            }
            finally
            {
                _estimateHeaderResizeActive = false;
                RequestEstimateColumnFit();
            }
        }), DispatcherPriority.Loaded);
    }
}
