using System.Data;
using System.Globalization;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Explicit fresh-owned fixture only. Never enters the baseline/smoke/performance routes.</summary>
internal static class SqlR11FinancialGraphChecks
{
    // Called only during fresh strict provisioning, before protocol DML guards exist.
    internal static void Seed(SqlConnection connection, SqlTransaction transaction)
    {
        using var command = new SqlCommand("""
            DECLARE @kp bigint=(SELECT id FROM dbo.contracts WHERE number=N'S01-DIAG-3' AND stage_of IS NULL);
            IF @kp IS NULL THROW 51007,'Missing exact R11 KP fixture',1;
            INSERT dbo.acts(contract_id,number,[date],signed) VALUES(@kp,N'R11 unsigned','20261217',0),(@kp,N'R11 signed','20261217',1);
            INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                SELECT a.id,p.id,1,p.price,COALESCE(p.work_price,0)
                FROM dbo.acts a JOIN dbo.systems sy ON sy.contract_id=a.contract_id
                JOIN dbo.positions p ON p.system_id=sy.id WHERE a.contract_id=@kp;
            IF @@ROWCOUNT<>6 THROW 51007,'Incomplete R11 act fixture',1;
            UPDATE p SET purchase_price=100,work_cost=100,work_sell=0
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id WHERE c.number IN(N'S01-DIAG-1',N'S01-DIAG-3');
            UPDATE dbo.contracts SET smr_mode=N'pos' WHERE number=N'S01-DIAG-1';
            """, connection, transaction);
        command.ExecuteNonQuery();
    }

