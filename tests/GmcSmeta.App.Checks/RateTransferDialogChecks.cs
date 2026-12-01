using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;

internal static class RateTransferDialogChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(bool showOnIsolatedDesktop = false)
    {
        if (showOnIsolatedDesktop && Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new Exception("Visible dialog check requires an isolated desktop");
        // An invalid connection-string keyword fails parsing before any connection
        // attempt. Default mode never shows the real compiled dialog; the loaded
        // mode is allowed only on the separate desktop used by the local harness.
        var dialog = new RateTransferDialog("InvalidTestKeyword=NoNetwork", 99, "Synthetic target", "test",
            () => throw new Exception("Unexpected write gate"),
            _ => throw new Exception("Unexpected write"));
        try
        {
            if (showOnIsolatedDesktop)
            {
                dialog.ShowActivated = false;
                dialog.ShowInTaskbar = false;
                dialog.Show();
                Program.PumpUntil(() => dialog.IsLoaded, "rate transfer dialog loaded");
            }
            var combo = (ComboBox)dialog.FindName("SourceCombo");
            var search = (TextBox)dialog.FindName("SourceSearch");
            var all = (CheckBox)dialog.FindName("AllObjects");
            var check = (Button)dialog.FindName("CheckButton");
            var apply = (Button)dialog.FindName("ApplyButton");
            var docs = (List<(int Id, int ObjectId, string Title)>)Field("_docs").GetValue(dialog)!;
            docs.AddRange(new[] { (1, 10, "Alpha first"), (2, 10, "Alpha second"), (3, 20, "Beta other") });
            Field("_targetObject").SetValue(dialog, 10);
            typeof(RateTransferDialog).GetMethod("FillSources", Private)!.Invoke(dialog, null);
            Require(combo.Items.Count == 3 && !check.IsEnabled, "Default filter must show target object only");
            var first = combo.Items[1];
            var second = combo.Items[2];
            var selectionEvents = 0;
            combo.SelectionChanged += (_, _) =>
            {
                if (++selectionEvents > 250) throw new Exception("Recursive selection change");
            };
            for (var i = 0; i < 100; i++)
            {
                Field("_revision").SetValue(dialog, "stale preview");
                var manual = (Dictionary<int, int>)Field("_manual").GetValue(dialog)!;
                manual[1] = 2;
                apply.IsEnabled = true;
                combo.SelectedItem = i % 2 == 0 ? first : second;
                Require(check.IsEnabled && !apply.IsEnabled && manual.Count == 0 &&
                    (string)Field("_revision").GetValue(dialog)! == "", "Selection must invalidate preview and enable check");
                Require(ReferenceEquals(combo.Items[1], first) && ReferenceEquals(combo.Items[2], second),
                    "Selection must not rebuild its own source list");
            }
            Require(selectionEvents == 100, "One routed selection change per selection");
            all.IsChecked = true;
            Require(combo.Items.Count == 4 && SelectedId(combo) == 2, "All objects expands list and preserves source");
            combo.SelectedIndex = 3;
            all.IsChecked = false;
            Require(combo.Items.Count == 3 && SelectedId(combo) is null && !check.IsEnabled,
                "Restricting object filter clears incompatible source");
            search.Text = "second Alpha";
            Require(combo.Items.Count == 2, "Search matches all words regardless of order");
            combo.SelectedIndex = 1;
            Require(SelectedId(combo) == 2 && check.IsEnabled, "Select filtered source");
            search.Clear();
            Require(combo.Items.Count == 3 && SelectedId(combo) == 2, "Clearing search preserves matching source");
            search.Text = "missing";
            Require(combo.Items.Count == 1 && !check.IsEnabled && !apply.IsEnabled, "No matches clears selection and preview");
            search.Clear();
            Require(combo.Items.Count == 3 && !check.IsEnabled, "Clearing empty search restores list without phantom selection");
            Console.WriteLine($"RATE-CRASH-01: real WPF dialog selection x100, preview invalidation, object filters, search/clear/no-match PASS (no SQL; loaded={dialog.IsLoaded}).");
        }
        finally { dialog.Close(); }
    }

    private static FieldInfo Field(string name) => typeof(RateTransferDialog).GetField(name, Private)
        ?? throw new MissingFieldException(name);
    private static int? SelectedId(ComboBox combo) => combo.SelectedItem?.GetType().GetProperty("Id")?.GetValue(combo.SelectedItem) as int?;
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
