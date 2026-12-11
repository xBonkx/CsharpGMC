using System.Diagnostics;
using GmcSmeta.Core;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Opt-in timing only: never adds SQL or releases a guard. Declare before the
/// transaction so Dispose writes diagnostics only after rollback/commit and
/// transaction disposal. Wait includes the SQL command round trip, not just
/// engine lock wait; hold is the interval from its return to commit ACK or
/// disposal, not an exact server-side lock duration.
/// </summary>
internal sealed class SqlRevisionTrace : IDisposable
{
    private readonly string _phase;
    private long? _requested, _returned, _committed;
    private long _checkpointTicks, _checkpointAllocated;
    private List<(string Phase, long Microseconds, long Allocated)>? _checkpoints;

    private SqlRevisionTrace(string phase) => _phase = phase;

    internal static SqlRevisionTrace? Begin(string phase) =>
        StartupTrace.Enabled ? new SqlRevisionTrace(phase) : null;

    internal void LockRequested() => _requested = Stopwatch.GetTimestamp();
    internal void LockReturned()
    {
        _returned = _checkpointTicks = Stopwatch.GetTimestamp();
        _checkpointAllocated = GC.GetAllocatedBytesForCurrentThread();
    }

    // Called only on the synchronous writer thread, with fixed phase names.
    // Capture counters in memory; no file/SQL/process sampling under meta.rev.
    internal void Checkpoint(string phase)
    {
        if (!_returned.HasValue) return;
        var ticks = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        (_checkpoints ??= new(6)).Add((phase, Microseconds(_checkpointTicks, ticks),
            allocated - _checkpointAllocated));
        _checkpointTicks = ticks;
        _checkpointAllocated = allocated;
    }
    internal void CommitConfirmed() => _committed = Stopwatch.GetTimestamp();

    private static long Microseconds(long from, long to) =>
        (long)(Stopwatch.GetElapsedTime(from, to).TotalMilliseconds * 1000);

    public void Dispose()
    {
        if (_requested is not long requested) return;
        var end = _committed ?? Stopwatch.GetTimestamp();
        var wait = Microseconds(requested, _returned ?? end);
        var hold = _returned is long returned ? Microseconds(returned, end) : -1;
        StartupTrace.Sample(_phase + (_committed.HasValue
            ? "_revision_us_committed" : "_revision_us_unconfirmed"), wait, hold);
        if (_checkpoints is null) return;
        var outcome = _committed.HasValue ? "_committed" : "_unconfirmed";
        foreach (var checkpoint in _checkpoints)
            StartupTrace.Sample(_phase + "_revision_step_" + checkpoint.Phase + outcome,
                checkpoint.Microseconds, checkpoint.Allocated);
    }
}
