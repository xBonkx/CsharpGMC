namespace GmcSmeta.Core.Db;

/// <summary>
/// Exact inverse of one confirmed own operation, never an old whole-document snapshot.
/// This immutable step does not manage a UI history stack, retry, queue or publication generation.
/// </summary>
public sealed class SqlWriteUndoStep
{
    private readonly SqlWriteIntent source;
    private readonly SqlWriteReceipt receipt;
    private SqlWriteUndoStep(SqlWriteIntent source, SqlWriteReceipt receipt)
    { this.source = source; this.receipt = receipt; }

    public static SqlWriteUndoStep FromConfirmed(Guid ownerSession, SqlWriteIntent source, SqlWriteExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(result);
        if (ownerSession == Guid.Empty || ownerSession != source.ClientSessionId)
            throw new InvalidOperationException("Undo history requires the caller's own client session.");
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != source.OperationId || receipt.ClientSessionId != ownerSession ||
            receipt.RequestFingerprint != source.RequestFingerprint)
            throw new InvalidOperationException("Undo history requires this exact confirmed own receipt.");
        if (receipt.Changes.All(c => c.Before.Equals(c.After)))
            throw new InvalidOperationException("An unchanged operation does not create an undo step.");
        return new(source, receipt);
    }

    public SqlWriteIntent CreateInverse(Guid operationId, string adapterKind)
    {
        if (operationId == source.OperationId) throw new ArgumentException("Inverse operation needs a new identity.", nameof(operationId));
        var written = receipt.Changes.Select(c => c.Target).ToHashSet();
        return new(operationId, source.ClientSessionId, adapterKind,
            receipt.Changes.Select(c => new SqlWriteChange(c.Target, c.After, c.Before)),
            source.Expectations.Where(e => !written.Contains(e.Target)), source.AtomicGroupId, source.ProtocolEpoch);
    }
}
