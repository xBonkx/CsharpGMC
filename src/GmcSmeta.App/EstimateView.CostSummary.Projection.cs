using System.Threading;
using System.Threading.Tasks;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridSearchRequestSlot _summarySearchProjection = new();
    internal sealed record SummaryProjectionInput(CostSummaryData Data, CostSummarySearchIndex Index,
        Dictionary<long, string> Labels, HashSet<long>? SystemIds, string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers, CostSummaryAmounts.Snapshot? CachedAmounts = null,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? CachedKpGroups = null,
        CostSummaryAmounts.Snapshot? PreviousAmounts = null);
    internal sealed record SummaryProjection(List<SummaryRow> Rows, decimal MCost, decimal MSell,
        decimal WCost, decimal WSell, bool Filtered, int Shown, CostSummaryAmounts.Snapshot AmountSnapshot,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? KpGroups = null)
    {
        internal CostSummaryAmounts Amounts => AmountSnapshot.Amounts;
        // Physical native rows, separate from Shown (all filter matches, including folded sections).
        internal int? FoldedVisible { get; init; }
    }

    private sealed record SummaryProjectionOptions(string Search, string Mode, string Sort,
        bool MissingOnly, CostMissingPrice MissingMask, HashSet<string> MarkKinds,
        HashSet<long> Systems, HashSet<long> CollapsedSystems, HashSet<string> CollapsedSuppliers);
    private sealed record PreparedSummaryProjection(SummaryProjectionOptions Options, SummaryProjectionInput Input,
        SummaryProjection Result, CostMissingPriceIndex Missing);

    private PreparedSummaryProjection? _summaryPreparedProjection;
    private CostSummaryAmounts.Snapshot? _summaryPublishedAmounts;
    private IReadOnlyDictionary<long, SummaryKpGroupProjection>? _summaryPublishedKpGroups;
    private long _summaryPublishedKpTemplateCount;

    private SummaryProjectionOptions CaptureSummaryProjectionOptions()
    {
        var chosen = SummaryMissingSelected();
        // With the missing filter off, its menu changes only the caption.
        // Do not invalidate an otherwise identical detached projection.
        var mask = _summaryMissingOn
            ? chosen.Aggregate(CostMissingPrice.None, (value, key) => value | SummaryFlag(key))
            : CostMissingPrice.None;
        var query = SummarySearch?.Text ?? "";
        _summarySearchSystems.UpdateQuery(query);
        _summarySearchSuppliers.UpdateQuery(query);
        return new(query, _summaryMode, _summarySort, _summaryMissingOn, mask,
            _summaryMissingOn ? new HashSet<string>(chosen) : new HashSet<string>(),
            new HashSet<long>(_summarySelectedSystems), _summarySearchSystems.CaptureCollapsed(_collapsedSummarySystems),
            _summarySearchSuppliers.CaptureCollapsed(_collapsedSummarySuppliers));
    }

    private static SummaryProjectionInput MakeSummaryProjectionInput(CostSummaryData data,
        CostSummarySearchIndex index, Dictionary<long, string> labels, SummaryProjectionOptions options) =>
        new(data, index, labels, SummarySystemSelection.Expand(options.Systems, data.SystemParents),
            options.Search, options.Mode, options.Sort, options.MissingOnly, options.MissingMask,
            options.MarkKinds, options.CollapsedSystems, options.CollapsedSuppliers);

    // All fields in this bundle refer to one immutable accepted snapshot.
    internal sealed record SummaryIndices(CostSummaryData Data, CostSummarySearchIndex Search,
        Dictionary<long, string> Labels, CostMissingPriceIndex Missing);

    private SummaryIndices? CaptureSummaryIndices() =>
        _summaryIndexedData is { } previous && _summarySearchIndex is { } index
            ? new(previous, index, _summaryLabels, _summaryMissingIndex) : null;

    internal static SummaryIndices RefreshSummaryIndices(CostSummaryData data,
        SummaryIndices? previous, CancellationToken token,
        Action<Dictionary<long, string>>? labelsReady = null)
    {
        token.ThrowIfCancellationRequested();
        if (previous is not null && ReferenceEquals(previous.Data, data))
        {
            labelsReady?.Invoke(previous.Labels);
            return previous;
        }
        var sameLabels = previous is not null &&
            ReferenceEquals(previous.Data.Systems, data.Systems) &&
            ReferenceEquals(previous.Data.SystemParents, data.SystemParents);
        var labels = sameLabels ? previous!.Labels :
            SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        labelsReady?.Invoke(labels);
        token.ThrowIfCancellationRequested();
        if (previous is not null && sameLabels && ReferenceEquals(previous.Data.Rows, data.Rows))
            return previous with { Data = data }; // extra-only preview
        if (previous is not null)
        {
            var index = previous.Search.Refresh(data.Rows, labels, out var sameMissingFlags, token);
            return new(data, index, labels, sameMissingFlags ? previous.Missing : new CostMissingPriceIndex(data.Rows, token));
        }
        return new(data, new CostSummarySearchIndex(data.Rows, labels, token), labels,
            new CostMissingPriceIndex(data.Rows, token));
    }

    private void PublishSummaryIndices(SummaryIndices indices)
    {
        _summarySearchIndex = indices.Search;
        _summaryLabels = indices.Labels;
        _summaryMissingIndex = indices.Missing;
        _summaryIndexedData = indices.Data;
    }

    private void EnsureSummaryIndices(CostSummaryData data)
    {
        if (_summarySearchIndex is not null && ReferenceEquals(_summaryIndexedData, data)) return;
        PublishSummaryIndices(RefreshSummaryIndices(data, CaptureSummaryIndices(), CancellationToken.None));
    }

    private SummaryProjectionInput CaptureSummaryProjection(CostSummaryData data)
    {
        EnsureSummaryIndices(data);
        return MakeSummaryProjectionInput(data, _summarySearchIndex!, _summaryLabels, CaptureSummaryProjectionOptions()) with
        {
            CachedAmounts = _summaryPublishedAmounts is { } cached && ReferenceEquals(cached.Data, data)
                ? cached : null,
            CachedKpGroups = _summaryPublishedKpGroups,
            PreviousAmounts = _summaryPublishedAmounts,
        };
    }

    // These are detached financial indices/sums/templates, not live grid rows.
    // All worker routes capture the same immutable cache bundle on Dispatcher.
    private sealed record SummaryPreparationCache(SummaryIndices? Indices,
        CostSummaryAmounts.Snapshot? Amounts,
        IReadOnlyDictionary<long, SummaryKpGroupProjection>? Groups);

    private SummaryPreparationCache CaptureSummaryPreparationCache() =>
        new(CaptureSummaryIndices(), _summaryPublishedAmounts, _summaryPublishedKpGroups);

    private static PreparedSummaryProjection PrepareSummaryProjection(CostSummaryData data,
        SummaryProjectionOptions options, CancellationToken token, SummaryPreparationCache? cache = null,
        Action<SummaryFirstPaintRow[]>? firstRows = null, int firstPaintRows = 0)
    {
        // Only the passive cold-open route supplies a callback. Reuse its exact labels
        // before indexing/search flags or group money are computed for offscreen rows.
        var early = firstRows is not null && options is { Mode: "kp", Sort: "kp", MissingOnly: false } &&
            options.Systems.Count == 0 && options.CollapsedSystems.Count == 0 &&
            string.IsNullOrWhiteSpace(options.Search) && cache?.Groups is null;
        var indices = RefreshSummaryIndices(data, cache?.Indices, token, early ? labels =>
        {
            if (OwnedSummaryFirstRows(data, labels, firstPaintRows, token) is not { } prefix) return;
            firstRows!(prefix);
            firstRows = null; // exact prefix posted: full formatter must not post a second one
        } : null);
        var previousAmounts = cache?.Amounts;
        var input = MakeSummaryProjectionInput(data, indices.Search, indices.Labels, options) with
        {
            CachedAmounts = previousAmounts is { } cached && ReferenceEquals(cached.Data, data) ? cached : null,
            CachedKpGroups = cache?.Groups,
            PreviousAmounts = previousAmounts,
        };
        return new(options, input, BuildSummaryProjection(input, token, firstRows, firstPaintRows), indices.Missing);
    }

    private static bool SameSummaryProjectionOptions(SummaryProjectionOptions options, SummaryProjectionOptions old) =>
        !(options.Search != old.Search || options.Mode != old.Mode || options.Sort != old.Sort ||
            options.MissingOnly != old.MissingOnly || options.MissingMask != old.MissingMask ||
            !options.MarkKinds.SetEquals(old.MarkKinds) || !options.Systems.SetEquals(old.Systems) ||
            !options.CollapsedSystems.SetEquals(old.CollapsedSystems) ||
            !options.CollapsedSuppliers.SetEquals(old.CollapsedSuppliers));

    private bool TryPublishPreparedSummary(CostSummaryData data, bool forceRebind, Func<bool, bool>? continuePublication)
    {
        var prepared = _summaryPreparedProjection;
        _summaryPreparedProjection = null;
        if (prepared is null || !ReferenceEquals(prepared.Input.Data, data)) return false;
        var options = CaptureSummaryProjectionOptions();
        var old = prepared.Options;
        // Indices are financial-snapshot specific even if the user changed view.
        PublishSummaryIndices(new(data, prepared.Input.Index, prepared.Input.Labels, prepared.Missing));
        if (!SameSummaryProjectionOptions(options, old)) return false;
        PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind, continuePublication);
        return true;
    }

    private void CancelSummarySearchProjection()
    {
        if (!_summarySearchProjection.IsPending) return;
        _summarySearchProjection.Cancel();
        if (!_detached) UpdateUndoButtons();
    }

    // Only the captured financial snapshot and detached rows are used off Dispatcher.
    // Other rebuilds (including authoritative write readback) cancel this search.
    private void RequestSummarySearchProjection() => RequestSummarySearchProjection(explicitView: false);

    private async void RequestSummarySearchProjection(bool explicitView)
    {
        _summarySearchDebounce?.Stop();
        CancelSummarySearchProjection();
        var grid = SummaryGrid;
        if (_detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
            _costSummaryData is not { } data || grid is null ||
            HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null) return;
        // A direct deferred-row flush can replace the visible projection without
        // changing the financial snapshot or cancelling this request.
        var itemsSource = grid.ItemsSource;
        var viewGeneration = _summaryViewRestoreGeneration;
        var revision = _summaryRevision;
        var serverRevision = _serverRevision;
        var version = _summaryLoadVersion;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        using var request = _summarySearchProjection.Begin();
        var token = request.Token;
        try
        {
            UpdateUndoButtons();
            if (explicitView) SetStatus("Сводная: подготовка вида…", false);
            // Capture immutable data/caches and detached view options on UI.
            var options = CaptureSummaryProjectionOptions();
            var cache = CaptureSummaryPreparationCache();
            using var timing = StartupTrace.MeasureElapsed("embedded_summary_search_projection");
            var prepared = await Task.Run(() => PrepareSummaryProjection(data, options, token, cache), token);
            if (!CostReadCurrent(request, version, _summaryLoadVersion, contract, connection) ||
                _detached || _visibleEstimateMode != "summary" || _summaryLoading || _summaryBusy ||
                revision != _summaryRevision ||
                !ReferenceEquals(data, _costSummaryData) || !_summarySearchDirty ||
                !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options) ||
                !ReferenceEquals(grid, SummaryGrid) || !ReferenceEquals(itemsSource, grid.ItemsSource) ||
                viewGeneration != _summaryViewRestoreGeneration ||
                HasGridEdit(grid) || GridEditInteraction.EditingCellContent(grid) is not null ||
                (explicitView && (serverRevision != _serverRevision || _summaryCellWorkerActive ||
                    _summaryProjection.IsPending ||
                    !CanPrepareCostViewInBackground("summary", _summaryLoading, _summaryBusy, editing: false)))) return;
            PublishSummaryIndices(new(data, prepared.Input.Index, prepared.Input.Labels, prepared.Missing));
            PublishSummaryProjection(prepared.Input, prepared.Result, forceRebind: true);
            if (explicitView && request.IsCurrent) SetStatus("Сводная: вид обновлён.", false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _summaryLoadVersion, contract, connection) &&
                !_detached && _visibleEstimateMode == "summary" && revision == _summaryRevision &&
                ReferenceEquals(data, _costSummaryData))
                SetStatus((explicitView ? "Сводная: ошибка подготовки вида — " : "Сводная: ошибка поиска — ") + ex.Message, true);
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose();
                if (!_detached) UpdateUndoButtons();
            }
        }
    }

    // No IDs, write witnesses, financial totals or mutable SummaryRow models
    // cross to the presentation-only loading surface.
    internal sealed record SummaryFirstPaintRow(string Name, string Quantity, string Unit, bool IsSystem);

    // The overlay shows no money, row IDs or write evidence. A system header needs its
    // exact member count, not the financial projections of every member of that system.
    internal static SummaryFirstPaintRow[]? OwnedSummaryFirstRows(CostSummaryData data,
        IReadOnlyDictionary<long, string> labels, int budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (budget <= 0 || data.Rows.Count <= budget ||
            data.Rows is not SqlServerCostSummary.OpeningRows rows || !rows.IsOwner(data)) return null;
        var prefix = new SummaryFirstPaintRow[budget];
        var n = 0;
        foreach (var (id, label, _) in data.Systems)
        {
            token.ThrowIfCancellationRequested();
            var (start, count) = rows.For(id);
            if (count == 0) continue;
            prefix[n++] = new(labels.GetValueOrDefault(id, label), SummaryGroupCountText(count), "", true);
            for (var i = 0; i < count && n < budget; i++)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[start + i];
                prefix[n++] = new(row.Name, NumberText.QtyText(row.Qty), row.Unit, false);
            }
            if (n == budget) return prefix;
        }
        return null;
    }

    internal static SummaryProjection BuildSummaryProjection(SummaryProjectionInput input, CancellationToken token,
        Action<SummaryFirstPaintRow[]>? firstRows = null, int firstPaintRows = 0)
    {
        token.ThrowIfCancellationRequested();
        var data = input.Data;
        var markKinds = input.MarkKinds;
        // The index and data belong to the same captured snapshot. With no
        // active filters its original immutable ordered rows are the result.
        IReadOnlyList<CostSummaryRow> rows = input.SystemIds is null && !input.MissingOnly &&
            string.IsNullOrWhiteSpace(input.Search)
            ? data.Rows
            : input.Index.Filter(input.Search, input.SystemIds, input.MissingOnly, input.MissingMask, token, owner: data).ToList();
        bool filtered = rows.Count != data.Rows.Count;

        var built = new List<SummaryRow>();
        decimal totMCost = 0m, totMSell = 0m, totWCost = 0m, totWSell = 0m;
        int stripe = 0;
        Dictionary<long, SummaryKpGroupProjection>? kpGroups = null;
        List<SummaryFirstPaintRow>? prefix = firstRows is not null &&
            firstPaintRows > 0 && data.Rows.Count > firstPaintRows && input.Mode == "kp" && input.Sort == "kp" &&
            input.SystemIds is null && !input.MissingOnly && input.CollapsedSystems.Count == 0 &&
            string.IsNullOrWhiteSpace(input.Search) && input.CachedKpGroups is null
                ? new(firstPaintRows) : null;
        void CollectFirstRow(SummaryRow row)
        {
            if (prefix is null) return;
            prefix.Add(new(row.Name, row.QtyText, row.Unit, row.IsSystemHeader));
            if (prefix.Count != firstPaintRows) return;
            token.ThrowIfCancellationRequested();
            var ready = prefix.ToArray();
            prefix = null; // publish once, leave full projection untouched
            firstRows!(ready);
        }

        if (input.Mode == "same")
        {
            // «Одинаковые вместе»: одна строка на (наименование + ед.), суммы количеств
            var merged = new List<SummaryRec>();
            var map = new Dictionary<(string, string), SummaryRec>();
            foreach (var r in rows)
            {
                token.ThrowIfCancellationRequested();
                var key = GmcSmeta.Core.Domain.MaterialsMerge.IdentityKey(r.Name, r.Unit);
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
                    var memberArray = members.ToArray();
                    var records = memberArray.Select(member =>
                    {
                        token.ThrowIfCancellationRequested();
                        return ToRec(member);
                    }).ToList();
                    var groupAmounts = AccumulateSummaryGroup(records);
                    var templates = new List<SummaryRow>
                    {
                        SummaryRowFromGroup(id, null, title, records, groupAmounts, collapsed)
                    };
                    CollectFirstRow(templates[0]);
                    if (!collapsed)
                    {
                        var reusePositions = group?.CanReusePositionTemplates(markKinds) == true;
                        for (var i = 0; i < records.Count; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            var template = reusePositions ? group!.ReusePositionTemplate(i, memberArray[i]) : null;
                            template ??= SummaryRowFromRec(records[i], markKinds, odd: false, indented: true);
                            templates.Add(template);
                            if (prefix is not null) CollectFirstRow(template);
                        }
                    }
                    // Templates remain detached; AppendRows copies each live row and its member IDs.
                    group = new SummaryKpGroupProjection(memberArray, title, collapsed, markKinds, groupAmounts, templates);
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
                var header = SummaryRowFromGroup(sysId, supplierKey, title, sorted, groupAmounts, collapsed);
                built.Add(header);
                CollectFirstRow(header);
                // Сворачивание скрывает только детали, не исключает систему из итогов.
                totMCost += groupAmounts.MaterialCost; totMSell += groupAmounts.MaterialSell;
                totWCost += groupAmounts.WorkCost; totWSell += groupAmounts.WorkSell;
                if (collapsed)
                    continue;
                foreach (var r in sorted)
                {
                    token.ThrowIfCancellationRequested();
                    var row = SummaryRowFromRec(r, markKinds, stripe++ % 2 == 1, indented: true);
                    built.Add(row);
                    if (prefix is not null) CollectFirstRow(row);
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
        var amountSnapshot = input.CachedAmounts ??
            (input.PreviousAmounts is { } previous
                ? CostSummaryAmounts.TryUpdateSnapshot(previous, data, token)
                : null) ?? CostSummaryAmounts.PrepareSnapshot(data, token);
        var amounts = amountSnapshot.Amounts;
        // Grouping and sorting are presentation only. The unfiltered total row
        // and tiles must use the same ordered financial breakdown as Totals,
        // not an independently accumulated set of visible groups.
        if (!filtered)
        {
            totMCost = amounts.MaterialCost;
            totMSell = amounts.MaterialSell;
            totWCost = amounts.WorkCost;
            totWSell = amounts.WorkSell;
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
            TotalCostText = SumText(totMCost + totWCost + (filtered ? 0m : amounts.OtherCost)),
            TotalSellText = SumText(totMSell + totWSell + (filtered ? 0m : amounts.OtherSell)),
            MatLegacyMargin = totMSell - totMCost, WorkLegacyMargin = totWSell - totWCost,
            MatMarginText = matMargin.Text,
            WorkMarginText = workMargin.Text,
            MatMarginNeg = matMargin.Negative,
            WorkMarginNeg = workMargin.Negative,
        });

        token.ThrowIfCancellationRequested();
        return new(built, totMCost, totMSell, totWCost, totWSell, filtered, rows.Count, amountSnapshot, kpGroups)
        { FoldedVisible = input.Mode == "kp" && filtered && input.CollapsedSystems.Count != 0 ? stripe : null };
    }
}
