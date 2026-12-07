using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

/// <summary>
/// SPACE-20/21: collapsed elements never reserve workspace space, and hiding the sidebar
/// through its own button moves the whole workspace into the freed columns at 1366 and
/// 1920 DIP without a double inset, overlap or lost width. SQL-free; the real window is
/// measured without showing.
/// </summary>
internal static class LayoutToggleChecks
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var previous = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",
            "Data Source=tcp:localhost;Initial Catalog=GmcSmetaPilot_Test_123;" +
            "User ID=secret_user;Password=secret_password;");
        var window = new MainWindow();
        try
        {
            var root = (DockPanel)window.FindName("RootLayout");
            var workspace = (Grid)root.Children[1];
            var sidebar = (FrameworkElement)window.FindName("Sidebar");
            var splitter = (FrameworkElement)window.FindName("SidebarSplitter");
            var button = (Button)window.FindName("ShowSidebarButton");
            var pageHost = (ContentControl)window.FindName("PageHost");
            var emptyPage = (FrameworkElement)window.FindName("EmptyPage");
            var surface = (FrameworkElement)window.FindName("DocumentsWorkspaceSurface");

            AuditComboBoxItemPadding();

            CheckSize(root, workspace, sidebar, splitter, button, pageHost, emptyPage, surface, 1366, 768);
            CheckSize(root, workspace, sidebar, splitter, button, pageHost, emptyPage, surface, 1920, 1080);

            Console.WriteLine(
                "PASS SPACE-06/07/14/20/21: chrome padding belongs to the control and content presenters add no second inset; empty rows and collapsed elements reserve no space; hiding the sidebar moves content into the freed columns at 1366/1920 without overlap, and the previous widths return exactly.");
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", previous);
        }
    }

    private static void CheckSize(DockPanel root, Grid workspace, FrameworkElement sidebar,
        FrameworkElement splitter, Button button, ContentControl pageHost, FrameworkElement emptyPage,
        FrameworkElement surface, double width, double height)
    {
        Arrange(root, width, height);
        AuditEmptyRows(root, width, "start");

        // SPACE-20: the initially hidden controls occupy no workspace at all.
        Require(sidebar.Visibility == Visibility.Visible,
            $"{width}: sidebar is not visible at start");
        Require(button.Visibility == Visibility.Collapsed && button.ActualWidth == 0 && button.ActualHeight == 0,
            $"{width}: the hidden 'show sidebar' button reserves space");
        Require(emptyPage.Visibility == Visibility.Collapsed && emptyPage.ActualHeight == 0,
            $"{width}: the collapsed empty page reserves height");

        var sidebarWidth = workspace.ColumnDefinitions[0].ActualWidth;
        var splitterWidth = workspace.ColumnDefinitions[1].ActualWidth;
        var contentWidth = workspace.ColumnDefinitions[2].ActualWidth;
        Require(sidebarWidth >= 270 && splitterWidth > 0,
            $"{width}: sidebar/splitter are not measured ({sidebarWidth:0.##}/{splitterWidth:0.##})");
        Require(Math.Abs(contentWidth - (workspace.ActualWidth - sidebarWidth - splitterWidth)) < 0.5,
            $"{width}: content does not take the remaining width ({contentWidth:0.##} of {workspace.ActualWidth:0.##})");
        Require(Math.Abs(Top(pageHost, workspace) - Top(surface, workspace)) < 0.5,
            $"{width}: the collapsed show-sidebar button still reserves a row");

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Arrange(root, width, height);
        AuditEmptyRows(root, width, "hidden");

        Require(sidebar.Visibility == Visibility.Collapsed && splitter.Visibility == Visibility.Collapsed,
            $"{width}: sidebar/splitter stay visible after hiding");
        Require(workspace.ColumnDefinitions[0].ActualWidth == 0 && workspace.ColumnDefinitions[1].ActualWidth == 0,
            $"{width}: hidden columns still take width");
        Require(Math.Abs(workspace.ColumnDefinitions[2].ActualWidth - workspace.ActualWidth) < 0.5,
            $"{width}: content does not fill the freed columns");
        var freedWidth = workspace.ColumnDefinitions[2].ActualWidth;
        Require(button.Visibility == Visibility.Visible && button.ActualWidth > 0 && button.ActualHeight > 0,
            $"{width}: the show-sidebar button is not available after hiding");
        var buttonBottom = Top(button, workspace) + button.ActualHeight;
        var pageTop = Top(pageHost, workspace);
        Require(pageTop >= buttonBottom - 0.5,
            $"{width}: page content overlaps the show-sidebar button ({pageTop:0.##} < {buttonBottom:0.##})");
        Require(pageTop <= buttonBottom + 8,
            $"{width}: page content does not use the space below the button ({pageTop:0.##} vs {buttonBottom:0.##})");

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Arrange(root, width, height);

        Require(sidebar.Visibility == Visibility.Visible && splitter.Visibility == Visibility.Visible,
            $"{width}: sidebar/splitter were not restored");
        Require(Math.Abs(workspace.ColumnDefinitions[0].ActualWidth - sidebarWidth) < 0.5,
            $"{width}: sidebar width was not restored");
        Require(Math.Abs(workspace.ColumnDefinitions[1].ActualWidth - splitterWidth) < 0.5,
            $"{width}: splitter width was not restored");
        Require(Math.Abs(workspace.ColumnDefinitions[2].ActualWidth - contentWidth) < 0.5,
            $"{width}: content width was not restored");
        Require(button.Visibility == Visibility.Collapsed && button.ActualHeight == 0,
            $"{width}: the restored sidebar leaves the show-sidebar button in the workspace");
        Console.WriteLine(
            $"PASS SPACE-14/20/21 {width:0}x{height:0}: sidebar {sidebarWidth:0.##} + splitter {splitterWidth:0.##} -> content {contentWidth:0.##}; " +
            $"hidden content {freedWidth:0.##}; restored exactly.");
    }

    /// <summary>SPACE-06/07: chrome padding is owned by the control and reaches the
    /// item border exactly once, without a second presenter inset.</summary>
    private static void AuditComboBoxItemPadding()
    {
        var comboStyle = (Style)Application.Current.FindResource(typeof(ComboBox));
        var containerStyle = comboStyle.Setters.OfType<Setter>()
            .First(setter => setter.Property == ItemsControl.ItemContainerStyleProperty)
            .Value as Style;
        Require(containerStyle is not null, "SPACE-06: the combo item style is missing");

        var padded = new ComboBoxItem { Style = containerStyle, Content = "Смета" };
        var bare = new ComboBoxItem { Style = containerStyle, Content = "Смета", Padding = new Thickness(0) };
        padded.ApplyTemplate();
        bare.ApplyTemplate();
        padded.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bare.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var chrome = padded.Template?.FindName("ItemChrome", padded) as Border;
        Require(chrome is not null, "SPACE-06: the combo item template has no ItemChrome border");
        Require(chrome!.Padding == new Thickness(10, 5, 10, 5),
            $"SPACE-06: ItemChrome padding is {chrome.Padding}, not the control's 10,5");
        var widthDelta = padded.DesiredSize.Width - bare.DesiredSize.Width;
        var heightDelta = padded.DesiredSize.Height - bare.DesiredSize.Height;
        Require(Math.Abs(widthDelta - 20) < 0.5 && Math.Abs(heightDelta - 10) < 0.5,
            $"SPACE-06: padding does not reach the item once ({widthDelta:0.##}x{heightDelta:0.##}, expected 20x10)");

        var presenter = chrome.Child;
        Require(presenter is ContentPresenter { Margin.Left: 0, Margin.Top: 0, Margin.Right: 0, Margin.Bottom: 0 },
            "SPACE-07: the combo item presenter adds a second inset");
        Console.WriteLine(
            $"PASS SPACE-06/07: ComboBoxItem chrome takes the control's 10,5 padding ({widthDelta:0.##}x{heightDelta:0.##}); " +
            "the presenter adds no second inset.");
    }

    /// <summary>SPACE-14: a row without visible content must not keep Auto/Star height.</summary>
    private static void AuditEmptyRows(DependencyObject root, double width, string state)
    {
        var grids = 0;
        var rows = 0;
        foreach (var grid in Descendants<Grid>(root))
        {
            if (grid.Visibility != Visibility.Visible || grid.RowDefinitions.Count == 0) continue;
            grids++;
            for (var row = 0; row < grid.RowDefinitions.Count; row++)
            {
                if (grid.RowDefinitions[row].ActualHeight <= 0.5) continue;
                if (grid.RowDefinitions[row].Height.IsAbsolute) continue;
                rows++;
                var occupied = grid.Children.OfType<FrameworkElement>().Any(child =>
                    child.Visibility == Visibility.Visible &&
                    row >= Grid.GetRow(child) && row < Grid.GetRow(child) + Math.Max(1, Grid.GetRowSpan(child)) &&
                    child.ActualHeight > 0.5);
                if (!occupied)
                    throw new InvalidOperationException(
                        $"SPACE-14: empty row {row} in {Describe(grid)} keeps {grid.RowDefinitions[row].ActualHeight:0.##} DIP.");
            }
        }
        Console.WriteLine(
            $"PASS SPACE-14 {width:0} {state}: {grids} grids / {rows} non-zero Auto/Star rows audited, no empty row keeps height.");
    }

    private static string Describe(FrameworkElement element) =>
        string.IsNullOrEmpty(element.Name)
            ? element.GetType().Name
            : $"{element.GetType().Name} '{element.Name}'";

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Arrange(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }

    private static double Top(FrameworkElement element, FrameworkElement ancestor) =>
        element.TranslatePoint(new Point(0, 0), ancestor).Y;
}
