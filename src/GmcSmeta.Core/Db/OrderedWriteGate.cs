namespace GmcSmeta.Core.Db;

/// <summary>Reserve local write order at the user action, not after worker
/// debounce. A discarded ticket cannot open the next slot before its
/// predecessor has finished. This gate orders only local writes; cross-client
/// protection belongs to the SQL writer: scoped locks and expected-value checks
/// for scoped writes, revision checks for legacy writes.</summary>
public sealed class OrderedWriteGate
{
    private readonly object _sync = new();
    private Task _tail = Task.CompletedTask;
    private readonly object _identity = new();
    private long _sequence;

    public Ticket Reserve()
    {
        lock (_sync)
        {
            var ticket = new Ticket(_tail, _identity, checked(++_sequence));
            _tail = ticket.Completion;
            return ticket;
        }
    }

    public sealed class Ticket : IDisposable
    {
        private readonly Task _predecessor;
        private readonly TaskCompletionSource<bool> _done =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private const int Admitted = 1, Claimed = 2, Released = 4;
        private int _state;

        internal Ticket(Task predecessor, object gateIdentity, long sequence)
        {
            _predecessor = predecessor;
            GateIdentity = gateIdentity;
            Sequence = sequence;
        }
        internal object GateIdentity { get; }
        internal long Sequence { get; }
        // Transfer once, independently of physical WaitAsync. A duplicate
        // submitter must never dispose a ticket already owned by a consumer.
        internal bool TryAdmitQueue() => Interlocked.CompareExchange(ref _state, Admitted, 0) == 0;
        internal bool HasQueueAdmission => (Volatile.Read(ref _state) & Admitted) != 0;

        // Wrong-protocol rejection may release only a still-unused ticket.
        // Claim and discard compete on the same state, not a check-then-act pair.
        internal void DiscardIfUnused()
        {
            if (Interlocked.CompareExchange(ref _state, Released, 0) == 0)
                CompleteRelease();
        }
        internal Task Completion => _done.Task;
        internal bool ImmediatelyFollows(Ticket previous) => ReferenceEquals(_predecessor, previous.Completion);

        public Task WaitAsync() => Claim(0);

        // Only the queue's physical writer uses this entry after transfer.
        public Task WaitQueuedAsync() => Claim(Admitted);

        private Task Claim(int expected)
        {
            if (Interlocked.CompareExchange(ref _state, expected | Claimed, expected) != expected)
                throw new InvalidOperationException("Write reservation is already used, transferred or discarded.");
            return _predecessor;
        }

        public void Dispose()
        {
            if ((Interlocked.Or(ref _state, Released) & Released) != 0) return;
            CompleteRelease();
        }

        private void CompleteRelease()
        {
            if (_predecessor.IsCompletedSuccessfully) _done.TrySetResult(true);
            else _ = CompleteAfterPredecessorAsync();
        }

        private async Task CompleteAfterPredecessorAsync()
        {
            await _predecessor.ConfigureAwait(false);
            _done.TrySetResult(true);
        }
    }
}
