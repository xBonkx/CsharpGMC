using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record StageCellEdit(long StageId, SqlServerStages.StageTableRow Before,
        StageQuantityPreview.Change Change, CellEditRecoveryLedger.Attempt Recovery,
        IReadOnlyList<EstimateRow>? SourceGraph);

    // Dispatcher-owned, separate from the authoritative stage snapshot.
    // One ordered document reservation covers the entire accepted burst.
    private sealed class StageEditSession(InlineStagesSnapshot snapshot, string? nonce, EstimateDocument? document)
    {
        public InlineStagesSnapshot Snapshot { get; } = snapshot;
        public string? Nonce { get; } = nonce;
        public EstimateDocument? Document { get; } = document;
        public string Revision { get; set; } = snapshot.Revision;
        public CellWriteBaseline? WriteBaseline { get; set; } = snapshot.WriteBaseline;
        public Dictionary<int, SqlServerStages.StageTableRow> Rows { get; } = new();
        public Queue<StageCellEdit> Waiting { get; } = new();
        public int[] Counts { get; } = snapshot.Metrics.AssignedCounts.ToArray();
        public decimal[] Amounts { get; } = snapshot.AllocationAmounts.ToArray();
        public int Unassigned { get; set; } = snapshot.Metrics.UnassignedCount;
        public int Overrun { get; set; } = snapshot.Metrics.OverrunCount;
        public decimal RemainingAmount { get; set; } = snapshot.Metrics.RemainingAmount;
        public int Accepted { get; set; }
        public bool Running { get; set; }
        public bool Stopped { get; set; }
    }

    private StageEditSession? _stageEditSession;
    private bool _stageReadbackRequired;
    private TaskCompletionSource<bool>? _stageCellConfirmation;
    private const int MaxStageCellEdits = 10_000;

    private bool TryGetInlineStageDisplayRow(int id, out SqlServerStages.StageTableRow row)
    {
        if (_stageEditSession is { } session && session.Rows.TryGetValue(id, out row!)) return true;
        if (_inlineStagesData is { } data && data.Rows.TryGetValue(id, out row!)) return true;
        row = null!;
        return false;
    }

    private bool StageCellContextCurrent(StageEditSession session) =>
        ReferenceEquals(_stageEditSession, session) &&
        ReferenceEquals(_inlineStagesData, session.Snapshot) &&
        (session.Nonce is { } nonce
            ? _scopedReadNonce == nonce && IsLoaded && IsVisible && IsEnabled && !_detached &&
                _estimate is { Locked: false } && ReferenceEquals(session.Document, _estimate) &&
                session.Snapshot.ScopedCursor is { } cursor && cursor.IsCompletedContinuationOf(_scopedCursor) &&
                _scopedUnresolved is null && _scopedQueue?.Blocked != true
            : _scopedReadNonce is null && ActiveEstimateDeleteWriter()) &&
        _visibleEstimateMode == "estimate" &&
        _inlineStagesOn && !_inlineStagesLoading && !_inlineStageCommandBusy &&
        !_serverConflict && !_cellSaveQueue.Blocked && _saveError is null &&
        InlineStageParentEditable(session.Snapshot) && !session.Stopped &&
        !string.IsNullOrWhiteSpace(session.Revision) && session.Revision == _serverRevision &&
        _cellSaveQueue.PendingCount == 0 &&
        Volatile.Read(ref _pendingWrites) == (session.Running ? 1 : 0);

    private bool StageCellInputAllowed =>
        !_refreshing && _reloadCancellation is null && _stageCellConfirmation is null &&
        (_stageEditSession is { } session
            ? StageCellContextCurrent(session) && session.Accepted <
                (session.Nonce is null ? MaxStageCellEdits : SqlWriteQueueMode.MaxPendingCommands)
            : !_stageReadbackRequired && BulkStageAllowed);

    private async Task WaitForStageCellConfirmationAsync()
    {
        while (_stageCellConfirmation is { } confirmation)
            await confirmation.Task;
    }

    // The authoritative estimate is already ordered root then components.
    // Retain only references to this touched graph, not another full snapshot.
    private IReadOnlyList<EstimateRow>? FreezeStageSourceGraph(EditableEstimateRow selected)
    {
        using var trace = StartupTrace.MeasureElapsed("stage_inline_source_graph");
        if (_estimate is not { } estimate) return null;
        var index = selected.Source.SortKey;
        if (index < 0 || index >= estimate.Rows.Count) return null;
        var root = estimate.Rows[index];
        if (root.IsSystem || root.IsSub || root.OutOfKp || root != selected.Source ||
            root.ParentPositionId is not null) return null;
        var result = new List<EstimateRow> { root };
        for (var i = index + 1; i < estimate.Rows.Count; i++)
        {
            var child = estimate.Rows[i];
            if (child.IsSystem || child.ParentPositionId != root.Id) break;
            if (child.SystemId != root.SystemId) return null;
            if (!child.OutOfKp) result.Add(child);
        }
        return result.AsReadOnly();
    }

    private bool AcceptStageCell(InlineStagesSnapshot snapshot, EditableEstimateRow row,
        int index, SqlServerStages.StageTableRow before, StageQuantityPreview.Change change, string input,
        IReadOnlyList<EstimateRow>? graph)
    {
        using var trace = StartupTrace.MeasureElapsed("stage_inline_accept_cell");
        if (_scopedReadNonce is not null && graph is null)
        {
            SetStatus("Исходная позиция изменилась. Обновите распределение.", true);
            return false;
        }
        using var enqueueTrace = StartupTrace.MeasureElapsed("stage_inline_queue_prepare");
        var session = _stageEditSession ?? new StageEditSession(snapshot, _scopedReadNonce, _estimate);
        var stage = snapshot.Stages[index];
        // Freeze original input and predecessor quantity/rest. Do not derive
        // expected values from a later snapshot or from formatted strings.
        var recovery = _cellRecovery.Begin(new long[] { change.Row.SrcId },
            $"stage_qty:{stage.Id}", input, $"{change.Row.Name} · этап «{ShortStageName(stage.Name)}»");
        var edit = new StageCellEdit(stage.Id, before, change, recovery, graph);
        var start = !session.Running;
        var reservation = start && session.Nonce is null ? _writeLock.Reserve() : null;
        if (start)
        {
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            Interlocked.Increment(ref _pendingWrites);
            InvalidateSparseReadback();
            session.Running = true;
            if (session.Nonce is not null) _scopedWritePending = true;
        }
        _stageEditSession = session;
        _stageReadbackRequired = true;
        session.Waiting.Enqueue(edit);
        session.Accepted++;
        enqueueTrace?.Dispose();
        try
        {
            using var rowTrace = StartupTrace.MeasureElapsed("stage_inline_publish_row");
            var next = change.Row;
            var old = change.PreviousQuantity;
            var quantity = next.PerStage[index];
            var oldRest = change.PreviousRest;
            static int Flag(bool value) => value ? 1 : 0;
            var eps = StageAllocationPresentation.Epsilon;
            session.Counts[index] += Flag(quantity > eps) - Flag(old > eps);
            session.Unassigned += Flag(Math.Abs(next.Rest) > eps) - Flag(Math.Abs(oldRest) > eps);
            session.Overrun += Flag(next.Rest < -eps) - Flag(oldRest < -eps);
            session.Amounts[index] += (quantity - old) * next.Price;
            session.RemainingAmount += (Math.Max(next.Rest, 0m) - Math.Max(oldRest, 0m)) * next.Price;
            session.Rows[row.Id] = next;
            row.PublishStagePresentation(_inlineStagesVersion,
                StageAllocationPresentation.CellLabels(next.PerStage, next.Rest, index,
                    row.HasStagePresentation(_inlineStagesVersion) ? row.StageDisplay : null), next.Rest < -eps);
            rowTrace?.Dispose();
            // No grid reset during cell commit. Explicit filters and the final
            // readback use projected membership; grouped rows are updated in place.
            using (StartupTrace.MeasureElapsed("stage_inline_publish_groups"))
                if (_temporaryGroupMode != EstimateViewProjection.DocumentOrder)
                    foreach (var group in EstimateGrid.Items.OfType<EditableEstimateRow>()
                        .Where(r => r.IsGroup && r.GroupMemberIds.Contains((long)row.Id)))
                        PublishAcceptedStageGroup(group, session, index, change);
            using (StartupTrace.MeasureElapsed("stage_inline_publish_cards"))
                PublishStageEditCards(session, index);
            if (start)
            {
                RefreshInlineStagesSelectionButtons();
                using (StartupTrace.MeasureElapsed("stage_inline_undo_buttons"))
                    UpdateUndoButtons();
            }
            SetStatus($"Этапы · принято правок: {session.Accepted} · сохранение…", false);
        }
        catch (Exception ex)
        {
            session.Stopped = true;
            _serverConflict = true;
            _saveError ??= "Не удалось показать распределение: " + ex.Message;
        }
        if (start)
        {
            if (session.Nonce is not null) _ = DrainScopedStageCellsAsync(session);
            else _ = DrainStageCellsAsync(session, reservation!);
        }
        return true;
    }

    private async Task DrainStageCellsAsync(StageEditSession session, OrderedWriteGate.Ticket reservation)
    {
        var acquired = false;
        StageCellEdit? active = null;
        var dispatched = false;
        try
        {
            // Let the WPF commit unwind without an artificial wait. Each
            // stage cell already uses its own SQL transaction and FIFO ticket.
            await Task.Yield();
            await _writeLock.WaitReservedAsync(reservation);
            acquired = true;
            while (session.Waiting.Count > 0)
            {
                await WaitForStageCellConfirmationAsync();
                if (!StageCellContextCurrent(session))
                    throw new InvalidOperationException("Распределение изменилось; оставшиеся правки не отправлены.");
                active = session.Waiting.Dequeue();
                var command = active;
                var revision = session.Revision;
                var baseline = session.WriteBaseline;
                dispatched = true;
                var result = await Task.Run(() => SqlServerStages.SetStageQty(
                    _sqlConnectionString, command.StageId, command.Change.Row.SrcId,
                    command.Change.Quantity, revision, command.Change.PreviousQuantity,
                    command.Change.PreviousRest, command.Change.Formula, baseline));
                dispatched = false; // a negative receipt is definite, not unknown COMMIT
                if (!result.Saved)
                    throw new InvalidOperationException(result.Error ?? "SQL Server отклонил объём этапа.");
                if (string.IsNullOrWhiteSpace(result.Revision))
                {
                    dispatched = true;
                    throw new InvalidOperationException("SQL Server не подтвердил ревизию этапа.");
                }
                session.Revision = _serverRevision = result.Revision;
                session.WriteBaseline = result.CellBaseline;
                _saveAwaitingReadback = true;
                active = null;
            }
        }
        catch (Exception ex)
        {
            session.Stopped = true;
            _serverConflict = true;
            _saveError ??= (dispatched ? "Исход записи этапа неизвестен: " : "Этап не сохранён: ") + ex.Message;
            if (active is not null)
                _cellRecovery.RecordFailure(active.Recovery, dispatched, ex.Message);
            while (session.Waiting.TryDequeue(out var skipped))
                _cellRecovery.RecordFailure(skipped.Recovery, false, "Не отправлено: " + ex.Message);
            if (!_detached)
            {
                InlineStagesCards.IsEnabled = false;
                InlineStagesSummary.Text = "Распределение предварительное · ошибка записи, требуется сверка";
            }
        }
        finally
        {
            if (acquired) _writeLock.Release();
            else reservation.Dispose();
            session.Running = false;
            _saveAwaitingReadback = true;
            Interlocked.Decrement(ref _pendingWrites);
            SetStatus(_saveError ?? "Этапы записаны · ожидается сверка…", _saveError is not null);
            _reloadTimer.Stop();
            _reloadTimer.Start();
            RunRequestedRefreshNow();
        }
    }

    private void PublishStageEditCards(StageEditSession session, int changedIndex)
    {
        InlineStagesCards.IsEnabled = false;
        var data = session.Snapshot;
        var stage = data.Stages[changedIndex];
        UpdateStageCardPreview(stage.Id, session.Counts[changedIndex],
            session.Amounts[changedIndex], isRest: false);
        if (data.Rest is { } rest)
            UpdateStageCardPreview(rest.Id, session.Unassigned, session.RemainingAmount, isRest: true);
        InlineStagesSummary.Text =
            $"Не распределено строк: {session.Unassigned} · на {N2(session.RemainingAmount)} ₽" +
            (session.Overrun > 0 ? $" · Перебор: {session.Overrun}" : "") +
            " · предварительно";
    }
}
