using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using FinancialReservation = GmcSmeta.Core.Db.SqlFinancialGraphCommand.FinancialRootSeries.Reservation;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Opt-in timings use the existing bounded asynchronous trace. No new posts,
    // blocking metric probes, native owner checks or diagnostic payload values.
    private static readonly bool FinancialCrossEdgeTraceEnabled=StartupTrace.LiveInputEnabled &&
        Environment.GetEnvironmentVariable("GMC_SMETA_TEST_CROSS_EDGE_DIAGNOSTICS")=="1";
    private static void FinancialCrossEdgeMark(long sequence,string phase)
    {if(sequence!=0)StartupTrace.LiveMark(phase,sequence);}

    // Attach the native operand proof to the SAME immutable financial Snapshot.
    // The existing graph remains available for the established single-input
    // routes when the small independent-root proof cannot be captured.
    private static ScopedFinancialBasis? WithFinancialRootSeries(ScopedFinancialBasis? basis,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? operands,CancellationToken token,bool materialsSale=false)
    {
        if(basis is null) return null;
        try
        {
            return basis with {FinancialRoots=operands is null ? null :
                SqlFinancialGraphCommand.FinancialRootSeries.Capture(basis.Original,operands,token,materialsSale)};
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or OverflowException)
        {return basis with {FinancialRoots=null};}
    }

    // A newer complete cost publication can own one native literal price
    // while the hidden parent remains old. It is not a parent FIFO lease.
    private bool CostCurrentPriceOwner(ScopedFinancialBasis cost,SqlWriteFeedCursor cursor,SqlWriteFeedCursor? parent,
        SqlWriteFeedCursor? openedObserved,SqlWriteFeedCursor? displayedBasis,SqlWriteFeedCursor? observed,
        IReadOnlySet<string>? costKinds,string nonce,string connection,Guid session) =>
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is >0 && _scopedUnresolved is null && _scopedCellBurst is null &&
        session==_scopedSession && connection==_sqlConnectionString && nonce==_scopedReadNonce &&
        _scopedCursor is {IsPartial:false} owner && ReferenceEquals(parent,owner) &&
        cursor.Version>owner.Version && cursor.IsCompletedContinuationOf(owner) &&
        ReferenceEquals(cursor,displayedBasis) && ReferenceEquals(openedObserved,observed) &&
        observed?.IsSameCompletedCheckpoint(cursor)==true &&
        _scopedFeedKinds is {} kinds && costKinds?.SetEquals(kinds)==true && kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
        _scopedEstimateIdentity is {} identity && ReferenceEquals(_scopedIdentityCursor,owner) &&
        FinancialBasisCurrent(cost,cursor) && cost.Original.Identity==identity.Owner &&
        cost.Original.Identity.CompanyId==_doc.CompanyId && identity.Nonce==nonce &&
        cost.Original.FixtureNonce==nonce && cost.Original.SummaryLink is null;

    private FinancialReservation? CaptureCostCurrentPriceTicket(ScopedFinancialBasis cost,SqlWriteFeedCursor cursor,SqlWriteFeedCursor? parent,
        SqlWriteFeedCursor? openedObserved,SqlWriteFeedCursor? displayedBasis,SqlWriteFeedCursor? observed,
        IReadOnlySet<string>? costKinds,string nonce,string connection,Guid session,long id,
        SqlMaterialMarkupOriginal operand,long? procurement,decimal shownQty,string field,string input)
    {
        if(field is not ("price" or "purchase_price" or "qty") || _estimate is not {} document || !ScopedEstimateReady(document) || _scopedWritePending ||
            _scopedConfirmedReadback is not null || _inputReadback is not null || _financialRootPassive is not null ||
            !CostCurrentPriceOwner(cost,cursor,parent,openedObserved,displayedBasis,observed,costKinds,nonce,connection,session) ||
            cost.FinancialRoots is not {} series || !series.Operands.TryGetValue(id,out var native) ||
            !ReferenceEquals(operand,native) || procurement is not >0 || operand.ProcurementId!=procurement || operand.Fact.Value is not null ||
            operand.Quantity?.Value is not double quantity || !double.IsFinite(quantity) || Money.FromDouble(quantity)!=shownQty ||
            !series.TryProject(cost.Original,id,field,input,null,out var ticket) ||
            field=="purchase_price" && ticket.PriceFormulaKey || // the newer standalone cost role remains literal-only
            field=="qty" && (SqlFormulaKeyEvidence.Read(operand.Plan.Formulas,"qty").Value is not null ||
                !ticket.Before.Plan.Formulas.Equals(ticket.After.Plan.Formulas)))return null;
        return ticket;
    }

    private bool FinancialRootBasisCurrent(ScopedFinancialBasis basis,string mode)
    {
        if(mode is not ("estimate" or "materials" or "summary") || !OrdinaryEstimateMoneyOwner ||
            _scopedCursor is not {IsPartial:false} floor || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || identity.Nonce!=_scopedReadNonce ||
            identity.Owner!=basis.Original.Identity || identity.Owner.ContractId!=_contractId ||
            identity.Owner.ObjectId!=_objectId || basis.Original.FixtureNonce!=_scopedReadNonce ||
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            basis.FinancialRoots is null || basis.Cursor.Version!=floor.Version ||
            !basis.Cursor.IsCompletedContinuationOf(floor) ||
            _scopedEstimateFinancial is not {} parent || !FinancialBasisCurrent(parent,floor) ||
            parent.Original.Identity!=basis.Original.Identity || parent.Original.FixtureNonce!=basis.Original.FixtureNonce)
            return false;
        return mode switch
        {
            "estimate"=>ReferenceEquals(basis,_scopedEstimateFinancial) && FinancialBasisCurrent(basis,floor),
            "materials"=>ReferenceEquals(basis,_scopedMaterialsFinancial) && FinancialBasisCurrent(basis,_scopedMaterialsCursor),
            "summary"=>ReferenceEquals(basis,_scopedSummaryFinancial) && FinancialBasisCurrent(basis,_scopedSummaryCursor),
            _=>false
        };
    }

    // A sibling may use the same series only through a proven mounted
    // joint postimage and its own exact native operand, never by tab selection.
    private bool FinancialRootAvailable(long id,string mode,ScopedFinancialBasis basis,string field) =>
        _visibleEstimateMode==mode && FinancialRootBasisCurrent(basis,mode) &&
        (_scopedCellBurst is not {CompanyFirstMaterial:not null} supplierBurst || CompanyFirstMaterialEditorAvailable(supplierBurst,id,mode,field)) &&
        (field!="work_price" || mode=="estimate" && _financialRootPassive is null) &&
        (_financialRootPassive is null || CrossFinancialRootTargetAvailable(basis,id,field) ||
            mode=="estimate" && ReturnedFinancialRootTargetAvailable(basis,id,field)) &&
        (_scopedCellBurst is not {} mixed || !HasFinancialRootNotes(mixed) ||
            mixed.CompanyRows!.SetEquals(mixed.LastFinancialReservation!.Keys.Concat(mixed.FinancialTextReservations!.Keys.Select(k=>k.Id))) &&
            (mixed.CompanyRows.Contains(id)!=true || ConfirmedCompanyRootFirst(mixed,id)?.Command.Adapter is SqlEstimateIdentityCommand ||
                PendingSummaryLabelWorkTicket(mixed,basis,id,field) is not null)) &&
        // An older non-FIFO worker may be preparing before it increments its
        // pending SQL count; never reserve ahead of that unadmitted operation.
        (_scopedCellBurst is not null || !_scopedWritePending && _scopedConfirmedReadback is null) &&
        FinancialRootScalarNativeReady(id,basis,field) &&
        CompanyRowAvailable(id,mode,addressed:false,financialRoot:FinancialRootCommandBasis(basis),financialField:field);

    // Shared actual physical native role; the caller separately proves its
    // own FIFO admission (ordinary root reservations or a proven group lane).
    private bool FinancialRootScalarNativeReady(long id,ScopedFinancialBasis basis,string field)=>
        _scopedUnresolved is null && _scopedEstimateIdentity is {} identity && identity.Rows.TryGetValue(id,out var native) &&
        native is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
        !identity.HasChildren(id) && !SqlEstimateIdentityOriginal.Summary(native) &&
        basis.FinancialRoots?.CanReserve(basis.Original,id,field)==true &&
        SameFinancialRootNativeParent(basis,id,field is "work_cost" or "work_sell");

    // Materials and its parent may be separate Snapshot transactions. A
    // matching watermark alone never substitutes a different native operand.
    private bool SameFinancialRootNativeParent(ScopedFinancialBasis tab,long id,bool workRates=false,bool exactAbsentProcurement=false)
    {
        if(_scopedEstimateFinancial is not {} parent) return false;
        if(ReferenceEquals(parent,tab)) return true;
        var left=parent.Original.Graph.Cells;
        var right=tab.Original.Graph.Cells;
        foreach(var field in new[]{"system_id","parent_id","stage_src","out_of_kp","name","unit","qty","price","purchase_price","work_price","formulas"})
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
            if(!left.TryGetValue(target,out var value) || !right.TryGetValue(target,out var other) || !value.Equals(other))
                return false;
        }
        if(exactAbsentProcurement)
        {
            // The position graph contains no procurement rows. Equal scalar
            // values do not prove absence across independently captured tabs.
            if(parent.Original.IndependentCompanyQuantities?.Contains(id)!=true ||
                tab.Original.IndependentCompanyQuantities?.Contains(id)!=true ||
                tab.FinancialRoots?.Operands.TryGetValue(id,out var tabOperand)!=true ||
                tabOperand.ProcurementId is not null || tabOperand.Fact.Value is not null)return false;
            if(parent.FinancialRoots?.Operands.TryGetValue(id,out var parentOperand)==true &&
                (parentOperand.ProcurementId is not null || parentOperand.Fact.Value is not null ||
                    !SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,tabOperand)))return false;
        }
        if(workRates)
        {
            if(parent.FinancialRoots?.Operands.TryGetValue(id,out var parentRow)!=true ||
                tab.FinancialRoots?.Operands.TryGetValue(id,out var tabRow)!=true ||
                parentRow.WorkCost is null || parentRow.WorkSell is null ||
                !SqlFinancialGraphCommand.SameFinancialRootOperands(parentRow,tabRow))return false;
            foreach(var field in new[]{"work_cost","work_sell"})
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);
                if(!left.TryGetValue(target,out var value) || !right.TryGetValue(target,out var other) || !value.Equals(other))return false;
            }
        }
        return true;
    }

    private bool FinancialRootEditorReady(EditableEstimateRow row,string? field,out ScopedFinancialBasis? basis)
    {
        basis=_scopedEstimateFinancial;
        return basis is not null && FinancialRootNumericDisplayReady(row,field,basis) && FinancialRootAvailable(row.Id,"estimate",basis,field!);
    }

    private bool FinancialRootNumericDisplayReady(EditableEstimateRow row,string? field,ScopedFinancialBasis basis,bool allowExpandedGroupMember=false)
    {
        if(field is not ("price" or "purchase_price" or "qty" or "work_price") || _estimate is not {} document ||
            field=="work_price" && document.SmrMode!="pos" ||
            row.IsGroup || row.IsSub || row.IsAreaSummary || row.IsVirtual || row.IsSystem || row.OutOfKp ||
            row.Source.ParentPositionId is not null ||
            !FinancialRootNumericView(row) && !(allowExpandedGroupMember && row.DisplayIndentLevel==1 &&
                _scopedCellBurst is {GroupLane:{Mode:"estimate",CompanyBasis:{} held}} && ReferenceEquals(held,basis) && EstimateGroupPhysicalMounted(row)) || !EstimateTablePanel.IsVisible ||
            !RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) || !ReferenceEquals(displayed,row) ||
            _scopedCells?.Numbers.ContainsKey((row.Id,field))==true ||
            field=="qty" && !NeedsIdentityQuantity(row.Id) ||
            !EstimateEditorPolicy.CellAllowed(field,row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,
                row.IsAreaSummary,document.Locked,document.SmrMode=="pos",document.BasisAllowed,_serverConflict,0))
            return false;
        var graph=basis.Original.Graph.Cells;
        var id=row.Id;
        bool Match(string name,object? value)=>graph.TryGetValue(new(SqlWriteEntity.Position,id,name),out var cell) && cell.MatchesNative(value);
        if (!(Match("unit",row.Source.Unit) || row.Source.Unit.Length==0 && Match("unit",null)) ||
            !Match("name",row.Source.Name) || !Match("system_id",(long)row.Source.SystemId) ||
            !MatchesNumber(field, field=="qty" ? row.Source.Qty : field=="price" ? row.Source.Price :
                field=="work_price"?row.Source.WorkPrice:row.Source.PurchasePrice,
                nullIsZero:field is "qty" or "price")) return false;
        if(field=="work_price" && (basis.FinancialRoots?.Operands.GetValueOrDefault(id)?.WorkPrice is not {} nativeWork ||
            !row.Source.MatchesNativeNumber(field,nativeWork)))return false;
        if(field!="qty")return true;

        // The established quantity editor pinned the complete identity original
        // and logical formula key. The new financial route must start from the
        // identical raw input, not a second version inferred from display text.
        if (_scopedEstimateIdentity is not {} identity || !identity.Rows.TryGetValue(id,out var native) ||
            basis.FinancialRoots is not {} series || !series.Operands.TryGetValue(id,out var operand) ||
            !native.Catalog.Equals(operand.Sale.Identity.CatalogId) ||
            !graph.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var quantity) || !native.Quantity.Equals(quantity) ||
            operand.Quantity?.Equals(quantity)!=true ||
            !graph.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map) || !native.Formulas.Equals(map) ||
            (map.Value as string??"")!=row.Source.Formulas ||
            !MatchesNumber("price",row.Source.Price,nullIsZero:true) ||
            !MatchesNumber("work_price",row.Source.WorkPrice??0m,nullIsZero:true)) return false;
        try { return row.Source.Amount==Money.Amount(row.Source.Qty,row.Source.Price); }
        catch(OverflowException) { return false; }

        bool MatchesNumber(string name,decimal? shown,bool nullIsZero) =>
            graph.TryGetValue(new(SqlWriteEntity.Position,id,name),out var value) &&
            (value.Value switch
            {
                null => nullIsZero ? shown==0m : shown is null,
                double raw when double.IsFinite(raw) && raw>=0 && raw<=(double)NumberText.MaxNumber => Money.FromDouble(raw)==shown,
                _=>false
            });
    }

    private static int FinancialRootSlotCount(ScopedCellBurst burst)=>
        (burst.FinancialReservations?.Count??0)+(burst.FinancialTextReservations?.Count??0)+(burst.CompanyFirstMaterial is null?0:1);

    // This special slot is a real generated supplier creation, not a financial
    // graph or a text reservation. The original Materials source remains pinned
    // to the same parent checkpoint until the common terminal readback.
    private bool CompanyFirstMaterialSourceCurrent(ScopedCellBurst burst,SqlMaterialSupplierCreateCommand.CompanyFirstMaterial supplier,bool readback=false) =>
        ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.CompanyFirstMaterial,supplier) &&
        _visibleEstimateMode is ("materials" or "summary") && _financialRootPassive is null &&
        burst is {FinancialRootBasis:{} basis,GroupLane:null,Arrival:null,AddressedPurchaseLane:false,LinkedPriceSeries:null,LinkedQuantities:null,
            FinancialTextReservations:{Count:0},CrossNotesJoined:false,CrossNoteSeries:null,HasCrossTabSale:false} &&
        (burst.ReadbackFailure is null || readback && CanCollectRetainedConfirmedReadback(burst.ReadbackFailure)) &&
        FinancialRootBasisCurrent(basis,_visibleEstimateMode) && !basis.Original.EstimateCells &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) &&
        burst.Nonce==_scopedReadNonce && burst.Connection==_sqlConnectionString && burst.CostTabOwner?.Invoke()==true &&
        (_visibleEstimateMode=="materials" ? _scopedMaterialsSupplier is {Locked:false,CanCreateSupplierRow:true} source &&
            ReferenceEquals(source.Cursor,_scopedMaterialsCursor) && source.Cursor.IsSameCompletedCheckpoint(burst.Cursor) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(source.Cursor)==true &&
            source.Absent.GetValueOrDefault(supplier.Absence.PositionId)==supplier.Absence :
            _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
            _scopedSummaryCursor is {} floor && floor.IsSameCompletedCheckpoint(burst.Cursor) &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(floor)==true &&
            _scopedSummarySuppliers?.GetValueOrDefault(supplier.Absence.PositionId) is {} witness &&
            witness.MatchesAbsence(supplier.Absence,burst.Cursor.ProtocolEpoch,_contractId,supplier.Absence.PositionId) &&
            supplier.Absence.CompanyCatalog is {} catalog && catalog.MatchesNative(witness.CatalogId)) &&
        ScopedQueueIntentCurrent(supplier.Prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch);

    private bool OwnCompanyFirstMaterialReceipt(ScopedCellBurst burst,ScopedCellInput a,bool recorded) =>
        burst.CompanyFirstMaterial is {} supplier && ReferenceEquals(supplier.Prepared,a.Command) &&
        a.Id==supplier.Absence.PositionId && a.Field=="supplier" &&
        OwnFinancialRootReceipt(burst,a,recorded,out var own) && supplier.ReceiptProof(own!,_scopedSession) is not null;

    // Both cost views project money only for the actual independent B writer.
    // Supplier creation A owns no financial operand or synthetic numeric slot.
    private bool CompanyFirstSupplierPairMoneyCurrent(ScopedCellBurst burst,FinancialReservation number,ScopedCellInput next) =>
        burst.CompanyFirstMaterial is {} supplier && CompanyFirstMaterialSourceCurrent(burst,supplier) &&
        burst.FinancialRootBasis is {} finance && finance.FinancialRoots is {} roots &&
        burst.FinancialReservations is [var ticket] && ReferenceEquals(ticket,number) &&
        burst.Accepted is [var first,var last] && ReferenceEquals(last,next) &&
        ReferenceEquals(first.Command,supplier.Prepared) && first.Id==supplier.Absence.PositionId && first.Field=="supplier" &&
        next.Id==number.Position && next.Field==number.Field && supplier.CanFollow(number) &&
        ReferenceEquals(burst.LastFinancialReservation?.GetValueOrDefault(number.Position),number) &&
        PendingOrConfirmedPrice(first) && PendingOrConfirmedPrice(next) &&
        (!first.Completion.IsCompleted || OwnCompanyFirstMaterialReceipt(burst,first,recorded:first.ConfirmedReceipt is not null)) &&
        (!next.Completion.IsCompleted || OwnFinancialRootReceipt(burst,next,recorded:next.ConfirmedReceipt is not null,out _)) &&
        next.Command.Adapter is SqlFinancialGraphCommand graph && roots.OwnsCommand(graph,finance.Original,number.Position,number.Field,number);

    // One disjoint native price/plan editor can open while A is pending or
    // during its positive owned read. The issuing series checks B's actual
    // reservation scope at Enter. No same-root, third input, note or borrowed tab.
    private bool CompanyFirstMaterialEditorAvailable(ScopedCellBurst burst,long id,string mode,string? field) =>
        mode==_visibleEstimateMode && mode is ("materials" or "summary") && field is ("price" or "purchase_price") &&
        !_serverConflict && _saveError is null && _scopedUnresolved is null &&
        burst.CompanyFirstMaterial is {} supplier && id!=supplier.Absence.PositionId &&
        CompanyFirstMaterialSourceCurrent(burst,supplier) && burst.FinancialRootBasis is {} basis &&
        burst.FinancialReservations is {Count:0} && burst.LastFinancialReservation is {Count:0} &&
        burst.CompanyRows is {Count:1} ids && ids.Contains(supplier.Absence.PositionId) &&
        burst.Accepted is [var first] && ReferenceEquals(first.Command,supplier.Prepared) &&
        first.Id==supplier.Absence.PositionId && first.Field=="supplier" && first.PricePreview is not null &&
        (!first.Completion.IsCompleted && first.ConfirmedReceipt is null || OwnCompanyFirstMaterialReceipt(burst,first,recorded:!burst.Running)) &&
        basis.FinancialRoots?.CanReserve(basis.Original,id,field)==true && FinancialRootReadLeaseCurrent(burst);
    private static bool HasFinancialRootNotes(ScopedCellBurst burst)=>burst.FinancialTextReservations is {Count:>0};
    private static bool SameRootFinancialIdentityPair(ScopedCellBurst burst)=>
        burst.FinancialTextReservations?.Any(p=>p.Value.Command.Adapter is SqlEstimateIdentityCommand &&
            (burst.LastFinancialReservation?.ContainsKey(p.Key.Id)==true || burst.FinancialTextReservations.Keys.Any(k=>k.Id==p.Key.Id && k!=p.Key)))==true;

    // Only the one literal Summary Work slot may lend the SAME ordinary
    // physical label editor while its background writer is not yet confirmed.
    // The usual same-row paths still require the actual acknowledged owner.
    private FinancialReservation? PendingSummaryWorkLabelTicket(ScopedCellBurst burst,ScopedFinancialBasis basis,
        SqlEstimateIdentityOriginal source,long id,string field)
    {
        if(_visibleEstimateMode!="summary" || _summaryMode!="kp" || !ScopedSummaryUnfiltered ||
            _financialRootPassive is not null || !ReferenceEquals(burst,_scopedCellBurst) ||
            !ReferenceEquals(burst.FinancialRootBasis,basis) || !burst.Running || burst.Arrival is not null ||
            burst.GroupLane is not null || burst.CompanyFirstMaterial is not null ||
            burst.CompanyRows is not {Count:1} ids || !ids.Contains(id) ||
            burst.FinancialReservations is not [var work] || FinancialRootSlotCount(burst)!=1 ||
            burst.FinancialTextReservations is not {Count:0} || burst.LastFinancialReservation is not {Count:1} latest ||
            !ReferenceEquals(latest.GetValueOrDefault(id),work) || !ScopedCellBurstCurrent(burst,"summary") ||
            basis.FinancialRoots is not {} series ||
            !series.CanReservePendingWorkBeforeLabel(basis.Original,source,id,field,work,_scopedSession))return null;
        if(burst.Accepted.Count==0)return burst.Pending.Contains((id,work.Field))?work:null;
        return burst.Accepted is [var first] && first.Id==id && first.Field==work.Field &&
            first.Command.Adapter is SqlFinancialGraphCommand number &&
            series.OwnsCommand(number,basis.Original,id,work.Field,work) &&
            ScopedQueueIntentCurrent(first.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            (!first.Completion.IsCompleted || OwnFinancialRootReceipt(burst,first,recorded:false,out _))?work:null;
    }

    // Reverse same-root pair: only a real, already prepared label on an
    // ordinary unfiltered Summary root lends the literal Work editor. Its
    // generated catalog is still unknown; native B preparation waits for A.
    private SqlWritePreparedCommand? PendingSummaryLabelWorkTicket(ScopedCellBurst burst,ScopedFinancialBasis basis,long id,string? field)
    {
        if(field is not ("work_cost" or "work_sell") || _visibleEstimateMode!="summary" || _summaryMode!="kp" ||
            _summarySort!="kp" || !ScopedSummaryUnfiltered || _financialRootPassive is not null ||
            !ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(burst.FinancialRootBasis,basis) || !burst.Running ||
            burst.Arrival is not null || burst.GroupLane is not null || burst.CompanyFirstMaterial is not null ||
            burst.CompanyRows is not {Count:1} ids || !ids.Contains(id) ||
            burst.FinancialReservations is not {Count:0} || FinancialRootSlotCount(burst)!=1 ||
            burst.LastFinancialReservation is not {Count:0} || burst.FinancialTextReservations is not {Count:1} labels ||
            !ScopedCellBurstCurrent(burst,"summary") || _scopedEstimateIdentity is not {} source ||
            basis.FinancialRoots is not {} series)return null;
        var slot=labels.Single();
        if(slot.Key.Id!=id || slot.Key.Field is not ("name" or "unit") || slot.Value.Original is not null ||
            slot.Value.Command is not {} label || label.Intent.Changes is not [var labelChange] || labelChange.Target.Field!=slot.Key.Field ||
            !ScopedQueueIntentCurrent(label,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            !series.CanReservePendingLabelBeforeWork(basis.Original,source,id,field,label,_scopedSession))return null;
        if(burst.Accepted.Count==0)return burst.Pending.Contains(slot.Key)?label:null;
        return burst.Accepted is [var first] && first.Id==id && first.Field==slot.Key.Field &&
            ReferenceEquals(first.Command,label) &&
            (!first.Completion.IsCompleted || OwnFinancialRootReceipt(burst,first,recorded:false,out _))?label:null;
    }

    // One already confirmed input (not a pending reservation) may release
    // its own readback lease to the exact opposite typed field on that row.
    private ScopedCellInput? ConfirmedCompanyRootFirst(ScopedCellBurst? burst,long id)
    {
        if(burst is null || _financialRootPassive is not null || burst.FinancialRootBasis is null ||
            FinancialRootSlotCount(burst)!=1 || burst.Accepted is not [var first] || first.Id!=id ||
            burst.Next!=1 || burst.Pending.Count!=0 || !burst.Preparation.IsCompletedSuccessfully ||
            first.Command.Adapter is not (SqlEstimateIdentityCommand or SqlFinancialGraphCommand or SqlSchema32NoteCommand) ||
            !OwnFinancialRootReceipt(burst,first,recorded:true,out _))return null;
        return first;
    }

    private SqlEstimateIdentityOriginal.Row? CompanyLabelBefore(ScopedCellBurst? burst,ScopedFinancialBasis basis,
        SqlEstimateIdentityOriginal source,long id)
    {
        if(burst is null || !ReferenceEquals(burst.FinancialRootBasis,basis) || burst.Accepted.FirstOrDefault() is not {} first ||
            first.Id!=id || first.Command.Adapter is not SqlFinancialGraphCommand number ||
            !OwnFinancialRootReceipt(burst,first,recorded:true,out var own))return null;
        return basis.FinancialRoots?.ConfirmedIdentityAfterNumber(basis.Original,source,id,number,own!,_scopedSession);
    }

    private bool CompanyLabelCurrent(ScopedCellBurst? burst,ScopedFinancialBasis basis,SqlEstimateIdentityOriginal source,
        long id,string field,SqlEstimateIdentityCommand label) =>
        basis.FinancialRoots?.MatchesIdentityCommandRole(basis.Original,id,label)==true &&
        label.MatchesCompanyFinancialRootText(source,id,field,CompanyLabelBefore(burst,basis,source,id));

    private bool CanReserveCompanyLabel(ScopedCellBurst burst,ScopedFinancialBasis basis,SqlEstimateIdentityOriginal source,
        long id,string field,SqlWritePreparedCommand next)
    {
        if(burst.CompanyFirstMaterial is not null)return false;
        if(burst.CompanyRows?.Contains(id)==true)
        {
            if(PendingSummaryWorkLabelTicket(burst,basis,source,id,field) is {} work)
                return basis.FinancialRoots!.CanReservePendingWorkBeforeLabel(basis.Original,source,id,field,work,_scopedSession,next);
            return ConfirmedCompanyRootFirst(burst,id) is {} first && next.Adapter is SqlEstimateIdentityCommand label &&
                basis.FinancialRoots?.MatchesIdentityCommandRole(basis.Original,id,label)==true &&
                (first.Command.Adapter is SqlFinancialGraphCommand ? CompanyLabelBefore(burst,basis,source,id) is {} before &&
                    label.MatchesCompanyFinancialRootText(source,id,field,before):first.Command.Adapter is SqlSchema32NoteCommand &&
                    OwnFinancialRootReceipt(burst,first,recorded:true,out var receipt) && OwnFinancialRootText(burst,first,receipt!) &&
                    label.MatchesCompanyFinancialRootText(source,id,field)) &&
                SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,first.Command,next,id,field,labelFirst:false,
                    number:first.Command.Adapter is SqlFinancialGraphCommand);
        }
        return basis.FinancialRoots!.CanReserveIndependentIdentity(basis.Original,source,id,field,burst.FinancialReservations!,next) &&
            burst.Accepted.All(a=>a.Id!=id && IndependentFinancialRootScopes(basis,a.Command,next)) &&
            burst.FinancialTextReservations!.Values.All(a=>IndependentFinancialRootScopes(basis,a.Command,next));
    }

    private static IReadOnlyDictionary<long,SqlNoteWriteBaseline> FinancialNoteOriginals(ScopedCellBurst burst)=>
        burst.FinancialTextReservations?.Where(p=>p.Value.Original is not null).ToDictionary(p=>p.Key.Id,p=>p.Value.Original!)??new();

    // The pair is isolated and both note/label remain individual typed
    // reservations. Only the exact recorded label can rebase the note.
    private ScopedCellInput? CompanyNoteLabelPrefix(ScopedCellBurst? burst,long id)=>
        burst is not null && burst.Accepted.FirstOrDefault() is {} first && first.Id==id &&
        first.Command.Adapter is SqlEstimateIdentityCommand && OwnFinancialRootReceipt(burst,first,recorded:true,out _) ? first:null;

    private SqlNoteWriteBaseline? CompanyNoteBefore(ScopedCellBurst? burst,ScopedFinancialBasis basis,SqlNoteWriteBaseline prior)
    {
        if(CompanyNoteLabelPrefix(burst,prior.PositionId) is not {} first)return prior;
        return _scopedEstimateIdentity is {} source && ReferenceEquals(burst!.FinancialRootBasis,basis)?
            basis.FinancialRoots?.NoteAfterLabel(basis.Original,source,prior,(SqlEstimateIdentityCommand)first.Command.Adapter,
                first.ConfirmedReceipt!,_scopedSession):null;
    }

    private bool CanReserveCompanyNote(ScopedCellBurst burst,ScopedFinancialBasis basis,SqlNoteWriteBaseline prior,SqlWritePreparedCommand next)
    {
        if(burst.CompanyFirstMaterial is not null)return false;
        long id=prior.PositionId;var series=basis.FinancialRoots!;
        if(next.Adapter is not SqlSchema32NoteCommand note)return false;
        if(burst.CompanyRows?.Contains(id)==true)
            return ConfirmedCompanyRootFirst(burst,id) is {} first && first.Command.Adapter is SqlEstimateIdentityCommand label &&
                _scopedEstimateIdentity is {} source && series.NoteTargetAfterLabel(basis.Original,source,note,prior,label,
                    first.ConfirmedReceipt!,_scopedSession)==id &&
                SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(source,first.Command,next,id,first.Field,labelFirst:true,number:false);
        return series.NoteTarget(basis.Original,note,new Dictionary<long,SqlNoteWriteBaseline>{{id,prior}})==id &&
            series.CanReserveIndependentNote(basis.Original,prior,burst.FinancialReservations!,next.DomainScope) &&
            burst.Accepted.All(a=>a.Id!=id && IndependentFinancialRootScopes(basis,a.Command,next)) &&
            burst.FinancialTextReservations!.Values.All(a=>IndependentFinancialRootScopes(basis,a.Command,next));
    }

    private bool FinancialRootNoteAvailable(long id,string mode,ScopedFinancialBasis basis,SqlNoteWriteBaseline note) =>
        FinancialRootNoteNativeAvailable(id,mode,basis,note) &&
        CompanyRowAvailable(id,mode,addressed:false,financialRoot:basis,financialField:note.Field);

    private bool FinancialRootNoteNativeAvailable(long id,string mode,ScopedFinancialBasis basis,SqlNoteWriteBaseline note) =>
        _visibleEstimateMode==mode && FinancialRootBasisCurrent(basis,mode) && _financialRootPassive is null &&
        _scopedCellBurst?.CompanyFirstMaterial is null &&
        _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
        (mode=="estimate" && (note.Field=="note" || note.IsIndependentCompanyRootColor) ||
            mode=="materials" && note.Field=="cost_note" &&
            _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true) &&
        (_scopedCellBurst is not {} held || (mode=="estimate"?held.CostTabOwner is null:held.CostTabOwner?.Invoke()==true) &&
            ReferenceEquals(held.FinancialRootBasis,basis) &&
            held.FinancialReservations is {} reservations && held.LastFinancialReservation?.Count==reservations.Count &&
            (held.CompanyRows?.Contains(id)==true ? ConfirmedCompanyRootFirst(held,id)?.Command.Adapter is SqlEstimateIdentityCommand &&
                CompanyNoteBefore(held,basis,note) is not null : basis.FinancialRoots!.CanReserveIndependentNote(basis.Original,note,reservations))) &&
        basis.FinancialRoots!.MatchesNoteNative(basis.Original,id,note) && SameFinancialRootNativeParent(basis,id) &&
        _scopedEstimateIdentity is {} identity && identity.Rows.TryGetValue(id,out var native) &&
        native is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} && !identity.HasChildren(id) &&
        !SqlEstimateIdentityOriginal.Summary(native) && native.Catalog.Equals(note.CatalogId) &&
        native.Name.Equals(note.Name) && native.Unit.Equals(note.Unit);

    private bool FinancialRootNoteEditorReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlNoteWriteBaseline? note)
    {
        basis=_scopedEstimateFinancial;note=null;
        return basis is not null &&
            !row.IsSystem && !row.IsGroup && !row.IsVirtual && !row.IsSub && !row.IsAreaSummary && !row.OutOfKp &&
            RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) && ReferenceEquals(displayed,row) && EstimateTablePanel.IsVisible &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true && _scopedCells?.Notes.TryGetValue(row.Id,out note)==true &&
            note.Field=="note" && FinancialRootNoteAvailable(row.Id,"estimate",basis,note) && row.Source.Note==(note.OriginalNote.Value as string??"") &&
            EstimateEditorPolicy.CellAllowed("note",row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,false,
                _estimate!.SmrMode=="pos",_estimate.BasisAllowed,_serverConflict,0);
    }

    private bool FinancialRootIdentityAvailable(long id,string mode,ScopedFinancialBasis basis,SqlEstimateIdentityOriginal source,string field) =>
        FinancialRootIdentityNativeAvailable(id,mode,basis,source,field) &&
        CompanyRowAvailable(id,mode,addressed:false,financialRoot:basis,financialField:field);

    // Shared typed source/scope proof for ordinary editor admission and an
    // active owned read. Do not recurse through queue availability here.
    private bool FinancialRootIdentityNativeAvailable(long id,string mode,ScopedFinancialBasis basis,SqlEstimateIdentityOriginal source,string field) =>
        _visibleEstimateMode==mode && FinancialRootBasisCurrent(basis,mode) && _financialRootPassive is null &&
        _scopedCellBurst?.CompanyFirstMaterial is null &&
        ReferenceEquals(source,_scopedEstimateIdentity) && _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
        (mode=="estimate" || mode=="materials" && _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true ||
            mode=="summary" && _summaryFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true) &&
        (_scopedCellBurst is not {} held || (mode=="estimate"?held.CostTabOwner is null:held.CostTabOwner?.Invoke()==true) &&
            ReferenceEquals(held.FinancialRootBasis,basis) &&
            held.FinancialReservations is {} reservations && held.LastFinancialReservation?.Count==reservations.Count &&
            (held.CompanyRows?.Contains(id)==true ?
                PendingSummaryWorkLabelTicket(held,basis,source,id,field) is not null ||
                ConfirmedCompanyRootFirst(held,id) is {} first && (first.Command.Adapter is SqlFinancialGraphCommand &&
                CompanyLabelBefore(held,basis,source,id) is not null || first.Command.Adapter is SqlSchema32NoteCommand &&
                OwnFinancialRootReceipt(held,first,recorded:true,out var own) && OwnFinancialRootText(held,first,own!)):
                basis.FinancialRoots!.CanReserveIndependentIdentity(basis.Original,source,id,field,reservations))) &&
        basis.FinancialRoots!.MatchesIdentityOriginal(basis.Original,source,id,field) &&
        SameFinancialRootNativeParent(basis,id,exactAbsentProcurement:basis.FinancialRoots.Operands[id].ProcurementId is null);

    private bool FinancialRootIdentityEditorReady(EditableEstimateRow row,string field,out ScopedFinancialBasis? basis,out SqlEstimateIdentityOriginal? source)
    {
        basis=_scopedEstimateFinancial;source=_scopedEstimateIdentity;
        return basis is not null && source is not null && !row.IsSystem && !row.IsGroup && !row.IsVirtual && !row.IsSub &&
            !row.IsAreaSummary && !row.OutOfKp && FinancialRootNumericView(row) && EstimateTablePanel.IsVisible &&
            RowViewIndex.ByPositionId.TryGetValue(row.Id,out var displayed) && ReferenceEquals(displayed,row) &&
            source.Rows.TryGetValue(row.Id,out var native) && native.System==row.Source.SystemId &&
            row.Source.Name==(native.Name.Value as string??"") && row.Source.Unit==(native.Unit.Value as string??"") &&
            FinancialRootIdentityAvailable(row.Id,"estimate",basis,source,field) &&
            EstimateEditorPolicy.CellAllowed(field,row.IsVirtual,row.IsSystem,row.IsSub,row.IsGroup,row.IsAreaSummary,false,
                _estimate!.SmrMode=="pos",_estimate.BasisAllowed,_serverConflict,0);
    }

    private static string? EstimateLabelResultGroupKey(SqlEstimateIdentityOriginal source,long id,SqlWriteIntent intent)
    {
        if(intent.Changes is not [var delta] || delta.Target.Entity!=SqlWriteEntity.Position || delta.Target.Id!=id ||
            delta.Target.Field is not ("name" or "unit") || delta.Desired.Value is not (null or string) ||
            !source.Rows.TryGetValue(id,out var native) || native.Name.Value is not (null or string) ||
            native.Unit.Value is not (null or string) ||
            !delta.Expected.Equals(delta.Target.Field=="name"?native.Name:native.Unit))return null;
        return EstimateGroups.Key((delta.Target.Field=="name"?delta.Desired:native.Name).Value as string,
            (delta.Target.Field=="unit"?delta.Desired:native.Unit).Value as string);
    }

    // A Same singleton label can use the existing typed physical FIFO.
    // Do not admit a merge using either stale group membership or the name
    // another accepted slot will introduce before this one's SQL execution.
    private bool EstimateSingletonLabelDestinationCurrent(EditableEstimateRow row,SqlEstimateIdentityOriginal source,
        SqlEstimateIdentityCommand text)
    {
        if(PhysicalRootMoneyView || !FinancialRootNumericView(row) || !ReferenceEquals(source,_scopedEstimateIdentity) ||
            source.Group(EstimateGroups.Key(row.Source.Name,row.Source.Unit)) is not [var only] || only!=row.Id ||
            EstimateLabelResultGroupKey(source,row.Id,text.Intent) is not {} key || source.Group(key).Any(id=>id!=row.Id))return false;
        if(_scopedCellBurst?.FinancialTextReservations is {} prior)
            foreach(var (target,reservation) in prior)
                if(reservation.Command.Adapter is SqlEstimateIdentityCommand label &&
                    (target.Id==row.Id || !ReferenceEquals(reservation.Command.Intent,label.Intent) ||
                        EstimateLabelResultGroupKey(source,target.Id,label.Intent) is not {} previous || previous==key))return false;
        return true;
    }

    // Apply the normalized Summary grouping proof to the actual same-view
    // physical label intent, including pending typed label destinations.
    // The existing writer independently validates raw keys/receipts/scopes.
    private bool SummarySingletonLabelDestinationCurrent(SummaryRow row,SqlEstimateIdentityOriginal source,
        long id,string field,SqlEstimateIdentityCommand text)
    {
        if(_summaryMode!="same" || _summarySort!="kp" || !SameCostSingletonLabelPrefix(id) ||
            !ReferenceEquals(source,_scopedEstimateIdentity) || row.PositionId!=id ||
            SummarySingletonSource(source,row,field) is null || _costSummaryData is not {} data)return false;
        var prior=_scopedCellBurst?.FinancialTextReservations?.Values.Select(p=>(SqlEstimateIdentityCommand)p.Command.Adapter) ??
            Enumerable.Empty<SqlEstimateIdentityCommand>();
        return SqlEstimateIdentityCommand.KeepsSummarySameSingletonDestination(source,data,id,field,text,prior);
    }
    private bool MaterialsSingletonLabelDestinationCurrent(MaterialsRow row,SqlEstimateIdentityOriginal source,
        long id,string field,SqlEstimateIdentityCommand text)
    {
        if(!SameCostSingletonLabelPrefix(id) || !ReferenceEquals(source,_scopedEstimateIdentity) ||
            row.PositionId!=id || _scopedMaterialsCursor is not {} cursor ||
            !MaterialsSameSingletonLabelSource(source,row,field,cursor) ||
            _materialsData is not {} data || row.Source is not {} native)return false;
        var prior=_scopedCellBurst?.FinancialTextReservations?.Values.Select(p=>(SqlEstimateIdentityCommand)p.Command.Adapter) ??
            Enumerable.Empty<SqlEstimateIdentityCommand>();
        return SqlEstimateIdentityCommand.KeepsMaterialsSameSingletonDestination(source,data,native,field,text,prior);
    }

    // All three editors use the same actual typed identity command and
    // reserve it in CompanyRows/Preparation. An unsupported kind/area edit
    // retains its established idle route; a running mixed lane never borrows it.
    private bool? TryQueueFinancialRootIdentityText(object row,long id,string name,string field,string input,
        ScopedFinancialBasis basis,SqlEstimateIdentityOriginal source,Func<bool>? owner=null,
        Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? paint=null,Func<bool>? editorCurrent=null)
    {
        var grid=row switch{EditableEstimateRow=>EstimateGrid,MaterialsRow=>MaterialsGrid,SummaryRow=>SummaryGrid,_=>null};
        IDisposable? Phase(string name)=>grid is null?null:GridEditInteraction.MeasureInputPhase(grid,name);
        using var total=Phase("financial_identity_submit_total");
        using(Phase("financial_identity_owner_current"))
            if(editorCurrent?.Invoke()==false || owner?.Invoke()==false)return false;
        try
        {
            ScopedCellInput? first;
            using(Phase("financial_identity_first_lookup"))first=ConfirmedCompanyRootFirst(_scopedCellBurst,id);
            SqlEstimateIdentityCommand text;
            using(Phase("financial_identity_create_typed"))
                text=first?.Command.Adapter is SqlFinancialGraphCommand?
                    SqlEstimateIdentityCommand.CreateAfterConfirmedCompanyNumber(source,basis.Original,basis.FinancialRoots!,id,field,input,
                        Guid.NewGuid(),_scopedSession,first.Command,first.Completion.Result.ScopedResult!):
                    SqlEstimateIdentityCommand.CreateFinancialRootText(source,basis.Original,basis.FinancialRoots!,id,field,input,Guid.NewGuid(),_scopedSession);
            if(text.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)))return true;
            if(row is EditableEstimateRow kp && !PhysicalRootMoneyView)
            {
                if(!EstimateSingletonLabelDestinationCurrent(kp,source,text))return _scopedCellBurst is null?null:false;
                var capturedEditor=editorCurrent;
                editorCurrent=()=>capturedEditor?.Invoke()!=false && EstimateSingletonLabelDestinationCurrent(kp,source,text);
            }
            if(row is MaterialsRow sameMaterial && _materialsMode=="same")
            {
                if(!MaterialsSingletonLabelDestinationCurrent(sameMaterial,source,id,field,text))return _scopedCellBurst is null?null:false;
                var capturedEditor=editorCurrent;
                editorCurrent=()=>capturedEditor?.Invoke()!=false && MaterialsSingletonLabelDestinationCurrent(sameMaterial,source,id,field,text);
            }
            if(row is SummaryRow same && _summaryMode=="same")
            {
                if(!SummarySingletonLabelDestinationCurrent(same,source,id,field,text))return _scopedCellBurst is null?null:false;
                var capturedEditor=editorCurrent;
                editorCurrent=()=>capturedEditor?.Invoke()!=false && SummarySingletonLabelDestinationCurrent(same,source,id,field,text);
            }
            using(Phase("financial_identity_label_current"))
                if(!CompanyLabelCurrent(_scopedCellBurst,basis,source,id,field,text))return _scopedCellBurst is null?null:false;
            SqlWritePreparedCommand prepared;
            using(Phase("financial_identity_prepare"))prepared=SqlWriteExecutor.Prepare(text.Intent,text);
            using(Phase("financial_identity_enqueue"))
                return QueueCompanyRow(row,id,name,input,basis,null,owner,paint is null?null:()=>paint(prepared),
                    financialField:field,financialEditorCurrent:editorCurrent,financialText:prepared);
        }
        catch(Exception ex){SetStatus(ex.Message,true);return false;}
    }

    private bool OwnFinancialRootText(ScopedCellBurst burst,ScopedCellInput a,SqlWriteReceipt own)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !ReferenceEquals(burst.FinancialTextReservations?.GetValueOrDefault((a.Id,a.Field)).Command,a.Command))return false;
        if(a.Command.Adapter is SqlEstimateIdentityCommand text)
            return a.Field is ("name" or "unit") && _scopedEstimateIdentity is {} source &&
                text.CompanyFinancialRootTextAfter(source,own,_scopedSession,CompanyLabelBefore(burst,basis,source,a.Id))?.Id==a.Id &&
                series.MatchesIdentityOriginal(basis.Original,source,a.Id,a.Field) && series.MatchesIdentityCommandRole(basis.Original,a.Id,text);
        if(burst.LastFinancialReservation?.ContainsKey(a.Id)==true || a.Command.Adapter is not SqlSchema32NoteCommand note ||
            a.Field is not ("note" or "cost_note" or "cost_color"))return false;
        if(CompanyNoteLabelPrefix(burst,a.Id) is {} first)
            return _scopedEstimateIdentity is {} identity && FinancialNoteOriginals(burst).GetValueOrDefault(a.Id) is {} prior &&
                series.OwnNoteAfterLabel(basis.Original,identity,note,own,prior,(SqlEstimateIdentityCommand)first.Command.Adapter,
                    first.ConfirmedReceipt!,_scopedSession)?.Target.Id==a.Id;
        return series.OwnNote(basis.Original,note,own,_scopedSession,FinancialNoteOriginals(burst))?.Target.Id==a.Id;
    }

    private static bool IndependentFinancialRootScopes(ScopedFinancialBasis basis,SqlWritePreparedCommand a,SqlWritePreparedCommand b) =>
        a.Adapter is SqlEstimateIdentityCommand || b.Adapter is SqlEstimateIdentityCommand?
            SqlEstimateIdentityCommand.IndependentTextScopes(basis.Original.Identity,a.DomainScope,b.DomainScope):
            !a.DomainScope.ConflictsWith(b.DomainScope);

    // One immutable, display-only calculation for the first ordinary KP
    // reservation. Both KP and a warm cost sibling may await this same result;
    // neither may publish it on a different owner or request generation.
    private sealed record FinancialRootParentProof(EstimateDocument Document,ScopedFinancialBasis Basis,
        SqlWriteFeedCursor Cursor,string Nonce,Guid Session,FinancialReservation Ticket,
        Task<EstimateDeletePreview.RootSaleProjection?> Projection);

    private void StartFinancialRootParentProjection(ScopedCellBurst burst,FinancialReservation ticket)
    {
        if(burst.FinancialParentProof is not null || !ReferenceEquals(burst,_scopedCellBurst) ||
            burst.FinancialReservations is not [var first] || !ReferenceEquals(first,ticket) ||
            ticket.Previous is not null || ticket.Position is <=0 or >int.MaxValue || ticket.Field is not ("qty" or "price" or "work_price") ||
            burst.Document.MoneyFromStages || !RootSaleOwner(burst.Document) ||
            burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !series.OwnsReservation(basis.Original,ticket,null)) return;
        var document=burst.Document;
        var edit=new EstimateEditPreview.Edit((int)ticket.Position,ticket.Field,ticket.Input){FinancialReservation=ticket};
        StartupTrace.Mark("financial_root_shared_parent_projection_start");
        // Request cancellation belongs to each display consumer. This single
        // bounded immutable fold performs no SQL and is never a write receipt.
        var projection=Task.Run(()=>
        {
            using var timing=StartupTrace.Measure("financial_root_shared_parent_projection");
            try
            {
                return EstimateDeletePreview.RootSaleProjection.Capture(document,CancellationToken.None)?.Append(edit);
            }
            catch(Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                return null;
            }
        });
        burst.FinancialParentProof=new(document,basis,burst.Cursor,burst.Nonce,_scopedSession,ticket,projection);
    }

    private Task<EstimateDeletePreview.RootSaleProjection?>? TryFinancialRootParentProjection(ScopedCellBurst burst,
        FinancialReservation ticket)
    {
        if(burst.FinancialParentProof is not {} proof || !ReferenceEquals(proof.Ticket,ticket) ||
            !ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(proof.Document,burst.Document) ||
            !ReferenceEquals(proof.Document,_estimate) || !ReferenceEquals(proof.Basis,burst.FinancialRootBasis) ||
            !ReferenceEquals(proof.Cursor,burst.Cursor) || !ReferenceEquals(proof.Cursor,_scopedCursor) ||
            proof.Session!=_scopedSession || proof.Nonce!=_scopedReadNonce || proof.Nonce!=burst.Nonce ||
            burst.FinancialReservations is not {Count:>0} reservations || !ReferenceEquals(reservations[0],ticket) ||
            !FinancialRootBasisCurrent(proof.Basis,"estimate") || _serverConflict || _saveError is not null ||
            _scopedUnresolved is not null)return null;
        return proof.Projection;
    }

    // A hidden KP must not fall through to a second full display fold while
    // its warm sibling is consuming the exact same first native image.
    private bool DeferHiddenFinancialRootProjection(FinancialReservation ticket)
    {
        if(_financialRootPassive is not {} passive || !passive.Current || _visibleEstimateMode!=passive.Target.Mode ||
            EstimateTablePanel.IsVisible || !CrossFinancialReservationPrefix(passive.Burst,ticket,passive.Target.Mode) ||
            passive.Burst.FinancialReservations is not {} reservations || reservations.Count>1 && !passive.Active ||
            TryFinancialRootParentProjection(passive.Burst,ticket) is null)return false;
        passive.Burst.FinancialParentDeferred=true;
        return true;
    }

    private void ResumeHiddenFinancialRootProjection()
    {
        if(_financialRootPassive is not {Burst:{FinancialParentDeferred:true} burst} ||
            _visibleEstimateMode!="estimate")return;
        burst.FinancialParentDeferred=false;
        if(_cellMoneyPreviewActive && !_cellMoneyUnknown)RequestCellMoneyPreview();
    }

    private sealed record PassiveFinancialOffer(PassiveFinancialTarget Target,ScopedFinancialBasis Parent,
        FinancialReservation Ticket);

    // A covered destination intentionally has no native target basis or mounted
    // data claim. Only the authoritative read after the FIFO may open it.
    private sealed record PassiveFinancialTarget(string Mode,ScopedFinancialBasis? Basis,Border Panel,
        DataGrid? Grid,object? Rows,object? Data);
    private sealed record PassiveCompanyColor(SqlWritePreparedCommand Command,SqlNoteWriteBaseline Original,
        EditableEstimateRow Row,EstimateRow Source,FinancialReservation[] Numbers);
    private sealed record CrossFinancialRootPaint(Func<bool> Current,Action<PendingCellOutcome> Complete,Func<bool> Owner);
    // Only a successful authoritative SetDocument cost publication may
    // attach this witness. Equal version alone is not evidence of publication.
    private sealed record PassiveFinancialTerminalCost(SqlWriteFeedCursor Cursor,ScopedFinancialBasis Basis,
        DataGrid Grid,object Rows,object Data);
    private sealed record PassiveFinancialRoot(ScopedCellBurst Burst,PassiveFinancialTarget Target,
        Guid Session,AcceptedCostVisits Visits,Func<bool> Owner)
    {
        internal bool Current=>Visits.Current && Owner();
        internal bool Loading;
        internal PassiveFinancialTerminalCost? TerminalCost;
        internal bool PaintAttempted;
        internal CrossFinancialRootPaint? Paint;
        internal bool Active;
        internal PassiveCompanyColor? ColorNavigation;
        // An observed move retires editor/paint admission, NOT the already
        // accepted native reservations. Source grid/basis remains pinned.
        internal bool Sealed;
        internal CrossFinancialParentImage? ReturningParent,ReturnedParent;
        // A successful parent publication may authorize new KP reservations.
        // Keep its exact prefix boundary even after the visible paint retires.
        internal CrossFinancialParentImage? ReturnedWriterParent;
        internal List<Action> ReturnedRows {get;}=new();
        internal FinancialReservation? Prefix;
        internal Func<bool>? TargetWriterOwner;
    }
    private PassiveFinancialRoot? _financialRootPassive;

    private bool FinancialRootWriterBasisCurrent(ScopedCellBurst burst,bool readback=false) =>
        burst.FinancialRootBasis is {} basis &&
        (readback && CompanySummaryDisplayFor(_visibleEstimateMode) is {} display && ReferenceEquals(display.Burst,burst)
            ? FinancialRootBasisCurrent(basis,display.Mode) : _financialRootPassive is {} passive && ReferenceEquals(passive.Burst,burst)
            ? passive.Current && FinancialRootBasisCurrent(basis,"estimate")
            : FinancialRootBasisCurrent(basis,_visibleEstimateMode));

    // The color is a separate native physical slot, not a financial operand.
    // Permit a covered move only for its actual prepared command and the
    // distinct frozen numeric reservations. No generic text/linked/group grant.
    private PassiveCompanyColor? CapturePassiveCompanyColor(ScopedCellBurst burst)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            basis.Original.Identity.CompanyId is not >0 || burst.FinancialTextReservations is not {Count:1} text ||
            burst.FinancialReservations is not {} numbers || burst.LastFinancialReservation is not {} latest ||
            burst.CompanyRows is not {} members || _scopedCells is not {} cells)return null;
        var slot=text.Single();var id=slot.Key.Id;
        if(slot.Key.Field!="cost_color" || slot.Value.Original is not {IsIndependentCompanyRootColor:true} original ||
            slot.Value.Command is not {Adapter:SqlSchema32NoteCommand {IsDirectEstimateColor:true} color} prepared ||
            !ReferenceEquals(color.Intent,prepared.Intent) || !ReferenceEquals(cells.AdditionalText.GetValueOrDefault((id,"cost_color")),original) ||
            id is <=0 or >int.MaxValue || RowViewIndex.MountedPosition((int)id) is not {} row ||
            row.IsGroup || row.IsVirtual || row.IsSub || row.IsSystem || row.IsAreaSummary || row.OutOfKp ||
            row.Source.ParentPositionId is not null ||
            RowColorPalette.Normalize(original.OriginalNote.Value as string)!=RowColorPalette.Normalize(row.Source.CostColor) ||
            !ScopedQueueIntentCurrent(prepared,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            series.NoteTarget(basis.Original,color,new Dictionary<long,SqlNoteWriteBaseline>{{id,original}})!=id ||
            !series.CanReserveIndependentNote(basis.Original,original,numbers,prepared.DomainScope) ||
            numbers.Any(n=>n.Field is not ("qty" or "price") || !ReferenceEquals(n,latest.GetValueOrDefault(n.Position))) ||
            latest.Count!=numbers.Count || !members.SetEquals(numbers.Select(n=>n.Position).Append(id)) ||
            burst.Accepted.Count>numbers.Count+1)return null;
        for(int i=0;i<burst.Accepted.Count;i++)
        {
            var accepted=burst.Accepted[i];
            if(!PendingOrConfirmedPrice(accepted) || (i==0 ?
                accepted.Id!=id || accepted.Field!="cost_color" || !ReferenceEquals(accepted.Command,prepared) :
                accepted.Command.Adapter is not SqlFinancialGraphCommand number ||
                accepted.Id!=numbers[i-1].Position || accepted.Field!=numbers[i-1].Field ||
                !series.OwnsCommand(number,basis.Original,accepted.Id,accepted.Field,numbers[i-1])))return null;
            if(accepted.Completion.IsCompleted && (!OwnFinancialRootReceipt(burst,accepted,recorded:false,out var receipt) ||
                (i==0 ? !OwnFinancialRootText(burst,accepted,receipt!) :
                    !series.OwnsReceipt((SqlFinancialGraphCommand)accepted.Command.Adapter,receipt!,_scopedSession))))return null;
        }
        return new(prepared,original,row,row.Source,numbers.ToArray());
    }

    private bool PassiveCompanyColorCurrent(ScopedCellBurst burst,PassiveCompanyColor? captured=null) =>
        CapturePassiveCompanyColor(burst) is {} live && (captured is null ||
            ReferenceEquals(captured.Command,live.Command) && ReferenceEquals(captured.Original,live.Original) &&
            ReferenceEquals(captured.Row,live.Row) && ReferenceEquals(captured.Source,live.Source) &&
            captured.Numbers.SequenceEqual(live.Numbers,ReferenceEqualityComparer.Instance));

    // Only the ordinary parent KP owns this first narrow passive handoff.
    // No held-read lease may have been consumed for another editor already.
    private bool PassiveFinancialWriterCurrent(ScopedCellBurst burst) =>
        _isKp && burst is {FinancialRootBasis:{ } parent,CostTabOwner:null,AddressedPurchaseLane:false,
            LinkedPriceSeries:null,Arrival:null,PurchasePair:null,
            FinancialReservations:{ } slots,CompanyRows:{Count:>0}} &&
        (HasFinancialRootNotes(burst)?PassiveCompanyColorCurrent(burst,_financialRootPassive?.ColorNavigation):slots.Count>0) &&
        (burst.SupersededOwnRead is null || _financialRootPassive is {Active:true} cross &&
            ReferenceEquals(cross.Burst,burst) && InputVisitCurrent(burst.SupersededOwnRead)) &&
        FinancialRootBasisCurrent(parent,"estimate") && burst.FinancialRootOriginRows is not null &&
        ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource) &&
        burst.FinancialRootOriginVisit.HasValue && _scopedQueue is {Blocked:false} &&
        !_estimateProjectionPublishing && !_estimateReadbackPublicationPending && !_reloadAfterAttach &&
        _ownedDocumentActionAfterRead is null && _scopedConfirmedReadback is null && _scopedStageReadbacks.Count==0 &&
        !_stageReadbackRequired && _costTabSavingMode is null && !_summarySupplierReadPending &&
        (burst.Running || _saveAwaitingReadback) && _scopedWritePending==burst.Running &&
        ScopedCellBurstCurrent(burst,readingOwn:true,reserved:true);

    private PassiveFinancialTarget? CapturePassiveFinancialTarget(ScopedCellBurst burst,string mode,bool verifyOperands=true,
        bool verifyIdle=true)
    {
        if(burst.FinancialRootBasis is not {} parent || parent.FinancialRoots is not {} parentSeries ||
            burst.CompanyRows is not {} ids || mode is not ("materials" or "summary") ||
            burst.FinancialReservations?.Any(r=>r.Field=="work_price" || r.PriceFormulaKey)==true)return null;
        var basis=mode=="materials" ? _scopedMaterialsFinancial : _scopedSummaryFinancial;
        if(basis is null || basis.FinancialRoots is not {} costSeries || !FinancialRootBasisCurrent(basis,mode))return null;
        // A warm sibling is not a writable arrival: require its exact native
        // checkpoint and same operands for every actual reserved source root.
        bool Same(SqlWriteFeedCursor? c)=>c is not null && c.Version==burst.Cursor.Version &&
            c.IsCompletedContinuationOf(burst.Cursor);
        if(!Same(_scopedFeedCursor??burst.Cursor) || !Same(basis.Cursor) ||
            verifyOperands && !ids.All(id=>SameFinancialRootNativeParent(basis,id) &&
                parentSeries.Operands.TryGetValue(id,out var a) && costSeries.Operands.TryGetValue(id,out var b) &&
                SqlFinancialGraphCommand.SameFinancialRootOperands(a,b)))return null;
        if(mode=="materials")
        {
            if(MaterialsGrid is not {ItemsSource:{} rows} grid || _materialsData is not {Locked:false} data ||
                _materialsMode!="kp" || !MaterialsPreparedCurrent || _materialsBusy ||
                _materialsFilterDeferred || _materialsSearchDirty || _materialsViewProjection.IsPending ||
                _materialsProjection.IsPending || _materialsSearchProjection.IsPending ||
                verifyIdle && (HasGridEdit(grid) || _materialsSalePreviews.Count!=0) || _materialsKpContract!=_contractId ||
                !ReferenceEquals(data,_materialsKpPublished) || _materialsKpCounts is null ||
                !ReferenceEquals(basis.Cursor,_materialsFeedBasis) || !Same(_materialsFeedObserved))return null;
            return new(mode,basis,MaterialsPanel,grid,rows,data);
        }
        if(SummaryGrid is not {ItemsSource:{} sumRows} sumGrid || _costSummaryData is not {} summary ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            !SummaryDisplayOwnerCurrent || _summaryReadOnlyShape || _summarySupplierDialogOpen ||
            verifyIdle && (HasGridEdit(sumGrid) || _summaryMoneyDrafts.Count!=0 || _summarySalePreviewOwner is not null) ||
            _summaryPublishedAmounts is not {} amounts || !ReferenceEquals(amounts.Data,summary) ||
            !ReferenceEquals(amounts,_summaryAggregateBaseline?.AmountSnapshot) ||
            summary.Origin?.ContractId!=_contractId || !ReferenceEquals(_scopedSummaryOwner,burst.Cursor) ||
            !ReferenceEquals(basis.Cursor,_summaryFeedBasis) || !Same(_summaryFeedObserved))return null;
        return new(mode,basis,SummaryPanel,sumGrid,sumRows,summary);
    }

    private bool PassiveFinancialTargetCurrent(ScopedCellBurst burst,PassiveFinancialTarget target,bool verifyIdle=true) =>
        CapturePassiveFinancialTarget(burst,target.Mode,verifyOperands:false,verifyIdle:verifyIdle) is {} current &&
        ReferenceEquals(current.Basis,target.Basis) && ReferenceEquals(current.Panel,target.Panel) &&
        ReferenceEquals(current.Grid,target.Grid) && ReferenceEquals(current.Rows,target.Rows) &&
        ReferenceEquals(current.Data,target.Data);

    // The WPF click/idle-row/pinned-mode route asks this repeatedly in one
    // owner turn. Keep only the immutable native comparison, not readiness:
    // every use rechecks the exact mounted target, owner and current cursor.
    private PassiveFinancialTarget? ExactPassiveFinancialTarget(ScopedCellBurst burst,string mode)
    {
        if(burst.FinancialRootBasis is not {} parent || burst.FinancialReservations is not [var ticket] ||
            burst.CompanyRows is not {Count:1} ids || !ids.Contains(ticket.Position))
            return CapturePassiveFinancialTarget(burst,mode);
        if(burst.FinancialWarmOffer is {} held && held.Target.Mode==mode &&
            ReferenceEquals(held.Parent,parent) && ReferenceEquals(held.Ticket,ticket) &&
            PassiveFinancialTargetCurrent(burst,held.Target))
        {
            StartupTrace.Mark("financial_root_cross_warm_proof_reused");
            return held.Target;
        }
        using var timing=StartupTrace.Measure("financial_root_cross_warm_proof");
        var target=CapturePassiveFinancialTarget(burst,mode);
        burst.FinancialWarmOffer=target is null ? null : new(target,parent,ticket);
        return target;
    }

    private bool CanNavigateFinancialRootPassive(string? mode)
    {
        if(mode is null || mode==_visibleEstimateMode || _scopedCellBurst is not {} burst ||
            !PassiveFinancialWriterCurrent(burst))return false;
        if(_financialRootPassive is {} existing)
        {
            if(!ReferenceEquals(existing.Burst,burst) || !existing.Current)return false;
            if(existing.ColorNavigation is not null)
                return burst.SupersededOwnRead is null && FinancialRootPanel(mode) is not null && Content is Grid;
            if(!existing.PaintAttempted)
                return mode=="estimate" && _visibleEstimateMode==existing.Target.Mode ||
                    mode==existing.Target.Mode && _visibleEstimateMode=="estimate";
            // Do not move a separately pinned SELECT lease. The FIFO may
            // still be preparing reserved slots; its owner must survive the
            // synchronous, observed visit change.
            return existing.Active && existing.Prefix is {} prefix &&
                CrossFinancialReservationPrefix(burst,prefix,existing.Target.Mode) &&
                burst.SupersededOwnRead is null && !_refreshing && _reloadCancellation is null &&
                Content is Grid &&
                (mode=="estimate" || mode==existing.Target.Mode ||
                    CapturePassiveFinancialTarget(burst,mode) is not null);
        }
        return _visibleEstimateMode=="estimate" && burst.FinancialRootOriginVisit==_scopedEstimateVisit &&
            (HasFinancialRootNotes(burst)?FinancialRootPanel(mode) is not null && mode!="estimate":
                ExactPassiveFinancialTarget(burst,mode) is not null) && Content is Grid;
    }

    private Action? BeginFinancialRootPassiveMove(string mode)
    {
        if(!CanNavigateFinancialRootPassive(mode) || _scopedCellBurst is not {} burst)return null;
        var state=_financialRootPassive;
        if(state is null && HasFinancialRootNotes(burst))
        {
            if(CapturePassiveCompanyColor(burst) is not {} color || FinancialRootPanel(mode) is not {} panel ||
                EstimateGrid.ItemsSource is not {} rows || _scopedEstimateIdentity is not {} identity || _scopedCells is not {} cells)return null;
            var metadata=_doc;var session=_scopedSession;
            bool Owner()=>PassiveFinancialWriterCurrent(burst) && ReferenceEquals(metadata,_doc) && session==_scopedSession &&
                ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(cells,_scopedCells) &&
                ReferenceEquals(rows,EstimateGrid.ItemsSource) && PassiveCompanyColorCurrent(burst,color);
            var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
                page=>FinancialRootPanel(page)?.IsVisible==true,()=>_totalsFeedVisit);
            state=new(burst,new(mode,null,panel,null,null,null),session,visits,Owner){ColorNavigation=color,Sealed=true};
        }
        else if(state is null)
        {
            if(ExactPassiveFinancialTarget(burst,mode) is not {} target || EstimateGrid.ItemsSource is not {} rows ||
                _scopedEstimateIdentity is not {} identity)return null;
            var metadata=_doc; var session=_scopedSession;
            int reservationCount=burst.FinancialReservations!.Count;
            bool Owner()=>PassiveFinancialWriterCurrent(burst) && ReferenceEquals(metadata,_doc) &&
                session==_scopedSession &&
                (burst.FinancialReservations?.Count==reservationCount ||
                    state is {Active:true,Prefix:{} prefix} &&
                    (state.TargetWriterOwner is not null ||
                        state is {Sealed:true,ReturnedWriterParent:{} returned} &&
                        burst.FinancialReservations is {} actual && actual.Count>=returned.Count &&
                        ReferenceEquals(actual[returned.Count-1],returned.Last)) &&
                    CrossFinancialReservationPrefix(burst,prefix,target.Mode)) &&
                ReferenceEquals(identity,_scopedEstimateIdentity) &&
                ReferenceEquals(rows,EstimateGrid.ItemsSource) &&
                PassiveFinancialTargetCurrent(burst,target,verifyIdle:state?.PaintAttempted!=true) &&
                (state?.Sealed==true || (state?.Paint?.Owner()??true) &&
                    (state?.TargetWriterOwner?.Invoke()??true));
            var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),
                page=>page=="estimate"?EstimateTablePanel.IsVisible:
                    page=="materials"?MaterialsPanel.IsVisible:SummaryPanel.IsVisible);
            state=new(burst,target,session,visits,Owner);
        }
        var finish=state.Visits.Begin(_visibleEstimateMode,mode,state.Owner);
        if(finish is null)return null;
        // AcceptedCostVisits will fence any unobserved/foreign transition.
        // Freeze the old editor before hiding it; its native source, receipt
        // prefix and every individual writer still have the same owner.
        if(state.Active)
        {
            if(mode=="estimate" && !state.Sealed)state.ReturningParent=CaptureReturnedFinancialParent(state);
            if(_visibleEstimateMode=="estimate")RetireReturnedFinancialParent(state);
            state.Sealed=true;
        }
        _financialRootPassive=state;
        return finish;
    }

    // An observed return before a sibling ever owned a paint or a writer
    // returns the original parent, not a borrowed cross-tab suffix. Do not
    // leave the inactive passive lease denying the ordinary parent FIFO.
    private PassiveFinancialRoot? UnpaintedReturnedFinancialRoot()
    {
        if(_financialRootPassive is not {Active:false,Sealed:false,PaintAttempted:false,Paint:null,Prefix:null,
            TargetWriterOwner:null,ColorNavigation:null,ReturningParent:null,ReturnedParent:null,ReturnedWriterParent:null,
            Loading:false,TerminalCost:null} cross || cross.ReturnedRows.Count!=0 ||
            cross.Session!=_scopedSession || !cross.Current || _visibleEstimateMode!="estimate" || !EstimateTablePanel.IsVisible ||
            cross.Target.Mode is not ("materials" or "summary") || cross.Target.Basis is null || cross.Target.Panel.IsVisible ||
            _financialRootPassiveCover is null || !ReferenceEquals(_financialRootPassiveCoveredPanel,cross.Target.Panel))return null;
        var burst=cross.Burst;
        // The visibility observers increment source off and on exactly once.
        // AcceptedCostVisits.Current above must also have observed and finished
        // both real visits. Never adopt another source grid or arbitrary visit.
        if(!PassiveFinancialWriterCurrent(burst) || !ScopedCellBurstCurrent(burst) || burst.SupersededOwnRead is not null ||
            !ReferenceEquals(burst.FinancialRootOriginRows,EstimateGrid.ItemsSource) ||
            burst.FinancialRootOriginVisit is not long origin || unchecked(origin+2)!=_scopedEstimateVisit ||
            !PhysicalRootMoneyView || !RootSaleOwner(burst.Document) ||
            burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !ReferenceEquals(basis,_scopedEstimateFinancial) || burst.FinancialAcceptedParent is not null ||
            burst.FinancialReservations is not [var ticket] || ticket.Field is not ("qty" or "price") ||
            ticket.Previous is not null || ticket.PendingLabel is not null || ticket.Label is not null || ticket.PriceFormulaKey ||
            !ticket.Before.Sale.Formulas.Equals(ticket.After.Sale.Formulas) ||
            burst.CompanyRows is not {Count:1} owners || !owners.Contains(ticket.Position) ||
            burst.FinancialTextReservations is not {Count:0} || burst.LastFinancialReservation is not {Count:1} latest ||
            !ReferenceEquals(latest.GetValueOrDefault(ticket.Position),ticket) ||
            !series.OwnsReservation(basis.Original,ticket,null) || _cellMoneyEdits is not [{FinancialReservation:{} initial}] ||
            !ReferenceEquals(initial,ticket) || ticket.Position is <=0 or >int.MaxValue ||
            CurrentMoneyRowIndex?.MountedPosition((int)ticket.Position) is not {} row ||
            ticket.Change.Desired.Value is not double desired || !row.OwnsRootNumberPreview(ticket.Field,Money.FromDouble(desired)) ||
            TryFinancialRootParentProjection(burst,ticket) is not {} projection ||
            projection.IsCompleted && (!projection.IsCompletedSuccessfully || projection.Result is null))return null;
        // A reserved source with no SQL ticket yet, or its sole exactly owned
        // pending/confirmed command, is all this early handback may carry.
        if(burst.Accepted.Count==0)
        {
            if(!burst.Running || burst.Preparation.IsCompleted || !burst.Pending.Contains((ticket.Position,ticket.Field)))return null;
        }
        else if(burst.Accepted is not [var first] || first.Id!=ticket.Position || first.Field!=ticket.Field ||
            first.Command.Adapter is not SqlFinancialGraphCommand command ||
            !series.OwnsCommand(command,basis.Original,ticket.Position,ticket.Field,ticket) || !PendingOrConfirmedPrice(first))return null;
        return cross;
    }

    private bool TryRetireUnpaintedFinancialRootReturn()
    {
        if(UnpaintedReturnedFinancialRoot() is not {} cross)return false;
        var burst=cross.Burst;
        if(burst.FinancialParentDeferred)
        {
            // Resume the same parent proof while the passive lease still points
            // to it. A reentrant change must not let us clear another owner.
            ResumeHiddenFinancialRootProjection();
            if(!ReferenceEquals(UnpaintedReturnedFinancialRoot(),cross))return false;
        }
        burst.FinancialRootOriginVisit=_scopedEstimateVisit;
        ClearFinancialRootPassive();
        FinancialCrossEdgeMark(burst.FinancialCrossEdgeSequence,"live_ui_cross_edge_unpainted_return_retired");
        return true;
    }

    // The original KP remains the writer basis (including history/readback).
    // Only the mounted sibling's independently verified raw native row may
    // borrow it, and only after the combined canonical money paint is ready.
    private ScopedCellBurst? CrossFinancialRootOffer(string mode,ScopedFinancialBasis tab) =>
        _financialRootPassive is {Active:true,Sealed:false,Paint:not null} cross &&
        cross.Target.Mode==mode && _visibleEstimateMode==mode &&
        ReferenceEquals(tab,cross.Target.Basis) && cross.Current &&
        cross.Burst.Accepted.FirstOrDefault() is {} first && PendingOrConfirmedPrice(first)
        ? cross.Burst : null;

    private ScopedFinancialBasis FinancialRootCommandBasis(ScopedFinancialBasis tab) =>
        CrossFinancialRootOffer(_visibleEstimateMode,tab)?.FinancialRootBasis ?? tab;

    private bool CrossFinancialRootTargetAvailable(ScopedFinancialBasis tab,long id,string field) =>
        CrossFinancialRootOffer(_visibleEstimateMode,tab) is {FinancialRootBasis:{} source,
            FinancialReservations:{Count:>0} tickets,CompanyRows:{} roots} burst &&
        CrossFinancialFieldSupported(_visibleEstimateMode,field) &&
        CrossFinancialReservationPrefix(burst,tickets[0],_visibleEstimateMode) && !roots.Contains(id) &&
        SameFinancialRootNativeParent(tab,id,IsFinancialPlanningField(field)) &&
        source.FinancialRoots is {} series && series.CanReserve(source.Original,id,field) &&
        series.Operands.TryGetValue(id,out var a) && tab.FinancialRoots!.Operands.TryGetValue(id,out var b) &&
        SqlFinancialGraphCommand.SameFinancialRootOperands(a,b) &&
        // A changed logical quantity formula needs its own joint postimage;
        // the first active transfer supports only unchanged raw formula maps.
        (field!="qty" || SqlFormulaKeyEvidence.Read(a.Sale.Formulas,"qty").Value is null);

    private bool CrossFinancialRootModeCurrent(ScopedCellBurst burst,string mode) =>
        _financialRootPassive is {Active:true,Target.Basis:{} target} cross && ReferenceEquals(cross.Burst,burst) &&
        ReferenceEquals(CrossFinancialRootOffer(mode,target),burst);

    private CrossFinancialParentImage? CaptureReturnedFinancialParent(PassiveFinancialRoot cross)
    {
        if(cross.Paint?.Current()!=true || !cross.Current || cross.Prefix is not {} first ||
            !CrossFinancialReservationPrefix(cross.Burst,first,cross.Target.Mode) ||
            cross.Burst.FinancialReservations is not {} reservations)return null;
        var image=cross.Burst.FinancialAcceptedParent;
        if(reservations.Count==1 && TryFinancialRootParentProjection(cross.Burst,first) is {IsCompletedSuccessfully:true} task &&
            task.Result is {} parent)image=new(parent,1,first);
        return image is not null && image.Count==reservations.Count &&
            ReferenceEquals(image.Last,reservations[^1]) && ReferenceEquals(image.Parent.Source,cross.Burst.Document) &&
            image.Parent.Applied==reservations.Count(r=>CrossFinancialAffectsParent(r.Field))?image:null;
    }

    private bool ReturnedFinancialRootCurrent(PassiveFinancialRoot cross) =>
        ReferenceEquals(cross,_financialRootPassive) && cross is {Active:true,Sealed:true,ReturnedParent:{ } image,Prefix:{} first} &&
        _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible && cross.Current && RootSaleOwner(cross.Burst.Document) &&
        CrossFinancialReservationPrefix(cross.Burst,first,cross.Target.Mode) &&
        cross.Burst.FinancialReservations is {} reservations && reservations.Count>=image.Count &&
        ReferenceEquals(image.Last,reservations[image.Count-1]);

    private bool ReturnedFinancialRootTargetAvailable(ScopedFinancialBasis tab,long id,string field) =>
        _financialRootPassive is {} cross && ReturnedFinancialRootCurrent(cross) &&
        ReferenceEquals(tab,cross.Burst.FinancialRootBasis) && cross.Burst.CompanyRows?.Contains(id)==false &&
        field is ("qty" or "price" or "purchase_price");

    private bool ReturnedFinancialRootScopeCurrent(ScopedFinancialBasis source,FinancialReservation ticket)
    {
        if(_visibleEstimateMode!="estimate" || _financialRootPassive?.ReturnedParent is null)return true;
        return _financialRootPassive is {} cross && ReturnedFinancialRootTargetAvailable(source,ticket.Position,ticket.Field) &&
            ticket.Previous is null && source.FinancialRoots is {} series &&
            series.ReservationScope(source.Original,ticket) is {} scope &&
            cross.Burst.FinancialReservations!.All(previous=>
                series.ReservationScope(source.Original,previous) is {} prior && !prior.ConflictsWith(scope));
    }

    private static void RetireReturnedFinancialParent(PassiveFinancialRoot cross)
    {
        cross.ReturnedParent=null;
        var rows=cross.ReturnedRows.ToArray();
        cross.ReturnedRows.Clear();
        foreach(var clear in rows)
            try {clear();} catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
    }

    private bool CrossFinancialSealedModeCurrent(ScopedCellBurst burst,string mode) =>
        _financialRootPassive is {Active:true,Sealed:true,Prefix:{} prefix} cross &&
        ReferenceEquals(cross.Burst,burst) && cross.Target.Mode==mode && cross.Current &&
        CrossFinancialReservationPrefix(burst,prefix,mode);

    private bool CrossFinancialSealedSlotCurrent(ScopedCellBurst burst,ScopedFinancialBasis tab,string mode,
        FinancialReservation ticket,DataGrid grid,object row,object? items) =>
        CrossFinancialSealedModeCurrent(burst,mode) && _financialRootPassive is {} cross &&
        ReferenceEquals(cross.Target.Basis,tab) && ReferenceEquals(cross.Target.Grid,grid) &&
        ReferenceEquals(cross.Target.Rows,items) && ReferenceEquals(grid.ItemsSource,items) &&
        burst.FinancialReservations?.Any(r=>ReferenceEquals(r,ticket))==true &&
        ReferenceEquals(burst.LastFinancialReservation?.GetValueOrDefault(ticket.Position),ticket) &&
        GridSelectionScope.IsCurrentRow(grid,row) &&
        (row is MaterialsRow material && mode=="materials" && material.PositionId==ticket.Position &&
            material.Source is {} source && _materialsById.TryGetValue(ticket.Position,out var native) &&
            ReferenceEquals(source,native) ||
         row is SummaryRow summary && mode=="summary" && summary.PositionId==ticket.Position &&
            summary.MemberIds is [var member] && member==ticket.Position);

    // Called only after the actual passive visit and stale-data cover have
    // been installed, and the same exact first-root proof below succeeded.
    // Reprioritize the existing pending operation, never invoke work here.
    private void PromotePendingFinancialRootKickoff(PassiveFinancialRoot cross,FinancialReservation ticket)
    {
        var burst=cross.Burst;
        if(cross is not {Active:false,Sealed:false,TargetWriterOwner:null} ||
            cross.Target.Mode is not ("materials" or "summary") || !PassiveFinancialCovered(cross.Target.Mode) ||
            !ReferenceEquals(burst,_scopedCellBurst) || burst.Accepted.Count!=0 ||
            burst.FinancialRootKickoff is not {} kickoff || !ReferenceEquals(kickoff.Ticket,ticket) ||
            !ReferenceEquals(kickoff.Tail,burst.Preparation) || !Dispatcher.CheckAccess() ||
            !ReferenceEquals(kickoff.Operation.Dispatcher,Dispatcher) ||
            kickoff.Operation.Status!=DispatcherOperationStatus.Pending || kickoff.Operation.Priority!=DispatcherPriority.Background)return;
        FinancialCrossEdgeMark(burst.FinancialCrossEdgeSequence,"live_ui_cross_edge_priority_promote_requested");
        try { kickoff.Operation.Priority=DispatcherPriority.Input; }
        catch(InvalidOperationException ex) { System.Diagnostics.Trace.WriteLine(ex); }
        FinancialCrossEdgeMark(burst.FinancialCrossEdgeSequence,kickoff.Operation.Priority==DispatcherPriority.Input?
            "live_ui_cross_edge_priority_promoted_input":"live_ui_cross_edge_priority_not_changed");
        // The cover and normal writer/paint gates remain unchanged.
    }

    private bool TryStartFinancialRootCrossPaint(bool observedCrossMove=false)
    {
        if(_financialRootPassive is not {PaintAttempted:false,ColorNavigation:null,Target.Basis:{} targetBasis} cross || !cross.Current ||
            _visibleEstimateMode!=cross.Target.Mode || _refreshing || _reloadCancellation is not null ||
            cross.Burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            cross.Burst.FinancialReservations is not [var prior] || prior.Field is not ("qty" or "price") ||
            !prior.Before.Sale.Formulas.Equals(prior.After.Sale.Formulas))return false;
        if(cross.Burst.Accepted is not [var first])
        {
            // Only a completed observed navigation can request the earlier
            // kickoff, never ordinary consecutive Enter or the receipt collector.
            if(observedCrossMove && cross.Burst.Accepted.Count==0)PromotePendingFinancialRootKickoff(cross,prior);
            return false;
        }
        if(first.Command.Adapter is not SqlFinancialGraphCommand command ||
            !series.OwnsCommand(command,basis.Original,prior.Position,prior.Field,prior) ||
            !PendingOrConfirmedPrice(first))return false;
        cross.Prefix=prior;
        cross.PaintAttempted=true;
        try
        {
            using var timing=StartupTrace.Measure("financial_root_cross_warm_prepare");
            var sequence=cross.Burst.FinancialCrossEdgeSequence;
            FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_paint_begin");
            cross.Paint=PrepareCrossFinancialRootPaint(cross.Burst,targetBasis,cross.Target.Mode);
            FinancialCrossEdgeMark(sequence,cross.Paint is null?"live_ui_cross_edge_paint_unavailable":"live_ui_cross_edge_paint_done");
            if(cross.Paint is {} paint)CrossFinancialRootPaintReady(cross.Burst,paint);
            else cross.PaintAttempted=false; // unsupported adapter left the warm baseline intact
            return cross.Paint is not null;
        }
        catch(Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            return false; // still covered, normal authoritative readback
        }
    }

    private void CrossFinancialRootPaintReady(ScopedCellBurst burst,CrossFinancialRootPaint paint)
    {
        if(_financialRootPassive is not {Active:false,Paint:{} held} cross ||
            !ReferenceEquals(cross.Burst,burst) || !ReferenceEquals(held,paint) ||
            _refreshing || _reloadCancellation is not null || !cross.Current ||
            _visibleEstimateMode!=cross.Target.Mode || cross.TargetWriterOwner is not null ||
            burst.Accepted is not [var first] || !PendingOrConfirmedPrice(first) ||
            !paint.Current())return;
        using var timing=StartupTrace.Measure("financial_root_cross_activate");
        var sequence=burst.FinancialCrossEdgeSequence;
        FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_activate_begin");
        cross.Active=true;
        HideFinancialRootPassiveCover();
        FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_activate_done");
        StartupTrace.Mark("financial_root_cross_joint_paint_ready");
    }

    private void FenceFailedCrossFinancialRoot(ScopedCellBurst burst,PendingCellOutcome outcome)
    {
        if(_financialRootPassive is not {} cross || !ReferenceEquals(cross.Burst,burst) ||
            outcome==PendingCellOutcome.Confirmed)return;
        // Never keep a predicted joint image on screen after rejection or
        // unknown COMMIT. The ordinary authoritative reload owns recovery.
        cross.Active=false;
        RetireReturnedFinancialParent(cross);
        cross.ReturningParent=null;
        if(cross.Sealed || _visibleEstimateMode==cross.Target.Mode)
            if(FinancialRootPanel(_visibleEstimateMode) is {} panel)ShowFinancialRootPassiveCover(panel);
        var paint=cross.Paint;cross.Paint=null;
        if(paint is not null) NotifyPendingCellOutcome(paint.Complete,outcome);
    }

    private bool FinancialRootReservationSlot(ScopedCellBurst burst,long id,string? field=null) =>
        !SameRootFinancialIdentityPair(burst) && burst.CompanyRows is {} rows && burst.FinancialReservations is not null &&
        FinancialRootSlotCount(burst)<SqlWriteQueueMode.MaxPendingCommands && burst.LastFinancialReservation is {} latest &&
        (burst.CompanyFirstMaterial is null || FinancialRootSlotCount(burst)==1 && !rows.Contains(id)) &&
        (!rows.Contains(id) || !HasFinancialRootNotes(burst) && latest.ContainsKey(id) ||
            ConfirmedCompanyRootFirst(burst,id)?.Command.Adapter is SqlEstimateIdentityCommand or SqlSchema32NoteCommand ||
            burst.FinancialRootBasis is {} basis && PendingSummaryLabelWorkTicket(burst,basis,id,field) is not null);

    private bool TryFinancialRootLatest(ScopedFinancialBasis basis,long id,string field,out FinancialReservation? latest)
    {
        latest=null;
        if(!FinancialRootBasisCurrent(basis,_visibleEstimateMode) ||
            basis.FinancialRoots?.Operands.ContainsKey(id)!=true)return false;
        if(_scopedCellBurst is not {} burst)return true;
        if(!ReferenceEquals(burst.FinancialRootBasis,FinancialRootCommandBasis(basis)) ||
            burst.CompanyRows is not {} rows || burst.LastFinancialReservation is not {} reserved)return false;
        latest=reserved.GetValueOrDefault(id);
        return rows.Contains(id)==(latest is not null) || latest is null &&
            (ConfirmedCompanyRootFirst(burst,id)?.Command.Adapter is SqlEstimateIdentityCommand ||
                PendingSummaryLabelWorkTicket(burst,basis,id,field) is not null);
    }

    // Existing editor and cost draft consumers read the same immutable
    // per-root projected native operand. This is display evidence only.
    private bool TryFinancialRootProjection(ScopedFinancialBasis basis,long id,string field,
        out SqlWriteValue value,out SqlWriteValue formulas,out FinancialReservation? latest)
    {
        latest=null;
        value=formulas=SqlWriteValue.From(null);
        if(basis.FinancialRoots is not {} series || !series.CanReserve(basis.Original,id,field) ||
            !TryFinancialRootLatest(basis,id,field,out latest))return false;
        var row=latest?.After ?? series.Operands[id];
        var amount=field switch
        {
            "qty"=>row.Quantity,
            "price"=>row.Sale.Price,
            "purchase_price"=>row.Plan.Price,
            "work_cost"=>row.WorkCost,
            "work_sell"=>row.WorkSell,
            "work_price"=>row.WorkPrice,
            _=>null
        };
        if(amount is null)return false;
        value=amount;formulas=row.Sale.Formulas;
        return true;
    }

    private bool TryFinancialRootReservation(ScopedFinancialBasis basis,long id,string field,string input,
        out FinancialReservation? reservation)
    {
        var grid=_visibleEstimateMode switch {"estimate"=>EstimateGrid,"materials"=>MaterialsGrid,"summary"=>SummaryGrid,_=>null};
        using var projectionTiming=grid is null?null:GridEditInteraction.MeasureInputPhase(grid,"financial_root_reserve_projection");
        reservation=null;
        var source=FinancialRootCommandBasis(basis);
        if(!FinancialRootAvailable(id,_visibleEstimateMode,basis,field) || !TryFinancialRootLatest(basis,id,field,out var prior))return false;
        if(ConfirmedCompanyRootFirst(_scopedCellBurst,id) is {} first && first.Command.Adapter is SqlEstimateIdentityCommand &&
            _scopedEstimateIdentity is {} identity)
            return source.FinancialRoots!.TryProjectAfterConfirmedLabel(source.Original,identity,id,field,input,
                first.Command,first.Completion.Result.ScopedResult,_scopedSession,out reservation);
        if(_scopedCellBurst is {} pending && PendingSummaryLabelWorkTicket(pending,basis,id,field) is {} label &&
            _scopedEstimateIdentity is {} identitySource)
            return prior is null && source.FinancialRoots!.TryProjectPendingLabelWork(source.Original,identitySource,id,field,input,
                label,_scopedSession,out reservation);
        return source.FinancialRoots!.TryProject(source.Original,id,field,input,prior,out reservation) &&
            reservation is not null && FinancialRootRateModeCurrent(source,reservation) &&
            ReturnedFinancialRootScopeCurrent(source,reservation);
    }

    // A native formula reservation is issued only by its sealed estimate or
    // Materials rate series. Never admit one through a borrowed/passive basis.
    private bool FinancialRootRateModeCurrent(ScopedFinancialBasis source,FinancialReservation reservation) =>
        (_scopedCellBurst?.CompanyFirstMaterial is not {} supplier || supplier.CanFollow(reservation)) &&
        (!reservation.PriceFormulaKey || _financialRootPassive is null &&
        (_visibleEstimateMode=="estimate" && source.Original.EstimateCells ||
         _visibleEstimateMode=="materials" && ReferenceEquals(source,_scopedMaterialsFinancial) &&
            !source.Original.EstimateCells && reservation.Field is ("price" or "purchase_price")));

    // A blank native plan and an actual zero are different values. Compare
    // the same native conversion and logical formula key used by the sealed
    // writer, including the preceding own reservation, not the formatted cell.
    private bool FinancialRootInputUnchanged(ScopedFinancialBasis basis,long id,string field,string input)
    {
        if(field!="purchase_price" || _visibleEstimateMode!="materials" || _financialRootPassive is not null ||
            !ReferenceEquals(basis,_scopedMaterialsFinancial) || !FinancialRootAvailable(id,"materials",basis,field) ||
            !TryFinancialRootProjection(basis,id,field,out var old,out var map,out _))return false;
        try
        {
            var key=SqlFormulaKeyEvidence.Read(map,field);
            var desired=SqlPositionNumericPolicy.Prepare(SqlPositionNumericField.PurchasePrice,old,key,input);
            return old.Equals(desired.Value) && key.Equals(desired.Formula);
        }
        catch(Exception ex) when(ex is ArgumentException or OverflowException or System.IO.InvalidDataException or SqlWriteDependencyException)
        {return false;}
    }

    private bool FinancialRootReservationCurrent(ScopedFinancialBasis basis,long id,string field,string input,
        FinancialReservation reservation) =>
        reservation.Position==id && reservation.Field==field && reservation.Input==input &&
        TryFinancialRootLatest(basis,id,field,out var prior) &&
        FinancialRootCommandBasis(basis) is {} source && FinancialRootRateModeCurrent(source,reservation) &&
        source.FinancialRoots?.OwnsReservation(source.Original,reservation,prior)==true &&
        ReturnedFinancialRootScopeCurrent(source,reservation) &&
        (reservation.PendingLabel is not null ? _scopedCellBurst is {} pending &&
            PendingSummaryLabelWorkTicket(pending,basis,id,field) is {} label && _scopedEstimateIdentity is {} pendingSource &&
            source.FinancialRoots.OwnsPendingLabelWork(source.Original,pendingSource,reservation,label,_scopedSession) :
            reservation.Label is null ? ConfirmedCompanyRootFirst(_scopedCellBurst,id)?.Command.Adapter is not SqlEstimateIdentityCommand &&
                (_scopedCellBurst is not {} labelPending || PendingSummaryLabelWorkTicket(labelPending,basis,id,field) is null) :
            ConfirmedCompanyRootFirst(_scopedCellBurst,id) is {} first && _scopedEstimateIdentity is {} identity &&
            source.FinancialRoots.OwnsConfirmedLabel(reservation,source.Original,identity,first.Command,first.Completion.Result.ScopedResult,_scopedSession));

    // Only the actual owner may reserve the physical input. The existing
    // CompanyRows/Preparation owns its place in FIFO before the CPU/SQL work.
    private bool QueueFinancialRoot(object row,long id,string mode,string field,string input,string caption,
        ScopedFinancialBasis basis,Func<bool> owner,Func<Action<PendingCellOutcome>?> preview,
        Func<SqlWritePreparedCommand,Action<PendingCellOutcome>?>? preparedPreview=null,FinancialReservation? reservation=null,Action? onReserved=null) =>
        mode==_visibleEstimateMode && owner() &&
        QueueCompanyRow(row,id,caption,input,basis,null,owner,preview,preparedPreview,
            financialField:field,financialReservation:reservation,directEditorAccepted:onReserved);

    private bool TrySubmitFinancialRoot(EditableEstimateRow row,string field,string input,Func<bool>? ownerBeforeAdmission,out bool accepted,Action? directEditorAccepted=null)
    {
        using var rootSubmitTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"financial_root_submit");
        accepted=false;
        ScopedFinancialBasis? basis;
        bool ready;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"financial_root_editor_ready"))
            ready=FinancialRootEditorReady(row,field,out basis);
        if(!ready)return _scopedCellBurst?.FinancialRootBasis is not null;
        if(!TryFinancialRootReservation(basis!,row.Id,field,input,out var reservation))
        {
            // A plain reformat of the exact native value is a no-op, not
            // another write. A saved formula (including qty) is NOT a no-op.
            if(TryFinancialRootProjection(basis!,row.Id,field,out var old,out var map,out _) &&
                old.Value is double native && double.IsFinite(native) && native>=0d && native<=(double)NumberText.MaxNumber &&
                SqlFormulaKeyEvidence.Read(map,field).Value is null &&
                NumberText.SamePlainLiteral(SqlScopedNumericCell.DisplayEvidence(old,SqlWriteValue.From(null)),input))
            {
                accepted=ownerBeforeAdmission?.Invoke()!=false;
                if(accepted)try{directEditorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
                return true;
            }
            return _scopedCellBurst?.FinancialRootBasis is not null;
        }
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"financial_root_queue_submit"))
            accepted=QueueCompanyRow(row,row.Id,row.Source.Name,input,basis,null,
                financialField:field,financialEditorCurrent:ownerBeforeAdmission,financialReservation:reservation,directEditorAccepted:directEditorAccepted);
        return true;
    }

    private bool OwnFinancialRootReceipt(ScopedCellBurst burst,ScopedCellInput a,bool recorded,out SqlWriteReceipt? own)
    {
        own=null;
        if(a.Command.FixtureNonce!=burst.Nonce ||
            !ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            !a.Completion.IsCompletedSuccessfully ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession,a.Command.Intent,a.Completion.Result.ScopedResult) ||
            a.Completion.Result.ScopedResult?.Receipt is not {} receipt ||
            recorded && !ReferenceEquals(receipt,a.ConfirmedReceipt))return false;
        own=receipt;
        return true;
    }

    private bool ExactFinancialRootPrefix(ScopedCellBurst burst)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !FinancialRootWriterBasisCurrent(burst,readback:true) || burst.Arrival is not null ||
            !burst.Preparation.IsCompletedSuccessfully || burst.CompanyRows is not {} ids || burst.Pending.Count!=0 ||
            burst.FinancialReservations is not {} reservations || burst.LastFinancialReservation is not {} latest ||
            FinancialRootSlotCount(burst) is <1 or >SqlWriteQueueMode.MaxPendingCommands || FinancialRootSlotCount(burst)!=burst.Accepted.Count ||
            burst.Next!=burst.Accepted.Count || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch ||
            latest.Keys.Any(id=>!ids.Contains(id)) || !ids.SetEquals(burst.Accepted.Select(a=>a.Id)))return false;
        if(burst.CompanyFirstMaterial is {} supplier)
            return ExactCompanyFirstMaterialPrefix(burst,basis,supplier);

        // RecordScopedFinancialHistory indexes only the FIRST target of each
        // receipt. Same-root formula witnesses can replace that slot. Prove
        // every ordered own completion then match only the terminal index.
        var terminal=new Dictionary<SqlWriteTarget,(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)>();
        int ordinal=0;
        foreach(var a in burst.Accepted)
        {
            if(!OwnFinancialRootReceipt(burst,a,recorded:true,out var own))return false;
            if(a.Command.Adapter is SqlFinancialGraphCommand graph)
            {
                if(ordinal>=reservations.Count ||
                    !OwnsFinancialRootTerminalSlot(burst,basis,a,graph,reservations[ordinal++]) ||
                    !series.OwnsReceipt(graph,own!,_scopedSession))return false;
            }
            else if(!OwnFinancialRootText(burst,a,own!))return false;
            terminal[own!.Changes[0].Target]=(a.Command.Adapter,own);
        }
        if(ordinal!=reservations.Count || !ids.SetEquals(latest.Keys.Concat(burst.FinancialTextReservations?.Keys.Select(k=>k.Id)??Enumerable.Empty<long>())))return false;
        return reservations.GroupBy(r=>r.Position).All(g=>ReferenceEquals(g.Last(),latest.GetValueOrDefault(g.Key))) &&
            terminal.Count==_scopedCellReadbacks.Count && terminal.All(p=>
                _scopedCellReadbacks.TryGetValue(p.Key,out var held) &&
                ReferenceEquals(p.Value.Adapter,held.Adapter) && ReferenceEquals(p.Value.Receipt,held.Receipt));
    }

    private bool OwnsFinancialRootTerminalSlot(ScopedCellBurst burst,ScopedFinancialBasis basis,ScopedCellInput a,
        SqlFinancialGraphCommand graph,FinancialReservation ticket)
    {
        var series=basis.FinancialRoots!;
        if(ticket.PendingLabel is null)return series.OwnsCommand(graph,basis.Original,a.Id,a.Field,ticket);
        return ticket.Position==a.Id && ticket.Field==a.Field && burst.Accepted is [var first,var second] &&
            ReferenceEquals(a,second) && first.Id==a.Id && _scopedEstimateIdentity is {} source &&
            OwnFinancialRootReceipt(burst,first,recorded:true,out _) &&
            series.CanSubmitBoundPendingLabelWork(basis.Original,source,ticket,first.Command,first.Completion.Result.ScopedResult,
                a.Command,_scopedSession);
    }

    // Called after the shared terminal count/epoch/physical membership check.
    // A-only keeps the old supplier reader; a pair has both actual receipts
    // and the exact native graph reservation, including its real prepared scope.
    private bool ExactCompanyFirstMaterialPrefix(ScopedCellBurst burst,ScopedFinancialBasis basis,SqlMaterialSupplierCreateCommand.CompanyFirstMaterial supplier)
    {
        if(!CompanyFirstMaterialSourceCurrent(burst,supplier,readback:true) || burst.Accepted.Count is <1 or >2 ||
            !OwnCompanyFirstMaterialReceipt(burst,burst.Accepted[0],recorded:true) || !OwnCellReceipt(burst,burst.Accepted[0]) ||
            _scopedCellReadbacks.Count!=burst.Accepted.Count || burst.FinancialReservations is not {} reservations ||
            burst.LastFinancialReservation is not {} latest)return false;
        if(burst.Accepted.Count==1)return reservations.Count==0 && latest.Count==0;
        var first=burst.Accepted[0];var next=burst.Accepted[1];
        return reservations is [var number] && latest.Count==1 && ReferenceEquals(latest.GetValueOrDefault(next.Id),number) &&
            next.Id==number.Position && next.Field==number.Field && next.Command.Adapter is SqlFinancialGraphCommand graph &&
            ReferenceEquals(next.Command.Intent,graph.Intent) && OwnFinancialRootReceipt(burst,next,recorded:true,out var own) && OwnCellReceipt(burst,next) &&
            supplier.MatchesPair(number,graph,[first.ConfirmedReceipt!,own!]) &&
            basis.FinancialRoots?.ReservationScope(basis.Original,number) is {} scope && scope.Requests.SequenceEqual(next.Command.DomainScope.Requests);
    }

    // Readback continuation belongs to the exact field being opened, not any
    // numeric capability of the row. Labels use their existing native text
    // proof, including absence/fact, owner and same-root receipt exceptions.
    private bool CanBeginFinancialRootReadback(ScopedCellBurst burst,long id,string mode,string? field,InputReadback? checkedLease=null)
    {
        if(field is null || burst.FinancialRootBasis is not {} basis ||
            !FinancialRootReservationSlot(burst,id,field) || _inputReadback is not {} lease || lease.Mode!=mode ||
            !ReferenceEquals(lease.Burst,burst) || lease.Count!=FinancialRootSlotCount(burst) || !InputVisitCurrent(lease) ||
            burst.CompanyFirstMaterial is not null && !CompanyFirstMaterialEditorAvailable(burst,id,mode,field))return false;
        bool role;
        if(field is "name" or "unit")
            role=_scopedEstimateIdentity is {} source && FinancialRootIdentityNativeAvailable(id,mode,basis,source,field);
        else if(field is "note" or "cost_note" or "cost_color")
        {
            var note=field switch
            {
                "note" when mode=="estimate"=>_scopedCells?.Notes.GetValueOrDefault(id),
                "cost_note" when mode=="materials"=>_scopedMaterialsCells?.AdditionalText.GetValueOrDefault((id,field)),
                "cost_color" when mode=="estimate"=>_scopedCells?.AdditionalText.GetValueOrDefault((id,field)),
                _=>null
            };
            role=note is not null && note.Field==field && FinancialRootNoteNativeAvailable(id,mode,basis,note);
        }
        else role=(field is "price" or "purchase_price" or "qty" ||
                mode=="estimate" && field=="work_price" || mode=="summary" && field is ("work_cost" or "work_sell")) &&
            (FinancialRootBasisCurrent(basis,mode) ||
                _financialRootPassive is {Active:true,Target.Basis:{} target} cross && ReferenceEquals(cross.Burst,burst) &&
                cross.Target.Mode==mode && CrossFinancialRootTargetAvailable(target,id,field)) &&
            basis.FinancialRoots!.CanReserve(basis.Original,id,field);
        // TryContinue already revalidated this precise lease on the same
        // Dispatcher turn. Do not fold the entire confirmed prefix twice.
        return role && (ReferenceEquals(checkedLease,lease) || CanContinueInputReadback(lease.Request,lease.Read,burst));
    }

    // The label may already occupy its local slot BEFORE opening Work
    // preparation. Do not treat that as a second submitted SQL command.
    // Both ordered transitions prove their exact native scope, and only the
    // second transition consumes the first actual positive completion.
    private bool? AppendReservedSummaryWorkLabelPair(ScopedCellBurst burst,ScopedFinancialBasis basis,
        SqlWritePreparedCommand next,long id,string field)
    {
        if(_visibleEstimateMode!="summary" || _summaryMode!="kp" || !ScopedSummaryUnfiltered ||
            _financialRootPassive is not null || burst.Arrival is not null || burst.GroupLane is not null ||
            burst.CompanyFirstMaterial is not null || burst.CompanyRows is not {Count:1} ids || !ids.Contains(id) ||
            burst.FinancialReservations is not [var work] || work.PendingLabel is not null || FinancialRootSlotCount(burst)!=2 ||
            burst.LastFinancialReservation is not {Count:1} latest || !ReferenceEquals(latest.GetValueOrDefault(id),work) ||
            burst.FinancialTextReservations is not {Count:1} labels || _scopedEstimateIdentity is not {} source ||
            basis.FinancialRoots is not {} series)return null;
        var pair=labels.Single();
        var(labelId,labelField)=pair.Key;
        if(labelId!=id || pair.Value.Command is not {} label ||
            !series.CanReservePendingWorkBeforeLabel(basis.Original,source,id,labelField,work,_scopedSession,label))return null;
        if(burst.Accepted.Count==0)
            return field==work.Field && next.Adapter is SqlFinancialGraphCommand number &&
                ReferenceEquals(number.Intent,next.Intent) && next.Intent.OperationId!=label.Intent.OperationId &&
                series.OwnsCommand(number,basis.Original,id,field,work) &&
                series.ReservationScope(basis.Original,work) is {} scope && scope.Requests.SequenceEqual(next.DomainScope.Requests) &&
                series.FollowsConfirmedPrefix(number,[],_scopedSession) && FinancialRootReadLeaseCurrent(burst);
        // Waiting for the collector's recorded flag here can deadlock: the
        // collector can await Preparation. The actual completed task/typed
        // receipt is sufficient for THIS slot's native submission; terminal
        // readback still independently requires the ordered recorded receipts.
        return burst.Accepted is [var first] && first.Id==id && first.Field==work.Field &&
            field==labelField && ReferenceEquals(next,label) &&
            OwnFinancialRootReceipt(burst,first,recorded:false,out _) &&
            series.CanSubmitPendingWorkBeforeLabel(basis.Original,source,id,field,work,first.Command,
                first.Completion.Result.ScopedResult,label,_scopedSession) && FinancialRootReadLeaseCurrent(burst);
    }

    // Local Work B may already be reserved when A's label preparation
    // begins. Admit exactly A first; the real bound B command then follows the
    // actual positive label completion (not a collector flag that can deadlock
    // against the same Preparation task).
    private bool AppendReservedSummaryLabelWorkPair(ScopedCellBurst burst,ScopedFinancialBasis basis,
        SqlWritePreparedCommand next,long id,string field,FinancialReservation projection)
    {
        if(_visibleEstimateMode!="summary" || _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            _financialRootPassive is not null || burst.Arrival is not null || burst.GroupLane is not null ||
            burst.CompanyFirstMaterial is not null || burst.CompanyRows is not {Count:1} ids || !ids.Contains(id) ||
            projection.Position!=id || FinancialRootSlotCount(burst)!=2 ||
            burst.LastFinancialReservation is not {Count:1} latest || !ReferenceEquals(latest.GetValueOrDefault(id),projection) ||
            burst.FinancialTextReservations is not {Count:1} labels || _scopedEstimateIdentity is not {} source ||
            basis.FinancialRoots is not {} series)return false;
        var slot=labels.Single();
        if(slot.Key.Id!=id || slot.Value.Original is not null || slot.Value.Command is not {} label ||
            label.Intent.Changes is not [var delta] || delta.Target.Field!=slot.Key.Field ||
            !series.OwnsPendingLabelWork(basis.Original,source,projection,label,_scopedSession))return false;
        if(burst.Accepted.Count==0)
            return field==slot.Key.Field && ReferenceEquals(next,label) && FinancialRootReadLeaseCurrent(burst);
        return burst.Accepted is [var first] && first.Id==id && first.Field==slot.Key.Field &&
            ReferenceEquals(first.Command,label) && field==projection.Field &&
            OwnFinancialRootReceipt(burst,first,recorded:false,out _) &&
            series.CanSubmitBoundPendingLabelWork(basis.Original,source,projection,label,first.Completion.Result.ScopedResult,
                next,_scopedSession) && FinancialRootReadLeaseCurrent(burst);
    }

    private bool CanAppendFinancialRootInputs(ScopedCellBurst burst,SqlWritePreparedCommand next,long id,string field)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            !FinancialRootWriterBasisCurrent(burst) || burst.Arrival is not null ||
            burst.CompanyRows?.Contains(id)!=true || burst.FinancialReservations is not {} reservations ||
            burst.LastFinancialReservation is not {} latest || !ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch))return false;
        if(burst.CompanyFirstMaterial is {} supplier)
            return CompanyFirstMaterialSourceCurrent(burst,supplier) && burst.Accepted is [var firstMaterial] &&
                OwnCompanyFirstMaterialReceipt(burst,firstMaterial,recorded:false) &&
                firstMaterial.Command.Intent.OperationId!=next.Intent.OperationId && burst.CompanyRows!.SetEquals([firstMaterial.Id,id]) &&
                reservations is [var numberTicket] && latest.Count==1 && ReferenceEquals(latest.GetValueOrDefault(id),numberTicket) &&
                numberTicket.Position==id && numberTicket.Field==field && supplier.CanFollow(numberTicket) &&
                next.Adapter is SqlFinancialGraphCommand numberGraph && ReferenceEquals(next.Intent,numberGraph.Intent) &&
                series.OwnsCommand(numberGraph,basis.Original,id,field,numberTicket) && series.FollowsConfirmedPrefix(numberGraph,[],_scopedSession) &&
                series.ReservationScope(basis.Original,numberTicket) is {} nativeScope && nativeScope.Requests.SequenceEqual(next.DomainScope.Requests) &&
                FinancialRootReadLeaseCurrent(burst);
        if(SameRootFinancialIdentityPair(burst))
        {
            if(reservations is [var pendingWork] && pendingWork.PendingLabel is not null)
                return AppendReservedSummaryLabelWorkPair(burst,basis,next,id,field,pendingWork);
            if(AppendReservedSummaryWorkLabelPair(burst,basis,next,id,field) is bool pendingPair)return pendingPair;
            if(reservations.Count==0 && burst.FinancialTextReservations is {Count:2} pair)
            {
                if(burst.Accepted is not [var textPrior] || textPrior.Id!=id || !OwnFinancialRootReceipt(burst,textPrior,recorded:true,out var priorOwn) ||
                    !OwnFinancialRootText(burst,textPrior,priorOwn!) || _scopedEstimateIdentity is not {} pairSource ||
                    !ReferenceEquals(pair.GetValueOrDefault((id,field)).Command,next) ||
                    pair.Values.Count(p=>p.Command.Adapter is SqlEstimateIdentityCommand)!=1 ||
                    pair.Values.First(p=>p.Command.Adapter is SqlEstimateIdentityCommand).Command is not {} identityCommand ||
                    identityCommand.Adapter is not SqlEstimateIdentityCommand pairIdentity ||
                    !series.MatchesIdentityCommandRole(basis.Original,id,pairIdentity))return false;
                bool pairLabelFirst=textPrior.Command.Adapter is SqlEstimateIdentityCommand;
                bool exactTextPair=pairLabelFirst?next.Adapter is SqlSchema32NoteCommand nextNote &&
                    pair.GetValueOrDefault((id,field)).Original is {} original &&
                    series.NoteTargetAfterLabel(basis.Original,pairSource,nextNote,original,pairIdentity,priorOwn!,_scopedSession)==id:
                    ReferenceEquals(next,identityCommand) && textPrior.Command.Adapter is SqlSchema32NoteCommand &&
                    pairIdentity.MatchesCompanyFinancialRootText(pairSource,id,field);
                return exactTextPair && SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(pairSource,textPrior.Command,next,id,
                    identityCommand.Intent.Changes[0].Target.Field,pairLabelFirst,number:false) && FinancialRootReadLeaseCurrent(burst);
            }
            // Exactly two submitted slots; no same-row exception for a third
            // writer. Actual first ACK, immutable label and native map/identity
            // are rechecked before the second command may enter SQL FIFO.
            if(FinancialRootSlotCount(burst)!=2 || burst.Accepted is not [var first] || first.Id!=id ||
                !OwnFinancialRootReceipt(burst,first,recorded:true,out _) || _scopedEstimateIdentity is not {} identity ||
                burst.FinancialTextReservations is not {Count:1} labels || labels.Single().Value.Command is not {} pairLabel ||
                pairLabel.Adapter is not SqlEstimateIdentityCommand text || !series.MatchesIdentityCommandRole(basis.Original,id,text) ||
                reservations is not [var ticket])return false;
            bool labelFirst=first.Command.Adapter is SqlEstimateIdentityCommand;
            bool exact=labelFirst?
                ReferenceEquals(first.Command,pairLabel) && next.Adapter is SqlFinancialGraphCommand number &&
                series.OwnsCommand(number,basis.Original,id,field,ticket) &&
                series.ReservationScope(basis.Original,ticket) is {} pairScope &&
                pairScope.Requests.SequenceEqual(next.DomainScope.Requests) &&
                series.FollowsConfirmedIdentityPrefix(number,identity,first.Command,first.Completion.Result.ScopedResult,_scopedSession):
                ReferenceEquals(next,pairLabel) && CompanyLabelBefore(burst,basis,identity,id) is {} before &&
                text.MatchesCompanyFinancialRootText(identity,id,field,before);
            return exact && SqlEstimateIdentityCommand.SameRootFinancialIdentityScopes(identity,first.Command,next,id,
                pairLabel.Intent.Changes[0].Target.Field,labelFirst) && FinancialRootReadLeaseCurrent(burst);
        }
        var textNext=field is "note" or "cost_note" or "cost_color" or "name" or "unit";
        if(textNext && (latest.ContainsKey(id) || !ReferenceEquals(burst.FinancialTextReservations?.GetValueOrDefault((id,field)).Command,next) ||
            (next.Adapter is SqlEstimateIdentityCommand label?
                _scopedEstimateIdentity is not {} source || !ReferenceEquals(label.Intent,next.Intent) ||
                !label.MatchesCompanyFinancialRootText(source,id,field) || !series.MatchesIdentityOriginal(basis.Original,source,id,field) ||
                !series.MatchesIdentityCommandRole(basis.Original,id,label):
                next.Adapter is not SqlSchema32NoteCommand note || !ReferenceEquals(next.Intent,note.Intent) ||
                series.NoteTarget(basis.Original,note,FinancialNoteOriginals(burst))!=id)))return false;
        var prior=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>(reservations.Count);
        int ordinal=0;
        foreach(var a in burst.Accepted)
        {
            if(a.Command.Intent.OperationId==next.Intent.OperationId || !OwnFinancialRootReceipt(burst,a,recorded:false,out var receipt) ||
                a.Id!=id && !IndependentFinancialRootScopes(basis,a.Command,next))return false;
            if(a.Command.Adapter is SqlFinancialGraphCommand previous)
            {
                if(textNext && a.Id==id || ordinal>=reservations.Count || !series.OwnsCommand(previous,basis.Original,a.Id,a.Field,reservations[ordinal++]) ||
                    !series.OwnsReceipt(previous,receipt!,_scopedSession))return false;
                prior.Add((previous,receipt!));
            }
            else if(a.Id==id || !OwnFinancialRootText(burst,a,receipt!))return false;
        }
        // The numeric writer may have been prepared AFTER a distinct note
        // was admitted. Match its actual footprint to the original sealed
        // reservation and EVERY note, including future FIFO slots.
        if(!textNext && (ordinal>=reservations.Count || next.Adapter is not SqlFinancialGraphCommand command ||
            !series.OwnsCommand(command,basis.Original,id,field,reservations[ordinal]) ||
            !series.FollowsConfirmedPrefix(command,prior,_scopedSession) ||
            burst.FinancialTextReservations is {Count:>0} notes &&
                (series.ReservationScope(basis.Original,reservations[ordinal]) is not {} reservedScope ||
                 !reservedScope.Requests.SequenceEqual(next.DomainScope.Requests) ||
                 notes.Any(n=>n.Key.Id==id || !IndependentFinancialRootScopes(basis,n.Value.Command,next)))))return false;
        // Overlap of this same physical root is serialized by the actual
        // confirmed chain; no different-root scope conflict is waived.
        return FinancialRootReadLeaseCurrent(burst);
    }

    private bool FinancialRootReadLeaseCurrent(ScopedCellBurst burst)=>burst.SupersededOwnRead is not {} lease ||
        InputVisitCurrent(lease) && lease.Count>0 && burst.Accepted.Count>=lease.Count &&
        burst.Accepted.Take(lease.Count).All(a=>OwnFinancialRootReceipt(burst,a,recorded:true,out _));

    private bool CanAppendFinancialRootInputs(ScopedCellBurst burst,SqlWritePreparedCommand next)
    {
        var roots=next.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Field is "price" or "purchase_price" or "qty" or "work_price" or "work_cost" or "work_sell" or "note" or "cost_note" or "name" or "unit").ToArray();
        return roots is [var root] && CanAppendFinancialRootInputs(burst,next,root.Target.Id,root.Target.Field);
    }
}
