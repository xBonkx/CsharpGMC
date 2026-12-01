using System.Text.Json;
using GmcSmeta.Core.Db;

internal static class PilotStageUndoAcceptance
{
    private static UndoSnapshot Snapshot(PilotRunner p, long id)
    {
        using var c = p.Conn();
        return SqlServerUndo.Snapshot(c, null, checked((int)id))!;
    }

    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "objects", "contracts", "systems", "positions", "acts", "act_lines", "meta", "change_log" }
            .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] ORDER BY " +
                (t == "meta" ? "[key]" : "id") + " FOR JSON PATH, INCLUDE_NULL_VALUES")));
    }

    private static string Business(UndoSnapshot snapshot) => JsonSerializer.Serialize(snapshot.TableNames
        .Where(key => key != "stage_context").ToDictionary(key => key, key => snapshot.Rows(key)));

    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        var full = p.SmallContract;
        foreach (var (field, value) in new[] { ("qty", "10"), ("price", "100"), ("name", "Исходная позиция") })
            PilotRunner.Check(SqlServerDatabase.SaveCell(cs, p.FirstPosition, field, value, p.Revision()).Saved, "Source fixture");
        var stage = SqlServerStages.CreateStage(cs, full, p.Revision());
        var other = SqlServerStages.CreateStage(cs, full, p.Revision());
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, stage, p.FirstPosition, 3m, p.Revision()).Saved, "Stage allocation");
        PilotRunner.Check(SqlServerStages.SetStageQty(cs, other, p.FirstPosition, 2m, p.Revision()).Saved, "Other allocation");
        var rest = SqlServerStages.CreateRest(cs, full, p.Revision());
        long Row(long doc)
        {
            using var c = p.Conn();
            return PilotRunner.Long(c, "SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE sy.contract_id=@doc AND p.stage_src=@source", ("@doc", doc), ("@source", p.FirstPosition));
        }
        var position = Row(stage);
        double RestQuantity()
        {
            using var c = p.Conn();
            return PilotRunner.Double(c, "SELECT p.qty FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE sy.contract_id=@doc AND p.stage_src=@source", ("@doc", rest), ("@source", p.FirstPosition));
        }
        var outside = Business(Snapshot(p, full)) + Business(Snapshot(p, other));
        foreach (var (field, value) in new[] { ("note", "Проверка отмены этапа"), ("price", "=10*12"), ("qty", "=2+2") })
        {
            var before = Snapshot(p, stage);
            PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, field, value, p.Revision(), stage).Saved, "Edit stage " + field);
            var after = Snapshot(p, stage);
            var undone = SqlServerUndo.Apply(cs, checked((int)stage), before, after, true);
            PilotRunner.Check(undone.Status == UndoApplyStatus.Applied && undone.Revision == p.Revision(),
                "Undo stage " + field + ": " + undone.Status + " / " + undone.Error);
            PilotRunner.Check(Snapshot(p, stage).Equals(before), "Exact stage snapshot after Undo");
            PilotRunner.Check(SqlServerUndo.Apply(cs, checked((int)stage), after, Snapshot(p, stage), false).Status == UndoApplyStatus.Applied,
                "Redo stage " + field);
            PilotRunner.Check(Snapshot(p, stage).Equals(after), "Exact stage snapshot after Redo");
            PilotRunner.Check(Business(Snapshot(p, full)) + Business(Snapshot(p, other)) == outside, "Source and sibling preserved");
        }
        PilotRunner.Check(RestQuantity() == 4d && Row(stage) == position, "Rest=10-4-2; stage ID/link preserved");
        void Reject(UndoSnapshot target, UndoSnapshot current, string label, UndoApplyStatus? status = null)
        {
            var state = State(p);
            var result = SqlServerUndo.Apply(cs, checked((int)stage), target, current, true);
            PilotRunner.Check((status is null ? result.Status != UndoApplyStatus.Applied : result.Status == status) && State(p) == state,
                "Atomic refusal: " + label + " / " + result.Status + " / " + result.Error);
        }
        var baseline = Snapshot(p, stage);
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, "note", "Следующий шаг", p.Revision()).Saved, "Second checkpoint");
        var latest = Snapshot(p, stage);
        var siblingRow = Row(other);
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, siblingRow, "note", "Другой клиент", p.Revision()).Saved, "Independent client");
        Reject(baseline, latest, "stale sibling context", UndoApplyStatus.Moved);
        Reject(baseline, Snapshot(p, stage), "old target context cannot be laundered", UndoApplyStatus.Failed);
        void Guard(string sql, string restore, string label)
        {
            using (var c = p.Conn()) PilotRunner.Execute(c, sql, ("@stage", stage), ("@full", full), ("@object", p.ObjectId));
            try { var current = Snapshot(p, stage); Reject(current, current, label, UndoApplyStatus.Failed); }
            finally { using var c = p.Conn(); PilotRunner.Execute(c, restore, ("@stage", stage), ("@full", full), ("@object", p.ObjectId)); }
        }
        Guard("UPDATE dbo.contracts SET locked=1 WHERE id=@full", "UPDATE dbo.contracts SET locked=0 WHERE id=@full", "locked parent");
        Guard("UPDATE dbo.contracts SET locked=1 WHERE id=@stage", "UPDATE dbo.contracts SET locked=0 WHERE id=@stage", "signed stage");
        Guard("UPDATE dbo.contracts SET stage_sum=123 WHERE id=@stage", "UPDATE dbo.contracts SET stage_sum=NULL WHERE id=@stage", "contractual target");
        Guard("UPDATE dbo.objects SET archived=1 WHERE id=@object", "UPDATE dbo.objects SET archived=0 WHERE id=@object", "archive");
        var currentStage = Snapshot(p, stage);
        using (var c = p.Conn()) PilotRunner.Execute(c, "INSERT dbo.acts(contract_id,signed) VALUES(@stage,1)", ("@stage", stage));
        var signed = Snapshot(p, stage);
        Reject(signed, signed, "signed KS", UndoApplyStatus.Failed);
        using (var c = p.Conn()) PilotRunner.Execute(c, "DELETE dbo.acts WHERE contract_id=@stage", ("@stage", stage));
        // A stored state exceeding the source must never be restored, even when
        // another old editor was able to save such a quantity directly.
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, "qty", "9", p.Revision()).Saved, "Overflow target fixture");
        var overflow = Snapshot(p, stage);
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, "qty", "4", p.Revision()).Saved, "Restore valid quantity fixture");
        Reject(overflow, Snapshot(p, stage), "over-allocation rollback", UndoApplyStatus.Failed);
        var beforeFault = Snapshot(p, stage);
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, "note", "Сбой восстановления", p.Revision()).Saved, "Fault checkpoint");
        using (var c = p.Conn()) PilotRunner.Execute(c, "CREATE TRIGGER dbo.stage_undo_fault ON dbo.meta AFTER UPDATE AS BEGIN " +
            "IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51035,'Synthetic undo failure',1; END");
        try { Reject(beforeFault, Snapshot(p, stage), "late SQL rollback", UndoApplyStatus.Failed); }
        finally { using var c = p.Conn(); PilotRunner.Execute(c, "DROP TRIGGER dbo.stage_undo_fault"); }
        RunWpf(p, stage, position);
        // More than 2500 editable rows: no snapshot or ID truncation. These
        // independent stage-only rows do not alter allocation of the source KP.
        using (var c = p.Conn()) PilotRunner.Execute(c, "INSERT dbo.positions(system_id,name,qty,price) " +
            "SELECT TOP(2500) @sys,N'Большой этап',1,7 FROM sys.all_objects a CROSS JOIN sys.all_objects b",
            ("@sys", Snapshot(p, stage).Rows("systems").First()["id"]!));
        var largeBefore = Snapshot(p, stage);
        PilotRunner.Check(largeBefore.Rows("positions").Count == 2501, "2501-row stage fixture");
        PilotRunner.Check(SqlServerDatabase.SaveCell(cs, position, "note", "Большой Undo", p.Revision()).Saved, "Large edit");
        var largeAfter = Snapshot(p, stage);
        PilotRunner.Check(SqlServerUndo.Apply(cs, checked((int)stage), largeBefore, largeAfter, true).Status == UndoApplyStatus.Applied,
            "2501-row Undo");
        PilotRunner.Check(SqlServerUndo.Apply(cs, checked((int)stage), largeAfter, Snapshot(p, stage), false).Status == UndoApplyStatus.Applied,
            "2501-row Redo");
        Console.WriteLine("Stage Undo: text/price/formula/quantity, rest, 2501 rows, dependency conflicts, guards and rollback PASS.");
    }

    private static void RunWpf(PilotRunner p, long stage, long position)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        PilotRunner.Check(root is not null, "Repository root");
        var start = new System.Diagnostics.ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--stage-undo-check", "-Log", "stage-undo-wpf.log" })
            start.ArgumentList.Add(arg);
        start.Environment["GMC_STAGE_UNDO_CONNECTION"] = p.PilotConnection;
        start.Environment["GMC_STAGE_UNDO_NONCE"] = p.Token;
        start.Environment["GMC_STAGE_UNDO_DOCUMENT"] = stage.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["GMC_STAGE_UNDO_POSITION"] = position.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var process = System.Diagnostics.Process.Start(start)!;
        PilotRunner.Check(process.WaitForExit(180000) && process.ExitCode == 0, "Loaded stage WPF Undo/Redo");
    }
}
