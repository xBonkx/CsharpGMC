using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Opt-in display measurement for document DTO columns. Only explicitly
/// annotated simple properties of visible rows are read; no SQL or edit writes.
/// Manual widths remain the user's responsibility; an opted-in automatic flex column fills the viewport in pixels.</summary>
internal sealed class DocumentColumnFit
{
    internal readonly record struct Input(DataGridColumn Column, string Path, string Header,
        double Preferred, string? Format, CultureInfo Culture, double Extra,
        IValueConverter? Converter = null, object? Parameter = null);
    private readonly DataGrid _grid;
    private readonly Func<DataGridColumn, double?> _preferred;
    private readonly GridColumnFitSchedule _schedule;
    private readonly GridColumnEditWidths _dirty;
    private GridDisplayWidthMeasure? _measure;
    private double[]? _minimums;
    private bool _growthPending;
    private readonly Func<bool> _retainViewportFrame;
    private readonly Func<DataGridColumn, bool> _autoFlex;
    private WeakReference<object>? _source;
    private Input[] _last = [];
    private readonly Dictionary<DataGridColumn, double> _originalMin = new();
    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Pixels) _font;
    private bool _valid;
    internal bool Suspended { get => _schedule.Suspended; set => _schedule.Suspended = value; }

    internal DocumentColumnFit(DataGrid grid, Func<DataGridColumn, double?> preferred, Func<bool>? active = null,
        Func<bool>? retainViewportFrame = null, Func<DataGridColumn, bool>? autoFlex = null)
    {
        _grid = grid;
        _preferred = preferred;
        _retainViewportFrame = retainViewportFrame ?? (() => false);
        _autoFlex = autoFlex ?? (_ => false);
        _schedule = new GridColumnFitSchedule(grid, active, Current,
            () => Apply(Columns().ToArray()), ForgetMeasurements, invalidateOnLoad: true,
            retainViewportFrame: _retainViewportFrame);
        _dirty = new GridColumnEditWidths(grid, active ?? (() => true), MeasureDirtyRows);
    }

    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Pixels) Font() =>
        (_grid.FontFamily, _grid.FontSize, _grid.FontStyle, _grid.FontStretch,
            VisualTreeHelper.GetDpi(_grid).PixelsPerDip);

    private IEnumerable<Input> Columns()
    {
        CultureInfo? defaultCulture = null;
        foreach (var column in _grid.Columns)
        {
            var path = TableColumnMenu.GetFitDisplayPath(column);
            if (path.Length == 0 && column is DataGridTextColumn { Binding: Binding automatic } &&
                automatic.Path?.Path is { } candidate && DefaultDisplayPath(candidate))
                path = candidate;
            if (column.Visibility != Visibility.Visible || !IsSimplePath(path) ||
                _preferred(column) is not { } width || !double.IsFinite(width) || width <= 0) continue;
            var culture = defaultCulture ??= _grid.Language.GetSpecificCulture();
            string? format = null;
            IValueConverter? converter = null;
            object? parameter = null;
            if (column is DataGridTextColumn)
            {
                if (column is not DataGridTextColumn { Binding: Binding binding } ||
                    binding.Path?.Path != path || binding.Converter is not null && !ApprovedConverter(binding.Converter) ||
                    binding.Source is not null || binding.RelativeSource is not null ||
                    !string.IsNullOrEmpty(binding.ElementName)) continue;
                culture = binding.ConverterCulture ?? culture;
                format = binding.StringFormat;
                converter = binding.Converter;
                parameter = binding.ConverterParameter;
            }
            else if (column is not DataGridTemplateColumn) continue;
            if (!_originalMin.ContainsKey(column)) _originalMin[column] = column.MinWidth;
            yield return new Input(column, path, TableColumnMenu.Title(column), width, format, culture,
                TableColumnMenu.GetFitExtra(column), converter, parameter);
        }
    }

    // Only known display-only converters are eligible; never call ConvertBack.
    private static bool ApprovedConverter(IValueConverter converter) =>
        converter is MetalAreaConverter or MetalPaidTextConverter or KsActValueConverter;

    /// <summary>A column whose scalar display text GRID-19 measures. Prose
    /// columns keep their intentional wrap/ellipsis and are out of scope.</summary>
    internal static bool IsScalarDisplayColumn(DataGridColumn column)
    {
        if (TableColumnMenu.GetFitDisplayPath(column).Length > 0) return true;
        return column is DataGridTextColumn { Binding: Binding { Path.Path: { } path } } &&
            DefaultDisplayPath(path);
    }

    // Common scalar roles across programmatically generated and auxiliary
    // tables. Prose, names, notes and arbitrary nested paths are deliberately
    // not inferred; their existing wrap/ellipsis and flex width remain.
    internal static bool DefaultDisplayPath(string path) => path is
        "Num" or "Number" or "RowNumber" or "Unit" or "Qty" or "QtyText" or "Quantity" or
        "QuantityText" or "Price" or "PriceText" or "Purchase" or "PurchaseText" or
        "Cost" or "CostText" or "Amount" or "AmountText" or "Total" or "TotalText" or
        "Sum" or "SumText" or "Net" or "Gross" or "Vat" or "Margin" or "MarginText" or
        "Percent" or "PercentText" or "Rate" or "RateText" or "Count" or "Uses" or
        "Date" or "DateText" or "CreatedUtc" or "AddedAtText" or "SizeText" or
        "Issued" or "Received" or "Remaining" or "Left" or "Balance" or "Done" or
        "Plan" or "Limit" or "TotalBefore" or "TotalAfter" or "DisplayQuantity" or "DisplayPrice";

    private static bool IsSimplePath(string path) => path.Length > 0 &&
        (char.IsAsciiLetter(path[0]) || path[0] == '_') &&
        path.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    internal void Invalidate() => _schedule.Invalidate();
    internal void QueueRows(IEnumerable<object> rows) => _dirty.QueueRows(rows);

    private void ForgetMeasurements()
    {
        _valid=false; _growthPending=false; _minimums=null; _measure=null;
        _dirty?.Invalidate();
    }

    private bool ScalarCurrent(IEnumerable<Input> inputs) => _valid && _font.Equals(Font()) &&
        (_grid.ItemsSource is { } source ? _source is not null && _source.TryGetTarget(out var prior) &&
            ReferenceEquals(prior, source) : _source is null) && _last.SequenceEqual(inputs);

    // WPF's DataGridCellsPanel realizes all columns in each realized row when
    // even one visible column remains Star. Opt in only for a single automatic
    // flex column with fixed neighbours; manual preferences stay authoritative.
    private (DataGridColumn Column, double Width)? FlexTarget()
    {
        if (!_retainViewportFrame() || GridViewportOffsets.FindScrollViewer(_grid) is not { ViewportWidth: > 0 } scroll ||
            !double.IsFinite(scroll.ViewportWidth)) return null;
        DataGridColumn? flex = null;
        double fixedWidth = 0;
        foreach (var column in _grid.Columns)
        {
            if (column.Visibility != Visibility.Visible) continue;
            if (_autoFlex(column))
            {
                if (flex is not null) return null;
                flex = column;
                continue;
            }
            // Never estimate competing flex/auto neighbours or use realized
            // containers as geometry input. Fixed preferred widths are stable
            // across recycling, including columns currently offscreen.
            if (!column.Width.IsAbsolute) return null;
            fixedWidth += Math.Clamp(column.Width.Value, column.MinWidth, column.MaxWidth);
        }
        if (flex is null) return null;
        var scale = VisualTreeHelper.GetDpi(_grid).DpiScaleX;
        var remaining = Math.Floor((scroll.ViewportWidth - fixedWidth) * scale) / scale;
        return (flex, Math.Clamp(remaining, flex.MinWidth, flex.MaxWidth));
    }

    private static bool AtFlexTarget((DataGridColumn Column, double Width) target) =>
        target.Column.Width.IsAbsolute && Math.Abs(target.Column.Width.Value - target.Width) < .01;

    private bool Current() => !_growthPending && ScalarCurrent(Columns()) && (FlexTarget() is not { } target || AtFlexTarget(target));

    private void ApplyFlex()
    {
        if (FlexTarget() is { } target && !AtFlexTarget(target))
            target.Column.Width = new DataGridLength(target.Width);
    }

    internal void Request() => _schedule.Request();

    internal static string Display(object? value, string? format, CultureInfo culture)
    {
        if (value is null) return "";
        // Match ordinary WPF StringFormat rules for explicitly annotated
        // scalar DTO bindings. No custom converters or nested binding paths.
        if (value is not (string or decimal or double or float or int or long or short or uint or ulong or ushort
            or byte or sbyte or DateTime or DateOnly or DateTimeOffset or TimeSpan)) return "";
        if (string.IsNullOrEmpty(format)) return Convert.ToString(value, culture) ?? "";
        if (format.StartsWith("{}", StringComparison.Ordinal)) format = format[2..];
        if (!format.Contains('{')) format = "{0:" + format + "}";
        try { return string.Format(culture, format, value); }
        catch (FormatException) { return Convert.ToString(value, culture) ?? ""; }
    }

    internal static double[] ReadWidths(DataGrid grid, Input[] inputs, IEnumerable<object>? visibleFrame = null,
        GridDisplayWidthMeasure? measure = null, double[]? knownMinimums = null)
    {
        measure ??= new GridDisplayWidthMeasure(grid);
        // A validated grow-only scan already owns all preferred and header widths.
        var widths = knownMinimums?.ToArray() ?? inputs.Select(c => Math.Max(c.Preferred, measure.Header(c.Header))).ToArray();
        if (inputs.Length == 0) return widths;
        // Cache public scalar property descriptors by type for this pass only.
        // The metadata is an explicit opt-in on each column; never walk a
        // nested path or invoke arbitrary converters. DataRowView descriptors
        // are instance/schema specific, so use the named table field directly.
        var descriptors = new Dictionary<Type, PropertyDescriptor?[]>();
        var tableOrdinals = new Dictionary<DataTable, int[]>();
        foreach (var item in visibleFrame ?? GridViewportOffsets.VisibleItems(grid))
        {
            if (item is null) continue;
            // DataRowView properties are bound to an individual table schema.
            // Avoid resolving/caching its CLR descriptors, even when a column is missing.
            PropertyDescriptor?[]? properties = null;
            int[]? ordinals = null;
            if (item is DataRowView tableRow && tableRow.DataView.Table is { } table)
            {
                if (!tableOrdinals.TryGetValue(table, out ordinals))
                    tableOrdinals[table] = ordinals = inputs.Select(c =>
                        table.Columns.Contains(c.Path) ? table.Columns[c.Path]!.Ordinal : -1).ToArray();
            }
            if (item is not DataRowView)
            {
                var type = item.GetType();
                if (!descriptors.TryGetValue(type, out properties))
                {
                    var all = TypeDescriptor.GetProperties(type);
                    descriptors[type] = properties = inputs.Select(c => all.Find(c.Path, false)).ToArray();
                }
            }
            for (int i = 0; i < inputs.Length; i++)
            {
                var input = inputs[i];
                string display;
                try
                {
                    object? value;
                    if (item is DataRowView row)
                    {
                        if (ordinals is null || ordinals[i] < 0) continue;
                        value = row[ordinals[i]];
                    }
                    else if (properties?[i] is { } property) value = property.GetValue(item);
                    else continue;
                    if (input.Converter is { } converter)
                    {
                        if (!ApprovedConverter(converter)) continue;
                        value = converter.Convert(value!, typeof(string), input.Parameter!, input.Culture);
                    }
                    display = Display(value, input.Format, input.Culture);
                }
                catch (Exception ex) when (ex is OverflowException or System.Reflection.TargetInvocationException)
                { continue; }
                widths[i] = Math.Max(widths[i], measure.Cell(display, inputs[i].Extra));
            }
        }
        return widths;
    }

    // Actual accepted edits only grow the existing content envelope. A no-op
    // (or a shorter ordinary price) needs no geometry change or full rescan.
    private void MeasureDirtyRows(IReadOnlyList<object> rows)
    {
        using var timing=GridEditInteraction.MeasureInputPhase(_grid,"document_viewport_measure_dirty_rows");
        var inputs=Columns().ToArray();
        if(!ScalarCurrent(inputs) || _minimums is not {} minima || _measure is not {} measure)
        {
            _schedule.Request(DispatcherPriority.Background);
            return;
        }
        var needed=ReadWidths(_grid,inputs,rows,measure,knownMinimums:minima);
        for(int i=0;i<needed.Length;i++)
        {
            if(needed[i]<=minima[i])continue;
            var column=inputs[i].Column;
            var original=_originalMin[column];
            var max=Math.Max(original,column.MaxWidth);
            minima[i]=needed[i];
            var width=Math.Clamp(needed[i],original,max);
            if(!column.Width.IsAbsolute || width>column.Width.Value+.01 ||
                Math.Min(width,column.MaxWidth)>column.MinWidth+.01)_growthPending=true;
        }
        if(_growthPending)_schedule.Request(DispatcherPriority.Background);
    }

    private void ApplyWidths(Input[] inputs,double[] widths,bool growOnly)
    {
        for (int i = 0; i < inputs.Length; i++)
        {
            var column = inputs[i].Column;
            var original = _originalMin.TryGetValue(column, out var min) ? min : column.MinWidth;
            var max = Math.Max(original, column.MaxWidth);
            var width = Math.Clamp(widths[i], original, max);
            if (!column.Width.IsAbsolute || (growOnly ? width-column.Width.Value : Math.Abs(column.Width.Value-width))>.01)
                column.Width = new DataGridLength(width);
            // A star/name column may otherwise compress a fixed numeric column
            // below its content. Preserve the same minimum/scroll policy.
            var contentMin = Math.Min(Math.Max(original, width), column.MaxWidth);
            if ((growOnly ? contentMin-column.MinWidth : Math.Abs(column.MinWidth-contentMin))>.01)
                column.MinWidth = contentMin;
        }
    }

    private void Apply(Input[] inputs)
    {
        using var timing = GridEditInteraction.MeasureInputPhase(_grid, "document_viewport_fit");
        if (ScalarCurrent(inputs))
        {
            if(_growthPending && _minimums is {} minima)ApplyWidths(inputs,minima,growOnly:true);
            _growthPending=false;
            ApplyFlex();
            return;
        }
        var frame = _retainViewportFrame() && inputs.Length!=0 ? GridViewportOffsets.VisibleItems(_grid).ToArray() : null;
        // A Loaded callback can precede realization. Do not retain a header-only
        // fit as the first frame when there are actual rows still to display.
        if (frame is {Length:0} && _grid.Items.Count!=0) return;
        var measure=new GridDisplayWidthMeasure(_grid);
        var widths = ReadWidths(_grid, inputs, frame,measure);
        ApplyWidths(inputs,widths,growOnly:false);
        _source = _grid.ItemsSource is { } source ? new WeakReference<object>(source) : null;
        _last = inputs;
        _font = Font();
        _measure=measure;
        _minimums=widths;
        _growthPending=false;
        _valid = true;
        ApplyFlex();
    }

    /// <summary>Manual column resizing must be allowed to shrink below the
    /// content width; automatic fit re-applies the minimum on the next pass.</summary>
    internal void ReleaseMinWidths()
    {
        foreach (var (column, min) in _originalMin)
            if (Math.Abs(column.MinWidth - min) > .01) column.MinWidth = min;
    }
}
