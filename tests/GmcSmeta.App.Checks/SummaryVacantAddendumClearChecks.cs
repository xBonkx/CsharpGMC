using System.Data;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class SummaryVacantAddendumClearChecks
{
    internal static void Run()
    {
        const int contract = 10, system = 11;
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        void Put(SqlWriteEntity entity, long id, string field, object? value) => cells[new(entity, id, field)] = SqlWriteValue.From(value);
        void Row(long id, int section)
        {
            Put(SqlWriteEntity.System, section, "contract_id", (long)contract);
            Put(SqlWriteEntity.Position, id, "system_id", (long)section);
            Put(SqlWriteEntity.Position, id, "name", $"Кран {id}");
            Put(SqlWriteEntity.Position, id, "unit", "шт");
            Put(SqlWriteEntity.Position, id, "price", 99d);
            Put(SqlWriteEntity.Position, id, "purchase_price", 5d);
            Put(SqlWriteEntity.Position, id, "formulas", """{"purchase_price":"=5","price":"=99"}""");
            Put(SqlWriteEntity.Position, id, "parent_id", null);
            Put(SqlWriteEntity.Position, id, "stage_src", null);
            Put(SqlWriteEntity.Position, id, "out_of_kp", false);
        }
        Row(1, system); Row(2, system); Row(3, 12);
        Put(SqlWriteEntity.Act, 14, "signed", true); Put(SqlWriteEntity.ActLine, 15, "position_id", 1L);
        Put(SqlWriteEntity.ActLine, 15, "price", 249d);
        var identity = new SqlSectionIdentity(contract, 19, Guid.NewGuid(), "", "dop",
            8L, 24L, 20L, "", "00000000000000AA", "ДС-1", "Д-20", false, true);
        var basis = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"), identity, new(contract, cells)) { EstimateCells = true };
        var first = new CostSummaryRow(1, system, "Кран 1", "шт", 2m, "", 10m, 198m, 4m, 6m,
            false, false, false, false, 5m, 99m, 2m, 3m, false, 5m, false, false) { ProcurementIdentityKnown = true };
        var second = first with { Id = 2, Name = "Кран 2" }; var other = first with { Id = 3, SystemId = 12, Name = "Кран 3" };
        var data = new CostSummaryData([(system, "Система", false), (12, "Другая", false)], [first, second, other], [], [], 18m);
        static SqlFinancialGraphCommand.SummaryPlanClearTarget Target(CostSummaryRow r) =>
            new(new(r.Id, r.SystemId, r.Name, r.Unit), r.NativeProcurementId);
        var targets = new[] { Target(second), Target(first) };
        var full = EstimateView.LinkedSummaryPlanMembers(basis, system, data.Rows, targets, true);
        var filtered = EstimateView.LinkedSummaryPlanMembers(basis, system, data.Rows, [targets[0]], false);
        if (full is null || !full.SequenceEqual(targets.Reverse()) || filtered is null || !full.SequenceEqual(filtered) ||
            EstimateView.LinkedSummaryPlanMembers(basis, system, data.Rows, [targets[0]], true) is not null ||
            EstimateView.LinkedSummaryPlanMembers(basis, system, [second, other], [targets[0]], false) is not null ||
            EstimateView.LinkedSummaryPlanMembers(basis, system, data.Rows, [Target(other)], false) is not null ||
            EstimateView.LinkedSummaryPlanMembers(basis, system, data.Rows, [targets[0], targets[0]], false) is not null ||
            EstimateView.LinkedSummaryPlanMembers(basis with { Identity = identity with { Locked = true } }, system, data.Rows, targets, false) is not null)
            throw new Exception("A filtered addendum selection needs a complete native system and unique visible targets.");
        foreach (var opaque in new[] { first with { Kids = true }, first with { ProcurementIdentityKnown = false },
            first with { Fact = true, FactPrice = 0m }, first with { FactPrice = 0m } })
            if (EstimateView.LinkedSummaryPlanMembers(basis, system, [opaque, second, other], [targets[0]], false) is not null)
                throw new Exception("An opaque hidden row enabled a filtered addendum clear.");
        if (EstimateView.LinkedSummaryPlanMembers(basis, system, [first with { NativeProcurementId = 5 }, second, other], targets, true) is not null)
            throw new Exception("A stale selected procurement witness enabled an addendum clear.");

        var session = Guid.NewGuid();
        var cmd = SqlFinancialGraphCommand.CreateSummaryPlanClear(basis, targets, Guid.NewGuid(), session, system, full);
        var prepared = SqlWriteExecutor.Prepare(cmd.Intent, cmd);
        var costs = SqlServerCostSummary.PreparedMoneyRows(data, [1L, 2L], prepared.Intent.Changes);
        var preview = SqlServerCostSummary.OverlaySummaryMoney(data, [costs], CostMissingPrice.None, out _, default)!;
        if (!cmd.IsSummaryAddendumPlanClear || !cmd.RequiresSummaryClearFactProof || costs.Count != 2 ||
            costs.Values.Any(r => r.Plan is not null || !r.NoCost || r.MCost != 0m || r.MSell != 198m || r.WSell != 6m) ||
            !ReferenceEquals(preview.Rows[2], other) || cmd.Intent.Changes.Count != 4 ||
            cmd.Intent.Changes.Any(c => c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is not (1 or 2) ||
                c.Target.Field is not ("purchase_price" or "formulas")) ||
            cmd.Intent.Expectations.Count(e => e.Target.Field == "material_plan_procurement_id" && e.Expected.Value is null) != 2 ||
            !cmd.MatchesReadback(basis with { Graph = cmd.ExpectedGraph }) || !cmd.MatchesSummaryPlanClearProjection(preview))
            throw new Exception("The existing clear writer lost the empty-key guards, result, formulas or exact readback.");
        foreach (var id in new long[] {1, 2})
            if (cmd.ExpectedGraph.Cells[new(SqlWriteEntity.Position, id, "formulas")].Value as string != """{"price":"=99"}""")
                throw new Exception("Clearing the purchase plan changed the unrelated sale formula.");
        if (cells.Any(p => p.Key is not { Entity: SqlWriteEntity.Position, Id: 1 or 2, Field: "purchase_price" or "formulas" } &&
            !p.Value.Equals(cmd.ExpectedGraph.Cells[p.Key]))) throw new Exception("The clear touched other positions or signed acts.");

        bool NativeRows(long? arrived)
        {
            using var table = new DataTable(); table.Columns.Add("position", typeof(long));
            table.Columns.Add("procurement", typeof(long)); table.Columns.Add("cost_price", typeof(double));
            table.Rows.Add(1L, (object?)arrived ?? DBNull.Value, DBNull.Value); table.Rows.Add(2L, DBNull.Value, DBNull.Value);
            using var reader = table.CreateDataReader();
            return SqlFinancialGraphCommand.IsExactSummaryPlanClearFacts(reader, full);
        }
        var receipt = new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = cmd.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        if (!NativeRows(null) || NativeRows(70L) || !undo.RequiresSummaryClearFactProof ||
            !undo.IsSummaryAddendumPlanClear || !SqlLinkedFinancialGraph.Same(basis.Graph, undo.ExpectedGraph))
            throw new Exception("New procurement failed to revoke the clear or own Undo lost the exact graph.");

        // Ctrl-select two ordinary positions while a third row of the same (unfiltered)
        // system stays visible. Its procurement is a guard, not a target or an Undo write.
        Row(4, system);
        var untouched = first with { Id = 4, Name = "Кран 4", NativeProcurementId = 70 };
        var expanded = data with { Rows = [first, second, other, untouched] };
        foreach (var owner in new[] { identity, identity with { Kind = "main", AnnexNumber = "3", BaseContractId = null, BaseNumber = null } })
        {
            var graph = basis with { Identity = owner, Graph = new(contract, cells) };
            var members = EstimateView.LinkedSummaryPlanMembers(graph, system, expanded.Rows, targets, unfilteredHeading: false);
            if (members is not { Length: 3 } ||
                EstimateView.LinkedSummaryPlanMembers(graph, system, expanded.Rows, [Target(first), Target(other)], false) is not null ||
                EstimateView.LinkedSummaryPlanMembers(graph, system, [first, second, untouched with { FactPrice = 0m }], targets, false) is not null)
                throw new Exception("The selection used incomplete, mixed-system or invoice evidence.");
            var batch = SqlFinancialGraphCommand.CreateSummaryPlanClear(graph, targets, Guid.NewGuid(), session, system, members);
            var intent = SqlWriteExecutor.Prepare(batch.Intent, batch).Intent;
            var expected = new SqlWriteExpectation(new(SqlWriteEntity.Procurement, 70, "cost_price"), SqlWriteValue.From(null));
            var changed = intent.Changes.Where(c => c.Target.Field == "purchase_price").Select(c => c.Target.Id).Order();
            var own = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            var inverse = batch.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, own), Guid.NewGuid());
            if (!changed.SequenceEqual(new long[] {1, 2}) || !intent.Expectations.Contains(expected) ||
                !inverse.Intent.Expectations.Contains(expected) || !SqlLinkedFinancialGraph.Same(graph.Graph, inverse.ExpectedGraph) ||
                intent.Changes.Concat(inverse.Intent.Changes).Any(c => c.Target.Entity != SqlWriteEntity.Position || c.Target.Id is not (1 or 2)))
                throw new Exception("Explicit multi-selection wrote or restored an unselected position.");
        }
    }
}