    internal static string[] Run(string cs, string nonce, SqlConnection seed, SqlR66PairedController.Target[] targets)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        var outcomes = new List<string>();
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        long Document(string number)
        {
            using var command = new SqlCommand("SELECT id FROM dbo.contracts WHERE number=@number AND stage_of IS NULL", seed);
            command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = number;
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        long First(long owner)
        {
            using var command = new SqlCommand("SELECT MIN(p.id) FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@id AND p.parent_id IS NULL", seed);
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = owner;
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        SqlFinancialGraphOriginal Capture(long owner)
        {
            using var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
            using var transaction = connection.BeginTransaction(IsolationLevel.Snapshot);
            var original = SqlFinancialGraphOriginal.Capture(connection, transaction, owner, nonce);
            transaction.Commit();
            return original;
        }
        SqlWriteExecutionResult Execute(SqlFinancialGraphCommand command)
        {
            var result = SqlWriteExecutor.Execute(cs, command.Intent, command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId, command.Intent, result),
                "R11 graph write rejected: " + result.State + "/" + result.ErrorType + "/" + result.SqlErrorNumber);
            Check(command.MatchesReadback(Capture(command.Original.Identity.ContractId)), "R11 exact persisted readback mismatch.");
            return result;
        }
        void RoundTrip(SqlFinancialGraphCommand command, string name)
        {
            var before = command.Original;
            var result = Execute(command);
            var inverse = command.CreateInverse(command.Intent.ClientSessionId, result, Guid.NewGuid());
            Execute(inverse);
            Check(SqlLinkedFinancialGraph.Same(before.Graph, Capture(before.Identity.ContractId).Graph), "R11 inverse failed native NULL/FLOAT/formula restoration.");
            Pass(name);
        }
        var legal = Document("S01-DIAG-1");
        var kp = Document("S01-DIAG-3");
        foreach (var owner in new[] { legal, kp })
        {
            var basis = Capture(owner);
            var row = First(owner);
            var command = SqlFinancialGraphCommand.CreateInline(basis, row, "price", "1751.25", Guid.NewGuid(), Guid.NewGuid());
            var signedLines = basis.Graph.Cells.Where(pair => pair.Key.Entity == SqlWriteEntity.ActLine && pair.Key.Field == "act_id" &&
                Equals(basis.Graph.Cells[new(SqlWriteEntity.Act, Convert.ToInt64(pair.Value.Value, CultureInfo.InvariantCulture), "signed")].Value, true)).Select(pair => pair.Key.Id).ToArray();
            Check(signedLines.Length > 0, "R11 signed act witness missing.");
            Check(signedLines.All(id => basis.Graph.Cells[new(SqlWriteEntity.ActLine, id, "price")].Equals(
                command.ExpectedGraph.Cells[new(SqlWriteEntity.ActLine, id, "price")])), "Signed historical price was projected as changed.");
            RoundTrip(command, owner == legal ? "r11_legal_unsigned_price_signed_witness_inverse" : "r11_kp_unsigned_price_stage_money_signed_witness_inverse");
        }
        RoundTrip(SqlFinancialGraphCommand.CreateSummaryMarkup(Capture(legal), new[] { First(legal) }, 50m,
            Guid.NewGuid(), Guid.NewGuid()), "r11_summary_markup_act_work_and_inverse");

        // A second displayed command must reject the first command's committed target change.
        var ordinary = targets[0];
        var baseline = Capture(ordinary.ContractId);
        var session = Guid.NewGuid();
        var winner = SqlFinancialGraphCommand.CreateInline(baseline, ordinary.PositionId, "purchase_price", "12.345", Guid.NewGuid(), session);
        var stale = SqlFinancialGraphCommand.CreateInline(baseline, ordinary.PositionId, "purchase_price", "99", Guid.NewGuid(), Guid.NewGuid());
        var applied = Execute(winner);
        var rejected = SqlWriteExecutor.Execute(cs, stale.Intent, stale);
        Check(rejected.State == SqlWriteExecutionState.Rejected, "R11 stale cell command was not rejected.");
        Check(winner.MatchesReadback(Capture(ordinary.ContractId)), "R11 stale command overwrote winning native value.");
        Execute(winner.CreateInverse(session, applied, Guid.NewGuid()));
        Pass("r11_same_cell_stale_rejected_without_overwrite");

        // A note is outside the financial graph. Own inverse must preserve a peer's note.
        baseline = Capture(ordinary.ContractId);
        var pending = SqlFinancialGraphCommand.CreateInline(baseline, ordinary.PositionId, "purchase_price", "13.125", Guid.NewGuid(), session);
        var noteOriginal = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(ordinary.ContractId, ordinary.PositionId)]).Single();
        var note = SqlSchema32NoteCommand.Create(nonce, noteOriginal, Guid.NewGuid(), Guid.NewGuid(), "R11 peer note survives financial undo");
        var noteResult = SqlWriteExecutor.Execute(cs, note.Intent, note);
        Check(SqlWriteReceipt.IsConfirmed(note.Intent.ClientSessionId, note.Intent, noteResult), "R11 unrelated note setup failed.");
        var written = Execute(pending);
        Execute(pending.CreateInverse(session, written, Guid.NewGuid()));
        var noteAfter = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(ordinary.ContractId, ordinary.PositionId)]).Single();
        Check(noteAfter.OriginalNote.Equals(SqlWriteValue.From("R11 peer note survives financial undo")), "R11 inverse overwrote unrelated peer note.");
        Pass("r11_unrelated_note_survives_write_and_own_inverse");

        // Reuse the established rollback-only journal-trigger fault pattern.
        // The trigger and its business mutation exist only inside this transaction.
        baseline = Capture(legal);
        var poisoned = SqlFinancialGraphCommand.CreateInline(baseline, First(legal), "purchase_price", "17", Guid.NewGuid(), Guid.NewGuid());
        using (var connection = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                var ready = SqlWriteExecutor.Prepare(poisoned.Intent, poisoned);
                Check(SqlWritePreparation.Read(connection, transaction, ready.ExecutionScope, ready.Intent,
                    admitMissing: true, schema32FixtureNonce: nonce).State == SqlWriteJournalState.NotRecorded,
                    "Unexpected R11 fault receipt.");
                using var trigger = new SqlCommand($"""
                    CREATE TRIGGER dbo.s1_fixture_r11_graph_journal ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{poisoned.Intent.OperationId:D}')
                            UPDATE dbo.positions SET purchase_price=purchase_price+1 WHERE id={First(legal)};
                    END
                    """, connection, transaction);
                trigger.ExecuteNonQuery();
                bool refused = false;
                try { poisoned.ApplyAndRecord(connection, transaction, poisoned.Intent); }
                catch (SqlWriteDependencyException) { refused = true; }
                // The installed business guard rejects a trigger's UPDATE
                // after its operation already has a provisional journal row.
                // Accept only this exact protected-terminal refusal, not SQL
                // syntax/admission errors or an arbitrary failing trigger.
                catch (SqlException error) when (error.Number == 51005 &&
                    error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
                { refused = true; }
                Check(refused, "R11 terminal graph accepted mutation after provisional journal.");
            }
            finally { transaction.Rollback(); }
        }
        Check(SqlLinkedFinancialGraph.Same(baseline.Graph, Capture(legal).Graph), "R11 rollback left a financial mutation.");
        using (var count = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@id", seed))
        {
            count.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = poisoned.Intent.OperationId;
            Check(Equals(count.ExecuteScalar(), 0), "R11 rejected terminal operation retained a journal receipt.");
        }
        Pass("r11_postjournal_fault_rolls_back_business_and_receipt");
        return outcomes.ToArray();
    }
}
