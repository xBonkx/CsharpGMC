using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Domain artifact in the existing generated_identity column.
/// Section and position namespaces are separate; numeric IDs can coincide across them.</summary>
internal sealed class SqlKpCopyReceiptMap
{
    private const int Version = 1;
    private const int DestinationVersion = 2;
    private const int DigestBytes = 32;
    private const int FixedBytes = 4 + 16 + 16 + 16 + 32 + 16 + 8 + 8 + 4 + 4;
    private const int MaxBytes = FixedBytes + (SqlKpCopySourceSnapshot.MaxSystems + SqlKpCopySourceSnapshot.MaxPositions) * 16 + DigestBytes;
    internal readonly record struct Edge(long Source, long Target);
    internal long SourceId { get; }
    internal long TargetId { get; }
    internal string? DestinationDigest { get; }
    internal IReadOnlyList<Edge> Sections { get; }
    internal IReadOnlyList<Edge> Positions { get; }

    internal SqlKpCopyReceiptMap(long source, long target, IEnumerable<Edge> sections, IEnumerable<Edge> positions,
        string? destinationDigest = null)
    {
        if (source is <= 0 or > int.MaxValue || target is <= 0 or > int.MaxValue || source == target)
            throw Invalid();
        SourceId = source;
        TargetId = target;
        Sections = Freeze(sections, SqlKpCopySourceSnapshot.MaxSystems);
        Positions = Freeze(positions, SqlKpCopySourceSnapshot.MaxPositions);
        if (destinationDigest is not null && (destinationDigest.Length != DigestBytes * 2 ||
            destinationDigest.Any(c => c is not (>= '0' and <= '9' or >= 'A' and <= 'F')))) throw Invalid();
        DestinationDigest = destinationDigest;
        if (Sections.Count == 0 && Positions.Count != 0) throw Invalid();
    }

    internal SqlKpCopyReceiptMap WithDestinationProof(string digest) => new(SourceId, TargetId, Sections, Positions, digest);

    // Both namespaces have their own native identity sequence. A number may occur in
    // both maps, but no existing section may be claimed as part of the new tree.
    internal void RequireSystemTree(IReadOnlyList<long> sourceSections, IReadOnlyList<long> sourcePositions,
        IEnumerable<long> existingSections)
    {
        var existing = existingSections.ToHashSet();
        if (!Sections.Contains(new Edge(SourceId, TargetId)) ||
            !Sections.Select(e => e.Source).SequenceEqual(sourceSections.Order()) ||
            !Positions.Select(e => e.Source).SequenceEqual(sourcePositions.Order()) ||
            Sections.Any(e => e.Source > int.MaxValue || e.Target > int.MaxValue || existing.Contains(e.Target)) ||
            Positions.Any(e => e.Source > int.MaxValue || e.Target > int.MaxValue))
            throw SqlSystemCopyCommand.Changed();
    }

    private static IReadOnlyList<Edge> Freeze(IEnumerable<Edge> edges, int limit)
    {
        var list = new List<Edge>();
        var sources = new HashSet<long>();
        var targets = new HashSet<long>();
        foreach (var edge in edges)
        {
            if (list.Count == limit || edge.Source <= 0 || edge.Target <= 0 ||
                !sources.Add(edge.Source) || !targets.Add(edge.Target)) throw Invalid();
            list.Add(edge);
        }
        if (sources.Overlaps(targets)) throw Invalid();
        return Array.AsReadOnly(list.OrderBy(e => e.Source).ToArray());
    }

    internal static SqlKpCopyReceiptMap Capture(SqlConnection conn, SqlTransaction tx, long source, long target)
    {
        using var command = new SqlCommand(CaptureSql, conn, tx);
        using var reader = command.ExecuteReader();
        var map = ReadCapture(reader, source, target);
        if (reader.NextResult()) throw Invalid();
        return map;
    }

    internal const string CaptureSql = """
        SELECT src,dst FROM #cross_copy_sections ORDER BY src;
        SELECT src,dst FROM #cross_copy_positions ORDER BY src;
        """;

