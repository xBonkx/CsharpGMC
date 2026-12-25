using GmcSmeta.Core.Domain;
using System.Text.Json;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Summary and KP intentionally have different grouping keys. The old
    // Summary editor writes exactly its visible members, not a catalog group.
    private bool MatchesIdentityGroup(string? name, string? unit) => summaryGroupKey is { } key
        ? MaterialsMerge.IdentityKey(name, unit) == key : EstimateGroups.Key(name, unit) == groupKey;

    internal static bool SupportsSummaryGroupText(SqlEstimateIdentityOriginal original, CostSummaryData? data,
        IReadOnlyList<long> members, string name, string unit, string field)
    {
        if (field is not ("name" or "unit") || original.Owner is not
            { Kind: "kp", Locked: false, Schema32Fixture: true, Form: "" or "kp", CompanyId: null,
                StageOf: null, AgreementId: null, BaseContractId: null, AnnexNumber: "" } ||
            data?.Origin?.ContractId != original.Owner.ContractId || members.Count is < 2 or > EstimateDragPlan.MaxPositions)
            return false;
        var ids = members.Order().ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => !SupportsCostTabRootText(original,id,field) || original.HasChildren(id) ||
            !OrdinarySummaryGroupMetadata(original.Rows[id].Extra.Value as string)))
            return false;
        var key = MaterialsMerge.IdentityKey(name, unit);
        if (!original.Rows.Values.Where(row => row.Parent is null && row.Outside != true &&
            MaterialsMerge.IdentityKey(row.Name.Value as string,row.Unit.Value as string) == key)
            .Select(row => row.Id).Order().SequenceEqual(ids)) return false;
        var displayed = data!.Rows.Where(row => MaterialsMerge.IdentityKey(row.Name,row.Unit) == key).OrderBy(row => row.Id).ToArray();
        return displayed.Select(row => row.Id).SequenceEqual(ids) && displayed.All(row =>
            original.Rows[row.Id] is { } native && row is { Kids: false, ComponentCost: 0m, Fact: false, FactPrice: null, ProcurementIdentityKnown: true } &&
            !RequiresCostTabFamilyProof(row,field) &&
            row.SystemId == native.System && row.Name == (native.Name.Value as string ?? "") &&
            row.Unit == (native.Unit.Value as string ?? "") && row.Work == EstimateStatistics.IsWorkName(row.Name));
    }

    // An ordinary root cannot carry collapsed-area origin metadata. A broken
    // or orphaned service field must not be interpreted as a proven leaf.
    private static bool OrdinarySummaryGroupMetadata(string? extra)
    {
        if (Area.EmptyExtra(extra)) return true;
        try
        {
            using var json=JsonDocument.Parse(extra!);
            var value=json.RootElement;
            return value.ValueKind==JsonValueKind.Object &&
                !value.TryGetProperty("m2",out _) && !value.TryGetProperty("m2_sys",out _) && !value.TryGetProperty("m2_order",out _);
        }
        catch(JsonException) { return false; }
    }

    internal static SqlEstimateIdentityCommand CreateSummaryGroupText(SqlEstimateIdentityOriginal original,
        CostSummaryData data, IReadOnlyList<long> members, string name, string unit, string field, string input,
        Guid operation, Guid session)
    {
        if (!SupportsSummaryGroupText(original,data,members,name,unit,field) || field == "name" &&
            members.Any(id => EstimateStatistics.IsWorkName(original.Rows[id].Name.Value as string ?? "") != EstimateStatistics.IsWorkName(input.Trim())))
            throw new SqlWriteDependencyException("Изменился исходный состав группы Сводной или вид позиции.");
        return CreateCore(original,field,members,input,operation,session,null,costTabRootText:false,
            summaryGroupKey:MaterialsMerge.IdentityKey(name,unit));
    }

    internal IReadOnlyDictionary<long,CostSummaryRow>? PreviewSummaryGroupText(CostSummaryData data,CancellationToken token)
    {
        if (summaryGroupKey is not { } key || !SupportsSummaryGroupText(original,data,selected,key.Name,key.Unit,field)) return null;
        return SqlServerCostSummary.SelectSummaryPreviewRows(data, before,
            (row, old) => row.Name == (old.Name.Value as string ?? "") && row.Unit == (old.Unit.Value as string ?? "")
                ? row with { Name = after[row.Id].Name.Value as string ?? "", Unit = after[row.Id].Unit.Value as string ?? "" }
                : null, token);
    }
}
