using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>Логика стеков отмены/повтора — перенос smeta/undo.py. Подключения к БД нет.</summary>
public sealed class UndoManagerTests
{
    private static UndoSnapshot Snap(int id, string marker) =>
        new(id, new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["contract"] = new() { new() { ["id"] = (long)id, ["name"] = marker } },
        });

    /// <summary>Сервер-заглушка с семантикой SqlServerUndo.Apply: сравнение, запись, верификация.</summary>
    private sealed class FakeServer
    {
        public UndoSnapshot? State;
        public int ApplyCalls;
        public UndoApplyResult? Forced;

        public FakeServer(int id) => State = Snap(id, "v0");

        public void Commit(UndoManager manager, UndoSnapshot after)
        {
            var before = State!;
            State = after;
            manager.RecordChange(after.ContractId, before, after);
        }

        public UndoManager Manager()
        {
            var state = this;
            return new UndoManager(
                _ => state.State,
                (cid, target, expected, undo) =>
                {
                    state.ApplyCalls++;
                    if (state.Forced is not null) return state.Forced.Value;
                    if (expected is not null && state.State is not null && !state.State.Equals(expected))
                        return new UndoApplyResult(UndoApplyStatus.Moved, null, state.State);
                    state.State = target;
                    return new UndoApplyResult(UndoApplyStatus.Applied, state.State, null);
                });
        }
    }

    [Fact]
    public void SameSnapshot_Twice_NoUndoStep()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        undo.Checkpoint(1);
        Assert.False(undo.CanUndo(1));
        Assert.Equal(0, db.ApplyCalls);
    }

    [Fact]
    public void Change_IsRecorded_UndoRestoresSnapshot()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);                       // v0
        db.Commit(undo, Snap(1, "v1"));           // подтверждённая локальная правка
        Assert.True(undo.CanUndo(1));
        Assert.False(undo.CanRedo(1));

        Assert.Equal(UndoManager.ApplyStatus.Applied, undo.DoUndo(1));
        Assert.False(undo.CanUndo(1));
        Assert.True(undo.CanRedo(1));
        Assert.Equal("v0", db.State!.Rows("contract")[0]["name"]);
    }

    [Fact]
    public void Redo_AppliesAgain_ThenNewChangeClearsRedo()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        db.Commit(undo, Snap(1, "v1"));
        undo.DoUndo(1);

        Assert.Equal(UndoManager.ApplyStatus.Applied, undo.DoRedo(1));
        Assert.Equal("v1", db.State!.Rows("contract")[0]["name"]);
        Assert.False(undo.CanRedo(1));
        Assert.True(undo.CanUndo(1));

        db.Commit(undo, Snap(1, "v2"));
        Assert.False(undo.CanRedo(1));            // новая правка отменяет историю повтора
        Assert.True(undo.CanUndo(1));
    }

    [Fact]
    public void MovedByColleague_ForgetsStacksAndKeepsFreshState()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        db.Commit(undo, Snap(1, "v1"));
        db.Forced = new UndoApplyResult(UndoApplyStatus.Moved, null, Snap(1, "colleague"));

        Assert.Equal(UndoManager.ApplyStatus.Moved, undo.DoUndo(1));
        Assert.False(undo.CanUndo(1));
        Assert.False(undo.CanRedo(1));
        db.State = Snap(1, "colleague");          // сервер отвечает тем же состоянием
        undo.Checkpoint(1);                       // «вкладка актуальна» — нового шага нет
        Assert.False(undo.CanUndo(1));
    }

    [Fact]
    public void FailedRestore_ForgetsStacks()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        db.Commit(undo, Snap(1, "v1"));
        db.Forced = new UndoApplyResult(UndoApplyStatus.Failed, null, Snap(1, "v1"));

        Assert.Equal(UndoManager.ApplyStatus.Failed, undo.DoUndo(1));
        Assert.False(undo.CanUndo(1));
    }

    [Fact]
    public void EmptyStack_Nothing()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        Assert.Equal(UndoManager.ApplyStatus.Nothing, undo.DoUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, undo.DoRedo(1));
    }

    [Fact]
    public void Stack_IsCapped_At30Steps()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        for (var i = 1; i <= 35; i++)
        {
            db.Commit(undo, Snap(1, "v" + i));
        }
        for (var i = 0; i < UndoManager.MaxSteps; i++)
            Assert.Equal(UndoManager.ApplyStatus.Applied, undo.DoUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, undo.DoUndo(1)); // 5 старых шагов вытеснены
        Assert.Equal("v5", db.State!.Rows("contract")[0]["name"]);     // остался на 5-м состоянии
    }

    [Fact]
    public void Forget_ClearsEverything()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);
        db.Commit(undo, Snap(1, "v1"));
        undo.Forget(1);
        Assert.False(undo.CanUndo(1));
    }

    [Fact]
    public void RecordChange_BridgesOptimisticWrites()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        undo.Checkpoint(1);                       // v0 — текущее состояние вкладки
        var before = db.State!;                   // снимок, снятый в транзакции правки
        db.State = Snap(1, "v1");                 // наша правка прошла на сервере
        undo.RecordChange(1, before, db.State!);
        Assert.True(undo.CanUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, undo.DoUndo(1));
        Assert.Equal("v0", db.State!.Rows("contract")[0]["name"]);
    }

    [Fact]
    public void CheckpointSnapshot_UsesAlreadyLoadedData_WithoutReadingDatabase()
    {
        var calls = 0;
        var manager = new UndoManager(
            _ => { calls++; return Snap(1, "unexpected SQL call"); },
            (_, target, _, _) => new UndoApplyResult(UndoApplyStatus.Applied, target, null));
        manager.CheckpointSnapshot(1, Snap(1, "before"));
        manager.CheckpointSnapshot(1, Snap(1, "after"));
        Assert.False(manager.CanUndo(1));
        Assert.True(manager.HasCheckpoint(1));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void CheckpointSnapshot_RejectsWrongContractWithoutCorruptingHistory()
    {
        var manager = new UndoManager(
            _ => throw new Exception("UI should not fetch snapshots"),
            (_, target, _, _) => new UndoApplyResult(UndoApplyStatus.Applied, target, null));
        Assert.Throws<ArgumentException>(() => manager.CheckpointSnapshot(2, Snap(1, "wrong")));
        Assert.False(manager.CanUndo(2));
        manager.CheckpointSnapshot(2, null);
        Assert.False(manager.CanUndo(2));
    }

    [Fact]
    public void EnsureCheckpoint_ReadsDatabaseOnlyOnce()
    {
        var calls = 0;
        var manager = new UndoManager(
            id => { calls++; return Snap(id, "v0"); },
            (_, target, _, _) => new UndoApplyResult(UndoApplyStatus.Applied, target, null));
        Assert.False(manager.HasCheckpoint(1));
        Assert.True(manager.EnsureCheckpoint(1));
        Assert.True(manager.HasCheckpoint(1));
        Assert.False(manager.EnsureCheckpoint(1));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void EnsureCheckpoint_WithoutDocument_StaysEmpty()
    {
        var manager = new UndoManager(
            _ => null,
            (_, target, _, _) => new UndoApplyResult(UndoApplyStatus.Applied, target, null));
        Assert.False(manager.EnsureCheckpoint(1));
        Assert.False(manager.HasCheckpoint(1));
    }

    [Fact]
    public void LazyBaseline_RequiresConfirmedReceiptBeforeUndo()
    {
        var db = new FakeServer(1);
        var undo = db.Manager();
        Assert.True(undo.EnsureCheckpoint(1));      // снимок «до» первой правки
        db.Commit(undo, Snap(1, "v1"));
        undo.CheckpointSnapshot(1, db.State!);      // перезагрузка после правки
        Assert.True(undo.CanUndo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, undo.DoUndo(1));
        Assert.Equal("v0", db.State!.Rows("contract")[0]["name"]);
    }

    [Fact]
    public void SnapshotEquality_ByContent()
    {
        Assert.Equal(Snap(1, "x"), Snap(1, "x"));
        Assert.NotEqual(Snap(1, "x"), Snap(1, "y"));
        Assert.NotEqual(Snap(1, "x"), Snap(2, "x"));
    }
    [Fact]
    public void UnknownSqlCommitNeverReplaysUndoOrRedo()
    {
        var server = new FakeServer(1);
        var manager = server.Manager();
        manager.Checkpoint(1);
        server.Commit(manager, Snap(1, "new value"));
        server.Forced = new UndoApplyResult(UndoApplyStatus.Indeterminate, null, null);

        Assert.Equal(UndoManager.ApplyStatus.Indeterminate, manager.DoUndo(1));
        Assert.False(manager.CanUndo(1));
        Assert.False(manager.CanRedo(1));
        var calls = server.ApplyCalls;
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
        Assert.Equal(calls, server.ApplyCalls);
    }


    [Fact]
    public void UnrelatedRevisionKeepsMultipleUndoAndRedoSteps()
    {
        var db = new FakeServer(1);
        var manager = db.Manager();
        var zero = db.State!;
        var one = Snap(1, "v1");
        var two = Snap(1, "v2");
        manager.RecordChange(1, zero, one);
        Assert.True(manager.ReconcilePublishedDocument(1, new CellWriteBaseline(one, "foreign revision context")));
        manager.RecordChange(1, one, two);
        db.State = two;
        Assert.True(manager.ReconcilePublishedDocument(1, new CellWriteBaseline(two, "another revision context")));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(one, db.State);
        Assert.True(manager.ReconcilePublishedDocument(1, new CellWriteBaseline(one, "foreign revision after undo")));
        Assert.True(manager.CanUndo(1));
        Assert.True(manager.CanRedo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(zero, db.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1));
        Assert.Equal(two, db.State);
    }

    [Fact]
    public void ReadOnlyRefreshNeverRecordsColleagueChangeAsLocalUndo()
    {
        var db = new FakeServer(1);
        var manager = db.Manager();
        manager.RecordChange(1, db.State!, Snap(1, "local"));
        Assert.False(manager.ReconcilePublishedDocument(1, new CellWriteBaseline(Snap(1, "colleague"), "")));
        Assert.False(manager.CanUndo(1));
        Assert.False(manager.CanRedo(1));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
        Assert.Equal(0, db.ApplyCalls);
    }

    [Fact]
    public void ReceiptAfterLocalConflictOnlyRecordsOwnNewChange()
    {
        var db = new FakeServer(1);
        var manager = db.Manager();
        manager.RecordChange(1, db.State!, Snap(1, "first local"));
        var colleague = Snap(1, "colleague state");
        db.State = Snap(1, "second local on colleague state");
        manager.RecordChange(1, colleague, db.State);
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1));
        Assert.Equal(colleague, db.State);
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
    }

    [Fact]
    public void WrongDocumentReceiptCannotCorruptHistory()
    {
        var db = new FakeServer(1);
        var manager = db.Manager();
        manager.RecordChange(1, db.State!, Snap(1, "local"));
        Assert.Throws<ArgumentException>(() => manager.RecordChange(1, Snap(2, "foreign"), Snap(1, "bad")));
        Assert.True(manager.CanUndo(1));
        Assert.False(manager.ReconcilePublishedDocument(1, new CellWriteBaseline(Snap(2, "foreign"), "")));
        Assert.False(manager.CanUndo(1));
    }

    [Fact]
    public void UndoAndRedoReturnOnlyTheirOwnCommittedRevision()
    {
        var server = new FakeServer(1);
        var manager = server.Manager();
        manager.Checkpoint(1);
        server.Commit(manager, Snap(1, "v1"));
        server.Forced = new UndoApplyResult(UndoApplyStatus.Applied, Snap(1, "v0"), null)
            { Revision = "undo-commit" };
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(1, out var undoRevision));
        Assert.Equal("undo-commit", undoRevision);
        Assert.False(GmcSmeta.Core.Domain.EstimateUndoRevisionPolicy.IsForeignRevision(undoRevision, "undo-commit"));
        Assert.True(manager.CanRedo(1));
        server.Forced = new UndoApplyResult(UndoApplyStatus.Applied, Snap(1, "v1"), null)
            { Revision = "redo-commit" };
        Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoRedo(1, out var redoRevision));
        Assert.Equal("redo-commit", redoRevision);
        Assert.True(GmcSmeta.Core.Domain.EstimateUndoRevisionPolicy.IsForeignRevision(redoRevision, "foreign"));
    }

    [Fact]
    public async Task InFlightUndo_DoesNotBlockOtherDocumentsOrRepeatSameStep()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new UndoManager(id => Snap(id, "before"), (id, target, _, _) =>
        {
            if (id == 1)
            {
                entered.TrySetResult(true);
                if (!release.Task.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Test restore gate");
            }
            return new UndoApplyResult(UndoApplyStatus.Applied, target, null) { Revision = "own" };
        });
        manager.RecordChange(1, Snap(1, "before"), Snap(1, "after"));
        var first = Task.Run(() => manager.DoUndo(1));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var other = Task.Run(() =>
            {
                Assert.False(manager.CanUndo(1));
                Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
                Assert.True(manager.PrepareLocalCheckpoint(2, Snap(2, "before")));
                manager.RecordChange(2, Snap(2, "before"), Snap(2, "after"));
                Assert.Equal(UndoManager.ApplyStatus.Applied, manager.DoUndo(2));
                Assert.True(manager.CanRedo(2));
            });
            await other.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(true); }
        Assert.Equal(UndoManager.ApplyStatus.Applied, await first);
        Assert.True(manager.CanRedo(1));
        Assert.True(manager.CanRedo(2));
    }

    [Fact]
    public async Task InFlightUndo_CannotResurrectForgottenHistory()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new UndoManager(id => Snap(id, "before"), (_, target, _, _) =>
        {
            entered.TrySetResult(true);
            if (!release.Task.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test restore gate");
            return new UndoApplyResult(UndoApplyStatus.Applied, target, null) { Revision = "own" };
        });
        manager.RecordChange(1, Snap(1, "before"), Snap(1, "after"));
        var first = Task.Run(() =>
        {
            var status = manager.DoUndo(1, out var revision);
            return (status, revision);
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Run(() => manager.Forget(1)).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(true); }
        var result = await first;
        Assert.Equal(UndoManager.ApplyStatus.Applied, result.status);
        Assert.Equal("own", result.revision);
        Assert.False(manager.CanUndo(1));
        Assert.False(manager.CanRedo(1));
        Assert.False(manager.HasCheckpoint(1));
    }

    [Fact]
    public void ThrowingWriter_ClearsOnlyAffectedHistoryAndReleasesRestoreGate()
    {
        var manager = new UndoManager(id => Snap(id, "before"),
            (_, _, _, _) => throw new InvalidOperationException("unknown result"));
        manager.RecordChange(1, Snap(1, "before"), Snap(1, "after"));
        manager.RecordChange(2, Snap(2, "before"), Snap(2, "after"));
        Assert.Throws<InvalidOperationException>(() => manager.DoUndo(1));
        Assert.False(manager.CanUndo(1));
        Assert.True(manager.CanUndo(2));
        Assert.True(manager.PrepareLocalCheckpoint(1, Snap(1, "fresh")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnprovenReadbackNeverCreatesUndoEvenAfterLocalCheckpoint(bool published)
    {
        var db = new FakeServer(1);
        var manager = db.Manager();
        Assert.True(manager.EnsureCheckpoint(1));
        db.Commit(manager, Snap(1, "own"));
        db.State = Snap(1, "colleague");
        if (published) manager.CheckpointSnapshot(1, db.State);
        else manager.Checkpoint(1);
        Assert.True(manager.HasCheckpoint(1));
        Assert.False(manager.CanUndo(1));
        Assert.False(manager.CanRedo(1));
        Assert.Equal(UndoManager.ApplyStatus.Nothing, manager.DoUndo(1));
        Assert.Equal(0, db.ApplyCalls);
    }

}
