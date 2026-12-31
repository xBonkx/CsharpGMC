namespace GmcSmeta.Core.Domain;

/// <summary>UI-thread-owned deletion ledger. One active SQL request at a time.
/// The queue itself never writes, guesses a receipt, or retries a failed request.</summary>
public sealed class EstimateDeleteQueue
{
    private readonly Queue<long[]> _waiting = new();
    private readonly HashSet<long> _accepted = new();
    private readonly HashSet<long> _confirmed = new();
    private long[]? _active;
    public bool Stopped { get; private set; }
    public int WaitingCount => _waiting.Count;
    public IReadOnlyCollection<long> PreviewIds => _accepted.ToArray();

    public bool TryEnqueue(IReadOnlyCollection<long> ids)
    {
        if (Stopped || ids.Count == 0 || ids.Count > 10_000) return false;
        long[] batch;
        // The live selection creates a detached long[] before confirmation.
        // Validate and copy it without mutating the ledger until every ID passes.
        if (ids is long[] source)
        {
            var remaining = 10_000 - _accepted.Count;
            if (remaining == 0) return false;
            int count = 0;
            if (source.Length <= 32)
            {
                // Bound the short linear scan: repeated Del presses need no hash
                // table or temporary heap array before the final owned batch.
                Span<long> unique = stackalloc long[source.Length];
                foreach (var id in source)
                {
                    if (id <= 0 || id > int.MaxValue || _accepted.Contains(id)) return false;
                    if (unique[..count].Contains(id)) continue;
                    if (count == remaining) return false;
                    unique[count++] = id;
                }
                batch = unique[..count].ToArray();
            }
            else
            {
                // Retain first-occurrence order independently of HashSet order.
                var capacity = Math.Min(source.Length, remaining);
                var seen = new HashSet<long>(capacity);
                batch = new long[capacity];
                foreach (var id in source)
                {
                    if (id <= 0 || id > int.MaxValue) return false;
                    if (!seen.Add(id)) continue;
                    if (_accepted.Contains(id) || count == capacity) return false;
                    batch[count++] = id;
                }
                if (count != batch.Length) Array.Resize(ref batch, count);
            }
        }
        else
        {
            // Preserve the original enumeration semantics for other collections.
            if (ids.Any(id => id <= 0 || id > int.MaxValue)) return false;
            batch = ids.Distinct().ToArray();
            if (batch.Any(_accepted.Contains) || _accepted.Count + batch.Length > 10_000) return false;
        }
        _accepted.UnionWith(batch);
        _waiting.Enqueue(batch);
        return true;
    }

    public long[]? TakeNext()
    {
        if (Stopped || _active is not null || _waiting.Count == 0) return null;
        _active = _waiting.Dequeue();
        return _active.ToArray();
    }

    public void ConfirmActive()
    {
        if (Stopped || _active is null) throw new InvalidOperationException("No active deletion.");
        _confirmed.UnionWith(_active);
        _active = null;
    }

    // Only confirmed requests and (if uncertain) the one attempted request
    // remain hidden. Never hide unsent commands after a failure.
    public IReadOnlyCollection<long> Stop(bool uncertainActive)
    {
        if (Stopped) return _accepted.ToArray();
        Stopped = true;
        _accepted.Clear();
        _accepted.UnionWith(_confirmed);
        if (uncertainActive && _active is not null) _accepted.UnionWith(_active);
        _active = null;
        _waiting.Clear();
        return _accepted.ToArray();
    }
}
