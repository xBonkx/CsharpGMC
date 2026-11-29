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
        if (Stopped || ids.Count == 0 || ids.Count > 10_000 ||
            ids.Any(id => id <= 0 || id > int.MaxValue)) return false;
        var batch = ids.Distinct().ToArray();
        if (batch.Any(_accepted.Contains) || _accepted.Count + batch.Length > 10_000) return false;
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
