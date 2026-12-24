namespace GmcSmeta.Core.Domain;

internal static class MaterialsSectionOrder
{
    // One block of ordinary roots, only in its current section. NULL is its start.
    // The full native order/membership is verified separately by the writer.
    internal static long[]? Plan(IReadOnlyList<long> displayed, IReadOnlyList<long> moving, long? after)
    {
        if (displayed.Count is < 2 or > EstimateDragPlan.MaxPositions ||
            moving.Count == 0 || moving.Count >= displayed.Count) return null;
        var ids = displayed.ToHashSet();
        var selected = moving.ToHashSet();
        if (displayed.Any(id => id <= 0) || ids.Count != displayed.Count ||
            selected.Count != moving.Count || !selected.IsSubsetOf(ids) ||
            after is long target && selected.Contains(target)) return null;
        var remaining = displayed.Where(id => !selected.Contains(id)).ToList();
        var index = after is long anchor ? remaining.IndexOf(anchor) + 1 : 0;
        if (after is not null && index == 0) return null;
        remaining.InsertRange(index, displayed.Where(selected.Contains));
        return remaining.SequenceEqual(displayed) ? null : remaining.ToArray();
    }

    // The complete projected section uses the same root + child placement as
    // КП. The grip selects only roots; their components stay in sibling order.
    internal static long[]? PlanFamilies(IReadOnlyList<EstimateDragPlan.Position> displayed,
        IReadOnlyList<long> moving,long? after)
    {
        if (displayed.Count is < 2 or > EstimateDragPlan.MaxPositions) return null;
        var system=displayed[0].SystemId;
        if (system<=0 || displayed.Any(row=>row.SystemId!=system)) return null;
        var selected=moving.ToHashSet();
        var roots=displayed.Where(row=>row.ParentId is null).Select(row=>row.Id).ToArray();
        if (selected.Count!=moving.Count || selected.Count==0 || selected.Count>=roots.Length ||
            !selected.IsSubsetOf(roots) || after is long anchor && (!roots.Contains(anchor) || selected.Contains(anchor)))
            return null;
        try
        {
            var plan=EstimateDragPlan.PlacePositions(displayed,[new(system,null,0,"")],
                roots.Where(selected.Contains).ToArray(),system,after);
            var requested=plan.Assignments.Select(row=>row.Id).ToArray();
            return requested.SequenceEqual(displayed.Select(row=>row.Id)) ? null : requested;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }
}
