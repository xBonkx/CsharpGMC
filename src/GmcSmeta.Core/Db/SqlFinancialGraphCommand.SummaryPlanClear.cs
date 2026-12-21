using System.Data;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record SummaryPlanClearTarget(SummarySaleTarget Row, long? ProcurementId);
    internal bool IsSummaryPlanClear => !IsSummaryWorkClear && summaryPlanClear is not null;
    internal bool IsSummaryAddendumPlanClear => IsSummaryPlanClear && original.Identity.Kind == "dop";
    internal bool RequiresSummaryClearFactProof => summaryPlanClear is not null;

    private static bool HasSummaryMainPriceIdentity(SqlFinancialGraphOriginal original) =>
        original.Identity is { Kind: "main", Locked: false, StageOf: null, BaseContractId: null,
            AgreementId: > 0, AgreementVersion.Length: 16,
            Number.Length: > 0, Schema32Fixture: true } owner && original.Graph.OwnerId == owner.ContractId;

    internal static bool SupportsSummaryLegalMainPriceClear(SqlFinancialGraphOriginal original) =>
        original.Identity.AnnexNumber.Length == 0 && HasSummaryMainPriceIdentity(original);

    // Only the existing exact estimate-cell reader admits a numbered legal MAIN.
    // Do not extend its other Summary price routes.
    internal static bool SupportsSummaryNumberedMainPlanClear(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Identity.AnnexNumber.Length is > 0 and <= 200 &&
        HasSummaryMainPriceIdentity(original);

    internal static bool SupportsSummaryLegalAddendumPlanClear(SqlFinancialGraphOriginal original) =>
        original.EstimateCells && original.Identity is { Kind: "dop", Locked: false, StageOf: null,
            BaseContractId: > 0, BaseNumber.Length: > 0, AgreementId: > 0, AgreementVersion.Length: 16,
            Number.Length: > 0, Schema32Fixture: true } owner && original.Graph.OwnerId == owner.ContractId &&
        owner.BaseContractId != owner.ContractId;

    private static bool ValidSummaryPlanTargets(SqlFinancialGraphOriginal original, IReadOnlyList<SummaryPlanClearTarget> rows) =>
        rows.Count is >= 1 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
        rows.Select(target => target.Row.Position).Distinct().Count() == rows.Count &&
        rows.Where(target => target.ProcurementId.HasValue)
            .Select(target => target.ProcurementId).Distinct().Count() == rows.Count(target => target.ProcurementId.HasValue) &&
        rows.All(target => target.Row.Position > 0 && target.Row.System > 0 && target.ProcurementId is not <= 0 &&
            TryGetSummaryMaterialClearEvidence(original, target.Row, "purchase_price", out _, out _));

    private static bool SummaryPlanHasChildren(SqlFinancialGraphOriginal original, IReadOnlySet<long> ids) =>
        original.Graph.Cells.Any(cell => cell.Key is { Entity: SqlWriteEntity.Position, Field: "parent_id" } &&
            cell.Value.Value is long parent && ids.Contains(parent));

    internal static bool MatchesLinkedSummaryPlanSystem(SqlFinancialGraphOriginal original, long system,
        IReadOnlyList<SummaryPlanClearTarget> members)
    {
        if (system <= 0 ||
            !(SupportsSummaryNumberedMainPlanClear(original) || SupportsSummaryLegalAddendumPlanClear(original)) ||
            !original.Graph.Cells.TryGetValue(new(SqlWriteEntity.System, system, "contract_id"), out var owner) ||
            !owner.MatchesNative(original.Identity.ContractId) || !ValidSummaryPlanTargets(original, members))
            return false;
        // The entire native system is a guard even if the filter shows only a few rows.
        var ids = members.Select(member => member.Row.Position).ToHashSet();
        return !SummaryPlanHasChildren(original, ids) && ids.SetEquals(original.Graph.Cells.Where(cell =>
            cell.Key is { Entity: SqlWriteEntity.Position, Field: "system_id" } && cell.Value.MatchesNative(system))
            .Select(cell => cell.Key.Id));
    }

    internal static SqlFinancialGraphCommand CreateSummaryPlanClear(SqlFinancialGraphOriginal original,
        IReadOnlyList<SummaryPlanClearTarget> selection, Guid operation, Guid session, long? linkedSystem = null,
        IReadOnlyList<SummaryPlanClearTarget>? linkedMembers = null)
    {
        if (!ValidSummaryPlanTargets(original, selection))
            throw new SqlWriteDependencyException("Недоступен исходный состав выбранных закупочных цен Сводной.");
        var targets = selection.OrderBy(target => target.Row.Position).ToArray();
        var factProof = targets;
        if (linkedSystem is long system)
        {
            factProof = linkedMembers?.OrderBy(member => member.Row.Position).ToArray() ?? targets;
            if (!MatchesLinkedSummaryPlanSystem(original, system, factProof) ||
                original.Identity.Kind == "dop" && targets.Length != factProof.Length ||
                !targets.ToHashSet().IsSubsetOf(factProof))
                throw new SqlWriteDependencyException("Не подтверждён полный состав системы приложения или ДС.");
        }
        else
        {
            if (linkedMembers is not null || original.IsNumberedMain && targets.Length != 1)
                throw new SqlWriteDependencyException("Изменился полный состав системы номерного приложения.");
            if (original.Identity.Kind == "dop" && targets.Length != 1)
                throw new SqlWriteDependencyException("Для очистки закупочной цены в ДС выберите одну обычную позицию или полную систему.");
            if (SummaryPlanHasChildren(original, targets.Select(target => target.Row.Position).ToHashSet()))
                throw new SqlWriteDependencyException("Очистка закупочной цены требует обычных строк без комплектующих.");
        }

        // MAIN must prove the same relational identity as the estimate readback.
        // ApplyAndRecord rechecks it before writing and after the journal insert.
        if (SupportsSummaryLegalMainPriceClear(original))
            original = original with { EstimateCells = true };
        return CreateCellsCore(original, "purchase_price",
            targets.ToDictionary(target => target.Row.Position, _ => string.Empty),
            operation, session, nullActPriceIsZero: true, summaryPlan: factProof);
    }

    private static IEnumerable<SqlWriteExpectation> SummaryPlanClearDependencies(IEnumerable<SummaryPlanClearTarget> targets,
        string idExpectation = "material_plan_procurement_id", long? unnumberedBase = null)
    {
        if (unnumberedBase is long baseId)
            yield return new(new(SqlWriteEntity.Contract, baseId, "annex_number"), SqlWriteValue.From(""));
        foreach (var target in targets)
        {
            yield return new(new(SqlWriteEntity.Position, target.Row.Position, idExpectation),
                SqlWriteValue.From(target.ProcurementId));
            if (target.ProcurementId is long procurement)
                yield return new(new(SqlWriteEntity.Procurement, procurement, "cost_price"), SqlWriteValue.From(null));
        }
    }

    // One typed batch probes each indexed key, including absent procurement.
    // TOP(2) makes an ambiguous existing row fail the same exact sequence check.
    internal static string SummaryPlanClearFactsSql(bool snapshot) => """
        SELECT selected.n.value('@id','bigint'), pr.id, pr.cost_price
        FROM @positions.nodes('/p/i') AS selected(n)
        OUTER APPLY (SELECT TOP(2) native.id,native.cost_price FROM dbo.procurement AS native {{lock}}
            WHERE native.position_id=selected.n.value('@id','bigint')) AS pr
        ORDER BY selected.n.value('@id','bigint');
        """.Replace("{{lock}}", snapshot ? "" : "WITH (HOLDLOCK,FORCESEEK)", StringComparison.Ordinal);

    private static bool ReadSummaryPlanClearFacts(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<SummaryPlanClearTarget> targets, CancellationToken token, bool snapshot)
    {
        using var command = new SqlCommand(SummaryPlanClearFactsSql(snapshot), conn, tx);
        command.Parameters.Add("@positions", SqlDbType.Xml).Value = new XElement("p",
            targets.Select(target => new XElement("i", new XAttribute("id", target.Row.Position))))
            .ToString(SaveOptions.DisableFormatting);
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        return IsExactSummaryPlanClearFacts(reader, targets);
    }

    internal static bool IsExactSummaryPlanClearFacts(IDataReader reader, IReadOnlyList<SummaryPlanClearTarget> targets)
    {
        foreach (var target in targets)
        {
            if (!reader.Read() || reader.GetInt64(0) != target.Row.Position || !reader.IsDBNull(2) ||
                (reader.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(reader, 1)) != target.ProcurementId)
                return false;
        }
        return !reader.Read() && !reader.NextResult();
    }

    private static void RequireSummaryPlanClearFacts(SqlConnection conn, SqlTransaction tx, SummaryPlanClearTarget[] targets)
    {
        if (!ReadSummaryPlanClearFacts(conn, tx, targets, default, snapshot: false))
            throw new SqlWriteDependencyException("Появился факт по счёту или изменилась строка закупки. Цены не сохранены.");
    }

    internal bool MatchesSummaryPlanClearReadback(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (summaryPlanClear is null) return true;
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (IsSummaryAddendumPlanClear)
            try
            {
                if (SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn, tx, original.Identity.ContractId, token,
                    ordinaryAddendumBase: true) != original.Identity) return false;
            }
            catch (SqlWriteDependencyException) { return false; }
        return ReadSummaryPlanClearFacts(conn, tx, summaryPlanClear, token, snapshot: true);
    }

    internal bool MatchesSummaryPlanClearProjection(CostSummaryData data)
    {
        if (summaryPlanClear is null) return false;
        var rows = data.Rows.ToLookup(row => row.Id);
        return summaryPlanClear.All(target => rows[target.Row.Position].Take(2).ToArray() is
            [{ ProcurementIdentityKnown: true, Fact: false } row] && row.NativeProcurementId == target.ProcurementId);
    }
}
