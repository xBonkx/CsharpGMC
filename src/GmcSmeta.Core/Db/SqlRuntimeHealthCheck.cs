using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Manual, read-only diagnostics under the application's actual SQL credentials.</summary>
internal static class SqlRuntimeHealthCheck
{
    // Shared effective object-rights check; startup/provisioning can use the same
    // method. The existing schema/guard admission remains the authority for
    // metadata completeness. No grants, impersonation or business-row probes.
    internal static IReadOnlyList<string> MissingPermissions(SqlConnection connection, CancellationToken token)
    {
        using var command = new SqlCommand($"""
            SELECT required.object_name, required.permission_name
            FROM (
              SELECT N'dbo.'+QUOTENAME(t.name) AS object_name, p.permission_name
              FROM sys.tables t CROSS JOIN (VALUES(N'SELECT'),(N'INSERT'),(N'UPDATE'),(N'DELETE')) p(permission_name)
              WHERE {SqlWriteProtocolSchema.BusinessTablePredicate}
              UNION ALL
              SELECT N'dbo.gmc_write_operations',p.permission_name
              FROM (VALUES(N'SELECT'),(N'INSERT'),(N'VIEW CHANGE TRACKING')) p(permission_name)
            ) required
            WHERE ISNULL(HAS_PERMS_BY_NAME(required.object_name,N'OBJECT',required.permission_name),0)<>1
            ORDER BY required.object_name, required.permission_name;
            """, connection) { CommandTimeout = 5 };
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        var missing = new List<string>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            missing.Add(reader.GetString(0) + " — " + reader.GetString(1));
        }
        token.ThrowIfCancellationRequested();
        return missing;
    }

    internal static Task<string> CheckAsync(string? connectionString, string? nonce,
        SqlWriteFeedCursor? displayed, CancellationToken token) => Task.Run(() =>
    {
        var lines = new List<string> { $"Проверка настройки SQL · {DateTime.Now:dd.MM.yyyy HH:mm:ss}" };
        string Finish(bool ready)
        {
            lines.Add("");
            lines.Add(ready ? "Настройка S-01 подтверждена." : "Полная готовность S-01 не подтверждена.");
            lines.Add("Проверка не записывает данные и не меняет права; фактическое сохранение не тестируется.");
            return string.Join(Environment.NewLine, lines);
        }
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            lines.Add("✗ Подключение SQL не настроено.");
            return Finish(false);
        }
        if (nonce is null && SqlRuntimeAdmission.Active)
        {
            lines.Add("✗ Не подтверждена текущая сессия S-01. Повторно откройте программу.");
            return Finish(false);
        }
        var phase = "Подключение SQL";
        try
        {
            token.ThrowIfCancellationRequested();
            var elapsed = Stopwatch.StartNew();
            using var connection = nonce is null
                ? SqlReadCancellation.Open(connectionString, token)
                : SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce, "GMC S-01 health check");
            token.ThrowIfCancellationRequested();
            lines.Add($"✓ Подключение SQL: {elapsed.ElapsedMilliseconds} мс · SQL Server {connection.ServerVersion}");

            phase = "Права текущего пользователя SQL";
            var missing = MissingPermissions(connection, token);
            lines.Add(missing.Count == 0 ? "✓ Проверенные объектные права: чтение, добавление, изменение, удаление и журнал изменений."
                : "✗ Отсутствуют или не видны следующие права текущего пользователя SQL:");
            lines.AddRange(missing.Select(value => "    " + value));

            phase = "Версия базы";
            using (var version = new SqlCommand(SqlServerDatabase.SchemaVersionSql, connection) { CommandTimeout = 5 })
            {
                var value = SqlReadCancellation.Scalar(version, token);
                var schema = int.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out var number)
                    ? number : (int?)null;
                if (schema != SqlSchemaCompatibility.WritableSchemaVersion)
                {
                    lines.Add($"✗ Версия базы: {schema?.ToString() ?? "не определена"}; ожидается {SqlSchemaCompatibility.WritableSchemaVersion}.");
                    return Finish(false);
                }
                lines.Add($"✓ Версия базы: {schema}.");
            }
            if (nonce is null || displayed is null || displayed.IsPartial)
            {
                lines.Add("✗ Полная сессия S-01 не подтверждена; проверка совместной работы недоступна.");
                return Finish(false);
            }

            phase = "Структура, журнал и совместное редактирование S-01";
            using var tx = connection.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(connection, tx, nonce, token);
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(connection, tx, token, displayed);
            lines.Add("✓ Структура и служебные таблицы S-01, Snapshot и поколение журнала проверены штатным допуском.");
            // The common feed deliberately skips CHANGETABLE for an empty window.
            // Probe its permissions even on an idle database, without reading any operations.
            phase = "Чтение журнала изменений (VIEW CHANGE TRACKING)";
            using (var tracking = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM (
                  SELECT TOP (0) ct.operation_id FROM CHANGETABLE(CHANGES dbo.gmc_write_operations,@version) ct
                ) checked_keys;
                """, connection, tx) { CommandTimeout = 5 })
            {
                tracking.Parameters.Add("@version", SqlDbType.BigInt).Value = cursor.Version;
                _ = SqlReadCancellation.Scalar(tracking, token);
            }
            token.ThrowIfCancellationRequested();
            tx.Commit(); // read-only snapshot, no business changes
            lines.Add("✓ Чтение журнала изменений доступно (без чтения операций). ");
            return Finish(missing.Count == 0);
        }
        catch (OperationCanceledException) { throw; }
        catch (SqlException ex)
        {
            token.ThrowIfCancellationRequested();
            lines.Add($"✗ {phase}: ошибка SQL №{ex.Number}. Остальные проверки не завершены.");
            return Finish(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.IO.InvalidDataException)
        {
            token.ThrowIfCancellationRequested();
            lines.Add($"✗ {phase}: штатный допуск не подтверждён. Остальные проверки не завершены.");
            return Finish(false);
        }
    }, token);
}
