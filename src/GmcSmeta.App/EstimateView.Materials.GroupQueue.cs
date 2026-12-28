using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One synchronous BeginningEdit or CellEditEnding call only. Never reuse
    // this probe after dispatch, across edits, or for a different group.
    private sealed class MaterialsGroupPriceProbe(bool captureOperands=false)
    {
        internal readonly bool CaptureOperands=captureOperands;
        internal bool Available;
        internal CostGroupKey? Key;
        internal IReadOnlyDictionary<long,SqlCostGroupOriginal.SummarySupplierMember>? SupplierMembers;
        internal ScopedFinancialBasis? Financial;
        internal bool UsesPrivateOperands;
        internal ScopedCells? Originals;
        internal string? FormulaEditorText;
        internal SqlScopedNumericCell? PhysicalCell;
        internal SqlProcurementFieldOriginal? PhysicalFact;
        internal SqlScopedNumericCell? CompanyPhysicalCell;
        internal bool StandaloneCompanyPhysical;
    }

    // Retain the actual first direct scalar reservation and its existing paint
    // until a real, distinct complete group requests promotion. Not a queue.
    private sealed class MaterialsPhysicalGroupAnchor(CostGroupReservation reservation,MaterialPaintOwner owner,
        MaterialDisplayCell cell,SqlProcurementFieldOriginal? fact)
    {
        internal CostGroupReservation Reservation {get;}=reservation;
        internal MaterialPaintOwner Owner {get;}=owner;
        internal MaterialDisplayCell Cell {get;}=cell;
        internal SqlProcurementFieldOriginal? Fact {get;}=fact;
        internal MaterialsSalePreview? Paint {get;set;}
    }

    private bool? TryStartMaterialsPhysicalGroupScalar(ScopedMaterialsEditor editor,SqlWritePreparedCommand prepared,string input)
    {
        var row=editor.Row;var field=editor.Field;
        if(_scopedCellBurst is not null || _doc.CompanyId is not null || _materialsMode is not ("same" or "sup_same") ||
            !OrdinaryEstimateMoneyOwner || _estimate is not {Locked:false} document || !ScopedEstimateReady(document) ||
            _scopedCursor is not {IsPartial:false} floor || _scopedEstimateIdentity is not {} identity ||
            !ReferenceEquals(_scopedIdentityCursor,floor) || _scopedMaterialsCursor is not {} cursor || !ReferenceEquals(editor.Cursor,cursor) ||
            !cursor.IsSameCompletedCheckpoint(floor) || _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            _materialsData is not {Locked:false} data || !ReferenceEquals(editor.Snapshot,data) ||
            !ReferenceEquals(editor.Originals,_scopedMaterialsCells) || !ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) ||
            MaterialsGrid is not {} grid || !GridSelectionScope.IsCurrentRow(grid,row) || MaterialsGroupKey(row,_materialsMode) is not null ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true} ||
            editor.Ids is not [var id] || id!=row.PositionId || row.Source is not {} source ||
            MaterialsGroupPhysicalRate(row,field,cursor,identity) is not {} native ||
            !StableMaterialsSingletonFilter(field,out var positiveWouldAdd) || positiveWouldAdd?.Invoke(source)==true ||
            ExportFilter().NoCost && field=="price" && NumberText.Parse(input) is not >0m ||
            !ScopedQueueIntentCurrent(prepared,editor.Connection,editor.Nonce,floor.ProtocolEpoch))return null;
        var basis=new ScopedCells(new Dictionary<long,SqlNoteWriteBaseline>(),
            new Dictionary<(long,string),SqlScopedNumericCell>{{(id,field),native.Cell}},
            new Dictionary<(long,string),SqlNoteWriteBaseline>());
        var recovery=_cellRecovery.Begin([id],field,input,row.Name);
        var reservation=new CostGroupReservation(null,[id],basis,field,input,row,recovery)
            {Prepared=prepared,FullMembership=[id],ConflictFreePrefix=[]};
        if(!ExactGroupWorkCommand("materials",reservation,prepared,[id]))return null;
        var display=ProjectMaterialsMoney(prepared.Intent.Changes,field,new Dictionary<long,CostMaterialsPosition>{{id,source}},[row],
            prepared,wholePriceGroup:true).GetValueOrDefault(row);
        if(display?.PreparedMoneyBatch is not {} batch)return null; // original standalone on no optional paint proof
        var cell=field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Cost;
        batch.NativeWriter=prepared;batch.Scalar=cell;
        var paintOwner=new MaterialPaintOwner(editor.Visit,editor.Contract,editor.Nonce,data);
        var mode=_materialsMode;var order=_materialsOrderVersion;var load=_materialsLoadVersion;var items=grid.ItemsSource;
        var filter=ExportFilter();var sort=_materialsSort;var seen=_materialsFeedObserved;var kinds=_materialsFeedKinds;
        bool Owner()=>paintOwner.Current(this) && OrdinaryEstimateMoneyOwner && mode==_materialsMode && sort==_materialsSort && filter==ExportFilter() &&
            editor.Session==_scopedSession && editor.Connection==_sqlConnectionString && ReferenceEquals(document,_estimate) &&
            ReferenceEquals(floor,_scopedCursor) && ReferenceEquals(identity,_scopedEstimateIdentity) && ReferenceEquals(floor,_scopedIdentityCursor) &&
            ReferenceEquals(cursor,_scopedMaterialsCursor) && ReferenceEquals(seen,_materialsFeedObserved) && ReferenceEquals(kinds,_materialsFeedKinds) &&
            ReferenceEquals(editor.Originals,_scopedMaterialsCells) && ReferenceEquals(editor.InvoiceFactBasis,_scopedMaterialsInvoiceFact) &&
            _materialsRevision==_serverRevision && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            order==_materialsOrderVersion && load==_materialsLoadVersion && ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(row.Source,source) && GridSelectionScope.IsCurrentRow(grid,row) && MaterialsGroupKey(row,mode) is null &&
            MaterialsGroupPhysicalRate(row,field,cursor,identity) is {} current && ReferenceEquals(current.Cell,native.Cell) && ReferenceEquals(current.Fact,native.Fact);
        if(!Owner())return null;
        var anchor=new MaterialsPhysicalGroupAnchor(reservation,paintOwner,cell,native.Fact);
        var burst=new ScopedCellBurst(document,floor,editor.Nonce,editor.Connection,null)
            {CostTabOwner=Owner,CanProjectEstimateMoney=false,MaterialsPhysicalAnchor=anchor};
        if(EnqueueScopedBurstInput(burst,id,field,input,"Материалы: "+row.Name,prepared,()=>
        {
            var settle=BeginMaterialsCellDisplay(editor,cell==MaterialDisplayCell.Sale?display.PriceText:display.CostText,cell,display);
            if(settle is not null)anchor.Paint=_materialsSalePreviews.GetValueOrDefault((row,cell));
            return settle;
        },CaptureCostGridIdleRow(grid,row,Owner),preparedRecovery:recovery))return true;
        const string failure="Цена Материалов не отправлена; исходные данные изменились.";
        _cellRecovery.RecordFailure(recovery,false,failure);SetStatus(failure,true);ScheduleCellRecoveryReport();return false;
    }

    // The exact one actual positive receipt remains valid for mandatory
    // native readback even if the user has left the Materials tab.
    private ScopedCellInput? ExactSoleMaterialsPhysicalInput(ScopedCellBurst burst,bool confirmed)
    {
        if(burst.MaterialsPhysicalAnchor is not {} anchor || burst is not
            {GroupLane:null,Arrival:null,CompanyRows:null,StageSnapshot:null,PurchasePair:null,FinancialRootBasis:null,
                LinkedPriceSeries:null,AddressedPurchaseLane:false,CrossNotesJoined:false,Accepted:[var first],ReadbackFailure:null} ||
            !ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            burst.Nonce!=_scopedReadNonce || burst.Connection!=_sqlConnectionString || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            _serverConflict || _scopedUnresolved is not null || _saveError is not null || !burst.Preparation.IsCompletedSuccessfully ||
            !ReferenceEquals(first.Command,anchor.Reservation.Prepared) || !ReferenceEquals(first.Recovery,anchor.Reservation.Recovery) ||
            first.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true} ||
            !ScopedQueueIntentCurrent(first.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) || !PendingOrConfirmedPrice(first) ||
            (confirmed || first.Completion.IsCompleted) && !OwnCellReceipt(burst,first))return null;
        if(confirmed && (burst.Running || burst.Next!=1 || burst.Pending.Count!=0 || !_saveAwaitingReadback || _scopedWritePending ||
            ScopedQueuePending!=0 || System.Threading.Volatile.Read(ref _pendingWrites)!=0 || _scopedConfirmedReadback is not null ||
            _scopedStageReadbacks.Count!=0 || _scopedCellReadbacks.Count!=1 || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch))return null;
        return first;
    }

    private (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? CaptureSoleMaterialsPhysicalReadback()
    {
        if(_scopedCellBurst is not {} burst)return null;
        if(ExactSoleMaterialsPhysicalInput(burst,confirmed:true) is {} first)return (first.Command,first.ConfirmedReceipt!,true);
        // ReconcileScopedFinancialAsync may have positively recovered the
        // original journal receipt after an uncertain worker completion.
        // This is ONLY mandatory native readback, not a promotion authority.
        if(!_serverConflict || _scopedUnresolved is not null || _saveError is not null || !_saveAwaitingReadback ||
            _scopedWritePending || ScopedQueuePending!=0 || System.Threading.Volatile.Read(ref _pendingWrites)!=0 ||
            _scopedConfirmedReadback is not null || _scopedStageReadbacks.Count!=0 || _scopedCellReadbacks.Count!=1 ||
            _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            burst is not {GroupLane:null,Running:false,Accepted:[var recovered],Next:1,MaterialsPhysicalAnchor:{} anchor} ||
            burst.Pending.Count!=0 || !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            burst.Nonce!=_scopedReadNonce || burst.Connection!=_sqlConnectionString || !GroupWorkMatches(anchor.Reservation,recovered) ||
            recovered.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentMaterialsLaneScalar:true} ||
            !ScopedQueueIntentCurrent(recovered.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch))return null;
        var held=_scopedCellReadbacks.Values.Single();var receipt=held.Receipt;var intent=recovered.Command.Intent;
        return ReferenceEquals(held.Adapter,recovered.Command.Adapter) && receipt.GeneratedIdentity is null &&
            receipt.ClientSessionId==_scopedSession && receipt.OperationId==intent.OperationId && receipt.RequestFingerprint==intent.RequestFingerprint &&
            receipt.Changes.SequenceEqual(intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                ? (recovered.Command,receipt,true):null;
    }

    private MaterialsPhysicalGroupAnchor? MaterialsGroupScalarPrefix(ScopedCellBurst burst,bool confirmed=false)
    {
        if(ExactSoleMaterialsPhysicalInput(burst,confirmed) is not {} first || burst.MaterialsPhysicalAnchor is not {} anchor ||
            anchor.Reservation.Row is not MaterialsRow row || first.PricePreview is null || anchor.Paint is not {Uncertain:false,Batch:{} batch} paint ||
            !ReferenceEquals(batch.NativeWriter,first.Command) || !ReferenceEquals(batch.Inputs,first.Command.Intent.Changes) ||
            !ReferenceEquals(paint,_materialsSalePreviews.GetValueOrDefault((row,anchor.Cell))) || paint.GroupDraft is not null ||
            !anchor.Owner.Current(this) || burst.CostTabOwner?.Invoke()!=true ||
            !ExactGroupWorkCommand("materials",anchor.Reservation,first.Command,[first.Id]))return null;
        return anchor;
    }

    private bool ExactMaterialsGroupPromotionPrefix(ScopedCellBurst burst)=>MaterialsGroupScalarPrefix(burst,confirmed:true) is not null;
    private bool CanContinueMaterialsGroupPromotion(ScopedCellBurst burst)=>
        _inputReadback is {Mode:"materials",Count:1} lease && ReferenceEquals(lease.Burst,burst) && InputVisitCurrent(lease) &&
        CanContinueInputReadback(lease.Request,lease.Read,burst) && ExactMaterialsGroupPromotionPrefix(burst);

    // Header labels ("Поставщик не указан", etc.) are not group keys.
    // The ordinal branch key comes from the mounted supplier header itself.
    private static CostGroupKey? MaterialsGroupKey(MaterialsRow row,string mode)
    {
        if(row is not {IsSystemHeader:false,IsSub:false,IsWork:false})return null;
        var (name,unit)=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        // The same-mode projection uses a physical row for a cohort of one.
        // An expanded physical member has a parent group and is not a selector.
        if(mode=="same" && row.Parent is null && (row.IsGroup || row is
            {PositionId:>0,HasChildren:false,Source:{ParentId:null,Work:false,IsAreaSummary:false}}))
            return new(SqlCostGroupMode.Same,0,name,unit);
        if(!row.IsGroup)return null;
        if(mode=="sup_same" && row.Parent is {IsGroup:true,IsSystemHeader:true,SupplierBranch:{ } supplier})
            return new(SqlCostGroupMode.SupplierSame,0,name,unit,supplier);
        return null;
    }

    private static long[] MaterialsGroupMemberIds(MaterialsRow row)=>row.IsGroup?row.MemberIds:[row.PositionId];

    private static SqlCostGroupOriginal.SummarySupplierMember? GroupSupplierMember(CostMaterialsPosition source,string supplier)
    {
        if(source.NativeCostValues is not {SupplierKnown:true} costs || source.NativeProcurementId is <=0 ||
            (supplier.Length==0 ? costs.SupplierId is not null : source.NativeProcurementId is not >0 || costs.SupplierId is not >0))
            return null;
        return new(source.NativeProcurementId,costs.SupplierId);
    }

    // The displayed "Без цены" flag depends only on retail, so planning
    // cost is independent. "Без закупа" also depends on retail being nonzero:
    // a strictly positive retail must not reveal a previously hidden member.
    private bool StableMaterialsSingletonFilter(string field,out Predicate<CostMaterialsPosition>? positiveWouldAdd)
    {
        positiveWouldAdd=null;
        var filter=ExportFilter();
        if(filter.NoPrice && field=="price" || filter.NoCost && field=="purchase_price")return false;
        if(filter.NoCost)
        {
            var matches=MaterialsVisibleRows.OpeningNativeFilter(_materialsLabels,filter.Query,filter.NoCost,filter.NoPrice,filter.SystemId);
            positiveWouldAdd=source=>source.Price==0m && matches(source with {Price=1m});
        }
        return true;
    }

    // Same has already folded every top root before the display filter. Its
    // parentless physical row is the actual singleton, not a virtual selector.
    private bool MaterialsSameSingletonCurrent(MaterialsRow row,CostMaterialsData data)=>
        !row.IsGroup && MaterialsGroupKey(row,_materialsMode) is {Mode:SqlCostGroupMode.Same} &&
        _materialsOrderedPublished is {Mode:"same"} ordered && ordered.Contract==_contractId &&
        ordered.Sort==_materialsSort && ordered.OrderVersion==_materialsOrderVersion &&
        ReferenceEquals(ordered.Data,data) && ReferenceEquals(ordered.Counts.Source,data.Positions) &&
        ReferenceEquals(ordered.Rows,_materialsBuilt) && ReferenceEquals(_materialsCachedPositions,data.Positions) &&
        _materialsVisibleRows.ContainsReference(_materialsBuilt,row) &&
        _materialsById.TryGetValue(row.PositionId,out var singleton) && ReferenceEquals(row.Source,singleton);

    // Only the already mounted, complete Same singleton may borrow the
    // company's existing material group lane for quantity. The aggregate
    // itself stays derived; this is never a group-only numeric operand.
    private bool CompanyMaterialsGroupQuantityCandidate(MaterialsRow row,string field) =>
        field=="qty" && _doc.CompanyId is >0 && _materialsMode=="same" &&
        _scopedCellBurst?.GroupLane is {Mode:"materials",CompanyBasis:not null} &&
        _materialsData is {} data && MaterialsSameSingletonCurrent(row,data);

    private static MaterialDisplayCell MaterialsGroupScalarCell(string field) => field switch
    {
        "price"=>MaterialDisplayCell.Sale,
        "purchase_price"=>MaterialDisplayCell.Cost,
        "qty"=>MaterialDisplayCell.Quantity,
        _=>throw new ArgumentOutOfRangeException(nameof(field))
    };

    private (MaterialsRow Row,MaterialsSalePreview Paint,MaterialDisplayCell Cell)? CompanyMaterialsScalarPaint(
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket,ScopedCellInput accepted)
    {
        if(ticket.Field is not ("price" or "purchase_price" or "qty") || _materialsData is not {} data ||
            _scopedMaterialsFinancial is not {} financial || MaterialsGrid is not {} grid ||
            !FinancialRootScalarNativeReady(ticket.Position,financial,ticket.Field))return null;
        var cell=MaterialsGroupScalarCell(ticket.Field);
        var paints=_materialsSalePreviews.Where(p=>p.Key.Scalar==cell && p.Key.Row.PositionId==ticket.Position &&
            ReferenceEquals(p.Value.Batch?.RootReservation,ticket)).Take(2).ToArray();
        if(paints is not [var owned] || owned.Value is not {Uncertain:false,SupersededFinancial:false,GroupDraft:null,Batch:{} batch} paint ||
            paint.Visit!=_materialsFeedVisit || !ReferenceEquals(paint.Snapshot,data) ||
            !ReferenceEquals(batch.NativeWriter,accepted.Command) || !ReferenceEquals(batch.Inputs,accepted.Command.Intent.Changes) ||
            batch.Before.Count!=1 || batch.After.Count!=1 || batch.RootDisplay is not {} displayed ||
            owned.Key.Row is not {Source:{} source} row || !MaterialsSameSingletonCurrent(row,data) ||
            !ReferenceEquals(batch.Before.GetValueOrDefault(ticket.Position),source) ||
            !GridSelectionScope.IsCurrentRow(grid,row) || !row.OwnsFinancialRootPaint(cell,paint.Token,paint.SettledAfter!=long.MaxValue,displayed))return null;
        // A quantity has the same money token plus its existing quantity
        // presentation token. Promotion must retain both actual callbacks.
        if(ticket.Field=="qty" &&
            (!QuantityPreviews.TryGetValue(row,out var quantity) || !_costTabPreviews.TryGetValue(quantity,out var pinned) ||
             !ReferenceEquals(pinned.Row,row) || pinned.DisplayProperty!=nameof(MaterialsRow.PreviewQtyText) ||
             !quantity.OwnsPaint(pinned.Edit,paint.SettledAfter!=long.MaxValue) || row.PreviewQtyText!=displayed.QtyText))return null;
        return (row,paint,cell);
    }

    // Reverse promotion is merely an editor offer until a genuine complete
    // Same group reserves. The existing actual scalar preview and accepted
    // native graph command remain on their original FIFO until that instant.
    private CostGroupReservation[]? CompanyMaterialsGroupPromotion(ScopedCellBurst burst,ScopedFinancialBasis financial,
        MaterialsRow row,string? field,bool readingOwn=false,bool checkedLease=false)
    {
        if(field is not ("price" or "purchase_price") || _materialsMode!="same" || _visibleEstimateMode!="materials" ||
            !row.IsGroup || MaterialsGroupKey(row,_materialsMode) is not {Mode:SqlCostGroupMode.Same} key ||
            MaterialsGrid is not {} grid || !GridSelectionScope.IsCurrentRow(grid,row) || _materialsData is not {} data ||
            _materialsOrderedPublished is not {Mode:"same"} published || !ReferenceEquals(published.Data,data) ||
            !ReferenceEquals(published.Rows,_materialsBuilt) || !ReferenceEquals(financial,MaterialsGroupFinancialBasis()) ||
            _scopedMaterialsCells is not {} cells || _materialsFilterDeferred || _materialsSearchDirty ||
            _materialsLoading || _materialsBusy || _materialsProjection.IsPending || _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending ||
            CompanyFinancialScalarPrefix(burst,financial,"materials",cells,readingOwn||!burst.Running,
                (ticket,accepted)=>CompanyMaterialsScalarPaint(ticket,accepted)?.Row) is not {} prior ||
            row.MemberIds.Length is <2 || row.MemberIds.Length>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers-prior.Length ||
            prior.Length>=SqlWriteQueueMode.MaxPendingCommands)return null;
        var ids=row.MemberIds.ToHashSet();
        if(ids.Count!=row.MemberIds.Length || prior.Any(r=>r.Row is not MaterialsRow physical ||
            MaterialsGroupKey(physical,_materialsMode)==key || ids.Contains(r.MemberIds[0])))return null;
        return CompanyFinancialGroupPromotionCurrent(burst,"materials",readingOwn,checkedLease)?prior:null;
    }

    // Only the supplier-group selector owns procurement/supplier membership.
    // A regular same-name/unit group still edits prices across suppliers.
    private bool MaterialsGroupPriceAvailable(MaterialsRow row,string field,MaterialsGroupPriceProbe? probe=null,bool readingOwn=false)
    {
        // A collapsed Materials aggregate represents ALL its native members,
        // including hidden children. Price-induced visibility is not selector
        // membership. Keep the mounted confirmed filter/index during the FIFO
        // preview; PublishMaterialsRows reapplies it to the actual SQL snapshot.
        // Physical singleton admission retains its existing narrower filter rule.
        Predicate<CostMaterialsPosition>? positiveWouldAdd=null;
        var projectedKey=MaterialsGroupKey(row,_materialsMode);
        var mayUsePhysical=_doc.CompanyId is null && _materialsMode is ("same" or "sup_same") &&
            row is {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false} &&
            _scopedCellBurst?.GroupLane is {Mode:"materials"} actualGroupLane &&
            actualGroupLane.Reservations.Any(r=>r.Key is not null && r.Row is MaterialsRow {IsGroup:true}) &&
            projectedKey is null;
        var companyQuantity=CompanyMaterialsGroupQuantityCandidate(row,field);
        if(field is not ("price" or "purchase_price") && !companyQuantity || projectedKey is null && !mayUsePhysical ||
            !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible ||
            _materialsLoading || _materialsBusy || _materialsSearchDirty || _materialsFilterDeferred ||
            _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            !row.IsGroup && !StableMaterialsSingletonFilter(field,out positiveWouldAdd) ||
            _estimate is not { } document || _materialsData is not {Locked:false} data ||
            _materialsRevision!=_serverRevision || _scopedMaterialsCursor is not {IsPartial:false} cursor ||
            _scopedCursor is not {IsPartial:false} parent || _scopedCells is null || !cursor.IsSameCompletedCheckpoint(parent) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            _materialsFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            !ReferenceEquals(_scopedIdentityCursor,parent) ||
            _scopedEstimateIdentity is not {EstimateCells:true} identity || identity.Owner!=_scopedStructureIdentity ||
            identity.Owner.CompanyId!=_doc.CompanyId || !GridSelectionScope.IsCurrentRow(MaterialsGrid,row))return false;
        var physical=mayUsePhysical?MaterialsGroupPhysicalRate(row,field,cursor,identity):null;
        var key=physical is not null?null:projectedKey;
        if(key is null && physical is null)return false;
        var ids=MaterialsGroupMemberIds(row);
        // The current complete ordered same projection has already grouped all
        // top roots before any visibility filter. Its sole parentless physical
        // row represents exactly one member. Sparse ordered patches preserve
        // every grouping key, owner and position; do not regroup on the UI.
        if(ids.Length<(row.IsGroup?2:1) || ids.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            !row.IsGroup && physical is null && !MaterialsSameSingletonCurrent(row,data))return false;
        var company=physical is null?MaterialsGroupFinancialBasis():null;
        if(_doc.CompanyId is not null && company is null)return false;
        bool mixedCompany=false;
        if(_scopedCellBurst is { } burst)
        {
            if(burst.GroupLane is null)
            {
                // Opening A is only an offer; nobody mutates the actual
                // preceding standalone B slot until this full group reserves.
                if(_doc.CompanyId is >0 && company is not null)
                {
                    if(row.IsGroup ? CompanyMaterialsGroupPromotion(burst,company,row,field,readingOwn) is null :
                        !ReferenceEquals(burst.FinancialRootBasis,company) || !FinancialRootAvailable(row.PositionId,"materials",company,field))return false;
                }
                else if(!row.IsGroup || key is null || MaterialsGroupScalarPrefix(burst,confirmed:readingOwn || !burst.Running) is not {} prior ||
                    ids.Contains(prior.Reservation.MemberIds[0]) || ids.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-1 ||
                    !(readingOwn?CanContinueMaterialsGroupPromotion(burst):ScopedCellBurstCurrent(burst,"materials") &&
                        (burst.Running || _saveAwaitingReadback && !_scopedWritePending && ScopedQueuePending==0)))return false;
            }
            else
            {
                if(burst.GroupLane is not {Mode:"materials"} lane || !CostGroupLaneAvailable(burst,"materials",readingOwn) ||
                    lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands)return false;
                var cohort=key is null?Array.Empty<CostGroupReservation>():lane.Reservations.Where(r=>r.Key==key).ToArray();
                mixedCompany=lane.Reservations.Any(r=>r.FinancialReservation is not null);
                if(mixedCompany && (!ReferenceEquals(lane.CompanyBasis,company) || key is not {Mode:SqlCostGroupMode.Same} || cohort.Length!=0 ||
                    ids.Length>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers-lane.Members.Count))return false;
                if(cohort.Length==0 ? ids.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count || ids.Any(lane.Members.Contains) ||
                    physical is not null && ids.Any(lane.FullMembers.Contains) :
                    !SerialMaterialCohort(cohort,key,ids,row,field,displayOrder:true))return false;
            }
        }
        else if(!ScopedEstimateReady(document))return false;
        bool standaloneCompany=_scopedCellBurst is null || _scopedCellBurst is {GroupLane:null,FinancialRootBasis:{} scalarBasis} && ReferenceEquals(scalarBasis,company);
        if(_doc.CompanyId is >0 && !row.IsGroup && company is not null && key is {Mode:SqlCostGroupMode.Same} && ids is [var physicalId] &&
            row.Source is {} physicalSource && positiveWouldAdd?.Invoke(physicalSource)!=true &&
            (standaloneCompany ? FinancialRootAvailable(physicalId,"materials",company,field) :
                _scopedCellBurst is {} companyBurst && CompanyCostGroupScalarLaneAvailable(companyBurst,"materials",company,physicalId,field,readingOwn)) &&
            CompanyMaterialsGroupPhysicalNative(row,field,cursor,company,scalarLane:standaloneCompany) is {} actual)
        {
            if(probe is not null)
            {
                probe.Available=true;probe.Key=key;probe.Financial=company;probe.UsesPrivateOperands=true;
                probe.CompanyPhysicalCell=actual;probe.StandaloneCompanyPhysical=standaloneCompany;
                probe.FormulaEditorText=SqlScopedNumericCell.DisplayEvidence(actual.Value,actual.FormulaEvidence);
                if(probe.CaptureOperands)
                {
                    // Preserve the already existing exact pure-group clear
                    // route for a NULL plan. The native graph scalar has no
                    // NULL reservation yet; never manufacture one.
                    var old=companyQuantity?null:MaterialsGroupNativeNumber(identity,company,physicalSource,field);
                    var fallback=!mixedCompany && old is {GroupMaterialPriceOnly:true} &&
                        SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(old)?old:actual;
                    probe.Originals=new(new Dictionary<long,SqlNoteWriteBaseline>(),
                        new Dictionary<(long,string),SqlScopedNumericCell>{{(physicalId,field),fallback}},
                        new Dictionary<(long,string),SqlNoteWriteBaseline>());
                }
            }
            return true;
        }
        // Quantity has no one-member selector fallback. The actual native
        // financial reservation above is its only admissible group-lane role.
        if(companyQuantity)return false;
        // A mixed company lane must never append a former one-member group
        // adapter in lieu of an actual addressed physical reservation.
        if(!row.IsGroup && (mixedCompany || _scopedCellBurst?.FinancialRootBasis is not null))return false;
        if(physical is {} scalar)
        {
            if(probe is not null)
            {
                probe.Available=true;probe.PhysicalCell=scalar.Cell;probe.PhysicalFact=scalar.Fact;
                if(probe.CaptureOperands)probe.Originals=new(new Dictionary<long,SqlNoteWriteBaseline>(),
                    new Dictionary<(long,string),SqlScopedNumericCell>{{(row.PositionId,field),scalar.Cell}},
                    new Dictionary<(long,string),SqlNoteWriteBaseline>());
            }
            return true;
        }
        if(key is null)return false;
        // A reserved same-cohort price/plan is serialized against its own
        // exact predecessor; native formulas and supplier/fact guards still apply.
        var numbers=company is not null && probe?.CaptureOperands==true
            ? new Dictionary<(long,string),SqlScopedNumericCell>(ids.Length) : null;
        var supplierMembers=key.Mode==SqlCostGroupMode.SupplierSame && probe?.CaptureOperands==true
            ? new Dictionary<long,SqlCostGroupOriginal.SummarySupplierMember>(ids.Length):null;
        bool privateOperands=_doc.CompanyId is >0;
        List<SqlScopedNumericCell>? storedFormulaCells=null;
        var groupFormula=new UniformMaterialGroupFormula();
        foreach(var id in ids)
        {
            if(id<=0 || !_materialsById.TryGetValue(id,out var source) || !key.Matches(source.SystemId,source.Name,source.Unit,source.Supplier) ||
                positiveWouldAdd?.Invoke(source)==true ||
                MaterialsGroupNativeNumber(identity,company,source,field) is not {} native ||
                numbers is not null && !numbers.TryAdd((id,field),native))return false;
            if(key.Mode==SqlCostGroupMode.SupplierSame &&
                (GroupSupplierMember(source,key.Supplier!) is not {} member ||
                 supplierMembers is not null && !supplierMembers.TryAdd(id,member)))return false;
            if(native.FormulaEvidence.Value is null)
            {
                if(!SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(native))return false;
            }
            else (storedFormulaCells??=[]).Add(native);
            if(probe?.CaptureOperands==true)groupFormula.Add(native.Value,native.FormulaEvidence);
            privateOperands|=native.GroupMaterialPriceOnly;
        }
        if(storedFormulaCells is not null && !SqlPurchasePriceKeyCommand.AreOrderedSummaryMaterialOriginals(storedFormulaCells))return false;
        if(probe is not null)
        {
            probe.Available=true;
            probe.FormulaEditorText=groupFormula.Text;
            probe.Key=key;
            probe.SupplierMembers=supplierMembers;
            probe.UsesPrivateOperands=privateOperands;
            probe.Financial=privateOperands?company:null;
            if(privateOperands && numbers is not null)probe.Originals=new(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
                new Dictionary<(long,string),SqlNoteWriteBaseline>());
        }
        return true;
    }

    // Pin the actual ordinary Materials scalar, not a one-member selector.
    // The full group and immutable display owner are proved by its caller.
    private SqlScopedNumericCell? CompanyMaterialsGroupPhysicalNative(MaterialsRow row,string field,
        SqlWriteFeedCursor cursor,ScopedFinancialBasis company,bool scalarLane=false)
    {
        if(MaterialsFinancialRootOperand(row,field,cursor,groupScalar:true,scalarLane:scalarLane) is not {} native ||
            !ReferenceEquals(native.Financial,company) || FinancialRootOperand(native.Original,field) is not {} raw ||
            row.Source is not {} source || source.NativeSaleValues?.MatchesSaleBefore(field,raw)!=true ||
            source.NativeCostValues?.MatchesBefore(field,raw)!=true)return null;
        try
        {
            var numeric=field switch
            {
                "qty"=>SqlPositionNumericField.Quantity,
                "price"=>SqlPositionNumericField.SalePrice,
                "purchase_price"=>SqlPositionNumericField.PurchasePrice,
                _=>throw new ArgumentException("Expected a physical numeric field.")
            };
            var current=scalarLane?native.Previous?.After??native.Original:native.Original;
            return FinancialRootOperand(current,field) is {} amount ?
                new(current.Plan.Identity,numeric,amount,SqlFormulaKeyEvidence.Read(current.Plan.Formulas,field)):null;
        }
        catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or SqlWriteDependencyException or OverflowException)
        {return null;}
    }

    private static bool SameCompanyMaterialsPhysicalNumber(SqlScopedNumericCell left,SqlScopedNumericCell right)=>
        !left.GroupMaterialPriceOnly && !right.GroupMaterialPriceOnly && left.Field==right.Field &&
        SqlPlainPositionRead.SameIdentity(left.Identity,right.Identity) && left.Value.Equals(right.Value) &&
        left.FormulaEvidence.Equals(right.FormulaEvidence);

    // A real physical root never borrows the private group-only map. Use the
    // exact existing direct scalar original and, when present, its own typed
    // invoice role. The current native row/owner still prove every dependency.
    private (SqlScopedNumericCell Cell,SqlProcurementFieldOriginal? Fact)? MaterialsGroupPhysicalRate(MaterialsRow row,string field,
        SqlWriteFeedCursor cursor,SqlEstimateIdentityOriginal identity)
    {
        if(_doc.CompanyId is not null || field is not ("price" or "purchase_price") || !OrdinaryEstimateMoneyOwner ||
            row is not {IsGroup:false,IsSub:false,IsSystemHeader:false,HasChildren:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false} source} || row.PositionId!=source.Id ||
            !_materialsById.TryGetValue(source.Id,out var displayed) || !ReferenceEquals(displayed,source) ||
            !identity.Rows.TryGetValue(source.Id,out var nativeRow) || identity.HasChildren(source.Id) ||
            nativeRow is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} || SqlEstimateIdentityOriginal.Summary(nativeRow) ||
            field=="purchase_price" && source.Fact is not null)return null;
        SqlScopedNumericCell cell;SqlProcurementFieldOriginal? fact=null;
        if(source.NativeProcurementId is >0)
        {
            if(ScopedExistingMaterialsPrice(row,field,cursor) is not {} direct ||
                direct.Fact.ProcurementId!=source.NativeProcurementId || !SqlPlainPositionRead.SameIdentity(direct.Cell.Identity,direct.Fact.Identity))return null;
            cell=direct.Cell;fact=direct.Fact;
        }
        else
        {
            if(source.NativeProcurementId is not null || source.Fact is not null ||
                _scopedMaterialsCells?.Numbers.TryGetValue((source.Id,field),out var vacant)!=true ||
                !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,vacant))return null;
            cell=vacant;
        }
        var owner=cell.Identity;
        return !cell.GroupMaterialPriceOnly && cell.FormulaEvidence.Value is null &&
            SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(cell) && SqlPositionNumericPolicy.Column(cell.Field)==field &&
            owner is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false,NumericOwner:null} &&
            cell.PositionId==source.Id && cell.ContractId==_contractId && owner.ObjectId==_objectId && owner.SystemId==source.SystemId &&
            owner.ProtocolEpoch==cursor.ProtocolEpoch && (owner.Name.Value as string??"")==source.Name &&
            (owner.Unit.Value as string??"")==source.Unit && nativeRow.Catalog.Equals(owner.CatalogId) &&
            source.NativeSaleValues?.MatchesSaleBefore(field,cell.Value)==true && source.NativeCostValues is {} costs &&
            costs.MatchesBefore(field,cell.Value) && (fact is null || costs.MatchesBefore("cost_price",fact.Value)) ? (cell,fact):null;
    }

    private ScopedFinancialBasis? MaterialsGroupFinancialBasis()
    {
        if(_scopedMaterialsFinancial is not {} financial)return null;
        if(_doc.CompanyId is >0 && FinancialRootBasisCurrent(financial,"materials"))return financial;
        // A NULL company, or a company with invoice facts on every root, has
        // no independent financial-root series. The group-only native reader
        // owns separate literal operands; verify its exact parent publication
        // without granting any financial-root/individual-cell access.
        return OrdinaryEstimateMoneyOwner && financial.GroupPrices is {Count:>0} &&
            _scopedCursor is {IsPartial:false} floor && _scopedEstimateIdentity is {EstimateCells:true} identity &&
            ReferenceEquals(_scopedIdentityCursor,floor) && identity.Nonce==_scopedReadNonce &&
            identity.Owner==financial.Original.Identity && identity.Owner.ContractId==_contractId &&
            identity.Owner.CompanyId==_doc.CompanyId && identity.Owner.ObjectId==_objectId &&
            (_doc.CompanyId is null || SqlNoteWriteBaseline.IsIndependentNumericOwner(identity.Owner)) &&
            financial.Original.FixtureNonce==_scopedReadNonce &&
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true &&
            financial.Cursor.IsSameCompletedCheckpoint(floor) &&
            FinancialBasisCurrent(financial,_scopedMaterialsCursor) &&
            _scopedEstimateFinancial is {} parent && FinancialBasisCurrent(parent,floor) &&
            parent.Original.Identity==financial.Original.Identity &&
            parent.Original.FixtureNonce==financial.Original.FixtureNonce &&
            financial.Original.SummaryLink is null && parent.Original.SummaryLink is null &&
            financial.Original.Graph is {HasOtherContract:false} tabGraph && tabGraph.OwnerId==_contractId &&
            parent.Original.Graph is {HasOtherContract:false} parentGraph && parentGraph.OwnerId==_contractId &&
            tabGraph.Cells.TryGetValue(new(SqlWriteEntity.Object,_objectId,"archived"),out var archived) && archived.MatchesNative(false) &&
            parentGraph.Cells.TryGetValue(new(SqlWriteEntity.Object,_objectId,"archived"),out var parentArchived) &&
            parentArchived.MatchesNative(false)?financial:null;
    }

    private SqlScopedNumericCell? MaterialsGroupNativeNumber(SqlEstimateIdentityOriginal identity,
        ScopedFinancialBasis? company,CostMaterialsPosition source,string field)
    {
        var id=source.Id;
        if(source is not {ParentId:null,Work:false,IsAreaSummary:false} ||
            (field=="purchase_price" && source.Fact.HasValue) ||
            identity.HasChildren(id) || !identity.Rows.TryGetValue(id,out var row) ||
            row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} ||
            SqlEstimateIdentityOriginal.Summary(row))return null;
        if(_doc.CompanyId is null && !source.Fact.HasValue && !source.NativeProcurementId.HasValue &&
            _scopedMaterialsCells?.Numbers.TryGetValue((id,field),out var cell)==true &&
            SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,cell))return cell;
        if(company is null || !SameFinancialRootNativeParent(company,id) ||
            source.NativeSaleValues is not {} sale || source.NativeCostValues is not {} cost)return null;
        try
        {
            var cellPrice=company.GroupPrices?.GetValueOrDefault((id,field));
            if(cellPrice is null)
            {
                // Older incremental snapshots can still prove vacant roots from the graph.
                if(_doc.CompanyId is null || source.NativeProcurementId.HasValue || VacantCompanyGroupPrices(company,id) is not {} pair)return null;
                var native=field=="price"?pair.Sale:pair.Plan;
                cellPrice=new(native.Identity,native.Field,native.Price,native.FormulaEvidence){GroupMaterialPriceOnly=true};
            }
            var owner=cellPrice.Identity;
            return cellPrice.ContractId==_contractId && owner.ObjectId==_objectId &&
                owner.ProtocolEpoch==company.Cursor.ProtocolEpoch && owner.SystemId==source.SystemId &&
                cellPrice.PositionId==id && owner.NumericOwner==(_doc.CompanyId is null?null:identity.Owner) &&
                (cellPrice.FormulaEvidence.Value is null || SqlFormulaKeyEvidence.Read(row.Formulas,field).Equals(cellPrice.FormulaEvidence)) &&
                (owner.Name.Value as string??"")==source.Name &&
                (owner.Unit.Value as string??"")==source.Unit && row.Catalog.Equals(owner.CatalogId) &&
                sale.MatchesSaleBefore(field,cellPrice.Value) && cost.MatchesBefore(field,cellPrice.Value) &&
                (field=="price" || cost.MatchesBefore("cost_price",SqlWriteValue.From(null))) ? cellPrice:null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException){return null;}
    }

    private bool? TryQueueCompanyMaterialsGroupPhysical(ScopedMaterialsEditor edit,string input,decimal? value,
        MaterialsGroupPriceProbe? probe,Action? onReserved)
    {
        var row=edit.Row;var field=edit.Field;
        // Match the ordinary quantity editor's existing empty=>zero policy.
        if(field=="qty" && string.IsNullOrWhiteSpace(input))input="0";
        if(edit.GroupCompanyPhysicalCell is not {} pinned || edit.GroupFinancialBasis is not {} financial ||
            financial.FinancialRoots is not {} series || row.IsGroup || edit.Ids is not [var id] || row.PositionId!=id ||
            edit.GroupSingletonSource is not {} source || !ReferenceEquals(row.Source,source) ||
            !MaterialsGroupEditorCurrent(edit) || probe?.CompanyPhysicalCell is not {} current ||
            !ReferenceEquals(probe.Financial,financial) || !SameCompanyMaterialsPhysicalNumber(pinned,current) || MaterialsGrid is not {} grid)return false;
        bool NativeUnchanged()
        {
            try
            {
                var desired=SqlPositionNumericPolicy.Prepare(pinned.Field,pinned.Value,pinned.FormulaEvidence,input);
                return desired.Value.Equals(pinned.Value) && desired.Formula.Equals(pinned.FormulaEvidence) && MaterialsGroupEditorCurrent(edit);
            }
            catch(Exception ex) when(ex is ArgumentException or System.IO.InvalidDataException or OverflowException){return false;}
        }
        bool FinishUnchanged(){try{onReserved?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}return true;}
        if(edit.GroupStandaloneCompanyPhysical)
        {
            if(field=="qty")return false; // ordinary standalone quantity owns its own established entry path
            if(!probe.StandaloneCompanyPhysical || !MaterialsSameSingletonCurrent(row,edit.Snapshot) ||
                _scopedCellBurst is {} scalarBurst && (scalarBurst.GroupLane is not null || !ReferenceEquals(scalarBurst.FinancialRootBasis,financial)) ||
                !FinancialRootAvailable(id,"materials",financial,field) ||
                MaterialsFinancialRootOperand(row,field,edit.Cursor,groupScalar:true,scalarLane:true) is not {} native || !ReferenceEquals(native.Financial,financial))return false;
            if(NativeUnchanged())return FinishUnchanged();
            return TryQueueMaterialsFinancialRoot(edit with {FinancialRoot=native},input,groupedStandalone:true,onReserved:onReserved);
        }
        if(_scopedCellBurst is not {GroupLane:{Mode:"materials",CompanyBasis:{} laneBasis} lane} burst ||
            !ReferenceEquals(laneBasis,financial) || !CompanyCostGroupScalarLaneAvailable(burst,"materials",financial,id,field))return false;
        if(!series.TryProject(financial.Original,id,field,input,null,out var ticket))
        {
            // Use the common native numeric policy for the exact no-op,
            // including formula text and NULL versus numeric zero. Closing
            // this unchanged editor never needs a ticket or Undo entry.
            if(NativeUnchanged() && CompanyCostGroupScalarLaneAvailable(burst,"materials",financial,id,field))return FinishUnchanged();
            // The sole older writer fallback is the explicit NULL plan.
            if(field=="purchase_price" && value is null)return null;
            return false;
        }
        var items=grid.ItemsSource;var order=_materialsOrderVersion;var load=_materialsLoadVersion;
        var sort=_materialsSort;var filter=ExportFilter();var built=_materialsBuilt;
        if(filter.NoCost && field=="price" && value is not >0m)return false;
        bool Owner()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(lane,burst.GroupLane) && lane.Owner() &&
            MaterialsGroupEditorCurrent(edit) && OrdinaryEstimateMoneyOwner && _visibleEstimateMode=="materials" &&
            MaterialsPanel.IsVisible && _materialsMode=="same" && ReferenceEquals(grid,MaterialsGrid) &&
            ReferenceEquals(items,grid.ItemsSource) && ReferenceEquals(built,_materialsBuilt) &&
            order==_materialsOrderVersion && load==_materialsLoadVersion && sort==_materialsSort && filter==ExportFilter() &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            _materialsRevision==_serverRevision && GridSelectionScope.IsCurrentRow(grid,row) &&
            CompanyMaterialsGroupPhysicalNative(row,field,edit.Cursor,financial) is {} actual && SameCompanyMaterialsPhysicalNumber(pinned,actual);
        if(!Owner())return false;
        var originals=new ScopedCells(new Dictionary<long,SqlNoteWriteBaseline>(),
            new Dictionary<(long,string),SqlScopedNumericCell>{{(id,field),pinned}},new Dictionary<(long,string),SqlNoteWriteBaseline>());
        var reservation=new CostGroupReservation(null,[id],originals,field,input,row,_cellRecovery.Begin([id],field,input,row.Name))
            {FinancialBasis=financial,FinancialReservation=ticket};
        var cell=MaterialsGroupScalarCell(field);
        var paintEdit=edit with {GroupPhysicalScalar=true,GroupSelector=null};
        var labels=new MaterialsRow{PositionId=id};
        // Identical scalar arithmetic/row projection to the ordinary Materials
        // writer. The genuine reservation provides its raw immediate value.
        var display=ProjectFinancialRootMaterialMoney([ticket.Change],field,source,labels);
        MaterialsGroupDraft? paint=null;
        return QueueCostGroup(burst,reservation,"Материалы: "+row.Name,Owner,Owner,()=>
        {
            paint=BeginMaterialsGroupDraft(paintEdit,cell,value,reservation,burst);
            if(paint is not null && display is not null)PaintMaterialsGroupCohort(paint,[reservation],display);
            return paint is null?null:paint.RejectAdmission;
        },prepare:null,finishRow:()=>CaptureCostGridIdleRow(grid,row,Owner),onReserved:onReserved,
        companyNumberPaint:(prepared,owns)=>
        {
            if(!owns() || prepared.Adapter is not SqlFinancialGraphCommand graph ||
                !series.OwnsCommand(graph,financial.Original,id,field,ticket))return null;
            if(display?.PreparedMoneyBatch is {} batch)
            {
                display.PreparedMoneyBatch=batch with {Inputs=prepared.Intent.Changes};
                display.PreparedMoneyBatch.NativeWriter=prepared;
            }
            return CompleteMaterialsGroupDraft(paint,display,cell switch
                {MaterialDisplayCell.Quantity=>display?.QtyText??"",MaterialDisplayCell.Sale=>display?.PriceText??"",_=>display?.CostText??""},
                prepared,[graph]);
        });
    }

    private bool? TryQueueMaterialsGroupPrice(ScopedMaterialsEditor edit,string input,MaterialsGroupPriceProbe? probe,Action? onReserved=null)
    {
        var row=edit.Row;
        // A proved same-mode singleton can use the existing group FIFO for
        // constant arithmetic too. Retain the old idle fallback without such proof.
        var available=probe?.Available==true || MaterialsGroupPriceAvailable(row,edit.Field);
        if(!available && !row.IsGroup && NumberText.FormulaText(input) is not null && _scopedCellBurst is null)return null;
        if(!available || SqlServerDatabase.ValidateCellInput(edit.Field,input,out _,out _,out var value) is not null)
            return _scopedCellBurst?.GroupLane is null && edit.GroupOriginals is null && row.IsGroup &&
                edit.GroupSelector?.Mode!=SqlCostGroupMode.SupplierSame?null:false;
        if(edit.Field=="qty" && edit.GroupCompanyPhysicalCell is null)return false;
        if(edit.GroupCompanyPhysicalCell is not null)
        {
            if(edit.GroupStandaloneCompanyPhysical && ExportFilter().NoCost && edit.Field=="price" && value is not >0m)
                return _scopedCellBurst is null?null:false;
            var direct=TryQueueCompanyMaterialsGroupPhysical(edit,input,value,probe,onReserved);
            if(direct is bool accepted)return accepted;
            if(edit.Field=="qty")return false; // never a selector/legacy quantity writer
            // Preserve only the prior exact Same-selector path for idle
            // NULL/formula plan input, or NULL plan in a pure group lane.
            // Never fall back after an actual scalar ticket.
            if(edit.GroupOriginals?.Numbers.GetValueOrDefault((row.PositionId,edit.Field)) is not {GroupMaterialPriceOnly:true} ||
                (edit.GroupStandaloneCompanyPhysical ? _scopedCellBurst is not null || edit.Field!="purchase_price" ||
                    value is not null && NumberText.FormulaText(input) is null : edit.Field!="purchase_price" || value is not null ||
                    _scopedCellBurst?.GroupLane is not {Mode:"materials"} pure || pure.Reservations.Any(r=>r.FinancialReservation is not null)))return false;
        }
        if(!MaterialsGroupEditorCurrent(edit) || (edit.GroupOriginals??edit.Originals) is not { } originals ||
            _estimate is not { } document || _scopedCursor is not { } parent)return false;
        var grid=MaterialsGrid;var items=grid.ItemsSource;
        var order=_materialsOrderVersion;var load=_materialsLoadVersion;var sort=_materialsSort;var filter=ExportFilter();
        var mode=_materialsMode;var physical=edit.GroupPhysicalScalar;
        var key=physical?null:MaterialsGroupKey(row,mode);
        if(physical)
        {
            if(_scopedCellBurst?.GroupLane is not {Mode:"materials"} || NumberText.FormulaText(input) is not null ||
                edit.Ids is not [var scalarId] || scalarId!=row.PositionId || edit.GroupSingletonSource is null ||
                probe?.PhysicalCell is not {} scalar || !ReferenceEquals(scalar,originals.Numbers.GetValueOrDefault((scalarId,edit.Field))) ||
                !ReferenceEquals(probe.PhysicalFact,edit.GroupPhysicalFact))return false;
        }
        else if(key is null || key!=edit.GroupSelector ||
            key.Mode==SqlCostGroupMode.SupplierSame && edit.GroupSupplierMembers is null)return false;
        // The singleton route still requires a positive stable value under
        // the missing-cost filter. A true group owns its full selector and can
        // change visibility; its forecast never mutates the confirmed flags.
        if(!row.IsGroup && filter.NoCost && edit.Field=="price" &&
            (value is not decimal retail || Money.FromDouble((double)retail)==0m))
        {
            if(_scopedCellBurst is null)return null;
            SetStatus("Чтобы обнулить цену, снимите фильтр «Без закупочных цен».",true);
            return false;
        }
        var labels=row.IsGroup?new MaterialsRow {IsGroup=true,MemberIds=row.MemberIds.ToArray()}
            :new MaterialsRow {PositionId=row.PositionId};
        var ids=edit.Ids;var field=edit.Field;var data=edit.Snapshot;
        bool Owner()=>MaterialsGroupEditorCurrent(edit) && OrdinaryEstimateMoneyOwner &&
            (physical ? _scopedEstimateIdentity is {} identity && MaterialsGroupPhysicalRate(row,field,edit.Cursor,identity) is {} scalar &&
                ReferenceEquals(scalar.Cell,originals.Numbers.GetValueOrDefault((row.PositionId,field))) &&
                ReferenceEquals(scalar.Fact,edit.GroupPhysicalFact) :
                edit.GroupFinancialBasis is null ? _doc.CompanyId is null && edit.GroupOriginals is null :
                ReferenceEquals(edit.GroupFinancialBasis,MaterialsGroupFinancialBasis())) &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(parent,_scopedCursor) &&
            _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible && _materialsMode==mode &&
            order==_materialsOrderVersion && load==_materialsLoadVersion && sort==_materialsSort && filter==ExportFilter() &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            _materialsRevision==_serverRevision && GridSelectionScope.IsCurrentRow(grid,row);
        var burst=_scopedCellBurst??new ScopedCellBurst(document,parent,edit.Nonce,edit.Connection,null)
            {GroupLane=new("materials",Owner){CompanyBasis=edit.GroupFinancialBasis is {FinancialRoots:not null} admitted?admitted:null},
                CostTabOwner=Owner,CanProjectEstimateMoney=false};
        var oldOwner=burst.CostTabOwner;var oldReadOwner=burst.CostTabReadOwner;var oldMoney=burst.CanProjectEstimateMoney;
        MaterialsPhysicalGroupAnchor? promoted=null;CostGroupLane? promotedLane=null;
        CompanyFinancialGroupPromotionLease? companyPromotion=null;
        var companyPaints=new List<MaterialsSalePreview>();
        try
        {
        if(burst.GroupLane is null)
        {
            if(physical || !row.IsGroup || key is null || !Owner())return false;
            if(_doc.CompanyId is >0 && edit.GroupFinancialBasis is {} finance)
            {
                if(CompanyMaterialsGroupPromotion(burst,finance,row,field) is not {} prior)return false;
                var retained=new (CostGroupReservation Slot,MaterialsRow Row,MaterialsSalePreview Paint,MaterialDisplayCell Cell)[prior.Length];
                for(int i=0;i<prior.Length;i++)
                {
                    var slot=prior[i];
                    if(slot.FinancialReservation is not {} ticket || CompanyMaterialsScalarPaint(ticket,burst.Accepted[i]) is not {} draft ||
                        !ReferenceEquals(draft.Row,slot.Row))return false;
                    retained[i]=(slot,draft.Row,draft.Paint,draft.Cell);
                }
                companyPromotion=PromoteCompanyFinancialGroup(burst,finance,"materials",Owner,prior);
                if(companyPromotion is null)return false;
                // The original exact scalar paint retains its callback/token.
                // The common group aggregate now owns that very same draft,
                // not a replayed display, receipt or native writer.
                var paintOwner=new MaterialPaintOwner(edit.Visit,edit.Contract,edit.Nonce,data);
                foreach(var draft in retained)
                {
                    draft.Paint.GroupDraft=new MaterialsGroupDraft(this,burst,draft.Slot,draft.Row,draft.Cell,paintOwner,draft.Paint){Admitted=true};
                    companyPaints.Add(draft.Paint);
                }
            }
            else
            {
                if(MaterialsGroupScalarPrefix(burst,confirmed:!burst.Running) is not {} prior ||
                    ids.Contains(prior.Reservation.MemberIds[0]) || prior.Paint is not {} priorPaint)return false;
                promoted=prior;
                promotedLane=new("materials",()=>Owner() && oldOwner?.Invoke()==true);
                promotedLane.Reservations.Add(prior.Reservation);
                promotedLane.Members.UnionWith(prior.Reservation.MemberIds);promotedLane.FullMembers.UnionWith(prior.Reservation.MemberIds);
                burst.GroupLane=promotedLane;burst.CostTabOwner=promotedLane.Owner;burst.CostTabReadOwner=null;burst.CanProjectEstimateMoney=false;
                // Same actual accepted B callback, token, writer and history. Only
                // its private display membership now belongs to the group lane.
                priorPaint.GroupDraft=new MaterialsGroupDraft(this,burst,prior.Reservation,(MaterialsRow)prior.Reservation.Row,prior.Cell,prior.Owner,priorPaint)
                    {Admitted=true};
            }
        }
        var cellType=field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Cost;
        var ordered=SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialInput(field,input);
        if(burst.GroupLane?.Reservations.Any(r=>r.Key==key)==true && !ordered)return false;
        var reservation=new CostGroupReservation(key,ids,originals,field,input,row,_cellRecovery.Begin(ids,field,input,row.Name))
            {OrderedMaterialRate=!physical && ordered,MaterialDisplayMembers=row.IsGroup?edit.GroupDisplayOrder:ids};
        MaterialsGroupDraft? paint=null;
        Action<PendingCellOutcome>? Entered()
        {
            paint=BeginMaterialsGroupDraft(edit,cellType,value,reservation,burst);
            return paint is null?null:paint.RejectAdmission;
        }
        return QueueCostGroup(burst,reservation,"Материалы: "+row.Name,Owner,
            ()=>MaterialsGroupEditorCurrent(edit),Entered,(prior,effective)=>
            {
                var sources=physical?new Dictionary<long,CostMaterialsPosition>{{ids[0],edit.GroupSingletonSource!}}:
                    (key!.Mode==SqlCostGroupMode.SupplierSame
                        ? CostViewGroups.MaterialsSupplierSame.Members(data.Positions,(key.Name,key.Supplier,key.Unit))
                        : CostViewGroups.MaterialsSame.Members(data.Positions,(key.Name,key.Unit))).ToDictionary(p=>p.Id);
                var full=sources.Keys.Order().ToArray();
                if(!full.SequenceEqual(ids))
                    throw new SqlWriteDependencyException("Изменился полный состав группы Материалов.");
                var native=ids.Select(id=>effective.Numbers[(id,field)]).ToArray();
                SqlPurchasePriceKeyCommand command;
                if(physical)
                {
                    command=SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(edit.Nonce,native.Single(),Guid.NewGuid(),edit.Session,input,edit.GroupPhysicalFact);
                    if(!command.IsIndependentMaterialsLaneScalar)throw new SqlWriteDependencyException("Exact independent physical material price required.");
                }
                else
                {
                    var selectorKey=key ?? throw new SqlWriteDependencyException("Missing Materials selector.");
                    var selector=selectorKey.Mode==SqlCostGroupMode.SupplierSame
                        ? SqlCostGroupOriginal.FromOwnedMaterialSupplierSame(native,selectorKey.Name,selectorKey.Unit,selectorKey.Supplier!,edit.GroupSupplierMembers!)
                        : SqlCostGroupOriginal.FromOwnedSummary(native,SqlCostGroupMode.Same,name:selectorKey.Name,unit:selectorKey.Unit);
                    command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(edit.Nonce,native,Guid.NewGuid(),edit.Session,
                        ids.ToDictionary(id=>id,_=>input),Guid.NewGuid(),selector,requireInEstimate:true,independentSummaryMaterialPrice:true);
                    if(!command.MatchesOwnedSummaryNumericSelection(selectorKey.Mode,selectorKey.System,selectorKey.Name,selectorKey.Unit,ids,full,selectorKey.Supplier))
                        throw new SqlWriteDependencyException("Не подтверждён исходный состав группы Материалов.");
                }
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                var cohort=prior.Append(command).ToArray();
                IReadOnlyList<SqlWriteChange>? net=prior.Length==0?prepared.Intent.Changes:SqlPurchasePriceKeyCommand.TryComposeOrderedSummaryPriceChanges(cohort);
                if(net is null)throw new SqlWriteDependencyException("Exact ordered Materials price projection changed.");
                // A formula-only mutation can retain the exact scalar. Build
                // its complete money batch too, without making it a no-op write.
                var whole=physical || prior.Length!=0 || NumberText.FormulaText(input) is not null || native.Any(c=>c.FormulaEvidence.Value is not null);
                var display=ProjectMaterialsMoney(net,field,sources,[labels],prepared,wholePriceGroup:whole).GetValueOrDefault(labels);
                if(display?.PreparedMoneyBatch is {} batch)batch.NativeWriter=prepared;
                var text=MaterialsMerge.PreparedCellText(prepared.Intent.Changes,ids,field);
                return new(prepared,full,current=>!current() || text is null?null:
                    CompleteMaterialsGroupDraft(paint,display,text,prepared,cohort));
            },()=>CaptureCostGridIdleRow(grid,row,Owner),onReserved);
        }
        finally
        {
            if(companyPromotion is not null)
            {
                if(companyPromotion.RollbackNeeded)
                    foreach(var paint in companyPaints)paint.GroupDraft=null;
                companyPromotion.Dispose();
            }
            if(promoted is not null && promotedLane is {Reservations.Count:1} && ReferenceEquals(burst.GroupLane,promotedLane))
            {
                if(promoted.Paint is {} priorPaint)priorPaint.GroupDraft=null;
                burst.GroupLane=null;burst.CostTabOwner=oldOwner;burst.CostTabReadOwner=oldReadOwner;burst.CanProjectEstimateMoney=oldMoney;
            }
        }
    }
}
