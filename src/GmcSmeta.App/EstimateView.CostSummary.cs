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
    public sealed partial record SummaryRow : ObservablePresentationRow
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
            GridPresentationPatch.Apply(this, next, PresentationProperties, Notify);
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
        internal decimal? OrdinarySaleCents;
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
    private CostSummaryData? _summaryIndexedData;
    private Dictionary<long, string> _summaryLabels = new();
    private string _summaryMode = "kp";
    private string _summarySort = "kp";
    private bool _summaryMissingOn;
    // An A→B→A filter change can leave every displayed row and SQL original unchanged.
    private long _summaryTransportFilterVersion;
    private readonly HashSet<long> _collapsedSummarySystems = new();
    private readonly HashSet<string> _collapsedSummarySuppliers = new(StringComparer.Ordinal);
    private readonly GridSearchSectionDisclosure<long> _summarySearchSystems = new();
    private readonly GridSearchSectionDisclosure<string> _summarySearchSuppliers = new();
    private readonly HashSet<long> _summarySelectedSystems = new();
    private List<(long Id, string Label)> _summarySystemOptions = new();
    private GridSearchDebounce? _summarySearchDebounce;
    private bool _summarySearchDirty;
    private (string Query, long View)? _summaryRenderedSearch;
    private bool _summaryBusy;
    private bool _summaryLoading;
    private int _summaryLoadVersion;
    private readonly GridSearchRequestSlot _summaryLoadRequest = new();
    private string _summaryRevision = "";
    private SqlWriteFeedCursor? _scopedSummaryCursor;
    private SqlWriteFeedCursor? _scopedSummaryOwner;
    private ScopedCells? _scopedSummaryNumbers;
    private SqlTotalsArticleOriginal? _scopedSummaryArticles;
    private SqlSystemSmrTransferOriginal? _scopedSummaryTransfer;
    private DeferredSummaryTransfer? _scopedSummaryDeferredTransfer;
    private bool _summaryTransferCapturing;
    private bool SummarySnapshotReady => !_summaryReadOnlyShape && SummaryDisplayCurrent &&
        (Volatile.Read(ref _pendingWrites) == 0 || _summaryCellWorkerActive && Volatile.Read(ref _pendingWrites) == 1);
    private bool SummaryDisplayCurrent => !_refreshing && SummaryDisplayOwnerCurrent;
    private bool SummaryDisplayOwnerCurrent => !_detached && !_summaryLoading && !_summaryBusy &&
        !_summarySearchDirty && !_serverConflict &&
        !string.IsNullOrWhiteSpace(_summaryRevision) && _summaryRevision == _serverRevision &&
        (_scopedReadNonce is null || (_scopedSummaryCursor is { IsPartial: false } cursor &&
            ReferenceEquals(_scopedSummaryOwner, _scopedCursor) && cursor.IsCompletedContinuationOf(_scopedCursor)));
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
        CancelSummarySearchProjection();
        _summaryLoadVersion++;
        // Deferred rows belong to the previous read/visit; never publish
        // them from an editor's later CellEditEnding callback.
        _summaryDeferredRows = null;
        RetireChangedAcceptedColdTarget("summary", changedOnly: false);
        ++_summaryViewRestoreGeneration;
        _summaryLoading = false;
        _summaryLoadRequest.Cancel();
        ClearSummaryOpening();
    }

    private void InvalidateCostSummary()
    {
        _summaryExcelCancellation?.Cancel();
        CancelSummaryRead();
        // A deferred structural projection belongs to the superseded snapshot.
        // CellEditEnding can run later, before the next authoritative summary is ready.
        _summaryDeferredRows = null;
        _summaryRevision = "";
        _scopedSummaryCursor = _scopedSummaryOwner = null;
        _scopedSummaryTotalsRules = null;
        _summaryClientHeader=null;
        _summaryTotalsDisplay=null;
        _scopedSummaryNumbers = null;
        _scopedSummaryPlans = null;
        _scopedSummaryArticles = null;
        _scopedSummaryTransfer = null;
        _scopedSummaryDeferredTransfer = null;
        _costSummaryData = null;
        ResetSummaryMoneyDrafts();
        _summaryRenderedSearch = null;
        _summaryPublishedAmounts = null;
        _summaryPublishedKpGroups = null;
        _summaryPublishedKpMembership = null;
        _summaryPublishedKpTemplateCount = 0;
        SummaryUpdateTransferButton();
        _summaryMissingIndex = new(Array.Empty<CostSummaryRow>());
        _summarySearchIndex = null;
        _summaryIndexedData = null;
        // Retained rows are still selectable while the authoritative read is pending.
        // Capture their latest view at replacement, not at invalidation.
        if ((_detached || _estimate is null) && SummaryGrid is { } grid)
        {
            ClearSummarySalePreview(_summarySalePreviewOwner);
            if (grid.ItemsSource is not null) _summaryPendingView ??= CaptureSummaryView(grid);
            grid.ItemsSource = null;
        }
    }

    private sealed class SummaryOpening(CostSummaryData data, SqlWriteFeedCursor? cursor)
    {
        internal readonly CostSummaryData Data = data;
        internal readonly SqlWriteFeedCursor? Cursor = cursor;
        internal readonly Stack<Action> Undo = new();
        internal object? Source;
        internal IReadOnlyList<SummaryRow>? Rows;
        internal bool Retain;
        internal bool ViewChanged;
    }
    private SummaryOpening? _summaryOpening;
    private void ClearSummaryOpening()
    {
        if (_summaryOpening is not { } opening) return;
        _summaryOpening = null;
        while (opening.Undo.TryPop(out var release)) release();
    }

    // Keep the last actually displayed read-only rows while the user changes the view.
    // The native load still owns the edit fence, tile visibility and rollback actions.
    private bool DeferColdSummaryView()
    {
        if (!_summaryLoading || _costSummaryData is not null || _detached || _visibleEstimateMode != "summary") return false;
        if (_summaryOpening is { } opening) opening.ViewChanged = true;
        _summarySearchSystems.UpdateQuery(SummarySearch.Text);
        _summarySearchSuppliers.UpdateQuery(SummarySearch.Text);
        _summarySearchDirty = true;
        CancelSummarySearchProjection(); // only an obsolete display attempt, never the owned native read
        SummarySyncViewButtons();
        SetStatus("Сводная: подготовка выбранного вида…", false);
        return true;
    }

    private async Task LoadCostSummaryAsync(bool force = false,LinkedSummaryWorkWarmSeed? linkedWorkWarmSeed=null)
    {
        if (_estimate is null || _detached) return;
        // Only a visible tab may create its visual tree. Cache checks and
        // invalidation use SummaryView/SummaryGrid without constructing it.
        if (SummaryView is null)
        {
            if (_visibleEstimateMode != "summary" || SummaryPanel is null) return;
            EnsureSummaryView(SummaryPanel, this);
        }
        if (_summaryLoading || _summaryCellWorkerActive) return;
        if (!force && (HasGridEdit(SummaryGrid) || _summaryBusy)) return;
        if (!force && _costSummaryData is not null && SummarySnapshotReady &&
            _summarySalePreviewOwner is null && CanPollScopedSummary(foreground: true))
        {
            var probeVisit = _summaryFeedVisit;
            var probeDocument = _estimate;
            var probeOwner = _scopedCursor;
            await RunForegroundScopedCostProbeAsync(SummaryPanel,
                () => probeVisit == _summaryFeedVisit && ReferenceEquals(probeOwner, _scopedCursor) &&
                    ReferenceEquals(probeDocument, _estimate) && _summarySalePreviewOwner is null &&
                    CanPollScopedSummary(foreground: true),
                () => PollScopedSummaryAsync(foreground: true));
            return;
        }
        var expected = _serverRevision;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var nonce = _scopedReadNonce;
        var displayed = _scopedCursor;
        var summaryBasis = _summaryFeedBasis;
        var observed = _summaryFeedObserved;
        var visit = _summaryFeedVisit;
        var document = _estimate;
        if (nonce is not null && (_visibleEstimateMode != "summary" || displayed is not { IsPartial: false })) return;
        if (nonce is not null && ReferenceEquals(_scopedEstimatePollOwner, SummaryPanel))
            _scopedEstimatePollCancellation?.Cancel();
        var locked = _estimate?.Locked != false;
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,document?.MoneyFromStages==true);
        var companyMetadataOwner=SummaryCompanyMetadataHint(_doc,contract,document?.MoneyFromStages==true);
        var publishedBaseline = nonce is null ? CapturePublishedCostBaseline(expected, force) : null;
        var ownRevision = _costSummaryData is not null && _summaryCellBaseline is not null &&
            _summaryCellBaselineRevision == _summaryRevision ? _summaryRevision : "";
        var cachedSummary = !force && TotalsSnapshotReady ? _totalsSourceSummary : null;
        var cachedRevision = cachedSummary is null ? "" : _totalsRevision;
        var retainedTotals = !force && summaryBasis is null && observed is null ? CaptureTotalsForFirstSummary(document, displayed) : null;
        var retainedFinancial = !force ? CaptureWarmSummarySource(document, displayed) : null;
        var linkedWarmRetained=!force && retainedFinancial is null && linkedWorkWarmSeed is {} seed &&
            LinkedSummaryWorkWarmSeedCurrent(seed,document,displayed) ? seed : null;
        if(linkedWarmRetained is not null)retainedFinancial=linkedWarmRetained.Source;
        if(linkedWorkWarmSeed is not null)StartupTrace.Mark(linkedWarmRetained is null?
            "linked_summary_work_warm_owner_refused":"linked_summary_work_warm_owner_exact");
        bool linkedWarmUsed=false;
        CancelSummarySearchProjection();
        _summaryLoading = true;
        _summaryRevision = "";
        _scopedSummaryCursor = _scopedSummaryOwner = null;
        _scopedSummaryTotalsRules = null;
        _summaryClientHeader=null;
        _summaryTotalsDisplay=null;
        _scopedSummaryNumbers = null;
        _scopedSummaryPlans = null;
        _scopedSummarySuppliers = null;
        _scopedSummaryArticles = null;
        _scopedSummaryTransfer = null;
        _scopedSummaryDeferredTransfer = null;
        SummaryUpdateTransferButton();
        var version = ++_summaryLoadVersion;
        RetireChangedAcceptedColdTarget("summary", changedOnly: false);
        using var request = _summaryLoadRequest.Begin();
        var token = request.Token;
        Task? pendingRead = null;
        var previewView = !force && SummaryGrid.ItemsSource is null &&
            _costSummaryData is null && _summaryPendingView is null ? SummaryView : null;
        bool ReadCurrent() => CostReadCurrent(request, version, _summaryLoadVersion, contract, connection) &&
            !_detached && _scopedReadNonce == nonce;
        bool OpeningContextCurrent(SqlWriteFeedCursor? result) => nonce is not null ? ScopedReadCurrent(result) :
            result is null && expected == _serverRevision && _visibleEstimateMode == "summary" && visit == _summaryFeedVisit &&
            ReferenceEquals(document, _estimate) && Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(SummaryGrid);
        bool ScopedReadCurrent(SqlWriteFeedCursor? result) =>
            _visibleEstimateMode == "summary" && expected == _serverRevision &&
            visit == _summaryFeedVisit && ReferenceEquals(document, _estimate) &&
            ReferenceEquals(summaryBasis, _summaryFeedBasis) && ReferenceEquals(observed, _summaryFeedObserved) &&
            ReferenceEquals(displayed, _scopedCursor) && result?.IsCompletedContinuationOf(displayed) == true &&
            Volatile.Read(ref _pendingWrites) == 0 && !HasGridEdit(SummaryGrid);
        try
        {
            if (nonce is not null) UpdateUndoButtons();
            if(nonce is not null && !force && summaryBasis is null && observed is null && retainedTotals is null)
            {
                var prewarm=await AwaitCostOpeningPrewarmAsync(document,displayed,token);
                if(!ReadCurrent() || !ScopedReadCurrent(displayed))return;
                if(prewarm is {} held && held.Current())retainedTotals=held.Packet;
            }
            var options = CaptureSummaryProjectionOptions();
            var cache = CaptureSummaryPreparationCache();
            var grid = SummaryGrid;
            // Summary uses automatic row height even with single-line names
            // (wrapped numeric cells). Start from its minimum height as an
            // upper bound, then measure the real containers before rendering.
            int MeasuredBudget() => OpeningGridRows.MeasuredViewportBudget(grid);
            var firstPaintRows = previewView is null ? 0 : MeasuredBudget();
            if (firstPaintRows == 0 && previewView is not null)
                firstPaintRows = EstimateRowViewIndex.OpeningViewportRowBudget(DocumentBodyRow.ActualHeight, 0, OpeningGridRows.RowHeightBound(grid));
            var offer = new TaskCompletionSource<(CostSummaryData Data, SqlWriteFeedCursor? Cursor, SummaryRow[] Rows)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var formatted = new TaskCompletionSource<PreparedSummaryProjection>(TaskCreationOptions.RunContinuationsAsynchronously);
            var identityReadback = CaptureCostTabIdentityReadback(materials: false);
            var read = Task.Run(async () =>
            {
                if (nonce is not null)
                {
                    if (displayed is not { IsPartial: false })
                        throw new InvalidOperationException("Сначала обновите документ S-01.");
                    var canPreview = previewView is not null && firstPaintRows > 0 && CanOfferSummaryPrefix(options);
                    using var previewCancel = canPreview ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
                    var previewToken = previewCancel?.Token ?? token;
                    Task<PreparedSummaryProjection>? early = null;
                    // Start the existing formatter once; it never accesses the SQL connection.
                    // A read-only viewport can paint while the same Snapshot loads its write witnesses.
                    (CostSummaryData Data, OwnedSummarySnapshot Owned, SqlWriteFeedCursor Cursor, IReadOnlySet<string> Kinds) scopedData;
                    try
                    {
                        scopedData = SqlFeedSnapshot.RunOwnedSchema32OnWorker(connection, nonce, (conn, tx, ct) =>
                        {
                            var checkpoint = CaptureSummaryRecoveryCheckpoint(conn, tx, ct, displayed, summaryBasis, observed);
                            void StartProjection(CostSummaryData data, CostSummaryAmounts.Snapshot? borrowedAmounts,SummaryRawProjection? raw)
                            {
                                if (checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(displayed)) return;
                                early = Task.Run(() =>
                                {
                                    var exactCache = borrowedAmounts is null ? cache : cache with { Amounts = borrowedAmounts };
                                    var projection = PrepareSummaryProjection(data, options, previewToken, exactCache,
                                        rows => offer.TrySetResult((data, checkpoint.Cursor, rows)), firstPaintRows, openingPicker: true,rawSales:raw);
                                    formatted.TrySetResult(projection);
                                    // A small document or a narrow exact view may never
                                    // fill the streaming prefix; its completed rows can
                                    // still paint before the SQL edit witnesses.
                                    if (HasNativeSummaryOpeningOwner(data) && !offer.Task.IsCompleted)
                                        offer.TrySetResult((data, checkpoint.Cursor, projection.Result.Rows.Take(firstPaintRows).ToArray()));
                                    return projection;
                                }, previewToken);
                            }
                            var owned = ReadScopedSummarySnapshot(conn, tx, nonce, contract, locked, checkpoint, ct,
                                canPreview ? StartProjection : null, retainedTotals, retainedFinancial,ordinaryHint,companyMetadataOwner);
                            if(linkedWarmRetained is not null)
                            {
                                linkedWarmUsed=ReferenceEquals(owned.Financial?.Original.Graph,linkedWarmRetained.Source.Original.Graph);
                                StartupTrace.Mark(linkedWarmUsed?"linked_summary_work_warm_native_roles_exact":"linked_summary_work_warm_native_roles_fallback");
                            }
                            return (owned.Data, Owned: owned, Cursor: checkpoint.Cursor, Kinds: checkpoint.EnabledKinds);
                        }, token);
                    }
                    catch
                    {
                        // Never leave an orphan formatter or publish a queued prefix after SQL failed.
                        previewCancel?.Cancel();
                        if (early is not null)
                            try { await early.ConfigureAwait(false); } catch { /* preserve the original SQL failure */ }
                        throw;
                    }
                    var scopedPrepared = early is null ? null : await early.ConfigureAwait(false);
                    if (scopedPrepared is null || !ReferenceEquals(scopedPrepared.Input.Data, scopedData.Data))
                    {
                        var exactCache = scopedData.Owned.BorrowedAmounts is { } amounts
                            ? cache with { Amounts = amounts } : cache;
                        var raw=scopedData.Owned.OrdinarySales is {} sales
                            ? new SummaryRawProjection(scopedData.Data,scopedData.Data,scopedData.Cursor,sales.Publication):null;
                        scopedPrepared = PrepareSummaryProjection(scopedData.Data,options,token,exactCache,openingPicker:previewView is not null,rawSales:raw,prepareHeaderRefs:true);
                    }
                    return (Data: (CostSummaryData?)scopedData.Data, Revision: expected, Missing: (CostMissingPriceIndex?)scopedPrepared.Missing,
                        Labels: (Dictionary<long, string>?)scopedPrepared.Input.Labels, Search: (CostSummarySearchIndex?)scopedPrepared.Input.Index,
                        Baseline: (CellWriteBaseline?)null, Prepared: (PreparedSummaryProjection?)scopedPrepared,
                        Cursor: (SqlWriteFeedCursor?)scopedData.Cursor, Owned: (OwnedSummarySnapshot?)scopedData.Owned, Kinds: (IReadOnlySet<string>?)scopedData.Kinds);
                }
                using var conn = await SqlServerDatabase.OpenAsync(connection, token).ConfigureAwait(false);
                var before = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(before)) throw new InvalidOperationException("SQL Server не подтвердил ревизию.");
                if (before != expected || CostTabRevisionPolicy.CanReuse(expected, ownRevision, before, force))
                    return (Data: (CostSummaryData?)null, Revision: before, Missing: (CostMissingPriceIndex?)null,
                        Labels: (Dictionary<long, string>?)null, Search: (CostSummarySearchIndex?)null, Baseline: (CellWriteBaseline?)null,
                        Prepared: (PreparedSummaryProjection?)null, Cursor: (SqlWriteFeedCursor?)null, Owned: (OwnedSummarySnapshot?)null, Kinds: (IReadOnlySet<string>?)null);
                var data = CostFinancialSnapshot.CanReuse(conn, contract, cachedSummary, cachedRevision, before)
                    ? cachedSummary! : SqlServerCostSummary.Summary(conn, contract, token);
                var baseline = publishedBaseline ?? SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract, token);
                if (baseline is null || string.IsNullOrWhiteSpace(before) ||
                    before != await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false))
                    throw new InvalidOperationException("Данные изменились во время чтения сводной. Повтори обновление.");
                token.ThrowIfCancellationRequested();
                using var prepare = StartupTrace.Measure("embedded_summary_prepare");
                // Legacy loans have no S-01 cursor. Offer only after the actual
                // revision pair and baseline check on this very connection.
                var prepared = PrepareSummaryProjection(data, options, token, cache,
                    previewView is null ? null : rows => offer.TrySetResult((data, null, rows)),
                    firstPaintRows, openingPicker: previewView is not null);
                formatted.TrySetResult(prepared);
                return (Data: (CostSummaryData?)data, Revision: before, Missing: (CostMissingPriceIndex?)prepared.Missing,
                    Labels: (Dictionary<long, string>?)prepared.Input.Labels, Search: (CostSummarySearchIndex?)prepared.Input.Index,
                    Baseline: (CellWriteBaseline?)baseline, Prepared: (PreparedSummaryProjection?)prepared, Cursor: (SqlWriteFeedCursor?)null, Owned: (OwnedSummarySnapshot?)null, Kinds: (IReadOnlySet<string>?)null);
            }, token);
            pendingRead = read;
            SummaryOpening? opening = null;
            if (firstPaintRows > 0) await Task.WhenAny(offer.Task, read);
            if (previewView is not null && offer.Task.IsCompletedSuccessfully)
            {
                var offered = offer.Task.Result;
                bool Current() => !token.IsCancellationRequested && !read.IsCanceled && !read.IsFaulted &&
                    ReadCurrent() && OpeningContextCurrent(offered.Cursor) && ReferenceEquals(previewView, SummaryView) &&
                    previewView.IsVisible && ReferenceEquals(grid, SummaryGrid) && _costSummaryData is null &&
                    (!read.IsCompletedSuccessfully || ReferenceEquals(read.Result.Data, offered.Data));
                async Task<PreparedSummaryProjection> FullProjection()
                {
                    await Task.WhenAny(formatted.Task, read);
                    return formatted.Task.IsCompletedSuccessfully ? formatted.Task.Result : (await read).Prepared!;
                }
                async Task<IReadOnlyList<SummaryRow>> Full() => (await FullProjection()).Result.Rows;
                if (Current() && grid.ItemsSource is null &&
                    SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options))
                {
                    if (MeasuredBudget() == 0) await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded, token);
                    var budget = MeasuredBudget();
                    if (budget > 0 && Current() && grid.ItemsSource is null &&
                        SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options))
                    {
                        opening = _summaryOpening = new(offered.Data, offered.Cursor);
                        var lease = opening;
                        bool Live() => ReferenceEquals(_summaryOpening, lease) && !lease.ViewChanged && Current();
                        IReadOnlyList<SummaryRow> prefix = offered.Rows;
                        if (budget > prefix.Count) prefix = await Full();
                        if (Live() && grid.ItemsSource is null)
                        {
                            var visibility = previewView.SummaryOpeningTiles.Visibility;
                            previewView.SummaryOpeningTiles.Visibility = Visibility.Hidden;
                            lease.Undo.Push(() => previewView.SummaryOpeningTiles.Visibility = visibility);
                            async Task<IReadOnlyList<SummaryRow>> Complete()
                            {
                                if (!(grid.RowHeight > 0) && Live() && lease.Source is ObservableCollection<SummaryRow> mounted &&
                                    !OpeningGridRows.TryTrimToViewport(grid, mounted, Live) && Live())
                                    ClearSummaryOpening();
                                var prepared = await FullProjection();
                                // The whole financial fold, not the mounted viewport,
                                // is ready before the native edit witnesses and tail.
                                bool SameSource() => lease.Source is not null && ReferenceEquals(grid.ItemsSource, lease.Source) &&
                                    ReferenceEquals(previewView, SummaryView);
                                bool Painting() => Live() && SameSource() &&
                                    ReferenceEquals(prepared.Input.Data, lease.Data) &&
                                    ReferenceEquals(prepared.Result.AmountSnapshot.Data, lease.Data) &&
                                    SummaryOptionsStillCurrent(prepared.RequestedOptions);
                                if (Painting() && SameSummaryProjectionOptions(prepared.RequestedOptions, CaptureSummaryProjectionOptions()))
                                {
                                    HoldSummaryOpeningTiles(previewView, lease, SameSource);
                                    var result = prepared.Result;
                                    if (SummaryFillTiles(result.MCost, result.MSell, result.WCost, result.WSell,
                                        prepared.Input.Data, result.Amounts, result.Filtered,
                                        prepared.Missing.CountAny(CostMissingPrice.MaterialCost),
                                        result.FoldedVisible ?? result.Shown, prepared.Input.Data.Rows.Count,
                                        result.FoldedVisible.HasValue ? result.Shown : null, Painting) && Painting())
                                    {
                                        previewView.SummaryOpeningTiles.Visibility = Visibility.Visible;
                                        StartupTrace.Mark("summary_opening_tiles_bound");
                                    }
                                }
                                return prepared.Result.Rows;
                            }
                            var binding = BindOpeningRows(grid, prefix, Live, lease.Undo, Complete, () => lease.Retain,
                                static rows => new EstimateGridRowUpdates.BatchRows<SummaryRow>(rows), measuredPrefix: budget,
                                mounted: source => lease.Source = source,
                                interacted: () => SupersedeAcceptedColdView("summary", grid));
                            if (Live() && ReferenceEquals(grid.ItemsSource, lease.Source))
                                StartupTrace.Mark("embedded_summary_initial_rows_bound");
                            if (await binding && Live()) lease.Rows = await Full();
                        }
                        if (lease.Rows is null && ReferenceEquals(_summaryOpening, lease) &&
                            !(lease.ViewChanged && lease.Source is not null && ReferenceEquals(grid.ItemsSource, lease.Source) && Current()))
                            ClearSummaryOpening();
                    }
                }
            }
            var snapshot = await read;
            if (!ReadCurrent()) return;
            if (nonce is not null)
            {
                if (!ScopedReadCurrent(snapshot.Cursor)) return;
            }
            else if (!ConfirmCostTabRevision(expected, snapshot.Revision) ||
                previewView is not null && !OpeningContextCurrent(null)) return;
            if (snapshot.Data is null)
            {
                _summaryRevision = snapshot.Revision;
                if (_summarySearchDirty) SummaryRebuild();
                StartupTrace.Mark("embedded_summary_revision_hit");
                return;
            }
            if (opening is not null && ReferenceEquals(opening, _summaryOpening))
            {
                if (!ReferenceEquals(grid.ItemsSource, opening.Source)) return;
                if (!ReferenceEquals(snapshot.Data, opening.Data) || !ReferenceEquals(snapshot.Cursor, opening.Cursor) ||
                    !opening.ViewChanged && !ReferenceEquals(snapshot.Prepared!.Result.Rows, opening.Rows)) ClearSummaryOpening();
            }
            if (previewView is not null)
            {
                var lease = _summaryOpening;
                var source = grid.ItemsSource;
                if (lease is null && source is not null) return;
                bool OwnsView() => ReadCurrent() && OpeningContextCurrent(snapshot.Cursor) && _costSummaryData is null &&
                    ReferenceEquals(grid, SummaryGrid) && ReferenceEquals(previewView, SummaryView) &&
                    ReferenceEquals(lease, _summaryOpening) && ReferenceEquals(source, grid.ItemsSource);
                // Recheck options in this dispatcher turn as well: input can be queued between
                // completion of a worker and resumption of the outer load.
                while (!SameSummaryProjectionOptions(snapshot.Prepared!.RequestedOptions, CaptureSummaryProjectionOptions()))
                {
                    var latest = await PrepareLatestOpeningSummaryAsync(snapshot.Prepared, OwnsView);
                    if (latest is null || !OwnsView()) return;
                    snapshot.Prepared = latest;
                }
                if (!OwnsView()) return;
            }
            var changedColdView = previewView is not null && _summarySearchDirty;
            if(linkedWarmUsed && (linkedWarmRetained is null ||
                !LinkedSummaryWorkWarmSeedCurrent(linkedWarmRetained,document,displayed) ||
                _scopedConfirmedReadback is not null || _saveAwaitingReadback))
            {StartupTrace.Mark("linked_summary_work_warm_publication_refused");return;}
            PublishLoadedSummary(snapshot.Data, snapshot.Prepared!, snapshot.Revision, snapshot.Baseline,
                snapshot.Cursor, nonce is not null ? displayed : null, snapshot.Owned, snapshot.Kinds, identityReadback);
            if (opening is not null && ReferenceEquals(opening, _summaryOpening))
                opening.Retain = _summaryRevision == snapshot.Revision && ReferenceEquals(snapshot.Data, _costSummaryData) &&
                    ReferenceEquals(snapshot.Cursor, _scopedSummaryCursor) && ReferenceEquals(grid.ItemsSource, opening.Source);
            if (changedColdView && ReadCurrent() && _visibleEstimateMode == "summary" && !_summarySearchDirty &&
                ReferenceEquals(snapshot.Data, _costSummaryData) && ReferenceEquals(snapshot.Cursor, _scopedSummaryCursor))
                SetStatus("Сводная: вид обновлён.", false);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // SqlClient can report cancellation as SqlException as well as OCE.
        }
        catch (Exception ex)
        {
            if (CostReadCurrent(request, version, _summaryLoadVersion, contract, connection))
                SetStatus("Сводная: ошибка загрузки — " + ex.Message, true);
        }
        finally
        {
            if (request.IsCurrent)
            {
                request.Dispose(); // release ownership before updating UI state
                _summaryLoading = false;
                ClearSummaryOpening();
                if (nonce is not null) UpdateUndoButtons();
                SummaryUpdateTransferButton();
            }
            // If binding threw or the visit was cancelled, still observe its native/formatter task.
            if (pendingRead is not null)
                try { await pendingRead; } catch { /* the original load/bind error was handled above */ }
        }
    }

    private void SummaryFillSystemFilter()
    {
        if (_costSummaryData is not { } data) return;
        _summarySystemOptions = SummarySystemSelection.PickerSystems(data)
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
                ++_summaryTransportFilterVersion;
                _summarySelectedSystems.Clear();
                _summarySelectedSystems.UnionWith(selected);
                SummarySyncSystemFilter();
                SummaryRefreshExplicitView(forceRebind: !HasGridEdit(SummaryGrid));
                return true;
            });
        popup.Open();
    }

    // ------------------------------------------------------------------ build
    private void SummaryRebuild(bool forceRebind = false, Func<bool, bool>? continuePublication = null)
    {
        CancelSummarySearchProjection();
        _summarySearchDebounce?.Stop();
        if (_costSummaryData is not { } data || SummaryGrid is null) return;
        _summaryProjection.PublishNow(() => SummaryRebuildCurrent(data, forceRebind, continuePublication));
    }

    private void SummaryRebuildCurrent(CostSummaryData data, bool forceRebind, Func<bool, bool>? continuePublication)
    {
        var raw=_summaryPreparedProjection is {} opening && ReferenceEquals(opening.Input.Data,data)
            ? opening.Input.RawSales : CaptureSummaryRawProjection(data);
        if (continuePublication?.Invoke(true) == false || TryPublishPreparedSummary(data, forceRebind, continuePublication)) return;
        var input = CaptureSummaryProjection(data) with {RawSales=raw};
        using var timing = StartupTrace.Measure("embedded_summary_filter_group_format");
        PublishSummaryProjection(input, BuildSummaryProjection(input, CancellationToken.None), forceRebind, continuePublication);
    }

    private void PublishSummaryProjection(SummaryProjectionInput input, SummaryProjection result, bool forceRebind, Func<bool, bool>? continuePublication = null)
    {
        if (continuePublication?.Invoke(true) == false) return;
        _summaryRenderedSearch = null;
        forceRebind |= _summaryReadOnlyShape || _summaryOpening is { ViewChanged: true } interrupted &&
            !ReferenceEquals(interrupted.Rows, result.Rows);
        // Never patch an interrupted prefix one row at a time; capture its *current* selection/scroll
        // and bind the complete latest result once. No transient empty ItemsSource.
        ResetSummaryMoneyDrafts();
        if (continuePublication?.Invoke(true) == false) return;
        _summaryDeferredRows = null;
        _summarySearchDirty = false;
        _summaryPublishedAmounts = result.AmountSnapshot;
        _summaryPublishedKpGroups = result.KpGroups;
        _summaryPublishedKpMembership = result.KpMembership;
        _summaryPublishedKpTemplateCount = result.KpGroups?.Values.Sum(group => (long)group.TemplateCount) ?? 0;
        // Missing-kind choices can change while the missing-price filter is off.
        SummaryUpdateMissingCounts(SummaryMissingSelected().Aggregate(CostMissingPrice.None,
            (mask, key) => mask | SummaryFlag(key)));
        var built = result.Rows;
        object? exactRowsSource=null;
        long exactRowsGeneration=0;
        var headerVisit=_summaryFeedVisit;var headerLoad=_summaryLoadVersion;
        var headerOwner=_scopedCursor;var headerNonce=_scopedReadNonce;
        SummaryReplaceRows(built, forceRebind, continuePublication, directRows:(source,generation)=>
        {exactRowsSource=source;exactRowsGeneration=generation;});
        if (continuePublication?.Invoke(true) == false) return;
        if (_summaryDeferredRows is null) _summaryReadOnlyShape = false;
        SummarySyncViewButtons();
        if (continuePublication?.Invoke(true) == false) return;
        SummaryFillTiles(result.MCost, result.MSell, result.WCost, result.WSell, input.Data, result.Amounts, result.Filtered,
            nNocost: _summaryMissingIndex.CountAny(CostMissingPrice.MaterialCost),
            shownRows: result.FoldedVisible ?? result.Shown, totalRows: input.Data.Rows.Count,
            matchingRows: result.FoldedVisible.HasValue ? result.Shown : null);
        if (_scopedReadNonce is not null && continuePublication?.Invoke(true) != false)
        {
            var baseline=result with {Rows=[],KpGroups=null,KpMembership=null,HeaderRefs=null};
            _summaryAggregateBaseline=baseline;
            // Direct binding or the already verified prefix path owns these
            // precise row references. An in-place presentation patch may
            // retain different objects and intentionally uses the old lookup.
            if(exactRowsSource is not null && exactRowsGeneration==_summaryViewRestoreGeneration &&
                ReferenceEquals(exactRowsSource,SummaryGrid.ItemsSource) && _summaryDeferredRows is null &&
                headerVisit==_summaryFeedVisit && headerLoad==_summaryLoadVersion &&
                ReferenceEquals(headerOwner,_scopedCursor) && headerNonce==_scopedReadNonce &&
                SummaryGrid.Items.SortDescriptions.Count==0 && SummaryGrid.Items.GroupDescriptions?.Count is not >0 &&
                SummaryGrid.Items.Filter is null &&
                ReferenceEquals(result.AmountSnapshot,_summaryPublishedAmounts) &&
                ReferenceEquals(result.AmountSnapshot.Data,_costSummaryData) &&
                ReferenceEquals(result.KpGroups,_summaryPublishedKpGroups) && result.HeaderRefs is {} refs &&
                refs.Count==SummaryGrid.Items.Count)
            {
                BindSummaryHeaders(baseline,exactRowsSource,exactRowsGeneration,refs);
                StartupTrace.Mark("summary_header_index_prepared_bind");
            }
        }
        SummaryUpdateTransferButton();
        if (continuePublication?.Invoke(true) != false && _summaryDeferredRows is null && !_summarySearchDirty &&
            ReferenceEquals(result.AmountSnapshot, _summaryPublishedAmounts) && input.Search == SummarySearch?.Text)
            _summaryRenderedSearch = (input.Search, _summaryViewRestoreGeneration);
    }

    private static string? SummarySelectionKey(SummaryRow row) =>
        SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds);

    private GridViewportOffsets.KeyedView? _summaryPendingView;
    private long _summaryViewRestoreGeneration;

    private static GridViewportOffsets.KeyedView CaptureSummaryView(DataGrid grid) =>
        GridViewportOffsets.KeyedView.Capture(grid, CostViewportKey);

    private void SummaryReplaceRows(List<SummaryRow> built, bool forceRebind = false, Func<bool, bool>? continuePublication = null, bool orderOnly = false,
        Action<object,long>? directRows=null)
    {
        var grid = SummaryGrid;
        var expectedSource = grid.ItemsSource;
        // The detached worker can also publish without an explicit SQL-owner
        // callback. In both paths, an old patch must stop at a replacement
        // collection or an editor opened synchronously by a WPF notification.
        bool ContinueSource() => continuePublication?.Invoke(ReferenceEquals(grid.ItemsSource, expectedSource)) != false &&
            ReferenceEquals(grid.ItemsSource, expectedSource);
        bool ContinuePresentation()
        {
            if (!ContinueSource()) return false;
            if (GridEditInteraction.EditingCellContent(grid) is null) return true;
            if (!orderOnly) _summaryDeferredRows = built;
            return false;
        }
        bool ContinueStructure()
        {
            if (!ContinueSource()) return false;
            if (!HasGridEdit(grid)) return true;
            if (!orderOnly) _summaryDeferredRows = built;
            return false;
        }
        if (!ContinueSource() || orderOnly && !ContinueStructure()) return;
        if (!orderOnly && !HasGridEdit(grid) && TakeAcceptedColdView("summary", grid) is { } loanView)
            _summaryPendingView = loanView;
        if (!forceRebind && !orderOnly && _summaryPendingView is null && _summaryOpening is { } opening &&
            ReferenceEquals(opening.Rows, built) && ReferenceEquals(expectedSource, opening.Source))
        {
            // The shared binder verified every prefix reference and appended this exact list.
            // No reset, re-fit of selection, or loss of a scroll made during the native read.
            TableColumnMenu.RequestSummaryFit(grid);
            if(ContinueSource())directRows?.Invoke(expectedSource!,_summaryViewRestoreGeneration);
            return;
        }
        // Never skip an authoritative replacement or interfere with an active editor.
        if (SummarySnapshotReady && _summaryPendingView is null &&
            grid.ItemsSource is ObservableCollection<SummaryRow> current &&
            grid.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: false, IsAddingNew: false } &&
            SummaryRowSequence.Same(current, built))
            return;

        // The editor can retain its cell after the collection transaction
        // ends. Keep the confirmed snapshot, but defer even in-place row
        // updates until WPF releases the editor (CellEditEnding flush).
        if (!ContinuePresentation()) return;

        var state = _summaryPendingView;
        var source = grid.ItemsSource as ObservableCollection<SummaryRow>;
        var editing = HasGridEdit(grid);
        bool boundExactly=false;
        bool ClearBeforeStructure()
        {
            // WPF's virtualized selection stores row indices. Drop those indices
            // while the old Items collection is still intact, not after a Move/Remove.
            if (!ContinueStructure()) return false;
            grid.UnselectAllCells();
            if (!ContinueStructure()) return false;
            grid.CurrentCell = default;
            return ContinueStructure();
        }

        if (orderOnly && source is EstimateGridRowUpdates.BatchRows<SummaryRow> pending)
        {
            // One reset, even for thousands of reordered rows. The collection, surviving
            // confirmed row references and queue owner remain the same.
            state ??= CaptureSummaryView(grid);
            TableColumnMenu.InvalidateSummaryFit(grid);
            if (!ClearBeforeStructure()) return;
            pending.ReplaceSnapshot(built);
        }
        else if (source is not null && !forceRebind)
        {
            // Stable prices need only the changed displayed rows, not a second
            // full viewport scan after the exact authoritative receipt.
            var patch = SummaryRowSequence.PreparePatch(source, built);
            if (patch.Structural) TableColumnMenu.InvalidateSummaryFit(grid);
            if (patch.Structural && !editing) state ??= CaptureSummaryView(grid);
            List<SummaryRow> dirty=[];
            void Changed(SummaryRow row)
            {
                if(dirty.Count==0)TableColumnMenu.PrepareSummaryWidthPatch(grid);
                dirty.Add(row);
            }
            var presentationOk=orderOnly || patch.ApplyPresentation(ContinuePresentation,patch.Structural?null:Changed);
            if(!patch.Structural && dirty.Count>0 && ContinueSource())TableColumnMenu.QueueSummaryWidthRows(grid,dirty);
            if(!presentationOk)return;
            if (!patch.Structural && _summaryPendingView is null) return;
            if (patch.Structural)
            {
                if (!ContinueStructure()) return;
                // Presentation notifications may have opened/closed an editor
                // or moved selection since the initial plan was captured.
                state ??= CaptureSummaryView(grid);
                if (!ClearBeforeStructure() || !patch.ApplyStructure(source, ContinueStructure)) return;
            }
        }
        else
        {
            if (editing) { _summaryDeferredRows = built; return; }
            if (grid.ItemsSource is not null) state ??= CaptureSummaryView(grid);
            // Explicit sorting changes the order of many live DataGrid items.
            var firstBind = source is null;
            if (!ClearBeforeStructure()) return;
            source = new EstimateGridRowUpdates.BatchRows<SummaryRow>(built);
            expectedSource = source;
            grid.ItemsSource = source;
            if (!ContinueStructure()) return;
            boundExactly=true;
            if (firstBind) TableColumnMenu.RequestSummaryFit(grid);
        }

        if (!ContinueStructure()) return;
        var generation = ++_summaryViewRestoreGeneration;
        if(boundExactly && source is not null)directRows?.Invoke(source,generation);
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
                state.Restore(grid, CostViewportKey, () => IsCurrent() && !HasGridEdit(grid));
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

    private static SummaryRec ToRec(CostSummaryRow r) => new()
    {
        Ids = { r.Id },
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

    private static List<SummaryRec> SortRecs(IEnumerable<SummaryRec> list, string sort)
    {
        if (sort == "kp") return list as List<SummaryRec> ?? list.ToList(); // already in document order
        IEnumerable<SummaryRec> sorted = sort switch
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
    private static void HoldSummaryOpeningTiles(EstimateSummaryPanel view, SummaryOpening opening, Func<bool> sameSource)
    {
        // Match the exact read-only collection's rollback. A replacement
        // authoritative view owns its figures and must never be overwritten.
        TextBlock[] text = [view.SummaryTileMatValue, view.SummaryTileMatDetail,
            view.SummaryTileWorkValue, view.SummaryTileWorkDetail, view.SummaryTileCostValue, view.SummaryTileCostDetail,
            view.SummaryTileSellValue, view.SummaryTileSellDetail, view.SummaryTileMatMarginValue,
            view.SummaryTileWorkMarginValue, view.SummaryNote];
        var heldText = text.Select(block => block.Text).ToArray();
        Border[] tips = [view.SummaryTileMat, view.SummaryTileWork, view.SummaryTileCost, view.SummaryTileSell];
        var heldTips = tips.Select(tile => tile.ToolTip).ToArray();
        var noteVisibility = view.SummaryNote.Visibility;
        opening.Undo.Push(() =>
        {
            if (opening.Retain) return;
            for (var i = 0; i < text.Length && sameSource(); i++) text[i].Text = heldText[i];
            for (var i = 0; i < tips.Length && sameSource(); i++) tips[i].ToolTip = heldTips[i];
            if (sameSource()) view.SummaryNote.Visibility = noteVisibility;
        });
    }

    private bool SummaryFillTiles(decimal mCost, decimal mSell, decimal wCost, decimal wSell,
        CostSummaryData data, CostSummaryAmounts amounts, bool filtered, int nNocost, int shownRows, int totalRows, int? matchingRows = null,
        Func<bool>? publicationCurrent = null,ContractTotals? provisionalContract=null)
    {
        if (publicationCurrent?.Invoke() == false) return false;
        var smrContract = data.SmrContract;
        SummaryTileMatValue.Text = Money.Format(filtered ? mSell : amounts.DocumentMaterialSell);
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileMatDetail.Text = "Закупка: " + Money.Format(mCost);
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileMat.ToolTip = $"Маржа на материалах: {Money.Format(filtered ? mSell - mCost : amounts.MaterialMargin)}";
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileWorkValue.Text = Money.Format(wSell);
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileWorkDetail.Text = $"Закупка: {Money.Format(wCost)}\nСМР по смете: {Money.Format(smrContract)}\nРазница: {Money.Format(smrContract - wSell)}";
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileWork.ToolTip = $"Маржа на работах: {Money.Format(wSell - wCost)}\n" +
            $"СМР по договору (платит заказчик): {Money.Format(smrContract)}";
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileCostValue.Text = Money.Format(filtered ? mCost + wCost : amounts.TotalCost);
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileSellValue.Text = Money.Format(filtered ? mSell + wSell : amounts.DocumentSell);
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryView!.SummaryTileCost.ToolTip = filtered ? "Себестоимость позиций по фильтру" :
            $"Материалы + СМР + отдельные статьи: {Money.Format(amounts.OtherCost)}";
        if (publicationCurrent?.Invoke() == false) return false;
        var finalDiscount=provisionalContract is null ? ConfirmedSummaryFinalDiscount(data,filtered) : null;
        if(provisionalContract is null)
        {
            var tooltip=filtered ? "Продажа позиций по фильтру" :
                $"Сумма статей документа до добавления НДС сверху и скидки; отдельные статьи: {Money.Format(amounts.OtherSell)}\n" +
                $"Общая маржа: {Money.Format(amounts.Margin)}";
            if(finalDiscount is {} payable)
                tooltip+=$"\nК оплате {Money.Format(payable.Total)} ₽, НДС {Money.Format(payable.Vat)} ₽, скидка {Money.Format(payable.DiscountAmount)} ₽.";
            SummaryView!.SummaryTileSell.ToolTip=tooltip;
        }
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryView!.SummaryTileCostDetail.Text = filtered ? "По фильтру, без общих расходов" : "Все статьи, как во вкладке «Итоги»";
        if (publicationCurrent?.Invoke() == false) return false;
        if(provisionalContract is null)SummaryView.SummaryTileSellDetail.Text = finalDiscount is {} payableDetail
            ? $"К оплате: {Money.Format(payableDetail.Total)} ₽" : filtered ? "По позициям фильтра" : "Сумма статей, до НДС сверху и скидки";
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryTileMatMarginValue.Text = Money.Format(filtered ? mSell - mCost : amounts.MaterialMargin);
        if (publicationCurrent?.Invoke() == false) return false;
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
        var what = matchingRows is int matches && (filtered || matches != shownRows)
            ? $"Под фильтр подходит: {matches} поз. из {totalRows}; сейчас в таблице: {shownRows}. "
            : filtered
            ? $"Показано по фильтру: {shownRows} поз. из {totalRows}; транспорт и прочие затраты не входят. "
            : "";
        var text = (what + (notes.Count > 0 ? "⚠ Неполно: " + string.Join("; ", notes) : "")).Trim();
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryNote.Text = text;
        if (publicationCurrent?.Invoke() == false) return false;
        SummaryNote.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // A provisional frame owns the final sell text/tooltip. Do not bind
        // the normal label just to overwrite it in the same owner turn.
        if(provisionalContract is {} contract)PaintSummaryContractPreview(contract,publicationCurrent);
        return publicationCurrent?.Invoke() != false;
    }

    // Refresh only the filter caption and the currently open menu. No grid rebuild.
    private void SummaryUpdateMissingCounts(CostMissingPrice missingMask)
    {
        var display = _summaryDisplayMissing ?? _summaryMissingIndex;
        var chosen = SummaryMissingSelected();
        // счётчики пропусков в меню (cost_summary_view._count_missing)
        foreach (var item in _summaryMissingItems)
        {
            var key = (string)item.Tag!;
            var count = display.CountAny(SummaryFlag(key));
            item.Header = $"{SummaryMissingKinds.First(k => k.Key == key).Text}: {count}";
        }
        int missingCount = display.CountAny(missingMask);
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
        if (_detached) return;
        ++_summaryTransportFilterVersion;
        if (ReprojectAcceptedColdTarget("summary")) return;
        if (DeferColdSummaryView() || _costSummaryData is not { } data) return;
        // Preserve the command-owner fence above, including A→B→A. Skip only a
        // clean, already displayed equivalent filter; never cancel or bless pending work.
        if (_summaryRenderedSearch is { } rendered && rendered.View == _summaryViewRestoreGeneration &&
            GridSearchQuery.EquivalentQueries(rendered.Query, SummarySearch.Text) && SummarySnapshotReady &&
            ReferenceEquals(data, _summaryPublishedAmounts?.Data) && !_scopedWritePending && !_summaryCellWorkerActive &&
            !_summaryDocumentReadbackPending && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
            _summaryDeferredRows is null && _summaryPendingView is null && SummaryGrid is { ItemsSource: not null } grid &&
            CanPrepareCostViewInBackground("summary", _summaryLoading, _summaryBusy, HasGridEdit(grid)) &&
            GridEditInteraction.EditingCellContent(grid) is null) return;
        CancelSummarySearchProjection();
        _summarySearchDirty = true;
        _summarySearchSystems.UpdateQuery(SummarySearch.Text);
        _summarySearchSuppliers.UpdateQuery(SummarySearch.Text);
        SummaryUpdateTransferButton();
        if (_visibleEstimateMode != "summary") return;
        _summarySearchDebounce ??= GridSearchDebounce.Create(
            RequestSummarySearchProjection,
            () => !_detached && _visibleEstimateMode == "summary",
            () => _summaryLoading || _summaryBusy || HasGridEdit(SummaryGrid));
        _summarySearchDebounce.Schedule(SummarySearch.Text);
    }

    internal void SummaryMissing_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = SummaryMissingToggle?.IsChecked == true;
        if (_summaryMissingOn == enabled) return;
        ++_summaryTransportFilterVersion;
        _summaryMissingOn = enabled;
        SummaryRefreshExplicitView(forceRebind: !HasGridEdit(SummaryGrid));
    }

    internal void SummaryMissingMenu_Click(object sender, RoutedEventArgs e)
    {
        if (SummaryMissingChrome is null) return;
        if (_costSummaryData is { } data) EnsureSummaryIndices(data);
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
                Header = $"{text}: {(_summaryDisplayMissing ?? _summaryMissingIndex).CountAny(SummaryFlag(key))}", IsCheckable = true, StaysOpenOnClick = true, Tag = key,
                IsChecked = _summaryMissingChecked.Contains(key),
            };
            item.Click += (_, _) =>
            {
                var changed = item.IsChecked
                    ? _summaryMissingChecked.Add(key) : _summaryMissingChecked.Remove(key);
                if (!changed) return;
                _summaryTransportFilterVersion += _summaryMissingOn ? 1 : 0;
                if (_summaryMissingOn) SummaryRefreshExplicitView(forceRebind: !HasGridEdit(SummaryGrid));
                else
                {
                    if (_costSummaryData is { } current) EnsureSummaryIndices(current);
                    SummaryUpdateMissingCounts(_summaryMissingChecked.Aggregate(
                        CostMissingPrice.None, (mask, kind) => mask | SummaryFlag(kind)));
                }
            };
            menu.Items.Add(item);
            menuItems.Add(item);
        }
        menu.IsOpen = true;
    }

    internal void SummaryGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var modes = new (string Key, string Title)[]
        {
            ("kp", "Как в КП (по системам)"),
            ("same", "Одинаковые вместе"),
            ("sup", "По поставщику"),
        };
        var contract = _contractId;
        GridSortMenu.ShowGrouping(button, modes, _summaryMode,
            () => !_detached && _contractId == contract && _visibleEstimateMode == "summary",
            key =>
            {
                if ((_summaryMode == key && !_summarySearchDirty) || !SummaryViewChangeAllowed()) return;
                _summaryMode = key;
                SummaryRefreshExplicitView();
            });
    }

    private bool SummaryViewChangeAllowed()
    {
        if (HasGridEdit(SummaryGrid))
        {
            SetStatus("Завершите редактирование ячейки перед изменением вида сводной.", true);
            return false;
        }
        // Sorting/grouping an exact mounted cold prefix is a view choice,
        // never a write. The existing deferred cold worker owns its result.
        if (_summaryLoading && !_summaryBusy && _costSummaryData is null && !_detached &&
            _visibleEstimateMode == "summary" && _summaryOpening is { Source: not null } opening &&
            ReferenceEquals(opening.Source, SummaryGrid.ItemsSource)) return true;
        if (CanChangeAcceptedColdView("summary")) return true;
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
        var sorts = new (string Key, string Title)[]
        {
            ("kp", "Как в КП"),
            ("name", "По названию"),
            ("sell", "По рознице — дорогие сверху"),
            ("cost", "По закупу — дорогие сверху"),
            ("margin", "По марже — больше сверху"),
            ("pct", "По марже, % — меньше сверху"),
        };
        var contract = _contractId;
        GridSortMenu.Show(button, sorts, _summarySort, "kp",
            () => !_detached && _contractId == contract && _visibleEstimateMode == "summary",
            key =>
            {
                if (!SummaryViewChangeAllowed()) return;
                _summarySort = key;
                SummaryRefreshExplicitView();
            });
    }

    internal void SummaryResetView_Click(object sender, RoutedEventArgs e)
    {
        if (_summaryMode == "kp" && _summarySort == "kp" && !_summarySearchDirty) return;
        if (!SummaryViewChangeAllowed()) return;
        _summaryMode = "kp";
        _summarySort = "kp";
        SummaryRefreshExplicitView();
    }

    // Beyond the visible screen on a settled S-01 document, reuse the detached search projection.
    // Keep desired mode/sort on UI so a newer search or readback sees the latest
    // choice. Dirty state blocks edits/exports against the old visible rows.
    private void SummaryRefreshExplicitView(bool forceRebind = true)
    {
        if (ReprojectAcceptedColdTarget("summary")) return;
        if (DeferColdSummaryView()) return;
        if (_costSummaryData is { } data && SummaryGrid is { } grid &&
            (_scopedReadNonce is null ? data.Rows.Count >= BackgroundSearchRowThreshold :
                data.Rows.Count > EstimateRowViewIndex.OpeningViewportRowBudget(grid.ActualHeight, chrome: 38)) &&
            !_summaryCellWorkerActive && !_summaryProjection.IsPending &&
            !string.IsNullOrWhiteSpace(_summaryRevision) && _summaryRevision == _serverRevision &&
            CanPrepareCostViewInBackground("summary", _summaryLoading, _summaryBusy, HasGridEdit(SummaryGrid)))
        {
            _summarySearchDirty = true;
            SummarySyncViewButtons();
            SummaryUpdateTransferButton();
            RequestSummarySearchProjection(explicitView: true);
            return;
        }
        // Small documents, live editors and optimistic FIFO/readback keep
        // their previous immediate projection and deferred-structure policy.
        SummaryRebuild(forceRebind);
    }

    // ------------------------------------------------------------------ collapse
    internal void SummaryToggleSystem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SummaryRow row } || !row.CanCollapseSystem) return;
        if (HasGridEdit(SummaryGrid) || _detached || _visibleEstimateMode != "summary" ||
            SummaryGrid.Items.Contains(row) != true) return;
        _summarySearchSystems.UpdateQuery(SummarySearch.Text);
        _summarySearchSuppliers.UpdateQuery(SummarySearch.Text);
        if (row.SupplierGroupKey is { } supplierKey)
            _summarySearchSuppliers.Toggle(supplierKey, _collapsedSummarySuppliers);
        else
            _summarySearchSystems.Toggle(row.SystemId, _collapsedSummarySystems);
        SummaryRefreshExplicitView();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ editing
    /// <summary>Имя колонки «Сводной» — из SortMemberPath (шапка — визуальный объект).</summary>
    private static string SummaryColumnKey(DataGridColumn column) => column.SortMemberPath ?? "";

    private bool _summarySupplierDialogOpen;

    private bool SummaryWriteReady => _scopedReadNonce is null && _visibleEstimateMode == "summary" &&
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
        var scoped = _scopedReadNonce is not null;
        // S-01 retains the exact transfer capability; a changed source is captured only when used.
        var supported = scoped || SummaryPilotWritable();
        button.IsEnabled = supported && _estimate is { Locked: false } estimate &&
            (scoped ? ScopedSummaryTransferReady(estimate) : SummaryWriteReady && !_summaryCellWorkerActive);
        button.ToolTip = !supported
            ? "Запись разрешена только в тестовой базе GmcSmetaPilot_*."
            : _estimate?.Locked != false
                ? "Смета подписана и заблокирована."
                : button.IsEnabled
                    ? "Перенести розницу СМР из «Сводной» в системы сметы."
                    : "Сводная загружается, устарела или занята другой операцией. Повторите после обновления.";
    }

    // Numeric originals and financial rows belong to the same owned Snapshot.
    // The estimate owner remains responsible for FIFO and publication lifetime.
    private static string? ScopedSummaryNumericField(string column) => column switch
    {
        "qty" => "qty", "m_ucost" => "purchase_price", "m_uprice" => "price",
        "w_ucost" => "work_cost", "w_usell" or "markup" => "work_sell", _ => null
    };

    private static bool IsScopedSummaryRate(string column) =>
        column is "m_ucost" or "m_uprice" or "w_ucost" or "w_usell";

    private bool ScopedSummaryInputReady(EstimateDocument estimate) =>
        _visibleEstimateMode == "summary" && SummarySnapshotReady && ScopedEstimateReady(estimate) &&
        !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
        _scopedSummaryCursor is not null;

    private bool ScopedSummaryUnfiltered => SummarySearch is {} search && !_summaryMissingOn &&
        _summarySelectedSystems.Count == 0 && string.IsNullOrWhiteSpace(search.Text);

    private bool ScopedSummaryHasNumber(long id, string field, SqlWriteFeedCursor summary, ScopedCells originals) =>
        originals.Numbers.TryGetValue((id, field), out var number) &&
        number.Identity.ProtocolEpoch == summary.ProtocolEpoch;

    private string? SingleSummaryWorkSupplier(SummaryRow row, string column) =>
        row.HasKids || row.IsTransport || row.SupplierMixed || row.SupplierGroupKey is not null ? null :
        SummaryCommandPolicy.SingleRowWorkSupplier(_summaryMode, row.Kind, column, row.PositionId, row.MemberIds, row.SupplierRaw);

    private IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? ScopedSummarySupplierWorkMembers(
        SummaryRow row, string column, ScopedCells originals)
    {
        var supplier = _summaryMode == "sup" && row.Kind == "system" ? row.SupplierGroupKey : SingleSummaryWorkSupplier(row, column);
        if (column is not ("w_ucost" or "w_usell" or "markup") || supplier is null) return null;
        return BuildSummarySupplierWorkMembers(SummaryRecs, row.MemberIds, column, originals, supplier);
    }

    // Pricing owns the native supplier membership of this exact Summary
    // opening, not the optional supplier-picker witness (which excludes
    // some work-named rows). Position names do not select a supplier.
    private static IReadOnlyDictionary<long, SqlCostGroupOriginal.SummarySupplierMember>? BuildSummarySupplierWorkMembers(
        IReadOnlyList<CostSummaryRow> summaryRows, long[] memberIds, string column, ScopedCells originals,string supplier)
    {
        const int limit=SqlPurchasePriceKeyCommand.MaxOwnedPositions;
        if(column is not ("w_ucost" or "w_usell" or "markup") || ScopedSummaryNumericField(column) is not {} field ||
            memberIds.Length is <1 or >limit || !originals.Numbers.TryGetValue((memberIds[0],field),out var first))return null;
        var entries = (CostViewGroups.SummarySupplier.Existing(summaryRows, supplier) ??
            summaryRows.Where(entry => string.Equals(entry.Supplier, supplier, StringComparison.Ordinal)))
            .Take(limit + 1).ToArray();
        if (entries.Length is <1 or >limit) return null;
        var full = new Dictionary<long, SqlCostGroupOriginal.SummarySupplierMember>(entries.Length);
        foreach (var entry in entries)
        {
            if(entry.Kids || !entry.ProcurementIdentityKnown || entry.NativeProcurementId is <=0 ||
                entry.NativeCostValues is not {SupplierKnown:true} native ||
                (supplier.Length==0 ? native.SupplierId is not null : entry.NativeProcurementId is not >0 || native.SupplierId is not >0) ||
                !originals.Numbers.TryGetValue((entry.Id,field),out var number) ||
                number.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
                number.ContractId!=first.ContractId || number.Identity.ObjectId!=first.Identity.ObjectId ||
                number.Identity.ProtocolEpoch!=first.Identity.ProtocolEpoch || number.Identity.NumericOwner!=first.Identity.NumericOwner ||
                number.Identity.SystemId!=entry.SystemId || SqlPositionNumericPolicy.Column(number.Field)!=field ||
                !native.MatchesBefore(field,number.Value) || number.FormulaEvidence.Value is not null ||
                !full.TryAdd(entry.Id,new(entry.NativeProcurementId,native.SupplierId)))return null;
            if(column=="markup" && (!originals.Numbers.TryGetValue((entry.Id,"work_cost"),out var cost) ||
                cost.Field!=SqlPositionNumericField.WorkCost || cost.FormulaEvidence.Value is not null ||
                !SqlPlainPositionRead.SameIdentity(number.Identity,cost.Identity) || !native.MatchesBefore("work_cost",cost.Value)))return null;
        }
        return full.Values.Select(member=>member.SupplierId).Distinct().Count()==1 &&
            full.Values.Where(member=>member.ProcurementId.HasValue).GroupBy(member=>member.ProcurementId).All(g=>g.Count()==1) &&
            memberIds.Distinct().Count()==memberIds.Length && memberIds.All(full.ContainsKey)?full:null;
    }

    private static bool IsScopedSummarySupplierRateHeader(SummaryRow row,string column) =>
        row.Kind=="system" && row.SupplierGroupKey is not null && column is ("w_ucost" or "w_usell" or "markup");

    private static bool IsScopedSummarySupplierMarkup(SummaryRow row, string column) =>
        column == "markup" && row.Kind == "system" && row.SupplierGroupKey is { Length: > 0 };

    // The ordinary native projection intentionally excludes some company-linked
    // and procurement-backed rows. In row mode the financial snapshot still
    // owns the exact price and its formula, not a projected group total.
    private ScopedFinancialBasis? ScopedSummarySingleSaleBasis(SummaryRow row, string column,
        EstimateDocument estimate)
    {
        if (column != "m_uprice" || _summaryMode != "kp" || estimate.Locked ||
            row.Kind != "pos" || row.IsTransport || row.HasKids ||
            row.SupplierGroupKey is not null || row.PositionId <= 0 ||
            row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId ||
            !ScopedSummaryInputReady(estimate) ||
            _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            _scopedSummaryNumbers?.Numbers.GetValueOrDefault((row.PositionId,"price")) is {GroupMaterialPriceOnly:false} ||
            _scopedSummaryFinancial is not { } basis || !FinancialBasisCurrent(basis, cursor) ||
            basis.Original.Identity is not { Kind: "kp", Locked: false, StageOf: null } ||
            !SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, row.PositionId, "price", out _, out _))
            return null;

        var cells = basis.Original.Graph.Cells;
        bool Exact(string field, object? value) =>
            cells.TryGetValue(new(SqlWriteEntity.Position, row.PositionId, field), out var native) &&
            native.MatchesNative(value);
        return Exact("parent_id", null) && Exact("stage_src", null) && Exact("out_of_kp", false) &&
            Exact("system_id", row.SystemId) ? basis : null;
    }

    private SqlMaterialMarkupOriginal? ScopedSummarySinglePlanOriginal(
        SummaryRow row, string column, EstimateDocument estimate)
    {
        if (column != "m_ucost" || _summaryMode != "kp" || estimate.Locked ||
            row.Kind != "pos" || row.IsTransport || row.IsFact || row.HasKids ||
            row.SupplierGroupKey is not null || row.PositionId <= 0 ||
            row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId ||
            !ScopedSummaryInputReady(estimate) ||
            _scopedSummaryNumbers?.Numbers.GetValueOrDefault((row.PositionId,"purchase_price")) is {GroupMaterialPriceOnly:false} ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            _scopedSummaryPlans is not { } plans || !plans.TryGetValue(row.PositionId, out var operand) ||
            _scopedSummaryFinancial is not { } basis || !FinancialBasisCurrent(basis, _scopedSummaryCursor) ||
            operand.Fact.Value is not null || operand.Plan.Identity.SystemId != row.SystemId ||
            !string.Equals(operand.Plan.Identity.Name.Value as string ?? "", row.Name, StringComparison.Ordinal) ||
            !string.Equals(operand.Plan.Identity.Unit.Value as string ?? "", row.Unit, StringComparison.Ordinal) ||
            !(SqlFinancialGraphCommand.SupportsMaterialsPlannedPurchase(basis.Original, operand) ||
                SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(basis.Original,operand)) ||
            !string.Equals(row.CostUnitRaw, SummaryMoneyDisplay.Unit(
                SummaryPlanDisplay(operand.Plan.Price), false, false).Raw, StringComparison.Ordinal))
            return null;
        return operand;
    }

    private ScopedFinancialBasis? ScopedSummarySingleWorkBasis(SummaryRow row, string column, EstimateDocument estimate)
    {
        if (column is not ("w_ucost" or "w_usell") || _summaryMode != "kp" || estimate.Locked ||
            row.Kind != "pos" || row.IsTransport || row.HasKids || row.MemberIds is not [var id] ||
            id != row.PositionId || !ScopedSummaryInputReady(estimate) ||
            _scopedSummaryFinancial is not { } basis || !FinancialBasisCurrent(basis, _scopedSummaryCursor) ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id, ScopedSummaryNumericField(column)!)) == true ||
            !SqlFinancialGraphCommand.SupportsSummaryWork(basis.Original, id, ScopedSummaryNumericField(column)!)) return null;
        var cells = basis.Original.Graph.Cells;
        bool Match(string field, object? value) => cells.TryGetValue(new(SqlWriteEntity.Position, id, field), out var native) &&
            native.MatchesNative(value);
        return Match("system_id", row.SystemId) && Match("name", row.Name) && Match("unit", row.Unit) ? basis : null;
    }

    // A supplier heading is a selector; an indented physical row is not. Reuse the
    // existing published absence witness instead of inferring ownership from a blank caption.
    private SqlServerCostSummary.SummarySupplierWitness? SummarySupplierScalarLeaf(SummaryRow row, string column)
    {
        if (_summaryMode != "sup" || column is not ("qty" or "m_uprice" or "m_ucost") ||
            _scopedSummarySuppliers?.GetValueOrDefault(row.PositionId) is not { CatalogId: null, Source.Length: 0 } witness ||
            witness.ObjectId != _objectId || !SummarySupplierLeafMode("sup", SummarySupplierSelectionDocument, row, witness) ||
            _scopedSummaryNumbers?.Numbers.GetValueOrDefault((row.PositionId, ScopedSummaryNumericField(column)!)) is not { } native ||
            native.GroupMaterialPriceOnly ||
            native.Identity.ContractId != _contractId || native.Identity.ObjectId != witness.ObjectId ||
            native.Identity.SystemId != witness.SystemId || native.Identity.PositionId != row.PositionId ||
            native.Identity.ParentId is not null || native.Identity.ComponentNumeric ||
            !native.Identity.Form.MatchesNative(witness.Form) || !native.Identity.CatalogId.MatchesNative(witness.CatalogId) ||
            !native.Identity.Name.MatchesNative(witness.PositionName) || !native.Identity.Unit.MatchesNative(witness.Unit)) return null;
        return witness;
    }

    // A view change may transfer display values, never a writer's original. Both
    // directions require the same two native plain cells and empty procurement.
    private bool SameSummarySalePeer(EstimateRow row,ScopedCellBurst burst,ScopedCells? numbers,ScopedCells cells)
    {
        if(_summaryMode!="kp" || !ReferenceEquals(_scopedSummaryOwner,burst.Cursor) ||
            _scopedSummarySuppliers?.GetValueOrDefault(row.Id) is not {} peer || !VacantSummarySupplier(peer) ||
            EstimateStatistics.IsWorkName(row.Name) || peer.SystemId!=row.SystemId || peer.ObjectId!=_objectId ||
            peer.PositionName!=row.Name || peer.Unit!=row.Unit) return false;
        return Same("price") && Same("qty");
        bool Same(string field) => numbers?.Numbers.GetValueOrDefault((row.Id,field)) is {} cost &&
            cells.Numbers.GetValueOrDefault((row.Id,field)) is {} kp && cost.Identity.ProtocolEpoch==burst.Cursor.ProtocolEpoch &&
            SqlPlainPositionRead.SameIdentity(cost.Identity,kp.Identity) && cost.FormulaEvidence.Value is null && cost.Value.Equals(kp.Value);
    }

    private static bool SummarySaleLineMatches(SummaryRow row,EstimateRow native) =>
        row.PositionId==native.Id && row.Name==native.Name && row.Unit==native.Unit && row.SystemId==native.SystemId &&
        row.QtyRaw==NumberText.QtyText(native.Qty) && row.PriceUnitRaw==SummaryMoneyDisplay.Unit(native.Price,false,true).Raw;

    // Only independent native root scalars share the estimate FIFO. Financial
    // graphs, grouped rows and a second edit of the same target retain their fence.
    // A confirmed planning price owns only its work field, not the entire
    // position. The mounted exact drafts can be combined by the same
    // PrepareSummaryBurstPrice proof used while the first writer is running.
    // This is only an editor offer. Commit still requires the actual two
    // intents, disjoint domain scopes, native ACKs and the canonical joint paint.
    private bool ConfirmedSummaryWorkOtherColumn(ScopedCellBurst burst, SummaryRow row, string column)
    {
        if (burst.Arrival is not null || _summaryMode != "kp" || !ScopedSummaryUnfiltered ||
            row is not { Kind:"pos", IsFact:false, IsWork:false, IsTransport:false, HasKids:false, SupplierGroupKey:null } ||
            row.MemberIds is not [var id] || id != row.PositionId ||
            column is not ("w_ucost" or "w_usell" or "m_uprice") ||
            ScopedSummaryNumericField(column) is not {} field ||
            _scopedSummaryNumbers?.Numbers.GetValueOrDefault((id,field)) is not {FormulaEvidence.Value:null} source ||
            _scopedSummarySuppliers?.GetValueOrDefault(id) is not {} supplier || !VacantSummarySupplier(supplier) ||
            _summaryAggregateBaseline is not {} baseline || !ReferenceEquals(baseline.AmountSnapshot.Data,_costSummaryData) ||
            !GridSelectionScope.IsCurrentRow(SummaryGrid,row)) return false;
        int matched=0;
        foreach (var item in burst.Accepted)
        {
            if (item.Id != id) continue;
            if (++matched>2 || item.Field==field || item.Field is not ("work_cost" or "work_sell") ||
                item.PricePreview is null || item.Command.Adapter is not SqlPurchasePriceKeyCommand
                    {RequiresOwnedSummaryWorkJournalProof:true,IsIndependentLiteralPrice:true} ||
                !ExactInputReceipt(burst,item) ||
                !_summaryMoneyDrafts.TryGetValue(item.Command.Intent.OperationId,out var draft) || !draft.Complete ||
                !ReferenceEquals(draft.PriceOwner,row) || !ReferenceEquals(draft.Inputs,item.Command.Intent.Changes) ||
                !_scopedSummaryNumbers.Numbers.TryGetValue((id,item.Field),out var prior) ||
                !SqlPlainPositionRead.SameIdentity(prior.Identity,source.Identity)) return false;
        }
        return matched>0;
    }

    // A company planning rate belongs to the physical root, not its existing
    // procurement. The work-only native reader already attests independence.
    // Use this positive exact mounted witness instead of inferring a vacant
    // purchase-price key (or treating the supplier caption as an owner).
    private CostSummaryRow? CurrentCompanyWorkRoot(SummaryRow row,string field)
    {
        if(field is not ("work_cost" or "work_sell") || _summaryMode!="kp" || _summarySort!="kp" ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not >0 || _estimate is not {SmrMode:"sum"} ||
            row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]} ||
            row.PositionId!=id || id<=0 || _scopedCursor is not {IsPartial:false} floor ||
            _scopedSummaryCursor is not {IsPartial:false} cursor || !cursor.IsSameCompletedCheckpoint(floor) ||
            !ReferenceEquals(_scopedSummaryOwner,floor) || !ReferenceEquals(_summaryFeedBasis,cursor) ||
            _summaryFeedObserved?.IsCompletedContinuationOf(cursor)!=true ||
            _scopedSummaryFinancial is not {} financial || !FinancialBasisCurrent(financial,cursor) ||
            financial.Original.FixtureNonce!=_scopedReadNonce || !ReferenceEquals(_scopedIdentityCursor,floor) ||
            _scopedEstimateIdentity is not {} identity || identity.Owner!=financial.Original.Identity ||
            _scopedStructureIdentity!=identity.Owner || identity.Owner.CompanyId!=_doc.CompanyId ||
            !SqlNoteWriteBaseline.IsIndependentNumericOwner(identity.Owner) ||
            !identity.Rows.TryGetValue(id,out var root) || root is not {Parent:null,StageSource:null,Outside:false} ||
            root.Manual.Value is not null || SqlEstimateIdentityOriginal.Summary(root) || identity.HasChildren(id) ||
            _scopedSummaryNumbers is not {} numbers || !numbers.Numbers.TryGetValue((id,"work_cost"),out var cost) ||
            !numbers.Numbers.TryGetValue((id,"work_sell"),out var sell) ||
            cost.Identity is not {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} ||
            cost.Identity.NumericOwner!=identity.Owner || !SqlPlainPositionRead.SameIdentity(cost.Identity,sell.Identity) ||
            cost.Identity.ContractId!=_contractId || cost.Identity.ObjectId!=_objectId || cost.Identity.SystemId!=root.System ||
            cost.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || !cost.Identity.Name.Equals(root.Name) ||
            !cost.Identity.Unit.Equals(root.Unit) || !cost.Identity.CatalogId.Equals(root.Catalog) ||
            cost.FormulaEvidence.Value is not null || sell.FormulaEvidence.Value is not null ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,NativeCostValues:{} raw,Fact:false,FactPrice:null,Kids:false,Work:false} ||
            _scopedSummarySuppliers?.GetValueOrDefault(id) is not {ProcurementId:>0,SupplierId:>0,SupplierName:{Length:>0},NativeInvoiceFact:null} supplier ||
            !supplier.MatchesPublishedRow(native) || supplier.ObjectId!=_objectId || supplier.SystemId!=root.System ||
            !cost.Identity.CatalogId.MatchesNative(supplier.CatalogId) || !cost.Identity.Form.MatchesNative(supplier.Form) ||
            row.SystemId!=native.SystemId || row.Name!=native.Name || row.Unit!=native.Unit || row.SupplierRaw!=native.Supplier ||
            !raw.MatchesBefore("work_cost",cost.Value) || !raw.MatchesBefore("work_sell",sell.Value) ||
            row.WorkCostRaw!=SummaryMoneyDisplay.Unit(native.UWcost,false,false).Raw ||
            row.WorkSellRaw!=SummaryMoneyDisplay.Unit(native.UWsell,false,false).Raw)return null;
        // A pure selected system retains the same physical native root. Its
        // current complete indexed group is required, not the filtered caption.
        if(!ScopedSummaryUnfiltered && (!SummaryRowMounted(row) ||
            CurrentCompanyWorkFilteredGroup(row.SystemId)?.Contains(native)!=true))return null;
        var graph=financial.Original.Graph.Cells;
        return graph.TryGetValue(new(SqlWriteEntity.Position,id,"work_cost"),out var graphCost) && graphCost.Equals(cost.Value) &&
            graph.TryGetValue(new(SqlWriteEntity.Position,id,"work_sell"),out var graphSell) && graphSell.Equals(sell.Value) ? native:null;
    }

    // Both ordinary and company rows put the same canonical display image on
    // the existing work-rate prefix. This is display evidence only.
    private bool SummaryWorkDisplayOwnerCurrent(SummaryRow row,string field,CostSummaryRow post) =>
        SummarySupplierSelectionDocument ? ScopedSummaryUnfiltered && post.NativeProcurementId is null :
        CurrentCompanyWorkRoot(row,field) is {} before && post.NativeProcurementId==before.NativeProcurementId &&
        post.Supplier==before.Supplier && post.Id==before.Id && post.SystemId==before.SystemId;

    private bool SummaryBurstScalarReady(SummaryRow row, string column, bool resumingRead = false) =>
        SummaryBurstScalarReadyCore(row,column,resumingRead,null);

    private bool SummaryBurstScalarReadyCore(SummaryRow row,string column,bool resumingRead,ScopedCellBurst? returnedScalar)
    {
        if(_scopedCellBurst?.SummaryGroupLane is not null)return false;
        if(!resumingRead && _scopedCellBurst is {} noteBurst &&
            CrossTabNoteEditor(noteBurst,row,row.PositionId,ScopedSummaryNumericField(column),"summary") is not null)return true;
        if(_scopedCellBurst?.CrossNotesJoined==true)return false;
        if (_scopedCellBurst?.FinancialRootBasis is not null)
            return _estimate is { } financialEstimate && SummaryFinancialRoot(row,column,financialEstimate) is not null;
        if (_scopedCellBurst?.LinkedQuantities is not null)
            return !resumingRead && _estimate is {} linkedEstimate && CaptureSummaryLinkedQuantity(row,column,linkedEstimate) is not null;
        if (_scopedCellBurst?.CompanyRows is not null)
            return !resumingRead && _estimate is { } estimate && ScopedSummaryCompanyQuantityBasis(row, column, estimate) is not null;
        // A confirmed but unpublished read can be relinquished only for an exact new row
        // of this same burst. This preflight alone never authorizes editing or enqueue.
        if (resumingRead && (_scopedCellBurst is not { Running: false, CostTabOwner: not null } previous ||
            previous.Arrival is not null && column is not ("m_uprice" or "qty") ||
            !(previous.CostTabOwner() || ReferenceEquals(previous,returnedScalar) &&
                previous.CostTabReadOwner?.Invoke()==true || previous.Accepted is [{Command.Adapter:SqlMaterialSupplierCreateCommand {IsKnownFirstSummaryRoot:true}}] &&
                previous.CostTabReadOwner?.Invoke()==true) ||
            previous.Accepted.Any(c => c.Id == row.PositionId) && !ConfirmedSummaryWorkOtherColumn(previous,row,column) &&
            !(column is ("name" or "unit") && _scopedEstimateIdentity is {} mixed && ConfirmedRootNumbersBeforeText(previous,mixed,row.PositionId,"summary")) &&
            !ConfirmedRootTextsBeforeNumber(previous,row.PositionId,ScopedSummaryNumericField(column),"summary"))) return false;
        var displayCurrent = resumingRead ? SummaryDisplayOwnerCurrent : SummaryDisplayCurrent;
        if (_scopedCellBurst is { } held && (_firstSupplierPeers.TryGetValue(held, out _) ||
            held.Accepted.Any(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand)) &&
            !KnownFirstSupplierPriceLane(held,row.PositionId,ScopedSummaryNumericField(column),"summary",readingOwn:resumingRead))return false;
        if (_summaryReadOnlyShape && (_scopedCellBurst?.CostTabOwner is null ||
            _summaryConfirmedOrder?.Any(original => ReferenceEquals(row, original)) != true)) return false;
        if (_scopedCellBurst is {} textBurst && (resumingRead || textBurst.SupersededOwnRead is not null) &&
            OrdinaryIdentityTextPrefix(textBurst) && column is not ("name" or "unit") &&
            !ConfirmedRootTextsBeforeNumber(textBurst,row.PositionId,ScopedSummaryNumericField(column),"summary") &&
            !IndependentRootCandidate(textBurst,row.PositionId,ScopedSummaryNumericField(column),"summary",confirmed:resumingRead)) return false;
        if (column is "name" or "unit")
            return SummaryPanel.IsVisible && displayCurrent && !_summarySupplierDialogOpen &&
                !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
                IdentityBurstReady(SummaryCostTabIdentity(row, column), row.PositionId, column, "summary",resumingRead);
        var field = ScopedSummaryNumericField(column);
        var planning = field is "work_cost" or "work_sell";
        if (column is not ("qty" or "m_uprice" or "m_ucost" or "w_ucost" or "w_usell") || field is null ||
            _summaryMode != "kp" && SummarySupplierScalarLeaf(row, column) is null || !_isKp || _doc.IsStage || _inlineStagesOn ||
            _visibleEstimateMode != "summary" || !SummaryPanel.IsVisible || !displayCurrent || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            row.Kind != "pos" || row.IsTransport || row.IsWork && !planning || row.HasKids || row.IsFact ||
            row.SupplierGroupKey is not null || row.MemberIds is not [var id] || id != row.PositionId ||
            _estimate is not { Locked: false } document || _scopedCursor is not { IsPartial: false } owner ||
            _scopedSummaryCursor is not { IsPartial: false } cursor || !cursor.IsCompletedContinuationOf(owner) ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            _scopedSummaryNumbers is not { } originals || !originals.Numbers.TryGetValue((id, field), out var source) ||
            source.GroupMaterialPriceOnly || _scopedCells is not { } estimateCells ||
            source.Identity is not { ParentId: null, ComponentNumeric: false } || source.Identity.ProtocolEpoch != cursor.ProtocolEpoch) return false;
        var companyWork=planning && CurrentCompanyWorkRoot(row,field) is not null;
        if(!companyWork && (!estimateCells.Numbers.TryGetValue((id, planning ? "purchase_price" : field), out var basis) ||
            planning && (row.SupplierMixed || SingleSummaryWorkSupplier(row, column) is not null ||
                _scopedSummarySuppliers?.GetValueOrDefault(id) is { IsProcurementAbsent: false }) ||
            !SqlPlainPositionRead.SameIdentity(source.Identity, basis.Identity) ||
            // КП supplies only the row identity for planning fields; the editable
            // native planning value is the one frozen by this Summary publication.
            !planning && (!source.Value.Equals(basis.Value) || !source.FormulaEvidence.Equals(basis.FormulaEvidence)))) return false;
        // A second field on the same procured root needs its own composition
        // proof. The actual independent next row uses the existing FIFO.
        if(companyWork && _scopedCellBurst is {} company && company.Accepted.Any(a=>a.Id==id))return false;
        if (_scopedCellBurst is {} transfer && (transfer.CostTabOwner is null || transfer.Arrival is WarmSummaryRoot))
            return field is ("price" or "qty") && WarmSiblingInput(transfer,"summary",resumingRead) is WarmSummaryRoot warm &&
                WarmSalePeer(transfer,id,source) is {} target && SummarySaleLineMatches(row,target.Source) &&
                SameSummarySalePeer(target.Source,transfer,originals,estimateCells) &&
                (WarmOtherRootNumber(transfer,warm,id,field) && CostRowPriceInputReady(transfer,source) ||
                 ReferenceEquals(warm.Row,row) && WarmOpposingNumber(transfer,warm,id,source));
        return _scopedCellBurst is { } burst
            ? (resumingRead || ScopedCellBurstCurrent(burst, "summary")) && burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
                (CostRowPriceInputReady(burst,source) || (resumingRead || burst.SupersededOwnRead is not null) &&
                    ConfirmedRootTextsBeforeNumber(burst,id,field,"summary"))
            : ScopedInputLaneReady(document, "summary");
    }

    private static bool IsDirectCostBurstScalarCommand(SqlWritePreparedCommand prepared, long id, string field) =>
        prepared.Adapter is SqlPurchasePriceKeyCommand { HasDisplayedGroup: false } number &&
        (field == "qty" && number.Field == SqlPositionNumericField.Quantity ||
         field == "price" && number.IsDirectMaterialsSalePrice && !number.HasMaterialFactMarkupDependency ||
         field == "purchase_price" && number.IsDirectMaterialsPurchasePrice && !number.HasMaterialFactMarkupDependency ||
         field is ("work_cost" or "work_sell") && number.RequiresOwnedSummaryWorkJournalProof &&
            field == SqlPositionNumericPolicy.Column(number.Field)) &&
        prepared.Intent.AtomicGroupId is null &&
        prepared.Intent.Changes.Count == (SqlPositionNumericPolicy.HasFormula(number.Field) ? 2 : 1) &&
        prepared.Intent.Changes.All(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Id == id &&
            (c.Target.Field == field || SqlPositionNumericPolicy.HasFormula(number.Field) && c.Target.Field == "formula_" + field));

    private static double? ReturnedSummaryLiteralSale(SqlWritePreparedCommand prepared,long id) =>
        prepared.Adapter is SqlPurchasePriceKeyCommand saleNumber &&
        saleNumber.OrdinarySaleLiteral() is {Identity.PositionId:var projected,Change.Desired.Value:double raw} saleLiteral && projected==id &&
        double.IsFinite(raw) && raw>=0 && raw<=(double)NumberText.MaxNumber &&
        SqlServerCostSummary.LiteralRootPrice(prepared) is {Target.Field:"price",Target.Id:var target} directSale && target==id &&
        ReferenceEquals(directSale,saleLiteral.Change) ? raw : null;

    private bool RetainedSummarySalePaintCurrent(ScopedCellBurst burst,SummaryRow row,PendingCellDisplay.Edit? paint,SummarySalePreviewOwner? owner) =>
        paint is not null && owner is not null && ReferenceEquals(owner,burst.SummaryPrices) && ReferenceEquals(owner,_summarySalePreviewOwner) &&
        ReferenceEquals(paint,row.DisplayedPrice(true)) && row.OwnsSalePaint(paint,true);

    // The returned scalar can own a read only with its original native sale
    // and settled display token. No editor visit or writer owner is revived.
    private bool RetainedSummarySaleReadOwner(ScopedCellBurst burst,ScopedCellInput first,SummaryRow row,int mountedSlot,
        ScopedCells? originals,CostSummaryData? data,double raw,PendingCellDisplay.Edit? paint,SummarySalePreviewOwner? owner)
    {
        if(!RetainedSummarySalePaintCurrent(burst,row,paint,owner) ||
            _doc.CompanyId is not null || _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent ||
            row is not {Kind:"pos",IsTransport:false,IsFact:false,IsWork:false,HasKids:false,SupplierGroupKey:null,SupplierRaw.Length:0,
                MemberIds:[var id]} || id!=first.Id || id!=row.PositionId || id is <=0 or >int.MaxValue ||
            !(SummaryMountedAt(row,mountedSlot) || SummaryRowMounted(row)) ||
            _scopedCells is not {} kp || _scopedSummaryNumbers is not {} native || !ReferenceEquals(native,originals) ||
            !ReferenceEquals(data,_costSummaryData) || _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) ||
            index.MountedPosition((int)id) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} source ||
            !SameSummarySalePeer(source.Source,burst,native,kp) || !SameWarmRootNumbers(kp,native,id,burst.Cursor.ProtocolEpoch) ||
            !SummarySaleLineMatches(row,source.Source) || ConfirmedSummaryNumberDraft(first) is not {RootWriter:{} writer} draft ||
            !ReferenceEquals(writer,first.Command) || !ReferenceEquals(draft.PriceOwner,row) ||
            draft.Rows.GetValueOrDefault(id) is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false} post ||
            post.Qty!=source.Source.Qty || post.UPrice!=Money.FromDouble(raw))return false;
        return !ReferenceEquals(row.OwnMoney,row) && row.OwnMoney.MSellText==SummaryExpectedSaleText(data,id,post,first.Command);
    }

    private bool AcceptSummaryScalar(ScopedSummaryInlineEdit edit, SqlWritePreparedCommand prepared, string input)
    {
        if (!ScopedSummaryInlineAdmissionCurrent(edit) || !SummaryBurstScalarReady(edit.Row, edit.Field) ||
            _estimate is not { } document || edit.MemberIds is not [var id] ||
            (ScopedSummaryIdentityTextField(edit.Field) ?? ScopedSummaryNumericField(edit.Field)) is not { } field ||
            !(prepared.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true } identity &&
                identity.Intent.Changes is [{ Target.Id: var target, Target.Field: var changed }] && target == id && changed == field ||
                IsDirectCostBurstScalarCommand(prepared, id, field)) ||
            !ScopedQueueIntentCurrent(prepared, edit.Connection, edit.Nonce, edit.Owner.ProtocolEpoch)) return false;
        var source = SummaryGrid.ItemsSource;
        var filter = _summaryTransportFilterVersion;
        var burst = _scopedCellBurst;
        double? returnedSaleRaw=null;
        PendingCellDisplay.Edit? returnedSalePaint=null;
        SummarySalePreviewOwner? returnedSaleOwner=null;
        if (burst is null)
        {
            Func<bool> admission = () => filter == _summaryTransportFilterVersion && ReferenceEquals(source, SummaryGrid.ItemsSource) &&
                ScopedSummaryInlineAdmissionCurrent(edit);
            var origin = new ScopedCellBurst(document, edit.Owner, edit.Nonce, edit.Connection, null) { CostTabOwner = admission };
            // CancelSummaryRead retires the editor's load/visit token on a real
            // tab move. Never revive that editor. Only an acknowledged, exact
            // ordinary root quantity or literal sale may use the retained
            // source display's observed return to own its readback. The writer
            // continues to use CostTabOwner and its original admission checks.
            var projection=(prepared.Adapter as SqlPurchasePriceKeyCommand)?.ProjectLiteralEstimateNumber();
            if(field=="price" && _doc.CompanyId is null && _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered &&
                edit.Row is {Kind:"pos",IsTransport:false,IsFact:false,IsWork:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var physical]} && physical==id)
                returnedSaleRaw=ReturnedSummaryLiteralSale(prepared,id);
            if (field == "qty" && projection is { Field: SqlPositionNumericField.Quantity, PositionId: var position } && position == id || returnedSaleRaw is not null)
                origin.CostTabReadOwner = () => returnedSaleRaw is not null && admission() ||
                    !origin.Running && _saveAwaitingReadback && !_scopedWritePending &&
                    (admission() || ReferenceEquals(origin, _scopedCellBurst) && ReferenceEquals(origin.CostTabOwner, admission) &&
                    origin.Arrival is null && origin.Accepted is [var first] && origin.Next == 1 && origin.Pending.Count == 0 &&
                    first.Id == id && first.Field == field && ReferenceEquals(first.Command, prepared) && OwnCellReceipt(origin, first) &&
                    _estimate is { Locked: false } current && ReferenceEquals(current, document) && OrdinaryEstimateMoneyOwner &&
                    _visibleEstimateMode == "summary" && SummaryPanel.IsVisible && filter == _summaryTransportFilterVersion &&
                    ReferenceEquals(source, SummaryGrid.ItemsSource) &&
                    NavigableCellTab is { Mode: "summary", Navigated: true, SummaryOriginReturn: { } returnOwner } tab &&
                    ReferenceEquals(tab.Burst, origin) && ReferenceEquals(tab.Grid, SummaryGrid) && ReferenceEquals(tab.Rows, source) &&
                    returnOwner() && (returnedSaleRaw is not double sale || ReferenceEquals(tab.Row,edit.Row) &&
                        RetainedSummarySaleReadOwner(origin,first,edit.Row,edit.MountedSlot,edit.NumericOriginals,edit.Data,
                            sale,returnedSalePaint,returnedSaleOwner)));
            burst = origin;
        }
        if(burst.Accepted.Any(a=>a.Command.Adapter is SqlMaterialSupplierCreateCommand))
        {
            if(!KnownFirstSupplierPriceLane(burst,id,field,"summary",prepared))return false;
            // Do not let a numeric label replace the supplier's already
            // pending text/draft. Reuse its exact mounted display owner.
            if(burst.SummaryPrices is null && _firstSupplierPeers.TryGetValue(burst,out var firstSupplier))
                burst.SummaryPrices=firstSupplier.Display;
            if(burst.SummaryPrices is null || !ReferenceEquals(burst.SummaryPrices,_summarySalePreviewOwner))return false;
        }
        if(CrossTabNoteEditor(burst,edit.Row,id,field,"summary") is {} noteArrival)
        {
            bool Owns()=>filter==_summaryTransportFilterVersion && ReferenceEquals(source,SummaryGrid.ItemsSource) &&
                ScopedSummaryInlineAdmissionCurrent(edit);
            return EnqueueScopedBurstInput(burst,id,field,input,edit.Row.Name,prepared,
                ()=>field=="qty"?BeginPreparedCostTabQuantityPreview(edit.Row,edit.MemberIds,prepared):
                    BeginSummaryBurstPrice(burst,edit,prepared,null),CaptureScopedSummaryAckIdleRow(document,edit.Owner,edit.MemberIds),
                noteHandoff:noteArrival,noteTargetOwner:Owns);
        }
        if(burst.CostTabOwner is null || burst.Arrival is WarmSummaryRoot)
        {
            if(field is not ("price" or "qty") || WarmSiblingInput(burst,"summary") is not WarmSummaryRoot warm ||
                edit.Data is null || !RowViewIndex.ByPositionId.TryGetValue((int)id,out var other)) return false;
            var dependent=warm.First.Id==id;
            if (field=="price" && (SqlServerCostSummary.LiteralRootPrice(prepared) is not {Target.Field:"price"} literal || literal.Target.Id!=id) ||
                field=="qty" && (prepared.Adapter is not SqlPurchasePriceKeyCommand qty ||
                    qty.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity} projected || projected.PositionId!=id)) return false;
            SqlScopedNumericCell? sameField=null; // the other untouched native key, never the borrowed number
            if (dependent)
            {
                if (!ReferenceEquals(warm.Row,edit.Row) || other.Source.SortKey<0 || other.Source.SortKey>=warm.Image.Rows.Count ||
                    warm.Image.Rows[other.Source.SortKey].Id!=id || _scopedSummaryNumbers?.Numbers.GetValueOrDefault((id,field)) is not {} native ||
                    !WarmOpposingNumber(burst,warm,id,native) || warm.First.Command.Adapter is not SqlPurchasePriceKeyCommand firstScalar ||
                    prepared.Adapter is not SqlPurchasePriceKeyCommand nextScalar || !nextScalar.FollowsLiteralEstimateField(firstScalar,native))
                    return false;
                sameField=native;
            }
            else if (!WarmOtherRootNumber(burst,warm,id,field)) return false;
            // The one shared prefix has prepared its canonical row and contract
            // already. Change only the successor key on that exact warm image.
            var money=SqlServerCostSummary.PreparedMoneyRows(dependent?warm.Amounts.Data:edit.Data,[id],prepared.Intent.Changes);
            var priorRow=dependent?warm.Image.Rows[other.Source.SortKey]:other.Source;
            if(money.GetValueOrDefault(id) is not {ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,Kids:false,Work:false,FactPrice:null} post ||
                post.SystemId!=other.Source.SystemId || post.Name!=other.Source.Name || post.Unit!=other.Source.Unit ||
                (field=="price" ? post.Qty!=priorRow.Qty : post.UPrice!=priorRow.Price)) return false;
            bool Owns() => warm.Basis() && filter==_summaryTransportFilterVersion && ReferenceEquals(source,SummaryGrid.ItemsSource) &&
                ScopedSummaryInlineAdmissionCurrent(edit);
            var adopt=burst.Arrival is null;
            return EnqueueScopedBurstInput(burst,id,field,input,edit.Row.Name,prepared,()=>
            {
                if(!Owns()) return null;
                if(adopt)
                {
                    if(warm.First.Field=="qty")
                    {
                        var quantity=BeginCostTabIdentityPreview(warm.Row,"qty",warm.Money.QtyText,new(()=>warm.Money));
                        warm.First.PricePreview+=quantity;
                        if(ExactInputReceipt(burst,warm.First))quantity(PendingCellOutcome.Confirmed);
                        warm.RetainQuantity(this);
                    }
                    else
                    {
                        var firstPaint=BeginSummaryDisplay([warm.Row],row=>row.BeginSalePricePreview(warm.Money.PriceUnitText,"m_uprice",
                            money:new(()=>warm.Money)),Owns);
                        if(firstPaint is null || _summarySalePreviewOwner is not {} firstOwner) return null;
                        burst.SummaryPrices=firstOwner;
                        warm.First.PricePreview+=firstPaint;
                        warm.RetainFirstSale();
                    }
                }
                if(field=="qty")
                {
                    var rec=ToRec(post);
                    rec.OrdinarySaleCents=SummaryDisplayRawCents(edit.Data,id,post,[warm.First.Command,prepared],out var rawRequired);
                    var joint=SummaryRowFromRec(rec,SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,SummaryMissingSelected()),
                        edit.Row.IsOdd,edit.Row.IsIndented);
                    var completion=WithSummaryAggregate(BeginCostTabIdentityPreview(edit.Row,"qty",joint.QtyText,
                        rawRequired && rec.OrdinarySaleCents is null?null:new(()=>joint)),
                        prepared,money,deferRefresh:true);
                    if(completion is not null) warm.RetainQuantity(this,burst.Accepted[^1],edit.Row);
                    return completion;
                }
                var settle=BeginSummaryBurstPrice(burst,edit,prepared,null,money);
                if(settle is not null) warm.RetainSale(this,edit.Row,prepared);
                return settle;
            },CaptureScopedSummaryAckIdleRow(document,edit.Owner,edit.MemberIds),handoff:(warm,Owns),
                predecessor:dependent?warm.First:null,otherFieldOriginal:sameField,
                afterPreview:()=>{ if(_summaryAggregateBaseline is {} baseline) RefreshSummaryMoneyDrafts(baseline); });
        }
        if (edit.ScalarSupplier is not null && burst.Accepted.Count != 0 && !ScopedInputLaneAllows(burst, prepared)) return false;
        Func<IReadOnlyDictionary<long, CostSummaryRow>?>? composed = null;
        if (!(burst.SupersededOwnRead is not null && (edit.CostTabIdentity is not null ||
                ConfirmedRootTextsBeforeNumber(burst,id,field,"summary")) && ScopedInputLaneAllows(burst,prepared)) &&
            !CostRowPriceIntentReady(burst,id,prepared,()=> (composed=PrepareSummaryBurstPrice(edit,prepared)) is not null))return false;
        Action<PendingCellOutcome>? BeginPrice()
        {
            var complete=BeginSummaryBurstPrice(burst,edit,prepared,composed);
            if(complete is not null && returnedSaleRaw is not null)
            {
                returnedSalePaint=edit.Row.DisplayedPrice(true);
                returnedSaleOwner=burst.SummaryPrices;
            }
            return complete;
        }
        return EnqueueScopedBurstInput(burst, id, field, input, edit.Row.Name, prepared,
            () => field is ("name" or "unit") ? WithSummaryText(BeginCostTabIdentityPreview(edit.Row, field, (string?)prepared.Intent.Changes[0].Desired.Value ?? ""), prepared) :
                field == "qty" ? BeginPreparedCostTabQuantityPreview(edit.Row, edit.MemberIds, prepared) : BeginPrice(),
            CaptureScopedSummaryAckIdleRow(document, edit.Owner, edit.MemberIds));
    }

    // Keep distinct row slots under one display owner so an older asynchronous
    // acknowledgement cannot clear the second preview. Publication clears the whole set.
    private Action<PendingCellOutcome>? BeginSummaryBurstPrice(ScopedCellBurst burst, ScopedSummaryInlineEdit edit,
        SqlWritePreparedCommand prepared, Func<IReadOnlyDictionary<long, CostSummaryRow>?>? composed,IReadOnlyDictionary<long,CostSummaryRow>? alreadyPrepared=null)
    {
        if (!ScopedSummaryInlineAdmissionCurrent(edit)) return null;
        var native = prepared.Intent.Changes.Single(c => c.Target.Field == ScopedSummaryNumericField(edit.Field)).Desired.Value;
        var text = native switch { null => "", double v when double.IsFinite(v) => Money.Format(Money.FromDouble(v)), _ => null };
        if (text is null) return null;
        using var moneyTiming=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_prepare_money");
        var money = alreadyPrepared ?? SqlServerCostSummary.PreparedMoneyRows(SummaryDisplayLookup(edit.Data!), edit.MemberIds, prepared.Intent.Changes);
        var series=burst.Accepted.Where(a=>edit.MemberIds.Contains(a.Id)).Select(a=>a.Command).Append(prepared)
            .Distinct<SqlWritePreparedCommand>(ReferenceEqualityComparer.Instance).ToArray();
        moneyTiming?.Dispose();
        SummarySingleWorkDisplay? sharedDisplay=null;
        Lazy<SummaryRow?>? ScalarMoney()
        {
            // Build after any old preview has been cleared, immediately before
            // the actual scalar notification. Other scenarios keep their lazy
            // established amount-only projection and combined-row fallback.
            if(alreadyPrepared is null && PrepareSingleSummaryWorkDisplay(burst,edit,prepared,money,series) is {} shared)
            {
                sharedDisplay=shared;
                return new(()=>shared.Display);
            }
            return SummaryMoneyForDisplaySeries(edit.Row,money,series);
        }
        if (burst.SummaryPrices is not { } token)
        {
            if (BeginSummaryDisplay([edit.Row],row=>row.BeginSalePricePreview(text,edit.Field,money:ScalarMoney()),
                ()=>ScopedSummaryInlineAdmissionCurrent(edit)) is null || _summarySalePreviewOwner is not { Cells.Count: 1 } first)
                return null;
            burst.SummaryPrices = first;
            return WithSummaryAggregate(first.Cells[0], prepared, money, edit.Row, composed,deferRefresh:alreadyPrepared is not null,sharedDisplay:sharedDisplay,mountedSlot:edit.MountedSlot);
        }
        if (!ReferenceEquals(token, _summarySalePreviewOwner)) return null;
        var complete = edit.Row.BeginSalePricePreview(text, edit.Field, money: ScalarMoney());
        if (!ReferenceEquals(token, _summarySalePreviewOwner) || !ScopedSummaryInlineAdmissionCurrent(edit))
        {
            complete(PendingCellOutcome.Rejected);
            return null;
        }
        token.Cells.Add(complete);
        return WithSummaryAggregate(complete, prepared, money, edit.Row, composed,deferRefresh:alreadyPrepared is not null,sharedDisplay:sharedDisplay,mountedSlot:edit.MountedSlot);
    }

    private bool ScopedSummaryNumericReady(SummaryRow row, string column, EstimateDocument estimate)
    {
        if (_scopedCellBurst?.SummaryGroupLane is not null) return SummaryGroupWorkAvailable(row,column);
        if (_scopedCellBurst is not null) return SummaryBurstScalarReady(row,column) || SummaryGroupWorkAvailable(row,column);
        if(CaptureLinkedSummarySystemWork(row,column,estimate) is not null)return true;
        if(IsScopedSummarySupplierRateHeader(row,column) && SummaryGroupWorkAvailable(row,column))return true;
        if (SummaryFinancialRoot(row,column,estimate) is not null) return true;
        if (ScopedSummarySingleWorkBasis(row, column, estimate) is not null) return true;
        if (CaptureSummaryLinkedQuantity(row,column,estimate) is not null) return true;
        if (ScopedSummaryCompanyQuantityBasis(row, column, estimate) is not null) return true;
        if (CostCurrentSummaryQuantity(row,column,estimate) is not null) return true;
        if (ScopedSummarySingleSaleBasis(row, column, estimate) is not null ||
            ScopedSummarySinglePlanOriginal(row, column, estimate) is not null) return true;
        if(column=="markup" && OrdinarySummaryMarkupRow(row,_summaryMode) && ScopedSummaryInputReady(estimate) &&
            OrdinarySummaryMarkupPairsReady(row.MemberIds,_scopedSummaryNumbers))return true;
        if (column == "markup" && !IsScopedSummarySupplierMarkup(row, column) &&
            !estimate.Locked && ScopedSummaryInputReady(estimate) &&
            row.Kind is ("pos" or "system") && !row.IsTransport &&
            FinancialBasisCurrent(_scopedSummaryFinancial, _scopedSummaryCursor) &&
            row.MemberIds.Length is >= 1 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            row.MemberIds.Distinct().Count() == row.MemberIds.Length && row.MemberIds.All(id =>
                _scopedSummaryFinancial!.Original.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position, id, "work_cost")) &&
                _scopedSummaryFinancial.Original.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position, id, "work_sell")))) return true;
        if (ScopedSummaryNumericField(column) is not { } field ||
            row.Kind is not ("pos" or "system") || row.IsTransport ||
            row.MemberIds.Length < 1 || row.MemberIds.Length >
                (column is ("w_ucost" or "w_usell") || _summaryMode is "same" or "kp" && IsScopedSummaryRate(column)
                    ? SqlPurchasePriceKeyCommand.MaxOwnedPositions : SqlPurchasePriceWriteCommand.MaxPositions) ||
            row.MemberIds.Any(id => id <= 0) || row.MemberIds.Distinct().Count() != row.MemberIds.Length ||
            !ScopedSummaryInputReady(estimate) ||
            _scopedSummaryCursor is not { } summary || _scopedSummaryNumbers is not { } originals ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            !row.MemberIds.All(id => ScopedSummaryHasNumber(id, field, summary, originals) &&
                (!originals.Numbers[(id,field)].GroupMaterialPriceOnly ||
                    _summaryMode=="same" && row.Kind=="pos" || _summaryMode=="kp" && row.Kind=="system" && row.SystemId>0) &&
                (column != "markup" || ScopedSummaryHasNumber(id, "work_cost", summary, originals)))) return false;
        // A single supplier-backed row reuses the full membership proof but writes only its displayed ID.
        if (row.SupplierGroupKey is { Length: > 0 } || SingleSummaryWorkSupplier(row, column) is not null)
            return !estimate.Locked && ScopedSummarySupplierWorkMembers(row, column, originals) is not null;
        if (column == "markup" && _scopedSummarySuppliers is { } suppliers &&
            row.MemberIds.Any(id => suppliers.TryGetValue(id, out var witness) && !witness.IsProcurementAbsent)) return false;
        // A merged row, even a singleton in "same" mode, represents a selector.
        // A filtered selector writes only displayed IDs, with separate evidence
        // for its complete original membership from the same SQL Snapshot.
        if (row.Kind == "system" || _summaryMode == "same")
            return row.Kind == "pos" ? _summaryMode == "same" :
                row.SupplierGroupKey is not null ? _summaryMode == "sup" :
                _summaryMode == "kp" && row.SystemId > 0;
        return row.MemberIds.Length == 1 && row.MemberIds[0] == row.PositionId;
    }

    private static IEnumerable<long> SummaryFullSameIds(IReadOnlyList<CostSummaryRow> summaryRows,
        IEnumerable<(string Name, string Unit)> groups)
    {
        var keys = groups.Select(key => MaterialsMerge.IdentityKey(key.Name, key.Unit)).ToHashSet();
        if (keys.Count == 1 && CostViewGroups.SummarySame.Existing(summaryRows, keys.Single()) is {} indexed)
            return indexed.Select(row => row.Id);
        return summaryRows.Where(row => keys.Contains(MaterialsMerge.IdentityKey(row.Name, row.Unit)))
            .Select(row => row.Id);
    }

    private SqlWritePreparedCommand PrepareScopedSummaryNumeric(SummaryRow row, string column, string input)
    {
        if (column == "markup" || !SummaryCellAllowed(row, column) ||
            ScopedSummaryNumericField(column) is not { } field ||
            _scopedSummaryNumbers is not { } originals || _scopedReadNonce is not { } nonce)
            throw new SqlWriteDependencyException("Недоступны точные исходные данные сводной S-01.");
        return PrepareScopedSummaryRateCommand(
            new(column, field, _summaryMode, row.Kind, row.SystemId, row.Name, row.Unit, row.SupplierGroupKey,
                SingleSummaryWorkSupplier(row, column), row.MemberIds, SummaryRecs, originals,
                ScopedSummaryUnfiltered, nonce, SummarySupplierScalarLeaf(row, column)), input, _scopedSession);
    }

    // The WPF row can be patched in place. The worker receives only immutable
    // scalars and the exact native/cost snapshots captured for the editor.
    private sealed record SummaryRateInput(string Column, string Field, string Mode, string Kind, long SystemId,
        string Name, string Unit, string? GroupSupplier, string? SingleSupplier, long[] MemberIds,
        IReadOnlyList<CostSummaryRow> SummaryRows, ScopedCells Originals,bool Unfiltered, string Nonce,
        SqlServerCostSummary.SummarySupplierWitness? ScalarSupplier = null);

    private static SqlWritePreparedCommand PrepareScopedSummaryRateCommand(SummaryRateInput plan, string input, Guid session,bool protectFormula=false,
        bool independentGroupRates=false)
    {
        var rows = plan.MemberIds.Select(id => plan.Originals.Numbers[(id, plan.Field)]).ToArray();
        var operation = Guid.NewGuid();
        var supplier = plan.Mode == "sup" && plan.Kind == "system" ? plan.GroupSupplier : plan.SingleSupplier;
        var supplierRate= supplier is not null && plan.Column is ("w_ucost" or "w_usell" or "markup");
        var supplierMembers = supplierRate
            ? BuildSummarySupplierWorkMembers(plan.SummaryRows,plan.MemberIds,plan.Column,plan.Originals,supplier!)
            : null;
        if ((plan.SingleSupplier is not null || supplierRate) && supplierMembers is null)
            throw new SqlWriteDependencyException("Изменился состав поставщика выбранной позиции.");
        SqlCostGroupOriginal? group = supplierMembers is not null
            ? SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(rows, supplier!, supplierMembers)
            : plan.Kind == "system"
            ? plan.GroupSupplier is { } groupSupplier
                ? SqlCostGroupOriginal.FromOwnedSummary(rows, SqlCostGroupMode.Supplier, supplier: groupSupplier,
                    fullGroupIds: plan.Unfiltered ? null : CostViewGroups.SummarySupplier.Members(plan.SummaryRows, groupSupplier).Select(r => r.Id))
                : SqlCostGroupOriginal.FromOwnedSummary(rows, SqlCostGroupMode.System, systemId: plan.SystemId,
                    fullGroupIds: plan.Unfiltered ? null : CostViewGroups.SummarySystem.Members(plan.SummaryRows, plan.SystemId).Select(r => r.Id))
            : plan.Mode == "same"
                ? SqlCostGroupOriginal.FromOwnedSummary(rows, SqlCostGroupMode.Same, name: plan.Name, unit: plan.Unit,
                    fullGroupIds: plan.Unfiltered ? null : SummaryFullSameIds(plan.SummaryRows, [(plan.Name, plan.Unit)]))
                : null;
        if(plan.Column=="markup")
        {
            var percent=SummaryMarkupInput.Parse(input)??throw new ArgumentException("Недопустимая наценка.");
            var markup=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(plan.Nonce,SummaryNativeMarkupPairs(plan.Originals,plan.MemberIds),
                operation,session,percent,Guid.NewGuid(),group);
            return SqlWriteExecutor.Prepare(markup.Intent,markup);
        }
        // A direct material leaf owns the same native price/formula as on Materials.
        // Supplier mode adds only the exact, vacant physical leaf, never its heading.
        var directRootPrice = group is null && (plan.Mode == "kp" ||
            plan.Mode == "sup" && plan.Kind == "pos" && rows.Length == 1 && plan.ScalarSupplier is not null) &&
            rows[0] is { Field: SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice,
                Identity: { ParentId: null, ComponentNumeric: false } };
        var command = group is null
            ? CreateDirectScopedRootNumber(plan.Nonce,rows[0],operation,session,input,directCostPrice:directRootPrice,estimateFormula:protectFormula,protectCostQuantity:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(plan.Nonce, rows, operation, session,
                    plan.MemberIds.ToDictionary(id => id, _ => input), Guid.NewGuid(), group, requireInEstimate: true,
                    independentSummaryMaterialPrice:independentGroupRates && plan.Column is ("m_uprice" or "m_ucost"));
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private static SqlTotalsArticle? ScopedSummaryTransportArticle(string column) => column switch
    {
        "m_mcost" or "t_cost" => SqlTotalsArticle.TransportCost,
        "m_msell" or "t_sell" => SqlTotalsArticle.TransportAmount,
        _ => null
    };

    private bool ScopedSummaryTransportReady(SummaryRow row, string column, EstimateDocument estimate) =>
        row.Kind == "extra" && row.IsTransport && ScopedSummaryInputReady(estimate) &&
        _summaryFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true &&
        ScopedSummaryTransportArticle(column) is { } article &&
        _scopedSummaryArticles is { } original && original.ProtocolEpoch == _scopedSummaryCursor?.ProtocolEpoch &&
        (article != SqlTotalsArticle.TransportCost || original.TransportNote is not null) &&
        ScopedArticleAvailable(original, article);

    private SqlWritePreparedCommand PrepareScopedSummaryTransport(SummaryRow row, string column, string input)
    {
        if (!SummaryCellAllowed(row, column) || ScopedSummaryTransportArticle(column) is not { } article ||
            _scopedSummaryArticles is not { } original || _scopedReadNonce is not { } nonce)
            throw new SqlWriteDependencyException("Недоступны исходные данные транспорта S-01.");
        var amount = string.IsNullOrWhiteSpace(input)
            ? article == SqlTotalsArticle.TransportAmount ? 0m : (decimal?)null
            : NumberText.Parse(input) ?? throw new ArgumentException("Недопустимое число.");
        var operation = Guid.NewGuid();
        var command = article == SqlTotalsArticle.TransportCost
            ? SqlTotalsArticleCommand.CreateOwnedSummaryTransportCost(nonce, original, operation,
                _scopedSession, amount, Guid.NewGuid())
            : SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, operation, _scopedSession,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = amount });
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    private static string? ScopedSummaryIdentityTextField(string column) =>
        column is "name" or "unit" ? column : null;

    private SqlNoteWriteBaseline? ScopedSummaryIdentityTextOriginal(SummaryRow row)
    {
        if (_summaryMode != "kp" || row.Kind != "pos" || row.IsTransport || row.IsFact || row.HasKids ||
            row.PositionId <= 0 || row.MemberIds.Length != 1 || row.MemberIds[0] != row.PositionId ||
            _estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _summaryFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) != true ||
            _scopedSummaryNumbers is not { } originals ||
            !originals.Numbers.TryGetValue((row.PositionId, "qty"), out var number) ||
            number.Field != SqlPositionNumericField.Quantity)
            return null;

        // Name and unit are already in the native identity of this same displayed
        // Snapshot. Do not infer it from normalized or regrouped display text.
        var identity = number.Identity;
        return identity.Schema32Fixture && !identity.ComponentNumeric && !identity.EstimateScalarOnly &&
            identity.ParentId is null && identity.CatalogId.Value is null &&
            identity.ProtocolEpoch == cursor.ProtocolEpoch && identity.ContractId == _contractId &&
            identity.PositionId == row.PositionId && identity.SystemId == row.SystemId &&
            string.Equals(identity.Name.Value as string ?? "", row.Name, StringComparison.Ordinal) &&
            string.Equals(identity.Unit.Value as string ?? "", row.Unit, StringComparison.Ordinal)
                ? identity : null;
    }

    private SqlWritePreparedCommand PrepareScopedSummaryIdentityText(ScopedSummaryInlineEdit edit, string input)
    {
        if (edit.IdentityTextOriginal is not { } original || edit.IdentityTextField is not { } field)
            throw new SqlWriteDependencyException("Недоступен исходный текст Сводной.");
        // The narrow old no-catalog text fallback is not the native identity
        // writer that owns a new catalog assignment and the kind dependencies.
        if (field=="name" && EstimateStatistics.IsWorkName(original.Name.Value as string ?? "")!=
            EstimateStatistics.IsWorkName(input.Trim()))
            throw new SqlWriteDependencyException("Изменить вид можно только по подтверждённому снимку позиции КП.");
        var command = SqlSchema32NoteCommand.Create(edit.Nonce, original.WithProjectedIdentityText(field),
            Guid.NewGuid(), _scopedSession, input);
        return SqlWriteExecutor.Prepare(command.Intent, command);
    }

    // A native collapsed m² summary can temporarily have no visible children.
    // Do not mistake its derived quantity or identity for a plain fallback cell.
    private bool SummaryKnownDerivedArea(SummaryRow row,string column) =>
        column is ("qty" or "name" or "unit") && _scopedReadNonce is not null &&
        _scopedCursor is { IsPartial:false } owner && ReferenceEquals(_scopedIdentityCursor,owner) &&
        _scopedSummaryCursor?.IsCompletedContinuationOf(owner)==true && _scopedEstimateIdentity is { } native &&
        native.Nonce==_scopedReadNonce && native.Owner.ContractId==_contractId && native.Owner.ProtocolEpoch==owner.ProtocolEpoch &&
        row.MemberIds.Any(id=>native.Rows.TryGetValue(id,out var source) && SqlEstimateIdentityOriginal.Summary(source));

    // SummaryRow is a record. A value-equal replacement can already own the
    // collection while WPF is still ending the old container's edit.
    private int _summaryLastMountedSlot = -1;
    private bool SummaryMountedAt(SummaryRow row,int slot) => SummaryGrid.ItemsSource is ObservableCollection<SummaryRow> current &&
        (uint)slot<(uint)current.Count && ReferenceEquals(current[slot],row);
    private bool SummaryRowMounted(SummaryRow row)
    {
        if (SummaryGrid.ItemsSource is not ObservableCollection<SummaryRow> current) return false;
        // Currency and the last exact slot are hints only. Recheck the live
        // source by reference even after a synchronous replace, move or filter.
        bool At(int index) => (uint)index < (uint)current.Count && ReferenceEquals(current[index], row);
        if (At(_summaryLastMountedSlot)) return true;
        var cursor = SummaryGrid.Items.CurrentPosition;
        if (At(cursor)) { _summaryLastMountedSlot = cursor; return true; }
        for (var i = 0; i < current.Count; i++)
            if (At(i)) { _summaryLastMountedSlot = i; return true; }
        return false;
    }

    private bool SummaryCellAllowed(SummaryRow row, string column)
    {
        using var phase=SummaryGrid is {} grid?GridEditInteraction.MeasureInputPhase(grid,"summary_cell_allowed"):null;
        bool Refused(string reason)
        {
            if(StartupTrace.LiveInputEnabled)StartupTrace.LiveMark("live_ui_summary_admission_"+reason+"_refused");
            return false;
        }
        if (_estimate is not { } estimate) return Refused("no_document");
        if (!SummaryRowMounted(row)) return Refused("row_not_mounted");
        if (SummaryKnownDerivedArea(row,column)) return Refused("derived_area");
        if (column == "supplier" && (row.MemberIds.Length == 0 || row.MemberIds.Any(id => id <= 0))) return Refused("supplier_members");
        if (!SummaryCommandPolicy.CanEdit(row.Kind, column, row.IsTransport, row.IsWork,
                row.MemberIds.Length, row.PositionId, estimate.Locked)) return Refused("command_policy");
        if(_scopedReadNonce is null)return SummaryWriteReady || Refused("legacy_owner");
        if(row.IsTransport)return ScopedSummaryTransportReady(row,column,estimate) || Refused("transport");
        if(ScopedSummaryIdentityTextField(column) is not null)
        {
            if(SummaryBurstScalarReady(row,column))return true;
            if(_scopedWritePending)return Refused("identity_pending");
            if(!ScopedSummaryInputReady(estimate))return Refused("identity_snapshot");
            return SummaryCostTabIdentity(row,column) is not null || ScopedSummaryIdentityTextOriginal(row) is not null || Refused("identity_native_role");
        }
        if(column=="supplier")return !_summarySupplierReadPending && ScopedSummarySupplierOriginal(row) is not null || Refused("supplier_native_role");
        return ScopedSummaryNumericReady(row,column,estimate) || Refused("numeric_native_role");
    }

    // A row instance can be patched in place. Bind the editor to the displayed
    // evidence at BeginningEdit, not to whichever originals happen to be current
    // when WPF eventually raises CellEditEnding.
    // The row key deliberately omits labels and role flags for viewport restore.
    // These are nevertheless write-selector evidence, not mutable presentation.
    internal readonly record struct SummaryEditSelector(string Kind, long PositionId, long SystemId,
        string Name, string Unit, string Supplier, string? SupplierGroup, bool SupplierMixed,
        bool IsWork, bool IsFact, bool HasKids, bool IsTransport, bool IsIndented)
    {
        internal static SummaryEditSelector Capture(SummaryRow row) => new(row.Kind,row.PositionId,row.SystemId,
            row.Name,row.Unit,row.SupplierRaw,row.SupplierGroupKey,row.SupplierMixed,row.IsWork,row.IsFact,
            row.HasKids,row.IsTransport,row.IsIndented);
    }

    private sealed record ScopedSummaryInlineEdit(SummaryRow Row, DataGridColumn Column,
        long[] MemberIds, string? OriginalText, string Mode,
        SqlWriteFeedCursor Cursor, SqlWriteFeedCursor Owner, SqlWriteFeedCursor Observed,
        string Nonce, string Connection, int Contract, int Visit, int LoadVersion,
        string? IdentityTextField, SqlNoteWriteBaseline? IdentityTextOriginal,
        SqlServerCostSummary.SummarySupplierWitness? SupplierOriginal, string Field,
        CostSummaryData? Data, ScopedCells? NumericOriginals, SqlTotalsArticleOriginal? Articles,
        bool Unfiltered, long? TransportFilterVersion,
        ScopedFinancialBasis? SingleSaleBasis, SqlMaterialMarkupOriginal? SinglePlanOriginal, SqlEstimateIdentityOriginal? CostTabIdentity = null)
    {
        internal string? NativeLiteral { get; set; }
        internal int MountedSlot { get; init; } = -1;
        internal bool GroupLanePhysical { get; init; }
        internal bool GroupRateRepeat { get; init; }
        internal ScopedFinancialBasis? CompanyQuantityBasis { get; init; }
        internal LinkedCostQuantityOffer? LinkedQuantity { get; init; }
        internal CostCurrentSummaryQuantityRole? CostCurrentQuantity { get; init; }
        internal SummaryFinancialRootOffer? FinancialRoot { get; init; }
        internal Guid Session { get; init; }
        internal string? SingleWorkSupplier { get; init; }
        internal SqlServerCostSummary.SummarySupplierWitness? ScalarSupplier { get; init; }
        internal bool IsComplexGroup { get; init; }
        internal string? GroupIdentitySort { get; init; }
        internal SummaryEditSelector Selector { get; init; }
        internal string RecoveryLabel { get; init; } = "";
        internal string? RecoveredDraft { get; set; }
        internal string? HandedOffInput { get; set; }
        internal LinkedSummaryWorkRole? LinkedWorkRole { get; init; }
        internal LinkedSummarySystemWorkOffer? LinkedSystemWorkGroup { get; init; }
        internal bool DeferredLinkedSystemGroup { get; init; }
    }

    private ScopedSummaryInlineEdit? _scopedSummaryInlineEdit;
    private readonly GridEditInteraction.EditorOrigins<ScopedSummaryInlineEdit> _summaryEditorOrigins=new();

    private void RememberSummaryEditor(ScopedSummaryInlineEdit? edit,DataGridPreparingCellForEditEventArgs e)
    {
        _summaryEditorOrigins.Remember(edit?.Field!="supplier"?edit:null,edit?.Row,edit?.Column,e);
    }

    private ScopedSummaryInlineEdit? SummaryEditorOriginal(DataGridCellEditEndingEventArgs e,TextBox? editor) =>
        _summaryEditorOrigins.Original(e,editor);

    // An old realized editor cannot borrow the newer cursor's members. A
    // previous handoff already owns its raw value; an unsubmitted value is
    // retained in recovery against its OWN immutable physical IDs instead.
    private bool FinishRetiredSummaryEditor(ScopedSummaryInlineEdit edit,string input)
    {
        if(edit.HandedOffInput is {} handed && handed==input)return true;
        if(edit.Contract!=_contractId || edit.Nonce!=_scopedReadNonce || edit.Connection!=_sqlConnectionString)return false;
        if(edit.HandedOffInput is null && CostEditorUnchanged(edit.NativeLiteral,edit.OriginalText,input))return true;
        if(!PreserveComplexCostDraft(edit.MemberIds,edit.Field,input,edit.RecoveryLabel,edit.RecoveredDraft,
            value=>edit.RecoveredDraft=value,"Правка не отправлена: исходный редактор Сводной был заменён."))return false;
        SetStatus("Ввод не отправлен; значение сохранено в «Несохранённых правках».",true);
        return true;
    }

    // A group editor is bound to the exact IDs captured at BeginningEdit.
    // If its native owner is retired, do not send its text to the NEW group,
    // and don't let a later Cancel/navigation discard an unsubmitted draft.
    private bool SummaryGroupEditorCurrent(ScopedSummaryInlineEdit edit) =>
        SummaryRowMounted(edit.Row) &&
        ScopedSummaryInlinePublicationCurrent(edit, edit.Row, edit.Column) && ReferenceEquals(edit.Data, _costSummaryData) &&
        ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers) && edit.Unfiltered == ScopedSummaryUnfiltered &&
        (edit.GroupIdentitySort is null || ReferenceEquals(edit.CostTabIdentity, SummaryCostTabIdentity(edit.Row, edit.Field)));

    private bool PreserveRetiredSummaryGroupDraft(ScopedSummaryInlineEdit edit, SummaryRow row,
        DataGridColumn column, string input, bool force = false)
    {
        if (!edit.IsComplexGroup || !ReferenceEquals(edit.Row, row) || !ReferenceEquals(edit.Column, column) ||
            edit.MemberIds.Length == 0 || edit.MemberIds.Any(id => id <= 0) ||
            CostEditorUnchanged(edit.NativeLiteral,edit.OriginalText,input)) return false;
        // A temporary write/preview barrier does not retire the displayed group.
        if (!force && SummaryGroupEditorCurrent(edit)) return false;
        return PreserveComplexCostDraft(edit.MemberIds, edit.Field, input, edit.RecoveryLabel, edit.RecoveredDraft,
            value => edit.RecoveredDraft = value, "Правка не отправлена: исходная группа Сводной изменилась во время ввода.");
    }

    private bool ScopedSummaryInlineCurrent(ScopedSummaryInlineEdit edit, SummaryRow row, DataGridColumn column) =>
        ScopedSummaryInlinePublicationCurrent(edit, row, column) &&
        edit.IdentityTextField == ScopedSummaryIdentityTextField(SummaryColumnKey(column)) &&
        (edit.IdentityTextField is null ||
            (edit.CostTabIdentity is { } identity
                ? ReferenceEquals(identity, SummaryCostTabIdentity(row, edit.Field))
                : edit.IdentityTextOriginal is not null &&
                  ReferenceEquals(edit.IdentityTextOriginal, ScopedSummaryIdentityTextOriginal(row)))) &&
        (SummaryColumnKey(column) != "supplier" || edit.SupplierOriginal is not null &&
            ReferenceEquals(edit.SupplierOriginal, ScopedSummarySupplierOriginal(row)));

    private bool ScopedSummaryInlinePublicationCurrent(ScopedSummaryInlineEdit edit, SummaryRow row, DataGridColumn column) =>
        ReferenceEquals(edit.Row, row) && ReferenceEquals(edit.Column, column) &&
        edit.Field == SummaryColumnKey(column) &&
        // The exact ordered IDs and native selector below already cover every
        // component of the printable viewport key, even for an empty group.
        edit.MemberIds.AsSpan().SequenceEqual(row.MemberIds) &&
        edit.Selector == SummaryEditSelector.Capture(row) &&
        edit.OriginalText == SummaryInlineText(row, SummaryColumnKey(column)) &&
        edit.Mode == _summaryMode && edit.Nonce == _scopedReadNonce &&
        edit.Connection == _sqlConnectionString && edit.Contract == _contractId &&
        (edit.TransportFilterVersion is null || edit.TransportFilterVersion == _summaryTransportFilterVersion) &&
        (edit.GroupIdentitySort is null || edit.GroupIdentitySort == _summarySort) &&
        edit.Visit == _summaryFeedVisit && edit.LoadVersion == _summaryLoadVersion &&
        ReferenceEquals(edit.Cursor, _scopedSummaryCursor) &&
        ReferenceEquals(edit.Owner, _scopedCursor) &&
        (ReferenceEquals(edit.Observed, _summaryFeedObserved) ||
            _summaryFeedObserved is { } observed && observed.Version == edit.Observed.Version &&
            observed.IsCompletedContinuationOf(edit.Observed));

    // The common write owner updates status and edit availability before
    // reserving a FIFO ticket. Those callbacks may replace the displayed
    // owner. Do not call readiness predicates that see our own pending write.
    private bool ScopedSummaryInlineAdmissionCurrent(ScopedSummaryInlineEdit edit) =>
        !_detached && _visibleEstimateMode == "summary" && SummaryPanel.IsVisible &&
        !_summarySearchDirty && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
        _summaryDeferredRows is null &&
        ScopedSummaryInlinePublicationCurrent(edit, edit.Row, edit.Column) &&
        !SummaryKnownDerivedArea(edit.Row,edit.Field) && (SummaryMountedAt(edit.Row,edit.MountedSlot) || SummaryRowMounted(edit.Row)) && edit.Unfiltered == ScopedSummaryUnfiltered &&
        ReferenceEquals(edit.NumericOriginals, _scopedSummaryNumbers) &&
        (edit.LinkedQuantity is null || edit.LinkedQuantity.Owner()) &&
        (edit.LinkedSystemWorkGroup is null||edit.LinkedSystemWorkGroup.Owner()) &&
        (edit.ScalarSupplier is null || ReferenceEquals(edit.ScalarSupplier, SummarySupplierScalarLeaf(edit.Row, edit.Field))) &&
        (edit.SingleSaleBasis is null || ReferenceEquals(edit.SingleSaleBasis, _scopedSummaryFinancial)) &&
        (edit.SinglePlanOriginal is null ||
            _scopedSummaryPlans?.TryGetValue(edit.Row.PositionId, out var plan) == true &&
            ReferenceEquals(edit.SinglePlanOriginal, plan)) &&
        string.Equals(edit.SingleWorkSupplier, SingleSummaryWorkSupplier(edit.Row, edit.Field), StringComparison.Ordinal) &&
        ReferenceEquals(edit.Articles, _scopedSummaryArticles) &&
        ReferenceEquals(edit.Data, _costSummaryData);

    private static SummaryRateInput SummaryRatePlan(ScopedSummaryInlineEdit edit)
    {
        var column = edit.Field;
        if (edit.NumericOriginals is not { } originals || edit.Data is not { } data ||
            ScopedSummaryNumericField(column) is not { } numericField)
            throw new SqlWriteDependencyException("Недоступны исходные значения цены Сводной.");
        return new SummaryRateInput(column, numericField, edit.Mode, edit.Selector.Kind, edit.Selector.SystemId,
            edit.Selector.Name, edit.Selector.Unit, edit.Selector.SupplierGroup, edit.SingleWorkSupplier, edit.MemberIds, data.Rows, originals,
            edit.Unfiltered, edit.Nonce, edit.ScalarSupplier);
    }

    private (IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Ticket)?
        CaptureCostCurrentLiteralPrice(ScopedSummaryInlineEdit edit,string input)
    {
        var sale=edit.Field=="m_uprice";
        var quantity=edit.Field=="qty";
        if(edit.Field is not ("m_uprice" or "m_ucost" or "qty") || edit.FinancialRoot is not null ||
            (quantity?edit.CostCurrentQuantity is null || edit.SinglePlanOriginal is not null || edit.CompanyQuantityBasis is not null:
                edit.CostCurrentQuantity is not null || (sale?edit.SinglePlanOriginal is not null:edit.SinglePlanOriginal is null)) || edit.IsComplexGroup ||
            _estimate is not {} document || !ScopedSummaryInputReady(document) || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            _summaryMode!="kp" || _summarySort!="kp" || !edit.Unfiltered || !ScopedSummaryUnfiltered ||
            _summarySalePreviewOwner is not null || _summaryMoneyDrafts.Count!=0 || _summaryPaintedGroups.Count!=0 ||
            edit.SingleSaleBasis is not {} cost || !ReferenceEquals(cost,_scopedSummaryFinancial) ||
            edit.MemberIds is not [var id] || edit.Row is not {Kind:"pos",PositionId:var rowId,IsTransport:false,IsWork:false,
                HasKids:false,IsFact:false,SupplierGroupKey:null,SupplierMixed:false,MemberIds:[var member]} || id!=rowId || id!=member ||
            _scopedEstimateIdentity is not {} identity || !identity.Rows.TryGetValue(id,out var parentRow) ||
            SqlEstimateIdentityOriginal.Summary(parentRow) || identity.HasChildren(id) ||
            edit.Data is not {} data || !ReferenceEquals(data,_costSummaryData) ||
            !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id,SqlServerCostSummary.PreviewRowId,out var row) ||
            row is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false,
                NativeComponents:{Complete:true,Count:0}} ||
            row.SystemId!=edit.Row.SystemId || row.Name!=edit.Row.Name || row.Unit!=edit.Row.Unit || row.Supplier!=edit.Row.SupplierRaw ||
            NumberText.QtyText(row.Qty)!=edit.Row.QtyRaw || SummaryMoneyDisplay.Unit(row.UPrice,false,true).Raw!=edit.Row.PriceUnitRaw ||
            row.Plan!=row.UCost || _scopedSummaryPlans is not {} plans || !plans.TryGetValue(id,out var operand) ||
            operand.Plan.Identity.SystemId!=row.SystemId || (operand.Plan.Identity.Name.Value as string??"")!=row.Name ||
            (operand.Plan.Identity.Unit.Value as string??"")!=row.Unit || SummaryPlanDisplay(operand.Plan.Price)!=row.Plan ||
            row.NativeReadValues?.SalePair is not {} raw || !operand.Sale.Price.MatchesNative(raw.Price) ||
            operand.Quantity?.MatchesNative(raw.Qty)!=true)return null;
        if(quantity)
        {
            if(edit.CostCurrentQuantity is not {} opened ||
                !opened.Matches(CostCurrentSummaryQuantity(edit.Row,edit.Field,document)) ||
                !ReferenceEquals(opened.Financial,cost) || !ReferenceEquals(opened.Plans,plans) ||
                !ReferenceEquals(opened.Operand,operand) || !ReferenceEquals(opened.Native,row))return null;
        }
        else if(sale)
        {
            if(!ReferenceEquals(cost,ScopedSummarySingleSaleBasis(edit.Row,edit.Field,document)))return null;
        }
        else if(!ReferenceEquals(edit.SinglePlanOriginal,operand) ||
            !ReferenceEquals(operand,ScopedSummarySinglePlanOriginal(edit.Row,edit.Field,document)) ||
            row.NativeCostValues is not {SupplierKnown:true} costs || !costs.MatchesBefore("purchase_price",operand.Plan.Price) ||
            !costs.MatchesBefore("cost_price",operand.Fact))return null;
        if(CaptureCostCurrentPriceTicket(cost,edit.Cursor,edit.Owner,edit.Observed,_summaryFeedBasis,_summaryFeedObserved,
                _summaryFeedKinds,edit.Nonce,edit.Connection,edit.Session,id,operand,row.NativeProcurementId,row.Qty,
                quantity?"qty":sale?"price":"purchase_price",input) is not {} ticket)return null;
        return (plans,ticket);
    }

    private async Task SubmitScopedSummarySinglePriceAsync(ScopedSummaryInlineEdit edit, string input, SummaryRateInput? native = null,
        Func<bool>? selectionCurrent = null,LinkedSummaryWorkDispatch? linkedWorkDispatch=null)
    {
        LinkedSummaryWorkLane? linkedWork=null;
        var ids = edit.MemberIds;
        var session = _scopedSession;
        var quantity=edit.CostCurrentQuantity;
        var graphField = quantity is not null ? "qty" : edit.Field is "w_ucost" or "w_usell" ? ScopedSummaryNumericField(edit.Field)! :
            edit.SinglePlanOriginal is null ? "price" : "purchase_price";
        var field = native?.Field ?? graphField;
        var name = edit.Row.Name;
        var recovery = linkedWorkDispatch?.Recovery??_cellRecovery.Begin(ids, field, input, name);
        var preparing = false;
        Action<PendingCellOutcome>? pricePreview = null;
        CostPurchasePaint? quantityPaint=null;
        (IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Plans,SqlFinancialGraphCommand.FinancialRootSeries.Reservation Ticket)? selected=null;
        bool Current() => session == _scopedSession && selectionCurrent?.Invoke() != false && ScopedSummaryInlineAdmissionCurrent(edit) &&
            (linkedWorkDispatch is null || OwnsLinkedSummaryWorkDispatch(linkedWorkDispatch)) &&
            (native is null || native.Name == edit.Row.Name && native.Unit == edit.Row.Unit) &&
            (selected is not {} exact || exact.Ticket.Field==field && ReferenceEquals(exact.Plans,_scopedSummaryPlans) &&
                _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered && SummaryDisplayOwnerCurrent &&
                edit.SingleSaleBasis is {} cost && CostCurrentPriceOwner(cost,edit.Cursor,edit.Owner,edit.Observed,
                    _summaryFeedBasis,_summaryFeedObserved,_summaryFeedKinds,edit.Nonce,edit.Connection,edit.Session) &&
                cost.FinancialRoots?.OwnsReservation(cost.Original,exact.Ticket,null)==true);
        try
        {
            var basis = edit.SingleSaleBasis;
            if (native is null && basis is null || !Current())
                throw new SqlWriteDependencyException("Изменился исходный снимок цены Сводной.");
            if(native is null)selected=CaptureCostCurrentLiteralPrice(edit,input);
            var addressedPlanningWork = native is null && selected is null && quantity is null && ids.Length==1 &&
                !edit.IsComplexGroup && edit.SinglePlanOriginal is null && field is ("work_cost" or "work_sell")
                ? CaptureLinkedSummaryWorkNativeOffer(edit,input,linkedWorkDispatch?.Tail?.Change):null;
            if(quantity is not null)
            {
                if(selected is not {} exact || basis is null ||
                    ProjectSummaryRootMoney(edit.Row,quantity.Native,quantity.Data,exact.Ticket.Change,Current,
                        graph=>basis.FinancialRoots!.OwnsCommand(graph,basis.Original,exact.Ticket.Position,"qty",exact.Ticket),
                        exact.Ticket) is not {} paint)
                    throw new SqlWriteDependencyException("Current Summary quantity original is no longer admitted.");
                quantityPaint=paint;
            }
            AttachSaveCloseGuard();
            _scopedWritePending = true;
            preparing = true;
            Interlocked.Increment(ref _pendingWrites);
            if(quantityPaint is not null)
                pricePreview=quantityPaint.Begin() ?? throw new SqlWriteDependencyException("Current Summary quantity preview is no longer admitted.");
            else pricePreview = BeginScopedSummarySalePreview(edit, input);
            var lookup = SummaryDisplayLookup(edit.Data!);
            var (prepared, money, rates, groupDraft, groupMoney) = await Task.Run(async () =>
            {
                SqlFinancialGraphCommand? rest=null;
                if(addressedPlanningWork is {} work)
                {
                    rest=await TryPrepareLinkedSummaryWorkNativeAsync(work,edit.Nonce,edit.Connection,input,session);
                    if(rest is not null)StartupTrace.Mark("summary_addressed_rest_copy_planning_work");
                }
                if(native is null && selected is null && quantity is null && field=="price" &&
                    edit.SinglePlanOriginal is null && !edit.IsComplexGroup && ids.Length==1)
                {
                    rest=await TryPrepareRestCopyPriceAsync(basis,edit.Cursor,edit.Nonce,edit.Connection,ids.Single(),input,session);
                    if(rest is not null)StartupTrace.Mark("summary_addressed_rest_copy_sale");
                }
                if(native is null && selected is null && quantity is null && field=="purchase_price" && !edit.IsComplexGroup &&
                    ids.Length==1 && basis is not null && edit.SinglePlanOriginal is {} linked &&
                    SqlFinancialGraphCommand.SupportsLinkedMaterialsPlannedPurchase(basis.Original,linked))
                {
                    rest=await TryPrepareRestCopyPriceAsync(basis,edit.Cursor,edit.Nonce,edit.Connection,ids.Single(),input,session,
                        field:"purchase_price",costPlan:linked);
                    if(rest is null)throw new SqlWriteDependencyException("Linked Summary literal plan proof changed.");
                    StartupTrace.Mark("summary_addressed_rest_copy_purchase");
                }
                SqlFinancialGraphCommand? addressedGroup=null;
                if(edit.LinkedSystemWorkGroup is {} groupOffer)
                {
                    addressedGroup=await TryPrepareLinkedSummarySystemWorkNativeAsync(groupOffer,edit.Nonce,edit.Connection,input,session);
                    if(addressedGroup is not null)StartupTrace.Mark("summary_addressed_linked_system_work");
                }
                SqlWritePreparedCommand Prepare()
                {
                    if (native is not null) return PrepareScopedSummaryRateCommand(native, input, session);
                    if(edit.LinkedSystemWorkGroup is {} linkedGroup)
                    {
                        var grouped=addressedGroup??SqlFinancialGraphCommand.CreateLinkedSystemWork(linkedGroup.Native,input,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(grouped.Intent,grouped);
                    }
                    var position = ids.Single();
                    var command = rest ?? (selected is {} exact
                        ? basis!.FinancialRoots!.Prepare(basis.Original,exact.Ticket,Guid.NewGuid(),session)
                        : field is "work_cost" or "work_sell"
                            ? SqlFinancialGraphCommand.CreateSummaryWork(basis!.Original, position, field, input, Guid.NewGuid(), session)
                            : edit.SinglePlanOriginal is { } operand
                                ? SqlFinancialGraphCommand.CreateMaterialsPlannedPurchase(basis!.Original, operand,
                                    input, Guid.NewGuid(), session)
                                : SqlFinancialGraphCommand.CreateCells(basis!.Original, "price",
                                    new Dictionary<long, string> { [position] = input }, Guid.NewGuid(), session));
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                }
                var command = Prepare();
                if(linkedWorkDispatch?.Tail?.Change is {} reserved && (basis is null || command.Adapter is not SqlFinancialGraphCommand exactWork ||
                    !ReferenceEquals(exactWork.Original,basis.Original) || !command.Intent.Changes.SequenceEqual([reserved]) ||
                    !SqlLinkedFinancialGraph.Same(basis.Original.Graph.ProjectCell(reserved),exactWork.ExpectedGraph)))
                    throw new SqlWriteDependencyException("Linked Summary deferred exact command changed.");
                // The selected quantity painter already owns its exact
                // single-row money. Do not prepare the same result twice.
                var rows = quantity is not null ? new Dictionary<long,CostSummaryRow>() :
                    SqlServerCostSummary.PreparedMoneyRows(lookup, ids, command.Intent.Changes);
                var rateFrame = quantity is not null ? null : EstimateGroups.PreparedRates(ids,field,command.Intent.Changes,
                    financialGraph: !edit.IsComplexGroup && command.Adapter is SqlFinancialGraphCommand);
                var draft = edit.IsComplexGroup ? PrepareSummaryMoneyDraft(command,rows) : null;
                var selector = edit.Selector;
                var label = draft is {Complete:true} && rateFrame is not null
                    ? PreparedSummaryMoneyLabel(selector.Kind,selector.PositionId,selector.IsTransport,ids,rows) : null;
                return (command,rows,rateFrame,draft,label);
            });
            _scopedWritePending = false;
            Interlocked.Decrement(ref _pendingWrites);
            preparing = false;
            if (!Current()) throw new SqlWriteDependencyException("Сводная изменилась во время подготовки цены.");
            if(linkedWorkDispatch is {} dispatch)
            {
                if(!OwnsLinkedSummaryWorkDispatch(dispatch) || dispatch.Prepared is not null)
                    throw new SqlWriteDependencyException("Linked Summary deferred ticket changed.");
                dispatch.Prepared=prepared;
            }
            if (edit.IsComplexGroup)
            {
                // The native group and canonical dependent rows stay detached
                // until this actual command is admitted, not merely prepared.
                await SubmitScopedCellAsync(prepared, ids, name, field, input, ownerBeforeAdmission: Current, preparedRecovery: linkedWorkDispatch?.Recovery, linkedWorkDispatch:linkedWorkDispatch,
                    cellOutcome: outcome => NotifyPendingCellOutcome(pricePreview, outcome), displayAccepted: () =>
                    {
                        if (!Current()) return;
                        var tentative=pricePreview;pricePreview=null;
                        var exact = edit.LinkedSystemWorkGroup is null?BeginAdmittedSummaryGroupRate(edit,rates,groupMoney):BeginAdmittedSummaryGroupRate(edit,rates,null);
                        NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected);
                        if (!Current()) { NotifyPendingCellOutcome(exact,PendingCellOutcome.Rejected); return; }
                        // This first linked System route paints the exact rate only.
                        // Authoritative Summary reload owns fixed-stage totals.
                        if(edit.LinkedSystemWorkGroup is null)
                            pricePreview = WithSummaryDraft(exact,prepared,groupDraft!,groupEdit:edit);
                        else pricePreview=exact;
                    });
            }
            else
            {
                await SubmitScopedCellAsync(prepared, ids, name, field, input, ownerBeforeAdmission: Current, preparedRecovery: linkedWorkDispatch?.Recovery, linkedWorkDispatch:linkedWorkDispatch,
                    cellOutcome: outcome => NotifyPendingCellOutcome(pricePreview, outcome), displayAccepted: () =>
                    {
                        if(quantityPaint is not null)
                        {
                            if(!Current()) { NotifyPendingCellOutcome(pricePreview,PendingCellOutcome.Rejected); return; }
                            var promoted=quantityPaint.Prepared?.Invoke(prepared);
                            if(promoted is not null)
                            {
                                var prior=pricePreview;
                                pricePreview=outcome=>{try{NotifyPendingCellOutcome(prior,outcome);}finally{NotifyPendingCellOutcome(promoted,outcome);}};
                            }
                            return;
                        }
                        // The actual FIFO admission, not preparation or the
                        // editor's formatted input, now owns this scalar.
                        var tentative=pricePreview;pricePreview=null;
                        NotifyPendingCellOutcome(tentative,PendingCellOutcome.Rejected);
                        if(!Current())return;
                        var exact=BeginAdmittedSummarySingleRate(edit,rates,money,prepared);
                        if(!Current()) { NotifyPendingCellOutcome(exact,PendingCellOutcome.Rejected);return; }
                        pricePreview=WithSummaryAggregate(exact,prepared,exact is null ? null : money);
                        if(linkedWorkDispatch is null && exact is not null && pricePreview is not null && field is ("work_cost" or "work_sell")) linkedWork=AnchorLinkedSummaryWork(edit,prepared);
                    });
            }
        }
        catch (Exception ex)
        {
            NotifyPendingCellOutcome(pricePreview, PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally
        {
            if (preparing)
            {
                _scopedWritePending = false;
                Interlocked.Decrement(ref _pendingWrites);
            }
            if(linkedWork is not null) await FinishLinkedSummaryWorkAsync(linkedWork);
            if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
        }
    }

    private static string? SummaryInlineText(SummaryRow row, string column) => column switch
    {
        "name" => row.Name, "unit" => row.Unit, "qty" => row.QtyRaw,
        "supplier" => row.SupplierRaw,
        "m_ucost" => row.CostUnitRaw, "m_uprice" => row.PriceUnitRaw,
        "m_mcost" => row.MCostText, "m_msell" => row.MSellText,
        "w_ucost" => row.WorkCostRaw, "w_usell" => row.WorkSellRaw,
        "markup" => row.MarkupText,
        "t_cost" => row.TotalCostText, "t_sell" => row.TotalSellText,
        _ => null
    };

    // A composed physical row has a protected family, not the independent
    // quantity witness. Explain the refusal even while a prior edit is saving.
    // This is a status only; it never broadens or changes edit admission.
    private string? SummaryFamilyQuantityRefusalReason(SummaryRow? row,string column)
    {
        // HasKids is a *cost display* flag. Unpriced or outside-KP children
        // do not contribute a subtotal, but still participate in the native
        // writer's incoming-family guard. Require the exact complete native
        // membership from this same mounted publication, not that display flag.
        if(_scopedReadNonce is null || (column!="qty" && column!="m_ucost") || _summaryMode!="kp" ||
            !_isKp || _doc.IsStage || _estimate is not {Locked:false} ||
            row is not {Kind:"pos",IsTransport:false,SupplierGroupKey:null,MemberIds:[var member]} ||
            member<=0 || member!=row.PositionId || !SummaryRowMounted(row) || !SummaryDisplayOwnerCurrent ||
            _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            _costSummaryData is not {Origin:{ } origin} data || origin.ContractId!=_contractId ||
            !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,member,SqlServerCostSummary.PreviewRowId,out var native) ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || NumberText.QtyText(native.Qty)!=row.QtyRaw ||
            native.Kids!=row.HasKids || native.Work!=row.IsWork || native.Fact!=row.IsFact)return null;
        if(column=="m_ucost")
        {
            // Use the same exact native area family as Materials. Invoice fact
            // or linked/stale evidence must not be described as a plan edit.
            if(row.IsWork || row.IsFact || native is not { ProcurementIdentityKnown:true, NativeProcurementId:>0, FactPrice:null } ||
                !SummaryKnownDerivedArea(row,"qty") || _scopedEstimateIdentity is not {} identity ||
                !identity.Rows.TryGetValue(member,out var root) || !DerivedPurchaseRoute(identity,root,member,row.SystemId,row.Name,row.Unit)) return null;
            return DerivedPurchaseRefusalMessage;
        }
        // A collapsed m² row is a calculated quantity, not an ordinary family
        // awaiting write support. Use the existing native area guard and the
        // actual child editor route; never offer a direct parent edit.
        if(SummaryKnownDerivedArea(row,column))
            return "Площадь м² рассчитывается автоматически. В Смете раскройте строку стрелкой и измените количество или м² за ед. вложенных позиций.";
        if(native.NativeComponents is not {Complete:true,Count:>0})return null;
        return "Количество составной позиции в Сводной пока нельзя изменить: требуется проверка дочерних строк.";
    }

    // The shell status is diagnostic-only. Reuse the existing visible title
    // frame: no popup, focus transfer, extra row or table geometry change.
    private void ShowSummaryFamilyQuantityRefusal(DataGridBeginningEditEventArgs e,string reason)
    {
        SetStatus(reason,true);
        SummaryView?.ShowQuantityRefusal(e,reason);
    }

    private string SummaryUnavailableEditReason(SummaryRow? row, string column)
    {
        if(SummaryFamilyQuantityRefusalReason(row,column) is {} familyReason)return familyReason;
        if (_scopedReadNonce is not null && row is { Kind: "pos", HasKids: false } &&
            column is ("m_ucost" or "w_ucost" or "w_usell") && _estimate is { } estimate &&
            ScopedSummaryInputReady(estimate))
        {
            if (column == "m_ucost" && row.IsFact)
                return "Показан факт по счёту; плановый закуп здесь не меняется.";
            if (column is ("w_ucost" or "w_usell") && _scopedSummaryFinancial is { } basis &&
                FinancialBasisCurrent(basis, _scopedSummaryCursor) && basis.Original.Identity is
                    { Kind: "kp", Locked: false, StageOf: null, CompanyId: > 0 })
                return "Недоступен исходный снимок цены СМР этой строки. Обновите Сводную.";
        }
        return "Ячейка недоступна: проверьте актуальность сводной, тип строки и блокировку сметы.";
    }

    // A real return retired the original editor's visit, not its positive
    // scalar receipt. The old reader can authorize one fresh independent
    // quantity or price editor on that exact frame, but is never a new writer owner.
    private ScopedSummaryInlineEdit? ContinueReturnedSummaryScalarReadback(object sender,DataGridBeginningEditEventArgs e,string column)
    {
        if(column is not ("m_uprice" or "qty") || _doc.CompanyId is not null || !OrdinaryEstimateMoneyOwner ||
            _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered || !SummaryDisplayOwnerCurrent ||
            _summaryReadOnlyShape || _summaryConfirmedOrder is not null || !ReferenceEquals(sender,SummaryGrid) ||
            SummaryGrid is not {IsReadOnly:false,ItemsSource:{} items} grid || GridEditInteraction.EditingCellContent(grid) is not null ||
            new[]{EstimateGrid,MaterialsGrid,TotalsGrid}.Any(HasGridEdit) ||
            e.Row.Item is not SummaryRow {Kind:"pos",IsTransport:false,IsFact:false,IsWork:false,HasKids:false,
                SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]} row || id<=0 || id!=row.PositionId ||
            !ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row),row) || !SummaryRowMounted(row) || SummaryKnownDerivedArea(row,column) ||
            !SummaryCommandPolicy.CanEdit(row.Kind,column,false,false,1,id,false) ||
            _inputReadback is not {Mode:"summary",Count:1} lease || !InputVisitCurrent(lease) ||
            _scopedCellBurst is not {Running:false,GroupLane:null,CompanyRows:null,Arrival:null,PurchasePair:null,FinancialRootBasis:null,
                LinkedPriceSeries:null,AddressedPurchaseLane:false,CrossNotesJoined:false,SupersededOwnRead:null,
                CostTabOwner:{} oldWriter,CostTabReadOwner:{} oldReader,Accepted:[var first]} burst ||
            !ReferenceEquals(lease.Burst,burst) || oldWriter() || !oldReader() || first.Id==id || first.Field is not ("qty" or "price") ||
            !ExactInputReceipt(burst,first) ||
            NavigableCellTab is not {Mode:"summary",Navigated:true,SummaryOriginReturn:{} returned,Row:SummaryRow origin} tab ||
            !ReferenceEquals(tab.Burst,burst) || !ReferenceEquals(tab.Grid,grid) || !ReferenceEquals(tab.Rows,items) || !returned() ||
            origin.Kind!="pos" || origin.MemberIds is not [var a] || a!=first.Id || origin.PositionId!=a || !SummaryRowMounted(origin) ||
            _scopedReadNonce is not {} nonce || _scopedSummaryCursor is not {IsPartial:false} cursor ||
            _scopedCursor is not {IsPartial:false} parent || _summaryFeedObserved is not {IsPartial:false} seen ||
            !cursor.IsSameCompletedCheckpoint(parent) || !seen.IsSameCompletedCheckpoint(parent) ||
            !ReferenceEquals(cursor,_summaryFeedBasis) || !ReferenceEquals(parent,_scopedSummaryOwner) ||
            _scopedCells is not {} kp || _scopedSummaryNumbers is not {} native || _costSummaryData is not {} data ||
            _summaryAggregateBaseline is not {} baseline || !ReferenceEquals(baseline.AmountSnapshot.Data,data) ||
            _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows) || a is <=0 or >int.MaxValue || id>int.MaxValue ||
            index.MountedPosition((int)a) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} sourceA ||
            index.MountedPosition((int)id) is not {IsVirtual:false,IsGroup:false,IsSub:false,IsAreaSummary:false,OutOfKp:false} sourceB ||
            !SameSummarySalePeer(sourceA.Source,burst,native,kp) || !SameSummarySalePeer(sourceB.Source,burst,native,kp) ||
            !SameWarmRootNumbers(kp,native,a,parent.ProtocolEpoch) || !SameWarmRootNumbers(kp,native,id,parent.ProtocolEpoch) ||
            !SummarySaleLineMatches(origin,sourceA.Source) || !SummarySaleLineMatches(row,sourceB.Source) ||
            ConfirmedSummaryNumberDraft(first) is not {RootWriter:{} writer} draft || !ReferenceEquals(writer,first.Command) ||
            draft.Rows.GetValueOrDefault(a) is not {ProcurementIdentityKnown:true,NativeProcurementId:null,FactPrice:null,Fact:false,Kids:false,Work:false} post)return null;

        // Only A's actual scalar differs. The shared successor owns the same
        // exact settled token after B escapes or appends to this FIFO.
        Func<bool> firstPaint;
        if(first.Field=="qty")
        {
            if(first.Command.Adapter is not SqlPurchasePriceKeyCommand quantity ||
                quantity.ProjectLiteralEstimateNumber() is not {Field:SqlPositionNumericField.Quantity,PositionId:var position,Value.Value:double raw} ||
                position!=a || !double.IsFinite(raw) || raw<0 || raw>(double)NumberText.MaxNumber ||
                post.Qty!=Money.FromDouble(raw) || post.UPrice!=sourceA.Source.Price ||
                !QuantityPreviews.TryGetValue(origin,out var slot) || _costTabPreviews.GetValueOrDefault(slot) is not {Settled:true} paint ||
                !ReferenceEquals(paint.Row,origin) || !slot.OwnsPaint(paint.Edit,true) || origin.PreviewQtyText!=paint.Edit.Text ||
                !SummaryQuantityMoney.TryGetValue(paint.Edit,out var quantityMoney) || !ReferenceEquals(origin.OwnMoney,quantityMoney.Value))return null;
            firstPaint=()=>ReferenceEquals(paint,_costTabPreviews.GetValueOrDefault(slot)) && slot.OwnsPaint(paint.Edit,true);
        }
        else
        {
            if(ReturnedSummaryLiteralSale(first.Command,a) is not double raw || origin.DisplayedPrice(true) is not {} paint ||
                burst.SummaryPrices is not {} saleOwner ||
                !RetainedSummarySaleReadOwner(burst,first,origin,draft.MountedSlot,native,data,raw,paint,saleOwner))return null;
            firstPaint=()=>RetainedSummarySalePaintCurrent(burst,origin,paint,saleOwner);
        }
        if(!SummaryBurstScalarReadyCore(row,column,resumingRead:true,returnedScalar:burst) ||
            CaptureSummaryEdit(row,e.Column,nonce,cursor,parent,seen) is not {IsComplexGroup:false,FinancialRoot:null,
                SingleSaleBasis:null,ScalarSupplier:null,CostCurrentQuantity:null,CompanyQuantityBasis:null,MemberIds:[var target]} fresh || target!=id)return null;

        var session=_scopedSession;var filter=_summaryTransportFilterVersion;var suppliers=_scopedSummarySuppliers;
        var beforeA=sourceA.Source;var beforeB=sourceB.Source;
        // Pin the freshly admitted frame, not the old accepted tab (the real
        // B ticket will replace that tab). A retains its exact receipt and
        // paint, B still passes the ordinary native writer admission.
        bool Owner()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
            OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && _visibleEstimateMode=="summary" &&
            _summaryMode=="kp" && _summarySort=="kp" && ScopedSummaryUnfiltered && SummaryDisplayOwnerCurrent &&
            session==_scopedSession && filter==_summaryTransportFilterVersion && ReferenceEquals(grid,SummaryGrid) &&
            ReferenceEquals(items,grid.ItemsSource) && ReferenceEquals(parent,_scopedCursor) && ReferenceEquals(cursor,_summaryFeedBasis) &&
            ReferenceEquals(seen,_summaryFeedObserved) && ReferenceEquals(suppliers,_scopedSummarySuppliers) && ReferenceEquals(kp,_scopedCells) &&
            ReferenceEquals(baseline,_summaryAggregateBaseline) && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(beforeA,sourceA.Source) && ReferenceEquals(beforeB,sourceB.Source) && GridSelectionScope.IsCurrentRow(grid,origin) &&
            ReferenceEquals(draft,ConfirmedSummaryNumberDraft(first)) && ExactInputReceipt(burst,first) && firstPaint() &&
            ScopedSummaryInlineAdmissionCurrent(fresh);
        return TryRebindReturnedCostScalarReadback(lease,oldWriter,oldReader,Owner)?fresh:null;
    }
    internal void SummaryGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (TryBeginHistoryInput(SummaryGrid,e)) return;
        using var phase=sender is DataGrid grid?GridEditInteraction.MeasureInputPhase(grid,"summary_beginning_edit"):null;
        if(_deferredLinkedNavigation is {Mode:"summary",Active:true}){e.Cancel=!TryBeginDeferredSummaryDraft(e);return;}
        if (_mixedSummaryDraft is { Suspended: true, Reopening: false } parked) parked.Interrupted=true;
        _scopedSummaryInlineEdit = null;
        var column = SummaryColumnKey(e.Column);
        if(_linkedSummaryWorkLane is not null)
        {
            _addressedSummaryPurchase=null;
            _scopedSummaryInlineEdit=ReferenceEquals(sender,SummaryGrid)?BeginLinkedSummaryWork(e,column):null;
            e.Cancel=_scopedSummaryInlineEdit is null;return;
        }
        if(StartupTrace.LiveInputEnabled)
        {
            var field=column is "name" or "unit" or "qty" or "m_ucost" or "m_uprice" or "w_ucost" or "w_usell" or "markup" or "supplier"?column:"other";
            var shape=e.Row.Item is SummaryRow traced ? traced.Kind=="system"?"system":traced.IsMerged?"group":"physical" : "other";
            StartupTrace.LiveMark("live_ui_summary_edit_"+field+"_"+shape);
        }
        // Prefer the same independent root queue over an isolated addressed
        // plan write when a stable alternate view already has its exact
        // native proof. The linked/addressed-only case retains its route.
        bool stableRootPlan=_scopedReadNonce is not null && column=="m_ucost" &&
            (_summarySort!="kp" || !ScopedSummaryUnfiltered) &&
            StableSummaryNumberView(_summaryMode,_summarySort,_summaryMissingOn) &&
            _estimate is {} document && e.Row.Item is SummaryRow candidatePlan &&
            SummaryFinancialRoot(candidatePlan,column,document) is not null;
        _addressedSummaryPurchase = _scopedReadNonce is null || stableRootPlan || _scopedCellBurst?.SummaryGroupLane?.CompanyBasis is not null
            ? null : CaptureSummaryPurchase(e);
        if (_addressedSummaryPurchase is {} purchase && _scopedCellBurst is not null)
        {
            if (!ContinueAddressedCostEdit(purchase,sender,e,"summary"))
            {
                _addressedSummaryPurchase=null;
                e.Cancel=true;
            }
            return;
        }
        // Unproved fields or rows cannot consume the native purchase read lease.
        if (_inputReadback is not null && _scopedCellBurst is {AddressedPurchaseLane:true})
        {
            e.Cancel=true;
            if(SummaryFamilyQuantityRefusalReason(e.Row.Item as SummaryRow,column) is {} familyReason)
                ShowSummaryFamilyQuantityRefusal(e,familyReason);
            return;
        }
        if(_inputReadback is not null && _scopedCellBurst is {CrossNotesJoined:true} && column=="m_uprice" &&
            ReferenceEquals(sender,SummaryGrid) && e.Row.Item is SummaryRow joinedCandidate && _estimate is {Locked:false} &&
            ReferenceEquals(SummaryGrid.ItemContainerGenerator.ItemFromContainer(e.Row),joinedCandidate) && SummaryRowMounted(joinedCandidate) &&
            SummaryCommandPolicy.CanEdit(joinedCandidate.Kind,column,joinedCandidate.IsTransport,joinedCandidate.IsWork,
                joinedCandidate.MemberIds.Length,joinedCandidate.PositionId,false))
            TryContinueJoinedNoteReadback(joinedCandidate,joinedCandidate.PositionId,"price","summary");
        if (_inputReadback is not null && _scopedCellBurst is not null &&
            ReferenceEquals(sender, SummaryGrid) && e.Row.Item is SummaryRow candidateGroup &&
            ReferenceEquals(SummaryGrid.ItemContainerGenerator.ItemFromContainer(e.Row),candidateGroup) &&
            SummaryCommandPolicy.CanEdit(candidateGroup.Kind,column,candidateGroup.IsTransport,candidateGroup.IsWork,
                candidateGroup.MemberIds.Length,candidateGroup.PositionId,_estimate?.Locked!=false) &&
            SummaryGroupWorkAvailable(candidateGroup,column,readingOwn:true))
        {
            if (!TryContinueScopedInputReadback("summary",costGroupReadback:true,
                financialField:ScopedSummaryNumericField(column),companySummaryGroup:candidateGroup)) { e.Cancel=true; return; }
        }
        var returnedScalar=_inputReadback is not null && _scopedCellBurst is {Running:false,CostTabReadOwner:not null}
            ? ContinueReturnedSummaryScalarReadback(sender,e,column):null;
        if (_scopedReadNonce is not null && _saveAwaitingReadback && _reloadCancellation is not null &&
            ReferenceEquals(sender, SummaryGrid) && e.Row.Item is SummaryRow candidate && _estimate is { Locked: false } &&
            ReferenceEquals(SummaryGrid.ItemContainerGenerator.ItemFromContainer(e.Row), candidate) &&
            SummaryCommandPolicy.CanEdit(candidate.Kind, column, candidate.IsTransport, candidate.IsWork,
                candidate.MemberIds.Length, candidate.PositionId, false) && SummaryBurstScalarReady(candidate, column, resumingRead: true))
        {
            if (_scopedCellBurst?.FinancialRootBasis is not null)
            {
                if (!TryContinueScopedInputReadback("summary",candidate.PositionId,
                    financialField:ScopedSummaryIdentityTextField(column)??ScopedSummaryNumericField(column))) { e.Cancel=true; return; }
            }
            else TryContinueScopedInputReadback("summary");
        }
        if (_scopedReadNonce is not null && _scopedWritePending &&
            (e.Row.Item is not SummaryRow quantity || !SummaryBurstScalarReady(quantity, SummaryColumnKey(e.Column)) &&
                !SummaryGroupWorkAvailable(quantity,SummaryColumnKey(e.Column))))
        {
            e.Cancel = true;
            if(SummaryFamilyQuantityRefusalReason(e.Row.Item as SummaryRow,column) is {} pendingFamilyReason)
                ShowSummaryFamilyQuantityRefusal(e,pendingFamilyReason);
            return;
        }
        if (e.Row.Item is not SummaryRow row || !SummaryCellAllowed(row, column))
        {
            if (_addressedSummaryPurchase is not null) return;
            e.Cancel = true;
            if(SummaryFamilyQuantityRefusalReason(e.Row.Item as SummaryRow,column) is {} refusedFamilyReason)
                ShowSummaryFamilyQuantityRefusal(e,refusedFamilyReason);
            else SetStatus(SummaryUnavailableEditReason(e.Row.Item as SummaryRow, column), true);
            return;
        }
        if (_scopedReadNonce is not { } nonce) return;
        if (_scopedSummaryCursor is not { IsPartial: false } cursor ||
            _scopedCursor is not { IsPartial: false } owner ||
            _summaryFeedObserved is not { IsPartial: false } observed ||
            !observed.IsCompletedContinuationOf(cursor))
        {
            e.Cancel = true;
            SetStatus("Сводная: не подтверждён исходный снимок S-01.", true);
            return;
        }
        _scopedSummaryInlineEdit = returnedScalar ?? CaptureSummaryEdit(row, e.Column, nonce, cursor, owner, observed);
        if (_scopedSummaryInlineEdit is null)
        {
            if(StartupTrace.LiveInputEnabled)StartupTrace.LiveMark("live_ui_summary_admission_capture_refused");
            e.Cancel = true;
        }
    }

    private ScopedSummaryInlineEdit? CaptureSummaryEdit(SummaryRow row, DataGridColumn gridColumn,
        string nonce, SqlWriteFeedCursor cursor, SqlWriteFeedCursor owner, SqlWriteFeedCursor observed)
    {
        using var phase=SummaryGrid is {} grid?GridEditInteraction.MeasureInputPhase(grid,"summary_capture_edit"):null;
        var column = SummaryColumnKey(gridColumn);
        var identityTextField = ScopedSummaryIdentityTextField(column);
        var identityTextOriginal = identityTextField is not null ? ScopedSummaryIdentityTextOriginal(row) : null;
        var costTabIdentity = identityTextField is null ? null : SummaryCostTabIdentity(row, identityTextField);
        if (identityTextField is not null && identityTextOriginal is null && costTabIdentity is null) return null;
        // Also freeze the view/filter generation when the Same key is a
        // true physical singleton. This never changes the writer into a group.
        var groupIdentity = _summaryMode=="same" && costTabIdentity is not null && identityTextField is not null;
        // A nonempty search can change to another nonempty search while the
        // old editor still owns its row; Unfiltered alone cannot detect that
        // retired selector. Capture the existing filter generation for rates.
        var groupRate = IsScopedSummaryGroupRate(column) && (SummaryGroupKey(row,_summaryMode) is not null || _scopedCellBurst?.SummaryGroupLane is not null);
        var filteredCompanyWork = !ScopedSummaryUnfiltered && column is ("w_ucost" or "w_usell") &&
            CurrentCompanyWorkRoot(row,ScopedSummaryNumericField(column)!) is not null;
        var root = _estimate is { } rootEstimate ? SummaryFinancialRoot(row,column,rootEstimate) : null;
        var groupRepeat=SummaryGroupRepeatLiteral(row,column);
        var linkedSystemWork=_estimate is {} groupEstimate?CaptureLinkedSummarySystemWork(row,column,groupEstimate):null;
        var currentQuantity=_estimate is {} quantityEstimate ? CostCurrentSummaryQuantity(row,column,quantityEstimate):null;
        var singlePlan = column=="m_ucost" && root is not null ? root.Operand :
            _estimate is { } planEstimate ? ScopedSummarySinglePlanOriginal(row, column, planEstimate) : null;
        return new(row, gridColumn, row.MemberIds.ToArray(), SummaryInlineText(row, column), _summaryMode, cursor, owner, observed,
            nonce, _sqlConnectionString, _contractId, _summaryFeedVisit, _summaryLoadVersion, identityTextField, identityTextOriginal,
            column == "supplier" ? ScopedSummarySupplierOriginal(row) : null, column,
            _costSummaryData, _scopedSummaryNumbers, _scopedSummaryArticles, ScopedSummaryUnfiltered,
            row.IsTransport || column == "supplier" && _summaryMode == "sup" || groupIdentity || groupRate || filteredCompanyWork ? _summaryTransportFilterVersion : null,
            linkedSystemWork is {} groupWork?groupWork.Tab:currentQuantity is {} quantity ? quantity.Financial : singlePlan is not null ? _scopedSummaryFinancial :
                root is not null && column is ("m_uprice" or "w_ucost" or "w_usell") ? root.Basis :
                _estimate is { } estimate ? ScopedSummarySingleSaleBasis(row, column, estimate) ??
                    ScopedSummarySingleWorkBasis(row, column, estimate) : null, singlePlan, costTabIdentity)
        {
            FinancialRoot = root, Session = _scopedSession, CostCurrentQuantity=currentQuantity, LinkedSystemWorkGroup=linkedSystemWork,
            MountedSlot=SummaryMountedAt(row,_summaryLastMountedSlot)?_summaryLastMountedSlot:-1,
            GroupLanePhysical=root?.GroupLane is not null || _scopedCellBurst?.SummaryGroupLane is not null && row.Kind=="pos" && IsScopedSummaryRate(column) &&
                (_summaryMode=="kp" || _summaryMode=="sup" && SummarySupplierScalarLeaf(row,column) is {IsProcurementAbsent:true}),
            GroupRateRepeat=groupRepeat is not null,
            // Markup shares the sale target, but its editor shows a percent.
            NativeLiteral = root?.GroupLiteral ?? groupRepeat ?? (column=="markup" && root?.Previous is not null ? row.PreviewMarkupText :
                column!="markup" && ScopedSummaryNumericField(column) is {} rootField
                    ? PreviousFinancialRootField(root?.Previous,rootField)?.Input : null),
            CompanyQuantityBasis = _estimate is { } current ? ScopedSummaryCompanyQuantityBasis(row, column, current) : null,
            LinkedQuantity = _estimate is {} linkedEstimate ? CaptureSummaryLinkedQuantity(row,column,linkedEstimate) : null,
            SingleWorkSupplier = SingleSummaryWorkSupplier(row, column),
            ScalarSupplier = SummarySupplierScalarLeaf(row, column),
            IsComplexGroup = row.IsMerged || row.IsSystemHeader || _summaryMode=="same" && IsScopedSummaryGroupRate(column),
            GroupIdentitySort = groupIdentity ? _summarySort : null,
            Selector = SummaryEditSelector.Capture(row),
            RecoveryLabel = row.Name
        };
    }

    internal void SummaryGrid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (PrepareHistoryInput(SummaryGrid,e)) return;
        if(PrepareDeferredSummaryDraft(sender,e))return;
        var captured=_scopedSummaryInlineEdit;
        if (SummaryColumnKey(e.Column) == "supplier" && _scopedReadNonce is null)
        {
            var supplierNames = SummaryRecs.Select(p => p.Supplier).ToArray();
            SupplierCompletion.AttachDeferredNames(e.EditingElement, supplierNames, 32, CancellationToken.None, _sqlConnectionString);
        }
        // A resumed raw draft owns focus and its exact selection. Do not schedule
        // the usual Loaded SelectAll after restoring the user's caret.
        if (_mixedSummaryDraft is { Reopening: true } draft && ReferenceEquals(draft.Edit.Row,e.Row.Item) &&
            ReferenceEquals(draft.Edit.Column,e.Column)) {RememberSummaryEditor(captured,e);return;}
        if (sender is DataGrid grid) GridEditInteraction.FocusTextEditor(grid, e, trackAcceptedEditor: _scopedReadNonce is not null && captured is not null && SummaryColumnKey(e.Column)!="supplier");
        RememberSummaryEditor(captured,e);
        if(_scopedSummaryInlineEdit is {NativeLiteral:{} repeatText} repeat &&
            (repeat.FinancialRoot is not null || repeat.GroupRateRepeat) &&
            ReferenceEquals(repeat.Row,e.Row.Item) && ReferenceEquals(repeat.Column,e.Column))
        {
            OpenFinancialRootRepeatLiteral(e,repeatText);
            return;
        }
        if (_scopedSummaryInlineEdit is { Mode:"kp", Field:"m_uprice" or "qty", MemberIds:[var id] } edit &&
            ReferenceEquals(edit.Row,e.Row.Item) && ReferenceEquals(edit.Column,e.Column) &&
            edit.Row is { Kind:"pos", IsFact:false, IsWork:false, HasKids:false, SupplierRaw.Length:0 } row &&
            id==row.PositionId && ReferenceEquals(edit.Data,_costSummaryData) && ScopedSummaryInlineAdmissionCurrent(edit))
        {
            var companyBasis=edit.Field=="qty" ? edit.CompanyQuantityBasis : edit.SingleSaleBasis;
            if(companyBasis is null || ReferenceEquals(companyBasis,_scopedSummaryFinancial))
                OpenCostLiteral(e,edit.NumericOriginals,edit.Cursor,id,row.SystemId,
                    edit.Field=="qty" ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice,
                    edit.OriginalText,edit.Field=="qty" ? NumberText.QtyText : Money.EditorText,text=>edit.NativeLiteral=text,companyBasis);
        }
    }

    internal void SummaryGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        using var inputTiming = GridEditInteraction.MeasureCellCommit(sender, e);
        if(sender is DataGrid acceptedGrid && GridEditInteraction.TryFinishAcceptedCellEdit(acceptedGrid,e))return;
        if (EndHistoryInput(SummaryGrid,e)) return;
        if(EndDeferredSummaryDraft(sender,e))
        {
            if(sender is DataGrid borrowedGrid)
                GridEditInteraction.FinishRowAfterCellEdit(borrowedGrid,e,DispatcherPriority.Loaded,()=>!_detached&&ReferenceEquals(borrowedGrid,SummaryGrid),FlushDeferredSummaryRows);
            return;
        }
        var endingEditor=GridEditInteraction.FindTextEditor(e.EditingElement);
        var exactOrigin=SummaryEditorOriginal(e,endingEditor);
        if (_mixedSummaryDraft is {Reopening:true} resuming && e.EditAction==DataGridEditAction.Commit &&
            ReferenceEquals(resuming.Edit.Row,e.Row.Item) && ReferenceEquals(resuming.Edit.Column,e.Column))
        { e.Cancel=true; return; } // Reentrant focus/property notification, never an explicit subsequent Enter.
        var grid=sender as DataGrid;var visit=_summaryFeedVisit;var source=grid?.ItemsSource;
        try { EndSummaryCellEdit(sender,e,endingEditor,exactOrigin); }
        finally
        {
            // Capture the resolved native editor AFTER its accepted marker,
            // including untouched input and a template realized at commit.
            if(grid is not null && visit==_summaryFeedVisit && ReferenceEquals(source,grid.ItemsSource))
                GridEditInteraction.FinishRowAfterCellEdit(grid,e,DispatcherPriority.Loaded,
                    ()=>!_detached && visit==_summaryFeedVisit && ReferenceEquals(grid,SummaryGrid),
                    FlushDeferredSummaryRows);
        }
    }

    private void EndSummaryCellEdit(object? sender,DataGridCellEditEndingEventArgs e,TextBox? endingEditor,ScopedSummaryInlineEdit? exactOrigin)
    {
        void ClearEdit(ScopedSummaryInlineEdit? edit)
        {
            if(edit is not null && ReferenceEquals(_scopedSummaryInlineEdit,edit))_scopedSummaryInlineEdit=null;
        }
        void ResolvedNativeEditor(string input)
        {
            e.Cancel=false;
            if(_scopedReadNonce is not null && sender is DataGrid ownerGrid && endingEditor?.Text==input)
                GridEditInteraction.MarkAcceptedCellEdit(ownerGrid,e);
        }
        void HandedOff(ScopedSummaryInlineEdit? edit,string input)
        {
            e.Cancel=false;
            // Mark this exact native editor before retiring its application
            // context. A later WPF commit can finish it without a second write.
            if(edit is not null)edit.HandedOffInput=input;
            try { ResolvedNativeEditor(input); }
            catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            finally { ClearEdit(edit); }
        }
        if (e.EditAction != DataGridEditAction.Commit)
        {
            var retired=exactOrigin??(_scopedSummaryInlineEdit is {} active && ReferenceEquals(active.Row,e.Row.Item) &&
                ReferenceEquals(active.Column,e.Column)?active:null);
            if (retired is {IsComplexGroup:true,HandedOffInput:null} && endingEditor is not null)
                PreserveRetiredSummaryGroupDraft(retired,retired.Row,e.Column,endingEditor.Text);
            if(_addressedSummaryPurchase is {} cancelled && ReferenceEquals(cancelled.Row,e.Row.Item) &&
                ReferenceEquals(cancelled.Column,e.Column))_addressedSummaryPurchase=null;
            ClearEdit(retired);
            return;
        }
        if (_addressedSummaryPurchase is {} purchase && ReferenceEquals(purchase.Row,e.Row.Item) && ReferenceEquals(purchase.Column,e.Column))
        {
            if (EndCostPurchase(purchase,e) is bool submitted)
            {
                e.Cancel = !submitted;
                if (submitted)
                {
                    HandedOff(exactOrigin??(_scopedSummaryInlineEdit is {} active && ReferenceEquals(active.Row,e.Row.Item) &&
                        ReferenceEquals(active.Column,e.Column)?active:null),endingEditor?.Text??"");
                    if(ReferenceEquals(purchase,_addressedSummaryPurchase))_addressedSummaryPurchase=null;
                }
                return;
            }
            if (_scopedSummaryInlineEdit is null) { e.Cancel = true; return; }
            if(ReferenceEquals(purchase,_addressedSummaryPurchase))_addressedSummaryPurchase=null; // original scoped editor owns fallback
        }
        if (e.Row.Item is not SummaryRow row) { e.Cancel = true; return; }
        var editor = endingEditor;
        if (editor is null) { e.Cancel = true; return; }
        var column = SummaryColumnKey(e.Column);
        var originalEdit = _scopedSummaryInlineEdit;
        // WPF can finish the older realized editor after BeginningEdit for
        // another row. Never clear or borrow that newer editor's native token.
        if(exactOrigin is not null && (!ReferenceEquals(exactOrigin,originalEdit) || exactOrigin.HandedOffInput is not null))
        {
            if(FinishRetiredSummaryEditor(exactOrigin,editor.Text))
            {
                if(exactOrigin.HandedOffInput==editor.Text)HandedOff(exactOrigin,editor.Text);
                else { ClearEdit(exactOrigin); ResolvedNativeEditor(editor.Text); }
                e.Cancel=false;
                return;
            }
            e.Cancel=true;return;
        }
        // A retired owned editor must not enter the legacy writer even if the
        // new context has no nonce. A legacy editor likewise cannot become owned.
        if (originalEdit is not null || _scopedReadNonce is not null)
        {
            if (originalEdit is null || !ScopedSummaryInlineCurrent(originalEdit, row, e.Column))
            {
                if(exactOrigin is not null && FinishRetiredSummaryEditor(exactOrigin,editor.Text))
                {ClearEdit(exactOrigin);ResolvedNativeEditor(editor.Text);return;}
                e.Cancel = true;
                var preserved = originalEdit is not null &&
                    PreserveRetiredSummaryGroupDraft(originalEdit,row,e.Column,editor.Text);
                SetStatus(preserved
                    ? "Группа изменилась. Введённое значение сохранено в «Несохранённых правках». Отмените ввод и обновите Сводную."
                    : "Сводная изменилась во время ввода. Введённое значение не отправлено; отмените ввод и обновите данные.", true);
                return;
            }
        }
        bool ResolveUnsubmittedSummaryGroup()
        {
            if(originalEdit is not {} draft || draft.HandedOffInput is not null)return false;
            var raw=editor.Text;
            if(PreserveRetiredSummaryGroupDraft(draft,row,e.Column,raw))
            {
                ClearEdit(draft);ResolvedNativeEditor(raw);
                SetStatus("Исходная группа изменилась. Ввод сохранён в «Несохранённых правках».",true);
                return true;
            }
            // A valid draft may still own the displayed parent, yet be unable
            // to join the now-terminal group FIFO (same native target, limit,
            // etc.). Its cancelled CellEditEnding otherwise blocks the very
            // readback it needs. Preserve only this actual unsubmitted editor,
            // never enqueue its raw value against a replacement snapshot.
            if(!ReferenceEquals(draft,exactOrigin) || !draft.IsComplexGroup && !draft.GroupLanePhysical ||
                !IsScopedSummaryGroupRate(column) && draft.FinancialRoot?.GroupLane is null ||
                ScopedSummaryNumericField(column) is not {} field ||
                _scopedCellBurst is not {Running:false,SummaryGroupLane:not null} terminal ||
                !ReferenceEquals(terminal.Document,_estimate) || !ReferenceEquals(terminal.Cursor,draft.Owner) ||
                terminal.Nonce!=draft.Nonce || terminal.Connection!=draft.Connection ||
                draft.Contract!=_contractId || draft.Nonce!=_scopedReadNonce || draft.Connection!=_sqlConnectionString ||
                !CompleteIdleCostGroupLane(terminal,"summary"))return false;
            var unchanged=CostEditorUnchanged(draft.NativeLiteral,draft.OriginalText,raw);
            if(!unchanged && ((column=="markup"?SummaryMarkupInput.Parse(raw) is null:
                    raw.Trim().Length!=0 && NumberText.Parse(raw) is null) ||
                !PreserveComplexCostDraft(draft.MemberIds,column=="markup"?"markup":field,raw,draft.RecoveryLabel,draft.RecoveredDraft,
                    value=>draft.RecoveredDraft=value,"Правка не отправлена: ожидается сверка предыдущей группы Сводной.")))return false;
            ClearEdit(draft);ResolvedNativeEditor(raw);
            if(!unchanged)SetStatus("Ввод не отправлен; значение сохранено в «Несохранённых правках». Повторите после сверки.",true);
            return true;
        }
        if(originalEdit is {DeferredLinkedSystemGroup:true} systemTail)
        {
            if(ReserveLinkedSystemTail(systemTail,editor.Text))HandedOff(systemTail,editor.Text);
            else e.Cancel=true;
            return;
        }
        if(originalEdit is {LinkedWorkRole:not null} linkedWork)
        {
            if(ReserveLinkedSummaryWork(linkedWork,editor.Text))HandedOff(linkedWork,editor.Text);
            else e.Cancel=true;
            return;
        }
        void RefuseUnsubmittedSummaryInput() => e.Cancel=!ResolveUnsubmittedSummaryGroup();
        if (!SummarySnapshotReady && !SummaryBurstScalarReady(row,column) && !SummaryGroupWorkAvailable(row,column)) { RefuseUnsubmittedSummaryInput(); return; }
        if (!SummaryCellAllowed(row, column)) { RefuseUnsubmittedSummaryInput(); return; }
        var text = editor.Text;
        if(originalEdit?.LinkedSystemWorkGroup is not null&&(NumberText.FormulaText(text) is not null||
            SqlServerCostSummary.ValidatePlanningInput(text,out _,out var systemRate) is not null||
            systemRate is not decimal systemLiteralRate||systemLiteralRate<0m))
        {e.Cancel=true;return;}
        // Name and unit carry an identity witness, never a projected number.
        // Their exact owner is checked above and again at FIFO admission.
        if(originalEdit is { FinancialRoot: {GroupLane:null} root, IdentityTextField: null } &&
            (ScopedSummaryNumericField(column) is not {} rootField ||
             !TryFinancialRootProjection(root.Basis,row.PositionId,rootField,out _,out _,out var latest) ||
             !ReferenceEquals(root.Previous,latest)))
        { e.Cancel=true;return; }
        if (CostEditorUnchanged(originalEdit?.NativeLiteral,SummaryInlineText(row,column),text))
        {
            HandedOff(originalEdit,text);
            return;
        }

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
                // Validate material prices before reserving a group as well as a
                // physical row. Invalid input stays in the editor, not in the FIFO.
                if (_scopedReadNonce is not null && OrdinaryEstimateMoneyOwner &&
                    (SummaryGroupKey(row,_summaryMode) is not null ||
                     row is { Kind:"pos", IsWork:false, IsTransport:false, HasKids:false, MemberIds:[var physical] } &&
                     physical==row.PositionId) && ScopedSummaryNumericField(column) is {} ordinaryField)
                {
                    if (SqlServerDatabase.ValidateCellInput(ordinaryField,text,out _,out _,out _) is {} invalid)
                    {
                        SetStatus(invalid,true);
                        e.Cancel=true;
                        return;
                    }
                    break;
                }
                goto case "w_ucost";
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
        if (_scopedReadNonce is not null)
        {
            if (column == "supplier" && originalEdit is { SupplierOriginal: not null })
            {
                ClearEdit(originalEdit); // supplier directory preparation has its own admission, not a confirmed handoff
                _ = SubmitScopedSummarySupplierAsync(originalEdit, text);
                return;
            }
            try
            {
                if (originalEdit is not { } edit || !ScopedSummaryInlineAdmissionCurrent(edit))
                {
                    if(ResolveUnsubmittedSummaryGroup())return;
                    throw new SqlWriteDependencyException("Изменился исходный снимок Сводной.");
                }
                if(edit.LinkedQuantity is {} linked)
                {
                    var submitted=SubmitLinkedCostQuantity(linked,text,()=>ScopedSummaryInlineAdmissionCurrent(edit)&&
                        ReferenceEquals(linked.Grid.CurrentCell.Item,row)&&ReferenceEquals(linked.Grid.CurrentCell.Column,e.Column));
                    if(submitted)HandedOff(edit,text);
                    else RefuseUnsubmittedSummaryInput();
                    return;
                }
                if (edit.FinancialRoot is not null)
                {
                    if (TryQueueSummaryFinancialRoot(edit,text) is bool submitted)
                    {
                        if(!submitted && edit.FinancialRoot.GroupLane is not null)RefuseUnsubmittedSummaryInput();
                        else e.Cancel=!submitted;
                        if(submitted)HandedOff(edit,text);
                        return;
                    }
                }
                if (edit.CostTabIdentity is { } identity)
                {
                    if (edit.IsComplexGroup)
                    {
                        HandedOff(edit,text);
                        _ = SubmitCostTabRootIdentityAsync(identity, 0, edit.Field, text, row.Name, row,
                            () => ScopedSummaryInlineAdmissionCurrent(edit) &&
                                ReferenceEquals(identity, SummaryGroupIdentity(row,edit.Field)),
                            groupMembers:edit.MemberIds,groupData:edit.Data);
                        return;
                    }
                    if (SummaryBurstScalarReady(row, column) &&
                        !SqlEstimateIdentityCommand.RequiresCostTabFamilyProof(identity,_costSummaryData,row.PositionId,edit.Field,text))
                    {
                        var command = CreateMixedAwareRootText(identity, row.PositionId, edit.Field, text, "summary");
                        if (!AcceptSummaryScalar(edit, SqlWriteExecutor.Prepare(command.Intent, command), text))
                        {
                            e.Cancel = true;
                            if (_scopedSummaryInlineEdit is null && ScopedSummaryInlineAdmissionCurrent(edit)) _scopedSummaryInlineEdit = edit;
                        }
                        else HandedOff(edit,text);
                        return;
                    }
                    HandedOff(edit,text);
                    _ = SubmitCostTabRootIdentityAsync(identity, row.PositionId, edit.Field, text, row.Name, row,
                        () => ScopedSummaryInlineAdmissionCurrent(edit) &&
                            ReferenceEquals(identity, SummaryCostTabIdentity(row, edit.Field)));
                    return;
                }
                if(edit.CostCurrentQuantity is {} currentQuantity)
                {
                    if(_estimate is not {} quantityEstimate ||
                        !currentQuantity.Matches(CostCurrentSummaryQuantity(row,column,quantityEstimate)))
                        throw new SqlWriteDependencyException("Current Summary quantity original is no longer admitted.");
                    HandedOff(edit,text);
                    _ = SubmitScopedSummarySinglePriceAsync(edit,text);
                    return;
                }
                if (edit.CompanyQuantityBasis is not null)
                {
                    if (_estimate is not { } estimate ||
                        !ReferenceEquals(edit.CompanyQuantityBasis, ScopedSummaryCompanyQuantityBasis(row, column, estimate)))
                        throw new SqlWriteDependencyException("Изменился исходный снимок количества Сводной.");
                    HandedOff(edit,text);
                    _ = SubmitScopedSummaryCompanyQuantityAsync(edit, text);
                    return;
                }
                if (edit.SingleSaleBasis is not null)
                {
                    HandedOff(edit,text);
                    _ = SubmitScopedSummarySinglePriceAsync(edit, text);
                    return;
                }
                if (IsScopedSummaryRate(column))
                {
                    if(TryQueueSummaryGroupWork(edit,text,()=>HandedOff(edit,text)) is bool grouped)
                    {
                        if(!grouped)RefuseUnsubmittedSummaryInput();
                        else e.Cancel=false;
                        return;
                    }
                    var plan = SummaryRatePlan(edit);
                    if (SummaryBurstScalarReady(row, column))
                    {
                        // This literal one-row route prepares a scalar (and its formula if present), no graph or SQL.
                        using var prepareTiming=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_rate_prepare");
                        var rate = PrepareConfirmedMixedNumber("summary",row.PositionId,plan.Field,text) ?? PrepareScopedSummaryRateCommand(plan,text,_scopedSession,
                            MixedRootNumber("summary",row.PositionId,plan.Field) is {} numeric && ProtectedOrdinaryCostQuantity(numeric,"summary"));
                        prepareTiming?.Dispose();
                        if (IsDirectCostBurstScalarCommand(rate, row.PositionId, plan.Field))
                        {
                            using var acceptTiming=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_rate_accept");
                            if (!AcceptSummaryScalar(edit, rate, text))
                            {
                                e.Cancel = true;
                                if (_scopedSummaryInlineEdit is null && ScopedSummaryInlineAdmissionCurrent(edit))
                                    _scopedSummaryInlineEdit = edit;
                            }
                            else HandedOff(edit,text);
                            return;
                        }
                    }
                    if (_scopedCellBurst is not null) { RefuseUnsubmittedSummaryInput(); return; }
                    HandedOff(edit,text);
                    _ = SubmitScopedSummarySinglePriceAsync(edit, text, plan);
                    return;
                }
                if (column == "markup")
                {
                    if(edit.IsComplexGroup && TryQueueSummaryGroupWork(edit,text,()=>HandedOff(edit,text)) is bool grouped)
                    {
                        if(!grouped)RefuseUnsubmittedSummaryInput();
                        else e.Cancel=false;
                        return;
                    }
                    if(_scopedCellBurst is not null){RefuseUnsubmittedSummaryInput();return;}
                    HandedOff(edit,text);
                    _ = IsScopedSummarySupplierMarkup(row, column)
                        ? SubmitSupplierSummaryMarkupInputAsync(edit, text)
                        : SubmitFinancialSummaryMarkupInputAsync(edit, text);
                    return;
                }
                var prepared = row.IsTransport ? PrepareScopedSummaryTransport(row, column, text) :
                    originalEdit is { IdentityTextField: not null } ? PrepareScopedSummaryIdentityText(originalEdit, text) :
                    PrepareConfirmedMixedNumber("summary",row.PositionId,ScopedSummaryNumericField(column),text) ?? PrepareScopedSummaryNumeric(row,column,text);
                var field = row.IsTransport ? SqlTotalsArticlePolicy.Column(ScopedSummaryTransportArticle(column)!.Value) :
                    originalEdit?.IdentityTextField ?? ScopedSummaryNumericField(column)!;
                if (column == "qty" && row.Kind == "pos" && row.MemberIds is [var position] && position == row.PositionId)
                {
                    if (_scopedCellBurst?.CostTabOwner is not null ||
                        IsDirectCostBurstScalarCommand(prepared, position, "qty") && SummaryBurstScalarReady(row, column))
                    {
                        if (!AcceptSummaryScalar(edit, prepared, text))
                        {
                            e.Cancel = true;
                            if (_scopedSummaryInlineEdit is null && ScopedSummaryInlineAdmissionCurrent(edit)) _scopedSummaryInlineEdit = edit;
                            SetStatus("Количество не отправлено. Дождитесь сверки Сводной.", true);
                        }
                        else HandedOff(edit,text);
                    }
                    else
                    {
                        HandedOff(edit,text);
                        _ = SubmitScalarCostTabQuantityAsync(prepared, ids, row.Name, text, row, () => ScopedSummaryInlineAdmissionCurrent(edit));
                    }
                    return;
                }
                HandedOff(edit,text);
                if (originalEdit?.IdentityTextField is not null)
                {
                    Action<PendingCellOutcome>? label = null;
                    _ = SubmitScopedCellAsync(prepared, ids, row.Name, field, text,
                        ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit),
                        cellOutcome: outcome => NotifyPendingCellOutcome(label, outcome),
                        displayAccepted: () => label = WithSummaryText(BeginCostTabIdentityPreview(row, field, text.Trim()), prepared));
                    return;
                }
                Action<PendingCellOutcome>? transportDisplay = null;
                _ = SubmitScopedCellAsync(prepared, ids, row.Name, field, text,
                    ownerBeforeAdmission: () => ScopedSummaryInlineAdmissionCurrent(edit),
                    cellOutcome: row.IsTransport ? outcome => NotifyPendingCellOutcome(transportDisplay, outcome) : null,
                    displayAccepted: row.IsTransport ? () => transportDisplay = BeginSummaryTransportDisplay(edit, prepared) : null);
            }
            catch (Exception ex)
            {
                e.Cancel = true;
                SetStatus(ex.Message, true);
            }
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
                    purchaseBaseline: baseline, afterIsolatedConflict: afterIsolatedConflict, preservePurchaseGrouping: true,
                    currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision)
                : SqlServerCostSummary.SaveSummaryCells(_sqlConnectionString, _contractId, edits, field, expected,
                    documentBaseline: baseline, currentDocument: _knownDocument, currentDocumentRevision: _knownDocumentRevision));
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
        if (OpenFirstSupplierContinuation(e) || OpenPendingFirstSummarySupplier(e)) return;
        bool MenuReady() => _scopedReadNonce is null ? SummaryWriteReady :
            _estimate is { } estimate && ScopedSummaryInputReady(estimate);
        if (!MenuReady() ||
            ContextMenuTarget.SelectCellRow<SummaryRow>(SummaryGrid, e) is not { Kind: "pos" or "system" } hit ||
            !MenuReady())
        {
            e.Handled = true;
            return;
        }
        var selectedRows = GridSelectionScope.Rows(SummaryGrid);
        var ids = SummarySelectedIds(selectedRows);
        var selection = selectedRows.OfType<SummaryRow>().ToArray();
        var supplierIds = _scopedReadNonce is null ? SummarySupplierIds(selectedRows) : Array.Empty<long>();
        var supplierBatch = CaptureScopedSummarySupplierSelection(selection);
        var contractId = _contractId;
        var revision = _summaryRevision;
        var connection = _sqlConnectionString;
        var nonce = _scopedReadNonce;
        var cursor = _scopedSummaryCursor;
        var owner = _scopedCursor;
        var session = _scopedSession;
        var originals = _scopedSummaryNumbers;
        var estimateAtMenu = _estimate;
        var data = _costSummaryData;
        var mode = _summaryMode;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        bool MenuCurrent() => MenuReady() && MenuOwnerCurrent() &&
            ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit);
        bool MenuOwnerCurrent() => _contractId == contractId &&
            _summaryRevision == revision && connection == _sqlConnectionString && _scopedReadNonce == nonce &&
            ReferenceEquals(estimateAtMenu, _estimate) && ReferenceEquals(data, _costSummaryData) &&
            mode == _summaryMode && visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            (nonce is null || session == _scopedSession && ReferenceEquals(owner, _scopedCursor) &&
                ReferenceEquals(cursor, _scopedSummaryCursor) && ReferenceEquals(originals, _scopedSummaryNumbers));
        var supplierMarkup = CreateScopedSummarySupplierMarkupMenuItem(selection, hit, MenuOwnerCurrent);
        if (ids.Count == 0 && supplierIds.Length == 0 && supplierBatch is null && supplierMarkup is null &&
            !IsScopedSummarySupplierHeading(hit) && !IsScopedSummarySystemHeading(hit) &&
            !IsScopedSummaryLegalMainSystemHeading(hit) && !IsScopedSummaryLinkedPlanSystemHeading(hit))
        {
            e.Handled = true;
            return;
        }
        var menu = new ContextMenu();
        var scopedMarkupReady = nonce is not null && ScopedSummaryMarkupReady(ids, allRows: false, capturedRows: selectedRows);
        // The Python action has no icon.
        var item = new MenuItem { Header = "Наценка на СМР…", IsEnabled = _estimate?.Locked == false &&
            (nonce is null || scopedMarkupReady) };
        item.Click += (_, _) =>
        {
            if (SummarySnapshotReady && _estimate?.Locked == false &&
                MenuCurrent() && new HashSet<long>(ids).SetEquals(SummarySelectedIds()))
                _ = SummaryMarkupAsync(ids, allRows: false);
            else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
        };
        if (ids.Count > 0) menu.Items.Add(item);
        if (supplierMarkup is not null) menu.Items.Add(supplierMarkup);
        if (scopedMarkupReady && _scopedSummaryFinancial is { } fillBasis &&
            ScopedSummaryFillEmptyMarkupScope(selection, ids.Count, fillBasis.Original) &&
            EmptySummaryWorkSellTargets(fillBasis.Original, ids).Any())
        {
            var fill = new MenuItem { Header = "Заполнить пустую розницу СМР…" };
            fill.Click += async (_, _) =>
            {
                if (MenuCurrent() && new HashSet<long>(ids).SetEquals(SummarySelectedIds()) &&
                    ReferenceEquals(fillBasis, _scopedSummaryFinancial))
                    await ApplyScopedSummaryMarkupAsync(ids, allRows: false, onlyEmpty: true);
                else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            };
            menu.Items.Add(fill);
        }
        if (supplierIds.Length > 0)
        {
            var supplier = new MenuItem { Header = $"Поставщик для выбранных ({supplierIds.Length})…" };
            supplier.Click += async (_, _) =>
            {
                if (MenuCurrent()) await SummarySupplierAsync(contractId, revision, supplierIds);
                else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            };
            menu.Items.Add(supplier);
        }
        if (selection.Length == 1 && ReferenceEquals(selection[0], hit) && nonce is not null &&
            cursor is { IsPartial: false } && owner is { IsPartial: false } &&
            _summaryFeedObserved is { IsPartial: false } observed && observed.IsCompletedContinuationOf(cursor) &&
            SummaryCellAllowed(hit, "supplier") &&
            SummaryGrid.Columns.FirstOrDefault(c => SummaryColumnKey(c) == "supplier") is { } column &&
            CaptureSummaryEdit(hit, column, nonce, cursor, owner, observed) is { SupplierOriginal: not null } edit)
        {
            var supplier = new MenuItem { Header = "Поставщик для позиции…" };
            var filter = _summaryTransportFilterVersion;
            bool Current() => MenuOwnerCurrent() && filter == _summaryTransportFilterVersion &&
                !HasGridEdit(SummaryGrid) && ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit);
            bool Ready() => Current() && SummaryCellAllowed(hit, "supplier") &&
                ScopedSummaryInlineCurrent(edit, hit, column) && ScopedSummaryInlineAdmissionCurrent(edit);
            supplier.Click += async (_, _) =>
            {
                if (!Ready()) { SetStatus("Выбор или данные изменились. Откройте меню снова.", true); return; }
                var value = PromptSummarySupplier(1, [hit.SupplierRaw], null, hit.Name, firstAssignment: edit.Mode == "sup" && edit.SupplierOriginal.IsProcurementAbsent);
                if (value is null || value == edit.OriginalText) return;
                if (!Ready()) { SetStatus("Выбор или данные изменились. Откройте меню снова.", true); return; }
                await SubmitScopedSummarySupplierAsync(edit, value, Current);
            };
            menu.Items.Add(supplier);
        }
        if (supplierBatch is { } batch)
        {
            var supplier = new MenuItem { Header = $"Поставщик для выбранных ({batch.Length})…" };
            supplier.Click += async (_, _) =>
            {
                if (MenuCurrent()) await ApplyScopedSummarySupplierSelectionAsync(batch, hit, MenuOwnerCurrent);
                else SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            };
            menu.Items.Add(supplier);
        }
        AddSummaryMaterialClearItems(menu, selection, hit, MenuOwnerCurrent);
        AddScopedSummaryWorkClearItems(menu, selection, hit, MenuOwnerCurrent);
        ContextMenuTarget.OpenRowMenu(SummaryGrid, e, menu);
    }

    private long[] SummarySupplierIds(IEnumerable<object>? capturedRows=null) =>
        SummaryCommandPolicy.SupplierTargetIds((capturedRows ?? GridSelectionScope.Rows(SummaryGrid))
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
        var rows = SummaryRecs.Where(row => selected.Contains(row.Id)).ToArray();
        var suppliers = rows.Select(row => row.Supplier).Distinct(StringComparer.Ordinal).ToArray();
        var positionName = rows.Select(row => row.Name).Distinct(StringComparer.Ordinal)
            .ToArray() is [var name] ? name : null;
        var value = PromptSummarySupplier(ids.Length, suppliers, _sqlConnectionString, positionName);
        if (value is null) return;
        if (!SummarySupplierScopeCurrent(contractId, revision, ids))
        {
            SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
            return;
        }
        await QueueSummaryCellAsync("supplier", ids.ToList(), value, revision);
    }

    private string? PromptSummarySupplier(int count, string[] suppliers, string? connection,
        string? positionName = null, bool firstAssignment = false)
    {
        var initial = suppliers.Length == 1 ? suppliers[0] : "";
        var target = count == 1 && !string.IsNullOrWhiteSpace(positionName)
            ? $"позиции “{positionName}”"
            : count == 1 ? "одной позиции" : $"{count} позиций";
        var dialog = new PromptDialog("Поставщик",
            firstAssignment ? $"Первый поставщик для {target}. Введите новое имя или точное имя из справочника:" :
            $"Поставщик для {target} (пусто — убрать поставщика):" +
            (suppliers.Length > 1 ? "\nСейчас поставщики различаются." : ""), initial, affectedRows: count)
        { Owner = Window.GetWindow(this) };
        var supplierNames = SummaryRecs.Select(p => p.Supplier).ToArray();
        dialog.EnableSupplierCompletion(supplierNames, initialRows: 32, connectionString: connection);
        string value;
        _summarySupplierDialogOpen = true;
        try
        {
            if (dialog.ShowDialog() != true) return null;
            value = dialog.Value.Trim();
            if (value.Length > SqlServerSuppliers.NameLimit)
            {
                SetStatus("Слишком длинное имя поставщика.", true);
                return null;
            }
            if (firstAssignment && value.Length == 0) return null;
            if (value.Length == 0 && MessageBox.Show(Window.GetWindow(this),
                $"Убрать поставщика у {target}?", "Очистка поставщика",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return null;
        }
        finally { _summarySupplierDialogOpen = false; }
        return value;
    }

    private List<long> SummarySelectedIds() => SummarySelectedIds(GridSelectionScope.Rows(SummaryGrid));

    private static List<long> SummarySelectedIds(IEnumerable<object> selectedRows)
    {
        return SummaryCommandPolicy.ExactPositionSelection(selectedRows.Select(item =>
            item is SummaryRow { IsTransport: false } row
                ? (row.Kind,row.PositionId,(IReadOnlyList<long>)row.MemberIds)
                : ("",0L,(IReadOnlyList<long>)Array.Empty<long>()))).ToList();
    }

    // Recheck both the mounted ordered references and their exact physical membership
    // against one fresh selection. Nothing is retained across dialog/FIFO callbacks.
    private bool SummaryMarkupSelectionCurrent(SummaryRow[] expected, HashSet<long> ids)
    {
        var current = GridSelectionScope.Rows(SummaryGrid);
        return current.SequenceEqual<object>(expected, ReferenceEqualityComparer.Instance) &&
            ids.SetEquals(SummarySelectedIds(current));
    }

    private bool ScopedSummaryMarkupReady(IReadOnlyList<long> ids, bool allRows,IEnumerable<object>? capturedRows=null)
    {
        if (_estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            ids.Count is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count) return false;
        var selected=allRows ? null : capturedRows ?? GridSelectionScope.Rows(SummaryGrid);
        var native=OrdinarySummaryMarkupPairsReady(ids,_scopedSummaryNumbers) &&
            (allRows || _summaryMode=="same" || ExplicitSummaryMarkupRows(selected!.OfType<SummaryRow>()));
        if(!native && (!FinancialBasisCurrent(_scopedSummaryFinancial,_scopedSummaryCursor) ||
            !ids.All(id => _scopedSummaryFinancial!.Original.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position, id, "work_sell")) &&
                _scopedSummaryFinancial.Original.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position, id, "work_cost")))))return false;
        return new HashSet<long>(ids).SetEquals(allRows ? SummaryRecs.Select(row => row.Id) : SummarySelectedIds(selected!));
    }

    private async Task ApplyScopedSummaryMarkupAsync(List<long> ids, bool allRows, bool onlyEmpty = false)
    {
        if (_scopedWritePending || _estimate is not { } estimate || !ScopedSummaryMarkupReady(ids, allRows) ||
            _scopedReadNonce is not { } nonce)
        {
            SetStatus("Наценка недоступна: нужны точные исходные данные всех позиций (без неподдерживаемых связей).", true);
            return;
        }
        var cursor = _scopedSummaryCursor;
        var observed = _summaryFeedObserved;
        var owner = _scopedCursor;
        var session = _scopedSession;
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        var data = _costSummaryData;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var mode = _summaryMode;
        var selection = GridSelectionScope.Rows(SummaryGrid).OfType<SummaryRow>().ToArray();
        var originals = _scopedSummaryNumbers;
        var financial = _scopedSummaryFinancial;
        var native=OrdinarySummaryMarkupPairsReady(ids,originals) &&
            (allRows || mode=="same" || ExplicitSummaryMarkupRows(selection)) ? originals:null;
        var groupKeys=mode=="same"&&!allRows?selection.Select(row=>(row.Name,row.Unit)).ToArray():null;
        var planIds = ids.ToArray();
        var selectedIds = planIds.ToHashSet();
        var filter = _summaryTransportFilterVersion;
        var items = SummaryGrid.ItemsSource;
        if (onlyEmpty)
        {
            if (allRows || financial is null || !ScopedSummaryFillEmptyMarkupScope(selection, selectedIds.Count, financial.Original)) return;
            planIds = native is not null ? planIds.Where(id=>native.Numbers[(id,"work_sell")].Value.Value is null).ToArray() :
                EmptySummaryWorkSellTargets(financial.Original, planIds).ToArray();
            if (planIds.Length == 0) return;
        }
        // FIFO admission runs this after synchronous status/edit-availability
        // callbacks. Do not use readiness that sees our own pending write.
        bool OwnerCurrent() => !_detached && IsLoaded && _visibleEstimateMode == "summary" && SummaryPanel.IsVisible &&
            !_summaryLoading && !_summaryBusy && !_summarySearchDirty && !_serverConflict && !_refreshing &&
            !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
            ReferenceEquals(estimate, _estimate) && _estimate is { Locked: false } &&
            contractId == _contractId && connection == _sqlConnectionString && session == _scopedSession &&
            nonce == _scopedReadNonce && visit == _summaryFeedVisit && load == _summaryLoadVersion && mode == _summaryMode &&
            ReferenceEquals(financial, _scopedSummaryFinancial) && ReferenceEquals(originals, _scopedSummaryNumbers) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(owner, _scopedSummaryOwner) &&
            ReferenceEquals(cursor, _scopedSummaryCursor) &&
            (ReferenceEquals(observed, _summaryFeedObserved) ||
                observed is not null && _summaryFeedObserved is { } currentObserved &&
                currentObserved.Version == observed.Version && currentObserved.IsCompletedContinuationOf(observed)) &&
            ReferenceEquals(data, _costSummaryData) && (!onlyEmpty ||
                !HasGridEdit(SummaryGrid) && filter == _summaryTransportFilterVersion &&
                ReferenceEquals(items, SummaryGrid.ItemsSource) &&
                financial is not null && ScopedSummaryFillEmptyMarkupScope(selection, selectedIds.Count, financial.Original)) && (allRows ||
                SummaryMarkupSelectionCurrent(selection, selectedIds));
        bool Ready() => !_scopedWritePending && ScopedSummaryInputReady(estimate) && OwnerCurrent();
        var caption = onlyEmpty ? "Заполнить пустую розницу СМР" :
            allRows ? "Наценка на все позиции" : "Наценка на выбранные позиции";
        var dialog = new SummaryMarkupDialog(onlyEmpty
            ? $"Пустых цен среди выделенных: {planIds.Length}. Заполним только строки с закупом СМР. Нули и заданные цены не изменятся."
            : $"{caption} ({planIds.Length}). Цена клиенту за ед. будет пересчитана от закупа СМР.")
        { Owner = Window.GetWindow(this) };
        if (onlyEmpty)
        {
            if (!Ready()) return;
            dialog.Title = caption;
        }
        if (dialog.ShowDialog() != true) return;
        var input = NumberText.QtyText(dialog.Percent) + " %";
        try
        {
            if (!Ready())
                throw new SqlWriteDependencyException("Выбор или данные изменились. Откройте диалог снова.");
            var percent = dialog.Percent;
            // Hold the existing editor owner while compiling the immutable
            // graph on the worker. No idle poll may replace its displayed
            // proof mid-command; release the preparation before FIFO admission.
            var resumeReload = _reloadTimer.IsEnabled;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            _scopedWritePending = true;
            Interlocked.Increment(ref _pendingWrites);
            SqlWritePreparedCommand prepared;
            try
            {
                prepared = await Task.Run(() =>
                {
                    using var timing = StartupTrace.Measure("summary_bulk_markup_prepare");
                    if(native is not null)
                    {
                        var pairs=SummaryNativeMarkupPairs(native,planIds);
                        var group=allRows ? SqlCostGroupOriginal.FromOwnedSummary(pairs.Select(p=>p.Sell).ToArray(),SqlCostGroupMode.SummaryAll) :
                            groupKeys is not null ? SqlCostGroupOriginal.FromOwnedSummarySameSelection(pairs.Select(p=>p.Sell).ToArray(),groupKeys,
                                SummaryFullSameIds(data!.Rows,groupKeys)) : null;
                        var markup=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,pairs,Guid.NewGuid(),session,percent,Guid.NewGuid(),group);
                        return SqlWriteExecutor.Prepare(markup.Intent,markup);
                    }
                    var command = SqlFinancialGraphCommand.CreateSummaryMarkup(financial!.Original, planIds, percent,
                        Guid.NewGuid(), session);
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                });
            }
            finally
            {
                _scopedWritePending = false;
                Interlocked.Decrement(ref _pendingWrites);
                if (resumeReload && !_detached && IsLoaded && ReferenceEquals(estimate, _estimate))
                    _reloadTimer.Start();
            }
            if (!Ready())
                throw new SqlWriteDependencyException("Данные или выбор сводной изменились во время подготовки наценки.");
            if (onlyEmpty && prepared.Intent.Changes.All(change => change.Expected.Equals(change.Desired)))
            {
                SetStatus("У выбранных строк с пустой розницей нет закупа СМР.", false);
                return;
            }
            await SubmitPreparedSummaryMarkupAsync(prepared, planIds, caption, input, OwnerCurrent,
                displayCurrent: () => filter == _summaryTransportFilterVersion && ReferenceEquals(items, SummaryGrid.ItemsSource));
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.Begin(planIds, "markup", input, caption), false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally { if (!HasUnsettledCacheWrites) DetachSaveCloseGuard(); }
    }

    private async Task SummaryMarkupAsync(List<long> ids, bool allRows)
    {
        if (_scopedReadNonce is not null)
        {
            await ApplyScopedSummaryMarkupAsync(ids, allRows);
            return;
        }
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
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        var data = _costSummaryData;
        var load = _summaryLoadVersion;
        var mode = _summaryMode;
        var selection = GridSelectionScope.Rows(SummaryGrid).OfType<SummaryRow>().ToArray();
        var scope = allRows ? "Все позиции сметы" : "Выбранные позиции";
        var dialog = new SummaryMarkupDialog($"{scope} ({ids.Count}). Цена клиенту за ед. будет пересчитана от закупа СМР.")
        { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        if (!SummarySnapshotReady || _estimate?.Locked != false || revision != _summaryRevision ||
            !SummaryWriteReady || contractId != _contractId || connection != _sqlConnectionString ||
            !ReferenceEquals(data, _costSummaryData) || load != _summaryLoadVersion || mode != _summaryMode ||
            !(allRows ? new HashSet<long>(ids).SetEquals(SummaryRecs.Select(r => r.Id)) :
                SummaryMarkupSelectionCurrent(selection, new HashSet<long>(ids))))
        {
            SetStatus("Выбор или данные изменились. Откройте диалог снова.", true);
            return;
        }
        await QueueSummaryMarkupAsync(ids, dialog.Percent, NumberText.QtyText(dialog.Percent) + " %", revision);
    }

    private string? _summaryTransferredSystemsRevision;

    private const string SummaryTransferExplanation =
        "Смета перейдёт в режим «По системам». Розница СМР по всем позициям, " +
        "включая скрытые фильтром, заменит суммы СМР соответствующих систем. " +
        "Системы без рассчитанных цен сохранят свои суммы.";

    private bool ScopedSummaryTransferReady(EstimateDocument estimate) =>
        !estimate.Locked && ScopedSummaryInputReady(estimate) && !_summaryCellWorkerActive && !_summaryTransferCapturing &&
        _summaryFeedKinds?.Contains(SqlSystemSmrTransferCommand.FixtureKind) == true &&
        (_scopedSummaryTransfer is {Systems:>0} original && original.ContractId==_contractId &&
            original.ProtocolEpoch==_scopedSummaryCursor?.ProtocolEpoch ||
         _scopedSummaryTransfer is null && _scopedSummaryDeferredTransfer is {HasSources:true,Identity:{} identity} &&
            identity.ContractId==_contractId && identity.ProtocolEpoch==_scopedSummaryCursor?.ProtocolEpoch);

    private async Task ApplyScopedSummaryTransferAsync()
    {
        if (_estimate is not { } estimate || !ScopedSummaryTransferReady(estimate) ||
            _scopedReadNonce is not { } nonce)
        {
            SetStatus("Перенос СМР недоступен: нужен согласованный снимок рассчитанных систем без неподдерживаемых связей.", true);
            SummaryUpdateTransferButton();
            return;
        }
        var original=_scopedSummaryTransfer;
        var deferred=_scopedSummaryDeferredTransfer;
        var kinds=_summaryFeedKinds;
        var cursor = _scopedSummaryCursor;
        var estimateOwner = _scopedCursor;
        var observed = _summaryFeedObserved;
        var data = _costSummaryData;
        var session = _scopedSession;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        // FIFO admission runs after the common writer sets its *own* pending
        // state. Check the captured view here, not a readiness test that sees that reservation.
        bool OwnerCurrent() => SummaryDisplayCurrent && _visibleEstimateMode == "summary" &&
            IsLoaded && IsVisible && IsEnabled && SummaryPanel.IsVisible &&
            !_summaryCellWorkerActive && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
            _summaryDeferredRows is null && !HasGridEdit(SummaryGrid) &&
            ReferenceEquals(estimate, _estimate) && !estimate.Locked &&
            session == _scopedSession && contract == _contractId && connection == _sqlConnectionString &&
            nonce == _scopedReadNonce && visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            ReferenceEquals(original, _scopedSummaryTransfer) && ReferenceEquals(deferred,_scopedSummaryDeferredTransfer) &&
            ReferenceEquals(data, _costSummaryData) && ReferenceEquals(kinds,_summaryFeedKinds) &&
            ReferenceEquals(cursor, _scopedSummaryCursor) && ReferenceEquals(estimateOwner, _scopedCursor) &&
            ReferenceEquals(observed, _summaryFeedObserved) &&
            kinds?.Contains(SqlSystemSmrTransferCommand.FixtureKind) == true;
        bool Ready() => ScopedSummaryTransferReady(estimate) && OwnerCurrent();

        if(original is null && deferred is {HasSources:true,Identity:{} expected} && observed is not null && kinds is not null)
        {
            // Optional read-only capture does not reserve the shared write queue
            // or block an unrelated editor. Its result has no authority if the
            // user changes rows/tab or a peer changes this displayed checkpoint.
            _summaryTransferCapturing=true;
            SummaryUpdateTransferButton();
            try
            {
                var fresh=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                {
                    var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:observed);
                    if(!cp.MatchesDisplayFloor(observed,kinds))throw new SqlWriteDependencyException("Изменился исходный снимок Сводной.");
                    var value=SqlSystemSmrTransferOriginal.Read(conn,tx,contract,ct,schema32Fixture:true,
                        includeTransportNote:kinds.Contains(SqlTotalsArticleCommand.FixtureKind));
                    var identity=value.Identity;
                    if(value.SourceProof is null || !expected.SameIdentity(identity) || !expected.SameStageEditability(identity) ||
                        !expected.Locked.Equals(identity.Locked) || !expected.SmrMode.Equals(identity.SmrMode) ||
                        expected.LegalHasActs!=identity.LegalHasActs || !Equals(expected.TransportNote,identity.TransportNote) ||
                        Enum.GetValues<SqlTotalsArticle>().Any(a=>!expected.Value(a).Equals(identity.Value(a))))
                        throw new SqlWriteDependencyException("Изменились реквизиты переноса СМР.");
                    return value;
                },default);
                if(!OwnerCurrent() || !ScopedSummaryInputReady(estimate))return;
                original=_scopedSummaryTransfer=fresh;
                deferred=_scopedSummaryDeferredTransfer=null;
            }
            catch(Exception ex)
            {
                if(OwnerCurrent())SetStatus(ex.Message,true);
                return; // no write was attempted
            }
            finally { _summaryTransferCapturing=false;SummaryUpdateTransferButton(); }
        }
        if(original is not {Systems:>0} || !Ready())return;
        if (!SummaryTransferConfirmDialog.Confirm(Window.GetWindow(this), SummaryTransferExplanation +
            $"\nСистем: {original.Systems}. Сумма: {Money.Format(original.Total)}.")) return;
        try
        {
            if (!Ready())
                throw new SqlWriteDependencyException("Данные сводной изменились во время подтверждения. Обновите сводную и повторите перенос.");
            var resumeReload = _reloadTimer.IsEnabled;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            _scopedWritePending = true;
            Interlocked.Increment(ref _pendingWrites);
            var baseline=ReferenceEquals(_summaryAggregateBaseline?.AmountSnapshot.Data,data) ? _summaryAggregateBaseline : null;
            SystemTransferFrame? frame=null;
            SqlWritePreparedCommand prepared;
            try
            {
                SummaryUpdateTransferButton();
                prepared = await Task.Run(() =>
                {
                    using var timing = StartupTrace.Measure("summary_smr_transfer_prepare");
                    var command = SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce, original,
                        Guid.NewGuid(), session, Guid.NewGuid());
                    var write=SqlWriteExecutor.Prepare(command.Intent, command);
                    try {frame=PrepareSystemTransferFrame(estimate,original,write,baseline);}
                    catch(Exception ex) when(ex is OverflowException or ArgumentException or InvalidOperationException) {System.Diagnostics.Trace.WriteLine(ex);}
                    return write;
                });
            }
            finally
            {
                _scopedWritePending = false;
                Interlocked.Decrement(ref _pendingWrites);
                if (resumeReload && !_detached && IsLoaded) _reloadTimer.Start();
                if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
            }
            if (!Ready())
                throw new SqlWriteDependencyException("Изменилась смета или сводная. Перенос СМР не отправлен; откройте команду заново.");
            await SubmitScopedEstimateAsync(prepared, "Перенос СМР", "smr_mode", "По системам",
                ownerBeforeAdmission: OwnerCurrent, cellOutcome: frame is null ? null : frame.Outcome, systemFrame: frame);
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.BeginContract(contract, "smr_mode", "По системам", "Перенос СМР"), false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally { SummaryUpdateTransferButton(); }
    }

    internal async void SummaryTransferSmr_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is null && !SummaryPilotWritable())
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
        if (_scopedReadNonce is not null)
        {
            await ApplyScopedSummaryTransferAsync();
            return;
        }
        if (!SummaryWriteReady || _summaryCellWorkerActive)
        {
            SetStatus("Сводная ещё загружается, устарела или сохраняется в фоне. Дождитесь обновления и повторите.", true);
            SummaryUpdateTransferButton();
            return;
        }

        var revision = _summaryRevision;
        if (!SummaryTransferConfirmDialog.Confirm(Window.GetWindow(this), SummaryTransferExplanation)) return;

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
