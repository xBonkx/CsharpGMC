using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossMaterialsFinancialFrame(CrossFinancialCostSource Source,CostMaterialsData Data,
        MaterialsRow Row,MaterialsRow Header,MaterialsRow Paint,MaterialAggregate Aggregate,
        EstimateDeletePreview.RootSaleProjection Parent,Func<bool> Owner)
    {
        internal CrossFinancialProjectionPrefix<MaterialAggregate> Prefix=new(Aggregate,Parent,1,Source.Ticket);
    }
    private CrossMaterialsFinancialFrame? _crossMaterialsFinancialFrame;

    private CrossFinancialRootPaint? PrepareMaterialsCrossFinancialRootPaint(CrossFinancialCostSource source)
    {
        if(_crossMaterialsFinancialFrame is not null || _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible ||
            _materialsMode!="kp" || _materialsData is not {Locked:false} data || _materialsKpCounts is not {ExactDeltaSafe:true} grouped ||
            !ReferenceEquals(data,_materialsKpPublished) || MaterialsGrid is not {ItemsSource:{} items} grid ||
            _materialsById.GetValueOrDefault(source.Ticket.Position) is not {ParentId:null,Fact:null,Work:false,IsAreaSummary:false} native ||
            _scopedMaterialsMarkup is not {} markup || !ReferenceEquals(markup.Cursor,source.Tab.Cursor) ||
            !MatchesScopedMaterialsMarkup(native.Id,markup) || native.NativeProcurementId!=source.Ticket.Before.ProcurementId ||
            !CrossFinancialAmountMatches(source.Ticket.Before.Quantity,native.Qty,true) ||
            (_materialsKpRowIndex?.Matches(_materialsBuilt)==true?_materialsKpRowIndex.Position(native.Id):
                _materialsBuilt.FirstOrDefault(r=>r.PositionId==native.Id && !r.IsSub && !r.IsGroup && !r.IsSystemHeader)) is not
                {IsSub:false,IsGroup:false,IsSystemHeader:false,HasChildren:false,HasFact:false,Source:{} shown,
                    Parent:{IsSystemHeader:true} header} row || !ReferenceEquals(shown,native) || header.SystemId!=native.SystemId ||
            !GridSelectionScope.IsCurrentRow(grid,row) || !GridSelectionScope.IsCurrentRow(grid,header) ||
            ProjectFinancialRootMaterialMoney([source.Ticket.Change],source.Ticket.Field,native,row) is not {PreparedMoneyBatch:{} projected} paint ||
            projected.After.GetValueOrDefault(native.Id) is not {} after)return null;
        var cell=source.Ticket.Field=="qty"?MaterialDisplayCell.Quantity:MaterialDisplayCell.Sale;
        var batch=projected with {Scalar=cell,RootReservation=source.Ticket,RootCombined=after,RootDisplay=paint,
            Inputs=source.Command.Intent.Changes,NativeWriter=source.Command};
        var built=_materialsBuilt;var visit=_materialsFeedVisit;var order=_materialsOrderVersion;
        var load=_materialsLoadVersion;var sort=_materialsSort;var filter=ExportFilter();
        var cursor=_scopedMaterialsCursor;var seen=_materialsFeedObserved;var kinds=_materialsFeedKinds;
        var linked=false;var retired=false;
        CrossMaterialsFinancialFrame? frame=null;
        bool Owner()=>!retired && CrossFinancialSourceCurrent(source) && !_detached &&
            _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible && _materialsMode=="kp" &&
            visit==_materialsFeedVisit && order==_materialsOrderVersion && load==_materialsLoadVersion &&
            sort==_materialsSort && filter==ExportFilter() && _materialsRevision==_serverRevision &&
            !_materialsSearchDirty && !_materialsLoading && !_materialsBusy && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            ReferenceEquals(source.Tab,_scopedMaterialsFinancial) && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(cursor,_materialsFeedBasis) && ReferenceEquals(seen,_materialsFeedObserved) &&
            ReferenceEquals(kinds,_materialsFeedKinds) && ReferenceEquals(markup,_scopedMaterialsMarkup) &&
            ReferenceEquals(data,_materialsData) && ReferenceEquals(built,_materialsBuilt) && ReferenceEquals(grouped,_materialsKpCounts) &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(row.Source,native) && ReferenceEquals(row.Parent,header) &&
            GridSelectionScope.IsCurrentRow(grid,row) && GridSelectionScope.IsCurrentRow(grid,header) &&
            (!linked || row.OwnsCrossFinancialMoney(paint));
        bool Current()=>frame is not null && ReferenceEquals(frame,_crossMaterialsFinancialFrame) && Owner() &&
            frame.Prefix.View.Headers.All(p=>ReferenceEquals(p.Key.AggregateMoney,p.Value)) &&
            MaterialsView?.MatContractPreview.Visibility==System.Windows.Visibility.Visible;
        void Complete(PendingCellOutcome outcome)
        {
            retired=true;
            if(ReferenceEquals(_crossMaterialsFinancialFrame,frame))_crossMaterialsFinancialFrame=null;
            // A native publication wins. Clear only the exact old borrowed
            // label, even when WPF has already reused its row instance.
            if(row.OwnsCrossFinancialMoney(paint))row.LinkMoney(null);
            if(ReferenceEquals(data,_materialsData) && visit==_materialsFeedVisit)
                ResetMaterialsAggregate(restoreTiles:true);
        }
        var result=new CrossFinancialRootPaint(Current,Complete,Owner);
        if(!Owner())return null;
        _=Build();
        return result;

        async Task Build()
        {
            using var request=_materialsAggregateWork.Begin();
            try
            {
                // The parent task is already running on the source ticket.
                // Independently patch the one exact warm section using the
                // grouped counts; no second full row sum or header walk.
                var parentTask=PrepareCrossFinancialParent(source,request.Token);
                var aggregateTask=Task.Run(()=>ProjectMaterialsAggregate(data,"kp",[header],[batch],grouped,null,
                    request.Token,exactOnly:true),request.Token);
                await Task.WhenAll(parentTask,aggregateTask);
                if(await parentTask is not {} parent || await aggregateTask is not {} aggregate ||
                    !request.IsCurrent || !Owner())return;
                row.LinkMoney(paint);linked=true;
                if(!Owner())return;
                PublishMaterialsAggregate(aggregate,grouped.Total,Owner);
                if(!Owner())return;
                PaintMaterialsContractPreview(parent.Document.Totals,parent.Document,publicationCurrent:Owner);
                if(!Owner())return;
                frame=new(source,data,row,header,paint,aggregate,parent,Owner);
                _crossMaterialsFinancialFrame=frame;
                if(Current())
                {
                    StartupTrace.Mark("cross_financial_materials_sparse_source");
                    StartupTrace.Mark("cross_financial_materials_source_exact");
                    CrossFinancialRootPaintReady(source.Burst,result);
                }
            }
            catch(OperationCanceledException) when(request.Token.IsCancellationRequested){}
            catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        }
    }

    private sealed record CostCurrentMaterialsQuantityRole(ScopedFinancialBasis Financial,
        ScopedMaterialsMarkupBasis Snapshot,SqlMaterialMarkupOriginal Original)
    {
        internal bool Matches(CostCurrentMaterialsQuantityRole? other) => other is not null &&
            ReferenceEquals(Financial,other.Financial) && ReferenceEquals(Snapshot,other.Snapshot) &&
            ReferenceEquals(Original,other.Original);
    }

    // Only the mounted, newer Materials publication may offer this exclusive
    // literal. No stale parent series or direct quantity route is opened.
    private CostCurrentMaterialsQuantityRole? CostCurrentMaterialsQuantity(MaterialsRow row,string field,SqlWriteFeedCursor cursor)
    {
        if(field!="qty" || _estimate is not {Locked:false} document || !ScopedEstimateReady(document) ||
            _scopedWritePending || _scopedConfirmedReadback is not null || _inputReadback is not null ||
            _financialRootPassive is not null || _scopedReadNonce is not {} nonce ||
            _materialsSalePreviews.Count!=0 || _materialsLoading || _materialsBusy || _materialsFilterDeferred ||
            _materialsMode!="kp" || _materialsSort!="kp" || ExportFilter() is not {NoCost:false,NoPrice:false,SystemId:null} ||
            _visibleEstimateMode!="materials" || _materialsData is not {} data || !ReferenceEquals(data,_materialsKpPublished) ||
            row is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,HasFact:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:>0} source} ||
            row.PositionId!=source.Id || !_materialsById.TryGetValue(source.Id,out var shown) || !ReferenceEquals(source,shown) ||
            _scopedMaterialsCells?.Numbers.ContainsKey((source.Id,field))==true ||
            _scopedMaterialsFinancial is not {} cost || !ReferenceEquals(cursor,_scopedMaterialsCursor) ||
            !CostCurrentPriceOwner(cost,cursor,_scopedCursor,_materialsFeedObserved,_materialsFeedBasis,_materialsFeedObserved,
                _materialsFeedKinds,nonce,_sqlConnectionString,_scopedSession) ||
            _scopedMaterialsMarkup is not {} markup || !ReferenceEquals(markup.Cursor,cursor) ||
            !markup.Originals.TryGetValue(source.Id,out var operand) ||
            cost.FinancialRoots is not {} series || !series.Operands.TryGetValue(source.Id,out var native) ||
            !ReferenceEquals(operand,native) || !series.CanReserve(cost.Original,source.Id,field) ||
            operand.ProcurementId!=source.NativeProcurementId || operand.Fact.Value is not null ||
            operand.Quantity is not {Value: double quantity} raw || !double.IsFinite(quantity) || Money.FromDouble(quantity)!=source.Qty ||
            source.NativeReadValues?.MatchesSaleBefore("qty",raw)!=true ||
            SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,"qty").Value is not null ||
            !MatchesScopedMaterialsMarkup(source.Id,markup) || row.Name!=source.Name || row.Unit!=source.Unit ||
            row.Plan!=source.Plan || row.UnitCost!=source.Plan || row.Price!=source.Price ||
            row.CostRaw!=MaterialsPlanInput(source) || row.PriceRaw!=MaterialsSaleInput(source) ||
            row.QtyRaw!=source.Qty.ToString("0.############################",Ru))return null;
        return new(cost,markup,operand);
    }

    // A client sale does not change billed cost. Retain the exact native
    // fact (including zero) and procurement identity; other fields still
    // require a NULL invoice cost.
    private (ScopedFinancialBasis Financial, ScopedMaterialsMarkupBasis Snapshot, SqlMaterialMarkupOriginal Original,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? Previous)?
        MaterialsFinancialRootOperand(MaterialsRow row,string field,SqlWriteFeedCursor cursor,bool groupScalar=false,bool scalarLane=false)
    {
        // The native first-supplier lane owns only a distinct typed price.
        // A pre-existing direct-price adapter cannot borrow its generated slot.
        var afterCompanyFirst=_scopedCellBurst?.CompanyFirstMaterial is not null;
        // Same renders a one-member cohort as the physical row itself. Quantity
        // is not a group formula: only that proven singleton can use the normal
        // root FIFO. Expanded children and synthetic aggregates never qualify.
        var sameQuantity=field=="qty" && _doc.CompanyId is >0 && _materialsMode=="same" &&
            _materialsData is {} data && MaterialsSameSingletonCurrent(row,data);
        var mixedQuantity=groupScalar && !scalarLane && sameQuantity && CompanyMaterialsGroupQuantityCandidate(row,field);
        var sameLabel=!groupScalar && field is ("name" or "unit") && _materialsMode=="same" && _doc.CompanyId is >0 &&
            SameCostSingletonLabelPrefix(row.PositionId);
        if(field is not ("purchase_price" or "price" or "qty" or "cost_note" or "name" or "unit") ||
            (groupScalar ? _materialsMode!="same" || field is not ("price" or "purchase_price") && !mixedQuantity : _materialsMode!="kp" && !sameQuantity && !sameLabel) || _visibleEstimateMode!="materials" ||
            _materialsMode=="same" && _scopedCellBurst is {FinancialTextReservations.Count:>0} && !sameLabel ||
            _materialsFilterDeferred || _materialsLoading || _materialsBusy || _inlineStagesOn ||
            _estimate is not {Locked:false} || !_isKp || _doc.IsStage ||
            row is not { IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false} source } ||
            row.HasFact!=source.Fact.HasValue || field!="price" && row.HasFact ||
            source.Id!=row.PositionId || _scopedMaterialsFinancial is not {} basis ||
            !FinancialBasisCurrent(basis,cursor) ||
            (groupScalar && !scalarLane ? !FinancialRootBasisCurrent(basis,"materials") || !FinancialRootScalarNativeReady(row.PositionId,basis,field) :
                field=="cost_note"?_scopedMaterialsCells?.AdditionalText.TryGetValue((row.PositionId,field),out var note)!=true ||
                !note.IsIndependentCompanyRootMaterialNote || !FinancialRootNoteAvailable(row.PositionId,"materials",basis,note) ||
                row.NoteText!=source.CostNote || source.CostNote!=(note.OriginalNote.Value as string??"") :
                field is ("name" or "unit")?MaterialsCostTabIdentity(row,field,cursor) is not {} identity ||
                    !FinancialRootIdentityAvailable(row.PositionId,"materials",basis,identity,field):
                !FinancialRootAvailable(row.PositionId,"materials",basis,field)) ||
            !groupScalar && !sameQuantity && !afterCompanyFirst && (field=="qty" && _scopedMaterialsCells?.Numbers.ContainsKey((source.Id,field))==true ||
             field=="price" && ScopedExistingMaterialsPrice(row,field,cursor) is not null) ||
            _scopedMaterialsMarkup is not {} snapshot || !ReferenceEquals(snapshot.Cursor,cursor) ||
            !snapshot.Originals.TryGetValue(source.Id,out var operand) ||
            basis.FinancialRoots?.Operands.TryGetValue(source.Id,out var native)!=true || !ReferenceEquals(native,operand) ||
            operand.ProcurementId!=source.NativeProcurementId || source.Fact.HasValue!=(operand.Fact.Value is not null) ||
            (operand.Fact.Value is not null && (field!="price" || source.NativeCostValues?.MatchesBefore("cost_price",operand.Fact)!=true)) ||
            !_materialsById.TryGetValue(source.Id,out var shown) || !ReferenceEquals(shown,source) ||
            !MatchesScopedMaterialsMarkup(source.Id,snapshot) || row.Name!=source.Name || row.Unit!=source.Unit ||
            row.Plan!=source.Plan || row.UnitCost!=source.UnitCost || row.CostRaw!=MaterialsPlanInput(source) ||
            row.Price!=source.Price || row.PriceRaw!=MaterialsSaleInput(source) ||
            row.QtyRaw!=source.Qty.ToString("0.############################",Ru) ||
            !basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,source.Id,"qty"),out var qty) ||
            !(qty.Value is double raw && double.IsFinite(raw) && Money.FromDouble(raw)==source.Qty ||
              qty.Value is null && source.Qty==0m)) return null;
        // The group lane separately proves the complete disjoint selector and
        // retained owner. Its true physical row uses the same native source as
        // the ordinary editor, without asking the scalar-only FIFO for admission.
        if(groupScalar && !scalarLane)return MaterialsFinancialRootPaintCurrent(row,null)?(basis,snapshot,operand,null):null;
        if(field is "cost_note" or "name" or "unit")return (basis,snapshot,operand,null);
        // The sealed independent root already proves the exact parent,
        // formula map and absent/present NULL-fact procurement witness. The
        // standalone plan graph's extra procurement-presence requirement and
        // full incoming-link scan cannot decide this scalar FIFO admission.
        if(!TryFinancialRootProjection(basis,source.Id,field,out _,out _,out var latest) ||
            FinancialRootDisplayChain(latest) is null ||
            !MaterialsFinancialRootPaintCurrent(row,latest))return null;
        return (basis,snapshot,operand,latest);
    }

    private bool MaterialsFinancialRootPaintCurrent(MaterialsRow row,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? latest)
    {
        var previews=_materialsSalePreviews.Where(p=>ReferenceEquals(p.Key.Row,row) && p.Value.Batch?.RootReservation is not null).ToArray();
        if(latest is null)return previews.Length==0;
        if(previews.Length==0 || previews.Any(p=>p.Value.Uncertain || p.Value.SupersededFinancial ||
                p.Value.Visit!=_materialsFeedVisit || !ReferenceEquals(p.Value.Snapshot,_materialsData)) ||
            FinancialRootMaterialBatch(previews.Select(p=>p.Value.Batch!).ToArray()) is not {} last ||
            !ReferenceEquals(last.RootReservation,latest) || last.RootDisplay is not {} combined)return false;
        return previews.All(p=>p.Key.Scalar is {} cell &&
            row.OwnsFinancialRootPaint(cell,p.Value.Token,p.Value.SettledAfter!=long.MaxValue,combined));
    }

    private static MaterialsRow? ProjectFinancialRootMaterialMoney(IReadOnlyList<SqlWriteChange> changes,string field,
        CostMaterialsPosition source,MaterialsRow row)
    {
        if(changes.Count==0)return null;
        var sources=new Dictionary<long,CostMaterialsPosition>{{source.Id,source}};
        if(ProjectMaterialsMoney(changes,field,sources,[row]).GetValueOrDefault(row) is {} projected)return projected;
        // A later actual ticket can return every field to the authoritative
        // source. The money remains that exact original, not an empty draft.
        if(!changes.All(c=>c.Expected.Equals(c.Desired)))return null;
        var unchanged=MaterialsPositionRow(source,"");
        unchanged.PreparedMoneyBatch=new(sources,sources){Inputs=changes};
        return unchanged;
    }

    private void RetireDependentMaterialsRootPaint(MaterialsRow row,SqlFinancialGraphCommand.FinancialRootSeries.Reservation failed,
        CostMaterialsData snapshot,PendingCellOutcome outcome)
    {
        if(outcome==PendingCellOutcome.Confirmed || !ReferenceEquals(snapshot,_materialsData))return;
        var affected=_materialsSalePreviews.Where(p=>ReferenceEquals(p.Key.Row,row) &&
            ReferenceEquals(p.Value.Snapshot,snapshot) && p.Value.Batch?.RootReservation is {} latest &&
            FinancialRootDisplayChain(latest)?.Any(token=>ReferenceEquals(token,failed))==true).ToArray();
        foreach(var (key,preview) in affected)
        {
            if(!_materialsSalePreviews.TryGetValue(key,out var current) || !ReferenceEquals(current,preview))continue;
            // Only a newer dependent token on a failed native prefix can be
            // retired. An older successful receipt never clears the newer edit.
            if(outcome==PendingCellOutcome.Rejected)_materialsSalePreviews.Remove(key);
            else preview.Uncertain=true;
            row.CompleteSalePreview(preview.Token,outcome);
            if(key.Scalar==MaterialDisplayCell.Quantity && QuantityPreviews.TryGetValue(row,out var display) &&
                _costTabPreviews.TryGetValue(display,out var pending) && ReferenceEquals(pending.Row,row))
                ClearCostTabIdentityPreview(pending);
        }
        if(affected.Length!=0)
        {
            if(outcome==PendingCellOutcome.Uncertain)row.InvalidateFinancialRootPaint();
            QueueMaterialsAggregate();
        }
    }

    // A null offer means the original (idle) formula/graph editor may handle
    // the input. Never fall into it while a prior independent series owns FIFO.
    private bool? TryQueueMaterialsFinancialRoot(ScopedMaterialsEditor editor,string input,bool groupedStandalone=false,Action? onReserved=null)
    {
        var row=editor.Row;var field=editor.Field;
        if(editor.FinancialRoot is not {} plan) return _scopedCellBurst?.FinancialRootBasis is not null?false:null;
        bool sameSingleton=groupedStandalone || field is ("qty" or "name" or "unit") && _materialsMode=="same";
        if(sameSingleton && (!MaterialsSameSingletonCurrent(row,editor.Snapshot) ||
            _scopedCellBurst is {} active && (active.GroupLane is not null || !ReferenceEquals(active.FinancialRootBasis,plan.Financial))))return false;
        if(MaterialsFinancialRootOperand(row,field,editor.Cursor,groupScalar:groupedStandalone,scalarLane:groupedStandalone) is not {} current ||
            !ReferenceEquals(plan.Financial,current.Financial) || !ReferenceEquals(plan.Snapshot,current.Snapshot) ||
            !ReferenceEquals(plan.Original,current.Original) || !ReferenceEquals(plan.Previous,current.Previous)) return false;
        if(row.Source is not {} source || MaterialsGrid is not {} grid)return false;
        CrossMaterialsFinancialFrame? borrowed=null;
        var owner=_scopedCursor;var observed=_materialsFeedObserved;var kinds=_materialsFeedKinds;
        var session=_scopedSession;var connection=_sqlConnectionString;var items=grid.ItemsSource;
        var load=_materialsLoadVersion;var order=_materialsOrderVersion;var filter=ExportFilter();var built=_materialsBuilt;
        bool Owns()=>!_detached && _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible &&
            (sameSingleton?MaterialsSameSingletonCurrent(row,editor.Snapshot):_materialsMode=="kp") &&
            editor.Nonce==_scopedReadNonce && session==_scopedSession &&
            editor.Contract==_contractId && connection==_sqlConnectionString && _materialsRevision==_serverRevision &&
            editor.Visit==_materialsFeedVisit && load==_materialsLoadVersion && order==_materialsOrderVersion &&
            filter==ExportFilter() && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(editor.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(editor.Cursor,_materialsFeedBasis) && ReferenceEquals(observed,_materialsFeedObserved) &&
            ReferenceEquals(kinds,_materialsFeedKinds) && ReferenceEquals(plan.Financial,_scopedMaterialsFinancial) &&
            ReferenceEquals(plan.Snapshot,_scopedMaterialsMarkup) &&
            plan.Snapshot.Originals.TryGetValue(source.Id,out var same) && ReferenceEquals(plan.Original,same) &&
            ReferenceEquals(editor.Originals,_scopedMaterialsCells) && ReferenceEquals(editor.Snapshot,_materialsData) &&
            ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) &&
            ReferenceEquals(editor.SupplierBasis,_scopedMaterialsSupplier) && ReferenceEquals(source,row.Source) &&
            _materialsById.TryGetValue(source.Id,out var shown) && ReferenceEquals(source,shown) &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            GridSelectionScope.IsCurrentRow(grid,row) && editor.Ids is [var id] && id==source.Id && row.PositionId==id &&
            source.NativeProcurementId==plan.Original.ProcurementId && (source.Fact is null || field=="price") &&
            !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
            !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            (borrowed is null || ReferenceEquals(borrowed,_crossMaterialsFinancialFrame) && borrowed.Owner());
        // Admission alone binds the visible editor. Once accepted, the FIFO's
        // persistent owner is the immutable source/typed snapshot above plus
        // exact live collection membership (not keyboard focus or selection).
        // A later own pending display does not become a new native original.
        bool Admitting()=>Owns() &&
            row.Name==source.Name && row.Unit==source.Unit && row.Plan==source.Plan &&
            row.UnitCost==source.UnitCost && row.Price==source.Price && row.CostRaw==MaterialsPlanInput(source) &&
            row.PriceRaw==MaterialsSaleInput(source) && row.QtyRaw==source.Qty.ToString("0.############################",Ru) &&
            row.HasFact==source.Fact.HasValue;
        if(!Admitting())return false;
        if(field=="cost_note")
        {
            if(editor.Originals.AdditionalText.TryGetValue((source.Id,field),out var note)!=true ||
                !note.IsIndependentCompanyRootMaterialNote || !FinancialRootNoteAvailable(source.Id,"materials",plan.Financial,note))return false;
            var desired=note.DesiredFromInput(input);
            if(desired.Equals(note.OriginalNote))return true;
            return QueueCompanyRow(row,source.Id,"Материалы: "+row.Name,input,plan.Financial,null,Owns,
                ()=>Admitting()?BeginMaterialsCellDisplay(editor,desired.Value as string??"",MaterialDisplayCell.Note):null,
                addressedNote:note,financialField:field);
        }
        if(field is "name" or "unit")
        {
            if(editor.CostTabIdentity is not {} identity || !ReferenceEquals(identity,MaterialsCostTabIdentity(row,field,editor.Cursor)))return false;
            var queued=TryQueueFinancialRootIdentityText(row,source.Id,"Материалы: "+row.Name,field,input,plan.Financial,identity,Owns,
                prepared=>Admitting()?BeginCostTabIdentityPreview(row,field,(string?)prepared.Intent.Changes[0].Desired.Value??""):null,
                editorCurrent:sameSingleton?Admitting:null);
            // A merge changes membership. Only the exact idle estimate
            // selector can own that regrouping, never a generic scalar.
            return sameSingleton && queued is null && MaterialsEstimateLabel(row,field,editor.Cursor) is null ? false : queued;
        }
        // Materials has historically treated an empty quantity edit as zero.
        var literal=field=="qty" && string.IsNullOrWhiteSpace(input)?"0":input;
        if(!TryFinancialRootReservation(plan.Financial,row.PositionId,field,literal,out var reservation) || reservation is null)
            return field=="purchase_price" && FinancialRootInputUnchanged(plan.Financial,row.PositionId,field,literal) ? true :
                _scopedCellBurst?.FinancialRootBasis is not null || field=="qty" || field=="purchase_price" && !groupedStandalone ? false : null;
        if(!ReferenceEquals(plan.Previous,reservation.Previous) || FinancialRootDisplayChain(reservation) is not {} chain ||
            FinancialRootDisplayChanges(chain) is not {} folded || !MaterialsFinancialRootPaintCurrent(row,reservation.Previous))return false;
        // The latest field token renders its own terminal value relative to
        // the immutable row; the combined image folds all native reservations.
        var price=reservation.Change;
        var cell=field switch {"qty"=>MaterialDisplayCell.Quantity,"price"=>MaterialDisplayCell.Sale,_=>MaterialDisplayCell.Cost};
        var fieldChange=folded.Single(c=>c.Target==price.Target);
        var painted=ProjectFinancialRootMaterialMoney([fieldChange],field,source,row);
        if(painted?.PreparedMoneyBatch is not {} single) return false;
        var combined=folded.Length==1?painted:ProjectFinancialRootMaterialMoney(folded,field,source,row);
        if(combined?.PreparedMoneyBatch?.After.GetValueOrDefault(source.Id) is not {} final)return false;
        var batch=single with {Inputs=[price],Scalar=cell,RootReservation=reservation,RootCombined=final,RootDisplay=combined};
        painted.PreparedMoneyBatch=batch;
        var writerBasis=FinancialRootCommandBasis(plan.Financial);
        var cross=CrossFinancialRootOffer("materials",plan.Financial);
        CrossFinancialProjectionPrefix<MaterialAggregate>? priorPrefix=null,joint=null;
        if(cross is not null)
        {
            if(_crossMaterialsFinancialFrame is not {} frame || !ReferenceEquals(frame.Source.Burst,cross) ||
                !ReferenceEquals(frame.Source.Tab,plan.Financial) || !frame.Owner() ||
                !ReferenceEquals(frame.Source.Parent,writerBasis) ||
                row.Parent is not {IsSystemHeader:true} header || header.SystemId!=source.SystemId ||
                !GridSelectionScope.IsCurrentRow(grid,header))return false;
            var prior=frame.Prefix;
            if(prior.Prepare(frame.Source,reservation,(aggregate,_)=>
                ExtendExactMaterialsAggregate(aggregate,header,batch,CancellationToken.None)) is not {} next)return false;
            borrowed=frame;priorPrefix=prior;joint=next;
        }

        if(!Admitting())return false;
        var text=field switch {"qty"=>painted.QtyText,"price"=>painted.PriceText,_=>painted.CostText};
        Action<PendingCellOutcome>? Paint()
        {
            bool PrefixCurrent()=>borrowed is null || priorPrefix is not null && joint is not null &&
                ReferenceEquals(borrowed.Prefix,priorPrefix);
            if(!Admitting() || !PrefixCurrent() || !MaterialsFinancialRootPaintCurrent(row,reservation.Previous))return null;
            var money=BeginMaterialsCellDisplay(editor,text,cell,painted,combined,queueAggregate:borrowed is null);
            if(money is null)return null;
            Action<PendingCellOutcome>? quantity=null;
            if(field=="qty")
            {
                if(!Owns()){money(PendingCellOutcome.Rejected);return null;}
                quantity=BeginCostTabIdentityPreview(row,"qty",painted.QtyText);
            }
            if(Owns() && PrefixCurrent() && borrowed is not null && priorPrefix is not null && joint is not null)
            {
                // The entire preceding prefix and this new root have an exact
                // sparse group/contract result BEFORE reservation, so a newer
                // edit cannot restore a previous subtotal.
                PublishMaterialsAggregate(joint.View,priorPrefix.View.Tiles,Owns);
                if(Owns() && PrefixCurrent())PaintMaterialsContractPreview(joint.Parent.Document.Totals,joint.Parent.Document,
                    publicationCurrent:()=>Owns() && PrefixCurrent());
                if(Owns())StartupTrace.Mark("cross_financial_materials_joint_exact");
            }
            if(Owns() && PrefixCurrent())return outcome=>
            {
                try{quantity?.Invoke(outcome);}
                finally
                {
                    try{money(outcome);}
                    finally{RetireDependentMaterialsRootPaint(row,reservation,editor.Snapshot,outcome);}
                }
            };
            quantity?.Invoke(PendingCellOutcome.Rejected);money(PendingCellOutcome.Rejected);
            if(borrowed?.Owner()==true)
            {
                PublishMaterialsAggregate(borrowed.Prefix.View,borrowed.Prefix.View.Tiles,borrowed.Owner);
                PaintMaterialsContractPreview(borrowed.Prefix.Parent.Document.Totals,borrowed.Prefix.Parent.Document,publicationCurrent:borrowed.Owner);
            }
            return null;
        }
        Action<PendingCellOutcome>? Prepared(SqlWritePreparedCommand prepared)
        {
            // Promote the exact same preview rows to the real command proof.
            // Replace, rather than mutate, the batch captured by any older
            // aggregate worker; QueueMaterialsAggregate cancels that frame.
            if(Owns() && prepared.Adapter is SqlFinancialGraphCommand graph &&
                writerBasis.FinancialRoots!.OwnsCommand(graph,writerBasis.Original,source.Id,field,reservation) &&
                prepared.Intent.Changes.Contains(price) && _materialsSalePreviews.TryGetValue((row,cell),out var preview) &&
                ReferenceEquals(preview.Batch,batch))
            {
                preview.Batch=batch with {Inputs=prepared.Intent.Changes,NativeWriter=prepared};
                if(borrowed is null)QueueMaterialsAggregate();
            }
            return null;
        }
        var accepted=QueueFinancialRoot(row,source.Id,"materials",field,literal,"Материалы: "+row.Name,plan.Financial,Owns,Paint,Prepared,
            reservation:reservation,onReserved:onReserved);
        // Advance the immutable display operands only after the actual common
        // FIFO has accepted the reservation and its projected row. Until then
        // the prior exact frame remains available for a rejected preview.
        if(accepted && borrowed is not null && priorPrefix is not null && joint is not null &&
            ReferenceEquals(borrowed,_crossMaterialsFinancialFrame))
            CrossFinancialProjectionPrefix<MaterialAggregate>.Commit(borrowed.Source,ref borrowed.Prefix,priorPrefix,joint);
        return accepted;
    }
}
