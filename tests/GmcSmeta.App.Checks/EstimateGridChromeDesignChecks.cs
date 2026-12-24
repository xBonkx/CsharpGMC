using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Domain;
using static CostTabToolbarChecks;
using static EstimateGridDesignChecks;
using Path = System.IO.Path;

internal static class EstimateGridChromeDesignChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView view, string output)
    {
        var grid = Named<DataGrid>(view, "EstimateGrid");
        var frame = Named<SummaryTableFrame>(view, "EstimateTablePanel");
        var window = Window.GetWindow(view);
        var document = (EstimateDocument)typeof(EstimateView).GetField("_estimate", Private)!.GetValue(view)!;
        var directory = Directory.CreateDirectory(output).FullName;
        var size = new Size(window.Width, window.Height);
        try
        {
            window.Width = 1920;
            window.UpdateLayout();
            CheckAddRow(view);
            if (document.ContractId == 2)
            {
                CheckChrome(grid, frame, directory);
                CheckLockedAddRow(view, document);
            }
            else
                EstimateGridLayoutDesignChecks.CheckStageLayout(view, grid, directory);
            CheckFooter(view, grid, frame, window, directory, document.ContractId);
        }
        finally
        {
            window.Width = size.Width;
            window.Height = size.Height;
            window.UpdateLayout();
        }
    }

    private static void CheckChrome(DataGrid grid, SummaryTableFrame frame, string output)
    {
        var price = grid.Columns.Single(column => column.SortMemberPath == "price");
        var rows = grid.Items.OfType<EditableEstimateRow>();
        var missing = rows.First(row => row.HasNoPrice);
        var priced = rows.First(row => !row.IsSystem && !row.IsSub && row.Source.Price > 0);
        var system = rows.First(row => row.IsSystem);
        grid.UnselectAll();
        var cell = Cell(grid, missing, price);
        var label = Walk<TextBlock>(cell).Single();
        Require(label.Text == "—" && label.TextAlignment == TextAlignment.Right &&
            Paint(label.Foreground) == "#FFDC2626", "Missing price must be a red right-aligned dash");
        Require(Paint(cell.Background) == "#FFFDF0F0", "Missing price cell warning color");
        var pixels = Raster(cell);
        foreach (var (x, y) in new[] { (2, 2), (2, pixels.PixelHeight - 3), (pixels.PixelWidth - 3, 2) })
            Require(Pixel(pixels, x, y) == Color.FromRgb(253, 240, 240), $"Warning paint at {x},{y}: {Pixel(pixels, x, y)}");
        CheckGridLines(cell, grid);
        CheckRowPaint(grid, priced, price, "#FFFFFFFF");
        CheckRowPaint(grid, system, price, "#FFF1F4F9");

        grid.SelectedItem = missing;
        grid.UpdateLayout();
        var selection = Paint((Brush)grid.FindResource("GridSelectionBrush"));
        Require(Paint(cell.Background) == selection && Paint(label.Foreground) == "#FF0F172A",
            "Selection must replace the missing-price palette");
        var position = label.TranslatePoint(new Point(), cell);
        grid.CurrentCell = new DataGridCellInfo(missing, price);
        Require(grid.BeginEdit(), "Missing price cell must enter editing");
        try
        {
            grid.UpdateLayout();
            var rectangle = (Rectangle)cell.Template.FindName("EstimateFocusFrame", cell);
            var editor = Walk<TextBox>(cell).Single();
            var host = (FrameworkElement)editor.Template.FindName("PART_ContentHost", editor);
            var actual = host.TranslatePoint(new Point(), cell);
            Require(Paint(rectangle.Stroke) == "#FF2563EB" && rectangle.StrokeThickness == 2 &&
                !rectangle.IsHitTestVisible && cell.BorderThickness == new Thickness(0) &&
                Math.Abs(actual.X - position.X) <= 1 && editor.TextAlignment == TextAlignment.Right,
                $"Expected 2 DIP overlay and stable price editor inset ({position.X:F1}/{actual.X:F1})");
            PairedDumpWriter.Capture(grid, Path.Combine(output, "grid-chrome-editor.png"));
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
        }

        CheckShortGrid(grid, frame, priced, system, price, output);
        Console.WriteLine("PASS row palettes, edge-to-edge warning, selected colors, price editor and responsive rounded frame.");
    }



    private static void CheckGridLines(DataGridCell cell, DataGrid grid)
    {
        Require(grid.GridLinesVisibility == DataGridGridLinesVisibility.All &&
            Paint(grid.HorizontalGridLinesBrush) == "#FFE4E8EF" &&
            Paint(grid.VerticalGridLinesBrush) == "#FFE4E8EF" && cell.BorderThickness == new Thickness(0),
            "Use the shared grid line brushes without an extra cell border");
        var image = Raster(cell);
        var line = Color.FromRgb(228, 232, 239);
        var x = image.PixelWidth - 1;
        var y = image.PixelHeight - 1;
        Require(Pixel(image, x, 2) == line && Pixel(image, x - 1, 2) != line &&
            Pixel(image, 2, y) == line && Pixel(image, 2, y - 1) != line,
            "The grid must paint a single trailing horizontal and vertical line at 96 DPI");
        Console.WriteLine("PASS gridline raster: one pixel at the trailing edges, #E4E8EF.");
    }

    private static void CheckShortGrid(DataGrid grid, SummaryTableFrame frame, EditableEstimateRow priced,
        EditableEstimateRow system, DataGridColumn price, string output)
    {
        var original = grid.ItemsSource;
        var nested = new EditableEstimateRow(system.Source with { Level = 1, Name = "Подсистема" });
        var group = new EditableEstimateRow(priced.Source with { Level = 2, Name = "Группа" })
        {
            GroupMemberIds = [1, 2],
            GroupHasNoPrice = true
        };
        try
        {
            grid.UnselectAll();
            grid.ItemsSource = new[] { system, nested, group, priced };
            grid.UpdateLayout();
            CheckRowPaint(grid, nested, price, "#FFE8F5FC");
            CheckRowPaint(grid, group, price, "#FFF5F8FF");
            Require(Paint(Cell(grid, group, price).Background) == "#FFFEE2E2", "Mixed group warning palette");
            grid.SelectedItem = nested;
            var nestedCell = Cell(grid, nested, price);
            Require(Paint(nestedCell.Foreground) == "#FF0F172A", "Selected subsection text must be dark");
            CheckFrame(frame);
            var raster = Raster(grid);
            Require(Pixel(raster, raster.PixelWidth / 2, raster.PixelHeight - 12) == Colors.White,
                "Space below short content must be white");
            PairedDumpWriter.Capture(frame, Path.Combine(output, "grid-chrome-short.png"));
            grid.ItemsSource = Array.Empty<EditableEstimateRow>();
            grid.UpdateLayout();
            raster = Raster(grid);
            Require(Pixel(raster, raster.PixelWidth / 2, raster.PixelHeight - 12) == Colors.White,
                "Empty table viewport must be white");
            CheckFrame(frame);
        }
        finally
        {
            grid.ItemsSource = original;
        }
    }

    private static void CheckRowPaint(DataGrid grid, EditableEstimateRow row, DataGridColumn column, string expected)
    {
        Cell(grid, row, column);
        var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
        Require(Paint(container.Background) == expected, $"Unexpected row palette for {row.Name}: {Paint(container.Background)}");
    }

    private static void CheckFrame(SummaryTableFrame frame)
    {
        var clip = (RectangleGeometry)frame.Clip;
        Require(frame.CornerRadius == new CornerRadius(12) && clip.RadiusX == 12 && clip.RadiusY == 12 &&
            Math.Abs(clip.Rect.Width - frame.ActualWidth) < .1 && Math.Abs(clip.Rect.Height - frame.ActualHeight) < .1 && !clip.FillContains(new Point(1, 1)) &&
            clip.FillContains(new Point(13, 1)), $"Rounded clip: radius {clip.RadiusX}/{clip.RadiusY}; clip {clip.Rect.Size}; render {frame.RenderSize}");
    }

    private static void CheckAddRow(EstimateView view)
    {
        var button = Named<Button>(view, "BottomAddRowButton");
        var plus = Walk<Viewbox>(button).Single();
        var origin = plus.TranslatePoint(new Point(), button);
        Require(Math.Abs(origin.X - 14) <= 1 && plus.ActualWidth == 20 && button.ActualHeight >= 32 &&
            button.Margin == new Thickness(0) && button.InputHitTest(new Point(40, button.ActualHeight / 2)) is not null,
            $"Bottom add-row button inset {origin.X:F1}, glyph {plus.ActualWidth:F1}, hit area {button.ActualHeight:F1} DIP");
        Console.WriteLine($"PASS bottom add-row button {origin.X:F1} DIP inset, {plus.ActualWidth:F0} DIP glyph, {button.ActualHeight:F0} DIP hit area.");
    }

    private static void CheckLockedAddRow(EstimateView view, EstimateDocument document)
    {
        var publish = typeof(EstimateView).GetMethod("SetDocument", Private)!;
        var metadata = (DocRow)typeof(EstimateView).GetField("_doc", Private)!.GetValue(view)!;
        var gate = (EstimateReloadGate)typeof(EstimateView).GetField("_reloadGate", Private)!.GetValue(view)!;
        Require(!metadata.IsStage && metadata.Id == document.ContractId, "Lock geometry requires the current ordinary demo estimate");
        void Publish(EstimateDocument snapshot)
        {
            // Publish a fixture snapshot for this view's current visit/request,
            // as a complete refresh (not an initial/sparse/receipt projection).
            var request = gate.NextRequest();
            var visit = (long)typeof(EstimateView).GetField("_scopedEstimateVisit", Private)!.GetValue(view)!;
            Require(publish.Invoke(view, [snapshot, metadata, null, request, visit, CancellationToken.None,
                null, null, null]) is true, "Current demo snapshot rejected publication");
        }
        try
        {
            Publish(document with { Locked = true });
            view.UpdateLayout();
            Require(!Named<Button>(view, "BottomAddRowButton").IsEnabled, "Bottom add-row must respect document lock");
        }
        finally
        {
            Publish(document);
        }
    }

    private static void CheckFooter(EstimateView view, DataGrid grid, SummaryTableFrame frame, Window window,
        string output, int id)
    {
        var footer = Named<DockPanel>(view, "TotalsFooterPanel");
        var viewport = Named<ScrollViewer>(view, "TotalsCardsViewport");
        var toggle = Named<Button>(view, "ToggleTotalsButton");
        foreach (var (width, height) in new[] { (1920, 1010), (870, 630) })
        {
            window.Width = width;
            window.Height = height;
            window.UpdateLayout();
            if (!viewport.IsVisible) Click(toggle);
            window.UpdateLayout();
            Program.PumpUntil(() => grid.ActualHeight > 50, "table space after footer layout");
            CheckFrame(frame);
            var expanded = footer.ActualHeight;
            var table = grid.ActualHeight;
            Require(viewport.MaxHeight <= Math.Clamp(view.ActualHeight * .42, 100, 360) + 1 &&
                viewport.ActualHeight <= viewport.MaxHeight + 1 && table >= 85,
                $"Footer cap: actual {viewport.ActualHeight:F0}, limit {viewport.MaxHeight:F0}, table {table:F0}");
            if (width == 870)
            {
                Require(viewport.ScrollableHeight > 0, "Excess card content must scroll inside the footer");
                PairedDumpWriter.Capture(view, Path.Combine(output, $"grid-chrome-{id}-{width}-expanded.png"));
            }
            Click(toggle);
            window.UpdateLayout();
            Require(!viewport.IsVisible && grid.ActualHeight >= table + expanded - footer.ActualHeight - 1,
                "Collapsed cards must return their working space to the grid");
            Console.WriteLine($"PASS footer {id}/{width}x{height}: table {table:F0} → {grid.ActualHeight:F0} DIP, cap {viewport.MaxHeight:F0} DIP.");
            PairedDumpWriter.Capture(frame, Path.Combine(output, $"grid-chrome-{id}-{width}.png"));
            if (width == 870)
                foreach (var dpi in new[] { 120, 144 })
                    PairedDumpWriter.Capture(frame, Path.Combine(output, $"grid-chrome-{id}-raster-{dpi}.png"), dpi);
            Click(toggle);
            window.UpdateLayout();
            Require(Math.Abs(grid.ActualHeight - table) <= 1, "Reopening totals restores the original table height");
        }
    }

    private static string Paint(Brush brush) => ((SolidColorBrush)brush).Color.ToString();

    private static RenderTargetBitmap Raster(FrameworkElement element)
    {
        var raster = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(element), null, new Rect(element.RenderSize));
        raster.Render(visual);
        return raster;
    }

    private static Color Pixel(BitmapSource raster, int x, int y)
    {
        var bytes = new byte[4];
        raster.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }
}
