using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private AddressedCostRead? CaptureConfirmedMaterialsProcurementRead(ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        var company=_doc.CompanyId;
        var companyFirst=pending is {HistoryOwnerCurrent:true,Command.Adapter:SqlMaterialSupplierCreateCommand first} &&
            parent is {} opening && first.KnownFirstCompanyMaterialAbsence(opening.Original.Identity) is {} firstAbsence &&
            opening.Original.IndependentCompanyQuantities?.Contains(firstAbsence.PositionId)==true &&
            _scopedMaterialsSupplier?.Absent.TryGetValue(firstAbsence.PositionId,out var frozen)==true && frozen==firstAbsence &&
            _scopedMaterialsFinancial?.FinancialRoots?.Operands.TryGetValue(firstAbsence.PositionId,out var operand)==true &&
            operand is {ProcurementId:null,Fact.Value:null};
        if(pending is not {HistoryOwnerCurrent:true} own ||
            !(own.Command.Adapter is SqlProcurementFieldCommand {IsOwnedSummarySupplier:false} writer &&
                (writer.IsMaterialInvoiceFact || writer.IsMaterialSupplier) && ReferenceEquals(writer.Intent,own.Command.Intent) ||
              own.Command.Adapter is SqlMaterialSupplierCreateCommand create &&
                (create.IsOwnedMaterialCreation || create.IsOwnedMaterialReassignment) && ReferenceEquals(create.Intent,own.Command.Intent)) || !OrdinaryEstimateMoneyOwner ||
            company is not null && (company is <=0 || !companyFirst &&
                (own.Command.Adapter is not SqlProcurementFieldCommand {IsMaterialSupplier:true,IsOwnedSummarySupplier:false} supplierWriter ||
                own.Command.Intent.Changes.Count!=2 && supplierWriter.MaterialSupplierTransition is null)) ||
            _visibleEstimateMode!="materials" || parent is null || parent.Original.Identity.CompanyId!=company || floor is null || !ReferenceEquals(parent.Cursor,floor) ||
            !ReferenceEquals(floor,_scopedCursor) || _scopedEstimateIdentity?.Owner!=parent.Original.Identity ||
            _scopedCells is not {} cells || _estimate is not {} document || _scopedMaterialsCursor is not {} cursor ||
            !cursor.IsSameCompletedCheckpoint(floor) || _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _scopedMaterialsFinancial is not {} financial || !ReferenceEquals(cursor,financial.Cursor) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || _scopedFeedKinds is not {} kinds ||
            _materialsFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(own.Command.Adapter.Kind))return null;
        var marker=_materialsSupplierPublication;
        var transition=(own.Command.Adapter as SqlProcurementFieldCommand)?.MaterialSupplierTransition;
        if(transition is null ? marker is not null : marker is null ||
            !ReferenceEquals(marker.Command,own.Command.Adapter) || !ReferenceEquals(marker.Receipt,own.Receipt))return null;
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        bool Owner()=>!_detached && _doc.CompanyId==company && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null &&
            ReferenceEquals(marker,_materialsSupplierPublication);
        var read=CaptureAddressedMaterialsRead(parent,new(document,cells,[(own.Command.Adapter,own.Receipt)]),session,Owner,
            procurement:true,supplierPublication:marker);
        if(transition is null || read?.Materials is not {} seed || seed.Options.Mode is not ("sup" or "sup_same") ||
            !MaterialsRowsPublished(seed.Original.Data) || _materialsOrderedPublished is not {} publication)return read;
        var index=_materialsVisibleRows;
        return read with {Materials=seed with {SupplierRows=index},ViewCurrent=()=>read.ViewCurrent() &&
            ReferenceEquals(index,_materialsVisibleRows) && ReferenceEquals(publication,_materialsOrderedPublished) &&
            ReferenceEquals(publication.Rows,_materialsBuilt)};

    }

    // Different NULL/zero/nonzero root operands participate in different
    // optional markup budgets. Do not retain the old admitted map across a
    // membership/budget transition; components do not have those operands.
    internal static bool StableMaterialInvoiceOperands(SqlProcurementFieldOriginal before,SqlProcurementFieldOriginal after)
    {
        if(before.Field!=SqlProcurementField.FactCost || !before.SameOwnership(after))return false;
        int Class(SqlWriteValue v)=>v.Value is null?0:v.Value is double raw && double.IsFinite(raw)?
            Money.FromDouble(raw)==0m?1:2:-1;
        var a=Class(before.Value);var b=Class(after.Value);
        return a>=0 && b>=0 && (before.NativeParentId is not null || a==b);
    }

    private static AddressedCostReadback? PrepareConfirmedMaterialsProcurementRead(SqlConnection conn,SqlTransaction tx,string nonce,AddressedCostRead source,
        ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,IReadOnlySet<string> kinds,
        IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native,
        SqlMaterialSupplierCreateCommand.CreationReadback? creation,SqlProcurementFieldOriginal? materialPeer,CancellationToken token)
    {
        if(source.Materials is not {} material || source.Readback.Writes is not [(var adapter,var receipt)])return null;
        var writer=adapter as SqlProcurementFieldCommand;var create=adapter as SqlMaterialSupplierCreateCommand;
        var transition=writer?.MaterialSupplierTransition;
        var marker=material.SupplierPublication;
        if(transition is null ? marker is not null : marker is null || !ReferenceEquals(marker.Command,writer) ||
            !ReferenceEquals(marker.Receipt,receipt))return null;
        var isCreation=create is {IsOwnedMaterialCreation:true};
        var isReassignment=create is {IsOwnedMaterialReassignment:true};
        if(isCreation ? creation is not {Created.Count:>0,Existing.Count:0} || receipt.GeneratedIdentity is null || create!.FixtureNonce!=nonce :
            isReassignment ? native is not {Count:>0 and <=SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions} ||
                receipt.GeneratedIdentity is null || create!.FixtureNonce!=nonce :
            native is null || writer is not {IsOwnedSummarySupplier:false} ||
            !writer.IsMaterialInvoiceFact && !writer.IsMaterialSupplier || writer.FixtureNonce!=nonce || receipt.GeneratedIdentity is not null)return null;
        var intent=isCreation || isReassignment?create!.Intent:writer!.Intent;
        var isFact=writer?.IsMaterialInvoiceFact==true;
        if(intent.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch || intent.ClientSessionId!=source.Session ||
            receipt.ClientSessionId!=source.Session || receipt.OperationId!=intent.OperationId ||
            receipt.RequestFingerprint!=intent.RequestFingerprint || !source.Kinds.SetEquals(kinds) ||
            !page.Cursor.IsSameCompletedCheckpoint(terminal.Cursor) || source.Parent.Cursor.IsPartial ||
            page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(source.Parent.Cursor) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(source.Parent.Cursor,notification) ||
            notification.OperationId!=receipt.OperationId || notification.ClientSessionId!=source.Session ||
            notification.RequestFingerprint!=receipt.RequestFingerprint ||
            !receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(notification.Targets) ||
            ((isCreation || isReassignment || transition is not null) &&
                !receipt.Changes.SequenceEqual(intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))) ||
            (isReassignment ? receipt.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Position ||
                c.Target.Field!="material_supplier_reassignment") :
                !isCreation && receipt.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Procurement ||
                    (isFact ? c.Target.Field!="cost_price" : c.Target.Field is not ("supplier_id" or "source")))))return null;
        var old=material.Original;var before=source.Parent.Original;var after=terminal.Original;var tab=source.Tab.Original;
        var companySupplier=before.Identity.CompanyId is not null;
        var confirmedRoots=companySupplier?SqlFinancialGraphCommand.ConfirmedCompanySupplierRoots(before.Identity,native,before.IndependentCompanyQuantities):null;
        SqlMaterialSupplierAbsence? companyFirstAbsence=null;
        if(companySupplier && isCreation)
        {
            companyFirstAbsence=create!.KnownFirstCompanyMaterialAbsence(before.Identity);
            if(companyFirstAbsence is not {} exactAbsence || creation is not {Delete:false,Created:[var created],Existing.Count:0} ||
                !ReferenceEquals(creation.VerifiedReceipt,receipt) || created.Absence!=exactAbsence || created.CatalogId is not null ||
                created.Proof.Id<=0 || old.Markup?.Originals.TryGetValue(exactAbsence.PositionId,out var priorOperand)!=true ||
                priorOperand is not {ProcurementId:null,Fact.Value:null} ||
                source.Tab.FinancialRoots?.Operands.TryGetValue(exactAbsence.PositionId,out var admittedOperand)!=true ||
                !ReferenceEquals(priorOperand,admittedOperand))return null;
            confirmedRoots=new Dictionary<long,long>{{exactAbsence.PositionId,created.Proof.Id}};
        }
        if(old.Suppliers is not {} supplier || !ReferenceEquals(old.Financial,source.Tab) ||
            before.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null} owner || tab.Identity!=owner || after.Identity!=owner ||
            !before.EstimateCells || !after.EstimateCells || tab.EstimateCells || before.FixtureNonce!=nonce || after.FixtureNonce!=nonce || tab.FixtureNonce!=nonce ||
            tab.HistoricalSale is not null || tab.SummaryLink is not null || tab.AddressedPurchases is not null ||
            (companySupplier ? confirmedRoots is null || companyFirstAbsence is null &&
                (writer is not {IsMaterialSupplier:true} || confirmedRoots.Count>1 && transition is null) ||
                tab.IndependentCompanyQuantities is not {} tabQuantities || before.IndependentCompanyQuantities is not {} priorQuantities ||
                after.IndependentCompanyQuantities is not {} freshQuantities ||
                !tabQuantities.SetEquals(priorQuantities) ||
                (companyFirstAbsence is {} firstRoot ? !priorQuantities.Contains(firstRoot.PositionId) ||
                    freshQuantities.Contains(firstRoot.PositionId) || freshQuantities.Count!=priorQuantities.Count-1 ||
                    !freshQuantities.All(priorQuantities.Contains) : !priorQuantities.SetEquals(freshQuantities)) : tab.IndependentCompanyQuantities is not null) ||
            source.Tab.EstimateSales is not null || source.Tab.LinkedPriceSeries is not null ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(before.Graph,owner) || !SqlLinkedFinancialGraph.Same(before.Graph,tab.Graph) ||
            !SqlLinkedFinancialGraph.Same(before.Graph,after.Graph) || source.Readback.Document.Totals!=document.Totals ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,document) || old.Data.Locked ||
            old.Data.TransportAmount!=document.Totals.Transport || !old.Data.MatchesRowRounding(document))return null;
        if(transition is not null && !transition.MatchesPublishedBefore(old.Data,supplier.Originals,supplier.Absent,
            source.Parent.Cursor.ProtocolEpoch,token))return null;
        // The published native roles are immutable. Fork only the role whose
        // operands actually change; a group supplier ACK never writes invoice facts.
        var invoice=supplier.InvoiceFact;
        var facts=isFact && invoice is not null?new Dictionary<long,SqlProcurementFieldOriginal>(invoice.Originals):null;
        Dictionary<long,SqlProcurementFieldOriginal>? suppliers=null;
        var directory=supplier.Directory;
        Dictionary<long,SqlMaterialMarkupOriginal>? markups=null;
        var ids=(isCreation?creation!.Created.Select(c=>c.Absence.PositionId):
            isReassignment?intent.Changes.Select(c=>c.Target.Id):writer!.PositionIds).ToHashSet();
        if(ids.Count is <1 or >SqlProcurementFieldCommand.MaxOwnedPositions ||
            (isCreation ? creation!.Created.Count!=ids.Count || creation.Created.Select(c=>c.Proof.Id).Distinct().Count()!=ids.Count :
                native!.Count!=ids.Count || receipt.Changes.Count!=ids.Count*(isFact || isReassignment?1:2)))return null;
        var priorRows=new Dictionary<long,CostMaterialsPosition>();
        foreach(var row in CostRowPreview.IndexedCandidatesOrAll(old.Data.Positions,ids,MaterialsProjection.PreviewRowId))
        {
            token.ThrowIfCancellationRequested();
            if(ids.Contains(row.Id) && !priorRows.TryAdd(row.Id,row))return null;
        }
        if(priorRows.Count!=ids.Count)return null;
        var actual=new Dictionary<long,CostMaterialsPosition>();
        var rebuildSupplierRoles=false;
        foreach(var (prior,current) in native??[])
        {
            token.ThrowIfCancellationRequested();var id=prior.PositionId;
            if(!ids.Contains(id) || actual.ContainsKey(id) || prior.ContractId!=owner.ContractId || prior.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch ||
                prior.LegalOwner is not null || prior.DocumentLocked || !prior.SameOwnership(current) ||
                supplier.Absent.ContainsKey(id) || !supplier.Originals.TryGetValue(id,out var supplierOriginal) ||
                !priorRows.TryGetValue(id,out var row) || supplierOriginal.ProcurementId!=prior.ProcurementId || !supplierOriginal.Value.MatchesNative(row.NativeCostValues?.SupplierId) ||
                row.Supplier!=(supplierOriginal.SupplierName??"") || !SqlPlainPositionRead.SameIdentity(supplierOriginal.Identity,prior.Identity) ||
                Totals.NativeClientValues.ReadSale(after.Graph,id) is not {} sale ||
                !after.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"purchase_price"),out var plan) ||
                row.ConfirmProcurementReadback(prior,current,sale,plan) is not {} next)return null;
            if(!companySupplier && writer?.IsSingleOrdinaryMaterialInput==true)
            {
                // Fact ACK cannot retain an inferred supplier (id/name/source);
                // supplier ACK cannot retain an inferred invoice (SQL NULL is not zero).
                var previousPeer=isFact?supplierOriginal:invoice?.Originals.GetValueOrDefault(id);
                if(materialPeer is null || previousPeer?.SameEvidence(materialPeer)!=true ||
                    !isFact && (row.NativeCostValues?.MatchesBefore("cost_price",materialPeer.Value)!=true ||
                        row.Fact!=(materialPeer.Value.Value is double f?Money.FromDouble(f):(decimal?)null)))return null;
            }
            if(isFact)
            {
                if(facts is null || !facts.TryGetValue(id,out var captured) || !captured.SameEvidence(prior))return null;
                rebuildSupplierRoles |= !StableMaterialInvoiceOperands(prior,current);
                facts[id]=current;
                if(old.Markup is {} markup && markup.Originals.TryGetValue(id,out var operand))
                {
                    if(operand.ProcurementId!=prior.ProcurementId || !operand.Fact.Equals(prior.Value) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Sale.Identity,prior.Identity))return null;
                    (markups??=new(markup.Originals))[id]=operand with {Fact=current.Value};
                }
            }
            else
            {
                if(!supplierOriginal.SameEvidence(prior) || directory is null ||
                    current.Companion?.Value is not string newSource || prior.Companion?.Value is not string oldSource)return null;
                if(current.Value.Value is long key && !directory.Any(choice=>choice.Id==key &&
                        choice.Name==current.SupplierName && choice.ProtocolEpoch==terminal.Cursor.ProtocolEpoch))
                {
                    // By-name only: the native generated-ID read proved the
                    // actual directory identity. A prior receipt (Undo/Redo)
                    // cannot add a supplier, nor can a repeated ID be renamed.
                    if(!isReassignment || !create!.MayCreateMaterialReassignmentSupplier ||
                        directory.Any(choice=>choice.Id==key) || current.SupplierName is not {Length:>0} name)return null;
                    directory=directory.Append(new SqlSupplierChoice(key,name,terminal.Cursor.ProtocolEpoch)).OrderBy(c=>c.Id).ToArray();
                    rebuildSupplierRoles=true;
                }
                // A retained directory/operand map whose text budget cannot
                // grow is equally authoritative for a single row or complete
                // reassignment group; in particular, ordinary Undo need not
                // issue any extra role SQL merely because the ID was generated.
                rebuildSupplierRoles |= (current.SupplierName?.Length??0)>(prior.SupplierName?.Length??0) ||
                    newSource.Length>oldSource.Length;
                (suppliers??=new(supplier.Originals))[id]=current;
            }
            actual.Add(id,next);
        }
        if(isCreation)
        {
            // Exact physical IDs from the existing protected generated receipt.
            foreach(var (absence,_,proof) in creation!.Created)
            {
                token.ThrowIfCancellationRequested();var id=absence.PositionId;
                if(absence.ContractId!=owner.ContractId || absence.ObjectId!=owner.ObjectId || absence.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch ||
                    absence.OrdinaryRootForm!=owner.Form || !priorRows.TryGetValue(id,out var row) ||
                    Totals.NativeClientValues.ReadSale(after.Graph,id) is not {} sale ||
                    !after.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"purchase_price"),out var plan) ||
                    row.ConfirmSupplierCreationReadback(absence,proof,creation.Delete,sale,plan) is not {} next)return null;
                if(creation.Delete ? !supplier.Originals.TryGetValue(id,out var captured) || captured.ProcurementId!=proof.Id ||
                        !captured.Value.MatchesNative(proof.Supplier.Id) || captured.SupplierName!=proof.Supplier.Name ||
                        invoice is null || !invoice.Originals.TryGetValue(id,out var fact) || fact.ProcurementId!=proof.Id || fact.Value.Value is not null :
                    !supplier.Absent.TryGetValue(id,out var expectedAbsence) || expectedAbsence!=absence || supplier.Originals.ContainsKey(id))return null;
                if(old.Markup is {} markup && markup.Originals.TryGetValue(id,out var operand))
                {
                    if(operand.ProcurementId!=row.NativeProcurementId || operand.Fact.Value is not null)return null;
                    (markups??=new(markup.Originals))[id]=operand with {ProcurementId=next.NativeProcurementId};
                }
                if(!actual.TryAdd(id,next))return null;
            }
        }
        if(!actual.Keys.ToHashSet().SetEquals(ids))return null;
        // All selected supplier roots in the same Snapshot, preserving the stricter
        // no-movement/no-act/no-copy guard that the retained page requires.
        if(confirmedRoots is not null && !SqlFinancialGraphCommand.IndependentCompanyRowsCurrent(conn,tx,owner,
            ids.ToArray(),token,confirmedRoots))return null;
        var projected=MaterialsProjection.PreviewRows(old.Data,ids,p=>actual[p.Id]);
        var roles=supplier with {Cursor=terminal.Cursor,Originals=suppliers??supplier.Originals,Directory=directory,
            InvoiceFact=invoice is null?null:invoice with {Cursor=terminal.Cursor,Originals=facts??invoice.Originals}};
        if(rebuildSupplierRoles || isCreation)
        {
            // NULL/zero/nonzero changes move formula budgets and optional plan
            // eligibility. Reuse opening's exact role reader and bounded maps
            // in the ACK Snapshot, not the table/graph/calculations.
            var refreshed=ReadScopedMaterialsSuppliers(conn,tx,checked((int)owner.ContractId),projected,terminal.Cursor,kinds,token,
                companyFirstHint: owner is { Kind: "kp", CompanyId: > 0, Locked: false, StageOf: null, BaseContractId: null, AgreementId: null });
            if(refreshed is null || (isCreation ? !MatchesMaterialCreationRoles(roles,refreshed,creation!,ids) :
                !MatchesMaterialSupplierRoles(roles,refreshed)))return null;
            roles=refreshed;
        }
        if(companyFirstAbsence is {} companyAbsent &&
            (!roles.Originals.TryGetValue(companyAbsent.PositionId,out var confirmedSupplier) ||
                !confirmedSupplier.IsStandaloneCompanySupplier(owner) || companyAbsent.CompanyCatalog is not {} companyCatalog ||
                !confirmedSupplier.Identity.CatalogId.Equals(companyCatalog) ||
                confirmedSupplier.DocumentLockedBy!=companyAbsent.LockedBy ||
                confirmedSupplier.DocumentLockedAt!=companyAbsent.LockedAt))return null;
        // The special marker is retired only after the actual group receipt
        // proves its changed targets and every retained source/destination
        // member (including an absent-procurement peer) on this same image.
        // Old peers keep their strictly native opening references; changed
        // rows came from the existing typed terminal read above.
        if(transition is not null && !writer!.MatchesMaterialSupplierPublication(projected,roles.Originals,roles.Absent,
            terminal.Cursor.ProtocolEpoch,receipt,token))return null;
        var newMarkup=old.Markup is {} m?m with {Cursor=terminal.Cursor,Originals=markups??m.Originals}:null;
        var financial=source.Tab with {Cursor=terminal.Cursor,Original=tab with {Graph=after.Graph,
            IndependentCompanyQuantities=companySupplier?after.IndependentCompanyQuantities:tab.IndependentCompanyQuantities}};
        if(source.Tab.FinancialRoots is not null)
        {
            financial=WithFinancialRootSeries(financial,newMarkup?.Originals,token,materialsSale:true)!;
            if(financial.FinancialRoots is null)return null;
        }
        if(companyFirstAbsence is {} createdRoot &&
            (financial.FinancialRoots?.Operands.TryGetValue(createdRoot.PositionId,out var terminalOperand)!=true ||
                terminalOperand is null || terminalOperand.ProcurementId!=confirmedRoots![createdRoot.PositionId] ||
                terminalOperand.Fact.Value is not null))return null;
        // A supplier rename/reassignment does not change material-price
        // operands. Creation/deletion (plain scalar eligibility) and a changed
        // invoice fact can add/remove a group-only role. Refresh only those
        // exact changed rows in this already verified ACK Snapshot.
        if((isCreation || isFact) && owner.CompanyId is (null or >0) && kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind))
        {
            var prices=new Dictionary<(long,string),SqlScopedNumericCell>(financial.GroupPrices??
                new Dictionary<(long,string),SqlScopedNumericCell>());
            var candidates=new List<CostMaterialsPosition>();
            foreach(var row in actual.Values)
            {
                if(row is not {ParentId:null,Work:false,IsAreaSummary:false})continue;
                if(companyFirstAbsence?.PositionId==row.Id)
                {
                    // A previously vacant-company group operand is not a
                    // witness for the newly created procurement role.
                    prices.Remove((row.Id,"price"));
                    prices.Remove((row.Id,"purchase_price"));
                }
                if(row.Fact.HasValue || owner.CompanyId is null && row.NativeProcurementId is null)
                    prices.Remove((row.Id,"purchase_price"));
                if(owner.CompanyId is null && row.NativeProcurementId is null)
                {
                    prices.Remove((row.Id,"price"));
                    continue;
                }
                if(!prices.ContainsKey((row.Id,"price")) || !row.Fact.HasValue && !prices.ContainsKey((row.Id,"purchase_price")))
                    candidates.Add(row);
            }
            if(candidates.Count!=0)
            {
                // A former group operand is a sufficient reason for an optional
                // refresh, not authority to write. Otherwise count only missing
                // keys; stop scanning as soon as every key has two roots.
                var groupMemberCounts=candidates.Where(row=>financial.GroupPrices?.ContainsKey((row.Id,"price"))!=true &&
                    financial.GroupPrices?.ContainsKey((row.Id,"purchase_price"))!=true)
                    .Select(row=>MaterialsMerge.IdentityKey(row.Name,row.Unit)).Distinct().ToDictionary(key=>key,_=>0);
                int notProved=groupMemberCounts.Count;
                if(notProved!=0)
                    foreach(var row in projected.Positions)
                    {
                        token.ThrowIfCancellationRequested();
                        if(row is not {ParentId:null,Work:false,IsAreaSummary:false})continue;
                        var key=MaterialsMerge.IdentityKey(row.Name,row.Unit);
                        if(groupMemberCounts.TryGetValue(key,out var count) && count<2)
                        {
                            groupMemberCounts[key]=count+1;
                            if(count==1 && --notProved==0)break;
                        }
                    }
                var newOperands=candidates.Where(row=>!groupMemberCounts.TryGetValue(MaterialsMerge.IdentityKey(row.Name,row.Unit),out var count) || count==2)
                    .Select(row=>new GroupPriceSource(row.Id,row.SystemId,row.Name,row.Unit,row.Fact.HasValue,true,
                        row.NativeProcurementId,row.NativeSaleValues,row.NativeCostValues)).ToArray();
                if(newOperands.Length!=0)AppendGroupMaterialPrices(conn,tx,nonce,newOperands,financial,prices,false,token);
            }
            // Do not publish a narrower group grant if the optional native
            // refresh failed. The authoritative full reader remains the fallback.
            if(companyFirstAbsence is {} firstGroupRoot &&
                (financial.GroupPrices?.ContainsKey((firstGroupRoot.PositionId,"price"))==true &&
                    !prices.ContainsKey((firstGroupRoot.PositionId,"price")) ||
                 financial.GroupPrices?.ContainsKey((firstGroupRoot.PositionId,"purchase_price"))==true &&
                    !prices.ContainsKey((firstGroupRoot.PositionId,"purchase_price"))))return null;
            financial=financial with {GroupPrices=prices};
        }
        var leaf=old.PlanLeaf is {} held?held with {Leaf=actual.GetValueOrDefault(held.Leaf.Id,held.Leaf),
            Parent=actual.GetValueOrDefault(held.Parent.Id,held.Parent)}:null;
        var cells=old.Cells;
        var palette=old.Palette is {} heldPalette?heldPalette with {Cursor=terminal.Cursor}:null;
        if(isCreation)
        {
            // Procurement presence changes ordinary number/text eligibility.
            // Read only exact native role maps, with existing opening reader.
            var common=new SqlMaterialsSnapshotRead.Result(projected) {Graph=after.Graph,GraphRequested=true};
            var notes=kinds.Contains(SqlSchema32NoteCommand.CommandKind) && MaterialsEditPolicy.AllowsOwnedNoteSnapshot(owner.Kind,false,false);
            cells=ReadScopedMaterialsCells(conn,tx,nonce,checked((int)owner.ContractId),common,terminal.Cursor,token,notes,out leaf);
            if(cells is null)return null;
            palette=ReadMaterialsPalette(conn,tx,checked((int)owner.ContractId),owner.Kind,projected,cells,terminal.Cursor,kinds,token,false);
        }
        OrdinarySalePublication<CostMaterialsPosition>? sales=null;
        bool RebindSales(Dictionary<long,CostMaterialsPosition> byId)=>old.OrdinarySales is not {} proven ||
            (sales=projected.RebindProcurementOrdinarySales(owner.ContractId,terminal.Cursor,old.Data,old.Cursor,
                proven,priorRows,byId,token)) is not null;
        MaterialsPreparedProjection? prepared=null;
        if(material.SupplierRows is {} rows && transition is not null &&
            MaterialsKpPatchPlan.TryCreate(old.Data,projected,SqlProcurementFieldCommand.MaxOwnedPositions) is {} patchPlan &&
            patchPlan.FinancialChanges.Count==0 && material.Counts.Total is {} counts &&
            MaterialsTileTotals.TryApplyExactTotalDelta(counts,patchPlan) is {} total)
        {
            var lookup=MaterialsProjection.BuildLookup(projected.Positions,token);
            if(!RebindSales(lookup.ById))return null;
            var options=material.Options;var labels=MaterialsProjection.SystemLabels(projected.Systems);
            var ordered=options.Order.Order(options.Contract,options.Mode,options.Sort,lookup.Top,MatRowColors,token);
            var changed=actual.Keys.SelectMany(id=>new[]{priorRows[id].Supplier,actual[id].Supplier}).ToHashSet(StringComparer.Ordinal);
            var checkpoint=terminal.Cursor;var bound=sales;
            var built=new SupplierAckRows(p=>bound?.For(projected,checkpoint,p));
            if(rows.TryComposeSupplierBranches(ordered,priorRows,lookup.ById,changed,built,
                members=>MaterialsBuildOrderedRows(members,labels,options.Mode,token,ordinarySale:built.Sale),token))
                prepared=new(projected,lookup.Top,lookup.ById,lookup.TopIndices,labels,total.Total,built,options,OrderedCounts:total);
        }
        if(prepared is null)
        {
            prepared=PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts);
            if(!RebindSales(prepared.ById))return null;
        }
        var snapshot=old with {Cursor=terminal.Cursor,Data=projected,Financial=financial,Markup=newMarkup,PlanLeaf=leaf,
            Suppliers=roles,Cells=cells,Palette=palette,OrdinarySales=sales};
        if(companySupplier)StartupTrace.Mark("materials_company_supplier_addressed_ack");
        return new(source,terminal,Materials:snapshot,MaterialsProjection:prepared);
    }
    private static bool MatchesMaterialCreationRoles(ScopedMaterialsSupplierBasis before,ScopedMaterialsSupplierBasis after,
        SqlMaterialSupplierCreateCommand.CreationReadback creation,IReadOnlySet<long> changed)
    {
        if(!OriginalsMatch(before.Originals,after.Originals,changed) ||
            !OriginalsMatch(before.InvoiceFact?.Originals,after.InvoiceFact?.Originals,changed) ||
            !SqlProcurementFieldOriginal.SamePeerRoles(before.Absent,after.Absent,static (a,b)=>a==b,changed) ||
            before.Locked!=after.Locked || before.CanReassignByName!=after.CanReassignByName)return false;
        foreach(var (absence,_,proof) in creation.Created)
        {
            var id=absence.PositionId;
            if(creation.Delete)
            {
                if(after.Originals.ContainsKey(id) || after.InvoiceFact?.Originals.ContainsKey(id)==true ||
                    !after.Absent.TryGetValue(id,out var absent) || absent!=absence)return false;
            }
            else if(after.Absent.ContainsKey(id) || !after.Originals.TryGetValue(id,out var current) ||
                current.ProcurementId!=proof.Id || !current.Value.MatchesNative(proof.Supplier.Id) || current.SupplierName!=proof.Supplier.Name ||
                current.Companion?.Value is not "buy" || current.ContractId!=absence.ContractId || current.NativeParentId!=absence.ParentId ||
                current.Identity.SystemId!=absence.SystemId || current.Identity.ObjectId!=absence.ObjectId || current.DocumentLocked || current.LegalOwner is not null ||
                !current.Identity.Name.MatchesNative(absence.Name) || !current.Identity.Unit.MatchesNative(absence.Unit) ||
                after.InvoiceFact is null || !after.InvoiceFact.Originals.TryGetValue(id,out var fact) || fact.ProcurementId!=proof.Id || fact.Value.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(fact.Identity,current.Identity))return false;
        }
        if(before.Directory is null || after.Directory is null)return false;
        var allowed=before.Directory.Select(c=>(c.Id,c.Name,c.ProtocolEpoch)).ToHashSet();
        if(!creation.Delete)foreach(var row in creation.Created)allowed.Add((row.Proof.Supplier.Id,row.Proof.Supplier.Name,row.Absence.ProtocolEpoch));
        return allowed.SetEquals(after.Directory.Select(c=>(c.Id,c.Name,c.ProtocolEpoch)));
    }

    private static bool OriginalsMatch(IReadOnlyDictionary<long,SqlProcurementFieldOriginal>? expected,
        IReadOnlyDictionary<long,SqlProcurementFieldOriginal>? actual,IReadOnlySet<long>? selected=null) =>
        SqlProcurementFieldOriginal.SamePeerRoles(expected,actual,static (a,b)=>a.SameEvidence(b),selected);

    private static bool MatchesMaterialSupplierRoles(ScopedMaterialsSupplierBasis expected,ScopedMaterialsSupplierBasis actual) =>
        ReferenceEquals(expected.Cursor,actual.Cursor) && expected.Locked==actual.Locked &&
        expected.CanCreateSupplierRow==actual.CanCreateSupplierRow && expected.CanReassignByName==actual.CanReassignByName &&
        OriginalsMatch(expected.Originals,actual.Originals) &&
        SqlProcurementFieldOriginal.SamePeerRoles(expected.Absent,actual.Absent,static (a,b)=>a==b) &&
        (expected.InvoiceFact is null ? actual.InvoiceFact is null : actual.InvoiceFact is not null &&
            OriginalsMatch(expected.InvoiceFact.Originals,actual.InvoiceFact.Originals)) &&
        (expected.Directory is null ? actual.Directory is null : actual.Directory is not null &&
            expected.Directory.Select(c=>(c.Id,c.Name,c.ProtocolEpoch)).SequenceEqual(actual.Directory.Select(c=>(c.Id,c.Name,c.ProtocolEpoch))));
}
