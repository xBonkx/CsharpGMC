using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Called only during disabled cache validation, after the write worker has
    // stopped. Do not retry an uncertain SQL write or discard an actual editor.
    internal bool TryFinishSummaryEditorForCache()
    {
        if (SummaryGrid is not { } grid || !HasGridEdit(grid)) return true;
        if (CacheReadOrWriteInProgress || NestedCacheAsyncInProgress || IsEnabled) return false;
        if (GridEditInteraction.EditingCellContent(grid) is { } content)
        {
            if (grid.CurrentCell.Item is not SummaryRow row ||
                grid.CurrentCell.Column is not { } column ||
                GridEditInteraction.FindTextEditor(content) is not { } editor) return false;
            if (_scopedSummaryInlineEdit is { IsComplexGroup: true } complex)
            {
                if (!ReferenceEquals(complex.Row, row) || !ReferenceEquals(complex.Column, column) ||
                    complex.Contract != _contractId || complex.MemberIds.Length == 0 || complex.MemberIds.Any(id => id <= 0)) return false;
                PreserveRetiredSummaryGroupDraft(complex, row, column, editor.Text, force: true);
                return grid.CancelEdit(DataGridEditingUnit.Cell) && GridEditInteraction.FinishIdleRowEdit(grid);
            }
            if (_scopedReadNonce is not null && (row.IsMerged || row.IsSystemHeader)) return false;
            var ids = row.MemberIds.Where(id => id > 0).Distinct().ToArray();
            if (ids.Length == 0 && row.PositionId > 0) ids = [row.PositionId];
            if (ids.Length == 0 && !row.IsTransport) return false;
            var field = SummaryColumnKey(column);
            var attempt = ids.Length != 0
                ? _cellRecovery.Begin(ids, field, editor.Text, "Сводная — незавершённый редактор")
                : _cellRecovery.BeginContract(_contractId, field, editor.Text, "Сводная — незавершённый редактор");
            if (!grid.CancelEdit(DataGridEditingUnit.Cell)) return false;
            // A previously accepted cell could already have reached SQL. Keep
            // the exact input for comparison, never automatically resubmit it.
            _cellRecovery.RecordFailure(attempt, true, "Редактор остался открыт при повторном входе. Сравните ввод с серверными данными.");
            AttachSaveCloseGuard();
        }
        return GridEditInteraction.FinishIdleRowEdit(grid);
    }
}
