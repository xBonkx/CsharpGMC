using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateFormulaProjectionSourceTests
{
    [Fact]
    public void ReferencesPreserveFirstAppearanceAndIgnoreOverflowAndZero()
    {
        Assert.Equal(new[] { 3, 1, 2 }, EstimateCellFormula.References(
            "=[3]+[1]+[3]+[0]+[0002]+[999999999999999999999]"));
        Assert.Empty(EstimateCellFormula.References(null));
        Assert.Empty(EstimateCellFormula.References("=2+2"));
    }

    [Fact]
    public void ScopedNumberedReferencesCompareOriginalEvidenceNotJustDisplayedDecimal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs"));
        Assert.Contains("CaptureScopedEstimateFormulaPick(row, cell.Column)", code);
        Assert.Contains("!ReferenceEquals(saved.Cursor, current.Cursor)", code);
        Assert.Contains("!ReferenceEquals(saved.Number, current.Number)", code);
        Assert.Contains("!ReferenceEquals(saved.StageSnapshot, current.StageSnapshot)", code);
        Assert.Contains("!ReferenceEquals(saved.StageRow, current.StageRow)", code);
        Assert.Contains("!ScopedEstimateFormulaPickCurrent(pick)", code);
        Assert.Contains("(!_formulaWasScoped || ScopedEstimateFormulaPickCurrent(p.Value))", code);
        Assert.Contains("index = _formulaPicks.Count + 1;", code);
        Assert.Contains("foreach (var index in references)", code);
    }

    [Fact]
    public void NumberedPickClampsBothSelectionEndpointsAfterFormulaMarker()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs"));
        Assert.Contains("var minimumStart = editor.Text.Length - trimmed.Length + 1;", code);
        Assert.Contains("var start = Math.Max(minimumStart, editor.SelectionStart);", code);
        Assert.Contains("var end = Math.Max(start, editor.SelectionStart + editor.SelectionLength);", code);
        Assert.Contains("editor.Select(start, end - start);", code);

        var pick = code[code.IndexOf("private void EstimateFormula_PreviewMouseDown(", StringComparison.Ordinal)..
            code.IndexOf("private ScopedEstimateFormulaPickBasis? CaptureScopedEstimateFormulaPick(", StringComparison.Ordinal)];
        var capture = pick.IndexOf("var candidate = new EstimateFormulaPick(row, cell.Column, value, basis);", StringComparison.Ordinal);
        var focus = pick.IndexOf("editor.Focus();", StringComparison.Ordinal);
        var afterFocus = pick.IndexOf("if (!PickCurrent()) return;", focus, StringComparison.Ordinal);
        var select = pick.IndexOf("editor.Select(start, end - start);", StringComparison.Ordinal);
        var afterSelect = pick.IndexOf("if (!PickCurrent() || !string.Equals(editor.Text, text, StringComparison.Ordinal)", select, StringComparison.Ordinal);
        var register = pick.IndexOf("_formulaPicks[index] = candidate;", StringComparison.Ordinal);
        var insert = pick.IndexOf("editor.SelectedText = token;", StringComparison.Ordinal);
        var afterInsert = pick.IndexOf("if (!EstimateFormulaEditorCurrent(editor, generation)) return;", insert, StringComparison.Ordinal);
        Assert.True(capture >= 0 && focus > capture && afterFocus > focus && select > afterFocus &&
            afterSelect > select && register > afterSelect && insert > register && afterInsert > insert);
        Assert.Contains("_scopedCellBurst is null && ScopedEstimateFormulaPickCurrent(candidate)", pick);
        Assert.Contains("ReferenceEquals(p.Value.Row, candidate.Row) && ReferenceEquals(p.Value.Column, candidate.Column)", pick);
        Assert.DoesNotContain("cell.Column", pick[focus..]);
        Assert.Contains("generation == _formulaEditGeneration", pick);
        Assert.Contains("_formulaEditGeneration++;", code);
        Assert.Contains("!ReferenceEquals(sender, editor)", code);
    }

    [Fact]
    public void ScopedNativeEditorActivationDoesNotPublishAfterSynchronousInvalidation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs"));
        var activation = code[code.IndexOf("private void BeginEstimateFormulaEdit(", StringComparison.Ordinal)..
            code.IndexOf("private void EstimateFormula_PreviewTextInput(", StringComparison.Ordinal)];
        var native = activation.IndexOf("var nativeText=row.IsGroup?(groupFormulaText??repeatedLiteral)!:originals[0].InputText;", StringComparison.Ordinal);
        var open = activation.IndexOf("if(!OpenNativeNumericEditor(e,editor,nativeText,ScopedActivationCurrent))return;", StringComparison.Ordinal);
        var publish = activation.IndexOf("_scopedFormulaEdit = new(", StringComparison.Ordinal);
        Assert.True(native >= 0 && open > native && publish > open);
        Assert.Contains("generation == _formulaEditGeneration", activation[..native]);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", activation[..native]);
        var preview = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.PricePreview.cs"));
        var shared = preview.Split("private static bool OpenNativeNumericEditor(")[1].Split("private static bool NativeSaleEditorUnchanged(")[0];
        Assert.Contains("ReferenceEquals(GridEditInteraction.FindTextEditor(e.EditingElement),box) && (current?.Invoke()??true)", shared);
        var text = shared.IndexOf("box.SetCurrentValue(TextBox.TextProperty,literal);", StringComparison.Ordinal);
        var select = shared.IndexOf("box.SelectAll();", StringComparison.Ordinal);
        var end = shared.IndexOf("return Owns();", StringComparison.Ordinal);
        Assert.True(text >= 0 && select > text && end > select);
        Assert.Contains("if(!Owns())return false;", shared[..text]);
        Assert.Contains("if(!Owns())return false;", shared[text..select]);
    }

    [Fact]
    public void ScopedFirstEqualsDoesNotWriteIntoReplacementEditor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Formulas.cs"));
        var activation = code[code.IndexOf("private void EstimateFormula_PreviewTextInput(", StringComparison.Ordinal)..
            code.IndexOf("private void EstimateFormula_PreviewMouseDown(", StringComparison.Ordinal)];
        var begin = activation.IndexOf("nonce is null ? EstimateGrid.BeginEdit(e) : EstimateGrid.BeginEdit()", StringComparison.Ordinal);
        var insert = activation.IndexOf("editor.Text = \"=\";", StringComparison.Ordinal);
        Assert.True(begin >= 0 && insert > begin);
        // A declined owned BeginEdit must still stop the original event before the grid
        // class handler can start a second edit using post-callback state.
        Assert.Contains("if (nonce is not null) e.Handled = true;", activation[..begin]);
        Assert.Contains("var expectedGeneration = _formulaEditGeneration + 1;", activation[..begin]);
        Assert.Contains("var item = EstimateGrid.CurrentCell.Item;", activation[..begin]);
        Assert.Contains("if (!TriggerCurrent()) return;", activation[begin..insert]);
        Assert.Contains("expectedGeneration == _formulaEditGeneration", activation[begin..insert]);
        Assert.Contains("ReferenceEquals(pinned.Row, item)", activation[begin..insert]);
        Assert.Contains("ReferenceEquals(pinned.Column, column)", activation[begin..insert]);
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor)", activation[begin..insert]);
        Assert.Contains("if (!TriggerCurrent()", activation[insert..]);
    }

    [Fact]
    public void NativeFormulaCommitCannotPublishToOrEndReplacementEditor()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.Cells.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "EstimateView.Cells.cs"));
        var commit = code[code.IndexOf("private void EstimateGrid_CellEditEnding(", StringComparison.Ordinal)..
            code.IndexOf("private static string? Field(", StringComparison.Ordinal)];
        var resolve = commit.IndexOf("ResolveEstimateFormulaEdit(e,", StringComparison.Ordinal);
        var submit = commit.IndexOf("e.Cancel = !TrySubmitScopedCell(row, field, input,", StringComparison.Ordinal);
        var rewrite = commit.IndexOf("editor.SetCurrentValue(TextBox.TextProperty, scopedFormulaInput);", StringComparison.Ordinal);
        Assert.True(resolve >= 0 && submit > resolve && rewrite > submit);
        Assert.Contains("var formulaCommit = _scopedFormulaEdit;", commit[..resolve]);
        Assert.Contains("ReferenceEquals(formulaCommit, _scopedFormulaEdit)", commit[..resolve]);
        Assert.Contains("if (formulaCommit is not null && !FormulaCommitCurrent())", commit[resolve..submit]);
        Assert.Contains("if (FormulaCommitCurrent())", commit[submit..rewrite]);
        Assert.Contains("if (!e.Cancel && IsEstimateFormulaColumn(e.Column) && FormulaCommitCurrent())", commit[rewrite..]);
        Assert.DoesNotContain("e.Cancel = true", commit[submit..commit.IndexOf("if (field == \"area_manual\"", rewrite, StringComparison.Ordinal)]);
    }

    [Fact]
    public void FormulaAdornerReusesFrozenPaletteAndSkipsUnchangedReferences()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateFormulaAdorner.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateFormulaAdorner.cs"));
        Assert.Contains("ink.Freeze();", code);
        Assert.Contains("fill.Freeze();", code);
        Assert.Contains("border.Freeze();", code);
        Assert.Contains("if (_refs.SequenceEqual(refs)) return;", code);
        Assert.Contains("Color.FromArgb(30, color.R, color.G, color.B)", code);
        Assert.Contains("new Pen(ink, 2)", code);
    }
    [Fact]
    public void SameNumberInAnotherFormatReturnsBeforeTheScopedWriterOnlyForItsExactOriginal()
    {
        var formulas = AppResourceSource.ReadSource("EstimateView.Formulas.cs");
        var gate = formulas.Split("private bool SameScopedPlainNumber", 2)[1]
            .Split("private bool ResolveEstimateFormulaEdit", 2)[0];
        Assert.Contains("IsGroup: false, IsSub: false, IsAreaSummary: false", gate);
        Assert.Contains("!_inlineStagesOn", gate);
        Assert.Contains("Owner: SqlScopedNumericCell number", gate);
        Assert.Contains("number.FormulaEvidence.Value is null", gate);
        Assert.Contains("number.Value.Value is double native", gate);
        Assert.Contains("string.Equals(edit.InitialInput, nativeInput, StringComparison.Ordinal)", gate);
        Assert.Contains("NumberText.SamePlainLiteral(nativeInput, edit.Editor.Text)", gate);
        var resolve = formulas.Split("private bool ResolveEstimateFormulaEdit", 2)[1];
        var original = resolve.IndexOf("!original.SameOwner(current)", StringComparison.Ordinal);
        var unchanged = resolve.IndexOf("unchanged = pinned.PreserveUntouched", StringComparison.Ordinal);
        var numeric = resolve.IndexOf("SameScopedPlainNumber(pinned)", StringComparison.Ordinal);
        Assert.True(original >= 0 && unchanged > original && numeric > unchanged);
        var cells = AppResourceSource.ReadSource("EstimateView.Cells.cs");
        var early = cells.IndexOf("if (formulaUnchanged)", StringComparison.Ordinal);
        var submit = cells.IndexOf("TrySubmitScopedCell(row, field, input,", StringComparison.Ordinal);
        Assert.True(early >= 0 && submit > early);
        Assert.Contains("EndEstimateFormulaEdit();", cells[early..submit]);
        Assert.Contains("return;", cells[early..submit]);
    }

}
