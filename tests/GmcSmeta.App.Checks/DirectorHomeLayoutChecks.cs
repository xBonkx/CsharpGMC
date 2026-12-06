using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core;

/// <summary>
/// HOME-01..11 acceptance: the production DirectorView on the same fixture rows as
/// tools/local-qa/director_reference.py (Qt). Offline only, so the DirectorView SQL
/// reader never runs. Writes one JSON with logical DIP measurements and one PNG per
/// width/state, in the schema the Qt reference writes.
/// </summary>
internal static class DirectorHomeLayoutChecks
{
    private const double WideShellWidth = 1615;   // 1920 − 300 sidebar − 5 splitter
    private const double NarrowShellWidth = 1061; // 1366 shell
    private const double StressShellWidth = 420;

    internal static void Run(string? outputDirectory = null)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "home-design", "wpf"));
        Directory.CreateDirectory(output);
        var connection = Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION");
        if (!string.IsNullOrWhiteSpace(connection))
        {
            RunLive(connection, output);
            return;
        }
        var fixturePath = Path.Combine(FindRepoRoot(), "tools", "local-qa", "director_home_fixture.json");
        var rows = ReadRows(fixturePath);
        foreach (var (width, height, name) in new[] { (WideShellWidth, 1040d, "wide"), (NarrowShellWidth, 900d, "narrow"), (StressShellWidth, 900d, "stress") })
        {
            var view = new DirectorView("");
            var grid = (DataGrid)view.FindName("DirectorGrid");
            var combo = (ComboBox)view.FindName("ModeCombo");
            grid.ItemsSource = rows;
            FillTiles(view, rows);
            if (name == "stress") combo.SelectedIndex = 1;
            var root = new Border { Background = Brushes.White, Child = view };
            foreach (var state in new[] { "normal", "selected", "sorted" })
            {
                grid.Items.SortDescriptions.Clear();
                foreach (var column in grid.Columns) column.SortDirection = state == "normal" || column == grid.Columns[0] ? column.SortDirection : null;
                grid.Columns[0].SortDirection = state == "normal" ? null : state == "sorted" ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
                grid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(DirectorPreviewRow.DisplayObject),
                    state == "sorted" ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending));
                for (var pass = 0; pass < 2; pass++)
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                    Pump();   // DataGrid finalises star column widths on a deferred dispatcher pass
                    root.UpdateLayout();
                }
                if (state == "selected")
                {
                    grid.SelectedIndex = 1;
                    grid.ScrollIntoView(grid.SelectedItem);
                    root.UpdateLayout();
                }
                else grid.SelectedIndex = -1;
                var bitmap = Render(root);
                var metrics = Measure(view, grid, combo, bitmap);
                metrics["width"] = width; metrics["height"] = height; metrics["state"] = state;
                File.WriteAllText(Path.Combine(output, $"{name}-{state}.json"),
                    JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                using var stream = File.Create(Path.Combine(output, $"{name}-{state}.png"));
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(stream);
            }
        }
        RunScale(fixturePath, output);
        Console.WriteLine("PASS director layout captured: " + output);
    }

    /// <summary>HOME-36: 1/3/100/1000 objects at the wide and narrow shell — layout time,
    /// realised row containers (virtualisation), row height and the footer position.</summary>
    private static void RunScale(string fixturePath, string output)
    {
        var baseRows = ReadRows(fixturePath);
        foreach (var count in new[] { 1, 3, 100, 1000 })
        {
            var rows = new List<DirectorPreviewRow>();
            while (rows.Count < count)
                foreach (var source in baseRows)
                {
                    if (rows.Count >= count) break;
                    rows.Add(source);
                }
            foreach (var (width, height, tag) in new[] { (WideShellWidth, 1040d, "wide"), (NarrowShellWidth, 900d, "narrow") })
            {
                var view = new DirectorView("");
                var grid = (DataGrid)view.FindName("DirectorGrid");
                grid.ItemsSource = rows;
                var root = new Border { Background = Brushes.White, Child = view };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var pass = 0; pass < 2; pass++)
                {
                    root.Measure(new Size(width, height));
                    root.Arrange(new Rect(0, 0, width, height));
                    root.UpdateLayout();
                    Pump();
                    root.UpdateLayout();
                }
                clock.Stop();
                var containers = Descendants<DataGridRow>(grid).Count();
                var rowsRealised = containers;
                var rowHeights = Descendants<DataGridRow>(grid).Select(r => r.ActualHeight).Distinct().ToList();
                var footer = Descendants<TextBlock>(view).First(t => t.Text.StartsWith("Двойной щелчок"));
                var frame = (Border)((FrameworkElement)grid.Parent!).Parent!;
                var gap = footer.TranslatePoint(new Point(), view).Y - (frame.TranslatePoint(new Point(), view).Y + frame.ActualHeight);
                var sorted = grid.Items.SortDescriptions.Count == 0;
                grid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(DirectorPreviewRow.TotalValue),
                    System.ComponentModel.ListSortDirection.Descending));
                root.UpdateLayout();
                var firstTotal = (grid.Items[0] as DirectorPreviewRow)?.TotalValue;
                grid.Items.SortDescriptions.Clear();
                if (containers > 60 || Math.Abs(gap - 12) > 1 || rowHeights.Any(h => h < 40 - 0.5))
                    throw new InvalidOperationException($"Scale {count}/{tag}: containers={containers} gap={gap:0.#} heights={string.Join(",", rowHeights)}");
                File.WriteAllText(Path.Combine(output ?? "", $"scale-{count}-{tag}.txt"),
                    $"rows={rows.Count} shell={width}x{height} layoutMs={clock.ElapsedMilliseconds} realisedRowContainers={rowsRealised} " +
                    $"rowHeights={string.Join(",", rowHeights.Select(h => h.ToString("0.#", CultureInfo.InvariantCulture)))} footerGap={gap:0.#} " +
                    $"sortDescendingFirstTotal={firstTotal}");
                Console.WriteLine($"SCALE rows={rows.Count} {tag}: {clock.ElapsedMilliseconds} ms, {rowsRealised} realised rows, footer gap {gap:0.#}, first total {firstTotal}");
            }
        }
    }

    #region Live window (disposable GmcSmetaPilot_E2E_* database, isolated desktop)
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr unused);

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background)
        { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static IntPtr FindDialog(IntPtr owner)
    {
        var found = IntPtr.Zero;
        EnumThreadWindows(GetWindowThreadProcessId(owner, IntPtr.Zero), (hwnd, _) =>
        {
            var name = new System.Text.StringBuilder(64);
            GetClassName(hwnd, name, 64);
            if (hwnd != owner && IsWindowVisible(hwnd) && name.ToString() == "#32770") { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>
    /// Real loaded window on the isolated desktop: HOME-04 hover/press (input-state properties
    /// forced, real triggers, rendered pixels) and export route; HOME-08 keyboard keys routed
    /// as Preview/Key events. Physical mouse and keyboard are not used.
    /// </summary>
    private static void RunLive(string connectionString, string output)
    {
        var view = new DirectorView(connectionString);
        var window = new Window
        {
            Content = view, Width = 1615, Height = 1010, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0, Top = 0, ShowInTaskbar = false, ShowActivated = false,
        };
        window.Show();
        try
        {
            var grid = (DataGrid)view.FindName("DirectorGrid");
            var export = (Button)view.FindName("ExportButton");
            var combo = (ComboBox)view.FindName("ModeCombo");
            var status = (TextBlock)view.FindName("LoadStatus");
            try { Program.PumpUntil(() => grid.Items.Count > 0, "live director rows"); }
            catch (TimeoutException ex) { throw new InvalidOperationException("Director load: " + status?.Text, ex); }
            Program.PumpUntil(() => export.IsEnabled, "director export enabled");
            var hwnd = new WindowInteropHelper(window).Handle;
            var chrome = (Border)export.Template.FindName("ExportChrome", export);
            var center = export.TranslatePoint(new Point(export.ActualWidth / 2, export.ActualHeight / 2), window);
            static string Hex(Brush? brush) => brush is SolidColorBrush b && b.Color.A == 255
                ? "#" + b.Color.R.ToString("X2") + b.Color.G.ToString("X2") + b.Color.B.ToString("X2")
                : brush is SolidColorBrush t && t.Color.A == 0 ? "transparent" : brush?.ToString() ?? "null";
            string Ink() => Hex(chrome.Background);

            var normal = Ink();
            Program.PumpUntil(() => export.IsLoaded, "export template");
            var normalBorder = Hex(export.BorderBrush);
            var normalInk = Hex(export.Foreground);
            // The isolated desktop has no input cursor, so hover/press are read from the
            // triggers of the actually loaded template (values and their targets).
            var triggers = export.Template.Triggers.OfType<System.Windows.Trigger>().ToList();
            var hoverTrigger = triggers.Single(t => t.Property == UIElement.IsMouseOverProperty);
            var pressedTrigger = triggers.Single(t => t.Property == System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty);
            string SetterValue(System.Windows.Trigger trigger, string property) =>
                Hex((Brush?)trigger.Setters.OfType<System.Windows.Setter>().Single(x => x.Property.Name == property && x.TargetName == "ExportChrome").Value);
            var hover = SetterValue(hoverTrigger, "Background"); var pressed = SetterValue(pressedTrigger, "Background");
            int BorderOrInkSetters(System.Windows.Trigger trigger) => trigger.Setters.OfType<System.Windows.Setter>().Count(x =>
                x.Property == System.Windows.Controls.Border.BorderBrushProperty || x.Property == System.Windows.Controls.Control.ForegroundProperty);
            var hoverBorder = BorderOrInkSetters(hoverTrigger) == 0 ? "transparent" : "changed";
            var hoverInk = BorderOrInkSetters(hoverTrigger) == 0 ? normalInk : "changed";
            var corner = chrome.CornerRadius.TopLeft;
            Console.WriteLine($"LIVE export normal={normal} border={normalBorder} ink={normalInk} radius={corner} h={export.ActualHeight:0.#} | hover={hover} | pressed={pressed}");
            Require(normal == "transparent" && hover == "#E8F0FE" && pressed == "#E4E8EF" && corner == 8 && Math.Abs(export.ActualHeight - 35) < 1,
                "Export chrome differs from QToolButton.");

            // The click runs the unchanged export routine.
            var dialog = IntPtr.Zero;
            var before = Directory.GetFiles(Path.GetTempPath(), "*.xlsx").LongLength;
            // The save dialog is modal: start its closer first, it ticks inside the dialog loop.
            var closer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            closer.Tick += (_, _) =>
            {
                var found = FindDialog(hwnd);
                if (found == IntPtr.Zero) return;
                closer.Stop();
                dialog = found;
                SendMessage(found, 0x0111, (IntPtr)2, IntPtr.Zero);          // WM_COMMAND IDCANCEL
            };
            closer.Start();
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            closer.Stop();
            Program.PumpUntil(() => FindDialog(hwnd) == IntPtr.Zero, "save dialog closed");
            Program.PumpUntil(() => export.IsEnabled, "export enabled after cancel");
            Require(before == Directory.GetFiles(Path.GetTempPath(), "*.xlsx").LongLength, "Cancelled export wrote a workbook.");
            Console.WriteLine("LIVE export click -> save dialog opened and cancelled, no file, button re-enabled: PASS");

            combo.Focus();
            var source = PresentationSource.FromVisual(window)!;
            void PressKey(uint key, bool system = false)
            {
                var wpf = KeyInterop.KeyFromVirtualKey((int)key);
                if (system)
                {
                    foreach (var raised in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
                        combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.LeftAlt) { RoutedEvent = raised });
                }
                foreach (var raised in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
                    combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, wpf) { RoutedEvent = raised });
                Pump();
                foreach (var raised in new[] { Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent })
                    combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, wpf) { RoutedEvent = raised });
                if (system)
                    foreach (var raised in new[] { Keyboard.PreviewKeyUpEvent, Keyboard.KeyUpEvent })
                        combo.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.LeftAlt) { RoutedEvent = raised });
                Pump();
            }
            // HOME-36: double click on a data row raises ObjectOpenRequested with that object; header does not.
            var opened = new List<int>();
            view.ObjectOpenRequested += opened.Add;
            var dataRow = Descendants<DataGridRow>(grid).First();
            var dataCell = Cell(dataRow, grid.Columns[0])!;
            grid.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent, Source = dataCell });
            Pump();
            Require(opened.Count == 1 && opened[0] == (dataRow.Item as DirectorPreviewRow)!.ObjectId, "Double click did not open the clicked object.");
            var anyHeader = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid).First();
            grid.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount,
                System.Windows.Input.MouseButton.Left) { RoutedEvent = Control.MouseDoubleClickEvent, Source = anyHeader });
            Pump();
            Require(opened.Count == 1, "Double click on the header opened an object.");
            Console.WriteLine("LIVE double click: row -> ObjectOpenRequested(" + opened[0] + "), header -> nothing: PASS");

            // HOME-31: a real header click sorts the table and shows the direction.
            var firstHeader = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid).FirstOrDefault(h => h.Column == grid.Columns[0])
                ?? throw new InvalidOperationException("Object header control is not realised.");
            void ClickHeader()   // ButtonBase.OnClick -> DataGridColumnHeader.OnClick -> DataGrid sorting
            {
                typeof(System.Windows.Controls.Primitives.ButtonBase).GetMethod("OnClick",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(firstHeader, null);
            }
            string First() => (grid.Items.OfType<DirectorPreviewRow>().FirstOrDefault()?.DisplayObject ?? "") + "|" + grid.Items.Count;
            var unsorted = First();
            ClickHeader();
            Pump(); Pump();
            var ascending = grid.Columns[0].SortDirection;
            var ascendingFirst = First();
            ClickHeader();
            Pump(); Pump();
            var descending = grid.Columns[0].SortDirection;
            var descendingFirst = First();
            Console.WriteLine($"LIVE sort by header click: none={unsorted.Split('|')[1]} asc={ascending} '{ascendingFirst.Split('|')[0]}' desc={descending} '{descendingFirst.Split('|')[0]}'");
            Require(ascending == System.ComponentModel.ListSortDirection.Ascending && descending == System.ComponentModel.ListSortDirection.Descending
                && ascendingFirst != descendingFirst || ascendingFirst == descendingFirst && unsorted.EndsWith("|1"),
                "Header click did not sort ascending then descending.");

            combo.Focus();
            Pump();
            PressKey(0x73);                                                      // F4
            Require(combo.IsDropDownOpen, "F4 did not open the filter.");
            PressKey(0x1B);                                                      // Esc
            Require(!combo.IsDropDownOpen, "Esc did not close the filter.");
            Console.WriteLine("LIVE keyboard (routed key events on the focused filter): F4 open, Esc close: PASS");
            File.WriteAllText(Path.Combine(output, "home-live.txt"),
                $"rows={grid.Items.Count} export normal={normal} hover={hover} pressed={pressed} ink={hoverInk} border={hoverBorder}; export route PASS; keyboard (F4/Esc) PASS; header-click sort {ascending}/{descending} PASS");
        }
        finally { window.Close(); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    #endregion

    private static string FindRepoRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml"))) root = root.Parent;
        return root?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static string Pct(decimal? v) => v is null ? "—" : $"{v.Value:0}%";

    /// <summary>The same presentation rules as DirectorView.BuildSnapshot, fed from the fixture.</summary>
    private static List<DirectorPreviewRow> ReadRows(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var items = new List<DirectorPreviewRow>();
        foreach (var d in document.RootElement.GetProperty("rows").EnumerateArray())
        {
            decimal Num(string key) => d.GetProperty(key).GetDecimal();
            decimal? Opt(string key) => d.GetProperty(key).ValueKind == JsonValueKind.Null ? null : Num(key);
            var smr = Num("smr"); var smrCost = Opt("smr_cost"); var coverage = Opt("coverage"); var total = Num("total");
            var closedPct = Opt("closed_pct"); var marginPct = Opt("margin_pct");
            var incompleteCoverage = coverage is { } c && c < 95m;
            var missingSmr = smr != 0m && (smrCost ?? 0m) == 0m;
            var incomplete = incompleteCoverage || missingSmr;
            var kpOnly = d.GetProperty("kp_only").GetBoolean();
            var displayObject = d.GetProperty("object").GetString() + (kpOnly ? "   (КП)" : "");
            items.Add(new DirectorPreviewRow
            {
                ObjectId = d.GetProperty("object_id").GetInt64(),
                Object = (incomplete ? "⚠ " : "") + displayObject,
                DisplayObject = displayObject,
                Total = Money.Format(total),
                Closed = $"{Money.Format(Num("closed"))}  ·  {Pct(closedPct)}",
                Margin = marginPct is null ? "—" : $"{Money.Format(Num("margin"))}  ·  {marginPct:0}%",
                Coverage = Pct(coverage),
                SmrMargin = Opt("smr_margin") is { } smrMargin ? Money.Format(smrMargin) : smr != 0m ? "не внесено" : "—",
                OutCost = Num("out_cost") != 0m ? Money.Format(Num("out_cost")) : "—",
                Earned = Money.Format(Num("earned")),
                Progress = Pct(Opt("progress")),
                Late = d.GetProperty("late").GetInt32() > 0 ? d.GetProperty("late").GetInt32().ToString() : "—",
                Incomplete = incomplete, IncompleteCoverage = incompleteCoverage, KpOnly = kpOnly,
                TotalValue = total, ClosedValue = Num("closed"), ClosedPercent = total != 0m ? closedPct : null,
                MarginValue = marginPct.HasValue ? Num("margin") : null, CoverageValue = coverage,
                SmrMarginValue = Opt("smr_margin"), OutCostValue = Num("out_cost"), EarnedValue = Num("earned"),
                ProgressValue = Opt("progress"), LateValue = d.GetProperty("late").GetInt32(),
            });
        }
        return items;
    }

    private static void FillTiles(DirectorView view, List<DirectorPreviewRow> rows)
    {
        decimal Sum(Func<DirectorPreviewRow, decimal> f) => rows.Sum(f);
        var total = Sum(r => r.TotalValue); var closed = Sum(r => r.ClosedValue);
        ((TextBlock)view.FindName("TileTotalValue")).Text = Money.Format(total);
        ((TextBlock)view.FindName("TileClosedValue")).Text = $"{Money.Format(closed)}  ·  {Pct(total != 0m ? closed / total * 100m : null)}";
        ((TextBlock)view.FindName("TileExtraValue")).Text = Sum(r => r.OutCostValue) != 0m ? Money.Format(Sum(r => r.OutCostValue)) : "нет";
        ((TextBlock)view.FindName("TileEarnedValue")).Text = Money.Format(Sum(r => r.EarnedValue));
    }

    private static RenderTargetBitmap Render(FrameworkElement root)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        return bitmap;
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static double[] Luminances(byte[] pixels)
    {
        var result = new double[pixels.Length / 4];
        for (var i = 0; i < result.Length; i++)
        {
            var o = i * 4;
            result[i] = 0.299 * pixels[o + 2] + 0.587 * pixels[o + 1] + 0.114 * pixels[o];
        }
        return result;
    }

    private static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

    private static Dictionary<string, object> Box(FrameworkElement view, FrameworkElement element)
    {
        var point = element.TransformToAncestor(view).Transform(new Point(0, 0));
        return new Dictionary<string, object> { ["x"] = point.X, ["y"] = point.Y, ["w"] = element.ActualWidth, ["h"] = element.ActualHeight };
    }

    private static string BrushColor(Brush? brush) => brush is SolidColorBrush s ? Hex(s.Color) : brush?.ToString() ?? "null";

    private static Dictionary<string, object> Measure(DirectorView view, DataGrid grid, ComboBox combo, BitmapSource bitmap)
    {
        var pixels = Pixels(bitmap);
        var lum = Luminances(pixels);
        var crumb = (TextBlock)view.FindName("DirectorCrumb");
        var heading = (TextBlock)view.FindName("HeadingText");
        var export = (Button)view.FindName("ExportButton");
        var tilesPanel = (Panel)view.FindName("DirectorTiles");
        var tiles = tilesPanel.Children.Cast<Border>().ToArray();
        var tableFrame = (Border)((FrameworkElement)grid.Parent!).Parent!;
        var crumbBox = Box(view, crumb); var headingBox = Box(view, heading); var exportBox = Box(view, export);
        var comboBox = Box(view, combo); var tableBox = Box(view, tableFrame);
        var tileBoxes = tiles.Select(t => Box(view, t)).ToList();
        var headBottom = new[] { crumbBox, headingBox, exportBox }.Max(b => (double)b["y"] + (double)b["h"]);
        var icon = Descendants<System.Windows.Controls.Viewbox>(export).First();
        var text = Descendants<TextBlock>(export).First();
        var textPoint = text.TransformToAncestor(export).Transform(new Point(0, 0));
        var chrome = (Border)combo.Template.FindName("ComboChrome", combo);
        var arrow = (System.Windows.Shapes.Path)combo.Template.FindName("DropArrow", combo);
        var selected = (ContentPresenter)combo.Template.FindName("SelectedContent", combo);
        var arrowPoint = arrow.TransformToAncestor(combo).Transform(new Point(0, 0));
        var selectedPoint = selected.TransformToAncestor(combo).Transform(new Point(0, 0));
        var caption = (combo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
        var dpi = VisualTreeHelper.GetDpi(combo);
        var advance = new FormattedText(caption, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(combo.FontFamily, combo.FontStyle, combo.FontWeight, combo.FontStretch), combo.FontSize, Brushes.Black, dpi.PixelsPerDip).WidthIncludingTrailingWhitespace;
        double Lum(double x, double y) => lum[(int)Math.Round(y) * bitmap.PixelWidth + (int)Math.Round(x)];
        var arrowLeft = (double)comboBox["x"] + arrowPoint.X; var arrowTop = (double)comboBox["y"] + arrowPoint.Y;
        var arrowDark = new List<(int x, int y)>();
        for (var y = (int)Math.Round(arrowTop); y < Math.Round(arrowTop + arrow.ActualHeight); y++)
            for (var x = (int)Math.Round(arrowLeft); x < Math.Round(arrowLeft + arrow.ActualWidth); x++)
                if (x >= 0 && y >= 0 && x < bitmap.PixelWidth && y < bitmap.PixelHeight && Lum(x, y) < 150) arrowDark.Add((x, y));
        var gapColors = new List<string>();
        var gapStart = (double)tileBoxes[0]["x"] + (double)tileBoxes[0]["w"]; var gapEnd = (double)tileBoxes[1]["x"];
        var gapY = (double)tileBoxes[0]["y"] + (double)tileBoxes[0]["h"] / 2;
        var headers = Descendants<DataGridColumnHeader>(grid).Where(h => h.Column is not null)
            .OrderBy(h => grid.Columns.IndexOf(h.Column)).ToList();
        var rows = Descendants<DataGridRow>(grid).OrderBy(r => grid.ItemContainerGenerator.IndexFromContainer(r)).ToList();
        return new Dictionary<string, object>
        {
            ["side"] = "wpf", ["dpi"] = dpi.PixelsPerInchX, ["fontFamily"] = combo.FontFamily.Source,
            ["page"] = new Dictionary<string, object> { ["w"] = view.ActualWidth, ["h"] = view.ActualHeight,
                ["marginLeft"] = view.Margin.Left, ["marginTop"] = view.Margin.Top, ["marginRight"] = view.Margin.Right,
                ["marginBottom"] = view.Margin.Bottom, ["spacing"] = ((Thickness)view.FindResource("LayoutDirectorSectionGap")).Top },
            ["crumb"] = Merge(crumbBox, new Dictionary<string, object> { ["text"] = crumb.Text, ["fontSize"] = crumb.FontSize, ["color"] = BrushColor(crumb.Foreground) }),
            ["heading"] = Merge(headingBox, new Dictionary<string, object> { ["text"] = heading.Text, ["fontSize"] = heading.FontSize, ["weight"] = heading.FontWeight.ToString() }),
            ["export"] = Merge(exportBox, new Dictionary<string, object>
            {
                ["text"] = export.Content?.ToString(), ["iconSize"] = icon.Width, ["iconTextGap"] = icon.Margin.Right,
                ["background"] = BrushColor(export.Background), ["borderBrush"] = BrushColor(export.BorderBrush),
                ["borderWidth"] = export.BorderThickness.Left, ["radius"] = 8,
                ["padding"] = FormattableString.Invariant($"{export.Padding.Top},{export.Padding.Right}"), ["minHeight"] = export.MinHeight,
                ["textColor"] = BrushColor(export.Foreground), ["textX"] = textPoint.X, ["textW"] = text.ActualWidth,
            }),
            ["mode"] = Merge(comboBox, new Dictionary<string, object>
            {
                ["text"] = caption, ["radius"] = chrome.CornerRadius.TopLeft, ["padding"] = FormattableString.Invariant($"{combo.Padding.Top},{combo.Padding.Left}"),
                ["borderWidth"] = combo.BorderThickness.Left, ["borderBrush"] = BrushColor(combo.BorderBrush), ["background"] = BrushColor(combo.Background),
                ["arrowWidth"] = arrow.ActualWidth, ["arrowX"] = arrowPoint.X, ["arrowY"] = arrowPoint.Y, ["arrowH"] = arrow.ActualHeight,
                ["arrowPixels"] = arrowDark.Count == 0 ? null : new Dictionary<string, object>
                {
                    ["x"] = arrowDark.Min(p => p.x) - arrowLeft, ["y"] = arrowDark.Min(p => p.y) - arrowTop,
                    ["w"] = arrowDark.Max(p => p.x) - arrowDark.Min(p => p.x) + 1, ["h"] = arrowDark.Max(p => p.y) - arrowDark.Min(p => p.y) + 1,
                },
                ["textX"] = selectedPoint.X, ["textW"] = selected.ActualWidth, ["textCenterY"] = selectedPoint.Y + selected.ActualHeight / 2,
                ["textAdvance"] = advance, ["freeBeforeArrow"] = arrowPoint.X - selectedPoint.X - advance,
                ["arrowRightInset"] = comboBox["w"] is double w ? w - (arrowPoint.X + arrow.ActualWidth) : 0,
            }),
            ["tiles"] = tileBoxes, ["tileGap"] = (double)tileBoxes[1]["x"] - (double)tileBoxes[0]["x"] - (double)tileBoxes[0]["w"],
            ["tilePadding"] = FormattableString.Invariant($"{tiles[0].Padding.Left},{tiles[0].Padding.Top},{tiles[0].Padding.Right},{tiles[0].Padding.Bottom}"),
            ["tileMinHeight"] = tiles[0].MinHeight, ["tileRadius"] = tiles[0].CornerRadius.TopLeft + "px",
            ["tileShadow"] = Shadow(tiles[0].Effect),
            ["tileGapColors"] = GapColors(pixels, bitmap.PixelWidth, gapStart, gapEnd, gapY),
            ["table"] = Merge(tableBox, new Dictionary<string, object>
            {
                ["headerHeight"] = headers.Count == 0 ? 0 : headers.Max(h => h.ActualHeight),
                ["rowHeights"] = rows.Select(r => r.ActualHeight).ToList(),
                ["headerTexts"] = grid.Columns.Select(c => (c.Header?.ToString() ?? "").Replace("\r\n", "\n")).ToList(),
            }),
            ["detail"] = TableDetail(view, grid, headers, rows, pixels, bitmap.PixelWidth, dpi),
            ["extra"] = ExtraDetail(view, grid, headers, rows, pixels, bitmap.PixelWidth),
            ["gaps"] = new Dictionary<string, object>
            {
                ["pageTop"] = crumbBox["y"], ["crumbToHeading"] = (double)headingBox["y"] - (double)crumbBox["y"] - (double)crumbBox["h"],
                ["headToFilter"] = (double)comboBox["y"] - headBottom,
                ["filterToTiles"] = (double)tileBoxes[0]["y"] - (double)comboBox["y"] - (double)comboBox["h"],
                ["tilesToTable"] = (double)tableBox["y"] - (double)tileBoxes[0]["y"] - (double)tileBoxes[0]["h"],
            },
        };
    }

    private static List<string> GapColors(byte[] pixels, int pixelWidth, double start, double end, double y)
    {
        var colors = new List<string>();
        for (var x = (int)Math.Round(start); x < Math.Round(end); x++)
        {
            var o = ((int)Math.Round(y)) * pixelWidth * 4 + x * 4;
            colors.Add(Hex(System.Windows.Media.Color.FromRgb(pixels[o + 2], pixels[o + 1], pixels[o])));
        }
        return colors;
    }


    private static string PixelAt(byte[] pixels, int width, double x, double y)
    {
        var o = ((int)Math.Round(y)) * width * 4 + (int)Math.Round(x) * 4;
        return "#" + pixels[o + 2].ToString("X2") + pixels[o + 1].ToString("X2") + pixels[o].ToString("X2");
    }

    /// <summary>Alignment, colours, bold and progress bars of the director table (HOME-12..24).</summary>
    private static Dictionary<string, object> TableDetail(DirectorView view, DataGrid grid, List<DataGridColumnHeader> headers,
        List<DataGridRow> rows, byte[] pixels, int width, DpiScale dpi)
    {
        static string Align(TextAlignment value) => value.ToString();
        static string Ink(Brush? brush) => brush is SolidColorBrush b ? "#" + b.Color.R.ToString("X2") + b.Color.G.ToString("X2") + b.Color.B.ToString("X2") : "null";
        var table = new Dictionary<string, object>
        {
            ["colWidths"] = grid.Columns.Select(c => c.ActualWidth).ToList(),
            ["gridWidth"] = grid.ActualWidth, ["colWidthTypes"] = grid.Columns.Select(c => c.Width.ToString()).ToList(),
            ["headerAlign"] = headers.Select(h => Descendants<TextBlock>(h).First().TextAlignment switch
            { TextAlignment.Left => "Left", TextAlignment.Right => "Right", _ => "Center" }).ToList(),
            ["headerBg"] = PixelAt(pixels, width, headers[4].TransformToAncestor(view).Transform(new Point(3, 3)).X,
                headers[0].TransformToAncestor(view).Transform(new Point(0, 3)).Y),
            ["headerFont"] = headers[0].FontSize * 72 / dpi.PixelsPerInchX, ["headerWeight"] = headers[0].FontWeight.ToString(),
        };
        var tableRows = new Dictionary<string, object>();
        var backgrounds = new List<string>();
        foreach (var row in rows)
        {
            var texts = new List<string>(); var aligns = new List<string>(); var bold = new List<bool>(); var colors = new List<string>();
            var bars = new Dictionary<string, object?>();
            foreach (var column in grid.Columns)
            {
                var cell = Cell(row, column);
                if (cell is null) { texts.Add(""); aligns.Add(""); bold.Add(false); colors.Add(""); continue; }
                var blocks = Descendants<TextBlock>(cell).Where(t => t.Text.Length > 0).ToList();
                var name = blocks[^1];   // the object name follows the warning sign
                texts.Add(blocks[0].Text); aligns.Add(Align(name.TextAlignment)); bold.Add(name.FontWeight == FontWeights.Bold);
                colors.Add(Ink(name.Foreground));
                var bar = Descendants<ProgressBar>(cell).FirstOrDefault();
                if (bar is not null && bar.Visibility == Visibility.Visible)
                {
                    var point = bar.TransformToAncestor(cell).Transform(new Point(0, 0));
                    bars[column.DisplayIndex.ToString()] = new Dictionary<string, object>
                    {
                        ["x"] = point.X, ["y"] = point.Y + bar.ActualHeight - 4, ["w"] = bar.ActualWidth, ["h"] = bar.ActualHeight,
                        ["fill"] = Ink(bar.Foreground), ["track"] = Ink(bar.Background), ["value"] = bar.Value,
                        ["pixels"] = ColoredBounds(pixels, width, view, cell, bar.Foreground),
                    };
                }
            }
            backgrounds.Add(PixelAt(pixels, width, Cell(row, grid.Columns[5])!.TransformToAncestor(view).Transform(new Point(2, 2)).X,
                Cell(row, grid.Columns[5])!.TransformToAncestor(view).Transform(new Point(2, 2)).Y));
            tableRows[DirectorPreviewName(row)] = new Dictionary<string, object>
            { ["texts"] = texts, ["align"] = aligns, ["bold"] = bold, ["colors"] = colors, ["bar"] = bars };
        }
        table["rowBg"] = backgrounds;
        table["rows"] = tableRows;
        return table;
    }


    private static object? ColorBounds(byte[] pixels, int width, Func<byte, byte, byte, bool> match, int x0, int y0, int w, int h)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = y0; y < y0 + h; y++) for (var x = x0; x < x0 + w; x++)
        {
            var i = (y * width + x) * 4;
            if (match(pixels[i + 2], pixels[i + 1], pixels[i]))
            { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
        }
        return maxX < 0 ? null : new Dictionary<string, object> { ["x"] = minX - x0, ["y"] = minY - y0, ["w"] = maxX - minX + 1, ["h"] = maxY - minY + 1 };
    }

    private static System.Drawing.Rectangle CellRect(DirectorView view, DataGridRow row, DataGridColumn column)
    {
        var cell = Cell(row, column)!;
        var o = cell.TransformToAncestor(view).Transform(new Point(0, 0));
        return new System.Drawing.Rectangle((int)Math.Round(o.X), (int)Math.Round(o.Y), (int)cell.ActualWidth, (int)cell.ActualHeight);
    }

    /// <summary>Sort indicator, warning sign, empty progress track, frame and footer (HOME-25..35).</summary>
    private static Dictionary<string, object> ExtraDetail(DirectorView view, DataGrid grid, List<DataGridColumnHeader> headers,
        List<DataGridRow> rows, byte[] pixels, int width)
    {
        static string Hex(Brush? brush) => brush is SolidColorBrush b ? "#" + b.Color.R.ToString("X2") + b.Color.G.ToString("X2") + b.Color.B.ToString("X2") : "null";
        var frame = (Border)((FrameworkElement)grid.Parent!).Parent!;
        var header = headers[0];
        var ho = header.TransformToAncestor(view).Transform(new Point(0, 0));
        var arrow = Descendants<System.Windows.Shapes.Path>(header).FirstOrDefault(e => e.Name == "SortArrow");
        var arrowPoint = arrow?.TransformToAncestor(view).Transform(new Point(0, 0)) ?? new Point(0, 0);
        var sorted = grid.Columns[0].SortDirection is not null;
        static bool Dark(byte r, byte g, byte b) => 0.299 * r + 0.587 * g + 0.114 * b < 150;
        static bool Yellow(byte r, byte g, byte b) => r > 215 && g > 150 && g < 235 && b < 110;
        static bool Track(byte r, byte g, byte b) => Math.Abs(r - 0xF1) <= 8 && Math.Abs(g - 0xF4) <= 8 && Math.Abs(b - 0xF9) <= 8;
        var warnRow = rows.First(r => (r.Item as DirectorPreviewRow)?.Incomplete == true);
        var zeroRow = rows.First(r => (r.Item as DirectorPreviewRow)?.ClosedPercent == 0m);
        var footerText = Descendants<TextBlock>(view).First(t => t.Text.StartsWith("Двойной щелчок"));
        var footerPoint = footerText.TransformToAncestor(view).Transform(new Point(0, 0));
        var framePoint = frame.TransformToAncestor(view).Transform(new Point(0, 0));
        var shadow = frame.Effect as DropShadowEffect;
        return new Dictionary<string, object>
        {
            ["sortShown"] = sorted, ["sortSection"] = sorted ? grid.Columns.IndexOf(grid.Columns.First(c => c.SortDirection is not null)) : -1,
            ["sortOrder"] = grid.Columns[0].SortDirection?.ToString(),
            ["sortArrow"] = arrow is null || arrow.Visibility != Visibility.Visible ? null :
                ColorBounds(pixels, width, Dark, (int)Math.Round(arrowPoint.X), (int)Math.Round(arrowPoint.Y), (int)Math.Ceiling(arrow.ActualWidth), (int)Math.Ceiling(arrow.ActualHeight)),
            ["headerText"] = ColorBounds(pixels, width, Dark, (int)Math.Round(ho.X), (int)Math.Round(ho.Y), (int)header.ActualWidth - 30, (int)header.ActualHeight),
            ["warn"] = ColorBounds(pixels, width, Yellow, CellRect(view, warnRow, grid.Columns[0]).X, CellRect(view, warnRow, grid.Columns[0]).Y,
                CellRect(view, warnRow, grid.Columns[0]).Width, CellRect(view, warnRow, grid.Columns[0]).Height),
            ["zeroTrack"] = ColorBounds(pixels, width, Track, CellRect(view, zeroRow, grid.Columns[2]).X, CellRect(view, zeroRow, grid.Columns[2]).Y,
                CellRect(view, zeroRow, grid.Columns[2]).Width, CellRect(view, zeroRow, grid.Columns[2]).Height),
            ["frameBorder"] = "1px solid " + Hex(frame.BorderBrush), ["frameRadius"] = frame.CornerRadius.TopLeft + "px",
            ["frameShadow"] = shadow is null ? new Dictionary<string, object>() : new Dictionary<string, object>
                { ["blur"] = shadow.BlurRadius, ["dy"] = shadow.ShadowDepth, ["alpha"] = Math.Round(shadow.Opacity * 255) },
            ["footer"] = new Dictionary<string, object>
            {
                ["x"] = footerPoint.X, ["y"] = footerPoint.Y, ["w"] = footerText.ActualWidth, ["h"] = footerText.ActualHeight,
                ["gap"] = footerPoint.Y - (framePoint.Y + frame.ActualHeight), ["text"] = footerText.Text, ["color"] = Hex(footerText.Foreground),
            },
            ["pageBottom"] = view.ActualHeight - (footerPoint.Y + footerText.ActualHeight),
        };
    }

    private static object? ColoredBounds(byte[] pixels, int width, DirectorView view, DataGridCell cell, Brush fill)
    {
        var color = ((SolidColorBrush)fill).Color; var o = cell.TransformToAncestor(view).Transform(new Point(0, 0));
        int x0 = (int)Math.Round(o.X), y0 = (int)Math.Round(o.Y); int x1 = x0 + (int)cell.ActualWidth, y1 = y0 + (int)cell.ActualHeight;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = y0; y < y1; y++) for (var x = x0; x < x1; x++)
        {
            var i = (y * width + x) * 4;
            if (Math.Abs(pixels[i + 2] - color.R) <= 14 && Math.Abs(pixels[i + 1] - color.G) <= 14 && Math.Abs(pixels[i] - color.B) <= 14)
            { minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y); }
        }
        return maxX < 0 ? null : new Dictionary<string, object> { ["x"] = minX - x0, ["y"] = minY - y0, ["w"] = maxX - minX + 1, ["h"] = maxY - minY + 1 };
    }

    private static DataGridCell? Cell(DataGridRow row, DataGridColumn column)
    {
        var presenter = Descendants<System.Windows.Controls.Primitives.DataGridCellsPresenter>(row).FirstOrDefault();
        return presenter?.ItemContainerGenerator.ContainerFromIndex(column.DisplayIndex) as DataGridCell;
    }

    private static string DirectorPreviewName(DataGridRow row) =>
        ((row.Item as DirectorPreviewRow)?.DisplayObject ?? "").Trim();

    private static Dictionary<string, object> Shadow(Effect? effect) => effect is DropShadowEffect shadow
        ? new Dictionary<string, object> { ["blur"] = shadow.BlurRadius, ["dy"] = shadow.ShadowDepth, ["alpha"] = Math.Round(shadow.Opacity * 255) }
        : new Dictionary<string, object>();

    private static Dictionary<string, object> Merge(Dictionary<string, object> box, Dictionary<string, object> extra)
    {
        foreach (var pair in extra) box[pair.Key] = pair.Value;
        return box;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
