using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Python SystemPicker semantics: no selection = all; selected
/// parents include their immediate children, without changing stored rows.</summary>
public static class SummarySystemSelection
{
    public static HashSet<long>? Expand(IEnumerable<long> selected, IReadOnlyDictionary<long, long> parents)
    {
        var ids = selected.ToHashSet();
        if (ids.Count == 0) return null;
        var result = new HashSet<long>(ids);
        foreach (var (child, parent) in parents)
            if (ids.Contains(parent)) result.Add(child);
        return result;
    }

    // The same picker membership is used by the confirmed UI and its cold
    // opening worker. A missing synthetic section is not a selectable system.
    internal static IEnumerable<(long Id, string Label, bool IsSub)> PickerSystems(
        CostSummaryData data, CancellationToken token = default)
    {
        var native = data.Rows is SqlServerCostSummary.OpeningRows owned && owned.IsOwner(data) ? owned : null;
        HashSet<long>? systemsWithRows = null;
        foreach (var system in data.Systems)
        {
            token.ThrowIfCancellationRequested();
            if (system.Label == "Без системы")
            {
                if (native is not null)
                {
                    if (native.For(system.Id).Count == 0) continue;
                }
                else
                {
                    if (systemsWithRows is null)
                    {
                        systemsWithRows = new();
                        foreach (var row in data.Rows)
                        {
                            token.ThrowIfCancellationRequested();
                            systemsWithRows.Add(row.SystemId);
                        }
                    }
                    if (!systemsWithRows.Contains(system.Id)) continue;
                }
            }
            yield return system;
        }
    }

    internal static HashSet<long> ReconcilePicker(CostSummaryData data, HashSet<long> selected,
        CancellationToken token = default)
    {
        if (selected.Count == 0) return selected;
        var available = PickerSystems(data, token).Where(s => selected.Contains(s.Id)).Select(s => s.Id).ToHashSet();
        return available.SetEquals(selected) ? selected : available;
    }

    public static bool MatchesSearch(string label, string query) =>
        GridSearchQuery.MatchesAll(GridSearchQuery.Words(query), label);

    // Python common._family: ВЕ12 -> ВЕ, В1.4 -> В1, ДП1.2 -> ДП1.
    public static string Family(string label)
    {
        var match = System.Text.RegularExpressions.Regex.Match(label ?? "",
            @"^\s*([A-Za-zА-Яа-яЁё]+)(\d*)");
        if (!match.Success) return "";
        var letters = match.Groups[1].Value.ToUpperInvariant();
        var digits = match.Groups[2].Value;
        var next = match.Index + match.Length;
        return digits.Length > 0 && next < label.Length && label[next] is '.' or ','
            ? letters + digits : letters;
    }

    // Group member IDs are part of the identity: if a filter changes the
    // group, do not carry an old selection over to a different set of rows.
    public static string? RowKey(string kind, long systemId, string? supplierKey, IEnumerable<long> members)
    {
        if (kind == "total") return "total";
        if (kind is not ("pos" or "system")) return null;
        // Every ordinary position carries one ID in an array. Avoid building
        // a Distinct set, sorter and array for each row in the grid patch.
        string suffix;
        if (members is long[] { Length: 1 } single)
            suffix = single[0].ToString();
        else
        {
            // Document-order groups normally arrive strictly increasing. Like
            // MaterialsOrder, reuse that array without Distinct/OrderBy/ToArray.
            var ids = members is long[] array && array.Length > 1 && IsStrictlyIncreasing(array)
                ? array
                : members.Distinct().OrderBy(id => id).ToArray();
            if (ids.Length == 0) return null;
            suffix = string.Join(",", ids);
        }
        if (kind == "pos") return "pos:" + suffix;
        return supplierKey is null ? $"sys:{systemId}:{suffix}" :
            $"supplier:{supplierKey.Length}:{supplierKey}:{suffix}";
    }

    private static bool IsStrictlyIncreasing(long[] ids)
    {
        for (var i = 1; i < ids.Length; i++)
            if (ids[i] <= ids[i - 1]) return false;
        return true;
    }

    public static Dictionary<long, string> Labels(IEnumerable<(long Id, string Name)> systems,
        IReadOnlyDictionary<long, long> parents) =>
        DirectParentLabels(systems.Select(s =>
            (s.Id, s.Name, parents.TryGetValue(s.Id, out var parent) ? (long?)parent : null)), " › ");

    internal static Dictionary<long, string> DirectParentLabels(
        IEnumerable<(long Id, string Name, long? Parent)> systems, string separator)
    {
        var labels = new Dictionary<long, string>(systems.TryGetNonEnumeratedCount(out var count) ? count : 0);
        List<(long Id, long Parent, string? Label)>? children = null;
        foreach (var (id, name, parent) in systems)
        {
            labels.Add(id, name);
            if (parent is long pid) (children ??= []).Add((id, pid, null));
        }
        if (children is null) return labels;
        // Resolve against raw names first, even for nested, forward or cyclic parent references.
        for (var i = 0; i < children.Count; i++)
        {
            var (id, parent, _) = children[i];
            if (labels.TryGetValue(parent, out var name))
                children[i] = (id, parent, name + separator + labels[id]);
        }
        foreach (var (id, _, label) in children)
            if (label is not null) labels[id] = label;
        return labels;
    }
}
