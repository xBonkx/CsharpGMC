using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private SqlWriteFeedCursor? _scopedActFeedCursor;
    private IReadOnlySet<string>? _scopedActFeedKinds;
    private DispatcherTimer? _scopedActPollTimer;
    private CancellationTokenSource? _scopedActPollCancellation;

    private void UpdateScopedActPolling()
    {
        if (_scopedReadNonce is null || !IsLoaded || !IsVisible)
        {
            StopScopedActPolling();
            return;
        }
        if (_scopedActPollTimer is null)
        {
            _scopedActPollTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(10)
            };
            _scopedActPollTimer.Tick += async (_, _) => await PollScopedActFromFeedAsync();
        }
        _scopedActPollTimer.Start();
    }

    private void StopScopedActPolling()
    {
        _scopedActPollTimer?.Stop();
        _scopedActPollCancellation?.Cancel();
    }

    private bool CanPollScopedAct() =>
        _scopedReadNonce is not null && _contractId > 0 && IsLoaded && IsVisible && IsEnabled &&
        Window.GetWindow(this) is { IsActive: true } && !_building && !_actLoadRequired &&
        _actLoadCancellation is null && !_resumeActId.HasValue && !HasCacheActivity &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        Mouse.LeftButton == MouseButtonState.Released && !ActGrid.IsMouseCaptureWithin &&
        !(IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox);

    private async Task PollScopedActFromFeedAsync()
    {
        if (_scopedActPollCancellation is not null || !CanPollScopedAct()) return;
        using var cancellation = new CancellationTokenSource();
        _scopedActPollCancellation = cancellation;
        var token = cancellation.Token;
        var nonce = _scopedReadNonce!;
        var connection = _connectionString;
        var contract = _contractId;
        var id = _actId;
        var generation = _actLoadGeneration;
        var attachment = _exportAttachmentGeneration;
        var displayed = ScopedReadCursor;
        var history = _scopedHistoryCursor;
        var historyReadback = ScopedHistoryReadbackFor(id);
        var retained = displayed ?? history;
        var observed = _scopedActFeedCursor;
        var launch = _scopedActLaunchCursor;
        var editable = _scopedEditable;
        var expectedAgreementId = _scopedActAgreementId;
        var linked = _ownedLinkedAct;
        bool Current() => !token.IsCancellationRequested && CanPollScopedAct() &&
            generation == _actLoadGeneration && attachment == _exportAttachmentGeneration &&
            nonce == _scopedReadNonce && connection == _connectionString && contract == _contractId &&
            id == _actId && ReferenceEquals(displayed, ScopedReadCursor) &&
            ReferenceEquals(history, _scopedHistoryCursor) && ReferenceEquals(historyReadback, ScopedHistoryReadbackFor(id)) &&
            ReferenceEquals(observed, _scopedActFeedCursor) && ReferenceEquals(launch, _scopedActLaunchCursor) &&
            editable == _scopedEditable && expectedAgreementId == _scopedActAgreementId &&
            ReferenceEquals(linked, _ownedLinkedAct);
        try
        {
            var canReuse = historyReadback is null && !_loadFailed && displayed is not null && _publishedActId == id;
            var loaded = await ReadOwnedActSnapshotAsync(connection, nonce, contract, id, id > 0,
                editable, token, probeCursor: canReuse ? observed ?? displayed : null,
                probeKinds: canReuse ? _scopedActFeedKinds : null, linked: linked,
                ownerCursor: observed ?? displayed ?? launch, requiredDisplayed: retained, launchCursor: launch,
                requireLinkedReportProof: linked?.ExpectedReportLines is not null && _publishedActId == 0,
                confirmedReadback: historyReadback, expectedAgreementId: expectedAgreementId);
            if (!Current()) return;
            if (loaded.ScopedAgreementId != expectedAgreementId)
                throw new SqlWriteDependencyException("Не подтверждена юридическая принадлежность КС-2.");
            if (loaded.ReusePublished)
            {
                if (loaded.ScopedCursor is not { IsPartial:false } next ||
                    !next.IsCompletedContinuationOf(observed ?? displayed))
                    throw new SqlWriteDependencyException("Изменилось поколение журнала КС-2.");
                _scopedActFeedCursor = next;
                return;
            }
            // The SQL read is complete before we take the ordinary publication
            // gate. A stale selection or pending draft cannot use this result.
            await ReloadAsync(id, reuseList: false, requiredReadback: false, prefetched: loaded);
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            // Keep the displayed act and recovery text, but revoke its write
            // admission. The next clean tick will attempt a fresh bootstrap.
            ScopedReadCursor = null;
            _scopedInputs = null;
            _scopedCreationEnabled = false;
            _loadFailed = true;
            _contractLocked = true;
            ApplyScopedInputAccess();
            SetStatus("Не удалось проверить изменения КС-2: " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_scopedActPollCancellation, cancellation))
                _scopedActPollCancellation = null;
        }
    }
}
