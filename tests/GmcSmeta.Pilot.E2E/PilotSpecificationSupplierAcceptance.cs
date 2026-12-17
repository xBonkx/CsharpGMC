using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Text.Json;

internal static class PilotSpecificationSupplierAcceptance
{
    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var id = p.FirstPosition;
        var contract = p.SmallContract;
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "Synthetic specification supplier acceptance");
            long supplier;
            using (var c = p.Conn())
            {
                PilotRunner.Execute(c, "UPDATE dbo.positions SET name=N'Клапан',unit=N'шт',qty=2,price=200,purchase_price=100,work_price=35,source_row=15,note=N'Ручное примечание',cost_note=N'Case',work_cost=NULL,formulas=N'',extra_json=N'{}' WHERE id=@id; " +
                    "INSERT dbo.suppliers(name,note) VALUES(N'Поставщик проверки',N'')", ("@id", id));
                supplier = PilotRunner.Long(c, "SELECT id FROM dbo.suppliers WHERE name=N'Поставщик проверки'");
                PilotRunner.Execute(c, "INSERT dbo.procurement(position_id,supplier_id,source,stage) VALUES(@id,@supplier,N'buy',N'plan')",
                    ("@id", id), ("@supplier", supplier));
            }

            ExcelExistingUpdatePlan Plan(decimal qty)
            {
                var snapshot = SqlServerExcelExistingUpdate.Read(cs, contract, captureBaseline: true);
                var row = snapshot.Rows.Single(r => r.Id == id);
                var incoming = new ExcelExistingSourceRow(1, null, row.SectionPath, row.ParentName,
                    row.Number, row.Name, row.Unit, qty, 999, 888, 777, "Excel note", 15, id);
                return ExcelExistingUpdatePlan.Build(contract, snapshot.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), snapshot.Rows,
                    new[] { incoming }, snapshot.UniqueSystems, snapshot.Protected, "supplier-test",
                    documentBaseline: snapshot.DocumentBaseline, composition: snapshot.Composition);
            }

            void Verify(decimal quantity, string stage)
            {
                using var c = p.Conn();
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.procurement q ON q.position_id=p.id " +
                    "WHERE p.id=@id AND p.qty=@qty AND p.price=200 AND p.purchase_price=100 AND p.work_price=35 " +
                    "AND p.note=N'Ручное примечание' AND CONVERT(varbinary(max),p.cost_note)=CONVERT(varbinary(max),N'Case') AND DATALENGTH(p.cost_note)=DATALENGTH(N'Case') AND p.work_cost IS NULL AND q.supplier_id=@supplier AND q.stage=@stage",
                    ("@id", id), ("@qty", (double)quantity), ("@supplier", supplier), ("@stage", stage)) == 1,
                    "Quantity, all prices, note and supplier readback");
            }

            var plan = Plan(3);
            var change = plan.Differences.Single(d => d.Existing?.Id == id);
            PilotRunner.Check(change.SafeToApply, "Supplier-only planning record must not block quantity");
            change.Apply = true;
            // Advance only the global revision by writing an independent document.
            var independent = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
                new SqlServerWorkspace.NewContractData("kp", "F61-SPEC-OTHER", "",
                    "F61 independent specification", null, null), p.Revision());
            var independentSection = SqlServerDatabase.AddSection(cs, independent, "Rows", false, null, p.Revision());
            PilotRunner.Check(independentSection.Saved && p.Revision() != plan.Revision,
                "F61 unrelated write advances global revision");
            // The final journal trigger runs after the UPDATE. A supplier-only
            // plan is eligible, but its physical supplier and every untouched
            // native field must survive both the business DML and audit.
            // work_cost starts NULL. Zero is a real manual override, not an
            // equivalent value; both writers must roll it back with the receipt.
            var zeroWorkCost = "UPDATE dbo.positions SET work_cost=0 WHERE id=" + id.ToString(CultureInfo.InvariantCulture);
            foreach (var mutation in new[] {
                "UPDATE dbo.procurement SET supplier_id=NULL WHERE position_id=" + id.ToString(CultureInfo.InvariantCulture),
                "UPDATE dbo.positions SET cost_note=CONCAT(cost_note,N' ') WHERE id=" + id.ToString(CultureInfo.InvariantCulture),
                "UPDATE dbo.positions SET work_cost=123.25 WHERE id=" + id.ToString(CultureInfo.InvariantCulture),
                zeroWorkCost
            })
            {
                RejectCollateralFault(p, contract, "excel_snapshot_v1", mutation,
                    () => SqlServerExcelExistingUpdate.Apply(cs, file, plan));
                Verify(2, "plan");
                PilotRunner.Check(!SqlServerExcelExistingUpdate.WasCommitted(cs, contract, plan.OperationId()),
                    "Rejected collateral Apply must not leave a receipt");
            }
            var auditOwner = $"contract_id={contract.ToString(CultureInfo.InvariantCulture)} AND entity_id=contract_id";
            string PaddedAudit(string action) =>
                $"UPDATE dbo.change_log SET details=CONCAT(details,N' ') WHERE {auditOwner} AND action=N'{action}'";
            // Fail on the native payload even when the padding still compares
            // equal as a SQL string, or is irrelevant to a JSON parser.
            foreach (var journalAction in new[] { "excel_safe_update", "excel_snapshot_v1" })
            {
                RejectCollateralFault(p, contract, "excel_snapshot_v1", PaddedAudit(journalAction),
                    () => SqlServerExcelExistingUpdate.Apply(cs, file, plan), expectAuditFault: true);
                Verify(2, "plan");
                PilotRunner.Check(!SqlServerExcelExistingUpdate.WasCommitted(cs, contract, plan.OperationId()),
                    "Damaged Excel journal pair must not leave a committed marker or quantity.");
            }
            var saved = SqlServerExcelExistingUpdate.Apply(cs, file, plan);
            PilotRunner.Check(saved.Saved && saved.MergedConcurrentChanges && saved.Revision == p.Revision(),
                "Quantity update with supplier and unrelated revision: " + saved.Error);
            Verify(3, "plan");

            var journal = SqlServerExcelExistingUpdate.ReadUndoSnapshot(cs, contract, plan.OperationId());
            PilotRunner.Check(journal.AfterDocumentFingerprintV1?.Length == 64, "F61 scoped Excel Undo evidence");
            var attempt = new TimeoutException("Simulated acknowledgement exception; business DML is not replayed");
            SqlServerExcelExistingUpdate.ExcelAuditRecovery RetainedProof(SqlServerDatabase.SaveResult result,
                string action, string details, string? snapshotDetails = null)
            {
                using var c = p.Conn();
                var target = (PilotRunner.Text(c, "SELECT CONVERT(nvarchar(256),SERVERPROPERTY('ServerName'))"),
                    PilotRunner.Text(c, "SELECT DB_NAME()"));
                var user = Environment.UserName;
                SqlServerExcelExistingUpdate.ExcelAuditAnchor Anchor(string kind, string expected)
                {
                    using var cmd = new SqlCommand("""
                        SELECT id,ts FROM dbo.change_log
                        WHERE contract_id=@contract AND entity_id=@contract AND action=@action;
                        """, c);
                    cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
                    cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = kind;
                    using var reader = cmd.ExecuteReader();
                    PilotRunner.Check(reader.Read(), "Own fixture audit exists");
                    var anchor = new SqlServerExcelExistingUpdate.ExcelAuditAnchor(
                        reader.GetInt64(0), reader.GetDateTime(1), expected);
                    PilotRunner.Check(!reader.Read(), "Exactly one own fixture audit");
                    return anchor;
                }
                // Independent fixture-side construction: exercise the read-only reconcile SQL,
                // not a transport fault or the production output-parameter capture.
                return new(target, contract, p.ObjectId, user[..Math.Min(user.Length, 64)], result,
                    Anchor(action, details), snapshotDetails is null ? null : Anchor("excel_snapshot_v1", snapshotDetails));
            }

            var applyProof = RetainedProof(saved, "excel_safe_update",
                "ExcelSafe|" + plan.FileSha256 + "|" + plan.ScopeKey + "|" + plan.OperationId() + "|" + plan.PlanId,
                JsonSerializer.Serialize(journal));
            // Another KP can save before Undo without changing the imported KP.
            var independentRow = SqlServerDatabase.AddPosition(cs, independent,
                independentSection.SystemId!.Value, null, null, p.Revision());
            PilotRunner.Check(independentRow.Saved, "F61 unrelated write before Undo");
            SqlServerDatabase.SaveResult? RecoverApply(SqlServerExcelExistingUpdate.ExcelAuditRecovery proof) =>
                SqlServerExcelExistingUpdate.TryReconcileCommit(cs, contract,
                    new(plan.OperationId(), attempt) { Audit = proof });
            PilotRunner.Check(p.Revision() != saved.Revision && RecoverApply(applyProof) == saved,
                "Exact paired audit confirms only the original revision after an unrelated write");
            PilotRunner.Check(RecoverApply(applyProof with { Second = applyProof.Second! with { Id = long.MaxValue } }) is null,
                "A genuine main marker without its paired native snapshot proves nothing");
            PilotRunner.Check(RecoverApply(applyProof with { First = applyProof.First with { Details = applyProof.First.Details + " " } }) is null,
                "SQL trailing-space alias cannot confirm the exact raw payload");
            Verify(3, "plan");
            // Even a direct own-document edit without a global bump invalidates the digest.
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.positions SET note=N'Коллега' WHERE id=@id", ("@id", id));
            var refusedUndo = false;
            try { SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision); }
            catch (DBConcurrencyException) { refusedUndo = true; }
            PilotRunner.Check(refusedUndo, "F61 Excel Undo refuses colleague change");
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.positions SET note=N'Ручное примечание' WHERE id=@id", ("@id", id));
            foreach (var mutation in new[] {
                "UPDATE dbo.procurement SET supplier_id=NULL WHERE position_id=" + id.ToString(CultureInfo.InvariantCulture),
                zeroWorkCost
            })
            {
                RejectCollateralFault(p, contract, "excel_undo_v1", mutation,
                    () => SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision));
                Verify(3, "plan");
                PilotRunner.Check(!SqlServerExcelExistingUpdate.WasUndone(cs, contract, plan.OperationId()),
                    "Rejected collateral Undo must not leave an undo receipt");
            }
            RejectCollateralFault(p, contract, "excel_undo_v1", PaddedAudit("excel_undo_v1"),
                () => SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision),
                expectAuditFault: true);
            Verify(3, "plan");
            PilotRunner.Check(!SqlServerExcelExistingUpdate.WasUndone(cs, contract, plan.OperationId()),
                "Damaged Undo marker must not leave a committed reversal.");
            // No replay of an already committed Undo is allowed.
            var undone = SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision);
            PilotRunner.Check(undone.Saved && undone.MergedConcurrentChanges, "Quantity undo with supplier and unrelated revision: " + undone.Error);
            var undoProof = RetainedProof(undone, "excel_undo_v1", "ExcelUndo|" + plan.OperationId() + "|v1");
            PilotRunner.Check(SqlServerExcelExistingUpdate.TryReconcileUndoCommit(cs, contract,
                    new(plan.OperationId(), attempt) { Audit = undoProof }) == undone,
                "Exact own Undo audit confirms the original reversal without a second write");
            Verify(2, "plan");

            // A real change in this KP must still invalidate the original plan.
            File.WriteAllText(file, "F61 stale specification");
            var stale = Plan(5);
            stale.Differences.Single(d => d.Existing?.Id == id).Apply = true;
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.positions SET note=N'Коллега' WHERE id=@id", ("@id", id));
            var staleRejected = false;
            try { SqlServerExcelExistingUpdate.Apply(cs, file, stale); }
            catch (DBConcurrencyException) { staleRejected = true; }
            PilotRunner.Check(staleRejected, "F61 changed own document rejected even without rev bump");
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.positions SET note=N'Ручное примечание' WHERE id=@id", ("@id", id));
            Verify(2, "plan");

            // The supplier can be assigned through different screens:
            // SetProc creates an empty stage, status picker uses "none",
            // and bulk cost assignment creates "plan".
            foreach (var stage in new[] { "", "none" })
            {
                using (var c = p.Conn())
                    PilotRunner.Execute(c, "UPDATE dbo.procurement SET stage=@stage WHERE position_id=@id",
                        ("@id", id), ("@stage", stage));
                File.WriteAllText(file, "Unordered supplier specification " + stage);
                var next = Plan(4);
                var edit = next.Differences.Single(d => d.Existing?.Id == id);
                PilotRunner.Check(edit.SafeToApply, "Unordered supplier status: " + stage);
                edit.Apply = true;
                var result = SqlServerExcelExistingUpdate.Apply(cs, file, next);
                PilotRunner.Check(result.Saved, "Unordered supplier update: " + result.Error);
                Verify(4, stage);
                var undo = SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, next.OperationId(), result.Revision);
                PilotRunner.Check(undo.Saved, "Unordered supplier undo: " + undo.Error);
                Verify(2, stage);
            }
            foreach (var stage in new[] { "ordered", "invoice", "paid", "skip", "zero", "fact", "shop_queued", "shop_work", "stock", "issued", "unknown" })
            {
                using (var c = p.Conn())
                    PilotRunner.Execute(c, "UPDATE dbo.procurement SET stage=@stage WHERE position_id=@id",
                        ("@id", id), ("@stage", stage));
                PilotRunner.Check(!Plan(4).Differences.Single(d => d.Existing?.Id == id).SafeToApply,
                    "Protected stage cannot be changed: " + stage);
                Verify(2, stage);
            }
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET stage=N'plan' WHERE position_id=@id", ("@id", id));

            File.WriteAllText(file, "Second synthetic specification");
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET order_ref=N'ORDER-1' WHERE position_id=@id", ("@id", id));
            var blocked = Plan(4).Differences.Single(d => d.Existing?.Id == id);
            PilotRunner.Check(!blocked.SafeToApply, "Order reference must block quantity");
            Verify(2, "plan");

            // The original row is supplier-protected above. Test the new
            // rename-only mapping on an independent imported document.
            CheckSourceIdentity(p, supplier);
            foreach (var whole in new[] { false, true })
                CheckCollapsed(p, whole, supplier);
        }
        finally { File.Delete(file); }
    }

    // Only the synthetic pilot runs this fault injection. No production DDL.
    // The trigger is installed after preview and removed even when the assertion fails.
    private static void RejectCollateralFault(PilotRunner p, long contract, string action,
        string mutation, Action write, bool expectAuditFault = false)
    {
        const string trigger = "dbo.tr_pilot_excel_preservation";
        var revision = p.Revision();
        using (var c = p.Conn())
            PilotRunner.Execute(c, "CREATE TRIGGER " + trigger + " ON dbo.change_log AFTER INSERT AS " +
                "BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted WHERE contract_id=" +
                contract.ToString(CultureInfo.InvariantCulture) + " AND action=N'" + action +
                "') BEGIN " + mutation + "; END END");
        var rejected = false;
        try
        {
            try { write(); }
            catch (DBConcurrencyException) when (!expectAuditFault) { rejected = true; }
            catch (SqlException ex) when (expectAuditFault && ex.Number == 51007 &&
                ex.Message.Contains("Exact Excel operation journal did not persist", StringComparison.Ordinal))
            { rejected = true; }
        }
        finally
        {
            using var c = p.Conn();
            PilotRunner.Execute(c, "DROP TRIGGER " + trigger);
        }
        PilotRunner.Check(rejected && p.Revision() == revision,
            "Collateral native-field change after audit must roll back the entire Excel transaction");
    }

    private static void CheckCollapsed(PilotRunner p, bool whole, long supplier)
    {
        var cs = p.PilotConnection;
        var contract = SqlServerWorkspace.CreateEmptyContract(cs, p.ObjectId,
            new SqlServerWorkspace.NewContractData("kp", whole ? "QA-M2-ALL" : "QA-M2-SYS",
                "", "QA collapsed specification", null, null), p.Revision());
        var section = SqlServerDatabase.AddSection(cs, contract, "П1", false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Area section");
        var system = section.SystemId!.Value;
        var siblingSystem = system;
        if (whole)
        {
            var other = SqlServerDatabase.AddSection(cs, contract, "П2", false, null, p.Revision());
            PilotRunner.Check(other.Saved && other.SystemId.HasValue, "Second original section");
            siblingSystem = other.SystemId!.Value;
        }
        var inserted = SqlServerDatabase.AddPosition(cs, contract, system, null, null, p.Revision());
        PilotRunner.Check(inserted.Saved && inserted.PositionId.HasValue, "Area detail");
        var id = inserted.PositionId!.Value;
        var insertedSibling = SqlServerDatabase.AddPosition(cs, contract, siblingSystem, null, null, p.Revision());
        PilotRunner.Check(insertedSibling.Saved && insertedSibling.PositionId.HasValue, "Second area detail");
        var sibling = insertedSibling.PositionId!.Value;
        using (var c = p.Conn())
            PilotRunner.Execute(c,
                "UPDATE dbo.positions SET name=N'Воздуховод 200x100',unit=N'м',qty=5,price=200,purchase_price=100,work_price=35,source_row=15 WHERE id=@id; " +
                "UPDATE dbo.positions SET name=N'Воздуховод 200x150',unit=N'м',qty=4,price=210,purchase_price=110,work_price=40,source_row=16 WHERE id=@sibling",
                ("@id", id), ("@sibling", sibling));
        var collapsed = SqlServerDatabase.CollapseArea(cs, contract, whole, p.Revision());
        PilotRunner.Check(collapsed.Saved && collapsed.Rows == 2 && collapsed.Groups == 1, "Initial area collapse: " + collapsed.Error);
        long parent;
        using (var c = p.Conn())
        {
            parent = PilotRunner.Long(c, "SELECT parent_id FROM dbo.positions WHERE id=@id", ("@id", id));
            PilotRunner.Execute(c, "UPDATE dbo.positions SET price=950,purchase_price=600,work_price=125 WHERE id=@parent; " +
                "INSERT dbo.procurement(position_id,supplier_id,source,stage) VALUES(@parent,@supplier,N'buy',N'plan')",
                ("@parent", parent), ("@supplier", supplier));
        }
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "Synthetic area specification " + whole);
            ExcelExistingUpdatePlan Plan(decimal qty)
            {
                var snapshot = SqlServerExcelExistingUpdate.Read(cs, contract);
                var row = snapshot.Rows.Single(r => r.Id == id);
                var siblingRow = snapshot.Rows.Single(r => r.Id == sibling);
                PilotRunner.Check(row.SectionPath == "П1" && row.ParentName == "" && row.ParentId == parent && row.AreaMember &&
                    siblingRow.SectionPath == (whole ? "П2" : "П1"), "Original system match retains physical parent");
                var incoming = new ExcelExistingSourceRow(1, null, "П1", "", "", row.Name, row.Unit, qty,
                    999, 888, 777, "", 15, null);
                var missing = incoming with { Ordinal = 2, Name = "Воздуховод 200x200",
                    SectionPath = whole ? "П2" : "П1", Quantity = 2, SourceRow = 17 };
                var differentGroup = incoming with { Ordinal = 3, Name = "Воздуховод 600x300",
                    Quantity = 2, SourceRow = 18, Price = 900, PurchasePrice = 540 };
                var plan = ExcelExistingUpdatePlan.Build(contract, snapshot.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), snapshot.Rows,
                    new[] { incoming, missing, differentGroup },
                    snapshot.UniqueSystems, snapshot.Protected, "collapsed", additionBlocker: snapshot.AdditionBlocker,
                    composition: snapshot.Composition);
                return plan;
            }
            var plan = Plan(10);
            var change = plan.Differences.Single(d => d.Existing?.Id == id);
            PilotRunner.Check(change.SafeToApply, "Collapsed original row is eligible");
            change.Apply = true;
            var saved = SqlServerExcelExistingUpdate.Apply(cs, file, plan);
            PilotRunner.Check(saved.Saved, "Collapsed area update");
            Verify(10, 8.8);
            var reverted = SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision);
            PilotRunner.Check(reverted.Saved, "Collapsed area undo");
            Verify(5, 5.8);

            File.WriteAllText(file, "Second area specification " + whole);
            var stale = Plan(12);
            stale.Differences.Single(d => d.Existing?.Id == id).Apply = true;
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET order_ref=N'ORDER-2' WHERE position_id=@id", ("@id", parent));
            var blocked = Plan(12);
            PilotRunner.Check(!blocked.Differences.Single(d => d.Existing?.Id == id).SafeToApply &&
                !blocked.Differences.Single(d => d.Source?.Ordinal == 2).SafeToApply,
                "Summary procurement blocks existing and added details of affected group");
            bool rejected = false;
            try { SqlServerExcelExistingUpdate.Apply(cs, file, stale); }
            catch (Exception ex) when (ex is InvalidOperationException or DBConcurrencyException)
            { rejected = true; }
            PilotRunner.Check(rejected, "Stale plan after summary procurement must be rejected");
            Verify(5, 5.8);

            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET order_ref=N'' WHERE position_id=@id", ("@id", parent));
            // Add-only still changes the pre-existing summary; there is no
            // #excel_changes row for it before the addition. Protect it too.
            File.WriteAllText(file, "Area add-only collateral specification " + whole);
            var addOnly = Plan(5);
            addOnly.Differences.Single(d => d.Source?.Ordinal == 2).Apply = true;
            RejectCollateralFault(p, contract, "excel_snapshot_v1",
                "UPDATE dbo.procurement SET supplier_id=NULL WHERE position_id=" + parent.ToString(CultureInfo.InvariantCulture),
                () => SqlServerExcelExistingUpdate.Apply(cs, file, addOnly));
            Verify(5, 5.8);
            PilotRunner.Check(!SqlServerExcelExistingUpdate.WasCommitted(cs, contract, addOnly.OperationId()),
                "Rejected add-only summary change must not leave new rows or a receipt");

            File.WriteAllText(file, "Third area specification " + whole);
            var adding = Plan(10);
            foreach (var d in adding.Differences.Where(d => d.Source is not null))
            {
                PilotRunner.Check(d.SafeToApply, "All three source changes should be selectable: " + d.Explanation);
                d.Apply = true;
            }
            var applied = SqlServerExcelExistingUpdate.Apply(cs, file, adding);
            PilotRunner.Check(applied.Saved, "Add details in collapsed KP");
            using (var c = p.Conn())
            {
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.positions par ON par.id=p.parent_id " +
                    "JOIN dbo.procurement q ON q.position_id=par.id " +
                    "WHERE p.name=N'Воздуховод 200x200' AND p.parent_id=@parent AND p.qty=2 " +
                    "AND par.qty=10.4 AND par.price=950 AND par.purchase_price=600 AND par.work_price=125 AND q.supplier_id=@supplier",
                    ("@parent", parent), ("@supplier", supplier)) == 1, "New duct in existing group preserves all rates and supplier");
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.positions par ON par.id=p.parent_id " +
                    "JOIN dbo.systems sy ON sy.id=par.system_id " +
                    "WHERE sy.contract_id=@contract AND p.name=N'Воздуховод 600x300' AND p.qty=2 " +
                    "AND par.id<>@parent AND par.qty=3.6 AND par.price=500 AND par.purchase_price=300",
                    ("@contract", contract), ("@parent", parent)) == 1, "New group has only its own rates");
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id",
                    ("@id", contract)) == 6, "Only two details and one summary added");
            }
            var evidence = SqlServerExcelExistingUpdate.ReadUndoSnapshot(cs, contract, adding.OperationId());
            PilotRunner.Check(evidence.AddedPositionIds.Count == 3 && !evidence.CanUndoQuantities,
                "Mixed import records both new details and new summary, prevents unsafe deletion");
            var summaryEdit = evidence.QuantityEdits.Single(r => r.Id == parent);
            PilotRunner.Check(summaryEdit.BeforeQuantity == 5.8m && summaryEdit.AppliedQuantity == 10.4m,
                "Mixed import snapshot preserves original and final area");
            var replay = SqlServerExcelExistingUpdate.Apply(cs, file, adding);
            PilotRunner.Check(replay.Saved && replay.Revision == applied.Revision,
                "Exact retry does not execute additions twice");
            var repeat = Plan(10);
            PilotRunner.Check(repeat.Differences.Where(d => d.Source is not null).All(d => d.Existing is not null && !d.SafeToApply),
                "Repeated source does not create duplicates");
            var snapshotAfter = SqlServerExcelExistingUpdate.Read(cs, contract);
            var newDetail = snapshotAfter.Rows.Single(r => r.Name == "Воздуховод 200x200");
            PilotRunner.Check(newDetail.SectionPath == (whole ? "П2" : "П1") && newDetail.ParentId == parent,
                "New detail retains original system even in whole-contract collapse");

            // The real user workflow starts by duplicating a priced КП.
            var copy = SqlServerWorkspace.CopyContract(cs, contract,
                new SqlServerWorkspace.NewContractData("kp", "", "", "QA copy collapsed specification", null, null),
                p.Revision());
            var copySnapshot = SqlServerExcelExistingUpdate.Read(cs, copy);
            var originalDetail = snapshotAfter.Rows.Single(r => r.Id == id);
            var copiedDetail = copySnapshot.Rows.Single(r => r.Name == originalDetail.Name && r.SectionPath == "П1");
            PilotRunner.Check(copiedDetail.Id != id && copiedDetail.ParentId != parent &&
                copiedDetail.AreaMember && copiedDetail.Quantity == originalDetail.Quantity,
                "Copied collapsed detail must have independent IDs and original section mapping");
            var copyIncoming = new ExcelExistingSourceRow(1, null, "П1", "", "", copiedDetail.Name,
                copiedDetail.Unit, 12, 0, null, null, "", 15, null);
            File.WriteAllText(file, "Fourth area specification copy " + whole);
            var copyPlan = ExcelExistingUpdatePlan.Build(copy, copySnapshot.Revision,
                SqlServerExcelExistingUpdate.FileFingerprint(file), copySnapshot.Rows,
                new[] { copyIncoming }, copySnapshot.UniqueSystems, copySnapshot.Protected, "collapsed-copy",
                additionBlocker: copySnapshot.AdditionBlocker, composition: copySnapshot.Composition);
            var copyEdit = copyPlan.Differences.Single(d => d.Existing?.Id == copiedDetail.Id);
            PilotRunner.Check(copyEdit.SafeToApply, "Copied detail can be reconciled");
            copyEdit.Apply = true;
            PilotRunner.Check(SqlServerExcelExistingUpdate.Apply(cs, file, copyPlan).Saved,
                "Reconciliation on copied KP");
            using (var c = p.Conn())
            {
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@id AND qty=10",
                    ("@id", id)) == 1, "Original KP stays untouched");
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@id AND qty=12",
                    ("@id", copiedDetail.Id)) == 1, "Only copied KP changed");
            }

            void Verify(double qty, double area)
            {
                using var c = p.Conn();
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.positions par ON par.id=p.parent_id " +
                    "JOIN dbo.procurement q ON q.position_id=par.id " +
                    "WHERE p.id=@id AND p.parent_id=@parent AND p.qty=@qty AND p.price=200 AND p.purchase_price=100 AND p.work_price=35 " +
                    "AND par.qty=@area AND par.price=950 AND par.purchase_price=600 AND par.work_price=125 AND q.supplier_id=@supplier",
                    ("@id", id), ("@parent", parent), ("@qty", qty), ("@area", area), ("@supplier", supplier)) == 1,
                    "Child qty and summary area, both sets of prices and supplier preserved");
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@id AND parent_id=@parent AND qty=4 AND price=210 AND purchase_price=110",
                    ("@id", sibling), ("@parent", parent)) == 1, "Unselected sibling unchanged");
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id",
                    ("@id", contract)) == 3, "No duplicate area positions");
            }
        }
        finally { File.Delete(file); }
    }

    private static void CheckSourceIdentity(PilotRunner p, long supplier)
    {
        var cs = p.PilotConnection;
        var block = new ExcelImportBlock { Sheet = "QA identity", Title = "QA identity", VolumesOnly = true };
        var section = new ExcelImportSection { Name = "П1" };
        section.Positions.Add(new ExcelImportPosition { Name = "Клапан КВК-160", Unit = "шт", Quantity = 10, SourceRow = 3 });
        block.Sections.Add(section);
        var saved = SqlServerExcelImport.Import(cs, null, "QA identity", "identity.xlsx",
            [new(block, "kp", "", "", "QA identity")], p.Revision());
        var contract = saved.ContractIds.Single();
        var initial = SqlServerExcelExistingUpdate.Read(cs, contract).Rows.Single();
        using var conn = p.Conn();
        var renamed = SqlServerDatabase.ReplaceRows(cs, contract,
            [new SqlServerDatabase.ReplaceUpdate(initial.Id, "Марка коллеги", null, null, 5400, 3000)],
            Array.Empty<long>(), Array.Empty<CopiedRow>(), p.Revision());
        PilotRunner.Check(renamed.Saved, "Manual clipboard replacement");
        PilotRunner.Execute(conn, "UPDATE dbo.positions SET work_price=400 WHERE id=@id; " +
            "INSERT dbo.procurement(position_id,supplier_id,source,stage) VALUES(@id,@supplier,N'buy',N'plan')",
            ("@id", initial.Id), ("@supplier", supplier));
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "QA source rename with same quantity");
            var snapshot = SqlServerExcelExistingUpdate.Read(cs, contract);
            PilotRunner.Check(ExcelSourceIdentity.FirstName(snapshot.Rows.Single().ExtraJson) == "Клапан КВК-160" &&
                ExcelSourceIdentity.MatchName(snapshot.Rows.Single().ExtraJson, "") == "Клапан КВК-160",
                "Clipboard replacement preserves first and latest source names");
            var incoming = new ExcelExistingSourceRow(1, null, "П1", "", "", "Клапан новая марка", "шт",
                10, 0, null, null, "", 3, null);
            ExcelExistingUpdatePlan Plan(ExcelExistingSourceRow source)
            {
                var current = SqlServerExcelExistingUpdate.Read(cs, contract);
                return ExcelExistingUpdatePlan.Build(contract, current.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), current.Rows,
                    new[] { source }, current.UniqueSystems, current.Protected,
                    "identity-test", additionBlocker: current.AdditionBlocker, composition: current.Composition);
            }
            var plan = Plan(incoming).WithExplicitMapping(1, initial.Id);
            var diff = plan.Differences.Single(d => d.Source is not null);
            PilotRunner.Check(diff.SafeToApply && !diff.SafeForBulk, "Rename-only manual mapping requires explicit approval");
            diff.Apply = true;
            // Deliberately omit the document baseline to reach the locked row comparison.
            // Neither mutation bumps the revision or changes the displayed row.
            var originalMetadata = snapshot.Rows.Single().ExtraJson;
            foreach (var changedMetadata in new[] { originalMetadata + " ",
                originalMetadata.Replace("\"src\"", "\"Src\"", StringComparison.Ordinal) })
            {
                PilotRunner.Check(changedMetadata != originalMetadata, "Fixture must change raw provenance");
                PilotRunner.Execute(conn, "UPDATE dbo.positions SET extra_json=@extra WHERE id=@id",
                    ("@extra", changedMetadata), ("@id", initial.Id));
                var rejected = false;
                try { SqlServerExcelExistingUpdate.Apply(cs, file, plan); }
                catch (DBConcurrencyException) { rejected = true; }
                var unchanged = SqlServerExcelExistingUpdate.Read(cs, contract).Rows.Single();
                PilotRunner.Check(rejected && unchanged.ExtraJson == changedMetadata &&
                    unchanged.Name == "Марка коллеги" && unchanged.Quantity == 10 &&
                    unchanged.Price == 5400 && unchanged.PurchasePrice == 3000 && unchanged.WorkPrice == 400,
                    "Exact provenance conflict leaves the colleague's row intact");
                PilotRunner.Check(!SqlServerExcelExistingUpdate.WasCommitted(cs, contract, plan.OperationId()),
                    "Refused provenance CAS must not leave an applied receipt");
                PilotRunner.Execute(conn, "UPDATE dbo.positions SET extra_json=@extra WHERE id=@id",
                    ("@extra", originalMetadata), ("@id", initial.Id));
            }
            var applied = SqlServerExcelExistingUpdate.Apply(cs, file, plan);
            PilotRunner.Check(applied.Saved, "Rename-only import");
            var after = SqlServerExcelExistingUpdate.Read(cs, contract).Rows.Single();
            PilotRunner.Check(after.Id == initial.Id && after.Name == "Марка коллеги" &&
                after.Price == 5400 && after.PurchasePrice == 3000 && after.WorkPrice == 400 &&
                ExcelSourceIdentity.MatchName(after.ExtraJson, "") == incoming.Name, "Source name saved without overwriting manual fields");
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=@id AND supplier_id=@supplier",
                ("@id", initial.Id), ("@supplier", supplier)) == 1, "Supplier preserved");
            File.WriteAllText(file, "QA next source quantity");
            var next = Plan(incoming with { Quantity = 14 });
            var matched = next.Differences.Single(d => d.Source is not null);
            PilotRunner.Check(matched.Existing?.Id == initial.Id && matched.SafeForBulk,
                "Next import automatically resolves remembered name and baseline");
            var undone = SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), applied.Revision);
            PilotRunner.Check(undone.Saved, "Rename-only undo");
            var restored = SqlServerExcelExistingUpdate.Read(cs, contract).Rows.Single();
            PilotRunner.Check(restored.ExtraJson == snapshot.Rows.Single().ExtraJson &&
                restored.Name == "Марка коллеги" && restored.Quantity == 10 &&
                restored.Price == 5400 && restored.PurchasePrice == 3000 && restored.WorkPrice == 400,
                "Undo restores provenance without changing prices or the colleague's name");
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id=@id AND supplier_id=@supplier",
                ("@id", initial.Id), ("@supplier", supplier)) == 1, "Undo preserves supplier");
        }
        finally { File.Delete(file); }
    }
}
