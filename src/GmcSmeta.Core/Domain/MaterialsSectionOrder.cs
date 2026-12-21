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
}
