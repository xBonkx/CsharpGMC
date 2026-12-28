using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Immutable versioned terminal proof of the native ID and key assigned by tag creation.</summary>
internal sealed record SqlTagCreationIdentity(long Id, string Key)
{
    // Distinct from the v1 generated-ID vector. A fixed-size UTF-16 code-unit
    // slot gives a bounded SQL read and preserves ordinal text without normalization.
    private const int Version = 2;
    private const int KeyLimit = 32;
    private static readonly int PayloadBytes =
        SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch: true) + 16 + sizeof(long) + KeyLimit * sizeof(ushort);

    internal byte[] Encode(SqlWriteIntent intent, string nonce)
    {
        if (Id <= 0 || !IsValidKey(Key))
            throw new InvalidDataException("Invalid generated tag ID/key.");
        var payload = new byte[PayloadBytes];
        using var buffer = new MemoryStream(payload, writable: true);
        using var writer = new BinaryWriter(buffer);
        SqlWriteBinaryCodec.WriteJournalIdentity(writer, Version, intent.OperationId, intent.ClientSessionId,
            RequireEpoch(intent), intent.RequestFingerprint);
        SqlWriteBinaryCodec.WriteGuid(writer, RequireOwner(nonce));
        writer.Write(Id);
        writer.Write(Key.Length);
        foreach (var ch in Key) writer.Write((ushort)ch);
        return payload;
    }

    internal static SqlTagCreationIdentity? Decode(byte[] payload, SqlWriteIntent intent, string nonce)
    {
        if (payload.Length != PayloadBytes) return null;
        using var buffer = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(buffer);
        if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, Version, intent.OperationId,
                intent.ClientSessionId, RequireEpoch(intent), intent.RequestFingerprint) ||
            SqlWriteBinaryCodec.ReadGuid(reader) != RequireOwner(nonce)) return null;
        var id = reader.ReadInt64();
        var length = reader.ReadInt32();
        if (id <= 0 || length is < 1 or > KeyLimit) return null;
        Span<char> key = stackalloc char[length];
        for (var i = 0; i < length; i++) key[i] = (char)reader.ReadUInt16();
        for (var i = length; i < KeyLimit; i++)
            if (reader.ReadUInt16() != 0) return null;
        var value = new string(key);
        return IsValidKey(value) ? new(id, value) : null;
    }

    // Creation has already required the installed slot and confirmed its
    // exact receipt. The v2 ID/key proof must use the static mandatory reader.
    internal static byte[]? Read(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, CancellationToken token) =>
        SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), PayloadBytes, token);

    private static bool IsValidKey(string key) => key.Length <= KeyLimit && !string.IsNullOrWhiteSpace(key);

    private static Guid RequireEpoch(SqlWriteIntent intent) => intent.ProtocolEpoch is Guid epoch && epoch != Guid.Empty
        ? epoch : throw new InvalidDataException("Tag identity requires an admitted protocol epoch.");

    private static Guid RequireOwner(string nonce) => SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)
        ? Guid.ParseExact(nonce, "N") : throw new InvalidDataException("Tag identity requires the exact canonical fixture owner.");
}
