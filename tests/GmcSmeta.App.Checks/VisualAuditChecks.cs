using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GmcSmeta.App;

/// <summary>Offline visual evidence from the real WPF resource dictionary.
/// Uses synthetic fixtures only. Does not open a database or user documents.</summary>
internal static class VisualAuditChecks
{
    internal static void RunLayoutChecks()
    {
        RunNavigationGlyphChecks();
        RunNavigationTreeLayoutChecks();
        RunReportTextSelectionChecks();
        RunSharedGlyphCatalogChecks();
        RunEqualGapAndRenderingChecks();
        RunDirectorTextLayoutChecks();
        RunSharedTypographyChecks();
        RunTextAndGlyphBaselineChecks();
        RunEqualZoomTableTypographyChecks();
        RunDisabledTextContrastChecks();
        RunEstimateHeaderToolbarParityChecks();
        RunDynamicFormLayoutChecks();
        RunSharedSpacingChecks();
        RunPageInsetOwnershipChecks();
        RunEstimateScrollLayoutChecks();
        RunWorkspaceHeightChecks();
        var panel = new ResponsiveToolbarPanel();
        var left = new WrapPanel();
        var right = new WrapPanel();
        left.Children.Add(new Border { Width = 180, Height = 32 });
        right.Children.Add(new Border { Width = 160, Height = 32 });
        panel.Children.Add(left);
        panel.Children.Add(right);
        Layout(panel, 600, 100);
        Require(LayoutInformation.GetLayoutSlot(right).Top == 0,
            "Wide toolbar must keep both groups on the same row.");
        Layout(panel, 260, 100);
        Require(LayoutInformation.GetLayoutSlot(right).Top >= 32,
            "Narrow toolbar must move the right group to a second row.");
        Layout(panel, 600, 100);
        Require(LayoutInformation.GetLayoutSlot(right).Top == 0,
            "Toolbar must restore one row when width returns.");
        Console.WriteLine("Responsive toolbar measured at narrow and wide sizes (no SQL).");
    }

    private static void RunWorkspaceHeightChecks()
    {
        // Use the compiled shell, without InitializeWorkspaceAsync or any SQL access.
        var window = new MainWindow();
        try
        {
            var root = (FrameworkElement)window.FindName("RootLayout");
            var status = (FrameworkElement)window.FindName("StatusText");
            var holder = (FrameworkElement)status.Parent;
            var page = (FrameworkElement)window.FindName("DocumentsWorkspaceSurface");
            foreach (var (w, h) in new[] { (1366d, 728d), (1920d, 1040d), (2560d, 1400d) })
            foreach (var scale in new[] { 1.0, 1.1, 1.2 })
            {
                window.ApplyFontScale(scale);
                Layout(root, w, h);
                Require(holder.Visibility == Visibility.Collapsed && holder.DesiredSize.Height == 0,
                    "Diagnostics status must reserve no workspace height");
                Require(page.ActualHeight > 0 && page.ActualWidth > 0, "Workspace must remain measurable");
                var bounds = page.TransformToAncestor(root).TransformBounds(new Rect(page.RenderSize));
                Require(bounds.Bottom <= root.ActualHeight + .5, "Workspace extends below shell viewport");
            }
        }
        finally { window.Close(); }
    }

    // Exercise the compiled shell templates without opening the real workspace.
    private static void RunNavigationTreeLayoutChecks(string? evidence = null)
    {
        var window = new MainWindow();
        try
        {
            var root = (FrameworkElement)window.FindName("RootLayout");
            var tree = (TreeView)window.FindName("NavigationTree");
            var sidebar = (ColumnDefinition)window.FindName("SidebarColumn");
            // Use the real navigation projection/reconciliation and lazy expansion.
            // Keep _ready false: the shell's selection/mode handlers cannot launch SQL.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic;
            var objects = (List<GmcSmeta.Core.Domain.ObjectRow>)typeof(MainWindow).GetField("_objects", flags)!.GetValue(window)!;
            var documents = (List<GmcSmeta.Core.Domain.DocRow>)typeof(MainWindow).GetField("_docs", flags)!.GetValue(window)!;
            objects.AddRange(new GmcSmeta.Core.Domain.ObjectRow[]
            {
                new(1, "Договор — объект с очень длинным названием", "", "", false, "") { CreatedAt = "2026-01-01" },
                new(2, "Папка без документов", "", "", false, "") { CreatedAt = "2026-01-01" },
                new(3, "Архив 2025", "", "", true, "2025-01-01")
            });
            GmcSmeta.Core.Domain.DocRow Doc(int id, int objectId, string kind, string name, int? parent = null,
                int stageNo = 0, bool remainder = false)
                => new(id, objectId, kind, kind, name, name, id.ToString(CultureInfo.InvariantCulture),
                    "Длинное нестандартное значение даты", false, 0, 0, 0, 0)
                    { StageOf = parent, StageNo = stageNo, StageRest = remainder, KpPhase = "review" };
            documents.AddRange(new[]
            {
                Doc(1, 1, "kp", "Коммерческое предложение"),
                Doc(2, 1, "main", "Договор"),
                Doc(3, 1, "dop", "Дополнительное соглашение"),
                Doc(4, 1, "main", "Родитель с этапами"),
                Doc(5, 1, "main", "Этап один", 4, 1),
                Doc(6, 1, "main", "Глубокая вложенность", 5, 2),
                Doc(7, 1, "main", "Остаток", 4, 3, true),
                Doc(8, 3, "main", "Архивный документ"),
                Doc(9, 1, "main", "Этап два с длинным именем", 4, 4),
                Doc(10, 1, "main", "Этап три", 4, 5)
            });
            var refresh = typeof(MainWindow).GetMethod("RefreshNavigation", flags)!;
            IEnumerable<TreeViewItem> Expand(ItemCollection items)
            {
                foreach (var item in items.OfType<TreeViewItem>().ToArray())
                {
                    if (item.Tag is not (string or GmcSmeta.Core.Domain.ObjectRow or GmcSmeta.Core.Domain.DocRow)) continue;
                    item.IsExpanded = true;
                    item.UpdateLayout(); // контейнеры детей генерируются при layout-проходе
                    yield return item;
                    foreach (var child in Expand(item.Items)) yield return child;
                }
            }

            root.IsEnabled = true;
            if (evidence is not null)
            {
                window.WindowState = WindowState.Normal;
                window.Width = 1366;
                window.Height = 1000;
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Show();
            }
            foreach (var (mode, expected) in new[]
            {
                ("ContractsMode", new[] { 2, 3, 4, 5, 6, 7, 9, 10 }),
                ("KpMode", new[] { 1 }),
                ("ArchiveMode", new[] { 8 })
            })
            {
                ((RadioButton)window.FindName(mode)).IsChecked = true;
                refresh.Invoke(window, null);
                var items = Expand(tree.Items).ToArray();
                var docNodes = items.Where(n => n.Tag is GmcSmeta.Core.Domain.DocRow)
                    .ToDictionary(n => ((GmcSmeta.Core.Domain.DocRow)n.Tag).Id);
                Require(docNodes.Keys.Order().SequenceEqual(expected), "Wrong documents in " + mode);
                var objectIds = items.Select(n => n.Tag).OfType<GmcSmeta.Core.Domain.ObjectRow>().Select(o => o.Id).Order();
                Require(objectIds.SequenceEqual(mode == "KpMode" ? new[] { 1, 2 } :
                    mode == "ArchiveMode" ? new[] { 3 } : new[] { 1 }), "Wrong object folders in " + mode);
                foreach (var width in new[] { 270d, 300d, 420d })
                {
                    sidebar.Width = new GridLength(width);
                    Layout(root, 1366, 1000);
                    foreach (var item in items)
                    {
                        item.ApplyTemplate();
                        var chrome = (Border)item.Template.FindName("HeaderBorder", item);
                        var content = (ContentPresenter)item.Template.FindName("PART_Header", item);
                        var mark = (FrameworkElement)item.Template.FindName("SelectionMark", item);
                        Require(chrome.ActualHeight >= 31 && content.ActualWidth > 0,
                            "Navigation header must have a visible content area");
                        Require(content.TransformToAncestor(chrome).TransformBounds(new Rect(content.RenderSize)).Right
                            <= chrome.ActualWidth + 1, "Navigation content extends outside row");
                        item.IsSelected = true;
                        Layout(root, 1366, 1000);
                        Require(mark.Visibility == Visibility.Visible, "Selection marker not visible");
                        item.IsSelected = false;
                        Layout(root, 1366, 1000);
                        Require(mark.Visibility == Visibility.Collapsed, "Normal row must not retain selection marker");
                    }
                    if (mode != "ContractsMode") continue;
                    var parent = docNodes[4];
                    var stage = docNodes[5];
                    var rest = docNodes[7];
                    Require(parent.Items.Contains(stage) && parent.Items.Contains(rest) &&
                        parent.Items.Contains(docNodes[9]) && parent.Items.Contains(docNodes[10]) &&
                        stage.Items.Contains(docNodes[6]),
                        "Production navigation must retain deep stage hierarchy");
                    parent.IsExpanded = false;
                    Layout(root, 1366, 1000);
                    Require(((FrameworkElement)parent.Template.FindName("ItemsHost", parent)).Visibility == Visibility.Collapsed,
                        "Collapsed stage group must hide descendants");
                    parent.IsExpanded = true;
                    Layout(root, 1366, 1000);
                    Require(((FrameworkElement)parent.Template.FindName("ItemsHost", parent)).Visibility == Visibility.Visible,
                        "Expanded stage group must show descendants");
                    Require(rest.FontStyle == FontStyles.Italic && stage.FontStyle == FontStyles.Normal,
                        "Only remainder uses italic presentation");
                    if (evidence is not null && width == 420)
                    {
                        var dpi = (int)Math.Round(VisualTreeHelper.GetDpi(root).PixelsPerInchX);
                        docNodes[6].IsSelected = true;
                        Layout(root, 1366, 1000);
                        Capture(root, evidence, $"navigation-expanded-{dpi}dpi", dpi);
                        docNodes[6].IsSelected = false;
                        parent.IsExpanded = false;
                        Layout(root, 1366, 1000);
                        Capture(root, evidence, $"navigation-collapsed-{dpi}dpi", dpi);
                    }
                }
            }
        }
        finally { window.Close(); }
    }

