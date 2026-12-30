using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Names from the shared supplier directory; no financial rows are read.</summary>
public static class SqlServerSuppliers
{
    public static IReadOnlyList<string> ReadNames(string connectionString)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        using var command = new SqlCommand("SELECT DISTINCT name FROM dbo.suppliers WHERE LTRIM(RTRIM(name))<>N'' ORDER BY name", conn);
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0).Trim());
        return names;
    }

    internal readonly record struct Identity(long Id, string Name);
    internal const int NameLimit = 255;

    internal static string FindByNameSql(string projection, bool seek = false) =>
        "SELECT TOP(1) " + projection + " FROM dbo.suppliers WITH(UPDLOCK,HOLDLOCK" +
        (seek ? ",FORCESEEK" : "") + ") WHERE name=@name";

    internal static string InsertSql(string output) =>
        "INSERT dbo.suppliers(name, note) OUTPUT " + output + " VALUES(@name, N'')";

    internal const string ReviewedNameKeyPredicate = """
        EXISTS(SELECT 1 FROM sys.indexes i
                JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1
                JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.suppliers',N'U') AND i.type IN (1,2)
                  AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                  AND i.ignore_dup_key=0 AND col.name=N'name' AND col.system_type_id=TYPE_ID(N'nvarchar')
                  AND col.max_length=510 AND col.is_nullable=0
                  AND NOT EXISTS(SELECT 1 FROM sys.index_columns tail WHERE tail.object_id=i.object_id
                      AND tail.index_id=i.index_id AND tail.key_ordinal>1))
        """;

    // Match legacy Trim + native collation semantics; only the scoped path
    // needs the exact stored name and an OUTPUT target legal with triggers.
    internal static Identity? FindScoped(SqlConnection conn, SqlTransaction tx, string name)
    {
        using var command = new SqlCommand("IF NOT "+ReviewedNameKeyPredicate+
            " THROW 51006,'Native unique supplier name key is required',1; "+
            FindByNameSql("id,name",seek:true),conn,tx);
        command.Parameters.Add("@name", SqlDbType.NVarChar, NameLimit).Value = name;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                var found = new Identity(SqlInteger.ReadInt64(reader, 0), reader.GetString(1));
                if (found.Id <= 0 || reader.Read() || reader.NextResult())
                    throw new InvalidDataException("Нет точного ID и имени поставщика.");
                return found;
            }
            if (reader.NextResult())
                throw new InvalidDataException("Неожиданный результат поиска поставщика.");
        }
        return null;
    }

    internal static Identity ReuseOrCreateScoped(SqlConnection conn, SqlTransaction tx, string name,
        bool matchOriginal = false, Identity? expected = null)
    {
        var current = FindScoped(conn, tx, name);
        if (matchOriginal && current != expected)
            throw new SqlWriteDependencyException("Supplier directory key changed after workbook preflight.");
        if (current is {} existing) return existing;
        return InsertScoped(conn,tx,name);
    }

    // Separate directory creation refuses any existing native collation key;
    // it must not claim another supplier's ID as a newly created row.
    internal static Identity CreateOnlyScoped(SqlConnection conn,SqlTransaction tx,string name)
    {
        if (FindScoped(conn,tx,name) is not null)
            throw new SqlWriteDependencyException("A supplier with the same name already exists.");
        return InsertScoped(conn,tx,name);
    }

    private static Identity InsertScoped(SqlConnection conn,SqlTransaction tx,string name)
    {
        using var command = new SqlCommand("DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY); " +
            InsertSql("inserted.id INTO @created") + "; SELECT id FROM @created;", conn, tx);
        command.Parameters.Add("@name", SqlDbType.NVarChar, NameLimit).Value = name;
        using var created = command.ExecuteReader();
        if (!created.Read()) throw new InvalidDataException("Нет ID созданного поставщика.");
        var id = created.GetInt64(0);
        if (id <= 0 || created.Read() || created.NextResult())
            throw new InvalidDataException("Нет точного ID созданного поставщика.");
        return new(id, name);
    }
}
