using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Visual contents of the estimate totals tab; constructed on first access.</summary>
public partial class EstimateTotalsPanel : Grid
{
    public EstimateTotalsPanel()
    {
        InitializeComponent();
        // cost_totals_view.py keeps the horizontal scrollbar strip even while it is empty.
        TotalsGrid.Loaded += (_, _) => ReserveScrollbarStrip(FindScrollViewer(TotalsGrid));
    }

    private void ReserveScrollbarStrip(ScrollViewer? viewer)
    {
        if (viewer is null) return;
        var hidden = (double)FindResource("LayoutTotalsScrollbarSizeHint");
        var padding = (Thickness)FindResource("LayoutTotalsTablePadding");
        void Update()
        {
            var strip = viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible ? 0 : hidden;
            TotalsFrame.Padding = new Thickness(padding.Left, padding.Top, padding.Right, padding.Bottom + strip);
        }
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(ScrollViewer.ComputedHorizontalScrollBarVisibilityProperty, typeof(ScrollViewer))
            .AddValueChanged(viewer, (_, _) => Update());
        Update();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }
}
