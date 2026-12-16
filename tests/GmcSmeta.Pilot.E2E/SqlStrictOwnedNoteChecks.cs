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
                using var command = new SqlCommand("SELECT TOP(3) id FROM dbo.contracts WHERE kind=N'kp' AND stage_of IS NULL AND number IN (N'R66 isolated draft 0',N'R66 isolated draft 1') ORDER BY number,id", connection, tx);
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
        catch (Exception ex) { failure = ex.GetType().Name + ": " + ex.Message; Console.Error.WriteLine(failure); }
        var blocked = File.Exists(guard.ReportPath) ? File.ReadLines(guard.ReportPath).Count() : 0;
        var pass = failure.Length == 0 && blocked == 0;
        var status = blocked > 0 ? "META_REV_BLOCKED" : pass ? "PASS" :
            failure.StartsWith(nameof(StrictFunctionUnavailableException) + ":", StringComparison.Ordinal)
                ? "FUNCTION_UNAVAILABLE" : "OTHER_FAILURE";
        File.WriteAllText(output, JsonSerializer.Serialize(new { Status = status,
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
        var oldNote = baseline.OriginalNote.Value;
        var session = Guid.NewGuid();
        var peerSession = Guid.NewGuid();
        var newNote = "S01 strict " + Guid.NewGuid().ToString("N");
        SqlWriteExecutionResult ExecuteConfirmed(SqlSchema32NoteCommand command)
        {
            var result = SqlWriteExecutor.Execute(cs, command.Intent, command);
            if (!SqlWriteReceipt.IsConfirmed(session, command.Intent, result))
                throw new Exception("Scoped note not confirmed; inspect fixture, no retry");
            return result;
        }
        void AssertNote(object? expected, string step)
        {
            var actual = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(document, position)]).Single().OriginalNote.Value;
            if (!Equals(actual, expected)) throw new InvalidOperationException("Note readback mismatch: " + step);
        }
        // Both sessions capture the same original; a later stale edit must not
        // overwrite the first confirmed save. No intentional meta.rev access.
        var save = SqlSchema32NoteCommand.Create(nonce, baseline, Guid.NewGuid(), session, newNote);
        var stale = SqlSchema32NoteCommand.Create(nonce, baseline, Guid.NewGuid(), peerSession, newNote + "-peer");
        var saved = ExecuteConfirmed(save);
        AssertNote(newNote, "save");
        var rejected = SqlWriteExecutor.Execute(cs, stale.Intent, stale);
        if (!SqlWriteReceipt.IsConfirmedNonApplication(peerSession, stale.Intent, rejected, journalOnly: false) ||
            rejected.State != SqlWriteExecutionState.Rejected || rejected.Conflict is null)
            throw new InvalidOperationException("Stale peer edit was not conclusively rejected; inspect fixture");
        AssertNote(newNote, "conflict");
        // Use the real receipt-derived own history, not a new edit with the old text.
        var undo = save.CreateInverse(session, saved, Guid.NewGuid());
        var undone = ExecuteConfirmed(undo);
        AssertNote(oldNote, "undo");
        var redo = undo.CreateInverse(session, undone, Guid.NewGuid());
        var redone = ExecuteConfirmed(redo);
        AssertNote(newNote, "redo");
        var restore = redo.CreateInverse(session, redone, Guid.NewGuid());
        ExecuteConfirmed(restore);
        AssertNote(oldNote, "restore");
    }
}

// Explicitly observed unavailable capability; not a generic SQL or data failure.
internal sealed class StrictFunctionUnavailableException(string message) : InvalidOperationException(message) { }
