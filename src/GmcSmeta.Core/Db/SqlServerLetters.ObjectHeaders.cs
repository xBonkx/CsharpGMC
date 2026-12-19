using System.Data;
using System.Globalization;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    internal sealed record ObjectLetterHeader(string Number, string Date, string Subject, string Recipient, string Status);

    internal static ObjectLetterHeader ReadHeader(DbDataReader reader) =>
        new(reader.GetString(0), reader.GetDateTime(1).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            reader.GetString(2), reader.GetString(3), reader.GetString(4));

    // Letters carry their owner in JSON, not in object_name (which is neither unique nor current).
    // For historical contract-only letters resolve the contract in this same snapshot.
    // Reject duplicate/malformed IDs rather than falling back to an unrelated owner.
    internal const string ObjectHeaderSql = """
        SELECT TOP (201) l.outgoing_number,l.letter_date,l.subject,l.recipient,l.status
        FROM dbo.gmc_letters AS l
        CROSS APPLY (
          SELECT COUNT(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 THEN 1 END) AS objects,
                 COUNT(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 THEN 1 END) AS contracts,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 THEN j.type END) AS objectType,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ObjectId' AND DATALENGTH(j.[key])=16 AND j.type=2 THEN TRY_CONVERT(bigint,j.value) END) AS objectId,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 THEN j.type END) AS contractType,
                 MAX(CASE WHEN j.[key] COLLATE Latin1_General_100_CI_AS=N'ContractId' AND DATALENGTH(j.[key])=20 AND j.type=2 THEN TRY_CONVERT(bigint,j.value) END) AS contractId
          FROM OPENJSON(CASE WHEN ISJSON(l.payload_json)=1 THEN l.payload_json ELSE N'{}' END) AS j
        ) AS owner
        WHERE owner.objects<=1 AND owner.contracts<=1
          AND EXISTS(SELECT 1 FROM dbo.objects AS o WHERE o.id=@object AND o.archived=0)
          AND (owner.objectId=@object OR ISNULL(owner.objectType,0)=0)
          AND (owner.objectId=@object OR owner.contractId IS NOT NULL)
          AND (ISNULL(owner.contractType,0)=0 OR EXISTS(
                 SELECT 1 FROM dbo.contracts AS c WHERE c.id=owner.contractId AND c.object_id=@object))
        ORDER BY l.updated_utc DESC,l.id DESC;
        """;

    internal static Task<(List<ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)> ObjectHeadersAsync(
        string connection, string nonce, SqlWriteFeedCursor displayed, long objectId, CancellationToken token)
    {
        if (objectId <= 0) throw new ArgumentOutOfRangeException(nameof(objectId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            using var cmd = new SqlCommand(ObjectHeaderSql, conn, tx);
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            var rows = new List<ObjectLetterHeader>();
            using var reader = cmd.ExecuteReaderAsync(ct).GetAwaiter().GetResult();
            while (reader.ReadAsync(ct).GetAwaiter().GetResult())
                rows.Add(ReadHeader(reader));
            var more = rows.Count > 200;
            if (more) rows.RemoveAt(200);
            return (rows, more, cursor);
        }, token);
    }
}
