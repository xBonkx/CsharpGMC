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

        Assert.Contains("_materialsFeedVisit, _materialsData!);", begin);
        Assert.Contains("editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData) ||", commit);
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
    public void ProcurementMaterialNotesUseScalarOnlyFallbackAndExactReadback()
    {
        static string Read(string relative)
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName, relative));
        }

        var original = Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("MaterialNotePositionEligibility = MaterialNoteComponentEligibility", original);
        Assert.Contains(".Replace(NoProcurement, \"\", StringComparison.Ordinal)", original);
        Assert.Contains("includeColor ? MaterialNoteComponentEligibility", original);
        Assert.Contains("field == \"cost_note\" ? MaterialNotePositionEligibility : CostTextPositionEligibility", original);
        var cells = Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        var fallback = cells[cells.IndexOf("if (materialNoteAdmitted)", StringComparison.Ordinal)..];
        fallback = fallback[..fallback.IndexOf("return new(notes, numbers, additionalText);", StringComparison.Ordinal)];
        Assert.Contains("materialIds.Where(id => !additionalText.ContainsKey((id, \"cost_note\")))", fallback);
        Assert.Contains("field: \"cost_note\", allowIneligible: true", fallback);
        Assert.Contains("var materialBudget = budget.Fork();", fallback);
        Assert.Contains("note.ProtocolEpoch != expectedEpoch", fallback);
        Assert.DoesNotContain("numbers.Add", fallback);
        Assert.DoesNotContain("cost_color", fallback);
        Assert.Contains("p.NativeProcurementId is > 0 && !p.Work && !p.IsAreaSummary",
            Read("src/GmcSmeta.App/EstimateView.Materials.cs"));
        Assert.Contains("enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)",
            Read("src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs"));
        Assert.Contains("materialNoteReadbackIds: pending?.Adapter is SqlSchema32NoteCommand",
            Read("src/GmcSmeta.App/EstimateView.ScopedDiscount.cs"));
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
