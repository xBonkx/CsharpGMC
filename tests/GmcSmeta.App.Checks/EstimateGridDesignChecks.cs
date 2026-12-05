using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Domain;
using static CostTabToolbarChecks;

internal static class EstimateGridDesignChecks
{
    internal static void Run(EstimateView view, string output)
    {
        var grid = Named<DataGrid>(view, "EstimateGrid");
        var window = Window.GetWindow(view);
        var originalWidth = window.Width;
        var virtualizeColumns = grid.EnableColumnVirtualization;
        var columns = grid.Columns.ToDictionary(column => column.SortMemberPath);
        var visibility = columns.Values.ToDictionary(column => column, column => column.Visibility);
        var number = columns["number"];
        var numberWidth = number.Width;
        try
        {
            window.Width = 1920;
            grid.EnableColumnVirtualization = false;
            foreach (var column in columns.Values) column.Visibility = Visibility.Visible;
            grid.UpdateLayout();
            foreach (var (key, column) in columns)
            {
                grid.ScrollIntoView(grid.Items[0], column);
                grid.UpdateLayout();
                var header = Walk<DataGridColumnHeader>(grid).SingleOrDefault(item => item.Column == column) ?? throw new Exception($"Missing realized header {key}");
                var alignment = key switch
                {
                    "number" or "unit" or "qty" => HorizontalAlignment.Center,
                    "price" or "sum" or "purchase" or "work" or "workTotal" => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Left
                };
                Require(header.HorizontalContentAlignment == alignment,
                    $"Header {key}: {header.HorizontalContentAlignment}, expected {alignment}");
            }
            var rows = grid.Items.OfType<EditableEstimateRow>().ToArray();
            Console.WriteLine($"Grid rows: {rows.Length}, systems: {rows.Count(row => row.IsSystem)}, nested: {rows.Count(row => row.IsSub)}");
            var position = rows.First(row => !row.IsSystem && !row.IsExpandable && !row.IsSub);
            var section = rows.First(row => row.IsSystem && row.IsExpandable);
            foreach (var key in new[] { "unit", "qty", "price", "sum", "purchase", "work", "workTotal" })
            {
                var cell = Cell(grid, position, columns[key]);
                var expected = key is "unit" or "qty" ? TextAlignment.Center : TextAlignment.Right;
                Require(Walk<TextBlock>(cell).Any(text => text.TextAlignment == expected),
                    $"Position {key} must use {expected} text");
            }
            foreach (var key in new[] { "sum", "workTotal" })
                Require(Walk<TextBlock>(Cell(grid, section, columns[key])).Any(text =>
                    text.TextAlignment == TextAlignment.Right), $"Section {key} must be right aligned");

            CheckNumber(grid, position, number);
            CheckNumber(grid, section, number);
            var dragStart = typeof(EstimateView).GetField("_dragStartRow", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var numberCell = Cell(grid, position, number);
            PreviewDown(grid, numberCell);
            Require(ReferenceEquals(dragStart.GetValue(view), position), "Number cell must arm the drag handler");
            var arrow = Walk<Button>(Cell(grid, section, number)).Single();
            PreviewDown(grid, arrow);
            Require(dragStart.GetValue(view) is null, "Section arrow must not arm a drag");
            var initialCount = grid.Items.Count;
            Click(arrow);
            Program.PumpUntil(() => grid.Items.Count != initialCount, "collapse a demo system");
            Click(Walk<Button>(Cell(grid, section, number)).Single());
            Program.PumpUntil(() => grid.Items.Count == initialCount, "expand the demo system");

            var positionName = Cell(grid, position, columns["name"]);
            grid.CurrentCell = new DataGridCellInfo(position, columns["name"]);
            Require(grid.BeginEdit(), "Demo position can enter name editing");
            grid.UpdateLayout();
            Require(Walk<TextBox>(positionName).Single().Margin.Left == 0,
                "The ordinary name editor must keep the system's name inset");
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);

            foreach (var row in rows.Where(row => row.IsSystem || row.IsSub).Take(20).Append(position))
            {
                var cell = Cell(grid, row, columns["name"]);
                var name = Walk<TextBlock>(cell).Single(text => Equals(text.ToolTip, row.Name));
                Require(name.Margin.Left == row.NameIndentLevel * 14, $"Name indentation for {row.Name}");
            }

            Cell(grid, rows[0], number);
            var directory = Directory.CreateDirectory(output).FullName;
            PairedDumpWriter.Capture(grid, Path.Combine(directory, "grid-wide.png"));
            window.Width = 1024;
            number.Width = new DataGridLength(number.MinWidth);
            grid.UpdateLayout();
            CheckNumber(grid, position, number);
            CheckNumber(grid, section, number);
            PairedDumpWriter.Capture(grid, Path.Combine(directory, "grid-narrow.png"));
            foreach (var dpi in new[] { 120, 144 })
                PairedDumpWriter.Capture(grid, Path.Combine(directory, $"grid-narrow-raster-{dpi}.png"), dpi);
            CheckNestedRows(grid, columns["name"], number, section, position, directory);
            Console.WriteLine($"PASS grid headers, cells, fold and number slots at {VisualTreeHelper.GetDpi(grid).PixelsPerInchX} DPI; " +
                $"{rows.Length} visible rows, {rows.Count(row => row.IsSub)} nested rows.");
        }
        finally
        {
            grid.EnableColumnVirtualization = virtualizeColumns;
            number.Width = numberWidth;
            foreach (var (column, value) in visibility) column.Visibility = value;
            window.Width = originalWidth;
            grid.UpdateLayout();
        }
    }

