using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;

internal static class MenuBehaviorChecks
{
    internal static ContextMenu CreateFixture()
    {
        var menu = new ContextMenu();
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenuIcons.Create("Копировать", "Copy", shortcut: "Ctrl+C"));
        menu.Items.Add(new Separator());
        menu.Items.Add(new Separator());
        menu.Items.Add(ContextMenuIcons.Create("Вставить с сохранением исходных настроек", "Duplicate",
            enabled: false, shortcut: "Ctrl+Shift+V"));
        var sub = ContextMenuIcons.Create("Переместить", "ArrowForward");
        sub.Items.Add(ContextMenuIcons.Create("В другой раздел", "Folder"));
        menu.Items.Add(sub);
        menu.Items.Add(ContextMenuIcons.Create("Удалить", "Trash", shortcut: "Del", danger: true));
        menu.Items.Add(new Separator());
        ContextMenuIcons.NormalizeSeparators(menu);
        return menu;
    }

    internal static void Run()
    {
        var menu = CreateFixture();
        var separators = menu.Items.OfType<Separator>().ToArray();
        if (separators.Length != 4 ||
            separators[0].Visibility != Visibility.Collapsed ||
            separators[1].Visibility != Visibility.Visible ||
            separators[2].Visibility != Visibility.Collapsed ||
            separators[3].Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Menu separator normalization changed.");
        var disabled = menu.Items.OfType<MenuItem>().Single(i => !i.IsEnabled);
        var clicks = 0;
        disabled.Click += (_, _) => clicks++;
        var peer = new MenuItemAutomationPeer(disabled);
        if (peer.IsEnabled())
            throw new InvalidOperationException("Disabled menu item is enabled in UI Automation.");
        if (peer.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new InvalidOperationException("Expected Invoke pattern for leaf menu item.");
        try
        {
            invoke.Invoke();
            throw new InvalidOperationException("Disabled menu Invoke should be rejected.");
        }
        catch (ElementNotEnabledException) { }
        if (clicks != 0)
            throw new InvalidOperationException("Disabled menu executed via UI Automation.");
        RunKeyboardTargets();
        // This verifies the actual provider and focused DataGrid targets, not physical keyboard routing.
        Console.WriteLine("Menu normalization, disabled UI Automation invoke and keyboard targets checked (no SQL).");
    }

    private static void RunKeyboardTargets()
    {
        foreach (var unit in new[] { DataGridSelectionUnit.Cell, DataGridSelectionUnit.FullRow })
        {
            var a = new Row("A");
            var b = new Row("B");
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false,
                SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = unit,
                ItemsSource = new[] { a, b }
            };
            var column = new DataGridTextColumn { Binding = new Binding(nameof(Row.Name)), Width = 140 };
            var second = new DataGridTextColumn { Binding = new Binding(nameof(Row.Name)), Width = 140 };
            grid.Columns.Add(column);
            grid.Columns.Add(second);
            var outside = new Button { Content = "Outside grid" };
            var panel = new DockPanel();
            DockPanel.SetDock(outside, Dock.Top);
            panel.Children.Add(outside);
            panel.Children.Add(grid);
            var host = new Window { Content = panel, Width = 420, Height = 280, ShowInTaskbar = false };
            host.Show();
            host.Activate();
            try
            {
                host.UpdateLayout();
                var current = new DataGridCellInfo(a, column);
                grid.CurrentCell = current;
                var cell = Descendants<DataGridCell>(grid).Single(c =>
                    ReferenceEquals(c.DataContext, a) && ReferenceEquals(c.Column, column));
                Require(cell.Focus(), "Synthetic menu target cell did not acquire keyboard focus.");
                Pump();
                if (unit == DataGridSelectionUnit.Cell)
                {
                    grid.UnselectAllCells();
                    grid.SelectedCells.Add(current);
                }
                else
                {
                    grid.UnselectAll();
                    grid.SelectedItems.Add(a);
                }
                // На актуальном рантайме DataGridCellInfo.Equals учитывает владельца: info,
                // созданный вручную, не равен info грида при том же item/column. Сравниваем семантически.
                Require(SameCell(ContextMenuTarget.KeyboardCell(grid), current),
                    "Keyboard menu must target the selected current cell.");
                if (unit == DataGridSelectionUnit.FullRow)
                    Require(ReferenceEquals(ContextMenuTarget.KeyboardRow<Row>(grid), a),
                        "Keyboard row menu must retain the selected current row.");

                // A header can own focus while the selected current row remains valid.
                var header = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid)
                    .First(h => h.Column == column);
                header.Focusable = true;
                Require(header.Focus(), "Column header did not acquire keyboard focus.");
                Pump();
                Require(!ContextMenuTarget.KeyboardCell(grid).IsValid &&
                    ContextMenuTarget.KeyboardRow<Row>(grid) is null,
                    "Header focus must not reuse a selected row.");
                Require(cell.Focus(), "Fixture did not restore cell focus.");
                Pump();
                grid.CurrentCell = current;
                if (unit == DataGridSelectionUnit.Cell)
                {
                    grid.UnselectAllCells();
                    grid.SelectedCells.Add(current);
                }
                else
                {
                    grid.UnselectAll();
                    grid.SelectedItems.Add(a);
                }

                // A different selected cell/row must not silently replace the current one.
                if (unit == DataGridSelectionUnit.Cell)
                {
                    grid.UnselectAllCells();
                    grid.SelectedCells.Add(new DataGridCellInfo(b, second));
                }
                else
                {
                    grid.UnselectAll();
                    grid.SelectedItems.Add(b);
                }
                grid.CurrentCell = current;
                Require(ReferenceEquals(grid.CurrentCell.Item, a), "Fixture lost its current row.");
                Require(!ContextMenuTarget.KeyboardCell(grid).IsValid,
                    "Unselected current cell must not retarget the menu to an old selection.");
                if (unit == DataGridSelectionUnit.FullRow)
                    Require(ContextMenuTarget.KeyboardRow<Row>(grid) is null,
                        "Unselected current row must not retarget the menu.");

                if (unit == DataGridSelectionUnit.Cell)
                    grid.SelectedCells.Add(current);
                else
                    grid.SelectedItems.Add(a);
                Require(outside.Focus(), "Outside control did not acquire keyboard focus.");
                Pump();
                Require(!ContextMenuTarget.KeyboardCell(grid).IsValid &&
                    ContextMenuTarget.KeyboardRow<Row>(grid) is null,
                    "Outside focus must reject a retained grid selection.");

                // A disabled grid must not expose a menu target even if a
                // previous current cell and selection are still retained.
                grid.IsEnabled = false;
                Pump();
                Require(!ContextMenuTarget.KeyboardCell(grid).IsValid &&
                    ContextMenuTarget.KeyboardRow<Row>(grid) is null,
                    "Disabled grid must reject retained keyboard targets.");
            }
            finally { host.Close(); }
        }
    }

    private sealed record Row(string Name);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) yield return result;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static bool SameCell(DataGridCellInfo x, DataGridCellInfo y) =>
        x.IsValid && y.IsValid && ReferenceEquals(x.Item, y.Item) && ReferenceEquals(x.Column, y.Column);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
