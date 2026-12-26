using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A mounted offline shell and a real, detached card batch with searchable
// physical positions. No workspace initialization, SQL or editor opening.
internal static class CardPositionSearchOwnerChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("CARD_SEARCH_OWNER: " + why);
    }

    private static void Set(MainWindow shell, string name, object? value) =>
        typeof(MainWindow).GetField(name, Members)!.SetValue(shell, value);
    private static object? Invoke(MainWindow shell, string name, params object?[] values) =>
        typeof(MainWindow).GetMethod(name, Members)!.Invoke(shell, values);

    internal static void Run()
    {
        var oldConnection = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        MainWindow shell;
        try
        {
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", null);
            shell = new MainWindow();
        }
        finally { Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", oldConnection); }

        var nonce = Guid.NewGuid().ToString("N");
        string connection = $@"Server=(localdb)\GmcSqlConcur_{Guid.NewGuid().ToString("N")[..8]};Database=GmcSmetaPilot_SqlConcur_{nonce[..12]};Integrated Security=True";
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var obj = new ObjectRow(13, "Synthetic", "", "", false, "");
        var cards = Enumerable.Range(1, ObjectCardLayout.CardsPerPage + 1).Select(i =>
        {
            var legal = i <= 30 ? 17L : 18L;
            var doc = new DocRow(100 + i, 13, "main", "Application", $"Document {i}", $"Document {i}",
                "01", "01.01.2026", false, 0m, 0m, 0m, 1)
            { LegalIdentity = new(legal, true, "01", "01.01.2026", null, i.ToString()) };
            var estimate = new EstimateCardData("", "", 0m, false, 1, 1,
                new(doc.Id, doc.Kind, "", 0m, 0m, 0m, 0m, 0m, 0m, 1), new(0m, 0m, 0m))
            { SearchPositions = [new(1000 + i, "System", i == 1 ? "needle" : "ordinary", 1m, "pc")] };
            return new ObjectDocumentCard(doc, estimate, "", "");
        }).ToArray();
        var documents = new ObjectDocuments(cards, 0m, 0m, 0m, 0m);
        var page = (FrameworkElement)shell.FindName("ObjectPage");
        var root = (FrameworkElement)shell.FindName("RootLayout");
        var totals = (FrameworkElement)shell.FindName("ObjectTotals");
        var scroll = (ScrollViewer)shell.FindName("ObjectCardsScroll");
        var pager = (StackPanel)shell.FindName("ObjectCardPager");
        var status = (TextBlock)shell.FindName("ObjectCardsStatus");
        var materialized = (ItemsControl)shell.FindName("DocumentCards");
        var results = (DataGrid)shell.FindName("CardSearchResults");
        var query = (TextBox)shell.FindName("CardPositionSearch");
        var legalPicker = (ComboBox)shell.FindName("CardSearchAgreement");
        try
        {
            Set(shell, "_ready", false);
            shell.ShowActivated = false;
            shell.ShowInTaskbar = false;
            shell.WindowState = WindowState.Normal;
            root.IsEnabled = true;
            ((RadioButton)shell.FindName("ContractsMode")).IsChecked = true;
            Set(shell, "_sqlConnectionString", connection);
            Set(shell, "_ownedShellNonce", nonce);
            Set(shell, "_ownedShellCursor", cursor);
            Set(shell, "_selectedObject", obj);
            Set(shell, "_displayedObjectId", (int?)obj.Id);
            Set(shell, "_navigationDataGeneration", 50L);
            Invoke(shell, "ShowPage", page);
            totals.DataContext = documents;
            shell.PresentObjectCardItems(cards.Cast<object>().ToArray(), 1, false);
            shell.Show();
            Program.PumpUntil(() => page.IsLoaded && page.IsVisible, "offline contract card mounted");
            Invoke(shell, "BindCardPositionSearch", obj, documents, connection, nonce, cursor, "synthetic");
            Need(legalPicker.Items.Count == 2 && legalPicker.SelectedIndex == -1, "legal search groups not explicit");
            legalPicker.SelectedIndex = 0;
            var originalPage = materialized.ItemsSource;
            Need(originalPage is not null && materialized.Items.Count == 1 && pager.Visibility == Visibility.Visible,
                "original second page is not materialized");

            void Search()
            {
                query.Text = "needle";
                Program.PumpUntil(() => results.Visibility == Visibility.Visible && results.Items.Count == 1,
                    "real local legal-card position result");
                Need(scroll.Visibility == Visibility.Hidden && pager.Visibility == Visibility.Collapsed,
                    "search did not hide old cards/pager");
            }
            void Stale(string why) =>
                Need(results.ItemsSource is null && results.Visibility == Visibility.Collapsed &&
                    scroll.Visibility == Visibility.Hidden && pager.Visibility == Visibility.Collapsed &&
                    status.Visibility == Visibility.Visible && status.Text.Contains("F5", StringComparison.Ordinal) &&
                    ReferenceEquals(originalPage, materialized.ItemsSource), why);

            Search();
            query.Clear();
            Need(scroll.Visibility == Visibility.Visible && pager.Visibility == Visibility.Visible &&
                status.Visibility == Visibility.Collapsed && results.ItemsSource is null &&
                ReferenceEquals(originalPage, materialized.ItemsSource), "current Clear replaced or failed to restore page");
            Console.WriteLine("PASS CARD_SEARCH_OWNER current actual Clear retained original second page");

            Search();
            var advanced = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 11, 2, 1);
            Set(shell, "_ownedShellCursor", advanced);
            query.Clear();
            Stale("peer checkpoint change restored stale cards on Clear");
            Console.WriteLine("PASS CARD_SEARCH_OWNER peer checkpoint advanced; actual Clear kept stale cards/pager hidden");

            // A fresh admitted same-data card bind permits search again. A
            // different navigation generation then invalidates actual deselection.
            Invoke(shell, "ResetCardPositionSearch");
            Invoke(shell, "BindCardPositionSearch", obj, documents, connection, nonce, advanced, "synthetic");
            legalPicker.SelectedIndex = 0;
            Search();
            Set(shell, "_navigationDataGeneration", 51L);
            legalPicker.SelectedIndex = -1;
            Stale("navigation generation change restored stale cards on deselection");
            Console.WriteLine("PASS CARD_SEARCH_OWNER navigation advanced; actual deselection kept stale cards/pager hidden");
            Console.WriteLine("CARD_SEARCH_OWNER_RESULT 3/3 real WPF search/clear/deselection; no SQL");
        }
        finally
        {
            Invoke(shell, "ResetCardPositionSearch");
            Set(shell, "_ready", false);
            shell.Close();
        }
    }
}
