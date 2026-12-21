using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private CancellationTokenSource? _ordinaryReloadCancellation;
    // Sparse own ACKs advance observation, not the complete list's feed floor.
    // Keep that floor even when a failed/hidden view releases its projection.
    private SqlWriteFeedCursor? _scopedBuyFullCursor;

    private void RequireBuyLaunchContinuation(SqlWriteFeedCursor cursor)
    {
        if (!cursor.IsCompletedContinuationOf(_scopedBuyLaunchCursor) ||
            _scopedBuyHistoryCursor is { } observed && !cursor.IsCompletedContinuationOf(observed))
            throw new SqlWriteDependencyException("Поколение журнала закупок изменилось. Требуется заново открыть исходную сессию S-01.");
    }
    private CancellationTokenSource? _historyCancellation;
    private bool _historyNeedsResume;
    private DispatcherTimer? _scopedBuyPollTimer;
    private CancellationTokenSource? _scopedBuyPollCancellation;

    // Poll cadence, not a save delay. No SQL or timer on the legacy route;
    // a hidden/detached control cannot retain a live DispatcherTimer.
    private void StartScopedBuyPolling()
    {
        if (_scopedBuyNonce is null || !IsLoaded || !IsVisible) return;
        if (_scopedBuyPollTimer is null)
        {
            _scopedBuyPollTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            _scopedBuyPollTimer.Tick += PollScopedBuyAsync;
        }
        _scopedBuyPollTimer.Start();
    }

    private bool CanPollScopedBuy() =>
        !_preparingSparseBuy && _scopedBuyNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        Window.GetWindow(this) is { IsActive: true } &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Released &&
        !_batchBusy && !_controlExportBusy && !_buyFilterPending && (_scopedBuySnapshot is null || !_categoryRefreshPending) &&
        _pendingScopedBuy is null && _ordinaryReloadCancellation is null &&
        _buyEditSnapshot is null && _buyCellSession is null && _historyCancellation is null &&
        !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) && !HasUnsubmittedBuyDetails();

    private bool HasUnsubmittedBuyDetails() =>
        _detailTarget is not null && ReplacementDetail is not null &&
        _publishedBuyDetailInput is { } published && ReadBuyDetailInput() != published;

    private async void PollScopedBuyAsync(object? sender, EventArgs e)
    {
        if (_scopedBuyPollCancellation is not null || !CanPollScopedBuy()) return;
        using var cancellation = new CancellationTokenSource();
        _scopedBuyPollCancellation = cancellation;
        var token = cancellation.Token;
        var generation = _reloadGeneration;
        var attachment = _attachmentGeneration;
        var basis = _scopedBuySnapshot;
        var lastObserved = _scopedBuyHistoryCursor;
        bool CanPublish() => !token.IsCancellationRequested && CanPollScopedBuy() &&
            generation == _reloadGeneration && attachment == _attachmentGeneration &&
            ReferenceEquals(basis, _scopedBuySnapshot) &&
            ReferenceEquals(lastObserved, _scopedBuyHistoryCursor);
        try
        {
            if (basis is null || _needsReloadAfterAttach || _scopedBuyHistoryCursor is not { } observed)
            {
                await TryReloadAsync(requiredReadback: false);
                return;
            }
            // Do not disable editors or clear the published basis while SQL
            // reads. If input starts during the await, discard the result.
            var refresh = await SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(
                _connectionString, _scopedBuyNonce!, _contractId, basis, observed, token);
            if (!CanPublish()) return;
            RequireBuyLaunchContinuation(refresh.Snapshot.Cursor);
            if (refresh.Snapshot.Snapshot.Day != DateTime.Today) return;
            if (refresh.Delta is { Rows.Count: 0 })
            {
                // No UI rows changed. Leave selection, details, filter and
                // movement history alone, and advance only the proven cursor.
                var historyRowToKeep = FindRetainableMovementHistory(refresh);
                _scopedBuySnapshot = refresh.Snapshot;
                _scopedBuyFullCursor = _scopedBuyHistoryCursor = refresh.Snapshot.Cursor;
                if (historyRowToKeep is not null) _movementHistoryObservedCursor = refresh.Snapshot.Cursor;
                return;
            }
            List<(int Index, ProcurementPreviewRow Row)>? replacements = null;
            List<ProcurementPreviewRow>? preparedRows = null;
            if (refresh.Delta is { } delta &&
                !TryPrepareBuyFeedReplacements(delta, out replacements))
            {
                // Incompatible local structure: fetch a full snapshot on the
                // worker while editing remains available. Do not retry the same delta.
                var full = await SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(
                    _connectionString, _scopedBuyNonce!, _contractId, token, displayed: refresh.Snapshot.Cursor, historyBasis: basis.Cursor, reviewedRows: basis.ReviewedRows);
                if (!CanPublish()) return;
                RequireBuyLaunchContinuation(full.Cursor);
                if (!full.Cursor.IsCompletedContinuationOf(refresh.Snapshot.Cursor))
                    throw new SqlWriteDependencyException("Изменилось поколение журнала закупок.");
                refresh = new(full, null);
                replacements = null;
            }
            if (refresh.Delta is null)
            {
                var snapshot = refresh.Snapshot.Snapshot;
                preparedRows = await Task.Run(() => PrepareBuyRows(snapshot, token), token);
                if (!CanPublish()) return;
            }
            if (refresh.Snapshot.Snapshot.Day != DateTime.Today || !CanPublish()) return;
            // All worker work is finished. The existing publication path
            // owns control updates, and never starts a second SQL read here.
            await TryReloadAsync(preserveStatus: true, requiredReadback: false, prefetched: refresh,
                preparedRows: preparedRows, preparedReplacements: replacements);
        }
        catch (Exception ex)
        {
            if (!CanPublish()) return;
            // Keep the visible rows; never authorize edits from an unverified
            // baseline after a failed idle read. Next idle tick reboots it.
            _scopedBuySnapshot = null;
            _needsReloadAfterAttach = true;
            UpdateScopedBuyGrid();
            SetStatus("Закупки: не удалось проверить изменения. " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_scopedBuyPollCancellation, cancellation))
                _scopedBuyPollCancellation = null;
        }
    }

    private void CancelOrdinaryBuyReload()
    {
        if (_ordinaryReloadCancellation is not { } cancellation) return;
        _ordinaryReloadCancellation = null;
        ++_reloadGeneration;
        cancellation.Cancel();
    }

    private void CancelMovementHistory()
    {
        ++_historyLoadToken;
        _historyRevision = "";
        _publishedMovementHistoryRow = null;
        var cancellation = _historyCancellation;
        _historyCancellation = null;
        cancellation?.Cancel();
    }

    private void SuspendBuyReads()
    {
        InvalidateBuyReportVisit();
        _buySelectionNeedsResume |= _buySelectionQueued;
        _buySelectionQueued = false;
        ++_buySelectionRequest;
        // A modal command or old context menu must not survive a hidden visit.
        if (_scopedBuyNonce is not null) ++_scopedBuySelectionVersion;
        _scopedBuyPollTimer?.Stop();
        _scopedBuyPollCancellation?.Cancel();
        CancelBuyFilter();
        if (_ordinaryReloadCancellation is not null)
        {
            _needsReloadAfterAttach = true;
            CancelOrdinaryBuyReload();
        }
        _historyNeedsResume = MovementHistoryExpander?.IsExpanded == true;
        CancelMovementHistory();
    }

    private void ResumeVisibleBuyReads()
    {
        StartScopedBuyPolling();
        if (!IsLoaded || !IsVisible || GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;
        // Rebind the live selection before resuming the existing reads.
        // This repaint cannot cancel a history read started by the return.
        if (_buySelectionNeedsResume)
        {
            var visit = _controlExportVisibilityGeneration;
            PublishBuySelectionCore(loadHistory: false);
            if (visit != _controlExportVisibilityGeneration || !IsLoaded || !IsVisible) return;
        }
        if (_batchBusy || _ordinaryReloadCancellation is not null ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return;
        if (ResumeScopedBuyPending()) return;
        if (_needsReloadAfterAttach)
            _ = TryReloadAsync(requiredReadback: false);
        else if (_historyNeedsResume)
            // Revalidate the published revision before resuming history on a visible tab.
            // The tab-return handler observes the same ordinary-reload guard.
            _ = TryReloadAsync(allowUnchanged: true, requiredReadback: false);
        else if (_categoryRefreshPending) RequestBuyFilter();
    }

    // Default remains non-cancellable for every existing post-write caller.
    private async Task<bool> ReloadAsync(bool preserveStatus = false, bool allowUnchanged = false,
        bool requiredReadback = true, SqlServerProcurement.ScopedBuyRefresh? prefetched = null,
        List<ProcurementPreviewRow>? preparedRows = null,
        List<(int Index, ProcurementPreviewRow Row)>? preparedReplacements = null, Func<bool,bool>? reviewGuard = null)
    {
        if (!BuyReadAdmissionCurrent || !IsLoaded || _pendingScopedBuy is { Result: null }) return false;
        if (_scopedBuyNonce is not null && _applyingBuySnapshot) return false;
        // A confirmed receipt does not authorize destroying a realized editor.
        // Leave the pending receipt/basis intact until the caller can reconcile.
        if (GridEditInteraction.EditingCellContent(BuyGrid) is not null ||
            !requiredReadback && (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) ||
                _buyEditSnapshot is not null || _buyCellSession is not null || HasUnsubmittedBuyDetails()))
        {
            if (!preserveStatus) SetStatus("Сначала завершите ввод в закупках.");
            return false;
        }
        // A row transaction may survive its committed cell. Finish only an idle
        // row for mandatory readback; never commit live input to unblock refresh.
        if (requiredReadback && GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
        {
            var pendingBefore = _pendingScopedBuy;
            var attachmentBefore = _attachmentGeneration;
            var reloadBefore = _reloadGeneration;
            if (_buyEditSnapshot is not null || !GridEditInteraction.FinishIdleRowEdit(BuyGrid) ||
                GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) || !BuyReadAdmissionCurrent || !IsLoaded ||
                attachmentBefore != _attachmentGeneration || reloadBefore != _reloadGeneration ||
                !ReferenceEquals(pendingBefore, _pendingScopedBuy)) return false;
        }
        if (prefetched is null) _scopedBuyPollCancellation?.Cancel();
        var pending = _pendingScopedBuy;
        var reviewedRows = pending?.ReviewedRows ?? _lastBuyEditScope;
        if (!requiredReadback && !IsVisible)
        {
            _needsReloadAfterAttach = true;
            return false;
        }
        CancelBuyFilter();
        CancelOrdinaryBuyReload();
        var historyRowToKeep = FindRetainableMovementHistory(prefetched);
        if (historyRowToKeep is null) CancelMovementHistory();
        using var cancellation = requiredReadback ? null : new CancellationTokenSource();
        _ordinaryReloadCancellation = cancellation;
        var token = cancellation?.Token ?? CancellationToken.None;
        // All network I/O is outside the WPF dispatcher. A later refresh
        // supersedes an earlier response if they finish out of order.
        using var operationTiming = StartupTrace.BeginOperation();
        var generation = ++_reloadGeneration;
        var cachedRevision = allowUnchanged && _buySnapshotMayReuse && !_batchBusy &&
            (!_snapshotCanWrite || BuyBaselineAt(_revision) is not null) &&
            !_needsReloadAfterAttach && _snapshotDay == DateTime.Today &&
            BuyGrid.ItemsSource is ListCollectionView { IsEditingItem: false } &&
            !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)
            ? _revision : "";
        var cachedDay = _snapshotDay;
        var cachedCanWrite = _snapshotCanWrite;
        var cachedScoped = allowUnchanged && !requiredReadback && !_batchBusy && pending is null &&
            !_needsReloadAfterAttach && _snapshotDay == DateTime.Today &&
            !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) ? _scopedBuySnapshot : null;
        var observed = _scopedBuyHistoryCursor;
        var fullCursor = _scopedBuyFullCursor;
        var displayed = observed ?? _scopedBuyLaunchCursor;
        var attachment = _attachmentGeneration;
        var recoveryVisit = _controlExportVisibilityGeneration;
        bool RecoveryVisitCurrent() => pending is not { JournalRecovery: true } ||
            (IsVisible && recoveryVisit == _controlExportVisibilityGeneration &&
                ReferenceEquals(pending.Owner, Window.GetWindow(this)));
        if (!RecoveryVisitCurrent()) return false;
        bool ScopedReloadVisitCurrent() => !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) &&
            (_scopedBuyNonce is null || !token.IsCancellationRequested && generation == _reloadGeneration &&
                attachment == _attachmentGeneration && IsLoaded && (requiredReadback || IsVisible) &&
                ReferenceEquals(pending, _pendingScopedBuy) && RecoveryVisitCurrent());
        bool CanPublishScopedReload() => ScopedReloadVisitCurrent() && reviewGuard?.Invoke(false) != false &&
            (_scopedBuyNonce is null || ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
                ReferenceEquals(fullCursor, _scopedBuyFullCursor));
        _revision = "";
        _historyRevision = "";
        _scopedBuySnapshot = null;
        if (reviewGuard is not null) _lastBuyEditScope = null; // interrupted explicit rebind must not re-arm an earlier scope
        if (_scopedBuyNonce is not null) UpdateScopedBuyGrid();
        _buySnapshotMayReuse = false;
        UpdateHistoryButtons();
        try
        {
            if (!CanPublishScopedReload()) return false;
            using var readTiming = StartupTrace.MeasureElapsed("procurement_snapshot_read");
            if (_scopedBuyNonce is not null &&
                (displayed is not { IsPartial: false } || !displayed.IsCompletedContinuationOf(_scopedBuyLaunchCursor)))
                throw new SqlWriteDependencyException("Нет полного исходного снимка закупок S-01.");
            var refresh = prefetched ?? (_scopedBuyNonce is { } refreshNonce && cachedScoped is not null && observed is not null
                ? await SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(_connectionString, refreshNonce,
                    _contractId, cachedScoped, observed, token)
                : null);
            var scoped = refresh?.Snapshot ?? (_scopedBuyNonce is { } nonce
                ? pending is { Command.Adapter: SqlServerProcurement.OwnedExtraCreate creation, Result: { } confirmed }
                    ? await SqlServerProcurement.ReadOwnedExtraCreationAsync(_connectionString, nonce, _contractId, creation, confirmed, token, displayed, fullCursor)
                    : pending is { Command.Adapter: SqlServerProcurement.OwnedExtraDelete deletion, Result: { } deleted }
                        ? await SqlServerProcurement.ReadOwnedExtraDeletionAsync(_connectionString, nonce, _contractId, deletion, deleted, token, displayed, fullCursor)
                        : pending is { Command.Adapter: SqlServerProcurement.OwnedLinkedNoteCreate linked, Result: { } linkedResult }
                            ? await SqlServerProcurement.ReadOwnedLinkedNoteCreationAsync(_connectionString, nonce, _contractId, linked,
                                linkedResult, token, displayed, fullCursor)
                            : pending is { Command.Adapter: SqlServerProcurement.OwnedFirstReceipt movement, Result: { } movementResult }
                                ? await SqlServerProcurement.ReadOwnedFirstReceiptAsync(_connectionString, nonce, _contractId,
                                    movement, movementResult, token, displayed, fullCursor, reviewedRows)
                                : await SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(_connectionString, nonce, _contractId, token, displayed: displayed, historyBasis: fullCursor, reviewedRows: reviewedRows)
                : null);
            if (!CanPublishScopedReload()) return false;
            if (scoped is not null) RequireBuyLaunchContinuation(scoped.Cursor);
            if (refresh?.Delta is { } delta)
            {
                if (token.IsCancellationRequested || generation != _reloadGeneration || !IsLoaded || !IsVisible) return false;
                if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) || _pendingScopedBuy is not null ||
                    !requiredReadback && HasUnsubmittedBuyDetails())
                    throw new InvalidOperationException("Завершите редактирование строки и обновите закупки.");
                var replacements = preparedReplacements;
                if (scoped!.Snapshot.Day == DateTime.Today && !_needsReloadAfterAttach &&
                    (replacements is not null || TryPrepareBuyFeedReplacements(delta, out replacements)))
                {
                    _applyingBuySnapshot = true;
                    _buyFeedRetainedHistoryRow = historyRowToKeep;
                    try
                    {
                        if (replacements.Count != 0) PublishBuyReplacements(replacements);
                        if (!CanPublishScopedReload()) return false;
                        _scopedBuySnapshot = scoped;
                        _scopedBuyFullCursor = _scopedBuyHistoryCursor = scoped.Cursor;
                    }
                    finally { _buyFeedRetainedHistoryRow = null; _applyingBuySnapshot = false; }
                    if (_categoryRefreshPending) RequestBuyFilter();
                    if (historyRowToKeep is not null && ReferenceEquals(historyRowToKeep, SelectedHistoryRow()) &&
                        ReferenceEquals(historyRowToKeep, _publishedMovementHistoryRow) &&
                        ReferenceEquals(scoped, _scopedBuySnapshot) && IsVisible &&
                        MovementHistoryExpander?.IsExpanded == true)
                        _movementHistoryObservedCursor = scoped.Cursor;
                    else if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
                    StartupTrace.Sample("procurement_scoped_feed_rows", replacements.Count, _allRows.Count);
                    return true;
                }
                if (historyRowToKeep is not null) CancelMovementHistory();
                // An idle poll already prepared the replacements or full
                // projection. Do not start a SQL read with its editor disabled.
                if (prefetched is not null)
                    throw new InvalidOperationException("Снимок закупок изменился перед публикацией.");
                // A stale local row plan cannot accept even a valid server delta.
                // Reuse the normal full publication path, without advancing cursor.
                scoped = await SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(
                    _connectionString, _scopedBuyNonce!, _contractId, token, displayed: scoped!.Cursor, historyBasis: fullCursor, reviewedRows: reviewedRows);
            }
            if (!CanPublishScopedReload()) return false;
            if (scoped is not null) RequireBuyLaunchContinuation(scoped.Cursor);
            var snapshot = _scopedBuyNonce is null
                ? await Task.Run(() => SqlServerProcurement.ReadBuySnapshotIfChanged(_connectionString, _contractId,
                    cachedRevision, cachedDay, token, publishedCanWrite: cachedCanWrite, captureWriteBaseline: true), token)
                : scoped!.Snapshot;
            if (!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _reloadGeneration || !IsLoaded) return false;
            if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
                throw new InvalidOperationException("Завершите редактирование строки и обновите закупки.");
            if (snapshot is null)
            {
                if (_scopedBuyNonce is not null) throw new InvalidOperationException("Нет снимка S-01.");
                // A midnight rollover during the await invalidates due-date flags.
                // No write is allowed while _revision is empty.
                if (_batchBusy || _needsReloadAfterAttach || cachedDay != DateTime.Today)
                {
                    snapshot = await Task.Run(() => SqlServerProcurement.ReadBuySnapshotIfChanged(
                        _connectionString, _contractId, "", null, token, captureWriteBaseline: true), token);
                    if (!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _reloadGeneration || !IsLoaded) return false;
                    if (snapshot is null) throw new InvalidOperationException("Не получен снимок закупок.");
                    if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
                        throw new InvalidOperationException("Завершите редактирование строки и обновите закупки.");
                }
                else
                {
                    _revision = cachedRevision;
                    _buySnapshotMayReuse = true;
                    if (_categoryRefreshPending) RequestBuyFilter();
                    if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
                    if (!preserveStatus) FooterText.Text = "";
                    return true;
                }
            }
            readTiming?.Dispose();
            var accepted = snapshot;
            using var projectionTiming = StartupTrace.MeasureElapsed("procurement_snapshot_prepare");
            var items = preparedRows ?? await Task.Run(() => PrepareBuyRows(accepted, token), token);
            projectionTiming?.Dispose();
            if (!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _reloadGeneration || !IsLoaded) return false;
            if (accepted.Day != DateTime.Today)
                throw new InvalidOperationException("Дата изменилась во время загрузки. Обновите закупки.");
            if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) || !requiredReadback && HasUnsubmittedBuyDetails())
                throw new InvalidOperationException("Завершите редактирование строки и обновите закупки.");
            // Revalidate after worker projection and before any UI publication.
            // A full reload does not authorize an older/different journal.
            if (!CanPublishScopedReload()) return false;
            if (scoped is not null) RequireBuyLaunchContinuation(scoped.Cursor);
            var scopedContinuation = scoped?.Cursor.IsCompletedContinuationOf(_scopedBuyHistoryCursor) == true;
            var pendingContinuation = pending is null || scopedContinuation &&
                scoped!.Cursor.IsCompletedContinuationOf(pending.Cursor);
            var matches = pending is null || pendingContinuation && RequireScopedBuyReadback(pending, scoped!);
            // The rebind itself can raise selection events. Compare with the
            // original action first; optional reveal must never follow a later choice.
            var revealCreated = pending is { Command.Adapter: SqlServerProcurement.OwnedExtraCreate } &&
                pending.InlineVisit == recoveryVisit && pending.SelectionVersion == _scopedBuySelectionVersion &&
                ReferenceEquals(pending.SelectionAnchor.Item, BuyGrid.CurrentCell.Item) &&
                ReferenceEquals(pending.SelectionAnchor.Column, BuyGrid.CurrentCell.Column);
            var revealState = revealCreated && matches
                ? GridSelectionScope.CaptureState<ProcurementPreviewRow>(BuyGrid, row => row.PositionId) : null;
            using var bindTiming = StartupTrace.Measure("procurement_snapshot_bind");
            _applyingBuySnapshot = true;
            try
            {
                _snapshotCanWrite = _scopedBuyNonce is null && accepted.CanWrite;
                BuyGrid.IsReadOnly = !_snapshotCanWrite;
                if (!CanPublishScopedReload()) return false;
                _allRows = items;
                _buyRowIndex = null;
                _allSystems = accepted.Systems.ToList();
                // WPF selection and collection callbacks can change the visit synchronously.
                RebuildScopeFilters();
                if (!CanPublishScopedReload()) return false;
                UpdateCategoryCounts();
                if (!CanPublishScopedReload()) return false;
                ApplyProcurementFilters();
                if (!CanPublishScopedReload()) return false;
                if (reviewGuard?.Invoke(true) == false) return false;
                _snapshotDay = accepted.Day;
                _revision = accepted.Revision;
                _buyWriteBaseline = accepted.WriteBaseline;
                _buyWriteBaselineRevision = accepted.Revision;
                _buySnapshotMayReuse = _scopedBuyNonce is null;
                _needsReloadAfterAttach = false;
                if (scoped is not null && (!scopedContinuation || scoped.HistoryLost))
                {
                    ClearScopedBuyHistory();
                }
                _scopedBuySnapshot = scoped;
                _lastBuyEditScope = scoped?.ReviewedRows;
                _scopedBuyFullCursor = _scopedBuyHistoryCursor = scoped?.Cursor;
            }
            finally { _applyingBuySnapshot = false; }
            bindTiming?.Dispose();
            if (pending?.Result is not null)
            {
                // Select only the ID proved by this operation in the same
                // authoritative snapshot, not by name or last inserted row.
                if (revealState is not null && scoped?.ConfirmedExtraCreation is { PositionId: long id } &&
                    _allRows.FirstOrDefault(r => r.PositionId == id) is { } created)
                {
                    bool CanRevealCreated() => IsVisible && IsEnabled && pending.Owner.IsActive &&
                        pending.InlineVisit == _controlExportVisibilityGeneration &&
                        ReferenceEquals(pending.Owner, Window.GetWindow(this)) && BuyReadAdmissionCurrent &&
                        ScopedReloadVisitCurrent() && ReferenceEquals(scoped, _scopedBuySnapshot) &&
                        !HasUnsubmittedBuyDetails();
                    TryRevealCreatedBuyRow(created, revealState, CanRevealCreated);
                }
                // Skipping the optional focus change must not postpone the native readback.
                if (!ScopedReloadVisitCurrent() || !ReferenceEquals(scoped, _scopedBuySnapshot)) return false;
                CompleteScopedBuyReadback(pending, pendingContinuation && !scoped!.HistoryLost, matches);
            }
            else if (!preserveStatus)
                FooterText.Text = scoped is null ? "" :
                    scoped.LinkedNoteOriginals.Count > 0 ? "S-01: доступно первое примечание для допущенных позиций без закупки." :
                    scoped.Originals.Count == 0 ? "S-01: просмотр; запись для этого состава ещё не допущена." :
                    "S-01: доступны проверенные поля существующих строк.";
            UpdateScopedBuyGrid();
            if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
            return true;
        }
        catch (Exception) when (!requiredReadback &&
            (token.IsCancellationRequested || generation != _reloadGeneration))
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_ordinaryReloadCancellation, cancellation))
            {
                _ordinaryReloadCancellation = null;
                if (generation == _reloadGeneration && IsLoaded) UpdateScopedBuyGrid();
            }
        }
    }

    private void TryRevealCreatedBuyRow(ProcurementPreviewRow created, GridSelectionScope.CellState expected,
        Func<bool> ownerIsCurrent)
    {
        var source = BuyGrid.ItemsSource;
        bool SelectionCurrent() => ownerIsCurrent() && ReferenceEquals(source, BuyGrid.ItemsSource);
        if (!SelectionCurrent() || !GridSelectionScope.IsCurrentRow(BuyGrid, created)) return;
        // The ordinary rebind restores logical row/column keys, not object references.
        // If that choice changed (even to empty), leave it alone.
        var restored = GridSelectionScope.CaptureState<ProcurementPreviewRow>(BuyGrid, row => row.PositionId);
        if (restored.CurrentId != expected.CurrentId || !ReferenceEquals(restored.Column, expected.Column) ||
            !restored.Cells.ToHashSet().SetEquals(expected.Cells)) return;
        var columns = BuyGrid.Columns.Where(column => column.Visibility == Visibility.Visible).ToArray();
        if (columns.Length == 0) return;
        // Reuse the same non-committing, reentrancy-safe fence as ordinary cell restoration.
        GridSelectionScope.RestoreKeyedCellsAndCurrent(BuyGrid, new[] { created },
            columns.Select(column => (created.PositionId, column)).ToArray(), row => row.PositionId,
            current: null, isCurrent: SelectionCurrent);
        if (SelectionCurrent() && GridSelectionScope.IsCurrentRow(BuyGrid, created) &&
            BuyGrid.SelectedCells.Count == columns.Length &&
            BuyGrid.SelectedCells.All(cell => ReferenceEquals(cell.Item, created) && columns.Contains(cell.Column)))
            BuyGrid.ScrollIntoView(created);
    }

    private bool TryPrepareBuyFeedReplacements(SqlServerProcurement.ScopedBuyDelta delta,
        out List<(int Index, ProcurementPreviewRow Row)> replacements)
    {
        if (delta.Rows.Count != 0)
            return TryPrepareBuyReplacements(delta.Rows, delta.Rows.Count, out replacements);
        // No affected rows: don't allocate or scan the row index.
        replacements = new();
        return true;
    }

    // Only plain, unbound rows are created on the worker. All collection
    // views, control state and publication remain on the Dispatcher.
    private static List<ProcurementPreviewRow> PrepareBuyRows(
        SqlServerProcurement.BuySnapshot snapshot, CancellationToken token)
    {
        var rows = snapshot.Rows;
        var items = new List<ProcurementPreviewRow>(rows.Count);
        var originalIndex = 0;
        var number = 1;
        var systemNumbers = new Dictionary<long, string>();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            // Python procurement omits purely work rows from buying and warehouse views.
            if (row.Work) continue;
            if (!systemNumbers.ContainsKey(row.SystemId))
                systemNumbers[row.SystemId] = row.SystemName == "Без системы" ? "" : (number++).ToString(CultureInfo.CurrentCulture);
            var rowNumber = row.ParentPositionId is null && !row.OutOfKp ? (number++).ToString(CultureInfo.CurrentCulture) : "";
            items.Add(BuildBuyPreview(row, rowNumber, systemNumbers[row.SystemId], originalIndex++));
        }
        token.ThrowIfCancellationRequested();
        return items;
    }

    private async Task TryReloadAsync(bool preserveStatus = false, bool allowUnchanged = false,
        bool requiredReadback = true, SqlServerProcurement.ScopedBuyRefresh? prefetched = null,
        List<ProcurementPreviewRow>? preparedRows = null,
        List<(int Index, ProcurementPreviewRow Row)>? preparedReplacements = null)
    {
        try { await ReloadAsync(preserveStatus, allowUnchanged, requiredReadback, prefetched, preparedRows, preparedReplacements); }
        catch (Exception ex) { SetStatus("Ошибка загрузки закупок: " + ex.Message); }
    }

    private SqlWriteFeedCursor? _movementHistoryObservedCursor;
    private ProcurementPreviewRow? _publishedMovementHistoryRow;
    private ProcurementPreviewRow? _buyFeedRetainedHistoryRow;

    private ProcurementPreviewRow? FindRetainableMovementHistory(SqlServerProcurement.ScopedBuyRefresh? refresh) =>
        refresh?.CompleteWindowFrom is { } from && ReferenceEquals(from, _scopedBuySnapshot?.Cursor) &&
        _historyCancellation is null && !_historyNeedsResume && IsLoaded && IsVisible &&
        MovementHistoryExpander?.IsExpanded == true && MovementHistoryGrid?.ItemsSource is not null &&
        _publishedMovementHistoryRow is { } row && ReferenceEquals(row, SelectedHistoryRow()) &&
        refresh.CanRetainMovementHistory(row.PositionId, _movementHistoryObservedCursor) ? row : null;

    private async Task LoadSelectedMovementHistoryAsync()
    {
        if (!BuyReadAdmissionCurrent || _buyCellSession is not null || _pendingScopedBuy is not null || !IsLoaded || !IsVisible || MovementHistoryExpander?.IsExpanded != true ||
            MovementHistoryGrid is null || MovementDetailsText is null) return;
        CancelMovementHistory();
        _historyNeedsResume = false;
        var generation = _historyLoadToken;
        var revision = _revision;
        var scoped = _scopedBuySnapshot;
        var observed = _scopedBuyHistoryCursor;
        var baseline = BuyBaselineAt(revision);
        var row = SelectedHistoryRow();
        using var cancellation = new CancellationTokenSource();
        _historyCancellation = cancellation;
        var token = cancellation.Token;
        bool HistoryVisitCurrent()
        {
            if (!BuyReadAdmissionCurrent || token.IsCancellationRequested || generation != _historyLoadToken ||
                !ReferenceEquals(_historyCancellation, cancellation) || !IsLoaded || !IsVisible ||
                MovementHistoryExpander?.IsExpanded != true || _revision != revision ||
                _buyCellSession is not null || _pendingScopedBuy is not null ||
                !ReferenceEquals(scoped, _scopedBuySnapshot) ||
                !ReferenceEquals(observed, _scopedBuyHistoryCursor)) return false;
            var selected = SelectedHistoryRow();
            return _scopedBuyNonce is null ? selected?.PositionId == row?.PositionId : ReferenceEquals(selected, row);
        }
        try
        {
            // Reserve the visit before any synchronous WPF selection callbacks.
            if (!HistoryVisitCurrent()) return;
            MovementHistoryGrid.ItemsSource = null;
            if (!HistoryVisitCurrent()) return;
            MovementDeleteButton.IsEnabled = false;
            if (!HistoryVisitCurrent()) return;
            MovementEditButton.IsEnabled = false;
            if (!HistoryVisitCurrent()) return;
            if (row is null || (_scopedBuyNonce is null ? string.IsNullOrEmpty(revision) :
                scoped is null || observed is null || !observed.IsCompletedContinuationOf(scoped.Cursor))) return;
            MovementDetailsText.Text = "Загрузка истории из SQL Server…";
            if (!HistoryVisitCurrent()) return;
            // Keyboard/group selection may emit a burst of events. No SQL opens until
            // the target has remained selected for 150 ms. Cancellation also reaches SQL.
            await Task.Delay(150, token);
            if (!HistoryVisitCurrent()) return;
            using var historyTiming = StartupTrace.MeasureElapsed("procurement_history_read");
            IReadOnlyList<SqlServerProcurement.MovementHistoryRow>? rows;
            if (_scopedBuyNonce is { } readNonce)
            {
                var floor = SqlFeedSnapshot.RequireRecoveryBasis(observed, _movementHistoryObservedCursor)!;
                var history = await SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(_connectionString, readNonce, _contractId,
                    row.SnapshotRow ?? throw new InvalidOperationException("Нет исходной строки закупок."), floor, token);
                if (!HistoryVisitCurrent()) return;
                if (!history.Cursor.IsCompletedContinuationOf(floor))
                    throw new SqlWriteDependencyException("История движений устарела. Обновите закупки.");
                // A position history read cannot advance the complete procurement feed.
                _movementHistoryObservedCursor = history.Cursor;
                rows = history.Rows;
            }
            else rows = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult();
                var head = SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult();
                if (string.IsNullOrWhiteSpace(head)) return null;
                if (head != revision)
                {
                    if (baseline is null) return null;
                    var current = SqlServerDatabase.ReadCellWriteBaseline(conn, null, _contractId, token);
                    if (!baseline.MatchesDocument(current) ||
                        SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult() != head)
                        return null;
                }
                var history = SqlServerProcurement.MovementsForPosition(
                    conn, _contractId, row.PositionId, token);
                // Keep the original screen revision. The history is compatible
                // only because the original document was verified unchanged.
                return SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult() == head ? history : null;
            }, token);
            if (!HistoryVisitCurrent()) return;
            if (rows is null)
            {
                MovementDetailsText.Text = "История изменилась. Обновите закупки.";
                return;
            }
            historyTiming?.Dispose();
            _historyRevision = revision;
            MovementHistoryGrid.ItemsSource = rows;
            if (!HistoryVisitCurrent()) return;
            MovementDetailsText.Text =
                $"По КП: {row.Qty} {row.Unit} · пришло {row.Received} · выдано {row.Issued}" +
                $" · записей: {rows.Count}" +
                (row.Flags.Length > 0 ? " · ⚠ " + row.Flags : "");
            if (!HistoryVisitCurrent()) return;
            if (scoped is not null) _publishedMovementHistoryRow = row;
            UpdateHistoryButtons();
            if (!HistoryVisitCurrent()) return;
        }
        catch (Exception ex)
        {
            if (!HistoryVisitCurrent()) return;
            _historyRevision = "";
            UpdateHistoryButtons();
            if (!HistoryVisitCurrent()) return;
            MovementDetailsText.Text = "Не удалось прочитать историю: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_historyCancellation, cancellation)) _historyCancellation = null;
        }
    }

}
