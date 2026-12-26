using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Production scoped write adapters on retained, owned synthetic data.
/// Every successful case proves save, stale-peer refusal, Undo, Redo and final
/// restoration through the real receipt. No raw corrective SQL or retry.</summary>
internal static class SqlStrictOwnedExtendedWriteChecks
{
    internal static int Run()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_CS")
            ?? throw new InvalidOperationException("Explicit fixture required.");
        var nonce = Environment.GetEnvironmentVariable("GMC_S1_STRICT_CHECK_NONCE") ?? "";
        var phase = Environment.GetEnvironmentVariable("GMC_S01_SQL_PHASE");
        using var guard = SqlStrictMetaRevGuard.BeginOwned(cs, nonce);
        return SqlStrictOwnedNoteChecks.Evidence(guard, () =>
        {
            var owner = Guid.NewGuid();
            var peer = Guid.NewGuid();
            SqlWriteExecutionResult Apply(SqlWriteIntent intent, ISqlWriteAdapter adapter)
            {
                var result = SqlWriteExecutor.Execute(cs, intent, adapter);
                Require(SqlWriteReceipt.IsConfirmed(owner, intent, result),
                    "Write not confirmed; no retry: " + result.ErrorType + "/" + result.SqlErrorNumber);
                return result;
            }
            void Reject(SqlWriteIntent intent, ISqlWriteAdapter adapter)
            {
                var result = SqlWriteExecutor.Execute(cs, intent, adapter);
                Require(result.State == SqlWriteExecutionState.Rejected && result.Conflict is not null &&
                    SqlWriteReceipt.IsConfirmedNonApplication(peer, intent, result, journalOnly: false),
                    "Stale peer edit was not conclusively rejected; no retry.");
            }

            var numeric = phase switch
            {
                "numeric-quantity" => SqlPositionNumericField.Quantity,
                "numeric-sale-price" => SqlPositionNumericField.SalePrice,
                "numeric-purchase-price" => SqlPositionNumericField.PurchasePrice,
                "numeric-work-price" => SqlPositionNumericField.WorkPrice,
                _ => (SqlPositionNumericField?)null
            };
            if (numeric is { } field)
            {
                var target = Target(cs, nonce, "R66 isolated draft 0", "kp", "Row 1");
                SqlPurchasePriceOriginal Read() => SqlPurchasePriceOriginal.CaptureOwnedSchema32(
                    cs, nonce, [(target.Document, target.Position)], field).Single();
                var original = Read();
                var save = SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce, original,
                    Guid.NewGuid(), owner, "5*7");
                var stale = SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce, original,
                    Guid.NewGuid(), peer, "6*8");
                void Verify(bool changed)
                {
                    var current = Read();
                    Require(current.Price.Equals(changed ? SqlWriteValue.From(35d) : original.Price) &&
                        current.FormulaEvidence.Equals(changed
                            ? SqlWriteValue.From(System.Text.Json.JsonSerializer.Serialize("=5*7"))
                            : original.FormulaEvidence), "Numeric value or formula readback mismatch.");
                }
                var saved = Apply(save.Intent, save);
                Verify(true);
                Reject(stale.Intent, stale);
                Verify(true);
                var undo = save.CreateInverse(owner, saved, Guid.NewGuid());
                var undone = Apply(undo.Intent, undo);
                Verify(false);
                var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                var redone = Apply(redo.Intent, redo);
                Verify(true);
                var restore = redo.CreateInverse(owner, redone, Guid.NewGuid());
                Apply(restore.Intent, restore);
                Verify(false);
                return;
            }

