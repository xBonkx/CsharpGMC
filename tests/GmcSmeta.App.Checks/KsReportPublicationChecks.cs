using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Package = GmcSmeta.Core.Db.SqlServerKsPrintData.Package;

namespace GmcSmeta.App.Checks;

// The production control owns Loaded, visibility, row binding and command publication.
// Only the asynchronous package provider is controlled. No SQL or file dialogs.
internal static class KsReportPublicationChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo Published = typeof(KsGroupReportWindow).GetField("_package", Private)!;

    internal static void Run()
    {
        var epoch = Guid.NewGuid();
        SqlWriteFeedCursor Cursor(long version) => new(epoch, version, 1, 23);
        var day = new DateTime(2026, 12, 1);
        SqlServerActs.ActInfo act = new(7, "7", day, day, day, false, 1, 120m, ContractId: 1);
        var package = new Package(
            new(1, "D", [new(1, 1, "contract", "D", "Договор", null, "", 20m, "")], [act]),
            new("1", "D", day, day, day, 100m, 20m, 120m, 100m, 100m, [act], [new("0", day.AddDays(-1), 10m, 2m, 12m)]),
            new(1, "Объект", "", "", "", "", "", "", "", "", "", "Работы", "", ""),
            [], new Dictionary<long, SqlServerKsPrintData.Contractor>())
            { ReadCursor = Cursor(10), ReadKinds = new HashSet<string>() };

        foreach (var scenario in new[] { "normal", "hide", "return", "close", "foreign", "rows", "cursor", "command" })
        {
            var pending = new TaskCompletionSource<Package>(TaskCreationOptions.RunContinuationsAsynchronously);
            var floor = Cursor(10);
            var reads = 0;
            Task<Package> Read(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                ++reads;
                return pending.Task;
            }
            using var report = (KsGroupReportWindow)typeof(KsGroupReportWindow).GetConstructors(Private).Single()
                .Invoke(["", 1L, "1", null, null, null, (Func<CancellationToken, Task<Package>>)Read,
                    "offline", (Func<SqlWriteFeedCursor>)(() => floor), null, false]);
            var window = new Window { Content = report, Width = 900, Height = 640, ShowInTaskbar = false };
            var acts = (DataGrid)report.FindName("ActGrid");
            var previous = (DataGrid)report.FindName("PreviousGrid");
            var export = (Button)report.FindName("ExportButton");
            var status = (TextBlock)report.FindName("StatusText");
            bool PublishedNow() => Published.GetValue(report) is not null;
            var callback = false;
            var early = false;
            var source = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid));
            void OnRows(object? sender, EventArgs args)
            {
                if (previous.ItemsSource is null || callback) return;
                early |= PublishedNow();
                if (scenario == "rows") { callback = true; acts.ItemsSource = Array.Empty<SqlServerActs.ActInfo>(); }
                if (scenario == "cursor") { callback = true; floor = Cursor(11); }
            }
            source.AddValueChanged(previous, OnRows);
            export.IsEnabledChanged += (_, _) =>
            {
                if (scenario != "command" || !export.IsEnabled || callback) return;
                early |= PublishedNow();
                callback = true;
                floor = Cursor(11);
            };
            try
            {
                report.Visibility = Visibility.Hidden;
                window.Show();
                Drain();
                Check(report.IsLoaded && reads == 0 && !PublishedNow(), scenario + " hidden");
                report.Visibility = Visibility.Visible;
                Program.PumpUntil(() => reads == 1, "KS-3 initial read");
                Check(!PublishedNow() && !export.IsEnabled, scenario + " pending");
                // A sentinel verifies cancellation of queued export without ever opening a save dialog.
                if (scenario != "normal") report.InitialExport = "pending";
                if (scenario == "hide") report.Visibility = Visibility.Hidden;
                if (scenario == "return") { window.Hide(); window.Show(); }
                if (scenario == "close") window.Close();
                if (scenario == "foreign") floor = new(Guid.NewGuid(), 10, 1, 23);
                pending.SetResult(package);
                Program.PumpUntil(() => PublishedNow() || status.Text.StartsWith("Просмотр КС-3 отменён") ||
                    status.Text.StartsWith("Не удалось прочитать КС-3"), scenario);
                Drain();
                if (scenario is "rows" or "cursor" or "command") Check(callback, scenario + " callback");
                Check(!early, scenario + " premature package");
                if (scenario == "normal")
                    Check(ReferenceEquals(Published.GetValue(report), package) && export.IsEnabled &&
                        acts.Items.Count == 1 && ReferenceEquals(acts.Items[0], act) && previous.Items.Count == 1,
                        scenario + " " + status.Text);
                else
                    Check(!PublishedNow() && !export.IsEnabled && acts.ItemsSource is null && previous.ItemsSource is null,
                        scenario + " stale projection " + status.Text);
                if (scenario != "close") { report.Visibility = Visibility.Hidden; report.Visibility = Visibility.Visible; Drain(); }
                Check(reads == 1 && report.InitialExport is null && (scenario == "normal") == PublishedNow(),
                    scenario + " retry or retained export");
                Console.WriteLine($"PASS 639 {scenario}: reads={reads}, published={PublishedNow()}");
            }
            finally
            {
                source.RemoveValueChanged(previous, OnRows);
                if (window.IsLoaded) window.Close();
            }
        }

        // Exercise the existing legacy command path without invoking a reader or exporting a file.
        using var legacy = new KsGroupReportWindow("", 1, "1", "rev");
        Published.SetValue(legacy, package);
        typeof(KsGroupReportWindow).GetMethod("SetExportButtons", Private)!.Invoke(legacy, [true, null, null]);
        legacy.RefreshOwnedGroupActions();
        Check(!legacy.IsScopedReadOnly && ((Button)legacy.FindName("GroupActionsButton")).IsEnabled &&
            ((Button)legacy.FindName("ExportButton")).IsEnabled, "legacy commands");
        Console.WriteLine("PASS 639 legacy group and export commands");
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Check(bool value, string step)
    {
        if (!value) throw new InvalidOperationException("KS-3 publication: " + step);
    }
}
