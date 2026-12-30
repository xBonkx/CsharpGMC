using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A linked literal drain is not an ordinary independent financial root
    // series. A genuine warm sibling can be selected now, but until its exact
    // pending cost projection exists it stays covered and cannot admit edits.
    // The existing parent writer and all of its native ownership remain intact.
    private sealed class DeferredLinkedNavigation(DeferredFinancialTail origin, AcceptedCostVisits visits,
        Guid session,string nonce,string connection,int contract,long sourceVisit,string mode)
    {
        internal DeferredFinancialTail Origin {get;}=origin;
        internal AcceptedCostVisits Visits {get;}=visits;
        internal Guid Session {get;}=session;
        internal string Nonce {get;}=nonce;
        internal string Connection {get;}=connection;
        internal int Contract {get;}=contract;
        internal long SourceVisit {get;}=sourceVisit;
        internal string Mode {get;set;}=mode;
        internal long? ReturnFromVisit;
        internal DeferredSummaryFrame? Summary;
        internal DeferredSummaryDraft? SummaryDraft;
        internal bool Loading,Active;
        internal CostMaterialsData? Data;
        internal ScopedFinancialBasis? Cost;
        internal object? Rows;
        internal int CostVisit;
        internal List<(MaterialMoneyBatch Batch,Action<PendingCellOutcome> Release)> Paints {get;}=[];
        internal List<(UIElement Control,bool Enabled)> FrozenControls {get;}=[];
        internal DeferredMaterialsDraft? Draft;
    }
    private DeferredLinkedNavigation? _deferredLinkedNavigation;
    private sealed record DeferredMaterialsDraft(DeferredLinkedNavigation Navigation,MaterialsRow Row,
        DataGridColumn Column,EditableEstimateRow Parent,string Field,CostMaterialsPosition Native,string Original)
    {
        internal TextBox? Editor;
    }

    private bool DeferredNavigationSessionCurrent(DeferredLinkedNavigation nav)=>
        ReferenceEquals(_deferredLinkedNavigation,nav)&&!_detached&&IsLoaded&&IsVisible&&IsEnabled&&
        nav.Session==_scopedSession&&nav.Nonce==_scopedReadNonce&&nav.Connection==_sqlConnectionString&&
        nav.Contract==_contractId&&_estimate?.ContractId==nav.Contract;

    private bool DeferredNavigationOriginCurrent(DeferredLinkedNavigation nav)=>
        DeferredNavigationSessionCurrent(nav)&&
        (ReferenceEquals(_scopedCellBurst,nav.Origin.Burst)&&ReferenceEquals(_scopedCellBurst?.DeferredFinancial,nav.Origin)||
         ReferenceEquals(_deferredFinancialReadback?.Tail,nav.Origin)||ReferenceEquals(_deferredFinancialDrain?.Origin,nav.Origin));

    private bool DeferredLinkedNavigationCurrent(ScopedCellBurst burst)=>
        _deferredLinkedNavigation is {} nav&&ReferenceEquals(nav.Origin.Burst,burst)&&
        DeferredNavigationOriginCurrent(nav)&&nav.Visits.Current&&_visibleEstimateMode==nav.Mode&&
        FinancialRootPanel(nav.Mode)?.IsVisible==true&&(nav.Mode=="estimate"?nav.ReturnFromVisit is not null:
        !EstimateTablePanel.IsVisible&&(DeferredLinkedNavigationCovered(nav.Mode)||nav.Active));

    // One observed return to the existing parent may advance its normal visit
    // while an exact native writer is preparing. Its other pinned document,
    // cursor, row, session and receipt guards remain mandatory.
    private bool DeferredWriterVisitCurrent(ScopedCellBurst burst,long visit)=>visit==_scopedEstimateVisit||
        _deferredLinkedNavigation is {Mode:"estimate",ReturnFromVisit:{} from} nav&&from==visit&&
        DeferredLinkedNavigationCurrent(burst)&&ReferenceEquals(nav.Origin.Burst,burst);
    private bool DeferredWriterParentCurrent(ScopedCellBurst burst)=>
        _visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible||DeferredLinkedNavigationCurrent(burst);

    private bool DeferredWriterRowCurrent(ScopedCellBurst burst,EditableEstimateRow row)=>LinkedPhysicalRootEditor(row)||
        DeferredLinkedNavigationCurrent(burst)&&PhysicalRootMoneyView&&
        row is {IsSystem:false,IsGroup:false,IsSub:false,IsVirtual:false,OutOfKp:false,IsAreaSummary:false,Source.ParentPositionId:null}&&
        RowViewIndex.ByPositionId.TryGetValue(row.Id,out var shown)&&ReferenceEquals(row,shown);

    private bool DeferredOriginVisitCurrent(DeferredFinancialTail tail)=>tail.Visit==_scopedEstimateVisit||
        _deferredLinkedNavigation is {} nav&&ReferenceEquals(nav.Origin,tail)&&nav.SourceVisit==tail.Visit&&
        DeferredLinkedNavigationCurrent(tail.Burst);

    // The local anchor literal is not yet a native ticket while its
    // dispatcher Background preparation owns the visible parent visit.
    // Moving before that transfer would invalidate the writer itself.
    private bool DeferredLinkedAnchorTicketCurrent(DeferredFinancialTail origin,ScopedCellBurst burst)=>
        origin.Reservation is {} head&&burst.LinkedQuantities is {} series&&
        burst.Accepted is [var prior]&&prior.Id==head.Offer.PriorRoot&&prior.Field=="qty"&&
        !prior.Completion.IsCompleted&&prior.ConfirmedReceipt is null&&
        prior.Command.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer&&
        ReferenceEquals(prior.Command.Intent,writer.Intent)&&_scopedEstimateIdentity is {} identity&&
        series.MatchesForwardCommand(writer,identity,prior.Id)&&
        ScopedQueueIntentCurrent(prior.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch);

    // This first handoff is before the initial own quantity ACK, to one
    // already prepared sibling at the same completed native cursor. No cold
    // reader, active editor, foreign owner or unknown receipt is transferred.
    private bool CanNavigateDeferredLinkedPassive(string? mode)=>CanReturnDeferredLinkedParent(mode)||CanMoveDeferredLinkedCost(mode)||
        CanStartDeferredLinkedNavigation(mode,requireTicket:true);

    private bool CanStartDeferredLinkedNavigation(string? mode,bool requireTicket)=>
        mode is ("materials" or "summary")&&_isKp&&_visibleEstimateMode=="estimate"&&EstimateTablePanel.IsVisible&&
        _deferredLinkedNavigation is null&&_financialRootPassive is null&&_financialRootPassiveCover is null&&
        _deferredFinancialReadback is null&&_deferredFinancialDrain is null&&
        _scopedCellBurst is {Running:true,LinkedQuantities:{},DeferredFinancial:{} origin} burst&&
        !origin.FixedRootOnly&&ReferenceEquals(origin.Burst,burst)&&
        (requireTicket?DeferredLinkedAnchorTicketCurrent(origin,burst):burst.Accepted.Count==0)&&
        origin.Ordered().All(e=>e.Quantity is null||ReferenceEquals(e.Basis,origin.Basis)&&ReferenceEquals(e.Burst,burst)&&
            e.Session==origin.Session&&e.Visit==origin.Visit&&ReferenceEquals(e.Items,origin.Items)&&
            e.PriceToken is {} token&&e.Row.OwnsPendingNumericEdit(e.Field,token))&&
        origin.Visit==_scopedEstimateVisit&&ReferenceEquals(origin.Items,EstimateGrid.ItemsSource)&&
        origin.Session==_scopedSession&&ScopedCellBurstCurrent(burst)&&_scopedConfirmedReadback is null&&
        !_refreshing&&_reloadCancellation is null&&!_estimateReadbackPublicationPending&&
        _scopedCursor is {IsPartial:false} cursor&&_scopedEstimateFinancial is {} parent&&
        ReferenceEquals(parent,origin.Basis)&&FinancialBasisCurrent(parent,cursor)&&
        GridEditInteraction.EditingCellContent(EstimateGrid) is null&&
        (mode=="materials"?DeferredWarmMaterials(parent,cursor):DeferredWarmSummary(parent,cursor));

    private bool DeferredWarmMaterials(ScopedFinancialBasis parent,SqlWriteFeedCursor cursor)=>
        _scopedMaterialsFinancial is {} cost&&_scopedMaterialsCursor is {IsPartial:false} costCursor&&
        FinancialBasisCurrent(cost,costCursor)&&costCursor.IsSameCompletedCheckpoint(cursor)&&
        cost.Original.Identity==parent.Original.Identity&&cost.Original.FixtureNonce==parent.Original.FixtureNonce&&
        ReferenceEquals(costCursor,_materialsFeedBasis)&&_materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)==true&&
        MaterialsGrid?.ItemsSource is not null&&_materialsData is {Locked:false} data&&
        _materialsMode=="kp"&&MaterialsPreparedCurrent&&!_materialsBusy&&!_materialsLoading&&
        !_materialsFilterDeferred&&!_materialsSearchDirty&&!_materialsViewProjection.IsPending&&
        !_materialsProjection.IsPending&&!_materialsSearchProjection.IsPending&&
        ReferenceEquals(data,_materialsKpPublished)&&!HasGridEdit(MaterialsGrid)&&_materialsSalePreviews.Count==0;

    // During the initial pending owner, a second already-warm sibling can
    // replace the first projection. Withdraw the old labels before moving;
    // the actual parent reservation prefix and native receipt owner survive.
    private bool CanMoveDeferredLinkedCost(string? mode)=>
        mode is ("materials" or "summary")&&_deferredLinkedNavigation is {Active:true} nav&&nav.Mode!=mode&&
        _financialRootPassive is null&&_financialRootPassiveCover is null&&
        _scopedCellBurst is {Running:true,DeferredFinancial:{} origin} burst&&ReferenceEquals(origin,nav.Origin)&&
        ScopedCellBurstCurrent(burst)&&_scopedConfirmedReadback is null&&_scopedCursor is {IsPartial:false} cursor&&
        _scopedEstimateFinancial is {} parent&&ReferenceEquals(parent,origin.Basis)&&FinancialBasisCurrent(parent,cursor)&&
        (nav.Mode=="materials"?DeferredMaterialsActiveCurrent(nav)&&GridEditInteraction.EditingCellContent(MaterialsGrid) is null:
            nav.Mode=="summary"&&DeferredSummaryActiveCurrent(nav)&&GridEditInteraction.EditingCellContent(SummaryGrid) is null)&&
        (mode=="materials"?DeferredWarmMaterials(parent,cursor):DeferredWarmSummary(parent,cursor));

    // Only the actual published A receipt can lend the retained parent back
    // while its exact native drain is running. No cost projection or foreign
    // readback is accepted as a parent original; pending row tokens remain.
    private bool CanReturnDeferredLinkedParent(string? mode)=>mode=="estimate"&&
        (CanReturnDeferredLinkedParentBeforeAck()||CanReturnDeferredLinkedParentDuringDrain());

    private bool CanReturnDeferredLinkedParentDuringDrain()=>
        _deferredLinkedNavigation is {Mode:"materials" or "summary",Active:false,ReturnFromVisit:null} nav&&
        DeferredLinkedNavigationCurrent(nav.Origin.Burst)&&DeferredLinkedNavigationCovered(nav.Mode)&&
        _deferredFinancialDrain is {} drain&&ReferenceEquals(drain.Origin,nav.Origin)&&
        _scopedEstimateFinancial is {} parent&&_scopedCursor is {IsPartial:false} cursor&&FinancialBasisCurrent(parent,cursor)&&
        DeferredDrainAdmissionCurrent(drain,parent)&&!_estimateReadbackPublicationPending&&!_estimateProjectionPublishing&&
        PhysicalRootMoneyView&&EstimateGrid.ItemsSource is not null&&GridEditInteraction.EditingCellContent(EstimateGrid) is null&&
        !HasGridEdit(nav.Mode=="materials"?MaterialsGrid:SummaryGrid)&&!_detached&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null;
    // A second, pre-ACK path is presentation-only. Every retained scalar
    // remains owned by the same native anchor and parent reservation list.
    // In particular, an idle cost row is legal, but an open editor, waiting
    // text, cost draft, changed parent source or foreign receipt is not.
    private bool DeferredLinkedParentPrefixCurrent(DeferredLinkedNavigation nav)
    {
        if(nav is not {Mode:"materials" or "summary",ReturnFromVisit:null,Draft:null,SummaryDraft:null}||
            !DeferredLinkedNavigationCurrent(nav.Origin.Burst)||_deferredFinancialReadback is not null||_deferredFinancialDrain is not null||
            _financialRootPassive is not null||_scopedCellBurst is not {Running:true,DeferredFinancial:{} origin} burst||
            !ReferenceEquals(nav.Origin,origin)||!ReferenceEquals(origin.Burst,burst)||
            !DeferredLinkedAnchorTicketCurrent(origin,burst)||!ScopedCellBurstCurrent(burst)||
            nav.SourceVisit!=origin.Visit||!DeferredOriginVisitCurrent(origin)||origin.Session!=_scopedSession||
            !ReferenceEquals(origin.Items,EstimateGrid.ItemsSource)||_scopedConfirmedReadback is not null||
            _scopedCursor is not {IsPartial:false} cursor||_scopedEstimateFinancial is not {} parent||
            !ReferenceEquals(parent,origin.Basis)||!ReferenceEquals(cursor,burst.Cursor)||!FinancialBasisCurrent(parent,cursor)||
            !PhysicalRootMoneyView||_estimateProjectionPublishing||_estimateReadbackPublicationPending||
            HasCellRecovery||EditingPendingPercentHeader||GridEditInteraction.EditingCellContent(EstimateGrid) is not null||
            EstimateGrid.GetValue(WaitingTextProperty) is not null||
            (nav.Mode=="materials"?MaterialsGrid:SummaryGrid) is not {} grid||
            GridEditInteraction.EditingCellContent(grid) is not null||grid.GetValue(WaitingTextProperty) is not null||
            burst.Accepted is not [var prior]||prior.PricePreview is null||
            prior.Id is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)prior.Id,out var anchor)||
            !DeferredWriterRowCurrent(burst,anchor)||
            prior.Command.Intent.Changes.Where(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,prior.Id,"qty")).ToArray() is not [var qty]||
            !Display(anchor,qty))return false;
        return origin.Ordered().All(e=>!e.FixedRootOnly&&ReferenceEquals(e.Basis,parent)&&ReferenceEquals(e.Burst,burst)&&
            e.Session==nav.Session&&ReferenceEquals(e.Items,origin.Items)&&
            (e.Visit==nav.SourceVisit||e.Visit==_scopedEstimateVisit)&&
            ReferenceEquals(e.Source,e.Row.Source)&&DeferredWriterRowCurrent(burst,e.Row)&&e.Preview is not null&&
            e.PriceToken is {} token&&e.Row.OwnsPendingNumericEdit(e.Field,token)&&Display(e.Row,e.Change));

        static bool Display(EditableEstimateRow row,SqlWriteChange change)
        {
            if(change.Desired.Value is not double amount||!double.IsFinite(amount)||Math.Abs(amount)>=(double)decimal.MaxValue)return false;
            decimal value=Money.FromDouble(amount);
            string price=value>0m?EstimateVisualPolicy.Money(value):"-";
            return change.Target.Field switch
            {
                "qty"=>row.PreviewQtyText==EstimateVisualPolicy.Quantity(value),
                "price"=>row.PreviewPriceText==price,
                "purchase_price"=>row.PreviewPurchaseText==price,
                _=>false
            };
        }
    }

    private bool CanReturnDeferredLinkedParentBeforeAck()
    {
        if(_deferredLinkedNavigation is not {Active:true} nav||_financialRootPassiveCover is not null||
            !DeferredLinkedParentPrefixCurrent(nav))return false;
        var ids=nav.Origin.Ordered().Select(e=>(long)e.Row.Id).Prepend(nav.Origin.Burst.Accepted.Single().Id).ToArray();
        if(ids.Distinct().Count()!=ids.Length)return false;
        return nav.Mode=="materials"?DeferredMaterialsActiveCurrent(nav)&&
            nav.Paints.Count==ids.Length&&nav.Paints.All(p=>p.Batch.Before.Count==1&&p.Batch.After.Count==1&&
                p.Batch.Before.Keys.SequenceEqual(p.Batch.After.Keys))&&ids.ToHashSet().SetEquals(nav.Paints.SelectMany(p=>p.Batch.Before.Keys)):
            DeferredSummaryActiveCurrent(nav)&&nav.Summary is {} f&&f.Paints.Count==ids.Length&&
            ids.ToHashSet().SetEquals(f.Paints.Keys.Select(r=>r.PositionId));
    }

    private bool DeferredLinkedIdleRow(DataGrid grid,object? current)=>
        ReferenceEquals(grid,EstimateGrid)&&DeferredLinkedAcceptedRow(current)||
        _deferredLinkedNavigation is {Active:false} covered&&CanReturnDeferredLinkedParent("estimate")&&
        (covered.Mode=="materials"&&ReferenceEquals(grid,MaterialsGrid)&&current is MaterialsRow held&&
            !held.IsGroup&&!held.IsSub&&GridSelectionScope.IsCurrentRow(grid,held)&&covered.Origin.Ordered().Any(t=>t.Row.Id==held.PositionId)||
         covered.Mode=="summary"&&ReferenceEquals(grid,SummaryGrid)&&current is SummaryRow heldSummary&&
            heldSummary.MemberIds is [var member]&&member==heldSummary.PositionId&&GridSelectionScope.IsCurrentRow(grid,heldSummary)&&
            covered.Origin.Ordered().Any(t=>t.Row.Id==member))||
        _deferredLinkedNavigation is {Active:true} nav&&
        (nav.Mode=="materials"&&ReferenceEquals(grid,MaterialsGrid)&&DeferredMaterialsActiveCurrent(nav)&&
            current is MaterialsRow m&&GridSelectionScope.IsCurrentRow(grid,m)&&nav.Origin.Ordered().Any(t=>t.Row.Id==m.PositionId)||
         nav.Mode=="summary"&&ReferenceEquals(grid,SummaryGrid)&&DeferredSummaryActiveCurrent(nav)&&
            current is SummaryRow row&&nav.Summary?.Paints.ContainsKey(row)==true&&GridSelectionScope.IsCurrentRow(grid,row));
    private bool DeferredLinkedAcceptedRow(object? current)=>
        current is EditableEstimateRow row&&_scopedCellBurst is {DeferredFinancial:{} tail}&&
        tail.Ordered().Any(entry=>ReferenceEquals(entry.Row,row)&&entry.PriceToken is {} edit&&
            row.OwnsPendingNumericEdit(entry.Field,edit));

    private bool TryBeginDeferredLinkedNavigation(string mode)
    {
        if(CanReturnDeferredLinkedParent(mode)&&_deferredLinkedNavigation is {} returning)return ReturnDeferredLinkedParent(returning);
        if(CanMoveDeferredLinkedCost(mode)&&_deferredLinkedNavigation is {} existing)return MoveDeferredLinkedCost(existing,mode);
        if(!CanNavigateDeferredLinkedPassive(mode)||_scopedCellBurst?.DeferredFinancial is not {} origin||
            _scopedReadNonce is not {} nonce)return false;
        var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
            page=>FinancialRootPanel(page)?.IsVisible==true,()=>_totalsFeedVisit);
        var nav=new DeferredLinkedNavigation(origin,visits,_scopedSession,nonce,_sqlConnectionString,_contractId,_scopedEstimateVisit,mode);
        _deferredLinkedNavigation=nav;
        var finish=visits.Begin("estimate",mode,()=>DeferredNavigationOriginCurrent(nav));
        if(finish is null||FinancialRootPanel(mode) is not {} panel||!ShowFinancialRootPassiveCover(panel))
        {
            finish?.Invoke();_deferredLinkedNavigation=null;return false;
        }
        _visibleEstimateMode=mode;
        RetainingAcceptedCellTab=true;
        try
        {
            EstimateTablePanel.Visibility=Visibility.Collapsed;
            MaterialsPanel.Visibility=mode=="materials"?Visibility.Visible:Visibility.Collapsed;
            SummaryPanel.Visibility=mode=="summary"?Visibility.Visible:Visibility.Collapsed;
            TotalsPanel.Visibility=Visibility.Collapsed;
        }
        finally { RetainingAcceptedCellTab=false;finish(); }
        EstimateToolsBar.Visibility=Visibility.Collapsed;
        LockedBar.Visibility=Visibility.Collapsed;
        TotalsFooterPanel.Visibility=Visibility.Collapsed;
        UpdateEstimateSearchActivity("");
        StartupTrace.Mark("deferred_linked_passive_"+mode+"_moved");
        if(mode=="materials")TryExposeDeferredMaterials(nav);else TryExposeDeferredSummary(nav);
        return true;
    }

    private bool ReturnDeferredLinkedParent(DeferredLinkedNavigation nav)
    {
        if(!CanReturnDeferredLinkedParent("estimate")||!ReferenceEquals(nav,_deferredLinkedNavigation))return false;
        bool beforeAck=nav.Active;
        if(beforeAck)
        {
            // Withdraw only this exact cost presentation; do not settle any
            // parent token. Recheck after UI notifications before the visit.
            bool StayCovered()
            {
                // Consume this attempted navigation instead of falling into
                // the ordinary tab switch after withdrawing a borrowed view.
                // Its current covered cost page still owns the native drain.
                if(ReferenceEquals(nav,_deferredLinkedNavigation)&&_visibleEstimateMode==nav.Mode)
                {
                    _restoringEditorTab=true;
                    try {(nav.Mode=="materials"?MaterialsModeTab:SummaryModeTab).IsChecked=true;}
                    finally {_restoringEditorTab=false;}
                }
                StartupTrace.Mark("deferred_linked_return_parent_preack_retained");
                return true;
            }
            if(FinancialRootPanel(nav.Mode) is not {} costPanel||!ShowFinancialRootPassiveCover(costPanel))
                return StayCovered();
            if(!ReferenceEquals(nav,_deferredLinkedNavigation))return StayCovered();
            SealDeferredLinkedMaterials();
            if(nav.Active||!DeferredLinkedNavigationCovered(nav.Mode)||!DeferredLinkedParentPrefixCurrent(nav))return StayCovered();
            var ownFinish=nav.Visits.Begin(nav.Mode,"estimate",()=>DeferredNavigationOriginCurrent(nav));
            if(ownFinish is null)return StayCovered();
            return PublishDeferredLinkedParentReturn(nav,ownFinish,beforeAck:true);
        }
        var finish=nav.Visits.Begin(nav.Mode,"estimate",()=>DeferredNavigationOriginCurrent(nav));
        if(finish is null)return false;
        return PublishDeferredLinkedParentReturn(nav,finish,beforeAck:false);
    }

    private bool PublishDeferredLinkedParentReturn(DeferredLinkedNavigation nav,Action finish,bool beforeAck)
    {
        nav.ReturnFromVisit=_scopedEstimateVisit;
        nav.Mode="estimate";_visibleEstimateMode="estimate";
        RetainingAcceptedCellTab=true;
        try
        {
            MaterialsPanel.Visibility=Visibility.Collapsed;
            SummaryPanel.Visibility=Visibility.Collapsed;
            EstimateTablePanel.Visibility=Visibility.Visible;
        }
        finally {RetainingAcceptedCellTab=false;finish();}
        HideFinancialRootPassiveCover();
        EstimateToolsBar.Visibility=Visibility.Visible;
        LockedBar.Visibility=Visibility.Collapsed;
        // The parent has the exact current native source and all retained
        // pending cell tokens. Keep its non-authoritative footer withdrawn
        // until the remaining owned native publications have finished.
        TotalsFooterPanel.Visibility=Visibility.Collapsed;
        UpdateEstimateSearchActivity(_visibleEstimateMode);
        StartupTrace.Mark(beforeAck?"deferred_linked_return_parent_before_ack":"deferred_linked_return_parent_during_drain");
        return true;
    }
    private bool MoveDeferredLinkedCost(DeferredLinkedNavigation nav,string mode)
    {
        if(!CanMoveDeferredLinkedCost(mode)||!ReferenceEquals(nav,_deferredLinkedNavigation)||Content is not Grid||
            FinancialRootPanel(mode) is not {} panel)return false;
        var from=nav.Mode;
        var finish=nav.Visits.Begin(from,mode,()=>DeferredNavigationOriginCurrent(nav));
        if(finish is null)return false;
        // Both actual panels are already mounted at the same native opening.
        // A cover is always present while withdrawing the old projections.
        SealDeferredLinkedMaterials();
        if(!ShowFinancialRootPassiveCover(panel)) {finish();return false;}
        nav.Mode=mode;nav.Data=null;nav.Cost=null;nav.Rows=null;nav.Summary=null;
        _visibleEstimateMode=mode;
        RetainingAcceptedCellTab=true;
        try
        {
            MaterialsPanel.Visibility=mode=="materials"?Visibility.Visible:Visibility.Collapsed;
            SummaryPanel.Visibility=mode=="summary"?Visibility.Visible:Visibility.Collapsed;
        }
        finally {RetainingAcceptedCellTab=false;finish();}
        StartupTrace.Mark("deferred_linked_cost_move_"+from+"_"+mode);
        if(mode=="materials")TryExposeDeferredMaterials(nav);else TryExposeDeferredSummary(nav);
        return true;
    }
    // The active warm view is valid only on the exact opening cost snapshot,
    // before the authoritative initial parent publication. Its accepted root
    // overlays are actual native literals; it has no separate SQL writer.
    private bool DeferredMaterialsActiveCurrent(DeferredLinkedNavigation nav)=>
        DeferredLinkedNavigationCurrent(nav.Origin.Burst)&&nav.Mode=="materials"&&nav.Active&&
        ReferenceEquals(_scopedCellBurst,nav.Origin.Burst)&&ReferenceEquals(_scopedCellBurst?.DeferredFinancial,nav.Origin)&&
        _deferredFinancialReadback is null&&_deferredFinancialDrain is null&&
        ReferenceEquals(_scopedCursor,nav.Origin.Burst.Cursor)&&ReferenceEquals(nav.Cost,_scopedMaterialsFinancial)&&
        ReferenceEquals(nav.Data,_materialsData)&&ReferenceEquals(nav.Rows,MaterialsGrid?.ItemsSource)&&
        nav.CostVisit==_materialsFeedVisit&&_materialsMode=="kp"&&!_materialsLoading&&!_materialsBusy&&
        !_materialsSearchDirty&&!_materialsFilterDeferred&&!_materialsViewProjection.IsPending&&!_materialsProjection.IsPending&&
        !_materialsSearchProjection.IsPending&&!_estimateReadbackPublicationPending&&!_serverConflict&&
        _saveError is null&&_scopedUnresolved is null;

    private (MaterialsRow Row,MaterialsRow Paint,MaterialMoneyBatch Batch,MaterialDisplayCell Cell)? DeferredMaterialsPaint(SqlWriteChange change)
    {
        if(change.Target.Entity!=SqlWriteEntity.Position||change.Target.Field is not ("qty" or "price" or "purchase_price")||
            _materialsById.GetValueOrDefault(change.Target.Id) is not {ParentId:null,Work:false,Fact:null,IsAreaSummary:false} source||
            (_materialsKpRowIndex?.Matches(_materialsBuilt)==true?_materialsKpRowIndex.Position(source.Id):
                _materialsBuilt.FirstOrDefault(r=>r.PositionId==source.Id&&!r.IsSub&&!r.IsGroup&&!r.IsSystemHeader)) is not
                {IsSub:false,IsGroup:false,IsSystemHeader:false,HasChildren:false,HasFact:false,Source:{} shown} row||
            !ReferenceEquals(shown,source)||!GridSelectionScope.IsCurrentRow(MaterialsGrid,row)||
            source.NativeReadValues is not {} raw||!raw.MatchesSaleBefore(change.Target.Field,change.Expected)||
            change.Target.Field=="purchase_price"&&(source.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs||
                !costs.MatchesBefore("purchase_price",change.Expected))||
            ProjectFinancialRootMaterialMoney([change],change.Target.Field,source,row) is not {PreparedMoneyBatch:{} batch} paint)return null;
        return (row,paint,batch,change.Target.Field switch {"qty"=>MaterialDisplayCell.Quantity,"price"=>MaterialDisplayCell.Sale,_=>MaterialDisplayCell.Cost});
    }

    private MaterialAggregate? DeferredMaterialsAggregate(DeferredLinkedNavigation nav,IEnumerable<MaterialMoneyBatch> batches)=>
        nav.Data is {} data&&ReferenceEquals(data,_materialsKpPublished)&&_materialsKpCounts is {ExactDeltaSafe:true} counts
            ?ProjectMaterialsAggregate(data,"kp",_materialsBuilt,batches.ToArray(),counts,null,CancellationToken.None,exactOnly:true):null;

    private bool PaintDeferredMaterials(DeferredLinkedNavigation nav,
        (MaterialsRow Row,MaterialsRow Paint,MaterialMoneyBatch Batch,MaterialDisplayCell Cell) item,MaterialAggregate aggregate)
    {
        if(!DeferredMaterialsActiveCurrent(nav)||nav.Data is not {} data||_materialsKpCounts is not {} counts)return false;
        var text=item.Cell switch {MaterialDisplayCell.Quantity=>item.Paint.QtyText,MaterialDisplayCell.Sale=>item.Paint.PriceText,_=>item.Paint.CostText};
        var receipt=PaintMaterialsCell(item.Row,text,item.Cell,new(nav.CostVisit,_contractId,_scopedReadNonce,data),item.Paint,queueAggregate:false);
        if(receipt is null)return false;
        Action<PendingCellOutcome>? qty=null;
        if(item.Cell==MaterialDisplayCell.Quantity)qty=BeginCostTabIdentityPreview(item.Row,"qty",text);
        void Release(PendingCellOutcome outcome) {receipt(outcome);qty?.Invoke(outcome);}
        if(!DeferredMaterialsActiveCurrent(nav)){Release(PendingCellOutcome.Rejected);return false;}
        nav.Paints.Add((item.Batch,Release));
        PublishMaterialsAggregate(aggregate,counts.Total,()=>DeferredMaterialsActiveCurrent(nav));
        if(DeferredMaterialsActiveCurrent(nav))return true;
        // If a callback retired the exact owner, close the borrowed view and
        // withdraw every paint; the native reservation layer decides recovery.
        SealDeferredLinkedMaterials();
        return false;
    }

    private void TryExposeDeferredMaterials(DeferredLinkedNavigation nav)
    {
        if(!DeferredLinkedNavigationCurrent(nav.Origin.Burst)||_materialsData is not {} data||
            _scopedMaterialsFinancial is not {} cost||MaterialsGrid?.ItemsSource is not {} rows||
            nav.Origin.Burst.Accepted is not [var prior]||prior.Field!="qty"||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}||
            prior.Command.Intent.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,prior.Id,"qty")) is not {} qty)return;
        nav.Data=data;nav.Cost=cost;nav.Rows=rows;nav.CostVisit=_materialsFeedVisit;
        var changes=new[]{qty}.Concat(nav.Origin.Ordered().Select(t=>t.Change)).ToArray();
        var prepared=changes.Select(DeferredMaterialsPaint).ToArray();
        if(prepared.Any(p=>p is null)||DeferredMaterialsAggregate(nav,prepared.Select(p=>p!.Value.Batch)) is not {} aggregate)return;
        nav.Active=true;
        foreach(var pending in prepared)
        {
            if(!PaintDeferredMaterials(nav,pending!.Value,aggregate)) { SealDeferredLinkedMaterials();return; }
        }
        if(!DeferredMaterialsActiveCurrent(nav)){SealDeferredLinkedMaterials();return;}
        // Only the exact scalar grid route is available during this first
        // borrowed visit. Freeze independent toolbar/filter/menu operations.
        if(MaterialsView is not {} layout){SealDeferredLinkedMaterials();return;}
        foreach(UIElement control in layout.Children)
        {
            if(ReferenceEquals(control,MaterialsGrid))continue;
            if(control is FrameworkElement element&&IsInside(MaterialsGrid,element))continue;
            nav.FrozenControls.Add((control,control.IsEnabled));control.SetCurrentValue(IsEnabledProperty,false);
        }
        HideMaterialsContractPreview();
        HideFinancialRootPassiveCover();
        StartupTrace.Mark("deferred_linked_active_materials_exact_prefix");
    }

    private void SealDeferredLinkedMaterials()
    {
        if(_deferredLinkedNavigation is not {Active:true} nav)return;
        if(nav.Mode=="summary"){SealDeferredLinkedSummary(nav);return;}
        ShowFinancialRootPassiveCover(MaterialsPanel);
        nav.Active=false;
        nav.Draft=null;
        foreach(var (control,enabled) in nav.FrozenControls)control.SetCurrentValue(IsEnabledProperty,enabled);
        nav.FrozenControls.Clear();
        foreach(var paint in nav.Paints)paint.Release(PendingCellOutcome.Rejected);
        nav.Paints.Clear();
        ResetMaterialsAggregate(restoreTiles:true);
    }

    // The Materials singleton has its own source publication, component
    // role and native sale/cost operands. A painted total is not authority.
    private CostMaterialsPosition? DeferredMaterialsQuantityRoot(DeferredLinkedNavigation nav,MaterialsRow row,EditableEstimateRow parent)
    {
        CostMaterialsPosition? Refuse(string reason){StartupTrace.Mark("borrowed_materials_qty_refused_"+reason);return null;}
        if(!DeferredMaterialsActiveCurrent(nav)||MaterialsGrid is not {IsReadOnly:false} grid||!GridSelectionScope.IsCurrentRow(grid,row)||
            nav.Data is not {Locked:false} data||!ReferenceEquals(data,_materialsKpPublished)||_materialsKpCounts is not {ExactDeltaSafe:true}||
            row is not {IsGroup:false,IsSub:false,IsWork:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:null,Supplier.Length:0} source}||
            source.Id!=row.PositionId||source.Id!=parent.Id||source.SystemId!=parent.Source.SystemId||
            !_materialsById.TryGetValue(source.Id,out var confirmed)||!ReferenceEquals(confirmed,source)||
            !ReferenceEquals(_materialsKpRowIndex?.Matches(_materialsBuilt)==true?_materialsKpRowIndex.Position(source.Id):
                _materialsBuilt.FirstOrDefault(r=>r.PositionId==source.Id&&!r.IsSub&&!r.IsGroup&&!r.IsSystemHeader),row)||
            _scopedMaterialsCells?.Numbers.ContainsKey((source.Id,"qty"))==true||
            nav.Paints.Any(p=>p.Batch.Before.ContainsKey(source.Id)||p.Batch.After.ContainsKey(source.Id)))return Refuse("materials_role_or_owner");
        if(!TryDeferredLinkedQuantity(parent,out _,out var basis,out var identity,out var copy,nav,"materials")||basis is null||
            identity is null||identity.HasChildren(source.Id)||nav.Cost is not {} cost||_scopedMaterialsCursor is not {IsPartial:false} cursor||
            !FinancialBasisCurrent(cost,cursor)||!cursor.IsSameCompletedCheckpoint(basis.Cursor)||
            !ReferenceEquals(cursor,_materialsFeedBasis)||_materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true||
            cost.Original.Identity!=basis.Original.Identity||cost.Original.FixtureNonce!=basis.Original.FixtureNonce)return Refuse("parent_offer_or_cost_cursor");
        if(basis.Original.Graph.CaptureDeferredPositionPair(source.Id,copy) is not {} rawPair||
            !rawPair.All(p=>cost.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)))return Refuse("cost_pair_raw");
        if(row.Name!=source.Name||row.Unit!=source.Unit||row.QtyRaw!=source.Qty.ToString("0.############################",Ru)||
            row.Price!=source.Price||row.Plan!=source.Plan||row.UnitCost!=source.UnitCost||
            row.PreviewQtyText!=row.QtyText||row.PendingSaleText!=row.PriceText||row.PendingCostText!=row.CostText||
            source.Name!=parent.Source.Name||source.Unit!=parent.Source.Unit||source.Qty!=parent.Source.Qty||source.Price!=parent.Source.Price||
            source.NativeReadValues is not {} nativeRead||parent.Source.NativeReadValues is not {} parentRead||
            !rawPair.TryGetValue(new(SqlWriteEntity.Position,source.Id,"qty"),out var before)||
            !rawPair.TryGetValue(new(SqlWriteEntity.Position,source.Id,"price"),out var price)||
            !nativeRead.MatchesSaleBefore("qty",before)||!nativeRead.MatchesSaleBefore("price",price)||
            !parentRead.MatchesSaleBefore("qty",before)||!parentRead.MatchesSaleBefore("price",price))return Refuse("native_sale_or_display");
        // Materials has no displayed work-rate sidecar. Its effective cost
        // depends only on the exact native plan and absent procurement fact.
        if(!rawPair.TryGetValue(new(SqlWriteEntity.Position,source.Id,"purchase_price"),out var plan)||
            source.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs||!costs.MatchesBefore("purchase_price",plan)||
            !costs.MatchesBefore("cost_price",SqlWriteValue.From(null))||!Displayed(plan,source.Plan)||
            source.UnitCost!=SqlServerCostSummary.EffectiveUnitCost(source.Fact,source.Plan))return Refuse("native_plan_or_fact");
        static bool Displayed(SqlWriteValue raw,decimal? value)=>raw.Value switch
        {null=>value is null,double x when double.IsFinite(x)&&Math.Abs(x)<(double)decimal.MaxValue=>Money.FromDouble(x)==value,_=>false};
        StartupTrace.Mark("borrowed_materials_qty_offer_exact");
        return source;
    }

    private bool TryBeginDeferredMaterialsDraft(DataGridBeginningEditEventArgs e)
    {
        var field=ScopedMaterialsField(e.Column.Header?.ToString()??"");
        if(_deferredLinkedNavigation is not {Mode:"materials",Active:true} nav||!DeferredMaterialsActiveCurrent(nav)||
            e.Row.Item is not MaterialsRow row||field is not ("qty" or "price" or "purchase_price")||
            row.Source is not {ParentId:null,IsAreaSummary:false,Work:false,Fact:null} native||row.HasChildren||row.IsGroup||row.IsSub||row.IsSystemHeader||
            row.PositionId is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)row.PositionId,out var parent))return false;
        if(field=="qty")
        {
            if(!ReferenceEquals(DeferredMaterialsQuantityRoot(nav,row,parent),native))return false;
        }
        else if(!TryDeferredFinancialEditor(parent,field,out var offer,out _,linkedCost:true)||offer is null||
            !offer.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.PositionId,field),out var before)||
            native.NativeReadValues is not {} raw||!raw.MatchesSaleBefore(field,before)||
            field=="purchase_price"&&(native.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs||!costs.MatchesBefore(field,before)))return false;
        nav.Draft=new(nav,row,e.Column,parent,field,native,ScopedMaterialsInput(row,field));
        return true;
    }

    private bool PrepareDeferredMaterialsDraft(object? sender,DataGridPreparingCellForEditEventArgs e)
    {
        if(_deferredLinkedNavigation is not {Active:true,Draft:{} draft} nav||!ReferenceEquals(e.Row.Item,draft.Row)||
            !ReferenceEquals(e.Column,draft.Column))return false;
        if(DeferredMaterialsActiveCurrent(nav)&&GridEditInteraction.FindTextEditor(e.EditingElement) is {} editor)
        {
            draft.Editor=editor;
            if(sender is DataGrid grid)GridEditInteraction.FocusTextEditor(grid,e);
            OpenNativeNumericEditor(e,editor,draft.Original,()=>ReferenceEquals(nav.Draft,draft)&&DeferredMaterialsActiveCurrent(nav));
        }
        return true;
    }

    private bool EndDeferredMaterialsDraft(object? sender,DataGridCellEditEndingEventArgs e)
    {
        if(_deferredLinkedNavigation is not {Draft:{} draft} nav||!ReferenceEquals(e.Row.Item,draft.Row)||!ReferenceEquals(e.Column,draft.Column))return false;
        if(e.EditAction!=DataGridEditAction.Commit){nav.Draft=null;return true;}
        var editor=GridEditInteraction.FindTextEditor(e.EditingElement);
        bool Owner()=>ReferenceEquals(nav.Draft,draft)&&DeferredMaterialsActiveCurrent(nav)&&
            ReferenceEquals(editor,draft.Editor)&&ReferenceEquals(draft.Row.Source,draft.Native)&&GridSelectionScope.IsCurrentRow(MaterialsGrid,draft.Row);
        if(!Owner()||editor is null){e.Cancel=true;return true;}
        string input=editor.Text;
        if(input==draft.Original){nav.Draft=null;return true;}
        bool PaintChange(SqlWriteChange change)
        {
            if(!Owner()||DeferredMaterialsPaint(change) is not {} next||!ReferenceEquals(next.Row,draft.Row)||
                DeferredMaterialsAggregate(nav,nav.Paints.Select(p=>p.Batch).Append(next.Batch)) is not {} aggregate)return false;
            return PaintDeferredMaterials(nav,next,aggregate);
        }
        void Accepted(){if(sender is DataGrid grid)GridEditInteraction.MarkAcceptedCellEdit(grid,e);}
        bool accepted;
        if(draft.Field=="qty")
        {
            accepted=ReferenceEquals(DeferredMaterialsQuantityRoot(nav,draft.Row,draft.Parent),draft.Native)&&
                ReserveDeferredLinkedQuantity(draft.Parent,input,Owner,Accepted,nav,"materials",PaintChange);
            StartupTrace.Mark(accepted?"borrowed_materials_qty_commit_exact":"borrowed_materials_qty_commit_refused");
        }
        else accepted=ReserveDeferredFinancialCell(draft.Parent,input,Owner,Accepted,draft.Field,linkedCost:true,linkedCostPaint:r=>PaintChange(r.Change));
        e.Cancel=!accepted;
        if(accepted)nav.Draft=null;
        return true;
    }

    private bool DeferredLinkedNavigationCovered(string mode)=>_deferredLinkedNavigation is {} nav&&nav.Mode==mode&&
        _financialRootPassiveCover is not null&&ReferenceEquals(_financialRootPassiveCoveredPanel,FinancialRootPanel(mode));

    private void ClearDeferredLinkedNavigation()
    {
        if(_deferredLinkedNavigation is null)return;
        SealDeferredLinkedMaterials();
        _deferredLinkedNavigation=null;
        HideFinancialRootPassiveCover();
        UpdateEstimateSearchActivity(_visibleEstimateMode);
    }

    // Open the actual authoritative destination only after all parent-owned
    // receipts have finished. The warm numbers were never exposed as current.
    private void CompleteDeferredLinkedNavigation()
    {
        if(_deferredLinkedNavigation is {Mode:"estimate"} returning)
        {
            if(!DeferredFinancialPending&&DeferredNavigationSessionCurrent(returning)&&returning.Visits.Current&&
                EstimateTablePanel.IsVisible&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null)
            {
                ClearDeferredLinkedNavigation();TotalsFooterPanel.Visibility=_isContract?Visibility.Collapsed:Visibility.Visible;
            }
            return;
        }
        if(_deferredLinkedNavigation is not {} nav||nav.Loading||DeferredFinancialPending||
            !DeferredNavigationSessionCurrent(nav)||!nav.Visits.Current||!DeferredLinkedNavigationCovered(_visibleEstimateMode)||
            _serverConflict||_saveError is not null||_scopedUnresolved is not null||_saveAwaitingReadback||
            _scopedWritePending||Volatile.Read(ref _pendingWrites)!=0||ScopedQueuePending!=0||_refreshing||_reloadCancellation is not null||
            _publishedEstimateRevision!=_serverRevision||_scopedCursor is not {IsPartial:false} cursor||_estimate is not {} document)return;
        nav.Loading=true;
        _=Load();
        async Task Load()
        {
            try
            {
                if(nav.Mode=="materials")await LoadMaterialsAsync(force:true);else await LoadCostSummaryAsync(force:true);
                if(!ReferenceEquals(nav,_deferredLinkedNavigation))return;
                if(DeferredNavigationSessionCurrent(nav)&&nav.Visits.Current&&!DeferredFinancialPending&&
                    ReferenceEquals(cursor,_scopedCursor)&&ReferenceEquals(document,_estimate)&&
                    _visibleEstimateMode==nav.Mode&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null&&
                    (nav.Mode=="materials"?MaterialsPreparedCurrent&&_scopedMaterialsCursor?.IsSameCompletedCheckpoint(cursor)==true&&
                    ReferenceEquals(_scopedMaterialsCursor,_materialsFeedBasis)&&_materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)==true:
                    SummaryDisplayOwnerCurrent&&_scopedSummaryCursor?.IsSameCompletedCheckpoint(cursor)==true&&
                    ReferenceEquals(_scopedSummaryCursor,_summaryFeedBasis)&&_summaryFeedObserved?.IsSameCompletedCheckpoint(cursor)==true))
                {
                    StartupTrace.Mark("deferred_linked_passive_"+nav.Mode+"_terminal");
                    ClearDeferredLinkedNavigation();
                }
                else PassiveFinancialReadbackFailed();
            }
            catch(Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                if(ReferenceEquals(nav,_deferredLinkedNavigation))PassiveFinancialReadbackFailed();
            }
            finally {nav.Loading=false;}
        }
    }
}