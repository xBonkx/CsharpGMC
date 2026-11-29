using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task MoveSelectedBlockAsync(EditableEstimateRow[] selection, int direction)
    {
        if (!IsDragPilot() || !CommandSelectionCurrent(selection) || selection.Any(r => r.IsSystem) ||
            _estimate is not { } snapshot || !CanAppendImport(_publishedEstimateRevision))
        {
            SetStatus("Пакетный перенос доступен для обычных позиций в GmcSmetaPilot_*.", true);
            return;
        }
        var order = _rows.Where(r => !r.IsSystem && !r.IsVirtual)
            .Select(r => new EstimateDragPlan.Position(r.Id, r.Source.SystemId, r.Source.ParentPositionId, r.SortKey))
            .ToArray();
        var step = EstimateDragPlan.PlanStep(order, selection.Select(r => (long)r.Id).ToArray(), direction);
        if (step is null)
        {
            SetStatus("Нельзя переместить блок за границу системы или смешать разные системы.", true);
            return;
        }
        await MovePositionBlockAsync(snapshot, _publishedEstimateRevision, step.Roots.ToArray(),
            step.SystemId, step.AfterId, selection, $"Перемещение {step.Roots.Count} позиций");
    }

    private async Task MovePositionBlockAsync(EstimateDocument snapshot, string revision, long[] roots,
        long targetSystem, long? after, EditableEstimateRow[] selected, string caption)
    {
        if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selected) ||
            !IsDragPilot() || roots.Length == 0) return;
        var ids = selected.Select(row => row.Id).ToHashSet();
        var saved = false;
        await RunSectionCommandAsync(rev => rev != revision
                ? SqlServerDatabase.SaveResult.Fail("Смета изменилась. Повтори перенос.", rev)
                : SqlServerDatabase.DragPositions(_sqlConnectionString, _contractId, roots, targetSystem, after, revision),
            caption, "Порядок обновлён", () => saved = true,
            targetCurrent: () => CommandWriteCurrent(snapshot, revision) && CommandSelectionCurrent(selected));
        if (!saved) return;
        // Preserve the user's selection only if it was not changed while the
        // worker was running. Never select hidden/foreign rows after a reload.
        var restoreSelection = CommandSelectionCurrent(selected);
        _reloadTimer.Stop();
        await ReloadDocumentAsync();
        if (!restoreSelection || _detached || _serverConflict || HasUnsettledCacheWrites ||
            _publishedEstimateRevision != _serverRevision || ReferenceEquals(snapshot, _estimate)) return;
        var visible = EstimateGrid.Items.OfType<EditableEstimateRow>()
            .Where(row => !row.IsSystem && !row.IsVirtual && ids.Contains(row.Id)).ToArray();
        if (visible.Length == 0) return;
        // Do not steal selection if the user moved to a different position
        // during the asynchronous readback.
        if (EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().Any(row => !ids.Contains(row.Id))) return;
        foreach (var row in visible)
            if (!EstimateGrid.SelectedItems.Contains(row)) EstimateGrid.SelectedItems.Add(row);
    }
}
