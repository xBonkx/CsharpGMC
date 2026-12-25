using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool PreserveComplexCostDraft(long[] ids, string field, string input, string label,
        string? recovered, Action<string> remember, string reason)
    {
        if (ids.Length == 0 || ids.Any(id => id <= 0)) return false;
        if (string.Equals(recovered, input, StringComparison.Ordinal)) return true;
        var attempt = _cellRecovery.Begin(ids, field, input, label);
        _cellRecovery.RecordFailure(attempt, false, reason);
        remember(input);
        AttachSaveCloseGuard();
        ScheduleCellRecoveryReport();
        return true;
    }

    // Standalone groups do not have a scalar FIFO burst. An exact stale
    // editor is report-only, even if its old group is no longer published.
    private bool? TryFinishFailedComplexCostEditorForReadback()
    {
        if (_detached || !IsLoaded || _scopedWritePending || Volatile.Read(ref _pendingWrites) != 0 || ScopedQueuePending != 0)
            return null;
        var failed = _saveAwaitingReadback && (_serverConflict || _saveError is not null ||
            _scopedUnresolved is not null || _scopedQueue?.Blocked == true);
        var grid = _visibleEstimateMode switch { "materials" => MaterialsGrid, "summary" => SummaryGrid, _ => null };
        if (grid is null || GridEditInteraction.EditingCellContent(grid) is not { } content ||
            grid.CurrentCell.Column is not { } column || GridEditInteraction.FindTextEditor(content) is not { } editor ||
            new[] { MaterialsGrid, SummaryGrid, TotalsGrid }.Any(g => !ReferenceEquals(g, grid) && HasGridEdit(g))) return null;
        if (ReferenceEquals(grid, MaterialsGrid) && _scopedMaterialsEditor is { IsComplexGroup: true } material &&
            ReferenceEquals(material.Row, grid.CurrentCell.Item) && ReferenceEquals(material.Column, column) &&
            material.Contract == _contractId && material.Ids.Length > 0 && material.Ids.All(id => id > 0) &&
            (failed || !MaterialsGroupEditorCurrent(material)))
            PreserveRetiredMaterialsGroupDraft(material, material.Row, column, editor.Text, force: failed);
        else if (ReferenceEquals(grid, SummaryGrid) && _scopedSummaryInlineEdit is { IsComplexGroup: true } summary &&
            ReferenceEquals(summary.Row, grid.CurrentCell.Item) && ReferenceEquals(summary.Column, column) &&
            summary.Contract == _contractId && summary.MemberIds.Length > 0 && summary.MemberIds.All(id => id > 0) &&
            (failed || !SummaryGroupEditorCurrent(summary)))
            PreserveRetiredSummaryGroupDraft(summary, summary.Row, column, editor.Text, force: failed);
        else return null;
        // The raw editor has been preserved (or is unchanged). Do not commit
        // it against current group members or dispatch a replacement command.
        try { return grid.CancelEdit(DataGridEditingUnit.Cell) && GridEditInteraction.FinishIdleRowEdit(grid) && !HasActiveCostGridEdit(); }
        catch (InvalidOperationException ex) { SetStatus("Не удалось закрыть редактор: " + ex.Message, true); return false; }
    }
}
