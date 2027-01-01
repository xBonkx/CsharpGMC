using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Demo;

namespace GmcSmeta.App.Checks;

/// <summary>
/// Paired WPF side of the design acceptance: the real workspace on an isolated demo database with
/// the same documents, states and window size as tools/local-qa/paired_qt_reference.py. Documents
/// are only opened (no business writes); the demo profile must be isolated by the caller.
/// </summary>
internal static class PairedSurfaceDump
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string[] ContractTabs =
    [
        "ContractEstimateTab", "ContractCostsTab", "ContractMaterialsModeTab", "ContractSummaryModeTab",
        "ContractTotalsModeTab", "ContractProcurementTab", "ContractShipmentsTab", "ContractActsTab",
    ];
    private static readonly string[] KpTabs = ["EstimateModeTab", "MaterialsModeTab", "SummaryModeTab", "TotalsModeTab"];

    internal static void Run(string output, string database, int[] documents)
    {
        if (Environment.GetEnvironmentVariable("GMC_A1348_RELEVANCE") == "1")
        {
            NavigationRelevanceMountedChecks.Run(database);
            return; // Local navigation acceptance must never enter Revision/SQL below.
        }
        if (!database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase) || !DemoMode.Active)
            throw new InvalidOperationException("Paired dump runs only in the --demo mode of a GmcSmetaPilot_* database.");
        Directory.CreateDirectory(output);
        var connection = DemoMode.CreateConnectionString(database);
        var revisionBefore = Revision(connection);
        // Maximized is what the owner sees at 1920x1080; the Qt reference is started the same way.
        var window = new MainWindow { ShowInTaskbar = false, WindowState = WindowState.Maximized };
        var states = new Dictionary<string, int>();
        var summary = new Dictionary<string, object?>();
        try
        {
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = Dispatcher.CurrentDispatcher.InvokeAsync<Task<bool>>(
                () => window.InitializeWorkspaceAsync(offerRetry: false)).Task.Unwrap();
            Program.PumpUntil(() => startup.IsCompleted, "paired dump workspace");
            if (!startup.GetAwaiter().GetResult()) throw new InvalidOperationException("Workspace unavailable.");
            Settle(800);
            var sidebar = (FrameworkElement)window.FindName("Sidebar");
            var host = (ContentControl)window.FindName("PageHost");
            var tree = (TreeView)window.FindName("NavigationTree");
            var content = (FrameworkElement)window.Content;
            summary["window"] = new[] { content.ActualWidth, content.ActualHeight };
            summary["focus_on_start"] = (Keyboard.FocusedElement as FrameworkElement)?.Name ?? "none";
            summary["window_icons"] = WindowIcons(new WindowInteropHelper(window).Handle, output);
            states["startup"] = PairedDumpWriter.Dump(content, output, "startup");
            states["startup-sidebar"] = PairedDumpWriter.Dump(sidebar, output, "startup-sidebar");
            foreach (var dpi in new[] { 120, 144 })       // rasters at a given density, not a system DPI switch
                PairedDumpWriter.Capture(sidebar, Path.Combine(output, "startup-sidebar-" + dpi + ".png"), dpi);
            summary["brand_focus"] = ActionStates(window, output, sidebar);

            typeof(MainWindow).GetMethod("ShowHome", Private)!.Invoke(window, null);
            Settle(1500);
            states["home"] = PairedDumpWriter.Dump(host.Content as FrameworkElement ?? host, output, "home");

            foreach (var mode in new[] { "ContractsMode", "KpMode", "ArchiveMode" })
            {
                ((RadioButton)window.FindName(mode)).IsChecked = true;
                Settle(500);
                Expand(tree.Items, window);
                states["sidebar-" + mode] = PairedDumpWriter.Dump(sidebar, output, "sidebar-" + mode);
                Collapse(tree.Items);
                window.UpdateLayout();
                states["sidebar-" + mode + "-collapsed"] = PairedDumpWriter.Dump(sidebar, output, "sidebar-" + mode + "-collapsed");
            }
            ((RadioButton)window.FindName("ContractsMode")).IsChecked = true;
            Settle(400);
            Expand(tree.Items, window);
            var column = (ColumnDefinition)window.FindName("SidebarColumn");
            foreach (var width in new[] { 270d, 420d })
            {
                column.Width = new GridLength(width);
                Settle(400);
                states["sidebar-w" + width] = PairedDumpWriter.Dump(sidebar, output, "sidebar-w" + width);
            }
            column.Width = new GridLength(300);
            Settle(400);

            Matrix(window, sidebar, output, states);

            if (tree.Items.OfType<TreeViewItem>().FirstOrDefault() is { } year && year.Items.OfType<TreeViewItem>().FirstOrDefault() is { } firstObject)
            {
                firstObject.IsSelected = true;
                Settle(1500);
                states["object"] = PairedDumpWriter.Dump(host.Content as FrameworkElement ?? host, output, "object");
                firstObject.IsSelected = false;
            }

            foreach (var id in documents)
            {
                window.RetentionOpen(id);
                Program.PumpUntil(() => host.Content is EstimateView page && page.IsLoaded && page.IsEnabled &&
                    !page.CacheReadOrWriteInProgress, "paired document open " + id);
                Settle(1500);
                var view = (EstimateView)host.Content;
                var documentsField = typeof(MainWindow).GetField("_docs", Private)!.GetValue(window)!;
                var kind = ((System.Collections.IEnumerable)documentsField).OfType<GmcSmeta.Core.Domain.DocRow>()
                    .FirstOrDefault(row => row.Id == id)?.Kind ?? "main";
                states["sidebar-selected-" + kind] = PairedDumpWriter.Dump(sidebar, output, "sidebar-selected-" + kind);
                foreach (var tab in kind == "kp" ? KpTabs : ContractTabs)
                {
                    if (view.FindName(tab) is not RadioButton { IsVisible: true } radio) continue;
                    radio.IsChecked = true;
                    Settle(2200);
                    states["document-" + kind + "-" + tab] = PairedDumpWriter.Dump(view, output, "document-" + kind + "-" + tab);
                }
                window.RetentionClose();
                Settle(400);
            }
        }
        finally { window.Close(); }
        summary["database"] = database;
        summary["documents"] = documents;
        summary["states"] = states;
        summary["revision_before"] = revisionBefore;
        summary["revision_after"] = Revision(connection);
        PairedDumpWriter.Write(output, "paired.json", summary);
        Console.WriteLine("PASS paired WPF dump: " + string.Join(", ", states.Select(pair => pair.Key + "=" + pair.Value)));
    }

    /// <summary>
    /// The «Из Excel» button in hover/pressed/disabled and the brand with its keyboard frame. Mouse
    /// and press states are the real read-only properties set through their keys: the isolated
    /// desktop has no input, and no cursor of the owner is moved.
    /// </summary>
    private static object ActionStates(MainWindow window, string output, FrameworkElement sidebar)
    {
        var import = (Button)window.FindName("SidebarImportButton");
        var brand = (Button)window.FindName("SidebarBrandButton");
        var cases = new (string State, Action Enter, Action Leave)[]
        {
            ("normal", () => { }, () => { }),
            ("hover", () => Force(import, "IsMouseOverPropertyKey", true), () => Force(import, "IsMouseOverPropertyKey", false)),
            ("pressed", () => Force(import, "IsPressedPropertyKey", true), () => Force(import, "IsPressedPropertyKey", false)),
            ("disabled", () => import.SetCurrentValue(UIElement.IsEnabledProperty, false),
                () => import.SetCurrentValue(UIElement.IsEnabledProperty, true)),
            ("focus", () =>
            {
                import.Focus();
                ShowFocusVisual(import);
            }, () => Keyboard.ClearFocus()),
        };
        foreach (var item in cases)
        {
            item.Enter();
            window.UpdateLayout();
            PairedDumpWriter.Dump(import, output, "action-import-" + item.State);
            PairedDumpWriter.Capture(sidebar, Path.Combine(output, "sidebar-import-" + item.State + ".png"));
            item.Leave();
            window.UpdateLayout();
        }
        brand.Focus();
        ShowFocusVisual(brand);
        // The keyboard frame is an adorner of the window, not part of the sidebar subtree, and keyboard
        // focus itself cannot be established on an inactive desktop. Mount the frame the way the
        // framework does after keyboard traversal (same layer, same FocusVisualStyle template) and
        // capture the root that owns the layer.
        var layer = AdornerLayer.GetAdornerLayer(brand) ?? throw new InvalidOperationException("No adorner layer.");
        var mounted = (layer.GetAdorners(brand)?.Length ?? 0) == 0;
        if (mounted)
        {
            MountFocusVisual(layer, brand);
            window.UpdateLayout();
        }
        var root = (FrameworkElement)VisualTreeHelper.GetParent(layer);
        var frame = brand.TransformToAncestor(root).TransformBounds(new Rect(brand.RenderSize));
        PairedDumpWriter.Capture(root, Path.Combine(output, "window-brand-keyboardfocus.png"));
        foreach (var adorner in layer.GetAdorners(brand) ?? [])
            layer.Remove(adorner);
        Keyboard.ClearFocus();
        return new { rect = new[] { frame.X, frame.Y, frame.Width, frame.Height }, mounted, adorners = 1 };
    }

    internal static void MountFocusVisual(AdornerLayer layer, FrameworkElement control)
    {
        var template = (ControlTemplate)((Style)control.FocusVisualStyle).Setters.OfType<Setter>()
            .First(setter => setter.Property == Control.TemplateProperty).Value;
        layer.Add(new FrameAdorner(control, new Control { Template = template, IsTabStop = false, Focusable = false, IsHitTestVisible = false }));
    }

    /// <summary>Lays a focus visual out over its element exactly like the framework adorner does.</summary>
    private sealed class FrameAdorner(UIElement adorned, UIElement child) : Adorner(adorned)
    {
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => child;
        protected override Size MeasureOverride(Size availableSize)
        {
            child.Measure(availableSize);
            return AdornedElement.RenderSize;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            child.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }

    internal static void Force(FrameworkElement element, string keyName, object value)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var field = typeof(UIElement).GetField(keyName, flags) ?? typeof(ButtonBase).GetField(keyName, flags)
            ?? throw new MissingFieldException(keyName);
        element.SetValue((DependencyPropertyKey)field.GetValue(null)!, value);
    }

    /// <summary>The frame WPF draws after keyboard traversal; the parameterless method reads the focus.</summary>
    internal static void ShowFocusVisual(FrameworkElement element)
    {
        if (!element.IsKeyboardFocused) throw new InvalidOperationException("Focus visual needs keyboard focus: " + element.Name);
        typeof(KeyboardNavigation).GetMethod("ShowFocusVisual", BindingFlags.Static | BindingFlags.NonPublic)
            ?.Invoke(null, null);
    }

    /// <summary>Icons the shell reads from the real window: what the title, Alt+Tab and the taskbar show.</summary>
    private static Dictionary<string, object?> WindowIcons(IntPtr window, string output)
    {
        var result = new Dictionary<string, object?>();
        foreach (var (name, kind) in new[] { ("small", 0), ("small2", 2), ("big", 1) })
        {
            var icon = SendMessage(window, 0x007F, (IntPtr)kind, IntPtr.Zero);   // WM_GETICON
            result[name] = icon == IntPtr.Zero ? null : IconSize(icon);
            if (icon == IntPtr.Zero) continue;
            // The pixels as the shell gets them, for the pairwise comparison with the Qt window.
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = File.Create(Path.Combine(output, $"window-icon-{name}.png"));
            encoder.Save(stream);
        }
        return result;
    }

    private static int[]? IconSize(IntPtr icon)
    {
        if (!GetIconInfo(icon, out var info)) return null;
        var bitmap = Marshal.AllocHGlobal(Marshal.SizeOf<BitmapHeader>());
        int[]? size = null;
        try
        {
            if (GetObject(info.ColorBitmap, Marshal.SizeOf<BitmapHeader>(), bitmap) != 0)
            {
                var header = Marshal.PtrToStructure<BitmapHeader>(bitmap);
                size = [header.Width, Math.Abs(header.Height)];
            }
        }
        finally
        {
            Marshal.FreeHGlobal(bitmap);
            DeleteObject(info.ColorBitmap);   // GetIconInfo creates copies; the window keeps its own icon
            DeleteObject(info.MaskBitmap);
        }
        return size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool Icon;
        public int X, Y;
        public IntPtr MaskBitmap, ColorBitmap;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPerPixel;
        public int SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr handle, int size, IntPtr buffer);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    /// <summary>
    /// NAV-20: the shared synthetic matrix (tools/local-qa/navigation_matrix.json) through the real tree
    /// at three widths and in three modes, with the same selections as the Qt reference: the year, the
    /// first object and the deepest document. The workspace rows are swapped in memory only: selection
    /// handlers stay off while the matrix is shown, so no document is opened and nothing is written.
    /// </summary>
    private static void Matrix(MainWindow window, FrameworkElement sidebar, string output, IDictionary<string, int> states)
    {
        var objects = (List<ObjectRow>)typeof(MainWindow).GetField("_objects", Private)!.GetValue(window)!;
        var docs = (List<DocRow>)typeof(MainWindow).GetField("_docs", Private)!.GetValue(window)!;
        var ready = typeof(MainWindow).GetField("_ready", Private)!;
        var refresh = typeof(MainWindow).GetMethod("RefreshNavigation", Private)!;
        var wasReady = (bool)ready.GetValue(window)!;
        var realObjects = objects.ToList();
        var realDocs = docs.ToList();
        var tree = (TreeView)window.FindName("NavigationTree");
        var column = (ColumnDefinition)window.FindName("SidebarColumn");
        objects.Clear();
        docs.Clear();
        NavigationSurfaceChecks.Seed(window);
        ready.SetValue(window, false);
        try
        {
            foreach (var width in new[] { 270, 300, 420 })
            {
                column.Width = new GridLength(width);
                foreach (var (mode, label) in new[] { ("ContractsMode", "contracts"), ("KpMode", "kp"), ("ArchiveMode", "archive") })
                {
                    ((RadioButton)window.FindName(mode)).IsChecked = true;   // its Checked handler is off while not ready
                    refresh.Invoke(window, null);
                    Expand(tree.Items, window);
                    window.UpdateLayout();
                    var name = "matrix-" + label + "-" + width;
                    states[name] = PairedDumpWriter.Dump(sidebar, output, name);
                    var year = tree.Items.OfType<TreeViewItem>().First();
                    var group = year.Items.OfType<TreeViewItem>().FirstOrDefault();
                    var deep = Rows(tree.Items).FirstOrDefault(node => node.Tag is DocRow { Id: 4 }) ?? LastLeaf(group);
                    foreach (var (suffix, node) in new[] { ("selected", year), ("selected-object", group), ("selected-deep", deep) })
                    {
                        if (node is null) continue;
                        node.IsSelected = true;
                        window.UpdateLayout();
                        states[name + "-" + suffix] = PairedDumpWriter.Dump(sidebar, output, name + "-" + suffix);
                        node.IsSelected = false;
                    }
                    if (width != 300) continue;
                    Collapse(tree.Items);
                    window.UpdateLayout();
                    states[name + "-collapsed"] = PairedDumpWriter.Dump(sidebar, output, name + "-collapsed");
                }
            }
        }
        finally
        {
            objects.Clear(); objects.AddRange(realObjects);
            docs.Clear(); docs.AddRange(realDocs);
            ((RadioButton)window.FindName("ContractsMode")).IsChecked = true;
            column.Width = new GridLength(300);
            ready.SetValue(window, wasReady);
            refresh.Invoke(window, null);
            Expand(tree.Items, window);
        }
    }

    private static IEnumerable<TreeViewItem> Rows(ItemCollection items)
    {
        foreach (var node in items.OfType<TreeViewItem>())
        {
            yield return node;
            foreach (var nested in Rows(node.Items)) yield return nested;
        }
    }

    private static TreeViewItem? LastLeaf(TreeViewItem? node)
    {
        while (node?.Items.OfType<TreeViewItem>().FirstOrDefault() is { } last) node = last;
        return node;
    }

    private static string? Revision(string connection)
    {
        using var read = SqlServerDatabase.Open(connection);
        return SqlServerDatabase.Revision(read);
    }

    private static void Expand(ItemCollection items, MainWindow window)
    {
        foreach (var node in items.OfType<TreeViewItem>().ToArray())
        {
            node.IsExpanded = true;
            window.UpdateLayout();       // lazy branches publish their children on the Expanded event
            Expand(node.Items, window);
        }
    }

    private static void Collapse(ItemCollection items)
    {
        foreach (var node in items.OfType<TreeViewItem>().ToArray())
        {
            node.IsExpanded = false;
            Collapse(node.Items);
        }
    }

    /// <summary>Keep pumping the dispatcher so asynchronous loads finish before measuring.</summary>
    private static void Settle(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
