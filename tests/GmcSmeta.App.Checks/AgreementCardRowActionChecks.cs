using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A detached card with its actual XAML SourceGrid row buttons. Capture the
// existing handoff event, never invoke the SQL editor or its writer.
internal static class AgreementCardRowActionChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private const string Connection = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("CARD_ROW_ACTION: " + message);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var nested in Descendants<T>(VisualTreeHelper.GetChild(root, i)))
                yield return nested;
    }

    private static void Set(AgreementCardView page, string field, object? value) =>
        typeof(AgreementCardView).GetField(field, Members)!.SetValue(page, value);

    private static void Invoke(AgreementCardView page, string method, params object?[] args) =>
        typeof(AgreementCardView).GetMethod(method, Members)!.Invoke(page, args);

    private static void Check(string kind)
    {
        bool scoped = kind.StartsWith("scoped-", StringComparison.Ordinal);
        bool hasLegal = kind != "legacy-schema-disabled";
        bool admitted = true;
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
        var liveFloor = cursor;
        var print = new SqlServerKsRequisites.Values(13, "Synthetic", "", "", "", "", "", "", "", "", "", "", "", "");
        var legal = new SqlServerAgreements.Values(17, 13, "01", "", null, "subject", "", "address", "", "", "", print);
        var otherLegal = legal with { Id = 18 }; // Same displayed number/date; distinct legal owner.
        var doc = new DocRow(101, 13, "main", "Application", "Application", "Application", "01", "",
            kind == "legacy-signed", 0m, 0m, 0m, 0)
        {
            StageOf = kind == "legacy-stage" ? 99 : null,
            LegalIdentity = hasLegal ? new(17, true, "01", "", null, "1") : null
        };
        var source = new SqlServerWorkspace.AgreementCardDocument(doc, "");
        var snapshot = new SqlServerWorkspace.AgreementCardSnapshot(new ObjectProperties("Synthetic"), print, null, "", [], "displayed")
        {
            LegalEnabled = hasLegal, LegalCards = hasLegal ? [legal, otherLegal] : [],
            SelectedLegal = hasLegal ? legal : null, Documents = [source], ScopedCursor = scoped ? cursor : null
        };

        var constructor = typeof(AgreementCardView).GetConstructor(Members, null,
            [typeof(string), typeof(int), typeof(long?), typeof(string), typeof(SqlWriteFeedCursor),
             typeof(Func<bool>), typeof(Func<SqlWriteFeedCursor?>)], null)!;
        var page = (AgreementCardView)constructor.Invoke([Connection, 13, (long?)17, scoped ? Nonce : null,
            scoped ? cursor : null, (Func<bool>)(() => admitted), (Func<SqlWriteFeedCursor?>)(() => liveFloor)]);
        var loadOnce = typeof(AgreementCardView).GetMethod("LoadOnce", Members)!;
        page.Loaded -= (RoutedEventHandler)loadOnce.CreateDelegate(typeof(RoutedEventHandler), page);
        var host = new Window { Content = page, Width = 1000, Height = 750, ShowInTaskbar = false, ShowActivated = false };
        var fields = (StackPanel)page.FindName("Fields");
        var grid = (DataGrid)page.FindName("SourceGrid");
        var calls = new List<DocRow>();
        int back = 0;
        page.EditDocumentRequested += calls.Add;
        page.BackRequested += () => back++;
        try
        {
            host.Show();
            Program.PumpUntil(() => page.IsLoaded, "detached legal card Loaded");
            Set(page, "_snapshot", snapshot);
            ((TextBox)page.FindName("NameBox")).Text = snapshot.Properties.Name;
            Invoke(page, "InitializeLegal", snapshot);
            Invoke(page, "SetSelectionOnly", false);
            grid.ItemsSource = snapshot.Documents;
            ((Expander)page.FindName("SourceExpander")).IsExpanded = true;
            fields.IsEnabled = true;
            grid.BringIntoView();
            Button? action = null;
            Program.PumpUntil(() => (action = Descendants<Button>(grid)
                .SingleOrDefault(b => b.IsLoaded && ReferenceEquals(b.DataContext, source))) is not null,
                "legal card real row action Loaded");
            Need(action!.IsEnabled == (kind != "legacy-signed" && kind != "legacy-stage"), "unexpected row permission: " + kind);
            Need(ReferenceEquals(action.DataContext, source), "not an actual displayed row action");

            switch (kind)
            {
                case "legacy-old-legal":
                case "scoped-old-legal":
                    // Real LoadCard assigns its new snapshot before rebinding the grid.
                    // Dispatch a retained actual row event in that interval.
                    var now = snapshot with
                    {
                        SelectedLegal = otherLegal,
                        Documents = [new(doc with { Id = 102, LegalIdentity = doc.LegalIdentity! with { AgreementId = 18 } }, "")]
                    };
                    Set(page, "_snapshot", now);
                    Invoke(page, "InitializeLegal", now);
                    Need(ReferenceEquals(action.DataContext, source), "old event lost its row");
                    break;
                case "legacy-old-equal":
                case "scoped-old-equal":
                    var copy = source with { };
                    Need(copy == source && !ReferenceEquals(copy, source), "not value-equal previous materialization");
                    Set(page, "_snapshot", snapshot with { Documents = [copy] });
                    break;
                case "legacy-dirty":
                    ((TextBox)page.FindName("NoteBox")).Text = "unsaved";
                    break;
                case "legacy-revoked":
                    admitted = false;
                    break;
                case "legacy-selection-only":
                    Set(page, "_snapshot", snapshot with { RequiresLegalSelection = true, SelectedLegal = null, Documents = [] });
                    break;
                case "scoped-revoked-floor":
                    liveFloor = new SqlWriteFeedCursor(Guid.NewGuid(), 10, 2, 1);
                    break;
            }

            // Do not call the private handler or open the editor. Exercise the
            // actual template command; even forced stale/disabled events must refuse.
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool valid = kind is "legacy-current" or "legacy-schema-disabled" or "scoped-current";
            Need(calls.Count == (valid && !scoped ? 1 : 0), "wrong legacy dispatch count: " + kind);
            if (calls.Count == 1) Need(ReferenceEquals(calls[0], doc), "wrong legacy document");
            Need(back == (valid && scoped ? 1 : 0), "wrong scoped handoff count: " + kind);
            var requested = typeof(AgreementCardView).GetField("_editOwnedApplicationRequested", Members)!.GetValue(page);
            Need((requested is ValueTuple<DocRow, SqlWriteFeedCursor> result &&
                ReferenceEquals(result.Item1, doc) && ReferenceEquals(result.Item2, cursor)) == (valid && scoped),
                "wrong scoped document/floor handoff: " + kind);
            if (kind == "legacy-dirty")
                Need(((TextBox)page.FindName("NoteBox")).Text == "unsaved" &&
                    ((TextBlock)page.FindName("StatusText")).Text.Contains("Сначала сохраните", StringComparison.Ordinal),
                    "dirty fields lost or no save-first status");
        }
        finally { host.Close(); }
    }

    internal static void Run()
    {
        string[] cases = ["legacy-current", "legacy-schema-disabled", "legacy-old-legal", "legacy-old-equal",
            "legacy-signed", "legacy-stage", "legacy-dirty", "legacy-revoked", "legacy-selection-only",
            "scoped-current", "scoped-old-legal", "scoped-old-equal", "scoped-revoked-floor"];
        foreach (var kind in cases)
        {
            Check(kind);
            Console.WriteLine("PASS CARD ROW ACTION " + kind);
        }
        Console.WriteLine($"CARD_ROW_ACTION_RESULT {cases.Length}/{cases.Length} actual template clicks; exact handoff or refusal; no SQL/editor launch");
    }
}
