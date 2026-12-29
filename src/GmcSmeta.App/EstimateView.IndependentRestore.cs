using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _independentRestoreRecoveryGate;
    internal bool IndependentRestoreRecoveryGated => _independentRestoreRecoveryGate;

    // Only the settled display owner participates. No financial cursor,
    // revision, command, receipt or history stack is advanced by the shell.
    private Func<bool>? CaptureSettledRestoreOwner(SqlStandaloneTrashRestoreCommand.Original original)
    {
        if (_independentRestoreRecoveryGate || _estimate is not {} estimate || !ScopedEstimateReady(estimate) || !CanTransferDocument ||
            !MainWindow.IsKpTrashCandidate(_doc) || !_isKp ||
            original.Entry.Kind!="contract" || !original.DestinationExists || !original.RequiresProtectedIdentity ||
            original.ObjectId==_objectId || original.RootId==_contractId || original.RootId<=0 ||
            original.Contracts is not [var root] || root!=original.RootId ||
            original.Agreements.Length!=0 || original.LinkedContracts.Length!=0 ||
            original.ProcurementCount!=0 || original.HasLegacyArea || original.HasProtectedEmptyObject ||
            _scopedCursor is not {IsPartial:false} cursor || original.Epoch!=cursor.ProtocolEpoch ||
            _scopedConfirmedReadback is not null || _scopedUnresolved is not null || _scopedCellBurst is not null)
            return null;
        var undo=_scopedUndo.ToArray();
        var redo=_scopedRedo.ToArray();
        var visit=_scopedEstimateVisit;
        var nonce=_scopedReadNonce;
        var revision=_publishedEstimateRevision;
        var session=_scopedSession;
        bool SameHistory(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> actual,
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] prior) =>
            actual.Count==prior.Length && actual.Select((step,i)=>ReferenceEquals(step.Command,prior[i].Command) &&
                ReferenceEquals(step.Result,prior[i].Result)).All(same=>same);
        // RootLayout is intentionally disabled during the shell transaction.
        // Transfer readiness, not IsEnabled, owns this post-admission witness.
        return () => !_independentRestoreRecoveryGate && !_detached && IsLoaded && IsVisible && CanTransferDocument &&
            !_serverConflict && _scopedConfirmedReadback is null && _scopedUnresolved is null && _scopedCellBurst is null &&
            _scopedSession==session && _scopedReadNonce==nonce && visit==_scopedEstimateVisit &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(cursor,_scopedCursor) &&
            _serverRevision==revision && _publishedEstimateRevision==revision &&
            SameHistory(_scopedUndo,undo) && SameHistory(_scopedRedo,redo);
    }

    // Only needed if a confirmed shell restore cannot navigate to its exact
    // target. A remains mounted, so invalidate the editable publication and
    // perform the existing authoritative refresh before releasing the shell.
    // No synthetic pending receipt, no history deletion or cursor assignment.
    internal async Task RefreshAfterIndependentRestoreFailureAsync(SqlWriteFeedCursor? floor,bool keepRecoveryGate=false)
    {
        if(_scopedReadNonce is null)return;
        if(keepRecoveryGate)
        {
            _independentRestoreRecoveryGate=true;
            // Keep the entire source editor disabled even if a subsequent
            // automatic read publishes rows while the shell outcome is unknown.
            // Shell F5/menu recovery remains available; this is not an A write.
            SetCurrentValue(IsEnabledProperty,false);
        }
        _publishedEstimateRevision="";
        UpdateUndoButtons();
        try
        {
            if(floor is not null)RetainScopedEstimateReadFloor(floor);
            if(_detached || !IsLoaded)
                _reloadAfterAttach=true;
            else
                await ReloadDocumentAsync();
            if(floor is not null && !MeetsScopedEstimateReadFloor(_scopedCursor))
                _publishedEstimateRevision="";
        }
        catch(Exception ex)
        {
            SetStatus(ex.Message,true);
        }
        finally
        {
            if(keepRecoveryGate)
                _publishedEstimateRevision="";
            else if(_independentRestoreRecoveryGate)
            {
                _independentRestoreRecoveryGate=false;
                // A failed native identity check must remain read-only.
                if(!_serverConflict)SetCurrentValue(IsEnabledProperty,true);
            }
            UpdateUndoButtons();
        }
    }
}