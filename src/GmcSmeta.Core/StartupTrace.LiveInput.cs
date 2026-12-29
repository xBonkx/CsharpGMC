using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace GmcSmeta.Core;

public static partial class StartupTrace
{
    // The test launcher remains supported. The ordinary application's explicit
    // local opt-in can also start/stop this same asynchronous writer at runtime.
    // Regular startup tracing remains independent (no synchronous probes here).
    private static LiveWriter? _live = CreateEnvironmentWriter();

    private static bool ValidLiveTarget(string? directory, string? commit) =>
        !string.IsNullOrWhiteSpace(directory) && Path.IsPathFullyQualified(directory) &&
        commit is { Length: 40 } && commit.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static LiveWriter? CreateEnvironmentWriter()
    {
        var directory = Environment.GetEnvironmentVariable("GMC_SMETA_TEST_DIAGNOSTICS_DIR");
        var commit = Environment.GetEnvironmentVariable("GMC_SMETA_TEST_DIAGNOSTICS_SHA");
        return ValidLiveTarget(directory, commit) ? new LiveWriter(directory!, commit!) : null;
    }

    internal static bool LiveInputEnabled => Volatile.Read(ref _live) is { Failed: false };
    internal static string? LiveInputDirectory => Volatile.Read(ref _live)?.DirectoryPath;
    internal static bool LiveInputFailed => Volatile.Read(ref _live) is { Failed: true };

    internal static bool EnableLiveInput(string directory, string commit, bool retainRecentFiles = false)
    {
        if (!ValidLiveTarget(directory, commit)) return false;
        if (Volatile.Read(ref _live) is { Failed: false } existing &&
            existing.Matches(directory, commit)) return true;
        var writer = new LiveWriter(directory, commit, retainRecentFiles);
        Interlocked.Exchange(ref _live, writer)?.Stop();
        return true;
    }

    // Completing the channel drains pending records on the background worker.
    // No disk or wait on the UI/input thread.
    internal static Task DisableLiveInput()
    {
        var writer = Interlocked.Exchange(ref _live, null);
        if (writer is null) return Task.CompletedTask;
        writer.Stop();
        return writer.Completion;
    }
    internal static long LiveSequence => LiveInputEnabled ? Operation.Value : 0;
    internal static long NewLiveSequence() => LiveInputEnabled ? Interlocked.Increment(ref _operationSequence) : 0;
    internal static IDisposable? BindLiveOperation(long sequence) => LiveInputEnabled ? new OperationScope(sequence) : null;
    internal static IDisposable? LiveOperation() => LiveInputEnabled && Operation.Value == 0 ? new OperationScope() : null;

    internal static void LiveMark(string phase, long? sequence = null, double duration = 0)
    {
        var writer = Volatile.Read(ref _live);
        if (writer is null || writer.Failed || !SafeLivePhase(phase) || !double.IsFinite(duration) || duration < 0) return;
        // A diagnostic failure, saturation or disabled mode cannot block input.
        try { writer.Add(phase, sequence ?? Operation.Value, duration); }
        catch (Exception) { }
    }

    internal static IDisposable? LiveMeasure(string phase) =>
        Volatile.Read(ref _live) is { Failed: false } writer && SafeLivePhase(phase)
            ? new LiveTiming(writer, phase, Operation.Value) : null;

