using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private CostMaterialsData? _materialsKpPublished;
    private MaterialsTileTotals.GroupedCounts? _materialsKpCounts;
    private int _materialsKpContract;

    private void RememberMaterialsKp(CostMaterialsData? data, MaterialsTileTotals.GroupedCounts? counts)
    {
        _materialsKpPublished = data;
        _materialsKpCounts = counts;
        _materialsKpContract = _contractId;
    }

    private static MaterialsRow MaterialsKpHeader(long id, string num, string name, bool isSub,
        (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts)
    {
        var (rev, cost, cov, _, _) = counts;
        return new MaterialsRow
        {
            IsSystemHeader = true,
            SystemId = id,
            Num = num,
            Name = name,
            AmountText = MatMoney(rev),
            CostSumText = cost != 0m ? MatMoney(Money.Round2(cost)) : "",
            MarginText = cost != 0m ? MatMoney(Money.Round2(cov - cost)) : "",
            RowBackground = isSub ? "#E8F5FC" : "#F1F4F9",
        };
    }

    // The full readback is still authoritative. Only the optimistic KP display
    // can reuse row identity and previously computed exact financial totals.
    private bool TryPatchMaterialsKp(CostMaterialsData data,
        out (decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) counts)
    {
        counts = default;
        if (_materialsKpContract != _contractId || _materialsKpPublished is not { } previous ||
            _materialsKpCounts is not { } previousCounts ||
            MaterialsKpPatchPlan.TryCreate(previous, data) is not { } plan) return false;

        // Validate and prepare every affected row before touching the live grid.
        var patches = new List<(MaterialsRow Row, MaterialsRow Next)>();
        var matched = new HashSet<long>();
        var headers = new Dictionary<long, MaterialsRow>();
        foreach (var row in _materialsBuilt)
        {
            if (row.IsSystemHeader && plan.FinancialSystems.Contains(row.SystemId))
            {
                if (!headers.TryAdd(row.SystemId, row)) return false;
            }
            if (!plan.Changed.TryGetValue(row.PositionId, out var position)) continue;
            if (!matched.Add(row.PositionId) || row.Source is not { } old ||
                old.Id != position.Id || old.SystemId != position.SystemId || old.ParentId != position.ParentId)
                return false;
            patches.Add((row, MaterialsPositionRow(position, row.Num, row.SystemLabel, row.Parent)));
        }
        if (matched.Count != plan.Changed.Count || headers.Count != plan.FinancialSystems.Count) return false;
        // Use exact unrounded contributions, never rounded UI values. A delta
        // is accepted only with the bounded decimal proof and exact source.
        var totals = MaterialsTileTotals.TryApplyExactDelta(previousCounts, plan) ??
            (plan.FinancialSystems.Count == 0 ? previousCounts : MaterialsTileTotals.CountBySystem(data.Positions));
        foreach (var (id, name, isSub, _) in data.Systems)
            if (headers.TryGetValue(id, out var header))
                patches.Add((header, MaterialsKpHeader(id, header.Num, _materialsLabels.GetValueOrDefault(id, name),
                    isSub, totals.BySystem.GetValueOrDefault(id))));
        foreach (var (row, next) in patches)
            row.ApplyPresentation(next);
        RememberMaterialsKp(data, totals);
        counts = totals.Total;
        return true;
    }
}
