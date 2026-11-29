using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class WorkspaceRetentionChecks
{
    private const int Cycles = 60;

    internal static void RequireIsolatedPilot()
    {
        // The real editor saves WPF preferences on unload. Require an explicit
        // opt-in from a dedicated Windows test account, not the office profile.
        if (Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_ISOLATED_ACCOUNT") != "1")
            throw new InvalidOperationException("Run under a dedicated Windows test account; set GMC_SMETA_RETENTION_ISOLATED_ACCOUNT=1.");
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        if (string.IsNullOrWhiteSpace(cs)) throw new InvalidOperationException("Pilot connection required.");
        SqlServerWorkspace.RequirePilotDatabase(cs);
    }

    internal static void Run(string outputDirectory)
    {
        RequireIsolatedPilot();
        Directory.CreateDirectory(outputDirectory);
        var runId = Guid.NewGuid().ToString("N");
        var path = Path.Combine(outputDirectory, "workspace-retention-" + runId + ".jsonl");
        using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew)) { AutoFlush = true };
        var sha = Environment.GetEnvironmentVariable("GITHUB_SHA") ??
            Environment.GetEnvironmentVariable("GMC_SMETA_EVIDENCE_SHA") ?? "UNSPECIFIED";
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")!;
        var independentCs = new SqlConnectionStringBuilder(cs) { Pooling = false }.ConnectionString;
        string ReadRevision()
        {
            using var connection = SqlServerDatabase.Open(independentCs);
            return SqlServerDatabase.Revision(connection);
        }
        var controlledOrdering = Environment.GetEnvironmentVariable("GMC_SMETA_RETENTION_CONTROLLED_ORDER") == "1";
        var originalRevision = ReadRevision();
        if (string.IsNullOrWhiteSpace(originalRevision))
            throw new InvalidOperationException("Missing initial Pilot revision.");
        output.WriteLine(JsonSerializer.Serialize(new
        {
            run_id = runId, sha, raw_timing_version = 1, stopwatch_frequency = Stopwatch.Frequency,
            scenario = "workspace-retention", plannedCycles = Cycles,
            scope = controlledOrdering
                ? "read-only WPF navigation; controlled late-result preflight before baseline"
                : "read-only WPF navigation; no controlled response ordering"
        }));
        var seen = new List<WeakReference<EstimateView>>();
        var previous = StartupTrace.CaptureMemory();
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.InitializeWorkspaceNavigation();
            window.Show();
            var startup = Dispatcher.CurrentDispatcher.InvokeAsync<Task<bool>>(
                () => window.InitializeWorkspaceAsync(offerRetry: false)).Task.Unwrap();
            Program.PumpUntil(() => startup.IsCompleted, "retention workspace startup");
            if (!startup.GetAwaiter().GetResult()) throw new InvalidOperationException("Pilot startup failed.");
            var ids = window.RetentionDocumentIds();
            if (ids.Length < 4)
                throw new InvalidOperationException("Retention fixture requires at least four distinct non-stage documents.");
            var expected = new Dictionary<int, DocRow>();
            using (var read = SqlServerDatabase.Open(independentCs))
            {
                foreach (var id in ids)
                    expected.Add(id, Workspace.ReadDocumentMetadata(read, id) ??
                        throw new InvalidOperationException("Missing retention fixture document."));
            }
            if (ReadRevision() != originalRevision)
                throw new InvalidOperationException("Pilot revision changed while preparing retention fixture.");
            var host = (ContentControl)window.FindName("PageHost");
            if (controlledOrdering)
            {
                CheckLateResults(window, host, cs, expected[ids[0]], expected[ids[1]],
                    expected[ids[2]], originalRevision);
                if (ReadRevision() != originalRevision)
                    throw new InvalidOperationException("Pilot revision changed during delayed result check.");
                previous = StartupTrace.CaptureMemory();
            }
            // Equal full-GC endpoints isolate a process-wide live managed
            // heap delta from ordinary transient allocations. No per-cycle GC.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Sample(0, "baseline");
            var baselineManagedBytes = previous.ManagedLiveBytes;
            for (var i = 1; i <= Cycles; i++)
            {
                // In every fifth cycle supersede an open immediately, before
                // its read/revision probe can complete. Never invoke a write.
                if (i % 5 == 0)
                {
                    // A -> B -> C without pumping between calls. Independently
                    // check the final document identity and all observed detached views.
                    var finalId = ids[(i + 2) % ids.Length];
                    for (var offset = 0; offset < 3; offset++)
                    {
                        window.RetentionOpen(ids[(i + offset) % ids.Length]);
                        Remember(host, seen);
                    }
                    Program.PumpUntil(() => ReadyFor(host, expected[finalId], originalRevision) &&
                        seen.All(w => !w.TryGetTarget(out var v) || ReferenceEquals(v, host.Content) ||
                            v.CanReleaseCachedView), "rapid A/B/C final identity and detached reads");
                    window.RetentionClose();
                    WaitDetached(window, host);
                    Sample(i, "superseded_open");
                }

                var expectedId = ids[(i - 1) % ids.Length];
                window.RetentionOpen(expectedId);
                Program.PumpUntil(() => ReadyFor(host, expected[expectedId], originalRevision),
                    DescribeEstimateWait(host));
                Remember(host, seen);
                VisitTabs(host, cancelImmediately: i % 3 == 0);
                window.RetentionClose();
                WaitDetached(window, host);
                Sample(i, "closed");
            }
            var evicted = CountEvicted(window, seen);
            if (evicted == 0)
                throw new InvalidOperationException("No cache eviction exercised; fixture/result invalid.");
            // After the measured workload, repeat the baseline collection to
            // distinguish retained roots from objects awaiting natural GC.
            // Never do this in the production navigation path.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Sample(Cycles, "post_gc_probe");
            var postGcManagedBytes = previous.ManagedLiveBytes;
            var evictedStillAlive = CountEvictedAlive(window, seen);
            var heapAttribution = WorkspaceRetentionHeapProbe.Capture(outputDirectory, runId, sha,
                evictedStillAlive, () => AllocateEvictedHandles(window, seen));
            if (heapAttribution is not null && CountEvictedAlive(window, seen) != evictedStillAlive)
                throw new InvalidOperationException("Evicted target set changed during heap attribution.");
            var stable = ReadRevision() == originalRevision;
            output.WriteLine(JsonSerializer.Serialize(new
            {
                run_id = runId, completedCycles = Cycles, distinctDocuments = ids.Length,
                observedViews = seen.Count, evicted, evictedStillAlive,
                heapAttribution,
                revisionStable = stable, rapidSwitchesVerified = Cycles / 5,
                baselineManagedBytes, postGcManagedBytes,
                managedHeapDeltaBytes = postGcManagedBytes - baselineManagedBytes,
                managedHeapDeltaScope = "process-wide-full-gc-endpoints",
                controlledOrdering,
                status = stable ? "MEASURED" : "INCOMPLETE",
                note = "Retention counts are evidence, not a leak-free verdict."
            }));
            if (!stable) throw new InvalidOperationException("Pilot revision changed during retention check.");
            Console.WriteLine("Retention evidence: " + path);
        }
        catch (Exception ex)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                run_id = runId, status = "FAIL", errorType = ex.GetType().Name,
                finishedTimestamp = Stopwatch.GetTimestamp()
            }));
            throw;
        }
        finally { window.Close(); }

        void Sample(int cycle, string phase)
        {
            var m = StartupTrace.CaptureMemory();
            var elapsed = (m.MonotonicTicks - previous.MonotonicTicks) / (double)m.Frequency;
            var state = window.RetentionCacheState();
            output.WriteLine(JsonSerializer.Serialize(new
            {
                run_id = runId, cycle, phase, memory = m,
                startedTimestamp = previous.MonotonicTicks, finishedTimestamp = m.MonotonicTicks,
                stopwatchFrequency = m.Frequency, elapsedMs = elapsed * 1000d,
                allocationBytesPerSecond = elapsed > 0 ? (m.AllocatedBytes - previous.AllocatedBytes) / elapsed : 0,
                gcPauseDeltaMs = m.GcPauseMs - previous.GcPauseMs,
                cacheEntries = state.Entries, cacheRowWeight = state.Weight,
                settled = state.Settled, overBudget = state.OverBudget,
                observedViews = seen.Count, evictedStillAlive = CountEvictedAlive(window, seen)
            }));
            previous = m;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckLateResults(MainWindow window, ContentControl host, string cs,
        DocRow a, DocRow b, DocRow c, string revision)
    {
        var releaseA = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EstimateView? heldA = null, heldB = null;
        string? initialA = null, initialB = null;
        using var scope = EstimateView.InstallDelayedReadCheck(cs, view =>
        {
            if (view.MatchesDocumentIdentity(a) && heldA is null)
            {
                heldA = view;
                initialA = view.ServerRevision;
                return releaseA.Task;
            }
            if (view.MatchesDocumentIdentity(b) && heldB is null)
            {
                heldB = view;
                initialB = view.ServerRevision;
                return releaseB.Task;
            }
            return Task.CompletedTask;
        });
        try
        {
            window.RetentionOpen(a.Id);
            Program.PumpUntil(() => heldA is not null, "A SQL snapshot held before publication");
            window.RetentionOpen(b.Id);
            Program.PumpUntil(() => heldB is not null, "B SQL snapshot held before publication");
            window.RetentionOpen(c.Id);
            Program.PumpUntil(() => ReadyFor(host, c, revision), "C publishes before held A/B");
            var final = host.Content;
            releaseB.TrySetResult(true);
            Program.PumpUntil(() => heldB!.CanReleaseCachedView, "B delayed detached read settles");
            releaseA.TrySetResult(true);
            Program.PumpUntil(() => heldA!.CanReleaseCachedView, "A delayed detached read settles");
            if (!ReferenceEquals(final, host.Content) || !ReadyFor(host, c, revision) ||
                heldA!.ServerRevision != initialA || heldB!.ServerRevision != initialB ||
                heldA.CanReuseCacheRevision(revision) || heldB.CanReuseCacheRevision(revision))
                throw new InvalidOperationException("Late A/B result changed the final view or published a detached snapshot.");
            window.RetentionClose();
            WaitDetached(window, host);
            Console.WriteLine("Controlled late-result check: C published first; detached B/A rejected.");
        }
        finally
        {
            // Always release outstanding continuations, including failed waits.
            releaseA.TrySetResult(true);
            releaseB.TrySetResult(true);
        }
    }

    private static bool ReadyFor(ContentControl host, DocRow expected, string revision) =>
        host.Content is EstimateView view && view.IsEnabled &&
        view.MatchesDocumentIdentity(expected) && view.CanReuseCacheRevision(revision);

    private static void WaitDetached(MainWindow window, ContentControl host)
    {
        Program.PumpUntil(() => host.Content is null &&
            window.RetentionCacheState() is { Settled: true, OverBudget: false },
            "detached reads and cache budget");
    }

    /// <summary>Timeout diagnostics: publish gates visible to the harness, no internals.</summary>
    private static string DescribeEstimateWait(ContentControl host) =>
        host.Content is EstimateView view
            ? $"authoritative estimate (content={view.GetType().Name}, enabled={view.IsEnabled}, " +
              $"revision='{view.ServerRevision[..Math.Min(12, view.ServerRevision.Length)]}', " +
              $"reusable={view.CanReuseCacheRevision(view.ServerRevision)}, busy={view.CacheReadOrWriteInProgress})"
            : $"authoritative estimate (content={(host.Content?.GetType().Name ?? "null")})";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Remember(ContentControl host, List<WeakReference<EstimateView>> seen)
    {
        if (host.Content is EstimateView view &&
            !seen.Any(w => w.TryGetTarget(out var existing) && ReferenceEquals(existing, view)))
            seen.Add(new WeakReference<EstimateView>(view));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VisitTabs(ContentControl host, bool cancelImmediately)
    {
        var view = (EstimateView)host.Content;
        foreach (var mode in new[] { "materials", "summary", "totals" })
        {
            view.RetentionCostMode(mode);
            if (!cancelImmediately)
                Program.PumpUntil(() => !view.HasNestedCacheActivity, "cost tab read");
            view.RetentionCostMode("estimate");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<System.Runtime.InteropServices.GCHandle> AllocateEvictedHandles(
        MainWindow window, List<WeakReference<EstimateView>> seen)
    {
        var handles = new List<System.Runtime.InteropServices.GCHandle>();
        try
        {
            foreach (var weak in seen)
                if (weak.TryGetTarget(out var view) && !window.RetentionContains(view))
                    handles.Add(System.Runtime.InteropServices.GCHandle.Alloc(view,
                        System.Runtime.InteropServices.GCHandleType.Weak));
            return handles;
        }
        catch
        {
            foreach (var handle in handles) handle.Free();
            throw;
        }
    }

    private static int CountEvicted(MainWindow window, List<WeakReference<EstimateView>> seen) =>
        seen.Count(w => !w.TryGetTarget(out var target) || !window.RetentionContains(target));

    private static int CountEvictedAlive(MainWindow window, List<WeakReference<EstimateView>> seen) =>
        seen.Count(w => w.TryGetTarget(out var target) && !window.RetentionContains(target));
}
