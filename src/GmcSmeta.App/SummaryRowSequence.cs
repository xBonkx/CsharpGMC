using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App;

/// <summary>Presentation equivalence and exact, unambiguous restore targets.
/// Member IDs are also write targets: sequence equality is intentional.</summary>
internal static class SummaryRowSequence
{
    internal static bool Same(IReadOnlyList<Row> current, IReadOnlyList<Row> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (ReferenceEquals(a, b)) continue;
            if (!a.MemberIds.AsSpan().SequenceEqual(b.MemberIds)) return false;
            // Record equality checks every stored presentation field, not just
            // the visible amounts. Normalize the sole array field for comparison.
            if (a.MemberIds != b.MemberIds)
            {
                if ((a with { MemberIds = b.MemberIds }) != b) return false;
            }
            else if (a != b) return false;
        }
        return true;
    }

    internal static string Identity(Row row) =>
        GmcSmeta.Core.Domain.SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds)
            + (row.MemberIds.Length == 0 ? "|" + row.Name : "");

    internal static bool Patch(System.Collections.ObjectModel.ObservableCollection<Row> current,
        IReadOnlyList<Row> next, bool allowStructure = true)
    {
        // Compute identity once per row (group keys sort and join member IDs).
        // Null means ambiguous, including a third duplicate; never reuse it.
        var old = new Dictionary<string, Row?>(current.Count, StringComparer.Ordinal);
        foreach (var row in current)
        {
            var key = Identity(row);
            if (!old.TryAdd(key, row)) old[key] = null;
        }
        var keys = new string[next.Count];
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < next.Count; i++)
        {
            var key = keys[i] = Identity(next[i]);
            if (!unique.Add(key)) duplicates.Add(key);
        }
        var target = new Row[next.Count];
        for (var i = 0; i < target.Length; i++)
            target[i] = !duplicates.Contains(keys[i]) && old.TryGetValue(keys[i], out var prior) && prior is not null
                ? prior : next[i];
        var structural = current.Count != target.Length;
        for (var i = 0; !structural && i < target.Length; i++)
            structural = !ReferenceEquals(current[i], target[i]);
        for (var i = 0; i < next.Count; i++)
            if (!ReferenceEquals(target[i], next[i]) &&
                (target[i] with { MemberIds = next[i].MemberIds }) != next[i]) target[i].ApplyPresentation(next[i]);
        if (!structural) return false;
        if (!allowStructure) return true;
        for (var i = 0; i < target.Length; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], target[i])) continue;
            var found = -1;
            for (var j = i + 1; j < current.Count; j++) if (ReferenceEquals(current[j], target[i])) { found = j; break; }
            if (found >= 0) current.Move(found, i); else current.Insert(i, target[i]);
        }
        while (current.Count > target.Length) current.RemoveAt(current.Count - 1);
        return structural;
    }

    internal static Dictionary<string, Row> RestoreCandidates(IEnumerable<Row> rows,
        IReadOnlySet<string> selected, params string?[] anchors)
    {
        var wanted = new HashSet<string>(selected, StringComparer.Ordinal);
        foreach (var key in anchors)
            if (key is not null) wanted.Add(key);
        var matches = new Dictionary<string, Row>(StringComparer.Ordinal);
        if (wanted.Count == 0) return matches;
        // An ambiguous key is permanently removed, even if a third match appears.
        foreach (var row in rows)
        {
            var key = GmcSmeta.Core.Domain.SummarySystemSelection.RowKey(
                row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds);
            if (key is null || !wanted.Contains(key)) continue;
            if (!matches.TryAdd(key, row))
            {
                matches.Remove(key);
                wanted.Remove(key);
            }
        }
        return matches;
    }
}
