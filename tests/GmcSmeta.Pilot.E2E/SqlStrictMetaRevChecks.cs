using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlStrictMetaRevChecks
{
    // Packaged control: deliberately attempt a read only, never disable the guard.
    // The control report is separate from application defects.
    internal static int RunPackagedControl()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS") ?? throw new InvalidOperationException("Explicit fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        var output = Environment.GetEnvironmentVariable("GMC_S01_SQL_EVIDENCE")
            ?? throw new InvalidOperationException("Explicit evidence path required.");
        using var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce);
        var failure = "";
        var caught = false;
        int enabled = 0;
        try
        {
            using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
            using var tx = conn.BeginTransaction();
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            using var schema = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'", conn, tx);
            if (!Equals(schema.ExecuteScalar(), "32")) throw new InvalidOperationException("Unexpected schema");
            using var registry = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1", conn, tx);
            enabled = (int)registry.ExecuteScalar()!;
            if (enabled != SqlWriteProtocolAdmission.Fixture32Kinds.Count() + 2)
                throw new InvalidOperationException("Full diagnostic adapter registry is not enabled");
            using var blockedRead = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'", conn, tx);
            try { blockedRead.ExecuteScalar(); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(SqlStrictMetaRevGuard.Error, StringComparison.Ordinal))
            { caught = true; }
            if (!caught) throw new InvalidOperationException("Guard did not stop deliberate revision read");
            tx.Rollback();
        }
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; }
        var blocked = File.Exists(guard.ReportPath) ? File.ReadLines(guard.ReportPath).Count() : 0;
        var pass = caught && blocked == 1 && failure.Length == 0;
        File.WriteAllText(output, System.Text.Json.JsonSerializer.Serialize(new
        {
            Status = pass ? "PASS" : "FAIL", Failure = failure, Blocked = blocked,
            StrictReportPath = guard.ReportPath, EnabledAdapters = enabled
        }));
        return pass ? 0 : 1;
    }

    internal static int Run()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS") ?? throw new InvalidOperationException("Explicit fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using (var tx = connection.BeginTransaction())
        { SqlWriteClientAdmission.RequireOwnedFixture(connection, tx, nonce); tx.Rollback(); }
        using var before = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'", connection);
        var original = before.ExecuteScalar();
        string reportPath;
        using (var strict = SqlStrictMetaRevGuard.BeginOwned(cs, nonce))
        {
            reportPath = strict.ReportPath;
            using var schema = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'", connection);
            if (!Equals(schema.ExecuteScalar(), "32")) throw new InvalidOperationException("Schema read changed");
            SqlStrictOwnedNoteChecks.Roundtrip(cs, nonce, connection);
            void Block(SqlCommand command, bool async)
            {
                try
                {
                    if (async) command.ExecuteNonQueryAsync().GetAwaiter().GetResult();
                    else command.ExecuteNonQuery();
                    throw new Exception("Forbidden SQL executed");
                }
                catch (InvalidOperationException ex) when (ex.Message.StartsWith(SqlStrictMetaRevGuard.Error, StringComparison.Ordinal)) { }
            }
            Block(before, false);
            using var write = new SqlCommand("UPDATE dbo.meta SET [value]=N'STRICT_MUST_NOT_EXECUTE' WHERE [key]=@key", connection);
            write.Parameters.AddWithValue("@key", "rev");
            Block(write, false);
            Block(write, true);
            using var batch = new SqlCommand("UPDATE dbo.objects SET name=N'STRICT_MUST_NOT_EXECUTE'; SELECT * FROM dbo.meta", connection);
            Block(batch, false);
            using var reader = new SqlCommand("SELECT * FROM dbo.meta", connection);
            try { using var result = reader.ExecuteReaderAsync().GetAwaiter().GetResult(); throw new Exception("Forbidden reader executed"); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith(SqlStrictMetaRevGuard.Error, StringComparison.Ordinal)) { }
        }
        if (!Equals(original, before.ExecuteScalar())) throw new Exception("Blocked write changed revision");
        using var untouched = new SqlCommand("SELECT COUNT(*) FROM dbo.objects WHERE name=N'STRICT_MUST_NOT_EXECUTE'", connection);
        if (!Equals(untouched.ExecuteScalar(), 0)) throw new Exception("Blocked batch partially executed");
        if (File.ReadAllLines(reportPath).Length != 5) throw new Exception("Missing blocking reports");
        Console.WriteLine("PASS strict sync/async/reader/batch pre-execution block; schema and scoped note save/readback/restore allowed; revision and object unchanged; 5 reports");
        Console.WriteLine("Report: " + reportPath);
        return 0;
    }
}
