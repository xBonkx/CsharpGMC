using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LocalUndoTests
{
    private static UndoSnapshot Snap(double qty, double price, string note = "",
        string formulas = "{}", long system = 11) => new(1, new()
    {
        ["contract"] = [new() { ["id"] = 1L, ["kind"] = "kp", ["stage_of"] = null }],
        ["positions"] = [new() { ["id"] = 2L, ["system_id"] = system, ["name"] = "Item",
            ["qty"] = qty, ["price"] = price, ["note"] = note, ["formulas"] = formulas }],
    });

    private sealed class Server(UndoSnapshot initial)
    {
        internal UndoSnapshot State = initial;
        internal int StrictCalls;
        internal UndoManager Manager() => new(_ => State,
            (_, target, expected, _) =>
            {
                StrictCalls++;
                if (!State.Equals(expected)) return new(UndoApplyStatus.Moved, null, State);
                State = target;
                return new(UndoApplyStatus.Applied, State, null);
            },
            (_, target, expected, _) =>
            {
                var projected = UndoCellPatch.TryCreate(expected!, target)?.Project(State, expected!);
                if (projected is null) return new(UndoApplyStatus.Moved, null, State);
                State = projected;
                return new(UndoApplyStatus.Applied, State, null);
            });
    }

    [Fact]
    public void SqlReceiptHistoryComparisonAndSelectiveUndoPreserve2501Rows()
    {
        var positions = Enumerable.Range(1, 2501).Select(i =>
            new Dictionary<string, object?>
            {
                ["id"] = (long)i, ["system_id"] = 11L, ["parent_id"] = null, ["order"] = i,
                ["qty"] = 1d, ["price"] = 10d, ["purchase_price"] = 2d,
                ["name"] = "Item", ["unit"] = "шт", ["formulas"] = "{}"
            }).ToList();
        UndoSnapshot Create(List<Dictionary<string, object?>> rows) => new(1, new()
        {
            ["contract"] = [new() { ["id"] = 1L, ["stage_of"] = null }],
            ["systems"] = [new() { ["id"] = 11L, ["contract_id"] = 1L, ["parent_id"] = null, ["order"] = 1 }],
            ["positions"] = rows,
        }, sqlReadback: true);
        var before = Create(positions);
        var changed = positions.ToList();
        changed[2499] = new(positions[2499]) { ["purchase_price"] = 4d };
        var after = Create(changed);
        var independent = changed.ToList();
        independent[0] = new(changed[0]) { ["price"] = 19d };
        var colleague = Create(independent);
        Assert.True(before.SameHistorySnapshot(Create(positions.ToList())));
        Assert.False(before.SameHistorySnapshot(after));
        Assert.False(after.SameHistorySnapshot(colleague));
        var forward = UndoCellPatch.TryCreate(before, after);
        Assert.NotNull(forward);
        Assert.Equal("purchase_price", Assert.Single(forward!.Edits).Field);
        var reverse = UndoCellPatch.TryCreate(after, before);
        Assert.NotNull(reverse);
        Assert.Equal(2500L, Assert.Single(reverse!.Edits).Id);
        var server = new Server(after);
        var manager = server.Manager();
        manager.RecordChange(1, before, after);
        server.State = colleague;
        manager.ReconcileSnapshot(1, colleague);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(19d, server.State.Rows("positions")[0]["price"]);
        Assert.Equal(2d, server.State.Rows("positions")[2499]["purchase_price"]);
        Assert.Equal(0, server.StrictCalls);
        Assert.Equal(before.Canonical == after.Canonical, before.SameHistorySnapshot(after));
    }

    [Fact]
    public void SharedSqlRowWithMalformedFormulaStillRejectsSelectivePatch()
    {
        var row = new Dictionary<string, object?> { ["id"] = 1L, ["formulas"] = "invalid json" };
        UndoSnapshot Create(double price) => new(1, new()
        {
            ["contract"] = [new() { ["id"] = 1L, ["stage_of"] = null }],
            ["positions"] = [row, new() { ["id"] = 2L, ["price"] = price, ["formulas"] = "{}" }],
        }, sqlReadback: true);
        Assert.Null(UndoCellPatch.TryCreate(Create(10), Create(20)));
    }

    [Fact]
    public void UndoRedoOwnQuantityKeepsColleaguePriceAndFormula()
    {
        var before = Snap(10, 500);
        var own = Snap(20, 500, formulas: "{\"qty\":\"=10+10\"}");
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Snap(20, 700, formulas: "{\"qty\":\"=10+10\",\"price\":\"=350*2\"}");
        manager.ReconcileSnapshot(1, server.State);
        Assert.True(manager.CanUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(10, 700, formulas: "{\"price\":\"=350*2\"}"), server.State));
        server.State = Snap(10, 800, formulas: "{\"price\":\"=400*2\"}");
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(20, 800, formulas: "{\"qty\":\"=10+10\",\"price\":\"=400*2\"}"), server.State));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void ConflictingLastActionCannotOverwriteColleagueAndOlderIndependentActionRemains()
    {
        var before = Snap(10, 500);
        var first = Snap(20, 500);
        var second = Snap(20, 600);
        var server = new Server(second);
        var manager = server.Manager();
        manager.RecordChange(1, before, first);
        manager.RecordChange(1, first, second);
        server.State = Snap(20, 700);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Moved, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(20, 700), server.State));
        Assert.True(manager.CanUndo(1));
        Assert.False(manager.CanRedo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(10, 700), server.State));
    }

    [Fact]
    public void NewLocalReceiptAfterColleagueWriteKeepsOlderIndependentAction()
    {
        var server = new Server(Snap(20, 700, "mine"));
        var manager = server.Manager();
        manager.RecordChange(1, Snap(10, 500), Snap(20, 500));
        manager.RecordChange(1, Snap(20, 700), server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(10, 700), server.State));
    }

    [Fact]
    public void ChangedFormulaOrRowIdentityRejectsEvenWhenNumberMatches()
    {
        var expected = Snap(20, 500, formulas: "{\"qty\":\"=10+10\"}");
        var target = Snap(10, 500);
        var patch = UndoCellPatch.TryCreate(expected, target)!;
        Assert.Null(patch.Project(Snap(20, 500, formulas: "{\"qty\":\"=4*5\"}"), expected));
        Assert.Null(patch.Project(Snap(20, 500, formulas: "{\"qty\":\"=10+10\"}", system: 12), expected));
    }

    [Fact]
    public void PreparingLegacyCheckpointDoesNotRecordColleagueWrite()
    {
        var before = Snap(10, 500);
        var own = Snap(20, 500);
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Snap(20, 700);
        manager.PrepareLocalCheckpoint(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(10, 700), server.State));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
    }

    private static UndoSnapshot Financial(double? transport, double? pnr, double price = 500,
        string mode = "sum")
    {
        var snap = Snap(10, price);
        var row = snap.Rows("contract").Single();
        row["transport_cost"] = transport;
        row["pnr_cost"] = pnr;
        row["smr_mode"] = mode;
        return snap;
    }

    [Fact]
    public void OwnExpenseUndoAndRedoPreserveOtherExpenseAndPositionPrice()
    {
        var before = Financial(null, 10);
        var own = Financial(200, 10);
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Financial(200, 99, 700);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Financial(null, 99, 700), server.State));
        server.State = Financial(null, 111, 800);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.True(UndoCellPatch.Equivalent(Financial(200, 111, 800), server.State));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void OwnCellUndoPreservesColleagueExpense()
    {
        var before = Financial(10, 20, 500);
        var own = Financial(10, 20, 600);
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Financial(99, 20, 600);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Financial(99, 20, 500), server.State));
    }

    [Fact]
    public void SameExpenseConflictOrChangedSmrModeRejectsLocalPatch()
    {
        var expected = Financial(200, 10);
        var target = Financial(null, 10);
        var patch = UndoCellPatch.TryCreate(expected, target)!;
        Assert.Single(patch.TotalsEdits);
        Assert.Null(patch.Project(Financial(300, 10), expected));
        Assert.Null(patch.Project(Financial(200, 10, mode: "percent"), expected));
        Assert.Null(UndoCellPatch.TryCreate(expected, Financial(200, 10, mode: "percent")));
    }

    private static UndoSnapshot Cost(double? workCost, double? workSell,
        string color, string memo, double price = 500, string formulas = "{}")
    {
        var snap = Snap(10, price, formulas: formulas);
        var row = snap.Rows("positions").Single();
        row["work_cost"] = workCost;
        row["work_sell"] = workSell;
        row["cost_color"] = color;
        row["cost_note"] = memo;
        return snap;
    }

    [Fact]
    public void OwnCostPriceAndFormattingUndoPreserveForeignCellsAndFormulas()
    {
        var before = Cost(null, 10, "", "");
        var own = Cost(20, 10, "#112233", "mine");
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Cost(20, 30, "#112233", "mine", 700, "{\"price\":\"=350*2\"}");
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Cost(null, 30, "", "", 700, "{\"price\":\"=350*2\"}"), server.State));
        server.State = Cost(null, 40, "", "", 800, "{\"price\":\"=400*2\"}");
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.True(UndoCellPatch.Equivalent(Cost(20, 40, "#112233", "mine", 800, "{\"price\":\"=400*2\"}"), server.State));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void SameCostColorConflictRejectsWholeLocalBatch()
    {
        var expected = Cost(20, 10, "#112233", "mine");
        var target = Cost(null, 10, "", "");
        var patch = UndoCellPatch.TryCreate(expected, target)!;
        Assert.Equal(3, patch.Edits.Count);
        Assert.Null(patch.Project(Cost(20, 10, "#445566", "mine"), expected));
        Assert.Null(UndoCellPatch.TryCreate(
            Cost(20, 10, "", "", formulas: "{\"work_cost\":\"=20\"}"),
            Cost(10, 10, "", "", formulas: "{\"work_cost\":\"=20\"}")));
    }

    private static UndoSnapshot Procurement(long supplier, double? cost, string note,
        string order = "", double price = 500, bool exists = true)
    {
        var snap = Snap(10, price);
        var tables = snap.TableNames.ToDictionary(t => t, t => snap.Rows(t).ToList());
        tables["procurement"] = exists ? [new() {
            ["id"] = 101L, ["position_id"] = 2L, ["supplier_id"] = supplier,
            ["cost_price"] = cost, ["source"] = "buy", ["stage"] = "plan",
            ["note"] = note, ["order_ref"] = order, ["invoice_ref"] = "",
            ["paid_date"] = null, ["due_date"] = null, ["direct_to_site"] = false }] : [];
        return new UndoSnapshot(1, tables);
    }

    [Fact]
    public void OwnProcurementSupplierAndCostPreserveForeignNoteOrderAndPrice()
    {
        var before = Procurement(1, null, "");
        var own = Procurement(2, 20, "");
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Procurement(2, 20, "colleague", "A-10", 700);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Procurement(1, null, "colleague", "A-10", 700), server.State));
        server.State = Procurement(1, null, "new note", "A-11", 800);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.True(UndoCellPatch.Equivalent(Procurement(2, 20, "new note", "A-11", 800), server.State));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void ProcurementDependencyConflictAndRowLifecycleStayProtected()
    {
        var expected = Procurement(2, 20, "");
        var target = Procurement(1, 20, "");
        var patch = UndoCellPatch.TryCreate(expected, target)!;
        Assert.Single(patch.ProcurementEdits);
        Assert.Null(patch.Project(Procurement(2, 99, ""), expected));
        Assert.Null(patch.Project(Procurement(2, 20, "", exists: false), expected));
        Assert.Null(UndoCellPatch.TryCreate(expected, Procurement(1, 20, "", exists: false)));
        var direct = Procurement(2, 20, "");
        direct.Rows("procurement").Single()["direct_to_site"] = true;
        Assert.Null(UndoCellPatch.TryCreate(expected, direct));
    }

    private static UndoSnapshot Ordered(int firstOrder, int secondOrder, double price,
        int firstSystemOrder = 0, int secondSystemOrder = 1, long secondSystem = 11)
    {
        var snap = Snap(10, price);
        var tables = snap.TableNames.ToDictionary(t => t, t => snap.Rows(t).ToList());
        tables["systems"] = [
            new() { ["id"] = 11L, ["contract_id"] = 1L, ["parent_id"] = null, ["order"] = firstSystemOrder },
            new() { ["id"] = 12L, ["contract_id"] = 1L, ["parent_id"] = null, ["order"] = secondSystemOrder }];
        var first = tables["positions"][0];
        first["parent_id"] = null;
        first["order"] = firstOrder;
        tables["positions"].Add(new(first) { ["id"] = 3L, ["system_id"] = secondSystem, ["order"] = secondOrder });
        return new UndoSnapshot(1, tables);
    }

    [Fact]
    public void OwnPositionAndSectionOrderUndoPreservesColleaguePrice()
    {
        var before = Ordered(0, 1, 500);
        var own = Ordered(1, 0, 500, 1, 0);
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Ordered(1, 0, 700, 1, 0);
        manager.ReconcileSnapshot(1, server.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Ordered(0, 1, 700), server.State));
        server.State = Ordered(0, 1, 800);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.True(UndoCellPatch.Equivalent(Ordered(1, 0, 800, 1, 0), server.State));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void OrderUndoRejectsChangedTopologyAndMixedFinancialReceipt()
    {
        var expected = Ordered(1, 0, 500);
        var target = Ordered(0, 1, 500);
        var patch = UndoCellPatch.TryCreate(expected, target)!;
        Assert.Equal(2, patch.OrderEdits.Count);
        Assert.Null(patch.Project(Ordered(0, 1, 500), expected));
        Assert.Null(patch.Project(Ordered(1, 0, 500, secondSystem: 12), expected));
        Assert.Null(UndoCellPatch.TryCreate(expected, Ordered(0, 1, 700)));
        Assert.Null(UndoCellPatch.TryCreate(expected, Ordered(0, 1, 500, secondSystem: 12)));
    }

    private static UndoSnapshot LargeCellReceipt(double price, string otherFormulas = "{}")
    {
        var snap = Snap(10, 500);
        var tables = snap.TableNames.ToDictionary(t => t, t => snap.Rows(t).ToList());
        var prototype = tables["positions"][0];
        tables["positions"] = Enumerable.Range(0, 2501).Select(i =>
            new Dictionary<string, object?>(prototype)
            {
                ["id"] = 2L + i,
                ["price"] = i == 2499 ? price : 500d,
                ["formulas"] = i == 2500 ? otherFormulas : "{\"qty\":\"=5+5\"}"
            }).ToList();
        return new UndoSnapshot(1, tables);
    }

    [Fact]
    public void LargeCellReceiptKeepsExactLocalDeltaInBothDirections()
    {
        var before = LargeCellReceipt(500, "{\"opaque\":{\"x\":1,\"y\":2}}");
        var after = LargeCellReceipt(600, "{\"opaque\":{\"y\":2,\"x\":1}}");
        foreach (var (expected, target) in new[] { (before, after), (after, before) })
        {
            var patch = UndoCellPatch.TryCreate(expected, target);
            Assert.NotNull(patch);
            var edit = Assert.Single(patch!.Edits);
            Assert.Equal(2501L, edit.Id);
            Assert.Equal("price", edit.Field);
            Assert.True(UndoCellPatch.Equivalent(target, patch.Project(expected, expected)!));
        }
    }

    [Theory]
    [InlineData("{\"opaque\":null}", "{}")]
    [InlineData("{}", "{\"opaque\":null}")]
    [InlineData("{\"opaque\":1}", "{\"opaque\":2}")]
    [InlineData("[]", "[]")]
    [InlineData("{\"qty\":123}", "{\"qty\":123}")]
    public void LargeReceiptStillRejectsUnknownOrMalformedOffTargetFormulas(string first, string second)
    {
        Assert.Null(UndoCellPatch.TryCreate(LargeCellReceipt(500, first), LargeCellReceipt(600, second)));
    }

    [Fact]
    public void MissingNonEditableColumnStillRejectsLocalPatchInBothDirections()
    {
        var before = Snap(10, 500);
        var after = Snap(10, 600);
        after.Rows("positions")[0]["unknown"] = null;
        Assert.Null(UndoCellPatch.TryCreate(before, after));
        Assert.Null(UndoCellPatch.TryCreate(after, before));
    }

    [Fact]
    public void StructuralChangeIsNotAnIndependentCellPatch()
    {
        Assert.Null(UndoCellPatch.TryCreate(Snap(10, 500), Snap(20, 500, system: 12)));
        var server = new Server(Snap(20, 500, system: 12));
        var manager = server.Manager();
        manager.RecordChange(1, Snap(10, 500), server.State);
        server.State = Snap(20, 700, system: 12);
        manager.ReconcileSnapshot(1, server.State);
        Assert.False(manager.CanUndo(1));
        Assert.Equal(0, server.StrictCalls);
    }

    [Fact]
    public void OrderUndoCannotDetachOrderFromLaterStageButKeepsForeignNote()
    {
        var before = Procurement(1, 20, "", order: "A-10");
        var after = Procurement(1, 20, "", order: "A-20");
        var patch = UndoCellPatch.TryCreate(after, before)!;
        var changedStage = Procurement(1, 20, "", order: "A-20");
        changedStage.Rows("procurement")[0]["stage"] = "paid";
        Assert.Null(patch.Project(changedStage, after));
        Assert.True(UndoCellPatch.Equivalent(Procurement(1, 20, "foreign", order: "A-10"),
            patch.Project(Procurement(1, 20, "foreign", order: "A-20"), after)!));
    }

    [Theory]
    [InlineData("order_ref")]
    [InlineData("invoice_ref")]
    [InlineData("paid_date")]
    [InlineData("due_date")]
    public void StageReplayRejectsLaterLinkedProcurementChangesInBothDirections(string field)
    {
        var before = Procurement(1, 20, "");
        var after = Procurement(1, 20, "");
        after.Rows("procurement")[0]["stage"] = "ordered";
        foreach (var (expected, target, stage) in new[] {
            (after, before, "ordered"), (before, after, "plan") })
        {
            var patch = UndoCellPatch.TryCreate(expected, target)!;
            var live = Procurement(1, 20, "foreign");
            var row = live.Rows("procurement")[0];
            row["stage"] = stage;
            var independent = patch.Project(live, expected);
            Assert.NotNull(independent);
            Assert.Equal("foreign", independent!.Rows("procurement")[0]["note"]);
            row[field] = field is "due_date" or "paid_date"
                ? (object)new DateTime(2026, 12, 15) : "foreign-ref";
            Assert.Null(patch.Project(live, expected));
        }
    }

    [Fact]
    public void OrderReplayRejectsLaterDeliveryDateInBothDirections()
    {
        var before = Procurement(1, 20, "", order: "A-10");
        var after = Procurement(1, 20, "", order: "A-20");
        foreach (var (expected, target, order) in new[] {
            (after, before, "A-20"), (before, after, "A-10") })
        {
            var patch = UndoCellPatch.TryCreate(expected, target)!;
            var live = Procurement(1, 20, "foreign", order: order);
            Assert.NotNull(patch.Project(live, expected));
            live.Rows("procurement")[0]["due_date"] = new DateTime(2026, 12, 15);
            Assert.Null(patch.Project(live, expected));
        }
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyReadbackKeepsOnlyConfirmedLocalDelta(bool published)
    {
        var before = Snap(10, 500);
        var own = Snap(20, 500);
        var server = new Server(own);
        var manager = server.Manager();
        manager.RecordChange(1, before, own);
        server.State = Snap(20, 700);
        if (published) manager.CheckpointSnapshot(1, server.State);
        else manager.Checkpoint(1);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.True(UndoCellPatch.Equivalent(Snap(10, 700), server.State));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
        Assert.Equal(0, server.StrictCalls);
    }

}
