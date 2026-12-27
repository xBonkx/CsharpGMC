using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Optional terminal artifact, ordered by command input ordinal. Never inferred from target rows.</summary>
internal static class SqlWriteGeneratedIds
{
    private const int Version = 1;
    internal const int MaxCount = SqlWriteBinaryCodec.MaxItems;
    private const int NonceSize = 16;

    // History retains just the journal identity, not a second large intent graph.
    internal readonly record struct RequestIdentity(Guid OperationId, Guid ClientSessionId, Guid? ProtocolEpoch, string RequestFingerprint)
    {
        internal RequestIdentity(SqlWriteIntent intent) : this(intent.OperationId, intent.ClientSessionId,
            intent.ProtocolEpoch, intent.RequestFingerprint) { }
    }

    internal static byte[] Encode(SqlWriteIntent intent, string nonce, IReadOnlyList<long> ids, bool independentParent = false) =>
        Encode(intent, nonce, ids, firstNamespaceCount: independentParent ? 1 : 0);

    // Per-table SQL identities may overlap across tables, never within one.
    // The calling command binds the partition to its immutable shape/protected receipt.
    internal static byte[] Encode(SqlWriteIntent intent, string nonce, IReadOnlyList<long> ids, int firstNamespaceCount)
    {
        if (intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty)
            throw new InvalidDataException("Generated identity requires an admitted protocol epoch.");
        var owner = RequireOwner(nonce);
        ArgumentNullException.ThrowIfNull(ids);
        var count = ids.Count;
        if (firstNamespaceCount < 0 || firstNamespaceCount > count)
            throw new InvalidDataException("Invalid generated identity partition.");
        var bytes = new byte[PayloadBytes(count)];
        var seen = new HashSet<long>(count);
        using var buffer = new MemoryStream(bytes, writable: true);
        using var writer = new BinaryWriter(buffer);
        SqlWriteBinaryCodec.WriteJournalIdentity(writer, Version, intent.OperationId, intent.ClientSessionId,
            epoch, intent.RequestFingerprint);
        SqlWriteBinaryCodec.WriteGuid(writer, owner);
        writer.Write(count);
        // Validate the actual serialized IDs, not an earlier enumeration of
        // a caller-owned list. Bound even an inconsistent enumerable by count+1.
        var written = 0;
        foreach (var id in ids)
        {
            if (written == count) throw new InvalidDataException("Invalid generated identity count.");
            ValidateId(seen, id, written, firstNamespaceCount);
            writer.Write(id);
            written++;
        }
        if (written != count || buffer.Position != bytes.Length)
            throw new InvalidDataException("Invalid generated identity size.");
        return bytes;
    }

