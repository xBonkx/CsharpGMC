using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

internal static class SqlSchema32ContractHeaderChecks
{
    internal static bool Enabled =>
        Environment.GetEnvironmentVariable("GMC_S01_CONTRACT_HEADER_FIXTURE") == "1";

    internal static string Run(string cs, string nonce, Guid owner, Guid peer, long contract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var selectObject = new SqlCommand("SELECT object_id FROM dbo.contracts WHERE id=@id", conn);
        selectObject.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        var objectId = SqlInteger.RequireInt64(selectObject.ExecuteScalar());
        var revision = SqlServerDatabase.Revision(conn);
        Command.Basis Capture(bool number = false, bool companies = false) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, tx, token) =>
            Command.ReadInSnapshot(c, tx, contract, objectId,
                SqlFeedSnapshot.CaptureSchema32ReadCursor(c, tx, token).ProtocolEpoch, token,
                includeCompanies: companies, includeNumberAdmission: number), default).GetAwaiter().GetResult();

        var original = Capture();
        Command Create(Guid session, string name, string note) => Command.Create(nonce, original,
            new(Number: original.Identity.Number, Date: original.Identity.Date, Form: original.Identity.Form ?? "",
                CompanyId: original.Identity.CompanyId, Name: name, Note: note), Guid.NewGuid(), session)!;
        SqlWriteExecutionResult Execute(Command command) => SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteReceipt Apply(Command command, Guid session, out SqlWriteExecutionResult result)
        {
            result = Execute(command);
            var receipt = SqlWriteReceipt.RequireConfirmed(session, command.Intent, result);
            Check(command.MatchesReadback(Capture(), receipt), "Exact contract header readback failed.");
            return receipt;
        }
        void Enable(bool value)
        {
            using var update = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind", conn);
            update.Parameters.Add("@enabled", SqlDbType.Bit).Value = value;
            update.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = Command.FixtureKind;
            Check(update.ExecuteNonQuery() == 1, "Explicit header fixture was not installed.");
        }
        var first = Create(owner, "S-01 R41.02 name", original.Row.Display.Note);
        Check(Execute(first).State == SqlWriteExecutionState.Rejected, "Header adapter was enabled on install.");
        first = Create(owner, "S-01 R41.02 name", original.Row.Display.Note);
        var stale = Create(peer, "S-01 R41.02 stale", original.Row.Display.Note);
        var peerNote = Create(peer, original.Row.Display.Name, "S-01 R41.02 peer note");
        var numberExercised = false;
        Enable(true);
        try
        {
            foreach (var (journalFault, mutation, ownerFault) in new[]
            {
                (false, "annex_number=N'invalid late annex'", true),
                (true, "annex_number=N'invalid late annex'", true),
                (true, "discount_percent=CASE WHEN discount_percent=0 THEN 1 ELSE 0 END", false),
                (true, "declared_total=CASE WHEN declared_total IS NULL THEN CONVERT(float,0) ELSE NULL END", false),
                (true, "pnr_cost=CASE WHEN pnr_cost IS NULL THEN CONVERT(float,0) ELSE NULL END", false)
            })
            {
                var disturbed = Create(owner, "S-01 R41.02 post-audit rollback", original.Row.Display.Note);
                var prepared = SqlWriteExecutor.Prepare(disturbed.Intent, disturbed);
                using (var fault = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, fault, nonce);
                    var prior = SqlWritePreparation.Read(conn, fault, prepared.ExecutionScope, prepared.Intent,
                        admitMissing: true, schema32FixtureNonce: nonce);
                    Check(prior.State == SqlWriteJournalState.NotRecorded, "Fresh fault intent already had a receipt.");
                    var idLiteral = contract.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    using var trigger = new SqlCommand(journalFault ? $"""
                        CREATE TRIGGER dbo.s1_fixture_contract_header_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            UPDATE c SET {mutation}
                                FROM dbo.contracts c WHERE c.id={idLiteral}
                                AND EXISTS(SELECT 1 FROM inserted i WHERE i.operation_id='{disturbed.Intent.OperationId:D}');
                        END;
                        """ : $"""
                        CREATE TRIGGER dbo.s1_fixture_contract_header_after_audit ON dbo.change_log AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            UPDATE c SET {mutation}
                                FROM dbo.contracts c WHERE c.id={idLiteral}
                                AND EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=c.id AND i.entity=N'contract');
                        END;
                        """, conn, fault);
                    trigger.ExecuteNonQuery();
                    var refused = false;
                    try
                    {
                        _ = disturbed.ApplyAndRecord(conn, fault, disturbed.Intent);
                    }
                    catch (SqlWriteDependencyException) when (ownerFault) { refused = true; }
                    catch (DBConcurrencyException ex) when (!ownerFault &&
                        ex.Message == "Проверка реквизитов КП после записи не совпала. Изменения отменены.")
                    { refused = true; }
                    finally { fault.Rollback(); }
                    using var journal = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation", conn);
                    journal.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = disturbed.Intent.OperationId;
                    Check(refused && Capture() == original && (int)journal.ExecuteScalar()! == 0,
                        "Post-audit or post-journal native header drift escaped exact rollback: " + mutation);
                }
            }
            var nameReceipt = Apply(first, owner, out var firstResult);
            Check(SqlWriteReceipt.IsConfirmed(owner, first.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, first.Intent)),
                "Own receipt was not recoverable.");
            var conflict = Execute(stale);
            Check(conflict.State == SqlWriteExecutionState.Rejected && conflict.Conflict?.MatchesIntent(stale.Intent) == true,
                "Same-field conflict did not refuse the stale original.");
            _ = Apply(peerNote, peer, out var peerResult);
            Check(first.MatchesReadback(Capture(), nameReceipt), "Independent peer note invalidated the name receipt.");
            _ = Apply(first.CreateInverse(owner, firstResult, Guid.NewGuid()), owner, out _);
            Check(Capture().Row.Note == "S-01 R41.02 peer note", "Own inverse reverted peer note.");
            _ = Apply(peerNote.CreateInverse(peer, peerResult, Guid.NewGuid()), peer, out _);
            var restored = Capture();
            Check(restored.Row.Name == original.Row.Name && restored.Row.Note == original.Row.Note &&
                restored.Identity == original.Identity && revision == SqlServerDatabase.Revision(conn),
                "The native original or legacy revision changed.");
            // The same old Properties dialog can save the date and selected company together.
            using (var seed = new SqlCommand(
                "INSERT dbo.companies(name,vat_rate) OUTPUT INSERTED.id VALUES(N'S1 compound header organization',@vat)", conn))
            {
                var old = restored.Identity;
                var native = Math.BitIncrement(old.VatRate == 22d ? 18d : 22d);
                seed.Parameters.Add("@vat", SqlDbType.Float).Value = native;
                var selected = SqlInteger.RequireInt64(seed.ExecuteScalar());
                try
                {
                    var basis = Capture(companies: true);
                    var next = old.Date.Trim() == "29.02.2028" ? "28.02.2028" : "29.02.2028";
                    var input = new ContractProperties(Number: old.Number, Date: next, CompanyId: selected,
                        Name: basis.Row.Display.Name, Note: basis.Row.Display.Note, Form: old.Form ?? "");
                    Command Make() => Command.Create(nonce, basis, input, Guid.NewGuid(), owner)!;
                    var faulted = Make();
                    // Drift between provisional receipt and terminal proof must roll back both fields.
                    using (var fault = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                    {
                        SqlWriteClientAdmission.RequireOwnedFixture(conn, fault, nonce);
                        var prepared = SqlWriteExecutor.Prepare(faulted.Intent, faulted);
                        var prior = SqlWritePreparation.Read(conn, fault, prepared.ExecutionScope, prepared.Intent,
                            admitMissing: true, schema32FixtureNonce: nonce);
                        Check(prior.State == SqlWriteJournalState.NotRecorded, "Unexpected compound header receipt.");
                        using var trigger = new SqlCommand($"""
                            CREATE TRIGGER dbo.s1_fixture_contract_company_after_journal ON dbo.gmc_write_operations AFTER INSERT AS
                            BEGIN
                                SET NOCOUNT ON;
                                UPDATE dbo.companies SET vat_rate=0 WHERE id={selected}
                                    AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{faulted.Intent.OperationId:D}');
                            END;
                            """, conn, fault);
                        trigger.ExecuteNonQuery();
                        var refused = false;
                        try { _ = faulted.ApplyAndRecord(conn, fault, faulted.Intent); }
                        catch (SqlWriteDependencyException ex) when (ex.Message.StartsWith("Выбранная организация изменилась.", StringComparison.Ordinal))
                        { refused = true; }
                        finally { fault.Rollback(); }
                        using var journal = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op", conn);
                        journal.Parameters.Add("@op", SqlDbType.UniqueIdentifier).Value = faulted.Intent.OperationId;
                        Check(refused && Capture().Identity.SameNative(old) && SqlInteger.RequireInt64(journal.ExecuteScalar()) == 0,
                            "Company directory drift did not roll back compound header and provisional receipt.");
                    }
                    var write = Make();
                    var receipt = Apply(write, owner, out var saved);
                    Check(receipt.Changes.Count == 3 && Capture().Identity is { } current &&
                        current.NativeDate == next && current.CompanyId == selected &&
                        BitConverter.DoubleToInt64Bits(current.VatRate) == BitConverter.DoubleToInt64Bits(native),
                        "Compound header did not preserve the exact selected native rate.");
                    var undo = write.CreateInverse(owner, saved, Guid.NewGuid());
                    _ = Apply(undo, owner, out var undone);
                    Check(Capture().Identity.SameNative(old), "Compound undo lost the original native owner.");
                    var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
                    _ = Apply(redo, owner, out var redone);
                    _ = Apply(redo.CreateInverse(owner, redone, Guid.NewGuid()), owner, out _);
                    Check(Capture().Identity.SameNative(old) && revision == SqlServerDatabase.Revision(conn),
                        "Compound Undo/Redo changed the legacy revision or original owner.");
                }
                finally
                {
                    using var remove = new SqlCommand("DELETE dbo.companies WHERE id=@id AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE company_id=@id)", conn);
                    remove.Parameters.Add("@id", SqlDbType.BigInt).Value = selected;
                    remove.ExecuteNonQuery();
                }
            }

            // Run only when the reviewed legal-fixture keys were already
            // provisioned. Do not construct or enable schema as a side effect.
            var numberBasis = Capture(number: true);
            if (numberBasis.NumberEligible)
            {
                var old = numberBasis.Identity;
                var next = old.Number == "QA R41-20 номер" ? "" : "QA R41-20 номер";
                var write = Command.Create(nonce, numberBasis, new(Number: next, Date: old.Date,
                    Name: numberBasis.Row.Display.Name, Note: numberBasis.Row.Display.Note,
                    CompanyId: old.CompanyId, Form: old.Form ?? ""), Guid.NewGuid(), owner)!;
                _ = Apply(write, owner, out var saved);
                Check(Capture().Identity.NativeNumber == next &&
                    SqlWriteReceipt.IsConfirmed(owner, write.Intent,
                        SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, write.Intent)), "Number was not durably recorded.");
                var undoNumber = write.CreateInverse(owner, saved, Guid.NewGuid());
                _ = Apply(undoNumber, owner, out var undone);
                Check(Capture().Identity.SameNative(old), "Undo of number lost native original.");
                var redoNumber = undoNumber.CreateInverse(owner, undone, Guid.NewGuid());
                _ = Apply(redoNumber, owner, out var redone);
                Check(Capture().Identity.NativeNumber == next, "Redo of number did not restore requested value.");
                _ = Apply(redoNumber.CreateInverse(owner, redone, Guid.NewGuid()), owner, out _);
                Check(Capture().Identity.SameNative(old) && revision == SqlServerDatabase.Revision(conn),
                    "Scoped number altered other ownership or legacy revision.");
                numberExercised = true;
            }
        }
        finally { Enable(false); }
        return "s1_schema32_r41_contract_header_exact_peer_conflict_inverse_and_readback" +
            (numberExercised ? "_number_undo_redo" : "_number_guarded");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
