using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Fixed palette only: immutable, shared across repeated cell bindings
/// and total refreshes. Do not cache user/theme-dependent resource values here.</summary>
internal static class CellRenderBrushes
{
    internal static readonly SolidColorBrush Text = Frozen(Color.FromRgb(0x0F, 0x17, 0x2A));
    internal static readonly SolidColorBrush Danger = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    internal static readonly SolidColorBrush Signed = Frozen(Color.FromRgb(0x16, 0x65, 0x34));

    internal static SolidColorBrush FromHex(string hex) =>
        Frozen((Color)ColorConverter.ConvertFromString(hex));

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
