using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class SummaryWideProjectionChecks
{
    internal static void Run()
    {
        var rows = Enumerable.Range(1, 3100).Select(i => new CostSummaryRow(i, i % 3 + 1,
            "Позиция " + (i % 4 == 0 ? "иная" : "типовая"), "м", i % 3, (i % 4) switch
            { 0 => "", 1 => "Снаб", 2 => "снаб", _ => "Абв" }, i % 5, i % 9, 0m, 2m,
            false, false, false, false, 1m, 3m, 0m, 2m, false, 1m, false, false)).ToArray();
        var data = new CostSummaryData([(2, "Б", true), (7, "Пусто", false), (3, "В", false), (1, "А", false)],
            rows, [("Транспорт", 10m, 20m, "trans")], [], 0m);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        var index = new CostSummarySearchIndex(rows, labels);
        var input = new EstimateView.SummaryProjectionInput(data, index, labels, null, "типовая", "kp", "sell",
            false, CostMissingPrice.None, new(), new() { 2 }, new() { "Снаб" });
        var matches = rows.Where(r => r.Name.EndsWith("типовая")).ToArray();
        foreach (var mode in new[] { "kp", "sup" })
        {
            var projected = EstimateView.BuildSummaryProjection(input with { Mode = mode }, default,
                _ => throw new Exception("Active sort must not publish a provisional group."), 28);
            var expected = mode == "sup"
                ? matches.GroupBy(r => r.Supplier).OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                    .ThenBy(g => g.Key.ToLowerInvariant(), StringComparer.Ordinal)
                    .Select(g => (Closed: g.Key == "Снаб", Rows: g.AsEnumerable()))
                : data.Systems.Where(s => matches.Any(r => r.SystemId == s.Id))
                    .Select(s => (Closed: s.Id == 2, Rows: matches.Where(r => r.SystemId == s.Id)));
            var grouped = expected.Select(g => (g.Closed, Ids: g.Rows.OrderByDescending(r => r.MSell + r.WSell)
                .Select(r => r.Id).ToArray())).ToArray();
            var headers = projected.Rows.Where(r => r.IsSystemHeader).ToArray();
            if (!projected.Filtered || projected.Shown != matches.Length || projected.MCost != matches.Sum(r => r.MCost) ||
                projected.MSell != matches.Sum(r => r.MSell) || projected.WCost != matches.Sum(r => r.WCost) ||
                projected.WSell != matches.Sum(r => r.WSell) || projected.Rows.Any(r => r.IsExtraRow) ||
                headers.Length != grouped.Length || headers.Where((h, i) => !h.MemberIds.SequenceEqual(grouped[i].Ids)).Any() ||
                !projected.Rows.Where(r => r.IsPositionRow).Select(r => r.PositionId)
                    .SequenceEqual(grouped.Where(g => !g.Closed).SelectMany(g => g.Ids)))
                throw new Exception("Wide-filter groups, member IDs, disclosure, stable sort or amounts changed.");
        }

        // An active filter matching EVERY row is unfiltered for extra articles and totals.
        var all = EstimateView.BuildSummaryProjection(input with { Mode = "same", Search = "позиция" }, default);
        if (all.Filtered || all.Shown != rows.Length || !all.Rows.Any(r => r.IsExtraRow) ||
            all.MCost != data.Amounts.MaterialCost || all.MSell != data.Amounts.MaterialSell)
            throw new Exception("All-matching text filter dropped the complete financial basis.");
    }
}
