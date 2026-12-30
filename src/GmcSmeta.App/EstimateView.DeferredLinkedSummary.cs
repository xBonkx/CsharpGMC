using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Borrow the exact mounted Summary publication and its native client fold.
    // The projected rows, labels and client totals are presentation only; the
    // parent linked FIFO remains the only writer and owns every receipt.
    private sealed class DeferredSummaryFrame(CostSummaryData data,SummaryProjection baseline,
        SummaryProjectionOptions options,Totals.ClientBasis clientBasis,CostSummaryAmounts.Snapshot seed,
        CostMissingPriceIndex missing,object rows,SqlWriteFeedCursor cursor,SqlWriteFeedCursor observed,
        int visit,long load,long filter,long generation)
    {
        internal CostSummaryData Data {get;}=data;
        internal SummaryProjection Baseline {get;}=baseline;
        internal SummaryProjectionOptions Options {get;}=options;
        internal Totals.ClientBasis OpeningClient {get;}=clientBasis;
        internal Totals.ClientBasis Client=clientBasis;
        internal CrossSummarySparse Image=new(baseline with {AmountSnapshot=seed},
            new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance),missing,new Dictionary<long,CostSummaryGroupDelta>());
        internal CostMissingPriceIndex Missing {get;}=missing;
        internal object Rows {get;}=rows;
        internal SqlWriteFeedCursor Cursor {get;}=cursor;
        internal SqlWriteFeedCursor Observed {get;}=observed;
        internal int Visit {get;}=visit;
        internal long Load {get;}=load;
        internal long Filter {get;}=filter;
        internal long Generation {get;}=generation;
        internal Dictionary<SummaryRow,SummaryRow> Paints {get;}=new(ReferenceEqualityComparer.Instance);
        internal Dictionary<long,CrossSummaryHeader> Scopes {get;}=[];
    }

    private sealed record DeferredSummaryDraft(SummaryRow Row,DataGridColumn Column,EditableEstimateRow Parent,
        string Field,CostSummaryRow Native,string Original)
    {
        internal TextBox? Editor;
    }

    private sealed record DeferredSummaryStep(SummaryRow Row,SummaryRow Paint,CrossSummarySparse Image,
        Totals.ClientBasis Client,CrossSummaryHeader Scope);

    private bool DeferredWarmSummary(ScopedFinancialBasis parent,SqlWriteFeedCursor cursor)=>
        _scopedSummaryFinancial is {} cost&&_scopedSummaryCursor is {IsPartial:false} costCursor&&
        FinancialBasisCurrent(cost,costCursor)&&costCursor.IsSameCompletedCheckpoint(cursor)&&
        cost.Original.Identity==parent.Original.Identity&&cost.Original.FixtureNonce==parent.Original.FixtureNonce&&
        ReferenceEquals(_scopedSummaryOwner,cursor)&&ReferenceEquals(costCursor,_summaryFeedBasis)&&
        _summaryFeedObserved?.IsSameCompletedCheckpoint(cursor)==true&&SummaryDisplayOwnerCurrent&&
        SummaryGrid?.ItemsSource is not null&&_costSummaryData is {} data&&_summaryAggregateBaseline is {Filtered:false} baseline&&
        ReferenceEquals(baseline.AmountSnapshot.Data,data)&&ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot)&&
        _summaryMode=="kp"&&_summarySort=="kp"&&ScopedSummaryUnfiltered&&!_summaryReadOnlyShape&&
        !_summarySupplierDialogOpen&&!_summaryProjection.IsPending&&!_summarySearchProjection.IsPending&&
        _summaryDeferredRows is null&&!HasGridEdit(SummaryGrid)&&_summaryMoneyDrafts.Count==0&&_summaryPaintedGroups.Count==0;

    private bool DeferredSummaryActiveCurrent(DeferredLinkedNavigation nav)=>
        nav.Mode=="summary"&&nav.Active&&nav.Summary is {} f&&DeferredLinkedNavigationCurrent(nav.Origin.Burst)&&
        ReferenceEquals(_scopedCellBurst,nav.Origin.Burst)&&ReferenceEquals(_scopedCellBurst?.DeferredFinancial,nav.Origin)&&
        _deferredFinancialReadback is null&&_deferredFinancialDrain is null&&ReferenceEquals(_scopedCursor,nav.Origin.Burst.Cursor)&&
        ReferenceEquals(nav.Cost,_scopedSummaryFinancial)&&ReferenceEquals(f.Data,_costSummaryData)&&
        ReferenceEquals(f.Baseline,_summaryAggregateBaseline)&&ReferenceEquals(_summaryPublishedAmounts,f.Baseline.AmountSnapshot)&&
        ReferenceEquals(f.Cursor,_scopedSummaryCursor)&&ReferenceEquals(f.Cursor,_summaryFeedBasis)&&
        ReferenceEquals(f.Observed,_summaryFeedObserved)&&ReferenceEquals(_scopedSummaryOwner,_scopedCursor)&&
        _summaryClientHeader is {} client&&ReferenceEquals(client.Basis,f.OpeningClient)&&ReferenceEquals(client.Data,f.Data)&&
        ReferenceEquals(client.Cursor,f.Cursor)&&client.Nonce==_scopedReadNonce&&
        ReferenceEquals(f.Missing,_summaryMissingIndex)&&ReferenceEquals(f.Rows,SummaryGrid?.ItemsSource)&&
        f.Visit==_summaryFeedVisit&&f.Load==_summaryLoadVersion&&f.Filter==_summaryTransportFilterVersion&&
        f.Generation==_summaryViewRestoreGeneration&&SummaryOptionsStillCurrent(f.Options)&&SummaryDisplayOwnerCurrent&&
        _summaryMode=="kp"&&_summarySort=="kp"&&ScopedSummaryUnfiltered&&!_summaryReadOnlyShape&&!_summarySupplierDialogOpen&&
        !_summaryProjection.IsPending&&!_summarySearchProjection.IsPending&&_summaryDeferredRows is null&&
        !_estimateReadbackPublicationPending&&!_serverConflict&&_saveError is null&&_scopedUnresolved is null&&
        f.Paints.All(p=>GridSelectionScope.IsCurrentRow(SummaryGrid,p.Key)&&p.Key.OwnsCrossFinancialMoney(p.Value))&&
        f.Scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,SummaryGrid));

    private (SummaryRow Row,CostSummaryRow Native,EditableEstimateRow Parent)? DeferredSummaryRoot(DeferredLinkedNavigation nav,SqlWriteChange change)
    {
        if(nav.Summary is not {} f||change.Target.Entity!=SqlWriteEntity.Position||change.Target.Field is not ("qty" or "price" or "purchase_price")||
            change.Target.Id is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)change.Target.Id,out var parent)||
            !DeferredWriterRowCurrent(nav.Origin.Burst,parent)||parent.Source.NativeReadValues is not {} parentRaw||
            !parentRaw.MatchesSaleBefore(change.Target.Field,change.Expected)||
            !CostRowPreview.TryGetUniqueById(f.Image.Projection.AmountSnapshot.Data.Rows,change.Target.Id,SqlServerCostSummary.PreviewRowId,out var native)||
            native is not {ProcurementIdentityKnown:true,Fact:false,FactPrice:null,Kids:false,Work:false,NativeSaleValues:{}}||
            native.NativeSaleValues is not {} raw||!raw.MatchesSaleBefore(change.Target.Field,change.Expected)||
            native.Id!=parent.Id||native.SystemId!=parent.Source.SystemId||native.Qty!=parent.Source.Qty||native.UPrice!=parent.Source.Price||
            native.Name!=parent.Source.Name||native.Unit!=parent.Source.Unit||
            change.Target.Field=="purchase_price"&&(native.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs||!costs.MatchesBefore(change.Target.Field,change.Expected))||
            _summaryPublishedKpGroups is not {} groups||SummaryGrid is not {} grid||
            MountedSummaryHeaders(f.Baseline,grid,groups,f.Generation) is not {} mounted||
            mounted.Positions.GetValueOrDefault(native.Id) is not {MemberIds:[var member],Kind:"pos",IsWork:false,IsFact:false,HasKids:false} row||member!=native.Id||
            f.Paints.ContainsKey(row)||!GridSelectionScope.IsCurrentRow(grid,row)||row.SystemId!=native.SystemId||row.Name!=native.Name||row.Unit!=native.Unit||
            row.QtyRaw!=NumberText.QtyText(native.Qty)||row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw)return null;
        return (row,native,parent);
    }

    private DeferredSummaryStep? PrepareDeferredSummaryStep(DeferredLinkedNavigation nav,SqlWriteChange change)
    {
        if(!DeferredSummaryActiveCurrent(nav)||nav.Summary is not {} f||DeferredSummaryRoot(nav,change) is not {} source||
            SummaryGrid is not {} grid||CaptureCrossSummaryHeader(source.Row,f.Options) is not {} scope)return null;
        var native=source.Native;var id=native.Id;
        var data=f.Image.Projection.AmountSnapshot.Data;
        var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],[change]);
        if(!money.TryGetValue(id,out var post))return null;
        var client=f.Client;
        if(change.Target.Field is "qty" or "price")
        {
            var parent=source.Parent.Source;
            var opening=new Totals.ClientRow(id,parent.SystemId,parent.Qty,parent.Price,parent.WorkPrice??0m);
            if(!client.MatchesRow(opening,displayOnly:true)||!client.TryProjectLiteral(change,
                opening with {Qty=post.Qty,Price=post.UPrice},out var projected)||projected.Native is null||
                client.TryAdvance(new Dictionary<long,SqlPositionFeedFields>{{id,change.Target.Field=="qty"?SqlPositionFeedFields.Quantity:SqlPositionFeedFields.SalePrice}},
                    new Dictionary<long,Totals.ClientRow>{{id,projected}},default) is not {} advanced)return null;
            client=advanced;
        }
        if(f.Scopes.TryGetValue(scope.SystemId,out var priorScope))scope=priorScope;
        if(f.Image.Labels.ContainsKey(scope.Header)&&!f.Image.Deltas.ContainsKey(scope.SystemId))scope=scope with {Delta=null};
        if(!CrossSummaryHeaderCurrent(scope,grid))return null;
        var next=data with {Rows=CostRowPreview.MapSelectedById(data.Rows,new HashSet<long>{id},
            SqlServerCostSummary.PreviewRowId,_=>post),DocumentTotals=client.Document,SmrContract=client.Document.Smr,Origin=null};
        if(PrepareCrossSummarySparse(f.Image.Projection,next,scope,f.Image.Labels,f.Image.Missing,f.Image.Deltas,default) is not {} image)return null;
        return new(source.Row,SummaryRowFromRec(ToRec(post),f.Options.MarkKinds,source.Row.IsOdd,source.Row.IsIndented),image,client,scope);
    }

    private bool PaintDeferredSummaryStep(DeferredLinkedNavigation nav,DeferredSummaryStep step)
    {
        if(!DeferredSummaryActiveCurrent(nav)||nav.Summary is not {} f||f.Paints.ContainsKey(step.Row))return false;
        step.Row.LinkMoney(step.Paint);
        f.Paints.Add(step.Row,step.Paint);f.Scopes[step.Scope.SystemId]=step.Scope;
        bool Owner()=>DeferredSummaryActiveCurrent(nav);
        if(!Owner()||!PublishCrossSummaryMoney(step.Image.Projection,step.Image.Missing,step.Image.Labels,step.Client.Document,Owner)||!Owner())
        {SealDeferredLinkedSummary(nav);return false;}
        f.Client=step.Client;f.Image=step.Image;
        return true;
    }

    private void TryExposeDeferredSummary(DeferredLinkedNavigation nav)
    {
        if(!DeferredLinkedNavigationCurrent(nav.Origin.Burst)||_costSummaryData is not {} data||
            _summaryAggregateBaseline is not {} baseline||_scopedSummaryFinancial is not {} cost||SummaryGrid?.ItemsSource is not {} rows||
            _scopedSummaryCursor is not {} cursor||_summaryFeedObserved is not {} seen||
            _summaryClientHeader is not {} client||!ReferenceEquals(client.Data,data)||!ReferenceEquals(client.Cursor,cursor)||
            client.Nonce!=_scopedReadNonce||client.Basis.Document!=_estimate?.Totals||data.DocumentTotals!=client.Basis.Document||
            SummaryFinancialIndex(baseline,data) is not {Exact:true} seed||
            nav.Origin.Burst.Accepted is not [var prior]||prior.Field!="qty"||
            prior.Command.Adapter is not SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}||
            prior.Command.Intent.Changes.SingleOrDefault(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,prior.Id,"qty")) is not {} qty)
        {StartupTrace.Mark("deferred_linked_summary_no_opening_proof");return;}
        nav.Cost=cost;nav.Summary=new(data,baseline,CaptureSummaryProjectionOptions(),client.Basis,seed,_summaryMissingIndex,rows,cursor,seen,
            _summaryFeedVisit,_summaryLoadVersion,_summaryTransportFilterVersion,_summaryViewRestoreGeneration);
        nav.Active=true;
        foreach(var change in new[]{qty}.Concat(nav.Origin.Ordered().Select(t=>t.Change)))
        {
            if(PrepareDeferredSummaryStep(nav,change) is not {} step||!PaintDeferredSummaryStep(nav,step))
            {StartupTrace.Mark("deferred_linked_summary_no_exact_step_"+change.Target.Field);SealDeferredLinkedSummary(nav);return;}
        }
        if(!DeferredSummaryActiveCurrent(nav)||SummaryView is not {} layout){SealDeferredLinkedSummary(nav);return;}
        foreach(UIElement control in layout.Children)
        {
            if(ReferenceEquals(control,SummaryGrid))continue;
            if(control is FrameworkElement element&&IsInside(SummaryGrid,element))continue;
            nav.FrozenControls.Add((control,control.IsEnabled));control.SetCurrentValue(IsEnabledProperty,false);
        }
        HideFinancialRootPassiveCover();
        StartupTrace.Mark("deferred_linked_active_summary_exact_prefix");
    }

    private void SealDeferredLinkedSummary(DeferredLinkedNavigation nav)
    {
        if(!nav.Active||nav.Mode!="summary")return;
        ShowFinancialRootPassiveCover(SummaryPanel);
        nav.Active=false;nav.SummaryDraft=null;
        foreach(var (control,enabled) in nav.FrozenControls)control.SetCurrentValue(IsEnabledProperty,enabled);
        nav.FrozenControls.Clear();
        if(nav.Summary is {} f)
        {
            foreach(var p in f.Paints)if(p.Key.OwnsCrossFinancialMoney(p.Value))p.Key.LinkMoney(null);
            f.Paints.Clear();
            if(ReferenceEquals(f.Baseline,_summaryAggregateBaseline)&&ReferenceEquals(f.Data,_costSummaryData))
            {ClearSummaryAggregateLabels();_summaryDisplayMissing=f.Missing;PaintSummaryTileValues(f.Baseline,f.Missing);ShowSummaryMissingCaption();}
        }
    }

    // Only an untouched physical singleton from the original warm cost
    // publication. Formatted equality and a projected total are not native
    // admission; retain the exact parent/rest-copy witness and native cells.
    private CostSummaryRow? DeferredSummaryQuantityRoot(DeferredLinkedNavigation nav,SummaryRow row,EditableEstimateRow parent)
    {
        CostSummaryRow? Refuse(string reason){StartupTrace.Mark("borrowed_summary_qty_refused_"+reason);return null;}
        if(!DeferredSummaryActiveCurrent(nav)||SummaryGrid is not {IsReadOnly:false}||!SummaryRowMounted(row)||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,
                SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]}||id!=row.PositionId||id!=parent.Id||
            SummaryKnownDerivedArea(row,"qty")||!SummaryCommandPolicy.CanEdit(row.Kind,"qty",false,false,1,id,false)||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,"qty"))==true)return Refuse("summary_role_or_owner");
        if(!TryDeferredLinkedQuantity(parent,out _,out var basis,out _,out var copy,nav,"summary")||basis is null||nav.Cost is not {} cost)return Refuse("parent_offer");
        if(basis.Original.Graph.CaptureDeferredPositionPair(id,copy) is not {} rawPair||
            !rawPair.All(p=>cost.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)))return Refuse("cost_pair_raw");
        var target=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
        if(!rawPair.TryGetValue(target,out var before)||
            DeferredSummaryRoot(nav,new(target,before,before)) is not {} source||!ReferenceEquals(source.Row,row)||!ReferenceEquals(source.Parent,parent))return Refuse("root_projection");
        if(source.Native is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0,
                NativeReadValues:{}} native||native.NativeReadValues is not {} nativeRead||parent.Source.NativeReadValues is not {} parentRead||
            !rawPair.TryGetValue(new(SqlWriteEntity.Position,id,"price"),out var price)||
            !nativeRead.MatchesSaleBefore("qty",before)||!nativeRead.MatchesSaleBefore("price",price)||
            !parentRead.MatchesSaleBefore("qty",before)||!parentRead.MatchesSaleBefore("price",price))return Refuse("native_sale_or_role");
        if(!rawPair.TryGetValue(new(SqlWriteEntity.Position,id,"purchase_price"),out var plan)||
            !rawPair.TryGetValue(new(SqlWriteEntity.Position,id,"work_cost"),out var workCost)||
            !rawPair.TryGetValue(new(SqlWriteEntity.Position,id,"work_sell"),out var workSell)||
            native.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs||!costs.MatchesBefore("purchase_price",plan)||
            !costs.MatchesBefore("work_cost",workCost)||!costs.MatchesBefore("work_sell",workSell)||
            !costs.MatchesBefore("cost_price",SqlWriteValue.From(null))||native.NativeComponents!=NativeSummaryComponents.Empty||native.ComponentCost!=0m||
            !Displayed(plan,native.Plan)||!Displayed(workCost,native.UWcost)||!Displayed(workSell,native.UWsell)||
            native.UCost!=SqlServerCostSummary.EffectiveUnitCost(native.FactPrice,native.Plan))return Refuse("native_cost_or_component");
        static bool Displayed(SqlWriteValue raw,decimal? value)=>raw.Value switch
        {null=>value is null,double x when double.IsFinite(x)&&Math.Abs(x)<(double)decimal.MaxValue=>Money.FromDouble(x)==value,_=>false};
        StartupTrace.Mark("borrowed_summary_qty_offer_exact");
        return native;
    }

    private bool TryBeginDeferredSummaryDraft(DataGridBeginningEditEventArgs e)
    {
        var column=SummaryColumnKey(e.Column);var field=column switch {"qty"=>"qty","m_uprice"=>"price","m_ucost"=>"purchase_price",_=>null};
        if(_deferredLinkedNavigation is not {Mode:"summary",Active:true} nav||!DeferredSummaryActiveCurrent(nav)||field is null||
            e.Row.Item is not SummaryRow row||row.PositionId is <=0 or >int.MaxValue||!RowViewIndex.ByPositionId.TryGetValue((int)row.PositionId,out var parent)||
            SummaryInlineText(row,column) is not {} original)return false;
        CostSummaryRow native;
        if(field=="qty")
        {
            if(DeferredSummaryQuantityRoot(nav,row,parent) is not {} quantity)return false;
            native=quantity;
        }
        else
        {
            if(!TryDeferredFinancialEditor(parent,field,out var offer,out _,linkedCost:true)||offer is null||
                !offer.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.PositionId,field),out var before)||
                DeferredSummaryRoot(nav,new(new(SqlWriteEntity.Position,row.PositionId,field),before,before)) is not {} money||!ReferenceEquals(money.Row,row))return false;
            native=money.Native;
        }
        nav.SummaryDraft=new(row,e.Column,parent,field,native,original);
        return true;
    }
    private bool PrepareDeferredSummaryDraft(object? sender,DataGridPreparingCellForEditEventArgs e)
    {
        if(_deferredLinkedNavigation is not {Mode:"summary",Active:true,SummaryDraft:{} draft} nav||!ReferenceEquals(e.Row.Item,draft.Row)||
            !ReferenceEquals(e.Column,draft.Column))return false;
        if(DeferredSummaryActiveCurrent(nav)&&GridEditInteraction.FindTextEditor(e.EditingElement) is {} editor)
        {
            draft.Editor=editor;
            if(sender is DataGrid grid)GridEditInteraction.FocusTextEditor(grid,e);
            OpenNativeNumericEditor(e,editor,draft.Original,()=>ReferenceEquals(nav.SummaryDraft,draft)&&DeferredSummaryActiveCurrent(nav));
        }
        return true;
    }
    private bool EndDeferredSummaryDraft(object? sender,DataGridCellEditEndingEventArgs e)
    {
        if(_deferredLinkedNavigation is not {Mode:"summary",SummaryDraft:{} draft} nav||!ReferenceEquals(e.Row.Item,draft.Row)||
            !ReferenceEquals(e.Column,draft.Column))return false;
        if(e.EditAction!=DataGridEditAction.Commit){nav.SummaryDraft=null;return true;}
        var editor=GridEditInteraction.FindTextEditor(e.EditingElement);
        bool Owner()=>ReferenceEquals(nav.SummaryDraft,draft)&&DeferredSummaryActiveCurrent(nav)&&ReferenceEquals(editor,draft.Editor)&&
            GridSelectionScope.IsCurrentRow(SummaryGrid,draft.Row);
        if(!Owner()||editor is null){e.Cancel=true;return true;}
        var input=editor.Text;
        if(input==draft.Original){nav.SummaryDraft=null;return true;}
        bool Paint(SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation reservation)=>
            Owner()&&PrepareDeferredSummaryStep(nav,reservation.Change) is {} step&&ReferenceEquals(step.Row,draft.Row)&&PaintDeferredSummaryStep(nav,step);
        void Accepted(){if(sender is DataGrid grid)GridEditInteraction.MarkAcceptedCellEdit(grid,e);}
        bool accepted;
        if(draft.Field=="qty")
        {
            bool PaintQuantity(SqlWriteChange change)=>Owner()&&PrepareDeferredSummaryStep(nav,change) is {} step&&
                ReferenceEquals(step.Row,draft.Row)&&PaintDeferredSummaryStep(nav,step);
            accepted=ReferenceEquals(DeferredSummaryQuantityRoot(nav,draft.Row,draft.Parent),draft.Native)&&
                ReserveDeferredLinkedQuantity(draft.Parent,input,Owner,Accepted,nav,"summary",PaintQuantity);
            StartupTrace.Mark(accepted?"borrowed_summary_qty_commit_exact":"borrowed_summary_qty_commit_refused");
        }
        else accepted=ReserveDeferredFinancialCell(draft.Parent,input,Owner,Accepted,draft.Field,linkedCost:true,linkedCostPaint:Paint);
        e.Cancel=!accepted;if(accepted)nav.SummaryDraft=null;
        return true;
    }
}