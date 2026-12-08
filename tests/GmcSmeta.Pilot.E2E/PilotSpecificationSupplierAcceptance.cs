using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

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
                PilotRunner.Execute(c, "UPDATE dbo.positions SET qty=2,price=200,purchase_price=100,work_price=35,source_row=15,note=N'Ручное примечание',formulas=N'',extra_json=N'{}' WHERE id=@id; " +
                    "INSERT dbo.suppliers(name,note) VALUES(N'Поставщик проверки',N'')", ("@id", id));
                supplier = PilotRunner.Long(c, "SELECT id FROM dbo.suppliers WHERE name=N'Поставщик проверки'");
                PilotRunner.Execute(c, "INSERT dbo.procurement(position_id,supplier_id,source,stage) VALUES(@id,@supplier,N'buy',N'plan')",
                    ("@id", id), ("@supplier", supplier));
            }

            ExcelExistingUpdatePlan Plan(decimal qty)
            {
                var snapshot = SqlServerExcelExistingUpdate.Read(cs, contract);
                var row = snapshot.Rows.Single(r => r.Id == id);
                var incoming = new ExcelExistingSourceRow(1, null, row.SectionPath, row.ParentName,
                    row.Number, row.Name, row.Unit, qty, 999, 888, 777, "Excel note", 15, id);
                return ExcelExistingUpdatePlan.Build(contract, snapshot.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), snapshot.Rows,
                    new[] { incoming }, snapshot.UniqueSystems, snapshot.Protected, "supplier-test");
            }

            void Verify(decimal quantity, string stage)
            {
                using var c = p.Conn();
                PilotRunner.Check(PilotRunner.Long(c,
                    "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.procurement q ON q.position_id=p.id " +
                    "WHERE p.id=@id AND p.qty=@qty AND p.price=200 AND p.purchase_price=100 AND p.work_price=35 " +
                    "AND p.note=N'Ручное примечание' AND q.supplier_id=@supplier AND q.stage=@stage",
                    ("@id", id), ("@qty", (double)quantity), ("@supplier", supplier), ("@stage", stage)) == 1,
                    "Quantity, all prices, note and supplier readback");
            }

            var plan = Plan(3);
            var change = plan.Differences.Single(d => d.Existing?.Id == id);
            PilotRunner.Check(change.SafeToApply, "Supplier-only planning record must not block quantity");
            change.Apply = true;
            var saved = SqlServerExcelExistingUpdate.Apply(cs, file, plan);
            PilotRunner.Check(saved.Saved, "Quantity update with supplier: " + saved.Error);
            Verify(3, "plan");

            var undone = SqlServerExcelExistingUpdate.UndoQuantities(cs, contract, plan.OperationId(), saved.Revision);
            PilotRunner.Check(undone.Saved, "Quantity undo with supplier: " + undone.Error);
            Verify(2, "plan");

            File.WriteAllText(file, "Second synthetic specification");
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET order_ref=N'ORDER-1' WHERE position_id=@id", ("@id", id));
            var blocked = Plan(4).Differences.Single(d => d.Existing?.Id == id);
            PilotRunner.Check(!blocked.SafeToApply, "Order reference must block quantity");
            Verify(2, "plan");

            // A collapsed document must refuse both a new preview and a
            // previously approved plan, even if the global revision has not changed.
            using (var c = p.Conn())
                PilotRunner.Execute(c, "UPDATE dbo.procurement SET order_ref=N'' WHERE position_id=@id", ("@id", id));
            var beforeCollapse = Plan(4);
            beforeCollapse.Differences.Single(d => d.Existing?.Id == id).Apply = true;
            foreach (var mode in new[] { "sys", "all" })
            {
                using (var c = p.Conn())
                    PilotRunner.Execute(c, "UPDATE dbo.contracts SET m2_mode=@mode WHERE id=@id",
                        ("@mode", mode), ("@id", contract));
                bool previewRejected = false, applyRejected = false;
                try { Plan(4); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("свёрткой м²"))
                { previewRejected = true; }
                try { SqlServerExcelExistingUpdate.Apply(cs, file, beforeCollapse); }
                catch (InvalidOperationException ex) when (ex.Message.Contains("свёрткой м²"))
                { applyRejected = true; }
                PilotRunner.Check(previewRejected && applyRejected, "Collapsed area must fail closed");
                Verify(2, "plan");
            }
        }
        finally { File.Delete(file); }
    }
}
