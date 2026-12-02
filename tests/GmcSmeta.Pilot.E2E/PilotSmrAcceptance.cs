using System.Data;
using GmcSmeta.Core.Db;

internal static class PilotSmrAcceptance
{
    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "positions", "contracts", "systems", "meta", "change_log" }
            .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] ORDER BY " + (t == "meta" ? "[key]" : "id") + " FOR JSON PATH, INCLUDE_NULL_VALUES")));
    }

    private static void Reject(PilotRunner p, Action action, string label)
    {
        var before = State(p);
        var rejected = false;
        try { action(); }
        catch (ArgumentException) { rejected = true; }
        catch (InvalidOperationException) { rejected = true; }
        catch (DBConcurrencyException) { rejected = true; }
        PilotRunner.Check(rejected && State(p) == before, "Atomic refusal: " + label);
    }

    internal static void Rounding(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var id = checked((int)p.SmallContract);
        var second = SqlServerDatabase.AddSection(cs, id, "Precise", false, null, p.Revision()).SystemId!.Value;
        var empty = SqlServerDatabase.AddSection(cs, id, "No prices", false, null, p.Revision()).SystemId!.Value;
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "DELETE dbo.positions WHERE system_id=@sys;" +
                "INSERT dbo.positions(system_id,qty,work_sell) VALUES(@sys,0.333,1),(@sys,0.333,1),(@sys,0.333,1)," +
                "(@second,0.125,12.3456),(@second,2.75,0.11111),(@empty,5,NULL);" +
                "UPDATE dbo.systems SET smr_amount=77 WHERE id=@empty",
                ("@sys", p.SmallSystem), ("@second", second), ("@empty", empty));
        }
        var result = SqlServerCostSummary.TransferSmrToSystemsWithRevision(cs, id, p.Revision());
        using var verify = p.Conn();
        // Independent CPython round(sum(...),2): 1.00 and 1.85, not row-rounded 0.99.
        PilotRunner.Check(result.Systems == 2 && result.Total == 2.85m && result.Revision == p.Revision(), "Transferred totals/revision");
        foreach (var (system, expected) in new[] { (p.SmallSystem, 1d), (second, 1.85d), (empty, 77d) })
            PilotRunner.Check(PilotRunner.Double(verify, "SELECT smr_amount FROM dbo.systems WHERE id=@id", ("@id", system)) == expected,
                "Python reference or no-price preservation");
        var beforeRepeat = State(p);
        var repeatedOutcome = SqlServerCostSummary.TransferSmrToSystemsWithOutcome(cs, id, p.Revision());
        PilotRunner.Check(!repeatedOutcome.Changed && repeatedOutcome.Systems == 0 &&
            repeatedOutcome.Revision == p.Revision() &&
            repeatedOutcome.Message.Contains("совпадают", StringComparison.OrdinalIgnoreCase) &&
            State(p) == beforeRepeat, "Repeat transfer is a non-mutating Python-equivalent no-op");
        Reject(p, () => SqlServerCostSummary.TransferSmrToSystemsWithRevision(cs, id, p.Revision()),
            "legacy repeat transfer wrapper");
    }

    internal static void Batches(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var id = checked((int)p.LargeContract);
        long foreign;
        long[] ids;
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c, "INSERT dbo.positions(system_id,qty,work_cost,work_sell) " +
                "SELECT TOP(501) @sys,1,10,NULL FROM sys.all_objects", ("@sys", p.LargeSystem));
            using var read = new Microsoft.Data.SqlClient.SqlCommand("SELECT id FROM dbo.positions WHERE system_id=@sys ORDER BY id", c);
            read.Parameters.AddWithValue("@sys", p.LargeSystem);
            using var r = read.ExecuteReader();
            var list = new List<long>(); while (r.Read()) list.Add(r.GetInt64(0)); ids = list.ToArray();
        }
        using (var c = p.Conn()) foreign = PilotRunner.Long(c, "SELECT TOP(1) id FROM dbo.positions WHERE system_id=@sys", ("@sys", p.SmallSystem));
        PilotRunner.Check(ids.Length == 501, "More-than-one-chunk fixture");
        var bad = ids.Concat(new[] { foreign }).ToArray();
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, bad, 10, p.Revision()), "foreign in last markup chunk");
        Reject(p, () => SqlServerSmrExpenses.SetWorkUnitPrices(cs, id, bad, "work_sell", 20, false, p.Revision()), "foreign in last price chunk");
        bad = ids.Concat(new[] { long.MaxValue }).ToArray();
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, bad, 10, p.Revision()), "missing last markup ID");
        Reject(p, () => SqlServerSmrExpenses.SetWorkUnitPrices(cs, id, bad, "work_sell", 20, false, p.Revision()), "missing last price ID");
        UndoSnapshot original;
        using (var c = p.Conn()) original = SqlServerUndo.Snapshot(c, null, id)!;
        var changed = SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, ids, -100, p.Revision());
        PilotRunner.Check(changed.Changed == 501 && changed.Revision == p.Revision(), "NULL to explicit zero");
        var state = State(p);
        var repeated = SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, ids, -100, p.Revision());
        PilotRunner.Check(repeated.Changed == 0 && State(p) == state, "No-op preserves revision/log");
        UndoSnapshot current;
        using (var c = p.Conn()) current = SqlServerUndo.Snapshot(c, null, id)!;
        var undo = SqlServerUndo.Apply(cs, id, original, current, undo: true);
        PilotRunner.Check(undo.Status == UndoApplyStatus.Applied, "Undo markup");
        using (var c = p.Conn()) PilotRunner.Check(PilotRunner.Long(c,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@sys AND work_sell IS NULL", ("@sys", p.LargeSystem)) == 501, "Undo restores NULL");
        UndoSnapshot restored;
        using (var c = p.Conn()) restored = SqlServerUndo.Snapshot(c, null, id)!;
        PilotRunner.Check(SqlServerUndo.Apply(cs, id, current, restored, undo: false).Status == UndoApplyStatus.Applied, "Redo markup");
        PilotRunner.Check(SqlServerWorkspace.SetContractLocked(cs, id, true, p.Revision()), "Sign estimate");
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, ids, 10, p.Revision()), "signed markup");
        var clear = SqlServerSmrExpenses.SetWorkUnitPrices(cs, id, ids, "work_sell", null, false, p.Revision());
        PilotRunner.Check(clear.Changed == 501, "Signed internal-price clear permitted");
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, true, p.Revision());
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, ids, 10, p.Revision()), "archive markup");
        Reject(p, () => SqlServerSmrExpenses.SetWorkUnitPrices(cs, id, ids, "work_cost", null, false, p.Revision()), "archive internal clear");
    }
}
