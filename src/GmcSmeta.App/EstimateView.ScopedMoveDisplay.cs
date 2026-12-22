using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task<bool> TryRunScopedOrderHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        var adapter = previous.Command.Adapter;
        var nonce = adapter switch
        {
            SqlPositionOrderCommand positions => positions.FixtureNonce,
            SqlSectionOrderCommand { IsSiblingOrder: true } sections => sections.FixtureNonce,
            _ => null
        };
        if (nonce is null ||
            _estimate is not { Locked: false } snapshot || _scopedStructureIdentity is not { } identity ||
            _scopedCursor is not { IsPartial: false } cursor || _inlineStagesOn ||
            _visibleEstimateMode != "estimate" || !EstimateTablePanel.IsVisible || !CanShowPendingInsert ||
            System.Windows.Window.GetWindow(this) is not { } window ||
            adapter is SqlSectionOrderCommand && (identity.Kind != "kp" || identity.StageOf is not null ||
                _scopedFeedCursor?.Version != cursor.Version))
            return false; // Preserve the existing history route for other projections.
        var steps = undo ? _scopedUndo : _scopedRedo;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var connection = _sqlConnectionString;
        bool Owner() => steps.Count != 0 && ReferenceEquals(previous.Command, steps[^1].Command) &&
            ReferenceEquals(previous.Result, steps[^1].Result) && visit == _scopedEstimateVisit &&
            session == _scopedSession && connection == _sqlConnectionString && nonce == _scopedReadNonce &&
            (adapter is not SqlSectionOrderCommand || _scopedFeedCursor?.Version == cursor.Version) &&
            identity == _scopedStructureIdentity && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedFeedKinds?.Contains(adapter.Kind) == true &&
            !_detached && IsLoaded && IsVisible && IsEnabled && ReferenceEquals(window, System.Windows.Window.GetWindow(this)) &&
            !_inlineStagesOn && _visibleEstimateMode == "estimate" &&
            EstimateTablePanel.IsVisible && CanShowPendingInsert && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        if (!Owner() || !ScopedHistoryReady(undo)) return true;
        var (prepared, preview) = await Task.Run(() =>
        {
            if (adapter is SqlPositionOrderCommand positions)
            {
                var inverse = positions.CreateInverse(session, previous.Result, Guid.NewGuid());
                return (SqlWriteExecutor.Prepare(inverse.Intent, inverse), inverse.PreviewOrder(snapshot, identity));
            }
            var sections = ((SqlSectionOrderCommand)adapter).CreateInverse(session, previous.Result, Guid.NewGuid());
            return (SqlWriteExecutor.Prepare(sections.Intent, sections), sections.PreviewSiblingOrder(snapshot, identity));
        });
        if (!Owner() || !ScopedHistoryReady(undo)) return true;
        var display = ScopedMoveDisplay(snapshot, preview, discardUncertainPreview: true);
        await SubmitScopedEstimateAsync(prepared, undo ? "Отмена" : "Повтор",
            prepared.Intent.Changes[0].Target.Field, prepared.Intent.Changes[0].Desired.Value?.ToString() ?? "",
            undo ? -1 : 1, ownerBeforeAdmission: Owner, cellOutcome: display.Complete, displayAccepted: display.Begin);
        return true;
    }

    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedMoveDisplay(
        EstimateDocument snapshot, EstimateDocument? preview, bool moneyPending = false, long target = 0,
        bool discardUncertainPreview = false)
    {
        var visit = _scopedEstimateVisit;
        var shown = false;
        void Begin()
        {
            if (preview is null || _detached || visit != _scopedEstimateVisit ||
                !ReferenceEquals(snapshot, _estimate) || !EstimateTablePanel.IsVisible) return;
            shown = true;
            _moveReadbackPending = true;
            PublishMovePreview(preview, moneyPending, target);
        }
        void Complete(PendingCellOutcome outcome)
        {
            if (!shown || !ReferenceEquals(preview, _movePreview) || !ReferenceEquals(snapshot, _estimate)) return;
            if (outcome == PendingCellOutcome.Rejected) _moveReadbackPending = false;
            else if (!discardUncertainPreview || outcome != PendingCellOutcome.Uncertain) return;
            // An unknown history write is not a rejection: keep the readback
            // barrier while returning the grid to the last confirmed rows.
            RestoreRejectedMove();
        }
        return (Begin, Complete);
    }
}
