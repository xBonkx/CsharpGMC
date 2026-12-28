using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // UI-thread state. Never substitute this projection for _estimate, export,
    // revision, Undo or a SQL receipt. Keep the whole accepted series until readback.
    private readonly List<EstimateEditPreview.Edit> _cellMoneyEdits = new();
    private long _cellMoneyGeneration;
    private readonly GridProjectionSlot _cellMoneyProjection = new();
    private readonly GridSearchRequestSlot _cellMoneyCalculation = new();
    private bool _cellMoneyPreviewActive, _cellMoneyUnknown, _cellMoneyWorkerRunning;
    private bool _cellMoneyWaiting;
    private sealed record ExactUnchangedMoney(EstimateDocument Source,EstimateDocument Result,ScopedCellBurst Burst,ScopedCellInput Input);
    private (long Generation,ExactUnchangedMoney Ready)? _cellMoneyReady;
    // A display-only accumulator for this exact ordinary financial-root owner.
    // The full canonical proof runs once, never once per reserved qty/price.
    private bool _rootSaleMode;
    private ScopedCellBurst? _rootSaleBurst;
    private EstimateDeletePreview.RootSaleProjection? _rootSaleMoney;
    private int _rootSalePublished;
    // Certified on the existing owned read worker, keyed by the exact DTO
    // (not the document ID or displayed decimal). Never retain a global owner
    // or an editable original from a provisional image.
    private sealed record OrdinaryOpeningRootMoney(SqlWriteFeedCursor Cursor,ScopedCells Cells,
        SqlEstimateIdentityOriginal Identity,string Nonce,EstimateDeletePreview.RootSaleProjection Projection);
    private readonly ConditionalWeakTable<EstimateDocument,OrdinaryOpeningRootMoney> _ordinaryOpeningRootMoney=new();
    private OrdinaryOpeningRootMoney? _ordinaryRootSaleBasis;

    private void CaptureOrdinaryOpeningRootMoney(EstimateDocument document,DocRow metadata,SqlWriteFeedCursor cursor,
        ScopedCells? cells,SqlEstimateIdentityOriginal? identity,string nonce,CancellationToken token)
    {
        if(document is not {Locked:false,MoneyFromStages:false,RoundRows:not null} || cursor.IsPartial ||
            metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:null,BaseContractId:null} ||
            document.ContractId!=metadata.Id || cells is null || identity is not {EstimateCells:true} || identity.Nonce!=nonce ||
            identity.Owner is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,BaseContractId:null,CompanyId:null,AgreementId:null,AnnexNumber:""} ||
            identity.Owner.ContractId!=document.ContractId || identity.Owner.ObjectId!=metadata.ObjectId ||
            identity.Owner.ProtocolEpoch!=cursor.ProtocolEpoch || identity.Owner.Form!=document.Form ||
            _ordinaryOpeningRootMoney.TryGetValue(document,out _))return;
        using var timing=StartupTrace.MeasureElapsed("estimate_open_ordinary_root_sale_basis");
        try
        {
            if(EstimateDeletePreview.RootSaleProjection.Capture(document,token) is {} prepared)
                _ordinaryOpeningRootMoney.GetValue(document,_=>new(cursor,cells,identity,nonce,prepared));
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException or InvalidOperationException)
        { /* Optional display-only proof; preserve the ordinary fallback. */ }
    }

    private bool OrdinaryRootSaleCurrent(EstimateDocument snapshot,ScopedCellBurst burst,OrdinaryOpeningRootMoney basis) =>
        OrdinaryEstimateMoneyOwner && PhysicalRootMoneyView && _doc.CompanyId is null &&
        burst is {FinancialRootBasis:null,LinkedPriceSeries:null,LinkedQuantities:null,CostTabOwner:null,PurchasePair:null} &&
        ReferenceEquals(basis.Projection.Source,snapshot) && ReferenceEquals(basis.Cursor,burst.Cursor) &&
        ReferenceEquals(basis.Cursor,_scopedCursor) && ReferenceEquals(basis.Cells,_scopedCells) &&
        ReferenceEquals(basis.Identity,_scopedEstimateIdentity) && ReferenceEquals(basis.Cursor,_scopedIdentityCursor) &&
        basis.Nonce==burst.Nonce && basis.Identity.Owner==_scopedStructureIdentity && ScopedCellBurstCurrent(burst);

    private bool RootSaleOwner(EstimateDocument snapshot)
    {
        if(!ReferenceEquals(snapshot,_estimate)||
            _visibleEstimateMode!="estimate"||!EstimateTablePanel.IsVisible||_detached||
            _serverConflict||_saveError is not null||_scopedUnresolved is not null||
            _scopedCellBurst is not {CostTabOwner:null} burst||
            !(PhysicalRootMoneyView || SingletonGroupedRootSalePrefix(snapshot,burst)) ||
            _rootSaleMode&&!ReferenceEquals(_rootSaleBurst,burst)||
            !ReferenceEquals(burst.Document,snapshot)||!ReferenceEquals(burst.Cursor,_scopedCursor)||
            _bulkMoneyBasis is not null||_pendingEstimateInserts.Count!=0||_bulkInsertPreview is not null||
            _draftDeleteHiddenIds.Count!=0||_cellMoneyUnknown)return false;
        if(_ordinaryRootSaleBasis is {} plain) return OrdinaryRootSaleCurrent(snapshot,burst,plain);
        if(burst.LinkedQuantities is {} qty)
            return snapshot.MoneyFromStages && _scopedEstimateFinancial is {} qtyBasis && ReferenceEquals(qtyBasis.LinkedQuantities,qty) &&
                ReferenceEquals(_scopedIdentityCursor,burst.Cursor) && FinancialBasisCurrent(qtyBasis,burst.Cursor) &&
                _scopedEstimateIdentity is {} identity && identity.Nonce==burst.Nonce && qtyBasis.Original.Identity==identity.Owner &&
                _doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null} && !snapshot.Locked;
        if(!snapshot.MoneyFromStages && burst.LinkedPriceSeries?.IsHistorical!=true)
            return OrdinaryEstimateMoneyOwner && burst.FinancialRootBasis?.FinancialRoots is not null &&
                ReferenceEquals(burst.FinancialRootBasis,_scopedEstimateFinancial);
        // Only addressed-only linked sales, whose native proof excludes
        // any stage/copy/act DML. Keep the existing linked FIFO and the exact
        // same parent document, financial owner and complete cursor.
        return _doc is {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null} && !snapshot.Locked &&
            burst is {FinancialRootBasis:null,LinkedPriceSeries:{RootOnlyPrice:true} series} &&
            (series.IsHistorical?_historicalKpSale:_scopedEstimateFinancial) is {} basis && ReferenceEquals(basis.LinkedPriceSeries,series) &&
            FinancialBasisCurrent(basis,_scopedCursor) && basis.Original.FixtureNonce==_scopedReadNonce;
    }

    private void AbandonRootSaleMoney()
    {
        if(!_rootSaleMode)return;
        _rootSaleMode=false;_rootSaleBurst=null;_rootSaleMoney=null;_rootSalePublished=0;_ordinaryRootSaleBasis=null;
        // A sparse waiting frame must not mask a newly uncertain full one.
        _cellMoneyWaiting=false;
    }

    private bool MarkRootSaleSectionPending(EstimateDocument snapshot)
    {
        if(!RootSaleOwner(snapshot) || CurrentMoneyRowIndex is not {} index ||
            _cellMoneyEdits.Count==0 || index.MountedPosition(_cellMoneyEdits[^1].PositionId) is not {} root ||
            index.FindSection(root.Source.SystemId) is not {} section) return false;
        int? parentId=section.Source.ParentSystemId;
        var parent=parentId.HasValue?index.FindSection(parentId.Value):null;
        if(parentId.HasValue&&parent is null)return false;
        long generation=_cellMoneyGeneration;
        section.SetEditAmountPreview(true);
        if(generation!=_cellMoneyGeneration||!RootSaleOwner(snapshot))return false;
        parent?.SetEditAmountPreview(true);
        return generation==_cellMoneyGeneration&&RootSaleOwner(snapshot);
    }

    private static EstimateDeletePreview.RootSaleProjection? ExtendRootSales(
        EstimateDeletePreview.RootSaleProjection? prior,IReadOnlyList<EstimateEditPreview.Edit> edits,CancellationToken token)
    {
        if(prior is null||prior.Applied>edits.Count)return null;
        for(int i=prior.Applied;i<edits.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            prior=prior.Append(edits[i]);
            if(prior is null)return null;
        }
        return prior;
    }

    private bool PublishRootSaleSections(EstimateDeletePreview.RootSaleProjection projection,long generation)
    {
        if(!RootSaleOwner(projection.Source)||_rootSalePublished>projection.Applied||
            CurrentMoneyRowIndex is not {} index)return false;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"root_sale_section_paint"))
        {
            var updates=new List<(EditableEstimateRow Row,decimal Amount)>();
            foreach(var id in projection.AffectedSections(_rootSalePublished).Distinct())
            {
                if(!projection.TrySection(id,out var original,out var next)||
                    index.FindSection(id) is not {} row||!ReferenceEquals(row.Source,original)) return false;
                updates.Add((row,next.Amount));
            }
            _rootSaleMoney=projection;
            foreach(var (row,amount) in updates)
            {
                if(generation!=_cellMoneyGeneration)return true;
                if(!RootSaleOwner(projection.Source))return false;
                row.SetEditAmountPreview(false,amount);
                QueueEstimateWidthCheck(row);
            }
            if(generation!=_cellMoneyGeneration)return true;
            if(!RootSaleOwner(projection.Source))return false;
        }
        // The canonical display result is not a new editable baseline. The
        // ordinary typed lane retains the existing accepted-tab handoff only
        // after the actual row preview token is installed on this UI turn.
        // Retain the completed sparse frame before a tab click can outrun the
        // coalesced continuation; the latter still offers only its old writers.
        if(_ordinaryRootSaleBasis is not null && _rootSaleBurst is {Arrival:null,ArticlePrefix:null,CostTabOwner:null} &&
            generation==_cellMoneyGeneration && RootSaleOwner(projection.Source))
            RetainAcceptedCellMoney(projection.Document);
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"root_sale_footer_paint"))
            PublishCellMoneyTotals(projection.Document,preserveEditor:true,preserveLayout:_ordinaryRootSaleBasis is not null ||
                _rootSaleBurst?.FinancialRootBasis is not null || _rootSaleBurst?.LinkedQuantities is not null ||
                _rootSaleBurst?.LinkedPriceSeries?.RootOnlyPrice==true);
        if(generation==_cellMoneyGeneration&&RootSaleOwner(projection.Source))
            _rootSalePublished=projection.Applied;
        else if(_cellMoneyPreviewActive)
        {
            // A reentrant input invalidates this generation. The existing
            // worker will advance the latest prefix before its next frame.
            _cellMoneyWaiting=true;
            if(_cellMoneyUnknown)PublishCellMoneyWaiting();
        }
        return true;
    }

    // Re-mount the already calculated canonical parent after an observed
    // cost-tab visit. Borrow its exact changed row values; no second fold or
    // write token. Subsequent distinct KP edits extend the SAME accumulator.
    private bool TryPublishReturnedFinancialParent()
    {
        if(_financialRootPassive is not {Active:true,Sealed:true,ReturningParent:{} image,Prefix:{} first} cross ||
            _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible || !cross.Current ||
            !RootSaleOwner(cross.Burst.Document) || CurrentMoneyRowIndex is not {} index ||
            !CrossFinancialReservationPrefix(cross.Burst,first,cross.Target.Mode) ||
            cross.Burst.FinancialReservations is not {} tickets || tickets.Count!=image.Count ||
            !ReferenceEquals(image.Last,tickets[^1]) || !ReferenceEquals(image.Parent.Source,cross.Burst.Document) ||
            _cellMoneyEdits is not [{FinancialReservation:{} initial}] || !ReferenceEquals(initial,first))return false;
        var rows=new List<(EditableEstimateRow Row,EstimateRow Before,EstimateRow After)>();
        foreach(var ticket in tickets)
        {
            if(IsFinancialPlanningField(ticket.Field))continue; // internal work rates are not KP contractual work_price
            if(ticket.Position is <=0 or >int.MaxValue ||
                !image.Parent.TryPosition((int)ticket.Position,out var before,out var after) ||
                index.MountedPosition((int)ticket.Position) is not {} row || !ReferenceEquals(row.Source,before) ||
                row.IsVirtual || row.IsGroup || row.IsSub || row.IsSystem || row.IsAreaSummary || row.OutOfKp ||
                !CrossFinancialAmountMatches(ticket.Before.Quantity,before.Qty,true) ||
                !CrossFinancialAmountMatches(ticket.Before.Sale.Price,before.Price,true))return false;
            if(ReferenceEquals(ticket,first))
            {
                if(ticket.Change.Desired.Value is not double desired || !row.OwnsRootNumberPreview(ticket.Field,Money.FromDouble(desired)))
                    return false;
                continue;
            }
            if(!row.UneditedRootMoney)return false;
            if(ticket.Field=="purchase_price")
            {
                if(!CrossFinancialAmountMatches(ticket.Before.Plan.Price,before.PurchasePrice,false) ||
                    !ticket.Change.Expected.Equals(ticket.Before.Plan.Price) ||
                    !ticket.Change.Desired.Equals(ticket.After.Plan.Price) ||
                    ticket.Change.Desired.Value is not (null or double))return false;
                after=after with {PurchasePrice=ticket.Change.Desired.Value is double native?Money.FromDouble(native):null};
            }
            else if(!CrossFinancialAmountMatches(ticket.After.Quantity,after.Qty,true) ||
                !CrossFinancialAmountMatches(ticket.After.Sale.Price,after.Price,true))return false;
            rows.Add((row,before,after));
        }
        var burst=cross.Burst;
        // The per-row borrowed paint keeps only the exact active owner and
        // prefix boundary. Later distinct KP inputs cannot touch these IDs.
        bool Current()=>ReferenceEquals(cross,_financialRootPassive) && cross.Active && cross.Sealed && cross.Visits.Current &&
            (ReferenceEquals(cross.ReturningParent,image) || ReferenceEquals(cross.ReturnedParent,image)) &&
            ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
            ReferenceEquals(burst.Cursor,_scopedCursor) && burst.Nonce==_scopedReadNonce && cross.Session==_scopedSession &&
            _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && !_detached && !_serverConflict &&
            _saveError is null && _scopedUnresolved is null &&
            tickets.Count>=image.Count && ReferenceEquals(tickets[image.Count-1],image.Last);
        try
        {
            foreach(var (row,before,after) in rows)
            {
                if(!Current() || !ReferenceEquals(row.Source,before))return false;
                cross.ReturnedRows.Add(row.ShareCostPrice(null,()=>Current() && ReferenceEquals(row.Source,before),after));
            }
            if(!Current() || tickets.Count!=image.Count)return false;
            // Keep the worker's immutable prefix and cancel any older hidden
            // first-only generation. The publish path touches only affected
            // sections and the existing contract footer.
            ++_cellMoneyGeneration;
            _cellMoneyCalculation.Cancel();
            _cellMoneyReady=null;
            _rootSaleMode=true;_rootSaleBurst=burst;_rootSaleMoney=image.Parent;_rootSalePublished=0;
            _cellMoneyPreviewActive=true;
            _cellMoneyEdits.AddRange(tickets.Skip(1).Where(t=>CrossFinancialAffectsParent(t.Field))
                .Select(t=>new EstimateEditPreview.Edit((int)t.Position,t.Field,t.Input){FinancialReservation=t}));
            burst.FinancialParentDeferred=false;
            long generation=_cellMoneyGeneration;
            if(!PublishRootSaleSections(image.Parent,generation) || generation!=_cellMoneyGeneration ||
                _rootSalePublished!=image.Parent.Applied || !Current())return false;
            cross.ReturnedParent=cross.ReturnedWriterParent=image;
            StartupTrace.Mark("financial_root_cross_return_complete_parent");
            return true;
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);return false;}
        finally
        {
            cross.ReturningParent=null;
            if(!ReferenceEquals(cross.ReturnedParent,image))RetireReturnedFinancialParent(cross);
        }
    }

    private EstimateEditPreview.Edit? CaptureRootMoneyEdit(EstimateDocument snapshot,int rowId,string field,string input)
    {
        if(field is not ("qty" or "price" or "work_price")||!RootSaleOwner(snapshot)||
            _scopedCellBurst is not {FinancialRootBasis: {FinancialRoots: {} series} basis,
                FinancialReservations: {Count: >0} reservations,LastFinancialReservation: {} latest} ||
            reservations[^1] is not {} reserved || reserved.Position!=rowId || reserved.Field!=field || reserved.Input!=input ||
            !ReferenceEquals(latest.GetValueOrDefault(rowId),reserved)||
            !series.OwnsReservation(basis.Original,reserved,reserved.Previous)||
            _cellMoneyEdits.Count!=0&&ReferenceEquals(_cellMoneyEdits[^1].FinancialReservation,reserved))return null;
        // The writer already reserved this input. Capture that same exact
        // Before/After native operand for paint, never parse a second original.
        return new(rowId,field,input){FinancialReservation=reserved};
    }

    // Called only AFTER QueueCompanyRow has actually reserved the linked
    // root and retained its already validated native TryLiteral change.
    // Refusal must leave the existing waiting/reconciliation path intact.
    private bool TryTrackLinkedPriceMoneyEdit(EstimateRow row,string input,ScopedFinancialBasis basis,
        SqlFinancialGraphCommand.LinkedLiteralPriceSeries series,SqlWriteChange amount)
    {
        if(_estimate is not {} snapshot||snapshot.MoneyFromStages==series.IsHistorical||!RootSaleOwner(snapshot)||
            _scopedCellBurst is not {CompanyRows:{} roots} burst||!ReferenceEquals(burst.LinkedPriceSeries,series)||
            !ReferenceEquals(basis,FinancialForEditor([row.Id],"price"))||!series.RootOnlyPrice||
            !series.CanReserve(basis.Original,snapshot,row)||amount.Target!=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"price")||
            !roots.Contains(row.Id)||roots.Count!=_cellMoneyEdits.Count+1||
            _cellMoneyEdits.Count!=0&&!_rootSaleMode||_cellMoneyEdits.Count>=10_000)return false;
        try
        {
            return StartLinkedRootMoney(burst,new(row.Id,"price",input){LinkedPrice=new(basis.Original,series,row,input,amount)});
        }
        catch(Exception)
        {
            AbandonRootSaleMoney();return false;
        }
    }

    private bool StartLinkedRootMoney(ScopedCellBurst burst,EstimateEditPreview.Edit edit)
    {
        _rootSaleMode=true;_rootSaleBurst=burst;
        _cellMoneyEdits.Add(edit);
        RequestCellMoneyPreview();
        return true;
    }

    private bool TryTrackOrdinaryRootMoneyEdit(EstimateDocument snapshot,int rowId,string field,string input,EstimateEditPreview.Edit? edit)
    {
        if(field is not ("qty" or "price") || edit is not {PreparedNumber:{} native} || edit.PositionId!=rowId ||
            edit.Field!=field || edit.Input!=input || _cellMoneyUnknown || _cellMoneyWorkerRunning ||
            _scopedCellBurst is not {} burst ||
            // The one explicit color ticket has no monetary operand.
            burst.Accepted.Count-(HasDirectColorPrefix(burst)?1:0)!=_cellMoneyEdits.Count+1 ||
            burst.Accepted[^1] is not {} accepted || accepted.Id!=rowId || accepted.Field!=field ||
            accepted.Command.Adapter is not SqlPurchasePriceKeyCommand || !PendingOrConfirmedPrice(accepted) ||
            accepted.Command.Intent.Changes.Count!=2 || !accepted.Command.Intent.Changes.Contains(native.Change) ||
            !accepted.Command.Intent.Changes.Contains(native.Formula) || native.Formula.Expected.Value is not null ||
            native.Formula.Desired.Value is not null || native.Identity is not {} original ||
            !_ordinaryOpeningRootMoney.TryGetValue(snapshot,out var basis) || !OrdinaryRootSaleCurrent(snapshot,burst,basis) ||
            CurrentMoneyRowIndex?.MountedPosition(rowId)?.Source is not {} row ||
            (uint)row.SortKey>=snapshot.Rows.Count || !ReferenceEquals(snapshot.Rows[row.SortKey],row) ||
            !basis.Cells.Numbers.TryGetValue((rowId,field),out var cell) || !cell.Value.Equals(native.Change.Expected) ||
            !cell.FormulaEvidence.Equals(native.Formula.Expected) || !SqlPlainPositionRead.SameIdentity(cell.Identity,original) ||
            !basis.Identity.Rows.TryGetValue(rowId,out var ownerRow) || ownerRow is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} ||
            basis.Identity.HasChildren(rowId) || ownerRow.System!=row.SystemId)return false;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"ordinary_root_before_match"))
            if(!edit.MatchesPreparedBefore(snapshot,row))return false;
        var prior=_cellMoneyEdits.Count==0 && PreparedGroupMoneyReady && !_rootSaleMode ? basis.Projection :
            _rootSaleMode && ReferenceEquals(_rootSaleBurst,burst) && ReferenceEquals(_ordinaryRootSaleBasis,basis) &&
            _rootSaleMoney?.Applied==_cellMoneyEdits.Count && _rootSalePublished==_cellMoneyEdits.Count ? _rootSaleMoney:null;
        // Both prior and the suffix are exact; a repeated/mixed/unsupported
        // edit returns null and continues through the existing full path.
        EstimateDeletePreview.RootSaleProjection? projected;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"ordinary_root_sparse_append")) projected=prior?.Append(edit);
        if(projected is null)return false;
        _rootSaleMode=true;_rootSaleBurst=burst;_ordinaryRootSaleBasis=basis;
        _cellMoneyEdits.Add(edit);
        ++_cellMoneyGeneration;var generation=_cellMoneyGeneration;
        _cellMoneyReady=null;_cellMoneyCalculation.Cancel();_cellMoneyPreviewActive=true;
        if(!PublishRootSaleSections(projected,generation))
        {
            // The input is already owned. Keep the exact prefix once; never
            // add it twice or expose a partial unsupported aggregate.
            if(generation==_cellMoneyGeneration){AbandonRootSaleMoney();RequestCellMoneyPreview();}
            return true;
        }
        if(generation!=_cellMoneyGeneration)return true;
        StartupTrace.Mark("ui_input_EstimateGrid_ordinary_root_sale_sparse_publish");
        _cellMoneyProjection.Schedule(Dispatcher,()=>
        {
            // Same accepted-tab lease semantics as the former worker; no
            // repeat monetary fold, header paint, or separate writer queue.
            if(generation!=_cellMoneyGeneration || _cellMoneyUnknown || _detached || _serverConflict || _saveError is not null ||
                _scopedUnresolved is not null || !ReferenceEquals(_rootSaleMoney,projected) || _rootSalePublished!=projected.Applied ||
                !ReferenceEquals(_estimate,snapshot) || !ReferenceEquals(_scopedCursor,basis.Cursor) || !ReferenceEquals(_scopedCellBurst,burst) ||
                !ReferenceEquals(_scopedCells,basis.Cells) || !ReferenceEquals(_scopedEstimateIdentity,basis.Identity))return;
            RetainAcceptedCellMoney(projected.Document);
            FinishAcceptedCellMoney(projected.Document);
        });
        return true;
    }

    private void TrackCellMoneyEdit(int rowId, string field, string input, EstimateEditPreview.Edit? prepared=null,OrdinarySaleForecast? ordinarySale=null)
    {
        if (_estimate is not {} snapshot || !EstimateEditPreview.AffectsMoney(field)) return;
        try
        {
            if(TryTrackOrdinaryRootMoneyEdit(snapshot,rowId,field,input,prepared))return;
            // An admitted native change can differ in row cents while every
            // canonical monetary contribution stays the same. For a tiny
            // complete document only, prove both canonical folds with the
            // existing planner and reuse its result. Large documents still
            // prepare their canonical frame on the normal background worker.
            ExactUnchangedMoney? ready=null;
            if(field=="price" && ordinarySale is {} sale && prepared is {PreparedNumber:not null} exact &&
                snapshot.Rows.Count<=8 && PreparedGroupMoneyReady && PhysicalRootMoneyView && OrdinaryEstimateMoneyOwner &&
                _scopedCellBurst is {Accepted:[var accepted],CostTabOwner:null,FinancialRootBasis:null,LinkedPriceSeries:null,LinkedQuantities:null} burst &&
                ReferenceEquals(snapshot,burst.Document) && ReferenceEquals(burst.Cursor,_scopedCursor) && ScopedCellBurstCurrent(burst) &&
                accepted.Id==rowId && accepted.Field==field && CurrentMoneyRowIndex?.MountedPosition(rowId)?.Source is {} row &&
                (uint)row.SortKey<snapshot.Rows.Count && ReferenceEquals(snapshot.Rows[row.SortKey],row) && row.NativeSaleValues?.SalePair is {} raw &&
                sale.Source.MatchesRaw(snapshot.ContractId,row.SystemId,row.Id,raw.Qty,raw.Price) &&
                Money.FromDouble(sale.NativeQty)==row.Qty && Money.FromDouble(sale.NativePrice)==row.Price &&
                EstimateEditPreview.TryCreate(snapshot,[exact]) is {} result && result.Totals==snapshot.Totals && result.Statistics==snapshot.Statistics &&
                result.Rows.Count==snapshot.Rows.Count && snapshot.Rows.Zip(result.Rows).All(p=>!p.First.IsSystem || p.First==p.Second))
                ready=new(snapshot,result,burst,accepted);
            var rootEdit=(_cellMoneyEdits.Count==0||_rootSaleMode)?CaptureRootMoneyEdit(snapshot,rowId,field,input):null;
            if(rootEdit is null)AbandonRootSaleMoney();
            else
            {
                _rootSaleMode=true;
                _rootSaleBurst=_scopedCellBurst;
            }
            if (_cellMoneyEdits.Count < 10_000)
                _cellMoneyEdits.Add(rootEdit??prepared??new(rowId, field, input));
            else
                _cellMoneyUnknown = true;

            if (rowId < 0)
            {
                var draft = FindPendingInsert(rowId)?.Row ?? _bulkInsertPreview?.ById.GetValueOrDefault(rowId);
                draft?.SetEditAmountPreview(true);
            }
            _cellMoneyUnknown |= _doc.IsStage || _inlineStagesOn ||
                _deletePreview is not null || _moveReadbackPending;
            RequestCellMoneyPreview(ready);
        }
        catch (Exception)
        {
            // A presentation error must not suppress or reclassify a SQL write.
            bool root=_rootSaleMode;
            _cellMoneyUnknown = true;
            if(root)InvalidateCellMoneyPreview();
            StartupTrace.Mark("estimate_edit_preview_failed");
        }
    }

    // In Same mode this admission owns one complete displayed group. All later
    // monetary inputs are proved singleton rows outside its selector; no other
    // group amount changes, and this view has no section/type headers.
    private bool _preparedSaleViewportOnly;
    // The full canonical group result is already available. Accumulate only
    // disjoint subsequent edits on it, not N copies of an input on the UI.
    private EstimateDocument? _bulkMoneyBasis;
    private bool PreparedGroupMoneyReady => !_cellMoneyPreviewActive && !_cellMoneyUnknown && !_cellMoneyWorkerRunning &&
        _cellMoneyEdits.Count == 0 && _pendingEstimateInserts.Count == 0 && _bulkInsertPreview is null &&
        _draftDeleteHiddenIds.Count == 0 && _deletePreview is null && !_moveReadbackPending;
    private bool PreparedSaleRowsCurrent => _preparedSaleViewportOnly && !_cellMoneyUnknown &&
        _temporaryGroupMode == EstimateGroups.Same && _scopedCellBurst is {} burst &&
        (burst.PurchasePair?.Projection?.Prepared?.Amount is not null ||
            burst.GroupLane is {Mode:"estimate"} lane && lane.Owner() && lane.Reservations.All(r=>
                r.Key is {Mode:SqlCostGroupMode.EstimateSame} && r.Field is ("price" or "purchase_price") &&
                r.Row is EditableEstimateRow {IsGroup:true} ||
                r.Key is null && r.MemberIds is [var physical] && r.FullMembership is [var full] && full==physical &&
                r.Field is ("qty" or "price" or "purchase_price") &&
                r.Prepared?.Adapter is SqlPurchasePriceKeyCommand {IsIndependentEstimateLaneScalar:true} &&
                r.Row is EditableEstimateRow {IsGroup:false,DisplayIndentLevel:0} scalar && scalar.Id==physical &&
                ReferenceEquals(RowViewIndex.MountedPosition(scalar.Id),scalar))) &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        !_serverConflict && _saveError is null && !_detached;

    private void TrackGroupMoneyEdit(IReadOnlyCollection<long> ids, string field, string input, EstimateDocument? preparedMoney = null, bool bulk = false, SqlPurchasePriceKeyCommand? command=null,bool strictPrepared=false,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? financialReservation=null)
    {
        if (_estimate is null || !EstimateEditPreview.AffectsMoney(field)) return;
        try
        {
            AbandonRootSaleMoney();
            if (bulk && preparedMoney is not null && _cellMoneyEdits.Count == 0) _bulkMoneyBasis = preparedMoney;
            else if (ids.Count <= 10_000 - _cellMoneyEdits.Count)
            {
                if(financialReservation is {} root)
                {
                    if(command is null && ids.Count==1 && ids.Contains(root.Position) && root.Position is >0 and <=int.MaxValue && root.Field==field && root.Input==input)
                        _cellMoneyEdits.Add(new((int)root.Position,field,input){FinancialReservation=root});
                    else _cellMoneyUnknown=true;
                }
                else if(command?.PreparedEstimatePreviewEdits(field,input) is {} edits)
                {
                    if(edits.Select(e=>(long)e.PositionId).Order().SequenceEqual(ids.Order()))_cellMoneyEdits.AddRange(edits);
                    else _cellMoneyUnknown=true;
                }
                else if(!strictPrepared)_cellMoneyEdits.AddRange(ids.Select(id => new EstimateEditPreview.Edit(checked((int)id), field, input)));
                else _cellMoneyUnknown=true;
            }
            else
                _cellMoneyUnknown = true;
            _cellMoneyUnknown |= _doc.IsStage || _inlineStagesOn || _deletePreview is not null || _moveReadbackPending;
            if (preparedMoney is not null && !_cellMoneyUnknown)
            {
                _preparedSaleViewportOnly = _cellMoneyPreviewActive = true;
                ++_cellMoneyGeneration;
                PublishCellMoneyTotals(preparedMoney);
                return;
            }
            RequestCellMoneyPreview();
        }
        catch (Exception)
        {
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_group_edit_preview_failed");
        }
    }

    // Immutable draft sources are captured on the dispatcher. The worker
    // must not read WPF models or infer values from formatted editor text.
    private IEnumerable<EditableEstimateRow> MoneyDraftRows()
    {
        foreach (var pending in _pendingEstimateInserts)
            yield return pending.Row;
        if (_bulkInsertPreview is { } batch)
            foreach (var row in batch.Rows) yield return row;
    }

    private void RequestInsertMoneyPreview(bool visibleDraft)
    {
        if (_estimate is null) return;
        try
        {
            AbandonRootSaleMoney();
            _cellMoneyUnknown |= !visibleDraft || _doc.IsStage || _inlineStagesOn ||
                _deletePreview is not null || _moveReadbackPending;
            RequestCellMoneyPreview();
        }
        catch (Exception)
        {
            _cellMoneyUnknown = true;
            StartupTrace.Mark("estimate_insert_preview_failed");
        }
    }

    private void InvalidateCellMoneyPreview()
    {
        if (_estimate is null) return;
        AbandonRootSaleMoney();
        if (_preparedSaleViewportOnly) _cellMoneyWaiting = false; // hide the admitted postimage even mid-calculation
        _cellMoneyUnknown = true;
        try { RequestCellMoneyPreview(); }
        catch (Exception) { StartupTrace.Mark("estimate_edit_preview_failed"); }
    }

    private void RequestCellMoneyPreview(ExactUnchangedMoney? ready=null)
    {
        ++_cellMoneyGeneration;
        _cellMoneyReady=ready is not null && !_cellMoneyUnknown ? (_cellMoneyGeneration,ready) : null;
        _cellMoneyCalculation.Cancel();
        _cellMoneyPreviewActive = true;
        if(_rootSaleMode && (_estimate is not {} snapshot || !RootSaleOwner(snapshot)))
            AbandonRootSaleMoney();
        if(_rootSaleMode && _estimate is {} source)
        {
            if(_rootSaleMoney is null)
            {
                // Initial proof is still on the worker. Only the touched
                // section and its direct parent need an unknown amount.
                if(!MarkRootSaleSectionPending(source))AbandonRootSaleMoney();
                else if(!_cellMoneyWaiting)
                {
                    _cellMoneyWaiting=true;
                    PublishCellMoneyWaiting(skipSections:true);
                }
            }
            else
            {
                // The exact sparse suffix runs on the next DataBind turn,
                // before Render/Input. Keep the prior layout rather than
                // hiding/repainting all header tiles on every Enter.
                _cellMoneyWaiting=true;
            }
        }
        if (!_rootSaleMode && !_cellMoneyWaiting && _cellMoneyReady is null)
        {
            _cellMoneyWaiting = true;
            PublishCellMoneyWaiting();
        }
        else if(!_rootSaleMode && _cellMoneyWaiting)
            KeepQueuedEstimateGroupFooter();
        if (_cellMoneyUnknown)
        {
            // An unsupported/failed operation invalidates all draft amounts;
            // normal edits mark only their own row, avoiding 5000 notifications.
            foreach (var draft in MoneyDraftRows()) draft.SetEditAmountPreview(true);
            return;
        }
        if (_cellMoneyWorkerRunning) return;
        // Coalesce only work already posted to the Dispatcher. No elapsed-time
        // debounce: the first calculation may start on the next UI turn.
        _cellMoneyProjection.Schedule(Dispatcher, () =>
        {
            if (_cellMoneyWorkerRunning || !_cellMoneyPreviewActive || _cellMoneyUnknown || _detached) return;
            _cellMoneyWorkerRunning = true;
            _ = RunCellMoneyPreviewAsync();
        });
    }

    private async Task RunCellMoneyPreviewAsync()
    {
        try
        {
            while (_cellMoneyPreviewActive && !_cellMoneyUnknown && !_detached)
            {
                var generation = _cellMoneyGeneration;
                if (_estimate is not { } snapshot || !_cellMoneyPreviewActive ||
                    _cellMoneyUnknown || _detached) return;
                var edits = _cellMoneyEdits.ToArray();
                bool HiddenSharedParent()=>edits is [{FinancialReservation:{} first}] &&
                    DeferHiddenFinancialRootProjection(first);
                if(HiddenSharedParent())return; // do not calculate/repaint a covered, hidden KP
                var moneyBasis = _bulkMoneyBasis ?? snapshot;
                var draftModels = MoneyDraftRows().ToArray();
                var drafts = draftModels.Select(row => row.Source).ToArray();
                var deletedDraftIds = _draftDeleteHiddenIds.ToHashSet();
                using var request = _cellMoneyCalculation.Begin();
                var token = request.Token;
                var held=_cellMoneyReady;_cellMoneyReady=null;
                EstimateDocument? result=held is {} ready && ready.Generation==generation &&
                    ReferenceEquals(ready.Ready.Source,snapshot) && ReferenceEquals(ready.Ready.Burst,_scopedCellBurst) &&
                    ReferenceEquals(ready.Ready.Burst.Cursor,_scopedCursor) && ScopedCellBurstCurrent(ready.Ready.Burst) &&
                    ready.Ready.Input.PricePreview is not null && PendingOrConfirmedPrice(ready.Ready.Input)
                    ? ready.Ready.Result:null;
                if(held is not null && result is null && !_cellMoneyWaiting)
                {
                    _cellMoneyWaiting=true;
                    PublishCellMoneyWaiting();
                }
                EstimateDeletePreview.RootSaleProjection? rootMoney=null;
                try
                {
                    if(_rootSaleMode&&!RootSaleOwner(snapshot))
                    {
                        AbandonRootSaleMoney();
                        _cellMoneyWaiting=true;
                        PublishCellMoneyWaiting();
                    }
                    if(_rootSaleMode&&RootSaleOwner(snapshot))
                    {
                        var prior=_rootSaleMoney;
                        if(prior is not null&&ReferenceEquals(prior.Source,snapshot))
                            rootMoney=ExtendRootSales(prior,edits,token);
                        else if(!snapshot.MoneyFromStages && edits is [{FinancialReservation:{} first},..] &&
                            _rootSaleBurst is {} owner && TryFinancialRootParentProjection(owner,first) is {} shared)
                        {
                            // Cancel only this publication wait, not the shared
                            // immutable first projection a warm sibling can use.
                            var initial=await shared.WaitAsync(token);
                            if(generation!=_cellMoneyGeneration||!request.IsCurrent)continue;
                            rootMoney=initial is {Applied:1} && ReferenceEquals(initial.Source,snapshot)
                                ? ExtendRootSales(initial,edits,token) : null;
                            StartupTrace.Mark("ui_input_EstimateGrid_root_sale_shared_parent_projection");
                        }
                        else
                        {
                            rootMoney=await Task.Run(()=>ExtendRootSales(
                                edits.Length>0&&edits[0].LinkedPrice is not null
                                    ?EstimateDeletePreview.RootSaleProjection.CaptureLinked(snapshot,edits[0],token)
                                    :EstimateDeletePreview.RootSaleProjection.Capture(snapshot,token),edits,token),token);
                            StartupTrace.Mark(snapshot.MoneyFromStages
                                ?rootMoney is null?"ui_input_EstimateGrid_linked_root_sale_basis_refused":"ui_input_EstimateGrid_linked_root_sale_basis_exact"
                                :rootMoney is null?"ui_input_EstimateGrid_root_sale_basis_refused":"ui_input_EstimateGrid_root_sale_basis_exact");
                        }
                        if(generation!=_cellMoneyGeneration||!request.IsCurrent)continue;
                        if(HiddenSharedParent())return;
                        if(rootMoney is not null&&RootSaleOwner(snapshot))result=rootMoney.Document;
                        else
                        {
                            AbandonRootSaleMoney();
                            _cellMoneyWaiting=true;
                            PublishCellMoneyWaiting();
                            rootMoney=null;
                        }
                    }
                    if(result is null)
                        result = ReferenceEquals(snapshot,moneyBasis)
                            ? await Task.Run(() => EstimateEditPreview.TryCreate(snapshot, drafts, edits, deletedDraftIds, token), token)
                            : edits.Length == 0 && drafts.Length == 0 && deletedDraftIds.Count == 0 ? moneyBasis
                            : await Task.Run(() => EstimateEditPreview.TryCreate(moneyBasis,drafts,edits,deletedDraftIds,token),token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // The single worker advances to the latest generation;
                    // a cancelled display calculation is not a failed save.
                    continue;
                }

                // A new edit, failed receipt, detach or authoritative readback
                // invalidates this generation. Never publish an older calculation.
                if (generation != _cellMoneyGeneration || !request.IsCurrent) continue;
                if(HiddenSharedParent())return;
                if (!_cellMoneyPreviewActive || _cellMoneyUnknown || _detached ||
                    !ReferenceEquals(snapshot, _estimate) || _serverConflict ||
                    _saveError is not null || _cellSaveQueue.Blocked) return;
                if (result is null)
                {
                    foreach (var draft in draftModels) draft.SetEditAmountPreview(true);
                    return; // no safe financial prediction for this generation
                }
                using var publishTiming = StartupTrace.MeasureElapsed(rootMoney is null?
                    "ui_input_EstimateGrid_preview_publish":snapshot.MoneyFromStages?
                    "ui_input_EstimateGrid_linked_root_sale_sparse_publish":"ui_input_EstimateGrid_root_sale_sparse_publish");
                if(rootMoney is not null)
                {
                    if(PublishRootSaleSections(rootMoney,generation))
                    {
                        if(generation!=_cellMoneyGeneration)continue;
                        return;
                    }
                    if(HiddenSharedParent())return;
                    // Structural/source mismatch: retain exact canonical
                    // result, but present it using the ordinary full route.
                    StartupTrace.Mark("ui_input_EstimateGrid_root_sale_sparse_fallback");
                    AbandonRootSaleMoney();
                    if(generation!=_cellMoneyGeneration||_cellMoneyUnknown||_detached||_serverConflict||
                        _saveError is not null||!ReferenceEquals(snapshot,_estimate))continue;
                    if(snapshot.MoneyFromStages)
                    {
                        // A linked preview cannot fall through to the generic
                        // grouped/structural projection after losing its proof.
                        _cellMoneyUnknown=true;_cellMoneyWaiting=true;PublishCellMoneyWaiting();return;
                    }
                }
                if (!PreparedSaleRowsCurrent)
                {
                    _preparedSaleViewportOnly = false;
                    var sections = PhysicalRootMoneyView && draftModels.Length == 0 && deletedDraftIds.Count == 0
                        ? CurrentMoneyRowIndex?.CaptureMountedSectionAmounts(snapshot.Rows, result.Rows) : null;
                    if (sections is not null)
                    {
                        foreach (var (row, amount) in sections) row.SetEditAmountPreview(false, amount);
                    }
                    else
                    {
                        foreach (var section in result.Rows.Where(r => r.IsSystem))
                            RowViewIndex.FindSection(section.SystemId)?.SetEditAmountPreview(false, section.Amount);
                    }
                    var groups = MoneyVirtualHeaders().Where(row => row.IsGroup).ToArray();
                    if (groups.Length > 0)
                    {
                        var amounts = result.PositionsInOrder.ToDictionary(row => (long)row.Id, row => row.Amount);
                        foreach (var group in groups)
                            if (group.GroupMemberIds.All(amounts.ContainsKey))
                                group.SetEditAmountPreview(false, group.GroupMemberIds.Sum(id => amounts[id]));
                    }
                    if (draftModels.Length != 0)
                    {
                        var draftAmounts = result.PositionsInOrder.Where(row => row.Id < 0)
                            .ToDictionary(row => row.Id);
                        foreach (var draft in draftModels)
                            if (draftAmounts.TryGetValue(draft.Id, out var row))
                                draft.SetEditAmountPreview(false, row.Amount,
                                    row.WorkPrice is decimal work && work != 0m ? row.Qty * work : null);
                    }
                }
                PublishCellMoneyTotals(result);
                return;
            }
        }
        catch (Exception)
        {
            bool root=_rootSaleMode;
            _cellMoneyUnknown = true;
            if(root)InvalidateCellMoneyPreview();
            StartupTrace.Mark("estimate_edit_preview_failed");
        }
        finally { _cellMoneyWorkerRunning = false; }
    }

    private void RetainAcceptedCellMoney(EstimateDocument result)
    {
        if (_acceptedCellTab is { Mode: "estimate" } tab)
        {
            var generation = _cellMoneyGeneration;
            KeepAcceptedMoney(tab, result, () => generation == _cellMoneyGeneration && !_cellMoneyUnknown);
        }
    }

    private void FinishAcceptedCellMoney(EstimateDocument result)
    {
        var generation=_cellMoneyGeneration;
        CompleteNativeWarmWorkPlan(result,()=>generation==_cellMoneyGeneration && !_cellMoneyUnknown);
        if (_acceptedCellTab is {} accepted) _=OfferRetainedMixedRootAsync(accepted);
    }

    private void PublishCellMoneyTotals(EstimateDocument result, bool preserveEditor = false,bool preserveLayout=false)
    {
        if(!preserveEditor)RetainAcceptedCellMoney(result);
        PublishEstimateMoney(result,preserveEditor,preserveLayout,provisional:true);
        RenderSmrHint(result, pendingMode: true);
        _cellMoneyWaiting = false;
        if(!preserveEditor)FinishAcceptedCellMoney(result);
    }

    private EstimateRowViewIndex? CurrentMoneyRowIndex => _rowViewIndex is { } index &&
        ReferenceEquals(index.Rows, _rows) ? index : null;

    // In a settled ungrouped view the physical row/section index belongs
    // to the document, not ItemsSource's order, filter or visible subset.
    // Never use this for synthetic groups, an interrupted projection or
    // a structural preview. Direct linked roots prove the same physical
    // source; borrowed cross-tab and graph paths still use SharedSaleLayout.
    private bool SettledPhysicalMoneyProjection => !_searchPending && !_estimateProjectionPublishing && _initialEstimateOpening is null &&
        _deletePreview is null && _movePreview is null && !_inlineStagesOn;
    private bool PhysicalRootMoneyView => UngroupedEstimateLayout && _preparedGroups is null && SettledPhysicalMoneyProjection;

    // Same mode's complete immutable grouping owns a leaf with exactly one
    // physical member and no synthetic amount label. Search/sort/color don't
    // change that membership. The actual editor must still be mounted.
    private bool SingletonGroupedMoneyView(EstimateDocument snapshot)=>
        _temporaryGroupMode==EstimateGroups.Same && !_flatTemporaryView && SettledPhysicalMoneyProjection &&
        ReferenceEquals(snapshot,_estimate) && ReferenceEquals(_preparedGroups?.Rows,snapshot.Rows);
    private bool FinancialRootNumericView(EditableEstimateRow row)=>PhysicalRootMoneyView ||
        _estimate is {} document && SingletonGroupedMoneyView(document) && row.DisplayIndentLevel==0 &&
        _preparedGroups?.IsSingletonLeaf(row.Source)==true && EstimateGroupPhysicalMounted(row);

    // The existing sparse parent accumulator can update a singleton's own
    // line, section and contract. It never has to guess a virtual header's
    // price/quantity. Recheck the whole bounded original reservation prefix;
    // a text edit, expanded peer, mode switch or stale projection falls back.
    private bool SingletonGroupedRootSalePrefix(EstimateDocument snapshot,ScopedCellBurst burst)=>
        SingletonGroupedMoneyView(snapshot) && burst is {FinancialRootBasis:not null,FinancialTextReservations:{Count:0},
            FinancialReservations:{Count:>0} reservations} && ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource) &&
        burst.FinancialRootOriginVisit==_scopedEstimateVisit && CurrentMoneyRowIndex is {} index &&
        reservations.All(t=>t.Position is >0 and <=int.MaxValue && index.MountedPosition((int)t.Position) is {DisplayIndentLevel:0} row &&
            _preparedGroups!.IsSingletonLeaf(row.Source));

    private bool OrdinaryCellMoneyView => PhysicalRootMoneyView && SharedSaleLayout;

    private IEnumerable<EditableEstimateRow> MoneySections() =>
        CurrentMoneyRowIndex?.MountedSections ?? _rows.Where(row => row.IsSystem);

    private IEnumerable<EditableEstimateRow> MoneyVirtualHeaders() => PhysicalRootMoneyView
        ? Enumerable.Empty<EditableEstimateRow>()
        : EstimateGrid.Items.OfType<EditableEstimateRow>().Where(row => row.IsGroup || row.IsTypeHeader);

    // A previous exact frame is useful while a disjoint group's aggregate is
    // calculated. Preserve those numbers with an explicit old-frame caption,
    // never claim that they already include its newly accepted price.
    private bool KeepQueuedEstimateGroupFooter()
    {
        if(_scopedCellBurst is not {GroupLane:{Mode:"estimate"} lane} burst || _estimate is not {} snapshot)return false;
        var generation=_cellMoneyGeneration;
        bool Current()=>generation==_cellMoneyGeneration && !_cellMoneyUnknown && !_serverConflict &&
            _saveError is null && _scopedUnresolved is null && _scopedQueue?.Blocked!=true &&
            ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,snapshot) &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) && lane.Owner();
        if(!Current())return false;
        // The first legacy pair may already have blanked its footer. Recover
        // the authoritative opening amounts, not a guessed partial projection.
        if(MaterialsText.Text=="…" || TotalText.Text=="…" || VatText.Text=="…" ||
            SmrEdit.IsReadOnly && SmrEdit.Text=="…" || TransportEdit.IsReadOnly && TransportEdit.Text=="…")
            PublishEstimateMoney(snapshot,preserveEditor:true,preserveLayout:true,provisional:true);
        if(!Current())return true; // a reentrant publication now owns the labels
        if (SmrHintText.Visibility == Visibility.Visible) SmrHintText.Visibility = Visibility.Hidden;
        TotalCaption.Text="ИТОГО · ДО ПЕРЕСЧЁТА";
        TotalsSummary.Text="Предыдущие суммы · пересчёт";
        SourceCheckChip.Visibility=Visibility.Collapsed;
        return true;
    }

    private void PublishCellMoneyWaiting(bool skipSections=false)
    {
        if (!skipSections && !PreparedSaleRowsCurrent)
        {
            _preparedSaleViewportOnly = false;
            foreach (var row in MoneySections()) row.SetEditAmountPreview(true);
            // The disjoint ordinary groups have exact prepared amounts of
            // their own. Keep those mounted labels while the common canonical
            // totals worker folds the accumulated accepted commands.
            bool keepGroups=!_cellMoneyUnknown && _scopedCellBurst is {GroupLane:{Mode:"estimate"} lane} && lane.Owner();
            foreach (var row in MoneyVirtualHeaders())
                if(!keepGroups || !_scopedEstimateGroupPreviewRows.Contains(row))row.SetEditAmountPreview(true);
        }
        if(KeepQueuedEstimateGroupFooter())return;
        MaterialsText.Text = TotalText.Text = VatText.Text = "…";
        // Keep user-editable header inputs intact. Derived read-only values
        // must not masquerade as current amounts while the preview is unknown.
        if (SmrEdit.IsReadOnly) SmrEdit.Text = "…";
        if (TransportEdit.IsReadOnly) TransportEdit.Text = "…";
        if (SmrHintText.Visibility == Visibility.Visible) SmrHintText.Visibility = Visibility.Hidden;
        TotalCaption.Text = "ИТОГО · СВЕРКА";
        DiscountTotalText.Visibility = SourceCheckChip.Visibility = Visibility.Collapsed;
        TotalsSummary.Text = "Правки приняты в очередь · итоги уточняются…";
        if (_inlineStagesOn)
        {
            InlineStagesCards.IsEnabled = false;
            InlineStagesSummary.Text = "Распределение до правки · ожидается сверка с SQL Server…";
        }
    }

    private void ResetCellMoneyPreview()
    {
        _clearScopedDiscountDisplay?.Invoke();
        ++_cellMoneyGeneration;
        _cellMoneyReady=null;
        _cellMoneyCalculation.Cancel();
        if (_cellMoneyPreviewActive && !_preparedSaleViewportOnly)
        {
            foreach (var row in MoneySections()) row.SetEditAmountPreview(false);
            foreach (var row in MoneyVirtualHeaders()) row.SetEditAmountPreview(false);
            foreach (var row in MoneyDraftRows()) row.SetEditAmountPreview(false);
        }
        AbandonRootSaleMoney();
        _bulkMoneyBasis = null;
        _cellMoneyEdits.Clear();
        _preparedSaleViewportOnly = _cellMoneyPreviewActive = _cellMoneyUnknown = _cellMoneyWaiting = false;
    }
}
