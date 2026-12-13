namespace GmcSmeta.Core.Domain;

/// <summary>Copy-on-change projection of immutable cost rows, shared by
/// Materials and Summary. Preserve source order and all matching duplicate IDs;
/// a preview is never a write receipt or a substitute for SQL validation.</summary>
public static class CostRowPreview
{
    public static IReadOnlyList<T> MapSelected<T>(IReadOnlyList<T> rows, IReadOnlySet<long> ids,
        Func<T, long> identity, Func<T, T> project) where T : class
    {
        if (ids.Count == 0 || rows.Count == 0) return rows;
        T[]? next = null;
        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < rows.Count; i++)
        {
            var old = rows[i];
            if (!ids.Contains(identity(old))) continue;
            var updated = project(old);
            if (comparer.Equals(old, updated)) continue;
            next ??= rows.ToArray();
            next[i] = updated;
        }
        return next is null ? rows : next;
    }
}
