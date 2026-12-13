using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>UI typing debounce only. Never use for SQL writes or mandatory readback.</summary>
internal static class GridSearchDebounce
{
    internal static DispatcherTimer Create(Action apply, Func<bool>? active = null, Func<bool>? blocked = null)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        timer.Tick += (_, _) =>
        {
            if (active?.Invoke() == false) { timer.Stop(); return; }
            if (blocked?.Invoke() == true) return;
            timer.Stop();
            apply();
        };
        return timer;
    }

    internal static void Schedule(DispatcherTimer timer, string? query, Action apply, Func<bool> blocked)
    {
        timer.Stop();
        if (string.IsNullOrWhiteSpace(query) && !blocked())
            apply();
        else
            timer.Start();
    }

    internal static void Restart(DispatcherTimer timer)
    {
        timer.Stop();
        timer.Start();
    }
}
