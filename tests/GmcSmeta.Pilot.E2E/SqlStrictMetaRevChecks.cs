using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlStrictMetaRevChecks
{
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
            using var target = new SqlCommand("SELECT TOP(1) sy.contract_id,p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.parent_id IS NULL ORDER BY p.id", connection);
            long document, position;
            using (var row = target.ExecuteReader())
            { if (!row.Read()) throw new Exception("Missing note target"); document = row.GetInt64(0); position = row.GetInt64(1); }
            var baseline = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(document, position)]).Single();
            var oldNote = (string)baseline.OriginalNote.Value!;
            var session = Guid.NewGuid();
            void SaveNote(SqlNoteWriteBaseline basis, string text)
            {
                var command = SqlSchema32NoteCommand.Create(nonce, basis, Guid.NewGuid(), session, text);
                var result = SqlWriteExecutor.Execute(cs, command.Intent, command);
                if (!SqlWriteReceipt.IsConfirmed(session, command.Intent, result))
                    throw new Exception("Scoped note not confirmed; inspect fixture, no retry");
            }
            SaveNote(baseline, "S01 strict smoke");
            var saved = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(document, position)]).Single();
            if (!Equals(saved.OriginalNote.Value, "S01 strict smoke")) throw new Exception("Scoped readback changed");
            SaveNote(saved, oldNote);
            if (!Equals(SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(document, position)]).Single().OriginalNote.Value, oldNote))
                throw new Exception("Scoped original not restored");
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
