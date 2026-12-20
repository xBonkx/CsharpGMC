using System.Windows.Threading;

namespace GmcSmeta.App;

// One pending authoritative readback. The ordinary path only yields to the UI
// dispatcher; the timer is a watchdog for an actual blocker or a refused read.
internal sealed class EstimateRefreshScheduler
{
    private readonly Dispatcher _dispatcher;
    private readonly Action _refresh;
    private readonly DispatcherTimer _retry;
    private DispatcherOperation? _dispatch;
    private bool _wakeOnProgress;

    internal EstimateRefreshScheduler(Dispatcher dispatcher, Action refresh)
    {
        _dispatcher = dispatcher;
        _refresh = refresh;
        _retry = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _retry.Tick += (_, _) =>
        {
            _retry.Stop();
            _refresh();
        };
    }

    internal bool IsEnabled => _dispatch is not null || _retry.IsEnabled;

    internal void Start()
    {
        if (_dispatch is not null) return;
        _retry.Stop();
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        _dispatch = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _dispatch = null;
            _refresh();
        }));
    }

    internal void Defer(bool wakeOnProgress = true)
    {
        if (_dispatch is not null || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (!_retry.IsEnabled || _wakeOnProgress != wakeOnProgress)
        {
            // Probing a UI blocker costs no SQL; refused publications may
            // retry the full read, so throttle that distinct case more.
            _retry.Interval = wakeOnProgress ? TimeSpan.FromMilliseconds(125) : TimeSpan.FromSeconds(1);
            _wakeOnProgress = wakeOnProgress;
            _retry.Start();
        }
    }

    internal void Wake()
    {
        // A failed/stale read must not wake its own retry from its finally.
        if (_retry.IsEnabled && _wakeOnProgress) Start();
    }

    internal void Stop()
    {
        _retry.Stop();
        var operation = _dispatch;
        _dispatch = null;
        operation?.Abort();
    }
}
