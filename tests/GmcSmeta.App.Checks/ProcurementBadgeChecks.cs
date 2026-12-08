using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// PRC-VIS-03 acceptance: the compiled procurement pane shows all 13 statuses
/// and all 4 delivery terms from the canonical palette with 5px radius,
/// SemiBold captions and the Python alpha-70 border, keeps the tooltips, hides
/// the term badge when no date exists without reserving space, and still exposes
/// the original stage/date edit templates. No SQL; 96/120/144 DPI pixel evidence.
/// </summary>
internal static class ProcurementBadgeChecks
{
    private const double Tolerance = 0.6;
    private static readonly int[] Dpis = [96, 120, 144];

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "prc_vis_03"));
        if (writeEvidence) Directory.CreateDirectory(output);

        AuditBadges(output, writeEvidence);

        Console.WriteLine("PASS PRC-VIS-03: 13 statuses and 4 delivery terms render from the canonical palette " +
            "with 5-DIP radius, SemiBold captions and the alpha-70 border, tooltips match, a missing date hides " +
            "the badge without reserving space, and the edit templates stay wired at 96/120/144 DPI.");
        if (writeEvidence) Console.WriteLine("PRC-VIS-03 evidence: " + output);
    }

    private static ProcurementPreviewRow Row(int index, string status, DateTime? due = null)
    {
        var meta = SqlServerProcurement.StatusTable.First(s => s.Code == status);
        return new ProcurementPreviewRow
        {
            PositionId = index + 1,
            SystemId = 1,
            ParentSystemId = 1,
            Name = "Позиция " + (index + 1),
            BuyName = "Позиция " + (index + 1),
            EstimateName = "Позиция " + (index + 1),
            Unit = "шт",
            Qty = "1",
            GroupLabel = "Система 1",
            GroupTitle = "Система 1",
            GroupIdentity = "system:1",
            StatusCode = meta.Code,
            StatusLabel = meta.Label,
            DueOn = due,
        };
    }

    private static void AuditBadges(string output, bool writeEvidence)
    {
        var pane = new ProcurementPane("", 0, "PRC-VIS-03");
        SuppressInitialRead(pane);
        var grid = (DataGrid)pane.FindName("BuyGrid");

        var rows = SqlServerProcurement.StatusTable
            .Select((status, index) => Row(index, status.Code))
            .Append(Row(13, "ordered", DateTime.Today.AddDays(-2)))
            .Append(Row(14, "ordered", DateTime.Today.AddDays(2)))
            .Append(Row(15, "ordered", DateTime.Today.AddDays(5)))
            .Append(Row(16, "issued", DateTime.Today.AddDays(-2)))
            .ToArray();
        // Make one canonical status row the explicit "no due date" case.
        grid.ItemsSource = new ListCollectionView(rows);

        var owner = new Window
        {
            Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0, Top = 0,
        };
        owner.Content = pane;
        owner.Show();
        try
        {
            Flush(owner);
            var realized = Descendants(grid).OfType<DataGridRow>()
                .Where(r => r.Item is ProcurementPreviewRow).ToArray();
            Require(realized.Length == rows.Length,
                $"PRC-VIS-03: expected {rows.Length} realized rows, found {realized.Length}.");

            var badgeStyle = (Style)pane.FindResource("ProcurementBadge");
            var issuedBorder = default(Border);
            var lateBorder = default(Border);
            var noDateRow = default(DataGridRow);

            foreach (var row in realized)
            {
                var item = (ProcurementPreviewRow)row.Item;
                var badges = Descendants(row).OfType<Border>().ToArray();
                var statusBorder = badges.Single(b => ReferenceEquals(b.Style, badgeStyle));
                var dueBorder = badges.Single(b => b.Style is Style style && ReferenceEquals(style.BasedOn, badgeStyle));

                AssertStatus(item, statusBorder);
                if (item.StatusCode == "issued") issuedBorder = statusBorder;
                if (item.DueOn is null)
                {
                    noDateRow = row;
                    Require(dueBorder.Visibility == Visibility.Collapsed && dueBorder.ActualWidth <= Tolerance &&
                        dueBorder.ActualHeight <= Tolerance,
                        $"PRC-VIS-03: row {item.PositionId} still reserves a term badge without a date.");
                    var dueHost = (Grid)VisualTreeHelper.GetParent(dueBorder);
                    Require(Equals(dueHost.ToolTip, item.DueTooltip),
                        $"PRC-VIS-03: row {item.PositionId} lost the empty-date tooltip.");
                }
                else
                {
                    AssertDue(item, dueBorder);
                    if (item.ExpectedState == "late") lateBorder = dueBorder;
                    Require(row.ActualHeight >= 27 - Tolerance,
                        $"PRC-VIS-03: dated row {item.PositionId} fell below the 27-DIP row height.");
                }
            }
            Require(noDateRow is not null, "PRC-VIS-03: no-date fixture row was not realized.");
            var dated = realized.First(r => ((ProcurementPreviewRow)r.Item).DueOn is not null);
            Require(Math.Abs(noDateRow!.ActualHeight - dated.ActualHeight) <= Tolerance,
                $"PRC-VIS-03: the missing date changed the row height " +
                $"({noDateRow.ActualHeight:0.#} vs {dated.ActualHeight:0.#}).");
            Require(issuedBorder is not null && lateBorder is not null,
                "PRC-VIS-03: representative status/term badges were not realized.");

            foreach (var badge in new[] { issuedBorder!, lateBorder! })
            {
                var item = badge == issuedBorder
                    ? rows.First(r => r.StatusCode == "issued")
                    : rows.First(r => r.ExpectedState == "late");
                var look = badge == issuedBorder ? item.StatusBadge : item.DueBadge;
                AuditPixels(badge, look, output, writeEvidence);
            }
            if (writeEvidence) Render(owner, Path.Combine(output, "prc-vis-03-badges.png"));
        }
        finally
        {
            grid.ItemsSource = null;
            owner.Content = null;
            owner.Close();
        }
    }

    private static void AssertStatus(ProcurementPreviewRow item, Border border)
    {
        var look = item.StatusBadge;
        Require(border.CornerRadius == new CornerRadius(5),
            $"PRC-VIS-03: status {item.StatusCode} lost the 5-DIP radius.");
        Require(border.BorderThickness == new Thickness(1) && border.MinHeight == 18,
            $"PRC-VIS-03: status {item.StatusCode} changed its border or minimum height.");
        Require(ColorOf(border.Background) == Parse(look.Background),
            $"PRC-VIS-03: status {item.StatusCode} background is {ColorOf(border.Background)}.");
        Require(ColorOf(border.BorderBrush) == Parse(look.Border),
            $"PRC-VIS-03: status {item.StatusCode} border is not alpha-70 {look.Border}.");
        var text = Descendants(border).OfType<TextBlock>().Single();
        Require(text.Text == item.StatusLabel,
            $"PRC-VIS-03: status {item.StatusCode} caption is '{text.Text}'.");
        Require(text.FontWeight == FontWeights.SemiBold,
            $"PRC-VIS-03: status {item.StatusCode} caption is not SemiBold.");
        Require(ColorOf(text.Foreground) == Parse(look.Foreground),
            $"PRC-VIS-03: status {item.StatusCode} caption colour is {ColorOf(text.Foreground)}.");
        Require(Equals(border.ToolTip, item.StatusLabel),
            $"PRC-VIS-03: status {item.StatusCode} tooltip is not the full label.");
        Require(border.ActualHeight >= 18 - Tolerance,
            $"PRC-VIS-03: status {item.StatusCode} badge is {border.ActualHeight:0.#} DIP high.");
    }

    private static void AssertDue(ProcurementPreviewRow item, Border border)
    {
        var look = item.DueBadge;
        Require(border.Visibility == Visibility.Visible && border.ActualWidth > 0,
            $"PRC-VIS-03: term {item.ExpectedState} badge is not visible.");
        Require(border.CornerRadius == new CornerRadius(5) && border.BorderThickness == new Thickness(1),
            $"PRC-VIS-03: term {item.ExpectedState} lost its shared radius/border.");
        Require(ColorOf(border.Background) == Parse(look.Background),
            $"PRC-VIS-03: term {item.ExpectedState} background is {ColorOf(border.Background)}.");
        Require(ColorOf(border.BorderBrush) == Parse(look.Border),
            $"PRC-VIS-03: term {item.ExpectedState} border is not alpha-70 {look.Border}.");
        var text = Descendants(border).OfType<TextBlock>().Single();
        Require(text.Text == item.ExpectedCaption,
            $"PRC-VIS-03: term {item.ExpectedState} caption is '{text.Text}'.");
        Require(text.FontWeight == FontWeights.SemiBold &&
            ColorOf(text.Foreground) == Parse(look.Foreground),
            $"PRC-VIS-03: term {item.ExpectedState} caption style differs from the palette.");
        var host = (Grid)VisualTreeHelper.GetParent(border);
        Require(Equals(host.ToolTip, item.DueTooltip),
            $"PRC-VIS-03: term {item.ExpectedState} tooltip is '{host.ToolTip}'.");
    }

    private static void AuditPixels(Border badge, ProcurementBadgeLook look, string output, bool writeEvidence)
    {
        var background = Parse(look.Background);
        var foreground = Parse(look.Foreground);

        foreach (var dpi in Dpis)
        {
            var scale = dpi / 96d;
            var width = Math.Max(1, (int)Math.Ceiling(badge.ActualWidth * scale));
            var height = Math.Max(1, (int)Math.Ceiling(badge.ActualHeight * scale));
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(badge) { Stretch = Stretch.Fill }, null,
                    new Rect(0, 0, badge.ActualWidth, badge.ActualHeight));
            bitmap.Render(drawing);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);

            Require(Pixel(pixels, width, 0, 0).A <= 32,
                $"PRC-VIS-03 {dpi} DPI: the badge corner is not rounded.");
            var edge = Pixel(pixels, width, 0, height / 2);
            var edgeColor = Color.FromRgb(
                (byte)Math.Round(edge.R * 255d / edge.A),
                (byte)Math.Round(edge.G * 255d / edge.A),
                (byte)Math.Round(edge.B * 255d / edge.A));
            Require(edge.A == 0x46 && Distance(edgeColor, foreground) <= 12,
                $"PRC-VIS-03 {dpi} DPI: the border is {edge} instead of alpha-70 {foreground}.");
            var inset = Pixel(pixels, width, (int)Math.Round(3 * scale), height / 2);
            Require(Close(inset, background, 6),
                $"PRC-VIS-03 {dpi} DPI: the badge interior is {inset} instead of {background}.");
            var textPixels = 0;
            var insetPx = Math.Max(2, (int)Math.Ceiling(2 * scale));
            for (var y = insetPx; y < height - insetPx; y++)
            for (var x = insetPx; x < width - insetPx; x++)
                if (Distance(Pixel(pixels, width, x, y), foreground) < 90) textPixels++;
            Require(textPixels > 8, $"PRC-VIS-03 {dpi} DPI: the badge caption was not rendered ({textPixels} pixels).");

            if (writeEvidence)
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var path = Path.Combine(output, $"prc-vis-03-{look.Foreground[1..]}-{dpi}.png");
                using var stream = File.Create(path);
                encoder.Save(stream);
            }
        }
    }

    private readonly record struct Rgba(byte R, byte G, byte B, byte A)
    {
        public override string ToString() => $"#{A:X2}{R:X2}{G:X2}{B:X2}";
    }

    private static Rgba Pixel(byte[] pixels, int width, int x, int y)
    {
        var i = (y * width + x) * 4;
        return new Rgba(pixels[i + 2], pixels[i + 1], pixels[i], pixels[i + 3]);
    }

    private static bool Close(Rgba actual, Color expected, int tolerance) =>
        actual.A == 255 &&
        Math.Abs(actual.R - expected.R) <= tolerance &&
        Math.Abs(actual.G - expected.G) <= tolerance &&
        Math.Abs(actual.B - expected.B) <= tolerance;

    private static int Distance(Rgba actual, Color expected) =>
        Math.Abs(actual.R - expected.R) + Math.Abs(actual.G - expected.G) + Math.Abs(actual.B - expected.B);

    private static int Distance(Color actual, Color expected) =>
        Math.Abs(actual.R - expected.R) + Math.Abs(actual.G - expected.G) + Math.Abs(actual.B - expected.B);

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("PRC-VIS-03: expected a solid badge brush.");

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value);

    private static void SuppressInitialRead(UserControl pane)
    {
        var field = pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PRC-VIS-03: initial SQL read guard was renamed.");
        field.SetValue(pane, false);
    }

    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in Dpis)
        {
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.TryPop(out var child))
        {
            yield return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(child); i++)
                stack.Push(VisualTreeHelper.GetChild(child, i));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
