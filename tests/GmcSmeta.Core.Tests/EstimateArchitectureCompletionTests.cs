using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateArchitectureCompletionTests
{
    [Theory]
    [InlineData("=5", false, "=(5)")]
    [InlineData("=[1]*2", false, "=(3)*2")]
    [InlineData("=0", true, "=0")]
    [InlineData("=1-1", true, null)]
    [InlineData("=[2]", false, null)]
    public void FormulaResolutionRetainsStorageAndStageRules(string text, bool stage, string? expected)
    {
        var result = EstimateCellFormula.ResolveCommit(text, new Dictionary<int, decimal> { [1] = 3m },
            "r", "r", false, 0, stage);
        Assert.Equal(expected, result.Input);
    }

    [Theory]
    [InlineData("r", "s", false, 0)]
    [InlineData("r", "r", true, 0)]
    [InlineData("r", "r", false, 1)]
    [InlineData("", "", false, 0)]
    public void FormulaCannotCommitOnUnconfirmedSnapshot(string captured, string current, bool conflict, int pending) =>
        Assert.Null(EstimateCellFormula.ResolveCommit("=5", new Dictionary<int, decimal>(),
            captured, current, conflict, pending, false).Input);

    [Fact]
    public void RejectedOwnedFormulaKeepsTheReferenceExpressionForRetry()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string file) => File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", file));

        var formulas = Read("EstimateView.Formulas.cs");
        Assert.Contains("if (scoped) scopedInput = resolved.Input;", formulas);
        Assert.Contains("else editor.Text = resolved.Input;", formulas);
        Assert.Contains("var references = EstimateCellFormula.References(editor.Text);", formulas);
        Assert.Contains("!_formulaPicks.TryGetValue(index, out var pick)", formulas);
        Assert.DoesNotContain("_formulaPicks.Values.Any", formulas);

        var cells = Read("EstimateView.Cells.cs");
        var input = cells.IndexOf("var input = scopedFormulaInput ?? editor.Text;", StringComparison.Ordinal);
        var submit = cells.IndexOf("financialEditorCurrent:() => TextCommitCurrent() && FormulaCommitCurrent()", StringComparison.Ordinal);
        var sync = cells.IndexOf("if (!e.Cancel && scopedFormulaInput is not null)", StringComparison.Ordinal);
        Assert.True(input >= 0 && submit > input && sync > submit);
        Assert.Contains("if (FormulaCommitCurrent())", cells[sync..]);
        Assert.Contains("editor.SetCurrentValue(TextBox.TextProperty, scopedFormulaInput);", cells[sync..]);
    }

    [Fact]
    public void OwnedFormulaClearUsesPinnedEditorAndNoopBeforeDispatch()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
        var formulas = Read("EstimateView.Formulas.cs");
        var cells = Read("EstimateView.Cells.cs");
        Assert.Contains("TryGetConfirmedBurstNumber(id, field, out number)", formulas);
        Assert.Contains("cells.Numbers.TryGetValue((id, field), out number!)", formulas);
        Assert.Contains("var nativeText=row.IsGroup?(groupFormulaText??repeatedLiteral)!:originals[0].InputText;", formulas);
        Assert.Contains("if(!OpenNativeNumericEditor(e,editor,nativeText,ScopedActivationCurrent))return;", formulas);
        var preview=Read("EstimateView.PricePreview.cs");
        var nativeOpen=preview[preview.IndexOf("private static bool OpenNativeNumericEditor(",StringComparison.Ordinal)..
            preview.IndexOf("private static bool NativeSaleEditorUnchanged(",StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(GridEditInteraction.FindTextEditor(e.EditingElement),box)",nativeOpen);
        Assert.Contains("if(!Owns())return false;",nativeOpen);
        Assert.Contains("if(e.EditingEventArgs is System.Windows.Input.TextCompositionEventArgs)return true;",nativeOpen);
        Assert.Matches(@"box.SetCurrentValue\(TextBox.TextProperty,literal\);\s*if\(!Owns\(\)\)return false;\s*box.SelectAll\(\);\s*return Owns\(\);",nativeOpen);
        Assert.Contains("cursor, ids, originals, financial, editor.Text, displayInput, preserveUntouched", formulas);
        Assert.Contains("pinned.Nonce != _scopedReadNonce", formulas);
        Assert.Contains("pinned.Session != _scopedSession", formulas);
        Assert.Contains("!ReferenceEquals(pinned.Cursor, _scopedCursor)", formulas);
        Assert.Contains("pinned.Row.GroupMemberIds.SequenceEqual(pinned.Ids)", formulas);
        Assert.Contains("!original.SameOwner(current)", formulas);
        Assert.Contains("=> ReferenceEquals(Owner, current.Owner)", formulas);
        Assert.Contains("(_formulaWasScoped || _scopedReadNonce is not null)", formulas);
        Assert.Contains("if (_formulaWasScoped && !scoped)", formulas);
        Assert.Contains("row.IsPendingInsert || !ContainsEstimateRow(row) || !EstimateGrid.Columns.Contains(cell.Column)", formulas);
        // Indexed membership is an exact mounted object check, with the old
        // list membership check as a fallback (not ID-based admission).
        var membership=Read("EstimateView.CrossTabNotes.cs");
        Assert.Contains("return (uint)index<(uint)_rows.Count && ReferenceEquals(_rows[index],row) || _rows.Contains(row);",membership);
        Assert.Contains("!EstimateGrid.Columns.Contains(pick.Column)", formulas);
        Assert.Contains("if (!scoped) EndEstimateFormulaEdit();", formulas);
        Assert.Contains("pinned.Editor.SetCurrentValue(TextBox.TextProperty, pinned.DisplayInput)", formulas);
        Assert.Contains("_formulaRevision = _formulaWasScoped ? null", formulas);
        // Group rows intentionally have no numbered-pick adorner/editor,
        // but the pinned TextBox must still resolve explicit arithmetic.
        Assert.Contains("if (row.IsVirtual) return;", formulas);
        Assert.Contains("var editor = _formulaEditor ?? _scopedFormulaEdit?.Editor;", formulas);
        Assert.Contains("scopedEditor = pinned.Editor;", formulas);
        Assert.Contains("var editor = scopedEditor ?? _formulaEditor;", formulas);
        Assert.Contains("(!scoped && !ReferenceEquals(e.Column, _formulaColumn))", formulas);
        var emptyPicks = new Dictionary<int, decimal>();
        Assert.Equal("=(5)", EstimateCellFormula.ResolveInput("=5", emptyPicks, false).Input);
        Assert.Equal("=2+3", EstimateCellFormula.ResolveInput("=2+3", emptyPicks, false).Input);
        Assert.Null(EstimateCellFormula.ResolveInput("=[1]", emptyPicks, false).Input);
        Assert.Null(EstimateCellFormula.ResolveInput("=5/0", emptyPicks, false).Input);
        var scopedResolve = formulas.IndexOf("resolved = EstimateCellFormula.ResolveInput(editor.Text, values, stage: false)", StringComparison.Ordinal);
        var legacyResolve = formulas.IndexOf("resolved = EstimateCellFormula.ResolveCommit(editor.Text, values", StringComparison.Ordinal);
        var pinnedCursor = formulas.IndexOf("!ReferenceEquals(pinned.Cursor, _scopedCursor)", StringComparison.Ordinal);
        Assert.True(pinnedCursor >= 0 && scopedResolve > pinnedCursor && legacyResolve > scopedResolve);
        Assert.Contains("!ScopedEstimateFormulaPickCurrent(pick)", formulas[pinnedCursor..scopedResolve]);
        var evidenceStart = formulas.IndexOf("private bool ScopedEstimateFormulaPickCurrent", StringComparison.Ordinal);
        var evidenceEnd = formulas.IndexOf("private decimal? ReadEstimateFormulaValue", StringComparison.Ordinal);
        Assert.True(evidenceStart >= 0 && evidenceEnd > evidenceStart);
        var evidence = formulas[evidenceStart..evidenceEnd];
        Assert.Contains("ReadEstimateFormulaValue(pick.Row, pick.Column) == pick.Value", evidence);
        Assert.Contains("_scopedCellBurst is not null || pending != 0", formulas[pinnedCursor..scopedResolve]);
        Assert.Contains("pick.Row.IsPendingInsert || !_rows.Contains(pick.Row)", evidence);
        var refs = new Dictionary<int, decimal> { [1] = 3m };
        Assert.Equal(EstimateCellFormula.ResolveCommit("=[1]+2", refs, "r", "r", false, 0, false),
            EstimateCellFormula.ResolveInput("=[1]+2", refs, false));
        Assert.Null(EstimateCellFormula.ResolveInput("=[2]", refs, false).Input);
        Assert.Null(EstimateCellFormula.ResolveCommit("=[1]+2", refs, "old", "new", false, 0, false).Input);
        var resolve = cells.IndexOf("ResolveEstimateFormulaEdit(e,out formulaUnchanged,out scopedFormulaInput)", StringComparison.Ordinal);
        var noOp = cells.IndexOf("if (formulaUnchanged)", resolve, StringComparison.Ordinal);
        var submit = cells.IndexOf("TrySubmitScopedCell(row, field, input,", noOp, StringComparison.Ordinal);
        Assert.True(resolve >= 0 && noOp > resolve && submit > noOp);
        Assert.Contains("EndEstimateFormulaEdit();", cells[noOp..submit]);
        Assert.Contains("return;", cells[noOp..submit]);
    }

    [Theory]
    [InlineData("1\n2\n", true, false)]
    [InlineData("1\n\n2\n", false, true)]
    [InlineData("1\tшт\n2\tм", false, false)]
    [InlineData("-1\n2", false, false)]
    [InlineData("1,5\r\n2", true, false)]
    public void ClipboardClassificationPreservesBlankRows(string input, bool numeric, bool gaps)
    {
        Assert.Equal(numeric, EstimateClipboardPolicy.TryParseNumberColumn(input, out _));
        Assert.Equal(gaps, EstimateClipboardPolicy.NumericColumnHasGaps(input));
    }

    [Fact]
    public void SparseTrackerPreservesOrderAndDetectsInterveningWrite()
    {
        var tracker = new EstimateSparseReadbackTracker();
        tracker.Note(3, true);
        tracker.Note(1, true);
        tracker.Note(3, true);
        Assert.Equal(new long[] { 3, 1, 3 }, tracker.Drain());
        Assert.False(tracker.HasChanges);
        tracker.Note(2, true);
        Assert.True(tracker.HasChanges);
        Assert.Equal(new long[] { 2 }, tracker.Drain());
    }

    [Fact]
    public void StructuralOrUnsafeWriteForcesFullReadback()
    {
        var tracker = new EstimateSparseReadbackTracker();
        tracker.Note(1, true);
        tracker.Note(2, false);
        tracker.Note(3, true);
        Assert.True(tracker.HasChanges);
        Assert.Null(tracker.Drain());
        Assert.False(tracker.HasChanges);
        tracker.Note(4, true);
        tracker.Invalidate();
        Assert.Null(tracker.Drain());
        tracker.Note(0, true);
        Assert.Null(tracker.Drain());
        tracker.Note(5, true);
        Assert.Equal(new long[] { 5 }, tracker.Drain());
    }

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, true)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, false, true, false, true)]
    [InlineData(false, false, false, true, true)]
    public void DetachRetainsUnfinishedReadRequest(bool existing, bool refreshing, bool active, bool timer, bool expected) =>
        Assert.Equal(expected, EstimateEditorPolicy.NeedsReloadOnDetach(existing, refreshing, active, timer));
}