    private static void RunReportTextSelectionChecks()
    {
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ItemsSource = new[] { new { Text = "Очень длинное значение отчета", NeedsReview = true, ResultText = "Не найдено" } } };
        foreach (var key in new[] { "ReportGridReviewText", "ReportGridMuted", "CompactCostReview", "CompactCostMuted" })
            grid.Columns.Add(new DataGridTextColumn { Header = key, Binding = new Binding("Text"), Width = 160,
                ElementStyle = (Style)Application.Current.FindResource(key) });
        // Виртуализирующая панель не реализует строки на «отрывшемся» дереве (без PresentationSource)
        // — нужен живой хост-окно, как в GridEditingChecks.
        var host = new Window { Content = grid, Width = 740, Height = 220, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        try
        {
            Layout(grid, 720, 180);
            var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(0);
            Require(row is not null, "Report row was not realized");
            var expected = (SolidColorBrush)Application.Current.FindResource("GridSelectionTextBrush");
            foreach (var column in grid.Columns)
            {
                var text = (TextBlock)column.GetCellContent(row);
                Require(text.ToolTip is string full && full == text.Text, "Full report value must remain accessible");
                var normal = ((SolidColorBrush)text.Foreground).Color;
                var cell = new DataGridCellInfo(grid.Items[0], column);
                grid.SelectedCells.Add(cell);
                Layout(grid, 720, 180);
                Require(((SolidColorBrush)text.Foreground).Color == expected.Color, "Selected report value must use grid selection foreground");
                grid.SelectedCells.Remove(cell);
                Layout(grid, 720, 180);
                Require(((SolidColorBrush)text.Foreground).Color == normal, "Deselection must restore semantic foreground");
            }
        }
        finally { host.Close(); }
    }

    private static void RunNavigationGlyphChecks()
    {
        var pen = new Pen(Brushes.Black, 1.9)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        // Independent SVG contours must retain their absolute starts. Bounds
        // alone cannot catch a disconnected, but still in-viewBox, lower layer.
        var fixtures = new (string Key, Point[] Starts)[]
        {
            ("GlyphLayers", new[] { new Point(12, 3), new Point(3, 13) }),
            ("GlyphStage", new[] { new Point(6, 4), new Point(15, 11) }),
            ("GlyphChevronLeft", new[] { new Point(11, 6), new Point(19, 6) }),
            ("GlyphMenu", new[] { new Point(4, 6), new Point(4, 12), new Point(4, 18) }),
            ("GlyphHistory", new[] { new Point(3, 12), new Point(3, 3), new Point(12, 7) }),
            ("GlyphFolder", new[] { new Point(3, 7) }),
            ("GlyphFile", new[] { new Point(14, 3), new Point(14, 3), new Point(9, 13), new Point(9, 17) }),
            ("GlyphSearch", new[] { new Point(18, 11), new Point(20, 20) }),
        };
        foreach (var (key, starts) in fixtures)
        {
            var geometry = (PathGeometry)Application.Current.FindResource(key);
            Require(geometry.Figures.Select(f => f.StartPoint).SequenceEqual(starts),
                key + ": independent contours shifted or missing.");
            var bounds = geometry.GetRenderBounds(pen);
            Require(!bounds.IsEmpty && bounds.Left >= -0.01 && bounds.Top >= -0.01 &&
                bounds.Right <= 24.01 && bounds.Bottom <= 24.01,
                key + ": painted geometry outside the 24x24 SVG viewBox: " + bounds);
            if (key == "GlyphMenu")
                Require(Math.Abs(bounds.Width - 17.9) < 0.1 && Math.Abs(bounds.Height - 13.9) < 0.1,
                    "Hamburger painted bounds differ from the original three lines.");
        }
        Console.WriteLine("Navigation glyph contour starts and stroked bounds checked (no SQL).");
    }

    private static void RunSharedGlyphCatalogChecks()
    {
        var pen = new Pen(Brushes.Black, 1.9)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        var keys = ResourceKeys(Application.Current.Resources).OfType<string>()
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (var key in keys.Where(k => k.StartsWith("Glyph", StringComparison.Ordinal)))
        {
            if (Application.Current.FindResource(key) is not Geometry geometry) continue;
            var bounds = geometry.GetRenderBounds(pen);
            Require(!bounds.IsEmpty && bounds.Left >= -0.02 && bounds.Top >= -0.02 &&
                bounds.Right <= 24.02 && bounds.Bottom <= 24.02,
                key + ": geometry outside 24x24: " + bounds);
        }
        foreach (var key in keys.Where(k => k.StartsWith("IconLabel", StringComparison.Ordinal) ||
                     k.StartsWith("IconOnly", StringComparison.Ordinal)))
        {
            if (Application.Current.FindResource(key) is not DataTemplate template) continue;
            var content = (FrameworkElement)template.LoadContent();
            var view = content as Viewbox ?? (content as Panel)?.Children.OfType<Viewbox>().Single();
            Require(view is not null, key + ": missing viewbox");
            var expected = key == "IconLabelMenu" ? 20d : key == "IconOnlyX" ? 14d :
                key == "IconOnlyChevronDown" ? 12d : 18d;
            Require(view!.Width == expected && view.Height == expected &&
                view.Stretch == Stretch.Uniform && !view.IsHitTestVisible, key + ": glyph role");
            var canvas = view.Child as Canvas;
            Require(canvas is not null && canvas.Width == 24 && canvas.Height == 24,
                key + ": canvas size");
            var outline = canvas!.Children.OfType<System.Windows.Shapes.Path>().Single();
            Require(outline.Stretch == Stretch.None && outline.StrokeThickness == 1.9 &&
                outline.StrokeStartLineCap == PenLineCap.Round && outline.StrokeEndLineCap == PenLineCap.Round &&
                outline.StrokeLineJoin == PenLineJoin.Round, key + ": SVG coordinate-space stroke");
            if (key.StartsWith("IconLabel", StringComparison.Ordinal))
            {
                // QPushButton of the Python application keeps 4 DIP between the icon and the caption
                // (measured on 46 buttons of the real workspace), see NAV_PAIRED_ACCEPTANCE_20261205.md.
                Require(view.Margin == new Thickness(0, 0, 4, 0), key + ": caption gap");
                var caption = ((Panel)content).Children.OfType<TextBlock>().Single();
                Require(view.VerticalAlignment == VerticalAlignment.Center &&
                    caption.VerticalAlignment == VerticalAlignment.Center, key + ": common vertical alignment");
                caption.Text = "Длинная подпись";
                foreach (var size in new[] { 13.3333333333, 16d, 20d })
                {
                    caption.FontSize = size;
                    content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Layout(content, content.DesiredSize.Width, Math.Max(40, content.DesiredSize.Height));
                    var a = view.TransformToAncestor(content).TransformBounds(new Rect(view.RenderSize));
                    var b = caption.TransformToAncestor(content).TransformBounds(new Rect(caption.RenderSize));
                    Require(Math.Abs(a.Width - expected) < .01 && Math.Abs(a.Height - expected) < .01 &&
                        Math.Abs(b.Left - a.Right - 4) < .01, key + ": rendered glyph size and caption gap");
                    Require(Math.Abs(a.Top + a.Height / 2 - b.Top - b.Height / 2) <= 1,
                        key + ": glyph and caption vertical center differ at font " + size);
                }
            }
            else
                Require(view.Margin == new Thickness(0), key + ": extra spacing on an icon without a caption");
        }
        Console.WriteLine("Shared glyph geometry and all icon template metrics checked (no SQL).");
    }

