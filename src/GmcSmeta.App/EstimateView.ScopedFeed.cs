using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A no-change feed observation advances a separate watermark, not the
    // immutable displayed baseline referenced by menus, receipts and FIFO.
    private SqlWriteFeedCursor? _scopedFeedCursor;
    private IReadOnlySet<string>? _scopedFeedKinds;
    private SqlWriteFeedCursor? _summaryFeedBasis;
    private SqlWriteFeedCursor? _summaryFeedObserved;
    private IReadOnlySet<string>? _summaryFeedKinds;
    private DispatcherTimer? _scopedEstimatePollTimer;
    private long _nextIdleFeedCheck;
    private long _fastFeedChecksUntil;
    private (string Mode, long? Version)? _lastFeedDisplay;
    private CancellationTokenSource? _scopedEstimatePollCancellation;
    private TaskCompletionSource? _scopedEstimatePollDrained;
    private FrameworkElement? _scopedEstimatePollOwner;
    private long _scopedEstimateVisit;

    private void InitializeScopedEstimateFeed()
    {
        if (_scopedReadNonce is null) return;
        _scopedEstimatePollTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            // A peer can commit just after a tick. Bound the wait for the next
            // opportunity on the active tab. Busy readers and live edits still
            // skip the tick, without queuing a backlog or interrupting input.
            Interval = TimeSpan.FromSeconds(2)
        };
        _scopedEstimatePollTimer.Tick += PollScopedEstimateAsync;
        Loaded += (_, _) => UpdateScopedEstimatePolling();
        Unloaded += (_, _) =>
        {
            ++_scopedEstimateVisit;
            ClearScopedEstimatePricePreviews();
            ClearMaterialsSalePreviews();
            ClearCostTabIdentityPreviewForTab();
            StopScopedEstimatePolling();
        };
        EstimateTablePanel.IsVisibleChanged += (_, _) =>
        {
            ++_scopedEstimateVisit;
            if (!RetainingAcceptedCellTab) ClearScopedEstimatePricePreviews();
            UpdateScopedEstimatePolling();
        };
        SummaryPanel.IsVisibleChanged += (_, _) =>
        {
            ++_summaryFeedVisit;
            if (!RetainingAcceptedCellTab && !SummaryPanel.IsVisible) ClearCostTabIdentityPreviewForTab(materials: false);
            UpdateScopedEstimatePolling();
        };
        MaterialsPanel.IsVisibleChanged += (_, _) =>
        {
            ++_materialsFeedVisit;
            if (!RetainingAcceptedCellTab)
            {
                ClearMaterialsSalePreviews();
                if (!MaterialsPanel.IsVisible) ClearCostTabIdentityPreviewForTab(materials: true);
            }
            UpdateScopedEstimatePolling();
        };
        TotalsPanel.IsVisibleChanged += (_, _) =>
        {
            ++_totalsFeedVisit;
            if (TotalsPanel.IsVisible && RetainingAcceptedCellTab && _totalsPendingDisplay is { } held && CanRetainTotalsDisplay(held))
                held.Visit = _totalsFeedVisit; // carry the display only; never carry editor admission across visits
            UpdateScopedEstimatePolling();
        };
    }

    private void UpdateScopedEstimatePolling()
    {
        // A foreground tab replacement may leave the timer running.
        // Retire only the previous feed owner, not current foreground loads.
        if (_scopedEstimatePollOwner is { IsVisible: false })
            _scopedEstimatePollCancellation?.Cancel();
        if (IsLoaded && IsVisible && (EstimateTablePanel.IsVisible || SummaryPanel.IsVisible || MaterialsPanel.IsVisible || TotalsPanel.IsVisible))
            _scopedEstimatePollTimer?.Start();
        else StopScopedEstimatePolling();
    }

    private void StopScopedEstimatePolling()
    {
        _scopedEstimatePollTimer?.Stop();
        _scopedEstimatePollCancellation?.Cancel();
        _nextIdleFeedCheck = _fastFeedChecksUntil = 0;
        _lastFeedDisplay = null;
    }

    private void BeginScopedEstimatePoll(FrameworkElement owner, CancellationTokenSource cancellation)
    {
        // Only a reader that actually started spends the idle interval.
        // A tick refused by an editor or a pending write stays due.
        _nextIdleFeedCheck = Environment.TickCount64 + 10_000;
        _scopedEstimatePollOwner = owner;
        _scopedEstimatePollDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _scopedEstimatePollCancellation = cancellation;
    }

    private void EndScopedEstimatePoll(CancellationTokenSource cancellation)
    {
        if (!ReferenceEquals(_scopedEstimatePollCancellation, cancellation)) return;
        var drained = _scopedEstimatePollDrained!;
        _scopedEstimatePollDrained = null;
        _scopedEstimatePollCancellation = null;
        _scopedEstimatePollOwner = null;
        drained.SetResult();
    }

    private async Task RunForegroundScopedCostProbeAsync(FrameworkElement panel, Func<bool> current, Func<Task> poll)
    {
        // During rapid tab switches the old poll is cancelled, but still
        // owns the slot until its Snapshot and worker dispose. Keep the warm
        // route instead of starting a full projection beside that reader.
        while (_scopedEstimatePollCancellation is { } active)
        {
            if (!current()) return;
            var drained = _scopedEstimatePollDrained!;
            if (!active.IsCancellationRequested)
            {
                if (ReferenceEquals(_scopedEstimatePollOwner, panel) ||
                    _scopedEstimatePollOwner is not { IsVisible: false }) return;
                active.Cancel();
            }
            await drained.Task;
        }
        if (current()) await poll();
    }

    private bool CanPollScopedEstimate() => CanReadSettledEstimate && ScopedEstimateFeedContextCurrent();

    // A postponed copyable report still prevents leaving (CanTransferDocument),
    // not reading peer edits. Every foreground table uses this same read-only
    // recovery proof; never acknowledge the report or authorize a writer here.
    private bool ScopedPeerRecoveryReadReady() =>
        !_cellRecoveryDialogOpen &&
        (!HasCellRecovery || (_isKp && !_doc.IsStage && !_doc.StageRest && !_inlineStagesOn &&
            !HasScopedCloseBarrier && _cellRecovery.ReportVersion == _lastPresentedCellRecovery &&
            !_cellRecovery.Snapshot().Any(f=>f.UnknownCommit)));

    // Also used during reload: CanTransferDocument is false while this read owns the gate.
    private bool ScopedEstimateFeedContextCurrent() =>
        _scopedReadNonce is not null && IsLoaded && IsVisible && IsEnabled && !_detached &&
        ScopedPeerRecoveryReadReady() &&
        EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" &&
        (!_inlineStagesOn || (!_inlineStagesLoading && !_inlineStageCommandBusy &&
            _stageEditSession is null && !_stageReadbackRequired)) &&
        Window.GetWindow(this) is { IsActive: true } && !_serverConflict &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal && Mouse.LeftButton == MouseButtonState.Released &&
        !_reloadTimer.IsEnabled && !_reloadAfterAttach &&
        !_searchPending && !_estimateSearchRequest.IsPending &&
        !DraftDeleteConfirmationOpen && _stageCellConfirmation is null &&
        _focusAfterReload is null && _focusSystemAfterReload is null &&
        !_editAfterReload && _positionFromSearch is null &&
        !(Keyboard.FocusedElement is TextBox input && IsInside(input, this));

    // A cost-tab publication is authoritative for that table, not a new
    // estimate parent. On actual retention expiry carry the confirmed floor
    // into the existing deferred full read; never repaint/settle another
    // editor, replay a receipt or turn a fresh read into a local Undo step.
    private void RequestExpiredParentReadback(SqlWriteFeedCursor? owner,SqlWriteFeedCursor current,long minimum)
    {
        if(owner is null || !ReferenceEquals(owner,_scopedCursor) ||
            !SqlFeedSnapshot.IsExpiredDisplayedHistory(current,owner,minimum))return;
        if(_scopedFeedCursor is {} observed && !observed.IsCompletedContinuationOf(owner))return;
        // Defensive against a synchronous edit/write appearing during bind.
        // Keep its existing draft and receipt owner; the queued full read
        // can only start after their ordinary gates relinquish the editor.
        if(HasActiveEstimateEdit() || HasActiveCostGridEdit() || _scopedWritePending || _scopedCellBurst is not null ||
            _scopedUnresolved is not null || Volatile.Read(ref _pendingWrites)!=0)
        {
            RequestRefresh();
            return;
        }
        if(_scopedFeedCursor is null || current.IsCompletedContinuationOf(_scopedFeedCursor))_scopedFeedCursor=current;
        ClearScopedEstimateHistory();
        _publishedEstimateRevision=""; // close stale parent and sibling writer admission immediately
        RequestRefresh(); // the existing gate defers for any active grid edit, writer or read
    }

    private async void PollScopedEstimateAsync(object? sender, EventArgs e)
    {
        if (_scopedEstimatePollCancellation is not null) return;
        if (Window.GetWindow(this) is not { IsActive: true })
        {
            _lastFeedDisplay = null;
            return;
        }
        // Check more often just after opening, returning to a tab or
        // displaying a new version. Advancing only the journal watermark
        // must not keep an unchanged page polling every two seconds.
        var displayedCursor = _visibleEstimateMode switch
        {
            "summary" => _scopedSummaryCursor,
            "materials" => _scopedMaterialsCursor,
            "totals" => _totalsPublishedCursor,
            _ => _scopedCursor
        };
        var now = Environment.TickCount64;
        var display = (_visibleEstimateMode, displayedCursor?.Version);
        if (_lastFeedDisplay != display)
        {
            _fastFeedChecksUntil = now + 6_000;
            _lastFeedDisplay = display;
        }
        if (now >= _fastFeedChecksUntil && now < _nextIdleFeedCheck) return;
        if (_visibleEstimateMode == "summary")
        {
            await PollScopedSummaryAsync();
            return;
        }
        if (_visibleEstimateMode == "materials")
        {
            await PollScopedMaterialsAsync();
            return;
        }
        if (_visibleEstimateMode == "totals")
        {
            await PollScopedTotalsAsync();
            return;
        }
        if (!CanPollScopedEstimate() || _scopedReadNonce is not { } nonce ||
            _estimate is not { } document || _scopedCursor is not { IsPartial: false } displayed) return;
        using var cancellation = new CancellationTokenSource();
        BeginScopedEstimatePoll(EstimateTablePanel, cancellation);
        var token = cancellation.Token;
        var observed = _scopedFeedCursor;
        var attachFloor = _scopedAttachFloor;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var publishedRevision = _publishedEstimateRevision;
        var stagesOn = _inlineStagesOn;
        var stageVersion = _inlineStagesVersion;
        var stages = _inlineStagesData;
        var stageObserved = _scopedStageObservedCursor;
        bool Current() => !token.IsCancellationRequested && CanPollScopedEstimate() &&
            visit == _scopedEstimateVisit &&
            _scopedReadNonce == nonce && _scopedSession == owner && _sqlConnectionString == connection &&
            _contractId == contract && ReferenceEquals(document, _estimate) && ReferenceEquals(displayed, _scopedCursor) &&
            ReferenceEquals(attachFloor, _scopedAttachFloor) &&
            ReferenceEquals(observed, _scopedFeedCursor) && _publishedEstimateRevision == publishedRevision &&
            stagesOn == _inlineStagesOn && stageVersion == _inlineStagesVersion &&
            ReferenceEquals(stages, _inlineStagesData) && ReferenceEquals(stageObserved, _scopedStageObservedCursor);
        try
        {
            var stageSnapshotSettled = !stagesOn ||
                (stages is not null && stages.Revision == publishedRevision &&
                    stages.ScopedCursor?.IsCompletedContinuationOf(displayed) == true);
            var canReuse = stageSnapshotSettled && CanReusePublishedEstimate(publishedRevision, allowInlineStages: stagesOn);
            // Both the complete feed and the fallback projection are read
            // under the same owned Snapshot, while the editor remains usable.
            var loaded = await ReadOwnedEstimateSnapshotAsync(nonce, token,
                canReuse ? observed ?? displayed : null, canReuse ? _scopedFeedKinds : null, publishedRevision,
                requiredDisplayed: displayed, requiredObserved: observed, attachFloor: attachFloor);
            if (!Current()) return;
            if (loaded.ScopedCursor is not { IsPartial: false } cursor ||
                !cursor.IsCompletedContinuationOf(displayed) ||
                (observed is not null && !cursor.IsCompletedContinuationOf(observed)) ||
                (stageObserved is not null && !cursor.IsCompletedContinuationOf(stageObserved)))
                throw new SqlWriteDependencyException("Изменилось поколение истории S-01.");
            if (loaded.Estimate is null)
            {
                _scopedFeedCursor = cursor;
                return;
            }
            // No second SQL read. Existing reload generation and publication
            // rules remain authoritative and protect the live editing state.
            await ReloadDocumentAsync(prefetchedScoped: loaded, prefetchedCancellation: token);
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            _publishedEstimateRevision = "";
            SetStatus("Не удалось проверить изменения сметы: " + ex.Message, true);
            UpdateUndoButtons();
        }
        finally
        {
            EndScopedEstimatePoll(cancellation);
        }
    }
}
