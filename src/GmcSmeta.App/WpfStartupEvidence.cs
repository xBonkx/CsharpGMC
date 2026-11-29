using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>Opt-in startup or explicitly scoped document-open evidence. Provider Execute attempts, not SQL round trips.
/// No command text, connection data, user data or SQL operations are collected.</summary>
internal sealed class WpfStartupEvidence : IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static WpfStartupEvidence? _current;
    private readonly object _gate = new();
    private readonly List<IDisposable> _listeners = new();
    private readonly string _path;
    private readonly string _runId;
    private readonly string _cache;
    private IDisposable? _all;
    private long _commands;
    private int _invalid;
    private bool _disposed;

    private WpfStartupEvidence(string path, string runId, string cache)
    {
        _path = path;
        _runId = runId;
        _cache = cache;
    }

    internal static IDisposable? Begin()
    {
        if (!StartupTrace.Enabled) return null;
        var runId = Environment.GetEnvironmentVariable("GMC_SMETA_PERF_RUN_ID");
        var cache = Environment.GetEnvironmentVariable("GMC_SMETA_PERF_CACHE");
        var directory = Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR");
        if (runId is null || !Regex.IsMatch(runId, @"\A[A-Za-z0-9_.-]{1,80}\z") ||
            cache is not ("cold" or "warm") || string.IsNullOrWhiteSpace(directory))
            return null;

        var evidence = Create(directory, runId, cache, "startup");
        _current = evidence;
        return evidence;
    }

    // Separate instance: the document measurement never replaces the startup scope.
    internal static WpfStartupEvidence BeginDocument(string directory, string runId, string cache)
    {
        if (!Regex.IsMatch(runId, @"\A[A-Za-z0-9_.-]{1,80}\z") ||
            cache is not ("cold" or "warm") || string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Invalid document evidence labels.");
        return Create(directory, runId, cache, "document")
            ?? throw new InvalidOperationException("Could not start document evidence.");
    }

    internal void DocumentCheckpoint(string phase)
    {
        if (phase is not ("first_render" or "editable_ready_render"))
            throw new ArgumentException("Unknown document checkpoint.");
        Capture(phase);
    }

    private static WpfStartupEvidence? Create(string directory, string runId, string cache, string scope)
    {
        WpfStartupEvidence? evidence = null;
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"wpf-{scope}-{Environment.ProcessId}-{Guid.NewGuid():N}.csv");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream))
                writer.WriteLine("RunId,Cache,ProcessId,Phase,MonotonicTicks,Frequency,ProcessCpuMs,PrivateBytes,WorkingSetBytes,ManagedBytes,SqlCommandAttempts");
            evidence = new WpfStartupEvidence(path, runId, cache);
            evidence._all = DiagnosticListener.AllListeners.Subscribe(evidence);
            evidence.Capture("entry");
            return evidence;
        }
        catch (Exception ex) when (IsDiagnosticFailure(ex))
        {
            evidence?.Dispose();
            return null;
        }
    }

    internal static void Checkpoint(string phase)
    {
        var current = _current;
        if (current is null) return;
        try { current.Capture(phase); }
        catch (Exception ex) when (IsDiagnosticFailure(ex))
        {
            Interlocked.Exchange(ref current._invalid, 1);
            current.Dispose();
        }
        if (phase == "editable_ready_render") current.Dispose();
    }

    private void Capture(string phase)
    {
        using var process = Process.GetCurrentProcess();
        var ticks = Stopwatch.GetTimestamp();
        var cpu = process.TotalProcessorTime.TotalMilliseconds;
        var privateBytes = process.PrivateMemorySize64;
        var workingSet = process.WorkingSet64;
        var managed = GC.GetTotalMemory(false);
        var count = Interlocked.Read(ref _commands);
        // No observed provider events is ambiguous, not proof of zero SQL.
        var sql = count > 0 && Volatile.Read(ref _invalid) == 0
            ? count.ToString(CultureInfo.InvariantCulture) : "";
        lock (_gate)
        {
            if (_disposed) return;
            File.AppendAllText(_path, string.Create(CultureInfo.InvariantCulture,
                $"{_runId},{_cache},{Environment.ProcessId},{phase},{ticks},{Stopwatch.Frequency},{cpu:R},{privateBytes},{workingSet},{managed},{sql}\n"));
        }
    }

    public void OnNext(DiagnosticListener listener)
    {
        if (!listener.Name.Contains("SqlClient", StringComparison.Ordinal)) return;
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                _listeners.Add(listener.Subscribe(this,
                    name => name.EndsWith(".WriteCommandBefore", StringComparison.Ordinal)));
            }
            catch (Exception ex) when (IsDiagnosticFailure(ex))
            {
                Interlocked.Exchange(ref _invalid, 1);
            }
        }
    }

    public void OnNext(KeyValuePair<string, object?> evt)
    {
        if (evt.Key.EndsWith(".WriteCommandBefore", StringComparison.Ordinal))
            Interlocked.Increment(ref _commands);
    }

    public void OnCompleted() { }
    public void OnError(Exception error) => Interlocked.Exchange(ref _invalid, 1);

    public void Dispose()
    {
        IDisposable[] subscriptions;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            subscriptions = _listeners.ToArray();
            _listeners.Clear();
        }
        if (ReferenceEquals(_current, this)) _current = null;
        try { _all?.Dispose(); }
        catch (Exception ex) when (IsDiagnosticFailure(ex)) { }
        foreach (var subscription in subscriptions)
        {
            try { subscription.Dispose(); }
            catch (Exception ex) when (IsDiagnosticFailure(ex)) { }
        }
    }

    private static bool IsDiagnosticFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or InvalidOperationException or
        System.ComponentModel.Win32Exception or System.Security.SecurityException;
}
