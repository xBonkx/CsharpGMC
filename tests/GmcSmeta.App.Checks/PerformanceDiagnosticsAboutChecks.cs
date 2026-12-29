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

    // Three separate app-check processes exercise the same isolated local profile.
    // Never use the ordinary user's settings or a database for this acceptance.
    internal static void RunRestart(string profile, string phase, string commit)
    {
        Need(phase is "enable" or "disable" or "verify-off", "restart phase");
        Need(PerformanceDiagnostics.SourceCommit("1.40.0+" + commit) == commit &&
            !string.IsNullOrEmpty(commit), "exact expected commit");
        Need(new[]{"GMC_SMETA_SQL_CONNECTION","GMC_SMETA_TEST_DIAGNOSTICS_DIR","GMC_SMETA_TEST_DIAGNOSTICS_SHA"}
            .All(key => string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key))), "no SQL or legacy diagnostics env");
        profile = Path.GetFullPath(profile);
        var name = Path.GetFileName(profile);
        const string prefix = "gmc-about-diagnostics-restart-";
        Need(string.Equals(Path.GetDirectoryName(profile),Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith(prefix,StringComparison.Ordinal) && Guid.TryParseExact(name[prefix.Length..],"N",out _), "private temp profile required");
        var local = Path.Combine(profile,"PerformanceDiagnostics");
        var preference = Path.Combine(local,"recording.enabled");
        Need(phase == "enable" ? !Directory.Exists(profile) : File.Exists(preference), "phase profile state");
        Directory.CreateDirectory(profile);
        var oldProfile = EstimateUiSettings.CheckProfileDirectory;
        MainWindow? main = null; Window? about = null;
        try
        {
            EstimateUiSettings.CheckProfileDirectory = profile;
            PerformanceDiagnostics.Initialize();
            Need(PerformanceDiagnostics.IsEnabled == (phase == "disable"), "persisted initial state of new process");
            main = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false,
                ShowInTaskbar = false, Left = -10000, Top = -10000, Width = 1200, Height = 820,
                WindowStartupLocation = WindowStartupLocation.Manual };
            RuntimeArchivedAttachmentMenuChecks.Set(main, "_navigationSettings", new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.Show();
            typeof(MainWindow).GetMethod("ShowAbout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main,null);
            about = Application.Current.Windows.Cast<Window>().Single(w=>ReferenceEquals(w.Owner,main) && w.Title=="О программе");
            var toggle = CostTabToolbarChecks.Walk<CheckBox>(about).Single(c=>c.Name=="PerformanceDiagnosticsToggle");
            Need(toggle.IsChecked == (phase=="disable"), "actual About state after process restart");
            if(phase=="enable")
            {
                toggle.IsChecked=true;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));
                Need(PerformanceDiagnostics.IsEnabled && File.ReadAllText(preference)=="1","opt-in saved");
            }
            var marker = phase=="enable"?"live_ui_process_restart_enable":"live_ui_process_restart_disable";
            if(phase!="verify-off")
            {
                StartupTrace.LiveMark(marker,0,1.0);
                Program.PumpUntil(()=>Directory.GetFiles(local,"input-performance-*.csv").Any(path=>
                {
                    try
                    {
                        using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
                        using var reader = new StreamReader(stream);
                        while(reader.ReadLine() is { } line)
                            if(line.Contains(marker,StringComparison.Ordinal) && line.Split(',')[2]==commit) return true;
                        return false;
                    }
                    catch(IOException){ return false; }
                }), "actual CSV exact candidate SHA");
            }
            if(phase=="disable")
            {
                toggle.IsChecked=false;
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,toggle));
                Need(!PerformanceDiagnostics.IsEnabled && File.ReadAllText(preference)=="0","opt-out saved");
            }
            if(phase=="verify-off")
            {
                Need(!PerformanceDiagnostics.IsEnabled && File.ReadAllText(preference)=="0", "opt-out preserved in third process");
                var before=Directory.GetFiles(local,"input-performance-*.csv").Length;
                StartupTrace.LiveMark("live_ui_process_restart_off",0,1.0);
                Need(before==Directory.GetFiles(local,"input-performance-*.csv").Length &&
                    !Directory.GetFiles(local,"input-performance-*.csv").Any(path=>File.ReadAllText(path).Contains("live_ui_process_restart_off")),"off must not record");
            }
            Console.WriteLine("PASS actual About new process phase="+phase+" exact SHA="+commit);
        }
        finally
        {
            StartupTrace.DisableLiveInput().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            about?.Close(); main?.Close(); EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }

    private static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}