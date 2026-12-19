using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using ApplicationCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpApplicationCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _kpApplicationSession = Guid.NewGuid();
    private bool _kpApplicationBusy, _kpApplicationCloseGuard;
    private PendingKpApplication? _kpApplicationPending;
    private sealed record PendingKpApplication(DocRow Original, string Connection, string Nonce,
        SqlWriteFeedCursor Cursor, object? Page, long Visit, long Generation,
        ApplicationCommand Command, SqlWriteExecutionResult? Confirmed = null);

    internal bool CanOfferOwnedKpApplication(DocRow doc) =>
        !_startupClosed && !_kpApplicationBusy && ScopedShellNonce is not null &&
        ScopedShellCursor is { IsPartial: false } &&
        (_kpApplicationPending is { } pending ? pending.Original.Id == doc.Id :
            doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, Locked: false,
                BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } } &&
            CurrentMode == NavigationMode.Kp && _objects.Any(o => o.Id == doc.ObjectId && !o.Archived));

    internal async Task RunOwnedKpApplicationAsync(DocRow doc)
    {
        if (_kpApplicationBusy || _startupClosed) return;
        if (_kpApplicationPending is not null)
        {
            await RecoverKpApplicationAsync();
            return; // A recovery command cannot submit or open a replacement write.
        }
        if (!CanOfferOwnedKpApplication(doc) || _sqlConnectionString is not { } connection ||
            ScopedShellNonce is not { } nonce || ScopedShellCursor is not { } cursor)
        {
            ShowKpApplicationMessage("Оформление требует обычного неподписанного КП и подтверждённого режима S-01.");
            return;
        }

        var page = PageHost.Content;
        var visit = _estimateOpenGeneration;
        var generation = _navigationDataGeneration;
        bool Current() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
            visit == _estimateOpenGeneration && generation == _navigationDataGeneration &&
            ReferenceEquals(PageHost.Content, page) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
            CurrentMode == NavigationMode.Kp && CanLeaveScopedEstimate() && !_objectCardTransitionPending &&
            !ArchiveSharesBusyShell() && _kpArchivePending is null && !_kpArchiveBusy &&
            ScopedShellCursor?.IsCompletedContinuationOf(cursor) == true;
        var disabled = false;
        _kpApplicationBusy = true;
        try
        {
            if (!Current()) throw new SqlWriteDependencyException("Сначала завершите текущую правку и сверку КП.");
            var captured = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: cursor);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(cursor) ||
                    !checkpoint.EnabledKinds.Contains(ApplicationCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Оформление к существующему юридическому договору не допущено на этом подключении S-01.");
                return (checkpoint.Cursor, Form: ApplicationCommand.CaptureFormInSnapshot(conn, tx,
                    checkpoint.Cursor.ProtocolEpoch, doc, ct));
            }, default);
            if (!Current() || !captured.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("КП изменилось. Откройте оформление заново.");

            var info = captured.Form.Info;
            var title = _objects.Single(o => o.Id == doc.ObjectId).Name;
            var dialog = new ContractDialog(title, info, captured.Form.Companies,
                [new ObjectTag(info.Form, info.Form)], [], makeContract: true) { Owner = this };
            dialog.CaptionText.Text = "Оформить как приложение к существующему договору";
            dialog.KindCombo.IsEnabled = dialog.TagCombo.IsEnabled = false;
            dialog.ConfigureAgreements(captured.Form.Cards);
            if (dialog.ShowDialog() != true) return;
            if (!Current() || !captured.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                dialog.Result is not { Kind: "main", AgreementId: long agreement, BaseContractId: null } value ||
                !captured.Form.BasisByCard.TryGetValue(agreement, out var basis))
                throw new SqlWriteDependencyException("КП или выбранный договор изменились. Откройте оформление заново.");

            var input = new ContractProperties(value.Kind, value.Number, value.Date, value.Name, value.CompanyId,
                value.BaseContractId, value.VatRate, value.Note, value.Form)
                { AgreementId = value.AgreementId, AnnexNumber = value.AnnexNumber };
            var command = new ApplicationCommand(nonce, basis, input, Guid.NewGuid(), _kpApplicationSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            CancelNavigationRefresh();
            if (!RootLayout.IsEnabled || !Current()) throw new SqlWriteDependencyException("Владелец КП изменился.");
            disabled = true;
            RootLayout.IsEnabled = false;
            if (!Current() || !captured.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Владелец КП изменился перед записью.");

            InstallKpApplicationCloseGuard();
            var pending = new PendingKpApplication(doc, connection, nonce, captured.Cursor, page, visit, generation, command);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_kpApplicationSession,
                captured.Cursor.ProtocolEpoch, submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            _kpApplicationPending = pending;
            try
            {
                ticket = _shellTrashOrder.Reserve();
                var completion = queue.EnqueueScoped(prepared, ticket);
                if (ticket.HasQueueAdmission)
                {
                    if (_openDocumentId == doc.Id && ReferenceEquals(PageHost.Content, page))
                    {
                        // A pending conversion must not leave the old KP editable.
                        ShowEmptyPage();
                        pending = pending with { Page = PageHost.Content, Visit = _estimateOpenGeneration };
                        _kpApplicationPending = pending;
                    }
                    _estimateCache.Remove(doc.Id);
                    _estimateCacheOrder.Remove(doc.Id);
                }
                ack = await completion;
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _kpApplicationPending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if (!ack.RequiresScopedReconciliation(_kpApplicationSession, command.Intent) && !ack.Saved)
            {
                _kpApplicationPending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Оформление отклонено.");
            }
            if (SqlWriteReceipt.IsConfirmed(_kpApplicationSession, command.Intent, ack.ScopedResult))
                _kpApplicationPending = pending with { Confirmed = ack.ScopedResult };
            await FinishKpApplicationAsync();
        }
        catch (Exception ex) { ReportKpApplicationFailure(ex); }
        finally
        {
            if (disabled && !_startupClosed) RootLayout.IsEnabled = true;
            _kpApplicationBusy = false;
        }
    }

    private void InstallKpApplicationCloseGuard()
    {
        if (_kpApplicationCloseGuard) return;
        Closing += (_, args) =>
        {
            if (!_kpApplicationBusy && _kpApplicationPending is null) return;
            args.Cancel = true;
            StatusText.Text = "Сначала дождитесь записи или сверьте оформление КП через F5.";
        };
        _kpApplicationCloseGuard = true;
    }

    internal async Task RecoverKpApplicationAsync()
    {
        if (_kpApplicationBusy || _kpApplicationPending is null) return;
        _kpApplicationBusy = true;
        try { await FinishKpApplicationAsync(); }
        catch (Exception ex) { ReportKpApplicationFailure(ex); }
        finally { _kpApplicationBusy = false; }
    }

    internal bool HasKpApplicationToSettle => _kpApplicationBusy || _kpApplicationPending is not null;

    internal bool KpApplicationAffects(int documentId) => _kpApplicationPending is { } pending &&
        pending.Original.Id == documentId && pending.Nonce == ScopedShellNonce && pending.Connection == _sqlConnectionString;

    private void ReportKpApplicationFailure(Exception error)
    {
        LogError(error);
        var reason = error is Microsoft.Data.SqlClient.SqlException { Number: 8622 }
            ? "SQL Server не подтвердил адресный поиск документов (8622). Попросите администратора проверить индексы оформления."
            : error.Message;
        ShowKpApplicationMessage(_kpApplicationPending is null ? reason :
            "Результат оформления не сверён. Нажмите F5; запись не будет повторена. " + reason);
    }

    private void ShowKpApplicationMessage(string message)
    {
        if (_startupClosed) return;
        StatusText.Text = "Оформление КП: " + message;
        MessageBox.Show(this, message, "Оформление КП", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task FinishKpApplicationAsync()
    {
        var pending = _kpApplicationPending!;
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString &&
            pending.Nonce == ScopedShellNonce && ScopedShellCursor?.IsCompletedContinuationOf(pending.Cursor) == true;
        bool SamePage(long dataGeneration) => SameShell() && pending.Visit == _estimateOpenGeneration &&
            dataGeneration == _navigationDataGeneration && ReferenceEquals(pending.Page, PageHost.Content) &&
            CurrentMode == NavigationMode.Kp && CanLeaveScopedEstimate() && CanStartDocumentMutation(pending.Original);
        if (!SameShell()) throw new SqlWriteDependencyException("Для сверки вернитесь к исходному подключению S-01.");
        var command = pending.Command;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        // Do not settle or report a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_kpApplicationSession, command.Intent, result, journalOnly: true))
        {
            _kpApplicationPending = null;
            if (SameShell()) ShowKpApplicationMessage("КП не оформлено. Чтобы попытаться снова, откройте команду заново.");
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_kpApplicationSession, command.Intent, result);
        _kpApplicationPending = pending with { Confirmed = result };
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после подтверждения.");
        var shown = RequireScopedShellCursor();
        var loaded = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
        {
            var next = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown);
            if (!next.IsCompletedContinuationOf(pending.Cursor))
                throw new SqlWriteDependencyException("Изменилось поколение истории оформления.");
            if (!command.MatchesPublished(conn, tx, result, ct)) return null;
            return Workspace.ReadScopedObjectNavigation(conn, tx, pending.Original.ObjectId, pending.Original.Id, next, ct);
        }, default);
        _kpApplicationPending = null;
        if (!SamePage(pending.Generation) || loaded is not { } fresh ||
            !fresh.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            fresh.Documents.SingleOrDefault(d => d.Id == pending.Original.Id) is not { Kind: "main" } target)
        {
            if (SameShell()) StatusText.Text = "Оформление записано; текущая страница или данные изменились. Обновите список (F5).";
            return;
        }
        PublishScopedObjectRows(fresh);
        if (SamePage(pending.Generation + 1) && _docs.Any(d => ReferenceEquals(d, target)))
            OpenScopedEstimate(target, pending.Connection, pending.Nonce, rebuildTree: true);
        else if (SameShell())
        {
            RefreshNavigation();
            StatusText.Text = "КП оформлено. Откройте его в «Договорах».";
        }
    }
}
