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
