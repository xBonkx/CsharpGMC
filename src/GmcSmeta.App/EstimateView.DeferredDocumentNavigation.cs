using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One exact admitted ordinary numeric FIFO, not permission to detach a
    // pending writer. The shell can retain a user navigation intent until
    // the existing authoritative receipt/readback path has made this owner clean.
    internal Func<bool>? CaptureConfirmedNumericDeparture()
    {
        if(_detached || !IsLoaded || !IsVisible || _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible ||
            !HasUnsettledCacheWrites || HasCellRecovery || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            HasActiveEstimateEdit() || HasActiveCostGridEdit() || _inlineStagesOn ||
            _doc is not {Kind:"kp",StageOf:null,StageRest:false,IsKpArchived:false,Locked:false,BaseContractId:null,CompanyId:>0} ||
            _estimate is not {Locked:false,MoneyFromStages:false} document ||
            _scopedCursor is not {IsPartial:false} cursor || _scopedReadNonce is not {} nonce ||
            _scopedCellBurst is not {StageSnapshot:null,CostTabOwner:null,DeferredFinancial:null,UnfinishedRecovery:null,
                FinancialRootBasis:{} basis,FinancialReservations:{} reservations} burst ||
            !ReferenceEquals(document,burst.Document) || !ReferenceEquals(cursor,burst.Cursor) ||
            burst.Connection!=_sqlConnectionString || burst.Nonce!=nonce ||
            _scopedQueue is not {Blocked:false} || !burst.Preparation.IsCompletedSuccessfully ||
            basis.Original.Identity is not {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,BaseContractId:null,AgreementId:null} ||
            basis.Original.Graph is not {HasCompleteNativeSnapshot:true,HasOtherContract:false} ||
            basis.Original.SummaryLink is not null || basis.FinancialRoots is not {} series ||
            burst.Accepted.Count==0 || burst.Accepted.Count!=reservations.Count)return null;
        var accepted=burst.Accepted.ToArray();
        if(!accepted.Select((a,i)=>(a.Field is ("price" or "qty" or "purchase_price") ||
            a.Field=="work_price" && !string.IsNullOrWhiteSpace(reservations[i].Input) &&
                NumberText.FormulaText(reservations[i].Input) is null) &&
            a.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph &&
            series.OwnsCommand(graph,basis.Original,a.Id,a.Field,reservations[i]) &&
            PendingOrConfirmedPrice(a)).All(x=>x))return null;
        var session=_scopedSession;var visit=_scopedEstimateVisit;var connection=_sqlConnectionString;
        return () =>
        {
            // No late accepted input, changed owner, failed/unknown outcome or
            // merely confirmed write (without its exact native publication).
            if(_detached || !IsLoaded || !IsVisible || _visibleEstimateMode!="estimate" || _scopedEstimateVisit!=visit ||
                _scopedSession!=session || _scopedReadNonce!=nonce || _sqlConnectionString!=connection ||
                _estimate?.ContractId!=document.ContractId || HasCellRecovery || _serverConflict || _scopedUnresolved is not null ||
                _saveError is not null || HasUnsettledCacheWrites || CacheReadOrWriteInProgress ||
                _estimateReadbackPublicationPending || _publishedEstimateRevision.Length==0 || _publishedEstimateRevision!=_serverRevision ||
                _scopedCursor?.IsCompletedContinuationOf(cursor)!=true || burst.Running || !burst.Preparation.IsCompletedSuccessfully ||
                !burst.Accepted.SequenceEqual(accepted,ReferenceEqualityComparer.Instance) || reservations.Count!=accepted.Length ||
                HasActiveEstimateEdit() || HasActiveCostGridEdit())return false;
            return accepted.All(a=>a.Completion.IsCompletedSuccessfully && PendingOrConfirmedPrice(a) &&
                a.Completion.Result.ScopedResult is {} result && SqlWriteReceipt.IsConfirmed(session,a.Command.Intent,result) &&
                a.ConfirmedReceipt is {} own && ReferenceEquals(result.Receipt,own) &&
                a.Command.Adapter is SqlFinancialGraphCommand graph && graph.OwnFinancialRootValue(own,session) is not null &&
                _scopedUndo.Any(step=>step.Command.Intent.OperationId==a.Command.Intent.OperationId &&
                    step.Command.Intent.RequestFingerprint==a.Command.Intent.RequestFingerprint &&
                    SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)));
        };
    }
}
