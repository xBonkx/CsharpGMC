using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Embedded Summary groups consume the match stream once. Keep references
/// to the immutable source rows; project financial records only for the current group.</summary>
internal static class SummaryProjectionGroups
{
    internal static IEnumerable<(string Title, long SystemId, string? SupplierKey, IEnumerable<T> Items)>
        InViewOrder<T>(IEnumerable<CostSummaryRow> matches,
            IReadOnlyList<(long Id, string Label, bool IsSub)> systems, IReadOnlyDictionary<long, string> labels,
            bool suppliers, Func<CostSummaryRow, T> project, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IEnumerable<T> Items(IEnumerable<CostSummaryRow> members)
        {
            foreach (var row in members)
            {
                token.ThrowIfCancellationRequested();
                yield return project(row);
            }
        }

        if (suppliers)
        {
            var groups = matches.GroupBy(row => { token.ThrowIfCancellationRequested(); return row.Supplier; });
            // Stable ties remain in first-seen order; the unspecified supplier is last.
            foreach (var g in groups.OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                         .ThenBy(g => g.Key.Length == 0 ? "" : g.Key.ToLowerInvariant(), StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                yield return (g.Key.Length == 0 ? "Поставщик не указан" : $"Поставщик: {g.Key}", 0, g.Key, Items(g));
            }
        }
        else
        {
            var bySystem = matches.ToLookup(row => { token.ThrowIfCancellationRequested(); return row.SystemId; });
            foreach (var (id, label, _) in systems)
            {
                token.ThrowIfCancellationRequested();
                if (bySystem.Contains(id)) yield return (labels.GetValueOrDefault(id, label), id, null, Items(bySystem[id]));
            }
        }
    }
}
