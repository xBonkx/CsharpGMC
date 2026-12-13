namespace GmcSmeta.Core.Db;

/// <summary>Reserve local write order at the user action, not after worker
/// debounce. A discarded ticket cannot open the next slot before its
/// predecessor has finished. SQL revision checks remain the cross-client fence.</summary>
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
        private int _claimed;
        private int _released;
        private int _scopedAdmission;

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
        internal bool TryAdmitScoped() => Interlocked.CompareExchange(ref _scopedAdmission, 1, 0) == 0;
        internal bool HasScopedAdmission => Volatile.Read(ref _scopedAdmission) != 0;
        internal bool AvailableForScopedDispatch => Volatile.Read(ref _claimed) == 0 && Volatile.Read(ref _released) == 0;
        internal Task Completion => _done.Task;
        internal bool ImmediatelyFollows(Ticket previous) => ReferenceEquals(_predecessor, previous.Completion);

        public Task WaitAsync()
        {
            if (Volatile.Read(ref _released) != 0 || Interlocked.Exchange(ref _claimed, 1) != 0)
                throw new InvalidOperationException("Write reservation is already used or discarded.");
            return _predecessor;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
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
