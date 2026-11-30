namespace GmcSmeta.Core.Domain;

/// <summary>Display order after readback; use the previous order only if the edited row disappeared.</summary>
public static class KsGridNavigation
{
    public static long? Next(long edited, int step, IReadOnlyList<long> visible, IReadOnlyList<long> previous)
    {
        if (step == 0) return null;
        var direction = Math.Sign(step);
        var index = IndexOf(visible, edited);
        if (index >= 0)
        {
            var next = index + direction;
            return next >= 0 && next < visible.Count ? visible[next] : null;
        }
        // A cleared line may disappear under the "В акте" filter.
        index = IndexOf(previous, edited);
        if (index < 0) return null;
        var allowed = visible.ToHashSet();
        for (var i = index + direction; i >= 0 && i < previous.Count; i += direction)
            if (allowed.Contains(previous[i])) return previous[i];
        return null;
    }

    private static int IndexOf(IReadOnlyList<long> rows, long value)
    {
        for (var i = 0; i < rows.Count; i++)
            if (rows[i] == value) return i;
        return -1;
    }
}
