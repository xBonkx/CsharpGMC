namespace GmcSmeta.Core.Db;

/// <summary>
/// Exact inverse of one confirmed own operation, never an old whole-document snapshot.
/// This immutable step does not manage a UI history stack, retry, queue or publication generation.
/// </summary>
public sealed class SqlWriteUndoStep
{
    private readonly SqlWriteReceipt receipt;
    private readonly Guid? atomicGroupId;
    private readonly Guid? protocolEpoch;
    private readonly SqlWriteExpectation[] dependencies;

    private SqlWriteUndoStep(SqlWriteIntent source, SqlWriteReceipt receipt)
    {
        this.receipt = receipt;
        atomicGroupId = source.AtomicGroupId;
        protocolEpoch = source.ProtocolEpoch;
        // The confirmed receipt already holds exact before/after values and
        // owner identity. Retain only the non-written originals from the intent.
        var written = receipt.Changes.Select(c => c.Target).ToHashSet();
        dependencies = source.Expectations.Where(e => !written.Contains(e.Target)).ToArray();
    }

    public static SqlWriteUndoStep FromConfirmed(Guid ownerSession, SqlWriteIntent source, SqlWriteExecutionResult result)
        => FromConfirmed(ownerSession, source, result, allowUnchanged: false);

    // Only an exact sub-receipt of a confirmed changed atomic group may retain an unchanged guard.
    internal static SqlWriteUndoStep FromConfirmed(Guid ownerSession, SqlWriteIntent source, SqlWriteExecutionResult result, bool allowUnchanged)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(result);
        if (ownerSession == Guid.Empty || ownerSession != source.ClientSessionId)
            throw new InvalidOperationException("Undo history requires the caller's own client session.");
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != source.OperationId || receipt.ClientSessionId != ownerSession ||
            receipt.RequestFingerprint != source.RequestFingerprint)
            throw new InvalidOperationException("Undo history requires this exact confirmed own receipt.");
        if (!allowUnchanged && receipt.Changes.All(c => c.Before.Equals(c.After)))
            throw new InvalidOperationException("An unchanged operation does not create an undo step.");
        return new(source, receipt);
    }

    public SqlWriteIntent CreateInverse(Guid operationId, string adapterKind)
    {
        if (operationId == receipt.OperationId) throw new ArgumentException("Inverse operation needs a new identity.", nameof(operationId));
        return new(operationId, receipt.ClientSessionId, adapterKind,
            receipt.Changes.Select(c => new SqlWriteChange(c.Target, c.After, c.Before)),
            dependencies, atomicGroupId, protocolEpoch);
    }
}
