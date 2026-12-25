using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Conservative presentation-only delta for the unsorted KP hierarchy.
/// No change to membership, parentage, position order or system metadata is allowed.</summary>
public sealed record MaterialsKpPatchPlan(IReadOnlyDictionary<long, CostMaterialsPosition> Changed,
    IReadOnlySet<long> FinancialSystems)
{
    internal IReadOnlyList<CostMaterialsPosition>? PreviousPositions { get; init; }
    internal IReadOnlyList<CostMaterialsPosition>? NextPositions { get; init; }
    internal IReadOnlyList<(CostMaterialsPosition Before, CostMaterialsPosition After)> FinancialChanges { get; init; }
        = Array.Empty<(CostMaterialsPosition, CostMaterialsPosition)>();
    public static MaterialsKpPatchPlan? TryCreate(CostMaterialsData previous, CostMaterialsData next, int maxChanged = 128,
        string? orderedMode = null)
    {
        if (previous.NativeRowRounding != next.NativeRowRounding ||
            !ReferenceEquals(previous.Systems, next.Systems) || previous.Positions.Count != next.Positions.Count)
            return null;
        var changed = new Dictionary<long, CostMaterialsPosition>();
        var financial = new HashSet<long>();
        var changes = new List<(CostMaterialsPosition Before, CostMaterialsPosition After)>();
        // Transport-only edits share the exact immutable positions snapshot.
        // No row scan or financial delta is required in that case.
        if (ReferenceEquals(previous.Positions, next.Positions))
            return new(changed, financial)
            {
                PreviousPositions = previous.Positions,
                NextPositions = next.Positions,
                FinancialChanges = changes,
            };
        foreach (var i in CostRowPreview.ChangedIndicesOrAll(previous.Positions, next.Positions))
        {
            var old = previous.Positions[i];
            var row = next.Positions[i];
            if (ReferenceEquals(old, row)) continue;
            if (old.Id != row.Id || old.SystemId != row.SystemId || old.ParentId != row.ParentId ||
                old.IsAreaSummary != row.IsAreaSummary) return null;
            // Equal decimals are not an equal native publication. Rebind the
            // actual source row even when no aggregate contribution changed.
            if (old == row && old.SameNativeInputs(row)) continue;
            // Alternative views can patch only if their grouping keys stay
            // unchanged. Raw text equality is deliberately conservative.
            if (row.ParentId is null &&
                (((orderedMode is "sup" or "sup_same") && old.Supplier != row.Supplier) ||
                 ((orderedMode is "same" or "sup_same") && (old.Name != row.Name || old.Unit != row.Unit))))
                return null;
            if (changed.Count >= maxChanged || !changed.TryAdd(row.Id, row)) return null;
            if (old.Qty != row.Qty || old.Price != row.Price || old.UnitCost != row.UnitCost || old.Work != row.Work)
            {
                financial.Add(row.SystemId);
                changes.Add((old, row));
            }
        }
        return new(changed, financial)
        {
            PreviousPositions = previous.Positions,
            NextPositions = next.Positions,
            FinancialChanges = changes,
        };
    }
}
