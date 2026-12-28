using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A single real history inverse owns the same native monetary operand
    // and the same forward cost preview. No group, borrowed role or markup.
    private static SqlWriteChange? SummaryScalarHistoryAmount(SqlWritePreparedCommand previous,SqlWritePreparedCommand inverse)
    {
        if(previous.Intent.AtomicGroupId is not null || inverse.Intent.AtomicGroupId is not null ||
            inverse.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Field is ("qty" or "price" or "purchase_price" or "work_cost" or "work_sell")).ToArray() is not [var amount] ||
            amount.Target.Id<=0 || amount.Expected.Equals(amount.Desired))return null;
        var id=amount.Target.Id;var field=amount.Target.Field;
        var work=IsFinancialPlanningField(field);
        var map=previous.Adapter is SqlFinancialGraphCommand?"formulas":"formula_"+field;
        if(inverse.Intent.Changes.Count!=(work?1:2) || inverse.Intent.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position ||
            c.Target.Id!=id || c.Target.Field!=field && (work || c.Target.Field!=map)))return null;
        return (previous.Adapter,inverse.Adapter) switch
        {
            (SqlPurchasePriceKeyCommand forward,SqlPurchasePriceKeyCommand reverse) when
                ReferenceEquals(previous.Intent,forward.Intent) && ReferenceEquals(inverse.Intent,reverse.Intent) &&
                forward.Field==reverse.Field && SqlPositionNumericPolicy.Column(forward.Field)==field &&
                !forward.HasDisplayedGroup && !reverse.HasDisplayedGroup && forward.PositionIds.SequenceEqual([id]) &&
                reverse.PositionIds.SequenceEqual([id]) && forward.ComponentPositionIds.Length==0 && reverse.ComponentPositionIds.Length==0 &&
                (work ? forward.RequiresOwnedSummaryWorkJournalProof && reverse.RequiresOwnedSummaryWorkJournalProof :
                    forward.IsOrdinaryProtectedNumber && reverse.IsOrdinaryProtectedNumber)=>amount,
            (SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} before,SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} after) when
                ReferenceEquals(previous.Intent,before.Intent) && ReferenceEquals(inverse.Intent,after.Intent)=>amount,
            _=>null
        };
    }

    private (Action Begin,Action<PendingCellOutcome> Complete)? CaptureSummaryHistoryPreview(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,SqlWritePreparedCommand prepared)
    {
        if(!OrdinaryEstimateMoneyOwner || _visibleEstimateMode!="summary" || _summaryMode!="kp" ||
            !SummaryPriceHistoryPublished || _summaryReadOnlyShape || _summarySalePreviewOwner is not null ||
            _summaryMoneyDrafts.Count!=0 || _costTabPreviews.Count!=0 || _summaryPaintedGroups.Count!=0 ||
            _estimate is not {Locked:false} document || _costSummaryData is not {} data ||
            SummaryGrid is not {ItemsSource:{} items} grid || _scopedCursor is not {} owner ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsSameCompletedCheckpoint(owner) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true || _scopedReadNonce is not {} nonce ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch) ||
            !MatchesOwnHistoryPreviewInverse(previous,prepared) || previous.Result.Receipt is not {} receipt ||
            SummaryScalarHistoryAmount(previous.Command,prepared) is not {} amount ||
            _summaryAggregateBaseline is not {} baseline || SummaryFinancialIndex(baseline,data) is not {} seed)return null;
        var id=amount.Target.Id;var field=amount.Target.Field;
        if(!CostRowPreview.TryGetUniqueById(seed.Data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,Kids:false,NativeComponents:{Complete:true,Count:0},
                NativeReadValues:{} raw,NativeCostValues:{SupplierKnown:true} costs} ||
            native.Work && !IsFinancialPlanningField(field) || native.Fact && field is ("qty" or "purchase_price") ||
            !raw.MatchesSaleDisplay(native.Qty,native.UPrice) || !raw.MatchesSaleBefore(field,amount.Expected) ||
            !costs.MatchesBefore(field,amount.Expected))return null;
        // Use the existing mounted projection index, not the current selection
        // as a history target and not a new scan of the document on Ctrl+Z.
        var groups=_summaryPublishedKpGroups;
        var generation=_summaryViewRestoreGeneration;
        var row=groups is not null?MountedSummaryHeaders(baseline,grid,groups,generation,allowBuild:false)?.Positions.GetValueOrDefault(id):null;
        row??=grid.Items.CurrentItem as SummaryRow;
        if(row is not {Kind:"pos",IsTransport:false,HasKids:false,SupplierGroupKey:null,SupplierMixed:false,MemberIds:[var member]} ||
            row.PositionId!=id || member!=id || row.SystemId!=native.SystemId || row.Name!=native.Name || row.Unit!=native.Unit ||
            row.IsWork!=native.Work || row.IsFact!=native.Fact || row.SupplierRaw!=native.Supplier ||
            row.QtyRaw!=NumberText.QtyText(native.Qty) || row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw ||
            !SummaryRowMounted(row))return null;
        var slot=_summaryLastMountedSlot;var basis=_scopedSummaryFinancial;var numbers=_scopedSummaryNumbers;
        var plans=_scopedSummaryPlans;var observed=_summaryFeedObserved;var visit=_summaryFeedVisit;var load=_summaryLoadVersion;
        var filter=_summaryTransportFilterVersion;var options=CaptureSummaryProjectionOptions();
        var publication=CaptureSummaryPriceHistoryOwner(undo,previous);
        bool NativePublished()
        {
            if(!ReferenceEquals(numbers,_scopedSummaryNumbers) || !ReferenceEquals(basis,_scopedSummaryFinancial) ||
                !ReferenceEquals(plans,_scopedSummaryPlans))return false;
            if(previous.Command.Adapter is SqlPurchasePriceKeyCommand number)
                return number.FixtureNonce==nonce && numbers is not null &&
                    numbers.Numbers.TryGetValue((id,field),out var cell) && !cell.GroupMaterialPriceOnly &&
                    cell.Identity.ProtocolEpoch==cursor.ProtocolEpoch && cell.ContractId==_contractId &&
                    cell.Identity.SystemId==native.SystemId && cell.Identity.Name.MatchesNative(native.Name) &&
                    cell.Identity.Unit.MatchesNative(native.Unit) && number.MatchesOwnedReadback(receipt,numbers.Numbers);
            return previous.Command.Adapter is SqlFinancialGraphCommand before && prepared.Adapter is SqlFinancialGraphCommand reverse &&
                before.OwnFinancialRootValue(receipt,_scopedSession)?.Target==amount.Target && FinancialBasisCurrent(basis,cursor) &&
                basis?.FinancialRoots?.Operands.GetValueOrDefault(id) is {} operand &&
                plans?.TryGetValue(id,out var retained)==true && ReferenceEquals(retained,operand) &&
                reverse.MatchesAddressedFinancialRootHistoryPreview(basis.Original,operand) &&
                native.NativeProcurementId==operand.ProcurementId && operand.Quantity is {} qty &&
                raw.MatchesSaleBefore("qty",qty) && raw.MatchesSaleBefore("price",operand.Sale.Price) &&
                costs.MatchesBefore("purchase_price",operand.Plan.Price) && costs.MatchesBefore("cost_price",operand.Fact) &&
                operand.WorkCost is {} workCost && operand.WorkSell is {} workSell &&
                costs.MatchesBefore("work_cost",workCost) && costs.MatchesBefore("work_sell",workSell);
        }
        bool Current()=>publication() && OrdinaryEstimateMoneyOwner && _summaryMode=="kp" && !_summaryReadOnlyShape &&
            nonce==_scopedReadNonce && visit==_summaryFeedVisit && load==_summaryLoadVersion && generation==_summaryViewRestoreGeneration &&
            filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(data,_costSummaryData) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(cursor,_scopedSummaryCursor) && ReferenceEquals(observed,_summaryFeedObserved) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
            SummaryMountedAt(row,slot) && NativePublished();
        if(!Current())return null;
        Action<PendingCellOutcome>? settle=null;
        void Begin()
        {
            if(!Current() || _summarySalePreviewOwner is not null || _summaryMoneyDrafts.Count!=0 || _costTabPreviews.Count!=0)return;
            var ids=new[]{id};
            // Same row finalizer, native rate and amount formatter as Enter.
            // The one selected operand was already indexed on publication.
            var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},ids,prepared.Intent.Changes);
            if(!money.TryGetValue(id,out var post) || !Current())return;
            var column=field switch {"qty"=>"qty","price"=>"m_uprice","purchase_price"=>"m_ucost",
                "work_cost"=>"w_ucost","work_sell"=>"w_usell",_=>""};
            var text=field=="qty"?MaterialsMerge.PreparedCellText(prepared.Intent.Changes,ids,"qty"):
                PreparedSummarySingleRateText(row,ids,column,EstimateGroups.PreparedRates(ids,field,prepared.Intent.Changes,
                    financialGraph:prepared.Adapter is SqlFinancialGraphCommand),money);
            if(text is null || !Current())return;
            var image=SummaryMoneyForDisplay(row,money,prepared);
            settle=field=="qty"?BeginCostTabIdentityPreview(row,"qty",text,image):
                BeginSummaryDisplay([row],r=>r.BeginSalePricePreview(text,column,money:image),Current);
            if(settle is null || !Current()){NotifyPendingCellOutcome(settle,PendingCellOutcome.Rejected);settle=null;return;}
            // Contract price/quantity totals may need the existing background
            // formula calculator. Fixed-document rates can use the same
            // indexed one-system/missing-price/footer delta as ordinary input.
            var fixedDocument=field is "purchase_price" or "work_cost" or "work_sell";
            settle=WithSummaryAggregate(settle,prepared,money,row,deferRefresh:fixedDocument,mountedSlot:slot);
            if(!fixedDocument)return;
            bool Owns()=>Current() && _summaryMoneyDrafts.Count==1 &&
                _summaryMoneyDrafts.TryGetValue(prepared.Intent.OperationId,out var draft) && draft is {Complete:true,FixedDocument:true} &&
                ReferenceEquals(draft.DisplayWriter,prepared) && ReferenceEquals(draft.Inputs,prepared.Intent.Changes);
            var painted=false;
            if(Owns() && ScopedSummaryUnfiltered && _summarySort=="kp" && seed.Exact &&
                CaptureCrossSummaryHeader(row,options) is {} scope && scope.Delta is not null)
            {
                var next=SqlServerCostSummary.OverlaySummaryMoney(seed.Data,[money],options.MissingMask,out _,default);
                if(next is not null && PrepareCrossSummarySparse(baseline with {AmountSnapshot=seed},next,scope,null,
                    _summaryMissingIndex,null,default) is {} delta)
                    painted=Owns() && CrossSummaryHeaderCurrent(scope,grid) &&
                        PublishCrossSummaryMoney(delta.Projection,delta.Missing,delta.Labels,null,()=>Owns()&&CrossSummaryHeaderCurrent(scope,grid));
            }
            if(!painted && Owns())RefreshSummaryMoneyDrafts(baseline);
        }
        return (Begin,outcome=>NotifyPendingCellOutcome(settle,outcome));
    }
}
