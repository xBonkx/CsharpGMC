using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace GmcSmeta.Core.Db;

public sealed record SqlWriteAppliedChange(SqlWriteTarget Target, SqlWriteValue Before, SqlWriteValue After);

/// <summary>
/// Transactional actual evidence, not a COMMIT acknowledgement. Publish only after ACK or journal reconciliation.
/// Adapters supply SQL-native desired values before submitting the intent.
/// </summary>
public sealed class SqlWriteReceipt
{
    public Guid OperationId { get; }
    public Guid ClientSessionId { get; }
    public string RequestFingerprint { get; }
    public ReadOnlyCollection<SqlWriteAppliedChange> Changes { get; }
    internal byte[]? GeneratedIdentity { get; init; }

    public SqlWriteReceipt(SqlWriteIntent intent, IEnumerable<SqlWriteAppliedChange> actual)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(actual);
        OperationId = intent.OperationId;
        ClientSessionId = intent.ClientSessionId;
        RequestFingerprint = intent.RequestFingerprint;
        // Intent already has canonical target order. Allocate just the final receipt
        // array; the common ordered SQL result needs no dictionary or second sort.
        var witnessed = new SqlWriteAppliedChange[intent.Changes.Count];
        var count = 0;
        foreach (var change in actual)
        {
            if (change is null || change.Target is null || change.Before is null || change.After is null ||
                count == witnessed.Length)
                throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
            var index = intent.Changes[count].Target == change.Target ? count : FindTarget(intent, change.Target);
            if (index < 0 || witnessed[index] is not null ||
                !intent.Changes[index].Expected.Equals(change.Before) ||
                !intent.Changes[index].Desired.Equals(change.After))
                throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
            witnessed[index] = change;
            count++;
        }
        if (count != witnessed.Length) throw new InvalidOperationException("Incomplete actual receipt.");
        Changes = Array.AsReadOnly(witnessed);
    }

    // A transactional receipt alone is not evidence that COMMIT was acknowledged.
    // Share the ownership and exact-command checks across the FIFO, history
    // and local original advancement. The receipt constructor validates values.
    internal static SqlWriteReceipt RequireConfirmed(Guid ownerSession, SqlWriteIntent intent,
        SqlWriteExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(result);
        if (!IsConfirmed(ownerSession, intent, result))
            throw new InvalidOperationException("The exact confirmed own SQL receipt is required.");
        return result.Receipt!;
    }

    internal static bool IsConfirmed(Guid ownerSession, SqlWriteIntent intent, [NotNullWhen(true)] SqlWriteExecutionResult? result) =>
        ownerSession != Guid.Empty && ownerSession == intent.ClientSessionId &&
        result is { State: SqlWriteExecutionState.ConfirmedApplied, HasConsistentEvidence: true, Receipt: { } receipt } &&
        receipt.OperationId == intent.OperationId && receipt.ClientSessionId == ownerSession &&
        receipt.RequestFingerprint == intent.RequestFingerprint && receipt.Changes.Count == intent.Changes.Count;

    // A direct rejection can prove non-application. A failed journal query
    // cannot; only a confirmed fence settles an earlier unknown COMMIT.
    internal static bool IsConfirmedNonApplication(Guid ownerSession, SqlWriteIntent intent,
        [NotNullWhen(true)] SqlWriteExecutionResult? result, bool journalOnly) =>
        ownerSession != Guid.Empty && ownerSession == intent.ClientSessionId &&
        result is { HasConsistentEvidence: true } &&
        (result.State == SqlWriteExecutionState.ConfirmedFenced ||
         !journalOnly && result.State == SqlWriteExecutionState.Rejected &&
         (result.Conflict is null || result.Conflict.MatchesIntent(intent)));

    internal static int FindTarget(SqlWriteIntent intent, SqlWriteTarget target)
    {
        var low = 0;
        var high = intent.Changes.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var candidate = intent.Changes[middle].Target;
            var order = ((int)candidate.Entity).CompareTo((int)target.Entity);
            if (order == 0) order = candidate.Id.CompareTo(target.Id);
            if (order == 0) order = StringComparer.Ordinal.Compare(candidate.Field, target.Field);
            if (order == 0) return middle;
            if (order < 0) low = middle + 1;
            else high = middle - 1;
        }
        return -1;
    }
}

internal static class SqlWriteReceiptCodec
{
    internal const int Version = 1;
    internal const int MaxPayloadBytes = SqlWriteBinaryCodec.MaxPayloadBytes;
    private const int MaxChanges = SqlWriteBinaryCodec.MaxItems;

    internal static byte[] Encode(SqlWriteReceipt receipt)
    {
        if (receipt.Changes.Count > MaxChanges) throw new InvalidOperationException("Receipt target limit exceeded.");
        var size = SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch: false);
        foreach (var change in receipt.Changes)
        {
            size = SqlWriteBinaryCodec.AddPayloadSize(size, SqlWriteBinaryCodec.TargetSize(change.Target));
            size = SqlWriteBinaryCodec.AddPayloadSize(size, SqlWriteBinaryCodec.ScalarSize(change.Before));
            size = SqlWriteBinaryCodec.AddPayloadSize(size, SqlWriteBinaryCodec.ScalarSize(change.After));
        }
        var payload = new byte[size];
        using var buffer = new MemoryStream(payload, writable: true);
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            SqlWriteBinaryCodec.WriteJournalIdentity(writer, Version,
                receipt.OperationId, receipt.ClientSessionId, null, receipt.RequestFingerprint);
            writer.Write(receipt.Changes.Count);
            foreach (var change in receipt.Changes)
            {
                SqlWriteBinaryCodec.Target(writer, change.Target);
                SqlWriteBinaryCodec.Scalar(writer, change.Before);
                SqlWriteBinaryCodec.Scalar(writer, change.After);
            }
        }
        if (buffer.Position != payload.Length) throw new InvalidOperationException("Receipt encoding size mismatch.");
        return payload;
    }

    internal static SqlWriteReceipt Decode(byte[] payload, SqlWriteIntent intent)
    {
        if (payload.Length > MaxPayloadBytes) throw new InvalidDataException("Receipt payload budget exceeded.");
        using var buffer = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(buffer);
        if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, Version,
            intent.OperationId, intent.ClientSessionId, null, intent.RequestFingerprint))
            throw new InvalidDataException("Receipt identity/version mismatch.");
        // Each entry includes a target and two scalar tags, even when both values are null.
        var count = SqlWriteBinaryCodec.ReadJournalCount(reader, SqlWriteBinaryCodec.MinTargetSize + 2, intent.Changes.Count);
        return new SqlWriteReceipt(intent, ReadChanges());

        IEnumerable<SqlWriteAppliedChange> ReadChanges()
        {
            for (var index = 0; index < count; index++)
            {
                var target = SqlWriteBinaryCodec.Target(reader);
                var matched = intent.Changes[index].Target == target ? index : SqlWriteReceipt.FindTarget(intent, target);
                if (matched < 0)
                    throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
                var expected = intent.Changes[matched];
                yield return new(expected.Target, SqlWriteBinaryCodec.ReceiptScalar(reader, expected.Expected),
                    SqlWriteBinaryCodec.ReceiptScalar(reader, expected.Desired));
            }
            if (buffer.Position != buffer.Length) throw new InvalidDataException("Unexpected trailing receipt data.");
        }
    }
}