    private static void PreviewDown(DataGrid grid, UIElement target)
    {
        grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = target
        });
    }

    private static void CheckNestedRows(DataGrid grid, DataGridColumn name, DataGridColumn number,
        EditableEstimateRow demoSection, EditableEstimateRow demoPosition, string output)
    {
        var original = grid.ItemsSource;
        EditableEstimateRow Row(EstimateRow model, int level, string title, bool component = false) =>
            new(model with { Level = level, Name = title, IsSub = component });
        var system = Row(demoSection.Source, 0, "Система");
        var ordinary = Row(demoPosition.Source, 1, "Позиция системы");
        var subsection = Row(demoSection.Source, 1, "Подсистема");
        var nested = Row(demoPosition.Source, 2, "Позиция подсистемы");
        var component = Row(demoPosition.Source, 3, "Комплектующая", component: true);
        var group = new EditableEstimateRow(demoPosition.Source with { Level = 2, Name = "Группа" })
        {
            GroupMemberIds = [1, 2]
        };
        try
        {
            grid.ItemsSource = new[] { system, ordinary, subsection, nested, component, group };
            grid.UpdateLayout();
            foreach (var (row, inset) in new[] { (system, 0), (ordinary, 0),
                (subsection, 14), (nested, 14), (component, 28), (group, 14) })
            {
                grid.SelectedItem = row;
                var cell = Cell(grid, row, name);
                Require(Walk<TextBlock>(cell).Single(text => Equals(text.ToolTip, row.Name)).Margin.Left == inset,
                    $"Expected {inset} DIP of name indentation for {row.Name}");
                CheckNumber(grid, row, number);
            }
            PairedDumpWriter.Capture(grid, Path.Combine(output, "grid-nested.png"));
            grid.ItemsSource = Array.Empty<EditableEstimateRow>();
            grid.UpdateLayout();
            Require(grid.Items.Count == 0 && !Walk<Button>(grid).Any(button =>
                button.IsVisible && Equals(button.ToolTip, "Свернуть или развернуть раздел")),
                "An empty grid must not retain an expander");
        }
        finally
        {
            grid.ItemsSource = original;
        }
    }

    internal static DataGridCell Cell(DataGrid grid, EditableEstimateRow row, DataGridColumn column)
    {
        grid.ScrollIntoView(row, column);
        grid.UpdateLayout();
        var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(row);
        return Walk<DataGridCell>(container).Single(cell => cell.Column == column);
    }

    private static void CheckNumber(DataGrid grid, EditableEstimateRow row, DataGridColumn column)
    {
        var cell = Cell(grid, row, column);
        var arrow = Walk<Button>(cell).Single();
        var value = Walk<TextBlock>(cell).Single(text => text.Parent is Grid && Grid.GetColumn(text) == 1);
        var slot = (Grid)value.Parent;
        var label = value.TransformToAncestor(slot).TransformBounds(new Rect(value.RenderSize));
        Require(value.TextAlignment == TextAlignment.Center && Math.Abs(label.Right - slot.ActualWidth) <= 1,
            "The number must be centered in the remaining slot");
        Require(arrow.IsVisible == row.IsExpandable, "Ordinary rows must release all number-column space");
        if (row.IsExpandable)
        {
            var target = arrow.TransformToAncestor(slot).TransformBounds(new Rect(arrow.RenderSize));
            Require(target.Width >= 22 && target.Right <= label.Left + 0.1 &&
                arrow.InputHitTest(new Point(target.Width / 2, target.Height / 2)) is not null,
                "The arrow's hit target must be separate from the number");
        }
        else
            Require(Math.Abs(label.Left) <= 1, "An ordinary number starts after an empty arrow slot");
    }
}
