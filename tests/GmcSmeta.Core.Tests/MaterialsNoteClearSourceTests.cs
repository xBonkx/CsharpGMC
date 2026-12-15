namespace GmcSmeta.Core.Tests;

public sealed class MaterialsNoteClearSourceTests
{
    [Fact]
    public void InlineNoteEditRequiresSameVisitAndSnapshotBeforeEvenTreatingTheEditAsNoOp()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var begin = source.Split("private void MaterialsGrid_BeginningEdit", StringSplitOptions.None)[1]
            .Split("if (!MaterialsCellReady", StringSplitOptions.None)[0];
        var commit = source.Split("private bool TrySubmitScopedMaterialsCell", StringSplitOptions.None)[1]
            .Split("if (input == editor.Input", StringSplitOptions.None)[0];

        Assert.Contains("field == \"cost_note\" ? new ScopedMaterialsNoteOwner(_materialsFeedVisit, _materialsData!) : null", begin);
        Assert.Contains("editor.Field == \"cost_note\" &&", commit);
        Assert.Contains("noteOwner.Visit != _materialsFeedVisit", commit);
        Assert.Contains("!ReferenceEquals(noteOwner.Snapshot, _materialsData)", commit);
        Assert.Contains("editor.Cursor != _scopedMaterialsCursor", commit);
    }

    [Fact]
    public void NoteClearRequiresSameVisitCursorAndDisplayedRowsAfterConfirmation()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.Materials.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var start = source.IndexOf("private async Task ClearMaterialsAsync", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var dialog = source.IndexOf("MessageBox.Show", start, StringComparison.Ordinal);
        var submit = source.IndexOf("await SubmitScopedMaterialsSelectionAsync", dialog, StringComparison.Ordinal);
        Assert.True(dialog > start && submit > dialog);
        var capture = source[start..dialog];
        var guard = source[dialog..submit];
        Assert.Contains("var noteClear = field == \"cost_note\";", capture);
        Assert.Contains("var noteVisit = _materialsFeedVisit;", capture);
        Assert.Contains("var noteCursor = _scopedMaterialsCursor;", capture);
        Assert.Contains("var noteNonce = _scopedReadNonce;", capture);
        Assert.Contains("noteClear && (noteVisit != _materialsFeedVisit", guard);
        Assert.Contains("!ReferenceEquals(noteCursor, _scopedMaterialsCursor)", guard);
        Assert.Contains("noteNonce != _scopedReadNonce", guard);
        Assert.Contains("supplierContextCurrent is not null || noteClear", guard);
        Assert.Contains("!current.SequenceEqual(selection, ReferenceEqualityComparer.Instance)", guard);
    }
    [Fact]
    public void ParentMaterialNotesUseSameScopedEligibilityFromDisplayThroughReceipt()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var materials = Read("src/GmcSmeta.App/EstimateView.Materials.cs");
        var cells = Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        var original = Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        var receipt = Read("src/GmcSmeta.Core/Db/SqlNoteWriteSql.cs");

        Assert.Contains("Concat(materialParentIds)", materials);
        Assert.Contains("Concat(materialParentIds)", cells);
        Assert.Contains("if (pair.Color is { } componentColor", cells);
        Assert.Contains("SqlNoteWriteBaseline? color = null;", original);
        Assert.Contains("if (note.ParentId is not null)", original);
        Assert.Contains("field == \"cost_note\" ? MaterialNotePositionEligibility", original);
        Assert.Contains("MaterialNotePositionEligibility +", original);
        Assert.Contains("ch.system_id<>p.system_id OR ch.stage_src IS NOT NULL", original);
        Assert.Contains("field == \"cost_note\" ? SqlPlainPositionRead.MaterialNoteReceiptEligibility", receipt);
    }
}
