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
}