    internal static int PayloadBytes(int count)
    {
        if (count is < 1 or > MaxCount) throw new InvalidDataException("Invalid generated identity count.");
        return SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch: true) + NonceSize + count * sizeof(long);
    }

    internal static long[] Decode(byte[] payload, SqlWriteIntent intent, string nonce, int expectedCount) =>
        Decode(payload, new RequestIdentity(intent), nonce, expectedCount);

    internal static long[] Decode(byte[] payload, RequestIdentity identity, string nonce, int expectedCount, bool independentParent = false) =>
        Decode(payload, identity, nonce, expectedCount, firstNamespaceCount: independentParent ? 1 : 0);

    internal static long[] Decode(byte[] payload, RequestIdentity identity, string nonce, int expectedCount, int firstNamespaceCount)
    {
        if (firstNamespaceCount < 0 || firstNamespaceCount > expectedCount || payload.Length != PayloadBytes(expectedCount) ||
            identity.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty)
            throw new InvalidDataException("Invalid generated identity size or epoch.");
        using var buffer = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(buffer);
        if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, Version, identity.OperationId,
                identity.ClientSessionId, epoch, identity.RequestFingerprint) ||
            SqlWriteBinaryCodec.ReadGuid(reader) != RequireOwner(nonce))
            throw new InvalidDataException("Generated identity does not belong to this operation and owner.");
        var count = SqlWriteBinaryCodec.ReadJournalCount(reader, sizeof(long), expectedCount);
        var ids = new long[count];
        var seen = new HashSet<long>(count);
        for (var i = 0; i < ids.Length; i++)
        {
            var id = reader.ReadInt64();
            ValidateId(seen, id, i, firstNamespaceCount);
            ids[i] = id;
        }
        return ids;
    }

    // Explicit, fixture-only opt-in. The existing journal PK and immutable
    // UPDATE/DELETE guard also protect this nullable auxiliary versioned slot.
    internal const string FixtureColumnDdl =
        "ALTER TABLE dbo.gmc_write_operations ADD generated_identity varbinary(max) NULL;";

    private const string FixtureColumnLookup = """
        FROM sys.columns
        WHERE object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U') AND name COLLATE Latin1_General_100_CI_AS=N'generated_identity'
        """;
    private const string FixtureColumnNativeShape = """
         AND name COLLATE Latin1_General_100_BIN2=N'generated_identity'
         AND DATALENGTH(name)=DATALENGTH(N'generated_identity')
         AND system_type_id=TYPE_ID(N'varbinary') AND user_type_id=system_type_id
         AND max_length=-1 AND is_nullable=1 AND is_computed=0
        """;
    private const string FixtureColumnExists = "EXISTS(SELECT 1 " + FixtureColumnLookup + FixtureColumnNativeShape + ")";
    internal const string StandardGeneratedIdentitySlotPredicate =
        "EXISTS(SELECT 1 " + FixtureColumnLookup + FixtureColumnNativeShape + " AND default_object_id=0)";
    internal const string RequireStandardGeneratedIdentitySlotSql =
        "IF NOT " + StandardGeneratedIdentitySlotPredicate + " THROW 51006,'Protected generated identity slot is not admitted',1; ";
    internal const string RequireFixtureColumnSql = "IF NOT " + FixtureColumnExists +
        " THROW 51006,'Generated identity slot is not installed for this fixture',1; ";

    internal const string FixtureColumnProbeSql =
        "SELECT CASE WHEN " + FixtureColumnExists + " THEN 1 WHEN EXISTS(SELECT 1 " +
            FixtureColumnLookup + ") THEN -1 ELSE 0 END;";

    internal static bool IsFixtureColumnInstalled(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        using var cmd = new SqlCommand(FixtureColumnProbeSql, conn, tx);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return DecodeFixtureColumnState(SqlReadCancellation.Scalar(cmd, token));
    }

    internal static bool DecodeFixtureColumnState(object? raw) => SqlInteger.RequireInt64(raw) switch
    {
        0 => false,
        1 => true,
        _ => throw new InvalidDataException("Malformed generated identity slot in the owned fixture.")
    };

    internal static byte[]? Read(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, int count,
        CancellationToken token) => ReadPayload(conn, tx, intent, PayloadBytes(count), token);

    internal static byte[]? ReadPayload(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        int payloadBytes, CancellationToken token) =>
        ReadPayload(conn, tx, new RequestIdentity(intent), payloadBytes, token);

    internal static byte[]? ReadPayload(SqlConnection conn, SqlTransaction tx, RequestIdentity identity,
        int payloadBytes, CancellationToken token)
        => ReadPayloadCore(conn, tx, identity, payloadBytes, token, ReadPayloadSql);

    // Typed creation and its inverse require the versioned journal slot.
    // Read it directly in the same transaction, rather than executing dynamic
    // SQL for a column which this route must already have installed.
    internal static byte[]? ReadRequiredPayload(SqlConnection conn, SqlTransaction tx, RequestIdentity identity,
        int payloadBytes, CancellationToken token) =>
        ReadPayloadCore(conn, tx, identity, payloadBytes, token, ReadRequiredPayloadSql);

    private static byte[]? ReadPayloadCore(SqlConnection conn, SqlTransaction tx, RequestIdentity identity,
        int payloadBytes, CancellationToken token, string sql)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(sql, conn, tx);
        BindPayloadRead(cmd, identity, payloadBytes);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var payload = DecodePayloadRow(reader, payloadBytes);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected generated identity result.");
        return payload;
    }

    internal const string ReadRequiredPayloadSql = RequireFixtureColumnSql + """
        SELECT CASE WHEN DATALENGTH(generated_identity)=@length
            THEN generated_identity END AS generated_identity FROM dbo.gmc_write_operations
            WHERE operation_id=@op AND client_session_id=@owner
              AND request_hash=@fingerprint AND receipt_version=1 AND outcome=1;
        """;

    internal const string ReadPayloadSql = "IF NOT " + FixtureColumnExists + " " + """
                SELECT CONVERT(varbinary(max),NULL) AS generated_identity;
            ELSE
                EXEC sys.sp_executesql N'SELECT CASE WHEN DATALENGTH(generated_identity)=@size
                    THEN generated_identity END AS generated_identity FROM dbo.gmc_write_operations
                    WHERE operation_id=@operation AND client_session_id=@session
                      AND request_hash=@hash AND receipt_version=1 AND outcome=1;',
                    N'@operation uniqueidentifier,@session uniqueidentifier,@hash binary(32),@size int',
                    @operation=@op,@session=@owner,@hash=@fingerprint,@size=@length;
            """;

    internal static void RequirePayloadSize(int payloadBytes)
    {
        if (payloadBytes is <= 0 or > SqlWriteBinaryCodec.MaxPayloadBytes)
            throw new InvalidDataException("Invalid generated identity payload size.");
    }

    internal static void BindPayloadRead(SqlCommand cmd, SqlWriteIntent intent, int payloadBytes) =>
        BindPayloadRead(cmd, new RequestIdentity(intent), payloadBytes);

    internal static void BindPayloadRead(SqlCommand cmd, RequestIdentity identity, int payloadBytes)
    {
        RequirePayloadSize(payloadBytes);
        cmd.Parameters.Add("@op", SqlDbType.UniqueIdentifier).Value = identity.OperationId;
        cmd.Parameters.Add("@owner", SqlDbType.UniqueIdentifier).Value = identity.ClientSessionId;
        cmd.Parameters.Add("@fingerprint", SqlDbType.Binary, 32).Value = Convert.FromHexString(identity.RequestFingerprint);
        cmd.Parameters.Add("@length", SqlDbType.Int).Value = payloadBytes;
    }

    internal static byte[]? DecodePayloadRow(System.Data.Common.DbDataReader reader, int payloadBytes)
    {
        RequirePayloadSize(payloadBytes);
        if (reader.FieldCount != 1 || reader.GetName(0) != "generated_identity" || reader.GetFieldType(0) != typeof(byte[]))
            throw new InvalidDataException("Invalid generated identity result shape.");
        if (!reader.Read()) return null;
        var payload=DecodePayloadValue(reader,0,payloadBytes);
        if (reader.Read()) throw new InvalidDataException("Unexpected generated identity result.");
        return payload;
    }

    internal static byte[]? DecodePayloadValue(System.Data.Common.DbDataReader reader,int ordinal,int payloadBytes)
    {
        RequirePayloadSize(payloadBytes);
        if (reader.IsDBNull(ordinal)) return null;
        // SQL already returns NULL for a mismatching length. Verify the
        // native result independently before obtaining the managed value.
        if (reader.GetBytes(ordinal,0,null,0,0)!=payloadBytes ||
            reader.GetValue(ordinal) is not byte[] exact || exact.Length!=payloadBytes)
            throw new InvalidDataException("Invalid generated identity payload size.");
        return exact;
    }

    private static Guid RequireOwner(string nonce) => SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)
        ? Guid.ParseExact(nonce, "N")
        : throw new InvalidDataException("Generated identity requires the exact canonical fixture owner.");

    private static void ValidateId(HashSet<long> seen, long id, int index, int firstNamespaceCount)
    {
        if (firstNamespaceCount > 1 && index == firstNamespaceCount) seen.Clear();
        // Keep the original one-parent fast path: no clearing a large hash set for one ID.
        if (id <= 0 || !(firstNamespaceCount == 1 && index == 0) && !seen.Add(id)) throw new InvalidDataException("Invalid generated ID set.");
    }
}
