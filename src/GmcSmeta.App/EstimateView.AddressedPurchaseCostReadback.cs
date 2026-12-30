using System.IO;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // These are captured view owners, never an alternative SQL receipt reader.
    // The parent worker must attach this result ONLY when its addressed native
    // readback proved the complete own-only checkpoint (not a full-read match).
    private sealed record AddressedMaterialsSeed(ScopedMaterialsSnapshot Original,
        MaterialsProjectionOptions Options, MaterialsPreparationCounts Counts, long PreviewClock,
        CostTabIdentityPreview[]? IdentityReadback,MaterialsSupplierPublication? SupplierPublication=null,
        MaterialsVisibleRows? SupplierRows=null);
    private sealed record AddressedSummarySeed(OwnedSummarySnapshot Original,
        SummaryProjectionOptions Options, SummaryPreparationCache Cache, CostTabIdentityPreview[]? IdentityReadback);
    private sealed record AddressedCostRead(ScopedFinancialBasis Parent, CellReadback Readback,
        ScopedFinancialBasis Tab, IReadOnlySet<string> Kinds, Guid Session, Func<bool> ViewCurrent,
        AddressedMaterialsSeed? Materials = null, AddressedSummarySeed? Summary = null, bool CrossTab = false,
        bool SummarySameQuantityHistory=false,Func<bool>? BeginSummarySameQuantityPublication=null);
    private sealed record AddressedCostReadback(AddressedCostRead Source, ScopedFinancialBasis Parent,
        ScopedMaterialsSnapshot? Materials = null, MaterialsPreparedProjection? MaterialsProjection = null,
        OwnedSummarySnapshot? Summary = null, PreparedSummaryProjection? SummaryProjection = null);

    // Used by the parent exact-prefix collector; the common FIFO and receipt
    // barriers still provide the actual per-operation admission.
    private bool CostAddressedPurchaseOwnerCurrent(ScopedCellBurst burst,bool financialPlanSeries=false,PassiveFinancialRoot? cross=null)
    {
        if ((!financialPlanSeries && !burst.AddressedPurchaseLane || financialPlanSeries &&
             (burst.FinancialRootBasis is null || burst.AddressedPurchaseLane)) ||
            (cross is null ? burst.CostTabOwner?.Invoke()!=true :
                !financialPlanSeries || burst.CostTabOwner is not null || !ReferenceEquals(_financialRootPassive,cross) ||
                !ReferenceEquals(cross.Burst,burst) || cross.Target.Mode!=_visibleEstimateMode) ||
            burst.Arrival is not null || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            _scopedEstimateFinancial is not {} parent || !ReferenceEquals(parent.Cursor,burst.Cursor))
        { StartupTrace.Mark("addressed_cost_prefix_owner_refused"); return false; }
        bool summary=_visibleEstimateMode=="summary";
        if (!summary && _visibleEstimateMode!="materials") return false;
        var basis=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        var seen=summary?_summaryFeedObserved:_materialsFeedObserved;
        var kinds=summary?_summaryFeedKinds:_materialsFeedKinds;
        if(basis is null || cursor is null || seen is null ||
            financialPlanSeries && !ReferenceEquals(basis,cross?.Target.Basis??burst.FinancialRootBasis))
        { StartupTrace.Mark("addressed_cost_prefix_native_missing"); return false; }
        if(!ReferenceEquals(cursor,basis.Cursor) || !cursor.IsCompletedContinuationOf(burst.Cursor) || cursor.Version!=burst.Cursor.Version)
        { StartupTrace.Mark("addressed_cost_prefix_cursor_refused"); return false; }
        if(!seen.IsCompletedContinuationOf(cursor) || seen.Version!=cursor.Version)
        { StartupTrace.Mark("addressed_cost_prefix_observed_refused"); return false; }
        if(!ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) || kinds is null || _scopedFeedKinds?.SetEquals(kinds)!=true)
        { StartupTrace.Mark("addressed_cost_prefix_feed_refused"); return false; }
        if(basis.Original.Identity!=parent.Original.Identity || basis.Original.FixtureNonce!=parent.Original.FixtureNonce ||
            summary && !ReferenceEquals(_scopedSummaryOwner,burst.Cursor))
        { StartupTrace.Mark("addressed_cost_prefix_identity_refused"); return false; }
        StartupTrace.Mark("addressed_cost_prefix_exact"); return true;
    }

    // The active warm handoff retains the KP as the sole writer. Freeze
    // the whole confirmed reservation prefix from that exact source/target
    // visit, never a passive or predicted cursor.
    private PassiveFinancialRoot? CaptureConfirmedCrossCostOwner(ScopedCellBurst burst,CellReadback read,
        ScopedFinancialBasis parent,SqlWriteFeedCursor floor)
    {
        if(burst.CostTabOwner is not null || _financialRootPassive is not
            {Active:true,Sealed:false,Paint:not null,Prefix:{} prefix,TargetWriterOwner:not null} cross ||
            !ReferenceEquals(cross.Burst,burst) || cross.Session!=_scopedSession ||
            cross.Target.Mode!=_visibleEstimateMode || !cross.Current ||
            !ReferenceEquals(parent,burst.FinancialRootBasis) ||
            !ReferenceEquals(parent.Original,read.FinancialRootOriginal) ||
            !ReferenceEquals(burst.Cursor,floor) || !ReferenceEquals(burst.Document,read.Document) ||
            !CrossFinancialReservationPrefix(burst,prefix,cross.Target.Mode) ||
            prefix.Field is not ("price" or "qty") ||
            burst.FinancialReservations is not {Count:>=2} tickets || read.Writes.Length!=tickets.Count ||
            burst.Accepted.Count!=tickets.Count || !ExactFinancialRootPrefix(burst))return null;
        for(int i=0;i<tickets.Count;i++)
        {
            var accepted=burst.Accepted[i];var ticket=tickets[i];
            if(accepted.Id!=ticket.Position || accepted.Field!=ticket.Field ||
                !ReferenceEquals(read.Writes[i].Adapter,accepted.Command.Adapter) ||
                !ReferenceEquals(read.Writes[i].Receipt,accepted.ConfirmedReceipt))return null;
        }
        return cross;
    }

    // Freeze ONLY the currently mounted cost table. The other tabs retain their
    // ordinary invalidation rules; a tab/filter/visit change falls back to SQL.
    private AddressedCostRead? CaptureAddressedCostRead(CellReadback? readback,
        ScopedFinancialBasis? parent, SqlWriteFeedCursor? floor)
    {
        if(readback is not {} read || parent is null || floor is null ||
            !ReferenceEquals(parent.Cursor,floor) || _scopedCellBurst is not {} burst || read.Writes.Length==0)
            return null;
        bool financialPlanSeries=read.FinancialRootOriginal is not null;
        static bool Label((ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt) w)=>w.Adapter is SqlEstimateIdentityCommand &&
            w.Receipt.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"name" or "unit"}}];
        bool labelSeries=financialPlanSeries && read.FinancialIdentitySource is not null && read.Writes.Any(Label) &&
            read.Writes.All(w=>Label(w)||w.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true});
        bool labelOnly=labelSeries && read.Writes.All(Label);
        var cross=financialPlanSeries&&!labelSeries?CaptureConfirmedCrossCostOwner(burst,read,parent,floor):null;
        bool financialWork=financialPlanSeries && read.Writes.Any(w=>w.Adapter is SqlFinancialGraphCommand root &&
            root.OwnFinancialRootValue(w.Receipt,_scopedSession) is {Target.Field:"work_cost" or "work_sell"});
        // Internal work rates leave the parent's contractual amounts intact.
        // Both local and warm Summary use the same selected native row packet
        // after their exact ordered financial receipt prefix has been proved.
        if(financialWork && _visibleEstimateMode!="summary")return null;
        if(!CostAddressedPurchaseOwnerCurrent(burst,financialPlanSeries,cross) ||
            (financialPlanSeries ? !ReferenceEquals(read.FinancialRootOriginal,burst.FinancialRootBasis?.Original) ||
                read.Writes.Where(w=>!labelSeries || !Label(w)).Any(w=>w.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} root ?
                    root.OwnFinancialRootValue(w.Receipt,_scopedSession) is not {Target.Field:"purchase_price" or "price" or "qty" or "work_cost" or "work_sell"} :
                    cross is not null || _visibleEstimateMode!="materials" || w.Adapter is not SqlSchema32NoteCommand {IsSingleMaterialNote:true} ||
                    read.FinancialNoteOriginals?.ContainsKey(w.Receipt.Changes[0].Target.Id)!=true)
                : read.Writes.Any(w=>w.Adapter is not SqlFinancialGraphCommand {IsAddressedPurchase:true})))return null;
        var nonce=_scopedReadNonce; var contract=_contractId; var connection=_sqlConnectionString; var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && session==_scopedSession &&
            connection==_sqlConnectionString && !_serverConflict && _scopedUnresolved is null;
        return CaptureAddressedMaterialsRead(parent,read,session,Owner,cross:cross is not null,labelOnly:labelOnly) ??
            CaptureAddressedSummaryRead(parent,read,floor,session,Owner,cross:cross is not null,financialWork:financialWork,labelOnly:labelOnly);
    }

    // Current mounted owner only: own work history (Summary), or one
    // literal independent purchase or sale price history (Materials or Summary).
    // No forward reservation or historical graph is borrowed.
    private AddressedCostRead? CaptureConfirmedSelectedHistoryRead(ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        if(pending is not {HistoryOwnerCurrent:true} own || _scopedCellBurst is not null ||
            _scopedCellReadbacks.Count!=0 || _scopedStageReadbacks.Count!=0 ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not >0 ||
            floor is not {IsPartial:false} || !ReferenceEquals(floor,_scopedCursor) ||
            parent is not {FinancialRoots:not null} || !ReferenceEquals(parent.Cursor,floor) ||
            _scopedEstimateIdentity?.Owner!=parent.Original.Identity || _scopedCells is not {} cells ||
            _estimate is not {Locked:false} document || document.MoneyFromStages)return null;
        var writer=own.Command.Adapter;var graph=writer as SqlFinancialGraphCommand;var markup=writer as SqlPurchasePriceKeyCommand;
        if(_visibleEstimateMode=="summary" && _summaryMode=="same" && graph?.OwnFinancialSummarySameQuantityHistoryValue(own.Receipt,_scopedSession) is not null)
            return CaptureConfirmedSummarySameQuantityHistory(parent,floor,own.Command,own.Receipt,document,cells);
        if(markup is {} group && group.MatchesCompanySystemWorkSparseHistoryReceipt(own.Receipt,_scopedSession))
            return CaptureConfirmedCompanyWorkGroupHistory(parent,floor,own.Command,own.Receipt,group,document,cells);
        bool physical=markup is {IsCompanyPhysicalMarkupSparseReadback:true} && ReferenceEquals(own.Command.Intent,markup.Intent) &&
            markup.MatchesCompanySystemWorkSparseReceipt(own.Receipt,_scopedSession);
        var change=physical && own.Receipt.Changes is [var actual] ? actual :
            graph is not null && ReferenceEquals(own.Command.Intent,graph.Intent)?graph.OwnFinancialSelectedHistoryValue(own.Receipt,_scopedSession):null;
        if(change is null)return null;
        var identity=physical?_scopedEstimateIdentity:null;
        if(physical && (!ReferenceEquals(floor,_scopedIdentityCursor) || identity is not {EstimateCells:true} ||
            identity.Owner!=_scopedStructureIdentity || identity.Nonce!=_scopedReadNonce || change.Target.Field!="work_sell" ||
            _scopedConfirmedReadback is not {} confirmed || !ReferenceEquals(confirmed.Command,own.Command) ||
            !ReferenceEquals(confirmed.Receipt,own.Receipt) || !_saveAwaitingReadback || _scopedWritePending || _serverConflict ||
            _scopedUnresolved is not null || _saveError is not null || ScopedQueuePending!=0 || ScopedQueueBlocked || _stageReadbackRequired))return null;
        bool summary=_visibleEstimateMode=="summary";
        bool work=IsFinancialPlanningField(change.Target.Field);
        // Same may retain ONE selected literal sale inverse; the full native
        // singleton/group key, owner and actual receipt are checked below.
        bool sameSaleHistory=!summary && _materialsMode=="same";
        if(summary ? _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent :
            physical || work || _visibleEstimateMode!="materials" || (!sameSaleHistory && (_materialsMode!="kp" || _materialsSort!="kp")) ||
            ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null})return null;
        var tab=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        var observed=summary?_summaryFeedObserved:_materialsFeedObserved;
        var tabKinds=summary?_summaryFeedKinds:_materialsFeedKinds;
        if(tab is not {FinancialRoots:not null} || cursor is null || !ReferenceEquals(cursor,tab.Cursor) ||
            !ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) || !cursor.IsSameCompletedCheckpoint(floor) ||
            observed?.IsSameCompletedCheckpoint(floor)!=true || summary && !ReferenceEquals(_scopedSummaryOwner,floor) ||
            _scopedFeedKinds is not {} kinds || tabKinds?.SetEquals(kinds)!=true || !kinds.Contains(writer.Kind) ||
            parent.Original.Identity!=tab.Original.Identity || (physical?markup!.IndependentGroupOwner:graph!.Original.Identity)!=parent.Original.Identity ||
            own.Command.FixtureNonce!=parent.Original.FixtureNonce || own.Command.FixtureNonce!=tab.Original.FixtureNonce ||
            !physical && (!parent.FinancialRoots.Operands.ContainsKey(change.Target.Id) || !tab.FinancialRoots.Operands.ContainsKey(change.Target.Id)))
            return null;
        var sameOwner=sameSaleHistory?CaptureSameSingletonSaleHistoryOwner(parent,tab,floor,own.Command,own.Receipt):null;
        if(sameSaleHistory && sameOwner is null)return null;
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null &&
            (sameOwner is null || sameOwner()) &&
            (!physical || _scopedConfirmedReadback is {HistoryOwnerCurrent:true} current && ReferenceEquals(current.Command,own.Command) &&
                ReferenceEquals(current.Receipt,own.Receipt) && _saveAwaitingReadback);
        var read=new CellReadback(document,cells,[(writer,own.Receipt)],FinancialRootOriginal:physical?null:tab.Original,FinancialIdentitySource:identity);
        return summary?CaptureAddressedSummaryRead(parent,read,floor,session,Owner,financialWork:work):
            sameOwner is not null?CaptureAddressedMaterialsRead(parent,read,session,Owner,sameSingletonSaleHistory:true):
            CaptureAddressedMaterialsRead(parent,read,session,Owner);
    }

    // Real selected group history, not a manufactured burst or a scalar
    // capability. Capture the ordinary mounted owner and the actual confirmed
    // inverse receipt, then reuse the existing complete company group native reader.
    private AddressedCostRead? CaptureConfirmedCompanyWorkGroupHistory(ScopedFinancialBasis parent,SqlWriteFeedCursor floor,
        SqlWritePreparedCommand prepared,SqlWriteReceipt receipt,SqlPurchasePriceKeyCommand group,EstimateDocument document,ScopedCells cells)
    {
        if(!ReferenceEquals(prepared.Adapter,group) || !ReferenceEquals(prepared.Intent,group.Intent) ||
            !group.MatchesCompanySystemWorkSparseHistoryReceipt(receipt,_scopedSession) ||
            _scopedConfirmedReadback is not {HistoryOwnerCurrent:true} pending ||
            !ReferenceEquals(pending.Command,prepared) || !ReferenceEquals(pending.Receipt,receipt) ||
            _scopedRedo.Count==0 || !ReferenceEquals(_scopedRedo[^1].Command,prepared) ||
            !ReferenceEquals(_scopedRedo[^1].Result.Receipt,receipt) ||
            !_saveAwaitingReadback || _scopedWritePending || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            ScopedQueuePending!=0 || ScopedQueueBlocked || _stageReadbackRequired ||
            _visibleEstimateMode!="summary" || _summaryMode is not ("kp" or "same") || _summarySort!="kp" ||
            !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            !ReferenceEquals(floor,_scopedIdentityCursor) || identity.Owner!=_scopedStructureIdentity ||
            identity.Owner!=parent.Original.Identity || identity.Owner!=group.IndependentGroupOwner ||
            identity.Nonce!=_scopedReadNonce || !group.MatchesCompanySystemWorkSparseSelector(identity) ||
            _scopedSummaryFinancial is not {FinancialRoots:not null} tab ||
            _scopedSummaryCursor is not {} cursor || !ReferenceEquals(cursor,tab.Cursor) ||
            !ReferenceEquals(cursor,_summaryFeedBasis) || !cursor.IsSameCompletedCheckpoint(floor) ||
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)!=true || !ReferenceEquals(_scopedSummaryOwner,floor) ||
            _scopedFeedKinds is not {} kinds || _summaryFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(group.Kind) ||
            parent.Original.Identity!=tab.Original.Identity || prepared.FixtureNonce!=parent.Original.FixtureNonce ||
            prepared.FixtureNonce!=tab.Original.FixtureNonce ||
            receipt.Changes.Any(d=>!parent.Original.Graph.Cells.TryGetValue(d.Target,out var parentValue) ||
                !tab.Original.Graph.Cells.TryGetValue(d.Target,out var tabValue) ||
                !parentValue.Equals(d.Before) || !tabValue.Equals(d.Before)))return null;

        var ids=group.PositionIds.ToArray();
        var rows=SummaryGrid.Items.OfType<SummaryRow>().Where(row=>
            SummaryGroupKey(row,_summaryMode) is {} key &&
            group.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,row.MemberIds,ids,key.Supplier)).Take(2).ToArray();
        if(rows is not [var selected] || !SummaryRowMounted(selected))return null;
        var mountedIds=selected.MemberIds.ToArray();
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null && _saveAwaitingReadback &&
            _scopedConfirmedReadback is {HistoryOwnerCurrent:true} current &&
            ReferenceEquals(current.Command,prepared) && ReferenceEquals(current.Receipt,receipt) &&
            _scopedRedo.Count!=0 && ReferenceEquals(_scopedRedo[^1].Command,prepared) &&
            ReferenceEquals(_scopedRedo[^1].Result.Receipt,receipt) &&
            selected.MemberIds.AsSpan().SequenceEqual(mountedIds) && SummaryRowMounted(selected);
        var read=new CellReadback(document,cells,[(group,receipt)],FinancialIdentitySource:identity,SummaryGroupWork:true,
            GroupSource:new(tab,identity,"summary"));
        return CaptureAddressedSummaryRead(parent,read,floor,session,Owner,financialWork:true,groupOnly:true);
    }

    private AddressedCostRead? CaptureAddressedMaterialsRead(ScopedFinancialBasis parent,CellReadback read,
        Guid session,Func<bool> Owner,bool cross=false,bool procurement=false,MaterialsSupplierPublication? supplierPublication=null,bool labelOnly=false,bool groupOnly=false,
        bool sameSingletonSaleHistory=false,EstimateGroupLabelRead? groupLabel=null)
    {
        var mode=_materialsMode;
        // The Same offer is label-only and has no group/scalar promotion.
        // A standalone estimate group has one exact receipt. Otherwise each
        // physical receipt must still match its own existing FIFO slot.
        var exactSameLabels=labelOnly && !cross && mode=="same" && _materialsSort=="kp" &&
            ExportFilter() is {NoCost:false,NoPrice:false,SystemId:null} labelFilter && string.IsNullOrWhiteSpace(labelFilter.Query) &&
            ReferenceEquals(read.FinancialIdentitySource,_scopedEstimateIdentity) &&
            (groupLabel is not null ?
                _scopedCellBurst is null && ReferenceEquals(groupLabel.Identity,read.FinancialIdentitySource) &&
                read.Writes is [(SqlEstimateIdentityCommand command,var receipt)] &&
                ReferenceEquals(command,groupLabel.Command) && ReferenceEquals(receipt,groupLabel.Receipt) :
            _scopedCellBurst is {FinancialReservations.Count:0,GroupLane:null,FinancialTextReservations:{} labels} &&
            labels.Count==read.Writes.Length && labels.Count>0 && read.Writes.All(w=>
                w.Adapter is SqlEstimateIdentityCommand && w.Receipt.Changes is [var change] &&
                change.Target is {Entity:SqlWriteEntity.Position,Field:"name" or "unit"} &&
                labels.TryGetValue((change.Target.Id,change.Target.Field),out var owned) &&
                ReferenceEquals(w.Adapter,owned.Command.Adapter) && owned.Command.Intent.OperationId==w.Receipt.OperationId));
        if(_visibleEstimateMode=="materials" && (procurement || groupOnly ? mode is ("kp" or "same" or "sup" or "sup_same") :
            labelOnly ? mode is ("kp" or "sup") || exactSameLabels : sameSingletonSaleHistory ? mode=="same" : mode=="kp") &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            ReferenceEquals(_materialsSupplierPublication,supplierPublication) && _materialsRevision==_serverRevision &&
            _materialsData is {Locked:false} data && _scopedMaterialsFinancial is {} tab &&
            _scopedMaterialsCursor is {} cursor && _materialsFeedKinds is {} kinds &&
            MaterialsGrid is {} grid && !HasGridEdit(grid))
        {
            var supplier=_scopedMaterialsSupplier; var markup=_scopedMaterialsMarkup; var palette=_scopedMaterialsPalette;
            if((supplier is not null && !ReferenceEquals(supplier.Cursor,cursor)) ||
                (supplier?.InvoiceFact is {} invoice && !ReferenceEquals(invoice.Cursor,cursor)) ||
                !ReferenceEquals(supplier?.InvoiceFact,_scopedMaterialsInvoiceFact) ||
                (markup is not null && !ReferenceEquals(markup.Cursor,cursor)) ||
                (palette is not null && !ReferenceEquals(palette.Cursor,cursor))) return null;
            var old=new ScopedMaterialsSnapshot(cursor,data,_scopedMaterialsCells,_scopedMaterialsArticles,kinds,supplier,false)
            {
                Markup=markup, Palette=palette, Financial=tab, OrdinarySales=_publishedMaterialsOrdinarySales,
                PlanLeaf=_materialsPlanLeaf
            };
            var visit=_materialsFeedVisit; var load=_materialsLoadVersion; var order=_materialsOrderVersion;
            var revision=_materialsRevision; var items=grid.ItemsSource; var seen=_materialsFeedObserved;
            var options=CaptureMaterialsProjectionOptions(); var filter=CaptureMaterialsFilter();
            bool Current()=>Owner() && _visibleEstimateMode=="materials" && _materialsMode==mode &&
                _materialsFeedVisit==visit && _materialsLoadVersion==load && _materialsOrderVersion==order &&
                _materialsRevision==revision && ReferenceEquals(_materialsSupplierPublication,supplierPublication) && _materialsSort==options.Sort && CaptureMaterialsFilter()==filter &&
                !_materialsSearchDirty && !_materialsLoading && !_materialsBusy && !HasGridEdit(grid) &&
                ReferenceEquals(data,_materialsData) && ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
                ReferenceEquals(old.Cursor,_scopedMaterialsCursor) && ReferenceEquals(old.Cursor,_materialsFeedBasis) &&
                ReferenceEquals(seen,_materialsFeedObserved) && ReferenceEquals(kinds,_materialsFeedKinds) &&
                ReferenceEquals(tab,_scopedMaterialsFinancial) && ReferenceEquals(old.Cells,_scopedMaterialsCells) &&
                ReferenceEquals(old.Articles,_scopedMaterialsArticles) && ReferenceEquals(old.Suppliers,_scopedMaterialsSupplier) &&
                ReferenceEquals(old.Suppliers?.InvoiceFact,_scopedMaterialsInvoiceFact) &&
                ReferenceEquals(old.Markup,_scopedMaterialsMarkup) && ReferenceEquals(old.Palette,_scopedMaterialsPalette) &&
                ReferenceEquals(old.OrdinarySales,_publishedMaterialsOrdinarySales) && ReferenceEquals(old.PlanLeaf,_materialsPlanLeaf);
            // Like the normal tab reader, capture only settled exact display
            // edits now; a later authoritative publication retires those
            // tokens, never a successor or another row's quantity preview.
            return new(parent,read,tab,kinds,session,Current,Materials:new(old,options,CaptureMaterialsPreparationCounts(),
                CaptureMaterialsSalePreviewReadback(),CaptureCostTabIdentityReadback(materials:true),supplierPublication),CrossTab:cross);
        }
        return null;
    }

    private AddressedCostRead? CaptureAddressedSummaryRead(ScopedFinancialBasis parent,CellReadback read,SqlWriteFeedCursor floor,
        Guid session,Func<bool> Owner,bool cross=false,bool work=false,bool financialWork=false,bool labelOnly=false,bool groupOnly=false,
        bool sameQuantityHistory=false,Func<bool>? beginSameQuantityPublication=null)
    {
        var mode=_summaryMode;
        if(sameQuantityHistory && (mode!="same" || beginSameQuantityPublication is null || cross || work || financialWork || labelOnly || groupOnly) ||
            !sameQuantityHistory && beginSameQuantityPublication is not null)return null;
        if(_visibleEstimateMode=="summary" && (work || labelOnly || groupOnly ? mode is ("kp" or "same" or "sup") :
            (mode=="kp" || sameQuantityHistory && mode=="same") && ScopedSummaryUnfiltered) &&
            !_summaryLoading && !_summaryBusy && !_summaryReadOnlyShape && !_summarySearchDirty &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            _summaryRevision==_serverRevision && _costSummaryData is {} summary &&
            _scopedSummaryFinancial is {} financial && _scopedSummaryTotalsRules is {} rules &&
            _scopedSummaryCursor is {} basis && _summaryFeedKinds is {} enabled && SummaryGrid is {} summaryGrid &&
            !HasGridEdit(summaryGrid))
        {
            var client=_summaryClientHeader;
            bool keepClient=work || financialWork || labelOnly || groupOnly;
            if(keepClient && client is {} held && (held.Nonce!=_scopedReadNonce || !ReferenceEquals(held.Data,summary) ||
                !ReferenceEquals(held.Cursor,basis) || !ReferenceEquals(held.Basis.Document,summary.DocumentTotals)))return null;
            bool ClientCurrent()=>!keepClient || (client is {} seed ? _summaryClientHeader is {} now && seed.Nonce==now.Nonce &&
                ReferenceEquals(seed.Data,now.Data) && ReferenceEquals(seed.Cursor,now.Cursor) && ReferenceEquals(seed.Basis,now.Basis) :
                _summaryClientHeader is null);
            var old=new OwnedSummarySnapshot(summary,_scopedSummaryNumbers,_scopedSummaryArticles,_scopedSummaryTransfer,false,_scopedSummarySuppliers,rules)
            {
                Financial=financial, NumberedPlan=_scopedSummaryNumberedPlan, Plans=_scopedSummaryPlans,
                OrdinarySales=_summaryOrdinarySales,ClientBasis=keepClient?client?.Basis:null,
                DeferredTransfer=_scopedSummaryDeferredTransfer
            };
            var options=CaptureSummaryProjectionOptions();var cache=CaptureSummaryPreparationCache();
            var visit=_summaryFeedVisit; var load=_summaryLoadVersion; var filter=_summaryTransportFilterVersion;
            var revision=_summaryRevision; var items=summaryGrid.ItemsSource; var seen=_summaryFeedObserved;
            bool Current()=>Owner() && _visibleEstimateMode=="summary" && _summaryMode==mode && ClientCurrent() &&
                _summaryFeedVisit==visit && _summaryLoadVersion==load && _summaryTransportFilterVersion==filter &&
                _summaryRevision==revision && SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),options) &&
                !_summarySearchDirty && !_summaryLoading && !_summaryBusy && !_summaryReadOnlyShape &&
                _summaryDeferredRows is null && !HasGridEdit(summaryGrid) &&
                ReferenceEquals(summary,_costSummaryData) && ReferenceEquals(summaryGrid,SummaryGrid) &&
                ReferenceEquals(items,summaryGrid.ItemsSource) && ReferenceEquals(basis,_scopedSummaryCursor) &&
                ReferenceEquals(basis,_summaryFeedBasis) && ReferenceEquals(seen,_summaryFeedObserved) &&
                ReferenceEquals(floor,_scopedSummaryOwner) && ReferenceEquals(enabled,_summaryFeedKinds) &&
                ReferenceEquals(financial,_scopedSummaryFinancial) && ReferenceEquals(old.Numbers,_scopedSummaryNumbers) &&
                ReferenceEquals(old.Articles,_scopedSummaryArticles) && ReferenceEquals(old.Transfer,_scopedSummaryTransfer) &&
                ReferenceEquals(old.DeferredTransfer,_scopedSummaryDeferredTransfer) &&
                ReferenceEquals(old.Rules,_scopedSummaryTotalsRules) && ReferenceEquals(old.Suppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(old.NumberedPlan,_scopedSummaryNumberedPlan) && ReferenceEquals(old.Plans,_scopedSummaryPlans) &&
                Equals(old.OrdinarySales,_summaryOrdinarySales);
            return new(parent,read,financial,enabled,session,Current,Summary:new(old,options,cache,
                CaptureCostTabIdentityReadback(materials:false)),CrossTab:cross,SummarySameQuantityHistory:sameQuantityHistory,
                BeginSummarySameQuantityPublication:beginSameQuantityPublication);
        }
        return null;
    }

    // Ordinary KP may also own the separate family-plan menu original
    // (_scopedSummaryNumberedPlan). It is NOT a numbered legal MAIN here:
    // ReadSummaryPlanBasis captured a stronger role on the SAME old graph.
    // Carry only that role's graph and cursor after the exact own-only parent
    // proof. Never construct a missing menu role or borrow another owner.
    private static ScopedFinancialBasis? AdvanceOrdinarySummaryPlanRole(ScopedFinancialBasis plan,
        ScopedFinancialBasis oldTab,ScopedFinancialBasis terminal)
    {
        var owner=oldTab.Original.Identity;
        var original=plan.Original;
        var link=original.SummaryLink;
        if(owner is not {Kind:"kp",Schema32Fixture:true,CompanyId:null or >0,Locked:false,StageOf:null,
                BaseContractId:null,AgreementId:null,AnnexNumber:"",ParentKind:null,ParentBaseId:null,BaseNumber:null} ||
            oldTab.Original.EstimateCells || oldTab.Original.SummaryLink is not null ||
            oldTab.Original.Graph.HasOtherContract || oldTab.Original.Graph.OwnerId!=owner.ContractId ||
            original.Identity!=owner || original.FixtureNonce!=oldTab.Original.FixtureNonce ||
            !ReferenceEquals(original.Graph,oldTab.Original.Graph) ||
            !ReferenceEquals(plan.Cursor,oldTab.Cursor) || !original.EstimateCells ||
            link is null || link.ParentNumber!=owner.Number || link.ParentAnnex!=owner.AnnexNumber || link.BaseAnnex is not null ||
            original.IndependentCompanyQuantities is not null || original.AddressedPurchases is not null ||
            plan.FinancialRoots is not null || plan.LinkedPriceSeries is not null || plan.EstimateSales is not null ||
            plan.LegalMainSummaryPriceProven || plan.LegalAddendumSummaryPlanProven ||
            terminal.Original.Identity!=owner || terminal.Original.FixtureNonce!=original.FixtureNonce ||
            !terminal.Original.EstimateCells || terminal.Original.SummaryLink is not null ||
            terminal.Original.Graph.HasOtherContract || terminal.Original.Graph.OwnerId!=owner.ContractId ||
            !terminal.Cursor.IsCompletedContinuationOf(plan.Cursor))return null;
        return plan with {Cursor=terminal.Cursor,Original=original with {Graph=terminal.Original.Graph}};
    }

    // NULL outside is admitted only by the actual group receipt's
    // separate native range proof. Keep both scalar candidate sets absent
    // and match any existing Materials markup operand without granting it
    // a scalar capability. Summary retains only the original group cell.
    private static SqlMaterialMarkupOriginal? RetainGroupOnlyCostOpening(
        SqlFinancialGraphCommand.FinancialIdentityLabelsRead native,SqlEstimateIdentityOriginal source,
        SqlFinancialGraphCommand.FinancialRootSeries writer,SqlFinancialGraphCommand.FinancialRootSeries? parent,
        long id,SqlMaterialMarkupOriginal? retained,bool materials)
    {
        if(native.GroupOnlyOpening?.TryGetValue(id,out var opening)!=true ||
            !source.Rows.TryGetValue(id,out var oldRow) || oldRow.Outside is not null ||
            !native.Identity.Rows.TryGetValue(id,out var newRow) || newRow.Outside is not null ||
            writer.Operands.ContainsKey(id) || native.Roots.Operands.ContainsKey(id) ||
            parent?.Operands.ContainsKey(id)!=false || native.ParentRoots.Operands.ContainsKey(id))return null;
        return materials
            ? retained is not null && SqlFinancialGraphCommand.SameFinancialRootOperands(retained,opening,
                requireWorkPrice:retained.WorkPrice is not null)?retained:null
            : retained is null?opening:null;
    }

    private static AddressedCostReadback? PrepareAddressedCostRead(AddressedCostRead? captured,
        CompanyScalarSparse verified,IReadOnlySet<string> kinds,CancellationToken token,OwnFinancialRootRead? financialRead=null,
        SqlConnection? conn=null,SqlTransaction? tx=null,OwnFinancialRootLabelRead? mixed=null,OwnFinancialGroupRead? group=null)
    {
        bool sameSaleHistory=financialRead?.HistoryPage is not null && captured?.Materials?.Options.Mode=="same";
        if(captured is not {} source || !source.Kinds.SetEquals(kinds) ||
            verified.IdentityReceipts is not {} operations ||
            !operations.SetEquals(source.Readback.Writes.Select(w=>w.Receipt.OperationId)) ||
            verified.Financial.Original.Identity!=source.Parent.Original.Identity ||
            !verified.Financial.Cursor.IsCompletedContinuationOf(source.Parent.Cursor))
        {
            if(captured?.Summary is not null && (captured.Readback.FinancialRootOriginal is not null || group is not null))
                StartupTrace.Mark("summary_financial_root_prepare_owner_refused");
            if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_prepare_owner_refused");
            return null;
        }
        bool summaryRoot=source.Summary is not null && (source.Readback.FinancialRootOriginal is not null || group is not null);
        string stage="native_proof";
        AddressedCostReadback? Refused(string reason)
        {
            if(summaryRoot)StartupTrace.Mark("summary_financial_root_prepare_"+reason+"_refused");
            if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_prepare_"+reason+"_refused");
            return null;
        }
        try
        {
            var before=source.Parent.Original;var after=verified.Financial.Original;
            // Only the canonical sparse client reader can furnish the actual
            // new native row (including unchanged source bytes/manual area).
            // The selected graph/operand proof alone cannot grant publication.
            if(source.SummarySameQuantityHistory!=(financialRead?.SummarySameQuantityIdentity is not null))return Refused("same_qty_scope");
            if(source.SummarySameQuantityHistory && (financialRead is not {HistoryPage:not null,SummarySameQuantityIdentity:{} oldIdentity,
                Writes:[var ownQuantity]} || source.Summary?.Options.Mode!="same" ||
                !ReferenceEquals(source.Readback.FinancialIdentitySource,oldIdentity) ||
                verified.Identity is not {} nextIdentity || nextIdentity.Owner!=oldIdentity.Owner || nextIdentity.Nonce!=oldIdentity.Nonce ||
                ownQuantity.Command.OwnFinancialSummarySameQuantityHistoryValue(ownQuantity.Receipt,source.Session) is not {} ownQty ||
                !oldIdentity.Rows.TryGetValue(ownQty.Target.Id,out var rawBefore) || !nextIdentity.Rows.TryGetValue(ownQty.Target.Id,out var rawAfter) ||
                !ownQuantity.Command.MatchesSummarySameQuantityHistoryIdentity(ownQuantity.Receipt,source.Session,oldIdentity,rawBefore,rawAfter)))
                return Refused("same_qty_native_identity");
            var financialPlanSeries=source.Readback.FinancialRootOriginal is not null || group is not null;
            bool physicalMarkup=group?.StandaloneMarkupSource is not null;
            bool companyWork=group is not null && source.Summary is not null && (physicalMarkup || CompanySystemWorkWindow(source.Readback));
            var oldPlans=source.Materials?.Original.Markup?.Originals ?? source.Summary?.Original.Plans;
            var oldSeries=source.Tab.FinancialRoots;
            var effects=mixed?.Effects??financialRead?.Effects;
            var actualOperands=group?.Operands??mixed?.Operands??financialRead?.Operands;
            var effectValues=group?.Values??effects?.Values;
            var effectMaps=group?.FormulaMaps??effects?.FormulaMaps;
            var effectIds=group?.Operands.Keys.ToHashSet()??effects?.Last.Keys.ToHashSet();
            if(group is not null && (mixed is not null || financialRead is not null || source.CrossTab ||
                (physicalMarkup ? !ReferenceEquals(group.StandaloneMarkupSource,source) || source.Summary is null ||
                    source.Readback.SummaryGroupWork || source.Readback.GroupSource is not null ||
                    !ReferenceEquals(source.Readback.FinancialIdentitySource,group.Source) ||
                    source.Readback.Writes is not [(SqlPurchasePriceKeyCommand {IsCompanyPhysicalMarkupSparseReadback:true},var _)] :
                    source.Readback.GroupSource is not {} groupSource || !ReferenceEquals(groupSource.Basis,source.Tab) ||
                    !ReferenceEquals(groupSource.Identity,group.Source)) || !ReferenceEquals(group.Sparse,verified) ||
                group.Native.Original.Identity!=source.Tab.Original.Identity || !ReferenceEquals(group.Native.Original.Graph,after.Graph) ||
                !group.Native.Operations.SetEquals(operations) || !ReferenceEquals(group.Proof.Cursor,verified.Financial.Cursor) ||
                group.Proof.Owner!=before.Identity || group.Proof.Session!=source.Session || group.Proof.Nonce!=before.FixtureNonce ||
                !ReferenceEquals(group.Proof.Numbers,group.Cells.Numbers) || group.Proof.Writes.Length!=source.Readback.Writes.Length ||
                !source.Readback.Writes.All(w=>group.Proof.Owns(w.Adapter,w.Receipt,group.Proof.Numbers))))return Refused("group_receipt_scope");
            IReadOnlySet<long> labelIds=mixed?.LabelIds??new HashSet<long>();
            var materialGroupIds=source.Materials is not null && mixed is not null &&
                source.Readback.Writes is [(SqlEstimateIdentityCommand {IsSummaryGroupText:false} labelCommand,var labelReceipt)] &&
                labelCommand.MatchesCompanyFinancialGroupLabelReceipt(labelReceipt,source.Session)
                ? labelCommand.CompanyFinancialGroupLabelIds(mixed.Source) : null;
            if(mixed is not null && (!financialPlanSeries || financialRead is not null || source.CrossTab ||
                !ReferenceEquals(mixed.Sparse,verified) || !ReferenceEquals(source.Readback.FinancialIdentitySource,mixed.Source) ||
                mixed.Native.Original.Identity!=source.Tab.Original.Identity ||
                !ReferenceEquals(mixed.Native.Original.Graph,after.Graph) || !mixed.Native.Operations.SetEquals(operations) ||
                labelIds.Count==0 || labelIds.Overlaps(mixed.Effects.Last.Keys) ||
                !mixed.Operands.Keys.ToHashSet().SetEquals(labelIds.Concat(mixed.Effects.Last.Keys)) ||
                !mixed.Effects.Operations.SetEquals(source.Readback.Writes.Where(w=>w.Adapter is SqlFinancialGraphCommand).Select(w=>w.Receipt.OperationId)) ||
                (materialGroupIds is not null ? !labelIds.SetEquals(materialGroupIds) || mixed.Effects.Last.Count!=0 :
                    !labelIds.SetEquals(source.Readback.Writes.Where(w=>w.Adapter is SqlEstimateIdentityCommand).Select(w=>w.Receipt.Changes[0].Target.Id)) ||
                    labelIds.Count+mixed.Effects.Operations.Count!=source.Readback.Writes.Length)))return Refused("mixed_receipt_scope");
            if(financialPlanSeries && (oldPlans is null && !companyWork || oldSeries is null || effectValues is null || effectMaps is null || effectIds is null || actualOperands is null ||
                group is null && !ReferenceEquals(source.Readback.FinancialRootOriginal,source.CrossTab?source.Parent.Original:source.Tab.Original) ||
                mixed is null && group is null && (financialRead is null || !ReferenceEquals(financialRead.Financial.Cursor,verified.Financial.Cursor) ||
                    !ReferenceEquals(financialRead.Financial.Original.Graph,after.Graph) || !financialRead.Operations.SetEquals(operations) ||
                    financialRead.Writes.Length!=source.Readback.Writes.Count(w=>w.Adapter is SqlFinancialGraphCommand) ||
                    financialRead.Writes.Zip(source.Readback.Writes.Where(w=>w.Adapter is SqlFinancialGraphCommand)).Any(w=>
                        !ReferenceEquals(w.First.Command,w.Second.Adapter) || !ReferenceEquals(w.First.Receipt,w.Second.Receipt)))))return Refused("receipt_scope");
            var noteValues=financialRead?.Notes;
            if(noteValues is not null && (source.Materials is null || source.CrossTab || source.Readback.FinancialNoteOriginals is not {} originalNotes ||
                financialRead?.MixedNotes?.NoteOperands is not {} noteOperands || noteValues.Count!=originalNotes.Count ||
                !SqlFinancialGraphCommand.MatchesFinancialRootNoteOperands(source.Tab.Original,oldSeries!,noteValues.Keys.ToArray(),noteOperands) ||
                noteValues.Any(p=>p.Value.Field!="cost_note" || !originalNotes.TryGetValue(p.Key,out var original) ||
                    !ReferenceEquals(source.Materials.Original.Cells?.AdditionalText.GetValueOrDefault((p.Key,"cost_note")),original) ||
                    !oldSeries!.MatchesNoteNative(source.Tab.Original,p.Key,original) ||
                    !oldSeries.MatchesNoteNative(source.Tab.Original,p.Key,p.Value))))return Refused("note_scope");
            var values=new Dictionary<SqlWriteTarget,SqlWriteAppliedChange>();
            var planOperands=new Dictionary<long,SqlMaterialMarkupOriginal>();
            var summaryFactSales=new HashSet<long>();
            if(financialPlanSeries)
            {
                // All actual receipts were verified by the parent core reader.
                // Fold only the display fields, not the receipts or cursor.
                foreach(var (target,delta) in effectValues!)values.Add(target,delta);
                var mappedRoots=values.Keys.Where(t=>!IsFinancialPlanningField(t.Field)).Select(t=>t.Id).ToHashSet();
                var nonSaleRoots=values.Keys.Where(t=>t.Field!="price").Select(t=>t.Id).ToHashSet();
                foreach(var id in effectIds!)
                {
                    token.ThrowIfCancellationRequested();
                    if(!actualOperands!.TryGetValue(id,out var actual))return Refused("operand");
                    var operand=oldPlans?.GetValueOrDefault(id);
                    bool local=operand is not null && oldSeries!.Operands.TryGetValue(id,out var priorOperand) && ReferenceEquals(operand,priorOperand);
                    bool groupOnly=false;
                    if(!local)
                    {
                        if(group is null || oldSeries!.Operands.ContainsKey(id) || group.Native.Roots.Operands.ContainsKey(id))
                            return Refused("operand");
                        // The actual cost-group writer also admits native
                        // NULL out_of_kp (neither tab nor parent owns a scalar).
                        // Reuse Core's verified opening operand, not a row
                        // reconstructed from displayed rounded amounts.
                        if(group.Native.GroupOnlyOpening?.TryGetValue(id,out var opening)==true)
                        {
                            if(companyWork)
                            {
                                // The same attached System work writer proves all
                                // native members, including billed or NULL-outside
                                // rows that never owned a Summary scalar role.
                                // Keep any pre-existing plan role only; do not
                                // create a scalar or a plan capability here.
                                if(operand is not null && !SqlFinancialGraphCommand.SameFinancialRootOperands(operand,opening,
                                    requireWorkPrice:operand.WorkPrice is not null))return Refused("group_only_operand");
                                operand??=opening;
                            }
                            else operand=RetainGroupOnlyCostOpening(group.Native,group.Source,oldSeries,
                                source.Parent.FinancialRoots,id,operand,source.Materials is not null);
                            if(operand is null)return Refused("group_only_operand");
                            groupOnly=true;
                        }
                        else
                        {
                            // A billed Summary row has only an exact parent
                            // sale role; retain the absent Summary scalar.
                            if(source.Summary is null || operand is not null || nonSaleRoots.Contains(id) ||
                                !source.Readback.Writes.Any(w=>w.Adapter is SqlPurchasePriceKeyCommand
                                    {IsCompanyMaterialGroupSparseReadback:true,Field:SqlPositionNumericField.SalePrice} writer &&
                                    writer.PositionIds.Contains(id)) ||
                                source.Parent.FinancialRoots?.Operands.TryGetValue(id,out operand)!=true ||
                                operand is not {ProcurementId:>0,Fact.Value:double} ||
                                !group.Native.ParentRoots.Operands.TryGetValue(id,out var terminalParent) ||
                                !ReferenceEquals(terminalParent,actual))return Refused("operand");
                        }
                        if(source.Summary is not null && operand is {Fact.Value:not null} && !nonSaleRoots.Contains(id))
                            summaryFactSales.Add(id);
                    }
                    if(operand is null || operand.ProcurementId is <=0 || operand.ProcurementId!=actual.ProcurementId ||
                        operand.ProcurementId is null && !groupOnly && !companyWork && (before.IndependentCompanyQuantities?.Contains(id)!=true ||
                            source.Tab.Original.IndependentCompanyQuantities?.Contains(id)!=true ||
                            after.IndependentCompanyQuantities?.Contains(id)!=true) ||
                        !operand.Fact.Equals(actual.Fact) || operand.Fact.Value is not null &&
                            (source.CrossTab || operand.ProcurementId is not >0 ||
                             (companyWork ? values.Keys.Any(t=>t.Id==id && !IsFinancialPlanningField(t.Field)) :
                                (source.Materials is null && !summaryFactSales.Contains(id) || nonSaleRoots.Contains(id) ||
                                 !values.ContainsKey(new(SqlWriteEntity.Position,id,"price"))))) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Plan.Identity,actual.Plan.Identity) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Sale.Identity,actual.Sale.Identity) ||
                        !operand.Plan.Formulas.Equals(operand.Sale.Formulas) || !actual.Plan.Formulas.Equals(actual.Sale.Formulas) ||
                        !MatchesFormulaMap() || !MatchesNativeField("qty") || !MatchesNativeField("price") ||
                        !MatchesNativeField("purchase_price") ||
                        ((operand.WorkCost is not null || operand.WorkSell is not null ||
                            values.ContainsKey(new(SqlWriteEntity.Position,id,"work_cost")) ||
                            values.ContainsKey(new(SqlWriteEntity.Position,id,"work_sell"))) &&
                            (!MatchesNativeField("work_cost") || !MatchesNativeField("work_sell"))))return Refused("operand");
                    planOperands.Add(id,operand);

                    bool MatchesFormulaMap()
                    {
                        var target=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
                        if(!before.Graph.Cells.TryGetValue(target,out var oldMap) || !after.Graph.Cells.TryGetValue(target,out var nextMap) ||
                            !operand.Plan.Formulas.Equals(oldMap) || !actual.Plan.Formulas.Equals(nextMap))return false;
                        if(effectMaps!.TryGetValue(id,out var map))
                            return oldMap.Equals(map.Before) && nextMap.Equals(map.After);
                        return !mappedRoots.Contains(id) && oldMap.Equals(nextMap);
                    }

                    bool MatchesNativeField(string field)
                    {
                        var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                        if(!before.Graph.Cells.TryGetValue(target,out var old) || !after.Graph.Cells.TryGetValue(target,out var next))return false;
                        // Older price/plan-only captures did not retain a
                        // typed qty operand. Its exact old graph is sufficient
                        // only when quantity was NOT touched in this FIFO.
                        var original=FinancialRootOperand(operand,field);
                        if(original is null && field=="qty" && !values.ContainsKey(target))original=old;
                        return original is not null && FinancialRootOperand(actual,field) is {} terminal &&
                            old.Equals(original) && next.Equals(terminal) &&
                            (values.TryGetValue(target,out var delta) ? original.Equals(delta.Before) && terminal.Equals(delta.After)
                                : original.Equals(terminal));
                    }
                }
            }
            else foreach(var (adapter,receipt) in source.Readback.Writes)
            {
                token.ThrowIfCancellationRequested();
                if(adapter is not SqlFinancialGraphCommand writer ||
                    writer.OwnAddressedPurchase(before,receipt,source.Session) is not {} change || change.Target.Field!="purchase_price" ||
                    !before.Graph.Cells.TryGetValue(change.Target,out var original) || !change.Before.Equals(original) ||
                    !after.Graph.Cells.TryGetValue(change.Target,out var terminal) || !change.After.Equals(terminal) ||
                    !values.TryAdd(change.Target,change))return null;
            }
            var ids=values.Keys.Select(t=>t.Id).ToHashSet();
            var displayIds=ids.Concat(labelIds).Concat(noteValues?.Keys??Enumerable.Empty<long>()).ToHashSet();
            if(financialPlanSeries && !ids.SetEquals(planOperands.Keys))return Refused("root_membership");
            bool clientMoney=values.Keys.Any(t=>t.Field is "qty" or "price");
            bool workMoney=values.Keys.Any(t=>IsFinancialPlanningField(t.Field));
            if(workMoney && (source.Summary is null || conn is null || tx is null))return Refused("work_scope");
            // The complete tab role can be retained only if it owned the same
            // preimage. Use one advanced native graph, not another SQL graph read.
            bool SameGraph(SqlFinancialGraphOriginal original)
            {
                if(original.Identity!=before.Identity || original.FixtureNonce!=before.FixtureNonce ||
                    original.Graph.OwnerId!=before.Graph.OwnerId || original.Graph.HasOtherContract!=before.Graph.HasOtherContract)
                    return false;
                if(ReferenceEquals(original.Graph,before.Graph))return true;
                var cells=before.Graph.Cells;var other=original.Graph.Cells;
                return cells.Count==other.Count && cells.All(p=>
                {
                    token.ThrowIfCancellationRequested();
                    return other.TryGetValue(p.Key,out var value)&&p.Value.Equals(value);
                });
            }
            ScopedFinancialBasis Advance(ScopedFinancialBasis old)
            {
                if(old.Original.AddressedPurchases is not null || old.EstimateSales is not null ||
                    old.Cursor.Version!=source.Parent.Cursor.Version || !old.Cursor.IsCompletedContinuationOf(source.Parent.Cursor) ||
                    (financialPlanSeries ? !ReferenceEquals(old,source.Tab) ||
                        group is null && !ReferenceEquals(source.CrossTab?source.Parent.Original:old.Original,source.Readback.FinancialRootOriginal)
                        : !SameGraph(old.Original)))
                {
                    if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_tab_role_refused");
                    throw new InvalidDataException("Unproved cost graph role");
                }
                var advanced=old with {Cursor=verified.Financial.Cursor,Original=old.Original with {Graph=after.Graph}};
                if(!financialPlanSeries)return advanced;
                if(mixed is not null)return advanced with {Original=mixed.Native.Original,FinancialRoots=mixed.Native.Roots,DerivedMaterialsGraph=null};
                if(group is not null)
                {
                    var tab=advanced with {Original=group.Native.Original,FinancialRoots=group.Native.Roots,DerivedMaterialsGraph=null};
                    if(old.DerivedMaterialsGraph is {} derived && derived.Matches(source.Parent,source.Parent.Cursor,old,source.Kinds,source.Kinds))
                        tab=tab with {DerivedMaterialsGraph=new(derived.Parent with
                            {Original=verified.Financial.Original,Cursor=tab.Cursor},tab.Original,tab.Cursor)};
                    return tab;
                }
                // The parent core reader proved all actual roots. AdvanceOwn
                // additionally compares the entire original Tab graph when
                // the warm target was captured separately, and checks its
                // own exact native operands against every receipt. Retain the
                // typed candidate map, replacing only affected native roots.
                if(source.SummarySameQuantityHistory)
                {
                    if(financialRead is not {HistoryPage:{} qtyPage,SummarySameQuantityIdentity:{} qtyIdentity,Writes:[var qtyInverse]} ||
                        financialRead.Operands.Values.SingleOrDefault() is not {} qtyNative ||
                        oldSeries!.AdvanceOwnSummarySameQuantityHistory(source.Parent.Original,advanced.Original,qtyInverse.Command,qtyInverse.Receipt,
                            qtyNative,qtyIdentity,source.Session,source.Parent.Cursor,qtyPage,verified.Financial.Cursor) is not {} qtySeries)
                    {
                        StartupTrace.Mark("p1_summary_same_qty_history_tab_refused");
                        throw new InvalidDataException("Unproved Same quantity history continuation");
                    }
                    StartupTrace.Mark("p1_summary_same_qty_history_tab_exact");
                    return advanced with {FinancialRoots=qtySeries};
                }
                var next=financialRead!.HistoryPage is {} history && financialRead.Writes is [var inverse] &&
                    financialRead.Operands.Values.SingleOrDefault() is {} nativeHistory
                    ? (sameSaleHistory
                        ? oldSeries!.AdvanceOwnSelectedHistory(source.Parent.Original,advanced.Original,inverse.Command,inverse.Receipt,
                            nativeHistory,source.Session,source.Parent.Cursor,history,verified.Financial.Cursor,
                            allowIndependentLiteralSaleSibling:true)
                        : oldSeries!.AdvanceOwnSelectedHistory(source.Parent.Original,advanced.Original,inverse.Command,inverse.Receipt,
                            nativeHistory,source.Session,source.Parent.Cursor,history,verified.Financial.Cursor))
                    : financialRead.Writes.Length==0 && financialRead.MixedNotes is {} noteOnly?
                        oldSeries!.RetainAfterOwnNotes(advanced.Original,noteOnly):oldSeries!.AdvanceOwn(advanced.Original,financialRead.Writes,financialRead.Operands,source.Session);
                if(financialRead.HistoryPage is null || source.Materials?.Options.Mode!="same")
                    return next is not null?advanced with {FinancialRoots=next}:
                        throw new InvalidDataException("Unproved cost financial root continuation");
                if(next is null)
                {
                    if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_tab_series_next_refused");
                    throw new InvalidDataException("Unproved cost financial root continuation");
                }
                if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_tab_series_next_exact");
                var advancedRoot=advanced with {FinancialRoots=next};
                if(financialRead.HistoryPage is not null && source.Materials?.Options.Mode=="same")
                {
                    advancedRoot=advancedRoot with {DerivedMaterialsGraph=null};
                    if(old.DerivedMaterialsGraph is {} derived && derived.Matches(source.Parent,source.Parent.Cursor,old,source.Kinds,source.Kinds))
                        advancedRoot=advancedRoot with {DerivedMaterialsGraph=new(derived.Parent with
                            {Original=verified.Financial.Original,Cursor=advancedRoot.Cursor},advancedRoot.Original,advancedRoot.Cursor)};
                }
                return advancedRoot;
            }
            stage="tab_series";
            var financial=Advance(source.Tab);var cursor=financial.Cursor;
            decimal? Amount(SqlWriteValue v)=>v.Value switch {null=>null,double d when double.IsFinite(d)=>Money.FromDouble(d),
                _=>throw new InvalidDataException("Expected literal native money")};
            bool MatchesOperands(long id,decimal qty,decimal sale) =>
                before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var rawQty) && (Amount(rawQty)??0m)==qty &&
                before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"price"),out var rawSale) && (Amount(rawSale)??0m)==sale;
            bool MatchesRootDisplay(long id,decimal qty,decimal sale,decimal? plan,bool terminal)
            {
                var operand=terminal?actualOperands![id]:planOperands[id];
                var rawQty=operand.Quantity;
                var qtyTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
                if(rawQty is null && !terminal && !values.ContainsKey(qtyTarget))
                    before.Graph.Cells.TryGetValue(qtyTarget,out rawQty);
                return rawQty is not null && (Amount(rawQty)??0m)==qty &&
                    (Amount(operand.Sale.Price)??0m)==sale && Amount(operand.Plan.Price)==plan;
            }

            // This branch is post-COMMIT only: before/after are the exact
            // retained and verified terminal graphs, not projected editor rows.
            // Reuse the same native pair binding in both cost projections.
            (Totals.NativeClientValues Before,Totals.NativeClientValues After) SalePairs(long id)
            {
                return Totals.NativeClientValues.ReadConfirmedSale(before.Graph,after.Graph,id,values) ??
                    throw new InvalidDataException("Unproved native sale operands");
            }
            var confirmedGroupRows=new Dictionary<long,CostMaterialsPosition>();
            CostMaterialsPosition ConfirmMaterial(CostMaterialsPosition original,CostMaterialsPosition next)
            {
                var raw=SalePairs(original.Id);
                var plan=source.Readback.Writes.Length==1 && values.Count==1
                    ? values.GetValueOrDefault(new(SqlWriteEntity.Position,original.Id,"purchase_price")):null;
                (SqlWriteValue Before,SqlWriteValue After)? rootPlans=null;
                SqlWriteValue? retainedFact=null;
                if(financialPlanSeries && planOperands.TryGetValue(original.Id,out var prior))
                {
                    rootPlans=(prior.Plan.Price,actualOperands![original.Id].Plan.Price);
                    retainedFact=prior.Fact; // already matched the fresh native operand
                }
                else if(financialPlanSeries && noteValues?.ContainsKey(original.Id)==true &&
                    oldSeries!.Operands.TryGetValue(original.Id,out var notePrior) &&
                    financialRead?.MixedNotes?.NoteOperands?.TryGetValue(original.Id,out var noteTerminal)==true)
                    // The exact mixed-note reader already matched all retained
                    // money operands; a note-only DTO must not discard them.
                    rootPlans=(notePrior.Plan.Price,noteTerminal.Plan.Price);
                var confirmed=next.ConfirmSaleReadback(original,raw.Before,raw.After,plan,confirmedRootPlans:rootPlans,confirmedRootFact:retainedFact) ??
                    throw new InvalidDataException("Stale native Materials sale operands");
                // The selected group will immediately be editable again. A
                // vanished private raw cost witness is not a valid new group
                // basis, even if its rounded client amount still matches.
                if(group is not null && (confirmed.NativeCostValues is not {SupplierKnown:true} costs ||
                    !costs.MatchesBefore("purchase_price",actualOperands![original.Id].Plan.Price) ||
                    !costs.MatchesBefore("cost_price",actualOperands[original.Id].Fact)))
                    throw new InvalidDataException("Stale native Materials group cost operands");
                if(source.Tab.GroupPrices is {Count:>0} && rootPlans is not null)
                    confirmedGroupRows.Add(confirmed.Id,confirmed);
                return confirmed;
            }
            CostSummaryRow? ConfirmSummary(CostSummaryRow original,CostSummaryRow next)
            {
                var raw=SalePairs(original.Id);
                // Only the independent financial-root range proof confirms
                // actual child absence; the linked purchase route may have children.
                return next.ConfirmSaleReadback(original,raw.Before,raw.After,confirmedEmptyComponents:financialPlanSeries);
            }

            // Every changed native plan operand (including optional bulk markup)
            // must match its old raw witness, never a formatted price.
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? AdvancePlans(IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? old)
            {
                if(old is null)return null;
                Dictionary<long,SqlMaterialMarkupOriginal>? updated=null;
                foreach(var id in ids)
                {
                    if(!old.TryGetValue(id,out var row))continue;
                    var plan=row.Plan;var sale=row.Sale;
                    if(financialPlanSeries)
                    {
                        if(!ReferenceEquals(row,planOperands[id]) || sale.MarkupCost is not null || plan.MarkupCost is not null)
                            throw new InvalidDataException("Unproved root markup witness");
                        // The exact terminal qty/sale/plan/map native operand
                        // was verified and installed in AdvanceOwn. Share it.
                        (updated??=new(old))[id]=actualOperands![id];
                        continue;
                    }
                    var delta=values[new(SqlWriteEntity.Position,id,"purchase_price")];
                    if(row.ProcurementId is not null || row.Fact.Value is not null || plan.PositionId!=id ||
                        sale.PositionId!=id || plan.Field!=SqlPositionNumericField.PurchasePrice ||
                        sale.Field!=SqlPositionNumericField.SalePrice || plan.ContractId!=before.Identity.ContractId ||
                        plan.ProtocolEpoch!=cursor.ProtocolEpoch || plan.MarkupCost is not null ||
                        !plan.Price.Equals(delta.Before) || plan.FormulaEvidence.Value is not null ||
                        !before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map) ||
                        !plan.Formulas.Equals(map) || !sale.Formulas.Equals(map))
                        throw new InvalidDataException("Unproved plan operand");
                    if(sale.MarkupCost is {} cost)
                    {
                        if(!cost.Equals(delta.Before))throw new InvalidDataException("Unproved sale markup operand");
                        sale=new(sale.Identity,sale.Price,sale.Formulas,sale.Field,delta.After);
                    }
                    (updated??=new(old))[id]=row with {Sale=sale,Plan=new(plan.Identity,delta.After,plan.Formulas,plan.Field)};
                }
                foreach(var id in labelIds)
                {
                    if(!old.TryGetValue(id,out var row))continue;
                    if(!ReferenceEquals(row,oldSeries!.Operands.GetValueOrDefault(id)) || !mixed!.Native.Roots.Operands.TryGetValue(id,out var terminal))
                        throw new InvalidDataException("Unproved label plan operand");
                    (updated??=new(old))[id]=terminal;
                }
                return updated??old;
            }
            // These cells retain only their own field and formula token.
            SqlScopedNumericCell AdvanceNumber(SqlScopedNumericCell cell, SqlWriteAppliedChange delta)
            {
                var id=delta.Target.Id;var field=delta.Target.Field;
                var numericField=field switch {"qty"=>SqlPositionNumericField.Quantity,
                    "price"=>SqlPositionNumericField.SalePrice,"purchase_price"=>SqlPositionNumericField.PurchasePrice,
                    "work_cost"=>SqlPositionNumericField.WorkCost,"work_sell"=>SqlPositionNumericField.WorkSell,
                    _=>throw new InvalidDataException("Unknown cost field")};
                var expected=SqlWriteValue.From(null);var desired=expected;
                if(cell.GroupMaterialPriceOnly && (!financialPlanSeries || field is not ("price" or "purchase_price") ||
                    cell.Identity.NumericOwner is null))throw new InvalidDataException("Unproved group material numeric owner");
                if(financialPlanSeries)
                {
                    var operand=planOperands[id];
                    var actual=actualOperands![id];
                    var expectedIdentity=cell.Identity.NumericOwner is {} numericOwner &&
                        (IsFinancialPlanningField(field) || cell.GroupMaterialPriceOnly) && numericOwner==source.Tab.Original.Identity ? operand.Plan.Identity.WithNumericOwner(numericOwner) : operand.Plan.Identity;
                    if(!SqlPlainPositionRead.SameIdentity(cell.Identity,expectedIdentity))
                        throw new InvalidDataException("Unproved root numeric owner");
                    if(!IsFinancialPlanningField(field))
                    {
                        expected=SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,field);
                        desired=SqlFormulaKeyEvidence.Read(actual.Plan.Formulas,field);
                    }
                }
                if(cell.ContractId!=before.Identity.ContractId || cell.PositionId!=id ||
                    cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.Field!=numericField ||
                    !cell.FormulaEvidence.Equals(expected) || !cell.Value.Equals(delta.Before))
                    throw new InvalidDataException("Unproved cost cell");
                return new(cell.Identity,cell.Field,delta.After,desired){GroupMaterialPriceOnly=cell.GroupMaterialPriceOnly};
            }
            ScopedCells? AdvanceNumbers(ScopedCells? old)
            {
                if(old is null)return null;
                Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
                foreach(var delta in values.Values)
                {
                    var key=(delta.Target.Id,delta.Target.Field);
                    if(old.Numbers.TryGetValue(key,out var cell))
                        (numbers??=new(old.Numbers))[key]=AdvanceNumber(cell,delta);
                }
                Dictionary<(long,string),SqlNoteWriteBaseline>? notes=null;
                if(noteValues is not null)
                    foreach(var (id,note) in noteValues)
                        (notes??=new(old.AdditionalText))[(id,note.Field)]=note;
                var advanced=numbers is null && notes is null?old:old with {Numbers=numbers??old.Numbers,AdditionalText=notes??old.AdditionalText};
                return mixed is null?advanced:AdvanceLabelCells(advanced,mixed,token);
            }
            // Carry only unchanged native sale witnesses. A touched qty or
            // sale cannot inherit the earlier native FLOAT pair.
            OrdinarySalePublication<T>? CarrySales<T>(OrdinarySalePublication<T>? old,object oldData,object newData,
                IReadOnlyList<T> oldRows,IReadOnlyList<T> nextRows,Func<T,long> rowId) where T:class
            {
                if(old is null)return null;
                if(oldRows.Count!=nextRows.Count)throw new InvalidDataException("Cost membership changed");
                var items=new List<(T,OrdinarySaleEvidence)>();
                for(int i=0;i<oldRows.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    var id=rowId(oldRows[i]);
                    if(values.ContainsKey(new(SqlWriteEntity.Position,id,"qty")) ||
                        values.ContainsKey(new(SqlWriteEntity.Position,id,"price")))continue;
                    if(old.For(oldData,source.Tab.Cursor,oldRows[i]) is {} sale)items.Add((nextRows[i],sale));
                }
                return new(newData,cursor,items);
            }

            if(source.Materials is {} material)
            {
                stage="materials_rows";
                var old=material.Original;var applied=new HashSet<long>();
                var labelRows=new Dictionary<long,CostMaterialsPosition>(labelIds.Count);
                var projected=MaterialsProjection.PreviewRows(old.Data,displayIds,p=>
                {
                    token.ThrowIfCancellationRequested();
                    if(!applied.Add(p.Id))throw new InvalidDataException("Duplicate Materials row");
                    if(labelIds.Contains(p.Id))
                    {
                        labelRows.Add(p.Id,p);
                        return p.ConfirmLabelReadback(mixed!.Source.Rows[p.Id],mixed.Native.Identity.Rows[p.Id],mixed.Operands[p.Id]) ??
                            throw new InvalidDataException("Stale Materials label row");
                    }
                    if(p.ParentId is not null || p.Work || p.IsAreaSummary ||
                        p.Fact is not null && (!planOperands.TryGetValue(p.Id,out var prior) ||
                            p.NativeCostValues?.MatchesBefore("cost_price",prior.Fact)!=true || p.Fact!=Amount(prior.Fact)))
                        throw new InvalidDataException("Stale Materials row");
                    if(noteValues?.TryGetValue(p.Id,out var note)==true)
                    {
                        var original=source.Readback.FinancialNoteOriginals![p.Id];
                        var native=oldSeries!.Operands[p.Id];
                        if(p.NativeProcurementId!=native.ProcurementId || native.Plan.Identity.SystemId!=p.SystemId ||
                            p.Name!=(original.Name.Value as string??"") || p.Unit!=(original.Unit.Value as string??"") ||
                            p.CostNote!=(original.OriginalNote.Value as string??"") ||
                            !MatchesOperands(p.Id,p.Qty,p.Price) || p.Plan!=Amount(native.Plan.Price))
                            throw new InvalidDataException("Stale Materials cost note");
                        return ConfirmMaterial(p,p with {CostNote=note.OriginalNote.Value as string??""});
                    }
                    if(financialPlanSeries)
                    {
                        if(!planOperands.TryGetValue(p.Id,out var operand) || p.Fact!=Amount(operand.Fact) ||
                            p.NativeProcurementId!=operand.ProcurementId || operand.Plan.Identity.SystemId!=p.SystemId ||
                            (operand.Plan.Identity.Name.Value as string??"")!=p.Name || (operand.Plan.Identity.Unit.Value as string??"")!=p.Unit ||
                            !MatchesRootDisplay(p.Id,p.Qty,p.Price,p.Plan,terminal:false))throw new InvalidDataException("Stale Materials financial root");
                        var actual=actualOperands![p.Id];
                        return ConfirmMaterial(p,p with {Qty=Amount(actual.Quantity!)??0m,Price=Amount(actual.Sale.Price)??0m,Plan=Amount(actual.Plan.Price)});
                    }
                    var delta=values[new(SqlWriteEntity.Position,p.Id,"purchase_price")];
                    if(p.NativeProcurementId is not null || p.Supplier.Length!=0 ||
                        !before.AddressedPurchases!.TryGetValue(p.Id,out var proof) || !proof.MatchesDisplay(before,p.Id,p.SystemId,p.Name,p.Unit) ||
                        p.Plan!=Amount(delta.Before) || !MatchesOperands(p.Id,p.Qty,p.Price))throw new InvalidDataException("Stale Materials purchase");
                    return ConfirmMaterial(p,p with {Plan=Amount(delta.After)});
                });
                if(!applied.SetEquals(displayIds))return Refused("materials_membership");
                stage="materials_supplier";
                var supplier=old.Suppliers;
                if(supplier is not null)
                {
                    var invoice=supplier.InvoiceFact;
                    if(!financialPlanSeries)
                    {
                        if(ids.Any(id=>supplier.Originals.ContainsKey(id) || invoice?.Originals.ContainsKey(id)==true ||
                            invoice?.MarkupSales?.ContainsKey(id)==true || invoice?.MarkupPlans?.ContainsKey(id)==true))return null;
                    }
                    else
                    {
                        // The terminal parent already verified this same existing
                        // procurement row and exact unchanged fact. Retain the
                        // supplier/fact witness; only the edited rate advances.
                        Dictionary<long,SqlScopedNumericCell>? invoicePlans=null,invoiceSales=null;
                        foreach(var id in ids)
                        {
                            var operand=planOperands[id];
                            bool SameProcurement(SqlProcurementFieldOriginal witness)=>witness.ProcurementId==operand.ProcurementId &&
                                witness.PositionId==id && witness.ContractId==before.Identity.ContractId &&
                                witness.ProtocolEpoch==cursor.ProtocolEpoch && witness.NativeParentId is null &&
                                !witness.DocumentLocked && SqlPlainPositionRead.SameIdentity(witness.Identity,operand.Plan.Identity);
                            if(supplier.Absent.TryGetValue(id,out var absence) &&
                                (operand.ProcurementId is not null || operand.Fact.Value is not null || supplier.Originals.ContainsKey(id) ||
                                    !MatchesMaterialsSupplierAbsence(absence,source.Tab.Original.Identity,operand.Plan.Identity)) ||
                                supplier.Originals.TryGetValue(id,out var supplierWitness) &&
                                    (supplierWitness.Field!=SqlProcurementField.Supplier || !SameProcurement(supplierWitness)))return Refused("materials_supplier");
                            if(invoice?.Originals.TryGetValue(id,out var fact)==true &&
                                (fact.Field!=SqlProcurementField.FactCost || !fact.Value.Equals(operand.Fact) || !SameProcurement(fact)))return Refused("materials_fact");
                            var actual=actualOperands![id];
                            if(invoice?.MarkupPlans?.TryGetValue(id,out var cell)==true)
                            {
                                if(!MatchesInvoiceCell(cell,operand.Plan))return Refused("materials_invoice_plan");
                                if(!cell.Value.Equals(actual.Plan.Price) || !cell.FormulaEvidence.Equals(actual.Plan.FormulaEvidence))
                                    (invoicePlans??=new(invoice.MarkupPlans))[id]=new(cell.Identity,cell.Field,actual.Plan.Price,actual.Plan.FormulaEvidence);
                            }
                            if(invoice?.MarkupSales?.TryGetValue(id,out var sale)==true)
                            {
                                if(!MatchesInvoiceCell(sale,operand.Sale))return Refused("materials_invoice_sale");
                                if(!sale.Value.Equals(actual.Sale.Price) || !sale.FormulaEvidence.Equals(actual.Sale.FormulaEvidence))
                                    (invoiceSales??=new(invoice.MarkupSales))[id]=new(sale.Identity,sale.Field,actual.Sale.Price,actual.Sale.FormulaEvidence);
                            }
                            bool MatchesInvoiceCell(SqlScopedNumericCell native,SqlPurchasePriceOriginal original)=>
                                native.PositionId==id && native.Field==original.Field &&
                                SqlPlainPositionRead.SameIdentity(native.Identity,original.Identity) &&
                                native.Value.Equals(original.Price) && native.FormulaEvidence.Equals(original.FormulaEvidence);
                        }
                        if(invoicePlans is not null || invoiceSales is not null)
                            invoice=invoice! with {MarkupPlans=invoicePlans??invoice.MarkupPlans,MarkupSales=invoiceSales??invoice.MarkupSales};
                    }
                    supplier=supplier with {Cursor=cursor,InvoiceFact=invoice is null?null:invoice with {Cursor=cursor}};
                }
                if(old.PlanLeaf is {} leaf && (displayIds.Contains(leaf.Leaf.Id)||displayIds.Contains(leaf.Parent.Id)))return Refused("materials_plan_leaf");
                stage="materials_markup";
                var markup=old.Markup is {} m?m with {Cursor=cursor,Originals=AdvancePlans(m.Originals)!}:null;
                if(!financialPlanSeries)financial=WithFinancialRootSeries(financial,markup?.Originals,token,materialsSale:true)!;
                // Keep group-only originals in step with exact own addressed
                // retail/plan receipts, not only a single plan ACK. A missing
                // optional row witness retires just that changed group key.
                stage="materials_group_prices";
                if(financial.GroupPrices is {Count:>0} grouped)
                {
                    Dictionary<(long,string),SqlScopedNumericCell>? changed=null;
                    foreach(var delta in values.Values)
                    {
                        var key=(delta.Target.Id,delta.Target.Field);
                        if(!grouped.TryGetValue(key,out var cell))continue;
                        changed??=new(grouped);
                        if(financialPlanSeries && confirmedGroupRows.TryGetValue(key.Id,out var confirmed) &&
                            confirmed.NativeCostValues is {} costs && confirmed.NativeSaleValues is {} nativeSale &&
                            key.Field is ("price" or "purchase_price") &&
                            nativeSale.MatchesSaleBefore(key.Field,delta.After) && costs.MatchesBefore(key.Field,delta.After) &&
                            cell.GroupMaterialPriceOnly && cell.Identity.NumericOwner==source.Tab.Original.Identity)
                        {
                            try { changed[key]=AdvanceNumber(cell,delta);continue; }
                            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or ArgumentException or OverflowException)
                            { /* optional predecessor not owned: retire only this key below */ }
                        }
                        changed.Remove(key);
                    }
                    if(changed is not null)financial=financial with {GroupPrices=changed};
                }
                stage="materials_sidecars";
                var snapshot=old with
                {
                    Cursor=cursor,Data=projected,Cells=AdvanceNumbers(old.Cells),Suppliers=supplier,Financial=financial,
                    Markup=markup,Palette=old.Palette is {} palette?palette with {Cursor=cursor}:null,
                    OrdinarySales=CarrySales(old.OrdinarySales,old.Data,projected,old.Data.Positions,projected.Positions,p=>p.Id)
                };
                if(mixed is not null)
                {
                    if(conn is null || tx is null || AdvanceMaterialsLabelSidecars(source,snapshot,mixed,labelRows,token,conn,tx) is not {} combined)return null;
                    snapshot=combined;
                }
                stage="materials_prepare_projection";
                var prepared=PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts);
                return new(source,verified.Financial,Materials:snapshot,MaterialsProjection:prepared);
            }
            if(source.Summary is {} summary)
            {
                bool MatchesSummaryFact(CostSummaryRow row,long id,SqlWriteValue fact)=>summaryFactSales.Contains(id) || companyWork && fact.Value is not null
                    ? row.Fact && row.FactPrice==Amount(fact) && fact.Value is double &&
                        row.NativeCostValues is {SupplierKnown:true} costs && costs.MatchesBefore("cost_price",fact)
                    : !row.Fact && row.FactPrice is null && fact.Value is null;
                stage="summary_rows";
                var old=summary.Original;
                var changes=values.Values.Select(v=>new SqlWriteChange(v.Target,v.Before,v.After)).ToArray();
                var workChanges=workMoney?values.Values.ToLookup(d=>d.Target.Id):null;
                // The exact amount snapshot from this mounted Summary already
                // owns the immutable indexed opening. Reuse it for the first
                // selected native work ACK; never sum the same rows again.
                var cache=summary.Cache;
                var seed=(workMoney || mixed is not null || group is not null) && cache.Amounts is {} opening && ReferenceEquals(opening.Data,old.Data)
                    ? CostSummaryAmounts.TryPrepareIndexedSnapshot(opening,token):null;
                var baseline=seed?.Data??old.Data;
                SummaryLabelProjection? labels=null;
                if(mixed is not null && (conn is null || ids.Overlaps(labelIds) ||
                    (labels=PrepareConfirmedSummaryLabelRows(source,mixed,baseline,conn,token)) is null))return Refused("label_rows");
                IReadOnlyDictionary<long,CostSummaryRow>? nativeBefore=null;
                if(financialPlanSeries)
                {
                    if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} beforeRows)return Refused("before_row");
                    nativeBefore=beforeRows;
                    foreach(var id in ids)
                    {
                        token.ThrowIfCancellationRequested();
                        var row=beforeRows[id];
                        if(row is not {ProcurementIdentityKnown:true,Kids:false} || !companyWork && row.Work ||
                            !MatchesSummaryFact(row,id,planOperands[id].Fact) ||
                            !MatchesRootDisplay(id,row.Qty,row.UPrice,row.Plan,terminal:false) ||
                            workChanges is not null && (row is not {NativeReadValues:not null,NativeCostValues:{SupplierKnown:true},NativeComponents:{Complete:true,Count:0}} ||
                                workChanges[id].Any(d=>!row.MatchesNativeNumber(d.Target.Field,d.Before))))return Refused("before_row");
                    }
                }
                IReadOnlyDictionary<long,CostSummaryRow> money;
                CostSummaryData? nativeProjected=null;
                // The selected Same qty inverse has the same complete native
                // operand packet as the mixed group. The generic money clone
                // preserves numbers, but would lose its row-owned cost/supplier
                // evidence and prevent the very next own Redo.
                if(mixed is not null || group is not null || source.SummarySameQuantityHistory)
                {
                    if(nativeBefore is null || PrepareConfirmedSummaryNativeNumbers(baseline,nativeBefore,planOperands,
                        actualOperands!,values,labelIds,token,summaryFactSales,companyWork) is not {} actual)return Refused("selected_native_money_rows");
                    money=actual;
                }
                else if(workMoney)
                {
                    // One selected native Summary packet supplies the actual
                    // component, supplier and planning bits, not an optimistic
                    // record copy of the already verified scalar receipt.
                    var fields=workChanges!.ToDictionary(g=>g.Key,g=>g.Aggregate((SqlPositionFeedFields)0,
                        (mask,delta)=>mask | SqlPositionFeedProjection.GroupFor(delta.Target.Field)));
                    var procurement=planOperands.Where(p=>p.Value.ProcurementId is >0)
                        .ToDictionary(p=>p.Key,p=>p.Value.ProcurementId!.Value);
                    var view=SqlNoteFeedView.ForFinancialRows(before.Identity.ContractId,ids,procurement);
                    var observed=SqlServerCostSummary.ReadFinancialRootRows(conn!,tx!,view,ids,token,roundClientRows:old.Data.RoundClientRows);
                    foreach(var row in observed)
                        if(row is not {NativeReadValues:not null,NativeCostValues:{SupplierKnown:true},NativeComponents:{Complete:true,Count:0}} ||
                            workChanges[row.Id].Any(d=>!row.MatchesNativeNumber(d.Target.Field,d.After)))
                            return Refused("work_after_raw");
                    nativeProjected=SqlServerCostSummary.TryPatchPlanningRows(baseline,fields,observed,out _,token);
                    if(nativeProjected is null)return Refused("work_delta");
                    money=observed.ToDictionary(row=>row.Id);
                }
                else money=SqlServerCostSummary.PreparedMoneyRows(old.Data,ids,changes,confirmedReadback:ConfirmSummary);
                if(!ids.SetEquals(money.Keys))return Refused("money_keys");
                if(money.Any(p=>p.Value is not
                    {ProcurementIdentityKnown:true,Kids:false} || !companyWork && p.Value.Work ||
                    (financialPlanSeries ? !planOperands.TryGetValue(p.Key,out var operand) ||
                        !MatchesSummaryFact(p.Value,p.Key,actualOperands![p.Key].Fact) ||
                        p.Value.NativeProcurementId!=operand.ProcurementId || operand.Plan.Identity.SystemId!=p.Value.SystemId ||
                        (operand.Plan.Identity.Name.Value as string??"")!=p.Value.Name ||
                        (operand.Plan.Identity.Unit.Value as string??"")!=p.Value.Unit ||
                        !MatchesRootDisplay(p.Key,p.Value.Qty,p.Value.UPrice,p.Value.Plan,terminal:true) :
                        p.Value.Fact || p.Value.FactPrice is not null ||
                        p.Value.NativeProcurementId is not null || p.Value.Supplier.Length!=0 ||
                        !before.AddressedPurchases!.TryGetValue(p.Key,out var proof) ||
                        !proof.MatchesDisplay(before,p.Key,p.Value.SystemId,p.Value.Name,p.Value.Unit) ||
                        !MatchesOperands(p.Key,p.Value.Qty,p.Value.UPrice))))return Refused("money_postimage");
                // Labels and numbers are disjoint native roots of one actual
                // receipt window: one combined overlay and one amount/index
                // preparation, with no second Summary SQL projection.
                var projected=nativeProjected??SqlServerCostSummary.OverlaySummaryMoney(baseline,
                    labels is null?[money]:[money,labels.Rows],summary.Options.MissingMask,out _,token);
                if(projected is null)return Refused("overlay");
                if(financialPlanSeries && clientMoney)
                {
                    // The parent worker already ran the canonical actual
                    // client totals calculation. Prove the old tab header
                    // belongs to that same parent, then share its new result.
                    var initial=source.Readback.Document;
                    bool sameTotals=old.Data.DocumentTotals==initial.Totals,sameSmr=old.Data.SmrContract==initial.Totals.Smr;
                    bool sameRounding=old.Data.RowRounding==initial.RowRounding && old.Data.RoundClientRows==initial.RoundRows;
                    bool sameTerms=EstimateReader.SameFinancialReuseTerms(initial,verified.Document);
                    if(!sameTotals || !sameSmr || !sameRounding || !sameTerms)
                    {
                        StartupTrace.Mark($"summary_financial_root_prepare_header_{sameTotals}_{sameSmr}_{sameRounding}_{sameTerms}");
                        return Refused("header");
                    }
                    projected=projected with {DocumentTotals=verified.Document.Totals,SmrContract=verified.Document.Totals.Smr};
                }
                ScopedFinancialBasis? numberedPlan=null;
                if(financialPlanSeries)
                {
                    if(old.NumberedPlan is {} ownPlan)
                    {
                        numberedPlan=AdvanceOrdinarySummaryPlanRole(ownPlan,source.Tab,verified.Financial);
                        if(numberedPlan is null)return Refused("numbered_plan_role");
                        StartupTrace.Mark("summary_financial_root_numbered_plan_role_exact");
                    }
                    stage="summary_supplier";
                    foreach(var (id,operand) in planOperands)
                    {
                        var identity=operand.Plan.Identity;
                        // The Same history capture proved this exact positive
                        // supplier publication. Require the authoritative row
                        // decoder to retain that witness on BOTH actual rows;
                        // the literal qty changed no procurement/fact fields.
                        if(source.SummarySameQuantityHistory &&
                            (operand.ProcurementId is not >0 || operand.Fact.Value is not null ||
                             old.Suppliers?.TryGetValue(id,out var historySupplier)!=true ||
                             historySupplier.NativeInvoiceFact is not null ||
                             !historySupplier.MatchesPublishedRow(nativeBefore![id]) || !historySupplier.MatchesPublishedRow(money[id])))
                            return Refused("same_qty_supplier_witness");
                        if(old.Suppliers?.TryGetValue(id,out var witness)==true &&
                            ((operand.ProcurementId is null ? !witness.IsProcurementAbsent :
                                witness.IsProcurementAbsent || witness.ProcurementId!=operand.ProcurementId) ||
                                (summaryFactSales.Contains(id) || companyWork ?
                                    !operand.Fact.MatchesNative(witness.NativeInvoiceFact) ||
                                    !witness.MatchesPublishedRow(nativeBefore![id]) || !witness.MatchesPublishedRow(money[id]) :
                                    witness.NativeInvoiceFact.HasValue) || witness.SystemId!=identity.SystemId ||
                                witness.ObjectId!=identity.ObjectId || !identity.Name.Equals(SqlWriteValue.From(witness.PositionName)) ||
                                !identity.Unit.Equals(SqlWriteValue.From(witness.Unit)) ||
                                !identity.Form.Equals(SqlWriteValue.From(witness.Form)) ||
                                !identity.CatalogId.Equals(SqlWriteValue.From(witness.CatalogId))))return Refused("supplier");
                    }
                }
                else
                {
                    if(ids.Any(id=>old.Suppliers?.TryGetValue(id,out var w)==true&&!w.IsProcurementAbsent))return null;
                    numberedPlan=old.NumberedPlan is {} existingPlan?Advance(existingPlan):null;
                }
                stage="summary_sales";
                var sales=old.OrdinarySales is {} proven &&
                    CarrySales(proven.Publication,old.Data,projected,old.Data.Rows,projected.Rows,p=>p.Id) is {} next
                        ? (proven.Nonce,next) : ((string,OrdinarySalePublication<CostSummaryRow>)?)null;
                var (transfer,deferredTransfer)=RetainSummaryTransfer(old,projected,before.Identity,kinds,values.Values,token);
                stage="summary_numeric_originals";
                // The actual group keeps each previously admitted private
                // numeric role. A true disjoint physical financial root may
                // instead own its native scalar solely in FinancialRoots;
                // never manufacture a group-only numeric cell for that root.
                if(group is not null && source.Readback.Writes.Any(w=>
                    w.Adapter is SqlPurchasePriceKeyCommand writer && (writer.IsCompanyMaterialGroupSparseReadback || companyWork && (writer.IsCompanySystemWorkSparseReadback || physicalMarkup && writer.IsCompanyPhysicalMarkupSparseReadback)) &&
                    (old.Numbers is not {} groupNumbers ||
                        writer.PositionIds.Any(id=>!groupNumbers.Numbers.ContainsKey((id,SqlPositionNumericPolicy.Column(writer.Field)))))))
                    return Refused("group_number_roles");
                if(physicalMarkup && (ids.Count!=1 || old.Numbers is not {} retainedMarkup ||
                    !retainedMarkup.Numbers.TryGetValue((ids.Single(),"work_cost"),out var openingCost) ||
                    openingCost.Field!=SqlPositionNumericField.WorkCost || openingCost.FormulaEvidence.Value is not null ||
                    !openingCost.Value.Equals(planOperands[ids.Single()].WorkCost) ||
                    !SqlPlainPositionRead.SameIdentity(openingCost.Identity,planOperands[ids.Single()].Plan.Identity.WithNumericOwner(source.Tab.Original.Identity))))
                    return Refused("physical_markup_cost_role");
                var numbers=AdvanceNumbers(old.Numbers);
                stage="summary_plan_operands";
                var plans=AdvancePlans(old.Plans);
                var snapshot=old with
                {
                    Data=projected,Numbers=numbers,Financial=financial,Plans=plans,
                    Suppliers=labels is null?old.Suppliers:labels.Suppliers,NumberedPlan=numberedPlan,OrdinarySales=sales,Transfer=transfer,DeferredTransfer=deferredTransfer,
                    ClientBasis=clientMoney?null:old.ClientBasis
                };
                stage="summary_prepare_projection";
                var prepared=PrepareSummaryProjection(projected,summary.Options,token,seed is null?cache:cache with {Amounts=seed});
                return new(source,verified.Financial,Summary:snapshot,SummaryProjection:prepared);
            }
            return null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {
            if(summaryRoot)StartupTrace.Mark("summary_financial_root_prepare_exception_"+stage+"_"+ex.GetType().Name);
            if(sameSaleHistory)StartupTrace.Mark("p0_native_materials_same_sale_history_prepare_exception_"+stage+"_"+ex.GetType().Name);
            return null;
        } // Failed proof: normal complete cost snapshot, no write replay.
    }

    // SetDocument calls this BEFORE invalidating Summary and again at the actual
    // publication edge. The current parent has already advanced; cost view
    // references are still the old capture and may have been retired meanwhile.
    private bool AddressedCostPublicationCurrent(EstimateLoad? loaded,string mode)
    {
        if(loaded?.AddressedCostReadback is not {} readback || loaded.FeedHistoryLost ||
            _visibleEstimateMode!=mode || !ReferenceEquals(readback.Parent.Cursor,_scopedCursor) ||
            !ReferenceEquals(readback.Parent.Original.Graph,_scopedEstimateFinancial?.Original.Graph) ||
            !readback.Source.ViewCurrent())return false;
        return mode=="materials"?readback.Materials is not null && readback.MaterialsProjection is not null:
            mode=="summary" && readback.Summary is not null && readback.SummaryProjection is not null;
    }

    private bool TryPublishAddressedCostReadback(EstimateLoad? loaded,Func<bool> current)
    {
        var mode=_visibleEstimateMode;
        if(!current() || !AddressedCostPublicationCurrent(loaded,mode) || loaded!.AddressedCostReadback is not {} readback)
            return false;
        if(readback.Materials is {} material && readback.MaterialsProjection is {} materialsPrepared)
        {
            PublishScopedMaterialsSnapshot(material,materialsPrepared,loaded.Revision,
                supplierPublication:readback.Source.Materials!.SupplierPublication,
                supplierMatches:readback.Source.Materials!.SupplierPublication is not null,
                pricePreviewReadback:readback.Source.Materials!.PreviewClock,
                identityReadback:readback.Source.Materials!.IdentityReadback,
                preferAddressedGroupPatch:readback.Source.Readback.GroupSource is not null);
            if(current() && ReferenceEquals(material.Cursor,_scopedMaterialsCursor) &&
                ReferenceEquals(material.Data,_materialsData) && _materialsRevision==loaded.Revision)
            {
                if(readback.Source.Readback.Writes is [(SqlEstimateIdentityCommand,{Changes.Count:>1})])
                    StartupTrace.Mark("p0_native_materials_group_label_published");
                if(readback.Source.Materials?.Options.Mode=="same" && readback.Source.Readback.GroupSource is null &&
                    readback.Source.Readback.Writes is [(SqlFinancialGraphCommand history,var historyReceipt)] &&
                    history.OwnFinancialSaleHistoryValue(historyReceipt,readback.Source.Session) is not null)
                    StartupTrace.Mark("p0_native_materials_same_sale_history_published");
                StartupTrace.Mark(readback.Source.Readback.GroupSource is not null?"materials_scoped_native_material_group_sparse":
                readback.Source.Readback.Writes is [(SqlProcurementFieldCommand,var _)]?
                "materials_scoped_own_procurement_sparse":readback.Source.Readback.FinancialRootOriginal is not null?
                readback.Source.Readback.Writes.Any(w=>w.Receipt.Changes.Any(c=>c.Target.Field is "qty" or "price"))?
                    "materials_scoped_financial_root_mixed_sparse":"materials_scoped_financial_plan_sparse":
                "materials_scoped_addressed_purchase_sparse");return true;}
            return false;
        }
        if(readback.Summary is {} summary && readback.SummaryProjection is {} summaryPrepared)
        {
            if(readback.Source.SummarySameQuantityHistory && readback.Source.BeginSummarySameQuantityPublication?.Invoke()!=true)return false;
            ResetSummaryMoneyDrafts(); // only the authoritative frame survives
            if(!current() || !AddressedCostPublicationCurrent(loaded,"summary"))return false;
            PublishLoadedSummary(summary.Data,summaryPrepared,loaded.Revision,null,readback.Parent.Cursor,
                readback.Parent.Cursor,summary,readback.Source.Kinds,
                identityReadback:readback.Source.Summary!.IdentityReadback);
            if(current() && ReferenceEquals(summary.Data,_costSummaryData) &&
                ReferenceEquals(readback.Parent.Cursor,_scopedSummaryCursor) && _summaryRevision==loaded.Revision)
            {ObserveMixedSummaryPublication(readback);
                if(readback.Source.SummarySameQuantityHistory)StartupTrace.Mark("p1_summary_same_qty_history_published");
                StartupTrace.Mark(readback.Source.Readback.GroupSource is null && readback.Source.Readback.Writes is [(SqlPurchasePriceKeyCommand {IsCompanyPhysicalMarkupSparseReadback:true},var _)]?
                    "summary_scoped_native_physical_work_markup_sparse":readback.Source.Readback.GroupSource is not null?
                    (CompanySystemWorkWindow(readback.Source.Readback)?"summary_scoped_native_system_work_group_sparse":"summary_scoped_native_material_group_sparse"):
                readback.Source.Readback.Writes is [(SqlMaterialSupplierCreateCommand {IsOwnedSummaryCreation:true},var _)]?
                "summary_scoped_own_supplier_creation_sparse":readback.Source.Readback.Writes is [(SqlProcurementFieldCommand {IsMaterialInvoiceFact:true},var _)]?
                "summary_scoped_own_fact_sparse":readback.Source.Readback.Writes is [(SqlProcurementFieldCommand {IsOwnedSummarySupplier:true} or SqlMaterialSupplierCreateCommand {IsOwnedSummaryReassignment:true},var _)]?
                "summary_scoped_own_supplier_sparse":readback.Source.Readback.Writes.Length>0 &&
                readback.Source.Readback.Writes.All(w=>w.Adapter is SqlPurchasePriceKeyCommand work && IsSummaryWorkReadback(work))?
                (readback.Source.Readback.Writes.Length>1?"summary_scoped_own_work_fifo_sparse":"summary_scoped_own_work_sparse"):
                readback.Source.Readback.FinancialRootOriginal is not null?
                readback.Source.Readback.Writes.Any(w=>w.Receipt.Changes.Any(c=>c.Target.Field is "qty" or "price"))?
                    "summary_scoped_financial_root_mixed_sparse":
                readback.Source.Readback.Writes.Any(w=>w.Receipt.Changes.Any(c=>IsFinancialPlanningField(c.Target.Field)))?
                    "summary_scoped_financial_work_sparse":"summary_scoped_financial_plan_sparse":
                "summary_scoped_addressed_purchase_sparse");return true;}
        }
        return false;
    }
}
