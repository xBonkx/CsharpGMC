using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _emptyKpTrashSession = Guid.NewGuid();
    private bool _emptyKpTrashBusy, _emptyKpTrashCloseGuard;
    private PendingEmptyKpTrash? _emptyKpTrashPending;

    private sealed record PendingEmptyKpTrash(string Connection, string Nonce, TrashCommand Command,
        long Visit, long Generation, object? Page, NavigationMode Mode,
        SqlWriteExecutionResult? Confirmed = null);

    internal static string EmptyKpTrashUnavailable => TrashCommand.NotRegistered;

    internal bool CanOfferOwnedEmptyKpTrash(DocRow doc) =>
        SqlRuntimeAdmission.Active && TrashCommand.ClientCanPrepare && !_startupClosed && !_emptyKpTrashBusy &&
        _emptyKpTrashPending is null && ScopedShellNonce is not null && ScopedShellCursor is { IsPartial: false } &&
        CurrentMode == NavigationMode.Kp && IsEmptyKpTrashCandidate(doc) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
        DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc);

    internal async Task EnableProbedEmptyKpTrashAsync(MenuItem item, DocRow doc, Func<bool> menuCurrent)
    {
        if (!menuCurrent() || !CanOfferOwnedEmptyKpTrash(doc) ||
            _sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { } shown) return;
        try
        {
            var available = await TrashCommand.ProbeAvailabilityAsync(connection, nonce, shown, doc.Id, doc.ObjectId);
            if (!menuCurrent() || connection != _sqlConnectionString || nonce != ScopedShellNonce ||
                !CanOfferOwnedEmptyKpTrash(doc) || available?.IsCompletedContinuationOf(ScopedShellCursor) != true) return;
            item.ToolTip = null;
            item.IsEnabled = true;
        }
        catch (Exception ex) { LogError(ex); } // no admitted probe, leave the feature disabled
    }

    internal static bool IsEmptyKpTrashCandidate(DocRow doc) => doc is
    {
        Kind: "kp", Positions: 0, IsStage: false, StageRest: false, IsKpArchived: false,
        Locked: false, BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" }
    };

    private bool EmptyKpTrashAffects(int documentId) => _emptyKpTrashPending is { } pending &&
        pending.Command.Basis.Id == documentId && pending.Nonce == ScopedShellNonce &&
        pending.Connection == _sqlConnectionString;

    internal async Task RunOwnedEmptyKpTrashAsync(DocRow doc)
    {
        if (!CanOfferOwnedEmptyKpTrash(doc) || _sqlConnectionString is not { } connection ||
            ScopedShellNonce is not { } nonce || ScopedShellCursor is not { } shown) return;

        var visit = _estimateOpenGeneration;
        var generation = _navigationDataGeneration;
        var page = PageHost.Content;
        bool Current() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
            visit == _estimateOpenGeneration && generation == _navigationDataGeneration &&
            ReferenceEquals(PageHost.Content, page) && DocumentLocallyCurrent(doc) &&
            CurrentMode == NavigationMode.Kp && CanStartDocumentMutation(doc) && CanLeaveScopedEstimate() &&
            !ArchiveSharesBusyShell() && !_kpArchiveBusy && _kpArchivePending is null &&
            !_objectArchiveBusy && _objectArchivePending is null && !HasKpApplicationToSettle && !_objectCardTransitionPending &&
            _objects.Any(o => o.Id == doc.ObjectId && !o.Archived);
        bool disabled = false;
        _emptyKpTrashBusy = true;
        InstallEmptyKpTrashCloseGuard();
        try
        {
            if (!Current()) return;
            var basis = await TrashCommand.CaptureAsync(connection, nonce, shown, doc.Id, doc.ObjectId);
            bool ReviewCurrent() => Current() && basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor);
            if (!ReviewCurrent()) return;
            if (MessageBox.Show(this,
                    $"Перенести пустое КП «{basis.Title}» из объекта «{basis.ObjectName}» в корзину?\n\n" +
                    "Из корзины его можно восстановить. Другие документы не затрагиваются.",
                    "Перенос КП в корзину", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;

            var command = new TrashCommand(nonce, basis, Guid.NewGuid(), _emptyKpTrashSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            CancelNavigationRefresh();
            if (!RootLayout.IsEnabled || !ReviewCurrent())
                throw new SqlWriteDependencyException("КП изменилось после подтверждения. Обновите список.");
            disabled = true;
            RootLayout.IsEnabled = false;
            if (!ReviewCurrent())
                throw new SqlWriteDependencyException("Контекст КП изменился перед записью.");

            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_emptyKpTrashSession,
                basis.Cursor.ProtocolEpoch, input => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, input))));
            var pending = new PendingEmptyKpTrash(connection, nonce, command,
                _estimateOpenGeneration, _navigationDataGeneration, PageHost.Content, CurrentMode);
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            try
            {
                if (!ReviewCurrent()) throw new SqlWriteDependencyException("Владелец КП изменился.");
                _emptyKpTrashPending = pending;
                ticket = _shellTrashOrder.Reserve();
                var completion = queue.EnqueueScoped(prepared, ticket);
                if (ticket.HasQueueAdmission && _openDocumentId == doc.Id) ShowEmptyPage();
                if (ticket.HasQueueAdmission)
                    pending = _emptyKpTrashPending = pending with
                    {
                        Visit = _estimateOpenGeneration,
                        Generation = _navigationDataGeneration,
                        Page = PageHost.Content,
                        Mode = CurrentMode
                    };
                ack = await completion;
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _emptyKpTrashPending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }

            if (!ack.RequiresScopedReconciliation(_emptyKpTrashSession, command.Intent) && !ack.Saved)
            {
                _emptyKpTrashPending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Перенос в корзину отклонён.");
            }
            if (SqlWriteReceipt.IsConfirmed(_emptyKpTrashSession, command.Intent, ack.ScopedResult))
                _emptyKpTrashPending = pending with { Confirmed = ack.ScopedResult };
            await FinishEmptyKpTrashAsync();
        }
        catch (Exception ex) { ReportEmptyKpTrashFailure(ex); }
        finally
        {
            if (disabled && !_startupClosed) RootLayout.IsEnabled = true;
            _emptyKpTrashBusy = false;
        }
    }

    private void InstallEmptyKpTrashCloseGuard()
    {
        if (_emptyKpTrashCloseGuard) return;
        _emptyKpTrashCloseGuard = true;
        Closing += (_, args) =>
        {
            if (!_emptyKpTrashBusy && _emptyKpTrashPending is null) return;
            args.Cancel = true;
            StatusText.Text = "Дождитесь переноса КП в корзину или сверьте результат через F5.";
        };
    }

    private async Task RecoverEmptyKpTrashAsync()
    {
        if (_emptyKpTrashBusy || _emptyKpTrashPending is null) return;
        _emptyKpTrashBusy = true;
        try { await FinishEmptyKpTrashAsync(); }
        catch (Exception ex) { ReportEmptyKpTrashFailure(ex); }
        finally { _emptyKpTrashBusy = false; }
    }

    private void ReportEmptyKpTrashFailure(Exception ex)
    {
        LogError(ex);
        if (!_startupClosed) StatusText.Text = _emptyKpTrashPending is null ? ex.Message :
            "Результат переноса не сверён. Нажмите F5; запись не будет повторена. " + ex.Message;
    }

    private async Task FinishEmptyKpTrashAsync()
    {
        var pending = _emptyKpTrashPending!;
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString && pending.Nonce == ScopedShellNonce;
        if (!SameShell()) throw new SqlWriteDependencyException("Для сверки вернитесь к исходному подключению S-01.");
        var command = pending.Command;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        // Do not settle or report a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_emptyKpTrashSession, command.Intent, result, journalOnly: true))
        {
            _emptyKpTrashPending = null;
            if (SameShell()) StatusText.Text = "КП не перенесено в корзину. Запись не повторялась.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_emptyKpTrashSession, command.Intent, result);
        _emptyKpTrashPending = pending with { Confirmed = result };
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после подтверждения.");
        var visit = pending.Visit;
        var generation = pending.Generation;
        var page = pending.Page;
        var mode = pending.Mode;
        var shown = RequireScopedShellCursor();
        var basis = command.Basis;
        (long Entry, Workspace.ScopedObjectNavigation Navigation) loaded;
        try
        {
            loaded = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown);
                var entry = command.ReadConfirmedEntry(conn, tx, _emptyKpTrashSession, result, cursor, ct);
                var navigation = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)basis.ObjectId), null, cursor, ct, mode);
                if (navigation.Documents.Any(d => d.Id == basis.Id))
                    throw new SqlWriteDependencyException("Исходное КП всё ещё в навигации.");
                return (entry, navigation);
            }, default);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
        {
            LogError(ex);
            _emptyKpTrashPending = null; // own commit proven; the live projection is not ours to overwrite
            if (SameShell())
            {
                InvalidateDeletedDocuments([basis.Id]);
                StatusText.Text = "Перенос подтверждён журналом, но состояние изменилось. Нажмите F5; не повторяйте запись.";
            }
            return;
        }
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после чтения результата.");
        _emptyKpTrashPending = null;
        InvalidateDeletedDocuments([basis.Id]);
        if (visit != _estimateOpenGeneration || generation != _navigationDataGeneration || mode != CurrentMode ||
            !ReferenceEquals(page, PageHost.Content) || !loaded.Navigation.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
        {
            StatusText.Text = "КП перенесено в корзину. Обновите список через F5.";
            return;
        }
        PublishScopedObjectRows(loaded.Navigation);
        if (ReferenceEquals(page, ObjectPage) && _selectedObject?.Id == basis.ObjectId)
            ShowObject(loaded.Navigation.Object, loaded.Navigation);
        RefreshNavigation();
        StatusText.Text = "КП перенесено в корзину и сверено с SQL Server.";
        MessageBox.Show(this,
            FormattableString.Invariant($"Запись №{loaded.Entry} в корзине: «{basis.Title}», объект «{basis.ObjectName}».\n") +
            "Для восстановления найдите этот номер в столбце «№ записи» в «Корзине» и нажмите «Вернуть».",
            "КП в корзине", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
