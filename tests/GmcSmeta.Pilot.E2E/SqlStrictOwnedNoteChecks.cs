using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Strict-only synthetic note roundtrip; no deliberate revision reads or control failures.</summary>
internal static class SqlStrictOwnedNoteChecks
{
    internal static int Run()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS") ?? throw new InvalidOperationException("Explicit fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        var index = Environment.GetEnvironmentVariable("GMC_S01_SQL_DOCUMENT_INDEX");
        if (index is not ("0" or "1")) throw new InvalidOperationException("Explicit document index required.");
        using var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce);
        return Evidence(guard, () =>
        {
            using var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
            var ids = new List<long>();
            using (var tx = connection.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(connection, tx, nonce);
                using var command = new SqlCommand("SELECT TOP(3) id FROM dbo.contracts ORDER BY id", connection, tx);
                using (var reader = command.ExecuteReader())
                    while (reader.Read()) ids.Add(SqlInteger.ReadInt64(reader, 0));
                if (ids.Count != 2) throw new InvalidOperationException("Exact two-document fixture required.");
                tx.Commit();
            }
            Roundtrip(cs, nonce, connection, ids[int.Parse(index)]);
        });
    }

    internal static int Evidence(SqlStrictMetaRevGuard guard, Action run)
    {
        var output = Environment.GetEnvironmentVariable("GMC_S01_SQL_EVIDENCE")
            ?? throw new InvalidOperationException("Explicit evidence path required.");
        var failure = "";
        try { run(); }
        catch (Exception ex) { failure = ex.GetType().Name; Console.Error.WriteLine(failure); }
        var blocked = File.Exists(guard.ReportPath) ? File.ReadLines(guard.ReportPath).Count() : 0;
        var pass = failure.Length == 0 && blocked == 0;
        File.WriteAllText(output, JsonSerializer.Serialize(new { Status = pass ? "PASS" : "FAIL",
            Failure = failure, Blocked = blocked, StrictReportPath = guard.ReportPath }));
        return pass ? 0 : 1;
    }

    internal static void Roundtrip(string cs, string nonce, SqlConnection connection, long? documentId = null)
    {
        using var target = new SqlCommand("""
            SELECT TOP(1) sy.contract_id,p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.parent_id IS NULL AND (@document IS NULL OR sy.contract_id=@document) ORDER BY p.id
            """, connection);
        target.Parameters.Add("@document", System.Data.SqlDbType.BigInt).Value = (object?)documentId ?? DBNull.Value;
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
    }
}
