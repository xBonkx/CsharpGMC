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
    }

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
        if(field is not ("price" or "purchase_price") || projectedKey is null && !mayUsePhysical ||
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
            !row.IsGroup && physical is null && (_materialsOrderedPublished is not {Mode:"same"} ordered || ordered.Contract!=_contractId ||
                ordered.Sort!=_materialsSort || ordered.OrderVersion!=_materialsOrderVersion ||
                !ReferenceEquals(ordered.Data,data) || !ReferenceEquals(ordered.Counts.Source,data.Positions) ||
                !ReferenceEquals(ordered.Rows,_materialsBuilt) || !ReferenceEquals(_materialsCachedPositions,data.Positions) ||
                !_materialsVisibleRows.ContainsReference(_materialsBuilt,row) ||
                !_materialsById.TryGetValue(row.PositionId,out var singleton) || !ReferenceEquals(row.Source,singleton)))return false;
        var company=physical is null?MaterialsGroupFinancialBasis():null;
        if(_doc.CompanyId is not null && company is null)return false;
        if(_scopedCellBurst is { } burst)
        {
            if(burst.GroupLane is not {Mode:"materials"} lane || !CostGroupLaneAvailable(burst,"materials",readingOwn) ||
                lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands)return false;
            var cohort=key is null?Array.Empty<CostGroupReservation>():lane.Reservations.Where(r=>r.Key==key).ToArray();
            if(cohort.Length==0 ? ids.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count || ids.Any(lane.Members.Contains) ||
                physical is not null && ids.Any(lane.FullMembers.Contains) :
                !SerialMaterialCohort(cohort,key,ids,row,field,displayOrder:true))return false;
        }
        else if(!ScopedEstimateReady(document))return false;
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
        SqlScopedNumericCell? firstFormula=null;
        bool uniformFormula=true;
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
                uniformFormula=false;
            }
            else
            {
                (storedFormulaCells??=[]).Add(native);
                if(probe?.CaptureOperands==true)
                {
                    if(firstFormula is null)firstFormula=native;
                    else uniformFormula&=firstFormula.FormulaEvidence.Equals(native.FormulaEvidence);
                }
            }
            privateOperands|=native.GroupMaterialPriceOnly;
        }
        if(storedFormulaCells is not null && !SqlPurchasePriceKeyCommand.AreOrderedSummaryMaterialOriginals(storedFormulaCells))return false;
        if(probe is not null)
        {
            probe.Available=true;
            probe.FormulaEditorText=uniformFormula?firstFormula?.InputText:null;
            probe.Key=key;
            probe.SupplierMembers=supplierMembers;
            probe.UsesPrivateOperands=privateOperands;
            probe.Financial=privateOperands?company:null;
            if(privateOperands && numbers is not null)probe.Originals=new(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
                new Dictionary<(long,string),SqlNoteWriteBaseline>());
        }
        return true;
    }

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
            {GroupLane=new("materials",Owner),CostTabOwner=Owner,CanProjectEstimateMoney=false};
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
                    data.Positions.Where(p=>p.ParentId is null && key!.Matches(p.SystemId,p.Name,p.Unit,p.Supplier)).ToDictionary(p=>p.Id);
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
}
