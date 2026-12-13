using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    // Structural writes cannot use the sparse readback path. Do not report a
    // successful refresh until the new authoritative snapshot is published.
    private async Task RequireCommittedBuySnapshotAsync()
    {
        try
        {
            if (await ReloadAsync(preserveStatus: true)) return;
            throw new InvalidOperationException("Снимок не опубликован: окно или запрос изменились.");
        }
        catch (Exception ex)
        {
            _revision = "";
            _needsReloadAfterAttach = true;
            throw new InvalidOperationException("SQL-запись подтверждена, но не удалось перечитать закупки: " +
                ex.Message + ". Обновите таблицу, не повторяйте запись.", ex);
        }
    }

    private bool CurrentBuyingSourceRow(ProcurementPreviewRow row) =>
        !row.Work && row.PositionId > 0 && GridRowSequence.ContainsIndexedReference(_allRows,
            _buyRowIndex ??= GridRowSequence.UniqueIndices(_allRows, item => item.PositionId),
            row, item => item.PositionId);

    private bool CurrentBuyingRow(ProcurementPreviewRow row) =>
        CurrentBuyingSourceRow(row) && GridSelectionScope.IsCurrentRow(BuyGrid, row);

    private bool CurrentBuyingSelection(IReadOnlyList<ProcurementPreviewRow> selected) =>
        selected.Count > 0 && GridSelectionScope.MatchesRows(BuyGrid, selected) &&
        selected.All(CurrentBuyingSourceRow);

    // Exact row whose values were actually published into the details editor.
    // SelectionChanged is coalesced at Background priority; a new primary row
    // must not receive the previous row's text before that callback runs.
    private bool CurrentDetailTarget(ProcurementPreviewRow row) =>
        !_buySelectionQueued && ReferenceEquals(_detailTarget, row) &&
        ReferenceEquals(SelectedHistoryRow(), row) && CurrentBuyingRow(row);

    private bool CurrentHistoryTarget(ProcurementPreviewRow row, SqlServerProcurement.MovementHistoryRow movement,
        string revision) =>
        CurrentBuyingRow(row) && ReferenceEquals(SelectedHistoryRow(), row) &&
        Equals(MovementHistoryGrid.SelectedItem, movement) && _historyRevision == revision &&
        SqlServerProcurement.MovementDeletionError(movement, row.PositionId) is null;
}
