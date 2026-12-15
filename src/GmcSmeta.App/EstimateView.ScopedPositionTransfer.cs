using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedPositionTransfer(IReadOnlyList<EditableEstimateRow> selection) =>
        _scopedReadNonce is not null &&
        _scopedFeedKinds?.Contains(SqlPositionTransferCommand.FixtureKind) == true &&
        _estimate is { MoneyFromStages: false } snapshot && !_inlineStagesOn &&
        _scopedStructureIdentity is { Schema32Fixture: true, Kind: "kp", StageOf: null, AgreementId: null } &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady && CommandSelectionCurrent(selection) &&
        selection.Count > 0 && selection.All(row => !row.IsSystem && !row.IsAreaSummary && row.Id > 0);

    private async Task MoveScopedPositionBlockAsync(long[] roots, long target, long? after,
        EditableEstimateRow[] selection)
    {
        if (_estimate is not { } snapshot || !CanStartScopedPositionTransfer(selection)) return;
        try
        {
            if (!selection.Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).ToHashSet().SetEquals(roots))
                throw new SqlWriteDependencyException("Выделение изменилось. Повторите перенос.");
            var original = SqlPositionTransferOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot);
            var command = SqlPositionTransferCommand.CreateOwnedSchema32(_scopedReadNonce!, original,
                Guid.NewGuid(), _scopedSession, Guid.NewGuid(), roots, target, after);
            if (!ReferenceEquals(snapshot, _estimate) || !CanStartScopedPositionTransfer(selection))
                throw new SqlWriteDependencyException("Смета или выделение изменились. Повторите перенос.");
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                "Перенос позиций", "system_id", string.Join(", ", selection.Select(row => row.Name)),
                recoveryPositions: roots);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task MoveScopedPositionsFromPickerAsync()
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || _estimate is not { } snapshot) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!CanStartScopedPositionTransfer(selection)) return;
        var roots = selection.OrderBy(row => row.SortKey)
            .Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).Distinct().ToArray();
        var moving = roots.ToHashSet();
        var sources = snapshot.Rows.Where(row => !row.IsSystem && moving.Contains(row.Id))
            .Select(row => row.SystemId).ToHashSet();
        var targets = snapshot.Rows.Where(row => row.IsSystem && (sources.Count != 1 || !sources.Contains(row.SystemId)))
            .Select(row => ((long)row.SystemId, row.Name)).ToArray();
        if (targets.Length == 0) return;
        var picker = new SectionPickerDialog(targets) { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.SelectedSectionId is not long target ||
            !targets.Any(item => item.Item1 == target) || !ReferenceEquals(snapshot, _estimate) ||
            !CanStartScopedPositionTransfer(selection)) return;
        var last = snapshot.Rows.LastOrDefault(row => !row.IsSystem && row.ParentPositionId is null &&
            row.SystemId == target && !moving.Contains(row.Id));
        await MoveScopedPositionBlockAsync(roots, target, last?.Id, selection);
    }
}
