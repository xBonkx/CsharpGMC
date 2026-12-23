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
            foreach (var g in CostViewGroups.BySupplier(matches, static row => row.Supplier, token))
            {
                token.ThrowIfCancellationRequested();
                yield return (g.Key.Length == 0 ? "Поставщик не указан" : $"Поставщик: {g.Key}", 0, g.Key, Items(g.Members));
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
