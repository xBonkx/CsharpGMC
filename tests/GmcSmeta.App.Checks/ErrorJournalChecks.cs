using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;

internal static class ErrorJournalChecks
{
    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop");
        var directory = Path.Combine(Path.GetTempPath(), "gmc-journal-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var journal = new CrashJournal("synthetic", directory);
            using (var hooks = new ApplicationErrorJournal(Application.Current, journal))
            {
                var failure = new InvalidOperationException("Password=SYNTHETIC_SECRET");
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                timer.Tick += (_, _) => frame.Continue = false;
                var propagated = false;
                Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => throw failure));
                timer.Start();
                try { Dispatcher.PushFrame(frame); }
                catch (InvalidOperationException error) when (ReferenceEquals(error, failure)) { propagated = true; }
                finally { timer.Stop(); frame.Continue = false; }
                Require(propagated, "Journal must not mark fatal dispatcher error handled");
            }
            var file = Directory.GetFiles(directory, "crash-*.json").Single();
            var report = ErrorJournalReport.Read(Path.Combine(directory, "none"), directory);
            Require(File.ReadAllText(file).Contains("Dispatcher") && !report.Contains("SYNTHETIC_SECRET"),
                "Real dispatcher handler flushes safe evidence before propagating");
            var revision = 1;
            var window = new ErrorJournalWindow(null, () => "Synthetic report " + revision) { ShowActivated = false };
            try
            {
                window.Show(); window.UpdateLayout();
                var box = Walk<TextBox>(window).Single();
                Require(box.IsReadOnly && box.Text == "Synthetic report 1", "Native local journal is read-only");
                revision = 2;
                Walk<Button>(window).Single(button => Equals(button.Content, "Обновить"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(box.Text == "Synthetic report 2", "Refresh reads local evidence again");
                Require(Walk<Button>(window).Any(button => Equals(button.Content, "Скопировать отчёт")), "Copy report action");
                // Do not touch the user's clipboard during an automated test.
            }
            finally { window.Close(); }
            Console.WriteLine("PASS error journal: real dispatcher exception persisted and propagated; native read-only window/refresh; no SQL, no clipboard changes.");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static IEnumerable<T> Walk<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}
