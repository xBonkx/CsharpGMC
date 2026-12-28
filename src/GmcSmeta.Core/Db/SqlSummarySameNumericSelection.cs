using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Complete immutable Same membership and vacant ordinary numeric display.
/// Does not authorize a writer: the parent/tab typed FinancialRootSeries must
/// separately prove the actual numeric operand, its locks and own receipt.</summary>
internal static class SqlSummarySameNumericSelection
{
    internal static CostSummaryRow[]? CompleteVacantMembers(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string name,string unit)
    {
        if(!original.EstimateCells || !SqlNoteWriteBaseline.IsIndependentNumericOwner(original.Owner) ||
            data.Origin?.ContractId!=original.Owner.ContractId || members.Count is <1 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers)
            return null;
        var ids=members.Order().ToArray();var key=MaterialsMerge.IdentityKey(name,unit);
        using(StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_vacant_members_native_key"))
            if(ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length || !original.SummaryGroup(key).SequenceEqual(ids))return null;
        var indexed=CostViewGroups.SummarySame.Existing(data.Rows,key);
        CostSummaryRow[] rows;
        using(StartupTrace.LiveMeasure(indexed is null ? "ui_input_SummaryGrid_same_vacant_members_display_scan" :
            "ui_input_SummaryGrid_same_vacant_members_display_index"))
        {
            var matches=indexed ?? data.Rows.Where(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)==key);
            rows=matches.Take(ids.Length+1).OrderBy(r=>r.Id).ToArray();
            if(!rows.Select(r=>r.Id).SequenceEqual(ids))return null;
        }
        using var proof=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_vacant_members_row_proof");
        foreach(var row in rows)
        {
            if(!original.Rows.TryGetValue(row.Id,out var raw) || raw is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null} ||
                original.HasChildren(row.Id) || SqlEstimateIdentityOriginal.Summary(raw) || raw.System!=row.SystemId ||
                !raw.Name.MatchesNative(row.Name) || !raw.Unit.MatchesNative(row.Unit) ||
                raw.Extra.Value is not (null or string) || !Area.EmptyExtra(raw.Extra.Value as string) ||
                EstimateStatistics.IsWorkName(row.Name) || Area.AutoArea(row.Name,row.Unit).Value is not null ||
                row is not {Work:false,Kids:false,ComponentCost:0m,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,NativeProcurementId:null,Supplier.Length:0} ||
                raw.Quantity.Value is not double qty || !double.IsFinite(qty) || qty<0d || qty>(double)NumberText.MaxNumber || Money.FromDouble(qty)!=row.Qty)return null;
        }
        return rows;
    }

    // Exact legacy Excel source provenance observed in the ordinary
    // retained singleton role. This is not a generic non-area JSON rule:
    // keep the original string, never parse/serialize it for a quantity edit.
    internal static bool SourceOnlyQuantityExtra(SqlWriteValue extra)
    {
        if(extra.Value is not string {Length:>0 and <=4096} raw)return false;
        try
        {
            using var json=JsonDocument.Parse(raw);
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return false;
            var properties=json.RootElement.EnumerateObject();
            return properties.MoveNext() && properties.Current.NameEquals("src") &&
                properties.Current.Value.ValueKind==JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(properties.Current.Value.GetString()) && !properties.MoveNext();
        }
        catch(Exception ex) when(ex is JsonException or ArgumentException or InvalidOperationException){return false;}
    }

    // Positive retained procurement is a DIFFERENT proved role, not the
    // absence witness with its predicate relaxed to "no fact". All members
    // must share the exact positive supplier ID/name, keep distinct retained
    // procurement rows, and own the real raw SQL NULL invoice witness.
    internal static CostSummaryRow[]? CompleteRetainedMembers(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string name,string unit,string supplier,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> witnesses,bool sourceOnlyQuantity=false)
    {
        if(!original.EstimateCells || !SqlNoteWriteBaseline.IsIndependentNumericOwner(original.Owner) ||
            data.Origin?.ContractId!=original.Owner.ContractId || members.Count is <1 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            supplier.Length==0)return null;
        var ids=members.Order().ToArray();var key=MaterialsMerge.IdentityKey(name,unit);
        using(StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_retained_members_native_key"))
            if(ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length || !original.SummaryGroup(key).SequenceEqual(ids))return null;
        var indexed=CostViewGroups.SummarySame.Existing(data.Rows,key);
        CostSummaryRow[] rows;
        using(StartupTrace.LiveMeasure(indexed is null ? "ui_input_SummaryGrid_same_retained_members_display_scan" :
            "ui_input_SummaryGrid_same_retained_members_display_index"))
        {
            var matches=indexed??data.Rows.Where(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)==key);
            rows=matches.Take(ids.Length+1).OrderBy(r=>r.Id).ToArray();
            if(!rows.Select(r=>r.Id).SequenceEqual(ids))return null;
        }
        using var proof=StartupTrace.LiveMeasure("ui_input_SummaryGrid_same_retained_members_row_proof");
        var procurements=new HashSet<long>();long? commonSupplier=null;
        foreach(var row in rows)
        {
            if(!original.Rows.TryGetValue(row.Id,out var raw) || raw is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null} ||
                original.HasChildren(row.Id) || raw.System!=row.SystemId ||
                !raw.Name.MatchesNative(row.Name) || !raw.Unit.MatchesNative(row.Unit) ||
                raw.Extra.Value is not (null or string) || !Area.EmptyExtra(raw.Extra.Value as string) &&
                    !(sourceOnlyQuantity && ids.Length==1 && SourceOnlyQuantityExtra(raw.Extra)) ||
                SqlEstimateIdentityOriginal.Summary(raw) ||
                EstimateStatistics.IsWorkName(row.Name) || Area.AutoArea(row.Name,row.Unit).Value is not null ||
                row is not {Work:false,Kids:false,ComponentCost:0m,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,
                    NativeComponents:{Complete:true,Count:0},NativeProcurementId:>0,NativeCostValues:{SupplierKnown:true,SupplierId:>0} cost} ||
                !string.Equals(row.Supplier,supplier,StringComparison.Ordinal) || !procurements.Add(row.NativeProcurementId.Value) ||
                commonSupplier is not null && commonSupplier!=cost.SupplierId ||
                !witnesses.TryGetValue(row.Id,out var witness) || witness is not {IsProcurementAbsent:false,NativeInvoiceFact:null,Source.Length:>0,
                    SupplierId:>0,SupplierName:{Length:>0}} || witness.ProcurementId!=row.NativeProcurementId ||
                witness.SupplierId!=cost.SupplierId || witness.ObjectId!=original.Owner.ObjectId ||
                witness.SystemId!=raw.System || witness.Form!=original.Owner.Form ||
                !raw.Catalog.MatchesNative(witness.CatalogId) || !raw.Name.MatchesNative(witness.PositionName) ||
                !raw.Unit.MatchesNative(witness.Unit) || !witness.MatchesPublishedRow(row) ||
                raw.Quantity.Value is not double qty || !double.IsFinite(qty) || qty<0d || qty>(double)NumberText.MaxNumber ||
                Money.FromDouble(qty)!=row.Qty)return null;
            commonSupplier=cost.SupplierId;
        }
        return rows;
    }

    // An already-proved positive complete group and any disjoint forward
    // scalar sources. This is cross-slot procurement identity only: the
    // callers must separately prove full Same membership, parent/writer
    // and each issued literal token. No missing key means "vacant".
    internal static bool DisjointForwardSameProcurements(
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> witnesses,
        IReadOnlyList<CostSummaryRow> group,IReadOnlyList<CostSummaryRow> scalars)
    {
        if(group.Count<2 || scalars.Count<1 || group.Count+scalars.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers)
            return false;
        var positions=new HashSet<long>();var procurements=new HashSet<long>();
        var groupIds=new long[group.Count];int groupIndex=0;
        foreach(var row in group)
        {
            if(row.Id<=0 || !positions.Add(row.Id) || !PositiveRow(row,out var procurement) || !procurements.Add(procurement))
                return false;
            groupIds[groupIndex++]=row.Id;
        }
        bool pairChecked=false;
        foreach(var row in scalars)
        {
            if(row.Id<=0 || !positions.Add(row.Id))return false;
            if(row.NativeProcurementId is null)
            {
                if(row is not {ProcurementIdentityKnown:true,Work:false,Kids:false,ComponentCost:0m,Fact:false,FactPrice:null,
                        Supplier.Length:0,NativeSaleValues:not null,NativeCostValues:{SupplierKnown:true,SupplierId:null}} ||
                    // A separately proved absence cannot contradict a
                    // captured supplier witness, if that optional witness exists.
                    witnesses.TryGetValue(row.Id,out var absence) &&
                    (absence is not {ProcurementId:0,SupplierId:null,SupplierName:null,Source.Length:0,NativeInvoiceFact:null} ||
                        !absence.MatchesPublishedRow(row)))return false;
                continue;
            }
            // The first retained scalar reuses the already-proved pair
            // predicate; the same set then extends the disjointness in
            // one pass, rather than rescanning the prefix for every row.
            if(!PositiveRow(row,out var retained) || !procurements.Add(retained) ||
                !pairChecked && !DisjointRetainedProcurements(witnesses,groupIds,row.Id,retained))return false;
            pairChecked=true;
        }
        return true;
        bool PositiveRow(CostSummaryRow row,out long procurement)
        {
            procurement=row.NativeProcurementId??0;
            return procurement>0 && witnesses.TryGetValue(row.Id,out var witness) &&
                witness is {ProcurementId:>0,SupplierId:>0,SupplierName:{Length:>0},Source.Length:>0,NativeInvoiceFact:null} &&
                witness.ProcurementId==procurement && witness.MatchesPublishedRow(row);
        }
    }

    // Both selectors already proved complete native membership. Their
    // retained procurement entities must also be disjoint across the pair;
    // equal supplier captions/IDs across independent selectors are harmless.
    internal static bool DisjointRetainedProcurements(IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness> witnesses,
        IReadOnlyList<long> group,long scalar,long procurement)
    {
        if(scalar<=0 || procurement<=0 || group.Count is <2 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            !witnesses.TryGetValue(scalar,out var target) || !Positive(target) || target.ProcurementId!=procurement)return false;
        var positions=new HashSet<long>{scalar};var retained=new HashSet<long>{procurement};
        return group.All(id=>id>0 && positions.Add(id) && witnesses.TryGetValue(id,out var prior) &&
            Positive(prior) && retained.Add(prior.ProcurementId));
        static bool Positive(SqlServerCostSummary.SummarySupplierWitness witness)=>witness is
            {ProcurementId:>0,SupplierId:>0,SupplierName:{Length:>0},Source.Length:>0,NativeInvoiceFact:null};
    }
}
