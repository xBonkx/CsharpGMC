using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummaryLabelProjection(IReadOnlyDictionary<long,CostSummaryRow> Rows,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? Suppliers);

    // One atomic receipt for all members. Capture the mounted cost tab at
    // the same completed checkpoint as the estimate before leaving the UI.
    private AddressedCostRead? CaptureGroupLabelCostRead(EstimateGroupLabelRead offer,SqlWriteFeedCursor floor)
    {
        bool summary=offer.Command.IsSummaryGroupText;
        var tab=summary?_scopedSummaryFinancial:_scopedMaterialsFinancial;
        var cursor=summary?_scopedSummaryCursor:_scopedMaterialsCursor;
        if((summary ? _visibleEstimateMode!="summary" || _summaryMode!="same" || !ReferenceEquals(floor,_scopedSummaryOwner)
                    : _visibleEstimateMode!="materials" || _materialsMode!="same" || _materialsFilterDeferred) ||
            !ReferenceEquals(offer.Document,_estimate) || !ReferenceEquals(offer.Basis.Cursor,floor) ||
            !ReferenceEquals(floor,_scopedCursor) || !ReferenceEquals(floor,_scopedIdentityCursor) ||
            !ReferenceEquals(offer.Identity,_scopedEstimateIdentity) ||
            cursor is not {IsPartial:false} || !ReferenceEquals(cursor,summary?_summaryFeedBasis:_materialsFeedBasis) ||
            !cursor.IsSameCompletedCheckpoint(floor) ||
            (summary?_summaryFeedObserved:_materialsFeedObserved)?.IsSameCompletedCheckpoint(floor)!=true ||
            tab is not {Original.EstimateCells:false,FinancialRoots:{} roots} ||
            !FinancialBasisCurrent(tab,cursor) || tab.Original.Identity!=offer.Identity.Owner ||
            tab.Original.FixtureNonce!=offer.Identity.Nonce || tab.Original.Graph.HasOtherContract || tab.Original.SummaryLink is not null ||
            _scopedFeedKinds is not {} kinds || (summary?_summaryFeedKinds:_materialsFeedKinds)?.SetEquals(kinds)!=true ||
            offer.Members.Any(id=>!roots.Operands.TryGetValue(id,out var operand) || operand.ProcurementId is not null || operand.Fact.Value is not null))return null;
        var nonce=_scopedReadNonce;var session=_scopedSession;var connection=_sqlConnectionString;var contract=_contractId;
        bool Owner()=>!_detached && nonce==_scopedReadNonce && session==_scopedSession && connection==_sqlConnectionString &&
            contract==_contractId && !_serverConflict && _scopedUnresolved is null;
        var read=new CellReadback(offer.Document,offer.Cells,[(offer.Command,offer.Receipt)],
            FinancialRootOriginal:tab.Original,FinancialNoteSeries:roots,FinancialIdentitySource:offer.Identity);
        return summary ? CaptureAddressedSummaryRead(offer.Basis,read,floor,session,Owner,labelOnly:true)
            : CaptureAddressedMaterialsRead(offer.Basis,read,session,Owner,labelOnly:true,groupLabel:offer);
    }

    // Both pure labels and a disjoint label/numeric FIFO use the same actual
    // native receipt window and the same selected label projection. Money on
    // a different root cannot change a label's native preimage.
    private static SummaryLabelProjection? PrepareConfirmedSummaryLabelRows(AddressedCostRead source,
        OwnFinancialRootLabelRead verified,CostSummaryData baseline,SqlConnection conn,CancellationToken token)
    {
        if(source.Summary is not {} summary || source.CrossTab ||
            !ReferenceEquals(source.Readback.FinancialRootOriginal,source.Tab.Original) ||
            !ReferenceEquals(source.Readback.FinancialNoteSeries,source.Tab.FinancialRoots) ||
            source.Tab.FinancialRoots is not {} prior ||
            !ReferenceEquals(source.Tab,summary.Original.Financial) ||
            summary.Original.OrdinarySales is not null ||
            source.Tab.Original.Identity!=verified.Native.Original.Identity ||
            verified.Native.Original.EstimateCells || verified.Native.Original.SummaryLink is not null ||
            !CostSummaryOrigin.Matches(summary.Original.Data,conn,source.Readback.Document.ContractId) ||
            summary.Original.Data.DocumentTotals!=source.Readback.Document.Totals ||
            summary.Original.Data.SmrContract!=source.Readback.Document.Totals.Smr ||
            summary.Original.Data.RoundClientRows!=source.Readback.Document.RoundRows ||
            summary.Original.Data.RowRounding!=source.Readback.Document.RowRounding ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,verified.Sparse.Document))return null;
        var old=summary.Original;var ids=verified.LabelIds;
        if(ids.Count==0)return null;
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} beforeRows)return null;
        var rows=new Dictionary<long,CostSummaryRow>(ids.Count);
        var suppliers=old.Suppliers is null?null:new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(old.Suppliers);
        foreach(var (adapter,receipt) in source.Readback.Writes.Where(w=>w.Adapter is SqlEstimateIdentityCommand))
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlEstimateIdentityCommand command ||
                (command.IsSummaryGroupText ? source.Readback.Writes.Length!=1 || verified.Effects.Last.Count!=0 ||
                    receipt.Changes.Count!=ids.Count || receipt.Changes.Count<2 || !ids.SetEquals(receipt.Changes.Select(c=>c.Target.Id)) :
                    receipt.Changes.Count!=1) ||
                SqlServerCostSummary.PreparedSummaryTextRows(baseline,command.Intent.Changes,command,token:token) is not {} renamed ||
                renamed.Count!=receipt.Changes.Count)return null;
            // Exactly one projector call for the whole native group, not one
            // full Summary selection for every member of that same command.
            foreach(var delta in receipt.Changes)
            {
                token.ThrowIfCancellationRequested();
                if(delta.Target is not {Entity:SqlWriteEntity.Position,Field:"name" or "unit"} ||
                    !ids.Contains(delta.Target.Id) || !verified.Source.Rows.TryGetValue(delta.Target.Id,out var identity) ||
                    !verified.Native.Identity.Rows.TryGetValue(delta.Target.Id,out var terminal) ||
                    !prior.Operands.TryGetValue(delta.Target.Id,out var operand) ||
                    !beforeRows.TryGetValue(delta.Target.Id,out var row) ||
                    row is not {Work:false,Kids:false,Fact:false,FactPrice:null,ComponentCost:0m,ProcurementIdentityKnown:true,
                        NativeReadValues:{} sale,NativeCostValues:{SupplierKnown:true} costs,NativeComponents:{Complete:true,Count:0}} ||
                    row.SystemId!=identity.System || row.Name!=(identity.Name.Value as string??"") || row.Unit!=(identity.Unit.Value as string??"") ||
                    row.NativeProcurementId!=operand.ProcurementId || operand.Fact.Value is not null ||
                    !sale.MatchesSaleBefore("qty",identity.Quantity) || !sale.MatchesSaleBefore("price",operand.Sale.Price) ||
                    !sale.MatchesSaleDisplay(row.Qty,row.UPrice) || !costs.MatchesBefore("purchase_price",operand.Plan.Price) ||
                    !costs.MatchesBefore("cost_price",operand.Fact) || operand.WorkCost is not {} workCost || operand.WorkSell is not {} workSell ||
                    !costs.MatchesBefore("work_cost",workCost) || !costs.MatchesBefore("work_sell",workSell) ||
                    !renamed.TryGetValue(row.Id,out var projected) || projected.Work!=row.Work ||
                    projected.Name!=(terminal.Name.Value as string??"") || projected.Unit!=(terminal.Unit.Value as string??"") ||
                    !rows.TryAdd(row.Id,projected.RetainNativeSaleInputs(row)))return null;
                if(suppliers?.TryGetValue(row.Id,out var supplier)==true)
                {
                    if(!supplier.MatchesPublishedRow(row) || supplier.ObjectId!=verified.Source.Owner.ObjectId ||
                        !identity.Name.MatchesNative(supplier.PositionName) || !identity.Unit.MatchesNative(supplier.Unit) ||
                        !identity.Catalog.MatchesNative(supplier.CatalogId) || supplier.Form!=verified.Source.Owner.Form)return null;
                    suppliers[row.Id]=supplier with {PositionName=(string?)terminal.Name.Value,Unit=(string?)terminal.Unit.Value,
                        CatalogId=(long?)terminal.Catalog.Value};
                }
            }
        }
        if(!ids.SetEquals(rows.Keys))return null;
        return new(rows,suppliers);
    }

    // The mixed terminal packet already read all these native numeric
    // operands. Reuse the normal SQL-row decoder/finalizer once per changed
    // root, including SMR planning fields; do not SELECT Summary rows again.
    // Supplier, components and every unaddressed field retain their exact
    // mounted witness, as verified by the complete own-only receipt window.
    private static IReadOnlyDictionary<long,CostSummaryRow>? PrepareConfirmedSummaryNativeNumbers(
        CostSummaryData data,IReadOnlyDictionary<long,CostSummaryRow> originals,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> prior,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> actual,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteAppliedChange> changes,IReadOnlySet<long> labelIds,CancellationToken token,
        IReadOnlySet<long>? groupFactSales=null,bool companySystemWork=false)
    {
        var result=new Dictionary<long,CostSummaryRow>(originals.Count);
        var values=changes.Values.ToLookup(d=>d.Target.Id);
        foreach(var (id,old) in originals)
        {
            token.ThrowIfCancellationRequested();
            if(labelIds.Contains(id) || !prior.TryGetValue(id,out var before) ||
                !actual.TryGetValue(id,out var after) || !values.Contains(id) ||
                old is not {Kids:false,ComponentCost:0m,ProcurementIdentityKnown:true,
                    NativeReadValues:{} sale,NativeCostValues:{SupplierKnown:true} costs,NativeComponents:{Complete:true,Count:0}} ||
                !companySystemWork && old.Work || companySystemWork && values[id].Any(d=>!IsFinancialPlanningField(d.Target.Field)) ||
                before is not {Quantity:{} qty,WorkCost:{} workCost,WorkSell:{} workSell} ||
                after is not {Quantity:{} newQty,WorkCost:{} newCost,WorkSell:{} newSell} ||
                // Only the separately proved retail or independent System
                // work group may retain invoice fact; never a plan grant.
                (groupFactSales?.Contains(id)==true || companySystemWork && before.Fact.Value is not null ?
                    before.Fact.Value is not double fact || !double.IsFinite(fact) || !before.Fact.Equals(after.Fact) ||
                    before.ProcurementId is not >0 || !old.Fact || old.FactPrice!=Money.FromDouble(fact) ||
                    !companySystemWork && values[id].Any(d=>d.Target.Field!="price") :
                    old.Fact || old.FactPrice is not null || before.Fact.Value is not null || after.Fact.Value is not null) ||
                old.NativeProcurementId!=before.ProcurementId || before.ProcurementId!=after.ProcurementId ||
                !sale.MatchesSaleBefore("qty",qty) || !sale.MatchesSaleBefore("price",before.Sale.Price) ||
                !sale.MatchesSaleDisplay(old.Qty,old.UPrice) || !costs.MatchesBefore("purchase_price",before.Plan.Price) ||
                !costs.MatchesBefore("work_cost",workCost) || !costs.MatchesBefore("work_sell",workSell) ||
                !costs.MatchesBefore("cost_price",before.Fact) ||
                values[id].Any(d=>d.Target.Field is not ("qty" or "price" or "purchase_price" or "work_cost" or "work_sell") ||
                    !old.MatchesNativeNumber(d.Target.Field,d.Before)))return null;
            var fields=values[id].Aggregate((SqlPositionFeedFields)0,(mask,d)=>mask | SqlPositionFeedProjection.GroupFor(d.Target.Field));
            var next=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(old.Id,old.SystemId,old.Name,old.Unit,
                newQty.Value,after.Sale.Price.Value,after.Plan.Price.Value,newCost.Value,newSell.Value,after.Fact.Value,
                old.Supplier,old.CostColor,old.CostNote,true,after.ProcurementId,true,costs.SupplierId),
                roundClientRows:data.RoundClientRows).CaptureNativeComponents(NativeSummaryComponents.Empty);
            if(!SqlServerCostSummary.CanPatchPlanningRow(old,next,fields) ||
                values[id].Any(d=>!next.MatchesNativeNumber(d.Target.Field,d.After)) || !result.TryAdd(id,next))return null;
        }
        return result.Count==values.Count?result:null;
    }

    // The common parent already owns the unchanged financial graph; only
    // selected immutable labels/supplier witnesses change in this pure FIFO.
    private static AddressedCostReadback? PrepareAddressedSummaryLabelRead(AddressedCostRead source,
        OwnFinancialRootLabelRead verified,CancellationToken token,SqlConnection conn,SqlTransaction tx)
    {
        if(source.Summary is not {} summary || source.Tab.FinancialRoots is not {} prior ||
            !verified.LabelIds.SetEquals(verified.Operands.Keys) ||
            source.Readback.Document.Totals!=verified.Sparse.Document.Totals)return null;
        var old=summary.Original;var cursor=verified.Sparse.Financial.Cursor;
        var ids=verified.LabelIds;
        var (baseline,cache)=SummaryAckBasis(summary,token);
        if(PrepareConfirmedSummaryLabelRows(source,verified,baseline,conn,token) is not {} labels)return null;
        var plans=old.Plans is null?null:new Dictionary<long,SqlMaterialMarkupOriginal>(old.Plans);
        if(plans is not null)
            foreach(var id in ids)
                if(plans.TryGetValue(id,out var plan))
                {
                    if(!ReferenceEquals(plan,prior.Operands.GetValueOrDefault(id)))return null;
                    plans[id]=verified.Operands[id];
                }
        var projectedData=SqlServerCostSummary.OverlaySummaryMoney(baseline,[labels.Rows],summary.Options.MissingMask,out _,token);
        if(projectedData is null)return null;

        // The native label and catalog proof also advances the same typed
        // writer authority. Keep all existing per-field capabilities, never
        // borrow a parent estimate cell as a Summary/group numeric role.
        var numbers=old.Numbers;
        if(numbers is {} retained)
        {
            if(retained.Notes.Keys.Any(ids.Contains) || retained.AdditionalText.Keys.Any(k=>ids.Contains(k.Id)))return null;
            var next=new Dictionary<(long,string),SqlScopedNumericCell>(retained.Numbers);
            foreach(var (key,cell) in retained.Numbers.Where(p=>ids.Contains(p.Key.Id)))
            {
                if(AdvanceLabelNumber(cell,verified) is not {} native)return null;
                next[key]=native;
            }
            numbers=retained with {Numbers=next};
        }
        var groupPrices=source.Tab.GroupPrices;
        if(groupPrices is not null)
        {
            var next=new Dictionary<(long,string),SqlScopedNumericCell>(groupPrices);
            foreach(var (key,cell) in groupPrices.Where(p=>ids.Contains(p.Key.Item1)))
            {
                if(AdvanceLabelNumber(cell,verified) is not {} native)return null;
                next[key]=native;
            }
            groupPrices=next;
        }
        var financial=source.Tab with {Cursor=cursor,Original=verified.Native.Original,FinancialRoots=verified.Native.Roots,GroupPrices=groupPrices};
        var numberedPlan=old.NumberedPlan is {} ownPlan?AdvanceOrdinarySummaryPlanRole(ownPlan,source.Tab,verified.Sparse.Financial):null;
        if(old.NumberedPlan is not null && numberedPlan is null)return null;
        var snapshot=old with {Data=projectedData,Numbers=numbers,Financial=financial,Plans=plans,
            Suppliers=labels.Suppliers,NumberedPlan=numberedPlan};
        // RefreshSummaryIndices and the projection's existing amount-delta
        // cache retain the unaffected groups/financial rows, while a changed
        // label is always considered for grouping, search and sort.
        var prepared=PrepareSummaryProjection(projectedData,summary.Options,token,cache);
        return new(source,verified.Sparse.Financial,Summary:snapshot,SummaryProjection:prepared);
    }
}
