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
    internal readonly record struct FamilySource(int RootId,int SystemId,int CopiedChildren,IReadOnlyList<int> DisplayedChildren);

    internal static FamilyShape ClassifyFamily(int anchor,int section,int total,
        IReadOnlyDictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>? native,
        IReadOnlyList<int> displayedChildren,int copiedChildren) =>
        ClassifyFamilies([new(anchor,section,copiedChildren,displayedChildren)],total,native);

    internal static FamilyShape ClassifyFamilies(IReadOnlyList<FamilySource> source,int total,
        IReadOnlyDictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>? native)
    {
        if(source.Count==0 || native is null || native.Count!=total) return FamilyShape.Unproven;
        var children=native.Where(kv=>kv.Value.ParentId.HasValue).ToLookup(kv=>kv.Value.ParentId!.Value);
        var selected=new HashSet<int>();
        var hasChildren=false;
        foreach(var family in source)
        {
            if(family.RootId<=0 || !selected.Add(family.RootId) || !native.TryGetValue(family.RootId,out var root) ||
                root.SystemId!=family.SystemId || root.ParentId is not null || root.StageSource is not null || root.Outside!=false)
                return FamilyShape.Unproven;
            var direct=children[family.RootId].OrderBy(kv=>kv.Value.Order).ThenBy(kv=>kv.Key).ToArray();
            if(direct.Length!=family.CopiedChildren || !direct.Select(kv=>kv.Key).SequenceEqual(family.DisplayedChildren) ||
                direct.Any(kv=>kv.Value.SystemId!=family.SystemId || !kv.Value.Order.HasValue ||
                    kv.Value.StageSource is not null || kv.Value.Outside!=false || children.Contains(kv.Key)))
                return FamilyShape.Unproven;
            hasChildren|=direct.Length>0;
        }
        return hasChildren ? FamilyShape.Complete : FamilyShape.None;
    }

    // A selected section is a request to copy its own root rows (not a
    // section DTO or descendants of another subsection). Prove the exact
    // source publication and all native root IDs before stamping the emitted
    // families. Individually selected rows elsewhere keep their own proof.
    internal static bool MatchesSelectedSections(EstimateDocument document,IReadOnlyList<EstimateRow> headers,
        IReadOnlyList<EstimateRow> emitted)
    {
        if(headers.Count==0 || document.NativePositionOrders is not {} native || native.Count!=document.Positions ||
            document.PositionsInOrder.Count!=document.Positions || document.NativeSectionOrders is not {} orders ||
            document.NativeSectionSources is not {} sources || orders.Count!=document.Systems || sources.Count!=orders.Count)
            return false;
        var sections=new HashSet<int>();
        bool Published(EstimateRow row)=>row.SortKey>=0 && row.SortKey<document.Rows.Count &&
            ReferenceEquals(row,document.Rows[row.SortKey]);
        foreach(var header in headers)
            if(!header.IsSystem || header.SystemId<=0 || !sections.Add(header.SystemId) || !Published(header) ||
                !orders.TryGetValue(header.SystemId,out var order) || !order.HasValue ||
                !sources.TryGetValue(header.SystemId,out var linked) || linked.HasValue) return false;
        var picked=emitted.Where(row=>sections.Contains(row.SystemId)).ToArray();
        var actual=picked.Select(row=>row.Id).ToHashSet();
        if(actual.Count!=picked.Length || picked.Any(row=>row.IsSystem || row.ParentPositionId.HasValue || !Published(row) ||
            !native.TryGetValue(row.Id,out var n) || n.SystemId!=row.SystemId || n.ParentId.HasValue ||
            !n.Order.HasValue || n.StageSource.HasValue || n.Outside!=false)) return false;
        return actual.SetEquals(native.Where(p=>sections.Contains(p.Value.SystemId) && p.Value.ParentId is null).Select(p=>p.Key)) &&
            picked.Select(row=>row.Id).SequenceEqual(document.PositionsInOrder.Where(row=>sections.Contains(row.SystemId) &&
                row.ParentPositionId is null).Select(row=>row.Id));
    }

    internal static string ComponentFormulaMap(string formulas) =>
        string.IsNullOrWhiteSpace(formulas) || formulas.Trim()=="{}" ? "" : formulas;

    public static List<CopiedRow> Build<T>(IReadOnlyList<T> rows,
        Func<T, EstimateRow> source, Func<T, bool> selected) => Build(rows,source,selected,null);

    // The exact same legacy projection can expose its emitted source rows to
    // Ctrl+C; no second expansion or guessed position IDs in the writer.
    internal static List<CopiedRow> Build<T>(IReadOnlyList<T> rows,
        Func<T, EstimateRow> source, Func<T, bool> selected,Action<T>? copiedSource)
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
                var map=ComponentFormulaMap(child.Formulas);
                children.Add(new CopiedChild(child.Name, child.Unit, child.Qty, child.Note)
                    {Formulas=map,FormulaPurchasePrice=map.Length==0 ? null : child.PurchasePrice});
            }
            result.Add(new CopiedRow(top.Name, top.Unit, top.Qty, top.Price,
                top.PurchasePrice, top.Note, top.Formulas, children) { WorkPrice = top.WorkPrice });
            copiedSource?.Invoke(rows[index]);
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
                {
                    result.Add(new CopiedRow(row.Name, row.Unit, row.Qty,
                        0m, null, row.Note, row.Formulas, null));
                    copiedSource?.Invoke(rows[i]);
                }
            }
            else if (selected(rows[i])) EmitTop(i);
        }
        return result;
    }
}
