using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class PilotFillWorkAcceptance
{
    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "objects", "positions", "contracts", "systems", "acts", "act_lines", "meta", "change_log" }
            .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] ORDER BY " +
                (t == "meta" ? "[key]" : "id") + " FOR JSON PATH, INCLUDE_NULL_VALUES")));
    }

    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var doc = checked((int)p.SmallContract);
        long empty, zero, existing, child, outside, unsigned, signed, foreign;
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id=@id", ("@id", doc));
            var catalog = PilotRunner.Long(c, "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(N'fill-work',N'Fill work',N'шт')");
            var unrelatedCatalog = PilotRunner.Long(c, "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(N'fill-work-unrelated',N'Other work',N'шт')");
            PilotRunner.Execute(c, "INSERT dbo.positions(system_id,name,catalog_item_id,work_price,qty) VALUES(@sys,N'Unrelated rate',@cat,999,1)",
                ("@sys", PilotRunner.Long(c, "SELECT TOP(1) id FROM dbo.systems WHERE contract_id=@id ORDER BY id", ("@id", p.LargeContract))), ("@cat", unrelatedCatalog));
            PilotRunner.Execute(c, "UPDATE dbo.positions SET catalog_item_id=@cat,work_price=42.125 WHERE id=@id",
                ("@cat", catalog), ("@id", p.FirstPosition));
            long Add(string name, object value, long? parent = null, bool extra = false) => PilotRunner.Long(c,
                "INSERT dbo.positions(system_id,name,catalog_item_id,work_price,qty,parent_id,out_of_kp,formulas) " +
                "OUTPUT inserted.id VALUES(@sys,@name,@cat,@price,2,@parent,@extra,N'{\"work_price\":\"1+2\",\"qty\":\"1+1\"}')",
                ("@sys", p.SmallSystem), ("@name", name), ("@cat", catalog), ("@price", value),
                ("@parent", (object?)parent ?? DBNull.Value), ("@extra", extra));
            empty = Add("Empty", DBNull.Value);
            zero = Add("Zero", 0d);
            existing = Add("Existing", 11d);
            child = Add("Child", DBNull.Value, empty);
            outside = Add("Outside", DBNull.Value, extra: true);
            unsigned = PilotRunner.Long(c, "INSERT dbo.acts(contract_id) OUTPUT inserted.id VALUES(@id)", ("@id", doc));
            foreach (var act in new[] { unsigned })
                PilotRunner.Execute(c, "INSERT dbo.act_lines(act_id,position_id,qty,work_price) VALUES(@act,@pos,2,7)",
                    ("@act", act), ("@pos", empty));
        }
        // The latest positive catalog price is the existing row (11), not FirstPosition (42.125).
        var revision = p.Revision();
        UndoSnapshot before;
        using (var c = p.Conn()) before = SqlServerUndo.Snapshot(c, null, doc)!;
        var receiptResult = SqlServerCatalog.FillWorkFromCatalogWithReceipt(cs, doc, true, revision);
        var result = (receiptResult.Processed, receiptResult.Changed, receiptResult.Revision);
        PilotRunner.Check(receiptResult.WriteReceipt?.CellBefore?.Equals(before) == true &&
            receiptResult.WriteReceipt.CellAfter is not null, "Fill receipt has exact transaction before/after");
        PilotRunner.Check(result.Changed == 2 && result.Processed == 2 && result.Revision == p.Revision() &&
            result.Revision != revision, "Exact counts and own committed revision");
        using (var c = p.Conn())
        {
            foreach (var id in new[] { empty, zero, existing })
                PilotRunner.Check(PilotRunner.Double(c, "SELECT work_price FROM dbo.positions WHERE id=@id", ("@id", id)) == 11d,
                    "Only empty root rows filled from latest catalog value");
            PilotRunner.Check(PilotRunner.Long(c, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id IN (@child,@outside) AND work_price IS NULL",
                ("@child", child), ("@outside", outside)) == 2, "Components and outside rows preserved");
            var formulas = System.Text.Json.Nodes.JsonNode.Parse(PilotRunner.Text(c,
                "SELECT formulas FROM dbo.positions WHERE id=@id", ("@id", empty)))!.AsObject();
            PilotRunner.Check(formulas.Count == 1 && formulas["qty"]!.GetValue<string>() == "1+1",
                "Work formula removed, quantity formula retained");
            foreach (var (act, expected) in new[] { (unsigned, 11d) })
                PilotRunner.Check(PilotRunner.Double(c, "SELECT work_price FROM dbo.act_lines WHERE act_id=@id", ("@id", act)) == expected,
                    "Unsigned same-document act only");
            PilotRunner.Check(PilotRunner.Double(c, "SELECT smr_amount FROM dbo.acts WHERE id=@id", ("@id", unsigned)) == 22d,
                "Unsigned act work amount synchronized");
        }
        var stable = State(p);
        result = SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision());
        PilotRunner.Check(result.Changed == 0 && result.Processed == 0 && State(p) == stable, "Repeat preserves revision and journal");
        UndoSnapshot after;
        using (var c = p.Conn()) after = SqlServerUndo.Snapshot(c, null, doc)!;
        PilotRunner.Check(receiptResult.WriteReceipt!.CellAfter!.Equals(after), "Fill receipt matches SQL readback");
        var undoResult = SqlServerUndo.Apply(cs, doc, receiptResult.WriteReceipt.CellBefore!,
            receiptResult.WriteReceipt.CellAfter, true);
        PilotRunner.Check(undoResult.Status == UndoApplyStatus.Applied, "Undo fill: " + undoResult.Status + " / " + undoResult.Error);
        using (var c = p.Conn())
        {
            PilotRunner.Check(PilotRunner.Long(c, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE id=@id AND work_price IS NULL", ("@id", empty)) == 1,
                "Undo restores NULL");
            PilotRunner.Check(PilotRunner.Double(c, "SELECT work_price FROM dbo.act_lines WHERE act_id=@id", ("@id", unsigned)) == 7d,
                "Undo restores unsigned act");
        }
        UndoSnapshot undone;
        using (var c = p.Conn()) undone = SqlServerUndo.Snapshot(c, null, doc)!;
        PilotRunner.Check(SqlServerUndo.Apply(cs, doc, after, undone, false).Status == UndoApplyStatus.Applied, "Redo fill");
        void Reject(Action action, string label)
        {
            var state = State(p);
            Exception? error = null;
            try { action(); } catch (Exception ex) when (ex is InvalidOperationException or DBConcurrencyException or SqlException) { error = ex; }
            PilotRunner.Check(error is not null && State(p) == state, "Atomic refusal: " + label);
        }
        Reject(() => SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, revision), "stale second client");
        SqlServerWorkspace.SetContractLocked(cs, doc, true, p.Revision());
        Reject(() => SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision()), "signed estimate");
        SqlServerWorkspace.SetContractLocked(cs, doc, false, p.Revision());
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, true, p.Revision());
        Reject(() => SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision()), "archived object");
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, false, p.Revision());
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "UPDATE dbo.positions SET work_price=NULL WHERE id IN (@empty,@zero)", ("@empty", empty), ("@zero", zero));
            PilotRunner.Execute(c, "CREATE TRIGGER dbo.fill_work_fault ON dbo.meta AFTER UPDATE AS BEGIN " +
                "IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51033,'Synthetic revision fault',1; END");
        }
        try { Reject(() => SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision()), "late transaction failure"); }
        finally { using var c = p.Conn(); PilotRunner.Execute(c, "DROP TRIGGER dbo.fill_work_fault"); }
        // A trigger on one fill can write another target under our own transaction/locks.
        // Must reject both NULL -> 0 (same "empty" UI state) and NULL -> nonempty.
        foreach (var intervening in new[] { 0, 77 })
        {
            using (var c = p.Conn())
                PilotRunner.Execute(c, $"CREATE TRIGGER dbo.fill_work_target_drift ON dbo.positions AFTER UPDATE AS BEGIN " +
                    $"SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted WHERE id={empty}) " +
                    $"UPDATE dbo.positions SET work_price={intervening} WHERE id={zero}; END");
            try { Reject(() => SqlServerCatalog.FillWorkFromCatalogWithReceipt(cs, doc, true, p.Revision()), "later target changed"); }
            finally { using var c = p.Conn(); PilotRunner.Execute(c, "DROP TRIGGER dbo.fill_work_target_drift"); }
        }
        // A late side effect can invalidate a previously written target even if every UPDATE matched.
        using (var c = p.Conn())
            PilotRunner.Execute(c, $"CREATE TRIGGER dbo.fill_work_receipt_drift ON dbo.meta AFTER UPDATE AS BEGIN " +
                $"SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') " +
                $"UPDATE dbo.positions SET work_price=77 WHERE id={empty}; END");
        try { Reject(() => SqlServerCatalog.FillWorkFromCatalogWithReceipt(cs, doc, true, p.Revision()), "receipt target differs"); }
        finally { using var c = p.Conn(); PilotRunner.Execute(c, "DROP TRIGGER dbo.fill_work_receipt_drift"); }
        result = SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision());
        PilotRunner.Check(result.Changed == 2 && result.Revision == p.Revision(), "Fresh read and recovery after fault");
        using (var c = p.Conn())
        {
            signed = PilotRunner.Long(c, "INSERT dbo.acts(contract_id,signed) OUTPUT inserted.id VALUES(@id,1)", ("@id", doc));
            foreign = PilotRunner.Long(c, "INSERT dbo.acts(contract_id) OUTPUT inserted.id VALUES(@id)", ("@id", p.LargeContract));
            foreach (var act in new[] { signed, foreign })
                PilotRunner.Execute(c, "INSERT dbo.act_lines(act_id,position_id,qty,work_price) VALUES(@act,@pos,2,7)",
                    ("@act", act), ("@pos", empty));
            PilotRunner.Execute(c, "UPDATE dbo.positions SET work_price=NULL WHERE id=@id", ("@id", empty));
        }
        SqlServerCatalog.FillWorkFromCatalogWithRevision(cs, doc, true, p.Revision());
        using (var c = p.Conn())
        {
            foreach (var act in new[] { signed, foreign })
                PilotRunner.Check(PilotRunner.Double(c, "SELECT work_price FROM dbo.act_lines WHERE act_id=@id", ("@id", act)) == 7d,
                    "Signed and foreign act prices preserved");
            // Even if a caller accidentally supplies a signed act ID, the shared
            // positional-SMR writer must not change its frozen amount.
            using (var tx = c.BeginTransaction(IsolationLevel.Serializable))
            {
                using var sentinel = new SqlCommand("UPDATE dbo.acts SET smr_amount=123.5 WHERE id=@id AND signed=1", c, tx);
                sentinel.Parameters.Add("@id", SqlDbType.BigInt).Value = signed;
                PilotRunner.Check(sentinel.ExecuteNonQuery() == 1, "Signed SMR fixture missing");
                SqlServerDatabase.SyncActWork(c, tx, new[] { signed, unsigned, signed });
                using var verify = new SqlCommand("SELECT smr_amount FROM dbo.acts WHERE id=@id", c, tx);
                verify.Parameters.Add("@id", SqlDbType.BigInt).Value = signed;
                PilotRunner.Check(Convert.ToDouble(verify.ExecuteScalar()) == 123.5d, "Shared SMR sync changed signed act");
                verify.Parameters["@id"].Value = unsigned;
                PilotRunner.Check(Convert.ToDouble(verify.ExecuteScalar()) == 22d, "Shared SMR sync changed rounding or skipped unsigned act");
                tx.Rollback();
            }
            // Undo intentionally refuses any document with signed acts. Its positive
            // roundtrip above and below uses an unsigned fixture, preserving this policy.
            PilotRunner.Execute(c, "DELETE dbo.act_lines WHERE act_id IN (@signed,@foreign); DELETE dbo.acts WHERE id IN (@signed,@foreign)",
                ("@signed", signed), ("@foreign", foreign));
        }
        // UI acceptance runs while this owned nonce database exists.
        RunWpf(p, empty);
    }

    private static void RunWpf(PilotRunner p, long position)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--fill-work-check", "-Log", "fill-work-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_FILL_WORK_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_FILL_WORK_NONCE"] = p.Token;
        start.Environment["GMC_FILL_WORK_DOCUMENT"] = p.SmallContract.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_FILL_WORK_POSITION"] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process = System.Diagnostics.Process.Start(start)!;
        PilotRunner.Check(process.WaitForExit(180000) && process.ExitCode == 0, "Loaded WPF fill/Undo/Redo/failure acceptance");
    }
}
