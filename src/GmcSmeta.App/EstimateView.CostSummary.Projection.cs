using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private CancellationTokenSource? _summarySearchProjection;
    internal sealed record SummaryProjectionInput(CostSummaryData Data, CostSummarySearchIndex Index,
        Dictionary<long, string> Labels, HashSet<long>? SystemIds, string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers, CostSummaryAmounts? CachedAmounts = null,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? CachedKpGroups = null,
        (CostSummaryData Data, CostSummaryAmounts Amounts)? PreviousAmounts = null);
    internal sealed record SummaryProjection(List<SummaryRow> Rows, decimal MCost, decimal MSell,
        decimal WCost, decimal WSell, bool Filtered, int Shown, CostSummaryAmounts Amounts,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? KpGroups = null);

    private sealed record SummaryProjectionOptions(string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> Systems, HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers);
    private sealed record PreparedSummaryProjection(SummaryProjectionOptions Options, SummaryProjectionInput Input,
        SummaryProjection Result, CostMissingPriceIndex Missing);

    private PreparedSummaryProjection? _summaryPreparedProjection;
    private (CostSummaryData Data, CostSummaryAmounts Amounts)? _summaryPublishedAmounts;
    private IReadOnlyDictionary<long, SummaryKpGroupProjection>? _summaryPublishedKpGroups;
    private long _summaryPublishedKpTemplateCount;

    private SummaryProjectionOptions CaptureSummaryProjectionOptions()
    {
        var chosen = SummaryMissingSelected();
        var mask = chosen.Aggregate(CostMissingPrice.None, (value, key) => value | SummaryFlag(key));
        return new(SummarySearch?.Text ?? "", _summaryMode, _summarySort, _summaryMissingOn, mask,
            _summaryMissingOn ? new HashSet<string>(chosen) : new HashSet<string>(),
            new HashSet<long>(_summarySelectedSystems), new HashSet<long>(_collapsedSummarySystems),
            new HashSet<string>(_collapsedSummarySuppliers, StringComparer.Ordinal));
    }

    private static SummaryProjectionInput MakeSummaryProjectionInput(CostSummaryData data,
        CostSummarySearchIndex index, Dictionary<long, string> labels, SummaryProjectionOptions options) =>
        new(data, index, labels, SummarySystemSelection.Expand(options.Systems, data.SystemParents),
            options.Search, options.Mode, options.Sort, options.MissingOnly, options.MissingMask,
            options.MarkKinds, options.CollapsedSystems, options.CollapsedSuppliers);

    // The queued preview changes data before the Dispatcher rebuild runs.
    // Always associate both indices with the exact snapshot they describe.
    private void EnsureSummaryIndices(CostSummaryData data)
    {
        var previous = _summaryIndexedData;
        var index = _summarySearchIndex;
        if (index is not null && ReferenceEquals(previous, data)) return;
        var sameLabels = previous is not null &&
            ReferenceEquals(previous.Systems, data.Systems) &&
            ReferenceEquals(previous.SystemParents, data.SystemParents);
        if (!sameLabels)
            _summaryLabels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        if (index is not null && previous is not null && sameLabels && ReferenceEquals(previous.Rows, data.Rows))
        {
            // Transport and other extra-only previews do not affect either index.
            _summaryIndexedData = data;
            return;
        }

        if (index is not null && previous is not null)
        {
            _summarySearchIndex = index.Refresh(data.Rows, _summaryLabels, out var sameMissingFlags);
            if (!sameMissingFlags) _summaryMissingIndex = new CostMissingPriceIndex(data.Rows);
        }
        else
        {
            _summarySearchIndex = new CostSummarySearchIndex(data.Rows, _summaryLabels);
            _summaryMissingIndex = new CostMissingPriceIndex(data.Rows);
        }
        _summaryIndexedData = data;
    }

    private SummaryProjectionInput CaptureSummaryProjection(CostSummaryData data)
    {
        EnsureSummaryIndices(data);
        return MakeSummaryProjectionInput(data, _summarySearchIndex!, _summaryLabels, CaptureSummaryProjectionOptions()) with
        {
            CachedAmounts = _summaryPublishedAmounts is { } cached && ReferenceEquals(cached.Data, data)
                ? cached.Amounts : null,
            CachedKpGroups = _summaryPublishedKpGroups,
            PreviousAmounts = _summaryPublishedAmounts,
        };
    }

    private static PreparedSummaryProjection PrepareSummaryProjection(CostSummaryData data,
        SummaryProjectionOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        var missing = new CostMissingPriceIndex(data.Rows, token);
        var index = new CostSummarySearchIndex(data.Rows, labels, token);
        var input = MakeSummaryProjectionInput(data, index, labels, options);
        return new(options, input, BuildSummaryProjection(input, token), missing);
    }

    private bool TryPublishPreparedSummary(CostSummaryData data, bool forceRebind)
    {
        var prepared = _summaryPreparedProjection;
        _summaryPreparedProjection = null;
        if (prepared is null || !ReferenceEquals(prepared.Input.Data, data)) return false;
        var options = CaptureSummaryProjectionOptions();
        var old = prepared.Options;
        // Indices are financial-snapshot specific even if the user changed view.
        _summarySearchIndex = prepared.Input.Index;
        _summaryLabels = prepared.Input.Labels;
        _summaryMissingIndex = prepared.Missing;
        _summaryIndexedData = data;
        if (options.Search != old.Search || options.Mode != old.Mode || options.Sort != old.Sort ||
            options.MissingOnly != old.MissingOnly || options.MissingMask != old.MissingMask ||
            !options.MarkKinds.SetEquals(old.MarkKinds) || !options.Systems.SetEquals(old.Systems) ||
            !options.CollapsedSystems.SetEquals(old.CollapsedSystems) ||
            !options.CollapsedSuppliers.SetEquals(old.CollapsedSuppliers)) return false;
        PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind);
        return true;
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

    internal static SummaryProjection BuildSummaryProjection(SummaryProjectionInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var data = input.Data;
        var markKinds = input.MarkKinds;
        // The index and data belong to the same captured snapshot. With no
        // active filters its original immutable ordered rows are the result.
        IReadOnlyList<CostSummaryRow> rows = input.SystemIds is null && !input.MissingOnly &&
            string.IsNullOrWhiteSpace(input.Search)
            ? data.Rows
            : input.Index.Filter(input.Search, input.SystemIds, input.MissingOnly, input.MissingMask, token).ToList();
        bool filtered = rows.Count != data.Rows.Count;

        var built = new List<SummaryRow>();
        decimal totMCost = 0m, totMSell = 0m, totWCost = 0m, totWSell = 0m;
        int stripe = 0;
        Dictionary<long, SummaryKpGroupProjection>? kpGroups = null;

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
        else if (input.Mode == "kp" && input.Sort == "kp" && data.Rows.Count <= 10000)
        {
            // Only the ordinary document order can reuse exact group templates.
            // Retain one bounded set per published view, never live WPF rows.
            kpGroups = new Dictionary<long, SummaryKpGroupProjection>();
            var bySystem = rows.ToLookup(r => r.SystemId);
            foreach (var (id, label, _) in data.Systems)
            {
                token.ThrowIfCancellationRequested();
                if (!bySystem.Contains(id)) continue;
                var members = bySystem[id];
                var title = input.Labels.GetValueOrDefault(id, label);
                var collapsed = id != 0 && input.CollapsedSystems.Contains(id);
                var group = input.CachedKpGroups?.GetValueOrDefault(id);
                if (group is null || !group.Matches(members, title, collapsed, markKinds, token))
                {
                    var records = members.Select(member =>
                    {
                        token.ThrowIfCancellationRequested();
                        return ToRec(member);
                    }).ToList();
                    var groupAmounts = AccumulateSummaryGroup(records);
                    var templates = new List<SummaryRow>
                    {
                        SummaryRowFromGroup(id, null, title, records, groupAmounts, collapsed)
                    };
                    if (!collapsed)
                        foreach (var record in records)
                        {
                            token.ThrowIfCancellationRequested();
                            templates.Add(SummaryRowFromRec(record, markKinds, odd: false, indented: true));
                        }
                    // Only a new cache entry needs its own ordered member array.
                    group = new SummaryKpGroupProjection(members.ToArray(), title, collapsed, markKinds, groupAmounts, templates);
                }
                kpGroups[id] = group;
                // Same system order and exact unrounded group amounts as the
                // original implementation: no subtraction/addition delta.
                totMCost += group.Amounts.MaterialCost; totMSell += group.Amounts.MaterialSell;
                totWCost += group.Amounts.WorkCost; totWSell += group.Amounts.WorkSell;
                group.AppendRows(built, ref stripe, token);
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
                var groupAmounts = AccumulateSummaryGroup(sorted);
                var collapsed = supplierKey is not null ? input.CollapsedSuppliers.Contains(supplierKey) :
                    sysId != 0 && input.CollapsedSystems.Contains(sysId);
                built.Add(SummaryRowFromGroup(sysId, supplierKey, title, sorted, groupAmounts, collapsed));
                // Сворачивание скрывает только детали, не исключает систему из итогов.
                totMCost += groupAmounts.MaterialCost; totMSell += groupAmounts.MaterialSell;
                totWCost += groupAmounts.WorkCost; totWSell += groupAmounts.WorkSell;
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

        // One financial breakdown belongs to this exact captured snapshot.
        // Reuse it for both the total row and the Dispatcher-side tiles.
        var amounts = input.CachedAmounts ??
            (input.PreviousAmounts is { } previous
                ? CostSummaryAmounts.TryReuseUnchanged(previous.Data, previous.Amounts, data, token)
                : null) ?? data.Amounts;
        // ИТОГО
        var matMargin = SummaryMoneyDisplay.Margin(totMCost, totMSell);
        var workMargin = SummaryMoneyDisplay.Margin(totWCost, totWSell);
        built.Add(new SummaryRow
        {
            Kind = "total",
            Name = "ИТОГО" + (filtered ? " (по фильтру)" : ""),
            MCostText = SumText(totMCost), MSellText = SumText(totMSell),
            WCostText = SumText(totWCost), WSellText = SumText(totWSell),
            TotalCostText = SumText(totMCost + totWCost + (filtered ? 0m : amounts.OtherCost)),
            TotalSellText = SumText(totMSell + totWSell + (filtered ? 0m : amounts.OtherSell)),
            MatLegacyMargin = totMSell - totMCost, WorkLegacyMargin = totWSell - totWCost,
            MatMarginText = matMargin.Text,
            WorkMarginText = workMargin.Text,
            MatMarginNeg = matMargin.Negative,
            WorkMarginNeg = workMargin.Negative,
        });

        token.ThrowIfCancellationRequested();
        return new(built, totMCost, totMSell, totWCost, totWSell, filtered, rows.Count, amounts, kpGroups);
    }
}
