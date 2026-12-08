using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Data;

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
                PilotRunner.Execute(c, "UPDATE dbo.positions SET name=N'Клапан',unit=N'шт',qty=2,price=200,purchase_price=100,work_price=35,source_row=15,note=N'Ручное примечание',formulas=N'',extra_json=N'{}' WHERE id=@id; " +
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

            foreach (var whole in new[] { false, true })
                CheckCollapsed(p, whole, supplier);
        }
        finally { File.Delete(file); }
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
                var missing = incoming with { Ordinal = 2, Name = "Воздуховод 500x100", SourceRow = 17 };
                var plan = ExcelExistingUpdatePlan.Build(contract, snapshot.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), snapshot.Rows, new[] { incoming, missing },
                    snapshot.UniqueSystems, snapshot.Protected, "collapsed");
                PilotRunner.Check(!plan.Differences.Single(d => d.Source?.Ordinal == 2).SafeToApply,
                    "Unmatched duct must not duplicate collapsed material");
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
            PilotRunner.Check(!Plan(12).Differences.Single(d => d.Existing?.Id == id).SafeToApply,
                "Summary procurement blocks all affected area changes");
            bool rejected = false;
            try { SqlServerExcelExistingUpdate.Apply(cs, file, stale); }
            catch (Exception ex) when (ex is InvalidOperationException or DBConcurrencyException)
            { rejected = true; }
            PilotRunner.Check(rejected, "Stale plan after summary procurement must be rejected");
            Verify(5, 5.8);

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
}
