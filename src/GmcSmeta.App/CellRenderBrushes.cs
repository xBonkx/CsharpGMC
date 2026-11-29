using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Fixed palette only: immutable, shared across repeated cell bindings
/// and total refreshes. Do not cache user/theme-dependent resource values here.</summary>
internal static class CellRenderBrushes
{
    internal static readonly SolidColorBrush Text = Frozen(0x0F, 0x17, 0x2A);
    internal static readonly SolidColorBrush Danger = Frozen(0xDC, 0x26, 0x26);
    internal static readonly SolidColorBrush Signed = Frozen(0x16, 0x65, 0x34);

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
