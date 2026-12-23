using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Source-only precondition for a KP copy. Not adapter admission,
/// destination membership/ordering, selected company proof, a receipt or Undo.</summary>
internal static class SqlKpCopySourceSnapshot
{
    internal const int MaxSystems = 384;
    internal const int MaxPositions = 4096;
    internal const long MaxNativeTextBytes = 16 * 1024 * 1024;

    internal sealed record Evidence(string Nonce, long ObjectId, long SourceId,
        SqlWriteFeedCursor Cursor, string NativeDigest, int? FullId = null);

    internal static Task<Evidence> CaptureAsync(string connection, string nonce, long objectId, long sourceId,
        SqlWriteFeedCursor displayed, CancellationToken token = default)
    {
        if (objectId <= 0 || sourceId <= 0 || displayed.IsPartial)
            throw Changed();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(displayed)) throw Changed();
            return CaptureWithinSnapshot(conn, tx, nonce, objectId, sourceId, cursor, ct);
        }, token);
    }

    // Only the admitted writer may call this, inside its existing transaction
    // and after the canonical write scope. Serializable protects the same
    // narrow physical source ranges needed by CopyContractInTransaction.
    internal static void RequireUnchanged(SqlConnection conn, SqlTransaction tx, string nonce,
        Evidence expected, CancellationToken token = default)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Serializable ||
            !StringComparer.Ordinal.Equals(expected.Nonce, nonce) || expected.Cursor.IsPartial ||
            expected.ObjectId <= 0 || expected.SourceId <= 0 ||
            !StringComparer.Ordinal.Equals(expected.NativeDigest,
                Read(conn, tx, expected.ObjectId, expected.SourceId, token, expected.FullId)))
            throw Changed();
    }

    internal static Evidence CaptureWithinSnapshot(SqlConnection conn, SqlTransaction tx, string nonce,
        long objectId, long sourceId, SqlWriteFeedCursor cursor, CancellationToken token, int? fullId = null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (objectId <= 0 || sourceId <= 0 || cursor.IsPartial) throw Changed();
        return new(nonce, objectId, sourceId, cursor, Read(conn, tx, objectId, sourceId, token, fullId), fullId);
    }

    private static string Read(SqlConnection conn, SqlTransaction tx, long objectId, long sourceId, CancellationToken token, int? fullId)
    {
        var native = ReadNative(conn, tx, objectId, sourceId, token, fullId);
        if (fullId is not int full) return native;
        var allocation = SqlServerStages.RestCopyDigest(conn, tx, full, sourceId, token);
        return SqlActSignatureCommand.Digest(new { native, full, allocation });
    }

    private static string ReadNative(SqlConnection conn, SqlTransaction tx, long objectId, long sourceId,
        CancellationToken token, int? fullId)
    {
        // TOP is inside each range read, before the presentation order. FORCESEEK
        // rejects a missing usable range access path instead of broadening the writer.
        using var cmd = new SqlCommand("""
            SELECT c.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(o.name),0)+COALESCE(DATALENGTH(c.kind),0)
                    +COALESCE(DATALENGTH(c.number),0)+COALESCE(DATALENGTH(c.[date]),0)+COALESCE(DATALENGTH(c.name),0)
                    +COALESCE(DATALENGTH(c.smr_mode),0)+COALESCE(DATALENGTH(c.m2_mode),0)+COALESCE(DATALENGTH(c.transport_note),0)
                    +COALESCE(DATALENGTH(c.ks_site_part),0)+COALESCE(DATALENGTH(c.form),0) AS payload_bytes,
                o.name,c.object_id,c.company_id,c.vat_rate,c.kind,c.number,c.[date],c.name,c.smr_mode,
                c.smr_percent,c.smr_amount,c.transport_amount,c.m2_mode,c.pnr_amount,c.transport_cost,
                c.transport_note,c.ks_site_part,c.form,c.discount_percent,c.locked
            FROM dbo.contracts c WITH (FORCESEEK)
            JOIN dbo.objects o WITH (FORCESEEK) ON o.id=c.object_id
            WHERE c.id=@source AND o.id=@object AND o.archived=0
                AND c.kind COLLATE Latin1_General_100_BIN2=N'kp' AND DATALENGTH(c.kind)=DATALENGTH(N'kp')
                AND c.base_contract_id IS NULL AND c.agreement_id IS NULL
                AND ((@parent IS NULL AND c.stage_of IS NULL AND c.stage_rest=0 AND (c.stage_no IS NULL OR c.stage_no=0))
                    OR (c.stage_of=@parent AND c.stage_rest=1 AND c.stage_no>0 AND c.locked=1 AND c.stage_sum IS NULL))
                AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
                -- A migration-era agreement edge still makes the KP non-standalone.
                AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WITH (FORCESEEK) WHERE ml.document_id=c.id)
                AND NOT
            """ + "\n" + SqlServerWorkspace.KpArchiveExistsInSnapshotSql + """
            ;
            SELECT bounded.* FROM (
                SELECT TOP(@systems) sy.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(sy.name),0)
                        +COALESCE(DATALENGTH(sy.heading),0)+COALESCE(DATALENGTH(sy.source_num),0) AS payload_bytes,
                    sy.parent_id,sy.[order],sy.name,sy.heading,sy.smr_amount,sy.source_num
                FROM dbo.systems sy WITH (FORCESEEK) WHERE sy.contract_id=@source
            ) bounded ORDER BY bounded.id;
            SELECT bounded.* FROM (
                SELECT TOP(@positions) p.id,CONVERT(bigint,0)+COALESCE(DATALENGTH(p.num),0)
                        +COALESCE(DATALENGTH(p.basis),0)+COALESCE(DATALENGTH(p.name),0)+COALESCE(DATALENGTH(p.unit),0)
                        +COALESCE(DATALENGTH(p.note),0)+COALESCE(DATALENGTH(p.extra_json),0)
                        +COALESCE(DATALENGTH(p.formulas),0)+COALESCE(DATALENGTH(p.cost_note),0)
                        +COALESCE(DATALENGTH(p.cost_color),0) AS payload_bytes,
                    p.system_id,p.parent_id,p.out_of_kp,p.[order],p.catalog_item_id,p.num,p.basis,p.name,p.unit,
                    p.qty,p.price,p.purchase_price,p.note,p.extra_json,p.source_row,p.formulas,p.area_manual,
                    p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM (SELECT TOP(@systems) id FROM dbo.systems WITH (FORCESEEK) WHERE contract_id=@source) sy
                JOIN dbo.positions p WITH (FORCESEEK) ON p.system_id=sy.id
            ) bounded ORDER BY bounded.id OPTION (FORCE ORDER, LOOP JOIN);
            """, conn, tx);
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)fullId ?? DBNull.Value;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
        cmd.Parameters.Add("@systems", SqlDbType.Int).Value = MaxSystems + 1;
        cmd.Parameters.Add("@positions", SqlDbType.Int).Value = MaxPositions + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        try { return ReadDigest(reader, sourceId, token); }
        catch
        {
            // Do not drain a potentially oversized sequential result after a
            // rejected byte budget or incompatible shape.
            try { cmd.Cancel(); }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException) { }
            throw;
        }
    }

    internal static string ReadDigest(DbDataReader reader, long sourceId, CancellationToken token = default)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1); // shape version, distinct from the SQL write protocol version
        long textBytes = 0;
        if (ReadRows(22, 1, sourceId) != 1 || !reader.NextResult())
            throw Changed();
        ReadRows(8, MaxSystems);
        if (!reader.NextResult()) throw Changed();
        ReadRows(24, MaxPositions);
        if (reader.NextResult()) throw Changed();
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length))));

        int ReadRows(int columns, int limit, long? onlyId = null)
        {
            if (reader.FieldCount != columns) throw Changed();
            writer.Write(columns);
            for (var col = 0; col < columns; col++) writer.Write(reader.GetFieldType(col).Name);
            long previous = 0;
            var count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > limit) throw Changed();
                var id = SqlInteger.RequireInt64(reader.GetValue(0));
                var bytes = SqlInteger.RequireInt64(reader.GetValue(1));
                if (id <= previous || onlyId.HasValue && id != onlyId.Value ||
                    bytes < 0 || bytes > MaxNativeTextBytes - textBytes)
                    throw Changed();
                previous = id;
                textBytes += bytes;
                writer.Write(id);
                for (var col = 2; col < columns; col++)
                    SqlNativeValueWitness.WriteEvidence(writer, reader, col, token);
            }
            writer.Write(0L); // IDs are strictly positive; delimit the next result shape.
            return count;
        }
    }

    private static SqlWriteDependencyException Changed() =>
        new("Не подтверждён неизменный источник копии КП или превышен лимит проверки.");
}
