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
        bool legacySave = kind.StartsWith("legacy-save-", StringComparison.Ordinal);
        bool hasLegal = kind is not ("legacy-schema-disabled" or "legacy-save-schema-disabled");
        bool newLegal = kind == "legacy-save-new";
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
            SelectedLegal = hasLegal && !newLegal ? legal : null, Documents = newLegal ? [] : [source], ScopedCursor = scoped ? cursor : null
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
            if (legacySave)
            {
                var selector = (ComboBox)page.FindName("LegalSelector");
                var save = (Button)page.FindName("SaveButton");
                var status = (TextBlock)page.FindName("StatusText");
                var canSave = typeof(AgreementCardView).GetMethod("CanSaveCard", Members)!;
                var busy = typeof(AgreementCardView).GetField("_saving", Members)!;
                var retained = typeof(AgreementCardView).GetField("_snapshot", Members)!;
                bool CanSave() => (bool)canSave.Invoke(page, [snapshot, null])!;
                Need(CanSave(), "matching legacy, explicit new or schema-disabled must admit Save: " + kind);
                if (newLegal || !hasLegal)
                {
                    Need(selector.SelectedValue is null, "new or schema-disabled card has a selected legal ID");
                    return; // Availability only; never dispatch an admitted Save to SQL.
                }
                Need(Equals(selector.SelectedValue, legal.Id), "initial visible agreement mismatch");
                if (kind == "legacy-save-cleared")
                    selector.SelectedIndex = -1;
                else
                {
                    busy.SetValue(page, true);
                    try { selector.SelectedValue = otherLegal.Id; }
                    finally { busy.SetValue(page, false); }
                }
                Need(ReferenceEquals(retained.GetValue(page), snapshot) && !Equals(selector.SelectedValue, legal.Id),
                    "legacy selector change did not retain the old card snapshot");
                // Exact baseline RED happens here, before any forced event could send SQL.
                Need(!CanSave(), "legacy Save context admitted a cleared or different legal selection");
                save.IsEnabled = true; // Exercise a retained enabled command despite the stale selector.
                status.Text = "unchanged";
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(!(bool)busy.GetValue(page)! && fields.IsEnabled &&
                    ReferenceEquals(retained.GetValue(page), snapshot) &&
                    status.Text.Contains("Выбор договора изменился", StringComparison.Ordinal),
                    "forced stale Save did not refuse before reading or disabling fields");
                busy.SetValue(page, true);
                try { selector.SelectedValue = legal.Id; }
                finally { busy.SetValue(page, false); }
                Need(CanSave(), "restoring the exact legal selection did not restore Save admission");
                if (kind == "legacy-save-changed")
                {
                    // Candidate-only: a real field-disable event changes the selection
                    // while Save owns _saving, so the selector cannot load another card.
                    // The pre-dispatch recheck must refuse the newly stale input.
                    bool reentered = false;
                    DependencyPropertyChangedEventHandler change = (_, _) =>
                    {
                        if (fields.IsEnabled) return;
                        reentered = true;
                        selector.SelectedValue = otherLegal.Id;
                    };
                    fields.IsEnabledChanged += change;
                    try
                    {
                        save.IsEnabled = true;
                        status.Text = "unchanged";
                        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { fields.IsEnabledChanged -= change; }
                    Need(reentered && Equals(selector.SelectedValue, otherLegal.Id) && !(bool)busy.GetValue(page)! &&
                        ReferenceEquals(retained.GetValue(page), snapshot) &&
                        status.Text.Contains("Выбор договора изменился", StringComparison.Ordinal),
                        "legacy Save did not stop after field-disable selection reentry before SQL");
                }
                return;
            }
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
        var saveFailures = new List<string>();
        string[] saveCases = ["legacy-save-cleared", "legacy-save-changed", "legacy-save-new", "legacy-save-schema-disabled"];
        foreach (var kind in saveCases)
        {
            try { Check(kind); Console.WriteLine("PASS CARD LEGACY SAVE " + kind); }
            catch (Exception ex)
            {
                saveFailures.Add(kind + ": " + ex.Message);
                Console.WriteLine("FAIL CARD LEGACY SAVE " + kind + ": " + ex.Message);
            }
        }
        Need(saveFailures.Count == 0, string.Join("; ", saveFailures));
        Console.WriteLine($"CARD_LEGACY_SAVE_RESULT {saveCases.Length}/{saveCases.Length} actual selection/forced Save cases; no SQL");
    }
}
