namespace GmcSmeta.Core.Domain;

/// <summary>Local presentation preference for one object in one database and navigation mode.</summary>
public sealed record NavigationUse(string Profile, NavigationMode Mode, int ObjectId, int Points, int Day);

public static class NavigationRelevance
{
    private const int MaxPoints = 16;

    internal static bool Valid(NavigationUse? use) => use is { ObjectId: > 0, Points: > 0 and <= MaxPoints,
        Day: >= 0 and <= 3652058, Mode: NavigationMode.Kp or NavigationMode.Contracts, Profile.Length: 64 } &&
        use.Profile.All(char.IsAsciiHexDigit);

    private static int Retained(NavigationUse use, int day) =>
        use.Points >> Math.Clamp((day - use.Day) / 14, 0, 5);

    // Score only a completed visit to a successfully loaded page. No ticking
    // timer, SQL write, or immediate reordering on a selection.
    public static NavigationUse[] Complete(NavigationUse[] uses, string profile, NavigationMode mode,
        int objectId, TimeSpan duration, int day)
    {
        if (mode == NavigationMode.Archive || objectId <= 0 || duration < TimeSpan.FromSeconds(45)) return uses;
        bool Same(NavigationUse u) => u.Profile == profile && u.Mode == mode && u.ObjectId == objectId;
        var previous = uses.FirstOrDefault(Same);
        var points = Math.Min(MaxPoints, (previous is null ? 0 : Retained(previous, day)) +
            (duration >= TimeSpan.FromMinutes(5) ? 3 : 1));
        return uses.Where(u => !Same(u) && Retained(u, day) > 0)
            .Append(new(profile, mode, objectId, points, day)).ToArray();
    }

    // Only folders move, inside their original year and mode. Preserve the
    // last published order during ordinary refresh; rank only at a natural
    // mode entry, using that same order for equal relevance. New folders
    // retain the input (SQL) order among themselves.
    public static IReadOnlyList<NavigationYear> Order(IReadOnlyList<NavigationYear> years,
        IReadOnlyDictionary<int, int>? previous, NavigationUse[] uses, string? profile,
        NavigationMode mode, bool rankNow, int day)
    {
        if (mode == NavigationMode.Archive) return years;
        var scores = rankNow && profile is not null
            ? uses.Where(u => u.Profile == profile && u.Mode == mode)
                .ToDictionary(u => u.ObjectId, u => Retained(u, day))
            : new Dictionary<int, int>();
        return years.Select(year => year with
        {
            Objects = year.Objects.OrderByDescending(g =>
                scores.GetValueOrDefault(g.Object.Id) >= 2 ? scores[g.Object.Id] : 0)
                .ThenBy(g => previous?.GetValueOrDefault(g.Object.Id, int.MaxValue) ?? int.MaxValue).ToArray()
        }).ToArray();
    }
}
