using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only clipboard projection in authoritative document order.
/// The caller supplies selection identity; no SQL or UI dependencies.</summary>
public static class EstimateClipboardProjection
{
    // Build intentionally flattens an individually copied component and expands
    // selected sections (legacy parity). The scoped multi-root writer must not
    // infer source hierarchy from a flat clipboard DTO or a filtered grid.
    internal static bool IsOrdinaryRootBundle(IReadOnlyCollection<int> selected,int copiedCount,int total,
        IReadOnlyDictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>? native)
    {
        if(copiedCount<2 || selected.Count!=copiedCount || native is null || native.Count!=total) return false;
        var ids=selected.ToHashSet();
        return ids.Count==selected.Count && ids.All(id=>id>0 && native.TryGetValue(id,out var row) &&
            row.ParentId is null && row.StageSource is null && row.Outside==false) &&
            !native.Values.Any(row=>row.ParentId is int parent && ids.Contains(parent));
    }

    internal enum FamilyShape { None,Complete,Unproven }

    internal static FamilyShape ClassifyFamily(int anchor,int section,int total,
        IReadOnlyDictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>? native,
        IReadOnlyList<int> displayedChildren,int copiedChildren)
    {
        if(native is null || native.Count!=total || !native.TryGetValue(anchor,out var root) ||
            root.SystemId!=section || root.ParentId is not null || root.StageSource is not null || root.Outside!=false)
            return FamilyShape.Unproven;
        var direct=native.Where(kv=>kv.Value.ParentId==anchor).OrderBy(kv=>kv.Value.Order).ThenBy(kv=>kv.Key).ToArray();
        if(direct.Length!=copiedChildren || !direct.Select(kv=>kv.Key).SequenceEqual(displayedChildren))
            return FamilyShape.Unproven;
        if(direct.Length==0) return FamilyShape.None;
        var ids=direct.Select(kv=>kv.Key).ToHashSet();
        return direct.All(kv=>kv.Value.SystemId==section && kv.Value.Order.HasValue &&
            kv.Value.StageSource is null && kv.Value.Outside==false) &&
            !native.Values.Any(p=>p.ParentId is int parent && ids.Contains(parent))
            ? FamilyShape.Complete : FamilyShape.Unproven;
    }

    public static List<CopiedRow> Build<T>(IReadOnlyList<T> rows,
        Func<T, EstimateRow> source, Func<T, bool> selected)
    {
        // Only selected section IDs need an index of their top-level rows.
        var sections = new Dictionary<int, List<int>>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = source(rows[i]);
            if (row.IsSystem && selected(rows[i]))
                sections.TryAdd(row.SystemId, new List<int>());
        }
        if (sections.Count > 0)
            for (var i = 0; i < rows.Count; i++)
            {
                var row = source(rows[i]);
                if (!row.IsSystem && row.ParentPositionId is null &&
                    sections.TryGetValue(row.SystemId, out var tops))
                    tops.Add(i);
            }

        var result = new List<CopiedRow>();
        var emittedTops = new HashSet<int>();

        void EmitTop(int index)
        {
            var top = source(rows[index]);
            if (!emittedTops.Add(top.Id)) return;
            var children = new List<CopiedChild>();
            for (var i = index + 1; i < rows.Count; i++)
            {
                var child = source(rows[i]);
                if (child.IsSystem || child.ParentPositionId != top.Id) break;
                children.Add(new CopiedChild(child.Name, child.Unit, child.Qty, child.Note));
            }
            result.Add(new CopiedRow(top.Name, top.Unit, top.Qty, top.Price,
                top.PurchasePrice, top.Note, top.Formulas, children) { WorkPrice = top.WorkPrice });
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = source(rows[i]);
            if (row.IsSystem)
            {
                if (selected(rows[i]) && sections.TryGetValue(row.SystemId, out var tops))
                    foreach (var top in tops) EmitTop(top);
                continue;
            }

            if (row.ParentPositionId is int parent)
            {
                if (!emittedTops.Contains(parent) && selected(rows[i]))
                    result.Add(new CopiedRow(row.Name, row.Unit, row.Qty,
                        0m, null, row.Note, row.Formulas, null));
            }
            else if (selected(rows[i])) EmitTop(i);
        }
        return result;
    }
}
