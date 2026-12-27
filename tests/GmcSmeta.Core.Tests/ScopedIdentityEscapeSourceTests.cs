namespace GmcSmeta.Core.Tests;

public sealed class ScopedIdentityEscapeSourceTests
{
    [Fact]
    public void CleanIdentityEscapeRestoresOnlyExactCapturedFieldBeforeFallbackRefresh()
    {
        var app = AppResourceSource.AppDirectory();
        var cells = File.ReadAllText(Path.Combine(app, "EstimateView.Cells.cs")).ReplaceLineEndings("\n");
        var capture = cells[cells.IndexOf("private void CaptureEstimateTabDraft", StringComparison.Ordinal)..
            cells.IndexOf("private bool EstimateGroupDraftCurrent", StringComparison.Ordinal)];
        Assert.Contains("\"name\" => Restore(row.Name, value => row.Name = value)", capture);
        Assert.Contains("\"unit\" => Restore(row.Unit, value => row.Unit = value)", capture);

        var clean = cells[cells.IndexOf("private bool TryRestoreCancelledScopedIdentityDraft", StringComparison.Ordinal)..
            cells.IndexOf("private static bool IsEstimateTextField", StringComparison.Ordinal)];
        Assert.Contains("e.EditAction != DataGridEditAction.Cancel || field is not (\"name\" or \"unit\")", clean);
        Assert.Contains("_inlineStageColumns.Contains(e.Column)", clean);
        Assert.Contains("IsSystem: false, IsVirtual: false, IsSub: false, IsAreaSummary: false, OutOfKp: false", clean);
        Assert.Contains("Restore: { } restore, Document: { Locked: false } document", clean);
        Assert.Contains("ReferenceEquals(_estimateTabDraft, draft) && ReferenceEquals(_scopedTextEdit, text)", clean);
        Assert.Contains("ReferenceEquals(draft.Row, row) && ReferenceEquals(draft.Column, e.Column)", clean);
        Assert.Contains("ReferenceEquals(draft.Element, e.EditingElement) && ReferenceEquals(draft.Document, _estimate)", clean);
        Assert.Contains("ReferenceEquals(draft.Cursor, _scopedCursor) && draft.Nonce == _scopedReadNonce && draft.Visit == _scopedEstimateVisit", clean);
        Assert.Contains("ReferenceEquals(text.Row, row) && ReferenceEquals(text.Column, e.Column) && ReferenceEquals(text.Editor, editor)", clean);
        Assert.Contains("text.Nonce == _scopedReadNonce && text.Connection == _sqlConnectionString", clean);
        Assert.Contains("text.Contract == _contractId && text.Session == _scopedSession && ReferenceEquals(text.Cursor, _scopedCursor)", clean);
        Assert.Contains("ReferenceEquals(_scopedIdentityCursor, _scopedCursor)", clean);
        Assert.Contains("ReferenceEquals(text.Original, DisplayedTextOriginal(row.Id, field))", clean);
        Assert.Contains("ReferenceEquals(row.Source, source) && RowViewIndex.ByPositionId.TryGetValue", clean);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentCell.Item, row) && ReferenceEquals(EstimateGrid.CurrentCell.Column, e.Column)", clean);
        Assert.Contains("ReferenceEquals(GridEditInteraction.EditingCellContent(EstimateGrid), e.EditingElement)", clean);
        Assert.Contains("ReferenceEquals(editor.GetBindingExpression(TextBox.TextProperty), binding)", clean);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", clean);
        Assert.Contains("_publishedEstimateRevision.Length != 0 && ScopedEstimateReady(document)", clean);
        Assert.Contains("!HasUnsettledCacheWrites && _scopedCellBurst is null", clean);
        var first = clean.IndexOf("if (!Ready()) return false;", StringComparison.Ordinal);
        var restore = clean.IndexOf("restore();", StringComparison.Ordinal);
        var stillOwner = clean.IndexOf("if (!Owner()) return true;", restore, StringComparison.Ordinal);
        var target = clean.IndexOf("binding.UpdateTarget();", StringComparison.Ordinal);
        var recheck = clean.IndexOf("if (!Owner()) return true;", target, StringComparison.Ordinal);
        var cleanup = clean.IndexOf("_estimateTabDraft = null;", StringComparison.Ordinal);
        Assert.True(first >= 0 && restore > first && stillOwner > restore && target > stillOwner &&
            recheck > target && cleanup > recheck);
        Assert.Contains("(field == \"name\" ? row.Name : row.Unit) != originalValue", clean);
        Assert.Contains("editor.Text != originalValue", clean);
        Assert.DoesNotContain("TryReuseAuthoritative", clean);
        Assert.DoesNotContain("RequestRefresh", clean);
        Assert.DoesNotContain("CommitEdit", clean);

        var ending = cells[cells.IndexOf("private void EstimateGrid_CellEditEnding", StringComparison.Ordinal)..];
        var tab = ending.IndexOf("_cancelingEstimateTabDraft is { } draft", StringComparison.Ordinal);
        var native = ending.IndexOf("if (TryRestoreCancelledScopedIdentityDraft(e)) return;", StringComparison.Ordinal);
        var ordinaryCleanup = ending.IndexOf("EndScopedTextEdit();", native, StringComparison.Ordinal);
        var fallback = ending.IndexOf("RequestRefresh(); // uncertain owner", ordinaryCleanup, StringComparison.Ordinal);
        Assert.True(tab >= 0 && native > tab && ordinaryCleanup > native && fallback > ordinaryCleanup);
        Assert.Contains("cancelled.TryReuseAuthoritative(cancelled.Source)", ending);
    }
}
