using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossSummaryFinancialFrame(CrossFinancialCostSource Source,CostSummaryData Data,SummaryProjection Baseline,
        SummaryRow Row,SummaryRow Paint,PreparedSummaryProjection Projection,
        IReadOnlyDictionary<SummaryRow,SummaryRow> Labels,EstimateDeletePreview.RootSaleProjection Parent,Func<bool> Owner);
    private sealed record CrossSummaryJoint(CrossSummaryFinancialFrame Frame,SummaryProjection Projection,
        IReadOnlyDictionary<SummaryRow,SummaryRow> Labels,EstimateDeletePreview.RootSaleProjection Parent);
    private CrossSummaryFinancialFrame? _crossSummaryFinancialFrame;

    private bool PublishCrossSummaryMoney(SummaryProjection projection,CostMissingPriceIndex missing,
        IReadOnlyDictionary<SummaryRow,SummaryRow> labels,ContractTotals contract,Func<bool> owner)
    {
        if(!owner())return false;
        ClearSummaryAggregateLabels();
        foreach(var (row,label) in labels)
        {
            if(!owner())return false;
            SummaryAggregateLabels.Add(row,label);
            _summaryPaintedGroups.Add(row);
            row.NotifyAggregateMoney();
        }
        if(!owner())return false;
        _summaryDisplayMissing=missing;
        if(!PaintSummaryTileValues(projection,missing,publicationCurrent:owner))return false;
        PaintSummaryContractPreview(contract,owner);
        if(owner())ShowSummaryMissingCaption();
        return owner();
    }

    private CrossFinancialRootPaint? PrepareSummaryCrossFinancialRootPaint(CrossFinancialCostSource source)
    {
        if(_crossSummaryFinancialFrame is not null || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _costSummaryData is not {} data || _summaryAggregateBaseline is not {} baseline || baseline.Filtered ||
            !ReferenceEquals(data,baseline.AmountSnapshot.Data) || !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            SummaryGrid is not {ItemsSource:{} items} grid ||
            !CostRowPreview.TryGetUniqueById(data.Rows,source.Ticket.Position,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false} ||
            native.NativeProcurementId!=source.Ticket.Before.ProcurementId ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Quantity,native.Qty,true) ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Sale.Price,native.UPrice,true) ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Plan.Price,native.Plan,false) ||
            grid.Items.OfType<SummaryRow>().FirstOrDefault(r=>r.IsPositionRow && r.PositionId==native.Id) is not
                {MemberIds:[var id],Kind:"pos",IsWork:false,IsFact:false,HasKids:false} row || id!=native.Id ||
            row.SystemId!=native.SystemId || row.Name!=native.Name || row.Unit!=native.Unit ||
            row.QtyRaw!=NumberText.QtyText(native.Qty) || row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw)return null;
        var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],[source.Ticket.Change]);
        if(!money.ContainsKey(id))return null;
        var visit=_summaryFeedVisit;var load=_summaryLoadVersion;var filter=_summaryTransportFilterVersion;
        var generation=_summaryViewRestoreGeneration;var options=CaptureSummaryProjectionOptions();
        var cursor=_scopedSummaryCursor;var seen=_summaryFeedObserved;var kinds=_summaryFeedKinds;
        var cache=CaptureSummaryPreparationCache();var plans=_scopedSummaryPlans;
        SummaryRow? paint=null;CrossSummaryFinancialFrame? frame=null;
        bool linked=false,retired=false;
        bool Owner()=>!retired && CrossFinancialSourceCurrent(source) && !_detached &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && _summaryMode=="kp" &&
            visit==_summaryFeedVisit && load==_summaryLoadVersion && generation==_summaryViewRestoreGeneration &&
            filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) && SummaryDisplayOwnerCurrent &&
            !_summaryReadOnlyShape && !_summarySupplierDialogOpen && !_summaryProjection.IsPending &&
            !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            ReferenceEquals(source.Tab,_scopedSummaryFinancial) && ReferenceEquals(cursor,_scopedSummaryCursor) &&
            ReferenceEquals(cursor,_summaryFeedBasis) && ReferenceEquals(seen,_summaryFeedObserved) &&
            ReferenceEquals(kinds,_summaryFeedKinds) && ReferenceEquals(plans,_scopedSummaryPlans) &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid,row) && (!linked || row.OwnsCrossFinancialMoney(paint!));
        bool Current()=>frame is not null && ReferenceEquals(frame,_crossSummaryFinancialFrame) && Owner() &&
            ReferenceEquals(_summaryDisplayMissing,frame.Projection.Missing) &&
            frame.Labels.All(p=>SummaryAggregateLabels.TryGetValue(p.Key,out var value) && ReferenceEquals(value,p.Value));
        void Complete(PendingCellOutcome outcome)
        {
            retired=true;
            if(ReferenceEquals(_crossSummaryFinancialFrame,frame))_crossSummaryFinancialFrame=null;
            if(paint is not null && row.OwnsCrossFinancialMoney(paint))row.LinkMoney(null);
            if(ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) && visit==_summaryFeedVisit)
            {
                _summaryMoneyRequest.Cancel();
                ClearSummaryAggregateLabels();
                PaintSummaryTileValues(baseline,_summaryMissingIndex);
                ShowSummaryMissingCaption();
            }
        }
        var result=new CrossFinancialRootPaint(Current,Complete,Owner);
        if(!Owner())return null;
        _=Build();
        return result;

        async Task Build()
        {
            using var request=_summaryMoneyRequest.Begin();
            try
            {
                var computed=await Task.Run(()=>
                {
                    var token=request.Token;
                    var parent=PrepareCrossFinancialParent(source,token);
                    if(parent is null || SqlServerCostSummary.OverlaySummaryMoney(data,[money],CostMissingPrice.None,out var same,token) is not {} next ||
                        !same)return (Parent:parent,Projection:(PreparedSummaryProjection?)null);
                    next=next with {DocumentTotals=parent.Document.Totals,SmrContract=parent.Document.Totals.Smr,Origin=null};
                    return (Parent:parent,Projection:PrepareSummaryProjection(next,options,token,cache));
                },request.Token);
                if(computed.Parent is not {} parent || computed.Projection is not {Result.AmountSnapshot.Exact:true} projection ||
                    !request.IsCurrent || !Owner())return;
                var byIdentity=projection.Result.Rows.ToDictionary(SummaryRowSequence.Identity,StringComparer.Ordinal);
                if(!byIdentity.TryGetValue(SummaryRowSequence.Identity(row),out paint))return;
                var live=grid.Items.OfType<SummaryRow>().Where(r=>r.IsTotalRow ||
                    r.IsSystemHeader && r.MemberIds.Contains(id)).ToArray();
                if(live.Length!=2 || live.Any(r=>!byIdentity.ContainsKey(SummaryRowSequence.Identity(r))))return;
                var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
                foreach(var header in live)labels.Add(header,byIdentity[SummaryRowSequence.Identity(header)]);
                row.LinkMoney(paint);linked=true;
                if(!Owner() || !PublishCrossSummaryMoney(projection.Result,projection.Missing,labels,parent.Document.Totals,Owner))return;
                frame=new(source,data,baseline,row,paint,projection,labels,parent,Owner);
                _crossSummaryFinancialFrame=frame;
                if(Current())
                {
                    StartupTrace.Mark("cross_financial_summary_source_exact");
                    CrossFinancialRootPaintReady(source.Burst,result);
                }
            }
            catch(OperationCanceledException) when(request.Token.IsCancellationRequested){}
            catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        }
    }

    // One bounded, affected system uses exactly the established group header
    // calculation. A large/changed membership or missing-price predicate
    // does not inherit a speculative aggregate; retain the passive route.
    private CrossSummaryJoint? PrepareCrossSummaryJoint(CrossSummaryFinancialFrame frame,SummaryRow row,CostSummaryRow native,
        IReadOnlyDictionary<long,CostSummaryRow> images,SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket)
    {
        if(!ReferenceEquals(frame,_crossSummaryFinancialFrame) || !frame.Owner() || native.Id!=ticket.Position ||
            row.PositionId!=native.Id || !GridSelectionScope.IsCurrentRow(SummaryGrid,row) ||
            !images.TryGetValue(native.Id,out var post) || CostMissingPriceIndex.FlagsOf(native)!=CostMissingPriceIndex.FlagsOf(post) ||
            ExtendCrossFinancialParent(frame.Source,frame.Parent,ticket) is not {} parent ||
            SqlServerCostSummary.OverlaySummaryMoney(frame.Projection.Input.Data,[images],CostMissingPrice.None,out var same,default) is not {} next ||
            !same)return null;
        next=next with {DocumentTotals=parent.Document.Totals,SmrContract=parent.Document.Totals.Smr,Origin=null};
        if(CostSummaryAmounts.TryUpdateSnapshot(frame.Projection.Result.AmountSnapshot,next) is not {Exact:true} amounts ||
            SummaryGrid.Items.OfType<SummaryRow>().FirstOrDefault(r=>r.IsSystemHeader && r.SystemId==native.SystemId) is not
                {SupplierGroupKey:null,MemberIds:{Length:>0 and <=256}} header || !header.MemberIds.Contains(native.Id))return null;
        var members=new List<SummaryRec>(header.MemberIds.Length);
        foreach(var id in header.MemberIds)
        {
            if(!CostRowPreview.TryGetUniqueById(next.Rows,id,SqlServerCostSummary.PreviewRowId,out var member) ||
                member.SystemId!=header.SystemId)return null;
            members.Add(ToRec(member));
        }
        var labels=new Dictionary<SummaryRow,SummaryRow>(frame.Labels,ReferenceEqualityComparer.Instance);
        var collapsed=frame.Projection.Options.CollapsedSystems.Contains(header.SystemId);
        labels[header]=SummaryRowFromGroup(header.SystemId,null,header.Name,members,AccumulateSummaryGroup(members),collapsed);
        if(labels.Keys.SingleOrDefault(r=>r.IsTotalRow) is not {} total)return null;
        var a=amounts.Amounts;
        var totalLabel=SetSummaryAmounts(new(),a.MaterialCost,a.MaterialSell,a.WorkCost,a.WorkSell);
        totalLabel.TotalCostText=SumText(a.TotalCost);totalLabel.TotalSellText=SumText(a.PositionSell);
        labels[total]=totalLabel;
        var projection=frame.Projection.Result with {AmountSnapshot=amounts,MCost=a.MaterialCost,MSell=a.MaterialSell,WCost=a.WorkCost,WSell=a.WorkSell};
        return new(frame,projection,labels,parent);
    }

    private sealed record SummaryFinancialRootOffer(ScopedFinancialBasis Basis,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlMaterialMarkupOriginal Operand,
        CostSummaryData Data,CostSummaryRow Native,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? Previous);

    // One ordinary physical row, an existing procurement ID and SQL NULL fact.
    // The financial graph, typed plan operand and displayed cost row must all
    // belong to the same current publication. Group selectors are not roots.
    private SummaryFinancialRootOffer? SummaryFinancialRoot(SummaryRow row,string column,EstimateDocument estimate)
    {
        if(column is not ("m_ucost" or "m_uprice" or "qty") || estimate.Locked ||
            !_isKp || _doc.IsStage || _inlineStagesOn || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _summaryReadOnlyShape || !SummaryDisplayOwnerCurrent || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} || id<=0 || id!=row.PositionId ||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,id,false) ||
            _scopedSummaryCursor is not {IsPartial:false} cursor ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            _scopedSummaryFinancial is not {} basis || !FinancialBasisCurrent(basis,cursor) ||
            ScopedSummaryNumericField(column) is not {} field ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,field))==true ||
            !FinancialRootAvailable(id,"summary",basis,field) ||
            _scopedSummaryPlans is not {} plans || !plans.TryGetValue(id,out var operand) ||
            basis.FinancialRoots?.Operands.TryGetValue(id,out var proved)!=true || !ReferenceEquals(operand,proved) ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,FactPrice:null,Fact:false,Kids:false,Work:false} ||
            native.NativeProcurementId!=operand.ProcurementId || operand.Fact.Value is not null ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || row.SupplierRaw!=native.Supplier ||
            row.QtyRaw!=NumberText.QtyText(native.Qty) ||
            row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw ||
            native.Plan!=native.UCost || SummaryPlanDisplay(operand.Plan.Price)!=native.Plan ||
            SummaryGrid is not {} grid || !GridSelectionScope.IsCurrentRow(grid,row))return null;

        var cells=basis.Original.Graph.Cells;
        bool Match(string name,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,name),out var raw) && raw.MatchesNative(value);
        bool Number(string name,decimal value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,name),out var raw) &&
            (raw.Value switch {null=>value==0m,double x when double.IsFinite(x)=>Money.FromDouble(x)==value,_=>false});
        if(!Match("system_id",native.SystemId) || !Match("name",operand.Plan.Identity.Name.Value) ||
            !Match("unit",operand.Plan.Identity.Unit.Value) || !Number("qty",native.Qty) || !Number("price",native.UPrice))
            return null;
        if(CrossFinancialRootOffer("summary",basis) is {} cross &&
            (_crossSummaryFinancialFrame is not {} borrowed || !ReferenceEquals(borrowed.Source.Burst,cross) ||
             !borrowed.Owner() || !grid.Items.OfType<SummaryRow>().Any(r=>r.IsSystemHeader && r.SystemId==row.SystemId &&
                r.MemberIds.Length is >0 and <=256 && r.MemberIds.Contains(id))))return null;
        if(!TryFinancialRootProjection(basis,id,field,out _,out _,out var latest) ||
            FinancialRootDisplayChain(latest) is null ||
            !SummaryFinancialRootPaintCurrent(row,latest))return null;
        return new(basis,plans,operand,data,native,latest);
    }

    private bool SummaryFinancialRootPaintCurrent(SummaryRow row,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? latest)
    {
        var drafts=_summaryMoneyDrafts.Values.Where(d=>ReferenceEquals(d.PriceOwner,row) && d.RootReservation is not null).ToArray();
        if(latest is null)return drafts.Length==0;
        return FinancialRootSummaryDraft(drafts) is {} prior && ReferenceEquals(prior.RootReservation,latest) &&
            ReferenceEquals(row.ShownMoney.Value,prior.RootDisplay);
    }

    private bool? TryQueueSummaryFinancialRoot(ScopedSummaryInlineEdit edit,string input)
    {
        if(edit.FinancialRoot is not {} offer) return _scopedCellBurst?.FinancialRootBasis is not null?false:null;
        var row=edit.Row;
        if(_estimate is not {} document || SummaryFinancialRoot(row,edit.Field,document) is not {} current ||
            !ReferenceEquals(offer.Basis,current.Basis) || !ReferenceEquals(offer.Plans,current.Plans) ||
            !ReferenceEquals(offer.Operand,current.Operand) || !ReferenceEquals(offer.Data,current.Data) ||
            !ReferenceEquals(offer.Native,current.Native) || !ReferenceEquals(offer.Previous,current.Previous) ||
            ScopedSummaryNumericField(edit.Field) is not {} field ||
            !ScopedSummaryInlineAdmissionCurrent(edit))return false;
        // An unsupported literal may still go through the established single
        // price route while idle, never while an independent series owns FIFO.
        if(!TryFinancialRootReservation(offer.Basis,row.PositionId,field,input,out var reservation) || reservation is null)
            return _scopedCellBurst?.FinancialRootBasis is not null || field=="qty"?false:null;
        if(!ReferenceEquals(offer.Previous,reservation.Previous))return false;
        var change=reservation.Change;

        var basis=offer.Basis;var native=offer.Native;var data=offer.Data;var grid=SummaryGrid;
        var items=grid.ItemsSource;var seen=_summaryFeedObserved;var kinds=_summaryFeedKinds;
        var supplier=_scopedSummarySuppliers;var session=_scopedSession;var options=CaptureSummaryProjectionOptions();
        var generation=_summaryViewRestoreGeneration;var filter=_summaryTransportFilterVersion;
        var id=native.Id;
        var qtyRaw=row.QtyRaw;var saleRaw=row.PriceUnitRaw;var costRaw=row.CostUnitRaw;
        // This continuation belongs to the immutable native owner and the
        // mounted collection, not the editor in focus. Other own row paints
        // may coexist; a replaced view/native proof cannot inherit this lease.
        bool Owns()=>!_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _visibleEstimateMode=="summary" && SummaryPanel.IsVisible && _summaryMode=="kp" &&
            edit.Nonce==_scopedReadNonce && edit.Connection==_sqlConnectionString && edit.Contract==_contractId &&
            session==_scopedSession && edit.Visit==_summaryFeedVisit && edit.LoadVersion==_summaryLoadVersion &&
            generation==_summaryViewRestoreGeneration && filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) &&
            !_summaryReadOnlyShape && SummaryDisplayOwnerCurrent && !_summarySupplierDialogOpen &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            ReferenceEquals(edit.Owner,_scopedCursor) && ReferenceEquals(edit.Owner,_scopedSummaryOwner) &&
            ReferenceEquals(edit.Cursor,_scopedSummaryCursor) && ReferenceEquals(edit.Cursor,_summaryFeedBasis) &&
            ReferenceEquals(seen,_summaryFeedObserved) && ReferenceEquals(kinds,_summaryFeedKinds) &&
            ReferenceEquals(basis,_scopedSummaryFinancial) && ReferenceEquals(offer.Plans,_scopedSummaryPlans) &&
            offer.Plans.TryGetValue(id,out var original) && ReferenceEquals(offer.Operand,original) &&
            ReferenceEquals(supplier,_scopedSummarySuppliers) && ReferenceEquals(edit.NumericOriginals,_scopedSummaryNumbers) &&
            ReferenceEquals(edit.Articles,_scopedSummaryArticles) && ReferenceEquals(data,_costSummaryData) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource) && GridSelectionScope.IsCurrentRow(grid,row) &&
            row.MemberIds is [var member] && member==id && row.PositionId==id && row.SystemId==native.SystemId &&
            row.Name==native.Name && row.Unit==native.Unit && row.SupplierRaw==native.Supplier &&
            row.QtyRaw==qtyRaw && row.PriceUnitRaw==saleRaw && row.CostUnitRaw==costRaw &&
            !row.IsFact && !row.SupplierMixed && row.SupplierGroupKey is null && !row.HasKids;
        var writerBasis=FinancialRootCommandBasis(basis);
        var cross=CrossFinancialRootOffer("summary",basis);
        CrossSummaryFinancialFrame? borrowed=null;
        if(cross is not null)
        {
            if(_crossSummaryFinancialFrame is not {} frame || !ReferenceEquals(frame.Source.Burst,cross) ||
                !ReferenceEquals(frame.Source.Tab,basis) || !ReferenceEquals(frame.Source.Parent,writerBasis) || !frame.Owner())return false;
            borrowed=frame;
        }
        bool PaintOwner()=>Owns() && (borrowed is null || ReferenceEquals(borrowed,_crossSummaryFinancialFrame) && borrowed.Owner());
        if(!PaintOwner() || ProjectSummaryRootMoney(row,native,data,change,PaintOwner,
                graph=>writerBasis.FinancialRoots!.OwnsCommand(graph,writerBasis.Original,id,field,reservation),reservation,borrowed) is not {} paint)return false;
        return QueueFinancialRoot(row,id,"summary",field,input,row.Name,basis,PaintOwner,paint.Begin,paint.Prepared,reservation:reservation);
    }
}
