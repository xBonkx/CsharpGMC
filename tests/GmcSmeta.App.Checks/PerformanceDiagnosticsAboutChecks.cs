using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;

namespace GmcSmeta.App.Checks;

internal static class PerformanceDiagnosticsAboutChecks
{
    internal static void Run()
    {
        // This path is deliberately UI-only, never opens a SQL database.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) ||
            StartupTrace.LiveInputEnabled)
            throw new InvalidOperationException("Run the local diagnostics About check without an SQL/trace environment.");
        var profile = Path.Combine(Path.GetTempPath(), "gmc-about-diagnostics-" + Guid.NewGuid().ToString("N"));
        var oldProfile = EstimateUiSettings.CheckProfileDirectory;
        MainWindow? main = null;
        Window? about = null;
        try
        {
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory = profile;
            PerformanceDiagnostics.Initialize();
            Need(!PerformanceDiagnostics.IsEnabled, "default off");
            main = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false,
                ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 1200, Height = 820,
                WindowStartupLocation = WindowStartupLocation.Manual };
            RuntimeArchivedAttachmentMenuChecks.Set(main, "_navigationSettings", new WpfSettingsStore(Path.Combine(profile, "settings.json")));
            main.Show();
            typeof(MainWindow).GetMethod("ShowAbout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, null);
            about = Application.Current.Windows.Cast<Window>().Single(w => ReferenceEquals(w.Owner, main) && w.Title == "О программе");
            var toggle = CostTabToolbarChecks.Walk<CheckBox>(about).Single(c => c.Name == "PerformanceDiagnosticsToggle");
            var open = CostTabToolbarChecks.Walk<Button>(about).Single(c => c.Name == "PerformanceDiagnosticsOpenLogs");
            var status = CostTabToolbarChecks.Walk<TextBlock>(about).Single(c => c.Name == "PerformanceDiagnosticsStatus");
            Need(toggle.IsVisible && toggle.IsEnabled && open.IsVisible && open.IsEnabled && toggle.IsChecked == false,
                "real About controls own the inactive status");
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, toggle));
            Need(PerformanceDiagnostics.IsEnabled && toggle.IsChecked == true && status.Text.Contains("Запись включена"),
                "actual About toggle enables recording immediately");
            StartupTrace.LiveMark("live_ui_about_toggle_acceptance", 0, 2.5);
            var dir = Path.Combine(profile, "PerformanceDiagnostics");
            Need(File.ReadAllText(Path.Combine(dir, "recording.enabled")) == "1", "preference stored locally");
            // Simulate process reinitialization without opening another window or database.
            StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            PerformanceDiagnostics.Initialize();
            Need(PerformanceDiagnostics.IsEnabled, "saved opt-in restored on startup");
            StartupTrace.LiveMark("live_ui_about_restart_acceptance", 0, 1.5);
            toggle.IsChecked = false;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, toggle));
            Need(!PerformanceDiagnostics.IsEnabled && toggle.IsChecked == false && status.Text.Contains("Запись выключена"),
                "actual About toggle stops recording");
            Need(File.ReadAllText(Path.Combine(dir, "recording.enabled")) == "0", "opt-out stored");
            PerformanceDiagnostics.Initialize();
            Need(!PerformanceDiagnostics.IsEnabled, "opt-out survives restart");
            Program.PumpUntil(() => Directory.GetFiles(dir, "input-performance-*.csv").Any(f =>
            {
                try { return File.ReadAllText(f).Contains("live_ui_about_restart_acceptance"); }
                catch (IOException) { return false; }
            }), "asynchronous diagnostics drain");
            Console.WriteLine("PASS actual About diagnostic toggle, local preference, reinitialize on/off and native buffered CSV; SQL untouched.");
        }
        finally
        {
            StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            about?.Close();
            main?.Close();
            EstimateUiSettings.CheckProfileDirectory = oldProfile;
            // Keep the test profile evidence available for manual diagnosis.
        }
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}