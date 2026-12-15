using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedPositionTransfer(IReadOnlyList<EditableEstimateRow> selection, bool allowAreaSummary = false) =>
        _scopedReadNonce is not null &&
        _scopedFeedKinds?.Contains(SqlPositionTransferCommand.FixtureKind) == true &&
        _estimate is { MoneyFromStages: false } snapshot && !_inlineStagesOn &&
        _scopedStructureIdentity is { } identity && SqlPositionTransferOriginal.SupportsOwner(identity) &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady && CommandSelectionCurrent(selection, allowAreaSummary) &&
        selection.Count > 0 && selection.All(row => !row.IsSystem && row.Id > 0);

    // The picker pumps the dispatcher. Pin the displayed and observed feeds,
    // the same editor/window, and the exact selected rows, not their IDs alone.
    private Func<bool>? CaptureScopedPositionTransferOwner(EditableEstimateRow[] selection, bool allowAreaSummary = false)
    {
        if (!CanStartScopedPositionTransfer(selection, allowAreaSummary) || _estimate is not { } snapshot ||
            _scopedCursor is not { IsPartial: false } cursor || _scopedReadNonce is not { } nonce ||
            _scopedStructureIdentity is not { } identity || Window.GetWindow(this) is not { } window)
            return null;
        var observed = _scopedFeedCursor;
        if (observed is not null && !observed.IsCompletedContinuationOf(cursor)) return null;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        return () => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) &&
            session == _scopedSession && nonce == _scopedReadNonce &&
            connection == _sqlConnectionString && identity == _scopedStructureIdentity &&
            ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(observed, _scopedFeedCursor) &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady &&
            ReferenceEquals(snapshot, _estimate) && CommandSelectionCurrent(selection, allowAreaSummary);
    }

    private async Task MoveScopedPositionBlockAsync(long[] roots, long target, long? after,
        EditableEstimateRow[] selection, Func<bool>? ownerCurrent = null, bool allowAreaSummary = false)
    {
        ownerCurrent ??= CaptureScopedPositionTransferOwner(selection, allowAreaSummary);
        if (ownerCurrent is null || !ownerCurrent() || _estimate is not { } snapshot) return;
        try
        {
            if (!selection.Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).ToHashSet().SetEquals(roots))
                throw new SqlWriteDependencyException("Выделение изменилось. Повторите перенос.");
            var original = SqlPositionTransferOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot);
            var command = SqlPositionTransferCommand.CreateOwnedSchema32(_scopedReadNonce!, original,
                Guid.NewGuid(), _scopedSession, Guid.NewGuid(), roots, target, after);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            if (!ownerCurrent() || !CanStartScopedPositionTransfer(selection, allowAreaSummary))
                throw new SqlWriteDependencyException("Перенос не отправлен: смета или выделение изменились.");
            await SubmitScopedEstimateAsync(prepared,
                "Перенос позиций", "system_id", string.Join(", ", selection.Select(row => row.Name)),
                recoveryPositions: roots, ownerBeforeAdmission: ownerCurrent);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    private async Task MoveScopedPositionsFromPickerAsync()
    {
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || _estimate is not { } snapshot) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (CaptureScopedPositionTransferOwner(selection) is not { } ownerCurrent) return;
        var roots = selection.OrderBy(row => row.SortKey)
            .Select(row => (long)(row.Source.ParentPositionId ?? row.Id)).Distinct().ToArray();
        var moving = roots.ToHashSet();
        var sources = snapshot.Rows.Where(row => !row.IsSystem && moving.Contains(row.Id))
            .Select(row => row.SystemId).ToHashSet();
        var targets = snapshot.Rows.Where(row => row.IsSystem && (sources.Count != 1 || !sources.Contains(row.SystemId)))
            .Select(row => ((long)row.SystemId, row.Name)).ToArray();
        if (targets.Length == 0) return;
        var picker = new SectionPickerDialog(targets) { Owner = Window.GetWindow(this) };
        // Reject hide/show or detach/reattach even if the same editor and rows
        // are back by the time the dialog returns.
        var hidden = false;
        void TrackVisibility(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (!IsVisible) hidden = true;
        }
        void TrackUnload(object sender, RoutedEventArgs args) => hidden = true;
        Task submission;
        IsVisibleChanged += TrackVisibility;
        Unloaded += TrackUnload;
        try
        {
            if (picker.ShowDialog() != true || picker.SelectedSectionId is not long target ||
                !targets.Any(item => item.Item1 == target)) return;
            if (hidden || !ownerCurrent() || !CanStartScopedPositionTransfer(selection))
            {
                if (IsLoaded && IsVisible && !_detached)
                    SetStatus("Перенос не отправлен: смета или выделение изменились.", true);
                return;
            }
            var last = snapshot.Rows.LastOrDefault(row => !row.IsSystem && row.ParentPositionId is null &&
                row.SystemId == target && !moving.Contains(row.Id));
            // The async call crosses the FIFO admission boundary synchronously.
            // Keep the modal visit guard through that boundary, not the receipt.
            submission = MoveScopedPositionBlockAsync(roots, target, last?.Id, selection,
                () => !hidden && ownerCurrent());
        }
        finally
        {
            Unloaded -= TrackUnload;
            IsVisibleChanged -= TrackVisibility;
        }
        await submission;
    }
}
