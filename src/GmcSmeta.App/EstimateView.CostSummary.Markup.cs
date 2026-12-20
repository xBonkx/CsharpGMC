using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Preserve the frozen selector as a separate witness; only a native SQL
    // NULL belongs in the fill command. A formatted zero is not empty.
    private static IEnumerable<long> EmptySummaryWorkSellTargets(SqlFinancialGraphOriginal original,
        IEnumerable<long> ids) => ids.Where(id =>
        original.Graph.Cells[new(SqlWriteEntity.Position, id, "work_sell")].Value is null);

    private bool ScopedSummaryFillEmptyMarkupScope(IReadOnlyList<SummaryRow> selection, int positionCount,
        SqlFinancialGraphOriginal original) => _summaryMode == "kp" &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        selection.Count > 0 && selection.Count == positionCount &&
        _summaryFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) == true &&
        _scopedSummaryNumbers is { } numbers && selection.All(row => IsOrdinarySummaryWorkRow(row) &&
            !(_scopedSummarySuppliers?.GetValueOrDefault(row.PositionId) is { IsProcurementAbsent: false }) &&
            numbers.Numbers.TryGetValue((row.PositionId, "work_sell"), out var native) &&
            native.ContractId == original.Identity.ContractId && native.Identity.SystemId == row.SystemId &&
            original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, row.PositionId, "system_id"), out var system) &&
            system.MatchesNative(row.SystemId) &&
            SqlFinancialGraphCommand.SupportsSummaryWork(original, row.PositionId, "work_sell"));

    // Both entry points recalculate work_sell from work_cost. They do not
    // maintain a second percentage field or silently transfer totals to the estimate.
    private Task QueueSummaryMarkupAsync(List<long> ids, decimal percent, string input, string revision)
    {
        if (_estimate?.Locked != false)
        {
            SetStatus("Смета подписана и заблокирована.", true);
            return Task.CompletedTask;
        }
        var targets = ids.Distinct().ToArray();
        var selected = targets.ToHashSet();
        return QueueSummaryEditAsync(revision,
            data => SqlServerCostSummary.PreviewSmrMarkup(data, selected, percent), async (expected, baseline) =>
            {
                return await Task.Run(() => ScopedCostBatch(() => SqlServerCostSummary.ApplySmrMarkupWithRevision(
                    _sqlConnectionString, _contractId, targets, percent, expected, baseline), expected,
                    result => $"Наценка СМР: изменено {result.Changed}, пропущено {result.Skipped}."));
            }, _cellRecovery.Begin(targets, "work_sell", input, "Наценка СМР"));
    }
}
