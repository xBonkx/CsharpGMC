using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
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
            data => SqlServerCostSummary.PreviewSmrMarkup(data, selected, percent), async expected =>
            {
                var result = await Task.Run(() => SqlServerCostSummary.ApplySmrMarkupWithRevision(
                    _sqlConnectionString, _contractId, targets, percent, expected));
                return new CostTabReceipt(result.Revision,
                    $"Наценка СМР: изменено {result.Changed}, пропущено {result.Skipped}.");
            }, _cellRecovery.Begin(targets, "work_sell", input, "Наценка СМР"));
    }
}
