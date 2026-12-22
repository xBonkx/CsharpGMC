using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryTypedSupplierPreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789", name = "Ёлка 🔧";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var operation = Guid.NewGuid();
        var absent = new SqlMaterialSupplierAbsence(12, 1, epoch, 8, 4, null, "Труба", "м", false, null, null)
            { OrdinaryRootForm = "kp" };
        var witness = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 4, "Труба", "м", "kp", 7);
        var row = new CostSummaryRow(1, 8, "Труба", "м", 1.5m, "", 3m, 4.5m, 0m, 0m,
            false, false, true, true, 2m, 3m, null, null, false, 2m, false, false) { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([(8, "Раздел", false)], [row, row with { Id = 2, Name = "Кран" }], [], [], 0m)
            { Origin = new(12, "server", "fixture", "fixture", false) };
        var selected = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = witness };
        SqlMaterialSupplierCreateCommand Create(bool strict) => SqlMaterialSupplierCreateCommand.CreateSummary(nonce,
            absent, 7, null, "  " + name + " ", operation, session, exactFirstName: strict);
        var command = Create(true); var legacy = Create(false);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var labels = EstimateView.SummaryFirstSupplierPreview(data, prepared, selected)!;
        var next = SqlServerCostSummary.OverlaySummaryMoney(data, [labels], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData snapshot, string search = "")
        {
            var names = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, names), names,
                null, search, "sup", "kp", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var original = View(data); var projected = View(next);
        var order = SummaryRowSequence.PreviewOrder(original.Rows, projected.Rows, out var same);
        var filtered = View(next, name);
        if (order is null || same || !ReferenceEquals(order.Single(r => r.PositionId == 1), original.Rows.Single(r => r.PositionId == 1)) ||
            projected.Rows.First() is not { IsSystemHeader: true, SupplierGroupKey: name, MemberIds: [1] } ||
            filtered.Shown != 1 || filtered.MSell != 4.5m || filtered.MCost != 3m || View(data, name).Shown != 0 ||
            original.Amounts != projected.Amounts || labels[1].ProcurementIdentityKnown || labels[1].NativeProcurementId is not null ||
            data.Rows[0] != row || labels[1] != (row with { Supplier = name, ProcurementIdentityKnown = false }))
            throw new Exception("Typed first supplier changed a write witness, selected owner, filter or money.");

        foreach (var other in new[] { witness with { CatalogId = 8 }, witness with { ObjectId = 9 },
            witness with { Source = "shop" }, witness with { NativeInvoiceFact = 0d }, witness with { ProcurementId = 10 } })
            if (EstimateView.SummaryFirstSupplierPreview(data, prepared, new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>
                { [1] = other }) is not null) throw new Exception("A stale supplier original supplied a group label.");
        if (EstimateView.SummaryFirstSupplierPreview(data with { Origin = null }, prepared, selected) is not null ||
            EstimateView.SummaryFirstSupplierPreview(data with { Rows = [row with { Kids = true }] }, prepared, selected) is not null ||
            EstimateView.SummaryFirstSupplierPreview(data, SqlWriteExecutor.Prepare(legacy.Intent, legacy), selected) is not null ||
            legacy.Intent.RequestFingerprint == command.Intent.RequestFingerprint)
            throw new Exception("An unbound owner or generic by-name command established an exact group.");

        var native = new SqlMaterialSupplierCreateCommand.CreatedProof(21, new DateTime(123456), "operator", new(17, name));
        var payload = command.EncodeProof(command.Intent, native);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = payload };
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        if (undo.Intent.Changes is not [{ Target: { Id: 1, Field: "material_supplier_creation" }, Desired.Value: null }] ||
            !undo.Intent.Expectations.Any(e => e.Target.Field == "exact_supplier_spelling" && Equals(e.Expected.Value, true)) ||
            undo.DecodeProof(payload, new(command.Intent)) != native ||
            EstimateView.SummaryFirstSupplierPreview(data, SqlWriteExecutor.Prepare(undo.Intent, undo), selected) is not null)
            throw new Exception("Inverse lost the physical supplier/own procurement or offered a new-name preview.");
        foreach (var spelling in new[] { "ёлка 🔧", "Елка 🔧", name + " " })
        {
            var variant = native with { Supplier = new(17, spelling) };
            if (legacy.DecodeProof(legacy.EncodeProof(legacy.Intent, variant), new(legacy.Intent)) != variant)
                throw new Exception("An unrelated by-name command lost native collation semantics.");
            try { _ = command.DecodeProof(command.EncodeProof(command.Intent, variant), new(command.Intent)); }
            catch (SqlWriteDependencyException) { continue; }
            throw new Exception("A collation-equivalent spelling passed the strict native check.");
        }
    }
}
