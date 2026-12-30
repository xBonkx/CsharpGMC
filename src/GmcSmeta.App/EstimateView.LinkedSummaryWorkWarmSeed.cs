using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One ordinary confirmed linked planning head, captured before the parent
    // worker. This is a read optimization only, not an idle/editor/write lease.
    private sealed record LinkedSummaryWorkWarmOpening(LinkedSummaryWorkLane Lane,
        LinkedSummaryWorkDispatch? Active,int Completed,int HistoryCount,ScopedFinancialBasis Before,
        SqlWriteFeedCursor Floor,SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,
        IReadOnlySet<string> Kinds,string Nonce,string Connection,Guid Session,int Contract,int Visit,int OldLoadVersion);

    private sealed record LinkedSummaryWorkWarmSeed(LinkedSummaryWorkWarmOpening Opening,
        EstimateDocument Document,ScopedFinancialBasis Parent,
        SqlFinancialGraphOriginal.UnchangedSummarySource Source);

    private LinkedSummaryWorkWarmOpening? CaptureLinkedSummaryWorkWarmOpening(ScopedFinancialBasis? before,
        SqlWriteFeedCursor? floor,(SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        if(!LinkedSummaryWorkPending || _linkedSummaryWorkLane is not {} lane ||
            lane.SystemFollowing is not null || !LinkedSummaryWorkWarmSurfaceCurrent() ||
            pending is not {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsAddressedRestCopyPlanningWork:true} writer} own ||
            _scopedConfirmedReadback is not {} acknowledged || !ReferenceEquals(acknowledged.Command,own.Command) ||
            !ReferenceEquals(acknowledged.Receipt,own.Receipt) || before is null || floor is null ||
            !ReferenceEquals(before,_scopedEstimateFinancial) || !ReferenceEquals(before.Cursor,floor) ||
            !ReferenceEquals(floor,_scopedCursor) || floor.IsPartial ||
            _estimate is not {MoneyFromStages:true} oldDocument || oldDocument.ContractId!=_contractId ||
            !SummaryDisplayOwnerCurrent || _visibleEstimateMode!="summary" || !ScopedSummaryUnfiltered ||
            _summaryMode!="kp" || _summarySort!="kp" || _detached || _serverConflict ||
            _scopedUnresolved is not null || _saveError is not null || HasCellRecovery ||
            _scopedCellBurst is not null || _scopedCellReadbacks.Count!=0 || _scopedStageReadbacks.Count!=0 ||
            _scopedReadNonce is not {} nonce || _scopedFeedKinds is not {} kinds ||
            _summaryFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(writer.Kind) ||
            lane.Opening.Nonce!=nonce || lane.Opening.Session!=_scopedSession ||
            lane.Opening.Connection!=_sqlConnectionString || lane.Opening.Contract!=_contractId ||
            before.Original.Identity!=writer.Original.Identity || before.Original.FixtureNonce!=nonce ||
            !SqlLinkedFinancialGraph.Same(before.Original.Graph,writer.Original.Graph) ||
            own.Command.Intent.Changes is not [{Target:{Entity:SqlWriteEntity.Position,Field:"work_cost" or "work_sell"}}] ||
            _scopedUndo.Count==0 || !ReferenceEquals(_scopedUndo[^1].Command,own.Command) ||
            !ReferenceEquals(_scopedUndo[^1].Result.Receipt,own.Receipt) ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession,own.Command.Intent,_scopedUndo[^1].Result))
            return null;
        var active=lane.Active;
        var edit=active?.Edit??lane.Opening;
        if(edit.SingleSaleBasis is not {} tab || !ReferenceEquals(tab,_scopedSummaryFinancial) ||
            !ReferenceEquals(tab.Original,writer.Original) || !ReferenceEquals(tab.Cursor,edit.Cursor) ||
            !ReferenceEquals(edit.Cursor,_scopedSummaryCursor) || !ReferenceEquals(edit.Cursor,_summaryFeedBasis) ||
            !ReferenceEquals(edit.Owner,floor) || !ReferenceEquals(_scopedSummaryOwner,floor) ||
            !edit.Cursor.IsSameCompletedCheckpoint(floor) || !ReferenceEquals(edit.Observed,_summaryFeedObserved) ||
            !edit.Observed.IsSameCompletedCheckpoint(floor) || edit.Visit!=_summaryFeedVisit ||
            edit.LoadVersion!=_summaryLoadVersion || edit.Data is null || !ReferenceEquals(edit.Data,_costSummaryData) ||
            !SummaryRowMounted(edit.Row) || tab.Original.Identity!=before.Original.Identity || tab.Original.FixtureNonce!=nonce)
            return null;
        if(active is null ? !ReferenceEquals(lane.Command,own.Command) || !ReferenceEquals(lane.Parent,before) || lane.Completed!=0 ||
                _scopedUndo.Count!=lane.HistoryCount+1 :
            !ReferenceEquals(active.Prepared,own.Command) || !ReferenceEquals(active.Parent,before) || !ReferenceEquals(active.Tab,tab) ||
                lane.Completed>=lane.Following.Count || !ReferenceEquals(active.Tail,lane.Following[lane.Completed]) ||
                _scopedUndo.Count!=lane.HistoryCount+2+lane.Completed)return null;
        return new(lane,active,lane.Completed,_scopedUndo.Count,before,floor,own.Command,own.Receipt,
            kinds.ToHashSet(),nonce,_sqlConnectionString,_scopedSession,_contractId,edit.Visit,edit.LoadVersion);
    }

    // Only the actual full native parent in this Snapshot may offer a graph.
    // The existing warm Summary reader verifies non-position terms and roles
    // again, and may omit positions ONLY at the exact same completed checkpoint.
    private static LinkedSummaryWorkWarmSeed? PrepareLinkedSummaryWorkWarmSeed(LinkedSummaryWorkWarmOpening? opening,
        SqlConnection conn,SqlTransaction tx,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        ScopedFinancialBasis? parent,EstimateDocument document,CancellationToken token)
    {
        if(opening is not {} own)return null;
        try
        {
            if(parent is null || document.ContractId!=own.Contract || document.Locked || !document.MoneyFromStages ||
                !ReferenceEquals(parent.Cursor,checkpoint.Cursor) || checkpoint.HistoryLost ||
                checkpoint.MinimumValidVersion>own.Floor.Version || !checkpoint.EnabledKinds.SetEquals(own.Kinds) ||
                !checkpoint.Cursor.IsCompletedContinuationOf(own.Floor) || checkpoint.Cursor.Version<=own.Floor.Version ||
                !checkpoint.IsLinkedReadIn(tx) || !parent.Original.IsLinkedReadIn(tx) ||
                !SqlFinancialGraphOriginal.SupportsWarmNativeSummary(parent.Original) ||
                parent.Original.Identity!=own.Before.Original.Identity || parent.Original.FixtureNonce!=own.Nonce ||
                own.Command.Adapter is not SqlFinancialGraphCommand {IsAddressedRestCopyPlanningWork:true} writer ||
                !writer.MatchesReadback(parent.Original) || !SqlLinkedFinancialGraph.Same(writer.ExpectedGraph,parent.Original.Graph))
                return null;
            var page=checkpoint.Window is {} window && window.HasValidContinuationFrom(own.Floor)
                ? window : SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,own.Floor,token:token);
            if(!page.Cursor.IsSameCompletedCheckpoint(checkpoint.Cursor) ||
                !page.ProvesCellWrites(own.Floor,[own.Receipt],exactFifo:true))return null;
            var source=new SqlFinancialGraphOriginal.UnchangedSummarySource(parent.Original,parent.Cursor,own.Kinds);
            StartupTrace.Mark("linked_summary_work_warm_native_seed_exact");
            return new(own,document,parent,source);
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlWriteDependencyException or
            System.IO.InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;}
    }

    private bool LinkedSummaryWorkWarmSurfaceCurrent()=>IsLoaded && IsVisible && SummaryPanel is {IsVisible:true} &&
        System.Windows.Window.GetWindow(this) is MainWindow shell && shell.IsCurrentEstimatePage(_contractId,_objectId,this);

    private bool LinkedSummaryWorkWarmSeedCurrent(LinkedSummaryWorkWarmSeed seed,EstimateDocument? document,
        SqlWriteFeedCursor? owner)
    {
        var o=seed.Opening;var lane=o.Lane;
        // The ordinary head may complete its local Submit await while the
        // Summary worker is still running. No NEW head may have been admitted.
        bool sameHead=lane.Completed==o.Completed && ReferenceEquals(lane.Active,o.Active) ||
            o.Active is not null && lane.Completed==o.Completed+1 && lane.Active is null;
        return sameHead && ReferenceEquals(_linkedSummaryWorkLane,lane) && LinkedSummaryWorkPending && lane.SystemFollowing is null &&
            LinkedSummaryWorkWarmSurfaceCurrent() && _summaryFeedVisit==o.Visit && _summaryLoadVersion>o.OldLoadVersion &&
            ReferenceEquals(seed.Document,document) && ReferenceEquals(document,_estimate) &&
            ReferenceEquals(seed.Parent,_scopedEstimateFinancial) &&
            ReferenceEquals(seed.Parent.Cursor,owner) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(owner,_scopedIdentityCursor) && _scopedFeedKinds?.SetEquals(o.Kinds)==true &&
            _contractId==o.Contract && _scopedSession==o.Session && _scopedReadNonce==o.Nonce &&
            _sqlConnectionString==o.Connection && !_detached && !_serverConflict && _scopedUnresolved is null &&
            _saveError is null && !HasCellRecovery && _scopedCellBurst is null &&
            _visibleEstimateMode=="summary" && _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
            !HasActiveEstimateEdit() && !HasActiveCostGridEdit() &&
            _scopedUndo.Count==o.HistoryCount && _scopedUndo.Count!=0 &&
            ReferenceEquals(_scopedUndo[^1].Command,o.Command) &&
            ReferenceEquals(_scopedUndo[^1].Result.Receipt,o.Receipt) &&
            SqlWriteReceipt.IsConfirmed(o.Session,o.Command.Intent,_scopedUndo[^1].Result) &&
            (_scopedConfirmedReadback is null || _scopedConfirmedReadback is {} r &&
                ReferenceEquals(r.Command,o.Command) && ReferenceEquals(r.Receipt,o.Receipt));
    }
}
