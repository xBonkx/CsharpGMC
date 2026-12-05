using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using static CostTabToolbarChecks;

internal static class EstimateToolbarDesignChecks
{
    internal static void Run(EstimateView page)
    {
        var toolbar = Named<FrameworkElement>(page, "EstimateToolsBar");
        var host = Window.GetWindow(page);
        var originalWidth = host.Width;
        var output = Directory.CreateDirectory(Path.Combine("outputs", "estimate-toolbar-design")).FullName;
        try
        {
            host.Width = 1920;
            host.UpdateLayout();
            CheckSplit(page, toolbar);
            CheckLayout(page, toolbar);
            CheckNoPrice(page, toolbar, output);
            CheckSearch(page, filled: false);
            CheckGlyph(Named<Button>(page, "EstimateColumnsButton"), "List");
            PairedDumpWriter.Capture(toolbar, Path.Combine(output, "toolbar-wide.png"));
            host.Width = 1024;
            host.UpdateLayout();
            CheckSearch(page, filled: false);
            var first = Named<Button>(page, "AddRowButton");
            Require(first.ActualHeight >= 32 && first.IsVisible, "Add row is clipped in a narrow window");
            PairedDumpWriter.Capture(toolbar, Path.Combine(output, "toolbar-narrow.png"));
        }
        finally
        {
            host.Width = originalWidth;
            host.UpdateLayout();
        }
        Console.WriteLine($"PASS estimate toolbar layout and glyphs at {VisualTreeHelper.GetDpi(toolbar).PixelsPerInchX} DPI.");
    }

    private static void CheckSplit(EstimateView page, FrameworkElement toolbar)
    {
        var add = Named<Button>(page, "AddRowButton");
        var menu = Named<Button>(page, "AddOptionsButton");
        var left = (Border)add.Template.FindName("Chrome", add);
        var right = (Border)menu.Template.FindName("Chrome", menu);
        Require(left.BorderThickness == new Thickness(1, 1, 0, 1) && right.BorderThickness == new Thickness(1) &&
            left.CornerRadius == new CornerRadius(8, 0, 0, 8) && right.CornerRadius == new CornerRadius(0, 8, 8, 0) &&
            Equals(left.BorderBrush, right.BorderBrush), "Split outline and seam");
        var a = Bounds(add, toolbar);
        var b = Bounds(menu, toolbar);
        Require(Math.Abs(a.Right - b.Left) <= 1 && Math.Abs(a.Top - b.Top) <= 1 && Math.Abs(a.Height - b.Height) <= 1,
            "The halves must meet along a single seam");
        Require(Math.Abs(b.Width - 24) <= 1, "Arrow hit target must reserve 24 DIP");
        var arrow = Walk<Viewbox>(menu).Single();
        var arrowBounds = Bounds(arrow, menu);
        Require(arrowBounds.Width == 12 && !arrow.IsHitTestVisible &&
            Math.Abs(arrowBounds.X + arrowBounds.Width / 2 - menu.ActualWidth / 2) <= 1,
            "12 DIP chevron must be centered inside the menu hit area");
        foreach (var button in new[] { add, menu })
            Require(button.Focusable && button.IsTabStop && button.FocusVisualStyle is not null &&
                button.InputHitTest(new Point(button.ActualWidth / 2, button.ActualHeight / 2)) is not null,
                "Both halves must remain independently focusable and receive input");
        CheckGlyph(add, "RowPlus");
    }

    private static void CheckLayout(EstimateView page, FrameworkElement toolbar)
    {
        FrameworkElement Tool(string name) => Named<FrameworkElement>(page, name);
        var group = Bounds(Tool("GroupButton"), toolbar);
        var sort = Bounds(Tool("SortButton"), toolbar);
        var purchase = Bounds(Tool("PurchaseToggle"), toolbar);
        var columns = Bounds(Tool("EstimateColumnsButton"), toolbar);
        var search = Bounds(Tool("EstimateSearch"), toolbar);
        var catalogControl = Tool("CatalogAddButton");
        var catalog = Bounds(catalogControl, toolbar);
        var split = Bounds(Tool("AddActionGroup"), toolbar);
        Require(catalogControl.IsVisible && catalogControl.IsEnabled,
            "«Из справочника» must stay visible and usable on an unlocked editable document");
        var separator = ((Panel)Tool("AddActionGroup").Parent).Children.OfType<Border>().Single();
        var divider = Bounds(separator, toolbar);
        Require(divider.Width == 1 && divider.Height == 22 && Math.Abs(divider.Left - catalog.Right - 12) <= 1 &&
            Math.Abs(group.Left - divider.Right - 8) <= 1 && Math.Abs(catalog.Left - split.Right - 2) <= 1,
            "Separator and add group use one gap per adjacency");
        Require(Math.Abs(sort.Left - group.Right - 2) <= 1 && Math.Abs(columns.Left - purchase.Right - 2) <= 1 &&
            Math.Abs(search.Left - columns.Right - 2) <= 1 && purchase.Left - sort.Right >= 10,
            "Use 2 DIP between adjacent tools and at least 10 DIP between groups");
        foreach (var rect in new[] { group, sort, purchase, columns, search, catalog, split })
            Require(rect.Height >= 32 && Math.Abs(rect.Height - search.Height) <= 1 &&
                Math.Abs(rect.Top + rect.Height / 2 - search.Top - search.Height / 2) <= 1,
                $"Toolbar control not aligned to search: {rect}");
    }

