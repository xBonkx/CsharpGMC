using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private AddressedCostRead? CaptureConfirmedMaterialsProcurementRead(ScopedFinancialBasis? parent,SqlWriteFeedCursor? floor,
        (SqlWritePreparedCommand Command,SqlWriteReceipt Receipt,bool HistoryOwnerCurrent)? pending)
    {
        if(pending is not {HistoryOwnerCurrent:true,Command.Adapter:SqlProcurementFieldCommand {MaterialSupplierTransition:null} writer} own ||
            !writer.IsMaterialInvoiceFact && (!writer.IsMaterialSupplier || writer.IsOwnedSummarySupplier) ||
            !ReferenceEquals(writer.Intent,own.Command.Intent) || !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            _visibleEstimateMode!="materials" || parent is null || floor is null || !ReferenceEquals(parent.Cursor,floor) ||
            !ReferenceEquals(floor,_scopedCursor) || _scopedEstimateIdentity?.Owner!=parent.Original.Identity ||
            _scopedCells is not {} cells || _estimate is not {} document || _scopedMaterialsCursor is not {} cursor ||
            !cursor.IsSameCompletedCheckpoint(floor) || _materialsFeedObserved?.IsSameCompletedCheckpoint(floor)!=true ||
            _scopedMaterialsFinancial is not {} financial || !ReferenceEquals(cursor,financial.Cursor) ||
            !ReferenceEquals(cursor,_materialsFeedBasis) || _scopedFeedKinds is not {} kinds ||
            _materialsFeedKinds?.SetEquals(kinds)!=true || !kinds.Contains(writer.Kind))return null;
        var nonce=_scopedReadNonce;var contract=_contractId;var connection=_sqlConnectionString;var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && connection==_sqlConnectionString &&
            session==_scopedSession && !_serverConflict && _scopedUnresolved is null;
        return CaptureAddressedMaterialsRead(parent,new(document,cells,[(writer,own.Receipt)]),session,Owner,procurement:true);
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

    private static AddressedCostReadback? PrepareConfirmedMaterialsProcurementRead(string nonce,AddressedCostRead source,
        ScopedFinancialBasis terminal,EstimateDocument document,SqlWriteFeedPage page,IReadOnlySet<string> kinds,
        IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>? native,CancellationToken token)
    {
        if(source.Materials is not {} material || source.Readback.Writes is not [(SqlProcurementFieldCommand writer,var receipt)] ||
            native is null || writer.MaterialSupplierTransition is not null || writer.IsOwnedSummarySupplier ||
            !writer.IsMaterialInvoiceFact && !writer.IsMaterialSupplier || writer.FixtureNonce!=nonce ||
            writer.Intent.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch || writer.Intent.ClientSessionId!=source.Session ||
            receipt.ClientSessionId!=source.Session || receipt.GeneratedIdentity is not null || receipt.OperationId!=writer.Intent.OperationId ||
            receipt.RequestFingerprint!=writer.Intent.RequestFingerprint || !source.Kinds.SetEquals(kinds) ||
            !page.Cursor.IsSameCompletedCheckpoint(terminal.Cursor) || source.Parent.Cursor.IsPartial ||
            page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(source.Parent.Cursor) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(source.Parent.Cursor,notification) ||
            notification.OperationId!=receipt.OperationId || notification.ClientSessionId!=source.Session ||
            notification.RequestFingerprint!=receipt.RequestFingerprint ||
            !receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(notification.Targets) ||
            receipt.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Procurement ||
                (writer.IsMaterialInvoiceFact ? c.Target.Field!="cost_price" : c.Target.Field is not ("supplier_id" or "source"))))return null;
        var old=material.Original;var before=source.Parent.Original;var after=terminal.Original;var tab=source.Tab.Original;
        if(old.Suppliers is not {} supplier || !ReferenceEquals(old.Financial,source.Tab) ||
            before.Identity is not {Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,StageOf:null,
                AgreementId:null,BaseContractId:null} owner || tab.Identity!=owner || after.Identity!=owner ||
            !before.EstimateCells || !after.EstimateCells || tab.EstimateCells || before.FixtureNonce!=nonce || after.FixtureNonce!=nonce || tab.FixtureNonce!=nonce ||
            tab.HistoricalSale is not null || tab.SummaryLink is not null || tab.AddressedPurchases is not null || tab.IndependentCompanyQuantities is not null ||
            source.Tab.EstimateSales is not null || source.Tab.LinkedPriceSeries is not null ||
            !SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(before.Graph,owner) || !SqlLinkedFinancialGraph.Same(before.Graph,tab.Graph) ||
            !SqlLinkedFinancialGraph.Same(before.Graph,after.Graph) || source.Readback.Document.Totals!=document.Totals ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,document) || old.Data.Locked ||
            old.Data.TransportAmount!=document.Totals.Transport || !old.Data.MatchesRowRounding(document))return null;
        var invoice=supplier.InvoiceFact;var facts=invoice is null?null:new Dictionary<long,SqlProcurementFieldOriginal>(invoice.Originals);
        var suppliers=new Dictionary<long,SqlProcurementFieldOriginal>(supplier.Originals);
        var markups=old.Markup is {} markup?new Dictionary<long,SqlMaterialMarkupOriginal>(markup.Originals):null;
        var ids=writer.PositionIds.ToHashSet();
        if(ids.Count is <1 or >SqlProcurementFieldCommand.MaxOwnedPositions || native.Count!=ids.Count ||
            receipt.Changes.Count!=ids.Count*(writer.IsMaterialInvoiceFact?1:2))return null;
        var priorRows=new Dictionary<long,CostMaterialsPosition>();
        foreach(var row in CostRowPreview.IndexedCandidatesOrAll(old.Data.Positions,ids,p=>p.Id))
        {
            token.ThrowIfCancellationRequested();
            if(ids.Contains(row.Id) && !priorRows.TryAdd(row.Id,row))return null;
        }
        if(priorRows.Count!=ids.Count)return null;
        var actual=new Dictionary<long,CostMaterialsPosition>();
        foreach(var (prior,current) in native)
        {
            token.ThrowIfCancellationRequested();var id=prior.PositionId;
            if(!ids.Contains(id) || actual.ContainsKey(id) || prior.ContractId!=owner.ContractId || prior.ProtocolEpoch!=terminal.Cursor.ProtocolEpoch ||
                prior.LegalOwner is not null || prior.DocumentLocked || !prior.SameOwnership(current) ||
                supplier.Absent.ContainsKey(id) || !suppliers.TryGetValue(id,out var supplierOriginal) ||
                !priorRows.TryGetValue(id,out var row) || supplierOriginal.ProcurementId!=prior.ProcurementId || !supplierOriginal.Value.MatchesNative(row.NativeCostValues?.SupplierId) ||
                row.Supplier!=(supplierOriginal.SupplierName??"") || !SqlPlainPositionRead.SameIdentity(supplierOriginal.Identity,prior.Identity) ||
                Totals.NativeClientValues.ReadSale(after.Graph,id) is not {} sale ||
                !after.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"purchase_price"),out var plan) ||
                row.ConfirmProcurementReadback(prior,current,sale,plan) is not {} next)return null;
            if(writer.IsMaterialInvoiceFact)
            {
                if(facts is null || !facts.TryGetValue(id,out var captured) || !captured.SameEvidence(prior) ||
                    !StableMaterialInvoiceOperands(prior,current))return null;
                facts[id]=current;
                if(markups?.TryGetValue(id,out var operand)==true)
                {
                    if(operand.ProcurementId!=prior.ProcurementId || !operand.Fact.Equals(prior.Value) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Sale.Identity,prior.Identity))return null;
                    markups[id]=operand with {Fact=current.Value};
                }
            }
            else
            {
                // No directory mutation or new string budget can be inferred.
                // The old complete captured budget remains valid when neither
                // of the two addressed native strings grows.
                if(!supplierOriginal.SameEvidence(prior) || supplier.Directory is null ||
                    (current.SupplierName?.Length??0)>(prior.SupplierName?.Length??0) ||
                    current.Companion?.Value is not string newSource || prior.Companion?.Value is not string oldSource ||
                    newSource.Length>oldSource.Length ||
                    current.Value.Value is long key && !supplier.Directory.Any(choice=>choice.Id==key &&
                        choice.Name==current.SupplierName && choice.ProtocolEpoch==terminal.Cursor.ProtocolEpoch))return null;
                suppliers[id]=current;
            }
            actual.Add(id,next);
        }
        if(!actual.Keys.ToHashSet().SetEquals(ids))return null;
        var projected=MaterialsProjection.PreviewRows(old.Data,ids,p=>actual[p.Id]);
        // Reattach the same read-side native sale proof to exact replacement
        // row references; no changed sale/qty or pending preview is borrowed.
        OrdinarySalePublication<CostMaterialsPosition>? sales=null;
        if(old.OrdinarySales is {} proven)
        {
            var saleRows=old.Data.Positions.ToDictionary(p=>p.Id);
            sales=projected.CaptureOrdinarySales(owner.ContractId,terminal.Cursor,(_,id,_,_)=>
                proven.For(old.Data,old.Cursor,saleRows[id]),token);
        }
        var newMarkup=old.Markup is {} m?m with {Cursor=terminal.Cursor,Originals=markups!}:null;
        var financial=source.Tab with {Cursor=terminal.Cursor,Original=tab with {Graph=after.Graph}};
        if(source.Tab.FinancialRoots is not null)
        {
            financial=WithFinancialRootSeries(financial,newMarkup?.Originals,token)!;
            if(financial.FinancialRoots is null)return null;
        }
        var leaf=old.PlanLeaf is {} held?held with {Leaf=actual.GetValueOrDefault(held.Leaf.Id,held.Leaf),
            Parent=actual.GetValueOrDefault(held.Parent.Id,held.Parent)}:null;
        var snapshot=old with {Cursor=terminal.Cursor,Data=projected,Financial=financial,Markup=newMarkup,PlanLeaf=leaf,
            Suppliers=supplier with {Cursor=terminal.Cursor,Originals=suppliers,
                InvoiceFact=invoice is null?null:invoice with {Cursor=terminal.Cursor,Originals=facts!}},
            Palette=old.Palette is {} palette?palette with {Cursor=terminal.Cursor}:null,OrdinarySales=sales};
        var prepared=PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts);
        return new(source,terminal,Materials:snapshot,MaterialsProjection:prepared);
    }
}
