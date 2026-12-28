using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Materials folds top rows before filtering. The current view must
    // supply the exact native row object, not a surviving expanded child.
    private static IEnumerable<CostMaterialsPosition> MaterialsSameMembers(CostMaterialsData data,(string Name,string Unit) key) =>
        CostViewGroups.MaterialsSame.Existing(data.Positions,key) ?? data.Positions.Where(p=>p.ParentId is null &&
            MaterialsMerge.IdentityKey(p.Name,p.Unit)==key);

    internal static bool SupportsMaterialsSameSingletonText(SqlEstimateIdentityOriginal original,CostMaterialsData data,
        CostMaterialsPosition shown,string field,long? procurement)
    {
        long id=shown.Id;
        if(id<=0 || data.Locked || original.Owner is not {CompanyId:>0,Form:"" or "kp"} || !original.EstimateCells ||
            !SupportsCostTabRootText(original,id,field) || original.HasChildren(id) ||
            original.Rows[id] is not {Outside:false,Manual.Value:null} raw ||
            raw.System!=shown.SystemId || !raw.Name.MatchesNative(shown.Name) || !raw.Unit.MatchesNative(shown.Unit) ||
            shown is not {ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:null or >0,
                NativeCostValues:{SupplierKnown:true} costs} || shown.NativeProcurementId!=procurement ||
            !costs.MatchesBefore("cost_price",SqlWriteValue.From(null)) ||
            procurement is null && (costs.SupplierId is not null || shown.Supplier.Length!=0) ||
            EstimateStatistics.IsWorkName(shown.Name) || Area.AutoArea(shown.Name,shown.Unit).Value is not null ||
            !OrdinarySummaryGroupMetadata(raw.Extra.Value as string))return false;
        var key=MaterialsMerge.IdentityKey(shown.Name,shown.Unit);
        if(original.SummaryGroup(key) is not [var native] || native!=id)return false;
        using var rows=MaterialsSameMembers(data,key).GetEnumerator();
        return rows.MoveNext() && ReferenceEquals(rows.Current,shown) && !rows.MoveNext();
    }

    internal static bool KeepsMaterialsSameSingletonDestination(SqlEstimateIdentityOriginal source,CostMaterialsData data,
        CostMaterialsPosition shown,string field,SqlEstimateIdentityCommand next,IEnumerable<SqlEstimateIdentityCommand> prior)
    {
        if(!SupportsMaterialsSameSingletonText(source,data,shown,field,shown.NativeProcurementId) ||
            CostSameSingletonLabelResult(source,next) is not {} target || target.Id!=shown.Id || next.field!=field)return false;
        if(target.After!=target.Before && (source.SummaryGroup(target.After).Length!=0 ||
            MaterialsSameMembers(data,target.After).Any()))return false;
        return IndependentCostSameLabelDestinations(source,next,prior,shown.Id,target.After);
    }

    // Both cost tabs use the same normalized native group key and command
    // proof. Their visible-row membership still has a separate exact source.
    private static (long Id,(string Name,string Unit) Before,(string Name,string Unit) After)? CostSameSingletonLabelResult(
        SqlEstimateIdentityOriginal source,SqlEstimateIdentityCommand label)
    {
        if(!ReferenceEquals(label.original,source) || label.selected is not [var member] ||
            label.field is not ("name" or "unit") || !label.MatchesCompanyFinancialRootText(source,member,label.field) ||
            !source.Rows.TryGetValue(member,out var row) || row.Name.Value is not string name || row.Unit.Value is not string unit ||
            row is not {Outside:false,Manual.Value:null} || !OrdinarySummaryGroupMetadata(row.Extra.Value as string) ||
            source.SummaryGroup(MaterialsMerge.IdentityKey(name,unit)) is not [var only] || only!=member)return null;
        var after=label.after[member];
        if(EstimateStatistics.IsWorkName(after.Name.Value as string??"") || Area.AutoArea(after.Name.Value as string,after.Unit.Value as string).Value is not null)
            return null;
        return (member,MaterialsMerge.IdentityKey(name,unit),MaterialsMerge.IdentityKey(after.Name.Value as string,after.Unit.Value as string));
    }

    private static bool IndependentCostSameLabelDestinations(SqlEstimateIdentityOriginal source,SqlEstimateIdentityCommand next,
        IEnumerable<SqlEstimateIdentityCommand> prior,long id,(string Name,string Unit) destination)
    {
        var ids=new HashSet<long>{id};
        var keys=new HashSet<(string Name,string Unit)>{destination};
        foreach(var label in prior)
            if(ids.Count>=SqlWriteQueueMode.MaxPendingCommands || label.Intent.ClientSessionId!=next.Intent.ClientSessionId ||
                CostSameSingletonLabelResult(source,label) is not {} earlier || !ids.Add(earlier.Id) || !keys.Add(earlier.After))return false;
        return true;
    }
}
