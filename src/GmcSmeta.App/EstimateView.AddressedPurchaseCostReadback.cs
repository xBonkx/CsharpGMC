using System.IO;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // These are captured view owners, never an alternative SQL receipt reader.
    // The parent worker must attach this result ONLY when its addressed native
    // readback proved the complete own-only checkpoint (not a full-read match).
    private sealed record AddressedMaterialsSeed(ScopedMaterialsSnapshot Original,
        MaterialsProjectionOptions Options, MaterialsPreparationCounts Counts, long PreviewClock);
    private sealed record AddressedSummarySeed(OwnedSummarySnapshot Original,
        SummaryProjectionOptions Options, SummaryPreparationCache Cache);
    private sealed record AddressedCostRead(ScopedFinancialBasis Parent, CellReadback Readback,
        ScopedFinancialBasis Tab, IReadOnlySet<string> Kinds, Guid Session, Func<bool> ViewCurrent,
        AddressedMaterialsSeed? Materials = null, AddressedSummarySeed? Summary = null);
    private sealed record AddressedCostReadback(AddressedCostRead Source, ScopedFinancialBasis Parent,
        ScopedMaterialsSnapshot? Materials = null, MaterialsPreparedProjection? MaterialsProjection = null,
        OwnedSummarySnapshot? Summary = null, PreparedSummaryProjection? SummaryProjection = null);

    // Used by the parent exact-prefix collector; the common FIFO and receipt
    // barriers still provide the actual per-operation admission.
    private bool CostAddressedPurchaseOwnerCurrent(ScopedCellBurst burst,bool financialPlanSeries=false)
    {
        if ((!financialPlanSeries && !burst.AddressedPurchaseLane || financialPlanSeries &&
             (burst.FinancialRootBasis is null || burst.AddressedPurchaseLane)) || burst.CostTabOwner?.Invoke()!=true ||
            burst.Arrival is not null || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            _scopedEstimateFinancial is not {} parent || !ReferenceEquals(parent.Cursor,burst.Cursor))
        { StartupTrace.Mark("addressed_cost_prefix_owner_refused"); return false; }
        bool summary=_visibleEstimateMode=="summary";
        if (!summary && _visibleEstimateMode!="materials") return false;
        var basis=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        var seen=summary?_summaryFeedObserved:_materialsFeedObserved;
        var kinds=summary?_summaryFeedKinds:_materialsFeedKinds;
        if(basis is null || cursor is null || seen is null ||
            financialPlanSeries && !ReferenceEquals(basis,burst.FinancialRootBasis))
        { StartupTrace.Mark("addressed_cost_prefix_native_missing"); return false; }
        if(!ReferenceEquals(cursor,basis.Cursor) || !cursor.IsCompletedContinuationOf(burst.Cursor) || cursor.Version!=burst.Cursor.Version)
        { StartupTrace.Mark("addressed_cost_prefix_cursor_refused"); return false; }
        if(!seen.IsCompletedContinuationOf(cursor) || seen.Version!=cursor.Version)
        { StartupTrace.Mark("addressed_cost_prefix_observed_refused"); return false; }
        if(!ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) || kinds is null || _scopedFeedKinds?.SetEquals(kinds)!=true)
        { StartupTrace.Mark("addressed_cost_prefix_feed_refused"); return false; }
        if(basis.Original.Identity!=parent.Original.Identity || basis.Original.FixtureNonce!=parent.Original.FixtureNonce ||
            summary && !ReferenceEquals(_scopedSummaryOwner,burst.Cursor))
        { StartupTrace.Mark("addressed_cost_prefix_identity_refused"); return false; }
        StartupTrace.Mark("addressed_cost_prefix_exact"); return true;
    }

    // Freeze ONLY the currently mounted cost table. The other tabs retain their
    // ordinary invalidation rules; a tab/filter/visit change falls back to SQL.
    private AddressedCostRead? CaptureAddressedCostRead(CellReadback? readback,
        ScopedFinancialBasis? parent, SqlWriteFeedCursor? floor)
    {
        if(readback is not {} read || parent is null || floor is null ||
            !ReferenceEquals(parent.Cursor,floor) || _scopedCellBurst is not {} burst || read.Writes.Length==0)
            return null;
        bool financialPlanSeries=read.FinancialRootOriginal is not null;
        if(!CostAddressedPurchaseOwnerCurrent(burst,financialPlanSeries) ||
            (financialPlanSeries ? !ReferenceEquals(read.FinancialRootOriginal,burst.FinancialRootBasis?.Original) ||
                read.Writes.Any(w=>w.Adapter is not SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} root ||
                    root.OwnFinancialRootValue(w.Receipt,_scopedSession) is not {Target.Field:"purchase_price"})
                : read.Writes.Any(w=>w.Adapter is not SqlFinancialGraphCommand {IsAddressedPurchase:true})))return null;
        var nonce=_scopedReadNonce; var contract=_contractId; var connection=_sqlConnectionString; var session=_scopedSession;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && contract==_contractId && session==_scopedSession &&
            connection==_sqlConnectionString && !_serverConflict && _scopedUnresolved is null;
        if(_visibleEstimateMode=="materials" && _materialsMode=="kp" &&
            !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _materialsSupplierPublication is null && _materialsRevision==_serverRevision &&
            _materialsData is {Locked:false} data && _scopedMaterialsFinancial is {} tab &&
            _scopedMaterialsCursor is {} cursor && _materialsFeedKinds is {} kinds &&
            MaterialsGrid is {} grid && !HasGridEdit(grid))
        {
            var supplier=_scopedMaterialsSupplier; var markup=_scopedMaterialsMarkup; var palette=_scopedMaterialsPalette;
            if((supplier is not null && !ReferenceEquals(supplier.Cursor,cursor)) ||
                (supplier?.InvoiceFact is {} invoice && !ReferenceEquals(invoice.Cursor,cursor)) ||
                !ReferenceEquals(supplier?.InvoiceFact,_scopedMaterialsInvoiceFact) ||
                (markup is not null && !ReferenceEquals(markup.Cursor,cursor)) ||
                (palette is not null && !ReferenceEquals(palette.Cursor,cursor))) return null;
            var old=new ScopedMaterialsSnapshot(cursor,data,_scopedMaterialsCells,_scopedMaterialsArticles,kinds,supplier,false)
            {
                Markup=markup, Palette=palette, Financial=tab, OrdinarySales=_publishedMaterialsOrdinarySales,
                PlanLeaf=_materialsPlanLeaf
            };
            var visit=_materialsFeedVisit; var load=_materialsLoadVersion; var order=_materialsOrderVersion;
            var revision=_materialsRevision; var items=grid.ItemsSource; var seen=_materialsFeedObserved;
            var options=CaptureMaterialsProjectionOptions(); var filter=CaptureMaterialsFilter();
            bool Current()=>Owner() && _visibleEstimateMode=="materials" && _materialsMode=="kp" &&
                _materialsFeedVisit==visit && _materialsLoadVersion==load && _materialsOrderVersion==order &&
                _materialsRevision==revision && _materialsSort==options.Sort && CaptureMaterialsFilter()==filter &&
                !_materialsSearchDirty && !_materialsLoading && !_materialsBusy && !HasGridEdit(grid) &&
                ReferenceEquals(data,_materialsData) && ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
                ReferenceEquals(old.Cursor,_scopedMaterialsCursor) && ReferenceEquals(old.Cursor,_materialsFeedBasis) &&
                ReferenceEquals(seen,_materialsFeedObserved) && ReferenceEquals(kinds,_materialsFeedKinds) &&
                ReferenceEquals(tab,_scopedMaterialsFinancial) && ReferenceEquals(old.Cells,_scopedMaterialsCells) &&
                ReferenceEquals(old.Articles,_scopedMaterialsArticles) && ReferenceEquals(old.Suppliers,_scopedMaterialsSupplier) &&
                ReferenceEquals(old.Suppliers?.InvoiceFact,_scopedMaterialsInvoiceFact) &&
                ReferenceEquals(old.Markup,_scopedMaterialsMarkup) && ReferenceEquals(old.Palette,_scopedMaterialsPalette) &&
                ReferenceEquals(old.OrdinarySales,_publishedMaterialsOrdinarySales) && ReferenceEquals(old.PlanLeaf,_materialsPlanLeaf);
            return new(parent,read,tab,kinds,session,Current,Materials:new(old,options,CaptureMaterialsPreparationCounts(),CaptureMaterialsSalePreviewReadback()));
        }
        if(_visibleEstimateMode=="summary" && _summaryMode=="kp" && ScopedSummaryUnfiltered &&
            !_summaryLoading && !_summaryBusy && !_summaryReadOnlyShape && !_summarySearchDirty &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            _summaryRevision==_serverRevision && _costSummaryData is {} summary &&
            _scopedSummaryFinancial is {} financial && _scopedSummaryTotalsRules is {} rules &&
            _scopedSummaryCursor is {} basis && _summaryFeedKinds is {} enabled && SummaryGrid is {} summaryGrid &&
            !HasGridEdit(summaryGrid))
        {
            var old=new OwnedSummarySnapshot(summary,_scopedSummaryNumbers,_scopedSummaryArticles,_scopedSummaryTransfer,false,_scopedSummarySuppliers,rules)
            {
                Financial=financial, NumberedPlan=_scopedSummaryNumberedPlan, Plans=_scopedSummaryPlans,
                OrdinarySales=_summaryOrdinarySales
            };
            var options=CaptureSummaryProjectionOptions();var cache=CaptureSummaryPreparationCache();
            var visit=_summaryFeedVisit; var load=_summaryLoadVersion; var filter=_summaryTransportFilterVersion;
            var revision=_summaryRevision; var items=summaryGrid.ItemsSource; var seen=_summaryFeedObserved;
            bool Current()=>Owner() && _visibleEstimateMode=="summary" && _summaryMode=="kp" &&
                _summaryFeedVisit==visit && _summaryLoadVersion==load && _summaryTransportFilterVersion==filter &&
                _summaryRevision==revision && SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),options) &&
                !_summarySearchDirty && !_summaryLoading && !_summaryBusy && !_summaryReadOnlyShape &&
                _summaryDeferredRows is null && !HasGridEdit(summaryGrid) &&
                ReferenceEquals(summary,_costSummaryData) && ReferenceEquals(summaryGrid,SummaryGrid) &&
                ReferenceEquals(items,summaryGrid.ItemsSource) && ReferenceEquals(basis,_scopedSummaryCursor) &&
                ReferenceEquals(basis,_summaryFeedBasis) && ReferenceEquals(seen,_summaryFeedObserved) &&
                ReferenceEquals(floor,_scopedSummaryOwner) && ReferenceEquals(enabled,_summaryFeedKinds) &&
                ReferenceEquals(financial,_scopedSummaryFinancial) && ReferenceEquals(old.Numbers,_scopedSummaryNumbers) &&
                ReferenceEquals(old.Articles,_scopedSummaryArticles) && ReferenceEquals(old.Transfer,_scopedSummaryTransfer) &&
                ReferenceEquals(old.Rules,_scopedSummaryTotalsRules) && ReferenceEquals(old.Suppliers,_scopedSummarySuppliers) &&
                ReferenceEquals(old.NumberedPlan,_scopedSummaryNumberedPlan) && ReferenceEquals(old.Plans,_scopedSummaryPlans) &&
                Equals(old.OrdinarySales,_summaryOrdinarySales);
            return new(parent,read,financial,enabled,session,Current,Summary:new(old,options,cache));
        }
        return null;
    }

    private static AddressedCostReadback? PrepareAddressedCostRead(AddressedCostRead? captured,
        CompanyScalarSparse verified,IReadOnlySet<string> kinds,CancellationToken token,OwnFinancialRootRead? financialRead=null)
    {
        if(captured is not {} source || !source.Kinds.SetEquals(kinds) ||
            verified.IdentityReceipts is not {} operations ||
            !operations.SetEquals(source.Readback.Writes.Select(w=>w.Receipt.OperationId)) ||
            verified.Financial.Original.Identity!=source.Parent.Original.Identity ||
            !verified.Financial.Cursor.IsCompletedContinuationOf(source.Parent.Cursor)) return null;
        try
        {
            var before=source.Parent.Original;var after=verified.Financial.Original;
            var financialPlanSeries=source.Readback.FinancialRootOriginal is not null;
            var oldPlans=source.Materials?.Original.Markup?.Originals ?? source.Summary?.Original.Plans;
            var oldSeries=source.Tab.FinancialRoots;
            if(financialPlanSeries && (oldPlans is null || oldSeries is null || financialRead is null ||
                !ReferenceEquals(source.Readback.FinancialRootOriginal,source.Tab.Original) ||
                !ReferenceEquals(financialRead.Financial.Cursor,verified.Financial.Cursor) ||
                !ReferenceEquals(financialRead.Financial.Original.Graph,after.Graph) ||
                !financialRead.Operations.SetEquals(operations) ||
                financialRead.Writes.Length!=source.Readback.Writes.Length ||
                financialRead.Writes.Where((w,i)=>!ReferenceEquals(w.Command,source.Readback.Writes[i].Adapter) ||
                    !ReferenceEquals(w.Receipt,source.Readback.Writes[i].Receipt)).Any()))return null;
            var values=new Dictionary<long,SqlWriteAppliedChange>();
            var planOperands=new Dictionary<long,SqlMaterialMarkupOriginal>();
            foreach(var (adapter,receipt) in source.Readback.Writes)
            {
                token.ThrowIfCancellationRequested();
                if(adapter is not SqlFinancialGraphCommand writer)return null;
                var change=financialPlanSeries?writer.OwnFinancialRootValue(receipt,source.Session):
                    writer.OwnAddressedPurchase(before,receipt,source.Session);
                if(change is null || change.Target.Field!="purchase_price" ||
                    !before.Graph.Cells.TryGetValue(change.Target,out var original) || !change.Before.Equals(original) ||
                    !after.Graph.Cells.TryGetValue(change.Target,out var terminal) || !change.After.Equals(terminal) ||
                    !values.TryAdd(change.Target.Id,change)) return null;
                if(financialPlanSeries)
                {
                    var id=change.Target.Id;
                    if(!oldPlans!.TryGetValue(id,out var operand) ||
                        !oldSeries!.Operands.TryGetValue(id,out var priorOperand) || !ReferenceEquals(operand,priorOperand) ||
                        !financialRead!.Values.TryGetValue(id,out var applied) || applied!=change ||
                        !financialRead.Operands.TryGetValue(id,out var actual) ||
                        operand.ProcurementId is not >0 || operand.ProcurementId!=actual.ProcurementId ||
                        operand.Fact.Value is not null || actual.Fact.Value is not null ||
                        !operand.Plan.Price.Equals(change.Before) || !actual.Plan.Price.Equals(change.After) ||
                        !operand.Sale.Price.Equals(actual.Sale.Price) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Plan.Identity,actual.Plan.Identity) ||
                        !SqlPlainPositionRead.SameIdentity(operand.Sale.Identity,actual.Sale.Identity) ||
                        !operand.Plan.Formulas.Equals(actual.Plan.Formulas) || !operand.Sale.Formulas.Equals(actual.Sale.Formulas) ||
                        !before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map) ||
                        !after.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var nextMap) || !map.Equals(nextMap))return null;
                    planOperands.Add(id,operand);
                }
            }
            var ids=values.Keys.ToHashSet();
            // The complete tab role can be retained only if it owned the same
            // preimage. Use one advanced native graph, not another SQL graph read.
            bool SameGraph(SqlFinancialGraphOriginal original)
            {
                if(original.Identity!=before.Identity || original.FixtureNonce!=before.FixtureNonce ||
                    original.Graph.OwnerId!=before.Graph.OwnerId || original.Graph.HasOtherContract!=before.Graph.HasOtherContract)
                    return false;
                if(ReferenceEquals(original.Graph,before.Graph))return true;
                var cells=before.Graph.Cells;var other=original.Graph.Cells;
                return cells.Count==other.Count && cells.All(p=>
                {
                    token.ThrowIfCancellationRequested();
                    return other.TryGetValue(p.Key,out var value)&&p.Value.Equals(value);
                });
            }
            ScopedFinancialBasis Advance(ScopedFinancialBasis old)
            {
                if(old.Original.AddressedPurchases is not null || old.EstimateSales is not null ||
                    old.Cursor.Version!=source.Parent.Cursor.Version || !old.Cursor.IsCompletedContinuationOf(source.Parent.Cursor) ||
                    (financialPlanSeries ? !ReferenceEquals(old,source.Tab) || !ReferenceEquals(old.Original,source.Readback.FinancialRootOriginal)
                        : !SameGraph(old.Original)))throw new InvalidDataException("Unproved cost graph role");
                var advanced=old with {Cursor=verified.Financial.Cursor,Original=old.Original with {Graph=after.Graph}};
                if(!financialPlanSeries)return advanced;
                // The parent core reader has already proved all actual roots
                // and this exact initial tab graph. Retain the same typed
                // candidate map; replace only its changed native operands.
                var next=oldSeries!.AdvanceOwn(advanced.Original,financialRead!.Writes,financialRead.Operands,source.Session);
                return next is not null?advanced with {FinancialRoots=next}:
                    throw new InvalidDataException("Unproved cost financial root continuation");
            }
            var financial=Advance(source.Tab);var cursor=financial.Cursor;
            decimal? Amount(SqlWriteValue v)=>v.Value switch {null=>null,double d when double.IsFinite(d)=>Money.FromDouble(d),
                _=>throw new InvalidDataException("Expected literal native money")};
            bool MatchesOperands(long id,decimal qty,decimal sale) =>
                before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"qty"),out var rawQty) && (Amount(rawQty)??0m)==qty &&
                before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"price"),out var rawSale) && (Amount(rawSale)??0m)==sale;
            // Every changed native plan operand (including optional bulk markup)
            // must match its old raw witness, never a formatted price.
            IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? AdvancePlans(IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>? old)
            {
                if(old is null)return null;
                Dictionary<long,SqlMaterialMarkupOriginal>? updated=null;
                foreach(var (id,delta) in values)
                {
                    if(!old.TryGetValue(id,out var row))continue;
                    var plan=row.Plan;var sale=row.Sale;
                    if((financialPlanSeries ? !planOperands.TryGetValue(id,out var capturedPlan) || !ReferenceEquals(row,capturedPlan)
                        : row.ProcurementId is not null) || row.Fact.Value is not null || plan.PositionId!=id ||
                        sale.PositionId!=id || plan.Field!=SqlPositionNumericField.PurchasePrice ||
                        sale.Field!=SqlPositionNumericField.SalePrice || plan.ContractId!=before.Identity.ContractId ||
                        plan.ProtocolEpoch!=cursor.ProtocolEpoch || plan.MarkupCost is not null ||
                        !plan.Price.Equals(delta.Before) || plan.FormulaEvidence.Value is not null ||
                        !before.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var map) ||
                        !plan.Formulas.Equals(map) || !sale.Formulas.Equals(map))
                        throw new InvalidDataException("Unproved plan operand");
                    if(financialPlanSeries)
                    {
                        if(sale.MarkupCost is not null)throw new InvalidDataException("Unproved extra sale markup witness");
                        // This very native operand was verified in the parent
                        // Snapshot and installed in AdvanceOwn. Share the
                        // immutable value, not another reconstructed witness.
                        (updated??=new(old))[id]=financialRead!.Operands[id];
                        continue;
                    }
                    if(sale.MarkupCost is {} cost)
                    {
                        if(!cost.Equals(delta.Before))throw new InvalidDataException("Unproved sale markup operand");
                        sale=new(sale.Identity,sale.Price,sale.Formulas,sale.Field,delta.After);
                    }
                    (updated??=new(old))[id]=row with {Sale=sale,Plan=new(plan.Identity,delta.After,plan.Formulas,plan.Field)};
                }
                return updated??old;
            }
            // These cells retain only their own field and formula token.
            ScopedCells? AdvanceNumbers(ScopedCells? old)
            {
                if(old is null)return null;
                Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
                foreach(var (id,delta) in values)
                {
                    if(!old.Numbers.TryGetValue((id,"purchase_price"),out var cell))continue;
                    if(cell.ContractId!=before.Identity.ContractId || cell.PositionId!=id ||
                        cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.Field!=SqlPositionNumericField.PurchasePrice ||
                        cell.FormulaEvidence.Value is not null || !cell.Value.Equals(delta.Before))
                        throw new InvalidDataException("Unproved cost cell");
                    (numbers??=new(old.Numbers))[(id,"purchase_price")]=new(cell.Identity,cell.Field,delta.After,cell.FormulaEvidence);
                }
                return numbers is null?old:old with {Numbers=numbers};
            }
            // Carry only existing native sale witnesses. The exact own-only
            // purchase continuation preserves their qty/price and row identity.
            OrdinarySalePublication<T>? CarrySales<T>(OrdinarySalePublication<T>? old,object oldData,object newData,
                IReadOnlyList<T> oldRows,IReadOnlyList<T> nextRows) where T:class
            {
                if(old is null)return null;
                if(oldRows.Count!=nextRows.Count)throw new InvalidDataException("Cost membership changed");
                var items=new List<(T,OrdinarySaleEvidence)>();
                for(int i=0;i<oldRows.Count;i++)
                {
                    token.ThrowIfCancellationRequested();
                    if(old.For(oldData,source.Tab.Cursor,oldRows[i]) is {} sale)items.Add((nextRows[i],sale));
                }
                return new(newData,cursor,items);
            }

            if(source.Materials is {} material)
            {
                var old=material.Original;var applied=new HashSet<long>();
                var projected=MaterialsProjection.PreviewRows(old.Data,ids,p=>
                {
                    token.ThrowIfCancellationRequested();
                    if(!applied.Add(p.Id) || p.ParentId is not null || p.Work || p.IsAreaSummary ||
                        p.Fact is not null || (financialPlanSeries ? !planOperands.TryGetValue(p.Id,out var operand) ||
                            p.NativeProcurementId!=operand.ProcurementId || operand.Plan.Identity.SystemId!=p.SystemId ||
                            (operand.Plan.Identity.Name.Value as string??"")!=p.Name || (operand.Plan.Identity.Unit.Value as string??"")!=p.Unit :
                            p.NativeProcurementId is not null || p.Supplier.Length!=0 ||
                            !before.AddressedPurchases!.TryGetValue(p.Id,out var proof) || !proof.MatchesDisplay(before,p.Id,p.SystemId,p.Name,p.Unit)) ||
                        p.Plan!=Amount(values[p.Id].Before) || !MatchesOperands(p.Id,p.Qty,p.Price))throw new InvalidDataException("Stale Materials row");
                    return p with {Plan=Amount(values[p.Id].After)};
                });
                if(!applied.SetEquals(ids))return null;
                var supplier=old.Suppliers;
                if(supplier is not null)
                {
                    var invoice=supplier.InvoiceFact;
                    if(!financialPlanSeries)
                    {
                        if(ids.Any(id=>supplier.Originals.ContainsKey(id) || invoice?.Originals.ContainsKey(id)==true ||
                            invoice?.MarkupSales?.ContainsKey(id)==true || invoice?.MarkupPlans?.ContainsKey(id)==true))return null;
                    }
                    else
                    {
                        // The terminal parent already verified this same existing
                        // procurement row and NULL fact. Retain its own unchanged
                        // supplier/fact witness, advance only any native planned cell.
                        Dictionary<long,SqlScopedNumericCell>? invoicePlans=null;
                        foreach(var (id,delta) in values)
                        {
                            var operand=planOperands[id];
                            bool SameProcurement(SqlProcurementFieldOriginal witness)=>witness.ProcurementId==operand.ProcurementId &&
                                witness.PositionId==id && witness.ContractId==before.Identity.ContractId &&
                                witness.ProtocolEpoch==cursor.ProtocolEpoch && witness.NativeParentId is null &&
                                !witness.DocumentLocked && SqlPlainPositionRead.SameIdentity(witness.Identity,operand.Plan.Identity);
                            if(supplier.Absent.ContainsKey(id) || supplier.Originals.TryGetValue(id,out var supplierWitness) &&
                                (supplierWitness.Field!=SqlProcurementField.Supplier || !SameProcurement(supplierWitness)))return null;
                            if(invoice?.Originals.TryGetValue(id,out var fact)==true &&
                                (fact.Field!=SqlProcurementField.FactCost || fact.Value.Value is not null || !SameProcurement(fact)))return null;
                            if(invoice?.MarkupPlans?.TryGetValue(id,out var cell)==true)
                            {
                                if(cell.PositionId!=id || cell.Field!=SqlPositionNumericField.PurchasePrice ||
                                    !SqlPlainPositionRead.SameIdentity(cell.Identity,operand.Plan.Identity) ||
                                    cell.FormulaEvidence.Value is not null || !cell.Value.Equals(delta.Before))return null;
                                (invoicePlans??=new(invoice.MarkupPlans))[id]=new(cell.Identity,cell.Field,delta.After,cell.FormulaEvidence);
                            }
                            if(invoice?.MarkupSales?.TryGetValue(id,out var sale)==true &&
                                (sale.PositionId!=id || sale.Field!=SqlPositionNumericField.SalePrice ||
                                 !SqlPlainPositionRead.SameIdentity(sale.Identity,operand.Sale.Identity) ||
                                 !sale.Value.Equals(operand.Sale.Price) || !sale.FormulaEvidence.Equals(operand.Sale.FormulaEvidence)))return null;
                        }
                        if(invoicePlans is not null)invoice=invoice! with {MarkupPlans=invoicePlans};
                    }
                    supplier=supplier with {Cursor=cursor,InvoiceFact=invoice is null?null:invoice with {Cursor=cursor}};
                }
                if(old.PlanLeaf is {} leaf && (ids.Contains(leaf.Leaf.Id)||ids.Contains(leaf.Parent.Id)))return null;
                var markup=old.Markup is {} m?m with {Cursor=cursor,Originals=AdvancePlans(m.Originals)!}:null;
                if(!financialPlanSeries)financial=WithFinancialRootSeries(financial,markup?.Originals,token)!;
                var snapshot=old with
                {
                    Cursor=cursor,Data=projected,Cells=AdvanceNumbers(old.Cells),Suppliers=supplier,Financial=financial,
                    Markup=markup,Palette=old.Palette is {} palette?palette with {Cursor=cursor}:null,
                    OrdinarySales=CarrySales(old.OrdinarySales,old.Data,projected,old.Data.Positions,projected.Positions)
                };
                var prepared=PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts);
                return new(source,verified.Financial,Materials:snapshot,MaterialsProjection:prepared);
            }
            if(source.Summary is {} summary)
            {
                var old=summary.Original;
                var changes=values.Values.Select(v=>new SqlWriteChange(v.Target,v.Before,v.After)).ToArray();
                var money=SqlServerCostSummary.PreparedMoneyRows(old.Data,ids,changes);
                if(!ids.SetEquals(money.Keys) || money.Any(p=>p.Value is not
                    {ProcurementIdentityKnown:true,Fact:false,FactPrice:null,Kids:false,Work:false} ||
                    (financialPlanSeries ? !planOperands.TryGetValue(p.Key,out var operand) ||
                        p.Value.NativeProcurementId!=operand.ProcurementId || operand.Plan.Identity.SystemId!=p.Value.SystemId ||
                        (operand.Plan.Identity.Name.Value as string??"")!=p.Value.Name ||
                        (operand.Plan.Identity.Unit.Value as string??"")!=p.Value.Unit ||
                        p.Value.Plan!=Amount(values[p.Key].After) :
                        p.Value.NativeProcurementId is not null || p.Value.Supplier.Length!=0 ||
                        !before.AddressedPurchases!.TryGetValue(p.Key,out var proof) ||
                        !proof.MatchesDisplay(before,p.Key,p.Value.SystemId,p.Value.Name,p.Value.Unit)) ||
                    !MatchesOperands(p.Key,p.Value.Qty,p.Value.UPrice)))return null;
                if(SqlServerCostSummary.OverlaySummaryMoney(old.Data,[money],summary.Options.MissingMask,out _,token) is not {} projected)
                    return null;
                if(financialPlanSeries)
                {
                    if(old.NumberedPlan is not null)return null;
                    foreach(var (id,operand) in planOperands)
                    {
                        var identity=operand.Plan.Identity;
                        if(old.Suppliers?.TryGetValue(id,out var witness)==true &&
                            (witness.IsProcurementAbsent || witness.ProcurementId!=operand.ProcurementId ||
                                witness.NativeInvoiceFact.HasValue || witness.SystemId!=identity.SystemId ||
                                witness.ObjectId!=identity.ObjectId || !identity.Name.Equals(SqlWriteValue.From(witness.PositionName)) ||
                                !identity.Unit.Equals(SqlWriteValue.From(witness.Unit)) ||
                                !identity.Form.Equals(SqlWriteValue.From(witness.Form)) ||
                                !identity.CatalogId.Equals(SqlWriteValue.From(witness.CatalogId))))return null;
                    }
                }
                else if(ids.Any(id=>old.Suppliers?.TryGetValue(id,out var w)==true&&!w.IsProcurementAbsent))return null;
                var sales=old.OrdinarySales is {} proven &&
                    CarrySales(proven.Publication,old.Data,projected,old.Data.Rows,projected.Rows) is {} next
                        ? (proven.Nonce,next) : ((string,OrdinarySalePublication<CostSummaryRow>)?)null;
                var snapshot=old with
                {
                    Data=projected,Numbers=AdvanceNumbers(old.Numbers),Financial=financial,Plans=AdvancePlans(old.Plans),
                    NumberedPlan=old.NumberedPlan is {} numbered?Advance(numbered):null,OrdinarySales=sales
                };
                var prepared=PrepareSummaryProjection(projected,summary.Options,token,summary.Cache);
                return new(source,verified.Financial,Summary:snapshot,SummaryProjection:prepared);
            }
            return null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {return null;} // Failed proof: normal complete cost snapshot, no write replay.
    }

    // SetDocument calls this BEFORE invalidating Summary and again at the actual
    // publication edge. The current parent has already advanced; cost view
    // references are still the old capture and may have been retired meanwhile.
    private bool AddressedCostPublicationCurrent(EstimateLoad? loaded,string mode)
    {
        if(loaded?.AddressedCostReadback is not {} readback || loaded.FeedHistoryLost ||
            _visibleEstimateMode!=mode || !ReferenceEquals(readback.Parent.Cursor,_scopedCursor) ||
            !ReferenceEquals(readback.Parent.Original.Graph,_scopedEstimateFinancial?.Original.Graph) ||
            !readback.Source.ViewCurrent())return false;
        return mode=="materials"?readback.Materials is not null && readback.MaterialsProjection is not null:
            mode=="summary" && readback.Summary is not null && readback.SummaryProjection is not null;
    }

    private bool TryPublishAddressedCostReadback(EstimateLoad? loaded,Func<bool> current)
    {
        var mode=_visibleEstimateMode;
        if(!current() || !AddressedCostPublicationCurrent(loaded,mode) || loaded!.AddressedCostReadback is not {} readback)
            return false;
        if(readback.Materials is {} material && readback.MaterialsProjection is {} materialsPrepared)
        {
            PublishScopedMaterialsSnapshot(material,materialsPrepared,loaded.Revision,
                pricePreviewReadback:readback.Source.Materials!.PreviewClock);
            if(current() && ReferenceEquals(material.Cursor,_scopedMaterialsCursor) &&
                ReferenceEquals(material.Data,_materialsData) && _materialsRevision==loaded.Revision)
            {StartupTrace.Mark(readback.Source.Readback.FinancialRootOriginal is not null?
                "materials_scoped_financial_plan_sparse":"materials_scoped_addressed_purchase_sparse");return true;}
            return false;
        }
        if(readback.Summary is {} summary && readback.SummaryProjection is {} summaryPrepared)
        {
            ResetSummaryMoneyDrafts(); // only the authoritative frame survives
            if(!current() || !AddressedCostPublicationCurrent(loaded,"summary"))return false;
            PublishLoadedSummary(summary.Data,summaryPrepared,loaded.Revision,null,readback.Parent.Cursor,
                readback.Parent.Cursor,summary,readback.Source.Kinds);
            if(current() && ReferenceEquals(summary.Data,_costSummaryData) &&
                ReferenceEquals(readback.Parent.Cursor,_scopedSummaryCursor) && _summaryRevision==loaded.Revision)
            {StartupTrace.Mark(readback.Source.Readback.FinancialRootOriginal is not null?
                "summary_scoped_financial_plan_sparse":"summary_scoped_addressed_purchase_sparse");return true;}
        }
        return false;
    }
}
