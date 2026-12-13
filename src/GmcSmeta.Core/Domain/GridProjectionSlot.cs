namespace GmcSmeta.Core.Domain;

/// <summary>Coalesce requests for the same latest-state projection on its owning
/// UI thread. No timers, no worker, no SQL; separate instances never share state.</summary>
public sealed class GridProjectionSlot
{
    private object? _ticket;
    public bool IsPending => _ticket is not null;

    // post must enqueue on the owning thread, not invoke the action concurrently.
    // The callback reads the latest accepted state when it actually executes.
    public void Schedule(Action<Action> post, Action publish)
    {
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
