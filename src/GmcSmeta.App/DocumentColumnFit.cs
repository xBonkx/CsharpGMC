using System.Collections.Specialized;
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
/// annotated simple properties are read; no row containers, SQL or edit writes.
/// Manual widths and flex columns remain the user's responsibility.</summary>
internal sealed class DocumentColumnFit
{
    internal readonly record struct Input(DataGridColumn Column, string Path, string Header,
        double Preferred, string? Format, CultureInfo Culture, double Extra,
        IValueConverter? Converter = null, object? Parameter = null);
    private readonly DataGrid _grid;
    private readonly Func<DataGridColumn, double?> _preferred;
    private readonly Func<bool> _active;
    private WeakReference<object>? _source;
    private Input[] _last = [];
    private readonly Dictionary<DataGridColumn, double> _originalMin = new();
    private (FontFamily Family, double Size, FontStyle Style, FontStretch Stretch, double Pixels) _font;
    private bool _valid, _queued;
    internal bool Suspended { get; set; }

    internal DocumentColumnFit(DataGrid grid, Func<DataGridColumn, double?> preferred, Func<bool>? active = null)
    {
        _grid = grid;
        _preferred = preferred;
        _active = active ?? (() => true);
        grid.Loaded += (_, _) => Invalidate();
        grid.Unloaded += (_, _) => Suspended = false;
        grid.IsVisibleChanged += (_, _) => Request();
        // ItemCollection remains stable when its underlying source changes.
        // Observe replace/add/remove/reset as well as a fresh ItemsSource.
        CollectionChangedEventManager.AddHandler(grid.Items, (_, _) => Invalidate());
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit) Invalidate();
        };
        grid.LayoutUpdated += (_, _) => Request();
    }

    private bool Ready() => _active() && !Suspended && !_queued && _grid.IsLoaded && _grid.IsVisible &&
        _grid.ActualWidth > 0 && _grid.Items is not IEditableCollectionView { IsEditingItem: true } and
        not IEditableCollectionView { IsAddingNew: true };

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

    internal void Invalidate()
    {
        _valid = false;
        Request();
    }

    private bool Current() => _valid && _font.Equals(Font()) &&
        (_grid.ItemsSource is { } source ? _source is not null && _source.TryGetTarget(out var prior) &&
            ReferenceEquals(prior, source) : _source is null) && _last.SequenceEqual(Columns());

    internal void Request()
    {
        if (!Ready()) return;
        if (Current()) return;
        _queued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _queued = false;
            if (!Ready()) return;
            if (!Current()) Apply(Columns().ToArray());
        }));
    }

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

    internal static double[] ReadWidths(DataGrid grid, Input[] inputs)
    {
        var measure = new GridDisplayWidthMeasure(grid);
        var widths = inputs.Select(c => Math.Max(c.Preferred, measure.Header(c.Header))).ToArray();
        if (inputs.Length == 0 || grid.ItemsSource is not { } source) return widths;
        // Cache public scalar property descriptors by type for this pass only.
        // The metadata is an explicit opt-in on each column; never walk a
        // nested path or invoke arbitrary converters. DataRowView descriptors
        // are instance/schema specific, so use the named table field directly.
        var descriptors = new Dictionary<Type, PropertyDescriptor?[]>();
        var tableOrdinals = new Dictionary<DataTable, int[]>();
        foreach (var item in source)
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

    private void Apply(Input[] inputs)
    {
        var widths = ReadWidths(_grid, inputs);
        for (int i = 0; i < inputs.Length; i++)
        {
            var column = inputs[i].Column;
            var original = _originalMin.TryGetValue(column, out var min) ? min : column.MinWidth;
            var max = Math.Max(original, column.MaxWidth);
            var width = Math.Clamp(widths[i], original, max);
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .01)
                column.Width = new DataGridLength(width);
            // A star column (a long name) can force WPF to compress every fixed
            // column below its content instead of showing a horizontal scrollbar.
            // Keep the measured content as the automatic minimum so overflow
            // scrolls; a manual resize releases this minimum first.
            var contentMin = Math.Min(Math.Max(original, width), column.MaxWidth);
            if (Math.Abs(column.MinWidth - contentMin) > .01) column.MinWidth = contentMin;
        }
        _source = _grid.ItemsSource is { } source ? new WeakReference<object>(source) : null;
        _last = inputs;
        _font = Font();
        _valid = true;
    }

    /// <summary>Manual column resizing must be allowed to shrink below the
    /// content width; automatic fit re-applies the minimum on the next pass.</summary>
    internal void ReleaseMinWidths()
    {
        foreach (var (column, min) in _originalMin)
            if (Math.Abs(column.MinWidth - min) > .01) column.MinWidth = min;
    }
}
