using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanPollScopedSummary() =>
        _scopedReadNonce is not null && IsLoaded && IsVisible && IsEnabled && !_detached &&
        SummaryPanel.IsVisible && _visibleEstimateMode == "summary" &&
        Window.GetWindow(this) is { IsActive: true } && !_reloadAfterAttach &&
        !_reloadTimer.IsEnabled && CanTransferDocument && SummarySnapshotReady &&
        !HasGridEdit(SummaryGrid) && !(Keyboard.FocusedElement is TextBox input && IsInside(input, this));

    private async Task PollScopedSummaryAsync()
    {
        if (!CanPollScopedSummary() || _scopedSummaryCursor is not { IsPartial: false } displayed ||
            _scopedCursor is not { IsPartial: false } owner || _scopedReadNonce is not { } nonce)
            return;
        using var cancellation = new CancellationTokenSource();
        _scopedEstimatePollCancellation = cancellation;
        var token = cancellation.Token;
        var connection = _sqlConnectionString;
        var version = _summaryLoadVersion;
        var contract = _contractId;
        bool OwnerCurrent() => !token.IsCancellationRequested && CanPollScopedSummary() &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            ReferenceEquals(owner, _scopedCursor);
        bool OriginalCurrent() => OwnerCurrent() && _summaryLoadVersion == version &&
            ReferenceEquals(displayed, _scopedSummaryCursor);
        try
        {
            var sameBasis = ReferenceEquals(_summaryFeedBasis, displayed);
            var observed = sameBasis ? _summaryFeedObserved ?? displayed : displayed;
            var kinds = sameBasis ? _summaryFeedKinds : null;
            var checkpoint = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                    probeCursor: observed, probeKinds: kinds), token);
            if (!OriginalCurrent()) return;
            if (!checkpoint.Cursor.IsCompletedContinuationOf(owner))
            {
                _summaryRevision = "";
                SetStatus("Изменилось поколение S-01. Повторно откройте документ для обновления сводной.", true);
                return;
            }
            if (checkpoint.Unchanged)
            {
                _summaryFeedBasis = displayed;
                _summaryFeedObserved = checkpoint.Cursor;
                _summaryFeedKinds = checkpoint.EnabledKinds;
                return;
            }

            // Missing/evicted history or a changed complete window must force
            // the normal authoritative Snapshot, never merge a guessed delta.
            await LoadCostSummaryAsync(force: true);
            if (OwnerCurrent() && _summaryLoadVersion == version + 1 &&
                _scopedSummaryCursor is { } refreshed && !ReferenceEquals(refreshed, displayed) &&
                refreshed.IsCompletedContinuationOf(checkpoint.Cursor))
            {
                _summaryFeedBasis = refreshed;
                _summaryFeedObserved = refreshed;
                _summaryFeedKinds = checkpoint.EnabledKinds;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (OriginalCurrent())
                SetStatus("Сводная: не удалось проверить изменения — " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_scopedEstimatePollCancellation, cancellation))
                _scopedEstimatePollCancellation = null;
        }
    }
}
