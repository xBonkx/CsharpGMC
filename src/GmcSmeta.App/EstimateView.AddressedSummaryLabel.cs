using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // The common parent's exact native label/receipt read already owns the
    // entire unchanged financial graph. Rebuild only this view's immutable
    // labels/group/search projection; no separate Summary SQL graph or sums.
    private static AddressedCostReadback? PrepareAddressedSummaryLabelRead(AddressedCostRead source,
        OwnFinancialRootLabelRead verified,CancellationToken token,SqlConnection conn,SqlTransaction tx)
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
            source.Readback.Document.Totals!=verified.Sparse.Document.Totals ||
            !EstimateReader.SameFinancialReuseTerms(source.Readback.Document,verified.Sparse.Document))return null;
        var old=summary.Original;var cursor=verified.Sparse.Financial.Cursor;
        var ids=verified.Operands.Keys.ToHashSet();
        var (baseline,cache)=SummaryAckBasis(summary,token);
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline,ids,token) is not {} beforeRows)return null;
        var rows=new Dictionary<long,CostSummaryRow>(ids.Count);
        var suppliers=old.Suppliers is null?null:new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>(old.Suppliers);
        var plans=old.Plans is null?null:new Dictionary<long,SqlMaterialMarkupOriginal>(old.Plans);
        foreach(var (adapter,receipt) in source.Readback.Writes)
        {
            token.ThrowIfCancellationRequested();
            if(adapter is not SqlEstimateIdentityCommand command || receipt.Changes is not [var delta] ||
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
                SqlServerCostSummary.PreparedSummaryTextRows(baseline,command.Intent.Changes,command,token:token) is not {} renamed ||
                renamed.Count!=1 || !renamed.TryGetValue(row.Id,out var projected) || projected.Work!=row.Work ||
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
            if(plans?.TryGetValue(row.Id,out var plan)==true)
            {
                if(!ReferenceEquals(plan,operand))return null;
                plans[row.Id]=verified.Operands[row.Id];
            }
        }
        if(!ids.SetEquals(rows.Keys))return null;
        var projectedData=SqlServerCostSummary.OverlaySummaryMoney(baseline,[rows],summary.Options.MissingMask,out _,token);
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
            Suppliers=suppliers,NumberedPlan=numberedPlan};
        // RefreshSummaryIndices and the projection's existing amount-delta
        // cache retain the unaffected groups/financial rows, while a changed
        // label is always considered for grouping, search and sort.
        var prepared=PrepareSummaryProjection(projectedData,summary.Options,token,cache);
        return new(source,verified.Sparse.Financial,Summary:snapshot,SummaryProjection:prepared);
    }
}
