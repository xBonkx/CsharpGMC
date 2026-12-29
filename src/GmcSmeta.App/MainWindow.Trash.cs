using SqlEmptyDopTrashRestoreCommand = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;
using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // When no estimate is open, the shell owns the same modal selection,
    // immutable intent, FIFO worker and native lifecycle readback. This is
    // an explicit inherited owned binding, not a new startup admission.
    private readonly Guid _shellTrashSession = Guid.NewGuid();
    private readonly OrderedWriteGate _shellTrashOrder = new();
    private sealed record SettledRestoreHandoff(EstimateView Owner, SqlStandaloneTrashRestoreCommand.Original Original,
        Func<bool> OwnerCurrent, int ContractId, int ObjectId);
    private sealed record ShellTrashPending(string Connection, string Nonce, SqlWriteFeedCursor Cursor,
        SqlWritePreparedCommand Command, SqlWriteExecutionResult? Confirmed = null,SettledRestoreHandoff? Handoff=null);

    // Reuse the shell lifecycle and wildcard FIFO; the closed-copy/trash pair
    // has no authority over this restore. Fallback only before submission.
    internal async Task<bool> TryRunSettledIndependentRestoreAsync(string nonce,SqlStandaloneTrashRestoreCommand.Original original,
        EstimateView owner,Func<bool> retainedOwner)
    {
        if (_startupClosed || _shellTrashBusy || _shellTrashPending is not null ||
            !RootLayout.IsEnabled || CurrentMode!=NavigationMode.Kp ||
            ScopedShellNonce!=nonce || ScopedShellCursor is not {IsPartial:false} cursor || cursor.ProtocolEpoch!=original.Epoch ||
            _openDocumentId is not int id || _docs.SingleOrDefault(d=>d.Id==id) is not {} source ||
            !IsKpTrashCandidate(source) || source.Id==original.RootId || source.ObjectId==original.ObjectId ||
            original.Entry.Kind!="contract" || !original.DestinationExists || !original.RequiresProtectedIdentity ||
            original.RootId<=0 || original.Contracts is not [var nativeRoot] || nativeRoot!=original.RootId ||
            original.Agreements.Length!=0 || original.LinkedContracts.Length!=0 ||
            original.ProcurementCount!=0 || original.HasLegacyArea || original.HasProtectedEmptyObject ||
            !owner.MatchesDocumentIdentity(source) || !IsCurrentEstimatePage(id,source.ObjectId,owner) ||
            !retainedOwner() || !ClosedOrdinaryOtherShellIdle() || HasKpCopyToSettle ||
            _emptyKpTrashBusy || _emptyKpTrashPending is not null ||
            !_objects.Any(o=>o.Id==original.ObjectId && !o.Archived))
            return false;
        await OpenOwnedShellTrashAsync(nonce,new(owner,original,retainedOwner,id,source.ObjectId));
        return true;
    }
    private ShellTrashPending? _shellTrashPending;
    private bool _shellTrashBusy;

    private void GuardShellTrashClose(object? sender, CancelEventArgs e)
    {
        if (!_shellTrashBusy && _shellTrashPending is null) return;
        e.Cancel = true;
        StatusText.Text = "Завершите запись или сверку операции в корзине перед закрытием.";
    }

    private async Task OpenOwnedShellTrashAsync(string nonce,SettledRestoreHandoff? selectedRestore=null)
    {
        if (_shellTrashBusy || _startupClosed || _serverConn is not { } server ||
            _sqlConnectionString is not { } connection ||
            ScopedShellNonce != nonce) return;
        if (_shellTrashPending is { } unresolved &&
            (unresolved.Connection != connection || unresolved.Nonce != nonce))
        {
            StatusText.Text = "Операция корзины относится к прежнему подключению. Вернитесь к нему для сверки; повтор запрещён.";
            return;
        }
        _shellTrashBusy = true;
        var enabled = RootLayout.IsEnabled;
        var blocked = false;
        bool ownCommitted=false;
        SqlWriteFeedCursor? readFloor=null;
        var source = PageHost.Content;
        var handoff=selectedRestore??_shellTrashPending?.Handoff;
        bool HandoffCurrent() => handoff is null ||
            ReferenceEquals(source,handoff.Owner) && IsCurrentEstimatePage(handoff.ContractId,handoff.ObjectId,handoff.Owner) &&
            handoff.OwnerCurrent() && !HasKpCopyToSettle && !_emptyKpTrashBusy && _emptyKpTrashPending is null;
        var generation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        bool NavigationCurrent() => !_startupClosed && ReferenceEquals(server, _serverConn) &&
            _sqlConnectionString == connection && ScopedShellNonce == nonce &&
            generation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration &&
            ReferenceEquals(source, PageHost.Content);
        try
        {
            if (_shellTrashPending is null)
            {
                if (source is EstimateView editing && !editing.CanTransferDocument)
                    throw new InvalidOperationException("Завершите текущие правки и сверку.");
                var displayed = RequireScopedShellCursor();
                var cursor = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce,
                    (conn, tx, ct) => SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed), default);
                bool SelectionCurrent() => NavigationCurrent() && HandoffCurrent() &&
                    (source is not EstimateView editor || editor.CanTransferDocument) &&
                    ScopedShellCursor is { } current && cursor.IsCompletedContinuationOf(current);
                if(selectedRestore is not null && !SelectionCurrent())
                {
                    StatusText.Text="Контекст корзины изменился. Откройте корзину повторно.";
                    return;
                }
                if (!SelectionCurrent()) return;
                TrashWindow? dialog=null;
                if(selectedRestore is null)
                {
                    dialog = new TrashWindow(connection, nonce, 0, cursor.ProtocolEpoch,
                        scopedReadCurrent: SelectionCurrent, scopedReadFloor: cursor) { Owner = this };
                    if (dialog.ShowDialog() != true) return;
                }
                if (!SelectionCurrent())
                    throw new InvalidOperationException("Контекст корзины изменился.");
                var operation = Guid.NewGuid();
                SqlWritePreparedCommand prepared;
                if(dialog is not null)
                {
                    if (dialog.ScopedForgetBatch is { } batch)
                    {
                        var command = SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,batch,operation,_shellTrashSession);
                        prepared = SqlWriteExecutor.Prepare(command.Intent,command);
                    }
                    else if(dialog.ScopedRestoreBatch is { } group)
                    {
                        var command=SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,group,operation,_shellTrashSession);
                        prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                    }
                    else if (dialog.ScopedForgetSelection is { } discard)
                    {
                        var command = SqlTrashForgetCommand.CreateOwnedSchema32(nonce, discard, operation, _shellTrashSession);
                        prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                    }
                    else if (dialog.ScopedEmptyDopSelection is { } paired)
                    {
                        var command = new SqlEmptyDopTrashRestoreCommand(nonce, paired, operation, _shellTrashSession);
                        prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                    }
                    else if (dialog.ScopedStandaloneSelection is { } standalone)
                    {
                        var command = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, standalone, operation, _shellTrashSession);
                        prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                    }
                    else if (dialog.ScopedSelection is { } stage)
                    {
                        var command = SqlStageRestoreCommand.CreateOwnedSchema32(nonce, stage, operation, _shellTrashSession);
                        prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                    }
                    else return;
                }
                else if(selectedRestore is {} accepted)
                {
                    var command = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce,accepted.Original,operation,_shellTrashSession);
                    if(command.AffectsLiveContract(accepted.ContractId) || !CanStartScopedTrashLifecycleForHandoff(command,accepted))
                        throw new SqlWriteDependencyException("Выбранный документ больше не подходит для независимого восстановления.");
                    prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                }
                else return;
                if (prepared.Intent.ProtocolEpoch != cursor.ProtocolEpoch)
                    throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
                bool TargetEditorsIdle() => !_estimateCache.Any(pair =>
                    TrashAffectsContract(prepared.Adapter, pair.Key) && !pair.Value.CanTransferDocument);
                if (!TargetEditorsIdle())
                    throw new InvalidOperationException("Затронутый документ содержит незавершённые локальные операции.");

                CancelNavigationRefresh();
                RootLayout.IsEnabled = false;
                blocked = true;
                StatusText.Text = "Корзина: сохранение…";
                // Layout and status changes can re-enter UI handlers. Recheck
                // the originating selection and affected editors for every trash command.
                if (!SelectionCurrent() || !TargetEditorsIdle())
                    throw new SqlWriteDependencyException("Контекст корзины изменился или затронутый документ сохраняется. Откройте корзину заново.");
                var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_shellTrashSession, cursor.ProtocolEpoch,
                    command => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, command))));
                var submitted = new ShellTrashPending(connection, nonce, cursor, prepared);
                if(handoff is not null)submitted=submitted with {Handoff=handoff};
                _shellTrashPending = submitted;
                ContractCellSaveQueue.Receipt ack;
                OrderedWriteGate.Ticket? reservation = null;
                try
                {
                    reservation = _shellTrashOrder.Reserve();
                    ack = await queue.EnqueueScoped(prepared, reservation);
                }
                catch
                {
                    reservation?.DiscardIfUnused();
                    if (reservation is null || !reservation.HasQueueAdmission) _shellTrashPending = null;
                    throw;
                }
                finally { await queue.SealScopedAndDrainAsync(); }
                var result = ack.ScopedResult;
                var unknown = ack.RequiresScopedReconciliation(_shellTrashSession, prepared.Intent);
                if (!unknown && !ack.Saved)
                {
                    _shellTrashPending = null;
                    throw new InvalidOperationException(ack.Error ?? "Операция корзины отклонена.");
                }
                if (!unknown && result is not null && SqlWriteReceipt.IsConfirmed(_shellTrashSession, prepared.Intent, result))
                    _shellTrashPending = submitted with { Confirmed = result };
            }

            CancelNavigationRefresh();
            RootLayout.IsEnabled = false;
            blocked = true;
            StatusText.Text = "Корзина: сверка записи…";
            var pending = _shellTrashPending!;
            if (_startupClosed || _sqlConnectionString != pending.Connection || ScopedShellNonce != pending.Nonce)
                throw new SqlWriteDependencyException("Изменилось подключение операции корзины.");
            var confirmed = pending.Confirmed ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, pending.Command.Intent));
            // Do not settle or report a recovery result into another shell state.
            if (_startupClosed || _sqlConnectionString != pending.Connection || ScopedShellNonce != pending.Nonce ||
                ScopedShellCursor?.IsCompletedContinuationOf(pending.Cursor) != true)
                throw new SqlWriteDependencyException("Изменилось подключение операции корзины.");
            if (SqlWriteReceipt.IsConfirmedNonApplication(_shellTrashSession, pending.Command.Intent, confirmed, journalOnly: true))
            {
                _shellTrashPending = null;
                if(handoff is not null && handoff.Owner.IndependentRestoreRecoveryGated)
                    await handoff.Owner.RefreshAfterIndependentRestoreFailureAsync(ScopedShellCursor);
                throw new InvalidOperationException("Операция не выполнена, повторная отправка запрещена.");
            }
            var receipt = SqlWriteReceipt.RequireConfirmed(_shellTrashSession, pending.Command.Intent, confirmed);
            ownCommitted=true;
            _shellTrashPending = pending with { Confirmed = confirmed };
            Workspace.ScopedObjectNavigation? restored;
            try
            {
                restored = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
                {
                    var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
                    if (!cursor.IsCompletedContinuationOf(pending.Cursor))
                        throw new SqlWriteDependencyException("Изменилась история SQL корзины.");
                    readFloor=cursor; // retain the exact completed postcommit floor even on projection failure
                    var values = SqlServerTrash.ReadScopedLifecycleReceipt(conn, tx, pending.Command.Adapter, ct, out var identity,
                        cursor, receipt.GeneratedIdentity);
                    if (values is null || !receipt.Changes.All(c => values.TryGetValue(c.Target, out var value) && c.After.Equals(value)))
                        throw new SqlWriteDependencyException("Текущие данные отличаются от квитанции.");
                    if(pending.Handoff is {} exact &&
                        (pending.Command.Adapter is not SqlStandaloneTrashRestoreCommand || values.Count!=receipt.Changes.Count ||
                         identity is not {} native || native.DocumentId is not long restoredId ||
                         restoredId<=0 || restoredId==exact.Original.RootId || restoredId==exact.ContractId ||
                         native.ObjectId!=exact.Original.ObjectId || native.ObjectId==exact.ObjectId))
                        throw new SqlWriteDependencyException("SQL не подтвердил точный восстановленный документ.");
                    return identity is { } target
                        ? Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)target.ObjectId),
                            target.DocumentId is long id ? checked((int)id) : null, cursor, ct)
                        : null;
                }, default);
                readFloor=restored?.Cursor??readFloor;
            }
            catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException or FormatException)
            {
                _shellTrashPending = null; // confirmed own COMMIT, never replay
                if (!_startupClosed && _sqlConnectionString == pending.Connection && ScopedShellNonce == pending.Nonce)
                    NotifyScopedTrashCaches(pending.Command.Adapter);
                StatusText.Text = "Операция подтверждена журналом, но результат изменился. Обновите список F5, не повторяйте запись: " + ex.Message;
                if(handoff is not null && (ReferenceEquals(PageHost.Content,handoff.Owner) || handoff.Owner.IndependentRestoreRecoveryGated))
                    await handoff.Owner.RefreshAfterIndependentRestoreFailureAsync(readFloor??ScopedShellCursor);
                return;
            }
            _shellTrashPending = null;
            if (!_startupClosed && _sqlConnectionString == pending.Connection && ScopedShellNonce == pending.Nonce)
                NotifyScopedTrashCaches(pending.Command.Adapter);
            if(handoff is {} independent)
            {
                if(restored is not null && NavigationCurrent() && HandoffCurrent() &&
                    restored.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
                    restored.RestoredDocumentId is int target && target!=independent.ContractId &&
                    restored.Object.Id==independent.Original.ObjectId &&
                    restored.Documents.SingleOrDefault(d=>d.Id==target && d.ObjectId==restored.Object.Id) is {} row && IsKpTrashCandidate(row))
                {
                    // Retain a minimum read floor only. A's displayed cursor
                    // and history remain unchanged until normal reattachment.
                    independent.Owner.RequireScopedRefreshOnAttach(restored.Cursor);
                    using(StartupTrace.LiveMeasure("live_ui_trash_restore_independent_publish"))
                        PublishScopedTrashNavigation(nonce,restored);
                    if(!ReferenceEquals(PageHost.Content,independent.Owner))return;
                }
                // Publication may have refused, even after durable commit.
                // Keep the layout disabled until the mounted anchor gets its
                // authoritative refresh, or remains revision-gated on error.
                if(ReferenceEquals(PageHost.Content,independent.Owner) || independent.Owner.IndependentRestoreRecoveryGated)
                    await independent.Owner.RefreshAfterIndependentRestoreFailureAsync(readFloor??ScopedShellCursor);
                StatusText.Text="Восстановление подтверждено. Обновите список F5; не повторяйте запись.";
                return;
            }
            RootLayout.IsEnabled = enabled;
            if (NavigationCurrent() && (source is not EstimateView editor || editor.CanTransferDocument))
            {
                if (restored is not null) PublishScopedTrashNavigation(nonce, restored);
                else StatusText.Text = "Запись корзины удалена и сверена с SQL Server.";
            }
            else if (!_startupClosed) StatusText.Text = "Операция корзины подтверждена. Обновите список F5.";
        }
        catch (Exception ex)
        {
            LogError(ex);
            if(handoff is not null && (ownCommitted || _shellTrashPending is not null) &&
                (ReferenceEquals(PageHost.Content,handoff.Owner) || handoff.Owner.IndependentRestoreRecoveryGated))
                await handoff.Owner.RefreshAfterIndependentRestoreFailureAsync(readFloor??ScopedShellCursor,
                    keepRecoveryGate:_shellTrashPending is not null);
            if (!_startupClosed)
                StatusText.Text = (_shellTrashPending is { Confirmed: not null }
                    ? "Операция корзины подтверждена SQL. Не повторяйте запись; требуется обновление: "
                    : "Корзина: ") + ex.Message + (_shellTrashPending is not null
                    ? " · Повторите сверку через корзину или F5, не повторяйте запись." : "");
        }
        finally
        {
            _shellTrashBusy = false;
            if (!_startupClosed && blocked) RootLayout.IsEnabled = enabled;
        }
    }

    private bool CanStartScopedTrashLifecycleForHandoff(SqlStandaloneTrashRestoreCommand command,SettledRestoreHandoff handoff) =>
        handoff.OwnerCurrent() && !command.AffectsLiveContract(handoff.ContractId) &&
        !_estimateCache.Any(pair=>TrashAffectsContract(command,pair.Key) && !pair.Value.CanTransferDocument);

    private static bool TrashAffectsContract(ISqlWriteAdapter adapter, long id) =>
        adapter is SqlStageDeleteCommand deletion && deletion.AffectsEmptyRestContract(id) ||
        adapter is SqlStageRestoreCommand stage && stage.AffectsLiveContract(id) ||
        adapter is SqlStandaloneTrashRestoreCommand standalone && standalone.AffectsLiveContract(id) ||
        adapter is SqlEmptyDopTrashRestoreCommand paired && paired.AffectsLiveContract(id);

    internal bool CanStartScopedTrashLifecycle(ISqlWriteAdapter adapter, EstimateView source) =>
        !_shellTrashBusy && _shellTrashPending is null &&
        !_estimateCache.Any(pair => !ReferenceEquals(pair.Value, source) &&
            TrashAffectsContract(adapter, pair.Key) && !pair.Value.CanTransferDocument);

    internal void NotifyScopedTrashCaches(ISqlWriteAdapter adapter, EstimateView? source = null)
    {
        foreach (var pair in _estimateCache)
            if (!ReferenceEquals(pair.Value, source) && TrashAffectsContract(adapter, pair.Key))
                pair.Value.OnScopedTrashLifecycleConfirmed();
    }
}
