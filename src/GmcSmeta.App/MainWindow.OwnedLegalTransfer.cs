using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TransferCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlOwnedLegalTransfer;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private const string LegalTransferCaption = "Перенос приложения";
    private readonly Guid _legalTransferSession = Guid.NewGuid();
    private bool _legalTransferBusy, _legalTransferCloseGuard;
    private PendingLegalTransfer? _legalTransferPending;

    private sealed record PendingLegalTransfer(string Connection, string Nonce, object Server,
        SqlWriteFeedCursor Cursor, object? Page, long Visit, long Generation,
        int Document, ObjectRow Source, ObjectRow Destination, HashSet<int> Documents,
        TransferCommand Command, SqlWriteExecutionResult? Confirmed = null);

    private bool HasLegalTransferToSettle => _legalTransferBusy || _legalTransferPending is not null;

    private bool LegalTransferAffects(int documentId) => _legalTransferPending is { } pending &&
        pending.Connection == _sqlConnectionString && pending.Nonce == ScopedShellNonce &&
        pending.Documents.Contains(documentId);

    private bool CanPrepareOwnedLegalTransfer(DocRow doc) =>
        !_startupClosed && !_objectCardTransitionPending && !HasLegalTransferToSettle &&
        CurrentMode == NavigationMode.Contracts &&
        _sqlConnectionString is not null && ScopedShellNonce is not null &&
        ScopedShellCursor is { IsPartial: false } &&
        doc is { Kind: "main", IsStage: false, StageRest: false, Locked: false,
            BaseContractId: null, LegalIdentity: { ActiveCard: true, AgreementId: > 0 } } &&
        DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived);

    internal const string LegalTransferNotConnected = "Перенос приложения не подключён на этой базе S-01.";

    private string? OwnedLegalTransferMenuIssue(DocRow doc) =>
        PageHost.Content is EstimateView view && IsCurrentEstimatePage(doc.Id, doc.ObjectId, view) &&
        view.OwnedLegalTransferKnownUnavailable ? LegalTransferNotConnected : null;

    internal bool CanOfferOwnedLegalTransfer(DocRow doc) => CanPrepareOwnedLegalTransfer(doc) &&
        _sqlConnectionString is { } connection && ScopedShellNonce is { } nonce &&
        ScopedShellCursor is { IsPartial: false } floor &&
        PageHost.Content is EstimateView view && view.OffersOwnedLegalTransfer(connection, nonce, floor) &&
        IsCurrentEstimatePage(doc.Id, doc.ObjectId, view);

    private void PrepareOwnedLegalTransferFromTree(DocRow doc, Func<bool> targetCurrent)
    {
        if (!targetCurrent() || !CanPrepareOwnedLegalTransfer(doc) || !CanLeaveScopedEstimate() ||
            _sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { } displayed) return;
        OpenEstimate(doc.Id);
        if (!targetCurrent() || PageHost.Content is not EstimateView view ||
            !IsCurrentEstimatePage(doc.Id, doc.ObjectId, view) ||
            NavigationTree.SelectedItem is not { } selected || !_documentNodes.TryGetValue(doc.Id, out var node) ||
            !ReferenceEquals(selected, node)) return;
        var visit = _estimateOpenGeneration;
        view.RunAfterOwnedEstimateRead(doc, connection, nonce, () =>
        {
            if (visit != _estimateOpenGeneration || !targetCurrent() ||
                !ReferenceEquals(NavigationTree.SelectedItem, node) ||
                _sqlConnectionString != connection || ScopedShellNonce != nonce ||
                ScopedShellCursor?.IsCompletedContinuationOf(displayed) != true) return Task.CompletedTask;
            if (CanOfferOwnedLegalTransfer(doc)) return RunOwnedLegalTransferAsync(doc);
            var reason = OwnedLegalTransferMenuIssue(doc) ?? "Перенос недоступен для текущего снимка приложения. Обновите список и повторите.";
            StatusText.Text = reason;
            // The navigation status text is collapsed in the ordinary workspace.
            // Report the refused command to the user rather than silently returning.
            MessageBox.Show(this, reason, LegalTransferCaption, MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.CompletedTask;
        }, showEstimateTab: false);
    }

    private async Task RunOwnedLegalTransferAsync(DocRow doc)
    {
        if (!CanOfferOwnedLegalTransfer(doc) || _sqlConnectionString is not { } connection ||
            ScopedShellNonce is not { } nonce || ScopedShellCursor is not { } cursor ||
            _serverConn is not { } server ||
            _objects.SingleOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } source) return;

        var page = PageHost.Content;
        var visit = _estimateOpenGeneration;
        var generation = _navigationDataGeneration;
        bool ViewCurrent() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
            ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content) &&
            visit == _estimateOpenGeneration && generation == _navigationDataGeneration &&
            CurrentMode == NavigationMode.Contracts && ScopedShellCursor?.IsCompletedContinuationOf(cursor) == true &&
            !_objectCardTransitionPending && !ArchiveSharesBusyShell() && !HasKpApplicationToSettle &&
            !HasKpCopyToSettle && !_objectArchiveBusy && _objectArchivePending is null &&
            !_kpArchiveBusy && _kpArchivePending is null && !_emptyKpTrashBusy && _emptyKpTrashPending is null &&
            _objects.Any(o => ReferenceEquals(o, source)) && DocumentLocallyCurrent(doc) &&
            CanStartDocumentMutation(doc) && CanLeaveScopedEstimate();

        var disabled = false;
        _legalTransferBusy = true;
        try
        {
            if (!ViewCurrent()) throw new SqlWriteDependencyException("Завершите текущую правку и откройте перенос снова.");
            var occupied = _docs.Select(d => d.ObjectId).ToHashSet();
            var candidates = _objects.Where(o => !o.Archived && o.Id != source.Id && !occupied.Contains(o.Id))
                .OrderBy(o => o.Name).ToArray();
            if (candidates.Length == 0) throw new SqlWriteDependencyException("Нет другой пустой действующей карточки.");
            var destination = PickContractTransferDestination(doc, candidates, $"Из карточки «{source.Name}».",
                "Переносится приложение со связанными ДС в пустую карточку. Состав и связи будут проверены перед подтверждением.",
                action: "Проверить");
            if (destination is null) return;
            bool DestinationCurrent() => ViewCurrent() && _objects.Any(o => ReferenceEquals(o, destination)) &&
                !_docs.Any(d => d.ObjectId == destination.Id);
            if (!DestinationCurrent()) throw new SqlWriteDependencyException("Исходная карточка или назначение изменились.");
            StatusText.Text = "Проверяются исходная карточка и назначение…";
            var basis = await SqlServerWorkspace.CaptureOwnedTransferAsync(connection, nonce, doc.Id, source.Id, destination.Id, cursor);
            var moving = basis.Documents.Select(d => checked((int)d.Id)).ToHashSet();
            bool Ready() => DestinationCurrent() && basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
                moving.All(id => _docs.Any(d => d.Id == id && d.ObjectId == source.Id && CanStartDocumentMutation(d)));
            if (!Ready() || basis.Source.Id != source.Id || basis.Destination.Id != destination.Id ||
                !Equals(basis.Source.Name.Value, source.Name) || !Equals(basis.Destination.Name.Value, destination.Name) ||
                basis.SourceLegalId != doc.LegalIdentity?.AgreementId || !moving.Contains(doc.Id))
                throw new SqlWriteDependencyException("Состав приложения или реквизиты изменились. Обновите список.");

            if (MessageBox.Show(this, $"Перенести приложение и связанные ДС ({moving.Count} док.) " +
                $"из «{source.Name}» в «{destination.Name}»?\nДоговор: {basis.Legal.Caption}.\n" +
                "Отменить перенос одной кнопкой нельзя.", LegalTransferCaption,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                StatusText.Text = "Перенос отменён.";
                return;
            }
            if (!RootLayout.IsEnabled || !Ready())
                throw new SqlWriteDependencyException("Карточка, назначение или открытая смета изменились.");
            CancelNavigationRefresh();
            RootLayout.IsEnabled = false;
            disabled = true;
            if (!Ready()) throw new SqlWriteDependencyException("Владелец переноса изменился перед записью.");

            InstallLegalTransferCloseGuard();
            var command = new TransferCommand(nonce, basis, Guid.NewGuid(), _legalTransferSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_legalTransferSession, basis.Cursor.ProtocolEpoch,
                submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
            var pending = new PendingLegalTransfer(connection, nonce, server, basis.Cursor, page, visit, generation,
                doc.Id, source, destination, moving, command);
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            StatusText.Text = "Запись переноса…";
            _legalTransferPending = pending;
            try
            {
                ticket = _shellTrashOrder.Reserve();
                var completion = queue.EnqueueScoped(prepared, ticket);
                if (ticket.HasQueueAdmission)
                {
                    if (_openDocumentId is int open && moving.Contains(open) && ReferenceEquals(PageHost.Content, page))
                    {
                        ShowEmptyPage(); // Do not leave a moved document editable under its former object.
                        pending = pending with { Page = PageHost.Content, Visit = _estimateOpenGeneration };
                        _legalTransferPending = pending;
                    }
                    foreach (var id in moving)
                    {
                        _estimateCache.Remove(id);
                        _estimateCacheOrder.Remove(id);
                    }
                }
                ack = await completion;
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _legalTransferPending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if (!ack.RequiresScopedReconciliation(_legalTransferSession, command.Intent) && !ack.Saved)
            {
                _legalTransferPending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Сервер отклонил перенос.");
            }
            if (SqlWriteReceipt.IsConfirmed(_legalTransferSession, command.Intent, ack.ScopedResult))
                _legalTransferPending = pending with { Confirmed = ack.ScopedResult };
            await FinishOwnedLegalTransferAsync();
        }
        catch (Exception ex) { ReportLegalTransferFailure(ex); }
        finally
        {
            if (disabled && !_startupClosed) RootLayout.IsEnabled = true;
            _legalTransferBusy = false;
        }
    }

    private void InstallLegalTransferCloseGuard()
    {
        if (_legalTransferCloseGuard) return;
        Closing += (_, args) =>
        {
            if (!HasLegalTransferToSettle) return;
            args.Cancel = true;
            StatusText.Text = "Дождитесь записи или сверьте перенос приложения через F5.";
        };
        _legalTransferCloseGuard = true;
    }

    private async Task RecoverOwnedLegalTransferAsync()
    {
        if (_legalTransferBusy || _legalTransferPending is null) return;
        _legalTransferBusy = true;
        try { await FinishOwnedLegalTransferAsync(); }
        catch (Exception ex) { ReportLegalTransferFailure(ex); }
        finally { _legalTransferBusy = false; }
    }

    private void ReportLegalTransferFailure(Exception ex)
    {
        LogError(ex);
        if (_startupClosed) return;
        var message = _legalTransferPending is null ? ex.Message :
            "Исход переноса пока не подтверждён. Нажмите F5 для сверки: запись не повторится. " + ex.Message;
        StatusText.Text = message;
        MessageBox.Show(this, message, LegalTransferCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task FinishOwnedLegalTransferAsync()
    {
        var pending = _legalTransferPending!;
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString &&
            pending.Nonce == ScopedShellNonce && ReferenceEquals(pending.Server, _serverConn) &&
            ScopedShellCursor?.IsCompletedContinuationOf(pending.Cursor) == true;
        if (!SameShell()) throw new SqlWriteDependencyException("Для сверки откройте исходное подключение S-01.");
        var command = pending.Command;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_legalTransferSession, command.Intent, result, journalOnly: true))
        {
            _legalTransferPending = null;
            StatusText.Text = "Перенос не выполнен. Для новой попытки снова откройте команду.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_legalTransferSession, command.Intent, result);
        _legalTransferPending = pending with { Confirmed = result };

        // After a durable ACK this is no longer an unknown write. Never re-submit it,
        // even when a peer change supersedes the expected two-sided physical image.
        const string refresh = "Сервер подтвердил запись переноса. Текущее расположение здесь не сверено. Обновите список (F5).";
        (Workspace.ScopedObjectNavigation Source, Workspace.ScopedObjectNavigation Destination, long LegalId) fresh;
        try
        {
            var shown = RequireScopedShellCursor();
            fresh = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
            {
                var (legal, next) = command.ReadConfirmedTargetLegalIdInSnapshot(conn, tx, _legalTransferSession, result, ct, shown);
                var source = Workspace.ReadScopedObjectNavigation(conn, tx, pending.Source.Id, null, next, ct);
                var destination = Workspace.ReadScopedObjectNavigation(conn, tx, pending.Destination.Id, pending.Document, next, ct);
                return (source, destination, legal);
            }, default);
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (SameShell()) StatusText.Text = refresh;
            return;
        }
        finally { _legalTransferPending = null; }

        bool SamePage(long dataGeneration) => SameShell() && pending.Visit == _estimateOpenGeneration &&
            dataGeneration == _navigationDataGeneration && ReferenceEquals(pending.Page, PageHost.Content) &&
            CurrentMode == NavigationMode.Contracts && CanLeaveScopedEstimate();
        var ids = fresh.Source.Documents.Concat(fresh.Destination.Documents).Select(d => d.Id).ToHashSet();
        if (!SamePage(pending.Generation) || !fresh.Destination.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            fresh.Source.Documents.Any(d => pending.Documents.Contains(d.Id)) ||
            !pending.Documents.SetEquals(fresh.Destination.Documents.Where(d => d.LegalIdentity?.AgreementId == fresh.LegalId).Select(d => d.Id)) ||
            _docs.Any(d => d.ObjectId != pending.Source.Id && d.ObjectId != pending.Destination.Id && ids.Contains(d.Id)) ||
            fresh.Destination.Documents.SingleOrDefault(d => d.Id == pending.Document) is not { Kind: "main", IsStage: false } target)
        {
            if (SameShell()) StatusText.Text = refresh;
            return;
        }
        PublishScopedObjectRows(fresh.Source);
        PublishScopedObjectRows(fresh.Destination);
        if (!SamePage(pending.Generation + 2)) return;
        var moved = $"Приложение перенесено в «{fresh.Destination.Object.Name}».";
        try
        {
            OpenScopedEstimate(target, pending.Connection, pending.Nonce, rebuildTree: true);
            if (SameShell()) StatusText.Text = moved;
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (!SameShell()) return;
            RefreshNavigation();
            StatusText.Text = moved + " Откройте его из списка договоров.";
        }
    }
}
