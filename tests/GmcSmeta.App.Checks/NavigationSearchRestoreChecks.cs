using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

internal static class NavigationSearchRestoreChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static FieldInfo Field(string name) => typeof(MainWindow).GetField(name, Private)
        ?? throw new MissingFieldException(name);

    internal static void Run()
    {
        // Use the real mounted controls, but never initialize the SQL workspace.
        // MainWindow's constructor captures the connection for its early read.
        var connection = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        MainWindow window;
        try
        {
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", null);
            window = new MainWindow();
        }
        finally { Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", connection); }
        var timer = (GridSearchDebounce)Field("_navigationSearchTimer").GetValue(window)!;
        try
        {
            ((RadioButton)window.FindName("KpMode")).IsChecked = true;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowState = WindowState.Normal;
            ((FrameworkElement)window.FindName("RootLayout")).IsEnabled = true;
            window.Show();
            Program.PumpUntil(() => window.IsLoaded && window.IsVisible, "mount offline navigation shell");
            var objects = (List<ObjectRow>)Field("_objects").GetValue(window)!;
            objects.AddRange(new[]
            {
                new ObjectRow(1, "Alpha", "", "", false, ""),
                new ObjectRow(2, "Beta", "", "", false, ""),
            });
            var docs = (List<DocRow>)Field("_docs").GetValue(window)!;
            docs.AddRange(new[]
            {
                new DocRow(11, 1, "kp", "КП", "Needle hidden document", "Needle hidden document", "1", "01.11.2026", false, 0, 0, 0, 0),
                new DocRow(22, 2, "kp", "КП", "Second document", "Second document", "2", "01.11.2026", false, 0, 0, 0, 0),
            });
            typeof(MainWindow).GetMethod("RefreshNavigation", Private)!.Invoke(window, null);
            var tree = (TreeView)window.FindName("NavigationTree");
            var year = tree.Items.OfType<TreeViewItem>().Single();
            var alpha = year.Items.OfType<TreeViewItem>().Single(n => n.Tag is ObjectRow { Id: 1 });
            var beta = year.Items.OfType<TreeViewItem>().Single(n => n.Tag is ObjectRow { Id: 2 });
            beta.IsExpanded = true;
            alpha.IsExpanded = false;
            year.IsExpanded = false;
            Field("_ready").SetValue(window, true);
            var search = (TextBox)window.FindName("ObjectSearch");
            var clear = (Button)window.FindName("ClearNavigationSearchButton");
            Require(!alpha.Items.OfType<TreeViewItem>().Any(n => n.Tag is DocRow), "Alpha must start with unmaterialized documents");
            search.Text = "N";
            search.Text = "Ne";
            search.Text = "Needle";
            Require(timer.IsEnabled && !alpha.IsExpanded && !year.IsExpanded, "TextChanged must debounce before applying search");
            Program.PumpUntil(() => !timer.IsEnabled, "navigation search debounce");
            Require(alpha.IsExpanded && year.IsExpanded && beta.Visibility == Visibility.Collapsed &&
                alpha.Items.OfType<TreeViewItem>().Any(n => n.Tag is DocRow { Id: 11 }), "Search must find and materialize hidden document");
            search.Text = "Beta";
            Program.PumpUntil(() => !timer.IsEnabled, "second navigation query");
            Require(beta.Visibility == Visibility.Visible && alpha.Visibility == Visibility.Collapsed, "Query replacement");
            Require(search is { IsLoaded: true, IsVisible: true, IsEnabled: true, IsReadOnly: false } &&
                clear is { IsLoaded: true, IsVisible: true, IsEnabled: true }, "Positive clear requires the live search and button");
            search.IsEnabled = false;
            clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Require(search.Text == "Beta" && alpha.Visibility == Visibility.Collapsed &&
                Field("_searchExpansionSnapshot").GetValue(window) is not null,
                "A late clear must not change a disabled search or its captured expansion");
            search.ClearValue(UIElement.IsEnabledProperty);
            clear.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            AssertRestored();
            search.Text = "no-such-object";
            Program.PumpUntil(() => !timer.IsEnabled, "empty navigation search");
            Require(year.Visibility == Visibility.Collapsed, "No-match search hides year");
            search.Clear();
            AssertRestored();
            search.Text = "Needle";
            Program.PumpUntil(() => !timer.IsEnabled, "repeated search cycle");
            search.Clear();
            AssertRestored();

            void AssertRestored() => Require(search.Text.Length == 0 && !timer.IsEnabled && !year.IsExpanded && !alpha.IsExpanded && beta.IsExpanded &&
                year.Visibility == Visibility.Visible && alpha.Visibility == Visibility.Visible && beta.Visibility == Visibility.Visible &&
                Field("_searchExpansionSnapshot").GetValue(window) is null, "Clear must immediately restore original expansion/visibility and discard snapshot");
            Console.WriteLine("PERF-039: real WPF TextChanged/debounce/lazy-document match/query replacement/clear-button/no-match/repeated expansion restoration PASS (mounted offline shell, no SQL).");
        }
        finally
        {
            timer.Stop();
            Field("_ready").SetValue(window, false);
            window.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
