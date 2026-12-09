using GmcSmeta.Core.Db;
using Group = GmcSmeta.Core.Domain.KsWorkspaceProjection.Ks3Group;

namespace GmcSmeta.Core.Domain;

/// <summary>Search fields prepared once per authoritative overview snapshot.
/// Preserve ordinal-ignore-case matching, original ordering and filtered totals.</summary>
public sealed class KsOverviewSearchIndex
{
    private sealed record Entry(Group Group, string[] Text);
    private readonly IReadOnlyList<Group> _source;
    private readonly Entry[] _entries;

    public KsOverviewSearchIndex(IReadOnlyList<Group> source)
    {
        _source = source;
        _entries = source.Select(group => new Entry(group, group.Acts.Select(a =>
            $"{group.Title} {a.Number} {a.Date:dd.MM.yyyy} {a.SourceName}").ToArray())).ToArray();
    }

    public IReadOnlyList<Group> Filter(string? search, bool? signed)
    {
        var words = (search ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 && signed is null) return _source;
        var result = new List<Group>();
        foreach (var entry in _entries)
        {
            var group = entry.Group;
            // Keep an entirely matching group by reference. Allocate a
            // replacement list only when a matching prefix must be split.
            List<SqlServerActs.ActInfo>? matches = null;
            decimal total = 0m;
            bool allSigned = true;
            int count = 0;
            for (var i = 0; i < group.Acts.Count; i++)
            {
                var act = group.Acts[i];
                var match = signed is null || act.Signed == signed;
                if (match)
                    foreach (var word in words)
                        if (!entry.Text[i].Contains(word, StringComparison.OrdinalIgnoreCase))
                        {
                            match = false;
                            break;
                        }
                if (!match)
                {
                    if (matches is null && count > 0)
                    {
                        matches = new List<SqlServerActs.ActInfo>(count);
                        for (var j = 0; j < i; j++) matches.Add(group.Acts[j]);
                    }
                    continue;
                }
                if (matches is null && count != i)
                    matches = new List<SqlServerActs.ActInfo>();
                matches?.Add(act);
                count++;
                total += act.Total;
                allSigned &= act.Signed;
            }
            if (count == 0) continue;
            result.Add(count == group.Acts.Count ? group :
                new Group(group.Key, count, total, allSigned, matches!));
        }
        return result;
    }
}
