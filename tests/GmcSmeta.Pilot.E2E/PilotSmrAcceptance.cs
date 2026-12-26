using System.Data;
using GmcSmeta.Core.Db;

internal static class PilotSmrAcceptance
{
    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "positions", "contracts", "systems", "smr_costs", "meta", "change_log" }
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

        // Cross the system write chunk boundary without changing the existing
        // rounding fixtures. Every selected system has its own persisted value.
        using (var c = p.Conn())
        {
            PilotRunner.Execute(c,
                "INSERT dbo.systems(contract_id,name,[order],heading,source_num) " +
                "SELECT TOP(401) @id,N'S1 transfer fixture',100,N'',N'' FROM sys.all_objects; " +
                "INSERT dbo.positions(system_id,qty,work_sell) " +
                "SELECT id,1,2 FROM dbo.systems WHERE contract_id=@id AND name=N'S1 transfer fixture';",
                ("@id", id));
        }
        var large = SqlServerCostSummary.TransferSmrToSystemsWithOutcome(cs, id, p.Revision());
        PilotRunner.Check(large.Changed && large.Systems == 403 && large.Total == 804.85m,
            "Multi-chunk system transfer preserves rounded totals");
        using (var c = p.Conn())
        {
            PilotRunner.Check(PilotRunner.Long(c,
                "SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@id AND name=N'S1 transfer fixture' AND smr_amount=2",
                ("@id", id)) == 401, "All system chunks persisted");
            PilotRunner.Check(PilotRunner.Double(c, "SELECT smr_amount FROM dbo.systems WHERE id=@id", ("@id", empty)) == 77,
                "No-price system unchanged after multi-chunk transfer");
        }
        var largeState = State(p);
        PilotRunner.Check(!SqlServerCostSummary.TransferSmrToSystemsWithOutcome(cs, id, p.Revision()).Changed &&
            State(p) == largeState, "Multi-chunk transfer repeat is a true no-op");

        // A missing exact original in the second chunk must not leave the
        // preceding chunk committed. Exercise the common SQL writer in an
        // explicitly caller-owned legacy transaction, not a new writer route.
        using (var c = p.Conn())
        using (var tx = c.BeginTransaction(IsolationLevel.Serializable))
        {
            var entries = SqlSystemSmrTransfer.Read(c, tx, id)
                .Take(SqlSystemSmrTransfer.BatchSize + 1).ToArray();
            PilotRunner.Check(entries.Length == SqlSystemSmrTransfer.BatchSize + 1, "Two-chunk rollback fixture");
            var changes = entries.Select((entry, index) => new SqlSystemSmrTransfer.Change(entry.Id,
                index == entries.Length - 1 ? SqlWriteValue.From(-999d) : entry.Original,
                SqlWriteValue.From(123d))).ToArray();
            var rejected = false;
            try { _ = SqlSystemSmrTransfer.Apply(c, tx, id, changes); }
            catch (DBConcurrencyException) { rejected = true; }
            finally { tx.Rollback(); }
            PilotRunner.Check(rejected, "Late exact-original mismatch rejected");
        }
        PilotRunner.Check(State(p) == largeState, "Late chunk mismatch rolls back every earlier system update");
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
        SqlServerDatabase.SaveResult SaveWork(IEnumerable<long> target, string field, string input) =>
            SqlServerCostSummary.SaveSummaryCells(cs, id, target.Select(position => (position, input)).ToArray(), field, p.Revision());
        void RefuseWork(IEnumerable<long> target, string field, string input, string label)
        {
            var before = State(p);
            PilotRunner.Check(!SaveWork(target, field, input).Saved && State(p) == before, "Atomic refusal: " + label);
        }
        RefuseWork(bad, "work_sell", "20", "foreign last price target");
        bad = ids.Concat(new[] { long.MaxValue }).ToArray();
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, bad, 10, p.Revision()), "missing last markup ID");
        RefuseWork(bad, "work_sell", "20", "missing last price target");
        // The retired expense panel's empty-only bulk writer is not the current
        // Summary writer. Check its explicit selected-cell replacement instead.
        p.Skip("retired-smr-expenses-empty-only", "Removed legacy automatic empty-only expense-panel assignment; exact selected Summary cells tested separately");
        var firstTwo = ids.Take(2).ToArray();
        PilotRunner.Check(SaveWork([firstTwo[0]], "work_sell", "5").Saved, "Seed explicit selected price");
        PilotRunner.Check(SaveWork([firstTwo[1]], "work_sell", "7").Saved, "Set second exact selected price");
        using (var c = p.Conn())
        {
            PilotRunner.Check(PilotRunner.Double(c, "SELECT work_sell FROM dbo.positions WHERE id=@id", ("@id", firstTwo[0])) == 5,
                "Second selected-cell edit preserves existing first value");
            PilotRunner.Check(PilotRunner.Double(c, "SELECT work_sell FROM dbo.positions WHERE id=@id", ("@id", firstTwo[1])) == 7,
                "Selected missing value set");
        }
        RefuseWork([firstTwo[0], firstTwo[0]], "work_sell", "8", "duplicate price target");
        PilotRunner.Check(SaveWork(firstTwo, "work_sell", "").Saved, "Clear the exact selected prices");
        using (var c = p.Conn()) PilotRunner.Check(PilotRunner.Long(c,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@sys AND work_sell IS NULL", ("@sys", p.LargeSystem)) == 501, "Restore exact NULL fixture for markup");
        ExpenseReadBatch(p, id);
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
        // A signed document protects client-facing work sale values; internal
        // costs use their separate existing policy and an archive denies both.
        RefuseWork(ids, "work_sell", "", "signed work sale clear");
        PilotRunner.Check(SaveWork(ids, "work_cost", "").Saved, "Signed internal cost clear permitted");
        using (var c = p.Conn()) PilotRunner.Check(PilotRunner.Long(c,
            "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@sys AND work_cost IS NULL", ("@sys", p.LargeSystem)) == 501,
            "Signed clear affects all internal costs only");
        SqlServerWorkspace.SetObjectArchived(cs, p.ObjectId, true, p.Revision());
        Reject(p, () => SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, id, ids, 10, p.Revision()), "archive markup");
        RefuseWork(ids, "work_cost", "", "archive internal cost clear");
    }

    private static void ExpenseReadBatch(PilotRunner p, int contractId)
    {
        // The removed smr_costs editor is not recreated. Existing historical
        // expense rows still contribute to Summary; test the current reader's
        // whole batch, foreign-owner exclusion and cancellation without writes.
        p.Skip("retired-smr-expenses-delete", "Removed standalone legacy expense-row deletion; historical expense aggregation remains tested here, current Totals article writer is a separate strict SQL case");
        using var c = p.Conn();
        var baseline = PilotRunner.Double(c, "SELECT ISNULL(SUM(amount),0) FROM dbo.smr_costs WHERE contract_id=@id", ("@id", contractId));
        PilotRunner.Execute(c,
            "INSERT dbo.smr_costs(contract_id,note,amount) SELECT TOP(401) @id,N'S1 owned expense',2 FROM sys.all_objects; " +
            "INSERT dbo.smr_costs(contract_id,note,amount) VALUES(@foreign,N'S1 foreign expense',999);",
            ("@id", contractId), ("@foreign", p.SmallContract));
        var before = State(p);
        var expected = (decimal)baseline + 802m;
        using var cancellation = new CancellationTokenSource();
        var expenses = SqlServerCostSummary.Summary(c, contractId, cancellation.Token).Extra.Where(x => x.Kind == "works").Sum(x => x.Cost);
        PilotRunner.Check(expenses == expected && State(p) == before, "All 401 historical expenses contribute once; foreign expense excluded; read unchanged");
        cancellation.Cancel();
        bool cancelled = false;
        try { _ = SqlServerCostSummary.Summary(c, contractId, cancellation.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        PilotRunner.Check(cancelled && State(p) == before, "Cancelled historical expense projection leaves native state untouched");
    }
}
