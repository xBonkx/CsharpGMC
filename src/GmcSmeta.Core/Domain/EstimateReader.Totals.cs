namespace GmcSmeta.Core.Domain;

public static partial class EstimateReader
{
    private static ContractTotals CalculateTotals(Head head, TagRules rules,
        IReadOnlyList<SystemRow> systems, IReadOnlyList<PositionRow> positions,
        CancellationToken token = default, Dictionary<int, decimal>? systemMaterials = null,
        Func<int, List<PositionRow>?>? ownedCandidates = null, bool retainMaterial = false) =>
        Totals.CalculateOneFromRows(rules,
            new TotalsContract(head.ContractId, head.Kind, head.Form, head.VatRate,
                head.SmrMode, head.SmrAmount, head.SmrPercent, head.Transport, head.Pnr, head.DiscountPercent),
            systems.Select(static s => new TotalsSystem(s.Id, s.SmrAmount)),
            positions, static p => p.SystemId, static p => p.ParentId is null && !p.OutOfKp,
            static p => new TotalsPosition(p.SystemId, p.Qty, p.Price,
                p.WorkPrice ?? 0m, p.OutOfKp, p.ParentId is not null),
            positions.Count, token, systemMaterials, ownedCandidates,
            materialReady: retainMaterial ? static (row, amount) => row.PreparedMaterial = amount : null);

    private static EstimateStatistics Statistics(ContractTotals totals, IReadOnlyList<PositionRow> positions) => Statistics(totals);
    internal static EstimateStatistics Statistics(ContractTotals totals) => new(totals.Materials,totals.Smr,0m);
}
