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
        var sections = snapshot.Rows.Where(r => r.IsSystem)
            .Select(r => new EstimateDragPlan.Section(r.SystemId, r.ParentSystemId, r.SortKey, r.Name)).ToArray();
        var step = EstimateDragPlan.PlanSectionStep(sections, row.Source.SystemId, direction);
        if (step is null) return;
        await MoveSectionWithPreviewAsync(snapshot, _publishedEstimateRevision, row,
            step.ParentId, step.AfterId, "Перемещение раздела", allowFollowupSteps: true);
    }

    private async Task MoveSectionToAnchorAsync()
    {
        if (_scopedReadNonce is not null)
        {
            await MoveScopedSectionToAnchorAsync();
            return;
        }
        if (CanQueueContextMove)
        {
            QueueSectionJumpFromPicker();
            return;
        }
        if (!CanReorderEstimateRows || !IsDragPilot() ||
            _estimate is not { } snapshot ||
            EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem: true } row ||
            !CommandSelectionCurrent(new[] { row })) return;
        var revision = _publishedEstimateRevision;
        if (!CanAppendImport(revision)) return;
        var sectionId = (long)row.Source.SystemId;
        var sections = snapshot.Rows.Where(r => r.IsSystem)
            .Select(r => new EstimateDragPlan.Section(r.SystemId, r.ParentSystemId, r.SortKey, r.Name))
            .ToArray();
        var choices = EstimateDragPlan.SectionJumpChoices(sections, sectionId);
        if (choices.Count == 0) return;
        // Zero is a UI-only sentinel for the start of this sibling group.
        // Never send it as a SQL ID.
        var picker = new SectionPickerDialog(choices.Select(c => (c.AfterId ?? 0L, c.Label)),
            "Переместить раздел…",
            "Выберите место для раздела со всеми его позициями и подразделами.")
        { Owner = System.Windows.Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.SelectedSectionId is not long choice) return;
        if (!CommandWriteCurrent(snapshot, revision) || !CanAppendImport(revision) ||
            !CanReorderEstimateRows || !CommandSelectionCurrent(new[] { row })) return;
        var after = choice == 0 ? (long?)null : choice;
        if (!choices.Any(c => c.AfterId == after)) return;
        await MoveSectionWithPreviewAsync(snapshot, revision, row, row.ParentSystemId,
            after, "Перемещение раздела", revealSection: true, allowFollowupSteps: true);
    }

    private async Task ApplyScopedSiblingSectionPlacementAsync(ScopedSectionContext context,
        long? parentId, long? afterId)
    {
        if (!ScopedSectionContextCurrent(context, reorder: true)) return;
        try
        {
            var original = SqlSectionOrderOriginal.FromDisplayed(context.Identity, context.Snapshot);
            var order = SqlSectionOrderOriginal.PlanSiblingPlacement(original.Entries,
                context.Row.Source.SystemId, parentId, afterId);
            var command = SqlSectionOrderCommand.CreateOwnedSchema32(context.Nonce, original,
                Guid.NewGuid(), context.Owner, Guid.NewGuid(), order);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            if (!ScopedSectionContextCurrent(context, reorder: true)) return;
            await SubmitScopedEstimateAsync(prepared, "Перестановка", "order", context.Row.Name);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private void QueueSectionJumpFromPicker()
    {
        if (EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem: true } row ||
            !DragSelectionCurrent(new[] { row })) return;
        using var lease = PinMovePicker();
        if (lease is null) return;
        var preview = lease.Preview;
        var sectionId = (long)row.Source.SystemId;
        var sections = preview.Rows.Where(r => r.IsSystem)
            .Select(r => new EstimateDragPlan.Section(r.SystemId, r.ParentSystemId, r.SortKey, r.Name))
            .ToArray();
        var choices = EstimateDragPlan.SectionJumpChoices(sections, sectionId);
        if (choices.Count == 0) return;
        var picker = new SectionPickerDialog(choices.Select(c => (c.AfterId ?? 0L, c.Label)),
            "Переместить раздел…",
            "Выберите место для раздела со всеми его позициями и подразделами.")
        { Owner = System.Windows.Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.SelectedSectionId is not long choice) return;
        if (!CanQueueContextMove || !ReferenceEquals(preview, _movePreview) ||
            !DragSelectionCurrent(new[] { row })) return;
        var after = choice == 0 ? (long?)null : choice;
        if (!choices.Any(c => c.AfterId == after)) return;
        var step = EstimateMovePreview.TryPlanSectionPlacement(preview, sectionId, row.ParentSystemId, after);
        if (step is not null) QueueMovePlacement(preview, step, revealSection: row.Source.SystemId);
    }

    private async Task MoveSectionWithPreviewAsync(EstimateDocument snapshot, string revision,
        EditableEstimateRow row, long? targetParent, long? after, string caption, bool revealSection = false,
        bool allowFollowupSteps = false)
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
                    sectionId, parent, after, revision, MoveWriteBaseline(revision))
                : SqlServerDatabase.DragSystem(_sqlConnectionString, _contractId,
                    sectionId, after, revision, MoveWriteBaseline(revision)), revealSection ? row.Source.SystemId : null,
            allowFollowupSteps: allowFollowupSteps);
    }
}
