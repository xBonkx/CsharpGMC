using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryWorkRenamePreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var owner = new SqlSectionIdentity(12, 14, Guid.NewGuid(), "kp", "kp", null, null, null,
            "", null, null, null, false, true);
        static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
        var native = new SqlEstimateIdentityOriginal.Row(1, 8, null, null, false, V("Труба Б"), V("м"),
            V(77L), V(2d), V(null), V(null), V(null));
        var original = new SqlEstimateIdentityOriginal(nonce, owner, [native, native with { Id = 2, Name = V("Труба А") }]);
        var first = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 1, "name", " Монтаж трубы ", Guid.NewGuid(), Guid.NewGuid());
        var second = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 2, "name", "Труба Я", Guid.NewGuid(), first.Intent.ClientSessionId);
        var witness = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 14, "Труба Б", "м", "kp", 77);
        var row = new CostSummaryRow(1, 8, "Труба Б", "м", 2m, "", 4m, 10m, 2m, 6m,
            false, false, false, false, 2m, 5m, 1m, 3m, false, 2m, false, false) { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([(8, "Раздел", false)],
            [row, row with { Id = 2, Name = "Труба А" }, row with { Id = 3, Name = "Кран" }], [], [], 18m)
        {
            Origin = new(12, "server", "fixture", "fixture", false),
            DocumentTotals = new(12, "kp", "kp", 0m, 30m, 18m, 48m, 48m, 0m, 3)
        };
        var changes = first.Intent.Changes;
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness)!;
        var independent = SqlServerCostSummary.PreparedSummaryTextRows(data, second.Intent.Changes)!;
        var projected = SqlServerCostSummary.OverlaySummaryMoney(data, [image, independent], CostMissingPrice.None, out _, default)!;
        if (image[1] != (row with { Name = "Монтаж трубы", Work = true }) || data.Rows[0] != row ||
            !ReferenceEquals(data.DocumentTotals, projected.DocumentTotals) || projected.Amounts != data.Amounts)
            throw new Exception("Work rename reclassified money, lost a native field or changed the confirmed source.");

        EstimateView.SummaryProjection View(CostSummaryData snapshot, string search)
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels,
                null, search, "kp", "name", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var sorted = View(projected, "").Rows.Where(r => r.IsPositionRow).Select(r => r.PositionId);
        var before = View(data, "труба");
        var after = View(projected, "труба");
        var layout = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
        if (!sorted.SequenceEqual(new long[] {3, 1, 2}) || same || layout is null || before.Shown != 2 || after.Shown != 1 ||
            after.MSell != 10m || after.WSell != 6m || View(projected, "монтаж").Shown != 1 ||
            SummaryRowSequence.RetainBurstOwners(before.Rows, layout, [1L, 2L], true) != 1 ||
            !before.Rows.Where(r => r.IsPositionRow).All(ownerRow => layout.Any(r => ReferenceEquals(r, ownerRow))) ||
            !layout[^2].IsPositionRow || layout[^2].Name != row.Name || layout.Count(r => r.IsPositionRow) != 2)
            throw new Exception("Work rename lost order, independent FIFO owner or the exact filtered count/amounts.");

        foreach (var opaque in new[] { data with { Rows = [row, row] }, data with { Rows = [row with { FactPrice = 0m }] },
            data with { Rows = [row with { Kids = true }] }, data with { Rows = [row with { NativeProcurementId = 4 }] },
            data with { Rows = [row with { ProcurementIdentityKnown = false }] }, data with { DocumentTotals = null },
            data with { Origin = data.Origin! with { ContractId = 13 } } })
            if (SqlServerCostSummary.PreparedSummaryTextRows(opaque, changes, first, witness) is not null)
                throw new Exception("Incomplete Summary source supplied a work-transition postimage.");
        if (SqlServerCostSummary.PreparedSummaryTextRows(data, changes) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, second, witness) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { CatalogId = 78 }) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { SystemId = 9 }) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { Unit = "шт" }) is not null)
            throw new Exception("Opaque, unrelated or stale identity acquired a work-transition preview.");
    }
}
