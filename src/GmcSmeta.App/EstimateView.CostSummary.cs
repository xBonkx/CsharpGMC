using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Вкладка «Сводная» КП — перенос python\smeta\ui\cost_summary_view.py: одна таблица для
/// директора — каждая строка КП с материалами (закуп за ед. · розн. за ед. · закуп ·
/// розница · маржа), работами (…) и итого; системы (или поставщики, «одинаковые вместе»)
/// сворачиваются с суммами; фильтр «Без цен ▾» с четырьмя видами пропусков; плитки.
/// Редактируются все ячейки, кроме сумм и итогов: цены за ед., наименование, ед., кол-во —
/// и в свёрнутых группах, и в «одинаковые вместе» (вписанное идёт во все строки группы).
/// Записи: SqlServerCostSummary.SaveSummaryCell / ApplySmrMarkup / TransferSmrToSystems,
/// SqlServerCostTotals.SaveTotalsField (сумма клиенту у транспорта).
/// </summary>
public partial class EstimateView
{
    // ------------------------------------------------------------------ model
    /// <summary>Строка «Сводной»: позиция, свёрнутая группа (система/поставщик),
    /// «одинаковые вместе», extra-строка или ИТОГО (cost_summary_view._row_item / _money_item).</summary>
    public sealed record SummaryRow : ObservablePresentationRow
    {
        public string Kind { get; set; } = "pos";   // system | pos | extra | total
        public long SystemId { get; set; }
        public long PositionId { get; set; }
        public long[] MemberIds { get; set; } = Array.Empty<long>();
        public bool IsWork { get; set; }
        public bool IsFact { get; set; }
        public bool HasKids { get; set; }
        public bool IsTransport { get; set; }
        public bool IsMerged => Kind == "pos" && MemberIds.Length > 1;
        public bool IsSystemHeader => Kind == "system";
        public bool IsTotalRow => Kind == "total";
        public bool IsPositionRow => Kind == "pos";
        public bool IsIndented { get; set; }
        public string? SupplierGroupKey { get; set; }
        public bool CanCollapseSystem => IsSystemHeader && (SystemId != 0 || SupplierGroupKey is not null);
        public bool IsExtraRow => Kind == "extra";
        /// <summary>▾ / ▸ у шапки системы (сворачивание, как в QTreeWidget эталона).</summary>
        public string CollapseMark { get; set; } = "▾";
        public string MCostTip => IsTransport ? "Двойной щелчок — изменить транспорт вручную" : "";
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        public string SupplierRaw { get; set; } = "";
        public bool SupplierMixed { get; set; }
        public string SupplierText => SupplierMixed ? "Разные" : SupplierRaw;
        public string QtyText { get; set; } = "";
        public string QtyRaw { get; set; } = "";
        public string CostUnitText { get; set; } = "";
        public string CostUnitRaw { get; set; } = "";
        public string CostUnitTip { get; set; } = "";
        public string PriceUnitText { get; set; } = "";
        public string PriceUnitRaw { get; set; } = "";
        public string PriceUnitTip { get; set; } = "";
        public string WorkCostText { get; set; } = "";
        public string WorkCostRaw { get; set; } = "";
        public string WorkCostTip { get; set; } = "";
        public string WorkSellText { get; set; } = "";
        public string WorkSellRaw { get; set; } = "";
        public string WorkSellTip { get; set; } = "";
        public string MCostText { get; set; } = "";
        public string MSellText { get; set; } = "";
        public string WCostText { get; set; } = "";
        public string WSellText { get; set; } = "";
        public string TotalCostText { get; set; } = "";
        public string TotalSellText { get; set; } = "";
        public string MatMarginText { get; set; } = "";
        public string WorkMarginText { get; set; } = "";
        public string MarkupText { get; set; } = "";
        // Legacy columns display the raw differences, as Python VAL_COLS.
        public decimal MatLegacyMargin { get; set; }
        public decimal WorkLegacyMargin { get; set; }
        public string MatLegacyMarginText => SumText(MatLegacyMargin);
        public string WorkLegacyMarginText => SumText(WorkLegacyMargin);
        public string TotalLegacyMarginText => SumText(MatLegacyMargin + WorkLegacyMargin);
        public bool MatLegacyMarginNeg => MatLegacyMargin < -0.005m;
        public bool WorkLegacyMarginNeg => WorkLegacyMargin < -0.005m;
        public bool TotalLegacyMarginNeg => MatLegacyMargin + WorkLegacyMargin < -0.005m;
        public bool MatMarginNeg { get; set; }
        public bool WorkMarginNeg { get; set; }
        // красные «—» на пропусках (CostMark — всегда; остальные — при включённом фильтре)
        public bool CostMark { get; set; }
        public bool PriceMark { get; set; }
        public bool WorkCostMark { get; set; }
        public bool WorkSellMark { get; set; }
        // флаги пропусков для фильтра
        public bool NoCost { get; set; }
        public bool NoPrice { get; set; }
        public bool NowCost { get; set; }
        public bool NowSell { get; set; }
        public bool IsOdd { get; set; }
        // DataGrid keys must stay stable while amounts change in place.
        public override int GetHashCode() => HashCode.Combine(Kind, SystemId, PositionId);

