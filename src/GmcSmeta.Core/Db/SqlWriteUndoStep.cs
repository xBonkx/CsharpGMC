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
        // Both collections have the same canonical target order. Walk them
        // once; no hash set proportional to the entire written group.
        var retained = new SqlWriteExpectation[source.Expectations.Count - receipt.Changes.Count];
        var index = 0;
        var kept = 0;
        foreach (var original in source.Expectations)
        {
            if (index < receipt.Changes.Count && original.Target == receipt.Changes[index].Target)
                index++;
            else
            {
                if (kept == retained.Length)
                    throw new InvalidOperationException("Receipt targets missing from original evidence.");
                retained[kept++] = original;
            }
        }
        if (index != receipt.Changes.Count || kept != retained.Length)
            throw new InvalidOperationException("Receipt targets missing from original evidence.");
        dependencies = retained;
    }

    public static SqlWriteUndoStep FromConfirmed(Guid ownerSession, SqlWriteIntent source, SqlWriteExecutionResult result)
        => FromConfirmed(ownerSession, source, result, allowUnchanged: false);

    // Only an exact sub-receipt of a confirmed changed atomic group may retain an unchanged guard.
    internal static SqlWriteUndoStep FromConfirmed(Guid ownerSession, SqlWriteIntent source, SqlWriteExecutionResult result, bool allowUnchanged)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(result);
        var receipt = SqlWriteReceipt.RequireConfirmed(ownerSession, source, result);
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
