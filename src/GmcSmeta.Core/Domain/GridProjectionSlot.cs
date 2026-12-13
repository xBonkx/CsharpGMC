namespace GmcSmeta.Core.Domain;

/// <summary>Coalesce requests for the same latest-state projection on its owning
/// UI thread. No timers, no worker, no SQL; separate instances never share state.</summary>
public sealed class GridProjectionSlot
{
    private object? _ticket;
    private long _requestVersion;
    public bool IsPending => _ticket is not null;

    // An immediate full publication may satisfy an already posted update.
    // Retire that ticket only after success, and only if no newer request
    // arrived (including one coalesced during WPF change notifications).
    // If publication throws, preserve the original queued retry opportunity.
    // Like Schedule, this is strictly owner-thread work, never a SQL gate.
    public void PublishNow(Action publish)
    {
        var ticket = _ticket;
        var version = _requestVersion;
        publish();
        if (ticket is not null && ReferenceEquals(_ticket, ticket) && version == _requestVersion)
            _ticket = null;
    }

    // post must enqueue on the owning thread, not invoke the action concurrently.
    // The callback reads the latest accepted state when it actually executes.
    public void Schedule(Action<Action> post, Action publish)
    {
        unchecked { ++_requestVersion; }
        if (IsPending) return;
        var ticket = new object();
        _ticket = ticket;
        try
        {
            post(() =>
            {
                if (!ReferenceEquals(_ticket, ticket)) return;
                _ticket = null; // A publication may schedule another update.
                publish();
            });
        }
        catch
        {
            if (ReferenceEquals(_ticket, ticket)) _ticket = null;
            throw;
        }
    }
}
