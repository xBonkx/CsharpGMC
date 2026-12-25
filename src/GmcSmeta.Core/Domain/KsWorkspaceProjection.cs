using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Contract-level KS grouping, analogous to Python ks3_key: Acts 7.1 and 7.2
/// belong to KS-3 group 7. This pure projection performs no database writes.
/// </summary>
public static class KsWorkspaceProjection
{
    // Presentation only; sum the already projected monetary remainder, not
    // rounded display text, a section total, or one copy per selected cell.
    internal static decimal? SelectedRemainderSum(IEnumerable<(long PositionId, decimal LeftSum)> rows)
    {
        var seen = new HashSet<long>();
        decimal total = 0;
        foreach (var row in rows)
            if (row.PositionId > 0 && seen.Add(row.PositionId)) total += row.LeftSum;
        return seen.Count == 0 ? null : total;
    }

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
        var dot = v.IndexOf('.');
        return dot < 0 ? v : v[..dot].TrimEnd();
    }

    public static string GroupKey(SqlServerActs.ActInfo act)
    {
        if (!string.IsNullOrWhiteSpace(act.PreviewKs3Group)) return act.PreviewKs3Group;
        if (!string.IsNullOrWhiteSpace(act.ExplicitKs3Group)) return act.ExplicitKs3Group;
        var number = (act.Number ?? "").Trim();
        if (act.GrossAdjustmentCents != 0)
        {
            var dash = number.IndexOf('-');
            if (dash >= 0 && long.TryParse(number.AsSpan(0, dash), out _) &&
                long.TryParse(number.AsSpan(dash + 1), out _))
                return number[..dash];
        }
        return GroupKey(number);
    }

    private static int CompareActs(SqlServerActs.ActInfo a, SqlServerActs.ActInfo b)
    {
        var date = a.Date.CompareTo(b.Date);
        if (date != 0) return date;
        var number = EstimateViewProjection.NaturalCompare(a.Number, b.Number);
        return number != 0 ? number : a.Id.CompareTo(b.Id);
    }

    private static IReadOnlyList<SqlServerActs.ActInfo> OrderedActs(
        string key, IGrouping<string, SqlServerActs.ActInfo> source)
    {
        // Validate and apply a complete stored permutation together. Never display partial ranks.
        if (source.First().Ks3OrderGroup == key)
        {
            var ranked = new SqlServerActs.ActInfo[source.Count()];
            var used = 0;
            foreach (var a in source)
            {
                if (a.Ks3OrderGroup != key || a.Ks3OrderIndex is not int i ||
                    (uint)i >= (uint)ranked.Length || ranked[i] is not null) break;
                ranked[i] = a;
                used++;
            }
            if (used == ranked.Length) return ranked;
        }
        var acts = source.ToArray();
        // SQL already delivers date/ID order. Skip sorting only when natural number order agrees.
        for (var i = 1; i < acts.Length; i++)
            if (CompareActs(acts[i - 1], acts[i]) > 0)
            {
                Array.Sort(acts, CompareActs);
                break;
            }
        return acts;
    }

    public static IReadOnlyList<SqlServerActs.ActInfo> ApplyStoredOrder(
        IReadOnlyList<SqlServerActs.ActInfo> acts, IReadOnlyDictionary<string, long[]> stored)
    {
        var indexes = new Dictionary<long, (string Key, int Index)>();
        if (stored.Count > 0)
        {
            // A saved order for one group must not build member lists for all the others.
            var candidates = acts.Select(a => (Key: GroupKey(a), a.Id)).Where(a => stored.ContainsKey(a.Key));
            foreach (var group in candidates.GroupBy(a => a.Key, a => a.Id))
            {
                var ids = stored[group.Key];
                if (ids is null || ids.Length != group.Count()) continue;
                var members = group.ToHashSet();
                if (ids.Any(id => !members.Remove(id))) continue;
                for (var i = 0; i < ids.Length; i++) indexes.Add(ids[i], (group.Key, i));
            }
        }
        return acts.Select(a =>
        {
            int? index = indexes.TryGetValue(a.Id, out var rank) ? rank.Index : null;
            return a.Ks3OrderGroup == rank.Key && a.Ks3OrderIndex == index ? a :
                a with { Ks3OrderGroup = rank.Key, Ks3OrderIndex = index };
        }).ToArray();
    }

    public static long[]? ReorderWithinGroup(Ks3Group group, long sourceId, long targetId, bool before)
    {
        if (sourceId == targetId || group.Acts.Any(a => a.Signed)) return null;
        var ids = group.Acts.Select(a => a.Id).ToList();
        if (!ids.Remove(sourceId) || !ids.Contains(targetId)) return null;
        ids.Insert(ids.IndexOf(targetId) + (before ? 0 : 1), sourceId);
        return ids.SequenceEqual(group.Acts.Select(a => a.Id)) ? null : ids.ToArray();
    }

    // An explicitly frozen source owns its preparation. Neither an equal
    // document ID nor a mutable array can borrow this grouping; a changed
    // projection produces its own immutable row list.
    private sealed class FrozenActRows:IReadOnlyList<SqlServerActs.ActInfo>
    {
        private readonly SqlServerActs.ActInfo[] rows;
        private readonly Lazy<IReadOnlyList<Ks3Group>> groups;
        internal FrozenActRows(IReadOnlyList<SqlServerActs.ActInfo> source)
        {
            rows=source.ToArray();
            groups=new(()=>Array.AsReadOnly(BuildCore(rows).Select(g=>
                g with {Acts=Array.AsReadOnly(g.Acts as SqlServerActs.ActInfo[] ?? g.Acts.ToArray())}).ToArray()));
        }
        internal IReadOnlyList<Ks3Group> Groups=>groups.Value;
        public int Count=>rows.Length;
        public SqlServerActs.ActInfo this[int index]=>rows[index];
        public IEnumerator<SqlServerActs.ActInfo> GetEnumerator()=>((IEnumerable<SqlServerActs.ActInfo>)rows).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>rows.GetEnumerator();
    }

    internal static IReadOnlyList<SqlServerActs.ActInfo> FreezeActRows(IReadOnlyList<SqlServerActs.ActInfo> source)=>
        source is FrozenActRows ? source : new FrozenActRows(source);

    public static IReadOnlyList<Ks3Group> Build(IReadOnlyList<SqlServerActs.ActInfo> source)=>
        source is FrozenActRows native ? native.Groups : BuildCore(source);

    private static IReadOnlyList<Ks3Group> BuildCore(IReadOnlyList<SqlServerActs.ActInfo> source)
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