    private static void RunEqualGapAndRenderingChecks()
    {
        var panel = new EqualGapTilePanel { Columns = 3, Gap = 10 };
        var first = new Border { MinHeight = 70 };
        var hidden = new Border { MinHeight = 140, Visibility = Visibility.Collapsed };
        var second = new Border { MinHeight = 70, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18 } };
        var third = new Border { MinHeight = 70 };
        panel.Children.Add(first); panel.Children.Add(hidden);
        panel.Children.Add(second); panel.Children.Add(third);
        Layout(panel, 320, 70);
        Require(Math.Abs(LayoutInformation.GetLayoutSlot(first).Width - 100) < .1 &&
            Math.Abs(LayoutInformation.GetLayoutSlot(second).Left - 110) < .1 &&
            Math.Abs(LayoutInformation.GetLayoutSlot(third).Right - 320) < .1,
            "Visible cards must align at both edges with gaps independent of shadows");
        Require(panel.DesiredSize.Height <= 70.1, "Collapsed card must not reserve height");
        panel.Columns = 2;
        Layout(panel, 320, 150);
        Require(Math.Abs(LayoutInformation.GetLayoutSlot(third).Top - 80) < .1,
            "Card grid must wrap with equal vertical gap");
        var root = new Grid();
        VisualRenderingPolicy.Apply(root);
        Require(root.UseLayoutRounding && root.SnapsToDevicePixels &&
            TextOptions.GetTextFormattingMode(root) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(root) == TextRenderingMode.ClearType,
            "Shared Window/UserControl rendering defaults");
        var userControl = new UserControl { Content = new Grid() };
        VisualRenderingPolicy.Apply(userControl);
        Require(userControl.UseLayoutRounding && userControl.SnapsToDevicePixels &&
            TextOptions.GetTextFormattingMode(userControl) == TextFormattingMode.Display &&
            TextOptions.GetTextRenderingMode(userControl) == TextRenderingMode.ClearType,
            "Embedded UserControl receives the same rendering defaults");
        var optOut = new UserControl { UseLayoutRounding = false, SnapsToDevicePixels = false };
        VisualRenderingPolicy.Apply(optOut);
        Require(!optOut.UseLayoutRounding && !optOut.SnapsToDevicePixels,
            "Explicit local rendering opt-out must survive");
        VisualRenderingPolicy.Install();
        var liveUserControl = new UserControl();
        var liveHost = new Window
        {
            Content = liveUserControl, Width = 240, Height = 120,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000
        };
        liveHost.Show();
        try
        {
            Program.PumpUntil(() => liveUserControl.IsLoaded, "load UserControl rendering policy");
            Require(liveUserControl.UseLayoutRounding && liveUserControl.SnapsToDevicePixels &&
                TextOptions.GetTextFormattingMode(liveUserControl) == TextFormattingMode.Display &&
                TextOptions.GetTextRenderingMode(liveUserControl) == TextRenderingMode.ClearType,
                "Loaded UserControl must receive the installed rendering policy");
        }
        finally { liveHost.Close(); }
        var exception = new Grid();
        TextOptions.SetTextFormattingMode(exception, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(exception, TextRenderingMode.Grayscale);
        VisualRenderingPolicy.Apply(exception);
        Require(TextOptions.GetTextFormattingMode(exception) == TextFormattingMode.Ideal &&
            TextOptions.GetTextRenderingMode(exception) == TextRenderingMode.Grayscale,
            "Explicit popup rendering exception must survive");
    }

    private static void RunEqualZoomTableTypographyChecks()
    {
        // FONT-03: Python kp_editor._apply_zoom_style uses pt = base x zoom and
        // hpt = base x 0.95 x zoom, so ordinary and system rows share the table size
        // and the header keeps the Qt 0.95 ratio at every zoom step.
        var body = (double)Application.Current.FindResource("UiBodySize");
        var ratio = (double)Application.Current.FindResource("UiEstimateHeaderZoomRatio");
        double bodyDip = 10 * 96d / 72;
        Require(Math.Abs(body - bodyDip) < .001, "Table body is Qt 10 pt at 100 %");
        foreach (var zoom in new[] { 0.8, 1.0, 1.25, 1.5, 1.8 })
        {
            var font = GmcSmeta.Core.Domain.EstimateVisualPolicy.TableFont(body, ratio, zoom);
            Require(Math.Abs(font.Body - bodyDip * zoom) < .001, $"Table body scales once at {zoom}");
            Require(Math.Abs(font.Header / font.Body - .95) < .001, $"Table header keeps Qt 0.95 ratio at {zoom}");
        }
        var font100 = GmcSmeta.Core.Domain.EstimateVisualPolicy.TableFont(body, ratio, 1.0);
        static Size MeasureNumber(double size, FontWeight weight)
        {
            var text = new TextBlock { FontSize = size, FontWeight = weight, Text = "1 234 567,89" };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return text.DesiredSize;
        }
        var normal = MeasureNumber(font100.Body, FontWeights.Normal);
        var system = MeasureNumber(font100.Body, FontWeights.SemiBold);
        Require(Math.Abs(normal.Height - system.Height) < .5,
            "System (bold) rows keep the same table font size as ordinary rows");
    }

