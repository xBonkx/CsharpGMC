namespace GmcSmeta.Core.Domain;

/// <summary>
/// Latest-request ownership for cancellable display work (search, financial preview or tab reads). Begin, Cancel, IsCurrent and
/// Dispose belong to the same UI dispatcher; workers use only the captured token.
/// Not a write queue: never use this to cancel SQL mutations or mandatory readback.
/// </summary>
public sealed class GridSearchRequestSlot
{
    private Request? _current;

    // Dispatcher-owned state: cancellation invalidates it before callbacks,
    // and only the owning request can release it on completion.
    public bool IsPending => _current is not null;

    public Request Begin()
    {
        Cancel();
        return _current = new Request(this);
    }

    public void Cancel()
    {
        var previous = _current;
        _current = null; // invalidate before invoking cancellation callbacks
        previous?.Cancel();
    }

    public sealed class Request : IDisposable
    {
        private readonly GridSearchRequestSlot _owner;
        private readonly CancellationTokenSource _source = new();
        private bool _disposed;

        internal Request(GridSearchRequestSlot owner)
        {
            _owner = owner;
            Token = _source.Token;
        }

        public CancellationToken Token { get; }

        public bool IsCurrent =>
            ReferenceEquals(_owner._current, this) && !Token.IsCancellationRequested;

        internal void Cancel() => _source.Cancel();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (ReferenceEquals(_owner._current, this))
                _owner._current = null;
            // Each worker disposes its own source only after the await completes.
            _source.Dispose();
        }
    }
}
