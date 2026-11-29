using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class WpfDocumentOpenChecks
{
    internal static void Run(string output, string runId, string cache, int contractId, int rows)
    {
        WorkspaceRetentionChecks.RequireIsolatedPilot();
        if (contractId <= 0 || rows <= 0 || cache is not ("cold" or "warm"))
            throw new ArgumentException("Invalid document measurement scope.");
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")!;
        string revision;
        DocRow expected;
        using (var read = SqlServerDatabase.Open(cs))
        {
            revision = SqlServerDatabase.Revision(read);
            expected = Workspace.ReadDocumentMetadata(read, contractId)
                ?? throw new InvalidOperationException("Pilot document not found.");
        }
        if (string.IsNullOrWhiteSpace(revision) || expected.Locked ||
            expected.IsStage || expected.StageRest || expected.Positions != rows)
            throw new InvalidOperationException("Pilot document must be unlocked, non-stage and match requested size.");

        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = Dispatcher.CurrentDispatcher.InvokeAsync<Task<bool>>(
                () => window.InitializeWorkspaceAsync(offerRetry: false)).Task.Unwrap();
            Program.PumpUntil(() => startup.IsCompleted, "document benchmark workspace");
            if (!startup.GetAwaiter().GetResult()) throw new InvalidOperationException("Workspace unavailable.");
            var host = (ContentControl)window.FindName("PageHost");
            bool Ready() => host.Content is EstimateView view && view.IsLoaded && view.IsEnabled &&
                view.MatchesDocumentIdentity(expected) && view.CanReuseCacheRevision(revision) &&
                view.FindName("EstimateGrid") is DataGrid { IsEnabled: true, IsReadOnly: false, IsVisible: true } grid &&
                grid.Items.Count > 0;
            if (cache == "warm")
            {
                window.RetentionOpen(contractId);
                Program.PumpUntil(Ready, "warm document preflight");
                window.RetentionClose();
                Program.PumpUntil(() => host.Content is null && window.RetentionCacheState().Settled,
                    "warm document detached");
            }
            // Cold = first document open after workspace startup, not cold SQL/OS cache.
            // Warm = reopen the same previously validated document in the same process.
            if (host.Content is EstimateView)
                throw new InvalidOperationException("Unexpected existing document.");
            bool first = false, ready = false;
            Exception? captureError = null;
            using (var evidence = WpfStartupEvidence.BeginDocument(output, runId, cache))
            {
                EventHandler render = (_, _) =>
                {
                    if (ready || captureError is not null) return;
                    try
                    {
                        if (host.Content is not EstimateView view || !view.MatchesDocumentIdentity(expected) ||
                            !view.IsLoaded || !view.IsVisible || view.ActualWidth <= 0 || view.ActualHeight <= 0)
                            return;
                        if (!first)
                        {
                            evidence.DocumentCheckpoint("first_render");
                            first = true;
                        }
                        else if (Ready())
                        {
                            evidence.DocumentCheckpoint("editable_ready_render");
                            ready = true;
                        }
                    }
                    catch (Exception ex) { captureError = ex; }
                };
                CompositionTarget.Rendering += render;
                try
                {
                    window.RetentionOpen(contractId);
                    Program.PumpUntil(() => ready || captureError is not null, "document render and editable-ready");
                    if (captureError is not null) throw new InvalidOperationException("Evidence capture failed.", captureError);
                }
                finally { CompositionTarget.Rendering -= render; }
            }
            // Independent revision and document identity check outside timed interval.
            using (var read = SqlServerDatabase.Open(cs))
            {
                var after = Workspace.ReadDocumentMetadata(read, contractId);
                if (SqlServerDatabase.Revision(read) != revision || after != expected || !Ready())
                    throw new InvalidOperationException("Fixture changed during document measurement.");
            }
            window.RetentionClose();
            Program.PumpUntil(() => host.Content is null && window.RetentionCacheState().Settled,
                "document benchmark detached");
            Console.WriteLine("Document benchmark completed.");
        }
        finally { window.Close(); }
    }
}