    private static void RunSharedTypographyChecks()
    {
        double Size(string key) => (double)Application.Current.FindResource(key);
        var family = (FontFamily)Application.Current.FindResource("UiFontFamily");
        Require(family.Source == "Segoe UI Variable Text, Segoe UI Variable, Segoe UI",
            "Qt font preference order must be retained");
        var face = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Console.WriteLine(face.TryGetGlyphTypeface(out var resolved)
            ? "Resolved UI font: " + string.Join(", ", resolved.FamilyNames.Values.Distinct())
            : "UI font uses composite/fallback resolution; inspect actual Windows text render.");
        // Qt _pick_font prefers Segoe UI Variable Text, which only Windows 11 ships. The chain must
        // therefore measure exactly like the first preferred family actually installed here, so the
        // Windows 10 fallback to Segoe UI cannot change body text metrics unexpectedly.
        var installed = new HashSet<string>(Fonts.SystemFontFamilies.Select(f => f.Source), StringComparer.OrdinalIgnoreCase);
        var preferred = new[] { "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI" };
        var firstInstalled = preferred.FirstOrDefault(installed.Contains);
        Console.WriteLine("Font preference: " + string.Join(", ", preferred.Select(f => f + (installed.Contains(f) ? " (installed)" : " (missing)"))));
        Require(firstInstalled is not null, "Qt font chain must reach an installed Segoe UI family");
        static Size MeasureBody(FontFamily font, double size)
        {
            var probe = new TextBlock { FontFamily = font, FontSize = size, Text = "Смета WWWW 0123456789" };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize;
        }
        var chainSize = MeasureBody(family, Size("UiBodySize"));
        var fallbackSize = MeasureBody(new FontFamily(firstInstalled), Size("UiBodySize"));
        Require(Math.Abs(chainSize.Width - fallbackSize.Width) < .01 && Math.Abs(chainSize.Height - fallbackSize.Height) < .01,
            $"Font fallback changed body metrics: chain {chainSize.Width:F2}x{chainSize.Height:F2}, " +
            $"{firstInstalled} {fallbackSize.Width:F2}x{fallbackSize.Height:F2}");
        Require(Math.Abs(Size("UiBodySize") - 10 * 96d / 72) < .001, "Body pt conversion");
        Require(Math.Abs(Size("UiCaptionSize") - 8.5 * 96d / 72) < .001, "Caption pt conversion");
        // Qt qss() appends its final rules last: the effective QLabel#H1 is 18 pt/700.
        Require(Math.Abs(Size("UiH1Size") - 18 * 96d / 72) < .001, "Page heading pt conversion (Qt H1 18pt)");
        Require(Size("UiH1Size") > Size("UiH2Size"), "Page heading must stay above H2");
        Require(Math.Abs(Size("UiGrandTotalSize") - 18 * 96d / 72) < .001, "Grand total keeps Qt 18pt");
        // FONT-05: Qt #TileLabel/#AppSub 8.5 pt/600, #Crumb/#Muted inherit 10 pt, VAT sub-line 9 pt.
        Require(Math.Abs(Size("UiTotalDetailSize") - 9 * 96d / 72) < .001, "VAT sub-line keeps Qt 9pt");
        var tileLabel = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("PythonTileLabel"),
            Text = "Материалы · цена клиенту"
        };
        tileLabel.Measure(new Size(96, double.PositiveInfinity));
        Require(tileLabel.FontSize == Size("UiCaptionSize") && tileLabel.FontWeight == FontWeights.SemiBold &&
            tileLabel.TextWrapping == TextWrapping.Wrap && tileLabel.DesiredSize.Height > tileLabel.FontSize,
            "Tile captions keep Qt 8.5 pt/600 and wrap long text instead of clipping");
        var muted = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("UiSecondaryText"),
            Text = "Объект · КП · организация"
        };
        muted.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var mutedStyle = (Style)Application.Current.FindResource("UiSecondaryText");
        Require(mutedStyle.Setters.OfType<Setter>().All(s => s.Property != TextBlock.FontSizeProperty) &&
            ((SolidColorBrush)muted.Foreground).Color == ((SolidColorBrush)Application.Current.FindResource("UiMutedTextBrush")).Color &&
            Size("UiCaptionSize") < Size("UiBodySize"),
            "Breadcrumb and muted captions inherit body size and use the shared muted brush");
        // FONT-06: Qt #TileValue/#Big are 15 pt/700; accent tiles only override the colour.
        var accentTile = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("PythonTileValue"),
            Foreground = Brushes.White,
            Text = "123 456 789,01 ₽"
        };
        accentTile.Measure(new Size(200, double.PositiveInfinity));
        Require(accentTile.FontSize == Size("UiValueSize") && accentTile.FontWeight == FontWeights.Bold &&
            ((SolidColorBrush)accentTile.Foreground).Color == Colors.White &&
            Size("UiGrandTotalSize") > Size("UiValueSize"),
            "Card values keep Qt 15 pt/700, accent white, and the grand total stays above them");
        Require(Size("UiSummaryTitleSize") == 19 && Size("UiSummaryValueSize") == 22 &&
                Size("UiSummaryCaptionSize") == 11, "Explicit pixel roles must not be scaled twice");
        var heading = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("UiHeadingText"),
            FontSize = Size("UiH2Size"),
            Text = "Длинное название договора с несколькими строками и дополнительным соглашением"
        };
        heading.Measure(new Size(140, double.PositiveInfinity));
        Require(heading.DesiredSize.Height > heading.FontSize * 2 &&
            heading.LineStackingStrategy == LineStackingStrategy.MaxHeight &&
            heading.TextWrapping == TextWrapping.Wrap, "Wrapped heading must grow");
        // FONT-09: the multi-line H1 header keeps one uniform line box per line, centres
        // vertically and never clamps the wrapped height (Qt word-wrapped QLabel uses the
        // same natural line spacing; a fixed line box would clip the second line).
        var singleLine = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("UiPageHeading"),
            FontSize = Size("UiH1Size"),
            Text = "Объект"
        };
        singleLine.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var twoLine = new TextBlock
        {
            Style = (Style)Application.Current.FindResource("UiPageHeading"),
            FontSize = Size("UiH1Size"),
            Text = "Договор на выполнение комплекса строительно-монтажных работ по объекту"
        };
        twoLine.Measure(new Size(420, double.PositiveInfinity));
        var lineCount = twoLine.DesiredSize.Height / singleLine.DesiredSize.Height;
        var wholeLines = Math.Round(lineCount);
        Require(wholeLines >= 2 && Math.Abs(lineCount - wholeLines) < .1,
            $"Every wrapped H1 line must measure like the single line: {lineCount:F2} lines of {singleLine.DesiredSize.Height:F2} DIP");
        Require(double.IsNaN(twoLine.Height) && double.IsPositiveInfinity(twoLine.MaxHeight) &&
            twoLine.TextTrimming == TextTrimming.None,
            "Wrapped heading must not clamp or trim its lines");
        Require(singleLine.VerticalAlignment == VerticalAlignment.Center &&
            twoLine.VerticalAlignment == VerticalAlignment.Center,
            "Wrapped heading block must stay vertically centred");
        var money = new TextBox
        {
            Style = (Style)Application.Current.FindResource("UiMoneyTileEditor"),
            Text = "123 456 789,01"
        };
        money.Measure(new Size(200, double.PositiveInfinity));
        Require(money.FontSize == Size("UiMoneyInputSize") && money.FontWeight == FontWeights.SemiBold &&
            money.TextAlignment == TextAlignment.Right && money.VerticalContentAlignment == VerticalAlignment.Center,
            "Money input typography");
        // FONT-07: Qt kp_editor._money_edit (12 pt = 16 DIP) is larger than the body font and lives in
        // one shared role, so the estimate СМР/transport/ПНР fields and the КС tiles read alike.
        Require(money.FontSize > Size("UiBodySize") && money.FontSize == 12 * 96d / 72 &&
            money.FontFamily.Source == family.Source, "Money fields keep Qt 12 pt above body and the shared family");
        // FONT-08: final qss weights — H1 700, H2 600, segmented buttons body weight until checked (600).
        var pageHeading = new TextBlock { Style = (Style)Application.Current.FindResource("UiPageHeading"), Text = "Объект" };
        var subHeading = new TextBlock { Style = (Style)Application.Current.FindResource("UiHeadingText"), Text = "Договор" };
        Require(pageHeading.FontWeight == FontWeights.Bold && subHeading.FontWeight == FontWeights.SemiBold,
            "H1 keeps Qt 700 and H2 keeps Qt 600");
        var segment = new RadioButton { Content = "Договоры", Style = (Style)Application.Current.FindResource("Segment") };
        Layout(segment, 220, 40);
        Require(segment.FontWeight == FontWeights.Normal, "Unchecked segmented button keeps body weight");
        segment.IsChecked = true;
        Layout(segment, 220, 40);
        Require(segment.FontWeight == FontWeights.SemiBold, "Checked segmented button keeps Qt 600");
        var tile = new TextBlock { Style = (Style)Application.Current.FindResource("PythonTileValue"), Text = "123 456 789,01 ₽" };
        tile.Measure(new Size(100, double.PositiveInfinity));
        Require(tile.FontSize == Size("UiValueSize") && tile.FontWeight == FontWeights.Bold &&
            tile.TextWrapping == TextWrapping.Wrap && tile.DesiredSize.Height > tile.FontSize,
            "Money tile text must grow rather than trim");
        Console.WriteLine("Shared typography roles and natural line heights checked (no SQL).");
    }

    private static void RunDisabledTextContrastChecks()
    {
        var disabled = ((SolidColorBrush)Application.Current.FindResource("UiDisabledTextBrush")).Color;
        var fixtures = new (Control Control, string Key, string Chrome)[]
        {
            (new RadioButton { Content = "Режим" }, "Segment", "SegmentBorder"),
            (new RadioButton { Content = "Договор" }, "ObjectTab", "TabBorder"),
            (new RadioButton { Content = "Этап" }, "ObjectSubTab", "SubTabBorder"),
            (new Button { Content = "Свойства" }, "PythonTabAction", "TabSurface"),
            (new CheckBox { Content = "Без закупа" }, "PythonFilterChip", "FilterChrome"),
            (new RadioButton { Content = "Все" }, "PythonFilterRadio", "FilterSurface"),
            (new Button { Content = "Сохранить" }, "PrimaryButton", "PrimaryBorder"),
            (new Button { Content = "Сохранить" }, "PythonToolbarPrimary", "PrimaryChrome"),
            (new Button { Content = "Сформировать" }, "ProcurementRequestPrimary", "Chrome"),
            (new Button { Content = "Удалить" }, "DangerButton", "DangerSurface")
        };
        foreach (var (control, key, chromeName) in fixtures)
        {
            control.Style = (Style)Application.Current.FindResource(key);
            Layout(control, 240, 64);
            var border = (Border)control.Template.FindName(chromeName, control);
            var enabledForeground = ((SolidColorBrush)control.Foreground).Color;
            control.IsEnabled = false;
            Layout(control, 240, 64);
            Require(control.Opacity == 1 && ((SolidColorBrush)control.Foreground).Color == disabled,
                key + ": disabled control caption must use shared contrast without opacity");
            Require(border.Background is SolidColorBrush normal && normal.Color == Color.FromRgb(247, 249, 252),
                key + ": disabled unselected surface must be neutral");
            if (control is ToggleButton toggle)
            {
                toggle.IsChecked = true;
                Layout(control, 240, 64);
                Require(border.Background is SolidColorBrush selected && selected.Color == Color.FromRgb(232, 240, 254),
                    key + ": disabled selected state must stay distinct");
                Require(((SolidColorBrush)control.Foreground).Color == disabled, key + ": disabled selected text");
                toggle.IsChecked = false;
            }
            control.IsEnabled = true;
            Layout(control, 240, 64);
            Require(((SolidColorBrush)control.Foreground).Color == enabledForeground,
                key + ": re-enable must restore original foreground");
        }
        // FONT-10: WCAG 2.1 AA (4.5:1) for secondary and disabled captions on every
        // surface those roles actually sit on, including the pale selected row.
        static double Channel(byte value)
        {
            var scaled = value / 255d;
            return scaled <= .03928 ? scaled / 12.92 : Math.Pow((scaled + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) =>
            .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        static double Ratio(Color foreground, Color background)
        {
            var a = Luminance(foreground);
            var b = Luminance(background);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }
        var muted = ((SolidColorBrush)Application.Current.FindResource("UiMutedTextBrush")).Color;
        foreach (var (name, surface) in new (string, Color)[]
        {
            ("white", Colors.White),
            ("page", Color.FromRgb(244, 246, 250)),
            ("sidebar", Color.FromRgb(251, 252, 254)),
            ("hover", Color.FromRgb(241, 244, 249)),
            ("selected row", Color.FromRgb(201, 219, 251)),
            ("pale blue", Color.FromRgb(232, 240, 254))
        })
            Require(Ratio(muted, surface) >= 4.5,
                $"Muted #{muted.R:X2}{muted.G:X2}{muted.B:X2} on {name} stays AA: {Ratio(muted, surface):F2}:1");
        foreach (var (name, surface) in new (string, Color)[]
        {
            ("white", Colors.White),
            ("neutral disabled", Color.FromRgb(247, 249, 252)),
            ("pale blue", Color.FromRgb(232, 240, 254))
        })
            Require(Ratio(disabled, surface) >= 4.5,
                $"Disabled #{disabled.R:X2}{disabled.G:X2}{disabled.B:X2} on {name} stays AA: {Ratio(disabled, surface):F2}:1");
        Require(Ratio(Color.FromRgb(26, 54, 93), Color.FromRgb(201, 219, 251)) >= 4.5,
            "Selected grid row keeps dark text on the pale selection");
        Console.WriteLine("Shared disabled and selected control contrast states checked (no SQL).");
    }

    private static void RunDynamicFormLayoutChecks()
    {
        var body = new StackPanel();
        for (var i = 0; i < 16; i++)
            body.Children.Add(new TextBlock { Text = "Строка " + i, Height = 32 });
        var footer = new Button { Content = "Сохранить", Height = 34 };
        var root = DynamicFormLayout.WithFooter(body, footer);
        Layout(root, 440, 240);
        var scroll = (ScrollViewer)root.Children[1];
        Require(scroll.ScrollableHeight > 0, "Long form body must scroll at small height");
        Require(footer.ActualHeight >= 34 && LayoutInformation.GetLayoutSlot(footer).Bottom <= root.ActualHeight + .1,
            "Commit footer must remain inside the dialog viewport");
        var caption = new CheckBox { Content = "Длинное описание параметра с переносом на несколько строк" };
        DynamicFormLayout.WrapCaption(caption);
        Require(caption.Content is TextBlock { TextWrapping: TextWrapping.Wrap }, "Wrap long check captions");
        Require(WindowWorkArea.Cap(340, double.PositiveInfinity, 900) == 900 &&
            WindowWorkArea.Cap(340, 620, 900) == 620 &&
            WindowWorkArea.Cap(700, 1000, 500) == 700,
            "Monitor cap must preserve caller limits and minimum content size.");
        var window = new Window();
        DynamicFormLayout.Apply(window);
        Require(WindowWorkArea.GetFit(window), "Dynamic form must opt in to monitor bounds.");
        Require(window.FontFamily.Source == ((FontFamily)Application.Current.FindResource("UiFontFamily")).Source &&
            TextOptions.GetTextFormattingMode(window) == TextFormattingMode.Display &&
            window.UseLayoutRounding, "Dynamic window uses application typography");
        window.Close();
    }

    private static void RunEstimateHeaderToolbarParityChecks()
    {
        var row = new DocumentCrumbPanel { MinHeight = 20, ClipToBounds = true };
        TextBlock Text(string text) => new()
        {
            Text = text, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = (double)Application.Current.FindResource("UiCaptionSize"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var crumb = Text(new string('О', 100)); crumb.MaxWidth = 300;
        var company = Text(new string('К', 100)); company.MaxWidth = 180;
        DocumentCrumbPanel.SetCanShrink(crumb, true);
        DocumentCrumbPanel.SetCanShrink(company, true);
        var status = Text("Не сходится с файлом");
        status.Visibility = Visibility.Collapsed;
        row.Children.Add(crumb);
        row.Children.Add(Text("КП"));
        row.Children.Add(company);
        row.Children.Add(status);
        var titles = new StackPanel();
        titles.Children.Add(row);
        titles.Children.Add(Text("Документ"));
        var actions = new WrapPanel();
        actions.Children.Add(new Button { Content = "Отменить", Width = 100, Height = 34 });
        actions.Children.Add(new Button { Content = "Сохранить в Excel / PDF", Width = 210, Height = 34 });
        var header = new ResponsiveToolbarPanel { MinimumLeftWidth = 420 };
        header.Children.Add(titles);
        header.Children.Add(actions);
        Layout(header, 900, 150);
        var titleY = LayoutInformation.GetLayoutSlot(titles).Top;
        var rowHeight = row.DesiredSize.Height;
        var actionY = LayoutInformation.GetLayoutSlot(actions).Top;
        Require(titleY == 0 && actionY == 0, "Wide header must keep actions beside metadata");
        status.Visibility = Visibility.Visible;
        Layout(header, 900, 150);
        Require(Math.Abs(row.DesiredSize.Height - rowHeight) < .1 &&
                LayoutInformation.GetLayoutSlot(actions).Top == actionY,
            "Warning must not change header rows or action alignment");
        Layout(header, 520, 200);
        Require(LayoutInformation.GetLayoutSlot(actions).Top >= titles.DesiredSize.Height - .1,
            "Narrow header must move actions below the title");
        foreach (FrameworkElement child in row.Children)
            Require(LayoutInformation.GetLayoutSlot(child).Right <= row.ActualWidth + .1,
                "Crumb/status slot outside viewport");

        var toolbar = new ResponsiveToolbarPanel();
        var left = new WrapPanel();
        var right = new WrapPanel();
        Button Tool(string text, string template)
        {
            return new Button { Content = text, ContentTemplate = (DataTemplate)Application.Current.FindResource(template),
                Style = (Style)Application.Current.FindResource("PythonToolbarButton"),
                MinHeight = 34, Margin = new Thickness(0, 0, 6, 4) };
        }
        left.Children.Add(Tool("+ Строка", "IconLabelRowPlus"));
        left.Children.Add(Tool("Из справочника", "IconLabelBook"));
        left.Children.Add(Tool("Группировка", "IconLabelLayers"));
        left.Children.Add(Tool("Сортировка", "IconLabelSort"));
        right.Children.Add(Tool("Закуп", "IconLabelCalculator"));
        right.Children.Add(Tool("Столбцы", "IconLabelList"));
        right.Children.Add(new TextBox { Width = 178, MinHeight = 34 });
        toolbar.Children.Add(left);
        toolbar.Children.Add(right);
        foreach (var scale in new[] { .9, 1.0, 1.1, 1.2 })
        {
            Layout(toolbar, 1920 / scale - 300 - 48, 120);
            Require(LayoutInformation.GetLayoutSlot(right).Top == 0,
                "Normal estimate toolbar must fit at 1920px/96dpi and app scale " + scale);
        }
        var noPrice = Tool("Без цены", "IconLabelAlert");
        var reset = Tool("Как в КП", "IconLabelX");
        left.Children.Add(noPrice);
        left.Children.Add(reset);
        foreach (var scale in new[] { .9, 1.0, 1.1, 1.2 })
        {
            var width = 1920 / scale - 300 - 48;
            left.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            right.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var fits = left.DesiredSize.Width + 10 + right.DesiredSize.Width <= width;
            Layout(toolbar, width, 160);
            if (fits) Require(LayoutInformation.GetLayoutSlot(right).Top == 0,
                "Active filter captions that fit must stay on one row");
        }
        left.Children[0].Visibility = left.Children[1].Visibility = Visibility.Collapsed;
        Layout(toolbar, 1920 - 300 - 48, 120);
        Require(LayoutInformation.GetLayoutSlot(right).Top == 0,
            "Locked toolbar must collapse addition controls and fit");
        left.Children[0].Visibility = left.Children[1].Visibility = Visibility.Visible;
        Layout(toolbar, 420, 160);
        Require(LayoutInformation.GetLayoutSlot(right).Top > 0, "Narrow toolbar must wrap");
    }

    private static void RunSharedSpacingChecks()
    {
        var fixtures = new (Control Control, string Key, string Chrome)[]
        {
            (new RadioButton { Content = "Режим" }, "Segment", "SegmentBorder"),
            (new RadioButton { Content = "Договор" }, "ObjectTab", "TabBorder"),
            (new RadioButton { Content = "Этап" }, "ObjectSubTab", "SubTabBorder"),
            (new Button { Content = "Свойства" }, "PythonTabAction", "TabSurface"),
            (new CheckBox { Content = "Без закупа" }, "PythonFilterChip", "FilterChrome"),
            (new RadioButton { Content = "Все" }, "PythonFilterRadio", "FilterSurface"),
            (new TabItem { Header = "Материалы" }, "PythonSecondaryTab", "TabUnderline"),
        };
        var requested = new Thickness(11, 3, 5, 7);
        foreach (var (control, key, chromeName) in fixtures)
        {
            control.Style = (Style)Application.Current.FindResource(key);
            control.Padding = requested;
            control.HorizontalContentAlignment = HorizontalAlignment.Left;
            control.VerticalContentAlignment = VerticalAlignment.Bottom;
            Layout(control, 240, 64);
            var border = control.Template.FindName(chromeName, control) as Border;
            Require(border is not null && border.Padding == requested,
                key + ": template must honor padding exactly once");
            Require(border!.Child is ContentPresenter presenter &&
                presenter.HorizontalAlignment == HorizontalAlignment.Left &&
                presenter.VerticalAlignment == VerticalAlignment.Bottom,
                key + ": content alignment must honor the control");
        }
        foreach (var key in new[] { "CompactCostText", "TotalsArticleText", "ReportGridReviewText",
                     "ReportGridMuted", "ReportGridCenter", "ReportGridRight", "ReportGridStrongRight" })
        {
            var text = new TextBlock { Text = "123 456 789,00", Style = (Style)Application.Current.FindResource(key) };
            Require(text.Margin == new Thickness(0) && text.Padding == new Thickness(0),
                key + ": cell chrome owns inset");
        }
        var editor = new TextBox { Style = (Style)Application.Current.FindResource("PythonGridEditor") };
        Require(editor.Margin == new Thickness(0) && editor.Padding == new Thickness(0),
            "Editing must not duplicate cell inset");
        Console.WriteLine("Shared template padding, content alignment and cell insets checked (no SQL).");
    }

    private static void RunDirectorTextLayoutChecks()
    {
        // Construct but do not load/show: DirectorView starts its SQL reader
        // only on Loaded. Measure real local styles using synthetic long text.
        var view = new DirectorView("");
        Require(!view.IsLoaded, "Offline director fixture must not load a database.");
        var headerStyle = (Style)view.FindResource("DirectorHeader");
        foreach (var label in new[] { "Докуплено\nвне сметы", "Выдано\nна объект", "Просрочено\nпоставок" })
        {
            var header = new DataGridColumnHeader { Content = label.Replace("\n", "\n"), Style = headerStyle };
            header.Measure(new Size(58, double.PositiveInfinity));
            Require(header.DesiredSize.Height > 48, "Narrow header must grow instead of clipping: " + label);
        }
        var money = new TextBlock
        {
            Style = (Style)view.FindResource("DirectorMoney"),
            Text = "123 456 789 012 345,67 ₽"
        };
        money.Measure(new Size(90, double.PositiveInfinity));
        Require(money.DesiredSize.Height > money.FontSize * 2 && money.TextTrimming == TextTrimming.None,
            "Long money text must occupy additional lines without ellipsis.");
        Console.WriteLine("Director long headers and amounts measured (no SQL).");
    }

    private static void RunEstimateScrollLayoutChecks()
    {
        // Use the real DataGrid/ScrollViewer theme with synthetic rows only.
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false,
            RowHeaderWidth = 0, MinRowHeight = 27,
            ItemsSource = Enumerable.Range(1, 40).Select(i => i.ToString()).ToArray()
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(grid, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Auto);
        grid.Columns.Add(new DataGridTextColumn { Header = "Название", Width = 460, Binding = new Binding(".") });
        grid.Columns.Add(new DataGridTextColumn { Header = "Примечание", Width = 170, Binding = new Binding(".") });
        // Шаблон DataGrid применяется только при живом PresentationSource — нужен хост-окно.
        var host = new Window { Content = grid, Width = 440, Height = 220, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        try
        {
            Layout(grid, 420, 200);
            var scroll = (ScrollViewer)grid.Template.FindName("DG_ScrollViewer", grid);
            Require(scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible &&
                scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible, "Narrow grid must expose both scrollbars.");
            var presenter = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
            var vertical = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var horizontal = (ScrollBar)scroll.Template.FindName("PART_HorizontalScrollBar", scroll);
            var contentOrigin = presenter.TransformToAncestor(scroll).Transform(new Point());
            var verticalOrigin = vertical.TransformToAncestor(scroll).Transform(new Point());
            var horizontalOrigin = horizontal.TransformToAncestor(scroll).Transform(new Point());
            Require(contentOrigin.X + presenter.ActualWidth <= verticalOrigin.X + 1 &&
                contentOrigin.Y + presenter.ActualHeight <= horizontalOrigin.Y + 1,
                "Scrollbars must reserve layout space outside the content viewport.");
            Require(Math.Abs(vertical.ActualWidth - 11) < 1 &&
                Math.Abs(horizontal.ActualHeight - 11) < 1, "Scrollbar thickness must remain 11 DIP.");
            // Обе колонки (630 DIP) помещаются только при ширине больше 630 — расширяем хост.
            host.Width = 920;
            Layout(grid, 900, 200);
            Require(scroll.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed,
                "Horizontal scrollbar must disappear when both columns fit.");
        }
        finally { host.Close(); }
        Console.WriteLine("Estimate scrollbar viewport geometry checked (no SQL).");
    }

    internal static void Export(string directory)
    {
        var output = Path.GetFullPath(directory);
        Directory.CreateDirectory(output);
        RunLayoutChecks();
        VisualDifferenceChecks.SelfCheck();
        ExportMenuFixtures(output);
        // These are simulated DIP viewports, not changes to Windows display settings.
        foreach (var (width, height) in new[] { (1366, 768), (1920, 1080), (2560, 1440) })
        {
            foreach (var scale in new[] { 1.0, 1.1, 1.2 })
            {
                var root = CreateTotalsFixture();
                if (scale != 1.0) root.LayoutTransform = new ScaleTransform(scale, scale);
                var host = new Border { Child = root, Background = Brushes.White };
                Layout(host, width, height);
                // Keep the original 100% file names for existing evidence consumers.
                var suffix = scale == 1.0 ? "" : $"-scale{scale * 100:0}";
                Capture(host, output, $"totals-{width}x{height}{suffix}", 96);
            }
        }
        var narrow = CreateTotalsFixture();
        Layout(narrow, 640, 320);
        Capture(narrow, output, "totals-narrow-640x320", 96);

        var catalog = CreateIconCatalog();
        var catalogHeight = catalog.Children.Count * 42 + 24;
        Layout(catalog, 960, catalogHeight);
        foreach (var dpi in new[] { 96, 120, 144, 192 })
            Capture(catalog, output, $"icons-raster-{dpi}dpi", dpi);
        ExportSharedGlyphs(output);
        RunNavigationTreeLayoutChecks(output);

        Console.WriteLine("Visual audit written to " + output);
        Console.WriteLine("Synthetic test data. Navigation and glyph samples use an HWND; the raster matrix does not change Windows DPI.");
    }

    private static void ExportSharedGlyphs(string output)
    {
        var catalog = new WrapPanel { Width = 384, Background = Brushes.White };
        foreach (var key in ResourceKeys(Application.Current.Resources).OfType<string>()
                     .Where(k => k.StartsWith("Glyph", StringComparison.Ordinal))
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (Application.Current.FindResource(key) is not Geometry geometry) continue;
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Style = (Style)Application.Current.FindResource("SvgGlyphPath"),
                Data = geometry,
                Stroke = Brushes.Black
            });
            catalog.Children.Add(new Viewbox
            {
                Width = 48, Height = 48, Name = key,
                Stretch = Stretch.Uniform, Child = canvas
            });
        }
        var window = new Window
        {
            Content = catalog, Width = 440, Height = 420, ShowInTaskbar = false, ShowActivated = false
        };
        window.Show();
        try
        {
            Program.PumpUntil(() => catalog.IsLoaded && PresentationSource.FromVisual(catalog) is not null,
                "attach glyph catalog to Windows DPI source");
            Layout(catalog, 384, Math.Ceiling(catalog.Children.Count / 8d) * 48);
            var dpi = (int)Math.Round(VisualTreeHelper.GetDpi(catalog).PixelsPerInchX);
            Capture(catalog, output, $"glyphs-window-{dpi}dpi", dpi);
            foreach (var density in new[] { 96, 120, 144, 384 })
                Capture(catalog, output, $"glyphs-raster-{density}dpi", density);
            Console.WriteLine($"WPF glyph outlines: {catalog.Children.Count}, Windows DPI {dpi}.");
        }
        finally { window.Close(); }
    }

    private static void ExportMenuFixtures(string output)
    {
        foreach (var scale in new[] { 1.0, 1.1, 1.2 })
        {
            var menu = MenuBehaviorChecks.CreateFixture();
            menu.LayoutTransform = new ScaleTransform(scale, scale);
            Layout(menu, 640, 480);
            foreach (var dpi in new[] { 96, 120, 144, 192 })
                Capture(menu, output, $"menu-scale{scale * 100:0}-raster{dpi}dpi", dpi);
        }
    }

    private static FrameworkElement CreateTotalsFixture()
    {
        var panel = new EstimateTotalsPanel();
        var values = new Dictionary<string, string>
        {
            ["TotalsTileCostValue"] = "12 345 678,90",
            ["TotalsTileSellValue"] = "19 876 543,21",
            ["TotalsTileMarginValue"] = "7 530 864,31  ·  61,0%"
        };
        foreach (var (name, value) in values)
            ((TextBlock)panel.FindName(name)).Text = value;
        var grid = (DataGrid)panel.FindName("TotalsGrid");
        grid.ItemsSource = new[]
        {
            Row("Материалы", "1 234 567,89", "2 345 678,90"),
            Row("СМР (монтаж)", "123 456,78", "234 567,89"),
            Row("ПНР (пусконаладка)", "", "", editable: true),
            Row("Транспортные", "12 345,67", "23 456,78", editable: true),
            Row("Расходные материалы", "1 234,56", "—", editable: true),
            Row("Прочие расходы", "", "—", editable: true),
            Row("Непредвиденные", "", "—", editable: true),
            new EstimateView.TotalsRow { Kind = "total", Name = "ИТОГО (без НДС)", CostText = "12 345 678,90", SellText = "19 876 543,21" },
            new EstimateView.TotalsRow { Kind = "vat", Name = "НДС 20% (сверху)", SellText = "3 975 308,64" },
            new EstimateView.TotalsRow { Kind = "grand", Name = "ИТОГО с НДС", SellText = "23 851 851,85" }
        };
        return new Border { Background = new SolidColorBrush(Color.FromRgb(244, 246, 250)), Child = panel };
    }

    private static EstimateView.TotalsRow Row(string name, string cost, string sell, bool editable = false) =>
        new() { Name = name, CostText = cost, SellText = sell, CostEditable = editable, SellEditable = editable && sell != "—" };

    // Real WPF input states; this is deliberately separate from offscreen PNG evidence.
    // No application window or database is created.
    internal static void ShowInteractiveIconCatalog()
    {
        RunSharedGlyphCatalogChecks();
        var body = new DockPanel { Background = Brushes.White };
        var hint = new TextBlock
        {
            Text = "Tab / Shift+Tab — фокус; мышь — наведение и нажатие; Space — переключение. " +
                "Сравните обычное, недоступное, отмеченное и снятое состояния. Esc — закрыть.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12)
        };
        DockPanel.SetDock(hint, Dock.Top);
        body.Children.Add(hint);
        body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = CreateIconCatalog(interactive: true)
        });
        var window = new Window
        {
            Title = "GMC — каталог иконок (без SQL)", Content = body,
            Width = 1040, Height = 700, MinWidth = 480, MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            e.Handled = true;
            window.Close();
        };
        window.ShowDialog();
    }

    private static StackPanel CreateIconCatalog(bool interactive = false)
    {
        var keys = ResourceKeys(Application.Current.Resources)
            .OfType<string>()
            .Where(k => k.StartsWith("IconLabel", StringComparison.Ordinal) || k.StartsWith("IconOnly", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Require(keys.Length >= 37, "Expected the shared production icon templates.");
        var panel = new StackPanel { Background = Brushes.White, Margin = new Thickness(12) };
        foreach (var key in keys)
        {
            var template = (DataTemplate)Application.Current.FindResource(key);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 42 };
            row.Children.Add(new TextBlock { Text = key, Width = 240, VerticalAlignment = VerticalAlignment.Center });
            foreach (var enabled in new[] { true, false })
                row.Children.Add(new Button
                {
                    Content = enabled ? "Обычная" : "Недоступна", ContentTemplate = template,
                    Style = (Style)Application.Current.FindResource("PythonToolbarButton"),
                    IsEnabled = enabled, Width = 210, Margin = new Thickness(4)
                });
            row.Children.Add(new ToggleButton
            {
                Content = interactive ? "Переключатель" : "Активная", ContentTemplate = template, IsChecked = true,
                Style = (Style)Application.Current.FindResource("PythonToolToggle"),
                Width = 210, Margin = new Thickness(4)
            });
            panel.Children.Add(row);
        }
        return panel;
    }

    // SPACE-03/04: one level owns the outer page inset. The shell's PageHost adds
    // no padding, ObjectPage owns the single 24/18/24/14 page margin, no inner
    // container repeats a horizontal page inset, and the current unified EstimateView owns its cost-tab insets
    // once (including Summary's intentional composed inner margin).
    private static void RunPageInsetOwnershipChecks()
    {
        var window = new MainWindow();
        try
        {
            var root = (FrameworkElement)window.FindName("RootLayout");
            var host = (FrameworkElement)window.FindName("PageHost");
            var page = (FrameworkElement)window.FindName("ObjectPage");
            Layout(root, 1366, 728);
            // Navigation attaches a workspace page; the idle shell shows a placeholder text.
            ((ContentControl)host).Content = page;
            Layout(root, 1366, 728);
            Require(((ContentControl)host).Padding == new Thickness(0),
                "PageHost must not add its own padding; the page owns the outer edge.");
            var hostBounds = Bounds(host, root);
            var pageBounds = Bounds(page, root);
            var insets = (Left: pageBounds.Left - hostBounds.Left, Top: pageBounds.Top - hostBounds.Top,
                Right: hostBounds.Right - pageBounds.Right, Bottom: hostBounds.Bottom - pageBounds.Bottom);
            Require(Math.Abs(insets.Left - 24) <= 0.5 && Math.Abs(insets.Top - 18) <= 0.5 &&
                    Math.Abs(insets.Right - 24) <= 0.5 && Math.Abs(insets.Bottom - 14) <= 0.5,
                FormattableString.Invariant(
                    $"ObjectPage page inset is {insets.Left:0.#}/{insets.Top:0.#}/{insets.Right:0.#}/{insets.Bottom:0.#} DIP instead of one 24/18/24/14 owner."));
            var repeated = Descendants(page).OfType<FrameworkElement>()
                .Where(element => element is Grid or Border or DockPanel or StackPanel or ScrollViewer or WrapPanel)
                .Where(element => element.Margin.Left >= 20 || element.Margin.Right >= 20)
                .ToArray();
            Require(repeated.Length == 0,
                $"ObjectPage repeats the page inset in {repeated.Length} inner container(s): " +
                string.Join(", ", repeated.Take(3).Select(element => element.GetType().Name)));
            Console.WriteLine(FormattableString.Invariant(
                $"SPACE-03 shell: PageHost padding 0, ObjectPage single page inset {insets.Left:0.#}/{insets.Top:0.#}/{insets.Right:0.#}/{insets.Bottom:0.#} DIP, no inner container repeats it."));
        }
        finally { window.Close(); }

        CheckEstimateCostTabsOwnInsets();
    }

    private static void CheckEstimateCostTabsOwnInsets()
    {
        const string connection = "Data Source=.;Initial Catalog=GmcSmetaPilot_E2E_Space03;Integrated Security=true;TrustServerCertificate=true";
        using var conn = new Microsoft.Data.SqlClient.SqlConnection(connection);
        var doc = new GmcSmeta.Core.Domain.DocRow(1, 1, "kp", "KP", "SPACE-03", "", "", "", false, 0, 0, 0, 0);
        var page = new EstimateView(conn, doc, connection);
        var host = new Border { Background = Brushes.White, Child = page };
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        try
        {
            // Mount the actual lazy panel through its owner. No document is
            // loaded and the host is not shown: no query can be issued.
            typeof(EstimateView).GetMethod("EnsureMaterialsView", flags)!.Invoke(page, null);
            EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
            typeof(EstimateView).GetMethod("EnsureTotalsView", flags)!.Invoke(page, null);
            var embedded = new Thickness(24, 6, 24, 14);
            var summary = new Thickness(36, 14, 44, 30);
            foreach (var (mode, panelName, expected) in new[] {
                ("materials", "MaterialsPanel", embedded), ("summary", "SummaryPanel", summary),
                ("totals", "TotalsPanel", embedded) })
            {
                page.RetentionCostMode(mode);
                Layout(host, 1000, 760);
                var panel = (Border)page.FindName(panelName);
                Require(panel.Visibility == Visibility.Visible && panel.Padding == new Thickness(0) &&
                    panel.BorderThickness == new Thickness(0), $"{mode}: panel host adds a second inset or is hidden.");
                var body = (FrameworkElement)panel.Child;
                Require(body.Margin == new Thickness(0), $"{mode}: tab body adds a second inset: {body.Margin}.");
                var insetOwner = mode == "totals" ? (FrameworkElement)body.FindName("TotalsScroll") : panel;
                Require(insetOwner.Margin == expected && (mode != "totals" || panel.Margin == new Thickness(0)),
                    $"{mode}: expected single page margin {expected}; owner {insetOwner.Margin}, host {panel.Margin}.");
                var bodyBounds = Bounds(mode == "totals" ? insetOwner : body, page);
                Require(Math.Abs(bodyBounds.Left - expected.Left) <= 1 &&
                    Math.Abs(page.ActualWidth - bodyBounds.Right - expected.Right) <= 1,
                    $"{mode}: actual horizontal inset is {bodyBounds.Left:0.#}/{page.ActualWidth - bodyBounds.Right:0.#}, expected {expected.Left}/{expected.Right}.");
                Console.WriteLine($"SPACE-03/04 {mode}: actual embedded page has one {expected} inset.");
            }
        }
        finally { host.Child = null; }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    // FONT-13: every icon+label surface keeps the glyph and the caption on one
    // vertical centre, and no negative Margin nudges text off that baseline. The
    // fixtures are the compiled theme templates actually used by the app: the
    // shared toolbar IconLabel* data templates, the MainWindow navigation templates,
    // the MenuItem template and the header chip metrics.
    private static void RunTextAndGlyphBaselineChecks()
    {
        var window = new MainWindow();
        try
        {
            var yearTemplate = (DataTemplate)window.FindResource("YearNavigationTemplate");
            var objectTemplate = (DataTemplate)window.FindResource("ObjectNavigationTemplate");
            var host = new StackPanel { Background = Brushes.White, Margin = new Thickness(12) };

            // Fixed 32-DIP chrome mirrors the real toolbar row and tree row heights, so a
            // caption that stops centring shows up as a real offset instead of rounding.
            var toolbar = new Button
            {
                Content = "Добавить",
                ContentTemplate = (DataTemplate)Application.Current.FindResource("IconLabelPlus"),
                Style = (Style)Application.Current.FindResource("PythonToolbarButton"),
                HorizontalAlignment = HorizontalAlignment.Left, Height = 32,
            };
            host.Children.Add(toolbar);

            var year = new ContentControl
            {
                Content = "2025", ContentTemplate = yearTemplate,
                HorizontalAlignment = HorizontalAlignment.Left, Height = 30,
                Margin = new Thickness(0, 8, 0, 8),
            };
            host.Children.Add(year);

            var section = new ContentControl
            {
                Content = "Раздел", ContentTemplate = objectTemplate, Width = 260, Height = 30,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8),
            };
            host.Children.Add(section);

            var menu = new Menu { HorizontalAlignment = HorizontalAlignment.Left };
            menu.Items.Add(new MenuItem
            {
                Header = "Задать параметры",
                Icon = CreateGlyph("GlyphSettings", 18),
                InputGestureText = "Ctrl+P",
            });
            host.Children.Add(menu);

            var chip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE)),
                CornerRadius = (CornerRadius)Application.Current.FindResource("LayoutHeaderChipRadius"),
                Padding = (Thickness)Application.Current.FindResource("LayoutHeaderChipPadding"),
                MinHeight = (double)Application.Current.FindResource("LayoutHeaderChipMinHeight"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
                Child = new TextBlock
                {
                    Text = "КП",
                    FontSize = (double)Application.Current.FindResource("UiCaptionSize"),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x40, 0xAF)),
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            host.Children.Add(chip);

            Layout(host, 420, 320);

            var toolbarDelta = CheckGlyphAndCaptionCentre("toolbar button", host, toolbar);
            var yearDelta = CheckGlyphAndCaptionCentre("navigation year", host, year);
            var sectionDelta = CheckGlyphAndCaptionCentre("navigation section", host, section);
            var menuDelta = CheckGlyphAndCaptionCentre("menu item", host, menu);
            var chipDelta = CheckCaptionCentredInChrome("header chip", host, chip);
            CheckNoNegativeOffsets("toolbar/navigation/menu/chip", host);

            Console.WriteLine(FormattableString.Invariant(
                $"FONT-13 baselines: toolbar {toolbarDelta:0.##} DIP, navigation year {yearDelta:0.##}, navigation section {sectionDelta:0.##}, menu item {menuDelta:0.##}, header chip {chipDelta:0.##} glyph/caption centre offsets; no negative Margin or Padding on these surfaces."));
        }
        finally { window.Close(); }
    }

    private static Viewbox CreateGlyph(string key, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Style = (Style)Application.Current.FindResource("SvgGlyphPath"),
            Data = (Geometry)Application.Current.FindResource(key),
            Stroke = Brushes.SlateGray,
        });
        return new Viewbox
        {
            Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
    }

    private static double CheckGlyphAndCaptionCentre(string surface, FrameworkElement host, FrameworkElement root)
    {
        var glyph = Descendants(root).OfType<Viewbox>().FirstOrDefault(v => v.Visibility == Visibility.Visible);
        var caption = Descendants(root).OfType<TextBlock>()
            .FirstOrDefault(t => t.Visibility == Visibility.Visible && !string.IsNullOrEmpty(t.Text));
        Require(glyph is not null, $"{surface}: the fixture rendered no icon, so the baseline pair cannot be measured.");
        Require(caption is not null, $"{surface}: the fixture rendered no caption, so the baseline pair cannot be measured.");
        var glyphCentre = Centre(host, glyph!).Y;
        var captionCentre = Centre(host, caption!).Y;
        var delta = Math.Abs(glyphCentre - captionCentre);
        Require(delta <= 0.8, string.Format(CultureInfo.InvariantCulture,
            "{0}: the icon centre is {1:0.##} DIP away from the caption centre; glyph and text must share one vertical centre.",
            surface, delta));
        return delta;
    }

    private static double CheckCaptionCentredInChrome(string surface, FrameworkElement host, FrameworkElement chrome)
    {
        var caption = Descendants(chrome).OfType<TextBlock>().FirstOrDefault(t => !string.IsNullOrEmpty(t.Text));
        Require(caption is not null, $"{surface}: the fixture rendered no caption.");
        var delta = Math.Abs(Centre(host, chrome).Y - Centre(host, caption!).Y);
        Require(delta <= 0.8,
            FormattableString.Invariant($"{surface}: the caption sits {delta:0.##} DIP off the chrome centre."));
        return delta;
    }

    private static Point Centre(FrameworkElement host, FrameworkElement element)
    {
        var bounds = element.TransformToAncestor(host).TransformBounds(new Rect(element.RenderSize));
        return new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
    }

    private static void CheckNoNegativeOffsets(string surface, FrameworkElement root)
    {
        foreach (var element in Descendants(root).OfType<FrameworkElement>())
        {
            var margin = element.Margin;
            Require(margin.Left >= 0 && margin.Top >= 0 && margin.Right >= 0 && margin.Bottom >= 0,
                $"{surface}: {element.GetType().Name} carries a negative Margin ({margin}); text must not be shifted that way.");
            var padding = element switch
            {
                Control control => control.Padding,
                Border border => border.Padding,
                TextBlock text => text.Padding,
                _ => new Thickness(0),
            };
            Require(padding.Left >= 0 && padding.Top >= 0 && padding.Right >= 0 && padding.Bottom >= 0,
                $"{surface}: {element.GetType().Name} carries a negative Padding ({padding}).");
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static IEnumerable<object> ResourceKeys(ResourceDictionary dictionary)
    {
        foreach (var key in dictionary.Keys) yield return key;
        foreach (var child in dictionary.MergedDictionaries)
            foreach (var key in ResourceKeys(child)) yield return key;
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        root.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        root.UpdateLayout();
    }

    private static void Capture(FrameworkElement root, string directory, string name, int dpi)
    {
        // Render at requested raster density; WPF still uses the host's actual DPI for layout.
        var bitmap = new RenderTargetBitmap(
            Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d)),
            Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d)),
            dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(directory, name + ".png")))
            encoder.Save(stream);

        using var writer = new StreamWriter(Path.Combine(directory, name + ".tsv"));
        writer.WriteLine("path\ttype\tname\tvisibility\tx\ty\twidth\theight\tdesiredWidth\tdesiredHeight\tmargin\tpadding\tfontSize\tfontFamily\tactualDpiX\tactualDpiY\tpaintBoundsX\tpaintBoundsY\tpaintBoundsWidth\tpaintBoundsHeight\tmarginSource\tpaddingSource\ttemplatedParent");
        Dump(root, root, "0", writer);
    }

    private static void Dump(Visual visual, Visual root, string path, TextWriter writer)
    {
        if (visual is FrameworkElement element)
        {
            var offset = ReferenceEquals(visual, root) ? new Point() :
                visual.TransformToAncestor(root).Transform(new Point());
            var padding = element switch
            {
                Control control => control.Padding.ToString(),
                Border border => border.Padding.ToString(),
                TextBlock text => text.Padding.ToString(),
                _ => ""
            };
            var bounds = ReferenceEquals(visual, root) ? new Rect(element.RenderSize) :
                visual.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
            var paddingProperty = element switch
            {
                Control => Control.PaddingProperty,
                Border => Border.PaddingProperty,
                TextBlock => TextBlock.PaddingProperty,
                _ => null
            };
            var marginSource = DependencyPropertyHelper.GetValueSource(element, FrameworkElement.MarginProperty).BaseValueSource;
            var paddingSource = paddingProperty is null ? "" :
                DependencyPropertyHelper.GetValueSource(element, paddingProperty).BaseValueSource.ToString();
            var templatedParent = element.TemplatedParent?.GetType().Name ?? "";
            var fontSize = (double)element.GetValue(TextElementFontSize);
            var font = (FontFamily)element.GetValue(TextElementFontFamily);
            var dpi = VisualTreeHelper.GetDpi(visual);
            writer.WriteLine(FormattableString.Invariant(
                $"{path}\t{element.GetType().Name}\t{element.Name}\t{element.Visibility}\t{offset.X:0.##}\t{offset.Y:0.##}\t{element.ActualWidth:0.##}\t{element.ActualHeight:0.##}\t{element.DesiredSize.Width:0.##}\t{element.DesiredSize.Height:0.##}\t{element.Margin.ToString()}\t{padding}\t{fontSize:0.##}\t{font.Source}\t{dpi.PixelsPerInchX:0.##}\t{dpi.PixelsPerInchY:0.##}\t{bounds.X:0.##}\t{bounds.Y:0.##}\t{bounds.Width:0.##}\t{bounds.Height:0.##}\t{marginSource}\t{paddingSource}\t{templatedParent}"));
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
            if (VisualTreeHelper.GetChild(visual, i) is Visual child)
                Dump(child, root, path + "/" + i, writer);
    }

    private static readonly DependencyProperty TextElementFontSize = System.Windows.Documents.TextElement.FontSizeProperty;
    private static readonly DependencyProperty TextElementFontFamily = System.Windows.Documents.TextElement.FontFamilyProperty;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