    // Leave the reader on the exhausted position-map result. Both the shared
    // section-copy route and the KP's following native destination proof consume
    // exactly the same two independent physical OUTPUT maps.
    internal static SqlKpCopyReceiptMap ReadCapture(DbDataReader reader, long source, long target)
    {
        var sections = ReadEdges(reader, SqlKpCopySourceSnapshot.MaxSystems);
        if (!reader.NextResult()) throw Invalid();
        var positions = ReadEdges(reader, SqlKpCopySourceSnapshot.MaxPositions);
        return new(source, target, sections, positions);

        static List<Edge> ReadEdges(DbDataReader reader, int limit)
        {
            var list = new List<Edge>();
            if (reader.FieldCount != 2) throw Invalid();
            while (reader.Read())
            {
                if (list.Count == limit) throw Invalid();
                list.Add(new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1)));
            }
            return list;
        }
    }

    internal byte[] Encode(SqlWriteIntent intent, string nonce)
    {
        var epoch = RequireIdentity(intent, nonce, out var owner);
        using var stream = new MemoryStream(FixedBytes + (Sections.Count + Positions.Count) * 16);
        using var writer = new BinaryWriter(stream);
        SqlWriteBinaryCodec.WriteJournalIdentity(writer, DestinationDigest is null ? Version : DestinationVersion, intent.OperationId, intent.ClientSessionId,
            epoch, intent.RequestFingerprint);
        SqlWriteBinaryCodec.WriteGuid(writer, owner);
        writer.Write(SourceId);
        writer.Write(TargetId);
        Write(Sections);
        Write(Positions);
        if (DestinationDigest is not null) writer.Write(Convert.FromHexString(DestinationDigest));
        writer.Flush();
        return stream.ToArray();

        void Write(IReadOnlyList<Edge> edges)
        {
            writer.Write(edges.Count);
            foreach (var edge in edges)
            {
                writer.Write(edge.Source);
                writer.Write(edge.Target);
            }
        }
    }

    internal static SqlKpCopyReceiptMap Decode(byte[] payload, SqlWriteIntent intent, string nonce, long expectedSource)
    {
        var epoch = RequireIdentity(intent, nonce, out var owner);
        if (payload.Length is < FixedBytes or > MaxBytes) throw Invalid();
        using var stream = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(stream);
        var version = reader.ReadInt32();
        if (version is not (Version or DestinationVersion)) throw Invalid();
        stream.Position = 0;
        if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, version, intent.OperationId, intent.ClientSessionId,
                epoch, intent.RequestFingerprint) || SqlWriteBinaryCodec.ReadGuid(reader) != owner ||
            reader.ReadInt64() != expectedSource)
            throw Invalid();
        var target = reader.ReadInt64();
        var sections = Read(SqlKpCopySourceSnapshot.MaxSystems);
        var positions = Read(SqlKpCopySourceSnapshot.MaxPositions);
        if (stream.Length - stream.Position != (version == DestinationVersion ? DigestBytes : 0)) throw Invalid();
        return new(expectedSource, target, sections, positions,
            version == DestinationVersion ? Convert.ToHexString(reader.ReadBytes(DigestBytes)) : null);

        Edge[] Read(int max)
        {
            if (stream.Length - stream.Position < sizeof(int)) throw Invalid();
            var count = reader.ReadInt32();
            if (count < 0 || count > max || stream.Length - stream.Position < count * 16L) throw Invalid();
            var result = new Edge[count];
            long previous = 0;
            for (var i = 0; i < count; i++)
            {
                var oldId = reader.ReadInt64();
                if (oldId <= previous) throw Invalid();
                previous = oldId;
                result[i] = new(oldId, reader.ReadInt64());
            }
            return result;
        }
    }

    internal static byte[] ReadStored(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return ReadPayload(conn, tx, intent, token);
    }

    internal static byte[] ReadForUndo(SqlConnection conn, SqlTransaction tx, SqlWriteIntent forward) =>
        ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Serializable &&
        forward.Kind==SqlKpCopyCommand.FixtureKind ? ReadPayload(conn,tx,forward,default) : throw Invalid();

    internal static byte[] ReadSystemUndo(SqlConnection conn, SqlTransaction tx, SqlWriteIntent forward) =>
        ReferenceEquals(tx.Connection, conn) &&
        tx.IsolationLevel == IsolationLevel.ReadCommitted && forward.Kind == SqlSystemCopyCommand.FixtureKind
            ? ReadPayload(conn, tx, forward, default) : throw Invalid();

    private static byte[] ReadPayload(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, CancellationToken token)
    {
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token)) throw Invalid();
        // Both reads stay in the same admitted Snapshot/Serializable transaction. Check size before
        // allocating or transporting the LOB on lost-response reconciliation.
        using var cmd = new SqlCommand("""
            SELECT DATALENGTH(generated_identity) FROM dbo.gmc_write_operations
            WHERE operation_id=@operation AND client_session_id=@session
                AND request_hash=@hash AND receipt_version=1 AND outcome=1;
            """, conn, tx);
        cmd.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = intent.OperationId;
        cmd.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = intent.ClientSessionId;
        cmd.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(intent.RequestFingerprint);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        var length = SqlReadCancellation.Scalar(cmd, token);
        if (length is not long bytes || bytes is < FixedBytes or > MaxBytes) throw Invalid();
        return SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), (int)bytes, token) ?? throw Invalid();
    }

    private static Guid RequireIdentity(SqlWriteIntent intent, string nonce, out Guid owner)
    {
        if (intent.Kind is not (SqlKpCopyCommand.FixtureKind or SqlSystemCopyCommand.FixtureKind) || intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !Guid.TryParseExact(nonce, "N", out owner))
            throw Invalid();
        return epoch;
    }

    private static InvalidDataException Invalid() => new("Некорректная точная карта копирования КП.");
}
