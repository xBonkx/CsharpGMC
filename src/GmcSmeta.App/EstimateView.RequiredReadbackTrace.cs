using GmcSmeta.Core;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Opt-in diagnostic only. Fixed phase names, mode and bit/count evidence;
    // never emit document IDs, operation IDs, values, messages or credentials.
    // Repeated unchanged watchdog blockers are coalesced.
    private string? _lastRequiredReadbackBlock;
    private bool RequiredReadbackTraceEnabled => (StartupTrace.Enabled || StartupTrace.LiveInputEnabled) && _scopedReadNonce is not null &&
        (_saveAwaitingReadback || _scopedConfirmedReadback is not null ||
            _scopedCellReadbacks.Count != 0 || _scopedStageReadbacks.Count != 0 || _scopedUnresolved is not null);

    private void TraceRequiredReadback(string phase,bool forced=false,bool coalesce=false)
    {
        if(!(StartupTrace.Enabled || StartupTrace.LiveInputEnabled) || !forced && !RequiredReadbackTraceEnabled)return;
        try
        {
            uint flags=0;
            void B(int bit,bool value){if(value)flags|=1u<<bit;}
            B(0,_saveAwaitingReadback); B(1,_serverConflict); B(2,_saveError is not null);
            B(3,_scopedUnresolved is not null); B(4,_refreshing); B(5,_reloadCancellation is not null);
            B(6,System.Threading.Volatile.Read(ref _pendingWrites)>0); B(7,_scopedWritePending);
            B(8,_reloadTimer.IsEnabled); B(9,HasActiveEstimateEdit()); B(10,HasActiveCostGridEdit());
            B(11,_scopedConfirmedReadback is not null); B(12,_scopedCellReadbacks.Count!=0);
            B(13,_estimateReadbackPublicationPending); B(14,_scopedCellBurst?.Running==true); B(15,_inputReadback is not null);
            B(16,GridEditInteraction.EditingCellContent(EstimateGrid) is not null);
            B(17,GridEditInteraction.HasPendingEdit(EstimateGrid)); B(18,_scopedQueue?.Blocked==true);
            B(19,_scopedStageReadbacks.Count!=0); B(20,_stageReadbackRequired); B(21,_detached);
            B(22,_inlineStagesOn); B(23,_scopedFeedCursor?.Version!=_scopedCursor?.Version);
            B(24,ScopedQueuePending!=0); B(25,_scopedCellBurst?.SupersededOwnRead is not null);
            B(26,DeferredFinancialPending); B(27,_reloadAfterAttach);
            var mode=_visibleEstimateMode is "estimate" or "materials" or "summary" or "totals"?_visibleEstimateMode:"other";
            var diagnostic=$"p0_readback_{phase}_{mode}_flags{flags:X8}_accepted{_scopedCellBurst?.Accepted.Count??0}_receipts{_scopedCellReadbacks.Count}_next{_scopedCellBurst?.Next??0}_pending{_scopedCellBurst?.Pending.Count??0}";
            if(phase=="timer_editor" && mode=="materials")diagnostic+=MaterialsReadbackEditorDiagnostic();
            if(coalesce && _lastRequiredReadbackBlock==diagnostic)return;
            _lastRequiredReadbackBlock=coalesce?diagnostic:null;
            StartupTrace.Mark(diagnostic);
            StartupTrace.LiveMark(diagnostic);
        }
        catch(Exception)
        {
            // Diagnostics may never change editor, refresh or persistence behavior.
        }
    }
}
