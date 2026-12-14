using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedIndent(EditableEstimateRow? row, bool makeSub)
    {
        if (_scopedReadNonce is null ||
            _scopedFeedKinds?.Contains(SqlPositionIndentCommand.FixtureKind) != true ||
            _estimate is not { } snapshot || row is null || _inlineStagesOn ||
            _scopedStructureIdentity is not { Schema32Fixture: true, Kind: "kp", StageOf: null, AgreementId: null } ||
            EstimateGrid.SelectedItems.Count != 1 || !ReferenceEquals(EstimateGrid.SelectedItem, row) ||
            !ScopedStructureReady(snapshot, [row], reorder: true) || !CanIndentRow(row, makeSub))
            return false;
        try
        {
            var original = SqlPositionOrderOriginal.FromDisplayed(_scopedStructureIdentity, snapshot, row.Source.SystemId);
            return original.SystemStageSource is null && original.Entries.All(entry => entry.StageSource is null);
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    private async Task IndentScopedSelectionAsync(bool makeSub)
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            _estimate is not { } snapshot || EstimateGrid.SelectedItem is not EditableEstimateRow row ||
            !CanStartScopedIndent(row, makeSub))
        {
            SetStatus("Вложенность недоступна: завершите правки и выберите обычную позицию в порядке КП.", true);
            return;
        }
        try
        {
            // Use native parent/order from the displayed Snapshot, never a fresh baseline.
            var original = SqlPositionOrderOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot, row.Source.SystemId);
            var command = SqlPositionIndentCommand.CreateOwnedSchema32(_scopedReadNonce!, original,
                Guid.NewGuid(), _scopedSession, Guid.NewGuid(), row.Id, makeSub);
            if (!ReferenceEquals(snapshot, _estimate) || !CanStartScopedIndent(row, makeSub))
                throw new SqlWriteDependencyException("Выделение или смета изменились. Обновите документ.");
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                makeSub ? "Сделать комплектующим" : "Сделать обычной строкой", "parent_id", row.Name,
                recoveryPosition: row.Id);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }
}
