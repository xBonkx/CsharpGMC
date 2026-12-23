using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Paints only the upper header tier. The native column headers
/// retain resize, mouse input and context menus; row virtualization is unchanged.</summary>
public sealed class SummaryHeaderBands : FrameworkElement
{
    public static readonly DependencyProperty SourceGridProperty = DependencyProperty.Register(
        nameof(SourceGrid), typeof(DataGrid), typeof(SummaryHeaderBands),
        new PropertyMetadata(null, SourceChanged));

    public DataGrid? SourceGrid
    {
        get => (DataGrid?)GetValue(SourceGridProperty);
        set => SetValue(SourceGridProperty, value);
    }

    private DataGrid? _subscribed;
    private DataGridColumnHeadersPresenter? _presenter;
    private DataGridColumnHeader? _anchorHeader;
    private SummaryHeaderLayout.Run[] _runs = [];
    private Rect _viewport = Rect.Empty;
    private double _dpi = 1;
    private FontFamily? _renderFamily;
    private SummaryHeaderLayout.Column[] _lastColumns = [];
    private readonly List<DataGridColumn> _visibleColumns = new();
    private double _lastOrigin;
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("ru-RU");
    private readonly Dictionary<SummaryHeaderLayout.Band, FormattedText> _bandText = new();
    private FontFamily? _textFamily;
    private double _textDpi;
    private Typeface? _textTypeface;

