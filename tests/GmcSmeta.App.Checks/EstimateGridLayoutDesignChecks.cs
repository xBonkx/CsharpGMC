using System.IO;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Domain;
using static CostTabToolbarChecks;
using static EstimateGridDesignChecks;

internal static class EstimateGridLayoutDesignChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView view, string output)
    {
        var grid = Named<DataGrid>(view, "EstimateGrid");
        var window = Window.GetWindow(view);
        var document = (EstimateDocument)typeof(EstimateView).GetField("_estimate", Private)!.GetValue(view)!;
        if (document.ContractId == 5)
        {
            CheckStageLayout(view, grid, output);
            return;
        }
        var originalWidth = window.Width;
        var columns = grid.Columns.ToDictionary(column => column.SortMemberPath);
        var defaults = (Dictionary<DataGridColumn, DataGridLength>)typeof(EstimateView)
            .GetField("_defaultEstimateWidths", Private)!.GetValue(view)!;
        var reference = new Dictionary<string, int>
        {
            ["number"] = 64, ["name"] = 460, ["basis"] = 150, ["unit"] = 64, ["qty"] = 80,
            ["price"] = 118, ["sum"] = 130, ["purchase"] = 110, ["work"] = 118,
            ["workTotal"] = 130, ["note"] = 170, ["areaUnit"] = 90, ["areaTotal"] = 90
        };
        foreach (var (key, width) in reference)
            Require(defaults[columns[key]].Value == width, $"Default width for {key}");

        var scroll = (ScrollViewer)grid.Template.FindName("DG_ScrollViewer", grid);
        var rows = grid.Items.OfType<EditableEstimateRow>().ToArray();
        var section = rows.First(row => row.IsSystem);
        var position = rows.First(row => !row.IsSystem);
        var priced = rows.First(row => !row.IsSystem && row.Source.Price == 142.50m);
        var directory = Directory.CreateDirectory(output).FullName;
        try
        {
            Fit(view, window, 1920);
            var wideNote = columns["note"].ActualWidth;
            Require(scroll.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed &&
                wideNote >= reference["note"], $"Wide view: viewport={scroll.ViewportWidth}, note={wideNote}, horizontal={scroll.ScrollableWidth}");
            CheckFormatting(grid, columns, position, priced);
            CheckTypography(grid, columns["name"], section, position);
            CheckZoom(view, grid, columns["name"], position);
            PairedDumpWriter.Capture(grid, Path.Combine(directory, "grid-layout-wide.png"));
            Fit(view, window, 1100);
            Require(columns["note"].ActualWidth < wideNote, "Note must release its spare width");
            Fit(view, window, 750);
            Require(scroll.ComputedHorizontalScrollBarVisibility == Visibility.Visible,
                $"Narrow viewport must scroll: viewport={scroll.ViewportWidth}, horizontal={scroll.ScrollableWidth}");
            CheckScrollBars(scroll);
            Fit(view, window, 1920);
            Require(Math.Abs(columns["note"].ActualWidth - wideNote) <= 1 &&
                scroll.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed,
                "Growing the window must restore note width and hide the scrollbar");
            CheckLongPrice(view, grid, window, columns, section, priced, directory);
            CheckColumnVisibility(view, grid, columns);
            Console.WriteLine($"PASS grid fit and styles: note {wideNote:F1} DIP at 1920, repeated fit restored.");
        }
        finally
        {
            Fit(view, window, originalWidth);
        }
    }

    internal static void CheckStageLayout(EstimateView view, DataGrid grid, string output)
    {
        view.RequestInlineStages();
        var stages = (List<DataGridColumn>)typeof(EstimateView)
            .GetField("_inlineStageColumns", Private)!.GetValue(view)!;
        try
        {
            Program.PumpUntil(() => stages.Count >= 2 && grid.Items.OfType<EditableEstimateRow>()
                .Any(row => !row.IsSystem && row.StageDisplay.Count >= 2), "inline stage and remainder columns");
            var stage = stages.First(column => !column.IsReadOnly);
            var stageIndex = stages.IndexOf(stage);
            var row = grid.Items.OfType<EditableEstimateRow>().First(item => !item.IsSystem && !item.IsSub &&
                item.StageDisplay.Count > stageIndex && !string.IsNullOrWhiteSpace(item.StageDisplay[stageIndex]));
            var cell = Cell(grid, row, stage);
            grid.SelectedItem = row;
            grid.UpdateLayout();
            var display = Walk<TextBlock>(cell).Single();
            Require(Equals(display.Foreground, view.FindResource("GridSelectionTextBrush")),
                "Selected stage values must use the shared dark foreground");
            var before = display.TranslatePoint(new Point(), cell);
            var value = display.Text;
            Require(display.Margin == new Thickness(0) && display.TextAlignment == TextAlignment.Right,
                "Stage value must use the shared cell inset without an extra margin");
            grid.CurrentCell = new DataGridCellInfo(row, stage);
            Require(grid.BeginEdit(), "Start editing the stage quantity");
            grid.UpdateLayout();
            var editor = Walk<TextBox>(cell).Single();
            var content = (FrameworkElement)editor.Template.FindName("PART_ContentHost", editor);
            var after = content.TranslatePoint(new Point(), cell);
            Require(Math.Abs(before.X - after.X) <= 1 && editor.TextAlignment == TextAlignment.Right && editor.Text == value,
                $"Stage editor inset differs: {before.X:F1}/{after.X:F1} DIP");
            PairedDumpWriter.Capture(grid, Path.Combine(output, "grid-layout-stage-editor.png"));
            Console.WriteLine($"PASS stage display/editor X {before.X:F1}/{after.X:F1} DIP.");
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
            typeof(EstimateView).GetMethod("DisableInlineStages", Private)!.Invoke(view, null);
        }
    }

    private static void CheckColumnVisibility(EstimateView view, DataGrid grid, Dictionary<string, DataGridColumn> columns)
    {
        var settings = (EstimateUiSettings)typeof(EstimateView).GetField("_uiSettings", Private)!.GetValue(view)!;
        var document = (EstimateDocument)typeof(EstimateView).GetField("_estimate", Private)!.GetValue(view)!;
        var metadata = (DocRow)typeof(EstimateView).GetField("_doc", Private)!.GetValue(view)!;
        var publish = typeof(EstimateView).GetMethod("SetDocument", Private)!;
        var purchase = settings.PurchaseVisible;
        try
        {
            foreach (var mode in new[] { "sum", "percent", "systems", "pos" })
            foreach (var showPurchase in new[] { false, true })
            {
                settings.PurchaseVisible = showPurchase;
                publish.Invoke(view, [document with { SmrMode = mode }, metadata, null]);
                grid.UpdateLayout();
                foreach (var (key, visible) in new[] { ("work", mode == "pos"),
                    ("workTotal", mode == "pos"), ("purchase", showPurchase) })
                    Require((columns[key].Visibility == Visibility.Visible) == visible,
                        $"Expected {key} visible={visible} for SMR {mode}, purchase={showPurchase}.");
            }
            Console.WriteLine("PASS 8 column visibility combinations across SMR modes and explicit purchase choices.");
        }
        finally
        {
            settings.PurchaseVisible = purchase;
            publish.Invoke(view, [document, metadata, null]);
        }
    }

    private static void CheckScrollBars(ScrollViewer scroll)
    {
        var presenter = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
        var vertical = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        var horizontal = (ScrollBar)scroll.Template.FindName("PART_HorizontalScrollBar", scroll);
        var content = presenter.TransformToAncestor(scroll).TransformBounds(new Rect(presenter.RenderSize));
        var v = vertical.TransformToAncestor(scroll).TransformBounds(new Rect(vertical.RenderSize));
        var h = horizontal.TransformToAncestor(scroll).TransformBounds(new Rect(horizontal.RenderSize));
        Require(vertical.IsVisible && horizontal.IsVisible &&
            Math.Abs(v.Width - 11) < 1 && Math.Abs(h.Height - 11) < 1 &&
            content.Right <= v.Left + 1 && content.Bottom <= h.Top + 1,
            "The 11 DIP scrollbars must reserve space outside the viewport");
        foreach (var bar in new[] { vertical, horizontal })
        {
            var track = (Track)bar.Template.FindName("PART_Track", bar);
            var chrome = (Border)track.Thumb.Template.FindName("ThumbChrome", track.Thumb);
            Require(chrome.Margin == new Thickness(2), "Scrollbar paint must have a 2 DIP inset");
        }
        Console.WriteLine($"PASS scrollbars: {v.Width:F0}/{h.Height:F0} DIP; non-overlapping viewport.");
    }

    private static void CheckLongPrice(EstimateView view, DataGrid grid, Window window,
        Dictionary<string, DataGridColumn> columns, EditableEstimateRow section, EditableEstimateRow source, string directory)
    {
        var original = grid.ItemsSource;
        var longRow = new EditableEstimateRow(source.Source with { Price = 123456789012345m });
        var nested = new EditableEstimateRow(section.Source with { Name = "Подсистема", Level = 1 });
        var group = new EditableEstimateRow(source.Source with { Name = "Группа", Level = 2 })
        {
            GroupMemberIds = [1, 2]
        };
        try
        {
            grid.ItemsSource = new[] { nested, group, longRow };
            Fit(view, window, 1920);
            foreach (var row in new[] { nested, group })
            {
                grid.SelectedItem = row;
                var rowCell = Cell(grid, row, columns["name"]);
                Require(rowCell.ActualHeight >= 27, $"Row height for {row.Name}");
                Console.WriteLine($"{row.Name}: selected row {rowCell.ActualHeight:F1} DIP.");
            }
            var cell = Cell(grid, longRow, columns["price"]);
            var text = Walk<TextBlock>(cell).Single(item => item.Text == "123 456 789 012 345,00");
            var formatted = new FormattedText(text.Text, CultureInfo.GetCultureInfo("ru-RU"),
                FlowDirection.LeftToRight, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
                text.FontSize, text.Foreground, VisualTreeHelper.GetDpi(grid).PixelsPerDip);
            Require(text.ActualWidth + 1 >= formatted.Width,
                $"Long price allocation {text.ActualWidth:F1} DIP, requires {formatted.Width:F1} DIP");
            Console.WriteLine($"PASS long price: {text.ActualWidth:F1} DIP for {formatted.Width:F1} DIP of text.");
            PairedDumpWriter.Capture(grid, Path.Combine(directory, "grid-layout-long-price.png"));
        }
        finally
        {
            grid.ItemsSource = original;
        }
    }

    private static void Fit(EstimateView view, Window window, double width)
    {
        window.Width = width;
        window.UpdateLayout();
        typeof(EstimateView).GetMethod("FitEstimateColumns", Private)!.Invoke(view, null);
        window.UpdateLayout();
    }

    private static void CheckFormatting(DataGrid grid, Dictionary<string, DataGridColumn> columns,
        EditableEstimateRow missing, EditableEstimateRow priced)
    {
        foreach (var (row, key, expected) in new[]
        {
            (missing, "price", "—"), (priced, "price", "142,50"),
            (priced, "qty", "1,25")
        })
        {
            var cell = Cell(grid, row, columns[key]);
            Require(Walk<TextBlock>(cell).Any(text => text.Text == expected),
                $"Expected {key} {expected}, found {string.Join("/", Walk<TextBlock>(cell).Select(text => text.Text))}");
        }
    }

    private static void CheckZoom(EstimateView view, DataGrid grid, DataGridColumn name, EditableEstimateRow position)
    {
        var settings = (EstimateUiSettings)typeof(EstimateView).GetField("_uiSettings", Private)!.GetValue(view)!;
        var apply = typeof(EstimateView).GetMethod("ApplyEstimateZoom", Private)!;
        var original = settings.TableZoom;
        try
        {
            foreach (var scale in new[] { .9, 1.0, 1.25 })
            {
                settings.TableZoom = scale;
                apply.Invoke(view, null);
                var cell = Cell(grid, position, name);
                var label = Walk<TextBlock>(cell).Single(text => Equals(text.ToolTip, position.Name));
                Require(Math.Abs(label.FontSize - 40.0 / 3 * scale) < .1 &&
                    Math.Abs(label.TranslatePoint(new Point(), cell).X - 4) <= 1,
                    $"Zoom {scale}: font or inset");
            }
            Console.WriteLine("PASS 90/100/125% table zoom with a stable 4 DIP text inset.");
        }
        finally
        {
            settings.TableZoom = original;
            apply.Invoke(view, null);
        }
    }

    private static void CheckTypography(DataGrid grid, DataGridColumn name,
        EditableEstimateRow section, EditableEstimateRow position)
    {
        var sectionCell = Cell(grid, section, name);
        var cell = Cell(grid, position, name);
        var header = Walk<DataGridColumnHeader>(grid).Single(item => item.Column == name);
        var display = Walk<TextBlock>(cell).Single(text => Equals(text.ToolTip, position.Name));
        Require(display.FontFamily.Source.Contains("Segoe UI", StringComparison.Ordinal) && Math.Abs(display.FontSize - 40.0 / 3) < 0.1,
            $"Reference typography is Segoe UI 10 pt, WPF={display.FontFamily.Source} {display.FontSize:F2} DIP");
        Require(cell.ActualHeight >= 27 && sectionCell.ActualHeight >= 27 && header.ActualHeight >= 31,
            $"Row/system/header heights: {cell.ActualHeight}/{sectionCell.ActualHeight}/{header.ActualHeight}");

        var displaySize = display.FontSize;
        var fontFamily = display.FontFamily.Source;
        var before = display.TranslatePoint(new Point(), cell);
        grid.CurrentCell = new DataGridCellInfo(position, name);
        Require(grid.BeginEdit(), "Start editing ordinary name");
        try
        {
            grid.UpdateLayout();
            var editor = Walk<TextBox>(cell).Single();
            var content = (FrameworkElement)editor.Template.FindName("PART_ContentHost", editor);
            var after = content.TranslatePoint(new Point(), cell);
            Require(Math.Abs(before.X - after.X) <= 1 && Math.Abs(before.Y - after.Y) <= 1 &&
                Math.Abs(editor.FontSize - displaySize) < 0.1,
                $"Name display/editor geometry differs: ({before.X:F1},{before.Y:F1}) vs ({after.X:F1},{after.Y:F1}); font={displaySize:F2}/{editor.FontSize:F2}");
            Console.WriteLine($"PASS grid typography: {fontFamily} {displaySize:F2} DIP, " +
                $"row/system/header {cell.ActualHeight:F1}/{sectionCell.ActualHeight:F1}/{header.ActualHeight:F1} DIP, " +
                $"display/editor X {before.X:F1}/{after.X:F1} DIP.");
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
        }
    }
}
