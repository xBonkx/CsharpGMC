using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private CancellationTokenSource? _summarySearchProjection;
    private sealed record SummaryProjectionInput(CostSummaryData Data, CostSummarySearchIndex Index,
        Dictionary<long, string> Labels, HashSet<long>? SystemIds, string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers);
    private sealed record SummaryProjection(List<SummaryRow> Rows, decimal MCost, decimal MSell,
        decimal WCost, decimal WSell, bool Filtered, int Shown);

    private SummaryProjectionInput CaptureSummaryProjection(CostSummaryData data)
    {
        var chosen = SummaryMissingSelected();
        var mask = chosen.Aggregate(CostMissingPrice.None, (value, key) => value | SummaryFlag(key));
        return new(data, _summarySearchIndex ??= new CostSummarySearchIndex(data.Rows, _summaryLabels),
            _summaryLabels, SummarySystemSelection.Expand(_summarySelectedSystems, data.SystemParents),
            SummarySearch?.Text ?? "", _summaryMode, _summarySort, _summaryMissingOn, mask,
            _summaryMissingOn ? new HashSet<string>(chosen) : new HashSet<string>(),
            new HashSet<long>(_collapsedSummarySystems), new HashSet<string>(_collapsedSummarySuppliers, StringComparer.Ordinal));
    }

    private void CancelSummarySearchProjection()
    {
        var cancellation = _summarySearchProjection;
        _summarySearchProjection = null;
        cancellation?.Cancel();
    }

    // Only the captured financial snapshot and detached rows are used off Dispatcher.
    // Other rebuilds (including authoritative write readback) cancel this search.
    private async void RequestSummarySearchProjection()
    {
        _summarySearchDebounce?.Stop();
        CancelSummarySearchProjection();
        if (_detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
            _costSummaryData is not { } data || SummaryGrid is null || HasGridEdit(SummaryGrid)) return;
        var revision = _summaryRevision;
        var version = _summaryLoadVersion;
        using var cancellation = new CancellationTokenSource();
        _summarySearchProjection = cancellation;
        var token = cancellation.Token;
        try
        {
            var input = CaptureSummaryProjection(data);
            using var timing = StartupTrace.MeasureElapsed("embedded_summary_search_projection");
            var result = await Task.Run(() => BuildSummaryProjection(input, token), token);
            if (token.IsCancellationRequested || !ReferenceEquals(_summarySearchProjection, cancellation) ||
                _detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
                version != _summaryLoadVersion || revision != _summaryRevision ||
                !ReferenceEquals(data, _costSummaryData) || !_summarySearchDirty ||
                input.Search != (SummarySearch?.Text ?? "") || HasGridEdit(SummaryGrid)) return;
            PublishSummaryProjection(input, result, forceRebind: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_summarySearchProjection, cancellation) && !_detached)
                SetStatus("Сводная: ошибка поиска — " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_summarySearchProjection, cancellation)) _summarySearchProjection = null;
        }
    }

    private static SummaryProjection BuildSummaryProjection(SummaryProjectionInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var data = input.Data;
        var markKinds = input.MarkKinds;
        var rows = input.Index.Filter(input.Search, input.SystemIds, input.MissingOnly, input.MissingMask, token).ToList();
        bool filtered = rows.Count != data.Rows.Count;

        var built = new List<SummaryRow>();
        decimal totMCost = 0m, totMSell = 0m, totWCost = 0m, totWSell = 0m;
        int stripe = 0;

        if (input.Mode == "same")
        {
            // «Одинаковые вместе»: одна строка на (наименование + ед.), суммы количеств
            var merged = new List<SummaryRec>();
            var map = new Dictionary<(string, string), SummaryRec>();
            foreach (var r in rows)
            {
                token.ThrowIfCancellationRequested();
                var key = (r.Name.Trim().ToLowerInvariant(), r.Unit.Trim().ToLowerInvariant());
                if (!map.TryGetValue(key, out var m))
                {
                    m = new SummaryRec
                    {
                        SystemId = r.SystemId, Name = r.Name, Unit = r.Unit, Qty = 0m,
                        UCost = r.UCost, UPrice = r.UPrice, UWcost = r.UWcost, UWsell = r.UWsell,
                        Work = r.Work,
                    };
                    map[key] = m;
                    merged.Add(m);
                }
                MergeInto(m, r);
            }
            var list = SortRecs(merged, input.Sort);
            foreach (var item in list)
            {
                token.ThrowIfCancellationRequested();
                built.Add(SummaryRowFromRec(item, markKinds, stripe++ % 2 == 1));
                totMCost += item.MCost; totMSell += item.MSell;
                totWCost += item.WCost; totWSell += item.WSell;
            }
        }
        else
        {
            // группы: по системам или по поставщикам; свёрнутая группа тоже редактируется
            var records = rows.Select(r =>
            {
                token.ThrowIfCancellationRequested();
                return ToRec(r);
            });
            var groups = new List<(string Title, long SystemId, string? SupplierKey, List<SummaryRec> Items)>();
            if (input.Mode == "sup")
            {
                foreach (var g in records.GroupBy(r => r.Supplier).OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                         .ThenBy(g => g.Key.Length == 0 ? "" : g.Key.ToLowerInvariant(), StringComparer.Ordinal))
                    groups.Add((g.Key.Length == 0 ? "Поставщик не указан" : $"Поставщик: {g.Key}",
                        0, g.Key, g.ToList()));
            }
            else
            {
                var bySystem = records.ToLookup(r => r.SystemId);
                foreach (var (id, label, _) in data.Systems)
                {
                    var items = bySystem[id].ToList();
                    if (items.Count > 0)
                        groups.Add((input.Labels.GetValueOrDefault(id, label), id, null, items));
                }
            }
            foreach (var (title, sysId, supplierKey, items) in groups)
            {
                token.ThrowIfCancellationRequested();
                var sorted = SortRecs(items, input.Sort);
                var amounts = AccumulateSummaryGroup(sorted);
                var collapsed = supplierKey is not null ? input.CollapsedSuppliers.Contains(supplierKey) :
                    sysId != 0 && input.CollapsedSystems.Contains(sysId);
                built.Add(SummaryRowFromGroup(sysId, supplierKey, title, sorted, amounts, collapsed));
                // Сворачивание скрывает только детали, не исключает систему из итогов.
                totMCost += amounts.MaterialCost; totMSell += amounts.MaterialSell;
                totWCost += amounts.WorkCost; totWSell += amounts.WorkSell;
                if (collapsed)
                    continue;
                foreach (var r in sorted)
                {
                    token.ThrowIfCancellationRequested();
                    built.Add(SummaryRowFromRec(r, markKinds, stripe++ % 2 == 1, indented: true));
                }
            }
        }

        // extra: прочие затраты на монтаж / куплено вне КП / транспорт — только без фильтра
        if (!filtered)
        {
            var zeroMargin = SummaryMoneyDisplay.Margin(0m, 0m).Text;
            foreach (var (name, cost, sell, kind) in data.Extra)
            {
                token.ThrowIfCancellationRequested();
                var work = kind == "works";
                var material = kind == "mat";
                if (work) { totWCost += cost; totWSell += sell; }
                else if (material) { totMCost += cost; totMSell += sell; }

                var costText = SumText(cost);
                var sellText = SumText(sell);
                var margin = SummaryMoneyDisplay.Margin(cost, sell);
                built.Add(new SummaryRow
                {
                    Kind = "extra", Name = name, IsTransport = kind == "trans",
                    IsOdd = stripe++ % 2 == 1,
                    MCostText = material ? costText : "", MSellText = material ? sellText : "",
                    WCostText = work ? costText : "", WSellText = work ? sellText : "",
                    TotalCostText = costText, TotalSellText = sellText,
                    MatLegacyMargin = material ? sell - cost : 0m,
                    WorkLegacyMargin = work ? sell - cost : 0m,
                    MatMarginText = material ? margin.Text : zeroMargin,
                    WorkMarginText = work ? margin.Text : zeroMargin,
                    MatMarginNeg = material && margin.Negative,
                    WorkMarginNeg = work && margin.Negative,
                });
            }
        }

        // ИТОГО
        var matMargin = SummaryMoneyDisplay.Margin(totMCost, totMSell);
        var workMargin = SummaryMoneyDisplay.Margin(totWCost, totWSell);
        built.Add(new SummaryRow
        {
            Kind = "total",
            Name = "ИТОГО" + (filtered ? " (по фильтру)" : ""),
            MCostText = SumText(totMCost), MSellText = SumText(totMSell),
            WCostText = SumText(totWCost), WSellText = SumText(totWSell),
            TotalCostText = SumText(totMCost + totWCost + (filtered ? 0m : data.Amounts.OtherCost)),
            TotalSellText = SumText(totMSell + totWSell + (filtered ? 0m : data.Amounts.OtherSell)),
            MatLegacyMargin = totMSell - totMCost, WorkLegacyMargin = totWSell - totWCost,
            MatMarginText = matMargin.Text,
            WorkMarginText = workMargin.Text,
            MatMarginNeg = matMargin.Negative,
            WorkMarginNeg = workMargin.Negative,
        });

        token.ThrowIfCancellationRequested();
        return new(built, totMCost, totMSell, totWCost, totWSell, filtered, rows.Count);
    }
}
