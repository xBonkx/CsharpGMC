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
        // Real compiled shell/controls and dispatcher; no Show/SQL initialization,
        // so this check never activates a window or opens a working document.
        var window = new MainWindow();
        var timer = (GridSearchDebounce)Field("_navigationSearchTimer").GetValue(window)!;
        try
        {
            ((RadioButton)window.FindName("KpMode")).IsChecked = true;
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

            void AssertRestored() => Require(!timer.IsEnabled && !year.IsExpanded && !alpha.IsExpanded && beta.IsExpanded &&
                year.Visibility == Visibility.Visible && alpha.Visibility == Visibility.Visible && beta.Visibility == Visibility.Visible &&
                Field("_searchExpansionSnapshot").GetValue(window) is null, "Clear must immediately restore original expansion/visibility and discard snapshot");
            Console.WriteLine("PERF-039: real WPF TextChanged/debounce/lazy-document match/query replacement/clear-button/no-match/repeated expansion restoration PASS (no SQL, no window activation).");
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
