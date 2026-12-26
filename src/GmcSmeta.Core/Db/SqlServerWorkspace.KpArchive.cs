using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Store only the archive marker in the existing SQL metadata table. No move,
    // copy, change of identity, signature, estimate data or legal links.
    private static string KpArchiveKey(long id) =>
        "gmc_kp_archived:" + id.ToString(CultureInfo.InvariantCulture);

    // For queries already joining dbo.contracts AS c, fold the marker
    // check into the existing locked read. Preserve the NULL semantics of
    // IsKpArchived, and take the same range lock on the marker key.
    internal const string KpArchiveExistsForContractSql =
        "EXISTS (SELECT 1 FROM dbo.meta AS km WITH (HOLDLOCK)" + KpArchiveMarkerFilterSql;

    // Use this form only in an already-admitted versioned read.
    internal const string KpArchiveExistsInSnapshotSql =
        "EXISTS (SELECT 1 FROM dbo.meta AS km" + KpArchiveMarkerFilterSql;

    private const string KpArchiveMarkerFilterSql =
        " WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)";

    internal static bool IsKpArchived(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WITH (HOLDLOCK) WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = KpArchiveKey(id);
        return cmd.ExecuteScalar() is not null and not DBNull;
    }

    internal static void RequireKpActive(SqlConnection conn, SqlTransaction tx, long id)
    {
        if (IsKpArchived(conn, tx, id))
            throw new InvalidOperationException("КП в архиве. Сначала верните его в работу.");
    }

    public static bool SetKpArchived(string connectionString, long documentId, bool archived, string expectedRevision,
        KpArchiveScope? original = null) =>
        SetKpArchived(connectionString, documentId, archived, expectedRevision, out _, original);

    internal static bool SetKpArchived(string connectionString, long documentId, bool archived, string expectedRevision,
        out string? confirmedMarker, KpArchiveScope? original)
    {
        confirmedMarker = null;
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        if (original is null) CheckRevision(conn, tx, expectedRevision);
        else
        {
            LockHeaderRevision(conn, tx, expectedRevision, original.Revision);
            if (original.Document.Id != documentId)
                throw new DBConcurrencyException("Исходный снимок относится к другому КП.");
            RequireOriginalDocumentMetadata(conn, tx, original.Document);
        }

        // The metadata comparison above already checked whether the legal
        // columns exist. Only legacy callers without a snapshot need a probe.
        var legalEnabled = original is null ? SqlServerAgreements.Enabled(conn, tx) : original.Document.LegalIdentity is not null;
        var before = ReadKpArchiveState(conn, tx, documentId, archived, legalEnabled);
        if ((before.Marker is not null) == archived) return false;

        // A historical NULL marker means active, just like IsKpArchived.
        // Reuse its key instead of attempting a conflicting INSERT.
        var marker = archived ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
        ApplyKpArchiveMarker(conn, tx, documentId, archived, marker, before);
        BumpRevision(conn, tx);

        // Audit/metadata triggers can alter the marker after DML. Prove the
        // persisted owner, eligibility and exact value before acknowledging it.
        var after = ReadKpArchiveState(conn, tx, documentId, archived, legalEnabled);
        if (after != (before with { MarkerExists = archived, Marker = marker, Header = after.Header }) ||
            !before.Header.SequenceEqual(after.Header))
            throw new DBConcurrencyException("Состояние КП изменилось при архивировании.");
        tx.Commit();
        confirmedMarker = after.Marker;
        return true;
    }

    // The caller owns admission, locked preimage, terminal postimage and commit.
    // Marker DML and business audit are shared by both write protocols.
    private static void ApplyKpArchiveMarker(SqlConnection conn, SqlTransaction tx, long documentId,
        bool archived, string? marker, KpArchiveState before)
    {
        int count;
        if (archived && !before.MarkerExists)
            count = InsertArchiveMarker(conn, tx, documentId, marker);
        else
        {
            using var write = new SqlCommand(archived
                ? "UPDATE dbo.meta SET [value]=@date WHERE [key]=@key AND [value] IS NULL"
                : "DELETE dbo.meta WHERE [key]=@key", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = KpArchiveKey(documentId);
            if (marker is not null)
                write.Parameters.Add("@date", SqlDbType.NVarChar, 32).Value = marker;
            count = SqlDmlCount.Execute(write);
        }
        if (count != 1) throw new DBConcurrencyException("Состояние архива изменилось.");
        Log(conn, tx, "contract", documentId, archived ? "archive_kp" : "unarchive_kp",
            before.Name ?? "", documentId, before.ObjectId);
    }

    private sealed record KpArchiveState(long ObjectId, string? Name, string Kind,
        long? StageOf, bool? StageRest, long? BaseContractId, bool? ObjectArchived,
        bool? Locked, bool MarkerExists, string? Marker, SqlWriteValue[] Header);

    private static KpArchiveState ReadKpArchiveState(SqlConnection conn, SqlTransaction tx,
        long documentId, bool archive, bool legalEnabled, bool snapshot = false, long? groupRoot = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentId);
        var key = KpArchiveKey(documentId);
        // Read the marker and owner together, preserving an absent key vs a
        // physical row with NULL. The standalone archive needs the dependent
        // range fence; restoration permits historical dependencies. The group
        // command separately proves every root/child range, in both directions.
        var sql =
            @"SELECT c.object_id,c.name,c.kind,c.stage_of,c.stage_rest,c.base_contract_id,o.archived,
                     km.[key],km.[value],c.locked"
            + (archive && !groupRoot.HasValue
                ? @",CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts d WITH (UPDLOCK,HOLDLOCK)
                    WHERE d.stage_of=@id OR d.base_contract_id=@id) THEN 1 ELSE 0 END"
                : ",0")
            + @",c.number,c.[date],c.company_id,c.[order],c.stage_no,c.kp_phase,c.note,c.form,
                 c.vat_rate,c.smr_mode,c.smr_percent,c.smr_amount,c.transport_amount,c.pnr_amount,
                 c.transport_cost,c.transport_note,c.m2_mode,c.ks_site_part,
                 c.declared_material,c.declared_total,c.stage_sum,c.pnr_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
                 c.source_file,c.source_sheet,c.created_at,c.locked_by,c.locked_at"
            + (legalEnabled ? ",c.agreement_id,c.annex_number" : "")
            + @" FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
                 JOIN dbo.objects o WITH (UPDLOCK,HOLDLOCK) ON o.id=c.object_id
                 OUTER APPLY (SELECT [key],[value] FROM dbo.meta WITH (UPDLOCK,HOLDLOCK) WHERE [key]=@key) km
                 WHERE c.id=@id";
        if (snapshot)
            sql = sql.Replace(" WITH (UPDLOCK,HOLDLOCK)", "", StringComparison.Ordinal);
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = key;
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(2) || r.GetString(2) != "kp" ||
            (r.IsDBNull(3) ? (long?)null : SqlInteger.RequireInt64(r.GetValue(3))) !=
                (documentId == groupRoot ? null : groupRoot) ||
            ((!groupRoot.HasValue || documentId == groupRoot) &&
                !r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4))))
            throw new InvalidOperationException("Архивировать отдельно можно только самостоятельное КП.");
        if (!r.IsDBNull(6) && Convert.ToBoolean(r.GetValue(6)))
            throw new InvalidOperationException("Папка в архиве. Сначала верните папку в работу.");
        if ((archive || groupRoot.HasValue) && !r.IsDBNull(5))
            throw new InvalidOperationException("КП связано с другим документом. Отдельное архивирование недоступно.");
        if (r.GetInt32(10) != 0)
            throw new InvalidOperationException("У КП есть связанные этапы или документы. Отдельное архивирование пока недоступно.");
        // The indexed lookup uses database collation; its returned native key
        // must still match exactly, including case and trailing spaces.
        if (!r.IsDBNull(7) && !StringComparer.Ordinal.Equals(r.GetString(7), key))
            throw new DBConcurrencyException("Не подтверждён точный ключ архива КП.");
        // Capture existing header fields in the same query. Never compare a
        // normalized display value or decimal-rounded financial projection.
        var header = DecodeKpArchiveHeader(r, legalEnabled);
        var state = new KpArchiveState(SqlInteger.RequireInt64(r.GetValue(0)),
            r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2),
            r.IsDBNull(3) ? null : SqlInteger.RequireInt64(r.GetValue(3)),
            r.IsDBNull(4) ? null : Convert.ToBoolean(r.GetValue(4)),
            r.IsDBNull(5) ? null : SqlInteger.RequireInt64(r.GetValue(5)),
            r.IsDBNull(6) ? null : Convert.ToBoolean(r.GetValue(6)),
            r.IsDBNull(9) ? null : Convert.ToBoolean(r.GetValue(9)),
            !r.IsDBNull(7), r.IsDBNull(8) ? null : r.GetString(8), header);
        if (r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначное состояние архива КП.");
        return state;
    }

    internal static SqlWriteValue[] DecodeKpArchiveHeader(IDataRecord row, bool legalEnabled)
    {
        const int offset = 11;
        var count = legalEnabled ? 32 : 30;
        if (row.FieldCount != offset + count)
            throw new DBConcurrencyException("Не подтверждён состав реквизитов архива КП.");
        var header = new SqlWriteValue[count];
        for (var i = 0; i < header.Length; i++)
            header[i] = SqlWriteValue.From(row.IsDBNull(i + offset) ? null : row.GetValue(i + offset));
        return header;
    }

}
