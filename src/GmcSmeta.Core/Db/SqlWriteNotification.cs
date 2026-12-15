using System.Collections.ObjectModel;

namespace GmcSmeta.Core.Db;

/// <summary>Committed invalidation addresses, not an instruction to replace a live editor or pending input.</summary>
public sealed class SqlWriteNotification
{
    public Guid OperationId { get; }
    public Guid ClientSessionId { get; }
    public Guid ProtocolEpoch { get; }
    public string RequestFingerprint { get; }
    public long CommitVersion { get; }
    public ReadOnlyCollection<SqlWriteTarget> Targets { get; }

    internal SqlWriteNotification(Guid operation, Guid session, Guid epoch, string fingerprint, long version, SqlWriteTarget[] targets)
    {
        OperationId = operation; ClientSessionId = session; ProtocolEpoch = epoch;
        RequestFingerprint = fingerprint; CommitVersion = version; Targets = Array.AsReadOnly(targets);
    }
}

internal static class SqlWriteNotificationCodec
{
    private const int Version = 1;

    private static (int Size, int Count) Measure(SqlWriteReceipt receipt)
    {
        var size = 88; // v1 header, including the protocol epoch
        var count = 0;
        foreach (var change in receipt.Changes)
        {
            if (change.Before.Equals(change.After)) continue;
            size = SqlWriteBinaryCodec.AddPayloadSize(size, SqlWriteBinaryCodec.TargetSize(change.Target));
            count++;
        }
        return (size, count);
    }

    internal static byte[] Encode(SqlWriteReceipt receipt, Guid? epoch)
    {
        var (size, count) = Measure(receipt);
        var payload = new byte[size];
        using var buffer = new MemoryStream(payload, writable: true);
        using var writer = new BinaryWriter(buffer);
        Write(writer, receipt, epoch, count);
        if (buffer.Position != payload.Length) throw new InvalidOperationException("Notification encoding size mismatch.");
        return payload;
    }

    internal static byte[] Digest(SqlWriteReceipt receipt, Guid? epoch, out int encodedBytes)
    {
        var (size, count) = Measure(receipt);
        var digest = SqlWriteFingerprint.ComputeEvidenceBytes(writer => Write(writer, receipt, epoch, count), out encodedBytes);
        if (encodedBytes != size) throw new InvalidOperationException("Notification encoding size mismatch.");
        return digest;
    }

    // One v1 encoding, used for the stored bytes and recovery's bounded hash.
    private static void Write(BinaryWriter writer, SqlWriteReceipt receipt, Guid? epoch, int count)
    {
        writer.Write(Version);
        writer.Write(receipt.OperationId.ToByteArray());
        writer.Write(receipt.ClientSessionId.ToByteArray());
        writer.Write((epoch ?? Guid.Empty).ToByteArray());
        writer.Write(Convert.FromHexString(receipt.RequestFingerprint));
        writer.Write(count);
        foreach (var change in receipt.Changes)
            if (!change.Before.Equals(change.After)) SqlWriteBinaryCodec.Target(writer, change.Target);
    }

    internal static SqlWriteNotification Decode(byte[] payload, Guid operation, Guid session, Guid epoch, string fingerprint, long commitVersion) =>
        Decode(payload, payload.Length, operation, session, epoch, fingerprint, commitVersion);

    // Feed pages reuse a local buffer. Only the exact native payload segment
    // is evidence; the unused tail can contain bytes from the previous event.
    internal static SqlWriteNotification Decode(byte[] payload, int payloadLength, Guid operation, Guid session,
        Guid epoch, string fingerprint, long commitVersion)
    {
        if (payloadLength < 0 || payloadLength > payload.Length || payloadLength > SqlWriteBinaryCodec.MaxPayloadBytes)
            throw new InvalidDataException("Notification budget exceeded.");
        using var buffer = new MemoryStream(payload, 0, payloadLength, writable: false);
        using var reader = new BinaryReader(buffer);
        if (reader.ReadInt32() != Version || new Guid(SqlWriteBinaryCodec.Bytes(reader, 16)) != operation ||
            new Guid(SqlWriteBinaryCodec.Bytes(reader, 16)) != session || new Guid(SqlWriteBinaryCodec.Bytes(reader, 16)) != epoch ||
            Convert.ToHexString(SqlWriteBinaryCodec.Bytes(reader, 32)) != fingerprint)
            throw new InvalidDataException("Notification identity, epoch or version mismatch.");
        var count = reader.ReadInt32();
        if (count is < 0 or > SqlWriteBinaryCodec.MaxItems) throw new InvalidDataException("Notification target count invalid.");
        var targets = new SqlWriteTarget[count];
        var distinct = new HashSet<SqlWriteTarget>();
        for (var index = 0; index < count; index++)
        {
            targets[index] = SqlWriteBinaryCodec.Target(reader);
            if (!distinct.Add(targets[index])) throw new InvalidDataException("Duplicate notification target.");
        }
        if (buffer.Position != buffer.Length) throw new InvalidDataException("Unexpected notification trailing bytes.");
        return new(operation, session, epoch, fingerprint, commitVersion, targets);
    }
}
