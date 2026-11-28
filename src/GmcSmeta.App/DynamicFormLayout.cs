using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Presentation only: shared form metrics and a scrolling body with independent actions.</summary>
internal static class DynamicFormLayout
{
    internal static void Apply(Window window)
    {
        WorkspaceWindowUi.ApplyChrome(window);
        WindowWorkArea.SetFit(window, true);
    }

    /// <summary>Monitor containing the supplied visual, in its effective DIPs.
    /// Fallback is the primary work area only before a presentation source exists.</summary>
    internal static Size WorkAreaFor(Visual visual)
    {
        var workArea = SystemParameters.WorkArea.Size;
        var handle = (PresentationSource.FromVisual(visual) as HwndSource)?.Handle ?? IntPtr.Zero;
        var monitor = handle == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(handle, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return workArea;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return workArea;
        var dpi = VisualTreeHelper.GetDpi(visual);
        var width = (info.Work.Right - info.Work.Left) / dpi.DpiScaleX;
        var height = (info.Work.Bottom - info.Work.Top) / dpi.DpiScaleY;
        return double.IsFinite(width) && width > 0 && double.IsFinite(height) && height > 0
            ? new Size(width, height) : workArea;
    }

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    internal static void WrapCaption(ContentControl control)
    {
        if (control.Content is not string caption) return;
        AutomationProperties.SetName(control, caption);
        control.Content = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, LineStackingStrategy = LineStackingStrategy.MaxHeight };
    }

    internal static TextBlock Secondary(string text, string? marginKey = null)
    {
        var block = new TextBlock { Text = text };
        block.SetResourceReference(FrameworkElement.StyleProperty, "UiSecondaryText");
        if (marginKey is not null) block.SetResourceReference(FrameworkElement.MarginProperty, marginKey);
        return block;
    }

    internal static void Field(Control control)
    {
        control.SetResourceReference(FrameworkElement.MinHeightProperty, "LayoutFieldMinHeight");
    }

    internal static DockPanel WithFooter(FrameworkElement body, FrameworkElement footer,
        string marginKey = "LayoutFormDialogMargin")
    {
        body.SetResourceReference(FrameworkElement.MarginProperty, "LayoutNoInset");
        var root = new DockPanel { LastChildFill = true };
        root.SetResourceReference(FrameworkElement.MarginProperty, marginKey);
        footer.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFooterGap");
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        return root;
    }

    internal static void StyleActions(Button primary, Button cancel)
    {
        WorkspaceWindowUi.StyleButton(primary, primary: true);
        WorkspaceWindowUi.StyleButton(cancel);
    }
}
