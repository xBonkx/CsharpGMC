using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Admission still requires the active page. Only already accepted immutable queue entries
    // may outlive navigation; their SQL writers retain the original CAS/permission checks.
    private bool AcceptedCostWriteCurrent(int contract, string connection, UndoManager? undo) =>
        _scopedReadNonce is null && _contractId == contract && _sqlConnectionString == connection && EstimateWriteStateCurrent() &&
        ReferenceEquals(undo, MainWindow.Undo) && _saveClosingHost is MainWindow host &&
        host.OwnsAcceptedCostWrite(this, contract, _objectId);

    private void DetachConfirmedCostCloseGuard()
    {
        // A retired page may later become stale because a colleague changed another document.
        // Once all accepted input is confirmed, that stale read alone is not unsaved user input.
        // Genuine drafts, failed/unknown writes and recovery keep their existing window guard.
        if (!HasUnsettledCacheWrites && !HasCellRecovery &&
            !HasActiveEstimateEdit() && !HasActiveCostGridEdit())
            DetachSaveCloseGuard(force: true);
    }

    private void ResumeCostViewAfterSave(string savedMode)
    {
        if (_detached || _visibleEstimateMode == savedMode || HasUnsettledCacheWrites) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_detached || HasUnsettledCacheWrites || !ActiveEstimateWriter()) return;
            switch (_visibleEstimateMode)
            {
                case "materials": _ = LoadMaterialsAsync(); break;
                case "summary": _ = LoadCostSummaryAsync(); break;
                case "totals": _ = LoadCostTotalsAsync(); break;
                case "estimate":
                    FlushCostTabDocumentReadback("estimate");
                    if (_summaryDocumentReadbackPending)
                    {
                        _summaryDocumentReadbackPending = false;
                        RequestRefresh();
                    }
                    break;
            }
        }));
    }
}
