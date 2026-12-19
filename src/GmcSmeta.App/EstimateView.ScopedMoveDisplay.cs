using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedMoveDisplay(
        EstimateDocument snapshot, EstimateDocument? preview, bool moneyPending = false, long target = 0)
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
            if (outcome != PendingCellOutcome.Rejected || !shown || !ReferenceEquals(preview, _movePreview) ||
                !ReferenceEquals(snapshot, _estimate)) return;
            _moveReadbackPending = false;
            RestoreRejectedMove();
        }
        return (Begin, Complete);
    }
}
