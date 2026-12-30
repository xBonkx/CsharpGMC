using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using ArchiveCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _objectArchiveSession = Guid.NewGuid();
    private bool _objectArchiveBusy, _objectArchiveCloseGuard;
    private PendingObjectArchive? _objectArchivePending;
    private sealed record PendingObjectArchive(string Connection, string Nonce, ArchiveCommand Command,
        long SelectionGeneration, object? Page, NavigationMode Mode, SqlWriteExecutionResult? Confirmed = null);

    private bool CanOfferOwnedObjectArchive(ObjectRow obj) => !_startupClosed && ScopedShellNonce is not null &&
        !_objectArchiveBusy && _objectArchivePending is null && (CurrentMode != NavigationMode.Archive || obj.Archived);

    private bool ArchiveObjectHasPendingEditors(int objectId) =>
        _docs.Any(d => d.ObjectId == objectId && !CanStartDocumentMutation(d));

    // Stable menu advertisement is independent of transient activity. Check
    // the precise current object at invocation and through pre-queue
    // awaits/modals. These checks must not reject their own _objectArchiveBusy flag.
    private bool ObjectArchiveMutationReady(ObjectRow obj) =>
        !_objectCardTransitionPending && _objects.Any(o => Equals(o, obj)) &&
        _ownedPageRenameDraft is null && !_objectHeaderBusy && _objectHeaderPending is null &&
        !ArchiveSharesBusyShell() && !_kpArchiveBusy && _kpArchivePending is null &&
        !ArchiveObjectHasPendingEditors(obj.Id);

    private bool CanBeginOwnedObjectArchive(ObjectRow obj) => CanOfferOwnedObjectArchive(obj) &&
        _sqlConnectionString is not null && ScopedShellCursor is not null && ObjectArchiveMutationReady(obj);

    private void ReportObjectArchiveAdmissionRefusal()
    {
        if (_startupClosed) return;
        StatusText.Text = _ownedPageRenameDraft is not null
            ? "Завершите или отмените переименование объекта перед изменением архива."
            : "Объект изменился или выполняется другая операция. Повторите после её завершения.";
    }

    private async Task RunOwnedObjectArchiveAsync(ObjectRow shown, bool changeYear)
    {
        if (!CanBeginOwnedObjectArchive(shown) || ScopedShellNonce is not { } nonce ||
            _sqlConnectionString is not { } connection || changeYear && !shown.Archived)
        {
            ReportObjectArchiveAdmissionRefusal();
            return;
        }
        var generation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        var page = PageHost.Content;
        var mode = CurrentMode;
        bool Current() => !_startupClosed && nonce == ScopedShellNonce && connection == _sqlConnectionString &&
            generation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration &&
            ReferenceEquals(PageHost.Content, page) && mode == CurrentMode && ObjectArchiveMutationReady(shown);
        if (!Current()) { ReportObjectArchiveAdmissionRefusal(); return; }

        if (!_objectArchiveCloseGuard)
        {
            Closing += (_, args) =>
            {
                if (!_objectArchiveBusy && _objectArchivePending is null) return;
                args.Cancel = true;
                StatusText.Text = "Завершите запись или сверьте архив папки через F5.";
            };
            _objectArchiveCloseGuard = true;
        }

        _objectArchiveBusy = true;
        var enabled = RootLayout.IsEnabled;
        var disabled = false;
        try
        {
            var basis = await ArchiveCommand.CaptureAsync(connection, nonce, RequireScopedShellCursor(), shown);
            if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
            {
                ReportObjectArchiveAdmissionRefusal();
                return;
            }
            var action = shown.Archived ? ArchiveCommand.Action.Restore : ArchiveCommand.Action.Archive;
            int? year = null;
            if (changeYear)
            {
                if (!shown.Archived) return;
                var current = (basis.State.ArchivedOn ?? basis.Today).Year;
                var dialog = new ArchiveYearDialog(shown.Name, current, basis.Today.Year) { Owner = this };
                if (dialog.ShowDialog() != true || dialog.Year == current) return;
                year = dialog.Year;
                action = ArchiveCommand.Action.Year;
            }
            else if (!shown.Archived)
            {
                var preview = string.Join("\n", basis.Documents.Take(12).Select(d => "• " + d.NavigationName));
                if (basis.Documents.Count > 12) preview += $"\n… ещё {basis.Documents.Count - 12}";
                var question = $"Архивировать ВСЮ папку «{shown.Name}»?\n\n" +
                    $"Будут скрыты из работы все документы ({basis.Documents.Count}), включая КП, договоры, ДС и этапы.\n" +
                    preview + $"\n\nВ архиве {basis.Today.Year} года. Ничего не удаляется. Это не архивирование отдельной сметы.";
                if (MessageBox.Show(this, question, "Архивирование папки", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }
            var command = new ArchiveCommand(nonce, basis, action, year, Guid.NewGuid(), _objectArchiveSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Папка изменилась после подтверждения.");
            CancelNavigationRefresh();
            disabled = true;
            RootLayout.IsEnabled = false;
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_objectArchiveSession, basis.Cursor.ProtocolEpoch,
                input => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, input))));
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            var pending = new PendingObjectArchive(connection, nonce, command, generation, page, mode);
            try
            {
                if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                    throw new SqlWriteDependencyException("Папка изменилась перед записью.");
                _objectArchivePending = pending;
                ticket = _shellTrashOrder.Reserve();
                ack = await queue.EnqueueScoped(prepared, ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _objectArchivePending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if (!ack.RequiresScopedReconciliation(_objectArchiveSession, command.Intent) && !ack.Saved)
            {
                _objectArchivePending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Операция отменена.");
            }
            if (SqlWriteReceipt.IsConfirmed(_objectArchiveSession, command.Intent, ack.ScopedResult))
                _objectArchivePending = pending with { Confirmed = ack.ScopedResult };
            await FinishOwnedObjectArchiveAsync();
        }
        catch (Exception ex) { ReportOwnedObjectArchiveError(ex); }
        finally
        {
            if (disabled && !_startupClosed) RootLayout.IsEnabled = enabled;
            _objectArchiveBusy = false;
        }
    }

    private async Task RecoverOwnedObjectArchiveAsync()
    {
        if (_objectArchiveBusy || _objectArchivePending is null) return;
        _objectArchiveBusy = true;
        try { await FinishOwnedObjectArchiveAsync(); }
        catch (Exception ex) { ReportOwnedObjectArchiveError(ex); }
        finally { _objectArchiveBusy = false; }
    }

    private void ReportOwnedObjectArchiveError(Exception ex)
    {
        LogError(ex);
        if (!_startupClosed) StatusText.Text = _objectArchivePending is null ? ex.Message :
            "Результат архива папки не опубликован. Нажмите F5 для сверки без повторной записи. " + ex.Message;
    }

    private async Task FinishOwnedObjectArchiveAsync()
    {
        var pending = _objectArchivePending!;
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString && pending.Nonce == ScopedShellNonce;
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение S-01.");
        var command = pending.Command;
        var id = checked((int)command.Original.State.Id);
        var generation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        var mode = CurrentMode;
        var page = PageHost.Content;
        var outcome = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        if (SqlWriteReceipt.IsConfirmedNonApplication(_objectArchiveSession, command.Intent, outcome, journalOnly: true))
        {
            _objectArchivePending = null;
            if (SameShell()) StatusText.Text = "Операция с архивом папки не выполнена.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_objectArchiveSession, command.Intent, outcome);
        _objectArchivePending = pending with { Confirmed = outcome };
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение сменилось до чтения результата.");
        bool SameTarget() => SameShell() && generation == _estimateOpenGeneration &&
            dataGeneration == _navigationDataGeneration && mode == CurrentMode &&
            ReferenceEquals(page, PageHost.Content);
        var displayed = RequireScopedShellCursor();
        var loaded = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, token) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
            if (!cursor.IsCompletedContinuationOf(command.Original.Cursor))
                throw new SqlWriteDependencyException("Изменилось поколение истории архива.");
            var matches = command.IsPublished(conn, tx, _objectArchiveSession, outcome, token);
            if (matches)
            {
                var wanted = command.Operation == ArchiveCommand.Action.Restore ? (NavigationMode?)null : NavigationMode.Archive;
                var card = Workspace.ReadScopedObjectNavigation(conn, tx, id, null, cursor, token, wanted);
                return (Cursor: cursor, Card: (Workspace.ScopedObjectNavigation?)card,
                    All: ((List<ObjectRow> Objects, List<DocRow> Documents)?)null, Matches: true);
            }
            var all = Workspace.ReadOwnedNavigationProjection(conn, tx, token);
            return (Cursor: cursor, Card: (Workspace.ScopedObjectNavigation?)null,
                All: ((List<ObjectRow> Objects, List<DocRow> Documents)?)all, Matches: false);
        }, default);
        if (!SameTarget() || !loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            ArchiveObjectHasPendingEditors(id))
            throw new SqlWriteDependencyException("Владелец навигации или состояние редактора изменились.");
        var follow = pending.SelectionGeneration == generation && ReferenceEquals(PageHost.Content, pending.Page) &&
            pending.Mode == mode;
        var expectedGeneration = generation;
        var expectedPage = PageHost.Content;
        var expectedDocument = _openDocumentId;
        var expectedObject = _selectedObject?.Id;
        if (expectedDocument is int open && _docs.Any(d => d.Id == open && d.ObjectId == id))
        {
            // ShowEmptyPage deliberately advances the generation once. Any
            // other synchronous page/selection change must suppress the result.
            expectedGeneration++;
            expectedPage = null;
            expectedDocument = null;
            expectedObject = null;
            ShowEmptyPage();
        }
        bool SamePublicationOwner(long version) => SameShell() && _navigationDataGeneration == version &&
            _estimateOpenGeneration == expectedGeneration && ReferenceEquals(PageHost.Content, expectedPage) &&
            _openDocumentId == expectedDocument && _selectedObject?.Id == expectedObject &&
            CurrentMode == mode && !_objectCardTransitionPending;
        if (!SamePublicationOwner(dataGeneration) || !loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            ArchiveObjectHasPendingEditors(id))
            throw new SqlWriteDependencyException("Владелец изменился перед публикацией архива.");
        var freshDocuments = loaded.Card?.Documents ?? loaded.All?.Documents ?? [];
        foreach (var member in _docs.Concat(freshDocuments).Where(d => d.ObjectId == id)
                     .Select(d => d.Id).Distinct().ToArray())
        {
            _estimateCache.Remove(member);
            _estimateCacheOrder.Remove(member);
        }
        if (loaded.Card is { } fresh) PublishScopedObjectRows(fresh);
        else if (loaded.All is { } navigation)
        {
            RetainScopedNavigationCursor(loaded.Cursor);
            ++_navigationDataGeneration;
            ApplyNavigationData(navigation.Objects, navigation.Documents);
        }
        _objectArchivePending = null;
        if (follow && loaded.Card is { } card && SamePublicationOwner(dataGeneration + 1) &&
            ReferenceEquals(ScopedShellCursor, loaded.Cursor) && PageHost.Content is not EstimateView { CanTransferDocument: false })
            SelectObjectFromNavigation(card.Object, scopedNavigation: card);
        else RefreshNavigation();
        StatusText.Text = !loaded.Matches ? "Операция подтверждена журналом, но состояние папки уже изменилось." :
            command.Operation == ArchiveCommand.Action.Restore ? "Объект возвращён в работу." :
            $"Объект в архиве {command.PlannedDate!.Value.Year} года.";
    }
}
