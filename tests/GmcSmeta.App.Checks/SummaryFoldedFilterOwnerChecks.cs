using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryFoldedFilterOwnerChecks
{
    internal static void Run()
    {
        var row = new CostSummaryRow(1, 10, "Мат А", "м", 2m, "", 4m, 10m, 2m, 6m,
            false, false, false, false, 2m, 5m, 1m, 3m, false, 2m, false, false);
        var data = new CostSummaryData([(10, "Первый", false), (20, "Второй", false)],
            [row, row with { Id = 2, Name = "Мат Б" }, row with { Id = 3, SystemId = 20, Name = "Мат В" },
                row with { Id = 4, SystemId = 20, Name = "Мат Г" }, row with { Id = 5, Name = "Кран" }], [], [], 30m);
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, [new(new(SqlWriteEntity.Position, 1, "name"),
            SqlWriteValue.From("Мат А"), SqlWriteValue.From("Деталь"))])!;
        var draft = SqlServerCostSummary.OverlaySummaryMoney(data, [image], CostMissingPrice.None, out _, default)!;
        var labels = new Dictionary<long, string> { [10] = "Первый", [20] = "Второй" };
        var folded = new HashSet<long> { 20 };
        var held = new HashSet<long> { 1, 2, 3 };

        EstimateView.SummaryProjection View(CostSummaryData snapshot, string sort, HashSet<long> closed) =>
            EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels,
                null, "мат", "kp", sort, false, CostMissingPrice.None, new(), closed, new()), default);

        foreach (var sort in new[] { "kp", "name" })
        {
            var before = View(data, sort, folded);
            var after = View(draft, sort, folded);
            var outside = SummaryRowSequence.NonmatchingFoldedOwners(after.Rows, after.Shown, folded, held, default);
            var layout = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
            if (before.FoldedVisible != 2 || before.Shown != 4 || after.FoldedVisible != 1 || after.Shown != 3 ||
                (after.MCost, after.MSell, after.WCost, after.WSell) != (12m, 30m, 6m, 18m) ||
                outside is null || !outside.SetEquals([1L]) || same || layout is null ||
                SummaryRowSequence.RetainBurstOwners(before.Rows, layout, [1L, 2L], true, outside) != 1 ||
                layout.Count(r => r.IsPositionRow) != after.FoldedVisible + 1 ||
                !ReferenceEquals(layout[^2], before.Rows.Single(r => r.PositionId == 1)) ||
                !ReferenceEquals(layout.Single(r => r.PositionId == 2), before.Rows.Single(r => r.PositionId == 2)) ||
                layout[^3].Kind != "pending" || !layout[^1].IsTotalRow)
                throw new Exception("Folded matches, filtered money or original FIFO owner lost during rename.");

            // A real match now hidden under a header is not a nonmatch. An absent new owner not in
            // this worker snapshot must not be pinned either. Both refusals leave the frame intact.
            var expanded = View(data, sort, []);
            var other = SummaryRowSequence.PreviewOrder(expanded.Rows, after.Rows, out _)!;
            var saved = other.ToArray();
            if (SummaryRowSequence.RetainBurstOwners(expanded.Rows, other, [1L, 3L], true, outside) is not null ||
                SummaryRowSequence.RetainBurstOwners(expanded.Rows, other, [1L], true, new HashSet<long>()) is not null ||
                !other.SequenceEqual(saved, ReferenceEqualityComparer.Instance))
                throw new Exception("Hidden, unproven or unobserved FIFO owner was pinned.");

            var duplicate = after.Rows.Select(r => r.IsSystemHeader && r.SystemId == 20
                ? r with { MemberIds = [3, 3] } : r).ToList();
            var wrongLeaf = after.Rows.Select(r => r.IsPositionRow ? r with { SystemId = 20 } : r).ToList();
            if (SummaryRowSequence.NonmatchingFoldedOwners(duplicate, after.Shown, folded, held, default) is not null ||
                SummaryRowSequence.NonmatchingFoldedOwners(wrongLeaf, after.Shown, folded, held, default) is not null ||
                SummaryRowSequence.NonmatchingFoldedOwners(after.Rows, after.Shown + 1, folded, held, default) is not null)
                throw new Exception("Duplicate, misplaced or missing native matches established an absence proof.");
        }
    }
}
