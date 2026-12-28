using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedTagNoteEditTests
{
    private static readonly SqlServerWorkspaceNavigation.TagEntry Original =
        new(73, "tag", " T ", """ { "supplier_custom": { "x": 1 }, "round_rows": true } """, "Было", 4, 2);

    private static SqlWriteExecutionResult Confirm(SqlTagUpdateCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied, new(command.Intent,
            command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));

    [Fact]
    public void NoteOnlyKeepsNativeNameUnknownRulesAndReferenceIdentity()
    {
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 123);
        var command = SqlTagUpdateCommand.CreateNote(Guid.NewGuid().ToString("N"), cursor, Original,
            "Стало", Guid.NewGuid(), Guid.NewGuid());
        Assert.True(command.IsNoteOnly);
        var changed = Assert.Single(command.Intent.Changes, c => !c.Expected.Equals(c.Desired));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Tag, 73, "note"), changed.Target);
        Assert.Equal("Было", changed.Expected.Value);
        Assert.Equal("Стало", changed.Desired.Value);
        Assert.All(command.Intent.Changes.Where(c => c.Target.Field != "note"), c => Assert.Equal(c.Expected, c.Desired));
        Assert.Equal(Original.Rules, command.Intent.Changes.Single(c => c.Target.Field == "rules").Desired.Value);
        Assert.Equal(Original.Name, command.Intent.Changes.Single(c => c.Target.Field == "name").Desired.Value);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "key" && e.Expected.Value as string == "tag");
    }

    [Fact]
    public void UndoRestoresOnlyOwnNoteOnExactCommittedNativePostimage()
    {
        var owner = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 123);
        var command = SqlTagUpdateCommand.CreateNote(Guid.NewGuid().ToString("N"), cursor, Original,
            "Стало", Guid.NewGuid(), owner);
        var result = Confirm(command);
        var next = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 3, 1, 123);
        var after = Original with { Note = "Стало", Documents = 5 };
        var shown = new SqlTagUpdateCommand.Snapshot(next, [after]);
        var inverse = command.CreateNoteInverse(owner, result, shown, Guid.NewGuid());
        var changed = Assert.Single(inverse.Intent.Changes, c => !c.Expected.Equals(c.Desired));
        Assert.Equal("note", changed.Target.Field);
        Assert.Equal("Стало", changed.Expected.Value);
        Assert.Equal("Было", changed.Desired.Value);
        Assert.Throws<InvalidOperationException>(() => command.CreateNoteInverse(Guid.NewGuid(), result, shown, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => command.CreateNoteInverse(owner, result, shown, command.Intent.OperationId));
        Assert.Throws<SqlWriteDependencyException>(() => command.CreateNoteInverse(owner, result,
            new(next, [after with { Rules = "{}" }]), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => command.CreateNoteInverse(owner, result,
            new(next, [after with { Note = "Кто-то ещё изменил" }]), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => command.CreateNoteInverse(owner, result,
            new(new(Guid.NewGuid(), 3, 1, 123), [after]), Guid.NewGuid()));
    }

    [Fact]
    public void RedoIsTheInverseOfTheOwnConfirmedUndoAndRejectsChangedTagOrForeignReceipt()
    {
        var owner = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 123);
        var forward = SqlTagUpdateCommand.CreateNote(Guid.NewGuid().ToString("N"), cursor, Original,
            "edited", Guid.NewGuid(), owner);
        var next = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 3, 1, 123);
        var changed = Original with { Note = "edited", Documents = 5 };
        var undo = forward.CreateNoteInverse(owner, Confirm(forward), new(next, [changed]), Guid.NewGuid());
        var restored = Original with { Documents = 6 };
        var later = new SqlWriteFeedCursor(cursor.ProtocolEpoch, 4, 1, 123);
        var snapshot = new SqlTagUpdateCommand.Snapshot(later, [restored]);
        var receipt = Confirm(undo);
        var redo = undo.CreateNoteInverse(owner, receipt, snapshot, Guid.NewGuid());
        Assert.NotEqual(forward.Intent.OperationId, redo.Intent.OperationId);
        Assert.NotEqual(undo.Intent.OperationId, redo.Intent.OperationId);
        Assert.Equal(owner, redo.Intent.ClientSessionId);
        var field = Assert.Single(redo.Intent.Changes, c => !c.Expected.Equals(c.Desired));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Tag, Original.Id, "note"), field.Target);
        Assert.Equal(Original.Note, field.Expected.Value);
        Assert.Equal("edited", field.Desired.Value);
        Assert.All(redo.Intent.Changes.Where(c => c.Target.Field != "note"), c => Assert.Equal(c.Expected,c.Desired));
        Assert.Throws<InvalidOperationException>(() => undo.CreateNoteInverse(Guid.NewGuid(), receipt, snapshot, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => undo.CreateNoteInverse(owner, Confirm(forward), snapshot, Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => undo.CreateNoteInverse(owner, receipt,
            new(later, [restored with { Note = "other" }]), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => undo.CreateNoteInverse(owner, receipt,
            new(later, [restored with { Name = "other" }]), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => undo.CreateNoteInverse(owner, receipt,
            new(later, [restored with { Rules = "{}" }]), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => undo.CreateNoteInverse(owner, receipt,
            new(later, []), Guid.NewGuid()));
    }

    [Fact]
    public void WindowAndSharedWriterKeepSignedRulesGuardAndJournaledUndo()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        string Read(string path) => File.ReadAllText(Path.Combine(root!.FullName, "src", path));
        var window = Read("GmcSmeta.App/WorkspaceReferenceWindows.cs");
        Assert.Contains("_name.Text == old.Name && KeepsVisibleTagRules(old.Rules)", window);
        Assert.Contains("SqlTagUpdateCommand.CreateNote(nonce, basis.Cursor, old, entry.Note", window);
        Assert.Contains("own.Command.CreateNoteInverse(_tagSession, own.Result, basis, Guid.NewGuid())", window);
        Assert.Contains("SaveScopedTagAsync(command, basis.Cursor, basis, undoNote: undo)", window);
        Assert.Contains("ChangeScopedNoteHistoryAsync(undo: false)", window);
        Assert.Contains("_tagNoteRedo = pending.UndoNote ? own : null;", window);
        Assert.Contains("_tagNoteUndo = pending.UndoNote ? null : own;", window);
        Assert.Contains("if (!IsCurrentTagHistory(_tagNoteRedo, scoped)) _tagNoteRedo = null;", window);
        Assert.Contains("readback.SelectedId is long tagId ? new ConfirmedTagNote(pending.Command, result, tagId) : null", window);
        var shared = Read("GmcSmeta.Core/Db/SqlServerWorkspaceReferenceWrites.cs");
        Assert.Contains("RequireUnchangedSignedTagRules(conn, tx, before, desired);", shared);
        Assert.Contains("if (!ChangesTagRuleSemantics(before.Rules, desired.Rules)) return;", shared);
        Assert.Contains("if (string.Equals(before, desired, StringComparison.Ordinal)) return false;", shared);
        Assert.Contains("WHERE c.form=@key AND (c.locked=1 OR EXISTS(", shared);
        Assert.Contains("WHERE a.contract_id=c.id AND (a.signed IS NULL OR a.signed<>0)", shared);
        var code = Read("GmcSmeta.Core/Db/SqlTagUpdateCommand.cs");
        Assert.Contains("current != original", code);
        var journal = code.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, updatedReceipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0 && code.IndexOf("ReadTagForWrite(conn,tx,original.Id)", journal, StringComparison.Ordinal) > journal);
    }
}
