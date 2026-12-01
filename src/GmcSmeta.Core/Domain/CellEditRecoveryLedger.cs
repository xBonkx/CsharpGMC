namespace GmcSmeta.Core.Domain;

/// <summary>Session-only recovery of exact user input. UI-dispatcher owned.
/// Successful writes never enter the recovery list. No SQL or retry path.</summary>
public sealed class CellEditRecoveryLedger
{
    public sealed record Attempt(long Sequence, IReadOnlyList<long> PositionIds,
        string Field, string Input, string Label);
    public sealed record Failure(Attempt Edit, bool UnknownCommit, string Error);
    private long _sequence;
    private readonly SortedDictionary<long, Failure> _failures = new();
    public int Count => _failures.Count;
    public long LatestSequence => _failures.Count == 0 ? 0 : _failures.Last().Key;

    public Attempt Begin(IReadOnlyList<long> ids, string field, string input, string label)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0 || ids.Any(id => id <= 0))
            throw new ArgumentException("Recovery requires real position IDs.", nameof(ids));
        return new(checked(++_sequence), Array.AsReadOnly(ids.ToArray()), field, input, label);
    }

    public void RecordFailure(Attempt edit, bool unknownCommit, string? error)
    {
        // Keep the initiating diagnostic even if a later exception repeats it.
        _failures.TryAdd(edit.Sequence, new(edit, unknownCommit, error ?? ""));
    }

    public Failure[] Snapshot() => _failures.Values.ToArray();

    // A report acknowledges only entries actually included in its snapshot.
    public void AcknowledgeThrough(long sequence)
    {
        foreach (var key in _failures.Keys.TakeWhile(key => key <= sequence).ToArray())
            _failures.Remove(key);
    }
}
