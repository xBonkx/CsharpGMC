using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record SummarySaleTarget(long Position, long System, string Name, string Unit);

    internal static bool TryGetSummarySaleClearEvidence(SqlFinancialGraphOriginal original, SummarySaleTarget target,
        out SqlWriteValue price, out SqlWriteValue formula) =>
        TryGetSummaryMaterialClearEvidence(original, target, "price", out price, out formula);

    internal static bool TryGetSummaryMaterialClearEvidence(SqlFinancialGraphOriginal original, SummarySaleTarget target,
        string column, out SqlWriteValue price, out SqlWriteValue formula)
    {
        price = formula = SqlWriteValue.From(null);
        var ordinaryKp = original.Identity is
            { Kind: "kp", Locked: false, StageOf: null, AgreementId: null, BaseContractId: null, Schema32Fixture: true };
        var legalMain = column is ("price" or "purchase_price") && SupportsSummaryLegalMainPriceClear(original);
        var linkedPlan = column == "purchase_price" &&
            (SupportsSummaryNumberedMainPlanClear(original) || SupportsSummaryLegalAddendumPlanClear(original));
        if (original.Graph.OwnerId != original.Identity.ContractId || !(ordinaryKp || legalMain || linkedPlan)) return false;
        bool Exact(string field, object? value) =>
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, target.Position, field), out var native) &&
            native.MatchesNative(value);
        return Exact("parent_id", null) && Exact("stage_src", null) && Exact("out_of_kp", false) &&
            Exact("system_id", target.System) && Exact("name", target.Name) && Exact("unit", target.Unit) &&
            TryGetEditorEvidence(original, target.Position, column, out price, out formula);
    }

    internal static SqlFinancialGraphCommand CreateSummarySaleClear(SqlFinancialGraphOriginal original,
        IReadOnlyList<SummarySaleTarget> selection, Guid operation, Guid session)
    {
        var legalMain = SupportsSummaryLegalMainPriceClear(original);
        if (selection.Count < (legalMain ? 1 : 2) || selection.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            selection.Any(target => target.Position <= 0 || target.System <= 0 ||
                !TryGetSummarySaleClearEvidence(original, target, out _, out _)))
            throw new SqlWriteDependencyException("Недоступен исходный состав выбранных цен Сводной.");
        var ids = selection.Select(target => target.Position).ToHashSet();
        if (ids.Count != selection.Count || legalMain && original.Graph.Cells.Any(cell =>
            cell.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } &&
            cell.Value.Value is long parent && ids.Contains(parent)))
            throw new SqlWriteDependencyException("Очистка цены требует точного выбора обычных строк без комплектующих.");

        if (legalMain) original = original with { EstimateCells = true };
        return CreateCellsCore(original, "price", selection.ToDictionary(target => target.Position, _ => string.Empty),
            operation, session, nullActPriceIsZero: true, summaryMainSaleClear: legalMain);
    }

    internal static bool TryGetSummaryWorkClearEvidence(SqlFinancialGraphOriginal original, SummarySaleTarget target,
        string field, out SqlWriteValue value)
    {
        value = SqlWriteValue.From(null);
        return target.Position > 0 && target.System > 0 && SupportsSummaryWork(original, target.Position, field, legalMainClear: true) &&
            original.Graph.Cells[new(SqlWriteEntity.Position, target.Position, "system_id")].MatchesNative(target.System) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, target.Position, "name"), out var name) &&
            name.MatchesNative(target.Name) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, target.Position, "unit"), out var unit) &&
            unit.MatchesNative(target.Unit) &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, target.Position, field), out value!);
    }

    internal static SqlFinancialGraphCommand CreateSummaryWorkClear(SqlFinancialGraphOriginal original,
        IReadOnlyList<SummaryPlanClearTarget> selection, string field, Guid operation, Guid session)
    {
        var main = SupportsSummaryLegalMainPriceClear(original);
        if (field is not ("work_cost" or "work_sell") || selection.Count is < 1 or > WorkPriceBatchPolicy.MaxBatchRows ||
            selection.Select(target => target.Row.Position).Distinct().Count() != selection.Count ||
            selection.Where(target => target.ProcurementId.HasValue)
                .Select(target => target.ProcurementId).Distinct().Count() != selection.Count(target => target.ProcurementId.HasValue))
            throw new SqlWriteDependencyException("Недоступен исходный состав выбранных цен СМР.");

        var parents = original.Graph.Cells.Where(cell => cell.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } &&
            cell.Value.Value is long).Select(cell => (long)cell.Value.Value!).ToHashSet();
        var ordered = selection.OrderBy(target => target.Row.Position).ToArray();
        var witnesses = new List<SqlWriteChange>(ordered.Length);
        foreach (var target in ordered)
        {
            if (target.ProcurementId is <= 0 || parents.Contains(target.Row.Position) ||
                !TryGetSummaryWorkClearEvidence(original, target.Row, field, out var value))
                throw new SqlWriteDependencyException("Недоступна исходная цена СМР одной из выбранных позиций.");
            witnesses.Add(new(new(SqlWriteEntity.Position, target.Row.Position, field), value, SqlWriteValue.From(null)));
        }

        // Work prices are direct scalars, unlike the formulas and stage effects of material sale prices.
        var changed = witnesses.Where(change => !change.Expected.Equals(change.Desired)).Select(change => change.Target.Id).ToArray();
        if (changed.Length == 0) throw new SqlWriteDependencyException("Выбранные цены СМР уже пусты.");
        var expected = SqlLinkedFinancialGraph.Project(original.Graph, witnesses, false, false, []);
        var noFact = field == "work_cost" ? ordered : null;
        if (main) original = original with { EstimateCells = true };
        return new(original, expected, operation, session, (conn, tx, _) =>
            SqlServerCostSummary.ClearSummaryWorkCore(conn, tx, original.Identity.ContractId, changed, field),
            externalGuard: noFact is not null ? (conn, tx) => RequireSummaryPlanClearFacts(conn, tx, noFact) : null,
            extraDependencies: noFact is not null ? SummaryPlanClearDependencies(noFact, "summary_work_procurement_id") : null,
            witnesses: witnesses, summaryPlanClear: noFact, summaryWorkClear: true);
    }

    internal static bool SupportsSummaryWork(SqlFinancialGraphOriginal original, long position, string field) =>
        SupportsSummaryWork(original, position, field, legalMainClear: false);

    private static bool SupportsSummaryWork(SqlFinancialGraphOriginal original, long position, string field, bool legalMainClear)
    {
        var kp = original.Identity is { Kind: "kp", StageOf: null, Locked: false, AgreementId: null,
            BaseContractId: null, Schema32Fixture: true };
        if (field is not ("work_cost" or "work_sell") || original.Graph.OwnerId != original.Identity.ContractId ||
            !(kp || legalMainClear && SupportsSummaryLegalMainPriceClear(original))) return false;
        var cells = original.Graph.Cells;
        bool Match(string name, object? value) => cells.TryGetValue(new(SqlWriteEntity.Position, position, name), out var cell) &&
            cell.MatchesNative(value);
        return cells.ContainsKey(new(SqlWriteEntity.Position, position, field)) &&
            Match("parent_id", null) && Match("stage_src", null) && Match("out_of_kp", false) &&
            cells.TryGetValue(new(SqlWriteEntity.Position, position, "system_id"), out var system) && system.Value is long id &&
            cells.TryGetValue(new(SqlWriteEntity.System, id, "contract_id"), out var owner) &&
            owner.MatchesNative(original.Identity.ContractId);
    }

    internal static SqlFinancialGraphCommand CreateSummaryWork(SqlFinancialGraphOriginal original, long position,
        string field, string input, Guid operation, Guid session) =>
        CreateSummaryWorkCore(original,position,field,input,operation,session,null);

    private static (string Input,decimal? Value,SqlWriteValue Native) PrepareSummaryWorkInput(string input)
    {
        var error = SqlServerCostSummary.ValidatePlanningInput(input, out var trimmed, out var value);
        if (error is not null) throw new ArgumentException(error);
        return (trimmed,value,SqlWriteValue.From(value is null ? null : (object)(double)value.Value));
    }

    private static SqlFinancialGraphCommand CreateSummaryWorkCore(SqlFinancialGraphOriginal original,long position,
        string field,string input,Guid operation,Guid session,AddressedFinancialRoot? addressed)
    {
        if (!SupportsSummaryWork(original, position, field))
            throw new SqlWriteDependencyException("Недоступна исходная цена СМР.");
        var (trimmed,value,native)=PrepareSummaryWorkInput(input);
        var target = new SqlWriteTarget(SqlWriteEntity.Position, position, field);
        var change = new SqlWriteChange(target, original.Graph.Cells[target],native);
        if(addressed?.MarkupPercent is {} percent && (field!="work_sell" || addressed.Row.WorkCost is not {} cost ||
            !SqlPositionNumericPolicy.PrepareMarkup(change.Expected,cost,percent).Equals(native)))
            throw new SqlWriteDependencyException("Изменилась закупочная цена СМР.");
        // The addressed route has one exact scalar and the unchanged graph
        // backing; preserve the old full graph command for other owners.
        var expected = addressed is not null ? original.Graph.ProjectCell(change) : new SqlLinkedFinancialGraph.Snapshot(original.Graph.OwnerId,
            original.Graph.Cells.ToDictionary(p => p.Key, p => p.Key == target ? change.Desired : p.Value));
        return new(original, expected, operation, session, (conn, tx, _) =>
        {
            if(addressed?.MarkupPercent is {} markup)
            {
                // Series admission excludes act lines and dependent positions.
                var contract=checked((int)original.Identity.ContractId);
                SqlServerCostSummary.ApplySmrMarkupBatch(conn,tx,contract,[(position,value!.Value)]);
                SqlServerCostSummary.WriteSmrMarkupAudit(conn,tx,contract,1,markup);
                return;
            }
            if (!change.Expected.Equals(change.Desired))
                if (!SqlServerCostSummary.WriteSummaryWorkCore(conn, tx, checked((int)original.Identity.ContractId),
                    position, field, trimmed, value))
                    throw new SqlWriteDependencyException("Позиция не принадлежит этому договору.");
        }, witnesses: [change],addressedFinancialRoot:addressed);
    }
}