        internal void ApplyPresentation(SummaryRow next)
        {
            var before = PresentationProperties.Select(p => p.GetValue(this)).ToArray();
            foreach (var property in PresentationProperties)
            {
                if (property.SetMethod is null) continue;
                var value = property.GetValue(next);
                if (value is long[] ids && property.GetValue(this) is long[] current && current.SequenceEqual(ids)) continue;
                if (!Equals(property.GetValue(this), value)) property.SetValue(this, value);
            }
            for (var i = 0; i < PresentationProperties.Length; i++)
                if (!Equals(before[i], PresentationProperties[i].GetValue(this))) Notify(PresentationProperties[i].Name);
        }
        private static readonly System.Reflection.PropertyInfo[] PresentationProperties = typeof(SummaryRow)
            .GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public);
    }

    /// <summary>Рек «Сводной» в памяти: верхняя строка КП или слитая «одинаковые вместе».</summary>
    private sealed class SummaryRec
    {
        public List<long> Ids = new();
        public long SystemId;
        public string Name = "";
        public string Unit = "";
        public decimal Qty;
        public decimal MCost, MSell, WCost, WSell;
        public decimal? UCost; public bool UCostDiff;
        public decimal? UPrice; public bool UPriceDiff;
        public decimal? UWcost; public bool UWcostDiff;
        public decimal? UWsell; public bool UWsellDiff;
        public bool NoCost, NoPrice, NowCost, NowSell, Fact, Kids, Work;
        public string Supplier = "";
        public bool SupplierMixed;

        public decimal Sell => MSell + WSell;
        public decimal Cost => MCost + WCost;
        // «По марже, % — меньше сверху»: доля маржи в рознице (cost_summary_view._pct)
        public decimal? Pct => Sell != 0m && Cost != 0m ? (Sell - Cost) / Sell * 100m : null;
    }

    // ------------------------------------------------------------------ state
    private CostSummaryData? _costSummaryData;
    private IReadOnlyList<CostSummaryRow> SummaryRecs => _costSummaryData?.Rows ?? Array.Empty<CostSummaryRow>();
    private CostMissingPriceIndex _summaryMissingIndex = new(Array.Empty<CostSummaryRow>());
    private CostSummarySearchIndex? _summarySearchIndex;
    private Dictionary<long, string> _summaryLabels = new();
    private string _summaryMode = "kp";
    private string _summarySort = "kp";
    private bool _summaryMissingOn;
    private readonly HashSet<long> _collapsedSummarySystems = new();
    private readonly HashSet<string> _collapsedSummarySuppliers = new(StringComparer.Ordinal);
    private readonly HashSet<long> _summarySelectedSystems = new();
    private List<(long Id, string Label)> _summarySystemOptions = new();
    private DispatcherTimer? _summarySearchDebounce;
    private bool _summarySearchDirty;
    private bool _summaryBusy;
    private bool _summaryLoading;
    private int _summaryLoadVersion;
    private CancellationTokenSource? _summaryLoadCancellation;
    private string _summaryRevision = "";
    private bool SummarySnapshotReady => !_detached && !_summaryLoading && !_summaryBusy && !_summarySearchDirty &&
        !_serverConflict && !_refreshing && (Volatile.Read(ref _pendingWrites) == 0 ||
            _summaryCellWorkerActive && Volatile.Read(ref _pendingWrites) == 1) &&
        !string.IsNullOrWhiteSpace(_summaryRevision) && _summaryRevision == _serverRevision;
    private List<MenuItem> _summaryMissingItems = new();

    private static readonly (string Key, string Text)[] SummaryMissingKinds =
    {
        ("noprice", "Материалы: нет цены клиенту"),
        ("nocost", "Материалы: нет закупа"),
        ("nowsell", "Работы: нет розницы"),
        ("nowcost", "Работы: нет закупа"),
    };

    // все четыре вида пропусков отмечены по умолчанию (cost_summary_view MISSING)
    private readonly HashSet<string> _summaryMissingChecked =
        new(SummaryMissingKinds.Select(k => k.Key));

    private HashSet<string> SummaryMissingSelected() => _summaryMissingChecked;

    // ------------------------------------------------------------------ load
    private void CancelSummaryRead()
    {
        // Only read requests are cancelled here. The write queue and its
        // mandatory estimate readback have a separate lifetime.
        _summarySearchDebounce?.Stop();
        _summaryLoadVersion++;
        ++_summaryViewRestoreGeneration;
        var cancellation = _summaryLoadCancellation;
        _summaryLoadCancellation = null;
        _summaryLoading = false;
        cancellation?.Cancel();
    }

    private void InvalidateCostSummary()
    {
        _summaryExcelCancellation?.Cancel();
        CancelSummaryRead();
        _summaryRevision = "";
        _costSummaryData = null;
        SummaryUpdateTransferButton();
        _summaryMissingIndex = new(Array.Empty<CostSummaryRow>());
        _summarySearchIndex = null;
        if (SummaryGrid is { } grid)
        {
            // Reload after a write clears the source before the asynchronous read.
            // Capture once, before that clear, not from an already empty grid.
            if (grid.ItemsSource is not null) _summaryPendingView ??= CaptureSummaryView(grid);
            // Keep the last presentation while an authoritative read is pending.
            // Revision guards disable editing; the next result patches these rows.
            if (_detached || _estimate is null) grid.ItemsSource = null;
        }
    }

    private async Task LoadCostSummaryAsync(bool force = false)
    {
        if (_estimate is null || _detached) return;
        // Only a visible tab may create its visual tree. Cache checks and
        // invalidation use SummaryView/SummaryGrid without constructing it.
        if (SummaryView is null)
        {
            if (_visibleEstimateMode != "summary" || SummaryPanel is null) return;
            EnsureSummaryView(SummaryPanel, this);
        }
        if (_summaryLoading) return;
        if (!force && (HasGridEdit(SummaryGrid) || _summaryBusy)) return;
        var expected = _serverRevision;
        var ownRevision = _costSummaryData is not null && _summaryCellBaseline is not null &&
            _summaryCellBaselineRevision == _summaryRevision ? _summaryRevision : "";
        var cachedSummary = !force && TotalsSnapshotReady ? _totalsSourceSummary : null;
        var cachedRevision = cachedSummary is null ? "" : _totalsRevision;
        _summaryLoading = true;
        _summaryRevision = "";
        SummaryUpdateTransferButton();
        var version = ++_summaryLoadVersion;
        using var cancellation = new CancellationTokenSource();
        _summaryLoadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var snapshot = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(_sqlConnectionString, token).ConfigureAwait(false);
                var before = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(before)) throw new InvalidOperationException("SQL Server не подтвердил ревизию.");
                if (before != expected || CostTabRevisionPolicy.CanReuse(expected, ownRevision, before, force))
                    return (Data: (CostSummaryData?)null, Revision: before, Missing: (CostMissingPriceIndex?)null,
                        Labels: (Dictionary<long, string>?)null, Search: (CostSummarySearchIndex?)null, Baseline: (CellWriteBaseline?)null);
                var data = CostFinancialSnapshot.CanReuse(cachedSummary, cachedRevision, before)
                    ? cachedSummary! : SqlServerCostSummary.Summary(conn, _contractId, token);
                var baseline = SqlServerDatabase.ReadCellWriteBaseline(conn, null, _contractId, token);
                if (baseline is null || string.IsNullOrWhiteSpace(before) ||
                    before != await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false))
                    throw new InvalidOperationException("Данные изменились во время чтения сводной. Повтори обновление.");
                token.ThrowIfCancellationRequested();
                using var prepare = StartupTrace.Measure("embedded_summary_prepare");
                var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
                var missing = new CostMissingPriceIndex(data.Rows, token);
                token.ThrowIfCancellationRequested();
                var search = new CostSummarySearchIndex(data.Rows, labels);
                token.ThrowIfCancellationRequested();
                return (Data: (CostSummaryData?)data, Revision: before, Missing: (CostMissingPriceIndex?)missing,
                    Labels: (Dictionary<long, string>?)labels, Search: (CostSummarySearchIndex?)search, Baseline: baseline);
            }, token);
            if (token.IsCancellationRequested || version != _summaryLoadVersion || _detached ||
                !ConfirmCostTabRevision(expected, snapshot.Revision)) return;
            if (snapshot.Data is null)
            {
                _summaryRevision = snapshot.Revision;
                if (_summarySearchDirty) SummaryRebuild();
                StartupTrace.Mark("embedded_summary_revision_hit");
                return;
            }
            using var bind = StartupTrace.Measure("embedded_summary_bind");
            _summaryCellBaseline = snapshot.Baseline;
            _summaryCellBaselineRevision = snapshot.Revision;
            _costSummaryData = snapshot.Data;
            _summaryMissingIndex = snapshot.Missing!;
            _summaryLabels = snapshot.Labels!;
            _summarySearchIndex = snapshot.Search!;
            if (SummaryExcelButton is not null) SummaryExcelButton.IsEnabled = _summaryExcelCancellation is null;
            SummaryFillSystemFilter();
            SummaryRebuild();
            _summaryRevision = snapshot.Revision;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // SqlClient can report cancellation as SqlException as well as OCE.
        }
        catch (Exception ex)
        {
            if (version == _summaryLoadVersion)
                SetStatus("Сводная: ошибка загрузки — " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_summaryLoadCancellation, cancellation))
            {
                _summaryLoadCancellation = null;
                _summaryLoading = false;
                SummaryUpdateTransferButton();
            }
        }
    }

    private void SummaryFillSystemFilter()
    {
        if (_costSummaryData is not { } data) return;
        var systemsWithRows = SummaryRecs.Select(r => r.SystemId).ToHashSet();
        _summarySystemOptions = data.Systems
            .Where(s => s.Label != "Без системы" || systemsWithRows.Contains(s.Id))
            .Select(s => (s.Id, _summaryLabels.GetValueOrDefault(s.Id, s.Label))).ToList();
        _summarySelectedSystems.IntersectWith(_summarySystemOptions.Select(s => s.Id));
        SummarySyncSystemFilter();
    }

    private void SummarySyncSystemFilter()
    {
        if (SummarySystemFilter is null || SummarySystemFilterText is null) return;
        var names = _summarySystemOptions.Where(s => _summarySelectedSystems.Contains(s.Id))
            .Select(s => s.Label).ToArray();
        SummarySystemFilterText.Text = names.Length switch
        {
            0 => "Все системы", <= 2 => string.Join(", ", names), _ => $"Систем: {names.Length}"
        };
        SummarySystemFilter.Tag = names.Length > 0 ? "True" : "False";
        SummarySystemFilter.ToolTip = names.Length == 0
            ? "Показать одну или несколько систем вместе с подразделами"
            : string.Join("\n", names);
    }

    internal void SummarySystemFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _costSummaryData is not { } data || _detached) return;
        var options = _summarySystemOptions;
        var popup = new SummarySystemPickerPopup(button, options, data.SystemParents,
            _summarySelectedSystems, selected =>
            {
                // A refreshed or detached editor must not accept stale popup input.
                if (_detached || !ReferenceEquals(options, _summarySystemOptions) || _costSummaryData is null)
                    return false;
                if (_summarySelectedSystems.SetEquals(selected)) return true;
                _summarySelectedSystems.Clear();
                _summarySelectedSystems.UnionWith(selected);
                SummarySyncSystemFilter();
                SummaryRebuild(forceRebind: !HasGridEdit(SummaryGrid));
                return true;
            });
        popup.Open();
    }

    // ------------------------------------------------------------------ build
    private void SummaryRebuild(bool forceRebind = false)
    {
        _summarySearchDebounce?.Stop();
        var data = _costSummaryData;
        if (data is null || SummaryGrid is null) return;
        _summaryDeferredRows = null;
        _summarySearchDirty = false;
        using var timing = StartupTrace.Measure("embedded_summary_filter_group_format");
        var recs = SummaryRecs;
        var chosen = SummaryMissingSelected();
        var missingMask = chosen.Aggregate(CostMissingPrice.None, (mask, key) => mask | SummaryFlag(key));
        // пометки «—» на пропусках: nocost — всегда, остальные — при включённом фильтре
        var markKinds = _summaryMissingOn ? chosen : new HashSet<string>();

        SummaryUpdateMissingCounts(missingMask);

        // фильтр (show_data): системы, «без цен», поиск
        var systemIds = SummarySystemSelection.Expand(_summarySelectedSystems, data.SystemParents);
        var rows = (_summarySearchIndex ??= new CostSummarySearchIndex(recs, _summaryLabels))
            .Filter(SummarySearch?.Text, systemIds, _summaryMissingOn, missingMask)
            .ToList();
        bool filtered = rows.Count != recs.Count;

        var built = new List<SummaryRow>();
        decimal totMCost = 0m, totMSell = 0m, totWCost = 0m, totWSell = 0m;
        int stripe = 0;

        if (_summaryMode == "same")
        {
            // «Одинаковые вместе»: одна строка на (наименование + ед.), суммы количеств
            var merged = new List<SummaryRec>();
            var map = new Dictionary<(string, string), SummaryRec>();
            foreach (var r in rows)
            {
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
            var list = SortRecs(merged);
            foreach (var item in list)
            {
                built.Add(SummaryRowFromRec(item, markKinds, stripe++ % 2 == 1));
                totMCost += item.MCost; totMSell += item.MSell;
                totWCost += item.WCost; totWSell += item.WSell;
            }
        }
        else
        {
            // группы: по системам или по поставщикам; свёрнутая группа тоже редактируется
            var records = rows.Select(ToRec);
            var groups = new List<(string Title, long SystemId, string? SupplierKey, List<SummaryRec> Items)>();
            if (_summaryMode == "sup")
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
                        groups.Add((_summaryLabels.GetValueOrDefault(id, label), id, null, items));
                }
            }
            foreach (var (title, sysId, supplierKey, items) in groups)
            {
                var sorted = SortRecs(items);
                var amounts = AccumulateSummaryGroup(sorted);
                built.Add(SummaryRowFromGroup(sysId, supplierKey, title, sorted, amounts));
                // Сворачивание скрывает только детали, не исключает систему из итогов.
                totMCost += amounts.MaterialCost; totMSell += amounts.MaterialSell;
                totWCost += amounts.WorkCost; totWSell += amounts.WorkSell;
                if (SummaryGroupCollapsed(sysId, supplierKey))
                    continue;
                foreach (var r in sorted)
                    built.Add(SummaryRowFromRec(r, markKinds, stripe++ % 2 == 1, indented: true));
            }
        }

        // extra: прочие затраты на монтаж / куплено вне КП / транспорт — только без фильтра
        if (!filtered)
        {
            var zeroMargin = SummaryMoneyDisplay.Margin(0m, 0m).Text;
            foreach (var (name, cost, sell, kind) in data.Extra)
            {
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

        SummaryReplaceRows(built, forceRebind);
        SummarySyncViewButtons();
        SummaryFillTiles(totMCost, totMSell, totWCost, totWSell, data, filtered,
            nNocost: _summaryMissingIndex.CountAny(CostMissingPrice.MaterialCost), shownRows: rows.Count, totalRows: recs.Count);
        SummaryUpdateTransferButton();
    }

    private static string? SummarySelectionKey(SummaryRow row) =>
        SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds);

    private sealed record SummaryViewState((string Key, DataGridColumn Column)[] Cells, string? CurrentKey,
        DataGridColumn? Column, double Vertical, double Horizontal,
        SummaryViewportAnchor.Row? CurrentAnchor, SummaryViewportAnchor.Row? TopAnchor);
    private SummaryViewState? _summaryPendingView;
    private long _summaryViewRestoreGeneration;

    private static ScrollViewer? SummaryScroll(DataGrid grid) =>
        grid.Template?.FindName("DG_ScrollViewer", grid) as ScrollViewer;

    private static ScrollContentPresenter? SummaryViewport(ScrollViewer? scroll) =>
        scroll?.Template?.FindName("PART_ScrollContentPresenter", scroll) as ScrollContentPresenter;

    // Walk only realized visual rows; do not enumerate/generate offscreen containers.
    private static IEnumerable<DataGridRow> SummaryRealizedRows(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is DataGridRow row) yield return row;
            else if (child is not DataGrid)
                foreach (var nested in SummaryRealizedRows(child)) yield return nested;
        }
    }

    private static double? SummaryRowY(DataGridRow row, ScrollContentPresenter viewport)
    {
        if (!row.IsVisible || row.ActualHeight <= 0 || !viewport.IsAncestorOf(row)) return null;
        var y = row.TranslatePoint(new Point(0, 0), viewport).Y;
        return double.IsFinite(y) ? y : null;
    }

    private static SummaryViewState CaptureSummaryView(DataGrid grid)
    {
        var selected = grid.SelectedCells
            .Where(cell => cell.IsValid && cell.Item is SummaryRow && cell.Column.Visibility == Visibility.Visible)
            .Select(cell => (Key: SummarySelectionKey((SummaryRow)cell.Item), cell.Column))
            .Where(cell => cell.Key is not null)
            .Select(cell => (cell.Key!, cell.Column)).ToArray();
        var current = grid.CurrentCell;
        var currentKey = current.Item is SummaryRow row ? SummarySelectionKey(row) : null;
        var scroll = SummaryScroll(grid);
        SummaryViewportAnchor.Row? currentAnchor = null, topAnchor = null;
        if (grid.IsVisible && scroll is not null &&
            (!scroll.CanContentScroll || VirtualizingPanel.GetScrollUnit(grid) == ScrollUnit.Pixel) &&
            SummaryViewport(scroll) is { } viewport)
        {
            foreach (var container in SummaryRealizedRows(viewport))
            {
                if (container.Item is not SummaryRow item || SummarySelectionKey(item) is not { } key ||
                    SummaryRowY(container, viewport) is not double y ||
                    y + container.ActualHeight <= 0 || y >= viewport.ActualHeight) continue;
                if (topAnchor is null || y < topAnchor.Value.Y)
                    topAnchor = new(key, y);
                // Like Python view_anchor: prefer the current row when its top is visible.
                if (key == currentKey && y >= 0) currentAnchor = new(key, y);
            }
        }
        return new(selected, currentKey, current.Column, scroll?.VerticalOffset ?? 0,
            scroll?.HorizontalOffset ?? 0, currentAnchor, topAnchor);
    }

    private void SummaryReplaceRows(List<SummaryRow> built, bool forceRebind = false)
    {
        var grid = SummaryGrid;
        // Never skip an authoritative replacement or interfere with an active editor.
        if (SummarySnapshotReady && _summaryPendingView is null &&
            grid.ItemsSource is ObservableCollection<SummaryRow> current &&
            grid.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: false, IsAddingNew: false } &&
            SummaryRowSequence.Same(current, built))
            return;

        var state = _summaryPendingView ?? (grid.ItemsSource is not null ? CaptureSummaryView(grid) : null);
        var source = grid.ItemsSource as ObservableCollection<SummaryRow>;
        var editing = HasGridEdit(grid);
        void ClearBeforeStructure()
        {
            // WPF's virtualized selection stores row indices. Drop those indices
            // while the old Items collection is still intact, not after a Move/Remove.
            grid.UnselectAllCells();
            grid.CurrentCell = default;
        }

        if (source is not null && !forceRebind)
        {
            // Probe without moving/inserting/removing live rows. Unchanged structure
            // still gets the inexpensive in-place presentation update.
            var structural = SummaryRowSequence.Patch(source, built, allowStructure: false);
            if (editing && structural) { _summaryDeferredRows = built; return; }
            if (!structural && _summaryPendingView is null) return;
            if (structural)
            {
                ClearBeforeStructure();
                SummaryRowSequence.Patch(source, built);
            }
        }
        else
        {
            if (editing) { _summaryDeferredRows = built; return; }
            // Explicit sorting changes the order of many live DataGrid items.
            var firstBind = source is null;
            ClearBeforeStructure();
            source = new ObservableCollection<SummaryRow>(built);
            grid.ItemsSource = source;
            if (firstBind) TableColumnMenu.RequestSummaryFit(grid);
        }

        var generation = ++_summaryViewRestoreGeneration;
        _summaryPendingView = state;
        if (state is null) return;
        var contractId = _contractId;

        bool IsCurrent() => !_detached && grid.IsVisible && _visibleEstimateMode == "summary" &&
            _contractId == contractId && generation == _summaryViewRestoreGeneration &&
            ReferenceEquals(grid.ItemsSource, source);

        // Restore after the DataGrid has processed collection changes and layout.
        // Patch reuses old row instances, so built is NOT a valid selection source.
        if (grid.IsVisible)
            grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!IsCurrent()) return;
                _summaryPendingView = null;
                if (HasGridEdit(grid)) return;
                var byKey = SummaryRowSequence.RestoreCandidates(grid.Items.OfType<SummaryRow>(),
                    state.Cells.Select(cell => cell.Key).ToHashSet(StringComparer.Ordinal), state.CurrentKey,
                    state.CurrentAnchor?.Key, state.TopAnchor?.Key);

                if (state.CurrentKey is { } currentKey && byKey.TryGetValue(currentKey, out var restoredCurrent) &&
                    state.Column is { Visibility: Visibility.Visible } column && grid.Columns.Contains(column) &&
                    grid.Items.Contains(restoredCurrent))
                    grid.CurrentCell = new DataGridCellInfo(restoredCurrent, column);

                if (!IsCurrent() || HasGridEdit(grid)) return;
                foreach (var (key, selectedColumn) in state.Cells)
                    if (byKey.TryGetValue(key, out var item))
                        GridSelectionScope.RestoreCell(grid, item, selectedColumn);

                var anchor = SummaryViewportAnchor.Choose(state.CurrentAnchor, state.TopAnchor,
                    byKey.Keys.ToHashSet(StringComparer.Ordinal));

                void Restore(bool realize)
                {
                    if (!IsCurrent() || HasGridEdit(grid) || SummaryScroll(grid) is not { } scroll) return;
                    scroll.ScrollToHorizontalOffset(state.Horizontal);
                    if (anchor is not { } target ||
                        scroll.CanContentScroll && VirtualizingPanel.GetScrollUnit(grid) != ScrollUnit.Pixel ||
                        SummaryViewport(scroll) is not { } viewport)
                    {
                        scroll.ScrollToVerticalOffset(state.Vertical);
                        return;
                    }
                    var item = byKey[target.Key];
                    if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow container &&
                        ReferenceEquals(container.Item, item) && SummaryRowY(container, viewport) is double y)
                    {
                        scroll.ScrollToVerticalOffset(SummaryViewportAnchor.Offset(scroll.VerticalOffset, y,
                            target.Y, scroll.ScrollableHeight));
                        // A second bounded pass compensates for virtualization/remeasurement.
                        if (realize) grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,
                            new Action(() => Restore(false)));
                    }
                    else if (realize)
                    {
                        grid.ScrollIntoView(item);
                        grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => Restore(false)));
                    }
                    else scroll.ScrollToVerticalOffset(state.Vertical);
                }
                Restore(true);
            }));
    }

    private static void MergeInto(SummaryRec m, CostSummaryRow r)
    {
        m.Ids.Add(r.Id);
        m.Qty += r.Qty;
        m.MCost += r.MCost; m.MSell += r.MSell;
        m.WCost += r.WCost; m.WSell += r.WSell;
        if (m.UCost != r.UCost) { m.UCost = null; m.UCostDiff = true; }
        if (m.UPrice != r.UPrice) { m.UPrice = null; m.UPriceDiff = true; }
        if (m.UWcost != r.UWcost) { m.UWcost = null; m.UWcostDiff = true; }
        if (m.UWsell != r.UWsell) { m.UWsell = null; m.UWsellDiff = true; }
        m.NoCost |= r.NoCost; m.NoPrice |= r.NoPrice;
        m.NowCost |= r.NowCost; m.NowSell |= r.NowSell;
        m.Fact |= r.Fact; m.Kids |= r.Kids;
        // Keep the first supplier as a comparison anchor, not an editable name for mixed rows.
        m.SupplierMixed |= !string.Equals(m.Supplier, r.Supplier, StringComparison.Ordinal);
    }

    private SummaryRec ToRec(CostSummaryRow r) => new()
    {
        Ids = new List<long> { r.Id },
        SystemId = r.SystemId,
        Name = r.Name,
        Unit = r.Unit,
        Qty = r.Qty,
        MCost = r.MCost, MSell = r.MSell, WCost = r.WCost, WSell = r.WSell,
        UCost = r.UCost, UPrice = r.UPrice, UWcost = r.UWcost, UWsell = r.UWsell,
        NoCost = r.NoCost, NoPrice = r.NoPrice, NowCost = r.NowCost, NowSell = r.NowSell,
        Fact = r.Fact, Kids = r.Kids, Work = r.Work,
        Supplier = r.Supplier,
    };

    private static CostMissingPrice SummaryFlag(string key) => key switch
    {
        "noprice" => CostMissingPrice.MaterialPrice,
        "nocost" => CostMissingPrice.MaterialCost,
        "nowsell" => CostMissingPrice.WorkSell,
        "nowcost" => CostMissingPrice.WorkCost,
        _ => CostMissingPrice.None,
    };

    private List<SummaryRec> SortRecs(List<SummaryRec> list)
    {
        if (_summarySort == "kp") return list; // already in document order, callers only read
        IEnumerable<SummaryRec> sorted = _summarySort switch
        {
            "name" => list.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal),
            "sell" => list.OrderByDescending(r => r.Sell),
            "cost" => list.OrderByDescending(r => r.Cost),
            "margin" => list.OrderByDescending(r => r.Sell - r.Cost),
            "pct" => list.OrderBy(r => r.Pct ?? 1_000_000_000m),
            _ => list,
        };
        return sorted.ToList();
    }

    // ------------------------------------------------------------------ tiles
    private void SummaryFillTiles(decimal mCost, decimal mSell, decimal wCost, decimal wSell,
        CostSummaryData data, bool filtered, int nNocost, int shownRows, int totalRows)
    {
        var smrContract = data.SmrContract;
        var amounts = data.Amounts;
        SummaryTileMatValue.Text = Money.Format(filtered ? mSell : amounts.DocumentMaterialSell);
        SummaryTileMatDetail.Text = "Закупка: " + Money.Format(mCost);
        SummaryTileMat.ToolTip = $"Маржа на материалах: {Money.Format(mSell - mCost)}";
        SummaryTileWorkValue.Text = Money.Format(wSell);
        SummaryTileWorkDetail.Text = $"Закупка: {Money.Format(wCost)}\nСМР по смете: {Money.Format(smrContract)}\nРазница: {Money.Format(smrContract - wSell)}";
        SummaryTileWork.ToolTip = $"Маржа на работах: {Money.Format(wSell - wCost)}\n" +
            $"СМР по договору (платит заказчик): {Money.Format(smrContract)}";
        SummaryTileCostValue.Text = Money.Format(filtered ? mCost + wCost : amounts.TotalCost);
        SummaryTileSellValue.Text = Money.Format(filtered ? mSell + wSell : amounts.DocumentSell);
        SummaryView!.SummaryTileCost.ToolTip = filtered ? "Себестоимость позиций по фильтру" :
            $"Материалы + СМР + отдельные статьи: {Money.Format(amounts.OtherCost)}";
        SummaryView!.SummaryTileSell.ToolTip = filtered ? "Продажа позиций по фильтру" :
            $"Материалы по смете + СМР по смете + отдельные статьи: {Money.Format(amounts.OtherSell)}\n" +
            $"Общая маржа: {Money.Format(amounts.Margin)}";
        SummaryView!.SummaryTileCostDetail.Text = filtered ? "По фильтру, без общих расходов" : "Все статьи, как во вкладке «Итоги»";
        SummaryView.SummaryTileSellDetail.Text = filtered ? "По позициям фильтра" : "По документу, как во вкладке «Итоги»";
        SummaryTileMatMarginValue.Text = Money.Format(filtered ? mSell - mCost : amounts.MaterialMargin);
        SummaryTileWorkMarginValue.Text = Money.Format(filtered ? wSell - wCost : amounts.WorkMargin);

        // примечание (cost_summary_view.show_data): что считать неполным
        var notes = new List<string>();
        if (!filtered)
        {
            if (nNocost > 0)
                notes.Insert(0, $"закуп материалов не указан у {nNocost} поз.");
            notes.AddRange(data.Notes);
            if (smrContract != 0m && Math.Abs(wSell - smrContract) >= 1m)
                notes.Add($"розница работ по позициям {Money.Format(wSell)}, а СМР по договору " +
                          $"{Money.Format(smrContract)}");
        }
        var what = filtered
            ? $"Показано по фильтру: {shownRows} поз. из {totalRows}; транспорт и прочие затраты не входят. "
            : "";
        var text = (what + (notes.Count > 0 ? "⚠ Неполно: " + string.Join("; ", notes) : "")).Trim();
        SummaryNote.Text = text;
        SummaryNote.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Refresh only the filter caption and the currently open menu. No grid rebuild.
    private void SummaryUpdateMissingCounts(CostMissingPrice missingMask)
    {
        var chosen = SummaryMissingSelected();
        // счётчики пропусков в меню (cost_summary_view._count_missing)
        foreach (var item in _summaryMissingItems)
        {
            var key = (string)item.Tag!;
            var count = _summaryMissingIndex.CountAny(SummaryFlag(key));
            item.Header = $"{SummaryMissingKinds.First(k => k.Key == key).Text}: {count}";
        }
        int missingCount = _summaryMissingIndex.CountAny(missingMask);
        if (SummaryMissingText is not null)
            SummaryMissingText.Text = chosen.Count == 1 && chosen.Contains("nocost")
                ? $"Без закупочных цен: {missingCount}"
                : $"Без цен: {missingCount}";
        // Python keeps the split filter available even at zero: the user must
        // still be able to select a different kind of missing price.
    }

    private void SummarySyncViewButtons()
    {
        if (SummaryResetViewButton is not null)
            SummaryResetViewButton.Visibility =
                _summaryMode != "kp" || _summarySort != "kp" ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ toolbar events
    internal void SummarySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_costSummaryData is null || _detached) return;
        _summarySearchDirty = true;
        SummaryUpdateTransferButton();
        if (_visibleEstimateMode != "summary") return;
        if (_summarySearchDebounce is null)
        {
            _summarySearchDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
            _summarySearchDebounce.Tick += (_, _) =>
            {
                if (_detached || _visibleEstimateMode != "summary") { _summarySearchDebounce.Stop(); return; }
                if (_summaryLoading || _summaryBusy || HasGridEdit(SummaryGrid)) return;
                SummaryRebuild(forceRebind: true);
            };
        }
        _summarySearchDebounce.Stop();
        _summarySearchDebounce.Start();
    }

    internal void ClearSummarySearch_Click(object sender, RoutedEventArgs e)
    {
        SummarySearch.Clear();
        SummarySearch.Focus();
    }

    internal void SummaryMissing_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = SummaryMissingToggle?.IsChecked == true;
        if (_summaryMissingOn == enabled) return;
        _summaryMissingOn = enabled;
        SummaryRebuild(forceRebind: !HasGridEdit(SummaryGrid));
    }

    internal void SummaryMissingMenu_Click(object sender, RoutedEventArgs e)
    {
        if (SummaryMissingChrome is null) return;
        var menu = new ContextMenu { PlacementTarget = SummaryMissingChrome, Placement = PlacementMode.Bottom };
        var menuItems = new List<MenuItem>();
        _summaryMissingItems = menuItems;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_summaryMissingItems, menuItems))
                _summaryMissingItems = new List<MenuItem>();
        };
        foreach (var (key, text) in SummaryMissingKinds)
        {
            var item = new MenuItem
            {
                Header = $"{text}: {_summaryMissingIndex.CountAny(SummaryFlag(key))}", IsCheckable = true, StaysOpenOnClick = true, Tag = key,
                IsChecked = _summaryMissingChecked.Contains(key),
            };
            item.Click += (_, _) =>
            {
                var changed = item.IsChecked
                    ? _summaryMissingChecked.Add(key) : _summaryMissingChecked.Remove(key);
                if (!changed) return;
                if (_summaryMissingOn) SummaryRebuild(forceRebind: !HasGridEdit(SummaryGrid));
                else SummaryUpdateMissingCounts(_summaryMissingChecked.Aggregate(
                    CostMissingPrice.None, (mask, kind) => mask | SummaryFlag(kind)));
            };
            menu.Items.Add(item);
            menuItems.Add(item);
        }
        menu.IsOpen = true;
    }

    internal void SummaryGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Как группировать", IsEnabled = false });
        var modes = new (string Key, string Title)[]
        {
            ("kp", "Как в КП (по системам)"),
            ("same", "Одинаковые вместе"),
            ("sup", "По поставщику"),
        };
        foreach (var (key, title) in modes)
        {
            var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = _summaryMode == key };
            item.Click += (_, _) =>
            {
                if (_summaryMode == key || !SummaryViewChangeAllowed()) return;
                _summaryMode = key;
                SummaryRebuild(forceRebind: true);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private bool SummaryViewChangeAllowed()
    {
        if (HasGridEdit(SummaryGrid))
        {
            SetStatus("Завершите редактирование ячейки перед изменением вида сводной.", true);
            return false;
        }
        if (_summaryLoading || _summaryBusy || _costSummaryData is null)
        {
            SetStatus("Дождитесь завершения текущей операции со сводной перед изменением вида.", true);
            return false;
        }
        return true;
    }

    internal void SummarySort_Click(object sender, RoutedEventArgs e)
    {
        if (!SummaryViewChangeAllowed() || sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Как сортировать", IsEnabled = false });
        var sorts = new (string Key, string Title)[]
        {
            ("kp", "Как в КП"),
            ("name", "По названию"),
            ("sell", "По рознице — дорогие сверху"),
            ("cost", "По закупу — дорогие сверху"),
            ("margin", "По марже — больше сверху"),
            ("pct", "По марже, % — меньше сверху"),
        };
        foreach (var (key, title) in sorts)
        {
            var item = new MenuItem { Header = title, IsCheckable = true, IsChecked = _summarySort == key };
            item.Click += (_, _) =>
            {
                if (!SummaryViewChangeAllowed()) return;
                _summarySort = key;
                SummaryRebuild(forceRebind: true);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    internal void SummaryResetView_Click(object sender, RoutedEventArgs e)
    {
        if (_summaryMode == "kp" && _summarySort == "kp") return;
        if (!SummaryViewChangeAllowed()) return;
        _summaryMode = "kp";
        _summarySort = "kp";
        SummaryRebuild(forceRebind: true);
    }

    // ------------------------------------------------------------------ collapse
    private bool SummaryGroupCollapsed(long systemId, string? supplierKey) =>
        supplierKey is not null ? _collapsedSummarySuppliers.Contains(supplierKey) :
        systemId != 0 && _collapsedSummarySystems.Contains(systemId);

    internal void SummaryToggleSystem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SummaryRow row } || !row.CanCollapseSystem) return;
        if (row.SupplierGroupKey is { } supplierKey)
        {
            if (!_collapsedSummarySuppliers.Add(supplierKey)) _collapsedSummarySuppliers.Remove(supplierKey);
        }
        else if (!_collapsedSummarySystems.Add(row.SystemId)) _collapsedSummarySystems.Remove(row.SystemId);
        SummaryRebuild(forceRebind: !HasGridEdit(SummaryGrid));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ editing
    /// <summary>Имя колонки «Сводной» — из SortMemberPath (шапка — визуальный объект).</summary>
    private static string SummaryColumnKey(DataGridColumn column) => column.SortMemberPath ?? "";

    private bool _summarySupplierDialogOpen;

    private bool SummaryWriteReady => _visibleEstimateMode == "summary" &&
        SummarySnapshotReady && !_summarySupplierDialogOpen && ActiveEstimateWriter() &&
        !_cellSaveQueue.Blocked && _saveError is null;

    private bool SummaryPilotWritable()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(_sqlConnectionString) &&
                SummaryRoundTripUi.PilotWritable(_sqlConnectionString);
        }
        catch { return false; }
    }

    private void SummaryUpdateTransferButton()
    {
        if (SummaryTransferSmrButton is not { } button) return;
        var pilot = SummaryPilotWritable();
        button.IsEnabled = pilot && _estimate?.Locked == false && SummaryWriteReady && !_summaryCellWorkerActive;
        button.ToolTip = !pilot
            ? "Запись разрешена только в тестовой базе GmcSmetaPilot_*."
            : _estimate?.Locked != false
                ? "Смета подписана и заблокирована."
                : button.IsEnabled
                    ? "Перенести розницу СМР из «Сводной» в системы сметы."
                    : "Сводная загружается, устарела или занята другой операцией. Повторите после обновления.";
    }

    private bool SummaryCellAllowed(SummaryRow row, string column)
    {
        if (!SummaryWriteReady || _estimate is null ||
            SummaryGrid.ItemsSource is not ObservableCollection<SummaryRow> current ||
            !current.Any(candidate => ReferenceEquals(candidate, row))) return false;
        if (column == "supplier" && (row.MemberIds.Length == 0 || row.MemberIds.Any(id => id <= 0))) return false;
        return SummaryCommandPolicy.CanEdit(row.Kind, column, row.IsTransport, row.IsWork,
            row.MemberIds.Length, row.PositionId, _estimate.Locked);
    }

    internal void SummaryGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is not SummaryRow row || !SummaryCellAllowed(row, SummaryColumnKey(e.Column)))
        {
            e.Cancel = true;
            SetStatus("Ячейка недоступна: проверьте актуальность сводной, тип строки и блокировку сметы.", true);
        }
    }

    internal void SummaryGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (SummaryColumnKey(e.Column) == "supplier")
            SupplierCompletion.Attach(e.EditingElement, SummaryRecs.Select(p => p.Supplier), _sqlConnectionString);
        if (sender is DataGrid grid) GridEditInteraction.FocusTextEditor(grid, e);
    }

    internal void SummaryGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        // Run after WPF has actually committed/cancelled the cell. Close only
        // the idle row transaction, never a new active editor or invalid input.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!e.Cancel && sender is DataGrid grid && ReferenceEquals(grid, SummaryGrid))
                GridEditInteraction.FinishIdleRowEdit(grid);
            FlushDeferredSummaryRows();
        }));
        if (e.EditAction != DataGridEditAction.Commit) return;
        if (!SummarySnapshotReady) { e.Cancel = true; return; }
        if (e.Row.Item is not SummaryRow row) return;
        var editor = MaterialsEditorTextBox(e.EditingElement);
        if (editor is null) return;
        var column = SummaryColumnKey(e.Column);
        if (!SummaryCellAllowed(row, column)) { e.Cancel = true; return; }
        var text = editor.Text;
        if (text == (column switch
        {
            "name" => row.Name, "unit" => row.Unit, "qty" => row.QtyRaw,
            "supplier" => row.SupplierRaw,
            "m_ucost" => row.CostUnitRaw, "m_uprice" => row.PriceUnitRaw,
            "m_mcost" => row.MCostText, "m_msell" => row.MSellText,
            "w_ucost" => row.WorkCostRaw, "w_usell" => row.WorkSellRaw,
            "markup" => row.MarkupText,
            "t_cost" => row.TotalCostText, "t_sell" => row.TotalSellText,
            _ => null
        })) return;

        // Валидация до записи (cost_summary_view._save / save_cell)
        switch (column)
        {
            case "markup":
                if (SummaryMarkupInput.Parse(text) is null)
                {
                    SetStatus("Наценка должна быть числом от −100 до 10000 %.", true);
                    e.Cancel = true;
                    return;
                }
                break;
            case "name":
                if (text.Trim().Length == 0)
                {
                    SetStatus("Наименование не может быть пустым", true);
                    e.Cancel = true;
                    return;
                }
                break;
            case "supplier":
                if (text.Trim().Length > 255)
                {
                    SetStatus("Слишком длинное имя поставщика.", true);
                    e.Cancel = true;
                    return;
                }
                // A blank editor for a mixed group is not an instruction to clear it.
                // Use the explicit group supplier command to clear mixed suppliers.
                if (row.SupplierMixed && text.Trim().Length == 0) return;
                break;
            case "unit":
                break;
            case "qty":
                if (text.Trim().Length == 0 || NumberText.Parse(text) is null)
                {
                    SetStatus(text.Trim().Length == 0
                        ? "Количество не может быть пустым"
                        : "Недопустимое число: " + text.Trim(), true);
                    e.Cancel = true;
                    return;
                }
                break;
            case "m_ucost":
            case "m_uprice":
            case "w_ucost":
            case "w_usell":
            case "m_mcost":
            case "m_msell":
            case "t_cost":
            case "t_sell":
                if (text.Trim().Length > 0 && NumberText.Parse(text) is null)
                {
                    SetStatus("Недопустимое число: " + text.Trim(), true);
                    e.Cancel = true;
                    return;
                }
                break;
            default:
                e.Cancel = true;
                return;
        }

        var ids = row.MemberIds.Length > 0 ? row.MemberIds.ToList() : new List<long>();
        if (ids.Count == 0 && row.PositionId > 0) ids = new List<long> { row.PositionId };
        // строка «Транспорт» правит реквизиты договора — идентификаторы позиций не нужны
        if (ids.Count == 0 && !row.IsTransport)
        {
            e.Cancel = true;
            return;
        }
        _ = SummaryCommitAsync(column, ids, text, _summaryRevision);
    }

    // All writes use the revision of the displayed snapshot, never a newly read
    // revision. Share the estimate's write queue and close/readback guard.
    private sealed record SummaryWriteReceipt(string Revision, string Message, bool Changed);

    private Task RunSummaryWriteAsync(string revision,
        Func<string, Task<(string Revision, string Message)>> write) =>
        RunSummaryWriteAsync(revision, async expected =>
        {
            var result = await write(expected);
            return new SummaryWriteReceipt(result.Revision, result.Message, true);
        });

    // All writes use the revision of the displayed snapshot, never a newly read
    // revision. Share the estimate's write queue and close/readback guard.
    private async Task RunSummaryWriteAsync(string revision,
        Func<string, Task<SummaryWriteReceipt>> write)
    {
        if (!SummaryWriteReady || _summaryCellWorkerActive || revision != _summaryRevision)
        {
            SetStatus("Сводная устарела или сохраняется в фоне. Дождитесь окончания записи и повторите.", true);
            return;
        }
        _summaryBusy = true;
        _summaryRevision = "";
        SummaryUpdateTransferButton();
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        await _writeLock.WaitAsync();
        try
        {
            if (_serverConflict || _detached || _serverRevision != revision ||
                _visibleEstimateMode != "summary" || !ActiveEstimateWriter() || _cellSaveQueue.Blocked || _saveError is not null)
                throw new InvalidOperationException("Сводная изменилась до записи.");
            var result = await write(revision);
            _serverRevision = result.Revision;
            if (result.Changed)
            {
                _saveAwaitingReadback = true;
                SetStatus(result.Message + " Выполняется сверка…", false);
            }
            else
            {
                // A clean no-op (no prices / already equal / stages) is not an
                // uncertain COMMIT and must not poison the editor's write state.
                SetStatus(result.Message, false);
            }
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Сводная: запись не подтверждена — " + ex.Message;
            SetStatus(_saveError, true);
        }
        finally
        {
            _writeLock.Release();
            _summaryBusy = false;
            SummaryUpdateTransferButton();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    private static string RequireSummarySaved(SqlServerDatabase.SaveResult result)
    {
        if (!result.Saved) throw new InvalidOperationException(result.Error ?? "Не сохранено");
        return result.Revision;
    }

    private Task SummaryCommitAsync(string column, List<long> ids, string text, string revision) =>
        column == "markup"
            ? QueueSummaryMarkupAsync(ids, SummaryMarkupInput.Parse(text)
                ?? throw new InvalidOperationException("Недопустимая наценка."), text, revision)
            : QueueSummaryCellAsync(column, ids, text, revision);

    private async Task<CostTabScopedReceipt> WriteSummaryCellSqlAsync(
        string column, List<long> ids, string text, string expected, CellWriteBaseline baseline,
        bool afterIsolatedConflict = false)
    {
            if (afterIsolatedConflict && (column != "m_ucost" || ids.Count == 0))
                return new CostTabScopedReceipt(SqlServerDatabase.SaveResult.Fail(
                    "Связанные правки требуют обновления перед сохранением.", expected));
            if (column == "supplier")
            {
                return await Task.Run(() => ScopedCostBatch(() => SqlServerCostOperations.SetSupplierBatch(
                    _sqlConnectionString, _contractId, ids, text.Trim(), expected, documentBaseline: baseline),
                    expected, result => $"Поставщик изменён у {result.Changed} поз."));
            }
            var field = column switch
            {
                "name" => "name", "unit" => "unit", "qty" => "qty",
                "m_ucost" => "purchase_price", "m_uprice" => "price",
                "w_ucost" => "work_cost", "w_usell" => "work_sell",
                "m_mcost" or "t_cost" => "transport_cost",
                "m_msell" or "t_sell" => "transport_amount",
                _ => throw new InvalidOperationException("Неизвестное поле сводной.")
            };
            if (field == "transport_amount")
            {
                var value = text.Trim().Length == 0 ? 0m :
                    NumberText.Parse(text) ?? throw new InvalidOperationException("Недопустимое число.");
                var result = await Task.Run(() => SqlServerCostTotals.SaveTotalsField(
                    _sqlConnectionString, _contractId, field, value, expected, baseline));
                return new CostTabScopedReceipt(result, "Транспорт записан.");
            }
            if (field == "transport_cost")
            {
                var result = await Task.Run(() => SqlServerCostSummary.SaveSummaryCell(
                    _sqlConnectionString, _contractId, 0, field, text.Trim(), expected, baseline));
                return new CostTabScopedReceipt(result, "Транспорт записан.");
            }

            var edits = ids.Select(id => (id, text.Trim())).ToArray();
            var saved = await Task.Run(() => field == "purchase_price"
                ? SqlServerCostSummary.SaveSummaryCells(_sqlConnectionString, _contractId, edits, field, expected,
                    purchaseBaseline: baseline, afterIsolatedConflict: afterIsolatedConflict, preservePurchaseGrouping: true)
                : SqlServerCostSummary.SaveSummaryCells(_sqlConnectionString, _contractId, edits, field, expected,
                    documentBaseline: baseline));
            return new CostTabScopedReceipt(saved, $"Записано: {ids.Count} поз.");
    }

    // ------------------------------------------------------------------ markup / СМР в смету
    internal async void SummaryMarkupAll_Click(object sender, RoutedEventArgs e)
    {
        var ids = SummaryRecs.Select(r => r.Id).ToList();
        await SummaryMarkupAsync(ids, allRows: true);
    }

    internal void SummaryGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (!SummaryWriteReady ||
            ContextMenuTarget.SelectCellRow<SummaryRow>(SummaryGrid, e) is not { Kind: "pos" or "system" } ||
            !SummaryWriteReady)
        {
            e.Handled = true;
            return;
        }
        var ids = SummarySelectedIds();
        var supplierIds = SummarySupplierIds();
        if (ids.Count == 0 && supplierIds.Length == 0)
        {
            e.Handled = true;
            return;
        }
        var contractId = _contractId;
        var revision = _summaryRevision;
        var menu = new ContextMenu { PlacementTarget = SummaryGrid,
            Placement = e.CursorLeft < 0 && e.CursorTop < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint };
        // The Python action has no icon.
        var item = new MenuItem { Header = "Наценка на СМР…", IsEnabled = _estimate?.Locked == false };
        item.Click += (_, _) =>
        {
            if (SummarySnapshotReady && _estimate?.Locked == false &&
                _contractId == contractId && _summaryRevision == revision &&
                new HashSet<long>(ids).SetEquals(SummarySelectedIds()) && SummaryWriteReady)
                _ = SummaryMarkupAsync(ids, allRows: false);
            else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
        };
        if (ids.Count > 0) menu.Items.Add(item);
        if (supplierIds.Length > 0)
        {
            var supplier = new MenuItem { Header = $"Поставщик для выбранных ({supplierIds.Length})…" };
            supplier.Click += async (_, _) => await SummarySupplierAsync(contractId, revision, supplierIds);
            menu.Items.Add(supplier);
        }
        e.Handled = true;
        menu.IsOpen = true;
    }

    private long[] SummarySupplierIds() =>
        SummaryCommandPolicy.SupplierTargetIds(GridSelectionScope.Rows(SummaryGrid)
            .Select(item => item is SummaryRow row
                ? (row.Kind, (IReadOnlyList<long>)row.MemberIds)
                : ("", (IReadOnlyList<long>)Array.Empty<long>())));

    private bool SummarySupplierScopeCurrent(int contractId, string revision, long[] ids) =>
        SummaryWriteReady && _contractId == contractId && _summaryRevision == revision &&
        ids.Length > 0 && new HashSet<long>(ids).SetEquals(SummarySupplierIds());

    private async Task SummarySupplierAsync(int contractId, string revision, long[] ids)
    {
        if (!SummarySupplierScopeCurrent(contractId, revision, ids))
        {
            SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            return;
        }
        var selected = ids.ToHashSet();
        var suppliers = SummaryRecs.Where(row => selected.Contains(row.Id)).Select(row => row.Supplier)
            .Distinct(StringComparer.Ordinal).ToArray();
        var initial = suppliers.Length == 1 ? suppliers[0] : "";
        var dialog = new PromptDialog("Поставщик",
            $"Поставщик для {ids.Length} позиций (пусто — убрать поставщика):" +
            (suppliers.Length > 1 ? "\nСейчас поставщики различаются." : ""), initial)
        { Owner = Window.GetWindow(this) };
        dialog.EnableSupplierCompletion(SummaryRecs.Select(p => p.Supplier), _sqlConnectionString);
        string value;
        _summarySupplierDialogOpen = true;
        try
        {
            if (dialog.ShowDialog() != true) return;
            value = dialog.Value.Trim();
            if (value.Length > 255)
            {
                SetStatus("Слишком длинное имя поставщика.", true);
                return;
            }
            if (value.Length == 0 && MessageBox.Show(Window.GetWindow(this),
                $"Убрать поставщика у {ids.Length} позиций?", "Очистка поставщика",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
        }
        finally { _summarySupplierDialogOpen = false; }

        if (!SummarySupplierScopeCurrent(contractId, revision, ids))
        {
            SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            return;
        }
        await QueueSummaryCellAsync("supplier", ids.ToList(), value, revision);
    }

    private List<long> SummarySelectedIds()
    {
        var ids = new List<long>();
        var seen = new HashSet<long>();
        foreach (var item in GridSelectionScope.Rows(SummaryGrid))
        {
            if (item is not SummaryRow { Kind: "pos" } row ||
                row.MemberIds.Length == 0 || row.MemberIds.Any(id => id <= 0))
                return new List<long>();
            foreach (var id in row.MemberIds)
                if (seen.Add(id)) ids.Add(id);
        }
        return ids;
    }

    private async Task SummaryMarkupAsync(List<long> ids, bool allRows)
    {
        if (!SummaryWriteReady) return;
        if (ids.Count == 0)
        {
            SetStatus("В смете нет позиций для наценки", true);
            return;
        }
        if (_estimate?.Locked != false)
        {
            SetStatus("Смета подписана и заблокирована.", true);
            return;
        }
        var revision = _summaryRevision;
        var scope = allRows ? "Все позиции сметы" : "Выбранные позиции";
        var dialog = new SummaryMarkupDialog($"{scope} ({ids.Count}). Цена клиенту за ед. будет пересчитана от закупа СМР.")
        { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        if (!SummarySnapshotReady || _estimate?.Locked != false || revision != _summaryRevision ||
            !SummaryWriteReady ||
            !new HashSet<long>(ids).SetEquals(allRows ? SummaryRecs.Select(r => r.Id) : SummarySelectedIds()))
        {
            SetStatus("Выбор или данные изменились. Откройте диалог снова.", true);
            return;
        }
        await QueueSummaryMarkupAsync(ids, dialog.Percent, NumberText.QtyText(dialog.Percent) + " %", revision);
    }

    private string? _summaryTransferredSystemsRevision;

    internal async void SummaryTransferSmr_Click(object sender, RoutedEventArgs e)
    {
        if (!SummaryPilotWritable())
        {
            SetStatus("Перенос СМР доступен только в тестовой базе GmcSmetaPilot_*.", true);
            SummaryUpdateTransferButton();
            return;
        }
        if (_estimate?.Locked != false)
        {
            SetStatus("СМР сметы заблокирован: сначала снимите блокировку.", true);
            SummaryUpdateTransferButton();
            return;
        }
        if (!SummaryWriteReady || _summaryCellWorkerActive)
        {
            SetStatus("Сводная ещё загружается, устарела или сохраняется в фоне. Дождитесь обновления и повторите.", true);
            SummaryUpdateTransferButton();
            return;
        }

        var revision = _summaryRevision;
        const string explanation =
            "Смета перейдёт в режим «По системам». Розница СМР по всем позициям, " +
            "включая скрытые фильтром, заменит суммы СМР соответствующих систем. " +
            "Системы без рассчитанных цен сохранят свои суммы.";
        if (!SummaryTransferConfirmDialog.Confirm(Window.GetWindow(this), explanation)) return;

        if (!SummarySnapshotReady || _summaryCellWorkerActive ||
            _estimate?.Locked != false || revision != _summaryRevision)
        {
            SetStatus("Данные сводной изменились во время подтверждения. Обновите сводную и повторите перенос.", true);
            SummaryUpdateTransferButton();
            return;
        }

        await QueueSummaryEditAsync(revision, data => data, async (expected, baseline) =>
        {
            var result = await Task.Run(() => SqlServerCostSummary.TransferSmrToSystemsWithOutcome(
                _sqlConnectionString, _contractId, expected, baseline));
            if (result.Changed) _summaryTransferredSystemsRevision = result.Revision;
            return new CostTabScopedReceipt(result.WriteReceipt ?? throw new InvalidOperationException("Нет квитанции переноса."), result.Message);
        }, _cellRecovery.BeginContract(_contractId, "smr_mode", "По системам", "Перенос СМР"));
    }


}

/// <summary>Диалог наценки на СМР (cost_summary_view._prompt_markup → QInputDialog.getDouble).</summary>
public sealed class SummaryMarkupDialog : Window
{
    private readonly TextBox _percent;

    public decimal Percent { get; private set; } = 50m;

    public SummaryMarkupDialog(string prompt)
    {
        Title = "Наценка на СМР";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        DynamicFormLayout.Apply(this);
        var root = new StackPanel();
        root.Children.Add(new TextBlock
        {
            Text = prompt + "\nНаценка, %",
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutFormGroupSeparatorGap"),
        });
        _percent = new TextBox
        {
            Text = "50", TabIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
        };
        DynamicFormLayout.Field(_percent);
        System.Windows.Automation.AutomationProperties.SetName(_percent, "Наценка, %");
        root.Children.Add(_percent);
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutReviewFooterGap"),
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = 2 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        var ok = new Button
        {
            Content = "Применить", TabIndex = 1,
        };
        ok.Click += (_, _) => Apply();
        row.Children.Add(cancel);
        row.Children.Add(ok);
        DynamicFormLayout.StyleActions(ok, cancel);
        Content = DynamicFormLayout.WithFooter(root, row);
        Loaded += (_, _) => { _percent.Focus(); _percent.SelectAll(); };
    }

    private void Apply()
    {
        var value = SummaryMarkupInput.Parse(_percent.Text);
        if (value is not decimal v)
        {
            MessageBox.Show(this, "Наценка должна быть числом от −100 до 10000 %.", "Наценка на СМР",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Percent = v;
        DialogResult = true;
    }
}
