using System.Threading;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _pendingCostResumeOnAttach;

    private bool PendingCostQueueCanResume => EstimateWriteStateCurrent() &&
        Volatile.Read(ref _pendingWrites) == 1 && _cellSaveQueue.PendingCount == 0 && !_cellSaveQueue.Blocked &&
        !_serverConflict && !_saveAwaitingReadback && _saveError is null && !HasCellRecovery &&
        !_refreshing && _reloadCancellation is null && !_reloadAfterAttach && !_searchPending &&
        !HasActiveEstimateEdit() && !HasActiveCostGridEdit() && !_materialsBusy && !_summaryBusy &&
        !string.IsNullOrWhiteSpace(_serverRevision) &&
        (_visibleEstimateMode == "materials" && _costTabSavingMode == "materials" &&
            !_materialsLoading && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            _materialsData is not null && _materialsCellBaseline is not null && _materialsRevision == _serverRevision ||
         _visibleEstimateMode == "summary" && _summaryCellWorkerActive && !_summaryLoading && !_summarySearchDirty &&
            _costSummaryData is not null && _summaryCellBaseline is not null && _summaryRevision == _serverRevision);

    internal bool TryPreparePendingCostResume(MainWindow host, string connection)
    {
        if (_sqlConnectionString != connection || !ReferenceEquals(_saveClosingHost, host) ||
            !host.OwnsAcceptedCostWrite(this, _contractId, _objectId) || !PendingCostQueueCanResume) return false;
        _pendingCostResumeOnAttach = true;
        return true;
    }
}
