using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CompanyQuantityAvailable(long id,string mode)=>CompanyRowAvailable(id,mode,addressed:false);
    private bool CompanyRowAvailable(long id, string mode,bool addressed,
        SqlFinancialGraphCommand.LinkedLiteralPriceSeries? linkedPrice=null, ScopedFinancialBasis? financialRoot=null,
        SqlEstimateIdentityCommand.LinkedQuantitySeries? linkedQty=null,string? financialField=null,DeferredLinkedNoteTransfer? returnedNoteDispatch=null) =>
        !DeferredLinkedLabelPending && !ReverseNoteQtyPending && !ReverseLabelQtyPending && _scopedCellBurst?.DeferredLinkedNoteTransfer is null && (addressed || linkedPrice is not null || linkedQty is not null ? !_inlineStagesOn && _doc is { Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null } &&
            _estimate is { Locked:false } : OrdinaryEstimateMoneyOwner) && _estimate is { } document && _visibleEstimateMode == mode &&
        (_scopedCellBurst is null ? ScopedEstimateReadyForDeferred(document,null,returnedNoteDispatch:returnedNoteDispatch) :
            returnedNoteDispatch is null &&
            _scopedCellBurst is { CompanyRows: { } rows } burst && burst.AddressedPurchaseLane==addressed &&
            ReferenceEquals(burst.LinkedPriceSeries,linkedPrice) && ReferenceEquals(burst.LinkedQuantities,linkedQty) && ReferenceEquals(burst.FinancialRootBasis,financialRoot) &&
            (linkedQty is null || rows.Count < SqlLinkedFinancialGraph.MaxLinkedTerminalPositions) &&
            (burst.Running || linkedQty is null && _saveAwaitingReadback && burst.Next == burst.Accepted.Count &&
                burst.Preparation.IsCompletedSuccessfully &&
                (financialRoot is null ? burst.Accepted.All(a => OwnCellReceipt(burst,a)) : _refreshing || ExactFinancialRootPrefix(burst))) &&
            (financialRoot is null ? rows.Count < SqlWriteQueueMode.MaxPendingCommands && !rows.Contains(id) :
                FinancialRootReservationSlot(burst,id,financialField)) &&
            (ScopedCellBurstCurrent(burst, mode == "estimate" ? null : mode) ||
                addressed && CanBeginAddressedPurchaseReadback(burst,id,mode) ||
                linkedPrice?.RootOnlyPrice==true && CanBeginLinkedPriceReadback(burst,id,mode) ||
                financialRoot is not null && CanBeginFinancialRootReadback(burst,id,mode,financialField)));

    private bool CompanyEstimateQuantity(EditableEstimateRow row) =>
        !row.IsGroup && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
        _scopedEstimateIdentity is { Owner: { CompanyId: > 0, AgreementId:null, StageOf:null } } identity &&
        !identity.HasChildren(row.Id) && identity.Rows.TryGetValue(row.Id, out var native) &&
        native is { Parent:null, StageSource:null, Outside:not true } &&
        NeedsIdentityQuantity(row.Id) && CompanyQuantityAvailable(row.Id, "estimate");

    private bool AddressedPurchaseEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlFinancialGraphCommand.AddressedPurchase? proof)
    {
        basis=_scopedEstimateFinancial;proof=null;
        return !row.IsSystem && !row.IsGroup && !row.IsVirtual && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
            RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) && ReferenceEquals(displayed,row) && FinancialBasisCurrent(basis,_scopedCursor) &&
            basis!.Original.AddressedPurchases?.TryGetValue(row.Id,out proof)==true &&
            proof.MatchesDisplay(basis.Original,row.Id,row.Source.SystemId,row.Source.Name,row.Source.Unit) &&
            CompanyRowAvailable(row.Id,"estimate",addressed:true);
    }
    // The linked owner already captured both exact native originals in one Snapshot.
    // Reuse the same bounded reservation lane for its note on a DIFFERENT root.
    private bool AddressedNoteEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlNoteWriteBaseline? note)
    {
        note=null;
        return AddressedPurchaseEditorReady(row,out basis,out _) &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
            _scopedCells?.Notes.TryGetValue(row.Id,out note)==true &&
            AddressedNoteNative(basis!,row.Id,note) &&
            row.Source.Note==(note.OriginalNote.Value as string??"") &&
            EstimateEditorPolicy.CellAllowed("note",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,
                row.IsAreaSummary,false,_estimate!.SmrMode=="pos",_estimate.BasisAllowed,_serverConflict,0);
    }

    // A linked-price reservation is only for a physical, currently displayed
    // root from the same authoritative graph. In particular it never borrows
    // the addressed internal purchase, note or identity-quantity lanes.
    private bool LinkedPriceSeriesEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,
        out SqlFinancialGraphCommand.LinkedLiteralPriceSeries? series)
    {
        basis=FinancialForEditor([row.Id],"price");
        series=basis?.LinkedPriceSeries;
        return series is not null && basis is not null && _estimate is { } document &&
            LinkedPhysicalRootEditor(row) && (series.RootOnlyPrice || SharedSaleLayout) &&
            FinancialBasisCurrent(basis,_scopedCursor) && basis.Original.FixtureNonce==_scopedReadNonce &&
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true &&
            _scopedCells?.Numbers.ContainsKey((row.Id,"price"))!=true &&
            series.CanReserve(basis.Original,document,row.Source) &&
            CompanyRowAvailable(row.Id,"estimate",addressed:false,linkedPrice:series) &&
            EstimateEditorPolicy.CellAllowed("price",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,
                row.IsAreaSummary,document.Locked,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0);
    }

    // If idle, keep the old single full-graph route for a formula or other
    // unsupported input. Once our series owns the lane, nothing else may enter.
    private bool TrySubmitLinkedLiteralPrice(EditableEstimateRow row,string input,Func<bool>? ownerBeforeAdmission,out bool accepted)
    {
        accepted=false;
        if(!LinkedPriceSeriesEditorReady(row,out var basis,out var series) || _estimate is not { } document ||
            !series!.TryLiteral(basis!.Original,document,row.Source,input,out _))
            return _scopedCellBurst?.LinkedPriceSeries is not null;
        accepted=ownerBeforeAdmission?.Invoke()!=false &&
            QueueCompanyRow(row,row.Id,row.Source.Name,input,basis,null,linkedPrice:series,financialEditorCurrent:ownerBeforeAdmission);
        return true;
    }

    // Reserve the cell on the dispatcher before building its native command. Only
    // the existing SQL FIFO writes. The reader waits for all reserved inputs.
    private bool QueueCompanyQuantity(object row,long id,string name,string input,ScopedFinancialBasis? basis) =>
        QueueCompanyRow(row,id,name,input,basis,null);
    private bool QueueCompanyRow(object row, long id, string name, string input, ScopedFinancialBasis? basis,SqlFinancialGraphCommand.AddressedPurchase? addressed,Func<bool>? costOwner=null,Func<Action<PendingCellOutcome>?>? costPreview=null,Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? costPreparedPreview=null,
        SqlNoteWriteBaseline? addressedNote=null, SqlFinancialGraphCommand.LinkedLiteralPriceSeries? linkedPrice=null,
        string? financialField=null, Func<bool>? financialEditorCurrent=null, FinancialReservation? financialReservation=null,SqlWritePreparedCommand? financialText=null,
        EstimateEditPreview.LinkedPriceMoney? linkedInput=null,Action? directEditorAccepted=null,
        (SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation Reservation,CellEditRecoveryLedger.Attempt Recovery,
            PendingCellDisplay.Edit? RetainedEdit)? deferredSale=null,LinkedCostQuantityOffer? linkedCost=null,DeferredLinkedNoteTransfer? deferredNote=null)
    {
        var linkedQty=linkedInput?.QuantitySeries;
        var mode = _visibleEstimateMode;
        var quantityRoot=linkedCost?.ParentRow ?? row as EditableEstimateRow;
        if(linkedCost is not null && (linkedQty is null || mode is not ("materials" or "summary") ||
            linkedCost.Mode!=mode || linkedCost.Id!=id || !ReferenceEquals(linkedCost.Row,row) ||
            !ReferenceEquals(linkedCost.Series,linkedQty) || !ReferenceEquals(linkedCost.Parent,basis) ||
            !ReferenceEquals(linkedCost.Source,linkedInput!.Row) || costOwner is null || costPreview is null ||
            !linkedCost.Owner() || !costOwner()))return false;
        bool financialColor=financialField=="cost_color";
        bool financialNote=financialField is "note" or "cost_note" || financialColor;
        bool financialLabel=financialField is "name" or "unit";
        bool nonMoney=financialNote || financialLabel;
        bool addressedLane=!nonMoney && (addressed is not null || addressedNote is not null);
        bool financialRoot=financialField is not null;
        var field=financialField ?? (linkedPrice is not null ? "price" : addressedNote is not null ? "note" : addressed is null ? "qty" : "purchase_price");
        bool NoteReady()
        {
            if(addressedNote is null || basis is null || _refreshing)return false;
            if(mode=="estimate")
            {
                if(row is not EditableEstimateRow noteRow)return false;
                ScopedFinancialBasis? noteBasis;
                SqlNoteWriteBaseline? noteOriginal;
                var ready=financialColor?FinancialRootColorEditorReady(noteRow,out noteBasis,out noteOriginal):
                    FinancialRootNoteEditorReady(noteRow,out noteBasis,out noteOriginal);
                return ready && ReferenceEquals(noteBasis,basis) && ReferenceEquals(noteOriginal,addressedNote);
            }
            return mode=="materials" && field=="cost_note" && row is MaterialsRow && costOwner?.Invoke()==true && costPreview is not null &&
                _scopedMaterialsCells?.AdditionalText.TryGetValue((id,field),out var materialNote)==true &&
                ReferenceEquals(materialNote,addressedNote) && FinancialRootNoteAvailable(id,mode,basis,addressedNote);
        }
        bool LabelReady()=>financialText?.Adapter is SqlEstimateIdentityCommand text && basis is not null &&
            !_refreshing && _scopedEstimateIdentity is {} source && CompanyLabelCurrent(_scopedCellBurst,basis,source,id,field,text) &&
            (mode=="estimate"?row is EditableEstimateRow label &&
                FinancialRootIdentityEditorReady(label,field,out var labelBasis,out var labelSource) &&
                ReferenceEquals(labelBasis,basis) && ReferenceEquals(labelSource,source):
                mode is ("materials" or "summary") && costOwner?.Invoke()==true && costPreview is not null &&
                FinancialRootIdentityAvailable(id,mode,basis,source,field));
        if(financialNote && !NoteReady() || financialLabel && !LabelReady())return false;
        if(financialRoot && !nonMoney && (basis is null || addressedLane || linkedPrice is not null ||
            !FinancialRootAvailable(id,mode,basis,field) || _refreshing || financialEditorCurrent?.Invoke()==false ||
            !(financialReservation is not null
                ? FinancialRootReservationCurrent(basis,id,field,input,financialReservation)
                : TryFinancialRootReservation(basis,id,field,input,out financialReservation)) ||
            mode!="estimate" && (costOwner is null || costPreview is null || !costOwner()))) return false;
        var commandBasis=financialRoot ? FinancialRootCommandBasis(basis!) : basis;
        var cross=financialRoot && !ReferenceEquals(commandBasis,basis) ? _financialRootPassive : null;
        SqlWriteChange? linkedPriceAmount=null;
        var returnedNoteDispatch=deferredNote is {ReturnedTerminal:true}?deferredNote:null;
        if (!CompanyRowAvailable(id,mode,addressedLane,linkedPrice,financialRoot ? commandBasis : null,linkedQty,financialField:financialField,returnedNoteDispatch:returnedNoteDispatch) || _estimate is not { } doc || _scopedCursor is not { } cursor ||
            _scopedReadNonce is not { } nonce || !addressedLane && !nonMoney && string.IsNullOrWhiteSpace(input) ||
            addressed is not null && mode!="estimate" && (costOwner is null || costPreview is null || !costOwner()) ||
            addressedNote is not null && (addressed is not null || !financialNote && (mode!="estimate" || row is not EditableEstimateRow) ||
                basis is null || !(financialNote?basis.FinancialRoots?.MatchesNoteNative(basis.Original,id,addressedNote)==true:AddressedNoteNative(basis,id,addressedNote))) ||
            linkedInput is not null && (linkedCost is null && mode!="estimate" || addressedLane || financialRoot || linkedPrice is not null ||
                quantityRoot is not {} qtyRow || basis is null || _scopedEstimateIdentity is not {} qtyOriginal ||
                linkedQty is null || !ReferenceEquals(linkedQty,basis.LinkedQuantities) || !ReferenceEquals(linkedInput.Original,basis.Original) ||
                !ReferenceEquals(linkedInput.Row,qtyRow.Source) || linkedInput.Input!=input || qtyRow.Id!=id ||
                !linkedQty.CanReserve(qtyOriginal,basis.Original,doc,cursor,qtyRow.Source)) ||
            linkedPrice is not null && (addressedLane || mode!="estimate" || row is not EditableEstimateRow linked ||
                basis is null || linked.Id!=id || !ReferenceEquals(basis.LinkedPriceSeries,linkedPrice) ||
                !linkedPrice.TryLiteral(basis.Original,doc,linked.Source,input,out linkedPriceAmount))) return false;
        if(deferredSale is {} transferred && (linkedPrice is not {IsAddressedOnly:true} || mode!="estimate" || field!="price" ||
            addressedLane || financialRoot || linkedQty is not null || _scopedCellBurst is not null ||
            !transferred.Reservation.Offer.FixedRootOnly || transferred.Reservation.Offer.Row.Id!=id ||
            transferred.Reservation.Input!=input || transferred.Reservation.Change!=linkedPriceAmount ||
            transferred.Recovery.Field!=field || transferred.Recovery.Input!=input || !transferred.Recovery.PositionIds.SequenceEqual([id]) ||
            financialEditorCurrent?.Invoke()!=true))return false;
        if(deferredNote is {} noteTransfer&&(field!="note"||mode!="estimate"||!addressedLane||financialRoot||addressed is not null||
            linkedQty is not null||linkedPrice is not null||_scopedCellBurst is not null||deferredSale is not null||
            !ReferenceEquals(addressedNote,noteTransfer.Native)||noteTransfer.Tail.Source.Id!=id||noteTransfer.Tail.Input!=input||
            noteTransfer.Tail.Recovery.Field!=field||noteTransfer.Tail.Recovery.Input!=input||
            !noteTransfer.Tail.Recovery.PositionIds.SequenceEqual([id])||!noteTransfer.Owner()))return false;
        var linkedRow=linkedPrice is not null ? ((EditableEstimateRow)row).Source : null;
        var financialRow=financialRoot && row is EditableEstimateRow estimateRow ? estimateRow.Source : null;
        var identityRow=linkedCost?.Source ?? (mode=="estimate" && !addressedLane && linkedPrice is null && !financialRoot && row is EditableEstimateRow identityKp
            ? identityKp.Source : null);
        var identityVisit=_scopedEstimateVisit;
        var session = _scopedSession;
        var identity = _scopedEstimateIdentity;
        var grid = row is MaterialsRow ? MaterialsGrid : row is SummaryRow ? SummaryGrid : EstimateGrid;
        if (grid is null) return false;
        var source = grid.ItemsSource;
        var noteCells=mode=="materials"?_scopedMaterialsCells:_scopedCells;
        bool Owner() => deferredNote?.Owner()!=false && ReferenceEquals(source, grid.ItemsSource) && ReferenceEquals(identity, _scopedEstimateIdentity) &&
            (addressedNote is null || ReferenceEquals(noteCells,mode=="materials"?_scopedMaterialsCells:_scopedCells)) &&
            (financialRoot ? FinancialRootBasisCurrent(basis!,mode) &&
                (mode=="estimate" ? row is EditableEstimateRow kpRow && ReferenceEquals(financialRow,kpRow.Source) &&
                    RowViewIndex.ByPositionId.TryGetValue(kpRow.Id,out var displayed) && ReferenceEquals(displayed,kpRow) :
                    costOwner?.Invoke()==true) :
             linkedQty is not null ? ReferenceEquals(basis,_scopedEstimateFinancial) && FinancialBasisCurrent(basis,cursor) &&
                ReferenceEquals(doc,_estimate) && ReferenceEquals(cursor,_scopedIdentityCursor) && identityVisit==_scopedEstimateVisit &&
                identity is not null && quantityRoot is {} qty && ReferenceEquals(identityRow,qty.Source) &&
                (linkedCost is null ? ReferenceEquals(row,qty) : linkedCost.Owner() && costOwner?.Invoke()==true) &&
                RowViewIndex.ByPositionId.TryGetValue(qty.Id,out var shown) && ReferenceEquals(shown,qty) &&
                linkedQty.CanReserve(identity,basis!.Original,doc,cursor,qty.Source) :
             linkedPrice is not null ? ReferenceEquals(basis,FinancialForEditor([id],"price")) && ReferenceEquals(doc,_estimate) &&
                row is EditableEstimateRow linkedOwner && ReferenceEquals(linkedRow,linkedOwner.Source) &&
                RowViewIndex.ByPositionId.TryGetValue(linkedOwner.Id,out var shownPrice) && ReferenceEquals(shownPrice,linkedOwner) &&
                linkedPrice.CanReserve(basis!.Original,doc,linkedRow!) :
             addressedLane ? ReferenceEquals(basis,_scopedEstimateFinancial) && (mode=="estimate" || costOwner?.Invoke()==true) :
                ReferenceEquals(basis, mode == "summary" ? _scopedSummaryFinancial : mode == "materials" ? _scopedMaterialsFinancial : null));
        var heldBurst=_scopedCellBurst;
        var burst = heldBurst ?? new ScopedCellBurst(doc, cursor, nonce, _sqlConnectionString, null)
            { CompanyRows = new(), AddressedPurchaseLane=addressedLane, LinkedPriceSeries=linkedPrice, LinkedQuantities=linkedQty,
                FinancialRootBasis=financialRoot ? commandBasis : null, CostTabOwner = mode=="estimate" ? null : Owner,
                FinancialRootOriginRows=financialRoot && mode=="estimate" ? source : null,
                FinancialRootOriginVisit=financialRoot && mode=="estimate" ? _scopedEstimateVisit : null,
                FinancialReservations=financialRoot ? new() : null, LastFinancialReservation=financialRoot ? new() : null,
                FinancialTextReservations=financialRoot ? new() : null };
        // The visible editor is checked again immediately before accepting
        // the ticket. Background preparation thereafter owns the actual
        // sealed native reservation, not the radio button.
        bool WriterOwner()=>cross?.Sealed==true && financialReservation is {} slot
            ? ReferenceEquals(identity,_scopedEstimateIdentity) && session==_scopedSession &&
              FinancialRootBasisCurrent(basis!,mode) && CrossFinancialSealedSlotCurrent(burst,basis!,mode,slot,grid,row,source)
            : Owner();
        int reservedBefore=FinancialRootSlotCount(burst);
        ContractCellSaveQueue queue;
        using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_get_or_create"))
            queue=GetOrCreateScopedQueue(burst.Connection,cursor.ProtocolEpoch);
        // The existing TwoWay WPF note binding publishes the text at Enter. Keep
        // its exact original for a definitive refusal; unknown COMMIT still reconciles.
        Action<PendingCellOutcome>? preview;
        using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_begin_preview"))
        preview = deferredSale?.RetainedEdit is {} retainedEdit && row is EditableEstimateRow retainedRoot &&
            retainedRoot.OwnsPendingPriceEdit(retainedEdit) ? outcome=>retainedRoot.CompletePendingPriceEdit(retainedEdit,outcome) :
            row is EditableEstimateRow kp
            ? financialColor ? BeginScopedColorPreview(new HashSet<long>{id},input,kp) :
              addressedNote is not null || financialLabel ? outcome =>
            {
                if(outcome!=PendingCellOutcome.Rejected || !ReferenceEquals(doc,_estimate) || !Owner() || !_rows.Contains(kp))return;
                if(addressedNote is not null && kp.Note==input)kp.Note=addressedNote.OriginalNote.Value as string??"";
                else if(financialLabel && financialText!.Intent.Changes[0] is {} change)
                {
                    if(field=="name" && kp.Name==(change.Desired.Value as string??""))kp.Name=change.Expected.Value as string??"";
                    if(field=="unit" && kp.Unit==(change.Desired.Value as string??""))kp.Unit=change.Expected.Value as string??"";
                }
            } : BeginScopedPricePreview(kp,field,input,preparedPrice:(financialReservation?.Change.Desired.Value ?? linkedPriceAmount?.Desired.Value) is double native ?
                Money.FromDouble(native) : null,nativeChange:deferredSale?.Reservation.Change ?? linkedInput?.Change)
            : addressed is not null || financialRoot || linkedCost is not null ? costPreview?.Invoke() : BeginCostTabQuantityPreview(row,input);
        if((addressedLane || linkedPrice is not null || linkedQty is not null || financialRoot) && preview is null)return false;
        if(linkedQty is not null && (financialEditorCurrent?.Invoke()==false || !ReferenceEquals(heldBurst,_scopedCellBurst) || !Owner() ||
            !CompanyRowAvailable(id,mode,false,linkedQty:linkedQty)))
        { NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);return false; }
        if(linkedPrice is not null && (!ReferenceEquals(heldBurst,_scopedCellBurst) || !Owner() ||
            !CompanyRowAvailable(id,mode,addressed:false,linkedPrice:linkedPrice) || financialEditorCurrent?.Invoke()==false))
        {
            NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
            return false;
        }
        if(financialRoot && (!ReferenceEquals(heldBurst,_scopedCellBurst) || FinancialRootSlotCount(burst)!=reservedBefore ||
            !Owner() || (financialLabel ? !LabelReady() : financialNote ? !NoteReady() :
                !FinancialRootAvailable(id,mode,basis!,field) || !FinancialRootReservationCurrent(basis!,id,field,input,financialReservation!)) || financialEditorCurrent?.Invoke()==false))
        {
            // Reentrant loss after overwriting a previously painted root must
            // reconcile the authentic prior receipts, not restore a guessed slot.
            if(financialReservation?.Previous is not null && ReferenceEquals(burst,_scopedCellBurst))
            {
                _serverConflict=true;
                _saveError??="Financial root editor changed before reservation.";
                InvalidateScopedBurstMoney(burst);
                RequestRefresh();
            }
            NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
            return false;
        }
        SqlWritePreparedCommand? reservedNote=financialText;
        if(financialLabel)
        {
            if(identity is null || !ScopedQueueIntentCurrent(financialText!,burst.Connection,nonce,cursor.ProtocolEpoch) ||
                !CanReserveCompanyLabel(burst,commandBasis!,identity,id,field,financialText!))
            {NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);return false;}
        }
        if(financialNote)
        {
            try
            {
                var currentNote=CompanyNoteBefore(burst,commandBasis!,addressedNote!)??throw new SqlWriteDependencyException("Exact confirmed note identity required.");
                var note=SqlSchema32NoteCommand.Create(nonce,currentNote,Guid.NewGuid(),session,input,requireUnsignedColor:financialColor);
                reservedNote=SqlWriteExecutor.Prepare(note.Intent,note);
                if(!CanReserveCompanyNote(burst,commandBasis!,addressedNote!,reservedNote))
                    throw new SqlWriteDependencyException("Примечание больше не владеет исходной строкой.");
            }
            catch(Exception ex)
            {
                NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
                SetStatus(ex.Message,true);
                return false;
            }
        }
        var recovery = deferredSale?.Recovery ?? deferredNote?.Tail.Recovery ?? _cellRecovery.Begin([id],field,input,name);
        burst.DeferredLinkedNoteTransfer=deferredNote;
        _scopedCellBurst = burst;
        burst.CompanyRows!.Add(id);
        if(financialRoot)
        {
            // The one additional target owner is pinned before any CPU/SQL
            // work. Original KP ownership remains unchanged.
            if(cross is not null)cross.TargetWriterOwner=Owner;
            if(!nonMoney)
            {
                burst.FinancialReservations!.Add(financialReservation!);
                burst.LastFinancialReservation![id]=financialReservation!;
            }
            else burst.FinancialTextReservations!.Add((id,field),(reservedNote!,addressedNote));
            burst.Pending.Add((id,field));
            // Exact independent company root reservation, before monetary
            // callbacks and before background preparation. No SQL ACK implied.
            if(!nonMoney)try{directEditorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        }
        if(financialRoot && !nonMoney && row is EditableEstimateRow financialKp && EstimateEditPreview.AffectsMoney(field))
        {
            using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_start_parent_projection"))
                if(!HasFinancialRootNotes(burst))StartFinancialRootParentProjection(burst,financialReservation!);
            using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_track_money"))
                TrackCellMoneyEdit(financialKp.Id,field,input);
        }
        if(linkedQty is not null)
        {
            burst.CanProjectEstimateMoney=false;
            if(!TryTrackLinkedQuantityMoney(basis!,linkedInput!))
                InvalidateCellMoneyPreview();
        }
        if(linkedPrice is not null)
        {
            // Exact fixed-only addressed sale can reuse the parent canonical
            // projection. It still cannot enter the generic navigation lane.
            // Every other linked case waits for authoritative readback.
            burst.CanProjectEstimateMoney=false;
            if(linkedPriceAmount is null || !TryTrackLinkedPriceMoneyEdit(linkedRow!,input,basis!,linkedPrice,linkedPriceAmount))
                InvalidateCellMoneyPreview();
        }
        // The reservation and its visible preview already belong to this exact
        // burst. Don't initialize the cold async writer state machine in Enter,
        // or post its first continuation ahead of the next independent Input.
        // Capture the preceding task BEFORE replacing the tail; no extra FIFO.
        var precedingPreparation=burst.Preparation;
        long crossEdgeSequence=0;
        if(FinancialCrossEdgeTraceEnabled && financialRoot && !nonMoney && mode=="estimate" &&
            field is ("qty" or "price") && burst.FinancialReservations is {Count:1})
        {
            crossEdgeSequence=StartupTrace.LiveSequence;
            if(crossEdgeSequence==0)crossEdgeSequence=StartupTrace.NewLiveSequence();
            burst.FinancialCrossEdgeSequence=crossEdgeSequence;
        }
        using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_post_prepare"))
        {
            FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_post_background");
            burst.Preparation = PostCompanyBurstWork(()=>Prepare(precedingPreparation),out var kickoff);
            // Every kickoff starts at Background. Only pin the first newly
            // accepted, literal parent КП root, for a possible later observed
            // warm cross-tab loan. A same-tab suffix replaces the tail.
            if(heldBurst is null && _isKp && financialRoot && !nonMoney && mode=="estimate" &&
                field is ("qty" or "price") && financialReservation is {Previous:null,PendingLabel:null,Label:null,PriceFormulaKey:false} ticket &&
                burst.FinancialReservations is [var first] && ReferenceEquals(first,ticket) &&
                burst.CompanyRows is {Count:1} && burst.Accepted.Count==0 && precedingPreparation.IsCompletedSuccessfully &&
                ReferenceEquals(burst,_scopedCellBurst) && kickoff.Status==DispatcherOperationStatus.Pending)
                burst.FinancialRootKickoff=new(ticket,burst.Preparation,kickoff);
        }
        if (!burst.Running)
            using(GridEditInteraction.MeasureInputPhase(grid,"company_queue_start_burst"))
                StartCellBurst(burst,queue);
        return true;

        async Task Prepare(Task prior)
        {
            bool promoted=false;
            if(burst.FinancialRootKickoff is {} kickoff && ReferenceEquals(kickoff.Ticket,financialReservation))
            {
                promoted=kickoff.Operation.Priority==DispatcherPriority.Input;
                burst.FinancialRootKickoff=null;
            }
            FinancialCrossEdgeMark(crossEdgeSequence,promoted?"live_ui_cross_edge_input_entry":"live_ui_cross_edge_background_entry");
            // The common dispatcher post is already after this Enter; only an
            // observed exact warm loan may raise that same pending kickoff.
            // A company supplier prefix keeps its real receipt even when B is
            // provably refused before a ticket. An exception while admitting B
            // cannot prove non-application and must retain that reservation.
            bool submissionPossible=false;
            try
            {
                await prior;
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_prior_ready");
                if((linkedQty is not null || linkedPrice is not null || financialRoot) && (!WriterOwner() || _serverConflict || _scopedUnresolved is not null || _scopedQueue?.Blocked==true))
                    throw new SqlWriteDependencyException("The linked price reservation no longer owns its snapshot.");
                var original = commandBasis?.Original;
                SqlFinancialGraphCommand? predecessor=null;
                SqlWriteExecutionResult? confirmation=null;
                SqlWritePreparedCommand? workLabelFirst=null;
                SqlWriteExecutionResult? workLabelResult=null;
                if (!addressedLane && burst.Accepted.LastOrDefault() is { } previous)
                {
                    var receipt = await previous.Completion;
                    if (receipt.ScopedResult is not { } result ||
                        !SqlWriteReceipt.IsConfirmed(session,previous.Command.Intent,result))
                        throw new SqlWriteDependencyException("Предыдущая запись не подтверждена.");
                    // The graph compares the entire original. Advance only through our exact receipt.
                    if(financialRoot)
                    {
                        // A distinct native text slot cannot change another
                        // root's numeric operands. The identity/catalog overlay
                        // is verified against the complete terminal Snapshot.
                        if(financialReservation?.PendingLabel is not null)
                        {
                            // Only B's existing Background preparation may
                            // bind the actual first label receipt. Never read a
                            // displayed name/catalog or wait on collector state.
                            workLabelFirst=previous.Command;
                            workLabelResult=result;
                        }
                        if(!nonMoney && burst.Accepted.LastOrDefault(a=>a.Command.Adapter is SqlFinancialGraphCommand) is {} priorGraph)
                        {
                            predecessor=(SqlFinancialGraphCommand)priorGraph.Command.Adapter;
                            confirmation=(await priorGraph.Completion).ScopedResult;
                            if(!SqlWriteReceipt.IsConfirmed(session,priorGraph.Command.Intent,confirmation))
                                throw new SqlWriteDependencyException("Предыдущая финансовая запись не подтверждена.");
                        }
                    }
                    else if(linkedPrice is not null)
                    {
                        predecessor=previous.Command.Adapter as SqlFinancialGraphCommand ??
                            throw new SqlWriteDependencyException("The linked price predecessor is not a financial graph.");
                        confirmation=result;
                    }
                    else if(linkedQty is not null)
                    {
                        if(previous.Command.Adapter is not SqlEstimateIdentityCommand own || identity is null ||
                            linkedQty.OwnReceipt(own,result.Receipt!,session,identity)?.Target.Id!=previous.Id)
                            throw new SqlWriteDependencyException("Unconfirmed independent linked quantity predecessor.");
                    }
                    else if (original is not null)
                        original = ((SqlFinancialGraphCommand)previous.Command.Adapter).Advance(session,result);
                }
                if((linkedQty is not null || linkedPrice is not null || financialRoot) && (!WriterOwner() ||
                    !ScopedCellBurstCurrent(burst,mode=="estimate" ? null : mode,reserved:true)))
                    throw new SqlWriteDependencyException("The linked price reservation no longer owns its snapshot.");
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_worker_submit");
                var prepared = await Task.Run(() =>
                {
                    FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_worker_entry");
                    if(nonMoney)
                    {
                        return reservedNote!;
                    }
                    if(financialRoot)
                    {
                        var series=commandBasis!.FinancialRoots!;
                        var nativeReservation=financialReservation!;
                        if(nativeReservation.PendingLabel is not null)
                        {
                            if(identity is null || workLabelFirst is null || predecessor is not null || confirmation is not null ||
                                !series.TryBindPendingLabelWork(original!,identity,nativeReservation,workLabelFirst,workLabelResult,session,out var bound))
                                throw new SqlWriteDependencyException("Exact confirmed label and generated catalog required for the pending Work slot.");
                            nativeReservation=bound;
                        }
                        var root=series.Prepare(original!,nativeReservation,Guid.NewGuid(),session,predecessor,confirmation);
                        FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_series_prepared");
                        var nativePrepared=SqlWriteExecutor.Prepare(root.Intent,root);
                        FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_worker_done");
                        return nativePrepared;
                    }
                    if(linkedQty is not null)
                    {
                        var command=linkedQty.Prepare(identity!,original!,doc,cursor,identityRow!,input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(command.Intent,command);
                    }
                    if(linkedPrice is not null)
                    {
                        var linkedCommand=linkedPrice.Prepare(original!,doc,linkedRow!,input,Guid.NewGuid(),session,predecessor,confirmation);
                        if(deferredSale is {} transfer && !transfer.Reservation.MatchesPrepared(original!,linkedCommand))
                            throw new SqlWriteDependencyException("Отложенная цена изменила ожидаемый состав финансовой операции.");
                        return SqlWriteExecutor.Prepare(linkedCommand.Intent,linkedCommand);
                    }
                    if(addressedNote is not null)
                    {
                        var note=SqlSchema32NoteCommand.Create(nonce,addressedNote,Guid.NewGuid(),session,input);
                        if(deferredNote is {} transfer&&(note.Intent.Changes is not [var delta]||
                            delta.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,"note")||
                            !delta.Expected.Equals(transfer.Native.OriginalNote)||!delta.Desired.Equals(transfer.Tail.Desired)))
                            throw new SqlWriteDependencyException("Deferred note native delta changed.");
                        return SqlWriteExecutor.Prepare(note.Intent,note);
                    }
                    if(addressed is not null)
                    {
                        var purchase=SqlFinancialGraphCommand.CreateAddressedPurchase(original!,addressed,input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(purchase.Intent,purchase);
                    }
                    if (original is null)
                    {
                        var cell = SqlEstimateIdentityCommand.Create(identity!,"qty",[id],input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(cell.Intent,cell);
                    }
                    var graph = SqlFinancialGraphCommand.CreateDirectCompanyQuantity(original,id,input,Guid.NewGuid(),session);
                    return SqlWriteExecutor.Prepare(graph.Intent,graph);
                });
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_ui_continuation");
                Action<PendingCellOutcome> BeginAdmitted()
                {
                    // EnqueueScopedBurstInput calls this only after transferring
                    // the actual ticket and appending its immutable command.
                    if(identityRow is not null && row is EditableEstimateRow kp && identity is not null && prepared.Adapter is SqlEstimateIdentityCommand)
                    {
                        var tentative=preview;preview=null;
                        preview=BeginAdmittedIdentityQuantityPreview(kp,doc,identityRow,identity,prepared,input,tentative,
                            ()=>Owner() && identityVisit==_scopedEstimateVisit && ScopedCellBurstCurrent(burst,reserved:true));
                    }
                    return outcome=>NotifyPendingCellOutcome(preview,outcome);
                }
                if (!WriterOwner() || !ScopedCellBurstCurrent(burst,mode=="estimate" ? null : mode, reserved:true) ||
                    !ScopedQueueIntentCurrent(prepared,burst.Connection,nonce,cursor.ProtocolEpoch) ||
                    addressedLane && mode=="estimate" && burst.SupersededOwnRead is null && !CanAppendAddressedInputs(burst,prepared) ||
                    financialRoot && !CanAppendFinancialRootInputs(burst,prepared,id,field))
                    throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
                var finishIdle=mode=="estimate"?null:CaptureCostGridIdleRow(grid,row,Owner);
                submissionPossible=true;
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_admit_begin");
                if(!EnqueueScopedBurstInput(burst,id,field,input,name,prepared,BeginAdmitted,finishIdle,preparedRecovery:recovery))
                {
                    // False is the shared enqueue's pre-ticket refusal, not
                    // an uncertain SQL completion.
                    submissionPossible=false;
                    throw new SqlWriteDependencyException("Изменился исходный снимок количества.");
                }
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_admitted");
                if(linkedQty is not null&&mode=="estimate")CompleteEarlyLinkedTabAfterTicket(burst,prepared);
                // The preceding KP command now has its exact prepared intent.
                // A warm target may project it without waiting for SQL ACK.
                if(financialRoot && !HasFinancialRootNotes(burst) && mode=="estimate")TryStartFinancialRootCrossPaint();
                if (mode!="estimate" && basis is not null && mode == _visibleEstimateMode)
                    try { if(financialRoot) { if(Owner()) preview+=costPreparedPreview?.Invoke(prepared); }
                        else if(linkedCost is not null) { if(Owner())preview+=costPreparedPreview?.Invoke(prepared); }
                        else if(addressed is null)preview=BeginPreparedCostTabQuantityPreview(row,[id],prepared)??preview;
                        else if(Owner())preview+=costPreparedPreview?.Invoke(prepared); }
                    catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            }
            catch (Exception ex)
            {
                FinancialCrossEdgeMark(crossEdgeSequence,"live_ui_cross_edge_prepare_interrupted");
                if(financialRoot)
                {
                    _serverConflict=true; // no reentrant dependent admission after a refused preparation
                    _saveError??=ex.Message;
                    if(!submissionPossible && burst.CompanyFirstMaterial is {} supplier && ReferenceEquals(burst,_scopedCellBurst) &&
                        burst.Accepted is [var first] && ReferenceEquals(first.Command,supplier.Prepared) &&
                        burst.FinancialReservations is [var refused] && ReferenceEquals(refused,financialReservation) &&
                        burst.LastFinancialReservation is {Count:1} last && ReferenceEquals(last.GetValueOrDefault(id),refused) &&
                        burst.CompanyRows is {} ids && first.Id!=id && ids.SetEquals([first.Id,id]))
                    {
                        // Retire only the never-submitted B. A's actual own
                        // receipt still receives the mandatory native read;
                        // the failure fence above remains active for recovery.
                        burst.FinancialReservations.Clear();last.Remove(id);ids.Remove(id);
                    }
                    if(!submissionPossible && financialReservation is {PendingLabel:not null} deferredWork &&
                        ReferenceEquals(burst,_scopedCellBurst) && burst.Accepted is [var ownLabel] && ownLabel.Id==id &&
                        ReferenceEquals(ownLabel.Command,deferredWork.PendingLabel.First) &&
                        OwnFinancialRootReceipt(burst,ownLabel,recorded:false,out var labelReceipt) && OwnFinancialRootText(burst,ownLabel,labelReceipt!) &&
                        burst.FinancialReservations is [var local] && ReferenceEquals(local,deferredWork) &&
                        burst.LastFinancialReservation is {Count:1} localLatest && ReferenceEquals(localLatest.GetValueOrDefault(id),local) &&
                        burst.CompanyRows is {Count:1} ownRows && ownRows.Contains(id))
                    {
                        // B is definitively never submitted. Keep the actual
                        // A receipt and its native root for ordinary recovery.
                        burst.FinancialReservations.Clear();localLatest.Remove(id);
                    }
                    burst.Pending.Remove((id,field));
                    FenceFailedCrossFinancialRoot(burst,PendingCellOutcome.Rejected);
                }
                NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
                _cellRecovery.RecordFailure(recovery,false,ex.Message);
                _saveError ??= ex.Message;
                _serverConflict = true;
                if(financialRoot || linkedPrice is not null || linkedQty is not null) InvalidateScopedBurstMoney(burst);
                ScheduleCellRecoveryReport();
            }
        }
    }
}
