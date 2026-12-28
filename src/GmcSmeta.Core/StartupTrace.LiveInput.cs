using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;

namespace GmcSmeta.Core;

public static partial class StartupTrace
{
    // Set only by the dedicated isolated test launcher. Regular startup tracing
    // remains independent; never enable its synchronous disk/GC/SQL probes here.
    private static readonly string? LiveDir = Environment.GetEnvironmentVariable("GMC_SMETA_TEST_DIAGNOSTICS_DIR");
    private static readonly string? LiveSha = Environment.GetEnvironmentVariable("GMC_SMETA_TEST_DIAGNOSTICS_SHA");
    internal static bool LiveInputEnabled { get; } = !string.IsNullOrWhiteSpace(LiveDir) &&
        Path.IsPathFullyQualified(LiveDir) && LiveSha is { Length: 40 } &&
        LiveSha.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static readonly Lazy<LiveWriter> Live = new(() => new(LiveDir!, LiveSha!));
    internal static long LiveSequence => LiveInputEnabled ? Operation.Value : 0;
    internal static long NewLiveSequence() => LiveInputEnabled ? Interlocked.Increment(ref _operationSequence) : 0;
    internal static IDisposable? BindLiveOperation(long sequence) => LiveInputEnabled ? new OperationScope(sequence) : null;
    internal static IDisposable? LiveOperation() => LiveInputEnabled && Operation.Value == 0 ? new OperationScope() : null;

    internal static void LiveMark(string phase, long? sequence = null, double duration = 0)
    {
        if (!LiveInputEnabled || !SafeLivePhase(phase) || !double.IsFinite(duration) || duration < 0) return;
        // A diagnostic failure, saturation or disabled mode cannot block input.
        try { Live.Value.Add(phase, sequence ?? Operation.Value, duration); }
        catch (Exception) { }
    }

    internal static IDisposable? LiveMeasure(string phase) =>
        LiveInputEnabled && SafeLivePhase(phase) ? new LiveTiming(phase, Operation.Value) : null;

    private sealed class LiveTiming(string phase, long sequence) : IDisposable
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
            LiveMark(phase, sequence, elapsed);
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
        private long sequence, dropped;
        private int failed;

        internal LiveWriter(string directory, string commit)
        {
            dir = directory;
            sha = commit;
            worker = Task.Run(DrainAsync);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                queue.Writer.TryComplete();
                // Best-effort bounded final flush only on process exit.
                try { worker.Wait(250); } catch (Exception) { }
            };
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
