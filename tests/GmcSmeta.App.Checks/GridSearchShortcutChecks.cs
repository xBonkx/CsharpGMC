using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

internal static class GridSearchShortcutChecks
{
    internal static void Run()
    {
        var host = new StackPanel();
        var trigger = new Button { Content = "Ctrl+F", Height = 25 };
        var editor = new TextBox { Text = "Не перехватывать ввод" };
        host.Children.Add(trigger);
        host.Children.Add(editor);
        var tabs = new[] { "КП", "Материалы", "Сводная" }.Select(name =>
        {
            var pane = new StackPanel { Visibility = Visibility.Collapsed };
            var search = new TextBox { Text = name + " клапан" };
            var grid = new DataGrid { Height = 42 };
            pane.Children.Add(search);
            pane.Children.Add(grid);
            host.Children.Add(pane);
            return (Pane: pane, Search: search, Grid: grid);
        }).ToArray();

        var window = new Window { Content = host, Width = 440, Height = 240, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.Activate();
            foreach (var target in tabs)
            {
                foreach (var other in tabs) other.Pane.Visibility = Visibility.Collapsed;
                target.Pane.Visibility = Visibility.Visible;
                window.UpdateLayout();

                Require(trigger.Focus(), "could not focus trigger");
                foreach (var other in tabs)
                {
                    if (ReferenceEquals(target.Pane, other.Pane)) continue;
                    Require(!GridSearchShortcut.TryFocus(other.Search, other.Grid, trigger),
                        "hidden tab received search focus");
                    other.Search.Text = "Поиск другой вкладки";
                    GridSearchDebounce.ClearAndFocus(other.Search);
                    Require(other.Search.Text == "Поиск другой вкладки",
                        "clear erased search in a hidden tab");
                }
                Require(GridSearchShortcut.TryFocus(target.Search, target.Grid, trigger) &&
                    target.Search.IsKeyboardFocused && target.Search.SelectionLength == target.Search.Text.Length,
                    target.Search.Text + ": visible search did not get focus and select all");

                target.Search.Select(0, 0);
                Require(GridSearchShortcut.TryFocus(target.Search, target.Grid, target.Search) &&
                    target.Search.IsKeyboardFocused && target.Search.SelectionLength == target.Search.Text.Length,
                    target.Search.Text + ": repeat Ctrl+F did not reselect the visible search");

                Require(editor.Focus(), "could not focus existing editor");
                Require(!GridSearchShortcut.TryFocus(target.Search, target.Grid, editor) && editor.IsKeyboardFocused,
                    "search stole focus from an editor");

                target.Search.IsEnabled = false;
                Require(trigger.Focus() && !GridSearchShortcut.TryFocus(target.Search, target.Grid, trigger),
                    "disabled search accepted the shortcut");
                target.Search.IsEnabled = true;

                target.Grid.Visibility = Visibility.Collapsed;
                Require(trigger.Focus() && !GridSearchShortcut.TryFocus(target.Search, target.Grid, trigger),
                    "search accepted a shortcut for its hidden table");
                target.Grid.Visibility = Visibility.Visible;
                System.Windows.Input.KeyboardFocusChangedEventHandler hideTable = (_, _) =>
                    target.Grid.Visibility = Visibility.Collapsed;
                target.Search.GotKeyboardFocus += hideTable;
                try
                {
                    Require(trigger.Focus() && !GridSearchShortcut.TryFocus(target.Search, target.Grid, trigger),
                        "shortcut accepted a table hidden during the focus event");
                }
                finally
                {
                    target.Search.GotKeyboardFocus -= hideTable;
                    target.Grid.Visibility = Visibility.Visible;
                }

                target.Search.Text = "Обычная очистка";
                Require(trigger.Focus(), "could not focus clear trigger");
                GridSearchDebounce.ClearAndFocus(target.Search);
                Require(target.Search.Text.Length == 0 && target.Search.IsKeyboardFocused,
                    "clear did not return focus to the same search");
                target.Search.Text = "Очистка переключит фокус";
                TextChangedEventHandler changeFocus = (_, _) => editor.Focus();
                target.Search.TextChanged += changeFocus;
                try
                {
                    Require(trigger.Focus(), "could not focus clear trigger");
                    GridSearchDebounce.ClearAndFocus(target.Search);
                    Require(target.Search.Text.Length == 0 && editor.IsKeyboardFocused,
                        "clear stole focus moved by its synchronous TextChanged handler");
                }
                finally { target.Search.TextChanged -= changeFocus; }
            }
        }
        finally { window.Close(); }
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException("Grid search shortcut: " + message);
    }
}