            if (phase is "summary-work-cost" or "summary-work-sell")
            {
                // Current owned Summary writer: no legacy bulk selector or direct DML.
                var target = Target(cs, nonce, "R66 isolated draft 0", "kp", "Row 1");
                var other = Target(cs, nonce, "R66 isolated draft 1", "kp", "Row 1");
                var fieldToWrite = phase == "summary-work-cost" ? "work_cost" : "work_sell";
                var key = new SqlWriteTarget(SqlWriteEntity.Position, target.Position, fieldToWrite);
                SqlFinancialGraphOriginal Read() => SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce,
                    (conn, tx, ct) => SqlFinancialGraphOriginal.Capture(conn, tx, target.Document, nonce, token: ct), default);
                var original = Read();
                Require(SqlFinancialGraphCommand.SupportsSummaryWork(original, target.Position, fieldToWrite), "Exact Summary leaf not writable.");
                Require(!SqlFinancialGraphCommand.SupportsSummaryWork(original, other.Position, fieldToWrite), "Foreign Summary leaf admitted.");
                var foreignRejected = false;
                try { _ = SqlFinancialGraphCommand.CreateSummaryWork(original, other.Position, fieldToWrite, "35", Guid.NewGuid(), owner); }
                catch (SqlWriteDependencyException) { foreignRejected = true; }
                Require(foreignRejected, "Foreign Summary command created.");
                var value = original.Graph.Cells[key].Equals(SqlWriteValue.From(35d)) ? 36d : 35d;
                var input = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var save = SqlFinancialGraphCommand.CreateSummaryWork(original, target.Position, fieldToWrite, input, Guid.NewGuid(), owner);
                var stale = SqlFinancialGraphCommand.CreateSummaryWork(original, target.Position, fieldToWrite, "38", Guid.NewGuid(), peer);
                void Verify(bool changed)
                {
                    var current = Read();
                    Require(current.Identity == original.Identity && current.Graph.Cells.Count == original.Graph.Cells.Count &&
                        original.Graph.Cells.All(pair => current.Graph.Cells.TryGetValue(pair.Key, out var observed) &&
                            observed.Equals(changed && pair.Key == key ? SqlWriteValue.From(value) : pair.Value)),
                        "Owned work scalar or unrelated native financial evidence changed.");
                }
                var saved = Apply(save.Intent, save);
                Verify(true);
                Reject(stale.Intent, stale);
                Verify(true);
                var undo = save.CreateInverse(owner, saved, Guid.NewGuid());
                var undone = Apply(undo.Intent, undo);
                Verify(false);
                var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                var redone = Apply(redo.Intent, redo);
                Verify(true);
                var restore = redo.CreateInverse(owner, redone, Guid.NewGuid());
                Apply(restore.Intent, restore);
                Verify(false);
                return;
            }

            if (phase == "totals-reserve-cost")
            {
                // Current Totals expense article, not the removed smr_costs row editor.
                var target = Target(cs, nonce, "R66 isolated draft 0", "kp", "Row 1");
                const SqlTotalsArticle article = SqlTotalsArticle.ReserveCost;
                SqlTotalsArticleOriginal Read() => SqlTotalsArticleOriginal.CaptureOwnedSchema32Async(cs, nonce,
                    checked((int)target.Document)).GetAwaiter().GetResult();
                var original = Read();
                var value = original.Value(article).Equals(SqlWriteValue.From(41.25d)) ? 42.25m : 41.25m;
                SqlTotalsArticleCommand Command(decimal? amount, Guid session) => SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,
                    original, Guid.NewGuid(), session, new Dictionary<SqlTotalsArticle, decimal?> { [article] = amount });
                void Verify(bool changed)
                {
                    var current = Read();
                    Require(current.ContractId == original.ContractId && current.ProtocolEpoch == original.ProtocolEpoch &&
                        Enum.GetValues<SqlTotalsArticle>().All(field => current.Value(field).Equals(changed && field == article ?
                            SqlWriteValue.From((double)value) : original.Value(field))), "Native reserve article or peer article changed.");
                }
                var save = Command(value, owner);
                var stale = Command(43.25m, peer);
                var saved = Apply(save.Intent, save);
                Verify(true);
                Reject(stale.Intent, stale);
                Verify(true);
                var undo = save.CreateInverse(owner, saved, Guid.NewGuid());
                var undone = Apply(undo.Intent, undo);
                Verify(false);
                var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                var redone = Apply(redo.Intent, redo);
                Verify(true);
                var restore = redo.CreateInverse(owner, redone, Guid.NewGuid());
                Apply(restore.Intent, restore);
                Verify(false);
                return;
            }

            if (phase is "procurement-note" or "procurement-fact-cost")
            {
                var target = Target(cs, nonce, "S01-DIAG-1", "main", "Воздуховод");
                var fieldToWrite = phase == "procurement-note" ? SqlProcurementField.Note : SqlProcurementField.FactCost;
                var screen = SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs, nonce,
                    checked((int)target.Document)).GetAwaiter().GetResult();
                if (!screen.Originals.TryGetValue((target.Position, fieldToWrite), out var original))
                    throw new StrictFunctionUnavailableException("Procurement does not expose a writable original for " + fieldToWrite);
                SqlProcurementFieldOriginal Read() => SqlProcurementFieldOriginal.CaptureOwnedSchema32(
                    cs, nonce, [(target.Document, target.Position)], fieldToWrite).Single();
                var input = phase == "procurement-note" ? "S01 " + Guid.NewGuid().ToString("N") : "1250";
                var desired = phase == "procurement-note" ? SqlWriteValue.From(input) : SqlWriteValue.From(1250d);
                var save = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, original,
                    Guid.NewGuid(), owner, input, screen.Snapshot.Day);
                var stale = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, original,
                    Guid.NewGuid(), peer, phase == "procurement-note" ? input + "-peer" : "1251", screen.Snapshot.Day);
                void Verify(bool changed)
                {
                    var current = Read();
                    Require(changed ? current.Value.Equals(desired) : current.SameEvidence(original),
                        "Procurement readback mismatch.");
                }
                var saved = Apply(save.Intent, save);
                Verify(true);
                Reject(stale.Intent, stale);
                Verify(true);
                var undo = save.CreateInverse(owner, saved, Guid.NewGuid());
                var undone = Apply(undo.Intent, undo);
                Verify(false);
                var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                var redone = Apply(redo.Intent, redo);
                Verify(true);
                var restore = redo.CreateInverse(owner, redone, Guid.NewGuid());
                Apply(restore.Intent, restore);
                Verify(false);
                return;
            }

            if (phase == "ks-quantity")
            {
                var target = Target(cs, nonce, "S01-DIAG-1", "main", "Воздуховод");
                var act = SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
                {
                    using var command = new SqlCommand("""
                        SELECT id FROM dbo.acts WHERE contract_id=@contract AND number=N'2' AND signed=0
                        """, conn, tx);
                    command.Parameters.Add("@contract", SqlDbType.BigInt).Value = target.Document;
                    using var reader = command.ExecuteReader();
                    Require(reader.Read(), "Missing draft act.");
                    var result = SqlInteger.ReadInt64(reader, 0);
                    Require(!reader.Read(), "Ambiguous draft act.");
                    return result;
                }, default);
                SqlActQuantityCommand.Original Read() => SqlActQuantityCommand.CaptureOwnedSchema32Async(
                    cs, nonce, target.Document, act, [target.Position]).GetAwaiter().GetResult();
                var original = Read();
                var before = original.Rows.Single();
                var save = SqlActQuantityCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), owner,
                    new Dictionary<long, decimal> { [target.Position] = 2m });
                var stale = SqlActQuantityCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), peer,
                    new Dictionary<long, decimal> { [target.Position] = 3m });
                void Verify(bool changed)
                {
                    var current = Read().Rows.Single();
                    Require(current.Quantity.Equals(changed ? SqlWriteValue.From(2d) : before.Quantity) &&
                        current.Formula == before.Formula && current.HistoricalPrice == before.HistoricalPrice &&
                        current.HistoricalWorkPrice == before.HistoricalWorkPrice, "KS quantity or historical price readback mismatch.");
                }
                var saved = Apply(save.Intent, save);
                Verify(true);
                Reject(stale.Intent, stale);
                Verify(true);
                var undo = save.CreateInverse(owner, saved, Guid.NewGuid());
                var undone = Apply(undo.Intent, undo);
                Verify(false);
                var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                var redone = Apply(redo.Intent, redo);
                Verify(true);
                var restore = redo.CreateInverse(owner, redone, Guid.NewGuid());
                Apply(restore.Intent, restore);
                Verify(false);
                return;
            }
            throw new InvalidOperationException("Unknown extended write case.");
        });
    }

    private static (long Document, long Position) Target(string cs, string nonce,
        string number, string kind, string position) =>
        SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs, nonce, (conn, tx, ct) =>
        {
            using var command = new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.number=@number AND c.kind=@kind AND c.stage_of IS NULL
                  AND c.stage_rest=0 AND p.parent_id IS NULL AND p.name=@position
                """, conn, tx);
            command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = number;
            command.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = kind;
            command.Parameters.Add("@position", SqlDbType.NVarChar, -1).Value = position;
            using var reader = command.ExecuteReader();
            Require(reader.Read(), "Missing write scenario target.");
            var result = (Document: SqlInteger.ReadInt64(reader, 0), Position: SqlInteger.ReadInt64(reader, 1));
            Require(!reader.Read(), "Ambiguous write scenario target.");
            return result;
        }, default);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
