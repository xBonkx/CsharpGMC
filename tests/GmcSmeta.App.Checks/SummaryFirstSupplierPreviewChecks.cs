using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryFirstSupplierPreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var absent = new SqlMaterialSupplierAbsence(2, 1, epoch, 8, 4, null, "А", "м", false, null, null)
            { OrdinaryRootForm = "kp" };
        var chosen = new SqlSupplierChoice(55, "Завод", epoch);
        var witness = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 4, "А", "м", "kp", null);
        var row = new CostSummaryRow(1, 8, "А", "м", 1.5m, "", 3m, 4.5m, 0m, 0m,
            false, false, true, true, 2m, 3m, null, null, false, 2m, false, false)
            { ProcurementIdentityKnown = true };
        var selected = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness> { [1] = witness };
        var data = new CostSummaryData([(8, "Раздел", false)], [row, row with { Id = 2, Supplier = chosen.Name }], [], [], 0m);
        SqlWritePreparedCommand Prepare(SqlSupplierChoice? choice, bool batch = false)
        {
            var cmd = batch
                ? SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce, [(absent, null), (absent with {PositionId = 2}, null)],
                    choice, chosen.Name, Guid.NewGuid(), Guid.NewGuid())
                : SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, null, choice, chosen.Name, Guid.NewGuid(), Guid.NewGuid());
            return SqlWriteExecutor.Prepare(cmd.Intent, cmd);
        }

        var command = Prepare(chosen);
        var images = EstimateView.SummaryFirstSupplierPreview(data, command, selected)!;
        var indexed = data with { Rows = SqlServerCostSummary.OwnFinancialRows(data.Rows, default) };
        if (EstimateView.SummaryFirstSupplierPreview(indexed, command, selected)?[1] != images[1])
            throw new Exception("Indexed first supplier differs from the confirmed source.");
        var duplicate = data with { Rows = SqlServerCostSummary.OwnFinancialRows([row, row], default) };
        if (EstimateView.SummaryFirstSupplierPreview(duplicate, command, selected) is not null)
            throw new Exception("Ambiguous indexed first supplier target.");
        try
        {
            EstimateView.SummaryFirstSupplierPreview(indexed, command, selected, token: new CancellationToken(true));
            throw new Exception("Cancelled first supplier projection produced a frame.");
        }
        catch (OperationCanceledException) { }
        var next = SqlServerCostSummary.OverlaySummaryMoney(data, [images], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData snapshot, string search = "", string mode = "sup")
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels,
                null, search, mode, "kp", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var original = View(data);
        var position = original.Rows.Single(r => r.IsPositionRow && r.PositionId == 1);
        var preview = View(next);
        var target = preview.Rows.Single(r => r.IsSystemHeader);
        var layout = SummaryRowSequence.PreviewOrder(original.Rows, preview.Rows, out var same);
        if (same || layout is null || !layout.Any(r => ReferenceEquals(r, position)) ||
            target.SupplierGroupKey != chosen.Name || !target.MemberIds.SequenceEqual(new long[] {1, 2}) ||
            View(data, chosen.Name).Shown != 1 || View(next, chosen.Name).Shown != 2 ||
            original.Amounts != preview.Amounts || data.Rows[0] != row || position.SupplierRaw != "" ||
            images[1].ProcurementIdentityKnown || images[1].NativeProcurementId is not null)
            throw new Exception("First assignment lost membership, money, identity or the confirmed supplier.");

        // The two native rows have the same material/unit. Assigning the first to
        // the second's supplier turns the mixed group into one exact label, without double counting.
        var mixed = View(data, mode: "same").Rows.Single(r => r.IsPositionRow);
        var equal = View(next, mode: "same");
        var uniform = equal.Rows.Single(r => r.IsPositionRow);
        var only = View(data, chosen.Name, "same").Rows.Single(r => r.IsPositionRow);
        if (!mixed.SupplierMixed || mixed.SupplierRaw != "" || uniform.SupplierMixed || uniform.SupplierRaw != chosen.Name ||
            only.SupplierMixed || only.SupplierRaw != chosen.Name || only.PositionId != 2 || uniform.PositionId != 0 ||
            !uniform.MemberIds.SequenceEqual(new long[] {1, 2}) || uniform.MCostText != GmcSmeta.Core.Money.Format(2 * row.MCost) ||
            uniform.MSellText != GmcSmeta.Core.Money.Format(2 * row.MSell) || uniform.QtyText != GmcSmeta.Core.NumberText.QtyText(2 * row.Qty))
            throw new Exception("Merged/filtered supplier preview lost its first member, exact name or amounts.");

        CostSummaryRow[] interleaved = [row with { Id = 4, Name = " Клапан ", Unit = " ШТ " },
            row with {Id = 2}, row with {Id = 7, Name = "КЛАПАН", Unit = "шт"}, row with {Id = 8, Name = "Клапан"}];
        var materialIds = MaterialsMerge.Groups(interleaved.Select(r => new CostMaterialsPosition(r.Id, r.SystemId, null,
            r.Name, r.Unit, r.Qty, 1m, r.Plan, r.FactPrice, r.Supplier, "", "", false))).Select(g => g.Select(r => r.Id));
        var summaryIds = View(data with {Rows = interleaved}, mode: "same").Rows.Where(r => r.IsPositionRow).Select(r => r.MemberIds);
        if (!materialIds.Select(ids => string.Join(",", ids)).SequenceEqual(summaryIds.Select(ids => string.Join(",", ids))))
            throw new Exception("Materials and Summary disagree on the ordering or membership of equal-name groups.");

        if (!EstimateView.SummarySupplierLeafMode("sup", true, position, witness) ||
            EstimateView.SummarySupplierLeafMode("sup", false, position, witness) ||
            EstimateView.SummarySupplierLeafMode("sup", true, target, witness) ||
            EstimateView.SummarySupplierLeafMode("sup", true, position, witness with { ProcurementId = 7 }))
            throw new Exception("Supplier grouping must admit only the explicitly selected vacant leaf.");
        foreach (var opaque in new[] { row with { Kids = true }, row with { FactPrice = 0m },
                     row with { ProcurementIdentityKnown = false }, row with { NativeProcurementId = 7 } })
            if (EstimateView.SummaryFirstSupplierPreview(data with { Rows = [opaque] }, command, selected) is not null)
                throw new Exception("An incomplete procurement image was guessed.");
        var two = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>(selected) { [2] = witness };
        var bothVacant = data with { Rows = [row, row with { Id = 2 }] };
        var batch = Prepare(chosen, true);
        if (EstimateView.SummaryFirstSupplierPreview(bothVacant, batch, two)?.Count != 2 ||
            EstimateView.SummaryFirstSupplierPreview(data, batch, two) is not null ||
            EstimateView.SummaryFirstSupplierPreview(bothVacant, batch, selected) is not null ||
            EstimateView.SummaryFirstSupplierPreview(data with { Rows = [row, row] }, command, selected) is not null ||
            EstimateView.SummaryFirstSupplierPreview(data, Prepare(null), selected) is not null)
            throw new Exception("Partial scope, duplicate row or free text supplied an unproven canonical name.");
    }
}
