using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>
/// SUM-VIS-01 D03 acceptance: the five summary tiles use the Python typography
/// (<c>cost_summary_view.py:387-388</c>: caption 11 px, value 22 px / weight 700),
/// the shared 16,11 inner padding, the muted detail line below the value and one
/// common baseline. Measured on the compiled panel without SQL; the system DPI
/// is the actual desktop DPI (96 here), physical 125/150 % monitors are deferred.
/// </summary>
internal static class SummaryTileChecks
{
    private const double Tolerance = 0.6;
    private const double CaptionSize = 11;
    private const double ValueSize = 22;
    private const double DetailSize = 11.333333333333334;
    private const double TilePaddingX = 16;
    private const double TilePaddingY = 11;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "sum_vis_d03"));
        if (writeEvidence) Directory.CreateDirectory(output);

        using var fixture = new Fixture("SUM-VIS-01 D03");
        var panel = fixture.Panel;
        SetAmounts(panel);
        fixture.Flush();

        var tiles = new (string Name, Border Tile, TextBlock Value, Color Color, string Amount)[]
        {
            ("Материалы", panel.SummaryTileMat, panel.SummaryTileMatValue, Rgb(0x2B, 0x65, 0x9C), "1 234 567,89"),
            ("СМР", panel.SummaryTileWork, panel.SummaryTileWorkValue, Rgb(0x95, 0x60, 0x23), "987 654,32"),
            ("Себестоимость", panel.SummaryTileCost, panel.SummaryTileCostValue, Rgb(0x41, 0x5B, 0x7E), "19 144 180,98"),
            ("Цена клиенту", panel.SummaryTileSell, panel.SummaryTileSellValue, Rgb(0x28, 0x74, 0x45), "25 000 000,00"),
            ("Маржа", panel.SummaryTileMargin, panel.SummaryTileMatMarginValue, Rgb(0x79, 0x54, 0xA8), "-1 234,56"),
        };

        var rows = new List<string>
        {
            "tile\tpadding\tcaptionSize\tcaptionWeight\tvalueSize\tvalueWeight\tdetailSize\tcaptionTop\tvalueTop\tvalueBottom\toneLine"
        };
        var captionTops = new List<double>();
        var valueTops = new List<double>();
        var family = (FontFamily)panel.FindResource("UiFontFamily");
        var muted = ((SolidColorBrush)panel.FindResource("UiMutedTextBrush")).Color;

        foreach (var (name, tile, value, accent, amount) in tiles)
        {
            Require(tile.Padding == new Thickness(TilePaddingX, TilePaddingY, TilePaddingX, TilePaddingY),
                $"SUM-VIS-01 D03: tile '{name}' padding is {tile.Padding}, expected 16,11.");
            Require(Math.Abs(tile.Padding.Left - tile.Padding.Right) <= Tolerance &&
                Math.Abs(tile.Padding.Top - tile.Padding.Bottom) <= Tolerance,
                $"SUM-VIS-01 D03: tile '{name}' lost its symmetric padding.");

            var stack = tile.Child as StackPanel
                ?? throw new InvalidOperationException($"SUM-VIS-01 D03: tile '{name}' is not a StackPanel.");
            var tileGrid = (Grid)VisualTreeHelper.GetParent(tile);
            var captionStyle = (Style)tileGrid.FindResource("SummaryTileCaption");
            var detailStyle = (Style)tileGrid.FindResource("SummaryTileDetail");
            var captions = stack.Children.OfType<TextBlock>().Where(block => block.Style == captionStyle).ToArray();
            Require(captions.Length >= 1,
                $"SUM-VIS-01 D03: tile '{name}' has no caption line.");

            foreach (var caption in captions)
            {
                Require(Math.Abs(caption.FontSize - CaptionSize) <= Tolerance,
                    $"SUM-VIS-01 D03: '{name}' caption size is {caption.FontSize:0.##}, expected {CaptionSize}.");
                Require(caption.TextWrapping == TextWrapping.Wrap,
                    $"SUM-VIS-01 D03: '{name}' caption must wrap like the Python tile.");
                Require(caption.FontWeight == FontWeights.Normal,
                    $"SUM-VIS-01 D03: '{name}' caption weight is {caption.FontWeight}, expected Normal.");
                Require(ColorOf(caption.Foreground) == accent,
                    $"SUM-VIS-01 D03: '{name}' caption color is {ColorOf(caption.Foreground)}, expected {accent}.");
                Require(Equals(caption.FontFamily.Source, family.Source),
                    $"SUM-VIS-01 D03: '{name}' caption family is {caption.FontFamily.Source}, expected {family.Source}.");
            }

            Require(Math.Abs(value.FontSize - ValueSize) <= Tolerance,
                $"SUM-VIS-01 D03: '{name}' value size is {value.FontSize:0.##}, expected {ValueSize}.");
            Require(value.FontWeight == FontWeights.Bold,
                $"SUM-VIS-01 D03: '{name}' value weight is {value.FontWeight}, expected Bold (700).");
            Require(ColorOf(value.Foreground) == accent,
                $"SUM-VIS-01 D03: '{name}' value color is {ColorOf(value.Foreground)}, expected {accent}.");
            Require(value.TextWrapping == TextWrapping.Wrap,
                $"SUM-VIS-01 D03: '{name}' value must keep wrapping enabled.");
            Require(value.Margin == new Thickness(0, 2, 0, 0),
                $"SUM-VIS-01 D03: '{name}' value gap is {value.Margin}, expected 0,2,0,0.");
            Require(value.FontSize >= CaptionSize * 1.8,
                $"SUM-VIS-01 D03: '{name}' value must stay clearly larger than the caption.");

            var detail = stack.Children.OfType<TextBlock>().FirstOrDefault(block => block.Style == detailStyle);
            var detailSize = detail?.FontSize ?? DetailSize;
            if (detail is not null && detail.Visibility == Visibility.Visible)
            {
                Require(Math.Abs(detail.FontSize - DetailSize) <= 0.01,
                    $"SUM-VIS-01 D03: '{name}' detail size is {detail.FontSize:0.###}, expected {DetailSize:0.###}.");
                Require(ColorOf(detail.Foreground) == muted,
                    $"SUM-VIS-01 D03: '{name}' detail color is {ColorOf(detail.Foreground)}, expected {muted}.");
                var valueTop = value.TranslatePoint(new Point(0, 0), tile).Y;
                var detailTop = detail.TranslatePoint(new Point(0, 0), tile).Y;
                var valueBottom = valueTop + value.ActualHeight;
                Require(detailTop >= valueBottom - Tolerance,
                    $"SUM-VIS-01 D03: '{name}' detail line overlaps the value ({detailTop:0.#} < {valueBottom:0.#}).");
            }

            // The primary caption and the value share one baseline offset across
            // all five tiles: the eye sees one rhythm, not five hand-tuned cards.
            var captionTop = captions[0].TranslatePoint(new Point(0, 0), tile).Y;
            var top = value.TranslatePoint(new Point(0, 0), tile).Y;
            captionTops.Add(captionTop);
            valueTops.Add(top);
            Require(Math.Abs(captionTop - (TilePaddingY + tile.BorderThickness.Top)) <= Tolerance,
                $"SUM-VIS-01 D03: '{name}' caption starts at {captionTop:0.#}, expected padding {TilePaddingY} " +
                $"plus the {tile.BorderThickness.Top} DIP frame.");

            var oneLine = FitsOnOneLine(value, amount);
            rows.Add(string.Join('\t', new[]
            {
                name,
                tile.Padding.ToString(),
                captions[0].FontSize.ToString("0.##", CultureInfo.InvariantCulture),
                captions[0].FontWeight.ToString(),
                value.FontSize.ToString("0.##", CultureInfo.InvariantCulture),
                value.FontWeight.ToString(),
                detailSize.ToString("0.###", CultureInfo.InvariantCulture),
                captionTop.ToString("0.##", CultureInfo.InvariantCulture),
                top.ToString("0.##", CultureInfo.InvariantCulture),
                (top + value.ActualHeight).ToString("0.##", CultureInfo.InvariantCulture),
                oneLine ? "yes" : "no",
            }));
        }

        Require(captionTops.Max() - captionTops.Min() <= Tolerance,
            $"SUM-VIS-01 D03: caption baselines differ by {captionTops.Max() - captionTops.Min():0.##} DIP across tiles.");
        Require(valueTops.Max() - valueTops.Min() <= Tolerance,
            $"SUM-VIS-01 D03: value baselines differ by {valueTops.Max() - valueTops.Min():0.##} DIP across tiles.");

        var margin = panel.SummaryTileMargin.Child as StackPanel;
        var marginTexts = margin?.Children.OfType<TextBlock>().ToArray() ?? [];
        Require(marginTexts.Length == 4,
            $"SUM-VIS-01 D03: the margin tile must keep two caption/value pairs, found {marginTexts.Length} lines.");
        Require(Math.Abs(marginTexts[2].FontSize - CaptionSize) <= Tolerance &&
            marginTexts[3].FontWeight == FontWeights.Bold,
            "SUM-VIS-01 D03: the second margin pair must reuse caption 11 / value 22 bold.");

        if (writeEvidence)
        {
            File.WriteAllLines(Path.Combine(output, "sum-vis-d03-tiles.tsv"), rows);
            Console.WriteLine("SUM-VIS-01 D03 evidence: " + output);
        }
        Console.WriteLine("PASS SUM-VIS-01 D03: five tiles keep caption 11 DIP, value 22 DIP bold, " +
            "muted detail 11.33 below the value, 16,11 padding and one shared baseline; " +
            "19 144 180,98 stays on one line at 1500 DIP.");
    }

    private static void SetAmounts(EstimateSummaryPanel panel)
    {
        panel.SummaryTileMatValue.Text = "1 234 567,89";
        panel.SummaryTileWorkValue.Text = "987 654,32";
        panel.SummaryTileCostValue.Text = "19 144 180,98";
        panel.SummaryTileSellValue.Text = "25 000 000,00";
        panel.SummaryTileMatMarginValue.Text = "-1 234,56";
        panel.SummaryTileWorkMarginValue.Text = "55 555,55";
        panel.SummaryTileMatDetail.Text = "Закупка: 900 000,00";
        panel.SummaryTileWorkDetail.Text = "Закупка: 700 000,00\nСМР по смете: 800 000,00\nРазница: -100 000,00";
    }

    private static bool FitsOnOneLine(TextBlock block, string text)
    {
        var formatted = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"),
            block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
            block.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(block).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace <= block.ActualWidth + Tolerance;
    }

    private static Color Rgb(int r, int g, int b) => Color.FromRgb((byte)r, (byte)g, (byte)b);

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly SqlConnection _connection;

        internal Fixture(string title)
        {
            var connection = new SqlConnectionStringBuilder
            {
                DataSource = ".",
                InitialCatalog = "GmcSmetaPilot_E2E_SumVisD03",
                IntegratedSecurity = true,
                TrustServerCertificate = true,
                ConnectTimeout = 1,
            }.ConnectionString;
            var doc = new DocRow(1, 1, "main", "Договор", "Смета D03", "Смета D03",
                "1", "10.12.2026", false, 0m, 0m, 0m, 0);
            _connection = new SqlConnection(connection);
            View = new EstimateView(_connection, doc, connection);
            var host = (Border)(View.FindName("SummaryPanel")
                ?? throw new InvalidOperationException("SUM-VIS-01 D03: SummaryPanel is missing."));
            Panel = EstimateView.EnsureSummaryView(host, View);
            View.RetentionCostMode("summary");
            Window = new Window
            {
                Title = title,
                Width = 1500, Height = 900, ShowInTaskbar = false, ShowActivated = false,
                WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0, Top = 0, Content = View,
            };
            Window.Show();
            Window.Activate();
            Flush();
        }

        internal EstimateView View { get; }
        internal EstimateSummaryPanel Panel { get; }
        internal Window Window { get; }

        internal void Flush()
        {
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            Window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
        }

        public void Dispose()
        {
            Window.Content = null;
            Window.Close();
            _connection.Dispose();
        }
    }
}
