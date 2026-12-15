using System.Security.Cryptography;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Compact versioned cursor checkpoint. Store it atomically with the corresponding
/// successfully published projection, bound to the same database and view identity.
/// This is not a COMMIT receipt, authentication token or a standalone resume policy.
/// A missing/corrupt checkpoint or missing projection requires a fresh bootstrap.
/// </summary>
public static class SqlWriteFeedCheckpointCodec
{
    private const int Version = 1;
    private const int BodySize = 73;
    private const int ChecksumSize = 32;

    public static byte[] Encode(SqlWriteFeedCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var payload = new byte[BodySize + ChecksumSize];
        using var buffer = new MemoryStream(payload, writable: true);
        using var writer = new BinaryWriter(buffer);
        writer.Write(Version);
        SqlWriteBinaryCodec.WriteGuid(writer, cursor.ProtocolEpoch);
        writer.Write(cursor.Version);
        writer.Write(cursor.TrackingStartVersion);
        writer.Write(cursor.JournalTableObjectId);
        writer.Write(cursor.IsPartial);
        writer.Write(cursor.WindowUpper ?? -1);
        writer.Write(cursor.AfterVersion);
        SqlWriteBinaryCodec.WriteGuid(writer, cursor.AfterOperation ?? Guid.Empty);
        writer.Flush();
        if (buffer.Position != BodySize) throw new InvalidOperationException("Feed checkpoint encoding size mismatch.");
        SHA256.HashData(payload.AsSpan(0, BodySize), payload.AsSpan(BodySize, ChecksumSize));
        return payload;
    }

    public static SqlWriteFeedCursor Decode(byte[] checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.Length != BodySize + ChecksumSize)
            throw new InvalidDataException("Invalid feed checkpoint size.");
        // Verify and decode the same bounded image, even if the caller reuses its array.
        var image = (byte[])checkpoint.Clone();
        Span<byte> checksum = stackalloc byte[ChecksumSize];
        SHA256.HashData(image.AsSpan(0, BodySize), checksum);
        if (!CryptographicOperations.FixedTimeEquals(checksum, image.AsSpan(BodySize)))
            throw new InvalidDataException("Invalid feed checkpoint checksum.");
        using var buffer = new MemoryStream(image, writable: false);
        using var reader = new BinaryReader(buffer);
        if (reader.ReadInt32() != Version) throw new InvalidDataException("Unknown feed checkpoint version.");
        var epoch = SqlWriteBinaryCodec.ReadGuid(reader);
        var version = reader.ReadInt64();
        var tracking = reader.ReadInt64();
        var table = reader.ReadInt32();
        var partial = reader.ReadByte();
        var upper = reader.ReadInt64();
        var after = reader.ReadInt64();
        var operation = SqlWriteBinaryCodec.ReadGuid(reader);
        if (partial > 1 || partial == 0 && (upper != -1 || operation != Guid.Empty))
            throw new InvalidDataException("Invalid feed checkpoint continuation.");
        try
        {
            return new SqlWriteFeedCursor(epoch, version, tracking, table,
                partial == 1 ? upper : null, after, partial == 1 ? operation : null);
        }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid feed checkpoint cursor.", ex); }
    }
}
