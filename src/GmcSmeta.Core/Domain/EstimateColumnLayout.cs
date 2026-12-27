namespace GmcSmeta.Core.Domain;

/// <summary>Pure view layout policy for the estimate grid. No document or SQL state.</summary>
public static class EstimateColumnLayout
{
    public enum Role { Fixed, Name, Note }
    public sealed record Column(string Key, double Preferred, double Minimum, Role Kind, bool UserPreferred = false);

    /// <summary>
    /// Give up space in Note first, then Name, then fixed columns above their
    /// readable minima. Preserve minima even if the viewport is narrower:
    /// horizontal scrolling is preferable to unreadable amounts.
    /// Distribute extra space to Note, falling back to Name when Note is hidden.
    /// Preferred widths are inputs only; callers persist manual changes separately.
    /// In responsive mode, user preferences and the last edited column yield
    /// only after automatic columns, but never override readable minima.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Fit(
        IReadOnlyList<Column> columns, double available, bool manual = false, string? priorityKey = null)
    {
        if (!double.IsFinite(available)) throw new ArgumentOutOfRangeException(nameof(available));
        if (columns.Any(c => !double.IsFinite(c.Preferred) ||
                             !double.IsFinite(c.Minimum) || c.Minimum <= 0))
            throw new ArgumentException("Invalid column dimensions.", nameof(columns));

        var sizes = columns.ToDictionary(c => c.Key, c => Math.Max(c.Minimum, c.Preferred));
        // Explicit widths must not compete with the viewport. The grid scrolls if needed.
        if (manual) return sizes;
        var excess = sizes.Values.Sum() - Math.Max(0, available);
        if (excess > 0)
        {
            foreach (var c in columns.OrderBy(c => c.Key == priorityKey ? 2 : c.UserPreferred ? 1 : 0)
                     .ThenBy(c => c.Kind switch
                     { Role.Note => 0, Role.Name => 1, _ => 2 })
                     .ThenByDescending(c => sizes[c.Key]))
            {
                var take = Math.Min(excess, sizes[c.Key] - c.Minimum);
                sizes[c.Key] -= take;
                excess -= take;
                if (excess <= 0.001) break;
            }
        }
        else if (excess < 0)
        {
            // The column just resized is the user's immediate intent, not the
            // automatic stretch target. Prefer unmodified flexible columns;
            // otherwise share slack rather than undoing a narrowed name.
            var flexible = columns.Where(c => c.Key != priorityKey && !c.UserPreferred).ToArray();
            if (flexible.Length == 0)
                flexible = columns.Where(c => c.Key != priorityKey).ToArray();
            if (flexible.Length == 0) flexible = columns.ToArray();
            var target = flexible.FirstOrDefault(c => c.Kind == Role.Note) ??
                         flexible.FirstOrDefault(c => c.Kind == Role.Name);
            if (target is not null) sizes[target.Key] -= excess;
            else if (flexible.Length > 0 && (priorityKey is not null || columns.Any(c => c.UserPreferred)))
            {
                var extra = -excess;
                var share = Math.Floor(extra / flexible.Length);
                foreach (var column in flexible)
                {
                    var add = ReferenceEquals(column, flexible[^1]) ? extra : share;
                    sizes[column.Key] += add;
                    extra -= add;
                }
            }
        }
        return sizes;
    }
}
