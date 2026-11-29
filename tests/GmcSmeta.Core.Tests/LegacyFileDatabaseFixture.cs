using GmcSmeta.Core.Db;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

// Historical compatibility fixture only: never compiled into the application or CLI.
internal static class LegacyFileDatabaseFixture
{
    /// <summary>Открыть файл базы. Каталог создаётся; прагмы — как в Python-версии.</summary>
    private static SqliteConnection Open(string path, bool readOnly = false)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!readOnly && !string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = full,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        };

        var conn = new SqliteConnection(builder.ToString());
        conn.Open();

        if (!readOnly)
        {
            Database.Exec(conn, "PRAGMA journal_mode=DELETE");   // на сетевой шаре WAL нельзя
            Database.Exec(conn, "PRAGMA temp_store=MEMORY");
        }
        Database.Exec(conn, $"PRAGMA busy_timeout={Database.BusyTimeoutMs}");
        Database.Exec(conn, "PRAGMA foreign_keys=ON");
        Database.Exec(conn, $"PRAGMA cache_size={Database.CacheBytes}");
        return conn;
    }

    /// <summary>Open an existing historical reference copy without creating or migrating it.</summary>
    internal static SqliteConnection OpenReadOnly(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("Historical reference copy is missing.", full);
        return Open(full, readOnly: true);
    }

    /// <summary>
    /// Открыть историческую тестовую копию: под замком, проверить версию, при необходимости создать схему,
    /// дополнить колонки и заполнить начальные данные (фирмы, теги), отметить версию программы.
    /// Возвращает уже готовое соединение.
    /// </summary>
    internal static SqliteConnection OpenBase(string path, string appVersion = AppConfig.AppVersion)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var initLock = InitLock.Acquire(full);
        var conn = Open(full);
        try
        {
            if (Database.TableExists(conn, "meta"))
                Database.CheckVersion(conn, appVersion);      // до любой миграции

            Database.EnsureSchema(conn);                      // create_all: недостающие таблицы
            Migrations.AddMissingColumns(conn);      // новые колонки в старых базах
            Seeding.Run(conn);                       // фирмы, теги, логотипы, версия схемы

            Database.StampVersion(conn, appVersion);
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

}

/// <summary>
/// Замок подготовки базы: две копии программы (или двойной клик) не должны создавать
/// таблицы одновременно. Файл создаётся атомарно, как os.O_EXCL в Python-версии.
/// </summary>
internal sealed class InitLock : IDisposable
{
    private const int WaitMs = 60_000;
    private const int StaleMs = 120_000;
    private const int StepMs = 300;

    private readonly string _path;
    private FileStream? _stream;

    public InitLock(string dbPath)
    {
        _path = dbPath + ".init-lock";
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }

    public void Enter()
    {
        var started = Environment.TickCount64;
        while (true)
        {
            try
            {
                _stream = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                return;
            }
            catch (IOException)
            {
                try
                {
                    if (File.Exists(_path) &&
                        DateTime.UtcNow - File.GetLastWriteTimeUtc(_path) > TimeSpan.FromMilliseconds(StaleMs))
                    {
                        File.Delete(_path);      // замок остался от упавшей программы
                        continue;
                    }
                }
                catch (IOException) { continue; }   // владелец уже удалил: пробуем снова

                if (Environment.TickCount64 - started > WaitMs)
                    throw new TimeoutException(
                        "База сейчас подготавливается другой копией программы и не освободилась за минуту.\n" +
                        $"Если программа больше нигде не запущена — удалите файл\n{_path}");

                Thread.Sleep(StepMs);
            }
        }
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _stream = null;
        try { File.Delete(_path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public static IDisposable Acquire(string dbPath)
    {
        var l = new InitLock(dbPath);
        l.Enter();
        return l;
    }
}
