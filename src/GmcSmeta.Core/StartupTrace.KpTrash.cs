namespace GmcSmeta.Core;

public static partial class StartupTrace
{
    // These native capture helpers are entirely synchronous on the current
    // SQL thread. The scoped marker has no authority over SQL or admission.
    // Disabled diagnostics are the normal runtime path: no scope allocation.
    [ThreadStatic] private static byte _ordinaryKpTrashDetail;

    internal static IDisposable? TraceOrdinaryKpTrashDetails(bool ordinary, bool forWrite) =>
        ordinary && LiveInputEnabled ? new OrdinaryKpTrashDetailScope(forWrite) : null;

    // Call sites pass only fixed program phase literals, never DB values, IDs
    // or exception text. The existing live writer owns timing and buffering.
    internal static IDisposable? MeasureOrdinaryKpTrashDetail(string phase) =>
        _ordinaryKpTrashDetail == 0 ? null : LiveMeasure("live_ui_kp_trash_" +
            (_ordinaryKpTrashDetail == 1 ? "capture_" : "write_") + phase);

    private sealed class OrdinaryKpTrashDetailScope : IDisposable
    {
        private readonly byte previous = _ordinaryKpTrashDetail;
        private bool disposed;
        internal OrdinaryKpTrashDetailScope(bool forWrite) => _ordinaryKpTrashDetail = forWrite ? (byte)2 : (byte)1;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            _ordinaryKpTrashDetail = previous;
        }
    }
}
