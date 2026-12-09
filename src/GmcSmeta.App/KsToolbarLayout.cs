using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Keep command groups apart on wide screens; wrap them as complete
/// groups on small windows. Pure presentation, no command or data state.</summary>
internal static class KsToolbarLayout
{
    internal static void Arrange(FrameworkElement? left, FrameworkElement? right, double width, double breakpoint)
    {
        if (left is null || right is null || !double.IsFinite(width) || width <= 0) return;
        var stacked = width < breakpoint;
        Grid.SetColumnSpan(left, stacked ? 2 : 1);
        Grid.SetRow(right, stacked ? 1 : 0);
        Grid.SetColumn(right, stacked ? 0 : 1);
        Grid.SetColumnSpan(right, stacked ? 2 : 1);
        right.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        right.Margin = stacked ? LayoutSpacing.Get("LayoutWrappedToolbarGap") : LayoutSpacing.Get("LayoutToolbarGroupGap");
    }
}
