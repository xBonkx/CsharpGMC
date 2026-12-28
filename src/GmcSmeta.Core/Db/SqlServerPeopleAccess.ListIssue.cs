using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    // Same native access_lists owner range used by the empty-object trash proof.
    // No new index family and no unbounded fallback when this optional route is absent.
    internal static string RequireAccessListIssueRange(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (!ReviewedAccessListIssueShape(conn, tx, token))
            throw new SqlWriteDependencyException("Native access-list registration shape is not admitted.");
        var ranges = SqlCatalogFillWorkRanges.IndexNames(conn, tx, SqlEmptyFolderTrashRanges.AccessListOwnerRangeProofSql, token);
        if (!ranges.TryGetValue(1, out var ownerIndex))
            throw new SqlWriteDependencyException("Точный диапазон списков объекта не подготовлен.");
        return ownerIndex;
    }

    internal static bool ReviewedAccessListIssueReadyShape(SqlConnection conn, SqlTransaction tx)
    {
        try { _ = RequireAccessListIssueRange(conn, tx, default); return true; }
        catch (SqlWriteDependencyException) { return false; }
    }

    // Reused by the optional installer and by the writer immediately
    // before native DML. Reject aliases, generated columns and other FK paths.
    internal static bool ReviewedAccessListIssueShape(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        using var command = Command(conn, tx, """
            DECLARE @a int=OBJECT_ID(N'dbo.access_lists',N'U'), @o int=OBJECT_ID(N'dbo.objects',N'U');
            SELECT CASE WHEN @a IS NOT NULL AND @o IS NOT NULL AND
                (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a)=7 AND
                (SELECT COUNT(*) FROM sys.columns WHERE object_id=@a AND user_type_id=system_type_id
                    AND is_computed=0 AND is_hidden=0 AND generated_always_type=0 AND is_nullable=0 AND
                    ((name COLLATE Latin1_General_100_BIN2=N'id' AND system_type_id=TYPE_ID(N'bigint') AND max_length=8 AND is_identity=1) OR
                     (name COLLATE Latin1_General_100_BIN2=N'object_id' AND system_type_id=TYPE_ID(N'bigint') AND max_length=8 AND is_identity=0) OR
                     (name COLLATE Latin1_General_100_BIN2=N'created_at' AND system_type_id IN(TYPE_ID(N'datetime2'),TYPE_ID(N'datetime')) AND is_identity=0) OR
                     (name COLLATE Latin1_General_100_BIN2=N'kind' AND system_type_id=TYPE_ID(N'nvarchar') AND (max_length>=8 OR max_length=-1) AND is_identity=0) OR
                     (name COLLATE Latin1_General_100_BIN2=N'user' AND system_type_id=TYPE_ID(N'nvarchar') AND (max_length>0 OR max_length=-1) AND is_identity=0) OR
                     (name COLLATE Latin1_General_100_BIN2 IN(N'file',N'data') AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=-1 AND is_identity=0)))=7 AND
                EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                    JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE i.object_id=@a AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                    AND k.key_ordinal=1 AND c.name COLLATE Latin1_General_100_BIN2=N'id' AND NOT EXISTS(SELECT 1 FROM sys.index_columns k2
                    WHERE k2.object_id=i.object_id AND k2.index_id=i.index_id AND k2.key_ordinal>1)) AND
                (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id=@a)=1 AND
                EXISTS(SELECT 1 FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
                    JOIN sys.columns a ON a.object_id=k.parent_object_id AND a.column_id=k.parent_column_id
                    JOIN sys.columns o ON o.object_id=k.referenced_object_id AND o.column_id=k.referenced_column_id
                    WHERE f.parent_object_id=@a AND f.referenced_object_id=@o AND f.is_disabled=0 AND f.is_not_trusted=0
                    AND f.is_not_for_replication=0 AND f.delete_referential_action=0 AND f.update_referential_action=0
                    AND a.name COLLATE Latin1_General_100_BIN2=N'object_id' AND o.name COLLATE Latin1_General_100_BIN2=N'id'
                    AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns k2 WHERE k2.constraint_object_id=f.object_id AND k2.constraint_column_id>1))
                THEN 1 ELSE 0 END;
            """);
        using var cancel = SqlReadCancellation.Register(command, token);
        if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(command, token)) != 1 || !ReviewedPersonActiveShape(conn, tx))
            return false;
        // Native active flag and selected car labels must not silently collapse
        // nullable or integer aliases to the same Boolean witness.
        using var cars = Command(conn, tx, """
            DECLARE @c int=OBJECT_ID(N'dbo.cars',N'U');
            SELECT CASE WHEN @c IS NOT NULL AND
                (SELECT COUNT(*) FROM sys.columns WHERE object_id=@c AND user_type_id=system_type_id AND is_computed=0 AND
                    is_hidden=0 AND generated_always_type=0 AND is_nullable=0 AND
                    ((name COLLATE Latin1_General_100_BIN2=N'id' AND system_type_id=TYPE_ID(N'bigint') AND max_length=8) OR
                     (name COLLATE Latin1_General_100_BIN2 IN(N'model',N'plate') AND system_type_id=TYPE_ID(N'nvarchar')) OR
                     (name COLLATE Latin1_General_100_BIN2=N'active' AND system_type_id=TYPE_ID(N'bit') AND max_length=1)))=4 AND
                EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                    JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE i.object_id=@c AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                    AND k.key_ordinal=1 AND c.name COLLATE Latin1_General_100_BIN2=N'id' AND NOT EXISTS(SELECT 1 FROM sys.index_columns k2
                    WHERE k2.object_id=i.object_id AND k2.index_id=i.index_id AND k2.key_ordinal>1)) THEN 1 ELSE 0 END;
            """);
        using var carCancel = SqlReadCancellation.Register(cars, token);
        return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cars, token)) == 1;
    }

    // The existing active toggle reader intentionally returns only flags;
    // issuance additionally witnesses the printed model and plate, in one
    // bounded native query for the selected IDs, never the whole directory.
    internal static Dictionary<long, SqlAccessListIssueCommand.CarWitness> ReadAccessListCarsForUpdate(
        SqlConnection conn, SqlTransaction tx, IReadOnlyCollection<long> ids, CancellationToken token)
    {
        var rows = new Dictionary<long, SqlAccessListIssueCommand.CarWitness>();
        if (ids.Count == 0) return rows;
        using var command = Command(conn, tx, """
            SELECT actual.id,actual.model,actual.plate,actual.active
            FROM dbo.cars actual WITH (UPDLOCK,HOLDLOCK)
            JOIN OPENJSON(@ids) WITH (id bigint 'strict $') wanted ON wanted.id=actual.id;
            """);
        command.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(ids.Order().ToArray());
        using var cancel = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!rows.TryAdd(id, new(new(id, reader.GetString(1), reader.GetString(2)), SqlFlag.Read(reader, 3))))
                throw new InvalidDataException("Duplicate car in list issuance.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected car result set.");
        return rows;
    }

    // Only the generated PK is read after COMMIT; the existing history header
    // and selected-list preview readers remain bounded and separate from writes.
    internal static AccessHistory? ReadAccessListIssueNative(SqlConnection conn, SqlTransaction tx,
        long objectId, long id, bool lockRows, CancellationToken token)
    {
        if (objectId <= 0 || id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        var hint = lockRows ? "WITH (UPDLOCK,HOLDLOCK)" : "";
        using var command = Command(conn, tx, $"""
            SELECT a.id,a.object_id,a.kind,a.created_at,a.[file],a.[user],
                CASE WHEN DATALENGTH(a.[data])<=4194304 THEN a.[data] END
            FROM dbo.access_lists a {hint} JOIN dbo.objects o ON o.id=a.object_id
            WHERE a.id=@id AND a.object_id=@owner AND a.kind=N'list' AND o.archived=0;
            """, ("@id", id), ("@owner", objectId));
        using var cancel = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        if (!reader.Read()) return null;
        // Bounded CASE returns NULL for oversized/corrupt historical data.
        // Treat that as a terminal native mismatch, not a transport failure
        // that would hold a confirmed operation's file lease indefinitely.
        if (reader.IsDBNull(6))
        {
            if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous issued-list row.");
            token.ThrowIfCancellationRequested();
            return null;
        }
        var row = new AccessHistory(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1), reader.GetString(2),
            reader.GetDateTime(3), reader.GetString(4), reader.GetString(5), reader.GetString(6));
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous issued-list row.");
        token.ThrowIfCancellationRequested();
        return row;
    }
}
