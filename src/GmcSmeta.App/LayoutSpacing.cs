using System.Windows;

namespace GmcSmeta.App;

/// <summary>Shared logical-DIP resources for code-created controls. Use the same
/// semantic roles as XAML; no DPI scaling here (WPF owns that conversion).</summary>
internal static class LayoutSpacing
{
    internal static Thickness Get(string key) => (Thickness)Application.Current.FindResource(key);
}
