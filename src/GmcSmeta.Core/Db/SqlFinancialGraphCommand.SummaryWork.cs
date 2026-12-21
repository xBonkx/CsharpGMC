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
        if (original.Identity is not
            { Kind: "kp", Locked: false, StageOf: null, AgreementId: null, BaseContractId: null, Schema32Fixture: true } ||
            original.Graph.OwnerId != original.Identity.ContractId) return false;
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
        if (selection.Count is < 2 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            selection.Select(target => target.Position).Distinct().Count() != selection.Count ||
            selection.Any(target => !TryGetSummarySaleClearEvidence(original, target, out _, out _)))
            throw new SqlWriteDependencyException("Недоступен исходный состав выбранных цен Сводной.");
        return CreateCells(original, "price", selection.ToDictionary(target => target.Position, _ => string.Empty),
            operation, session);
    }

    internal static bool SupportsSummaryWork(SqlFinancialGraphOriginal original, long position, string field)
    {
        if (field is not ("work_cost" or "work_sell") || original.Identity is not
            { Kind: "kp", StageOf: null, Locked: false, AgreementId: null, BaseContractId: null,
                Schema32Fixture: true } || original.Graph.OwnerId != original.Identity.ContractId) return false;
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
        string field, string input, Guid operation, Guid session)
    {
        if (!SupportsSummaryWork(original, position, field))
            throw new SqlWriteDependencyException("Недоступна исходная цена СМР.");
        var error = SqlServerCostSummary.ValidatePlanningInput(input, out var trimmed, out var value);
        if (error is not null) throw new ArgumentException(error);
        var target = new SqlWriteTarget(SqlWriteEntity.Position, position, field);
        var change = new SqlWriteChange(target, original.Graph.Cells[target],
            SqlWriteValue.From(value is null ? null : (object)(double)value.Value));
        var expected = new SqlLinkedFinancialGraph.Snapshot(original.Graph.OwnerId,
            original.Graph.Cells.ToDictionary(p => p.Key, p => p.Key == target ? change.Desired : p.Value));
        return new(original, expected, operation, session, (conn, tx, _) =>
        {
            if (!change.Expected.Equals(change.Desired))
                if (!SqlServerCostSummary.WriteSummaryWorkCore(conn, tx, checked((int)original.Identity.ContractId),
                    position, field, trimmed, value))
                    throw new SqlWriteDependencyException("Позиция не принадлежит этому договору.");
        }, witnesses: [change]);
    }
}
