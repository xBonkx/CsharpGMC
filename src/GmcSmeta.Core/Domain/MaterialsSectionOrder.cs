namespace GmcSmeta.Core.Domain;

internal static class MaterialsSectionOrder
{
    // One ordinary root, only in its current section. NULL is its start.
    // The full native order/membership is verified separately by the writer.
    internal static long[]? Plan(IReadOnlyList<long> displayed, long moving, long? after)
    {
        if (displayed.Count is < 2 or > EstimateDragPlan.MaxPositions ||
            displayed.Any(id => id <= 0) || displayed.Distinct().Count() != displayed.Count ||
            !displayed.Contains(moving) || after == moving) return null;
        var remaining = displayed.Where(id => id != moving).ToList();
        var index = after is long anchor ? remaining.IndexOf(anchor) + 1 : 0;
        if (after is not null && index == 0) return null;
        remaining.Insert(index, moving);
        return remaining.SequenceEqual(displayed) ? null : remaining.ToArray();
    }
}
