using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Db;
using static CostTabToolbarChecks;

internal static class KpTotalsDesignChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>Accent retail tile and the margin tile runs (KP-TOT-21/22).</summary>
    private static Dictionary<string, object> TileDetail(EstimateTotalsPanel panel, Border[] tiles,
        BitmapSource bitmap, byte[] pixels)
    {
        static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");
        string? Brightest(FrameworkElement element)
        {
            var o = element.TranslatePoint(new Point(), panel);
            int best = -1; string? color = null;
            for (var y = (int)Math.Round(o.Y); y < o.Y + element.ActualHeight; y++)
                for (var x = (int)Math.Round(o.X); x < o.X + element.ActualWidth; x++)
                {
                    if (x < 0 || y < 0 || x >= bitmap.PixelWidth || y >= bitmap.PixelHeight) continue;
                    var i = (y * bitmap.PixelWidth + x) * 4;
                    var key = pixels[i] + pixels[i + 1] + pixels[i + 2];
                    if (key <= best) continue;
                    best = key; color = Hex(Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]));
                }
            return color;
        }
        var sell = tiles[1];
        var sellPoint = sell.TranslatePoint(new Point(), panel);
        string Pixel(double x, double y)
        {
            var i = ((int)Math.Round(y)) * bitmap.PixelWidth * 4 + (int)Math.Round(x) * 4;
            return Hex(Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]));
        }
        var gradient = sell.Background as LinearGradientBrush;
        var caption = Named<TextBlock>(panel, "TotalsTileSellCaption");
        var label = Named<TextBlock>(panel, "TotalsTileMarginValue");
        var typeface = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, FontStretches.Normal);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        double Advance(string text) => new FormattedText(text, culture, FlowDirection.LeftToRight, typeface,
            label.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
        var parts = label.Text.Split("  ·  ");
        var money = parts[0];
        var pct = parts.Length > 1 ? parts[1] : "";
        return new Dictionary<string, object>
        {
            ["accent"] = new Dictionary<string, object>
            {
                ["border"] = sell.BorderThickness.Left == 0 ? "none" : sell.BorderThickness.Left + "px solid " + Hex(((SolidColorBrush)sell.BorderBrush).Color),
                ["radius"] = sell.CornerRadius.TopLeft + "px",
                ["stops"] = gradient is null ? new List<object>() : gradient.GradientStops.Select(g => (object)new Dictionary<string, object> { ["offset"] = g.Offset, ["color"] = Hex(g.Color) }).ToList(),
                ["direction"] = gradient is null ? "" : $"{gradient.StartPoint.X},{gradient.StartPoint.Y},{gradient.EndPoint.X},{gradient.EndPoint.Y}",
                ["caption"] = caption.Text, ["captionColor"] = Brightest(caption), ["valueColor"] = Brightest(Named<TextBlock>(panel, "TotalsTileSellValue")),
                ["pxTL"] = Pixel(sellPoint.X + 6, sellPoint.Y + 6), ["pxBR"] = Pixel(sellPoint.X + sell.ActualWidth - 7, sellPoint.Y + sell.ActualHeight - 7),
                ["edge"] = Pixel(sellPoint.X + sell.ActualWidth / 2, sellPoint.Y + 1), ["h"] = sell.ActualHeight,
            },
            ["margin"] = new Dictionary<string, object>
            {
                ["text"] = label.Text, ["fontPt"] = label.FontSize * 72 / 96, ["bold"] = label.FontWeight == FontWeights.Bold,
                ["color"] = Hex(((SolidColorBrush)label.Foreground).Color),
                ["sumW"] = Advance(money), ["gap1"] = Advance(money + "  ") - Advance(money), ["dotW"] = Advance("·"),
                ["gap2"] = Advance(money + "  ·  ") - Advance(money + "  ·"), ["pctW"] = Advance(pct), ["totalW"] = Advance(label.Text),
                ["labelW"] = label.ActualWidth, ["labelH"] = label.ActualHeight, ["innerW"] = label.ActualWidth,
                ["tileH"] = tiles[2].ActualHeight, ["wrap"] = label.TextWrapping.ToString(),
            },
        };
    }

    internal static void Run(EstimateView view, string output)
    {
        var window = Window.GetWindow(view);
        var tabs = Named<StackPanel>(view, "KpDocumentTabs");
        Named<RadioButton>(view, "TotalsModeTab").IsChecked = true;
        var ready = typeof(EstimateView).GetProperty("TotalsSnapshotReady", Private)!;
        Program.PumpUntil(() => (bool)ready.GetValue(view)!, "open live KP totals");
        var panel = (EstimateTotalsPanel)Named<Border>(view, "TotalsPanel").Child;
        var grid = Named<DataGrid>(panel, "TotalsGrid");
        var field = typeof(EstimateView).GetField("_costTotalsData", Private)!;
        var show = typeof(EstimateView).GetMethod("TotalsShow", Private)!;
        var original = (CostTotalsData)field.GetValue(view)!;
        var wide = window.Width;
        var height = window.Height;
        var lines = new CostTotalsLine[]
        {
            new("mat", "Материалы", 100, 25.40m, false, false),
            new("smr", "СМР (монтаж)", 15, 15, false, true),
            new("pnr", "ПНР (пусконаладка)", 20, 0, true, true),
            new("trans", "Транспортные", null, 50, true, true),
            new("consumables", "Расходные материалы", 8, null, true, false),
            new("other", "Прочие расходы", null, null, true, false),
            new("reserve", "Непредвиденные", 0, null, true, false),
        };
        var fixture = new CostTotalsData(lines, 0, false, 22, 0, 90.40m, false, true);
        try
        {
            CheckMatrix(grid, "sql-original", original.Lines);
            foreach (var (name, data) in new[]
            {
                ("normal", fixture),
                ("signed", fixture with
                {
                    Lines = lines.Select(line => line with { SellEditable = false }).ToArray(),
                    Locked = true, SmrEditable = false,
                }),
                ("vat", fixture with
                {
                    Lines = lines.Select(line => line.Key == "mat" ? line with { Sell = 125.40m } : line).ToArray(),
                    VatTop = true, Vat = 41.89m, Total = 232.29m,
                }),
                // KP-TOT-22: a long margin sum must not run over the percentage
                ("long", fixture with
                {
                    Lines = lines.Select(line => line.Key == "mat" ? line with { Cost = 123456789.12m, Sell = 234567890.34m } : line).ToArray(),
                }),
            })
            {
                field.SetValue(view, data);
                show.Invoke(view, [false]);
                window.UpdateLayout();
                CheckMatrix(grid, name, data.Lines);
                CheckLayout(view, panel, grid, tabs);
                grid.UnselectAllCells();
                grid.ScrollIntoView(grid.Items[0]);
                window.UpdateLayout();
                var samples = grid.Items.OfType<EstimateView.TotalsRow>().Select(row => new
                {
                    row.Key, row.CostText, row.SellText, row.MarginText, row.PctText,
                    row.CostEditable, row.SellEditable, row.MarginNeg,
                }).ToArray();
                PairedDumpWriter.Write(output, name + ".json", samples);
                foreach (var dpi in new[] { 96, 120, 144 })
                    PairedDumpWriter.Capture(panel, Path.Combine(output, $"{name}-{dpi}.png"), dpi);
                if (name == "normal") CheckRaster(grid, output);
                PairedDumpWriter.Write(output, name + "-wide-geometry.json", Geometry(view, panel, grid, "wide"));
            }
            window.Width = 870;
            window.Height = 630;
            window.UpdateLayout();
            CheckLayout(view, panel, grid, tabs);
            PairedDumpWriter.Capture(panel, Path.Combine(output, "narrow-96.png"));
            PairedDumpWriter.Write(output, "vat-narrow-geometry.json", Geometry(view, panel, grid, "narrow"));
        }
        finally
        {
            field.SetValue(view, original);
            show.Invoke(view, [false]);
            Named<RadioButton>(view, "EstimateModeTab").IsChecked = true;
            window.Width = wide;
            window.Height = height;
        }
    }

    /// <summary>Geometry of the totals block in the schema of tools/local-qa/kp_totals_geometry.py (KP-TOT-11..22).</summary>
    private static object Geometry(EstimateView view, EstimateTotalsPanel panel, DataGrid grid, string tag)
    {
        static string Hex(Brush? brush) => brush is SolidColorBrush b ? "#" + b.Color.R.ToString("X2") + b.Color.G.ToString("X2") + b.Color.B.ToString("X2") : "null";
        Point At(FrameworkElement element) => element.TranslatePoint(new Point(), panel);
        var frame = Walk<SummaryTableFrame>(panel).Single();
        var costTile = (Border)((StackPanel)Named<TextBlock>(panel, "TotalsTileCostValue").Parent).Parent;
        var tiles = ((Grid)costTile.Parent).Children.OfType<Border>().OrderBy(b => b.Margin.Left).ToArray();
        var content = (StackPanel)frame.Parent;
        var headers = Walk<DataGridColumnHeader>(grid).Where(h => h.Column is not null).OrderBy(h => grid.Columns.IndexOf(h.Column)).ToList();
        var rows = Walk<DataGridRow>(grid).OrderBy(r => grid.ItemContainerGenerator.IndexFromContainer(r)).ToList();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(panel);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        string Pixel(double x, double y)
        {
            var o = ((int)Math.Round(y)) * bitmap.PixelWidth * 4 + (int)Math.Round(x) * 4;
            if (x < 0 || y < 0 || (int)Math.Round(x) >= bitmap.PixelWidth || (int)Math.Round(y) >= bitmap.PixelHeight) return "n/a";
            return "#" + pixels[o + 2].ToString("X2") + pixels[o + 1].ToString("X2") + pixels[o].ToString("X2");
        }
        var framePoint = At(frame); var tileBoxes = tiles.Select(At).ToArray();
        var total = rows.Last();
        var totalPoint = At(total);
        var cell = rows.SelectMany(r => Walk<DataGridCell>(r)).FirstOrDefault();
        var geometry = new Dictionary<string, object>
        {
            ["side"] = "wpf", ["tag"] = tag, ["width"] = panel.ActualWidth,
            ["contentW"] = content.ActualWidth, ["contentMaxW"] = content.MaxWidth,
            ["tiles"] = tiles.Select((t, i) => (object)new Dictionary<string, object>
                { ["x"] = tileBoxes[i].X, ["y"] = tileBoxes[i].Y, ["w"] = t.ActualWidth, ["h"] = t.ActualHeight }).ToList(),
            ["tileGap"] = tileBoxes[1].X - tileBoxes[0].X - tiles[0].ActualWidth,
            ["tileMinW"] = tiles[0].MinWidth, ["tilePadding"] = $"{tiles[0].Padding.Left},{tiles[0].Padding.Top}",
            ["tilesToTable"] = framePoint.Y - tileBoxes[0].Y - tiles[0].ActualHeight,
            ["tableW"] = frame.ActualWidth, ["tableX"] = framePoint.X, ["headerH"] = headers.Max(h => h.ActualHeight),
            ["headerAlign"] = headers.Select(h => Walk<TextBlock>(h).First().TextAlignment switch
            { TextAlignment.Left => "Left", TextAlignment.Right => "Right", _ => "Center" }).ToList(),
            ["headerBg"] = Pixel(At(headers[0]).X + 6, At(headers[0]).Y + 6),
            ["colWidths"] = grid.Columns.Select(c => c.ActualWidth).ToList(),
            ["rowH"] = rows.Select(r => r.ActualHeight).ToList(), ["fontPt"] = grid.FontSize * 72 / 96,
            ["totalBg"] = Pixel(totalPoint.X + grid.Columns[0].ActualWidth - 6, totalPoint.Y + total.ActualHeight / 2),
            ["totalBold"] = Walk<TextBlock>(total).All(t => t.FontWeight == FontWeights.Bold),
            ["rightPad"] = cell?.Padding.Right ?? -1,
            ["frameBorder"] = $"1px solid {Hex(frame.BorderBrush)}", ["radius"] = frame.CornerRadius.TopLeft,
            ["afterTotal"] = frame.ActualHeight - frame.BorderThickness.Bottom - (At(grid).Y - framePoint.Y) - grid.ActualHeight,
            ["tableFontPt"] = grid.FontSize * 72 / 96,
            ["totalFontPt"] = Walk<TextBlock>(total).Select(t => t.FontSize * 72 / 96).DefaultIfEmpty(-1).Min(),
            ["lastBold"] = Walk<TextBlock>(total).All(t => t.FontWeight == FontWeights.Bold),
            // a bold ИТОГО must keep the text of every column on the same baseline as ordinary rows
            ["baseline"] = new[] { rows[0], total }.Select(r =>
            {
                var cellText = Walk<DataGridCell>(r).SelectMany(Walk<TextBlock>).First(t => t.Text.Length > 0);
                var cellBox = (DataGridCell)cellText.Parent!;
                return (object)new Dictionary<string, object>
                { ["dy"] = cellText.TranslatePoint(new Point(), cellBox).Y, ["h"] = cellText.ActualHeight, ["fontSize"] = cellText.FontSize };
            }).ToList(),
        };
        foreach (var (key, value) in TileDetail(panel, tiles, bitmap, pixels)) geometry[key] = value;
        return geometry;
    }

    private static void CheckLayout(EstimateView view, EstimateTotalsPanel panel, DataGrid grid, StackPanel tabs)
    {
        double X(FrameworkElement element) => element.TranslatePoint(new Point(), view).X;
        var frame = Walk<SummaryTableFrame>(panel).Single();
        var tile = (Border)((StackPanel)Named<TextBlock>(panel, "TotalsTileCostValue").Parent).Parent;
        Require(Math.Abs(X(tile) - X(tabs)) <= 1 && Math.Abs(X(frame) - X(tabs)) <= 1 &&
            Math.Abs(X(grid) - X(frame) - 1) <= 1, $"Tabs/cards/table left edge: {X(tabs)}, {X(tile)}, {X(frame)}, {X(grid)}");
    }

    private static void CheckMatrix(DataGrid grid, string name, IReadOnlyList<CostTotalsLine> lines)
    {
        int tested = 0;
        var rows = grid.Items.OfType<EstimateView.TotalsRow>().ToArray();
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            var definition = lines.FirstOrDefault(line => line.Key == row.Key);
            foreach (var column in grid.Columns)
            {
                grid.UnselectAllCells();
                var cell = Cell(grid, row, column);
                var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
                string expectedRow = row.IsSubtotal ? "#FFF1F4F9" : index % 2 == 0 ? "#FFFFFFFF" : "#FFF9FAFC";
                Require(container.Background?.ToString() == expectedRow, $"{name} {row.Key}: row background {container.Background}");
                var editable = column.SortMemberPath switch
                {
                    "cost" => definition?.CostEditable == true,
                    "sell" => definition?.SellEditable == true,
                    _ => false,
                };
                Require((cell.Background?.ToString() == "#FFFFF7E6") == editable,
                    $"{name} {row.Key}/{column.SortMemberPath}: editable fill");
                var label = Walk<TextBlock>(cell).Single();
                if (column.SortMemberPath != "name")
                    Require(label.TextAlignment == TextAlignment.Right, "Numeric cells, blanks and dashes align right");
                if (column.SortMemberPath is "margin" or "pct")
                    Require((label.Foreground?.ToString() == "#FFDC2626") == row.MarginNeg,
                        $"{name} {row.Key}/{column.SortMemberPath}: margin color {label.Foreground}");
                grid.CurrentCell = new DataGridCellInfo(row, column);
                var entered = grid.BeginEdit();
                try
                {
                    Require(entered == editable, $"{name} {row.Key}/{column.SortMemberPath}: actual editor={entered}");
                    if (entered && row.Key == "other")
                        Require(Walk<TextBox>(cell).Single().Text == "", "Blank editable expense opens an empty input");
                }
                finally
                {
                    grid.CancelEdit(DataGridEditingUnit.Cell);
                    grid.CancelEdit(DataGridEditingUnit.Row);
                }
                tested++;
            }
        }
        Require(tested == rows.Length * 5 && rows.Length is 8 or 10, "Incomplete totals cell matrix");
        Console.WriteLine($"PASS {name}: {tested} totals cells and matching beginning-edit guards.");
    }

    private static DataGridCell Cell(DataGrid grid, object item, DataGridColumn column)
    {
        grid.ScrollIntoView(item, column);
        grid.UpdateLayout();
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item);
        return Walk<DataGridCell>(row).Single(cell => cell.Column == column);
    }

    private static void CheckRaster(DataGrid grid, string output)
    {
        var item = grid.Items.OfType<EstimateView.TotalsRow>().Single(row => row.Key == "other");
        var cell = Cell(grid, item, grid.Columns.Single(column => column.SortMemberPath == "cost"));
        var path = Path.Combine(output, "editable-gridlines.png");
        PairedDumpWriter.Capture(cell, path);
        var bitmap = new FormatConvertedBitmap(new BitmapImage(new Uri(Path.GetFullPath(path))), PixelFormats.Bgra32, null, 0);
        uint Pixel(int x, int y)
        {
            var bytes = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
            return BitConverter.ToUInt32(bytes);
        }
        var x = bitmap.PixelWidth - 1;
        var y = bitmap.PixelHeight - 1;
        Require(Pixel(x, 2) == 0xFFE4E8EF && Pixel(2, y) == 0xFFE4E8EF &&
            Pixel(x - 1, 2) == 0xFFFFF7E6 && Pixel(2, y - 1) == 0xFFFFF7E6,
            "Editable grid lines must remain one pixel wide over the yellow cell");
    }
}
