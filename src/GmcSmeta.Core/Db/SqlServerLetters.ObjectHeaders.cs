using System.Data;
using System.Globalization;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    internal sealed record ObjectLetterHeader(string Number, string Date, string Subject, string Recipient, string Status,
        string ObjectName = "")
    {
        internal CardKey? Key { get; init; }
    }

    internal sealed record CardKey(Guid LetterId, long Revision, long ObjectId, long? DocumentFilter,
        long? BoundObject, long? BoundContract);

    internal static ObjectLetterHeader ReadHeader(DbDataReader reader) =>
        new(reader.GetString(0), reader.GetDateTime(1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            reader.GetString(2), reader.GetString(3), reader.GetString(4));

    // Letters carry their owner in JSON, not in object_name (which is neither unique nor current).
    // For historical contract-only letters resolve the contract in this same snapshot.
    // Reject duplicate/malformed IDs rather than falling back to an unrelated owner.
    private const string LetterOwnerJsonSql = """
        CROSS APPLY (
          SELECT COUNT(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 THEN 1 END) AS objects,
                 COUNT(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 THEN 1 END) AS contracts,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 THEN j.type END) AS objectType,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 AND j.type=2 THEN TRY_CONVERT(bigint,j.value) END) AS objectId,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 THEN j.type END) AS contractType,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 AND j.type=2 THEN TRY_CONVERT(bigint,j.value) END) AS contractId
          FROM OPENJSON(CASE WHEN ISJSON(l.payload_json)=1 THEN l.payload_json ELSE N'{}' END) AS j
        ) AS owner
        """;

    private const string FromObjectLetters = """
        FROM dbo.gmc_letters AS l
        """ + "\n" + LetterOwnerJsonSql + "\n" + """
        WHERE owner.objects<=1 AND owner.contracts<=1
          AND (@document IS NULL OR owner.contractId=@document)
          AND EXISTS(SELECT 1 FROM dbo.objects AS o WHERE o.id=@object AND o.archived=0)
          AND (owner.objectId=@object OR ISNULL(owner.objectType,0)=0)
          AND (owner.objectId=@object OR owner.contractId IS NOT NULL)
          AND (ISNULL(owner.contractType,0)=0 OR EXISTS(
                 SELECT 1 FROM dbo.contracts AS c WHERE c.id=owner.contractId AND c.object_id=@object
                   AND (@document IS NULL OR (c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND c.stage_rest=0))))
        """;

    internal const string ObjectHeaderSql = """
        SELECT TOP (201) l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status
          ,l.id,l.revision,owner.objectId,owner.contractId
        """ + "\n" + FromObjectLetters + "\nORDER BY l.updated_utc DESC,l.id DESC;";

    // Resolve the same JSON owner once per letter. Join only to the current
    // SQL objects already admitted by the shell's complete navigation.
    internal const string AccessibleObjectHeaderSql = """
        SELECT l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status,o.name
          ,l.id,l.revision,owner.objectId,owner.contractId,o.id
        FROM dbo.gmc_letters AS l
        """ + "\n" + LetterOwnerJsonSql + "\n" + """
        LEFT JOIN dbo.contracts AS c ON c.id=owner.contractId
        JOIN dbo.objects AS o ON o.id=COALESCE(owner.objectId,c.object_id) AND o.archived=0
        WHERE owner.objects<=1 AND owner.contracts<=1
          AND (owner.objectId=o.id OR ISNULL(owner.objectType,0)=0)
          AND (owner.objectId=o.id OR owner.contractId IS NOT NULL)
          AND (ISNULL(owner.contractType,0)=0 OR c.object_id=o.id)
          AND EXISTS(SELECT 1 FROM OPENJSON(@accessible) AS allowed
                     WHERE allowed.type=2 AND TRY_CONVERT(int,allowed.[value])=o.id)
        ORDER BY l.updated_utc DESC,l.id DESC;
        """;

    internal static Task<(List<ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)> AccessibleObjectHeadersAsync(
        string connection, string nonce, SqlWriteFeedCursor displayed, IReadOnlyList<int> activeObjectIds, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        if (displayed.IsPartial || activeObjectIds.Any(id => id <= 0))
            throw new SqlWriteDependencyException("Не подтверждён список доступных объектов.");
        var ids = activeObjectIds.Distinct().ToArray();
        return ReadHeadersAsync(connection, nonce, displayed, objectId: null, accessible: ids, token: token);
    }

    internal static Task<(List<ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)> ObjectHeadersAsync(
        string connection, string nonce, SqlWriteFeedCursor displayed, long objectId, CancellationToken token, long? documentId = null,
        Action<DraftCreateOwner?>? offer = null)
    {
        if (objectId <= 0) throw new ArgumentOutOfRangeException(nameof(objectId));
        if (documentId is <= 0) throw new ArgumentOutOfRangeException(nameof(documentId));
        return ReadHeadersAsync(connection, nonce, displayed, objectId, accessible: null, token: token, documentId: documentId, offer: offer);
    }

    private static Task<(List<ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)> ReadHeadersAsync(
        string connection, string nonce, SqlWriteFeedCursor displayed, long? objectId, int[]? accessible,
        CancellationToken token, long? documentId = null, Action<DraftCreateOwner?>? offer = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            // Only a bound document can offer first-draft creation. Other lists remain read-only.
            offer?.Invoke(null);
            if (offer is not null && objectId is long obj && documentId is long doc && SqlRuntimeAdmission.GuidReaderReady)
            {
                var kinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
                if (kinds.Contains(DraftCreateCommand.FixtureKind) && kinds.Contains(DraftCommand.FixtureKind))
                {
                    try { offer(ReadDraftCreationOffer(conn,tx,obj,doc,ct)); }
                    // Optional creation must not hide an otherwise readable header list on an older native fixture.
                    catch (SqlWriteDependencyException) { }
                    catch (SqlException ex) when (ex.Number is 207 or 208 or 229 or 8622) { }
                }
            }
            var rows = new List<ObjectLetterHeader>();
            if (accessible is { Length: 0 }) return (rows, false, cursor);
            using var cmd = new SqlCommand(objectId.HasValue ? ObjectHeaderSql : AccessibleObjectHeaderSql, conn, tx);
            if (objectId is long id)
            {
                cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = id;
                cmd.Parameters.Add("@document", SqlDbType.BigInt).Value = (object?)documentId ?? DBNull.Value;
            }
            else
                cmd.Parameters.Add("@accessible", SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(accessible);
            using var reader = cmd.ExecuteReaderAsync(ct).GetAwaiter().GetResult();
            while (reader.ReadAsync(ct).GetAwaiter().GetResult())
            {
                var header = ReadHeader(reader);
                var keyIndex = objectId.HasValue ? 5 : 6;
                rows.Add(header with {
                    ObjectName = objectId.HasValue ? "" : reader.GetString(5),
                    Key = new(reader.GetGuid(keyIndex), SqlInteger.ReadInt64(reader, keyIndex + 1),
                        objectId ?? SqlInteger.ReadInt64(reader, keyIndex + 4), documentId,
                        reader.IsDBNull(keyIndex + 2) ? null : SqlInteger.ReadInt64(reader, keyIndex + 2),
                        reader.IsDBNull(keyIndex + 3) ? null : SqlInteger.ReadInt64(reader, keyIndex + 3))
                });
            }
            var more = objectId.HasValue && rows.Count > 200;
            if (more) rows.RemoveAt(200);
            return (rows, more, cursor);
        }, token);
}
