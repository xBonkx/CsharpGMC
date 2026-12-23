using System.Collections.Specialized;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Fits only the embedded summary to its real scroll viewport. The
/// visible columns share the viewport; saved widths are preferences, not an opt-out.</summary>
internal sealed class SummaryColumnFit
{
    private readonly DataGrid _grid;
    private readonly Func<DataGridColumn, double> _preferred;
    private readonly Func<bool> _manual;
    private readonly Func<bool> _active;
    private bool _queued, _running, _requestDuringFit, _requestAfterEdit;
    private long _measurementVersion;
    private bool _windowCheckQueued;
    private ViewWindow? _window;
    private Dictionary<DataGridColumn, double>? _stationaryFloor;
    private sealed record ViewWindow(object? Source, double Width, double Height, double Offset,
        EstimateView.SummaryRow[] Rows);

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
            ForgetWindow(); // a real column drag/profile action is a new size decision
        }
    }

    internal SummaryColumnFit(DataGrid grid, Func<DataGridColumn, double> preferred,
        Func<bool>? manual = null, Func<bool>? active = null)
    {
        _grid = grid;
        _preferred = preferred;
        _manual = manual ?? (() => false);
        _active = active ?? (() => true);
        grid.Loaded += (_, _) => Request();
        GridViewportOffsets.ObserveVisibleRows(grid, ScheduleWindowCheck);
        grid.Unloaded += (_, _) => { Suspended = false; ForgetWindow(); };
        grid.IsVisibleChanged += (_, _) =>
        {
            if (!grid.IsVisible) ForgetWindow();
            Request();
        };
        grid.SizeChanged += (_, e) => { if (e.WidthChanged) Request(); };
        grid.Columns.CollectionChanged += (_, _) => Request();
        // Adding to the tail cannot change the measured values already on screen.
        // If a new row becomes visible, WPF also realizes it or changes the viewport.
        // Other structural edits/replacements must discard the previous measurements.
        CollectionChangedEventManager.AddHandler(grid.Items, (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex >= 0 &&
                e.NewItems is { } added && e.NewStartingIndex + added.Count == grid.Items.Count) return;
            InvalidateMeasurements();
        });
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit) InvalidateMeasurements();
        };
        grid.LayoutUpdated += (_, _) => ObserveMetrics();
        grid.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(ViewportChanged), true);
    }

    private void ForgetWindow()
    {
        ++_measurementVersion;
        _window = null;
        _stationaryFloor = null;
        _minimums = null;
    }

    internal void InvalidateMeasurements()
    {
        ForgetWindow(); // actual data/price, edit, source or explicit profile change
        Request();
    }

    // Container recycling, extent and column-width notifications can all describe the
    // same physical viewport. Inspect only realized rows, once after their layout.
    private void ScheduleWindowCheck()
    {
        if (_windowCheckQueued || !FitOwnerActive()) return;
        _windowCheckQueued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _windowCheckQueued = false;
            if (FitOwnerActive() && UpdateWindow()) Request();
        }));
    }

    private bool UpdateWindow()
    {
        var viewer = Viewer();
        var rows = new List<(double Y, EstimateView.SummaryRow Row)>();
        if (GridViewportOffsets.FindViewport(viewer) is { } viewport)
            foreach (var container in GridViewportOffsets.RealizedRows(_grid))
                if (container.Item is EstimateView.SummaryRow row &&
                    GridViewportOffsets.RowY(container, viewport, requireIntersection: true) is double y)
                    rows.Add((y, row));
        rows.Sort(static (a, b) => a.Y.CompareTo(b.Y)); // a recycled visual need not occupy its old position
        var next = new ViewWindow(_grid.ItemsSource, _grid.ActualWidth, _grid.ActualHeight,
            viewer?.VerticalOffset ?? 0, rows.Select(x => x.Row).ToArray());
        var old = _window;
        var sameOrigin = old is not null && ReferenceEquals(old.Source, next.Source) &&
            old.Width == next.Width && old.Height == next.Height && old.Offset == next.Offset &&
            ReferenceEquals(old.Rows.FirstOrDefault(), next.Rows.FirstOrDefault());
        if (sameOrigin && old!.Rows.SequenceEqual(next.Rows, ReferenceEqualityComparer.Instance)) return false;
        // A wide value at the lower edge can itself wrap the name column and push that
        // value out of view. Never shrink it again solely because our own fit did so.
        // Scrolling, resizing, replacing data or editing values starts a fresh window.
        _stationaryFloor = sameOrigin && next.Rows.Length != 0 ? _minimums ?? _stationaryFloor : null;
        _window = next;
        _minimums = null;
        ++_measurementVersion;
        return true;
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

    private void ViewportChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Viewer()) && Math.Abs(e.ViewportWidthChange) > .01)
            Request();
    }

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
            UpdateWindow();
            var dpi = VisualTreeHelper.GetDpi(_grid);
            var input = CaptureInput(dpi.DpiScaleX, dpi.PixelsPerDip);
            if (!HasMinimums(input))
            {
                var version = _measurementVersion;
                bool Current() => CanFit() && version == _measurementVersion && InputStillCurrent(input);
                var minimums = await ReadMinimumsInSlicesAsync(_grid, input.PixelsPerDip, Current, _window!.Rows);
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

    private static string Value(EstimateView.SummaryRow row, string key) => key switch
    {
        "unit" => row.Unit, "qty" => row.QtyText, "supplier" => row.SupplierText,
        "m_ucost" => row.CostUnitText, "m_uprice" => row.PriceUnitText,
        "m_mcost" => row.MCostText, "m_msell" => row.MSellText,
        "m_legacy_margin" => row.MatLegacyMarginText,
        "w_ucost" => row.WorkCostText, "w_usell" => row.WorkSellText,
        "w_wcost" => row.WCostText, "w_wsell" => row.WSellText,
        "w_legacy_margin" => row.WorkLegacyMarginText, "markup" => row.MarkupText,
        "t_cost" => row.TotalCostText, "t_sell" => row.TotalSellText,
        "t_legacy_margin" => row.TotalLegacyMarginText,
        "mat_margin" => row.MatMarginText, "work_margin" => row.WorkMarginText,
        _ => ""
    };

    // Only the visible formatted values, including visible group/total rows.
    // Scrolling invalidates this cache without visiting the rest of the model.
    private sealed class MinimumScan : IDisposable
    {
        private readonly GridDisplayWidthMeasure _measure;
        private readonly Dictionary<DataGridColumn, double> _result;
        private readonly (DataGridColumn Column, string Key)[] _columns;
        private readonly double[] _maximums;
        private readonly IEnumerator<EstimateView.SummaryRow>? _rows;

        internal MinimumScan(DataGrid grid, double dpi, IEnumerable<EstimateView.SummaryRow>? visible = null)
        {
            _measure = new GridDisplayWidthMeasure(grid, dpi);
            var columns = grid.Columns.ToArray();
            _result = columns.ToDictionary(c => c, c => BaseMinimum(c.SortMemberPath));
            foreach (var column in columns)
            {
                foreach (var line in HeaderText(column).Split('\n'))
                    _result[column] = Math.Max(_result[column], Math.Ceiling(_measure.Text(line.TrimEnd('\r')) + 10));
            }
            _columns = columns.Where(c => c.SortMemberPath != "name")
                .Select(c => (Column: c, Key: c.SortMemberPath)).ToArray();
            _maximums = _columns.Select(c => _result[c.Column]).ToArray();
            _rows = (visible ?? GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.SummaryRow>()).GetEnumerator();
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
                for (int i = 0; i < _columns.Length; i++)
                {
                    var value = Value(row, _columns[i].Key);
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
        DataGrid grid, double dpi, Func<bool> current, IReadOnlyList<EstimateView.SummaryRow>? visible = null)
    {
        if (!current()) return null;
        using var scan = new MinimumScan(grid, dpi, visible);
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
        IReadOnlyList<EstimateColumnLayout.Column> inputs, double viewport, double dpi)
    {
        var pixels = inputs.Select(c => c with
        {
            Preferred = Math.Round(c.Preferred * dpi),
            Minimum = Math.Ceiling(c.Minimum * dpi)
        }).ToArray();
        var result = EstimateColumnLayout.Fit(pixels, Math.Max(0, Math.Floor(viewport * dpi) - 1));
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
        if (_stationaryFloor is { } old && SameMeasurementInput(input))
            foreach (var (column, floor) in old)
                minimums[column] = Math.Max(minimums[column], floor);
        _stationaryFloor = null;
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
        UpdateWindow();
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
        var manual = _manual();
        var visible = _grid.Columns.Where(c => c.Visibility == Visibility.Visible).ToArray();
        var inputs = visible.Select(c =>
        {
            var key = c.SortMemberPath;
            // Qt ResizeToContents for values, Stretch for the name. Keep the
            // user's saved widths as preferences, but never disable fitting.
            var preferred = manual || key is "name" or "unit" or "qty"
                ? _preferred(c) : minimums[c];
            return new EstimateColumnLayout.Column(key, preferred, minimums[c],
                key == "name" ? EstimateColumnLayout.Role.Name : EstimateColumnLayout.Role.Fixed);
        }).ToArray();
        var fitted = Calculate(inputs, viewport, dpi);
        foreach (var column in visible)
        {
            // Content measurements guide automatic sizing, not the mouse gripper.
            var minimum = BaseMinimum(column.SortMemberPath);
            if (Math.Abs(column.MinWidth - minimum) > .001) column.MinWidth = minimum;
            var width = fitted[column.SortMemberPath];
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .001)
                column.Width = new DataGridLength(width);
        }
        // If readable minima exceed the viewport, Auto intentionally keeps
        // horizontal scrolling available instead of clipping money values.
    }
}
