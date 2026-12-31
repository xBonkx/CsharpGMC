using System.Data;
using System.Data.Common;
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
/// WPF estimate editor: writes are queued away from the UI thread. The data shown while a
/// save is pending is optimistic; the last completed save reloads the authoritative totals.
/// </summary>
public partial class EstimateView : UserControl
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly string _sqlConnectionString;
    private string _serverRevision = "";
    // A SQL write receipt can advance _serverRevision before the visible
    // estimate has been reconciled. Only a completed full readback sets this.
    private string _publishedEstimateRevision = "";
    /// <summary>Текущая серверная ревизия сметы (для кэша документов).</summary>
    public string ServerRevision => _serverRevision;
    internal bool CacheReadOrWriteInProgress => _refreshing || _reloadCancellation is not null || Volatile.Read(ref _pendingWrites) > 0 ||
        _cellSaveQueue.PendingCount > 0 || ScopedQueuePending > 0;
    internal bool HasUnsettledCacheWrites => _blankBurst is { Entries.Count: > 1 } || _deletePreview is not null || _moveReadbackPending ||
        _bulkInsertPreview is not null || _stageReadbackRequired || Volatile.Read(ref _pendingWrites) > 0 ||
        _cellSaveQueue.PendingCount > 0 || _cellSaveQueue.Blocked || ScopedQueueBlocked ||
        _saveAwaitingReadback || _saveError is not null || DeferredFinancialPending || LinkedSummaryWorkPending;
    // Eviction is stricter than ordinary estimate revision validation: nested
    // editors can own independent operations and uncommitted input.
    internal bool NestedCacheAsyncInProgress => _summaryBusy || _costTabSavingMode is not null || _materialsBusy ||
        _summaryLoading || _totalsLoading || _materialsLoading || _inlineStagesLoading ||
        _materialsViewProjection.IsPending ||
        _contractProcurementPane?.HasCacheActivity == true ||
        _contractShipmentsPane?.HasCacheActivity == true || ContractActsControl?.HasCacheActivity == true;
    internal bool HasNestedCacheActivity => HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: false);
    private bool HasNestedCacheActivityFor(bool allowHiddenMaterialsPrewarm) =>
        _summaryBusy || _costTabSavingMode is not null || _materialsBusy || _summaryLoading || _totalsLoading ||
        _materialsLoading && !(allowHiddenMaterialsPrewarm && _materialsLoadingAsPrewarm &&
            _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible && !MaterialsPanel.IsVisible) ||
        _inlineStagesLoading ||
        _materialsViewProjection.IsPending ||
        _contractProcurementPane?.HasCacheActivity == true ||
        _contractShipmentsPane?.HasCacheActivity == true ||
        ContractActsControl?.HasCacheActivity == true ||
        HasGridEdit(SummaryGrid) || HasGridEdit(TotalsGrid) || HasGridEdit(MaterialsGrid);

    // Refresh and cache transfer must also respect a realized cell editor after focus moves.
    private static bool HasGridEdit(DataGrid? grid) =>
        grid is not null && GridEditInteraction.HasLayoutBlockingEdit(grid);

    // A tree document switch must not commit a live editor in any of the four cost tabs.
    internal bool HasDocumentSwitchInput => HasHistoryInput || HasUnsettledCacheWrites ||
        (_visibleEstimateMode switch
        {
            "estimate" => EstimateGrid,
            "materials" => MaterialsGrid,
            "summary" => SummaryGrid,
            "totals" => TotalsGrid,
            _ => null
        }) is { IsVisible: true } grid &&
        GridEditInteraction.EditingCellContent(grid) is not null;

    private bool CanReadSettledEstimate => IsSettledForRead(allowHiddenMaterialsPrewarm: false);
    private bool IsSettledForRead(bool allowHiddenMaterialsPrewarm) => !CacheReadOrWriteInProgress &&
        !HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm);
    internal bool CanTransferDocument => !HasHistoryInput && CanReadSettledEstimate && !HasCellRecovery;
    // A native price FIFO need not be drained to capture another ordinary KP
    // for trash. The mounted owner stays attached, and unknown outcomes,
    // active cell editors and non-price/structural proposals remain excluded.
    internal bool CanKeepMountedDuringIndependentKpTrash => !_detached && _scopedReadNonce is not null &&
        _estimate is not null && !HasCellRecovery && !_serverConflict && _saveError is null &&
        _scopedUnresolved is null && !HasActiveEstimateEdit() && _scopedQueue is { Blocked: false } &&
        _scopedCellBurst is { Running: true, Accepted.Count: > 0 } burst &&
        burst.Accepted.All(input => input.Field == "price" && input.Command.Intent.AtomicGroupId is null) &&
        ScopedQueuePending > 0;
    // Only the first passive opening (no published document and no accepted
    // input) may be left while its read is running; Unloaded invalidates and
    // cancels that clean request. This is NOT a write/transfer permission.
    internal bool CanLeaveCleanOpening => _estimate is null && _publishedEstimateRevision.Length==0 &&
        _serverRevision.Length==0 && _refreshing && _reloadCancellation is not null &&
        !HasUnsettledCacheWrites && !HasCellRecovery && !_scopedWritePending &&
        _scopedCellBurst is null && _scopedConfirmedReadback is null && _scopedUnresolved is null &&
        !_estimateReadbackPublicationPending && _ownedDocumentActionAfterRead is null &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity;
    // Row counts are an inexpensive proxy for retained editor size, not bytes.
    // Include the independently materialized materials/summary projections.
    internal long CacheRowWeight => (long)_rows.Count + _materialsBuilt.Count + SummaryRecs.Count +
        _summaryPublishedKpTemplateCount +
        (ReferenceEquals(_totalsSourceSummary, _costSummaryData) ? 0 : _totalsSourceSummary?.Rows.Count ?? 0);

    internal bool CanReleaseCachedView => !IsLoaded && !CacheReadOrWriteInProgress &&
        !HasCellRecovery && !HasUnsettledCacheWrites && !_reloadTimer.IsEnabled && !HasActiveEstimateEdit() &&
        !HasNestedCacheActivity;

    internal bool CanReuseCacheRevision(string revision) => _estimate is not null && !_serverConflict &&
        !CacheReadOrWriteInProgress && !HasUnsettledCacheWrites &&
        !string.IsNullOrEmpty(_serverRevision) && _publishedEstimateRevision == _serverRevision &&
        string.Equals(_serverRevision, revision, StringComparison.Ordinal);
    private bool _serverConflict;
    private readonly int _contractId;
    private readonly int _objectId;
    private readonly bool _isContract;
    private readonly bool _isKp;
    private DocRow _doc;
    internal bool MatchesDocumentIdentity(DocRow row) =>
        row.Id == _contractId && row.ObjectId == _objectId && row.Kind == _doc.Kind &&
        row.StageOf == _doc.StageOf && row.StageRest == _doc.StageRest && row.IsKpArchived == _doc.IsKpArchived;
    internal bool MatchesDocumentMetadata(DocRow row) =>
        MatchesDocumentIdentity(row) && Equals(
            _doc with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 },
            row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 });
    private readonly HashSet<int> _collapsedSectionIds = new();
    private readonly GridSearchSectionDisclosure<int> _estimateSearchDisclosure = new();
    // Shared with other open estimate windows for this SQL contract.
    // The wrapper adds the lazy undo baseline while the lock is held.
    private readonly UndoAwareWriteLock _writeLock;
    private readonly ContractCellSaveQueue _cellSaveQueue;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private static readonly SemaphoreSlim ReloadSqlSlots = new(3, 3);
    private CancellationTokenSource? _reloadCancellation;
    private readonly EstimateReloadGate _reloadGate = new();
    private readonly EstimateRefreshScheduler _reloadTimer;
    private GridSearchDebounce? _estimateSearchTimer;
    private bool _searchPending;
    private bool _detached;
    private bool _reloadAfterAttach;
    private List<EditableEstimateRow> _rows = new();
    private EstimateRowViewIndex? _rowViewIndex;
    private EstimateRowViewIndex RowViewIndex =>
        _rowViewIndex is { } index && ReferenceEquals(index.Rows, _rows)
            ? index : (_rowViewIndex = new EstimateRowViewIndex(_rows));
    private readonly EstimateUiSettings _uiSettings = EstimateUiSettings.Load();
    private bool _uiSettingsReady;
    private bool _purchaseAutoInitialized;
    private bool _applyingPurchaseVisibility;
    private string _visibleEstimateMode = "estimate";
    private EstimateDocument? _estimate;
    private int _pendingWrites;
    // Set when a local write starts: the next accepted reload reconciles the
    // undo checkpoint. Only actual write receipts may create history.
    private int _undoCheckpointNeeded;
    private int? _focusAfterReload;
    private bool _editAfterReload;
    private int? _focusSystemAfterReload;
    private int? _positionFromSearch;
    private bool _refreshing;
    private bool _checkCachedEstimateOnAttach;
    private bool _estimateProjectionPublishing;
    private bool _estimateReadbackPublicationPending;
    private string? _saveError;
    private readonly Dictionary<DataGridColumn, DataGridLength> _defaultEstimateWidths;
    private readonly List<DataGridColumn> _defaultEstimateColumns;
    private readonly int[] _defaultDisplayIndexes;

    // SQL Server is the single supported storage backend for the C# editor.
    public EstimateView(DbConnection conn, DocRow doc, string sqlConnectionString)
        : this(conn, doc, sqlConnectionString, null) { }

    // Explicit isolated S-01 binding. The ordinary constructor keeps the
    // legacy reader/writer; this route never falls back to it.
    private readonly SqlWriteFeedCursor? _scopedLaunchCursor;

    internal EstimateView(DbConnection conn, DocRow doc, string sqlConnectionString, string? scopedNonce,
        SqlWriteFeedCursor? scopedLaunchCursor = null,LinkedStageClientMoney.ReadSource? linkedOpening=null)
    {
        _contractId = doc.Id;
        _objectId = doc.ObjectId;
        _doc = doc;
        _isContract = doc.Kind is "main" or "dop";
        _isKp = string.Equals(doc.Kind, "kp", StringComparison.OrdinalIgnoreCase);
        _sqlConnectionString = !string.IsNullOrWhiteSpace(sqlConnectionString)
            ? sqlConnectionString
            : throw new InvalidOperationException("Для редактора требуется SQL Server.");
        if (scopedLaunchCursor is { IsPartial: true } || scopedLaunchCursor is not null && scopedNonce is null)
            throw new ArgumentException("Для S-01 требуется полный исходный cursor и nonce.", nameof(scopedLaunchCursor));
        _scopedLaunchCursor = scopedLaunchCursor;
        _linkedStageOpening=linkedOpening;
        if (scopedNonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(_sqlConnectionString, scopedNonce);
            _scopedReadNonce = scopedNonce;
        }
        // Opening an estimate must not perform synchronous network I/O on WPF's
        // dispatcher thread. Revision and data arrive together in the async loader.
        _serverRevision = "";
        _writeLock = new UndoAwareWriteLock(
            ContractSqlWriteLock.For(_sqlConnectionString, _contractId),
            EnsureUndoBaselineAsync);
        _cellSaveQueue = new ContractCellSaveQueue(WriteCellOnBackgroundAsync);
        using (StartupTrace.Measure("estimate_shell_initialize")) InitializeComponent();
        InitializeRateTransferAction();
        InitializeHeaderMenuActions();
        // Python kp_table: «Обоснование» is last by default, not fixed.
        BasisColumn.DisplayIndex = EstimateGrid.Columns.Count - 1;
        BasisColumn.CanUserReorder = true;
        _defaultEstimateWidths = EstimateGrid.Columns.ToDictionary(column => column, column => column.Width);
        _defaultEstimateColumns = EstimateGrid.Columns.ToList();
        _defaultDisplayIndexes = EstimateGrid.Columns.Select(column => column.DisplayIndex).ToArray();
        RestoreEstimateUiSettings();
        ApplyEstimateZoom();
        _uiSettingsReady = true;
        InitializeEstimateColumnLayout();
        TableColumnMenu.InstallHeaderMenu(EstimateGrid, (anchor, placement) => ShowEstimateColumns(anchor, placement, includePurchase: true));
        KpDocumentTabs.Visibility = _isContract ? Visibility.Collapsed : Visibility.Visible;
        ContractDocumentTabs.Visibility = _isContract ? Visibility.Visible : Visibility.Collapsed;
        PhaseButton.Visibility = _isKp ? Visibility.Visible : Visibility.Collapsed;

        _reloadTimer = new EstimateRefreshScheduler(Dispatcher, () => RefreshAfterSave(this, EventArgs.Empty));
        TotalsFooterPanel.LostKeyboardFocus += (_, _) => _reloadTimer.Wake();
        AttachScopedReadbackWake(EstimateGrid);
        InitializeScopedEstimateFeed();
        EstimateTablePanel.IsVisibleChanged += (_, _) =>
        {
            if (!EstimateTablePanel.IsVisible) ClearInitialEstimateViewport();
        };
        _estimateSearchTimer = GridSearchDebounce.Create(ApplyPendingSearch,
            EstimateSearchIsActive, HasActiveEstimateEdit);
        Unloaded += (_, _) =>
        {
            _detached = true;
            _ownedDraftNavigation=null;
            RetireCostOpeningPrewarm();
            _ownedDocumentActionAfterRead = null;
            _excelAppendProbeCancellation?.Cancel();
            ClearInitialEstimateViewport();
            _summaryExcelCancellation?.Cancel();
            _reloadAfterAttach |= _inlineStagesLoading;
            _inlineStagesReadCancellation?.Cancel();
            _estimateSearchTimer.Stop();
            _estimateSearchRequest.Cancel();
            if (!HasUnsettledCacheWrites)
            {
                _reloadAfterAttach = EstimateEditorPolicy.NeedsReloadOnDetach(
                    _reloadAfterAttach, _refreshing, _reloadCancellation is not null, _reloadTimer.IsEnabled);
                _reloadTimer.Stop();
                _reloadGate.NextRequest(); // discard an in-flight read of a detached, clean editor
                if (_reloadCancellation is not null || HasNestedCacheActivity)
                    StartupTrace.Mark("estimate_detach_read_cancel_requested");
                _reloadCancellation?.Cancel(); // preserve mandatory readback on detach
                CancelSummaryRead();
                CancelMaterialsRead();
                CancelTotalsRead();
            }
        };
        Loaded += (_, _) =>
        {
            _detached = false;
            var pendingCostResume = _pendingCostResumeOnAttach;
            _pendingCostResumeOnAttach = false;
            if (pendingCostResume && PendingCostQueueCanResume) return;
            if (pendingCostResume) _reloadAfterAttach = true; // drain settled before attach: normal authoritative reload
            // Cached pages may be attached before shell selection is published.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateAddToolbarVisibility();
                CommandManager.InvalidateRequerySuggested();
            }), DispatcherPriority.Loaded);
            ScheduleCellRecoveryReport();
            _uiSettings.RefreshColumnPreferences();
            SetInlineStagesPanelHidden(_uiSettings.InlineStagesPanelHidden);
            RestoreEstimateColumnPreferences();
            ConfigureSpecialColumns();
            ApplyEstimateZoom();
            ApplyPurchaseVisibility(_estimate);
            RequestEstimateColumnFit();
            if (_inlineStagesOn && (_inlineStagesData is null || _inlineStagesLoading))
                _reloadAfterAttach = true;
            if (_searchPending) _estimateSearchTimer.Start();
            if (_reloadAfterAttach)
            {
                _reloadAfterAttach = false;
                _checkCachedEstimateOnAttach = false;
                RequestRefresh();
                RunRequestedRefreshNow();
            }
            else if (_checkCachedEstimateOnAttach)
            {
                _checkCachedEstimateOnAttach = false;
                _ = ReloadDocumentAsync(allowUnchanged: true);
            }
            else
            {
                var mode = EstimateEditorPolicy.CostReadOnAttach(_visibleEstimateMode, _estimate is not null,
                    HasUnsettledCacheWrites, _summaryBusy, _materialsBusy, _costTabSavingMode == "totals");
                switch (mode)
                {
                    case "summary": _ = LoadCostSummaryAsync(); break;
                    case "materials": _ = LoadMaterialsAsync(); break;
                    case "totals": _ = LoadCostTotalsAsync(); break;
                }
            }
            // An admitted note may finish while this cached contract is detached.
            // Reuse the same completed parent fence on its next attachment.
            CompleteCoveredContractActs();
            // Shell navigation can hand off the exact draft before this
            // cached page receives Loaded. Never redirect a later tab visit.
            if(_ownedDraftNavigation is not null)RequestContractActs();
        };
        SetStatus("Загрузка сметы из SQL Server…", false);
        _ = ReloadDocumentAsync();
    }

    private bool SetDocument(EstimateDocument est, DocRow metadata, DocRow? stageParent,
        long request, long visit, CancellationToken token, List<EditableEstimateRow>? initialRows = null,
        EstimateLoad? scopedInsert = null, EstimateRowViewIndex.InitialProjection? initialProjection = null,
        bool scopedCreatedSystemFocus = false)
    {
        RetireAcceptedCellTab();
        var focusCursor = _scopedCursor;
        // Only a revision-fenced authoritative readback may clear an uncertain deletion.
        ResetCellMoneyPreview();
        if (_stageReadbackRequired)
        {
            _stageEditSession = null;
            _inlineStagesData = null;
        }
        var deleteReadback = _deletePreview is not null;
        var moveReadback = _moveReadbackPending;
        var bulkReadback = _bulkInsertPreview is not null;
        ReconcileBulkInsert(est);
        _bulkInsertPreview = null;
        var previousRows = (_deletePreviewIndex ?? _movePreviewIndex)?.Rows as List<EditableEstimateRow> ?? _rows;
        _movePreview = null;
        _movePreviewIndex = null;
        _moveReadbackPending = false;
        _moveMoneyPending = false;
        _moveAutoExpandedSections.Clear();
        _deletePreview = null;
        _deletePreviewIndex = null;
        _deleteMoneyPending = false;
        _estimate = est;
        _summaryDocumentReadbackPending = false;
        _summaryTransferredSystemsRevision = null;
        _costTabDocumentReadbackPending = false;
        if (!ReferenceEquals(_estimateSearchIndex?.Rows, est.Rows)) _estimateSearchIndex = null;
        var verifiedMixedArticle = CaptureMixedArticleTerminal(scopedInsert);
        bool retainedSummary=AddressedCostPublicationCurrent(scopedInsert,"summary");
        if(!retainedSummary)InvalidateCostSummary();
        InvalidateCostTotals();
        _mixedArticleTerminal = verifiedMixedArticle;
        CancelMaterialsRead(); // a new authoritative estimate supersedes a clean in-flight read
        var selectedId = (EstimateGrid.SelectedItem as EditableEstimateRow)?.Id;
        ReconcilePendingInsert(est);
        _draftDeleteHiddenIds.Clear();
        _draftDeleteConfirmedIds.Clear();
        // Full authoritative readback stays mandatory. Reuse only equal
        // source records, never infer a committed value from the editor.
        if (_blankBurst is { StartsWithSection:true } sections) PublishSectionStep(sections,scopedInsert);
        var insertedSlot = ConfirmedSectionSlot(est,previousRows.Count);
        int? removedSlot=null;
        if (_blankBurst is null && scopedInsert is not null && _scopedConfirmedReadback is { HistoryOwnerCurrent:true } history &&
            history.Command.Intent.ClientSessionId==_scopedSession && history.Command.Intent.ProtocolEpoch==focusCursor?.ProtocolEpoch)
        {
            var adapter=history.Command.Adapter;
            bool heading=adapter is SqlSectionCreateCommand or SqlEstimateIdentityCommand { IsOwnSectionUndo:true };
            var historyId=adapter switch
            {
                SqlSectionCreateCommand { ReplacesId:not null } => scopedInsert.CreatedSystem?.Id,
                SqlEstimateIdentityCommand deletion => deletion.RetiredOwnSection,
                SqlRootPositionInsertCommand { IsPlainAppend:true } root => root.RetiredBlank??scopedInsert.CreatedPosition,
                _=>null
            };
            bool Matches(EstimateRow row)=>heading ? row.IsSystem && row.SystemId==historyId :
                !row.IsSystem && !row.IsAreaSummary && row.Id==historyId;
            if (historyId>0 && previousRows.Count==est.Rows.Count+1)
                removedSlot=previousRows.FindIndex(row=>Matches(row.Source));
            else if (historyId>0 && previousRows.Count+1==est.Rows.Count)
                for(int s=0;s<est.Rows.Count;s++) if(Matches(est.Rows[s])) { insertedSlot=s; break; }
        }
        List<EditableEstimateRow> nextRows;
        using (StartupTrace.Measure("estimate_ui_row_reconcile"))
        using (GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_document_row_reconcile"))
            nextRows = initialRows is not null && previousRows.Count == 0
                ? initialRows : EstimateRowViewIndex.Reconcile(previousRows, est.Rows, allowReuse: true,
                    ordinarySale:OrdinarySalePublication<EstimateRow>.OpeningAccessor(est),
                    retainedPrice:CaptureDeferredPriceOverlay(est,scopedInsert,request), insertedSlot:insertedSlot,removedSlot:removedSlot);
        if (initialProjection is not null && ReferenceEquals(initialProjection.Index.Rows, nextRows))
            _rowViewIndex = initialProjection.Index;
        else if (_rowViewIndex is { } index &&
            (!ReferenceEquals(index.Rows, _rows) || !index.TryAdvance(nextRows)))
            _rowViewIndex = null;
        _rows = nextRows;
        foreach (var section in _rows.Where(r => r.IsSystem))
            section.IsCollapsed = _collapsedSectionIds.Contains(section.Source.SystemId);
        foreach (var summary in _rows.Where(r => r.IsAreaSummary))
            summary.IsCollapsed = !_expandedAreaSummaries.Contains(summary.Id);
        // The earlier SetDocument stages can invoke UI callbacks; a plan
        // belongs only to the same completed read at the binding boundary.
        var initialOwnerCurrent = initialProjection is not null &&
            _reloadGate.IsLatest(request) && !token.IsCancellationRequested && visit == _scopedEstimateVisit &&
            ReferenceEquals(est, _estimate) && ReferenceEquals(focusCursor, _scopedCursor) &&
            (focusCursor is null || MeetsScopedEstimateReadFloor(focusCursor));
        if (_blankBurst is not { StartsWithSection:true }) PrepareBlankPublication(scopedInsert);
        using (StartupTrace.Measure("estimate_ui_projection"))
            if (!ApplyFilter(deleteReadback: deleteReadback, moveReadback: moveReadback, bulkReadback: bulkReadback,
                historyDelta: (_blankBurst is null or { StartsWithSection:true, UndoActive:true }) && (removedSlot>=0 || insertedSlot>=0),
                initialProjection: initialOwnerCurrent ? initialProjection : null)) return false;
        var insertedFocus = ScopedInsertedPositionFocus(scopedInsert);
        var focusId = insertedFocus ?? _focusAfterReload ?? selectedId;
        var focusSystem = insertedFocus.HasValue ? null : _focusSystemAfterReload;
        var editAfterReload = insertedFocus.HasValue || _editAfterReload;
        _editAfterReload = false;
        _focusAfterReload = null;
        _focusSystemAfterReload = null;
        EditableEstimateRow? selected = focusSystem is int systemId
            ? RowViewIndex.FindSection(systemId)
            : focusId is int id ? RowViewIndex.ByPositionId.GetValueOrDefault(id) : null;
        bool FocusOwnerCurrent() => _scopedReadNonce is null || (_reloadGate.IsLatest(request) &&
            !token.IsCancellationRequested && visit == _scopedEstimateVisit &&
            ReferenceEquals(est, _estimate) && ReferenceEquals(focusCursor, _scopedCursor) &&
            MeetsScopedEstimateReadFloor(focusCursor));
        if (selected is not null && EstimateGrid.Items.Contains(selected) && FocusOwnerCurrent() && !HasActiveEstimateEdit() &&
            (!scopedCreatedSystemFocus || ScopedInsertEditorMayFocus))
        {
            if (!ReferenceEquals(EstimateGrid.SelectedItem, selected) &&
                (focusSystem is not null || selectedId != focusId || !EstimateGrid.SelectedItems.Contains(selected)))
                EstimateGrid.SelectedItem = selected;
            // The verified new heading must be the current cell as well as
            // the selected row. Insert uses that exact keyboard anchor.
            if (scopedCreatedSystemFocus && focusSystem is int createdSystem &&
                scopedInsert?.CreatedSystem?.Id == createdSystem && selected.IsSystem &&
                ReferenceEquals(EstimateGrid.SelectedItem,selected) && EstimateGrid.SelectedItems.Count == 1 &&
                FocusOwnerCurrent() && ScopedInsertEditorMayFocus)
                GridSelectionScope.RestoreCurrentCell(EstimateGrid,selected,NameColumn);
            if (focusSystem is not null || selectedId != focusId)
            {
                var focusCell = EstimateGrid.CurrentCell;
                var editColumn = EstimateGrid.Columns.Count > 1 ? EstimateGrid.Columns[1] : null;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // A queued focus request must not steal focus or edit a row
                    // after navigation, another reload, or a new cell/editor on the same row.
                    bool FocusCurrent() => !_detached && EstimateGrid.IsVisible && !HasActiveEstimateEdit() &&
                        (insertedFocus is null && !scopedCreatedSystemFocus || ScopedInsertEditorMayFocus) && EstimateGrid.CurrentCell.Equals(focusCell) &&
                        (!focusCell.IsValid || EstimateGrid.Columns.Contains(focusCell.Column)) &&
                        ReferenceEquals(EstimateGrid.SelectedItem, selected) &&
                        EstimateGrid.Items.Contains(selected) && FocusOwnerCurrent();
                    if (!FocusCurrent()) return;
                    EstimateGrid.ScrollIntoView(selected);
                    if (!selected.IsSystem && editAfterReload && FocusCurrent() &&
                        editColumn is not null && EstimateGrid.Columns.Contains(editColumn))
                    {
                        focusCell = new DataGridCellInfo(selected, editColumn);
                        EstimateGrid.CurrentCell = focusCell;
                        if (FocusCurrent()) EstimateGrid.BeginEdit();
                    }
                }), DispatcherPriority.Background);
            }
        }
        UpdateAddToolbarVisibility();
        WorkColumn.Visibility = WorkTotalColumn.Visibility = EstimateVisualPolicy.ShowWorkColumns(est.SmrMode)
            ? Visibility.Visible : Visibility.Collapsed;
        ApplyPurchaseVisibility(est);
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_document_special_columns"))ConfigureSpecialColumns();
        RequestEstimateColumnFit();

        // Keep the full legal title in the tooltip; use the current snapshot, not the cached navigation row.
        var header = EstimateVisualPolicy.HeaderText(est.Title, est.AnnexDisplayTitle,
            est.ObjectName, est.KindTitle, est.Company);
        PublishDocumentTitle(est, metadata, stageParent, header);
        SubtitleText.Text = header.Object;
        DocumentKindText.Text = header.Kind;
        CompanyText.Text = header.Company;
        CompanyChip.Visibility = Visibility.Visible;
        LockChip.Visibility = est.Locked ? Visibility.Visible : Visibility.Collapsed;
        EditTitleButton.IsEnabled = !est.Locked && !_doc.StageRest;
        EditTitleButton.ToolTip = _doc.IsStage ? "Изменить название дочернего КП" :
            "Изменить номер, дату и название документа";
        UpdatePhaseButton();
        TransferRatesButton.Visibility = _isKp ? Visibility.Visible : Visibility.Collapsed;
        SetSmrControls(est);

        var firstMoney = initialOwnerCurrent ? OpeningMoneyForPublication(request, visit, est, focusCursor) : null;
        PublishEstimateMoney(est, prepared: firstMoney);

        // Undo snapshot was captured with the estimate on the background thread
        // and applied by ReloadDocumentAsync, after checking the SQL revision.
        if (_visibleEstimateMode == "summary" && !DeferredLinkedNavigationCovered("summary"))
        {
            if(!TryPublishAddressedCostReadback(scopedInsert,FocusOwnerCurrent))
            {
                if(retainedSummary)InvalidateCostSummary();
                if(scopedInsert?.LinkedSummaryWorkWarmSeed is {} warmSeed)
                {
                    if(!PassiveFinancialCovered("summary")) _ = LoadCostSummaryAsync(linkedWorkWarmSeed:warmSeed);
                }
                else if(!PassiveFinancialCovered("summary")) _ = LoadCostSummaryAsync();
            }
            else RetainFinancialRootPassiveTerminal(scopedInsert,"summary");
        }
        if (_visibleEstimateMode == "totals" && !TryPublishMixedArticleTerminal(FocusOwnerCurrent) &&
            !TryPublishParentTotals(scopedInsert, FocusOwnerCurrent) && !PassiveFinancialCovered("totals")) _ = LoadCostTotalsAsync();
        if (_visibleEstimateMode == "materials" && !DeferredLinkedNavigationCovered("materials"))
        {
            if(!TryPublishAddressedCostReadback(scopedInsert,FocusOwnerCurrent))
            {
                if(!PassiveFinancialCovered("materials")) _ = LoadMaterialsAsync(stagedDerivedParent:
                    FocusOwnerCurrent() ? CaptureStagedDerivedMaterialsParent(scopedInsert,est,focusCursor):null);
            }
            else RetainFinancialRootPassiveTerminal(scopedInsert,"materials");
        }
        if (_inlineStagesOn)
        {
            if (!_stageReadbackRequired) _ = RefreshInlineStagesAsync();
        }
        else
            ApplyRequestedInlineStages();
        // A context-menu request can select the tab before the first estimate
        // snapshot exists. The checked tab is the intent; a later user tab
        // selection supersedes it rather than being overridden by the load.
        if (_isContract && !_detached && ContractActsTab.IsChecked == true &&
            (_activeContractWorkspace != "acts" || _ownedDraftNavigation is not null))
            SetContractWorkspace("acts");
        return true;
    }


    private void PublishDocumentTitle(EstimateDocument est, DocRow metadata, DocRow? stageParent,
        EstimateVisualPolicy.Header header)
    {
        if (CurrentHeaderLabelPreview?.Title is { } title && ReferenceEquals(est, _estimate) &&
            ReferenceEquals(metadata, _doc))
            header = header with { Title = title, FullTitle = title };
        TitleText.Text = metadata.IsStage
            ? StageMutationPolicy.DisplayTitle(metadata, stageParent)
            : header.Title;
        // Python has no separate counter row in the header. Keep the full
        // title and counts available without expanding or crowding the toolbar.
        TitleText.ToolTip = $"{(metadata.IsStage ? TitleText.Text : header.FullTitle)}\n" +
            $"{est.Positions} {CountForm(est.Positions, "позиция", "позиции", "позиций")} · " +
            $"{est.Systems} {CountForm(est.Systems, "система", "системы", "систем")}";
    }

    internal sealed record EstimateMoneyLabels(string Materials,string Total,string Vat,string Caption,string Compact,
        string Discount,bool HasDiscount,bool SourceCheckVisible,string? SourceCheckToolTip);

    // Both confirmed and provisional frames use the final same formatter.
    // Suppress source comparison during preview without changing footer geometry.
    internal static EstimateMoneyLabels FormatEstimateMoneyLabels(EstimateDocument est,bool provisional)
    {
        string materials=N2(est.VatTop?est.Totals.Materials:est.Statistics.Materials);
        string total=N2(est.Totals.Total),vatAmount=N2(est.Totals.Vat),rate=Rate(est.VatRate);
        var hasDiscount=est.Totals.DiscountPercent!=0m;
        string caption=hasDiscount ? "ИТОГО со скидкой" : "ИТОГО с НДС";
        string discount=hasDiscount?$"Скидка {est.Totals.DiscountPercent:0.#########}%: −{N2(est.Totals.DiscountAmount)} ₽":"";
        string vat=est.VatTop?$"НДС {rate} сверху: {vatAmount} ₽":$"В том числе НДС {rate}: {vatAmount} ₽";
        string compact=est.VatTop
            ? $"ИТОГО без НДС {N2(est.Totals.Net)}   ·   НДС {rate} {vatAmount}   ·   ИТОГО с НДС {total} ₽"
            : $"Материалы {materials}   ·   СМР {N2(est.Statistics.Smr)}" +
              (est.Statistics.WorkRows!=0 ? $" (в т.ч. монтаж строками {N2(est.Statistics.WorkRows)})" : "") +
              (est.Totals.Pnr!=0 ? $"   ·   ПНР {N2(est.Totals.Pnr)}" : "") +
              $"   ·   ИТОГО с НДС {total} ₽";
        if(hasDiscount)compact += $"   ·   {discount}";
        var sourceCheck=est.SourceCheck;
        return new(materials,total,vat,caption,compact,discount,hasDiscount,!provisional&&sourceCheck.Matches==false,
            sourceCheck.Details.Length>0?sourceCheck.Details:null);
    }

    private void PublishEstimateMoney(EstimateDocument est, bool preserveEditor = false,bool preserveLayout=false,bool provisional=false,
        EstimateMoneyLabels? prepared=null)
    {
        using var totalsTiming = StartupTrace.Measure("estimate_ui_header_totals");
        using var inputTiming=GridEditInteraction.MeasureInputPhase(EstimateGrid,"estimate_header_final_labels");
        var labels=prepared ?? FormatEstimateMoneyLabels(est,provisional);
        bool keepLayout=preserveLayout && SmrCard.Visibility==(est.VatTop?Visibility.Collapsed:Visibility.Visible) &&
            TransportCard.Visibility==Visibility.Visible &&
            PnrCard.Visibility==(est.SmrMode=="pos"||est.Totals.Pnr!=0m?Visibility.Visible:Visibility.Collapsed);
        SmrCard.Visibility = est.VatTop ? Visibility.Collapsed : Visibility.Visible;
        if(!keepLayout)LayoutTotalsCards();
        if (est.VatTop)
            MaterialsText.ToolTip = "Работы и материалы — строками одной сметы, как у заказчика";
        else if (est.Statistics.WorkRows != 0)
            MaterialsText.ToolTip = $"Без строк «Монтаж …» ({N2(est.Statistics.WorkRows)}) — они считаются как СМР";
        else
            MaterialsText.ClearValue(ToolTipProperty);

        TransportCard.Visibility = Visibility.Visible;
        if (!preserveEditor || !TransportEdit.IsKeyboardFocusWithin)
            TransportEdit.Text = est.Totals.Transport == 0m ? "0" : N2(est.Totals.Transport);
        // Python kp_editor._fill_totals: keep a zero PNR field only in position-based SMR.
        // Other modes can enter the amount through the dedicated «Итоги» tab.
        PnrCard.Visibility = est.SmrMode == "pos" || est.Totals.Pnr != 0m
            ? Visibility.Visible : Visibility.Collapsed;
        if (!preserveEditor || !PnrEdit.IsKeyboardFocusWithin)
            PnrEdit.Text = est.Totals.Pnr == 0m ? "0" : N2(est.Totals.Pnr);
        if (!preserveEditor || !SmrEdit.IsKeyboardFocusWithin)
            SmrEdit.Text = est.SmrMode == "percent"
            ? NumberText.QtyText(est.SmrPercent)
            : N2(string.IsNullOrWhiteSpace(est.SmrMode) || est.SmrMode == "sum"
                ? est.Statistics.Smr : est.Totals.Smr);

        SourceCheckChip.Visibility=labels.SourceCheckVisible?Visibility.Visible:Visibility.Collapsed;
        SourceCheckChip.ToolTip=labels.SourceCheckToolTip;
        // The authoritative frame now owns these passive labels even when a
        // previously mounted opening was superseded rather than reused.
        if (_initialEstimateOpening is { } opening) opening.MoneyReplaced = true;
        SetEstimateMoneyDisplay(est, labels);
    }

    private void ToggleSection_Click(object sender, RoutedEventArgs e)
    {
        if (_initialEstimateOpening is not null || sender is not Button { DataContext: EditableEstimateRow section } ||
            !section.IsExpandable) return;

        if (section.IsGroup)
        {
            if (!_expandedGroupKeys.Add(section.GroupKey))
                _expandedGroupKeys.Remove(section.GroupKey);
            ApplyFilter();
            e.Handled = true;
            return;
        }
        if (section.IsTypeHeader)
        {
            if (!_collapsedTypeKeys.Add(section.TypeKey))
                _collapsedTypeKeys.Remove(section.TypeKey);
            ApplyFilter();
            e.Handled = true;
            return;
        }
        if (section.IsAreaSummary)
        {
            if (!_expandedAreaSummaries.Add(section.Id))
                _expandedAreaSummaries.Remove(section.Id);
            section.IsCollapsed = !_expandedAreaSummaries.Contains(section.Id);
            ApplyFilter();
            e.Handled = true;
            return;
        }
        var id = section.Source.SystemId;
        _estimateSearchDisclosure.UpdateQuery(EstimateSearch.Text);
        _estimateSearchDisclosure.Toggle(id, _collapsedSectionIds);
        ApplyFilter();
        e.Handled = true;
    }

    // The five original contract sections share the same document workspace:
    // real SQL Server-backed panes are loaded only on first activation.
    private readonly ContractWorkspaceTabs _contractTabs = new();
    private string _activeContractWorkspace => _contractTabs.Page;
    private ProcurementPane? _contractProcurementPane;
    private ShipmentsPane? _contractShipmentsPane;
    private ContractActsWorkspace? ContractActsControl => ContractActsPanel?.Child as ContractActsWorkspace;

    internal static ContractActsWorkspace EnsureContractActsWorkspace(Border host)
    {
        if (host.Child is ContractActsWorkspace existing) return existing;
        using var timing = StartupTrace.Measure("estimate_lazy_acts");
        var workspace = new ContractActsWorkspace();
        host.Child = workspace;
        return workspace;
    }

    private void ContractEstimate_Checked(object sender, RoutedEventArgs e) =>
        SetContractWorkspace("estimate");

    private void ContractCosts_Checked(object sender, RoutedEventArgs e) =>
        SetContractWorkspace("costs");

    private void ContractProcurement_Checked(object sender, RoutedEventArgs e) =>
        SetContractWorkspace("procurement");

    private void ContractShipments_Checked(object sender, RoutedEventArgs e) =>
        SetContractWorkspace("shipments");

    private void ContractActs_Checked(object sender, RoutedEventArgs e) =>
        SetContractWorkspace("acts");

    private ContractActsWorkspace.OwnedDraftTarget? _ownedDraftNavigation;

    internal void RequestOwnedContractAct(ContractActsWorkspace.OwnedDraftTarget target)
    {
        if(!_isContract || target.ContractId!=_contractId || _scopedReadNonce is null ||
            target.AgreementId<=0 || target.ActId<=0 || target.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Исходный владелец КС-2 изменился.");
        _ownedDraftNavigation=target;
        if(IsLoaded && !_detached)RequestContractActs();
    }

    internal void RequestContractActs()
    {
        if (!_isContract || _detached || !IsEnabled) return;
        if (ContractActsTab.IsChecked != true)
            ContractActsTab.IsChecked = true;
        else if (_estimate is not null && _activeContractWorkspace != "acts")
            SetContractWorkspace("acts");
    }

    // Only already admitted, independent native estimate notes can lend their
    // own parent visit to a covered KS page. The KS editor gets no old writer
    // or export floor: the ordinary parent readback opens it afterwards.
    private AcceptedCellTab? _coveredContractActs;
    private AcceptedCellTab? PendingContractActsNote =>
        _isContract && _visibleEstimateMode=="estimate" && _activeContractWorkspace=="estimate" &&
        !_refreshing && _reloadCancellation is null && _financialRootPassiveCover is null &&
        ContractActsControl?.HasCacheActivity!=true &&
        NavigableCellTab is {Mode:"estimate",Burst:{CostTabOwner:null,Arrival:null,StageSnapshot:null,
            GroupLane:null,CompanyRows:null,PurchasePair:null,LinkedQuantities:null,FinancialRootBasis:null,
            CrossNotesJoined:false} burst} tab &&
        ReferenceEquals(tab.Grid,EstimateGrid) && ReferenceEquals(tab.Rows,EstimateGrid.ItemsSource) &&
        burst.Preparation.IsCompletedSuccessfully && burst.Accepted.Count>0 &&
        burst.Accepted.All(a=>a.Field=="note" && a.Command.Adapter is SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} &&
            a.Command.Intent.Changes is [{Target:{Entity:SqlWriteEntity.Position,Field:"note"} target}] && target.Id==a.Id &&
            ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            (!a.Completion.IsCompleted || OwnCellReceipt(burst,a)))?tab:null;

    private bool CoveredContractActsCurrent(AcceptedCellTab source) =>
        ReferenceEquals(source,_coveredContractActs) && _isContract && !_detached && IsLoaded && IsVisible &&
        _visibleEstimateMode=="acts" && _activeContractWorkspace=="acts" &&
        ReferenceEquals(_financialRootPassiveCoveredPanel,ContractActsPanel) &&
        source.DisplaySession==_scopedSession && source.Burst.Document.ContractId==_contractId &&
        source.Burst.Nonce==_scopedReadNonce && source.Burst.Connection==_sqlConnectionString;

    private void BindContractActsWorkspace()
    {
        var ks=EnsureContractActsWorkspace(ContractActsPanel);
        if (_scopedReadNonce is { } ksNonce)
        {
            if (_scopedCursor is not { IsPartial:false } ksCursor)
                throw new InvalidOperationException("Сначала обновите исходный снимок договора S-01.");
            var draft=_ownedDraftNavigation;
            if(draft is not null)
            {
                if(!ksCursor.IsCompletedContinuationOf(draft.Cursor) || _refreshing && !_estimateReadbackPublicationPending)
                    return; // exact destination waits for its own fresh estimate
                _ownedDraftNavigation=null;
                if(draft.ContractId!=_contractId || _doc.LegalIdentity?.AgreementId!=draft.AgreementId)
                    throw new SqlWriteDependencyException("Изменилась принадлежность выбранной КС-2.");
            }
            ks.BindOwnedKs2(_sqlConnectionString, ksNonce, _contractId, _estimate!.Title, ksCursor,
                () => IsLoaded && IsVisible && !_detached && !_serverConflict && !_estimateReadbackPublicationPending &&
                    _scopedReadNonce == ksNonce && _estimate is { } shown &&
                    (_scopedFeedCursor ?? _scopedCursor) is { IsPartial: false } floor
                    ? new(_doc, shown.Title, floor) : null,draft);
        }
        else
            ks.Bind(_sqlConnectionString, _contractId, _estimate!.Title);
    }

    private void CompleteCoveredContractActs()
    {
        if(_coveredContractActs is not {} source || !CoveredContractActsCurrent(source) || ContractActsTab.IsChecked!=true ||
            _estimate is not {} document || !ScopedEstimateReady(document) || HasScopedCloseBarrier ||
            _scopedCellBurst is not null || _estimateReadbackPublicationPending || _scopedCursor?.IsCompletedContinuationOf(source.Burst.Cursor)!=true)return;
        try
        {
            // Keep the host hidden during the bind, so a cached act cannot
            // launch its old-floor visibility refresh before the new floor.
            BindContractActsWorkspace();
            if(!CoveredContractActsCurrent(source) || ContractActsTab.IsChecked!=true || !ScopedEstimateReady(document) || HasScopedCloseBarrier)return;
            ContractActsPanel.Visibility=Visibility.Visible;
            if(!CoveredContractActsCurrent(source) || ContractActsTab.IsChecked!=true)return;
            _coveredContractActs=null;
            HideFinancialRootPassiveCover();
        }
        catch(Exception ex)
        {
            if(CoveredContractActsCurrent(source))SetStatus("Не удалось открыть КС после сверки: "+ex.Message,true);
        }
    }

    /// <summary>
    /// Keep the actual editors in place instead of opening another Window.
    /// The standalone-window wrappers still serve legacy context-menu entry points.
    /// Re-selecting a cached page refreshes its data from SQL Server.
    /// </summary>
    private void SetContractWorkspace(string page)
    {
        // Checked events fire during InitializeComponent, before the named
        // content hosts exist. Never attempt a DB read until the document loads.
        if (!_isContract || _estimate is null || ContractActsPanel is null ||
            ContractCostsPanel is null || ContractProcurementPanel is null ||
            ContractShipmentsPanel is null)
            return;

        // A direct Checked event or a cached-page request can bypass preview.
        // Restore the main Costs radio without re-entering its selected section.
        var requested = page switch { "estimate" => ContractEstimateTab, "costs" => ContractCostsTab, "acts" => ContractActsTab, _ => null };
        var wasChecked = requested?.IsChecked == true;
        if (_restoringEditorTab || requested is not null && (RestorePinnedEditorTab(requested) || wasChecked && requested.IsChecked != true))
            return;

        var was = _activeContractWorkspace;
        if(page=="acts" && _coveredContractActs is not null)return;
        var coverActs = page=="acts" && HasScopedCloseBarrier ? PendingContractActsNote : null;
        var returningCoveredActs = page!="acts" && _coveredContractActs is not null;
        if(page=="acts" && was!=page && (HasScopedCloseBarrier && coverActs is null ||
            coverActs is not null && !ShowFinancialRootPassiveCover(ContractActsPanel)))
        {
            // A reentrant change between radio validation and page selection
            // must not enter the ordinary KS binder on the old parent floor.
            var source=was switch
            {
                "costs"=>ContractCostsTab,"procurement"=>ContractProcurementTab,
                "shipments"=>ContractShipmentsTab,_=>ContractEstimateTab
            };
            _restoringEditorTab=true;
            try { source.IsChecked=true; }
            finally { _restoringEditorTab=false; }
            return;
        }
        if(coverActs is not null)
            _coveredContractActs=coverActs;
        else if(returningCoveredActs)
        {
            _coveredContractActs=null;
            HideFinancialRootPassiveCover();
        }
        if(page!="acts" && page!=was)_ownedDraftNavigation=null;
        var openingDocument = _estimate;
        var openingCursor = _scopedCursor;
        _contractTabs.SelectPage(page);
        _visibleEstimateMode = _contractTabs.VisibleMode;
        CancelInactiveCostReads(_visibleEstimateMode);
        var estimate = page == "estimate";
        var acts = page == "acts";
        // KS has its own document identity and navigation; no duplicate estimate header.
        DocumentIdentityPanel.Visibility = acts ? Visibility.Collapsed : Visibility.Visible;
        DocumentHeaderLayout.Visibility = acts ? Visibility.Collapsed : Visibility.Visible;
        DocumentHeaderLayout.MinimumLeftWidth = acts ? 0 : 420;
        EstimateTablePanel.Visibility = estimate ? Visibility.Visible : Visibility.Collapsed;
        ContractActsPanel.Visibility = acts && coverActs is null ? Visibility.Visible : Visibility.Collapsed;
        // CostSummaryPane (contract) replaced by the same panels as KP (Materials/Summary/Totals).
        ContractCostsPanel.Visibility = Visibility.Collapsed;
        ContractProcurementPanel.Visibility = page == "procurement" ? Visibility.Visible : Visibility.Collapsed;
        ContractShipmentsPanel.Visibility = page == "shipments" ? Visibility.Visible : Visibility.Collapsed;
        // Main tabs stay visible; only the dedicated second row opens under Costs.
        KpDocumentTabs.Visibility = Visibility.Collapsed;
        ContractCostNavigation.Visibility = _contractTabs.ShowCostNavigation
            ? Visibility.Visible : Visibility.Collapsed;
        MaterialsPanel.Visibility = Visibility.Collapsed;
        SummaryPanel.Visibility = Visibility.Collapsed;
        TotalsPanel.Visibility = Visibility.Collapsed;
        EstimateToolsBar.Visibility = estimate ? Visibility.Visible : Visibility.Collapsed;
        TotalsFooterPanel.Visibility = estimate ? Visibility.Visible : Visibility.Collapsed;
        LockedBar.Visibility = estimate && _estimate.Locked
            ? Visibility.Visible : Visibility.Collapsed;

        try
        {
            switch (page)
            {
                case "estimate":
                    // Revalidate the published estimate on SQL Server. A clean
                    // unchanged snapshot need not be mapped and rebound again.
                    if (was != "estimate" && (!returningCoveredActs || !HasScopedCloseBarrier && _reloadCancellation is null))
                        _ = ReloadDocumentAsync(allowUnchanged: true);
                    break;
                case "acts":
                    if(coverActs is null)BindContractActsWorkspace();
                    break;
                case "costs":
                    // Keep the selected subsection when returning from another main tab.
                    // Apply explicitly even if the RadioButton was already checked.
                    ApplyEstimateMode(_contractTabs.CostSection);
                    break;
                case "procurement":
                    if (_contractProcurementPane is null)
                    {
                        using var timing = StartupTrace.Measure("estimate_lazy_procurement");
                        ContractProcurementHost.Content = _contractProcurementPane =
                            new ProcurementPane(_sqlConnectionString, _contractId, _estimate.Title, _scopedReadNonce, _scopedCursor,
                                () => _scopedReadNonce is null && !_detached, _objectId,
                                () => _scopedReadNonce is { } nonce && CanOpenOwnedFiles(_sqlConnectionString, nonce)
                                    ? _scopedCursor : null);
                        if (_scopedReadNonce is not null)
                            _contractProcurementPane.OwnHistoryToolbarChanged += UpdateUndoButtons;
                    }
                    else if (was != page) _contractProcurementPane.RefreshOnTabReturn();
                    break;
                case "shipments":
                    if (_contractShipmentsPane is null)
                    {
                        using var timing = StartupTrace.Measure("estimate_lazy_shipments");
                        ContractShipmentsHost.Content = _contractShipmentsPane =
                            new ShipmentsPane(_sqlConnectionString, _objectId, _estimate.ObjectName,
                                () => _scopedReadNonce is null && !_detached, _scopedReadNonce,
                                () => _scopedReadNonce is not null && !_detached, _scopedCursor);
                    }
                    else if (was != page) _contractShipmentsPane.RefreshOnTabReturn();
                    break;
            }
        }
        catch (Exception ex)
        {
            // A selected radio won't raise Checked on another click. If the
            // initial KS bind failed, return to the still-owned previous page
            // rather than leave a blank, selected KS tab with no retry path.
            bool StillOpeningActs() => !_detached && ReferenceEquals(openingDocument, _estimate) &&
                ReferenceEquals(openingCursor, _scopedCursor) && _activeContractWorkspace == page;
            if (page == "acts" && (!StillOpeningActs() || ContractActsTab.IsChecked != true)) return;
            if (page == "acts" && was != page)
            {
                var previousTab = was switch
                {
                    "costs" => ContractCostsTab,
                    "procurement" => ContractProcurementTab,
                    "shipments" => ContractShipmentsTab,
                    _ => ContractEstimateTab
                };
                _restoringEditorTab = true;
                try { previousTab.IsChecked = true; }
                finally { _restoringEditorTab = false; }
                if (!StillOpeningActs() || previousTab.IsChecked != true) return;
                SetContractWorkspace(was);
            }
            MessageBox.Show(Window.GetWindow(this), ex.Message,
                "Не удалось открыть раздел документа", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_scopedReadNonce is not null && (was == "procurement" || page == "procurement"))
                UpdateUndoButtons();
        }
    }

    private bool _restoringEditorTab;
    private RadioButton? _cancelingEditorTabSource;

    // Visual navigation is not a document transfer or a writer. Remember the actual
    // row only AFTER EnqueueScoped accepted this editor's input. Never commit a later draft.
    private sealed record AcceptedCellTab(ScopedCellBurst Burst, string Mode, DataGrid Grid, object? Rows, object? Row)
    {
        internal bool Navigated { get; set; }
        internal IReadOnlySet<string>? DisplayKinds { get; init; }
        internal Guid DisplaySession { get; init; }
        internal Func<bool>? StandaloneCurrent { get; set; }
        internal SupplierMaterialDisplay? SupplierDisplay;
        internal IWarmInput? InputPrefix { get; set; }
        internal CrossNoteOffer? CrossNote { get; set; }
        internal (long Estimate,int Source)? EstimateArrival { get; set; }
        internal long? EstimateOriginReturnVisit { get; set; }
        internal Func<string,bool>? WarmDiscountTarget;
        internal Func<string,string,Action?>? BeginOwnMove;
        internal CancellationTokenSource? DiscountPreparation;
        internal CostMaterialsData? DiscountMaterials;
        internal MaterialAggregate? MaterialsPrepared;
        internal Func<bool>? MaterialsOriginReturn;
        internal Func<bool>? SummaryOriginReturn;
        internal CompanySummaryTotalsPreview? CompanySummaryTotals;
        internal Action? WithdrawSummaryGroup;
        internal Action? RestoreSummaryAggregate;
        internal PreparedSummaryProjection? SummaryPrepared;
        internal WarmCostReturn? ReverseCost;
        internal WarmMaterialReturn? ReverseMaterials => ReverseCost as WarmMaterialReturn;
        internal WarmSummaryReturn? ReverseSummary => ReverseCost as WarmSummaryReturn;
        internal string? PreviousMode { get; init; }
        internal Action? SharedPrice;
        internal EstimateDocument? Image;
        internal CostSummaryAmounts.Snapshot? SummaryAmounts;
        internal CostSummaryData? AcceptedSummarySource;
        internal CostMaterialsData? ColdMaterials;
        internal (OrdinarySalePublication<CostMaterialsPosition> Publication,SqlWriteFeedCursor Cursor)? ColdMaterialsOrdinarySales;
        internal CostSummaryData? ColdSummary;
        internal (OrdinarySalePublication<CostSummaryRow> Publication,SqlWriteFeedCursor Cursor)? ColdSummaryOrdinarySales;
        internal TagRules? ColdRules;
        internal CostTotalsData? ColdTotals;
        internal (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,long Visit)? ColdMaterialsRead, ColdSummaryRead, ColdTotalsRead;
        internal Func<bool>? ImageCurrent;
        internal (EstimateDocument First,Func<bool> Owner)? WarmPairReturn;
        internal Task<AcceptedMoneyImage?>? Delta;
        internal CancellationTokenSource? Display;
        internal AcceptedColdTarget? ColdDisplay;
        internal void RetireSharedPrice()
        {
            ColdDisplay = null;
            var display = Interlocked.Exchange(ref Display, null);
            display?.Cancel();
            display?.Dispose();
            Interlocked.Exchange(ref SharedPrice, null)?.Invoke();
        }
    }
    private AcceptedCellTab? _acceptedCellTab;
    private bool RetainingAcceptedCellTab { get; set; }

    private void CaptureAcceptedCellTab(ScopedCellBurst burst,WarmEstimateNumber? opposing=null)
    {
        bool companyEstimate=CompanyEstimateTotalsCandidate(burst);
        if(burst.LinkedPriceSeries is not null || burst.LinkedQuantities is not null || burst.FinancialRootBasis is not null &&
            !CompanySummaryDisplayCandidate(burst) && !companyEstimate)return; // other graph/stage owners remain local
        var grid = _visibleEstimateMode switch
        { "estimate" => EstimateGrid, "materials" => MaterialsGrid, "summary" => SummaryGrid, "totals" => TotalsGrid, _ => null };
        if (grid is null) return;
        var previous = _acceptedCellTab is { Navigated: true } old && ReferenceEquals(old.Burst,burst) ? old : null;
        var returning=opposing is not null && previous is not null ? CaptureReverseCost(previous,opposing) : null;
        _acceptedCellTab?.RetireSharedPrice();
        _acceptedCellTab = new(burst, _visibleEstimateMode, grid, grid.ItemsSource,
            companyEstimate?RowViewIndex.MountedPosition((int)burst.Accepted[0].Id):
            burst.GroupLane is { } lane && burst.Accepted.Count<=lane.Reservations.Count ?
                lane.Reservations[burst.Accepted.Count-1].Row : grid.CurrentCell.Item)
            { Navigated = previous is not null, PreviousMode = previous?.Mode == _visibleEstimateMode ? previous.PreviousMode : previous?.Mode,
                DisplayKinds=previous?.DisplayKinds ?? _scopedFeedKinds, DisplaySession=previous?.DisplaySession ?? _scopedSession,
                ReverseCost=returning };
        if(companyEstimate)CaptureCompanyEstimateTotals(_acceptedCellTab);
    }

    private AcceptedCellTab? CurrentAcceptedCellTab => _acceptedCellTab is { Burst: var burst } tab &&
        (ReferenceEquals(burst, _scopedCellBurst) || _scopedCellBurst is null && tab.StandaloneCurrent?.Invoke() == true) &&
        ReferenceEquals(burst.Document, _estimate) &&
        ReferenceEquals(burst.Cursor, _scopedCursor) && burst.Nonce == _scopedReadNonce && burst.Connection == _sqlConnectionString &&
        tab.DisplaySession==_scopedSession && tab.DisplayKinds is { } kinds && _scopedFeedKinds is { } liveKinds && kinds.SetEquals(liveKinds) &&
        !_detached && IsLoaded && IsVisible && IsEnabled && !_inlineStagesOn && !_stageReadbackRequired &&
        _scopedStageReadbacks.Count == 0 && _scopedConfirmedReadback is null && _scopedUnresolved is null &&
        !_estimateReadbackPublicationPending && !_serverConflict && _saveError is null && _scopedQueue is { Blocked: false } &&
        _costTabSavingMode is null && (burst.Running || _saveAwaitingReadback) && _scopedWritePending == burst.Running &&
        Volatile.Read(ref _pendingWrites) == (burst.Running ? 1 : 0) ? tab : null;

    // Keep writer/admission callers on the original ordinary lane. A company
    // graph can lend only its completed Summary money display to warm Totals.
    private AcceptedCellTab? NavigableCellTab => CurrentAcceptedCellTab is {Burst:{LinkedPriceSeries:null,FinancialRootBasis:null}} tab &&
        (tab.Burst.GroupLane is null || tab.Burst.SummaryGroupLane is { } groups &&
            groups.Reservations.Count==tab.Burst.Accepted.Count) ? tab : null;
    private AcceptedCellTab? CompanySummaryDisplayFor(string? mode) =>
        CurrentAcceptedCellTab is {CompanySummaryTotals:{} proof} tab && proof.Current() &&
        (tab.Mode=="summary" && mode is ("summary" or "totals") && _visibleEstimateMode is ("summary" or "totals") ||
         tab.Mode=="estimate" && mode is ("estimate" or "totals") && _visibleEstimateMode is ("estimate" or "totals")) ? tab : null;
    private string? CompanySummaryMode(RadioButton target)=>!_isKp?null:target==SummaryModeTab?"summary":
        target==TotalsModeTab?"totals":target==EstimateModeTab?"estimate":null;

    // Release retained overlays only at a real publication or failure, never on a sibling click.
    private void RetireAcceptedCellTab()
    {
        var tab = _acceptedCellTab;
        _acceptedCellTab = null;
        tab?.SupplierDisplay?.Withdraw();
        tab?.DiscountPreparation?.Cancel();
        tab?.RetireSharedPrice();
        if (tab is not { Navigated: true, StandaloneCurrent: null }) return;
        Clear(tab.Mode);
        if (tab.PreviousMode is { } previous) Clear(previous);
        void Clear(string mode)
        {
            switch (mode)
            {
                case "estimate": ClearScopedEstimatePricePreviews(); break;
                case "materials": ClearMaterialsSalePreviews(); ClearCostTabIdentityPreviewForTab(true); break;
                case "summary": ClearSummarySalePreview(_summarySalePreviewOwner); ClearCostTabIdentityPreviewForTab(false); break;
                // Totals keeps its typed receipt/expense witness for its own guarded publication.
            }
        }
    }

    private RadioButton? PinnedEditorTab(RadioButton target)
    {
        if (_scopedReadNonce is null || _estimate is null || _detached) return null;
        var kpTab = _isKp && (target == EstimateModeTab || target == MaterialsModeTab ||
            target == SummaryModeTab || target == TotalsModeTab);
        var mainTab = _isContract && (target == ContractEstimateTab || target == ContractCostsTab || target == ContractActsTab);
        var costTab = _isContract && _contractTabs.ShowCostNavigation &&
            (target == ContractMaterialsModeTab || target == ContractSummaryModeTab || target == ContractTotalsModeTab);
        if (!kpTab && !mainTab && !costTab) return null;

        var mode = _visibleEstimateMode;
        var actEditor = mode == "acts" ? ContractActsControl?.ActiveActTabEditor : null;
        DataGrid? SourceGrid() => mode switch
        {
            "estimate" => EstimateGrid, "materials" => MaterialsGrid, "summary" => SummaryGrid,
            "totals" => TotalsGrid, "acts" => ContractActsControl?.ActiveActTabEditor?.ActTabGrid, _ => null
        };
        RadioButton? source = mode switch
        {
            "estimate" => kpTab ? EstimateModeTab : ContractEstimateTab,
            "materials" => kpTab ? MaterialsModeTab : mainTab ? ContractCostsTab : ContractMaterialsModeTab,
            "summary" => kpTab ? SummaryModeTab : mainTab ? ContractCostsTab : ContractSummaryModeTab,
            "totals" => kpTab ? TotalsModeTab : mainTab ? ContractCostsTab : ContractTotalsModeTab,
            "acts" when mainTab => ContractActsTab,
            _ => null
        };
        if (source is null || target == source) return null;
        if (_cancelingEditorTabSource is not null) return _cancelingEditorTabSource;
        if (HasPendingTabWrite(target)) return source;

        var grid = SourceGrid(); var doc = _estimate; var cursor = _scopedCursor;
        var nonce = _scopedReadNonce; var session = _scopedSession; var connection = _sqlConnectionString;
        var visits = (_scopedEstimateVisit, _materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);
        bool Owner() => !_detached && mode == _visibleEstimateMode && ReferenceEquals(doc, _estimate) &&
            ReferenceEquals(cursor, _scopedCursor) && nonce == _scopedReadNonce && session == _scopedSession &&
            connection == _sqlConnectionString && visits == (_scopedEstimateVisit, _materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit) &&
            ReferenceEquals(grid, SourceGrid()) && (mode != "acts" || ReferenceEquals(actEditor, ContractActsControl?.ActiveActTabEditor));
        _cancelingEditorTabSource = source;
        try
        {
            if (grid is not null && GridEditInteraction.EditingCellContent(grid) is not null)
            {
                // Cancellation precedes both radio focus and Checked. Only the
                // actual local cell is discarded; accepted FIFO/receipts survive.
                var cancelled = mode == "estimate" ? CancelEstimateTabDraft(Owner) : GridEditInteraction.TryCancelTabEditor(grid, Owner);
                if (!cancelled || !Owner() || HasPendingTabWrite(target)) return source;
            }
            if (mode == "estimate" && !DiscardHeaderTabDraft(Owner) ||
                mode == "acts" && actEditor is not null && !actEditor.DiscardActChargeTabDraft(Owner)) return source;
            // WPF can retain a harmless idle row after a successfully submitted cell.
            if (grid is not null && GridEditInteraction.HasPendingEdit(grid) && (NavigableCellTab ?? CompanySummaryDisplayFor(CompanySummaryMode(target))) is { } accepted)
            {
                bool SameAcceptedRow() => Owner() && ReferenceEquals(accepted, NavigableCellTab ?? CompanySummaryDisplayFor(CompanySummaryMode(target))) && ReferenceEquals(grid, accepted.Grid) &&
                    ReferenceEquals(grid.ItemsSource, accepted.Rows) && grid.Items is System.ComponentModel.IEditableCollectionView items &&
                    (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem, accepted.Row) || accepted.CompanySummaryTotals is not null &&
                        items.CurrentEditItem is SummaryRow row && accepted.Burst.CompanyRows?.Contains(row.PositionId)==true &&
                        _summaryMoneyDrafts.Values.Any(d=>ReferenceEquals(d.PriceOwner,row)));
                if (!SameAcceptedRow() || !GridEditInteraction.FinishIdleRowEdit(grid, SameAcceptedRow)) return source;
            }
            else if(grid is not null && GridEditInteraction.HasPendingEdit(grid) &&
                CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target)))
            {
                bool SameDeferredRow()=>Owner()&&CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target))&&
                    grid.Items is System.ComponentModel.IEditableCollectionView items&&
                    (!items.IsEditingItem||DeferredLinkedIdleRow(grid,items.CurrentEditItem));
                if(!SameDeferredRow()||!GridEditInteraction.FinishIdleRowEdit(grid,SameDeferredRow))return source;
            }
            else if(grid is not null && GridEditInteraction.HasPendingEdit(grid) &&
                CanNavigateFinancialRootPassive(PassiveFinancialMode(target)) && _scopedCellBurst is {} financial)
            {
                bool SameFinancialRow() => Owner() && CanNavigateFinancialRootPassive(PassiveFinancialMode(target)) &&
                    ReferenceEquals(financial,_scopedCellBurst) &&
                    grid.Items is System.ComponentModel.IEditableCollectionView items &&
                    (!items.IsEditingItem ||
                        ReferenceEquals(grid,EstimateGrid) && items.CurrentEditItem is EditableEstimateRow row &&
                            financial.CompanyRows?.Contains(row.Id)==true && RowViewIndex.ByPositionId.TryGetValue(row.Id,out var own) &&
                            ReferenceEquals(own,row) ||
                        _financialRootPassive is {Active:true} cross && ReferenceEquals(financial,cross.Burst) &&
                            cross.Target.Mode==mode && ReferenceEquals(grid,cross.Target.Grid) &&
                            ReferenceEquals(grid.ItemsSource,cross.Target.Rows) &&
                            items.CurrentEditItem is {} cost && GridSelectionScope.IsCurrentRow(grid,cost) &&
                            (cost is MaterialsRow m && m.PositionId>0 && financial.CompanyRows?.Contains(m.PositionId)==true ||
                             cost is SummaryRow sum && sum.MemberIds is [var member] && member==sum.PositionId &&
                                financial.CompanyRows?.Contains(member)==true));
                if(!SameFinancialRow() || !GridEditInteraction.FinishIdleRowEdit(grid,SameFinancialRow))return source;
            }
            return Owner() && !HasPendingTabWrite(target) ? null : source;
        }
        catch (InvalidOperationException) { return source; } // validation/reentrant layout: keep original radio
        finally { _cancelingEditorTabSource = null; }
    }

    private string? PassiveFinancialMode(RadioButton target) => !_isKp ? null :
        target==EstimateModeTab ? "estimate" : target==MaterialsModeTab ? "materials" : target==SummaryModeTab ? "summary" :
            target==TotalsModeTab ? "totals" : null;

    private bool HasPendingTabWrite(RadioButton target) =>
        DeferredFinancialPending && !CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target)) || HasScopedCloseBarrier && !CanNavigateDeferredLinkedPassive(PassiveFinancialMode(target)) && (target == ContractActsTab ? PendingContractActsNote is null :
            !(target==ContractEstimateTab && _coveredContractActs is {} covered && CoveredContractActsCurrent(covered)) &&
            (NavigableCellTab is null && CompanySummaryDisplayFor(CompanySummaryMode(target)) is null &&
                !CanNavigateFinancialRootPassive(PassiveFinancialMode(target)) || _coveredContractActs is not null)) ||
        CompanyTotalsSummaryBlocked(CompanySummaryMode(target)) || _visibleEstimateMode == "acts" && target != ContractActsTab && ContractActsControl?.HasDetachedActTabWrite == true ||
        _acceptedCellTab is { StandaloneCurrent: not null } group && !CanShowStandaloneMoney(group,
            target == EstimateModeTab ? "estimate" : target == MaterialsModeTab ? "materials" : target == SummaryModeTab ? "summary" :
            target == TotalsModeTab ? "totals" : "") || _summarySupplierReadPending &&
            !(NavigableCellTab is {SupplierDisplay:{} supplier} && supplier.Ready &&
                (target == MaterialsModeTab || target == SummaryModeTab)) &&
            (_isKp || _visibleEstimateMode == "summary" || target == ContractActsTab);

    private void EditorTab_PreviewInput(object sender, RoutedEventArgs e)
    {
        // A radio receives focus before Checked and can otherwise commit the
        // draft via LostFocus. The same guard handles direct Checked events.
        if (sender is not RadioButton tab || PinnedEditorTab(tab) is null) return;
        // Focus alone is not consent to navigate. Only a left click can
        // retain a denied tab choice at this preview entry.
        if(e is System.Windows.Input.MouseButtonEventArgs {ChangedButton:System.Windows.Input.MouseButton.Left})
            TryCaptureEarlyLinkedTab(tab);
        e.Handled = true;
        if (!HasPendingTabWrite(tab))
            SetStatus("Завершите ввод в ячейке (Enter) или отмените его (Esc), затем выберите вкладку.", false);
        else if (tab == ContractActsTab)
            SetStatus("Дождитесь сохранения и сверки. Если запись не подтверждена, нажмите F5 перед входом в КС.", false);
    }

    private bool RestorePinnedEditorTab(RadioButton tab)
    {
        if (_restoringEditorTab) return true;
        if ((_cancelingEditorTabSource ?? PinnedEditorTab(tab)) is not { } source) return false;
        // Checked may bypass preview. Do not select or reload either page
        // when restoring the original radio synchronously.
        _restoringEditorTab = true;
        try { source.IsChecked = true; }
        finally { _restoringEditorTab = false; }
        return true;
    }

    private void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        // Radio buttons can fire Checked before all named controls exist.
        if (_isContract || sender is not RadioButton tab || _restoringEditorTab) return;
        CancelEarlyLinkedTabRequest(); // a later actual selection supersedes the earlier one
        bool wasChecked=tab.IsChecked==true;
        if (RestorePinnedEditorTab(tab) || tab.IsChecked != true)
        {if(wasChecked)TryCaptureEarlyLinkedTab(tab);return;}
        // Normal non-deferred selection below.
        ApplyEstimateMode(tab.Tag as string ?? "estimate");
    }

    private void ContractCostMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!_isContract || sender is not RadioButton { Tag: string mode } tab || RestorePinnedEditorTab(tab) || tab.IsChecked != true ||
            !_contractTabs.SelectCostSection(mode))
            return;
        ApplyEstimateMode(mode);
    }

    // Never adopt a revision on behalf of an old estimate or local draft.
    private bool ConfirmCostTabRevision(string expected, string observed)
    {
        var pending = Volatile.Read(ref _pendingWrites);
        if (CostTabRevisionPolicy.CanPublish(expected, _serverRevision, observed, pending)) return true;
        if (CostTabRevisionPolicy.NeedsParentReadback(expected, _serverRevision, observed, pending))
        {
            _serverConflict = true;
            _publishedEstimateRevision = "";
            SetStatus("Данные на сервере изменились. Выполняется сверка сметы…", false);
            RequestRefresh();
        }
        return false;
    }

    private void CancelInactiveCostReads(string active,bool cleanTabMove=false,string? retainedFinancialMode=null)
    {
        // An admitted native cost prefix has its own read/owner lifetime.
        // Its already completed projection must not be retired by the
        // normal inactive-tab cancellation before the observed move.
        UpdateEstimateSearchActivity(retainedFinancialMode is null?active:"");
        if (active != "summary" && retainedFinancialMode!="summary" && !_summaryBusy) CancelSummaryRead();
        if (active != "materials" && retainedFinancialMode!="materials") CancelMaterialsRead(retainCompletedForSummary:cleanTabMove && active=="summary");
        if (active != "totals") CancelTotalsRead();
    }

    // Attach once when each actual grid is created, including lazy cost tabs.
    private void AttachScopedReadbackWake(DataGrid grid)
    {
        grid.RowEditEnding += (_, _) =>
        {
            _reloadTimer.Wake();
            if (ReferenceEquals(grid, EstimateGrid)) ScheduleMaterialsPrewarm();
        };
        grid.LostKeyboardFocus += (_, _) => _reloadTimer.Wake();
    }

    private bool HasActiveCostGridEdit() =>
        HasGridEdit(SummaryGrid) || HasGridEdit(MaterialsGrid) || HasGridEdit(TotalsGrid);

    // Exercise the same lazy read/cancellation paths without simulating global input.
    internal void RetentionCostMode(string mode)
    {
        CancelEarlyLinkedTabRequest();
        var target = mode switch
        {
            "estimate" => _isContract ? ContractEstimateTab : EstimateModeTab,
            "materials" => _isContract ? ContractMaterialsModeTab : MaterialsModeTab,
            "summary" => _isContract ? ContractSummaryModeTab : SummaryModeTab,
            "totals" => _isContract ? ContractTotalsModeTab : TotalsModeTab,
            _ => null
        };
        if (target is null || RestorePinnedEditorTab(target)) return;
        ApplyEstimateMode(mode);
    }

    private void ApplyEstimateMode(string mode)
    {
        if (_costTabSavingMode is "totals")
        {
            _costTabAfterSaveMode = mode == "totals" ? null : mode;
            return;
        }
        if(mode!=_visibleEstimateMode&&TryBeginDeferredLinkedNavigation(mode))return;
        if(mode!=_visibleEstimateMode&&_deferredLinkedNavigation is not null&&!DeferredFinancialPending)ClearDeferredLinkedNavigation();
        FlushCostTabDocumentReadback(mode);
        if (_summaryDocumentReadbackPending && mode == "estimate")
        {
            _summaryDocumentReadbackPending = false;
            RequestRefresh();
        }
        if (EstimateTablePanel is null || MaterialsPanel is null ||
            SummaryPanel is null || TotalsPanel is null)
            return;
        bool passive=mode!=_visibleEstimateMode && CanNavigateFinancialRootPassive(mode);
        if(mode!=_visibleEstimateMode && !passive && _financialRootPassive is not null && !HasScopedCloseBarrier)
            ClearFinancialRootPassive();
        var accepted = mode is ("estimate" or "materials" or "summary" or "totals") ? NavigableCellTab ?? CompanySummaryDisplayFor(mode) : null;
        var arrivingFromCost=mode=="estimate" && accepted?.Mode==_visibleEstimateMode && _visibleEstimateMode is ("materials" or "summary");
        var returningEstimateOrigin=mode=="estimate" && accepted?.Mode=="estimate" && _visibleEstimateMode is ("materials" or "summary");
        if (mode != _visibleEstimateMode)
        {
            if (_acceptedCellTab is { StandaloneCurrent: not null } group && !CanShowStandaloneMoney(group, mode)) return;
            _acceptedCellTab?.RetireSharedPrice();
            if (accepted?.Mode == "materials" && _visibleEstimateMode == "materials" && _materialsAggregateQueued)
                RefreshMaterialsAggregate();
            if (mode == "estimate" && accepted is not null) ShareCostPriceWithEstimate(accepted);
        }
        CancelInactiveCostReads(mode,cleanTabMove:!passive && accepted is null && mode!=_visibleEstimateMode,
            retainedFinancialMode:_financialRootPassive is {Active:true} sourceFinancial &&
                (passive || mode==_visibleEstimateMode) ? sourceFinancial.Target.Mode:null);
        var changing=mode!=_visibleEstimateMode && accepted?.BeginOwnMove is not null;
        var finish=changing ? accepted!.BeginOwnMove!(_visibleEstimateMode,mode) : null;
        if (changing && finish is null) return;
        var passiveFinish=passive?BeginFinancialRootPassiveMove(mode):null;
        if(passive && passiveFinish is null)return;
        // The unextended KP image already has its original exact scalar
        // preview. A cost suffix may change that image (or another warm
        // sibling); keep it covered until the normal authoritative reader,
        // never publish cached numbers as a confirmed combined prefix.
        bool coverFinancial=passive && (mode!="estimate" || _financialRootPassive!.ColorNavigation is not null ||
            _financialRootPassive.Sealed && _financialRootPassive.Burst.FinancialReservations is {Count:>1});
        if(coverFinancial && (FinancialRootPanel(mode) is not {} financialPanel ||
            !ShowFinancialRootPassiveCover(financialPanel)))
        {
            passiveFinish?.Invoke(); // no observed move => old lease cannot authorize anything
            return;
        }
        _visibleEstimateMode = mode;
        RetainingAcceptedCellTab = accepted is not null || passive;
        try
        {
            if (accepted is not null) accepted.Navigated = true;
            EstimateTablePanel.Visibility = mode == "estimate" ? Visibility.Visible : Visibility.Collapsed;
            MaterialsPanel.Visibility = mode == "materials" ? Visibility.Visible : Visibility.Collapsed;
            SummaryPanel.Visibility = mode == "summary" ? Visibility.Visible : Visibility.Collapsed;
            TotalsPanel.Visibility = mode == "totals" ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            RetainingAcceptedCellTab = false; finish?.Invoke();
            passiveFinish?.Invoke();
        }
        // Python cost_view: вкладка «Материалы» заменяет и панель инструментов, и итоговые
        // плитки сметы своими (cost_view mat_page: bar + hint + tiles).
        var estimateChrome = _visibleEstimateMode == "estimate";
        EstimateToolsBar.Visibility = estimateChrome ? Visibility.Visible : Visibility.Collapsed;
        if (_visibleEstimateMode != "estimate")
        {
            LockedBar.Visibility = Visibility.Collapsed;
            TotalsFooterPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            LockedBar.Visibility = _estimate is { Locked: true } ? Visibility.Visible : Visibility.Collapsed;
            TotalsFooterPanel.Visibility = _isContract || coverFinancial || PassiveFinancialCovered(mode)
                ? Visibility.Collapsed : Visibility.Visible;
        }
        if(passive)
        {
            if(mode=="estimate")
            {
                if(TryPublishReturnedFinancialParent())
                {
                    HideFinancialRootPassiveCover();
                    TotalsFooterPanel.Visibility=_isContract?Visibility.Collapsed:Visibility.Visible;
                }
                else if(!coverFinancial && TryRetireUnpaintedFinancialRootReturn())
                {
                    // The original parent FIFO/projection survives intact.
                    TotalsFooterPanel.Visibility=_isContract?Visibility.Collapsed:Visibility.Visible;
                }
                else
                {
                    if(_financialRootPassive is {} cross)cross.ReturningParent=null;
                    if(!coverFinancial)
                    {
                        HideFinancialRootPassiveCover();
                        ResumeHiddenFinancialRootProjection();
                    }
                    else TotalsFooterPanel.Visibility=Visibility.Collapsed;
                }
            }
            else if(_financialRootPassive?.Sealed!=true)TryStartFinancialRootCrossPaint(observedCrossMove:true);
            return; // unproved destination stays covered until authoritative publication
        }
        if(PassiveFinancialCovered(mode))return;
        if (accepted is not null)
        {
            // Keep the accepted source and cached pages intact while their SQL baseline is owned.
            // The retained display has no writer originals. SetDocument performs the guarded readback.
            if (mode == "summary") EnsureSummaryView(SummaryPanel, this);
            if (mode == "materials") EnsureMaterialsView();
            if (mode == "totals") EnsureTotalsView();
            if(arrivingFromCost) accepted.EstimateArrival=CostToEstimateVisit(accepted.Mode);
            if(returningEstimateOrigin && EstimateTablePanel.IsVisible && ReferenceEquals(accepted,NavigableCellTab))
                accepted.EstimateOriginReturnVisit=_scopedEstimateVisit;
            ShowAcceptedMoney(accepted);
            return;
        }
        if (_visibleEstimateMode == "summary" && _estimate is not null) _ = LoadCostSummaryAsync();
        if (_visibleEstimateMode == "totals" && _estimate is not null) _ = LoadCostTotalsAsync();
        if (_visibleEstimateMode == "materials") _ = LoadMaterialsAsync();
        // Возврат к смете даёт шанс запустить ещё не начатый прогрев.
        if (_visibleEstimateMode == "estimate") ScheduleMaterialsPrewarm();
        // The "Итоги" page does not reset the user's independent
        // bottom-footer visibility preference (kp_editor.toggle_totals).
    }

    // A passive sibling must never pretend the previously cached cost amounts
    // are current. Keep the existing visual tree/owner intact behind one opaque
    // document-body cover; only the ordinary verified readback removes it.
    private Border? _financialRootPassiveCover;
    private Border? _financialRootPassiveCoveredPanel;
    private bool _financialRootPassivePanelEnabled;

    private Border? FinancialRootPanel(string mode)=>mode switch
    {
        "estimate"=>EstimateTablePanel,
        "materials"=>MaterialsPanel,
        "summary"=>SummaryPanel,
        "totals"=>TotalsPanel,
        _=>null
    };

    private bool PassiveFinancialCovered(string mode) =>
        DeferredLinkedNavigationCovered(mode)||_financialRootPassiveCover is not null && _financialRootPassive is not null &&
        ReferenceEquals(_financialRootPassiveCoveredPanel,FinancialRootPanel(mode));

    private bool ShowFinancialRootPassiveCover(Border panel)
    {
        if(_financialRootPassiveCover is not null)
        {
            if(ReferenceEquals(_financialRootPassiveCoveredPanel,panel))return true;
            HideFinancialRootPassiveCover();
        }
        if(Content is not Grid layout)return false;
        var message=new TextBlock
        {
            Text="Сверяем сохранённые изменения. Данные вкладки появятся после сверки.",
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=LayoutSpacing.Get("LayoutEmptyWorkspaceInset")
        };
        var cover=new Border
        {
            Name="FinancialRootPassiveCover",Background=Brushes.White,IsHitTestVisible=true,Child=message
        };
        Grid.SetRow(cover,Grid.GetRow(panel));
        Panel.SetZIndex(cover,100);
        _financialRootPassiveCoveredPanel=panel;
        _financialRootPassivePanelEnabled=panel.IsEnabled;
        panel.SetCurrentValue(IsEnabledProperty,false);
        if(ReferenceEquals(panel,EstimateTablePanel))TotalsFooterPanel.Visibility=Visibility.Collapsed;
        _financialRootPassiveCover=cover;
        layout.Children.Add(cover);
        return true;
    }

    private void HideFinancialRootPassiveCover()
    {
        long sequence=FinancialCrossEdgeTraceEnabled && _financialRootPassive is {Active:true} cross
            ? cross.Burst.FinancialCrossEdgeSequence : 0;
        var cover=_financialRootPassiveCover; _financialRootPassiveCover=null;
        if(cover?.Parent is Panel layout)
        {
            FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_cover_remove_begin");
            layout.Children.Remove(cover);
            FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_cover_remove_done");
        }
        if(_financialRootPassiveCoveredPanel is {} panel)
        {
            FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_panel_enable_begin");
            panel.SetCurrentValue(IsEnabledProperty,_financialRootPassivePanelEnabled);
            FinancialCrossEdgeMark(sequence,"live_ui_cross_edge_panel_enable_done");
        }
        _financialRootPassiveCoveredPanel=null;
    }

    private void ClearFinancialRootPassive()
    {
        var cross=_financialRootPassive;
        _financialRootPassive=null;
        HideFinancialRootPassiveCover();
        if(cross?.Paint is {} paint) NotifyPendingCellOutcome(paint.Complete,PendingCellOutcome.Confirmed);
        if(cross is not null)RetireReturnedFinancialParent(cross);
        if(cross?.Sealed==true)
        {
            if(_visibleEstimateMode=="estimate" && !_isContract)TotalsFooterPanel.Visibility=Visibility.Visible;
            UpdateEstimateSearchActivity(_visibleEstimateMode);
        }
    }

    // Called only AFTER TryPublishAddressedCostReadback returned true.
    // The parent is already authoritative, but its receipts and the cover
    // still settle on the ordinary completion edge. Retain the actual new
    // mounted target, not a cursor guess or a predicted borrowed paint.
    private void RetainFinancialRootPassiveTerminal(EstimateLoad? loaded,string mode)
    {
        if(_financialRootPassive is not {} passive ||
            loaded?.AddressedCostReadback is not {Source.CrossTab:true} published ||
            _visibleEstimateMode!=mode || mode!=passive.Target.Mode || !PassiveFinancialCovered(mode) ||
            passive.Session!=_scopedSession || published.Source.Session!=passive.Session ||
            !ReferenceEquals(published.Source.Tab,passive.Target.Basis) ||
            !ReferenceEquals(published.Source.Parent,passive.Burst.FinancialRootBasis) ||
            !ReferenceEquals(published.Source.Readback.Document,passive.Burst.Document) ||
            !ReferenceEquals(published.Parent.Cursor,_scopedCursor))return;
        if(mode=="materials" && published.Materials is {Financial:{} financial} material &&
            ReferenceEquals(material.Cursor,published.Parent.Cursor) && ReferenceEquals(material.Cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(material.Data,_materialsData) && ReferenceEquals(financial,_scopedMaterialsFinancial) &&
            MaterialsGrid is {ItemsSource:{} rows} grid)
            passive.TerminalCost=new(material.Cursor,financial,grid,rows,material.Data);
        else if(mode=="summary" && published.Summary is {Financial:{} summaryFinancial} summary &&
            ReferenceEquals(published.Parent.Cursor,_scopedSummaryCursor) &&
            ReferenceEquals(summary.Data,_costSummaryData) && ReferenceEquals(summaryFinancial,_scopedSummaryFinancial) &&
            SummaryGrid is {ItemsSource:{} sumRows} sumGrid)
            passive.TerminalCost=new(published.Parent.Cursor,summaryFinancial,sumGrid,sumRows,summary.Data);
    }

    private void CompleteFinancialRootPassiveParent()
    {
        if(_financialRootPassive is not {} passive || passive.Loading || _scopedCellBurst is not null ||
            _detached || _serverConflict || _scopedUnresolved is not null || _scopedConfirmedReadback is not null ||
            _scopedCellReadbacks.Count!=0 || _saveAwaitingReadback || _saveError is not null ||
            _estimateReadbackPublicationPending || _publishedEstimateRevision.Length==0 || _publishedEstimateRevision!=_serverRevision ||
            _scopedCursor is not {IsPartial:false} cursor || !cursor.IsCompletedContinuationOf(passive.Burst.Cursor) ||
            passive.Burst.Nonce!=_scopedReadNonce || passive.Session!=_scopedSession ||
            _estimate is not {} document || document.ContractId!=passive.Burst.Document.ContractId)return;
        var mode=_visibleEstimateMode;
        if(mode=="estimate" || !PassiveFinancialCovered(mode))
        {ClearFinancialRootPassive();return;}
        bool Same(SqlWriteFeedCursor? c)=>c is not null && c.Version==cursor.Version && c.IsCompletedContinuationOf(cursor);
        bool ParentCurrent()=>ReferenceEquals(passive,_financialRootPassive) &&
            !_detached && !_serverConflict && !_saveAwaitingReadback && _saveError is null &&
            _scopedUnresolved is null && _scopedCellBurst is null && passive.Session==_scopedSession &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(cursor,_scopedCursor) &&
            _visibleEstimateMode==mode && _publishedEstimateRevision==_serverRevision;
        bool TargetCurrent()=>mode switch
        {
            "materials"=>MaterialsPreparedCurrent && Same(_scopedMaterialsCursor) && ReferenceEquals(_scopedMaterialsCursor,_materialsFeedBasis) &&
                Same(_materialsFeedObserved),
            "summary"=>SummaryDisplayOwnerCurrent && Same(_scopedSummaryCursor) && ReferenceEquals(_scopedSummaryOwner,cursor) &&
                ReferenceEquals(_scopedSummaryCursor,_summaryFeedBasis) && Same(_summaryFeedObserved) &&
                _summaryPublishedAmounts is {} amounts && ReferenceEquals(amounts.Data,_costSummaryData) &&
                ReferenceEquals(amounts,_summaryAggregateBaseline?.AmountSnapshot),
            "totals"=>ReferenceEquals(_totalsFeedOwner,cursor) && Same(_totalsPublishedCursor) && Same(_totalsFeedObserved) &&
                _totalsPublishedRead is {} read && ReferenceEquals(read.Cursor,_totalsPublishedCursor) &&
                ReferenceEquals(read.Totals,_costTotalsData) && _totalsRevision==_serverRevision &&
                !_totalsBindingIncomplete && !_totalsProjection.IsPending && TotalsGrid?.ItemsSource is not null,
            _=>false
        };
        bool PublishedTerminalCurrent()=>mode==passive.Target.Mode && passive.TerminalCost is {} terminal && ReferenceEquals(terminal.Cursor,cursor) &&
            ReferenceEquals(terminal.Basis.Cursor,cursor) &&
            ReferenceEquals(terminal.Basis.Original.Graph,_scopedEstimateFinancial?.Original.Graph) &&
            (mode=="materials"
                ? ReferenceEquals(terminal.Cursor,_scopedMaterialsCursor) && ReferenceEquals(terminal.Basis,_scopedMaterialsFinancial) &&
                    ReferenceEquals(terminal.Data,_materialsData) && ReferenceEquals(terminal.Grid,MaterialsGrid)
                : ReferenceEquals(terminal.Cursor,_scopedSummaryCursor) && ReferenceEquals(terminal.Basis,_scopedSummaryFinancial) &&
                    ReferenceEquals(terminal.Data,_costSummaryData) && ReferenceEquals(terminal.Grid,SummaryGrid)) &&
            ReferenceEquals(terminal.Rows,terminal.Grid.ItemsSource);
        if(ParentCurrent() && TargetCurrent() && PublishedTerminalCurrent())
        {
            // The same Snapshot already published the complete cost owner.
            // There is nothing to load again; retire the borrowed display.
            StartupTrace.Mark("financial_root_cross_cost_terminal_reused");
            ClearFinancialRootPassive();
            return;
        }
        passive.Loading=true;
        _=Load();
        async Task Load()
        {
            try
            {
                // Missing/retired cost publication retains the original
                // authoritative one-load fallback behind the cover.
                if(mode=="materials")await LoadMaterialsAsync(force:true);
                else if(mode=="totals")await LoadCostTotalsAsync();
                else await LoadCostSummaryAsync(force:true);
                if(!ReferenceEquals(passive,_financialRootPassive))return;
                bool parent=ParentCurrent(),target=TargetCurrent();
                if(parent && target)ClearFinancialRootPassive();
                else PassiveFinancialReadbackFailed();
            }
            catch(Exception ex)
            {
                System.Diagnostics.Trace.WriteLine(ex);
                if(ReferenceEquals(passive,_financialRootPassive))PassiveFinancialReadbackFailed();
            }
            finally {passive.Loading=false;}
        }
    }

    private void PassiveFinancialReadbackFailed()
    {
        if(_financialRootPassiveCover?.Child is TextBlock notice)
            notice.Text="Не удалось завершить сверку. Нажмите F5.";
    }

    private void AddOptions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _estimate is not { Locked: false } snapshot) return;
        var row = EstimateGrid.SelectedItem as EditableEstimateRow;
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var revision = _serverRevision;
        var nonce = _scopedReadNonce;
        var visit = _scopedEstimateVisit;
        bool Current() => ReferenceEquals(snapshot, _estimate) && CanAppendImport(revision) &&
            !HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            ReferenceEquals(row, EstimateGrid.SelectedItem) &&
            EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
                .SequenceEqual(selected, ReferenceEqualityComparer.Instance) &&
            (row is null || (!row.IsVirtual && _rows.Contains(row))) &&
            Window.GetWindow(this) is MainWindow main && main.CanEditEstimateHeader(_contractId, _objectId);
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        void Group(string title)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
        }
        void Add(string title, RoutedEventHandler handler, bool available = true, string shortcut = "", string glyph = "RowPlus", Func<bool>? scopedGuard = null)
        {
            bool Ready() => available && nonce == _scopedReadNonce && (nonce is null || scopedGuard is null ? Current() :
                visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(row, EstimateGrid.SelectedItem) &&
                EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().SequenceEqual(selected, ReferenceEqualityComparer.Instance) && scopedGuard());
            var item = ContextMenuIcons.Create(title, glyph, Ready(), shortcut);
            item.Click += (s, args) =>
            {
                if (!item.IsEnabled || !Ready())
                {
                    SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
                    return;
                }
                handler(s, args);
            };
            menu.Items.Add(item);
        }

        Group("Строки");
        Add("Строку", AddRow_Click, shortcut: "Insert", scopedGuard: () => BlankInsertActionReady(row));
        Add("Комплектующее к строке (без цены)", AddComponent_Click,
            row is { IsSystem: false, IsVirtual: false }, "Shift+Insert", "Stage",
            scopedGuard: () => ReferenceEquals(row, EstimateGrid.CurrentItem) &&
                CanStartScopedPositionInsert(row, component: true));
        Group("Системы");
        Add("Систему (П1, В3, К1…)", AddSection_Click, shortcut: "Ctrl+Shift+Insert", glyph: "Layers", scopedGuard: CanStartScopedSystemCreate);
        Add("Подраздел в систему («отм. +0,000», «1 этаж»)", AddSubsection_Click,
            row?.IsVirtual != true || nonce is not null && row is { IsSystem:true, IsPendingInsert:true }, "Ctrl+Alt+Insert", "Indent", scopedGuard: CanStartScopedSubsectionCreate);
        Add("Копию системы («П2 как П1»)…", CopySection_Click,
            CopySourceSystem(row) is not null, glyph: "Copy", scopedGuard: () => CanStartScopedSystemCopy(row));
        Group("Готовые позиции");
        Add(_scopedReadNonce is null || HasScopedCatalogInsertCapability ? "Из справочника…" : "Справочник (просмотр)…",
            AddFromCatalog_Click,
            shortcut: "Ctrl+K", glyph: "Book", scopedGuard: CanOpenScopedCatalogFromEstimate);
        // Unlike the legacy import guard, clipboard admission uses the existing
        // native position/first-section paths. Pin the toolbar's actual cell.
        var pasteCell = EstimateGrid.CurrentCell;
        var pasteSource = row?.Source;
        var pasteCursor = _scopedCursor;
        var pasteSession = _scopedSession;
        var pasteDocument = _doc;
        var pasteConnection = _sqlConnectionString;
        ClipboardMenuAvailability clipboardPreview = nonce is null ? default : ReadClipboardMenuAvailability();
        bool ScopedPasteMenuOwnerCurrent() => nonce is not null && nonce == _scopedReadNonce &&
            visit == _scopedEstimateVisit && pasteSession == _scopedSession && pasteConnection == _sqlConnectionString &&
            !_detached && IsLoaded && IsEnabled && EstimateTablePanel.IsVisible && EstimateGrid.IsEnabled &&
            _visibleEstimateMode == "estimate" && ReferenceEquals(snapshot, _estimate) && !snapshot.Locked &&
            ReferenceEquals(pasteDocument, _doc) && pasteCursor is { IsPartial: false } && ReferenceEquals(pasteCursor, _scopedCursor) &&
            revision == _serverRevision && ReferenceEquals(row, EstimateGrid.SelectedItem) &&
            ReferenceEquals(pasteSource, row?.Source) && EstimateGrid.CurrentCell.Equals(pasteCell) &&
            (row is null ? !GridSelectionScope.HasSelection(EstimateGrid) :
                ReferenceEquals(row, EstimateGrid.CurrentItem) && ReferenceEquals(pasteCell.Column, EstimateGrid.CurrentColumn) &&
                GridSelectionScope.IsCurrentVisibleCell(EstimateGrid, pasteCell)) &&
            EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().SequenceEqual(selected, ReferenceEqualityComparer.Instance) &&
            Window.GetWindow(this) is MainWindow shell && shell.IsCurrentEstimatePage(_contractId, _objectId, this) &&
            clipboardPreview.MatchesSequence(ClipboardMenuMetadata.Sequence);
        bool ScopedPasteMenuReady() => ScopedPasteMenuOwnerCurrent() &&
            ScopedClipboardLocationReady(row, pasteCell, clipboardPreview) && ScopedPasteMenuOwnerCurrent();
        async void PasteFromMenu(object menuSender, RoutedEventArgs args)
        {
            if (nonce is null) PasteRows_Click(menuSender, args);
            else await PasteRowsAsync(clipboardPreview, ScopedPasteMenuOwnerCurrent);
        }
        Add("Строки из Excel (скопированные)", PasteFromMenu, shortcut: "Ctrl+V", glyph: "Download",
            scopedGuard: ScopedPasteMenuReady);
        Add("Загрузить строки из файла Excel…", ImportFile_Click, glyph: "Upload",
            scopedGuard: () => CanRequestScopedExcelAppend(snapshot));
        AddSpecificationUpdateCommand(menu);
        menu.IsOpen = true;
    }

    private void EstimateSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        // A search changes the projection, not the native owner. Keep its exact
        // read-only rows while the full original and the latest match are prepared.
        if (_initialEstimateOpening is { } opening && ColdEstimateOpeningCurrent(opening))
        {
            opening.ViewChanged = true;
            _searchPending = true;
            _estimateSearchRequest.Cancel();
            _estimateSearchDisclosure.UpdateQuery(EstimateSearch.Text);
            return;
        }
        ClearInitialEstimateViewport();
        _estimateSearchDisclosure.UpdateQuery(EstimateSearch.Text);
        if (_estimateSearchTimer is null || _estimate is null) return;
        _searchPending = true;
        _estimateSearchRequest.Cancel();
        _estimateSearchTimer.Schedule(EstimateSearch.Text);
    }

    internal void FocusPositionFromSearch(int positionId)
    {
        if (TryFocusOpeningSearchPosition(positionId)) return;
        ClearInitialEstimateViewport();
        _positionFromSearch = positionId;
        SelectPositionFromSearch();
    }

    // Global search may return to the same KP while its native owner is still
    // loading. Mounted originals are safe for navigation, never editing. The
    // complete detached projection can also prove an unmounted visible target.
    private bool TryFocusOpeningSearchPosition(int positionId)
    {
        if (_initialEstimateOpening is not { ViewChanged: false } opening ||
            opening.Cursor is not { IsPartial: false } || opening.Document.ContractId != _contractId ||
            _doc.IsStage || _doc.StageRest || opening.Source is not IReadOnlyList<EditableEstimateRow> mounted)
            return false;
        bool Current() => ColdEstimateOpeningCurrent(opening) && !opening.ViewChanged &&
            CanPrepareInitialEstimateProjection() && EstimateSearch.Text.Length == 0 && _positionFromSearch is null;
        if (!Current()) return false;
        bool Physical(EditableEstimateRow row) => row.Id == positionId && !row.IsSystem && !row.IsVirtual;
        var matches = mounted.Where(Physical).Take(2).ToArray();
        if (matches is [var row])
        {
            if (row.IsSub || row.IsAreaSummary || !EstimateGrid.Items.Contains(row) || !Current()) return false;
            opening.DeferredSearchPosition = null;
            FocusSearchRow(row, Current);
            return true;
        }
        if (matches.Length != 0 || opening.Visible is not { } visible) return false;
        // Not a hidden/folded or unknown position. Use the already prepared
        // document-order projection, not a second filter or an incomplete editor.
        if (visible.Where(Physical).Take(2).ToArray() is not [var future] || future.IsSub || future.IsAreaSummary ||
            EstimateGrid.Items.Contains(future) || !Current()) return false;
        opening.DeferredSearchPosition = future;
        return true;
    }

    private void SelectPositionFromSearch()
    {
        if (_estimate is null) return;
        if (_initialEstimateOpening is { DeferredSearchPosition: { } deferred } opening)
        {
            opening.DeferredSearchPosition = null;
            if (_positionFromSearch is null)
            {
                bool Current() => !_detached && !_serverConflict && _reloadGate.IsLatest(opening.Request) &&
                    opening.Visit == _scopedEstimateVisit && ReferenceEquals(opening.Document, _estimate) &&
                    ReferenceEquals(opening.Cursor, _scopedCursor) && MeetsScopedEstimateReadFloor(opening.Cursor) &&
                    ReferenceEquals(opening.Source, EstimateGrid.ItemsSource) && !opening.ViewChanged && CanPrepareInitialEstimateProjection() && EstimateSearch.Text.Length == 0 &&
                    ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(deferred.Id), deferred);
                if (Current() && EstimateGrid.Items.Contains(deferred))
                {
                    FocusSearchRow(deferred, Current);
                    return;
                }
                _positionFromSearch = deferred.Id; // authoritative semantic fallback
            }
        }
        if (_positionFromSearch is not int id) return;
        _positionFromSearch = null;
        var row = RowViewIndex.ByPositionId.GetValueOrDefault(id);
        if (row is null)
        {
            SetStatus("Позиция больше недоступна в этой смете", true);
            return;
        }

        (_isContract ? ContractEstimateTab : EstimateModeTab).IsChecked = true;
        EstimateSearch.Clear();
        // Explicit navigation must not wait for the typing debounce.
        ApplyFilter();
        if (!EstimateGrid.Items.Contains(row))
        {
            ResetTemporaryView();
            var system = RowViewIndex.FindSection(row.Source.SystemId);
            void ExpandSection(EditableEstimateRow? section)
            {
                if (section is null) return;
                _collapsedSectionIds.Remove(section.Source.SystemId);
                section.IsCollapsed = false;
            }
            ExpandSection(system);
            if (system?.ParentSystemId is int parentSystem)
                ExpandSection(RowViewIndex.FindSection(parentSystem));
            if (row.Source.ParentPositionId is int parent &&
                RowViewIndex.ByPositionId.GetValueOrDefault(parent) is { IsAreaSummary: true } summary)
            {
                _expandedAreaSummaries.Add(parent);
                summary.IsCollapsed = false;
            }
            InlineStagesFilter.SelectedIndex = 0;
            ApplyFilter();
        }

        if (!EstimateGrid.Items.Contains(row))
        {
            SetStatus("Не удалось показать найденную позицию в таблице", true);
            return;
        }
        FocusSearchRow(row);
    }

    private void FocusSearchRow(EditableEstimateRow row, Func<bool>? current = null)
    {
        bool Current() => current?.Invoke() != false;
        if (!Current()) return;
        EstimateGrid.SelectedItem = row;
        if (!Current() || !ReferenceEquals(EstimateGrid.SelectedItem, row)) return;
        EstimateGrid.CurrentCell = new DataGridCellInfo(row, NameColumn);
        Dispatcher.BeginInvoke(() =>
        {
            if (!Current() || !EstimateGrid.IsVisible || !ReferenceEquals(EstimateGrid.SelectedItem, row)) return;
            EstimateGrid.ScrollIntoView(row, NameColumn);
            if (Current() && ReferenceEquals(EstimateGrid.SelectedItem, row)) EstimateGrid.Focus();
        }, DispatcherPriority.Loaded);
    }

    private sealed class KpOpening(long request, long visit, EstimateDocument document, SqlWriteFeedCursor? cursor,
        Func<bool> ownerCurrent)
    {
        internal readonly long Request = request, Visit = visit;
        internal readonly EstimateDocument Document = document;
        internal readonly SqlWriteFeedCursor? Cursor = cursor;
        internal readonly Func<bool> OwnerCurrent = ownerCurrent;
        internal readonly Stack<Action> Undo = new();
        internal IReadOnlyList<EditableEstimateRow>? Visible;
        internal EditableEstimateRow? DeferredSearchPosition;
        internal object? Source;
        internal EstimateMoneyLabels? Money;
        internal bool Retain, Closing, ViewChanged, MoneyReplaced;

        internal bool MatchesProjection(EstimateRowViewIndex.InitialProjection plan)
        {
            if (!ViewChanged) return ReferenceEquals(Visible, plan.Visible);
            // An ItemsSource callback can change the query before the tail
            // callback even runs. In that case prove the mounted originals.
            return Source is IReadOnlyList<EditableEstimateRow> mounted &&
                mounted.Count <= plan.Visible.Count &&
                mounted.SequenceEqual(plan.Visible.Take(mounted.Count), ReferenceEqualityComparer.Instance);
        }
    }

    private KpOpening? _initialEstimateOpening;

    private bool ColdEstimateOpeningCurrent(KpOpening opening) =>
        ReferenceEquals(opening, _initialEstimateOpening) && !opening.Closing &&
        opening.Visit == _scopedEstimateVisit && _estimate is null && _rows.Count == 0 &&
        opening.Source is not null && ReferenceEquals(opening.Source, EstimateGrid.ItemsSource) &&
        EstimateGrid.IsReadOnly && opening.OwnerCurrent();

    internal async Task ShowInitialEstimateViewportAsync(long request, EstimateDocument document, SqlWriteFeedCursor? cursor,
        EditableEstimateRow[] rows, Func<bool> current, Func<bool> visitCurrent,
        Func<Task<IReadOnlyList<EditableEstimateRow>>> complete, Func<bool>? retainedCurrent = null, int? measuredPrefix = null, DocRow? moneyOwner = null)
    {
        if (rows.Length == 0 || !current() || EstimateGrid.ItemsSource is not null || _initialEstimateOpening is not null) return;
        var opening = _initialEstimateOpening = new KpOpening(request, _scopedEstimateVisit, document, cursor, retainedCurrent ?? current);
        bool Active() => ReferenceEquals(opening, _initialEstimateOpening) && !opening.Closing;
        bool Owns() => Active() && !opening.ViewChanged && current();
        bool KeepChanged() => opening.ViewChanged && ColdEstimateOpeningCurrent(opening);
        try
        {
            ConfigureOpeningColumns(document, rows, opening);
            // The real table allows navigation, not edits/sort/commands on an incomplete image.
            async Task<IReadOnlyList<EditableEstimateRow>> Complete()
            {
                // This is the checked read-only DTO, not edit/receipt admission.
                // Until native publication, clearly mark these amounts as loading.
                if (moneyOwner is { Kind: "kp" } && (moneyOwner.IsStage || document.MoneyFromStages) &&
                    MatchesDocumentIdentity(moneyOwner) && document.ContractId == moneyOwner.Id &&
                    document.Totals.Id == moneyOwner.Id && document.Totals.Kind == moneyOwner.Kind &&
                    cursor is { IsPartial:false } && Owns() && ColdEstimateOpeningCurrent(opening))
                {
                    opening.Money = FormatEstimateMoneyLabels(document,provisional:false);
                    SetEstimateMoneyDisplay(document, opening.Money, opening);
                }
                // With wrapping, the minimum row height is only an upper bound on the number of
                // rows. Trim the unpainted tail of the first batch using the real containers.
                if (double.IsNaN(EstimateGrid.RowHeight) && EstimateGrid.IsLoaded &&
                    opening.Source is System.Collections.ObjectModel.ObservableCollection<EditableEstimateRow> source)
                {
                    if (!OpeningGridRows.TryTrimToViewport(EstimateGrid, source, Owns) && Active() && !KeepChanged())
                        ClearInitialEstimateViewport(request);
                }
                if(StartupTrace.Enabled)ObserveInitialEstimateViewportRender(opening,Owns);
                return opening.Visible = await complete();
            }
            if (await BindOpeningRows(EstimateGrid, rows, Owns, opening.Undo, Complete,
                () => opening.Retain, EstimateGridRowUpdates.CreateSource, () => Active() && !opening.ViewChanged && visitCurrent(),
                measuredPrefix: measuredPrefix, mounted: source => opening.Source = source) || KeepChanged()) return;
        }
        catch
        {
            ClearInitialEstimateViewport(request);
            throw;
        }
        ClearInitialEstimateViewport(request);
    }

    internal void CompleteInitialEstimateViewport(long request, EstimateDocument document, SqlWriteFeedCursor? cursor)
    {
        if (_initialEstimateOpening is not { } opening || opening.Request != request) return;
        opening.Retain = ReferenceEquals(opening.Source, EstimateGrid.ItemsSource) && ReferenceEquals(opening.Document, document) &&
            opening.Visit == _scopedEstimateVisit && ReferenceEquals(opening.Cursor, cursor);
        ClearInitialEstimateViewport(request);
    }

    private void ClearInitialEstimateViewport(long? request = null)
    {
        if (_initialEstimateOpening is not { Closing: false } opening || request is not null && request != opening.Request) return;
        opening.Closing = true;
        // An obsolete opening may not select its detached row. Preserve only
        // the search ID for the existing authoritative same-document fallback.
        if (_positionFromSearch is null && opening.DeferredSearchPosition is { } deferred)
            _positionFromSearch = deferred.Id;
        opening.DeferredSearchPosition = null;
        try { while (opening.Undo.TryPop(out var release)) release(); }
        finally { _initialEstimateOpening = null; }
    }

    private bool CanPrepareInitialEstimateProjection() =>
        _isKp && !_detached && _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
        _temporaryGroupMode == EstimateViewProjection.DocumentOrder &&
        _temporarySort == EstimateViewProjection.DocumentOrder && !_flatTemporaryView &&
        !_noPriceTemporaryView;

    private IReadOnlySet<int> InitialCollapsedSections() =>
        _estimateSearchDisclosure.IsSearching ? _estimateSearchDisclosure.SearchCollapsed : _collapsedSectionIds;

    private bool ApplyFilter(bool expandAllGroups = false, bool deleteReadback = false, bool moveReadback = false,
        bool bulkReadback = false, EstimateRowViewIndex.InitialProjection? initialProjection = null,bool historyDelta=false)
    {
        // Synchronous projection callbacks must not start another rebind or
        // begin editing a row while the source and its selection are changing.
        if (_acceptedCellTab is { SharedPrice: not null, Burst.Accepted: [{ Field: "price" }] } shared && !SharedSaleLayout) shared.RetireSharedPrice();
        if (_estimateProjectionPublishing || HasActiveEstimateEdit()) return DeferEstimateProjection();
        _estimateProjectionPublishing = true;
        try
        {
            if (ApplyFilterCore(expandAllGroups, deleteReadback, moveReadback, bulkReadback, initialProjection, historyDelta)) return true;
            return DeferEstimateProjection();
        }
        finally { _estimateProjectionPublishing = false; }
    }

    private bool DeferEstimateProjection()
    {
        _searchPending = true;
        if (EstimateSearchIsActive()) _estimateSearchTimer?.Start();
        return false;
    }

    private bool ApplyFilterCore(bool expandAllGroups, bool deleteReadback, bool moveReadback, bool bulkReadback,
        EstimateRowViewIndex.InitialProjection? initialProjection,bool historyDelta)
    {
        _estimateSearchTimer?.Stop();
        _estimateSearchRequest.Cancel();
        _searchPending = false;
        var display = _deletePreview ?? _movePreview ?? _estimate;
        if (display is null) return true;
        if (ApplyGroupedFilter(expandAllGroups, deleteReadback: deleteReadback, moveReadback: moveReadback,bulkReadback:bulkReadback) is bool groupedPublished)
            return groupedPublished;

        var index = _deletePreviewIndex ?? _movePreviewIndex ?? RowViewIndex;
        _estimateSearchDisclosure.UpdateQuery(EstimateSearch.Text);
        List<EditableEstimateRow> visible;
        if (initialProjection is not null && ReferenceEquals(display, _estimate) &&
            !deleteReadback && !moveReadback && !bulkReadback && CanPrepareInitialEstimateProjection() &&
            initialProjection.Matches(index, display.Rows, InitialCollapsedSections(),
                _expandedAreaSummaries, _ordinaryComponentsCollapsed, EstimateSearch.Text))
        {
            // Complete worker projection of these exact originals; the
            // common source pass below still owns selection and publication.
            visible = initialProjection.Visible;
            // SetDocument also initializes physical section flags. The
            // confirmed search uses its own disclosure without changing them.
            if (initialProjection.SearchIndex is { } searchIndex && ReferenceEquals(searchIndex.Rows, display.Rows))
                _estimateSearchIndex = searchIndex;
            foreach (var section in visible.Where(row => row.IsSystem))
                section.IsCollapsed = InitialCollapsedSections().Contains(section.Source.SystemId);
        }
        else
        {
            // A changed view uses the current search/sort/folds and the
            // same projection builder, never a partial or stale worker list.
            var projected = EstimateViewProjection.Apply(
                display.Rows, EstimateSearch.Text, _noPriceTemporaryView,
                _temporarySort, _flatTemporaryView, _frozenTemporaryOrder, SearchIndexFor(display.Rows));
            // Preserve visible order after saving a price (Python _view_key).
            if (_temporarySort != EstimateViewProjection.DocumentOrder)
                foreach (var row in projected.Where(row => !row.IsSystem && !row.IsSub))
                    if (!_frozenTemporaryOrder.ContainsKey(row.Id))
                        _frozenTemporaryOrder[row.Id] = _frozenTemporaryOrder.Count;
            // A stage filter still reveals hidden sections, not their component folds.
            var revealStageSections = _inlineStagesOn && _inlineStagesFilter != StageAllocationPresentation.All;
            visible = index.BuildVisibleDocumentRows(projected, display.Rows,
                id => _estimateSearchDisclosure.IsCollapsed(id, _collapsedSectionIds.Contains(id)),
                _expandedAreaSummaries, _ordinaryComponentsCollapsed,
                honorFolds: !_flatTemporaryView && !revealStageSections, flat: _flatTemporaryView,
                showPositionNumbers: EstimateViewProjection.SortField(_temporarySort) == EstimateViewProjection.ByNumber);
        }

        visible = ApplyInlineStagesFilter(visible);
        IncludePendingInsert(visible);
        IncludeBulkInsertPreview(visible);
        if (_draftDeleteHiddenIds.Count > 0)
            visible.RemoveAll(row => row.IsPendingInsert && _draftDeleteHiddenIds.Contains(row.Id));
        // No collection reset if the filtered projection is identical. WPF
        // then keeps the current cell, selection and scroll position intact.
        if (EstimateGrid.ItemsSource is not IEnumerable<EditableEstimateRow> existing ||
            !existing.SequenceEqual(visible, ReferenceEqualityComparer.Instance))
        {
            using var timing = StartupTrace.Measure("estimate_ui_items_source");
            // A stable source reference can now contain a new bulk projection.
            // Invalidate measured widths explicitly rather than relying on identity.
            var moving = moveReadback || _moveReadbackPending;
            var bulk = bulkReadback || _bulkInsertPreview is not null;
            if (deleteReadback || _deletePreview is not null || moving || bulk) _estimateMeasuredMinimums = null;
            bool attempted = false;
            var patched = !moving && !bulk &&
                (EstimateGridRowUpdates.TryReplace(EstimateGrid, visible, out attempted, allowSortKeyChange: deleteReadback,
                    confirmedInsert: ConfirmedSectionStep()) ||
                    !attempted && historyDelta && EstimateGridRowUpdates.TryRestoreOne(EstimateGrid,visible,out attempted) ||
                    !attempted && (historyDelta || _deletePreview is not null) && EstimateGridRowUpdates.TryRemove(EstimateGrid, visible, out attempted));
            // An interrupted delta is not a request for a full reset of a newer
            // source/editor. Defer the authoritative projection at its owner.
            if (!patched && (attempted ||
                !EstimateGridRowUpdates.PublishFull(EstimateGrid, visible, preserveViewport: true,
                    selectNeighbor: _deletePreview is not null, reuseSource: true, preserveAllSelection: moving || bulk,
                    preserveReferenceAnchor: _initialEstimateOpening is { ViewChanged: true } opening &&
                        ReferenceEquals(opening.Source, EstimateGrid.ItemsSource))))
                return false;
        }

        RefreshTemporaryViewControls();
        return true;
    }

    // Presentation only. The receipt belongs to this editor; never infer a saved price from input.
    private void ShowPendingKpPriceReadback()
    {
        if (_isKp && !_doc.IsStage && _saveError is null && _scopedUnresolved is null &&
            _scopedCellReadbacks.Count == 1 && _scopedCellReadbacks.Values.First().Adapter is
                SqlPurchasePriceKeyCommand { Field: SqlPositionNumericField.SalePrice })
            PriceReadbackNotice.Text = "Цена записана · ожидает сверки";
    }

    private void WarnKpPriceReadback()
    {
        if (PriceReadbackNotice.Text.Length != 0) PriceReadbackNotice.Text = "Цена не сверена · нажмите F5";
    }

    private void SetStatus(string message, bool error)
    {
        if(error)CancelEarlyLinkedTabRequest();
        if (_serverConflict || _scopedUnresolved is not null || _saveError is not null) RetireAcceptedCellTab();
        if(error && _financialRootPassiveCover is not null)PassiveFinancialReadbackFailed();
        SyncTotalsEditAvailability();
        // Python: status.emit → нижняя строка главного окна (QStatusBar).
        if (!_detached && Window.GetWindow(this) is MainWindow main)
        {
            if(error)main.CancelDeferredDocumentSelectionFromEditor(this);
            main.SetEstimateStatus(message, error);
        }
    }

    private async void RefreshAfterSave(object? sender, EventArgs e)
    {
        _reloadTimer.Stop();
        if (_detached && !HasUnsettledCacheWrites) { _reloadAfterAttach = true; return; }
        // The in-flight quantity reader already owns this automatic check.
        // On completion it either publishes, or schedules the full current FIFO.
        if (FinishingQuantityRead is {} reading && _reloadGate.IsLatest(reading.Request))
        { TraceRequiredReadback("timer_joins_quantity",coalesce:true); return; }
        if (_refreshing || _reloadCancellation is not null || Volatile.Read(ref _pendingWrites) > 0 ||
            _scopedWritePending || DraftDeleteConfirmationOpen || _stageCellConfirmation is not null || _moveOwnedReadback)
        {
            // The request is retained, but do not spin the dispatcher or start a second SQL read.
            TraceRequiredReadback("timer_busy",coalesce:true);
            _reloadTimer.Defer();
            return;
        }
        if (!TryFinishScopedCostEditorForReadback() ||
            (ScopedEstimateEditorReadbackPending
                ? !TryFinishScopedEstimateEditorForReadback()
                : HasActiveEstimateEdit() || Keyboard.FocusedElement is TextBox editor && IsInside(editor, EstimateGrid)))
        {
            TraceRequiredReadback("timer_editor",coalesce:true);
            _reloadTimer.Defer();
            return;
        }
        TraceRequiredReadback("timer_dispatch");
        await ReloadDocumentAsync();
    }

    /// <summary>
    /// One read at a time. A newer request supersedes an older one; a local
    /// write that completed while SQL was loading invalidates the stale
    /// snapshot. Never overwrite an optimistic edit with an earlier read.
    /// </summary>
    private async Task ReloadDocumentAsync(bool allowUnchanged = false, bool ownedMoveReadback = false,
        EstimateLoad? prefetchedScoped = null, CancellationToken prefetchedCancellation = default,
        Func<CancellationToken,Task>? holdOwnedInputRead = null)
    {
        if (prefetchedScoped is null) _scopedEstimatePollCancellation?.Cancel();
        else if (!prefetchedCancellation.CanBeCanceled || prefetchedCancellation.IsCancellationRequested ||
            !CanPollScopedEstimate()) return;
        // The move runner owns this read and its one write reservation.
        // An ordinary refresh must not cancel it or publish around the queue.
        if (DraftDeleteConfirmationOpen || _stageCellConfirmation is not null)
        {
            _reloadTimer.Start();
            return;
        }
        if (_moveOwnedReadback && !ownedMoveReadback)
        {
            _reloadTimer.Start(); // preserve a separately requested refresh
            return;
        }
        if (ownedMoveReadback && !_moveOwnedReadback) return;
        if (ownedMoveReadback || _ownedDraftNavigation is not null) allowUnchanged = false;
        if (_detached && !HasUnsettledCacheWrites) { _reloadAfterAttach = true; return; }
        // A direct reload also satisfies an earlier queued refresh. Consume
        // that request now, but do not turn mandatory readback into a cache hit.
        if (_reloadTimer.IsEnabled)
        {
            allowUnchanged = false;
            _reloadTimer.Stop();
        }
        // Only a redundant clean tab probe may join an active read. Explicit
        // refresh and pending/failed write reconciliation always take priority.
        if (EstimateReloadGate.CanCoalesceOrdinaryRead(allowUnchanged,
            _reloadCancellation is { IsCancellationRequested: false }, HasUnsettledCacheWrites,
            HasActiveEstimateEdit(), _reloadAfterAttach))
        {
            StartupTrace.Mark("estimate_reload_coalesced");
            return;
        }
        using var operation = StartupTrace.BeginOperation();
        var request = _reloadGate.NextRequest();
        var traceMandatoryRead=RequiredReadbackTraceEnabled;
        TraceRequiredReadback("reload_start",forced:traceMandatoryRead);
        ClearInitialEstimateViewport();
        var visit = _scopedEstimateVisit;
        // The constructor may start loading before the first visibility
        // event. Allow that one initial transition, never a later tab visit.
        var startingBeforeFirstAttach = visit == 0 && !IsLoaded && !_detached;
        var previous = _reloadCancellation ?? FinishingQuantityRead?.Read;
        // A prefetched idle read remains cancellable after handoff; explicit/mandatory reloads stay independent.
        using var cancellation = prefetchedScoped is null
            ? new CancellationTokenSource()
            : CancellationTokenSource.CreateLinkedTokenSource(prefetchedCancellation);
        _reloadCancellation = cancellation;
        previous?.Cancel(); // replacement already registered
        var token = cancellation.Token;
        var acquired = false;
        InputReadback? ownInputRead = null;
        ConfirmedReadbackFailureOwner? confirmedReadbackFailure = null;
        bool readbackPublicationBegun = false;
        Workspace.ScopedObjectNavigation? restoredNavigation = null;
        var navigationOwner = Window.GetWindow(this) as MainWindow;
        var navigationGeneration = navigationOwner?.ScopedTrashNavigationGeneration;
        try
        {
            await _reloadLock.WaitAsync(token);
            acquired = true;
            token.ThrowIfCancellationRequested();
            if (!_reloadGate.IsLatest(request)) return;
            if (prefetchedScoped is not null && !ScopedEstimateFeedContextCurrent()) return;
            if (prefetchedScoped is not null && visit != _scopedEstimateVisit) return;
            if (Volatile.Read(ref _pendingWrites) != (ownedMoveReadback ? 1 : 0) ||
                (ownedMoveReadback && _queuedMoveSteps.Count != 0) ||
                !TryFinishScopedCostEditorForReadback() ||
                (HasActiveEstimateEdit() &&
                    (!ScopedEstimateEditorReadbackPending || !TryFinishScopedEstimateEditorForReadback())))
            {
                TraceRequiredReadback("reload_preflight_defer",forced:traceMandatoryRead);
                _reloadTimer.Defer(); // The current editor or writer still owns the data.
                return;
            }

            _refreshing = true;
            var localRevisionAtStart = _serverRevision;
            // Undo is lazy: only a document edited locally needs its snapshot.
            var needUndoCheckpoint = Volatile.Read(ref _undoCheckpointNeeded) != 0;
            var captureUndo = needUndoCheckpoint && MainWindow.Undo is not null;
            var initialEstimateLoad = _estimate is null;
            var prepareInitialRows = initialEstimateLoad && _rows.Count == 0;
            var prepareInitialArea = _uiSettings.AreaUnitVisible || _uiSettings.AreaTotalVisible;
            var reusableRevision = allowUnchanged && CanReusePublishedEstimate(_publishedEstimateRevision)
                ? _publishedEstimateRevision : "";
            var scopedProbeCursor = reusableRevision.Length != 0 ? _scopedFeedCursor ?? _scopedCursor : null;
            var scopedProbeKinds = _scopedFeedKinds;
            try
            {
                var scopedNonce = _scopedReadNonce;
                var mayContinueInput = prefetchedScoped is null && !ownedMoveReadback && _scopedUnresolved is null;
                if (scopedNonce is not null && !await ReconcileScopedFinancialAsync(scopedNonce, visit))
                { TraceRequiredReadback("reconcile_refused",forced:traceMandatoryRead); return; }
                token.ThrowIfCancellationRequested();
                var scopedDisplayed = _scopedCursor;
                var scopedObserved = _scopedFeedCursor;
                var firstMaterialSupplier=prefetchedScoped is null && !ownedMoveReadback && scopedNonce is not null
                    ? CaptureSoleKnownFirstSupplierReadback():null;
                var isolatedMaterialScalar=prefetchedScoped is null && !ownedMoveReadback && scopedNonce is not null
                    ? CaptureSoleMaterialsPhysicalReadback():null;
                var cellReadback = scopedNonce is null || firstMaterialSupplier is not null ? null : CaptureCellReadback();
                var attachFloor = _scopedAttachFloor;
                if(_scopedCellBurst?.ReadbackFailure is {} retainedFailure)
                {
                    if(prefetchedScoped is not null || ownedMoveReadback || scopedNonce is null ||
                        cellReadback is not null ||
                        !TryCaptureRetainedConfirmedReadback(retainedFailure,request,cancellation,out cellReadback))
                    {
                        // Do not publish a generic full read around a known FIFO
                        // whose receipt-chain owner no longer matches.
                        TraceRequiredReadback("confirmed_read_failure_retry_owner_refused",forced:traceMandatoryRead);
                        WarnKpPriceReadback();
                        return;
                    }
                }
                else if(prefetchedScoped is null && !ownedMoveReadback && scopedNonce is not null && firstMaterialSupplier is null && isolatedMaterialScalar is null &&
                    scopedDisplayed is not null && _estimate is {} failureDocument && _scopedCells is {} failureCells &&
                    _scopedCellBurst is {} failureBurst && _scopedQueue is {} failureQueue &&
                    failureBurst.Accepted.Count is >=1 and <=SqlWriteQueueMode.MaxPendingCommands &&
                    failureBurst.Accepted.All(a=>a.ConfirmedReceipt is not null) &&
                    (cellReadback is not null || FullIdentityReadbackReady(failureBurst)))
                    confirmedReadbackFailure=new(cellReadback,failureDocument,failureCells,
                        failureBurst.Accepted.Select(a=>(a.Command.Adapter,a.ConfirmedReceipt!)).ToArray(),failureBurst,failureQueue,scopedDisplayed,scopedObserved,
                        attachFloor,scopedNonce,_sqlConnectionString,_contractId,_scopedSession,visit,_visibleEstimateMode,localRevisionAtStart);
                TraceRequiredReadback(cellReadback is null?"capture_no_cells":"capture_cells",forced:traceMandatoryRead);
                var opening = prepareInitialRows && scopedNonce is not null && prefetchedScoped is null
                    ? new TaskCompletionSource<(EstimateDocument, DocRow, SqlWriteFeedCursor)>(
                        TaskCreationOptions.RunContinuationsAsynchronously) : null;
                if (scopedNonce is not null && mayContinueInput)
                {
                    ArmScopedInputReadback(request,cancellation);
                    ownInputRead = _inputReadback;
                }
                if (holdOwnedInputRead is not null && ownInputRead is null)
                    throw new InvalidOperationException("Only a confirmed owned input read may be held.");
                // Capture dispatcher-owned originals and receipt maps before any
                // new editor may supersede this read. The owned SQL transport
                // already opens/runs its Snapshot on its own worker.
                var readTask = prefetchedScoped is not null ? Task.FromResult(prefetchedScoped) :
                    scopedNonce is not null ? ReadOwnedEstimateSnapshotAsync(scopedNonce, token, scopedProbeCursor,
                        scopedProbeKinds, reusableRevision, requiredDisplayed: scopedDisplayed,
                        requiredObserved: scopedObserved, attachFloor: attachFloor,
                        sparse: cellReadback, isolatedFirstSupplier:firstMaterialSupplier, isolatedMaterialsScalar:isolatedMaterialScalar,
                        openingReady: opening is null ? null :
                            (doc, owner, cursor) => opening.TrySetResult((doc, owner, cursor)), beforeSnapshot: holdOwnedInputRead) : Task.Run(async () =>
                {
                    StartupTrace.Mark("estimate_sql_slot_wait_begin");
                    using (StartupTrace.MeasureElapsed("estimate_sql_slot_wait"))
                        await ReloadSqlSlots.WaitAsync(token).ConfigureAwait(false);
                    StartupTrace.Mark("estimate_sql_slot_wait_end");
                    try
                    {
                        StartupTrace.Mark("estimate_sql_open_begin");
                        Microsoft.Data.SqlClient.SqlConnection opened;
                        using (StartupTrace.MeasureElapsed("estimate_sql_open"))
                            opened = await SqlServerDatabase.OpenAsync(_sqlConnectionString, token).ConfigureAwait(false);
                        using var read = opened;
                        StartupTrace.Mark("estimate_sql_open_end");
                        // Every legacy revision batch rechecks protocol admission on this
                        // actual connection, including cache hits and Snapshot retries.
                        // First use the existing cheap global revision fence.
                        // If another writer overtakes it, prefer one coherent
                        // SQL SNAPSHOT (only when already enabled). Otherwise
                        // use bounded, cancellable backoff; never retry writes.
                        for (var attempt = 0; attempt < 3; attempt++)
                        {
                            if (attempt != 0)
                                await Task.Delay(attempt == 1 ? 100 : 250, token).ConfigureAwait(false);
                            using var snapshotTx = attempt == 1
                                ? await SqlServerDatabase.TryBeginSnapshotReadAsync(read, token).ConfigureAwait(false)
                                : null;
                            if (snapshotTx is not null) StartupTrace.Mark("estimate_snapshot_readback");
                            StartupTrace.Mark("estimate_revision_before_begin");
                            string before;
                            using (StartupTrace.MeasureElapsed("estimate_revision_before"))
                                before = await SqlServerDatabase.RevisionAsync(read, token, snapshotTx).ConfigureAwait(false);
                            StartupTrace.Mark("estimate_revision_before_end");
                            if (string.IsNullOrWhiteSpace(before))
                                throw new InvalidOperationException("SQL Server не подтвердил ревизию сметы.");
                            if (attempt == 0 && EstimateReloadGate.CanReusePublishedRevision(
                                reusableRevision, localRevisionAtStart, before, needUndoCheckpoint))
                                return new EstimateLoad(null, before, null, null, null, null, null);
                            // PERF-014 sparse readback: only confirmed single-cell
                            // edits take the narrow path; the drain happens once per
                            // read so a retry never builds on a partially stale base.
                            var sparseIds = TakeSparseEligibleEdits();
                            StartupTrace.Mark("estimate_read_begin");
                            var sparseBase = snapshotTx is null && before == localRevisionAtStart && sparseIds is { Count: > 0 }
                                ? _estimate : null;
                            var document = sparseBase is not null
                                ? await EstimateReader.ReadSparseSqlAsync(read, _contractId, sparseBase,
                                    sparseIds!, token).ConfigureAwait(false)
                                : null;
                            if (document is not null && AnySparseEditsSinceDrain())
                            {
                                // Edits completed during the read are not covered
                                // by this narrow snapshot; full reload reconciles all.
                                StartupTrace.Mark("estimate_sparse_superseded");
                                document = null;
                            }
                            if (document is null)
                            {
                                StartupTrace.Mark("estimate_sparse_fallback");
                                document = await EstimateReader.LoadSqlAsync(read, _contractId, token, snapshotTx).ConfigureAwait(false);
                            }
                            StartupTrace.Mark("estimate_read_end");
                            token.ThrowIfCancellationRequested();
                            DocRow metadata;
                            using (StartupTrace.Measure("estimate_metadata_read"))
                                metadata = Workspace.ReadDocumentMetadata(read, _contractId, token, snapshotTx)
                                    ?? throw new InvalidOperationException("Документ удалён. Обновите список.");
                            var stageParent = metadata.StageOf is int parentId
                                ? Workspace.ReadDocumentMetadata(read, parentId, token, snapshotTx)
                                : null;
                            SpecRevisionHead? specHead;
                            using (StartupTrace.Measure("estimate_spec_head_read"))
                                specHead = SqlServerSpecUpdate.LatestRevision(read, snapshotTx, _contractId, token);
                            token.ThrowIfCancellationRequested();
                            UndoSnapshot? checkpoint = null;
                            var cellBaseline = SqlServerDatabase.ReadCellWriteBaseline(read, snapshotTx, _contractId, token);
                            if (captureUndo)
                            {
                                StartupTrace.Mark("estimate_undo_read_begin");
                                checkpoint = cellBaseline?.ReadbackSnapshot;
                                token.ThrowIfCancellationRequested();
                                // The SQL baseline already contains the full checkpoint.
                                // History compares rows directly; no eager duplicate JSON image.
                                StartupTrace.Mark("estimate_undo_read_end");
                            }
                            StartupTrace.Mark("estimate_revision_after_begin");
                            string after;
                            using (StartupTrace.MeasureElapsed("estimate_revision_after"))
                                after = await SqlServerDatabase.RevisionAsync(read, token, snapshotTx).ConfigureAwait(false);
                            StartupTrace.Mark("estimate_revision_after_end");
                            token.ThrowIfCancellationRequested();
                            if (before == after)
                            {
                                // All reads, including the revision and the
                                // CAS/Undo baseline, came from this transaction.
                                // It is read-only and ends before UI publication.
                                if (snapshotTx is not null)
                                    await snapshotTx.CommitAsync(token).ConfigureAwait(false);
                                return new EstimateLoad(document, after, checkpoint, specHead,
                                    metadata, stageParent, cellBaseline);
                            }
                        }
                        throw new InvalidOperationException(
                            "Смета изменилась во время чтения. Повтори обновление.");
                    }
                    finally { ReloadSqlSlots.Release(); }
                }, token);

                // Trace the actual successful read task, independently of
                // the visual prefix/tail and Dispatcher publication. A stale
                // or canceled owner contributes no completed-read evidence.
                if(prepareInitialRows && StartupTrace.Enabled)
                    _=readTask.ContinueWith(completed=>
                    {
                        if(completed.IsCompletedSuccessfully && !token.IsCancellationRequested && _reloadGate.IsLatest(request))
                            StartupTrace.Mark("estimate_opening_native_read_complete");
                    },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);

                EstimateDocument? preparedDocument = null;
                List<EditableEstimateRow>? initialRows = null;
                EstimateRowViewIndex.InitialProjection? initialProjection = null;
                async Task PrepareOpeningAsync()
                {
                    if (!prepareInitialRows) return;
                    if (opening is not null) await Task.WhenAny(readTask, opening.Task);
                    // Do not miss the first visual attachment if SQL supplied rows before layout.
                    EstimateDocument? initial;
                    DocRow? metadata;
                    SqlWriteFeedCursor? cursor;
                    if (opening?.Task.IsCompletedSuccessfully == true && !readTask.IsCompleted && IsLoaded)
                        (initial, metadata, cursor) = await opening.Task;
                    else
                    {
                        var complete = await readTask;
                        (initial, metadata, cursor) = (complete.Estimate, complete.Metadata, complete.ScopedCursor);
                    }
                    if (initial is null) return;
                    var query = EstimateSearch.Text;
                    _estimateSearchDisclosure.UpdateQuery(query);
                    var prepareProjection = CanPrepareInitialEstimateProjection();
                    var collapsed = prepareProjection ? new HashSet<int>(InitialCollapsedSections()) : null;
                    var expanded = prepareProjection ? new HashSet<int>(_expandedAreaSummaries) : null;
                    var componentsCollapsed = _ordinaryComponentsCollapsed;
                    var viewportVisit = _scopedEstimateVisit;
                    var viewportDocument = _doc;
                    bool VisitOwnerCurrent(bool allowSearch) =>
                        !readTask.IsFaulted && !readTask.IsCanceled &&
                        (!readTask.IsCompletedSuccessfully || !readTask.Result.FeedHistoryLost &&
                            ReferenceEquals(readTask.Result.Estimate, initial) && ReferenceEquals(readTask.Result.ScopedCursor, cursor)) &&
                        _reloadGate.IsLatest(request) && !token.IsCancellationRequested &&
                        (visit == viewportVisit || startingBeforeFirstAttach && viewportVisit == 1) &&
                        viewportVisit == _scopedEstimateVisit && IsLoaded && EstimateTablePanel.IsVisible &&
                        _estimate is null && _rows.Count == 0 && _positionFromSearch is null &&
                        // A remembered inline-stage mode enters only in SetDocument,
                        // after these real base rows; do not fabricate stage columns.
                        CanPrepareInitialEstimateProjection() && ReferenceEquals(viewportDocument, _doc) &&
                        (allowSearch || string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal)) &&
                        ReferenceEquals(attachFloor, _scopedAttachFloor) &&
                        ReferenceEquals(scopedDisplayed, _scopedCursor) && ReferenceEquals(scopedObserved, _scopedFeedCursor) &&
                        scopedNonce == _scopedReadNonce && (scopedNonce is not null ||
                            readTask.IsCompletedSuccessfully && cursor is null && localRevisionAtStart == _serverRevision);
                    bool VisitCurrent() => VisitOwnerCurrent(false);
                    bool ViewportOwnerCurrent(bool allowSearch = false) => VisitOwnerCurrent(allowSearch) && !HasUnsettledCacheWrites &&
                        !HasActiveEstimateEdit() && !HasActiveCostGridEdit() &&
                        metadata is { Kind: "kp" } previewMetadata &&
                        MatchesDocumentIdentity(previewMetadata) && initial.ContractId == _contractId &&
                        Window.GetWindow(this) is MainWindow shell && shell.IsCurrentEstimatePage(_contractId, _objectId, this) &&
                        (scopedNonce is null || cursor is { IsPartial: false } previewCursor &&
                            (attachFloor is null || previewCursor.IsCompletedContinuationOf(attachFloor)) &&
                            (scopedDisplayed is null || previewCursor.IsCompletedContinuationOf(scopedDisplayed)) &&
                            (scopedObserved is null || previewCursor.IsCompletedContinuationOf(scopedObserved))) &&
                        prepareInitialArea == (_uiSettings.AreaUnitVisible || _uiSettings.AreaTotalVisible) &&
                        (allowSearch && !string.Equals(query, EstimateSearch.Text, StringComparison.Ordinal) ||
                            collapsed?.SetEquals(InitialCollapsedSections()) == true) &&
                        expanded?.SetEquals(_expandedAreaSummaries) == true && componentsCollapsed == _ordinaryComponentsCollapsed;
                    int RowBudget() => EstimateRowViewIndex.OpeningViewportRowBudget(
                        GridViewportOffsets.FindViewport(EstimateScrollViewer())?.ActualHeight ?? 0, chrome: 0,
                        rowHeight: OpeningGridRows.RowHeightBound(EstimateGrid));
                    var rowBudget = RowBudget();
                    if (rowBudget == 0 && ViewportOwnerCurrent())
                    {
                        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded, token);
                        rowBudget = RowBudget();
                    }
                    var viewportReady = rowBudget > 0 && initial.Rows.Count > 0 &&
                        ViewportOwnerCurrent()
                        ? new TaskCompletionSource<EditableEstimateRow[]>(
                            TaskCreationOptions.RunContinuationsAsynchronously)
                        : null;
                    var preparation = Task.Run(() =>
                    {
                        var ordinarySale=OrdinarySalePublication<EstimateRow>.OpeningAccessor(initial);
                        EstimateRowViewIndex.OpeningPrefix? offered = null;
                        var searchIndex = prepareProjection && GridSearchDisclosure.IsSearching(query)
                            ? new EstimateSearchIndex(initial.Rows) : null;
                        var searchRows = searchIndex?.Match(query, token);
                        if (viewportReady is not null)
                        {
                            using var viewportTiming = StartupTrace.Measure("estimate_initial_viewport_prepare");
                            var prefix = searchRows is null ? EstimateRowViewIndex.PrepareInitialViewport(initial.Rows,
                                collapsed!, expanded!, componentsCollapsed, rowBudget, token)
                                : EstimateRowViewIndex.PrepareSearchOpeningViewport(initial.Rows, searchRows,
                                    collapsed!, expanded!, componentsCollapsed, rowBudget, token);
                            if (prefix.Count > 0)
                            {
                                offered = new(initial.Rows, prefix, prepareInitialArea,ordinarySale);
                                viewportReady.TrySetResult(offered.Rows);
                            }
                        }
                        List<EditableEstimateRow> rows;
                        using (StartupTrace.Measure("estimate_initial_rows_prepare"))
                            rows = EstimateRowViewIndex.PrepareUnpublished(initial.Rows, prepareInitialArea, token, offered,ordinarySale);
                        if (collapsed is null || expanded is null)
                            return (rows, (EstimateRowViewIndex.InitialProjection?)null);
                        using var timing = StartupTrace.Measure("estimate_initial_projection_prepare");
                        var plan = EstimateRowViewIndex.PrepareInitialProjection(
                            rows, initial.Rows, collapsed, expanded, componentsCollapsed, token, offered, searchRows, query, searchIndex);
                        if (offered is null) viewportReady?.TrySetResult(plan.Visible.Take(rowBudget).ToArray());
                        return (rows, plan);
                    }, token);
                    if (viewportReady is not null)
                    {
                        // A cancelled or failed worker may finish without a
                        // prefix. Never wait for that missing notification.
                        await Task.WhenAny(viewportReady.Task, preparation);
                        if (viewportReady.Task.IsCompletedSuccessfully && ViewportOwnerCurrent())
                        {
                            var viewport = await viewportReady.Task;
                            async Task<IReadOnlyList<EditableEstimateRow>> CompleteRows()
                            {
                                if (await Task.WhenAny(preparation, readTask) == readTask && !ViewportOwnerCurrent(allowSearch: true))
                                    ClearInitialEstimateViewport(request);
                                return (await preparation).Item2!.Visible;
                            }
                            var measured = RowBudget();
                            if (measured > rowBudget)
                            {
                                var complete = (await preparation).Item2!.Visible;
                                measured = RowBudget();
                                viewport = complete.Take(measured).ToArray();
                            }
                            if (measured > 0 && ViewportOwnerCurrent() && EstimateScrollViewer()?.VerticalOffset == 0)
                                await ShowInitialEstimateViewportAsync(request, initial, cursor, viewport, () => ViewportOwnerCurrent(),
                                    VisitCurrent, CompleteRows, () => ViewportOwnerCurrent(allowSearch: true), measuredPrefix: measured, moneyOwner:metadata);
                        }
                    }
                    (initialRows, initialProjection) = await preparation;
                    preparedDocument = initial;
                }

                // Join both branches even on failure. No partial data or cursor enters the live grid.
                await Task.WhenAll(readTask, PrepareOpeningAsync());
                var loaded = await readTask;
                TraceRequiredReadback("worker_ready",forced:traceMandatoryRead);
                if (!ReferenceEquals(preparedDocument, loaded.Estimate)) (initialRows, initialProjection) = (null, null);

                // Scoped Pilot-only test seam. SQL resources are already released.
                if (DelayedReadCheck is { } pause)
                    await pause(this);
                if (_initialEstimateOpening is { ViewChanged: true } changedOpening &&
                    changedOpening.Request == request && !loaded.FeedHistoryLost &&
                    ReferenceEquals(changedOpening.Document, loaded.Estimate) && ReferenceEquals(changedOpening.Cursor, loaded.ScopedCursor) &&
                    initialProjection is not null && changedOpening.MatchesProjection(initialProjection) &&
                    !await PrepareLatestOpeningEstimateSearchAsync(request, changedOpening.Document, changedOpening.Cursor, token))
                    ClearInitialEstimateViewport(request);

                token.ThrowIfCancellationRequested();
                var finishingQuantityRead=FinishingQuantityRead;
                if (ReferenceEquals(_inputReadback,ownInputRead)) _inputReadback=null;
                if (ownInputRead is {} quantityRead && ReferenceEquals(quantityRead,finishingQuantityRead))
                {
                    if (!_reloadGate.IsLatest(request))
                    { TraceRequiredReadback("quantity_owner_superseded",forced:traceMandatoryRead); return; }
                    _reloadCancellation=cancellation;
                    _refreshing=true;
                    // If the user actually submitted a second edit, only a new
                    // Snapshot covering BOTH receipts may settle the queue.
                    if (quantityRead.Count!=quantityRead.Burst.Accepted.Count || !InputVisitCurrent(quantityRead) ||
                        !CanContinueInputReadback(request,cancellation,quantityRead.Burst) ||
                        !TryFinishScopedEstimateEditorForReadback())
                    {
                        TraceRequiredReadback("quantity_prefix_changed",forced:traceMandatoryRead);
                        _reloadTimer.Start();
                        return;
                    }
                }
                if (ownedMoveReadback)
                {
                    await WaitForMoveReadbackInputAsync(token);
                    token.ThrowIfCancellationRequested();
                }
                // Search, modal commands, navigation and nested panes may change while a
                // prepared feed snapshot awaits publication. Do not schedule a mandatory reload
                // for a discarded idle observation; the next eligible feed tick will retry.
                if (prefetchedScoped is not null && (!ScopedEstimateFeedContextCurrent() ||
                    visit != _scopedEstimateVisit ||
                    HasNestedCacheActivity || HasActiveEstimateEdit() || HasActiveCostGridEdit())) return;
                if (HasActiveEstimateEdit() || HasActiveCostGridEdit())
                {
                    TraceRequiredReadback("publication_editor_active",forced:traceMandatoryRead);
                    if (_reloadGate.IsLatest(request)) _reloadTimer.Start();
                    return;
                }
                var canApply = ownedMoveReadback
                    ? _reloadGate.CanApplyMoveReadback(request, Volatile.Read(ref _pendingWrites),
                        _queuedMoveSteps.Count, _moveOwnedReadback && _moveReadbackPending,
                        localRevisionAtStart, _serverRevision, loaded.Revision)
                    : _reloadGate.CanApply(request,
                        Volatile.Read(ref _pendingWrites),
                        localRevisionAtStart, _serverRevision, loaded.Revision);
                if (!canApply)
                {
                    TraceRequiredReadback("publication_gate_refused",forced:traceMandatoryRead);
                    // Throttle a refused snapshot; its own read completion is not progress.
                    if (_reloadGate.IsLatest(request))
                        _reloadTimer.Defer(wakeOnProgress: false);
                    return;
                }

                if (scopedNonce != _scopedReadNonce)
                { TraceRequiredReadback("publication_nonce_changed",forced:traceMandatoryRead); return; }
                if (scopedNonce is not null)
                {
                    if (!ReferenceEquals(scopedDisplayed, _scopedCursor) ||
                        !ReferenceEquals(scopedObserved, _scopedFeedCursor) ||
                        !ReferenceEquals(attachFloor, _scopedAttachFloor))
                    { TraceRequiredReadback("publication_cursor_changed",forced:traceMandatoryRead); return; }
                    if (loaded.ScopedCursor is not { IsPartial: false } candidate ||
                        (attachFloor is not null && !candidate.IsCompletedContinuationOf(attachFloor)) ||
                        (scopedDisplayed is not null && !candidate.IsCompletedContinuationOf(scopedDisplayed)) ||
                        (scopedObserved is not null && !candidate.IsCompletedContinuationOf(scopedObserved)))
                        throw new SqlWriteDependencyException("Изменилось поколение истории S-01. Повторно откройте документ.");
                }

                if (loaded.Estimate is null)
                {
                    TraceRequiredReadback("publication_no_document",forced:traceMandatoryRead);
                    // Recheck local state after await: an edit, pending focus,
                    // nested operation or newer revision may have appeared.
                    if (CanReusePublishedEstimate(loaded.Revision) &&
                        (_scopedReadNonce is null || loaded.ScopedCursor is not null &&
                            loaded.ScopedCursor.IsCompletedContinuationOf(_scopedFeedCursor ?? _scopedCursor)))
                    {
                        if (loaded.ScopedCursor is not null) _scopedFeedCursor = loaded.ScopedCursor;
                        StartupTrace.Mark("estimate_tab_revision_hit");
                    }
                    else if (_reloadGate.IsLatest(request))
                        // The cache probe returned no rows. The queued read does not
                        // allow cache reuse, so it cannot repeat this probe.
                        _reloadTimer.Start();
                    return;
                }

                // Keep the entire synchronous model/source handoff closed to
                // BeginningEdit, including callbacks before SetDocument binds rows.
                if (HasActiveEstimateEdit() || HasActiveCostGridEdit())
                {
                    TraceRequiredReadback("publication_editor_active",forced:traceMandatoryRead);
                    if (_reloadGate.IsLatest(request)) _reloadTimer.Start();
                    return;
                }
                SealDeferredLinkedMaterials();
                // Close the borrowed cost display before authoritative parent
                // publication can replace its immutable native owner.
                if(_financialRootPassive is {Active:true} cross &&
                    _visibleEstimateMode==cross.Target.Mode)
                {
                    ShowFinancialRootPassiveCover(cross.Target.Panel);
                    cross.Active=false;
                }
                // Keep edit admission closed until the authoritative rows really publish.
                readbackPublicationBegun = true;
                _estimateReadbackPublicationPending = true;
                _publishedEstimateRevision = "";
                var scopedContinuation = !loaded.FeedHistoryLost &&
                    loaded.ScopedCursor?.IsCompletedContinuationOf(_scopedCursor) == true &&
                    (_scopedFeedCursor is null || loaded.ScopedCursor.IsCompletedContinuationOf(_scopedFeedCursor));
                StageDeferredFinancialReadback(loaded,scopedContinuation,request);
                StageDeferredLinkedNoteReadback(loaded,scopedContinuation,request);
                StageReverseNoteQtyReadback(loaded,scopedContinuation,request);
            StageReverseLabelQtyReadback(loaded,scopedContinuation,request);
                StageDeferredLinkedLabelReadback(loaded,scopedContinuation,request);
                if (loaded.ScopedCursor is not null)
                {
                    if (!scopedContinuation)
                    { ClearScopedEstimateHistory(); }
                    _scopedCursor = loaded.ScopedCursor;
                    _scopedFeedCursor = loaded.ScopedCursor;
                    _scopedFeedKinds = loaded.EnabledKinds;
                    _scopedDiscountOriginal = loaded.DiscountOriginal;
                    _scopedArticleOriginal = loaded.ArticlesAdmitted ? loaded.ArticleOriginal : null;
                    _scopedStructureIdentity = loaded.StructureIdentity;
                    _scopedExcelAppendOriginal = loaded.ExcelAppendOriginal;
                    _scopedPositionInsertOriginals = loaded.PositionInsertOriginals;
                    _scopedFirstSectionOriginal = loaded.FirstSectionOriginal;
                    _scopedSystemCreateOriginal = loaded.SystemCreateOriginal;
                    _scopedSectionDeleteOriginal = loaded.SectionDeleteOriginal;
                    _scopedModeOriginal = loaded.ModeOriginal;
                    _scopedCells = loaded.Cells;
                    // A private Summary identity can include a numbered stage parent outside
                    // the regular estimate-cell admission. Keep it confined to readback.
                    _scopedEstimateFinancial = loaded.Financial is { Original.SummaryLink: not null } proof
                        ? proof.Original.Identity.StageOf.HasValue && proof.Original.SummaryLink.ParentAnnex is { Length: > 0 }
                            ? null : proof with { Original = proof.Original with { SummaryLink = null } }
                        : loaded.Financial;
                    _historicalKpSale = loaded.HistoricalKpSale;
                    _scopedEstimateIdentity = loaded.IdentityCells;
                    _scopedIdentityCursor = loaded.ScopedCursor;
                    ResetScopedQueue();
                }
                // A remote revision must never become a new local Undo step.
                // Local writes update _serverRevision before queuing a reload;
                // a different observed revision belongs to another writer.
                // The scoped cursor is its own feed identity, not a legacy revision.
                var foreignRevision = _scopedReadNonce is null &&
                    EstimateUndoRevisionPolicy.IsForeignRevision(_serverRevision, loaded.Revision);
                var recordedCellReceipts = ApplyCellUndoReceipts();
                if (foreignRevision || recordedCellReceipts)
                {
                    // Confirm the chain against the already loaded full document,
                    // not the unrelated database-wide revision. Never record a
                    // fresh snapshot as a local edit after an unproven change.
                    MainWindow.Undo?.ReconcilePublishedDocument(_contractId, loaded.CellBaseline);
                    Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                }
                var metadata = loaded.Metadata ?? throw new InvalidOperationException("Нет реквизитов документа.");
                var identityChanged = !MatchesDocumentIdentity(metadata);
                if (!identityChanged) _doc = metadata;
                _serverRevision = loaded.Revision;
                _cellWriteBaseline = loaded.CellBaseline;
                _cellWriteBaselineRevision = loaded.Revision;
                _serverConflict = identityChanged;
                if (identityChanged) IsEnabled = false;
                var firstLoad = _estimate is null;
                var scopedCreatedSystemFocus = loaded.ScopedCursor is not null &&
                    PrepareScopedCreatedSystemSelection(loaded, scopedContinuation);
                // A rebind can synchronously navigate or start a replacement
                // reload. The same document's projection may already be bound,
                // but an obsolete completion must not settle receipts or readiness.
                bool PublicationCurrent()
                {
                    if (scopedNonce is null) return true;
                    if (scopedNonce != _scopedReadNonce || !ReferenceEquals(loaded.Estimate, _estimate) ||
                        !ReferenceEquals(loaded.ScopedCursor, _scopedCursor)) return false;
                    if (_reloadGate.IsLatest(request) && !token.IsCancellationRequested &&
                        MeetsScopedEstimateReadFloor(loaded.ScopedCursor) &&
                        (prefetchedScoped is null || visit == _scopedEstimateVisit)) return true;
                    // If no replacement request owns the gate, preserve the
                    // authoritative reload on this owner, including on reattach.
                    TraceRequiredReadback("publication_owner_not_current",forced:traceMandatoryRead);
                    if (_reloadGate.IsLatest(request)) RetryEstimatePublication();
                    return false;
                }
                var useInitialProjection = firstLoad && !identityChanged &&
                    prepareInitialArea == (_uiSettings.AreaUnitVisible || _uiSettings.AreaTotalVisible);
                if (_initialEstimateOpening is { } offered && !(useInitialProjection && !loaded.FeedHistoryLost &&
                    offered.Request == request && offered.Visit == _scopedEstimateVisit && ReferenceEquals(offered.Document, loaded.Estimate) &&
                    ReferenceEquals(offered.Cursor, loaded.ScopedCursor) && ReferenceEquals(offered.Source, EstimateGrid.ItemsSource) &&
                    initialProjection is not null && offered.MatchesProjection(initialProjection) &&
                    CanPrepareInitialEstimateProjection() && initialProjection.Matches(initialProjection.Index, loaded.Estimate.Rows,
                        InitialCollapsedSections(), _expandedAreaSummaries, _ordinaryComponentsCollapsed, EstimateSearch.Text,
                        allowChangedSearch: offered.ViewChanged)))
                    ClearInitialEstimateViewport(request);
                StartupTrace.Mark("estimate_publish_begin");
                bool rowsPublished;
                using (StartupTrace.Measure("estimate_ui_publish"))
                    rowsPublished = SetDocument(loaded.Estimate, metadata, loaded.StageParent,
                        request, _initialEstimateOpening?.Visit ?? visit, token, firstLoad ? initialRows : null, scopedContinuation ? loaded : null,
                        useInitialProjection ? initialProjection : null, scopedCreatedSystemFocus);
                StartupTrace.Mark("estimate_publish_end");
                if (!rowsPublished)
                {
                    TraceRequiredReadback("publication_rows_refused",forced:traceMandatoryRead);
                    // The row projection did not publish. Do not clear any
                    // pending receipt, resume the queue or advertise readiness.
                    if (_reloadGate.IsLatest(request)) RetryEstimatePublication();
                    return;
                }
                if (!PublicationCurrent()) return;
                _estimateReadbackPublicationPending = false;
                _cellCommittedImage = null; // only the published read replaces the retained receipt
                // A confirmed readback replaces any optimistic, unconfirmed cells.
                // It is now safe to unblock the queue; discarded edits are NOT replayed.
                // A scoped queue is replaced after a failure and never resumed in place.
                if (_scopedReadNonce is null && _cellSaveQueue.Blocked)
                    _cellSaveQueue.ResumeAfterReadback();
                // A reload can reconcile a dirty checkpoint, but cannot prove
                // authorship or create an Undo step.
                if (!foreignRevision && !recordedCellReceipts)
                {
                    if (loaded.Undo is not null)
                        MainWindow.Undo?.CheckpointSnapshot(_contractId, loaded.Undo);
                    Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
                }
                CheckSpecNews(loaded.SpecHead, foreignRevision);
                if (!PublicationCurrent()) return;
                // Full-KP rows alone cannot confirm stage allocations. Wait
                // for a separately revision-fenced distribution read as well.
                if (_stageReadbackRequired)
                {
                    if (_detached)
                    {
                        _reloadAfterAttach = true;
                        return;
                    }
                    var stageReadback = await RefreshInlineStagesAsync();
                    if (!PublicationCurrent()) return;
                    if (!stageReadback)
                    {
                        _saveAwaitingReadback = true;
                        SetStatus("Не завершена сверка распределения этапов. Нажмите F5.", true);
                        return;
                    }
                    _stageReadbackRequired = false;
                    RefreshInlineStagesSelectionButtons();
                }
                if (!PublicationCurrent()) return;
                if (loaded.ScopedCursor is not null && !VerifyScopedFinancialReadback(loaded, scopedContinuation))
                {
                    TraceRequiredReadback("publication_receipt_refused",forced:traceMandatoryRead);
                    if (_reloadGate.IsLatest(request) && !token.IsCancellationRequested) WarnKpPriceReadback();
                    return;
                }
                if (!PublicationCurrent()) return;
                if (_saveError is not null)
                    SetStatus("Ошибка записи: " + _saveError +
                        ". Данные перечитаны с сервера; неподтверждённые правки не повторялись.", true);
                else if (loaded.TrashNavigationError is { } navigationError)
                    SetStatus("Восстановление сверено, список не обновлён: " + navigationError, true);
                else if (_saveAwaitingReadback && loaded.ParentExpenseReadback is null)
                    SetStatus("Сохранено и сверено с SQL Server ✓", false);
                else if (firstLoad)
                    SetStatus(loaded.Estimate.Title, false);
                if (!PublicationCurrent()) return;
                _saveAwaitingReadback = false;
                _saveError = null;
                TraceRequiredReadback("publication_settled",forced:traceMandatoryRead);
                if (_inlineStagesOn) RefreshInlineStagesSelectionButtons();
                SelectPositionFromSearch();
                if (!PublicationCurrent()) return;
                _publishedEstimateRevision = identityChanged ? "" : loaded.Revision;
                MarkDeferredFinancialPublished(loaded,request);
                MarkDeferredLinkedNotePublished(loaded,request);
                MarkReverseNoteQtyPublished(loaded,request);
                MarkReverseLabelQtyPublished(loaded,request);
                MarkDeferredLinkedLabelPublished(loaded,request);
                CompleteInitialEstimateViewport(request, loaded.Estimate, loaded.ScopedCursor);
                if (!identityChanged && PriceReadbackNotice.Text.Length != 0) PriceReadbackNotice.Text = "";
                ScheduleCellRecoveryReport();
                UpdateUndoButtons();
                ScheduleMaterialsPrewarm();
                if (!DeferredFinancialPending && EstimateEditorPolicy.CloseDisposition(Volatile.Read(ref _pendingWrites),
                        _cellSaveQueue.PendingCount + ScopedQueuePending,
                        _cellSaveQueue.Blocked || ScopedQueueBlocked, _saveAwaitingReadback,
                        _saveError is not null, _serverConflict) == EstimateEditorPolicy.CloseAction.Allow)
                    DetachSaveCloseGuard();
                if (identityChanged)
                    SetStatus("Тип или принадлежность документа изменились. Нажмите F5 для повторного открытия.", true);
                if (!PublicationCurrent()) return;
                // The cache entry was initially added before its rows arrived.
                if (Window.GetWindow(this) is MainWindow metadataOwner)
                {
                    if (!identityChanged && !_detached)
                    {
                        // A newer shell snapshot must not be overwritten by
                        // an older restore-navigation projection.
                        if (ReferenceEquals(metadataOwner, navigationOwner) &&
                            metadataOwner.ScopedTrashNavigationGeneration == navigationGeneration)
                            restoredNavigation = loaded.TrashNavigation;
                        metadataOwner.PublishEstimateMetadata(this, metadata);
                    }
                    metadataOwner.ScheduleEstimateCacheTrim();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                TraceRequiredReadback("worker_canceled",forced:traceMandatoryRead);
                // Navigation or a newer reload superseded this snapshot.
            }
            catch (Exception ex)
            {
                TraceRequiredReadback((_reloadGate.IsLatest(request)&&!token.IsCancellationRequested?"worker_exception_current_":"worker_exception_stale_")+ex.GetType().Name,
                    forced:traceMandatoryRead);
                if (_reloadGate.IsLatest(request) && !token.IsCancellationRequested)
                {
                    // A read failure during a borrowed text editor is not a
                    // failed write. Keep its original and the mandatory check.
                    if (ownInputRead is {} read && ReferenceEquals(read,FinishingQuantityRead))
                        _reloadTimer.Defer(wakeOnProgress:false);
                    else
                    {
                        if(!readbackPublicationBegun&&_scopedCellBurst is {} pendingNoteBurst)
                            RejectDeferredLinkedNoteTail(pendingNoteBurst,"Deferred note not sent after preceding readback failure.");
                        if(!readbackPublicationBegun&&_scopedCellBurst is {} pendingReverseBurst)
                            {RejectReverseNoteQtyTail(pendingReverseBurst,"Deferred quantity not sent after preceding note readback failure.");RejectReverseLabelQtyTail(pendingReverseBurst,"Deferred quantity not sent after preceding name readback failure.");}
                        if(!readbackPublicationBegun&&_scopedCellBurst is {} pendingLabelBurst)
                            RejectDeferredLinkedLabelTail(pendingLabelBurst,"Deferred spelling not sent after preceding quantity readback failure.");
                        if(!readbackPublicationBegun && confirmedReadbackFailure is {} sameOwner &&
                            ex is not (SqlWriteDependencyException or OperationCanceledException))
                            TryRetainConfirmedReadbackFailure(sameOwner,request,cancellation);
                        _publishedEstimateRevision = "";
                    }
                    WarnKpPriceReadback();
                    SetStatus("Ошибка обновления: " + ex.Message, true);
                }
            }
            finally
            {
                _refreshing = false;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancellation while waiting for the per-view lock.
        }
        finally
        {
            if (ReferenceEquals(_inputReadback,ownInputRead)) _inputReadback=null;
            // Do not block BeginningEdit on SQL cancellation callbacks or
            // dispose the token source until any such callbacks have finished.
            if (ownInputRead?.Cancellation is { } callbacks)
                try { await callbacks; } catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            ClearInitialEstimateViewport(request);
            if (ReferenceEquals(_reloadCancellation, cancellation))
            {
                _reloadCancellation = null;
                if (_isKp) CommandManager.InvalidateRequerySuggested();
                var ownedDocumentAction = _ownedDocumentActionAfterRead;
                _ownedDocumentActionAfterRead = null;
                if (ownedDocumentAction is not null && !token.IsCancellationRequested)
                    Dispatcher.BeginInvoke(ownedDocumentAction, DispatcherPriority.Background);
                if (_scopedReadNonce is not null)
                {
                    UpdateUndoButtons();
                    if (_visibleEstimateMode == "summary") SummaryUpdateTransferButton();
                    if (_inlineStagesOn) RefreshInlineStagesSelectionButtons();
                    CompleteFinancialRootPassiveParent();
                    CompleteCoveredContractActs();
                }
            }
            if (acquired) _reloadLock.Release();
            FinishDeferredFinancialReadback(request,token);
            FinishDeferredLinkedNoteReadback(request,token);
            CompleteDeferredLinkedNavigation();
            if (_reloadCancellation is null) _reloadTimer.Wake();
            TraceRequiredReadback("reload_finally",forced:traceMandatoryRead);
            FinishReverseNoteQtyReadback(request,token);
            FinishReverseLabelQtyReadback(request,token);
            FinishDeferredLinkedLabelReadback(request,token);
        }

        // Only a fully published, exact own readback can move the shell.
        // The reload lock and cancellation ownership have been released,
        // so CanTransferDocument can now verify the source is settled.
        if (restoredNavigation is not null && _reloadGate.IsLatest(request) &&
            !token.IsCancellationRequested && CanTransferDocument && !_detached &&
            Window.GetWindow(this) is MainWindow main)
            main.PublishScopedTrashNavigation(this, restoredNavigation);
        else if(_reloadGate.IsLatest(request)&&!token.IsCancellationRequested&&!_detached&&
            Window.GetWindow(this) is MainWindow navigation)
            navigation.CompleteDeferredDocumentSelection(this);
    }

    // Only the return-to-estimate tab may use this shortcut. Explicit
    // refresh, pending writes, stage views and recovery still read everything.
    private bool CanReusePublishedEstimate(string observedRevision, bool allowInlineStages = false) =>
        _estimate is not null && !_detached && !_serverConflict && (!_inlineStagesOn || allowInlineStages) &&
        !HasUnsettledCacheWrites && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
        !_reloadTimer.IsEnabled && !_reloadAfterAttach &&
        _focusAfterReload is null && _focusSystemAfterReload is null &&
        !_editAfterReload && _positionFromSearch is null &&
        EstimateReloadGate.CanReusePublishedRevision(_publishedEstimateRevision,
            _serverRevision, observedRevision, Volatile.Read(ref _undoCheckpointNeeded) != 0);

    private bool HasActiveEstimateEdit() => HasGridEdit(EstimateGrid) || EditingPendingPercentHeader;

    private static bool IsInside(DependencyObject child, DependencyObject parent)
    {
        for (DependencyObject? node = child; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, parent)) return true;
        return false;
    }

    internal void RequestRefresh()
    {
        CancelEarlyLinkedTabRequest();
        if (_detached && !HasUnsettledCacheWrites)
        {
            _reloadTimer.Stop();
            _reloadAfterAttach = true;
            return;
        }
        // A posted callback reads the current state when dispatched, not the
        // state of the request that posted it. Keep that one pending readback.
        // Start also promotes a watchdog-only retry to a fresh dispatcher turn.
        _reloadTimer.Start();
    }

    private void RetryEstimatePublication()
    {
        if (_detached && !HasUnsettledCacheWrites) { _reloadAfterAttach = true; return; }
        _reloadTimer.Defer(wakeOnProgress: false);
    }

    // Explicit refresh and known failures may consume the queued request now,
    // through the same active read/write/editor guards as posted readback.
    private void RunRequestedRefreshNow()
    {
        if (_detached || !_reloadTimer.IsEnabled) return;
        RefreshAfterSave(this, EventArgs.Empty);
    }

    private void UpdateAddToolbarVisibility()
    {
        if (AddRowButton is null || AddActionGroup is null || AddOptionsButton is null || CatalogAddButton is null) return;
        var main = Window.GetWindow(this) as MainWindow;
        var editable = _scopedReadNonce is null && !_detached && IsLoaded && main is not null &&
            main.CanEditEstimateHeader(_contractId, _objectId);
        // Visibility follows Python _fit_toolbar: signed and stage/remainder documents hide
        // both add buttons. A missing write right keeps them visible but disabled, so the
        // reference action is not silently removed and the handler guards still apply.
        var snapshot = _estimate;
        var visible = snapshot is not null &&
            EstimateVisualPolicy.ShowAddActions(snapshot.Locked, _doc.IsStage);
        var enabled = snapshot is not null &&
            EstimateVisualPolicy.CanUseAddActions(snapshot.Locked, _doc.IsStage, editable);
        AddActionGroup.Visibility = CatalogAddButton.Visibility = visible
            ? Visibility.Visible : Visibility.Collapsed;
        // This runs during readback. Show buttons for capabilities in this snapshot;
        // the action rechecks the live selection and idle writer before dispatch.
        var scoped = visible && _scopedReadNonce is not null && !_detached && IsLoaded && !_serverConflict &&
            _doc is { Kind: "kp", StageRest: false, IsKpArchived: false } &&
            main?.IsCurrentEstimatePage(_contractId, _objectId, this) == true &&
            _scopedCursor is { IsPartial: false } cursor && _scopedStructureIdentity?.ProtocolEpoch == cursor.ProtocolEpoch;
        var scopedRow = scoped && _scopedPositionInsertOriginals is { Count: > 0 } &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true;
        var scopedSystem = scoped && _scopedSystemCreateOriginal is not null &&
            _scopedFeedKinds?.Contains(SqlSectionCreateCommand.FixtureKind) == true;
        // File import has its own existing capability. Do not hide its menu
        // just because neither hand-written rows nor system creation is admitted.
        var scopedExcel = scoped && !_doc.IsStage && _estimate is {} excelDocument &&
            CanRequestScopedExcelAppend(excelDocument);
        AddRowButton.IsEnabled = enabled || scopedRow;
        AddOptionsButton.IsEnabled = enabled || scopedRow || scopedSystem || scopedExcel;
        var scopedCatalog = _scopedReadNonce is not null;
        CatalogAddButton.IsEnabled = enabled || visible && scopedCatalog && ScopedCatalogBrowseOwnerReady();
        CatalogAddButton.Content = scopedCatalog && !HasScopedCatalogInsertCapability ? "Справочник (просмотр)" : "Из справочника";
        CatalogAddButton.ToolTip = scopedCatalog
            ? HasScopedCatalogInsertCapability ? "Добавить позиции из справочника (Ctrl+K)" : ScopedCatalogInsertUnavailable
            : "Добавить позиции из справочника (Ctrl+K)";
        ToolTipService.SetShowOnDisabled(CatalogAddButton, scopedCatalog);
    }

    private void ApplyPurchaseVisibility(EstimateDocument? est)
    {
        if (PurchaseToggle is null || PurchaseColumn is null) return;
        var first = est is not null && !_purchaseAutoInitialized;
        var hasPurchase = first && est!.HasRootPurchase;
        var show = EstimateVisualPolicy.ShowPurchase(_uiSettings.PurchaseVisible, hasPurchase,
            first, PurchaseToggle.IsChecked == true);
        _applyingPurchaseVisibility = true;
        try
        {
            PurchaseToggle.IsChecked = show;
            PurchaseColumn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _applyingPurchaseVisibility = false; }
        if (est is not null) _purchaseAutoInitialized = true;
    }

    private void PurchaseToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (PurchaseColumn is null || PurchaseToggle is null || _applyingPurchaseVisibility || !_uiSettingsReady) return;
        if (_detached || !TableColumnMenu.CanChange(EstimateGrid))
        {
            // A hidden editing column leaves the row transaction without its editor.
            // Reflect the existing layout without changing its saved preference.
            _applyingPurchaseVisibility = true;
            try { PurchaseToggle.IsChecked = PurchaseColumn.Visibility == Visibility.Visible; }
            finally { _applyingPurchaseVisibility = false; }
            return;
        }
        PurchaseColumn.Visibility = PurchaseToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _uiSettings.ChoosePurchaseVisibility(PurchaseToggle.IsChecked == true);
        SaveEstimateUiSettings();
    }

    private void Columns_Click(object sender, RoutedEventArgs e) =>
        ShowEstimateColumns((Button)sender, PlacementMode.Bottom, includePurchase: true);

    private void ShowEstimateColumns(FrameworkElement anchor, PlacementMode placement, bool includePurchase)
    {
        if (_detached || !TableColumnMenu.CanChange(EstimateGrid)) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = placement };
        bool Allowed(DataGridColumn c) => EstimateGrid.Columns.Contains(c) &&
            (_inlineStageIds.ContainsKey(c) ||
             (c != WorkColumn && c != WorkTotalColumn && (includePurchase || c != PurchaseColumn) &&
              (c != BasisColumn || _estimate is { } est && (est.Form == "r4" || est.BasisAllowed))));
        bool Protected(DataGridColumn c) => c == NumberColumn || c == NameColumn ||
            c == BasisColumn && _estimate?.Form == "r4";
        var snapshot = EstimateGrid.Columns.Where(Allowed).OrderBy(c => c.DisplayIndex).ToArray();
        var protectedSnapshot = snapshot.Where(Protected).ToHashSet();
        bool Current() => !_detached && TableColumnMenu.CanChange(EstimateGrid) &&
            snapshot.ToHashSet().SetEquals(EstimateGrid.Columns.Where(Allowed)) &&
            protectedSnapshot.SetEquals(snapshot.Where(Protected));
        bool Editable(DataGridColumn c) => Allowed(c) && !Protected(c);

        // Only the adapter knows the estimate-specific storage and mode rules.
        void SetVisibility(DataGridColumn column, bool visible)
        {
            if (SetInlineStageColumnVisibility(column, visible)) return;
            column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (ReferenceEquals(column, PurchaseColumn))
            {
                _uiSettings.ChoosePurchaseVisibility(visible);
                PurchaseToggle.IsChecked = visible;
            }
            if (ReferenceEquals(column, AreaUnitColumn)) _uiSettings.AreaUnitVisible = visible;
            if (ReferenceEquals(column, AreaTotalColumn)) _uiSettings.AreaTotalVisible = visible;
            if (ReferenceEquals(column, BasisColumn) && _estimate?.Form != "r4")
                _uiSettings.BasisVisible = visible;
        }
        void SaveVisibility()
        {
            RefreshAreaColumnValues();
            CaptureEstimateVisibilityPreferences();
            SaveEstimateUiSettings();
        }

        TableColumnMenu.AddVisibilityHeading(menu);
        var items = new List<(MenuItem Item, DataGridColumn Column)>();
        foreach (var column in snapshot)
        {
            var item = TableColumnMenu.AddVisibilityToggle(menu, column,
                column == PurchaseColumn ? "Закупочная цена (видна только нам)" : TableColumnMenu.Title(column),
                Protected(column), _ => Current() && Editable(column), visible =>
                {
                    SetVisibility(column, visible);
                    if (!_inlineStageIds.ContainsKey(column)) SaveVisibility();
                });
            if (!Protected(column)) items.Add((item, column));
        }
        menu.Items.Add(new Separator());
        TableColumnMenu.AddLayoutCommand(menu, TableColumnMenu.LayoutCommand.ShowAll, Current, () =>
        {
            TableColumnMenu.ApplyVisibilityChanges(items, Editable, column => SetVisibility(column, true));
            SaveVisibility();
        });
        TableColumnMenu.AddLayoutCommand(menu, TableColumnMenu.LayoutCommand.ResetVisibility, Current, () =>
        {
            TableColumnMenu.ApplyVisibilityChanges(items, Editable, column =>
            {
                if (SetInlineStageColumnVisibility(column, true)) return;
                if (column == PurchaseColumn) return; // restore automatic rule below
                var visible = column != AreaUnitColumn && column != AreaTotalColumn && column != BasisColumn;
                column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            });
            if (includePurchase)
            {
                _uiSettings.ResetPurchaseVisibility();
                _purchaseAutoInitialized = false;
                ApplyPurchaseVisibility(_estimate);
                foreach (var (item, column) in items)
                    if (column == PurchaseColumn) item.IsChecked = column.Visibility == Visibility.Visible;
            }
            SaveVisibility();
        });
        TableColumnMenu.AddLayoutCommand(menu, TableColumnMenu.LayoutCommand.ResetWidths, Current, () =>
        {
            _uiSettings.ColumnWidths = new();
            foreach (var (column, width) in _defaultEstimateWidths)
                column.Width = width;
            _inlineStageManualWidths.Clear();
            foreach (var (column, width) in _inlineStageDefaultWidths)
                column.Width = new DataGridLength(width);
            _estimateMeasuredMinimums = null;
            RequestEstimateColumnFit();
            SaveEstimateUiSettings();
        });
        TableColumnMenu.AddLayoutCommand(menu, TableColumnMenu.LayoutCommand.ResetOrder, Current, () =>
        {
            ResetEstimateOrder();
            SaveEstimateUiSettings();
        });
        menu.IsOpen = true;
    }

    private void ToggleTotals_Click(object sender, RoutedEventArgs e)
    {
        SetTotalsHidden(TotalsCards.Visibility == Visibility.Visible);
        SaveEstimateUiSettings();
    }

    private void SetTotalsHidden(bool hidden)
    {
        TotalsCards.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        TotalsCardsViewport.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        TotalsSummary.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
        ToggleTotalsButton.Content = hidden ? "Показать итоги" : "Скрыть итоги";
        ToggleTotalsButton.ContentTemplate = (DataTemplate)FindResource(hidden ? "IconLabelArrowUp" : "IconLabelArrowDown");
        if (hidden)
            ToggleTotalsButton.Foreground = (Brush)new BrushConverter().ConvertFromString("#0F172A")!;
        else
            ToggleTotalsButton.SetResourceReference(Control.ForegroundProperty, "UiMutedTextBrush");
        var description = hidden ? "Показать итоги" : "Скрыть итоги";
        ToggleTotalsButton.ToolTip = hidden
            ? "Показать плитки с итогами"
            : "Свернуть итоги в одну строку — таблице больше места";
        TotalsFooterPanel.Margin = (Thickness)FindResource(hidden
            ? "LayoutDocumentFooterCompactPadding" : "LayoutDocumentFooterPadding");
        if (!hidden) LayoutTotalsCards();
        System.Windows.Automation.AutomationProperties.SetName(ToggleTotalsButton, description);
        _uiSettings.TotalsHidden = hidden;
    }

    private void LayoutTotalsCards()
    {
        if (TotalsCards is null || TotalsCardsViewport is null) return;
        UpdateTotalsViewportHeight();
        TotalsCards.Columns = ActualWidth >= 1180
            ? Math.Max(1, TotalsCards.Children.Cast<UIElement>().Count(card => card.Visibility == Visibility.Visible))
            : 2;
    }

    private void EstimateView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged || e.HeightChanged) LayoutTotalsCards();
    }

    private void EstimateView_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelEarlyLinkedTabRequest();
        // A cached view can unload while its accepted burst still owns readback.
        if (!HasUnsettledCacheWrites) ResetScopedQueue();
        SaveEstimateUiSettings();
    }

    private void RestoreEstimateUiSettings()
    {
        RestoreEstimateColumnPreferences();
        ApplyPurchaseVisibility(null);
        SetTotalsHidden(_uiSettings.TotalsHidden);
        SetInlineStagesPanelHidden(_uiSettings.InlineStagesPanelHidden);
    }

    private void RestoreEstimateColumnPreferences()
    {
        if (EstimateGrid is null) return;
        var columns = _defaultEstimateColumns;
        var savedWidths = _uiSettings.ColumnWidths ?? new Dictionary<string, double>();
        foreach (var column in columns)
        {
            var key = ColumnPreferenceKey(column);
            if (savedWidths.TryGetValue(key, out var width) &&
                double.IsFinite(width) && width >= 35 && width <= 1600)
                column.Width = new DataGridLength(width);
            else if (_defaultEstimateWidths.TryGetValue(column, out var defaultWidth))
                column.Width = defaultWidth;
        }
        RestoreEstimateOrder();
        var hidden = (_uiSettings.HiddenColumns ?? new List<string>())
            .ToHashSet(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            if (column == PurchaseColumn || column == WorkColumn ||
                column == WorkTotalColumn || column == AreaUnitColumn ||
                column == AreaTotalColumn || column == BasisColumn ||
                column == NumberColumn || column == NameColumn) continue;
            column.Visibility = hidden.Contains(column.Header?.ToString() ?? "")
                ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void CaptureEstimateVisibilityPreferences()
    {
        _uiSettings.HiddenColumns = _defaultEstimateColumns.Where(c => c != PurchaseColumn &&
            c != WorkColumn && c != WorkTotalColumn && c != BasisColumn &&
            c != AreaUnitColumn && c != AreaTotalColumn && c != NumberColumn && c != NameColumn &&
            c.Visibility != Visibility.Visible).Select(ColumnPreferenceKey).ToList();
        _uiSettings.AreaUnitVisible = AreaUnitColumn.Visibility == Visibility.Visible;
        _uiSettings.AreaTotalVisible = AreaTotalColumn.Visibility == Visibility.Visible;
        if (_estimate is { Form: not "r4", BasisAllowed: true })
            _uiSettings.BasisVisible = BasisColumn.Visibility == Visibility.Visible;
    }

    private void SaveEstimateUiSettings()
    {
        if (!_uiSettingsReady || EstimateGrid is null || TotalsCards is null) return;
        // Column choices are captured only by their actual user commands, not
        // by unload or unrelated hint/footer updates from cached pages.
        RequestEstimateColumnFit();
        _uiSettings.Save();
    }

    private static string N2(decimal v) => v.ToString("N2", Ru);
    private static string Rate(decimal v) => v.ToString("0.##", Ru) + "%";

    private static string CountForm(int count, string singular, string few, string many) =>
        count % 100 is >= 11 and <= 14 ? many : (count % 10) switch
        {
            1 => singular,
            2 or 3 or 4 => few,
            _ => many
        };
}
