using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Separate hit target: dragging rows must not compete with cell selection.</summary>
public sealed class RowDragHandle : Border
{
    public RowDragHandle()
    {
        Width = 18;
        MinHeight = 24;
        Background = Brushes.Transparent;
        Cursor = Cursors.SizeAll;
        ToolTip = "Зажмите точки и перетащите строку. Для переноса нескольких позиций сначала выделите их, затем тяните за точки любой выделенной строки. Esc — отмена.";
        AutomationProperties.SetName(this, "Захват для перемещения строки или выделенных строк");
        var opacity = new MultiBinding { Converter = new GripOpacity() };
        foreach (var property in new[] { "IsMouseOver", "IsSelected", "IsKeyboardFocusWithin" })
            opacity.Bindings.Add(new Binding(property) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridRow), 1) });
        opacity.Bindings.Add(new Binding("IsSelected") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1) });
        SetBinding(OpacityProperty, opacity);
        MouseEnter += (_, _) => InvalidateVisual();
        MouseLeave += (_, _) => InvalidateVisual();
    }
    private sealed class GripOpacity : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            values.Any(value => value is true) ? 1d : 0d;
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (IsMouseOver) dc.DrawRoundedRectangle(Brushes.AliceBlue, null, new Rect(RenderSize), 3, 3);
        var brush = IsMouseOver ? Brushes.DodgerBlue : Brushes.SlateGray;
        for (var y = -1; y <= 1; y++)
            for (var x = 0; x < 2; x++)
                dc.DrawEllipse(brush, null, new Point(ActualWidth / 2 - 2.5 + x * 5, ActualHeight / 2 + y * 5), 1.3, 1.3);
    }
}
