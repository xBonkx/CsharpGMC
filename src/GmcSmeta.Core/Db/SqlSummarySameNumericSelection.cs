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
}
