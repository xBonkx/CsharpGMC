using System.Windows.Controls;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>One UI typing policy per search field. Never use for SQL writes or mandatory readback.</summary>
internal sealed class GridSearchDebounce
{
    private readonly DispatcherTimer _timer;
    private readonly Action _apply;
    private readonly Func<bool>? _active;
    private readonly Func<bool>? _blocked;

    private GridSearchDebounce(Action apply, Func<bool>? active, Func<bool>? blocked)
    {
        _apply = apply;
        _active = active;
        _blocked = blocked;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _timer.Tick += (_, _) => TryApply();
    }

    internal static GridSearchDebounce Create(Action apply, Func<bool>? active = null, Func<bool>? blocked = null) =>
        new(apply, active, blocked);

    internal bool IsEnabled => _timer.IsEnabled;
    internal void Start() => _timer.Start();
    internal void Stop() => _timer.Stop();

    private void TryApply()
    {
        if (_active?.Invoke() == false) { Stop(); return; }
        if (_blocked?.Invoke() == true) return;
        Stop();
        _apply();
    }

    internal void Schedule(string? query)
    {
        Stop();
        if (_active?.Invoke() == false) return;
        if (string.IsNullOrWhiteSpace(query) && _blocked?.Invoke() != true)
            TryApply();
        else
            Start();
    }

    internal static void ClearAndFocus(TextBox search)
    {
        search.Clear();
        search.Focus();
    }
}
