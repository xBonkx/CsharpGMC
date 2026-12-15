using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Contract-level KS grouping, analogous to Python ks3_key: Acts 7.1 and 7.2
/// belong to KS-3 group 7. This pure projection performs no database writes.
/// </summary>
public static class KsWorkspaceProjection
{
    public sealed record Ks3Group(string Key, int Count, decimal Total,
        bool Signed, IReadOnlyList<SqlServerActs.ActInfo> Acts)
    {
        public DateTime Date => Acts.Max(a => a.ExplicitKs3Date ?? a.Date);
        public string Title => "КС-3 № " + Key;
        public string Status => Signed ? "Подписана" : "На подготовке";
    }

    // The active act ID is authoritative. The ComboBox/ListBox are only views.
    public static long ResolveActId(IReadOnlyList<SqlServerActs.ActInfo> acts, long requestedId) =>
        acts.Any(a => a.Id == requestedId) ? requestedId :
        acts.Count == 0 ? 0 : acts[^1].Id;

    public sealed record SummaryGroup(SqlServerActs.SummarySystem System, bool SectionHeader,
        IReadOnlyList<SqlServerActs.SummaryRow> Positions);

    /// <summary>Visible systems in the original order; section headers are
    /// shown only when a direct child has visible positions. Preserve signed
    /// negative remainders and the existing quantity tolerance.</summary>
    public static IEnumerable<SummaryGroup> VisibleSummaryGroups(
        SqlServerActs.SummaryData summary, bool onlyRest)
    {
        var bySystem = summary.Positions
            .Where(p => !onlyRest || Math.Abs(p.Left) > 0.000001m)
            .ToLookup(p => p.SystemId);
        var visibleParents = summary.Systems
            .Where(s => !s.SectionHeader && bySystem.Contains(s.System.SystemId))
            .Select(s => s.System.ParentId).ToHashSet();
        foreach (var (system, sectionHeader) in summary.Systems)
        {
            if (sectionHeader)
            {
                if (visibleParents.Contains(system.SystemId))
                    yield return new SummaryGroup(system, true, Array.Empty<SqlServerActs.SummaryRow>());
            }
            else if (bySystem.Contains(system.SystemId))
                yield return new SummaryGroup(system, false, bySystem[system.SystemId].ToArray());
        }
    }

    /// <summary>Excel intentionally includes all source headers (even empty)
    /// and ignores the screen's remaining-only filter. Preserve the previous
    /// per-system export order and membership with a single lookup.</summary>
    public static IEnumerable<SummaryGroup> ExportSummaryGroups(SqlServerActs.SummaryData summary)
    {
        var bySystem = summary.Positions.ToLookup(p => p.SystemId);
        foreach (var (system, sectionHeader) in summary.Systems)
            yield return new SummaryGroup(system, sectionHeader, bySystem[system.SystemId].ToArray());
    }

    // Filtering the overview must never keep an invisible act selected.
    public static SqlServerActs.ActInfo? VisibleAct(
        IEnumerable<SqlServerActs.ActInfo> visible, long selectedId) =>
        visible.FirstOrDefault(a => a.Id == selectedId);

    public static string GroupKey(string? number)
    {
        var v = (number ?? "").Trim().TrimStart('№', ' ').Trim();
        if (v.Length == 0) return "Без номера";
        return v.Split('.', 2)[0].Trim();
    }

    public static string GroupKey(SqlServerActs.ActInfo act)
    {
        if (!string.IsNullOrWhiteSpace(act.PreviewKs3Group)) return act.PreviewKs3Group;
        if (!string.IsNullOrWhiteSpace(act.ExplicitKs3Group)) return act.ExplicitKs3Group;
        var number = (act.Number ?? "").Trim();
        if (act.GrossAdjustmentCents != 0)
        {
            var parts = number.Split('-', 2);
            if (parts.Length == 2 &&
                long.TryParse(parts[0], out _) &&
                long.TryParse(parts[1], out _))
                return parts[0];
        }
        return GroupKey(number);
    }

    private static readonly IComparer<string> ActNumberComparer =
        Comparer<string>.Create(EstimateViewProjection.NaturalCompare);

    private static IReadOnlyList<SqlServerActs.ActInfo> OrderedActs(
        string key, IEnumerable<SqlServerActs.ActInfo> source)
    {
        var acts = source.ToArray();
        // A stored permutation only applies to its complete current group.
        if (acts.All(a => a.Ks3OrderGroup == key && a.Ks3OrderIndex.HasValue) &&
            acts.Select(a => a.Ks3OrderIndex!.Value).OrderBy(i => i)
                .SequenceEqual(Enumerable.Range(0, acts.Length)))
            return acts.OrderBy(a => a.Ks3OrderIndex).ToArray();
        return acts.OrderBy(a => a.Date).ThenBy(a => a.Number, ActNumberComparer)
            .ThenBy(a => a.Id).ToArray();
    }

    public static IReadOnlyList<SqlServerActs.ActInfo> ApplyStoredOrder(
        IReadOnlyList<SqlServerActs.ActInfo> acts, IReadOnlyDictionary<string, long[]> stored)
    {
        var indexes = new Dictionary<long, (string Key, int Index)>();
        foreach (var group in acts.GroupBy(GroupKey))
        {
            if (!stored.TryGetValue(group.Key, out var ids) || ids is null ||
                ids.Length != group.Count() || ids.Distinct().Count() != ids.Length ||
                !group.Select(a => a.Id).ToHashSet().SetEquals(ids)) continue;
            for (var i = 0; i < ids.Length; i++) indexes.Add(ids[i], (group.Key, i));
        }
        return acts.Select(a => indexes.TryGetValue(a.Id, out var rank)
            ? a with { Ks3OrderGroup = rank.Key, Ks3OrderIndex = rank.Index }
            : a with { Ks3OrderGroup = null, Ks3OrderIndex = null }).ToArray();
    }

    public static long[]? ReorderWithinGroup(Ks3Group group, long sourceId, long targetId, bool before)
    {
        if (sourceId == targetId || group.Acts.Any(a => a.Signed)) return null;
        var ids = group.Acts.Select(a => a.Id).ToList();
        if (!ids.Remove(sourceId) || !ids.Contains(targetId)) return null;
        ids.Insert(ids.IndexOf(targetId) + (before ? 0 : 1), sourceId);
        return ids.SequenceEqual(group.Acts.Select(a => a.Id)) ? null : ids.ToArray();
    }

    public static IReadOnlyList<Ks3Group> Build(IReadOnlyList<SqlServerActs.ActInfo> source)
    {
        // Native act IDs are unique across the entire legal scope, not per group.
        // Reject corrupt membership before any overview or report sums it.
        var actIds = new HashSet<long>(source.Count);
        foreach (var act in source)
            if (!actIds.Add(act.Id))
                throw new InvalidOperationException("Акт КС-2 повторяется в составе договора. Обновите список актов.");
        return source.GroupBy(GroupKey)
            .Select(g => new Ks3Group(g.Key, g.Count(), g.Sum(a => a.Total),
                g.All(a => a.Signed), OrderedActs(g.Key, g)))
            .OrderBy(g => g.Acts.Min(a => a.ExplicitKs3Date ?? a.Date)).ThenBy(g => g.Key).ToList();
    }

    public static IReadOnlyList<Ks3Group> Filter(
        IReadOnlyList<Ks3Group> source, string? search, bool? signed) =>
        string.IsNullOrWhiteSpace(search) && signed is null
            ? source : new KsOverviewSearchIndex(source).Filter(search, signed);
}
