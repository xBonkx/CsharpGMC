using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>One UI typing policy per search field. Never use for SQL writes or mandatory readback.</summary>
internal sealed class GridSearchDebounce
{
    private readonly DispatcherTimer _timer;
    private readonly Action _apply;
    private readonly Func<bool>? _active;
    private readonly Func<bool>? _blocked;

    private GridSearchDebounce(Action apply, Func<bool>? active, Func<bool>? blocked, int delayMs)
    {
        _apply = apply;
        _active = active;
        _blocked = blocked;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(delayMs)
        };
        _timer.Tick += (_, _) => TryApply();
    }

    internal static GridSearchDebounce Create(Action apply, Func<bool>? active = null,
        Func<bool>? blocked = null, int delayMs = 150) =>
        new(apply, active, blocked, delayMs);

    // Some adapters coalesce a filter refresh after RowEditEnding or an I/O
    // list read, even for an empty query. Never run these inline with the edit.
    internal void Restart()
    {
        Stop();
        if (_active?.Invoke() != false) Start();
    }

    // Commands that act on filtered rows must not use a pending, older view.
    // Respect the same active/blocked guards as the scheduled callback.
    internal void FlushPending()
    {
        if (IsEnabled) TryApply();
    }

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
        // A late clear command must not erase the old tab's search.
        if (search is not { IsLoaded: true, IsVisible: true, IsEnabled: true, IsReadOnly: false })
            return;
        var focusedBefore = Keyboard.FocusedElement;
        search.Clear();
        // Clear raises TextChanged inline. Respect a focus handoff or a removed field.
        var focusedAfter = Keyboard.FocusedElement;
        if (search is { IsLoaded: true, IsVisible: true, IsEnabled: true } &&
            (focusedAfter is null || ReferenceEquals(focusedAfter, focusedBefore)))
            search.Focus();
    }
}
