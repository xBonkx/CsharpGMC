using System.Collections.ObjectModel;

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

    public SqlWriteReceipt(SqlWriteIntent intent, IEnumerable<SqlWriteAppliedChange> actual)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(actual);
        OperationId = intent.OperationId;
        ClientSessionId = intent.ClientSessionId;
        RequestFingerprint = intent.RequestFingerprint;
        var requested = intent.Changes.ToDictionary(c => c.Target);
        var witnessed = new Dictionary<SqlWriteTarget, SqlWriteAppliedChange>();
        foreach (var change in actual)
        {
            if (change is null || change.Target is null || change.Before is null || change.After is null ||
                !requested.TryGetValue(change.Target, out var original) ||
                !original.Expected.Equals(change.Before) || !original.Desired.Equals(change.After) ||
                !witnessed.TryAdd(change.Target, change))
                throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
        }
        if (witnessed.Count != requested.Count) throw new InvalidOperationException("Incomplete actual receipt.");
        Changes = Array.AsReadOnly(witnessed.OrderBy(p => p.Key.Entity).ThenBy(p => p.Key.Id)
            .ThenBy(p => p.Key.Field, StringComparer.Ordinal).Select(p => p.Value).ToArray());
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
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Version);
            writer.Write(receipt.OperationId.ToByteArray());
            writer.Write(receipt.ClientSessionId.ToByteArray());
            writer.Write(Convert.FromHexString(receipt.RequestFingerprint));
            writer.Write(receipt.Changes.Count);
            foreach (var change in receipt.Changes)
            {
                SqlWriteBinaryCodec.Target(writer, change.Target);
                SqlWriteBinaryCodec.Scalar(writer, change.Before);
                SqlWriteBinaryCodec.Scalar(writer, change.After);
                if (buffer.Length > MaxPayloadBytes) throw new InvalidOperationException("Receipt payload budget exceeded.");
            }
        }
        return buffer.ToArray();
    }

    internal static SqlWriteReceipt Decode(byte[] payload, SqlWriteIntent intent)
    {
        if (payload.Length > MaxPayloadBytes) throw new InvalidDataException("Receipt payload budget exceeded.");
        using var buffer = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(buffer);
        if (reader.ReadInt32() != Version || new Guid(SqlWriteBinaryCodec.Bytes(reader, 16)) != intent.OperationId ||
            new Guid(SqlWriteBinaryCodec.Bytes(reader, 16)) != intent.ClientSessionId ||
            Convert.ToHexString(SqlWriteBinaryCodec.Bytes(reader, 32)) != intent.RequestFingerprint)
            throw new InvalidDataException("Receipt identity/version mismatch.");
        var count = reader.ReadInt32();
        if (count < 1 || count > MaxChanges || count != intent.Changes.Count)
            throw new InvalidDataException("Receipt target count mismatch.");
        var changes = new List<SqlWriteAppliedChange>(count);
        for (var index = 0; index < count; index++)
            changes.Add(new(SqlWriteBinaryCodec.Target(reader), SqlWriteBinaryCodec.Scalar(reader), SqlWriteBinaryCodec.Scalar(reader)));
        if (buffer.Position != buffer.Length) throw new InvalidDataException("Unexpected trailing receipt data.");
        return new SqlWriteReceipt(intent, changes);
    }
}
