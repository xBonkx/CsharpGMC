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

    private SqlRevisionTrace(string phase) => _phase = phase;

    internal static SqlRevisionTrace? Begin(string phase) =>
        StartupTrace.Enabled ? new SqlRevisionTrace(phase) : null;

    internal void LockRequested() => _requested = Stopwatch.GetTimestamp();
    internal void LockReturned() => _returned = Stopwatch.GetTimestamp();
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
    }
}
