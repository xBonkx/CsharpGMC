using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed class PositionDeleteSession(EstimateDocument source, string revision)
    {
        public EstimateDocument Source { get; } = source;
        public string Revision { get; set; } = revision;
        public EstimateDeleteQueue Queue { get; } = new();
    }

    // A provisional delete may yield while SQL settles. Row equality alone
    // cannot tell whether the user left and returned to the same selection,
    // or focused a different column in a surviving FullRow selection.
    internal sealed class DeletePreviewSelectionWatch : IDisposable
    {
        private readonly DataGrid _grid;
        private readonly ScopedTransferSelectionWatch _selection;
        private readonly object[] _rows;
        private readonly object? _primary;
        private readonly DataGridCellInfo _cell;
        private bool _cellChanged;
        private bool _disposed;

        internal DeletePreviewSelectionWatch(DataGrid grid)
        {
            _grid=grid;
            _rows=grid.SelectedItems.Cast<object>().ToArray();
            _primary=grid.SelectedItem;
            _cell=grid.CurrentCell;
            _selection=new ScopedTransferSelectionWatch(grid,watchItems:true);
            grid.CurrentCellChanged+=OnCurrentCellChanged;
        }

        internal bool IsCurrent => !_disposed && !_selection.Changed && !_cellChanged &&
            ReferenceEquals(_primary,_grid.SelectedItem) && ReferenceEquals(_cell.Item,_grid.CurrentCell.Item) &&
            ReferenceEquals(_cell.Column,_grid.CurrentCell.Column) && GridSelectionScope.MatchesRows(_grid,_rows);

        private void OnCurrentCellChanged(object? sender,EventArgs e)=>_cellChanged=true;

        public void Dispose()
        {
            if(_disposed)return;
            _disposed=true;
            _grid.CurrentCellChanged-=OnCurrentCellChanged;
            _selection.Dispose();
        }
    }

    private PositionDeleteSession? _positionDeleteSession;
    private bool _scopedPositionRemovalPreparing;

    private bool CanRemoveScopedPosition(IReadOnlyList<EditableEstimateRow> selection) =>
        selection is [{IsAreaSummary:true} row] ?
        !_scopedPositionRemovalPreparing && _estimate is {} document &&
        _scopedPublishedArea is {Removal:{} plan} area && plan.Summary==row.Id && plan.Section==row.Source.SystemId &&
        ReferenceEquals(EstimateGrid.SelectedItem,row) && CommandSelectionCurrent(selection,allowAreaSummary:true) &&
        ScopedAreaOwnerCurrent(area,document) && ScopedEstimateReady(document) :
        !_scopedPositionRemovalPreparing && selection.Count is >0 and <=EstimateDragPlan.MaxPositions &&
        EstimateGrid.SelectedItem is EditableEstimateRow primary && selection.Any(row=>ReferenceEquals(row,primary)) &&
        _estimate is { MoneyFromStages:false,NativePositionOrders:not null } snapshot &&
        ScopedExcelReplacementContextReady(snapshot) && ScopedOrderViewReady && !HasNestedCacheActivity &&
        CommandSelectionCurrent(selection) && selection.All(row=>!row.IsSystem && !row.IsAreaSummary &&
            !row.IsPendingInsert && !row.Source.OutOfKp) &&
        _scopedCursor is { IsPartial:false } cursor && _scopedEstimateIdentity is {} original &&
        _scopedEstimateFinancial is {} money && FinancialBasisCurrent(money,cursor) &&
        _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
        SqlEstimateIdentityCommand.SupportsPositionRemoval(original,money.Original,selection.Select(row=>(long)row.Id).ToArray(),snapshot);

    private async Task RemoveScopedPositionAsync(EditableEstimateRow[] selected)
    {
        if(!CanRemoveScopedPosition(selected) || _estimate is not {} snapshot) return;
        // A scheduled passive Materials read used to start during the worker
        // await and invalidate Current() before the confirmation was shown.
        // This is a local Del reentry/prewarm fence, not a document write lock.
        _scopedPositionRemovalPreparing=true;
        try
        {
            if(selected is [{IsAreaSummary:true}])
                await RemoveScopedAreaAsync(selected,snapshot);
            else
                await RemoveOrdinaryScopedPositionAsync(selected,snapshot);
        }
        finally
        {
            _scopedPositionRemovalPreparing=false;
            // Reoffer the one normal idle prewarm if its callback was deferred.
            // Its original owner/epoch/settled gate still decides whether to read.
            ScheduleMaterialsPrewarm();
            UpdateUndoButtons();
        }
    }

    private async Task RemoveOrdinaryScopedPositionAsync(EditableEstimateRow[] selected,EstimateDocument snapshot)
    {
        if(selected.Any(row=>row.IsAreaSummary) ||
            _scopedReadNonce is not {} nonce || _scopedCursor is not {} cursor || _scopedEstimateIdentity is not {} original ||
            _scopedEstimateFinancial is not {} money || Window.GetWindow(this) is not {} window) return;
        var primary=EstimateGrid.SelectedItem;
        var sources=selected.Select(row=>row.Source).ToArray();
        using var watch=new ScopedTransferSelectionWatch(EstimateGrid,watchItems:true);
        var session=_scopedSession;var visit=_scopedEstimateVisit;var connection=_sqlConnectionString;
        bool OwnerCurrent() => !watch.Changed && !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(snapshot,_estimate) &&
            ReferenceEquals(primary,EstimateGrid.SelectedItem) && CommandSelectionCurrent(selected) &&
            selected.Select(row=>row.Source).SequenceEqual(sources,ReferenceEqualityComparer.Instance) &&
            ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(original,_scopedEstimateIdentity) && ReferenceEquals(money,_scopedEstimateFinancial) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true && _scopedFeedCursor.Version==cursor.Version &&
            _scopedReadNonce==nonce && _scopedSession==session && _scopedEstimateVisit==visit && _sqlConnectionString==connection &&
            !_serverConflict && _publishedEstimateRevision==_serverRevision && _visibleEstimateMode=="estimate" &&
            !_inlineStagesOn && EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true;
        bool Current()=>OwnerCurrent() && ScopedEstimateReady(snapshot);
        bool ConfirmCurrent()
        {
            if(Current())return true;
            // No write has been submitted. Report refusal only on this exact
            // visible owner, never on a document/tab opened while preparing.
            if(!_detached && IsLoaded && IsVisible && EstimateTablePanel.IsVisible && _visibleEstimateMode=="estimate" &&
                ReferenceEquals(snapshot,_estimate) && ReferenceEquals(window,Window.GetWindow(this)) &&
                _scopedSession==session && _scopedEstimateVisit==visit && _scopedReadNonce==nonce && _sqlConnectionString==connection)
                SetStatus("Удаление не начато: выделение или данные изменились. Проверьте строки и повторите команду.",true);
            return false;
        }
        try
        {
            var command=await SqlEstimateIdentityCommand.PreparePositionRemovalAsync(connection,original,money.Original,snapshot,sources,cursor,session);
            if(!ConfirmCurrent())return;
            var names=sources.OrderBy(row=>row.SortKey).Select(row=>row.Name).ToArray();
            var physical=command.Intent.Changes.Select(change=>change.Target.Id).ToArray();
            // Build from the same immutable snapshot and the prepared command's
            // physical IDs (not row names or the current WPF selection).
            var (preview,moneyPending)=await Task.Run(() =>
            {
                var priced=SqlRootPositionInsertCommand.BatchMoneyBasis(snapshot)
                    ? EstimateDeletePreview.TryCreate(snapshot,physical) : null;
                return (priced??EstimateDeletePreview.TryHideRows(snapshot,physical),priced is null);
            });
            if(!ConfirmCurrent())return;
            if(new DeletePositionsDialog(names,physical.Length-names.Length){Owner=window}.ShowDialog()!=true)return;
            if(!ConfirmCurrent())return;
            DeletePreviewSelectionWatch? afterSelection=null;
            bool SameView()=>!_detached && IsLoaded && EstimateTablePanel.IsVisible &&
                visit==_scopedEstimateVisit && ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(snapshot,_estimate);
            void Begin()
            {
                // TryHideRows includes direct children. Publish only if it hid
                // exactly the already-verified command vector, with no extras.
                if(preview is null || snapshot.Rows.Count-preview.Rows.Count!=physical.Length || !OwnerCurrent())return;
                if(PublishPreparedDeletePreview(preview,moneyPending,SameView))
                    afterSelection=new DeletePreviewSelectionWatch(EstimateGrid);
            }
            void Complete(PendingCellOutcome outcome)
            {
                if(outcome==PendingCellOutcome.Confirmed || preview is null ||
                    !ReferenceEquals(preview,_deletePreview) || !SameView())return;
                // On an unknown COMMIT show the last confirmed state while the
                // shared FIFO reconciles. Only its receipt can create history.
                var sameSelection=afterSelection?.IsCurrent==true;
                RestoreRejectedDelete(snapshot,sameSelection?selected:null,SameView);
            }
            var caption=names.Length==1?"Удаление позиции":$"Удаление позиций: {names.Length}";
            try
            {
                await SubmitScopedEstimateAsync(command,caption,"position_deletion",names.Length==1?names[0]:caption,
                    ownerBeforeAdmission:OwnerCurrent,recoveryPositions:physical,displayAccepted:Begin,cellOutcome:Complete);
            }
            finally{afterSelection?.Dispose();}
        }
        catch(Exception ex){if(Current())ShowPositionDeleteError(ex.Message);}
    }

    private async Task RemoveScopedAreaAsync(EditableEstimateRow[] selected,EstimateDocument snapshot)
    {
        if(selected is [{IsAreaSummary:true} summary] && _scopedPublishedArea is {Removal:{} plan} area &&
            Window.GetWindow(this) is {} owner)
        {
            var current=CaptureScopedAreaOwner(area,snapshot);
            using var selectionWatch=new ScopedTransferSelectionWatch(EstimateGrid,watchItems:true);
            var areaSession=_scopedSession;
            bool StillSelected()=>current() && areaSession==_scopedSession && !selectionWatch.Changed &&
                ReferenceEquals(EstimateGrid.SelectedItem,summary) && CommandSelectionCurrent(selected,allowAreaSummary:true);
            try
            {
                var prepared=await Task.Run(()=>
                {
                    var deletion=SqlAreaBySystemCommand.PrepareRemoval(area.Nonce,plan,Guid.NewGuid(),areaSession);
                    return SqlWriteExecutor.Prepare(deletion.Intent,deletion);
                });
                if(!StillSelected() || !ScopedEstimateReady(snapshot))return;
                var dialog=DeletePositionsDialog.ForArea(summary.Source.Name,plan.Children.Count);
                dialog.Owner=owner;
                if(dialog.ShowDialog()!=true || !StillSelected() || !ScopedEstimateReady(snapshot))return;
                await SubmitScopedEstimateAsync(prepared,"Удаление группы м²","m2_mode","",ownerBeforeAdmission:StillSelected);
            }
            catch(Exception ex){if(StillSelected())ShowPositionDeleteError(ex.Message);}
        }
    }

    // This is the ONLY exception to the general pending-write fence:
    // additional confirmed position deletions in the same live session.
    private bool CanQueuePositionDelete(IReadOnlyList<EditableEstimateRow> selected)
    {
        if(_scopedReadNonce is not null)return CanRemoveScopedPosition(selected);
        if (!ActiveEstimateDeleteWriter() || _visibleEstimateMode != "estimate" ||
            _estimate?.Locked != false || _serverConflict || _cellSaveQueue.Blocked ||
            _saveError is not null || !CommandSelectionCurrent(selected) ||
            selected.Any(row => row.IsSystem)) return false;
        // Bound membership checks for large selections; do not perform a full
        // linear WPF Items.Contains scan for each of 10,000 selected rows.
        if (selected.Count <= 32)
        {
            if (selected.Any(row => !EstimateGrid.Items.Contains(row))) return false;
        }
        else
        {
            var visible = EstimateGrid.Items.OfType<EditableEstimateRow>()
                .ToHashSet(ReferenceEqualityComparer.Instance);
            if (!selected.All(visible.Contains)) return false;
        }
        if (_positionDeleteSession is not { } session) return CanAppendImport(_publishedEstimateRevision);
        return !session.Queue.Stopped && ReferenceEquals(session.Source, _estimate) &&
            _deletePreview is not null && session.Revision == _serverRevision &&
            !_refreshing && _reloadCancellation is null && !HasNestedCacheActivity &&
            _cellSaveQueue.PendingCount == 0 && Volatile.Read(ref _pendingWrites) == 1;
    }

    private async Task EnqueuePositionDeleteAsync(EstimateDocument snapshot, long[] ids,
        IReadOnlyList<EditableEstimateRow> selected)
    {
        if (_scopedReadNonce is not null || !CanQueuePositionDelete(selected))
        {
            ShowPositionDeleteError("Выделение или данные изменились. Повтори команду.");
            return;
        }
        var session = _positionDeleteSession;
        var first = session is null;
        session ??= new PositionDeleteSession(snapshot, _serverRevision);
        // Verify the exact visible IDs again before accepting a request.
        if (EstimateDeletePreview.TryHideRows(_deletePreview ?? snapshot, ids) is null ||
            !session.Queue.TryEnqueue(ids))
        {
            ShowPositionDeleteError("Выделение изменилось или превышен лимит 10 000 позиций до сверки.");
            return;
        }
        if (first)
        {
            _positionDeleteSession = session;
            _reloadTimer.Stop();
            AttachSaveCloseGuard();
            Interlocked.Increment(ref _pendingWrites);
            InvalidateSparseReadback();
        }
        try
        {
            // Publish synchronously BEFORE the write gate's lazy SQL Undo baseline.
            if (!PublishDeletePreview(snapshot, session.Queue.PreviewIds))
                throw new InvalidOperationException("Не удалось построить предварительное удаление.");
            SetStatus("Удаление позиций · ожидается подтверждение SQL Server…", false);
            UpdateUndoButtons();
        }
        catch (Exception ex)
        {
            // A failed UI projection must not send a new request to SQL.
            _saveError = ex.Message;
            _serverConflict = true;
            _saveAwaitingReadback = true;
            if (!first) return; // the existing worker stops after its active receipt
            session.Queue.Stop(false);
            _positionDeleteSession = null;
            Interlocked.Decrement(ref _pendingWrites);
            _reloadTimer.Start();
            ShowPositionDeleteError("Удаление не отправлено: " + ex.Message);
            return;
        }
        if (!first) return;
        await DrainPositionDeletesAsync(session, selected);
    }

    private async Task DrainPositionDeletesAsync(PositionDeleteSession session,
        IReadOnlyList<EditableEstimateRow> initialSelection)
    {
        var acquired = false;
        var attempted = false;
        var sent = false;
        long[]? active = null;
        long[]? uncertain = null;
        string? failure = null;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            acquired = true;
            while (session.Queue.TakeNext() is { } batch)
            {
                active = batch;
                attempted = false;
                sent = false;
                if (!ReferenceEquals(_positionDeleteSession, session) ||
                    !ReferenceEquals(_estimate, session.Source) || !ActiveEstimateDeleteWriter() ||
                    _visibleEstimateMode != "estimate" || HasNestedCacheActivity ||
                    _serverConflict || _saveError is not null || _cellSaveQueue.Blocked ||
                    _cellSaveQueue.PendingCount != 0 || Volatile.Read(ref _pendingWrites) != 1 ||
                    session.Revision != _serverRevision || string.IsNullOrWhiteSpace(session.Revision))
                    throw new InvalidOperationException("Документ изменился. Оставшиеся удаления не отправлены.");
                var revision = session.Revision;
                var baseline = MoveWriteBaseline(revision);
                if (baseline is null || baseline.ContractId != _contractId)
                    throw new InvalidOperationException("Не подтверждён исходный снимок удаления. Обновите смету.");
                attempted = true;
                sent = true;
                var result = await Task.Run(() => SqlServerDatabase.DeletePositions(
                    _sqlConnectionString, _contractId, batch, revision, baseline));
                attempted = false; // a receipt was received; a negative one is definitive
                if (!result.Saved)
                    throw new InvalidOperationException(result.Error ?? "SQL Server отклонил удаление.");
                if (string.IsNullOrWhiteSpace(result.Revision))
                {
                    attempted = true; // do not send a dependent request without a valid revision
                    throw new InvalidOperationException("SQL Server не подтвердил новую ревизию.");
                }
                session.Queue.ConfirmActive();
                active = null;
                AcceptMoveReceipt(result);
                session.Revision = _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
            }
        }
        catch (Exception ex)
        {
            if (attempted)
            {
                uncertain = active;
                // Keep confirmed earlier receipts, but the unknown write
                // itself cannot be admitted into local Undo.
            }
            var unsent = session.Queue.WaitingCount + (active is not null && !sent ? 1 : 0);
            var keep = session.Queue.Stop(attempted);
            _serverConflict = true;
            _saveAwaitingReadback = true;
            failure = ex.Message + (unsent > 0 ? $" · Не отправлено команд: {unsent}." : "");
            _saveError = failure;
            try
            {
                if (keep.Count == 0) RestoreRejectedDelete(session.Source, initialSelection);
                else PublishDeletePreview(session.Source, keep);
            }
            catch (Exception restoreError)
            {
                failure += "; восстановление отображения: " + restoreError.Message;
                _saveError = failure;
            }
        }
        finally
        {
            if (acquired) _writeLock.Release();
            _positionDeleteSession = null; // readback phase does not accept a new request
            _saveAwaitingReadback = true;
            Interlocked.Decrement(ref _pendingWrites);
            _reloadTimer.Stop();
            SetStatus(failure ?? "Удаления записаны · сверка с SQL Server…", failure is not null);
            _reloadTimer.Start();
        }
        _reloadTimer.Stop();
        await ReloadDocumentAsync();
        if (failure is null) return;
        if (uncertain is not null && ConfirmDeleteReadback(session.Source, uncertain) is { } observed)
            failure += $" · Сверка с исходной сметой: осталось {observed.Remaining} из {observed.Expected} связанных строк.";
        else if (uncertain is not null)
            failure += " · Результат последней записи неизвестен; требуется сверка, не повторяй удаление.";
        // Even when all attempted IDs are gone, report that later requests were discarded.
        if (!_detached) ShowPositionDeleteError(failure);
    }
}