    private sealed class LiveTiming(LiveWriter writer, string phase, long sequence) : IDisposable
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private bool done;
        public void Dispose()
        {
            if (done) return;
            done = true;
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            // High-frequency unchanged layout callbacks would obscure actual input.
            if (phase.EndsWith("_kp_viewport_layout_updated", StringComparison.Ordinal) && elapsed < .2) return;
            // A timer from a previous opt-in session must not enter the new log.
            if (ReferenceEquals(Volatile.Read(ref _live), writer))
                try { writer.Add(phase, sequence, elapsed); } catch (Exception) { }
        }
    }

    // These are program phase names, not arbitrary event payloads. Existing
    // opening timings listed here are fixed literals, never names or SQL values.
    private static bool IsLiveOpeningPhase(string p) =>
        p.StartsWith("estimate_sql_", StringComparison.Ordinal) ||
        p.StartsWith("estimate_open_", StringComparison.Ordinal) ||
        p.StartsWith("estimate_initial_", StringComparison.Ordinal) ||
        p.StartsWith("estimate_lazy_", StringComparison.Ordinal) ||
        p.StartsWith("embedded_materials_", StringComparison.Ordinal) ||
        p.StartsWith("embedded_summary_", StringComparison.Ordinal) ||
        p.StartsWith("embedded_totals_", StringComparison.Ordinal) ||
        p.StartsWith("financial_root_", StringComparison.Ordinal) ||
        p.StartsWith("p0_native_", StringComparison.Ordinal);

    private static bool SafeLivePhase(string p) => p.Length is > 0 and <= 180 &&
        p.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') &&
        (p.StartsWith("ui_input_EstimateGrid_", StringComparison.Ordinal) ||
         p.StartsWith("ui_input_MaterialsGrid_", StringComparison.Ordinal) ||
         p.StartsWith("ui_input_SummaryGrid_", StringComparison.Ordinal) ||
         p.StartsWith("ui_input_TotalsGrid_", StringComparison.Ordinal) ||
         p.StartsWith("ui_input_ActGrid_", StringComparison.Ordinal) ||
         p.StartsWith("p0_readback_", StringComparison.Ordinal) ||
         p.StartsWith("s01_queue_", StringComparison.Ordinal) ||
         p.StartsWith("s01_sql_", StringComparison.Ordinal) ||
         p.StartsWith("live_ui_", StringComparison.Ordinal));

    private readonly record struct LiveEvent(long N, DateTime Utc, long Ticks, long Op, string Phase, double Duration);

    // No disk access, process probes, blocking waits or user data on producers.
    // Per-session rotation preserves the latest ~65k records and exposes loss.
    private sealed class LiveWriter
    {
        private const int RowsPerFile = 16384, Files = 4;
        private readonly Channel<LiveEvent> queue = Channel.CreateBounded<LiveEvent>(new BoundedChannelOptions(8192)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        private readonly string dir, sha, session = Guid.NewGuid().ToString("N");
        private readonly Task worker;
        private readonly EventHandler onExit;
        private readonly bool retainRecentFiles;
        private long sequence, dropped;
        private int failed, stopped;

        internal LiveWriter(string directory, string commit, bool retainRecentFiles = false)
        {
            dir = directory;
            sha = commit;
            this.retainRecentFiles = retainRecentFiles;
            worker = Task.Run(DrainAsync);
            onExit = (_, _) =>
            {
                Stop();
                // Best-effort bounded final flush only on process exit.
                try { worker.Wait(250); } catch (Exception) { }
            };
            AppDomain.CurrentDomain.ProcessExit += onExit;
        }

        internal bool Failed => Volatile.Read(ref failed) != 0;
        internal string DirectoryPath => dir;
        internal Task Completion => worker;
        internal bool Matches(string directory, string commit) =>
            string.Equals(dir, directory, StringComparison.OrdinalIgnoreCase) && sha == commit;
        internal void Stop()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            queue.Writer.TryComplete();
            _ = worker.ContinueWith(_ => AppDomain.CurrentDomain.ProcessExit -= onExit,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        // Built-in recording keeps at most 60 older generated trace files plus
        // four current parts. Never prune the external test harness directory.
        private void TrimOlderFiles()
        {
            if (!retainRecentFiles) return;
            try
            {
                var files = new DirectoryInfo(dir).EnumerateFiles("input-performance-*.csv")
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        IsGeneratedPart(f.Name) && !f.Name.Contains(session, StringComparison.Ordinal))
                    .OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Name).Skip(60);
                foreach (var file in files)
                    try { file.Delete(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static bool IsGeneratedPart(string name)
        {
            const string prefix = "input-performance-";
            return name.Length == prefix.Length + 38 && name.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _) &&
                name[prefix.Length + 32] == '-' && name[prefix.Length + 33] is >= '0' and <= '3' &&
                name.EndsWith(".csv", StringComparison.Ordinal);
        }

        internal void Add(string phase, long op, double duration)
        {
            if (Volatile.Read(ref failed) != 0) return;
            if (!queue.Writer.TryWrite(new(Interlocked.Increment(ref sequence), DateTime.UtcNow,
                Stopwatch.GetTimestamp(), op, phase, duration))) Interlocked.Increment(ref dropped);
        }

        private async Task DrainAsync()
        {
            StreamWriter? writer = null;
            int part = -1, count = RowsPerFile;
            try
            {
                Directory.CreateDirectory(dir);
                TrimOlderFiles();
                while (await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (queue.Reader.TryRead(out var e))
                    {
                        if (count >= RowsPerFile)
                        {
                            writer?.Dispose();
                            part = (part + 1) % Files;
                            writer = new StreamWriter(Path.Combine(dir, $"input-performance-{session}-{part}.csv"), false);
                            writer.WriteLine("Utc,Session,SourceCommit,Sequence,Operation,Phase,MonotonicTicks,Frequency,DurationMs,DroppedBefore");
                            count = 0;
                        }
                        var loss = Interlocked.Exchange(ref dropped, 0);
                        writer!.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"{e.Utc:O},{session},{sha},{e.N},{e.Op},{e.Phase},{e.Ticks},{Stopwatch.Frequency},{e.Duration:F3},{loss}"));
                        if (++count % 128 == 0) writer.Flush();
                    }
                    writer?.Flush();
                }
            }
            catch (Exception)
            {
                Interlocked.Exchange(ref failed, 1);
                queue.Writer.TryComplete();
            }
            finally { try { writer?.Dispose(); } catch (Exception) { } }
        }
    }
}
