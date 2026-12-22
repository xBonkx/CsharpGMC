using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummarySelectedTypedSupplierChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789", name = "Ёлка 🔧";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var operation = Guid.NewGuid();
        var a = new SqlMaterialSupplierAbsence(12, 1, epoch, 8, 4, null, "Кран", "шт", false, null, null)
            { OrdinaryRootForm = "kp" };
        var b = a with { PositionId = 2, SystemId = 9, Name = "Отвод" };
        var wa = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 4, a.Name, a.Unit, "kp", 7);
        var wb = wa with { SystemId = 9, PositionName = b.Name, CatalogId = 8 };
        var selected = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = wa, [2] = wb };
        var one = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = wa };
        var row = new CostSummaryRow(1, 8, a.Name, a.Unit, 2m, "", 4m, 10m, 2m, 6m,
            false, false, false, false, 2m, 5m, 1m, 3m, false, 2m, false, false) { ProcurementIdentityKnown = true };
        var spare = row with { Id = 3 };
        var doc = new CostSummaryData([(8, "Первый", false), (9, "Второй", false)],
            [row, row with { Id = 2, SystemId = 9, Name = b.Name }, spare], [], [], 18m)
            { Origin = new(12, "server", "fixture", "fixture", false) };
        SqlMaterialSupplierCreateCommand Build(bool strict) => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
            [(b, 8), (a, 7)], null, " " + name + " ", operation, session, exactFirstName: strict);
        var command = Build(true); var legacy = Build(false);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        var image = EstimateView.SummaryFirstSupplierPreview(doc, prepared, selected, true)!;
        var draft = SqlServerCostSummary.OverlaySummaryMoney(doc, [image], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData data, string query)
        {
            var labels = new Dictionary<long, string> { [8] = "Первый", [9] = "Второй" };
            return EstimateView.BuildSummaryProjection(new(data, new CostSummarySearchIndex(data.Rows, labels), labels,
                null, query, "sup", "kp", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var original = View(doc, ""); var after = View(draft, ""); var filter = View(draft, name);
        var order = SummaryRowSequence.PreviewOrder(original.Rows, after.Rows, out var same);
        if (order is null || same || !original.Rows.Where(r => r.IsPositionRow).All(owner => order.Any(r => ReferenceEquals(r, owner))) ||
            !after.Rows.Single(r => r.SupplierGroupKey == name).MemberIds.SequenceEqual(new long[] {1, 2}) ||
            !after.Rows.Single(r => r.SupplierGroupKey == "").MemberIds.SequenceEqual(new long[] {3}) ||
            View(doc, name).Shown != 0 || filter.Shown != 2 || (filter.MCost, filter.MSell, filter.WCost, filter.WSell) != (8m, 20m, 4m, 12m) ||
            !ReferenceEquals(draft.Rows[2], spare) || original.Amounts != after.Amounts ||
            image.Count != 2 || image.Values.Any(r => r.Supplier != name || r.ProcurementIdentityKnown || r.NativeProcurementId is not null))
            throw new Exception("Typed first batch lost the selected owners, exact filter, amounts or vacant ID semantics.");

        var foreign = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>(selected) { [2] = wb with { CatalogId = 7 } };
        if (EstimateView.SummaryFirstSupplierPreview(doc, prepared, one, true) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc, prepared, one) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc, prepared, foreign, true) is not null ||
            EstimateView.SummaryFirstSupplierPreview(doc, SqlWriteExecutor.Prepare(legacy.Intent, legacy), selected, true) is not null ||
            command.Intent.RequestFingerprint == legacy.Intent.RequestFingerprint)
            throw new Exception("Partial coverage, stale member or an unguarded spelling acquired the batch group.");

        var wide=Enumerable.Range(0,33).Select(i=>a with { PositionId=100+i,Name="Кран "+i }).ToArray();
        var many=wide.ToDictionary(r=>r.PositionId,r=>wa with { PositionName=r.Name });
        var wideDoc=doc with { Rows=wide.Select(r=>row with { Id=r.PositionId,Name=r.Name }).Append(spare).ToArray() };
        var wideCommand=SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,wide.Select(r=>(r,(long?)7)).ToArray(),
            null,name,Guid.NewGuid(),session,exactFirstName:true);
        var full=SqlWriteExecutor.Prepare(wideCommand.Intent,wideCommand);
        var images=EstimateView.SummaryFirstSupplierPreview(wideDoc,full,many,true)!;
        var moved=SqlServerCostSummary.OverlaySummaryMoney(wideDoc,[images],CostMissingPrice.None,out _,default)!;
        var found=View(moved,name);
        if(found.Shown!=33 || found.MCost!=33*row.MCost || found.MSell!=33*row.MSell || found.WCost!=33*row.WCost ||
            found.WSell!=33*row.WSell || !ReferenceEquals(moved.Rows[^1],spare) ||
            !found.Rows.Single(r=>r.SupplierGroupKey==name).MemberIds.Order().SequenceEqual(wide.Select(r=>r.PositionId)) ||
            images.Values.Any(r=>r.NativeProcurementId is not null || r.ProcurementIdentityKnown))
            throw new Exception("Wide first assignment lost member identity, exact filtered sums or unselected owner.");
        many[wide[^1].PositionId]=many[wide[^1].PositionId] with { NativeInvoiceFact=0 };
        if(EstimateView.SummaryFirstSupplierPreview(wideDoc,full,many,true) is not null)
            throw new Exception("Foreign last leaf admitted a partial 33-row supplier move.");

        var native = new SqlServerSuppliers.Identity(55, name);
        SqlMaterialSupplierCreateCommand.CreatedProof[] proofs = [new(41, new DateTime(123), "a", native), new(42, new DateTime(124), "b", native)];
        var payload = command.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = payload };
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        if (!undo.DecodeBatchProof(payload, new(command.Intent)).SequenceEqual(proofs) || undo.Intent.Changes.Any(c => c.Desired.Value is not null) ||
            !undo.Intent.Expectations.Any(e => e.Target.Field == "exact_supplier_spelling" && Equals(e.Expected.Value, true)) ||
            EstimateView.SummaryFirstSupplierPreview(doc, SqlWriteExecutor.Prepare(undo.Intent, undo), selected, true) is not null)
            throw new Exception("Batch Undo lost the exact recorded supplier, purchases or spelling guard.");
        foreach (var spelling in new[] { "ёлка 🔧", "Елка 🔧", name + " " })
        {
            var variant = proofs.Select(p => p with { Supplier = new(55, spelling) }).ToArray();
            if (!legacy.DecodeBatchProof(legacy.EncodeBatchProof(variant), new(legacy.Intent)).SequenceEqual(variant))
                throw new Exception("An ordinary batch lost its native collation semantics.");
            try { _ = command.DecodeBatchProof(command.EncodeBatchProof(variant), new(command.Intent)); }
            catch (SqlWriteDependencyException) { continue; }
            throw new Exception("A collation-equivalent spelling confirmed the strict batch.");
        }
    }
}
