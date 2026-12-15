using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool ScopedIndentContextReady(EstimateDocument snapshot, EditableEstimateRow row) =>
        _scopedReadNonce is not null && _scopedCursor is { IsPartial: false } &&
        _scopedFeedKinds?.Contains(SqlPositionIndentCommand.FixtureKind) == true &&
        !_inlineStagesOn &&
        _scopedStructureIdentity is { } identity && SqlPositionIndentCommand.SupportsOwner(identity) &&
        EstimateGrid.SelectedItems.Count == 1 && ReferenceEquals(EstimateGrid.SelectedItem, row) &&
        ReferenceEquals(EstimateGrid.CurrentItem, row) &&
        ScopedStructureReady(snapshot, [row], reorder: true);

    private bool TryCaptureScopedIndent(EstimateDocument snapshot, EditableEstimateRow row,
        bool makeSub, out SqlPositionOrderOriginal? original)
    {
        original = null;
        if (!ScopedIndentContextReady(snapshot, row) || !CanIndentRow(row, makeSub)) return false;
        try
        {
            var basis = SqlPositionOrderOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot, row.Source.SystemId);
            if (basis.SystemStageSource is not null || basis.Entries.Any(entry => entry.StageSource is not null))
                return false;
            original = basis;
            return true;
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    private bool CanStartScopedIndent(EditableEstimateRow? row, bool makeSub) =>
        _estimate is { } snapshot && row is not null &&
        TryCaptureScopedIndent(snapshot, row, makeSub, out _);

    private async Task IndentScopedSelectionAsync(bool makeSub)
    {
        // Commit may run editor callbacks. Pin the displayed context first.
        if (_estimate is not { } snapshot || EstimateGrid.SelectedItem is not EditableEstimateRow row ||
            _scopedCursor is not { IsPartial: false } cursor || _scopedReadNonce is not { } nonce)
            return;
        var owner = _scopedSession;
        var identity = _scopedStructureIdentity;
        var connection = _sqlConnectionString;
        bool Current() => ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(identity, _scopedStructureIdentity) && nonce == _scopedReadNonce &&
            owner == _scopedSession && connection == _sqlConnectionString &&
            ScopedIndentContextReady(snapshot, row);
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !Current() ||
            !TryCaptureScopedIndent(snapshot, row, makeSub, out var original) || original is null)
        {
            SetStatus("Вложенность недоступна: завершите правки и выберите обычную позицию в порядке КП.", true);
            return;
        }
        try
        {
            // One complete native original; SQL rechecks parent/order under fences.
            var command = SqlPositionIndentCommand.CreateOwnedSchema32(nonce, original,
                Guid.NewGuid(), owner, Guid.NewGuid(), row.Id, makeSub);
            if (!Current())
                throw new SqlWriteDependencyException("Выделение или смета изменились. Обновите документ.");
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                makeSub ? "Сделать комплектующим" : "Сделать обычной строкой", "parent_id", row.Name,
                recoveryPosition: row.Id);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }
}