    public SummaryHeaderBands()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) => Detach();
    }

    private static void SourceChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var bands = (SummaryHeaderBands)target;
        bands.Detach();
        if (bands.IsLoaded) bands.Subscribe();
    }

    private void Subscribe()
    {
        if (SourceGrid is not { } grid || ReferenceEquals(grid, _subscribed)) return;
        _subscribed = grid;
        grid.LayoutUpdated += LayoutChanged;
        Refresh();
    }

    private void Detach()
    {
        if (_subscribed is not null) _subscribed.LayoutUpdated -= LayoutChanged;
        _subscribed = null;
        _presenter = null;
        _anchorHeader = null;
        _lastColumns = [];
        _visibleColumns.Clear();
        _bandText.Clear();
        _textFamily = null;
        _textTypeface = null;
        SetGeometry(Rect.Empty, []);
    }

    private void LayoutChanged(object? sender, EventArgs e) => Refresh();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            else
                foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private void Refresh()
    {
        if (_subscribed is not { IsVisible: true } grid || !IsVisible)
        {
            SetGeometry(Rect.Empty, []);
            return;
        }
        if (_presenter is null || !_presenter.IsLoaded)
        {
            _presenter = Descendants<DataGridColumnHeadersPresenter>(grid).FirstOrDefault();
            _anchorHeader = null;
        }
        if (_presenter is not { IsVisible: true } presenter ||
            presenter.ActualWidth <= 0 || presenter.ActualHeight < 28 ||
            PresentationSource.FromVisual(this) is null ||
            PresentationSource.FromVisual(presenter) != PresentationSource.FromVisual(this))
        {
            SetGeometry(Rect.Empty, []);
            return;
        }

        // LayoutUpdated may be raised by an unrelated row or another control.
        // Reuse a per-visual buffer instead of sorting into a fresh array each pass.
        var visible = _visibleColumns;
        visible.Clear();
        foreach (var column in grid.Columns)
            if (column.Visibility == Visibility.Visible) visible.Add(column);
        visible.Sort(static (left, right) => left.DisplayIndex.CompareTo(right.DisplayIndex));
        if (_anchorHeader is null || !_anchorHeader.IsLoaded || _anchorHeader.Column is null ||
            !visible.Contains(_anchorHeader.Column) || _anchorHeader.ActualWidth <= 0)
            _anchorHeader = Descendants<DataGridColumnHeader>(presenter)
                .FirstOrDefault(h => h.Column is not null && visible.Contains(h.Column) && h.ActualWidth > 0);
        var anchor = _anchorHeader;
        if (anchor is null)
        {
            SetGeometry(Rect.Empty, []);
            return;
        }
        // The realized header supplies the actual scroll origin, including
        // a partially visible first column; never guess from the row content.
        var origin = anchor.TranslatePoint(new Point(), this).X;
        foreach (var column in visible)
        {
            if (ReferenceEquals(column, anchor.Column)) break;
            origin -= column.ActualWidth;
        }
        var location = presenter.TranslatePoint(new Point(), this);
        var viewport = new Rect(location.X, location.Y, presenter.ActualWidth, 28);
        viewport.Intersect(new Rect(0, 0, ActualWidth, ActualHeight));
        // LayoutUpdated also fires for unrelated row/edit/selection layout.
        // Keep the last column geometry when its inputs are unchanged.
        if (_runs.Length != 0 && _lastOrigin == origin && ColumnsMatch(visible, _lastColumns))
        {
            SetGeometry(viewport, _runs);
            return;
        }
        _lastColumns = new SummaryHeaderLayout.Column[visible.Count];
        for (var i = 0; i < visible.Count; i++)
            _lastColumns[i] = ColumnGeometry(visible[i]);
        _lastOrigin = origin;
        SetGeometry(viewport, SummaryHeaderLayout.Build(_lastColumns, origin).ToArray());
    }

    private static SummaryHeaderLayout.Column ColumnGeometry(DataGridColumn column) =>
        new(column.SortMemberPath, column.ActualWidth);

    internal static bool ColumnsMatch(IReadOnlyList<DataGridColumn> visible, SummaryHeaderLayout.Column[] previous)
    {
        if (visible.Count != previous.Length) return false;
        for (var i = 0; i < visible.Count; i++)
            if (ColumnGeometry(visible[i]) != previous[i]) return false;
        return true;
    }

    private void SetGeometry(Rect viewport, SummaryHeaderLayout.Run[] runs)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var family = SourceGrid?.FontFamily;
        if (_viewport == viewport && _dpi == dpi && Equals(_renderFamily, family) &&
            (ReferenceEquals(_runs, runs) || _runs.SequenceEqual(runs))) return;
        _viewport = viewport;
        _runs = runs;
        _dpi = dpi;
        _renderFamily = family;
        InvalidateVisual();
    }

    private static SolidColorBrush MakeBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private sealed record Design(string Title, Brush Background, Brush Foreground, Geometry? Glyph, Brush Icon);
    private static Geometry Icon(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }

    private static readonly Dictionary<SummaryHeaderLayout.Band, Design> Designs = new()
    {
        [SummaryHeaderLayout.Band.Position] = new("ПОЗИЦИЯ", MakeBrush("#F0F4FA"), MakeBrush("#526782"), null, Brushes.Transparent),
        [SummaryHeaderLayout.Band.Materials] = new("МАТЕРИАЛЫ", MakeBrush("#E5F0FC"), MakeBrush("#286297"),
            Icon("M12 2l5 3-5 3-5-3z M7 5v5l5 3 5-3V5 M12 8v5 M6 11l5 3-5 3-5-3z M1 14v5l5 3 5-3v-5 M6 17v5 M18 11l5 3-5 3-5-3z M13 14v5l5 3 5-3v-5 M18 17v5"), MakeBrush("#2463EB")),
        [SummaryHeaderLayout.Band.Work] = new("СМР", MakeBrush("#F7E9D7"), MakeBrush("#92591D"),
            Icon("M14 6a5 5 0 0 0-6 6L2 18a2.8 2.8 0 0 0 4 4l6-6a5 5 0 0 0 6-6l-3 3-4-4 3-3z"), MakeBrush("#EA8313")),
        [SummaryHeaderLayout.Band.Total] = new("ИТОГО ПО ПОЗИЦИИ", MakeBrush("#DDEFE2"), MakeBrush("#2E7547"),
            Icon("M12 3 3 8l9 5 9-5z M3 13l9 5 9-5"), MakeBrush("#24934C"))
    };
    private static Pen FrozenPen(Brush brush, double width, bool round = false)
    {
        var pen = new Pen(brush, width);
        if (round)
        {
            pen.StartLineCap = PenLineCap.Round;
            pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
        }
        pen.Freeze();
        return pen;
    }

    private static readonly Pen Separator = FrozenPen(MakeBrush("#CBD8E9"), 1);
    private static readonly Dictionary<SummaryHeaderLayout.Band, Pen> GlyphPens = Designs
        .Where(pair => pair.Value.Glyph is not null)
        .ToDictionary(pair => pair.Key, pair => FrozenPen(pair.Value.Icon, 1.9, round: true));

    // There are exactly four fixed designs. Retain one shaped label per
    // design for this visual, never a global cache of arbitrary document text.
    // Font family and per-monitor DPI are part of the cache identity; width
    // and scroll changes only alter the placement, not the label shaping.
    internal FormattedText BandText(SummaryHeaderLayout.Band group, FontFamily family, double dpi)
    {
        if (_textTypeface is null || !Equals(_textFamily, family) || _textDpi != dpi)
        {
            _bandText.Clear();
            _textFamily = family;
            _textDpi = dpi;
            _textTypeface = new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        }
        if (!_bandText.TryGetValue(group, out var text))
        {
            var design = Designs[group];
            text = new FormattedText(design.Title, DisplayCulture, FlowDirection.LeftToRight,
                _textTypeface, 12, design.Foreground, dpi);
            _bandText.Add(group, text);
        }
        return text;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_viewport.IsEmpty || _runs.Length == 0 || SourceGrid is not { } grid) return;
        dc.PushClip(new RectangleGeometry(_viewport));
        foreach (var run in _runs)
        {
            var rect = new Rect(run.Left, _viewport.Y, run.Width, _viewport.Height);
            if (!rect.IntersectsWith(_viewport)) continue;
            var design = Designs[run.Group];
            dc.DrawRectangle(design.Background, null, rect);
            dc.DrawLine(Separator, rect.TopRight, rect.BottomRight);
            dc.PushClip(new RectangleGeometry(rect));
            var text = BandText(run.Group, grid.FontFamily, _dpi);
            var extra = design.Glyph is null ? 0 : 24;
            var left = rect.Left + Math.Max(3, (rect.Width - text.Width - extra) / 2);
            if (design.Glyph is not null)
            {
                dc.PushTransform(new TranslateTransform(left, rect.Top + (rect.Height - 18) / 2));
                dc.PushTransform(new ScaleTransform(.75, .75));
                dc.DrawGeometry(null, GlyphPens[run.Group], design.Glyph);
                dc.Pop();
                dc.Pop();
            }
            dc.DrawText(text, new Point(left + extra, rect.Top + (rect.Height - text.Height) / 2));
            dc.Pop();
        }
        dc.Pop();
    }
}
