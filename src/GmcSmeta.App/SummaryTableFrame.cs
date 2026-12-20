using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>A single rounded table border. WPF Border does not clip its child
/// to CornerRadius by default, so use a matching outer clip on resize.</summary>
public sealed class SummaryTableFrame : Border
{
    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var size = base.ArrangeOverride(arrangeSize);
        // Loaded can run while the estimate tab is collapsed. Only a real layout
        // supplies clip bounds; never replace the last usable clip with a zero rect.
        if (size.Width > 0 && size.Height > 0)
        {
            var radius = Math.Min(CornerRadius.TopLeft, Math.Min(size.Width, size.Height) / 2);
            if (Clip is not RectangleGeometry current || current.Rect.Size != size || current.RadiusX != radius)
            {
                var geometry = new RectangleGeometry(new Rect(size), radius, radius);
                geometry.Freeze();
                Clip = geometry;
            }
        }
        return size;
    }
}
