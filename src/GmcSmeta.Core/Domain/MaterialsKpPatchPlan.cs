using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Conservative presentation-only delta for the unsorted KP hierarchy.
/// No change to membership, parentage, position order or system metadata is allowed.</summary>
public sealed record MaterialsKpPatchPlan(IReadOnlyDictionary<long, CostMaterialsPosition> Changed,
    IReadOnlySet<long> FinancialSystems)
{
    public static MaterialsKpPatchPlan? TryCreate(CostMaterialsData previous, CostMaterialsData next, int maxChanged = 128)
    {
        if (!ReferenceEquals(previous.Systems, next.Systems) || previous.Positions.Count != next.Positions.Count)
            return null;
        var changed = new Dictionary<long, CostMaterialsPosition>();
        var financial = new HashSet<long>();
        for (var i = 0; i < previous.Positions.Count; i++)
        {
            var old = previous.Positions[i];
            var row = next.Positions[i];
            if (ReferenceEquals(old, row)) continue;
            if (old.Id != row.Id || old.SystemId != row.SystemId || old.ParentId != row.ParentId ||
                old.IsAreaSummary != row.IsAreaSummary) return null;
            if (old == row) continue;
            if (changed.Count >= maxChanged || !changed.TryAdd(row.Id, row)) return null;
            if (old.Qty != row.Qty || old.Price != row.Price || old.UnitCost != row.UnitCost || old.Work != row.Work)
                financial.Add(row.SystemId);
        }
        return new(changed, financial);
    }
}
