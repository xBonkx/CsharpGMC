using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Db;

/// <summary>База открыта более новой версией программы: старым в неё писать нельзя.</summary>
internal sealed class OldProgramException : Exception
{
    public string BaseVersion { get; }
    public string OurVersion { get; }

    public OldProgramException(string baseVersion, string ourVersion)
        : base($"С этой базой уже работает более новая версия программы ({baseVersion}).\n" +
               $"У вас версия {ourVersion} — она устарела.\n\n" +
               "Чтобы не испортить общие данные, старая версия базу не открывает.\n" +
               "Обновите программу на этом компьютере и запустите снова.")
    {
        BaseVersion = baseVersion;
        OurVersion = ourVersion;
    }
}

/// <summary>
/// Historical fixture schema helpers. File opening belongs exclusively to the test assembly.
/// Application and CLI connections use SqlServerDatabase.
/// </summary>
internal static class Database
{
    public const int BusyTimeoutMs = 15_000;
    public const long CacheBytes = -65_536;   // отрицательное = килобайты

    private static readonly string[] IndexSql =
    {
        "CREATE INDEX IF NOT EXISTS ix_change_log_contract ON change_log (contract_id)",
        "CREATE INDEX IF NOT EXISTS ix_change_log_object ON change_log (object_id)",
        "CREATE INDEX IF NOT EXISTS ix_positions_system_id ON positions (system_id)",
        "CREATE INDEX IF NOT EXISTS ix_positions_parent_id ON positions (parent_id)",
        "CREATE INDEX IF NOT EXISTS ix_positions_stage_src ON positions (stage_src)",
    };

    /// <summary>Создать недостающие таблицы и индексы (существующие не трогает).</summary>
    public static void EnsureSchema(SqliteConnection conn)
    {
        foreach (var statement in Schema.CreateSql.Split(';'))
        {
            var sql = statement.Trim();
            if (sql.Length == 0) continue;
            if (sql.StartsWith("CREATE TABLE ", StringComparison.Ordinal))
                sql = "CREATE TABLE IF NOT EXISTS " + sql["CREATE TABLE ".Length..];
            Exec(conn, sql);
        }
        foreach (var sql in IndexSql) Exec(conn, sql);
    }

    /// <summary>Отказать старой программе; ничего не менять.</summary>
    public static void CheckVersion(SqliteConnection conn, string ourVersion)
    {
        var baseVersion = GetMeta(conn, "app_version") ?? "0";
        if (CompareVersions(baseVersion, ourVersion) > 0)
            throw new OldProgramException(baseVersion, ourVersion);

        if (int.TryParse(GetMeta(conn, "schema_version"), out var schema) && schema > Schema.Version)
            throw new OldProgramException(baseVersion, ourVersion);
    }

    public static void StampVersion(SqliteConnection conn, string appVersion) =>
        SetMeta(conn, "app_version", appVersion);

    public static string? GetMeta(SqliteConnection conn, string key)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public static void SetMeta(SqliteConnection conn, string key, string value)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO meta (key, value) VALUES ($k, $v) " +
                          "ON CONFLICT(key) DO UPDATE SET value = excluded.value";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    public static bool TableExists(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n";
        cmd.Parameters.AddWithValue("$n", table);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>
    /// Сравнение версий программ: &lt;0 — a старее b, 0 — равны, &gt;0 — a новее.
    /// Как version_tuple в Python: нечисловая часть считается нулём.
    /// </summary>
    public static int CompareVersions(string a, string b) => VersionTuple(a).CompareTo(VersionTuple(b));

    /// <summary>«0.66.4» → (0, 66, 4); нечисловые части считаются нулём.</summary>
    public static (int, int, int) VersionTuple(string version)
    {
        var parts = (version ?? "0").Split('.');
        int At(int i)
        {
            if (i >= parts.Length) return 0;
            return int.TryParse(parts[i], out var v) ? v : 0;
        }
        return (At(0), At(1), At(2));
    }

    public static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
