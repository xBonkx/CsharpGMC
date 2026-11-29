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

    private bool CurrentBuyingRow(ProcurementPreviewRow row) =>
        !row.Work && row.PositionId > 0 && _allRows.Contains(row) && BuyGrid.Items.Contains(row);

    private bool CurrentBuyingSelection(IReadOnlyList<ProcurementPreviewRow> selected)
    {
        if (selected.Count == 0 || selected.Count != GridSelectionScope.Rows(BuyGrid).Length ||
            !GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>()
                .SequenceEqual(selected, ReferenceEqualityComparer.Instance) ||
            selected.Any(row => row.Work || row.PositionId <= 0))
            return false;
        if (selected.Count <= 32) return selected.All(CurrentBuyingRow);
        var all = _allRows.ToHashSet(ReferenceEqualityComparer.Instance);
        var visible = BuyGrid.Items.OfType<ProcurementPreviewRow>().ToHashSet(ReferenceEqualityComparer.Instance);
        return selected.All(row => all.Contains(row) && visible.Contains(row));
    }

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
