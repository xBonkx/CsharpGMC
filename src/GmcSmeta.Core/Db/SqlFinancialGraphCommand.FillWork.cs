using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal static bool SupportsFillWork(SqlFinancialGraphOriginal original) =>
        original.Identity is { Locked: false, StageOf: null, Schema32Fixture: true,
            BaseContractId: null, CompanyId: null or > 0 } owner &&
        (owner is { Kind: "kp", AgreementId: null } ||
            original.EstimateCells && owner is { Kind: "main", AgreementId: > 0 });

    // Bounded whole-document "fill blanks" only. A single linked target rejects the
    // whole request; this route does not silently skip act rows or approximate their effects.
    internal static SqlFinancialGraphCommand? CreateFillWork(SqlFinancialGraphOriginal original,
        SqlCatalogFillWorkSource source, Guid operation, Guid session)
    {
        if (!SupportsFillWork(original) ||
            source.OwnerId != original.Identity.ContractId || source.OwnerId != original.Graph.OwnerId ||
            source.Rows.Count > SqlCatalogFillWorkSource.MaxRows)
            throw new SqlWriteDependencyException("Заполнение доступно только для неподписанного КП или основного приложения с подтверждённым договором.");

        var graph = original.Graph;
        var owner = source.OwnerId;
        if (!graph.Cells.TryGetValue(new(SqlWriteEntity.Object, original.Identity.ObjectId, "archived"), out var archived) ||
            !archived.MatchesNative(false) ||
            !graph.Cells.TryGetValue(new(SqlWriteEntity.Contract, owner, "stage_rest"), out var rest) ||
            !rest.MatchesNative(false))
            throw new SqlWriteDependencyException("Архив и остатки нельзя заполнять в этом режиме.");

        var choices = FillWorkRatePlan.Select(source.Rows, source.Latest, onlyEmpty: true, preserveExplicitZero: true)
            .Where(c => c.ChangesValue).Take(SqlCatalogFillWorkSource.MaxTargets + 1).ToArray();
        if (choices.Length == 0) return null;
        if (choices.Length > SqlCatalogFillWorkSource.MaxTargets)
            throw new SqlWriteDependencyException("Слишком много пустых цен для безопасного заполнения за один раз.");

        var targets = choices.Select(c => c.Target.Id).ToHashSet();
        if (targets.Count != choices.Length ||
            graph.Cells.Any(p => p.Key.Entity == SqlWriteEntity.ActLine && p.Key.Field == "position_id" &&
                p.Value.Value is long id && targets.Contains(id)))
            throw new SqlWriteDependencyException("В заполнении есть строки, связанные с КС. Ничего не изменено.");

        var direct = new List<SqlWriteChange>(choices.Length * 2);
        foreach (var choice in choices)
        {
            var id = choice.Target.Id;
            Own(original, id);
            var price = new SqlWriteTarget(SqlWriteEntity.Position, id, "work_price");
            var formula = new SqlWriteTarget(SqlWriteEntity.Position, id, "formulas");
            if (!graph.Cells.TryGetValue(price, out var from) || !from.Equals(SqlWriteValue.From(choice.Target.Work)) ||
                !graph.Cells.TryGetValue(formula, out var oldFormula) ||
                !graph.Cells.TryGetValue(new(SqlWriteEntity.Position, id, "stage_src"), out var stage) ||
                !stage.MatchesNative(null) || !double.IsFinite(choice.Donor.Work))
                throw new SqlWriteDependencyException("Исходные значения для заполнения изменились.");
            var nextFormula = FillWorkRatePlan.RemoveWorkFormula((string?)oldFormula.Value);
            direct.Add(new(price, from, SqlWriteValue.From(choice.Donor.Work)));
            direct.Add(new(formula, oldFormula, SqlWriteValue.From(nextFormula)));
        }

        var expected = SqlLinkedFinancialGraph.Project(graph, direct, false, false, []);
        var blanks = targets.Order().ToArray();
        var witness = source.Evidence(targets);
        void RequireSources(SqlConnection conn, SqlTransaction tx)
        {
            var current = SqlCatalogFillWorkSource.Read(conn, tx, owner, blanks);
            if (!string.Equals(witness, current.Evidence(targets), StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Источники цен работ изменились. Обновите смету.");
        }

        return new(original, expected, operation, session, (conn, tx, _) =>
        {
            var title = graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Contract, owner, "name"))?.Value as string ?? "";
            foreach (var choice in choices)
            {
                var formula = new SqlWriteTarget(SqlWriteEntity.Position, choice.Target.Id, "formulas");
                SqlServerCatalog.WriteFillWorkRow(conn, tx, owner, choice.Target, choice.Donor.Work,
                    (string)expected.Cells[formula].Value!, compareOriginalFormula: true,
                    originalFormula: (string?)graph.Cells[formula].Value);
                SqlServerCatalog.LogFillWork(conn, tx, owner, title, choice.Target, choice.Donor.Work);
            }
        }, externalGuard: RequireSources, extraDependencies:
        [
            new(new(SqlWriteEntity.Contract, owner, "fill_work_source"), SqlWriteValue.From(witness))
        ]);
    }
}
