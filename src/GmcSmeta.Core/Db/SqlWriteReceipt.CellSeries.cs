namespace GmcSmeta.Core.Db;

// This check never authorizes or retries a write. The caller still needs the entire
// retained journal window AND each terminal adapter's identity-aware native readback.
internal static class SqlWriteReceiptSeries
{
    internal static bool MatchesDirectEstimateNumbers(Guid session, IReadOnlyList<SqlWriteReceipt> fifo,
        IEnumerable<SqlWriteReceipt> terminal)
    {
        if (session == Guid.Empty || fifo.Count is < 2 or > SqlWriteQueueMode.MaxPendingCommands) return false;
        var latest = new Dictionary<SqlWriteTarget, SqlWriteReceipt>();
        var operations = new HashSet<Guid>();
        foreach (var receipt in fifo)
        {
            if (receipt.ClientSessionId != session || !operations.Add(receipt.OperationId) ||
                receipt.Changes is not [var formula, var scalar] ||
                scalar.Target is not { Entity: SqlWriteEntity.Position, Field: "qty" or "price" or "work_price" or "purchase_price" } ||
                formula.Target != new SqlWriteTarget(SqlWriteEntity.Position, scalar.Target.Id, "formula_" + scalar.Target.Field) ||
                formula.Before.Value is not null || formula.After.Value is not null) return false;
            if (latest.TryGetValue(scalar.Target, out var previous) &&
                !previous.Changes[1].After.Equals(scalar.Before)) return false;
            latest[scalar.Target] = receipt;
        }
        foreach (var receipt in terminal)
            if (receipt.Changes.Count != 2 || !latest.Remove(receipt.Changes[1].Target, out var last) ||
                !ReferenceEquals(receipt, last)) return false;
        return latest.Count == 0;
    }
}
