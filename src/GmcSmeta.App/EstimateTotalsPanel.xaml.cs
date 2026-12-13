using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Visual contents of the estimate totals tab; constructed on first access.</summary>
public partial class EstimateTotalsPanel : Grid
{
    private static readonly DependencyPropertyDescriptor ScrollbarVisibility =
        DependencyPropertyDescriptor.FromProperty(ScrollViewer.ComputedHorizontalScrollBarVisibilityProperty, typeof(ScrollViewer));
    private ScrollViewer? _stripViewer;

    public EstimateTotalsPanel()
    {
        InitializeComponent();
        // Keep the horizontal scrollbar strip even while it is empty.
        TotalsGrid.Loaded += (_, _) => ReserveScrollbarStrip(GridViewportOffsets.FindScrollViewer(TotalsGrid));
        TotalsGrid.Unloaded += (_, _) => ReserveScrollbarStrip(null);
    }

    private void ReserveScrollbarStrip(ScrollViewer? viewer)
    {
        if (!ReferenceEquals(_stripViewer, viewer))
        {
            if (_stripViewer is { } prior) ScrollbarVisibility.RemoveValueChanged(prior, UpdateScrollbarStrip);
            _stripViewer = viewer;
            if (viewer is not null) ScrollbarVisibility.AddValueChanged(viewer, UpdateScrollbarStrip);
        }
        if (viewer is not null) UpdateScrollbarStrip(viewer, EventArgs.Empty);
    }

    private void UpdateScrollbarStrip(object? sender, EventArgs e)
    {
        if (_stripViewer is not { } viewer || !ReferenceEquals(sender, viewer)) return;
        var hidden = (double)FindResource("LayoutTotalsScrollbarSizeHint");
        var padding = (Thickness)FindResource("LayoutTotalsTablePadding");
        var strip = viewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible ? 0 : hidden;
        TotalsFrame.Padding = new Thickness(padding.Left, padding.Top, padding.Right, padding.Bottom + strip);
    }
}
