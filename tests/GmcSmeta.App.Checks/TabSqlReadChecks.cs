using System.Data;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static class TabSqlReadChecks
{
    // Explicit read-only diagnostics of the known home test database. No DDL,
    // grants, business DML, cache clearing or plan/server configuration changes.
    internal static int Run(string configPath, string exportPath)
    {
        using var config = JsonDocument.Parse(File.ReadAllText(configPath));
        var target = new SqlConnectionStringBuilder(config.RootElement.GetProperty("ConnectionString").GetString());
        if (target.DataSource != "tcp:localhost,1433" ||
            target.InitialCatalog != "GmcSmetaPilot_Test_Agreement_Demo_991f4dfd4362" || !target.IntegratedSecurity)
            throw new InvalidOperationException("Only the explicitly identified home test target is allowed.");
        target.ApplicationName = "GMC tab read-only diagnostic";
        using var connection = new SqlConnection(target.ConnectionString);
        connection.Open();
        SqlRuntimeAdmission.BeginLaunch(target.ConnectionString,
            config.RootElement.GetProperty("Deployment").GetString()!,
            Guid.Parse(config.RootElement.GetProperty("Epoch").GetString()!));
        var coverage = SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate;
        var query = "SELECT CASE WHEN (" + coverage + ") THEN 1 ELSE 0 END;";
        File.WriteAllText(exportPath, query);
        connection.InfoMessage += (_, e) => Console.WriteLine(e.Message);
        using (var statistics = new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;", connection))
            statistics.ExecuteNonQuery();
        for (int i = 0; i < 3; i++)
        {
            using var transaction = connection.BeginTransaction(IsolationLevel.Snapshot);
            using var command = new SqlCommand(query, connection, transaction) { CommandTimeout = 30 };
            var started = Stopwatch.StartNew();
            var result = command.ExecuteScalar();
            Console.WriteLine($"coverage[{i}]={result}, elapsed={started.Elapsed.TotalMilliseconds:F1} ms");
            transaction.Commit();
        }
        for (int i = 0; i < 3; i++)
        {
            using var transaction = connection.BeginTransaction(IsolationLevel.Snapshot);
            var started = Stopwatch.StartNew();
            SqlWriteClientAdmission.RequireOwnedFixture(connection, transaction,
                config.RootElement.GetProperty("Deployment").GetString()!);
            Console.WriteLine($"identity[{i}] elapsed={started.Elapsed.TotalMilliseconds:F1} ms");
            started.Restart();
            var cursor = SqlWriteNotificationFeed.CaptureCursor(connection, transaction,
                requireCompleteGuardCoverage: true);
            Console.WriteLine($"metadata[{i}] epoch={cursor.ProtocolEpoch}, elapsed={started.Elapsed.TotalMilliseconds:F1} ms");
            transaction.Commit();
        }
        using (var statistics = new SqlCommand("SET STATISTICS IO OFF; SET STATISTICS TIME OFF;", connection))
            statistics.ExecuteNonQuery();
        using (var transaction = connection.BeginTransaction(IsolationLevel.Snapshot))
        {
            using var command = new SqlCommand { Connection = connection, Transaction = transaction };
            SqlRuntimeAdmission.AppendWriteAdmission(command);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        Console.WriteLine("PASS trusted full-access SQL user: read identity and write precondition (no business DML)");
        return 0;
    }

}
