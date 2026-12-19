using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task<SqlWritePreparedCommand> PrepareScopedSummaryMarkupHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous, SqlFinancialGraphCommand markup,
        Guid operation, Action<Func<bool>> handoffOwner)
    {
        var basis = _scopedSummaryFinancial;
        var displayed = _scopedSummaryCursor;
        var observed = _summaryFeedObserved;
        var owner = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var session = _scopedSession;
        var window = Window.GetWindow(this);
        var estimate = _estimate;
        var data = _costSummaryData;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var stack = undo ? _scopedUndo : _scopedRedo;
        bool Current() => nonce is not null && _scopedReadNonce == nonce &&
            _sqlConnectionString == connection && _contractId == contract && _scopedSession == session &&
            _visibleEstimateMode == "summary" && SummaryPanel.IsVisible &&
            visit == _summaryFeedVisit && load == _summaryLoadVersion && ReferenceEquals(data, _costSummaryData) &&
            ReferenceEquals(basis, _scopedSummaryFinancial) && ReferenceEquals(displayed, _scopedSummaryCursor) &&
            ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(owner, _scopedCursor) &&
            FinancialBasisCurrent(basis, displayed) &&
            _summaryFeedObserved?.IsCompletedContinuationOf(displayed) == true &&
            _scopedFeedKinds?.Contains(markup.Kind) == true &&
            _summaryFeedKinds?.Contains(markup.Kind) == true &&
            !_detached && IsLoaded && IsVisible && IsEnabled && window is not null &&
            ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(estimate, _estimate) &&
            !_serverConflict && _publishedEstimateRevision == _serverRevision &&
            stack.Count != 0 && ReferenceEquals(stack[^1].Command, previous.Command) &&
            ReferenceEquals(stack[^1].Result, previous.Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && SummaryPriceHistoryPublished;

        if (nonce is null || displayed is null || basis is null || !Current())
            throw new SqlWriteDependencyException("Обновите Сводную перед отменой или повтором наценки.");

        var floor = SqlFeedSnapshot.RequireRecoveryBasis(displayed, observed) ?? displayed;
        var prepared = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token,
                displayed: floor, retainedDisplayed: displayed);
            if (checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(floor) ||
                !checkpoint.EnabledKinds.Contains(markup.Kind))
                throw new SqlWriteDependencyException("Изменилось поколение истории наценки Сводной.");
            var fresh = markup.ReadSummaryMarkupHistoryBasis(conn, tx, nonce);
            // Do not incorporate a peer change the user has not seen yet.
            if (fresh.Original.Identity != basis.Original.Identity || fresh.Original.FixtureNonce != basis.Original.FixtureNonce ||
                !SqlLinkedFinancialGraph.Same(basis.Original.Graph, fresh.Original.Graph))
                throw new SqlWriteDependencyException("Данные изменились. Обновите Сводную и повторите отмену или повтор.");
            token.ThrowIfCancellationRequested();
            var inverse = markup.CreateSummaryMarkupHistoryInverse(session, previous.Result, operation, fresh);
            return SqlWriteExecutor.Prepare(inverse.Intent, inverse);
        }, CancellationToken.None);

        if (!ScopedHistoryReady(undo) || !Current())
            throw new SqlWriteDependencyException("Сводная или история изменились во время подготовки.");
        // The existing handoff can run synchronous status callbacks. Pass
        // this owner to its existing last check before the FIFO is reserved.
        handoffOwner(Current);
        return prepared;
    }
}
