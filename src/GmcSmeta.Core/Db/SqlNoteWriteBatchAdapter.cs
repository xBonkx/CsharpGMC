namespace GmcSmeta.Core.Db;

/// <summary>
/// One explicitly atomic, bounded group. Does not merge independent FIFO operations or split oversized groups.
/// Both single-note and multi-note writers use this implementation.
/// </summary>
public sealed class SqlNoteWriteBatchAdapter : ISqlWriteAdapter
{
    public const int MaxPositions = 32;
    public const string CommandKind = "position_notes";
    private readonly SqlNoteWriteBaseline[] originals;
    public string Kind { get; }
    private readonly bool exactHistory;
    // The adapter and intent are immutable. Reuse only a successfully checked exact
    // instance; a weak reference cannot extend the lifetime of a queued request.
    private WeakReference<SqlWriteIntent>? verifiedIntent;

    public SqlNoteWriteBatchAdapter(IEnumerable<SqlNoteWriteBaseline> originals) : this(originals, CommandKind) { }

    internal SqlNoteWriteBatchAdapter(IEnumerable<SqlNoteWriteBaseline> originals, string kind, bool exactHistory = false)
    {
        ArgumentNullException.ThrowIfNull(originals);
        this.originals = originals.Take(MaxPositions + 1).ToArray();
        if (this.originals.Length is < 1 or > MaxPositions || this.originals.Any(o => o is null) ||
            this.originals.Select(o => o.PositionId).Distinct().Count() != this.originals.Length ||
            this.originals.Select(o => o.ProtocolEpoch).Distinct().Count() != 1)
            throw new ArgumentException("One to 32 distinct note originals in one protocol epoch required.", nameof(originals));
        Array.Sort(this.originals, (a, b) => a.PositionId.CompareTo(b.PositionId));
        Kind = kind;
        this.exactHistory = exactHistory;
    }

    public SqlWriteIntent CreateIntent(Guid operationId, Guid clientSessionId,
        IReadOnlyDictionary<long, string> inputs, Guid? atomicGroupId = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count != originals.Length || originals.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("Exactly one input for each original required.", nameof(inputs));
        return CreateExactIntent(operationId, clientSessionId,
            originals.ToDictionary(o => o.PositionId, o => o.DesiredFromInput(inputs[o.PositionId])), atomicGroupId);
    }

    private SqlWriteIntent CreateExactIntent(Guid operationId, Guid clientSessionId,
        IReadOnlyDictionary<long, SqlWriteValue> desired, Guid? atomicGroupId) =>
        new(operationId, clientSessionId, Kind,
            originals.Select(o => new SqlWriteChange(new(SqlWriteEntity.Position, o.PositionId, "note"), o.OriginalNote, desired[o.PositionId])),
            originals.SelectMany(o => o.Dependencies()), atomicGroupId, originals[0].ProtocolEpoch);

    public IReadOnlyList<SqlNoteWriteBaseline> AdvanceConfirmed(SqlWriteIntent intent, SqlWriteExecutionResult result)
    {
        RequireIntent(intent);
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != intent.OperationId || receipt.ClientSessionId != intent.ClientSessionId ||
            receipt.RequestFingerprint != intent.RequestFingerprint || receipt.Changes.Count != originals.Length)
            throw new InvalidOperationException("Only this exact confirmed group can advance its originals.");
        var advanced = new SqlNoteWriteBaseline[originals.Length];
        for (var index = 0; index < originals.Length; index++)
        {
            var actual = receipt.Changes[index];
            if (actual.Target != intent.Changes[index].Target || !actual.Before.Equals(originals[index].OriginalNote))
                throw new InvalidOperationException("Receipt does not match the group's originals.");
            advanced[index] = originals[index].WithConfirmedValue(actual.After);
        }
        return Array.AsReadOnly(advanced);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Volatile.Read(ref verifiedIntent) is { } known &&
            known.TryGetTarget(out var checkedIntent) && ReferenceEquals(checkedIntent, intent)) return;
        if (intent.Changes.Count != originals.Length || intent.Changes.Any(c =>
            c.Target.Entity != SqlWriteEntity.Position || c.Target.Field != "note" || c.Desired.Value is not (null or string)))
            throw new ArgumentException("Exact note group required.", nameof(intent));
        if (originals.Any(o => !intent.Changes.Any(c => c.Target.Id == o.PositionId)))
            throw new ArgumentException("Exact note target set required.", nameof(intent));
        var canonical = exactHistory
            ? CreateExactIntent(intent.OperationId, intent.ClientSessionId,
                intent.Changes.ToDictionary(c => c.Target.Id, c => c.Desired), intent.AtomicGroupId)
            : CreateIntent(intent.OperationId, intent.ClientSessionId,
                intent.Changes.ToDictionary(c => c.Target.Id, c => (string?)c.Desired.Value ?? ""), intent.AtomicGroupId);
        if (canonical.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Submitted group does not match these displayed originals.", nameof(intent));
        Volatile.Write(ref verifiedIntent, new WeakReference<SqlWriteIntent>(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(originals.SelectMany(DomainScopes).Concat(intent.Expectations.Select(e => new SqlWriteScopeRequest(
            new(e.Target.Entity, e.Target.Id, SqlWriteScopeRole.Field, e.Target.Field), SqlWriteLockMode.Shared))));
    }

    private static IEnumerable<SqlWriteScopeRequest> DomainScopes(SqlNoteWriteBaseline original) => [
        new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Field, "note"), SqlWriteLockMode.Exclusive)];

    public void Validate(Microsoft.Data.SqlClient.SqlConnection connection, Microsoft.Data.SqlClient.SqlTransaction transaction,
        SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlNoteWriteBaseline.ReadCurrentMany(connection, transaction,
            originals.Select(o => (o.ContractId, o.PositionId)).ToArray());
        // Check the whole group's dependencies before classifying a field conflict as isolated.
        for (var index = 0; index < originals.Length; index++)
        {
            var before = originals[index];
            var now = current[index];
            if (now.ProtocolEpoch != before.ProtocolEpoch || now.SystemId != before.SystemId || now.ObjectId != before.ObjectId ||
                !now.Name.Equals(before.Name) || !now.Unit.Equals(before.Unit) ||
                !now.CatalogId.Equals(before.CatalogId) || !now.Form.Equals(before.Form))
                throw new SqlWriteDependencyException("Note identity, ownership or protocol changed after the displayed original.");
        }
        var firstConflict = -1;
        var conflictCount = 0;
        for (var index = 0; index < originals.Length; index++)
        {
            if (current[index].OriginalNote.Equals(originals[index].OriginalNote)) continue;
            if (firstConflict < 0) firstConflict = index;
            conflictCount++;
        }
        if (firstConflict >= 0)
        {
            var index = firstConflict;
            throw new SqlWriteConflictException(new(intent.Changes[index].Target, originals[index].OriginalNote,
                current[index].OriginalNote, intent.Changes[index].Desired, Isolated: conflictCount == 1));
        }
    }

    public SqlWriteReceipt Apply(Microsoft.Data.SqlClient.SqlConnection connection, Microsoft.Data.SqlClient.SqlTransaction transaction,
        SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlNoteWriteSql.Apply(connection, transaction, intent, originals);
    }
}
