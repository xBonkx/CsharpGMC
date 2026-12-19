namespace GmcSmeta.Core.Domain;

/// <summary>Session-only recovery of exact user input. UI-dispatcher owned.
/// Successful writes never enter the recovery list. No SQL or retry path.</summary>
public sealed class CellEditRecoveryLedger
{
    public sealed record Attempt(long Sequence, IReadOnlyList<long> PositionIds,
        string Field, string Input, string Label)
    {
        public bool IsDraft { get; init; }
        public int? ContractId { get; init; }
    }
    public sealed record Failure(Attempt Edit, bool UnknownCommit, string Error);
    private long _sequence;
    private readonly SortedDictionary<long, Failure> _failures = new();
    public int Count => _failures.Count;
    // Arrival order can differ from edit order. Only a genuinely new failure changes a shown report.
    public long ReportVersion { get; private set; }

    public Attempt Begin(IReadOnlyList<long> ids, string field, string input, string label)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0 || ids.Any(id => id <= 0))
            throw new ArgumentException("Recovery requires real position IDs.", nameof(ids));
        return new(checked(++_sequence), Array.AsReadOnly(ids.ToArray()), field, input, label);
    }

    public Attempt BeginContract(int contractId, string field, string input, string label)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return new(checked(++_sequence), Array.Empty<long>(), field, input, label) { ContractId = contractId };
    }

    // Draft IDs are report-only and must never be treated as SQL targets.
    public Attempt BeginDraft(int draftId, string field, string input, string label)
    {
        if (draftId >= 0) throw new ArgumentException("Expected a negative local draft ID.", nameof(draftId));
        return new(checked(++_sequence), Array.AsReadOnly(new long[] { draftId }), field, input, label)
            { IsDraft = true };
    }

    public static Attempt ResolveDraft(Attempt edit, int serverId)
    {
        if (!edit.IsDraft || serverId <= 0) throw new ArgumentException("Expected a draft and confirmed server ID.");
        return edit with { PositionIds = Array.AsReadOnly(new long[] { serverId }), IsDraft = false };
    }

    public void RecordFailure(Attempt edit, bool unknownCommit, string? error)
    {
        // Keep the initiating diagnostic even if a later exception repeats it.
        if (_failures.TryAdd(edit.Sequence, new(edit, unknownCommit, error ?? "")))
            ReportVersion++;
    }

    public Failure[] Snapshot() => _failures.Values.ToArray();

    // A report acknowledges only entries actually included in its snapshot.
    public void Acknowledge(IReadOnlyList<Failure> shown)
    {
        foreach (var entry in shown)
            if (_failures.TryGetValue(entry.Edit.Sequence, out var current) && ReferenceEquals(current, entry))
                _failures.Remove(entry.Edit.Sequence);
    }
}
