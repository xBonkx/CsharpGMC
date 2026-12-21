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

    // Markup owns work_cost/work_sell in the financial snapshot, not the
    // supplier's purchase/invoice. The direct-row proof also fences name/unit,
    // stages and exact system ownership for every selected row.
    private bool ScopedSummaryFillEmptyMarkupScope(IReadOnlyList<SummaryRow> selection, int positionCount,
        SqlFinancialGraphOriginal original) => _summaryMode == "kp" &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        selection.Count > 0 && selection.Count == positionCount &&
        _summaryFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) == true &&
        selection.All(row => row is { Kind: "pos", HasKids: false, IsTransport: false,
                SupplierMixed: false, SupplierGroupKey: null } &&
            row.MemberIds is [var id] && id == row.PositionId &&
            SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(original,
                new(id, row.SystemId, row.Name, row.Unit), "work_sell", out _));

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
