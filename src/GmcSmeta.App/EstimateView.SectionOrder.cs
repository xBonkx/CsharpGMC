using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Use the same SQL transaction/guards as mouse placement. Only sibling
    // order changes; a root section keeps all its subsections and positions.
    private async Task MoveSelectedSystemAsync(EditableEstimateRow row, int direction)
    {
        if (_estimate is not { } snapshot || !CanAppendImport(_publishedEstimateRevision) ||
            !CommandSelectionCurrent(new[] { row }) || !IsDragPilot()) return;
        var siblings = _rows.Where(r => r.IsSystem && !r.IsVirtual &&
            r.ParentSystemId == row.ParentSystemId).ToArray();
        var index = Array.FindIndex(siblings, r => r.Source.SystemId == row.Source.SystemId);
        if (index < 0 || direction is not (-1 or 1) || index + direction < 0 ||
            index + direction >= siblings.Length) return;
        var anchorIndex = direction < 0 ? index - 2 : index + 1;
        long? after = anchorIndex < 0 ? null : siblings[anchorIndex].Source.SystemId;
        await MoveSectionWithPreviewAsync(snapshot, _publishedEstimateRevision, row,
            row.ParentSystemId, after, "Перемещение раздела");
    }

    private async Task MoveSectionWithPreviewAsync(EstimateDocument snapshot, string revision,
        EditableEstimateRow row, long? targetParent, long? after, string caption)
    {
        if (!row.IsSystem || !CommandSelectionCurrent(new[] { row }) ||
            !CommandWriteCurrent(snapshot, revision) || !CanAppendImport(revision) ||
            !IsDragPilot() || (row.ParentSystemId is null) != (targetParent is null)) return;
        var sectionId = (long)row.Source.SystemId;
        var moneyPending = false;
        var preview = !HasNestedCacheActivity
            ? EstimateMovePreview.TryCreateSection(snapshot, sectionId, targetParent, after,
                allowReparent: !_inlineStagesOn && !_doc.IsStage, out moneyPending) : null;
        await RunMovePreviewAsync(snapshot, revision, preview, moneyPending,
            targetParent ?? sectionId, caption, () => targetParent is long parent
                ? SqlServerDatabase.DragSubsection(_sqlConnectionString, _contractId,
                    sectionId, parent, after, revision)
                : SqlServerDatabase.DragSystem(_sqlConnectionString, _contractId,
                    sectionId, after, revision));
    }
}
