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
        internal ScopedFinancialBasis? Financial;
        internal bool UsesPrivateOperands;
        internal ScopedCells? Originals;
    }

    // The Materials selector owns a whole equal-name/unit root group, not
    // just the visible children. System and supplier headers are not numeric
    // editors. Independent company roots use the same group writer and
    // exact owner-aware native operands already admitted in Summary.
    private bool MaterialsGroupPriceAvailable(MaterialsRow row,string field,MaterialsGroupPriceProbe? probe=null,bool readingOwn=false)
    {
        if(field is not ("price" or "purchase_price") || _materialsMode!="same" ||
            row is not {IsGroup:true,IsSystemHeader:false,IsSub:false,IsWork:false} ||
            !OrdinaryEstimateMoneyOwner ||
            _visibleEstimateMode!="materials" || !MaterialsPanel.IsVisible ||
            _materialsLoading || _materialsBusy || _materialsSearchDirty || _materialsFilterDeferred ||
            _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            ExportFilter() is {NoCost:true} or {NoPrice:true} ||
            _estimate is not { } document || _materialsData is not {Locked:false} ||
            _materialsRevision!=_serverRevision || _scopedMaterialsCursor is not {IsPartial:false} cursor ||
            _scopedCursor is not {IsPartial:false} parent || _scopedCells is null || !cursor.IsSameCompletedCheckpoint(parent) ||
            _materialsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
            _materialsFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)!=true ||
            !ReferenceEquals(_scopedIdentityCursor,parent) ||
            _scopedEstimateIdentity is not {EstimateCells:true} identity || identity.Owner!=_scopedStructureIdentity ||
            identity.Owner.CompanyId!=_doc.CompanyId || !GridSelectionScope.IsCurrentRow(MaterialsGrid,row) ||
            row.MemberIds.Length is <2 or >SqlPurchasePriceKeyCommand.MaxOwnedPositions)return false;
        var company=MaterialsGroupFinancialBasis();
        if(_doc.CompanyId is not null && company is null)return false;
        var (name,unit)=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        var key=new CostGroupKey(SqlCostGroupMode.Same,0,name,unit);
        if(_scopedCellBurst is { } burst)
        {
            if(burst.GroupLane is not {Mode:"materials"} lane || !CostGroupLaneAvailable(burst,"materials",readingOwn) ||
                lane.Reservations.Count>=SqlWriteQueueMode.MaxPendingCommands ||
                row.MemberIds.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions-lane.Members.Count ||
                lane.Reservations.Any(r=>r.Key==key) || row.MemberIds.Any(lane.Members.Contains))return false;
        }
        else if(!ScopedEstimateReady(document))return false;
        // Different fields of the same Materials root still share the formula
        // map; admit only completely distinct, ordinary roots.
        var numbers=company is not null && probe?.CaptureOperands==true
            ? new Dictionary<(long,string),SqlScopedNumericCell>(row.MemberIds.Length) : null;
        bool privateOperands=_doc.CompanyId is >0;
        foreach(var id in row.MemberIds)
        {
            if(id<=0 || !_materialsById.TryGetValue(id,out var source) || !key.Matches(source.SystemId,source.Name,source.Unit) ||
                MaterialsGroupNativeNumber(identity,company,source,field) is not {} native ||
                numbers is not null && !numbers.TryAdd((id,field),native))return false;
            privateOperands|=native.GroupMaterialPriceOnly;
        }
        if(probe is not null)
        {
            probe.Available=true;
            probe.UsesPrivateOperands=privateOperands;
            probe.Financial=privateOperands?company:null;
            if(privateOperands && numbers is not null)probe.Originals=new(new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
                new Dictionary<(long,string),SqlNoteWriteBaseline>());
        }
        return true;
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
            cell.FormulaEvidence.Value is null && SqlEstimateIdentityCommand.SupportsIndependentRootNumber(identity,cell))return cell;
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
                cellPrice.FormulaEvidence.Value is null && (owner.Name.Value as string??"")==source.Name &&
                (owner.Unit.Value as string??"")==source.Unit && row.Catalog.Equals(owner.CatalogId) &&
                sale.MatchesSaleBefore(field,cellPrice.Value) && cost.MatchesBefore(field,cellPrice.Value) &&
                (field=="price" || cost.MatchesBefore("cost_price",SqlWriteValue.From(null))) ? cellPrice:null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException){return null;}
    }

    private bool? TryQueueMaterialsGroupPrice(ScopedMaterialsEditor edit,string input,MaterialsGroupPriceProbe? probe,Action? onReserved=null)
    {
        var row=edit.Row;
        if(probe?.Available!=true && !MaterialsGroupPriceAvailable(row,edit.Field) || NumberText.FormulaText(input) is not null ||
            SqlServerDatabase.ValidateCellInput(edit.Field,input,out _,out _,out var value) is not null)
            return _scopedCellBurst?.GroupLane is null && edit.GroupOriginals is null?null:false;
        if(!MaterialsGroupEditorCurrent(edit) || (edit.GroupOriginals??edit.Originals) is not { } originals ||
            _estimate is not { } document || _scopedCursor is not { } parent)return false;
        var grid=MaterialsGrid;var items=grid.ItemsSource;
        var order=_materialsOrderVersion;var load=_materialsLoadVersion;var sort=_materialsSort;var filter=ExportFilter();
        var membership=MaterialsMerge.IdentityKey(row.Name,row.Unit);
        var key=new CostGroupKey(SqlCostGroupMode.Same,0,membership.Name,membership.Unit);
        var labels=new MaterialsRow {IsGroup=true,MemberIds=row.MemberIds.ToArray()};
        var ids=edit.Ids;var field=edit.Field;var data=edit.Snapshot;
        bool Owner()=>MaterialsGroupEditorCurrent(edit) && OrdinaryEstimateMoneyOwner &&
            (edit.GroupFinancialBasis is null ? _doc.CompanyId is null && edit.GroupOriginals is null :
                ReferenceEquals(edit.GroupFinancialBasis,MaterialsGroupFinancialBasis())) &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(parent,_scopedCursor) &&
            _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible && _materialsMode=="same" &&
            order==_materialsOrderVersion && load==_materialsLoadVersion && sort==_materialsSort && filter==ExportFilter() &&
            ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending &&
            _materialsRevision==_serverRevision && GridSelectionScope.IsCurrentRow(grid,row);
        var burst=_scopedCellBurst??new ScopedCellBurst(document,parent,edit.Nonce,edit.Connection,null)
            {GroupLane=new("materials",Owner),CostTabOwner=Owner,CanProjectEstimateMoney=false};
        var cellType=field=="price"?MaterialDisplayCell.Sale:MaterialDisplayCell.Cost;
        Action<PendingCellOutcome>? Entered()
        {
            var token=row.BeginSalePreview(value is decimal number?MatMoney(number):"",cellType);
            row.NotifySalePreview();
            return outcome=>row.CompleteSalePreview(token,outcome);
        }
        return QueueCostGroup(burst,new(key,ids,originals,field,input,row,
            _cellRecovery.Begin(ids,field,input,row.Name)),"Материалы: "+row.Name,Owner,
            ()=>MaterialsGroupEditorCurrent(edit),Entered,prior=>
            {
                var sources=data.Positions.Where(p=>p.ParentId is null && key.Matches(p.SystemId,p.Name,p.Unit))
                    .ToDictionary(p=>p.Id);
                var full=sources.Keys.Order().ToArray();
                if(prior.Length!=0 || !full.SequenceEqual(ids))
                    throw new SqlWriteDependencyException("Изменился полный состав группы Материалов.");
                var native=ids.Select(id=>originals.Numbers[(id,field)]).ToArray();
                var selector=SqlCostGroupOriginal.FromOwnedSummary(native,SqlCostGroupMode.Same,name:key.Name,unit:key.Unit);
                var command=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(edit.Nonce,native,Guid.NewGuid(),edit.Session,
                    ids.ToDictionary(id=>id,_=>input),Guid.NewGuid(),selector,requireInEstimate:true,independentSummaryMaterialPrice:true);
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                if(!command.MatchesOwnedSummaryNumericSelection(key.Mode,key.System,key.Name,key.Unit,ids,full))
                    throw new SqlWriteDependencyException("Не подтверждён исходный состав группы Материалов.");
                var display=ProjectMaterialsMoney(prepared.Intent.Changes,field,sources,[labels],prepared).GetValueOrDefault(labels);
                if(display?.PreparedMoneyBatch is {} batch)batch.NativeWriter=prepared;
                var text=MaterialsMerge.PreparedCellText(prepared.Intent.Changes,ids,field);
                return new(prepared,full,current=>!current() || text is null?null:
                    BeginMaterialsCellDisplay(edit,display is null?text:cellType==MaterialDisplayCell.Sale?display.PriceText:display.CostText,
                        cellType,display));
            },()=>CaptureCostGridIdleRow(grid,row,Owner),onReserved);
    }
}