    internal static void CheckSearch(EstimateView page, bool filled)
    {
        var search = Named<TextBox>(page, "EstimateSearch");
        var scope = (Grid)search.Parent;
        var placeholder = scope.Children.OfType<TextBlock>().Single();
        var icon = scope.Children.OfType<Viewbox>().Single();
        var clear = scope.Children.OfType<Button>().Single();
        var editor = (FrameworkElement)search.Template.FindName("PART_ContentHost", search);
        Require(Math.Abs(search.ActualWidth - 178) <= 1 && (search.Text.Length > 0) == filled &&
            placeholder.IsVisible != filled && placeholder.Text == "Найти в смете…" && clear.IsVisible == filled,
            "Search width, placeholder or clear button state differs from the reference");
        if (filled)
        {
            Require(Bounds(clear, scope).Left >= Bounds(editor, scope).Right,
                "The typed query must not overlap the clear button");
            PairedDumpWriter.Capture(Named<FrameworkElement>(page, "EstimateToolsBar"),
                Path.GetFullPath("outputs/estimate-toolbar-design/toolbar-search.png"));
        }
        var textBounds = Bounds(editor, scope);
        Require(Bounds(icon, scope).Right < textBounds.Left &&
            Bounds(placeholder, scope).Left >= Bounds(icon, scope).Right &&
            textBounds.Right <= scope.ActualWidth - clear.Width,
            "Search editor must reserve both the icon and the clear affordance");
    }

    private static void CheckNoPrice(EstimateView page, FrameworkElement toolbar, string output)
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var rows = typeof(EstimateView).GetField("_rows", members)!;
        var refresh = typeof(EstimateView).GetMethod("RefreshTemporaryViewControls", members)!;
        var loaded = (List<EditableEstimateRow>)rows.GetValue(page)!;
        var position = loaded.First(row => !row.IsSystem && !row.IsSub && row.Source is not null);
        var filter = Named<Button>(page, "NoPriceFilterButton");
        try
        {
            foreach (var count in new[] { 0, 1, 2500 })
            {
                var scenarioRows = Enumerable.Range(0, count).Select(_ => new EditableEstimateRow(position.Source!) { PriceText = "0" }).ToList();
                scenarioRows.Add(new EditableEstimateRow(position.Source!) { PriceText = "12" });
                rows.SetValue(page, scenarioRows);
                refresh.Invoke(page, null);
                page.UpdateLayout();
                Require(Equals(filter.Content, $"Без цены: {count}") && filter.IsVisible == (count > 0),
                    $"Missing-price indicator count and visibility: {count}");
                if (count == 0) continue;
                CheckGlyph(filter, "Alert");
                PairedDumpWriter.Capture(toolbar, Path.Combine(output, $"toolbar-missing-{count}.png"));
            }
        }
        finally
        {
            rows.SetValue(page, loaded);
            refresh.Invoke(page, null);
        }
    }

    internal static void CheckGlyph(ButtonBase button, string name)
    {
        button.UpdateLayout();
        var view = Walk<Viewbox>(button).Single();
        var shape = Walk<System.Windows.Shapes.Path>(view).Single();
        Require(view.ActualWidth == 18 && view.ActualHeight == 18 && view.Child is Canvas { Width: 24, Height: 24 } &&
            !view.IsHitTestVisible && shape.StrokeThickness == 1.9 &&
            ReferenceEquals(shape.Data, Application.Current.FindResource("Glyph" + name)) &&
            shape.Stroke is SolidColorBrush ink && button.Foreground is SolidColorBrush text && ink.Color == text.Color,
            $"Invalid glyph or foreground on {button.Name}");
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));
}
