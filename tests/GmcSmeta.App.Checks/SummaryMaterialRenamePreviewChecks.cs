using System.Data;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryMaterialRenamePreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789", oldName = "Монтаж щита", newName = "Коробка";
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(12, 14, epoch, "kp", "kp", null, null, null, "", null, null, null, false, true);
        static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        var native = new SqlEstimateIdentityOriginal.Row(1, 8, null, null, false, V(oldName), V("шт"),
            V(77L), V(2d), V(null), V(null), V(null));
        var original = new SqlEstimateIdentityOriginal(nonce, owner, [native]);
        var command = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 1, "name", newName, Guid.NewGuid(), Guid.NewGuid());

        SqlScopedNumericCell Quantity(long id = 1, long catalog = 77, double amount = 2,
            string unit = "шт", Guid? generation = null, long contract = 12, string form = "kp", long obj = 14)
        {
            using var table = new DataTable();
            object[] values = [generation ?? epoch, 8L, obj, oldName, unit, catalog, "", "КП", "Раздел", form];
            foreach (var value in values) table.Columns.Add("c" + table.Columns.Count, value.GetType());
            table.Rows.Add(values);
            using var reader = table.CreateDataReader();
            reader.Read();
            var identity = new SqlNoteWriteBaseline(reader, contract, id, schema32Fixture: true);
            return new(identity, SqlPositionNumericField.Quantity, V(amount), V(null));
        }
        var quantity = Quantity();
        bool Allowed(SqlEstimateIdentityOriginal doc, SqlScopedNumericCell? q) =>
            SqlServerCostSummary.MatchesSummaryWorkRenameSource(doc, q, 1, 8, oldName, "шт");
        var linked = new SqlEstimateIdentityOriginal(nonce, owner, [native, native with { Id = 2, Parent = 1 }]);
        if (!Allowed(original, quantity) || Allowed(original, null) || Allowed(linked, quantity) ||
            Allowed(new(nonce, owner with { Locked = true }, [native]), quantity) ||
            Allowed(new(nonce, owner, [native with { StageSource = 2 }]), quantity))
            throw new Exception("Work rename requires an unlocked, independent, matching native leaf.");

        var root = new CostSummaryRow(1, 8, oldName, "шт", 2m, "", 4m, 10m, 6m, 8m,
            false, false, false, false, 2m, 5m, 3m, 4m, false, 2m, false, true) { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([(8, "Раздел", false)],
            [root, root with { Id = 2, Name = "Монтаж узла" }, root with { Id = 3, Name = "Ящик", Work = false }], [], [], 24m)
        {
            Origin = new(12, "server", "fixture", "fixture", false),
            DocumentTotals = new(12, "kp", "kp", 0m, 30m, 24m, 54m, 54m, 0m, 3)
        };
        IReadOnlyDictionary<long, CostSummaryRow>? Image(CostSummaryData source, SqlScopedNumericCell? q) =>
            SqlServerCostSummary.PreparedSummaryTextRows(source, command.Intent.Changes, command, workQuantity: q);
        foreach (var stale in new[] { Quantity(2), Quantity(catalog: 78), Quantity(amount: 3), Quantity(unit: "м"),
            Quantity(generation: Guid.NewGuid()), Quantity(contract: 13), Quantity(form: "r4"), Quantity(obj: 16) })
            if (Allowed(original, stale) || Image(data, stale) is not null)
                throw new Exception("Foreign or stale work quantity was used as identity evidence.");
        if (Image(data, null) is not null || Image(data with { Rows = [root, root] }, quantity) is not null ||
            Image(data with { Rows = [root with { NativeProcurementId = 99 }] }, quantity) is not null ||
            Image(data with { Rows = [root with { Kids = true }] }, quantity) is not null ||
            Image(data with { Rows = [root with { ProcurementIdentityKnown = false }] }, quantity) is not null)
            throw new Exception("Incomplete or ambiguous work row acquired a material postimage.");

        var image = Image(data, quantity)!;
        var next = SqlServerCostSummary.OverlaySummaryMoney(data, [image], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData source, string search)
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(source, new CostSummarySearchIndex(source.Rows, labels), labels,
                null, search, "kp", "name", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var before = View(data, "монтаж"); var after = View(next, "монтаж");
        var order = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
        if (image[1] != (root with { Name = newName, Work = false }) || !root.Work || root.Name != oldName ||
            next.Amounts != data.Amounts || !ReferenceEquals(next.DocumentTotals, data.DocumentTotals) ||
            before.Shown != 2 || after.Shown != 1 || after.MSell != 10m || after.WSell != 8m ||
            View(next, "").Rows.First(r => r.IsPositionRow).PositionId != 1 ||
            same || order is null || SummaryRowSequence.RetainBurstOwners(before.Rows, order, [1L, 2L], true) != 1 ||
            !before.Rows.Where(r => r.IsPositionRow).All(r => order.Any(p => ReferenceEquals(r, p))))
            throw new Exception("Reverse rename lost the exact order, matching sums, queue owners or original.");
    }
}
