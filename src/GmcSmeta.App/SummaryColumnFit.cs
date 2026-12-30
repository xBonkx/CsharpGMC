using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Fits the embedded summary to its scroll viewport. Width preferences
/// never disable the fit; the most recently adjusted column gets priority.</summary>
internal sealed class SummaryColumnFit
{
    private readonly DataGrid _grid;
    private readonly Func<DataGridColumn, double?> _preferred;
    private readonly Func<string?> _priorityKey;
    private readonly Func<bool> _active;
    private readonly GridColumnEditWidths _dirty;
    private bool _dirtyMeasuring;
    private bool _queued, _running, _requestDuringFit, _requestAfterEdit;
    private long _measurementVersion;
    // Cache identity only: a hidden grid may replace its source without another fit.
    // Never keep a superseded collection (and all its rows) alive here.
    private WeakReference<object>? _measuredSource;
    private double _measuredFontSize, _measuredDpi, _measuredPixelsPerDip;
    private FontFamily? _measuredFamily;
    private FontStyle _measuredStyle;
    private FontStretch _measuredStretch;
    private (DataGridColumn Column, string Key, string Header)[] _measuredColumns = [];
    private Dictionary<DataGridColumn, double>? _minimums;
    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Dpi, double PixelsPerDip)? _observedMetrics;

    private bool _suspended;
    internal bool Suspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value) return;
            _suspended = value;
            ForgetMeasurements(); // a real column drag/profile action is a new size decision
        }
    }

    internal SummaryColumnFit(DataGrid grid, Func<DataGridColumn, double?> preferred,
        Func<bool>? active = null, Func<string?>? priorityKey = null)
    {
        _grid = grid;
        _preferred = preferred;
        _priorityKey = priorityKey ?? (() => null);
        _active = active ?? (() => true);
        _dirty=new GridColumnEditWidths(grid,()=>_active()&&!Suspended,GrowDirtyMinimums);
        grid.Loaded += (_, _) => Request();
        // The first realized frame may arrive after Loaded or after a source reset.
        // Recycling another page is not a request to change column geometry.
        grid.LoadingRow += (_, _) => { if (_minimums is null) Request(); };
        grid.Unloaded += (_, _) => { Suspended = false; ForgetMeasurements(); };
        grid.IsVisibleChanged += (_, _) =>
        {
            // A warm tab is still the same loaded grid and measured source.
            // Cancel an unfinished slice, but retain the completed first frame;
            // otherwise revealing a scrolled tab samples a different page and
            // moves its column boundaries despite unchanged data and viewport.
            if (!grid.IsVisible) ++_measurementVersion;
            Request();
        };
        grid.SizeChanged += (_, e) => { if (e.WidthChanged) Request(); };
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            // When the vertical scrollbar appears, the available width changes
            // without a SizeChanged on the DataGrid. Do not refit on row scroll.
            if (Math.Abs(e.ViewportWidthChange) > .1 && ReferenceEquals(e.OriginalSource, Viewer()))
                Request();
        }), true);
        grid.Columns.CollectionChanged += (_, _) => Request();
        // Tail hydration is the same source. Keep its first-frame widths.
        // Other structural edits/replacements must discard the previous measurements.
        CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex > 0 &&
                e.NewItems is { } added && e.NewStartingIndex + added.Count == grid.Items.Count) return;
            InvalidateMeasurements();
        });
        grid.CellEditEnding += (_, e) =>
        {
            if(e.EditAction==DataGridEditAction.Commit && !e.Cancel && (_dirtyMeasuring || _running && _minimums is null))
                ++_measurementVersion;
        };
        grid.LayoutUpdated += (_, _) => ObserveMetrics();
    }

    private void ForgetMeasurements()
    {
        ++_measurementVersion;
        _minimums = null;
        _dirty.Invalidate();
    }

    internal void InvalidateMeasurements()
    {
        ForgetMeasurements(); // actual data/price, edit, source or explicit profile change
        Request();
    }

    // Stable presentation changes fence incomplete measurements, but retain
    // exact current column minima. Only the touched visible rows and total
    // need rechecking through the same shared edit-width scheduler.
    internal void PrepareStablePatch()=>++_measurementVersion;

    internal void QueueRows(IEnumerable<EstimateView.SummaryRow> rows)
    {
        if(!_grid.IsVisible){InvalidateMeasurements();return;}
        var changed=new HashSet<EstimateView.SummaryRow>(rows,ReferenceEqualityComparer.Instance);
        _dirty.QueueRows(CaptureFrame(_grid).Where(changed.Contains).Cast<object>());
    }

    private async Task GrowDirtyMinimums(IReadOnlyList<object> changes)
    {
        if(!FitOwnerActive())return;
        var dpi=VisualTreeHelper.GetDpi(_grid);
        var input=CaptureInput(dpi.DpiScaleX,dpi.PixelsPerDip);
        if(!HasMinimums(input)){Request();return;}
        var minima=_minimums!;
        var version=_measurementVersion;
        var dirty=new HashSet<EstimateView.SummaryRow>(changes.OfType<EstimateView.SummaryRow>(),ReferenceEqualityComparer.Instance);
        if(_grid.Items.Count>0 && _grid.Items[_grid.Items.Count-1] is EstimateView.SummaryRow {IsTotalRow:true} total &&
            (!GridEditInteraction.HasLayoutBlockingEdit(_grid)||!ReferenceEquals(total,_grid.CurrentCell.Item)))dirty.Add(total);
        if(dirty.Count==0)return;
        bool Current()=>FitOwnerActive() && version==_measurementVersion && ReferenceEquals(minima,_minimums) && InputStillCurrent(input) &&
            (!GridEditInteraction.HasLayoutBlockingEdit(_grid)||!dirty.Any(r=>ReferenceEquals(r,_grid.CurrentCell.Item)));
        _dirtyMeasuring=true;
        Dictionary<DataGridColumn,double>? measured;
        try { measured=await ReadMinimumsInSlicesAsync(_grid,input.PixelsPerDip,Current,dirty.ToArray(),measureHeaders:false); }
        finally { _dirtyMeasuring=false; }
        if(measured is null || !Current())
        {
            if(ReferenceEquals(minima,_minimums)&&InputStillCurrent(input))_dirty.QueueRows(dirty.Cast<object>());
            else Request();
            return;
        }
        bool overflow=false;
        foreach(var (column,width) in measured)
        {
            if(!minima.TryGetValue(column,out var previous)||width<=previous)continue;
            minima[column]=width;
            if(column.Visibility==Visibility.Visible && width>column.ActualWidth+.01)overflow=true;
        }
        if(overflow)Request();
    }

    private void ObserveMetrics()
    {
        if (!FitOwnerActive() || _grid.ActualWidth <= 0 || _queued || _running) return;
        if (_requestAfterEdit)
        {
            Request();
            if (_requestAfterEdit) return;
        }
        var dpi = VisualTreeHelper.GetDpi(_grid);
        var metrics = (_grid.FontFamily, _grid.FontSize, _grid.FontStyle, _grid.FontStretch,
            dpi.DpiScaleX, dpi.PixelsPerDip);
        if (_observedMetrics is { } previous && previous.Equals(metrics) &&
            _minimums is not null && IsMeasuredSource(_grid.ItemsSource) && HeadersUnchanged()) return;
        _observedMetrics = metrics;
        Request();
    }

    private static string HeaderText(DataGridColumn column) =>
        column.Header is TextBlock text ? text.Text : column.Header?.ToString() ?? "";

    private bool HeadersUnchanged()
    {
        if (_measuredColumns.Length != _grid.Columns.Count) return false;
        for (int i = 0; i < _measuredColumns.Length; i++)
        {
            var column = _grid.Columns[i];
            var measured = _measuredColumns[i];
            if (!ReferenceEquals(measured.Column, column) || measured.Key != column.SortMemberPath ||
                measured.Header != HeaderText(column)) return false;
        }
        return true;
    }

    private ScrollViewer? Viewer() => GridViewportOffsets.FindScrollViewer(_grid);

    private bool FitOwnerActive() => _active() && !Suspended && _grid.IsLoaded && _grid.IsVisible;
    private bool CanFit() => FitOwnerActive() && !GridEditInteraction.HasLayoutBlockingEdit(_grid);

    internal void Request()
    {
        if (!FitOwnerActive()) return;
        if (!CanFit()) { _requestAfterEdit = true; return; }
        _requestAfterEdit = false;
        if (_running) { _requestDuringFit = true; return; }
        if (_queued) return;
        _queued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RunQueuedFit));
    }

    private async void RunQueuedFit()
    {
        _queued = false;
        if (!CanFit()) { if (FitOwnerActive()) _requestAfterEdit = true; return; }
        if (_running) return;
        _running = true;
        _requestDuringFit = false;
        bool retry = false;
        try
        {
            var viewport = Viewer()?.ViewportWidth ?? 0;
            if (!double.IsFinite(viewport) || viewport <= 0) return;
            var dpi = VisualTreeHelper.GetDpi(_grid);
            var input = CaptureInput(dpi.DpiScaleX, dpi.PixelsPerDip);
            if (!HasMinimums(input))
            {
                var version = _measurementVersion;
                bool Current() => CanFit() && version == _measurementVersion && InputStillCurrent(input);
                // Keep exactly this bounded first frame throughout the sliced scan.
                var visible = CaptureFrame(_grid);
                if (visible.Length == 0 && _grid.Items.Count != 0 && _grid.Items[0] is EstimateView.SummaryRow) return;
                var minimums = await ReadMinimumsInSlicesAsync(_grid, input.PixelsPerDip, Current, visible);
                if (minimums is null || !Current())
                {
                    retry = CanFit();
                    return;
                }
                RememberMinimums(input, minimums);
            }
            if (CanFit()) Apply(_minimums!);
        }
        catch (Exception ex)
        {
            // The async Dispatcher callback must not leak an unobserved exception.
            // Keep previous column widths on failure; a later UI request may retry.
            Trace.TraceError("Summary column fit failed: {0}", ex.Message);
            _requestDuringFit = false;
        }
        finally
        {
            _running = false;
            if (retry || _requestDuringFit || (FitOwnerActive() && !CanFit())) Request();
        }
    }

    internal static double DefaultPreferred(string key) => key switch
    {
        "name" => 250, "unit" => 44, "qty" => 60, "supplier" => 120, "markup" => 72,
        "mat_margin" or "work_margin" or "m_legacy_margin" or "w_legacy_margin" or "t_legacy_margin" => 90,
        _ => 80
    };

    private static double BaseMinimum(string key) => key switch
    {
        "name" => 160, "unit" => 36, "qty" => 44, "supplier" => 72, "markup" => 54,
        "mat_margin" or "work_margin" or "m_legacy_margin" or "w_legacy_margin" or "t_legacy_margin" => 72,
        _ => 64
    };

    private static string Value(EstimateView.SummaryRow row,EstimateView.SummaryRow shown,string key) => key switch
    {
        "unit" => row.PreviewIdentityUnit, "qty" => row.PreviewQtyText, "supplier" => row.PreviewSupplierText,
        "m_ucost" => row.PreviewCostText, "m_uprice" => row.PreviewSalePriceText,
        "m_mcost" => shown.MCostText, "m_msell" => shown.MSellText,
        "m_legacy_margin" => shown.MatLegacyMarginText,
        "w_ucost" => row.PreviewWorkCostText, "w_usell" => row.PreviewWorkSellText,
        "w_wcost" => shown.WCostText, "w_wsell" => shown.WSellText,
        "w_legacy_margin" => shown.WorkLegacyMarginText, "markup" => row.PreviewMarkupText,
        "t_cost" => row.PreviewTotalCostText, "t_sell" => row.PreviewTotalSellText,
        "t_legacy_margin" => shown.TotalLegacyMarginText,
        "mat_margin" => shown.MatMarginText, "work_margin" => shown.WorkMarginText,
        _ => ""
    };

    // The total often contains the largest money values. Include it without
    // walking the document or realizing the bottom row.
    private static EstimateView.SummaryRow[] CaptureFrame(DataGrid grid)
    {
        var visible = GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.SummaryRow>().ToArray();
        if (visible.Length != 0 && grid.Items.Count > 0 &&
            grid.Items[grid.Items.Count - 1] is EstimateView.SummaryRow { IsTotalRow: true } total &&
            !visible.Any(row => ReferenceEquals(row, total)))
            return [..visible, total];
        return visible;
    }

    // Only the visible formatted values and the total. Sample a single frame
    // per source/change, never another page on scroll.
    private sealed class MinimumScan : IDisposable
    {
        private readonly GridDisplayWidthMeasure _measure;
        private readonly Dictionary<DataGridColumn, double> _result;
        private readonly (DataGridColumn Column, string Key)[] _columns;
        private readonly double[] _maximums;
        private readonly IEnumerator<EstimateView.SummaryRow>? _rows;

        internal MinimumScan(DataGrid grid, double dpi, IEnumerable<EstimateView.SummaryRow>? visible = null, bool measureHeaders = true)
        {
            _measure = new GridDisplayWidthMeasure(grid, dpi);
            var columns = grid.Columns.ToArray();
            _result = columns.ToDictionary(c => c, c => BaseMinimum(c.SortMemberPath));
            // A grow-only scan merges into validated minima that already include these headers.
            if (measureHeaders)
                foreach (var column in columns)
                    foreach (var line in HeaderText(column).Split('\n'))
                        _result[column] = Math.Max(_result[column], Math.Ceiling(_measure.Text(line.TrimEnd('\r')) + 10));
            _columns = columns.Where(c => c.SortMemberPath is not ("name" or "supplier"))
                .Select(c => (Column: c, Key: c.SortMemberPath)).ToArray();
            _maximums = _columns.Select(c => _result[c.Column]).ToArray();
            _rows = (visible ?? CaptureFrame(grid)).GetEnumerator();
        }

        // Every slice uses the same text cache and exact maximum accumulator.
        // No provisional width is published midway through the viewport.
        internal bool Advance(int maxRows, double maxMs)
        {
            if (_rows is null) return true;
            var started = Stopwatch.GetTimestamp();
            for (int n = 0; n < maxRows; n++)
            {
                if (!_rows.MoveNext()) return true;
                var row = _rows.Current;
                var shown=row.ShownMoney.Value;
                for (int i = 0; i < _columns.Length; i++)
                {
                    var value = Value(row,shown,_columns[i].Key);
                    if (value.Length != 0)
                        _maximums[i] = Math.Max(_maximums[i], Math.Ceiling(_measure.Text(value) + 14));
                }
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= maxMs) return false;
            }
            return false;
        }

        internal Dictionary<DataGridColumn, double> Finish()
        {
            for (int i = 0; i < _columns.Length; i++)
                _result[_columns[i].Column] = _maximums[i];
            return _result;
        }

        public void Dispose() => _rows?.Dispose();
    }

    internal static Dictionary<DataGridColumn, double> ReadMinimums(DataGrid grid, double dpi)
    {
        using var scan = new MinimumScan(grid, dpi);
        while (!scan.Advance(int.MaxValue, double.PositiveInfinity)) { }
        return scan.Finish();
    }

    internal static async Task<Dictionary<DataGridColumn, double>?> ReadMinimumsInSlicesAsync(
        DataGrid grid, double dpi, Func<bool> current, IReadOnlyList<EstimateView.SummaryRow>? visible = null, bool measureHeaders = true)
    {
        if (!current()) return null;
        using var scan = new MinimumScan(grid, dpi, visible, measureHeaders);
        while (current())
        {
            if (scan.Advance(64, 8))
                return current() ? scan.Finish() : null;
            // Keep WPF font measurement on its owning Dispatcher, but allow
            // queued input/render/layout and saves to run between slices.
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        return null;
    }

    // Work in integral physical pixels so independent WPF layout rounding
    // cannot add a fraction of a DIP per column and bring the scrollbar back.
    // Keep one physical pixel of slack for grid chrome.
    internal static IReadOnlyDictionary<string, double> Calculate(
        IReadOnlyList<EstimateColumnLayout.Column> inputs, double viewport, double dpi, string? priorityKey = null)
    {
        var pixels = inputs.Select(c => c with
        {
            Preferred = Math.Round(c.Preferred * dpi),
            Minimum = Math.Ceiling(c.Minimum * dpi)
        }).ToArray();
        var result = EstimateColumnLayout.Fit(pixels, Math.Max(0, Math.Floor(viewport * dpi) - 1), priorityKey: priorityKey);
        return result.ToDictionary(p => p.Key, p => p.Value / dpi);
    }

    private bool IsMeasuredSource(object? source) =>
        source is null ? _measuredSource is null :
        _measuredSource is not null && _measuredSource.TryGetTarget(out var measured) &&
        ReferenceEquals(measured, source);

    private sealed record MeasurementInput(object? Source, double Size, double Dpi, double PixelsPerDip,
        FontFamily Family, FontStyle Style, FontStretch Stretch,
        (DataGridColumn Column, string Key, string Header)[] Columns);

    private MeasurementInput CaptureInput(double dpi, double pixelsPerDip) =>
        new(_grid.ItemsSource, _grid.FontSize, dpi, pixelsPerDip, _grid.FontFamily, _grid.FontStyle,
            _grid.FontStretch, _grid.Columns.Select(c => (Column: c, Key: c.SortMemberPath,
                Header: HeaderText(c))).ToArray());

    private bool InputStillCurrent(MeasurementInput input)
    {
        var dpi = VisualTreeHelper.GetDpi(_grid);
        if (!ReferenceEquals(input.Source, _grid.ItemsSource) || input.Size != _grid.FontSize ||
            input.Dpi != dpi.DpiScaleX || input.PixelsPerDip != dpi.PixelsPerDip ||
            !Equals(input.Family, _grid.FontFamily) || input.Style != _grid.FontStyle ||
            input.Stretch != _grid.FontStretch || input.Columns.Length != _grid.Columns.Count) return false;
        for (int i = 0; i < input.Columns.Length; i++)
        {
            var measured = input.Columns[i];
            var column = _grid.Columns[i];
            if (!ReferenceEquals(measured.Column, column) || measured.Key != column.SortMemberPath ||
                measured.Header != HeaderText(column)) return false;
        }
        return true;
    }

    private bool HasMinimums(MeasurementInput input) => _minimums is not null && SameMeasurementInput(input);
    private bool SameMeasurementInput(MeasurementInput input) => IsMeasuredSource(input.Source) &&
        _measuredFontSize == input.Size && _measuredDpi == input.Dpi && _measuredPixelsPerDip == input.PixelsPerDip &&
        Equals(_measuredFamily, input.Family) && _measuredStyle == input.Style &&
        _measuredStretch == input.Stretch && _measuredColumns.SequenceEqual(input.Columns);

    private void RememberMinimums(MeasurementInput input, Dictionary<DataGridColumn, double> minimums)
    {
        _minimums = minimums;
        _measuredSource = input.Source is null ? null : new WeakReference<object>(input.Source);
        _measuredFontSize = input.Size;
        _measuredDpi = input.Dpi;
        _measuredPixelsPerDip = input.PixelsPerDip;
        _measuredFamily = input.Family;
        _measuredStyle = input.Style;
        _measuredStretch = input.Stretch;
        _measuredColumns = input.Columns;
    }

    // Synchronous entry point retained for direct parity/diagnostic checks;
    // the live Dispatcher request above uses the bounded slices instead.
    internal IReadOnlyDictionary<DataGridColumn, double> GetMinimums(double dpi, double pixelsPerDip)
    {
        var input = CaptureInput(dpi, pixelsPerDip);
        if (!HasMinimums(input))
            RememberMinimums(input, ReadMinimums(_grid, pixelsPerDip));
        return _minimums!;
    }

    private void Apply(IReadOnlyDictionary<DataGridColumn, double> minimums)
    {
        var viewport = Viewer()?.ViewportWidth ?? 0;
        if (!double.IsFinite(viewport) || viewport <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(_grid).DpiScaleX;
        var visible = _grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
        var inputs = visible.Select(c =>
        {
            var key = c.SortMemberPath;
            var preferred = _preferred(c);
            return new EstimateColumnLayout.Column(key, preferred ?? DefaultPreferred(key), minimums[c],
                key == "name" ? EstimateColumnLayout.Role.Name : EstimateColumnLayout.Role.Fixed,
                UserPreferred: preferred.HasValue);
        }).ToArray();
        var fitted = Calculate(inputs, viewport, dpi, _priorityKey());
        foreach (var column in visible)
        {
            // The gripper may change a column's desired width, but must never
            // shrink a visible number below the measured readable width.
            var minimum = minimums[column];
            if (Math.Abs(column.MinWidth - minimum) > .001) column.MinWidth = minimum;
            var width = fitted[column.SortMemberPath];
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .001)
                column.Width = new DataGridLength(width);
        }
        // If readable minima exceed the viewport, Auto intentionally keeps
        // horizontal scrolling available instead of clipping money values.
    }
}
