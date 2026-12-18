using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialGroupNoteHistoryTests
{
    [Fact]
    public void HistoryUsesConfirmedTargetsAndTheExistingAdmissionGuardNotVisibleRows()
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, app, "EstimateView.ScopedDiscount.cs"));
        var route = source[source.IndexOf("private async Task ScopedUndoRedoAsync", StringComparison.Ordinal)..];
        Assert.Contains("IsMaterialNote: true", route[..route.IndexOf("if (await TryRunScopedRootHistoryAsync", StringComparison.Ordinal)]);
        var notes = File.ReadAllText(Path.Combine(root.FullName, app, "EstimateView.Materials.Undo.cs"));
        var history = notes[notes.IndexOf("private async Task RunMaterialGroupNoteHistoryAsync", StringComparison.Ordinal)..];
        Assert.Contains("ReferenceEquals(steps[^1].Command, previous.Command)", history);
        Assert.Contains("ReferenceEquals(steps[^1].Result, previous.Result)", history);
        Assert.Contains("visit == Visit()", history);
        Assert.Contains("!HasNestedCacheActivity", history);
        Assert.Contains("note.CreateInverse(_scopedSession, previous.Result, Guid.NewGuid())", history);
        Assert.Contains("recoveryPositions: changes.Select(c => c.Target.Id)", history);
        Assert.Contains("DescribeMaterialGroupNotes(changes, inverse.Intent.OperationId)", history);
        Assert.True(history.IndexOf("length += Width(ch)", StringComparison.Ordinal) <
                    history.IndexOf("new System.Text.StringBuilder(length)", StringComparison.Ordinal));
        Assert.Contains("SqlWriteBinaryCodec.MaxTextLength) return Omitted()", history);
        Assert.Contains("ownerBeforeAdmission: Current", history);
        Assert.DoesNotContain("SelectedItems", history);
        Assert.DoesNotContain("BeginContract", history);
        var dispatch = route[route.IndexOf("private async Task<ScopedDispatchOutcome>", StringComparison.Ordinal)..];
        Assert.True(dispatch.IndexOf("ownerBeforeAdmission?.Invoke()", StringComparison.Ordinal) <
                    dispatch.IndexOf("_scopedOrder.Reserve()", StringComparison.Ordinal));
    }

    [Fact]
    public void FilteredGroupInverseRetainsHiddenNativePredecessorsWithoutTakingAnotherRowsNote()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var hiddenOriginal = "  Вторая строка\t\r\n";
        SqlNoteWriteBaseline Position(long id, string? text)
        {
            var row = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string name, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{name}>k__BackingField", System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance)!.SetValue(row, value);
            Set(nameof(row.ProtocolEpoch), epoch);
            Set(nameof(row.Schema32Fixture), true);
            Set(nameof(row.ContractId), 2L);
            Set(nameof(row.ObjectId), 14L);
            Set(nameof(row.SystemId), 20L + id);
            Set(nameof(row.PositionId), id);
            Set(nameof(row.Field), "cost_note");
            Set(nameof(row.Name), SqlWriteValue.From("Клапан"));
            Set(nameof(row.Unit), SqlWriteValue.From("шт"));
            Set(nameof(row.Form), SqlWriteValue.From(""));
            Set(nameof(row.CatalogId), SqlWriteValue.From(null));
            Set(nameof(row.OriginalNote), SqlWriteValue.From(text));
            return row;
        }
        var rows = new[] {Position(8, hiddenOriginal), Position(3, null), Position(9, "новая"), Position(5, "")};
        var selector = SqlCostGroupOriginal.FromOwnedMaterialNotes(rows, [("Клапан", "шт")]);
        var original = SqlSchema32NoteCommand.CreateGroup(Guid.NewGuid().ToString("N"), rows, Guid.NewGuid(), session,
            rows.ToDictionary(r => r.PositionId, _ => "новая"), group, selector);
        SqlWriteExecutionResult Confirm(SqlSchema32NoteCommand command) => new(SqlWriteExecutionState.ConfirmedApplied,
            new(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = original.CreateInverse(session, Confirm(original), Guid.NewGuid());
        Assert.Equal(new long[] {3,5,8,9}, undo.Intent.Changes.Select(c => c.Target.Id));
        Assert.Equal(new string?[] { null, "", hiddenOriginal, "новая" }, undo.Intent.Changes.Select(c => (string?)c.Desired.Value));
        Assert.Equal(group, undo.Intent.AtomicGroupId);
        Assert.Contains(selector.Evidence, undo.Intent.Expectations);
        Assert.Equal(original.Intent.Changes, undo.CreateInverse(session, Confirm(undo), Guid.NewGuid()).Intent.Changes);
        Assert.Throws<InvalidOperationException>(() => original.CreateInverse(Guid.NewGuid(), Confirm(original), Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => original.CreateInverse(session, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }
}
