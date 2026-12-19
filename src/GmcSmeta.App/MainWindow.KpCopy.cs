using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _kpCopySession = Guid.NewGuid();
    private bool _kpCopyBusy, _kpCopyCloseGuard;
    private PendingKpCopy? _kpCopyPending;
    private sealed record KpCopyOrigin(DocumentFileRoute Route, object Server, object? Page, DocRow Source,
        ObjectRow Folder, long Generation);
    private sealed record PendingKpCopy(KpCopyOrigin Origin, SqlKpCopyCommand Command,
        SqlWriteExecutionResult? Confirmed = null);

    private bool HasKpCopyToSettle => _kpCopyBusy || _kpCopyPending is not null;

    private static bool OrdinaryCopyKp(DocRow doc) =>
        doc is { Kind: "kp", IsStage: false, StageNo: 0, StageRest: false, IsKpArchived: false,
            BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } };

    internal bool CanOfferOwnedKpCopy(DocRow doc) =>
        !_startupClosed && !_kpCopyBusy && ScopedShellNonce is not null &&
        ScopedShellCursor is { IsPartial: false } && CurrentMode == NavigationMode.Kp &&
        (_kpCopyPending is { } pending
            ? pending.Origin.Source.Id == doc.Id && pending.Origin.Source.ObjectId == doc.ObjectId
            : OrdinaryCopyKp(doc) && _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
                CanStartDocumentMutation(doc));

    private bool KpCopyShellCurrent(KpCopyOrigin origin) =>
        !_startupClosed && ReferenceEquals(origin.Server, _serverConn) &&
        origin.Route.Connection == _sqlConnectionString && origin.Route.Nonce == ScopedShellNonce &&
        ScopedShellCursor?.IsCompletedContinuationOf(origin.Route.Cursor) == true;

    private bool KpCopyViewCurrent(KpCopyOrigin origin, long generation) =>
        KpCopyShellCurrent(origin) && DocumentFileRouteCurrent(origin.Route) && DocumentsWorkspaceSurface.IsVisible &&
        ReferenceEquals(PageHost.Content, origin.Page) && CurrentMode == NavigationMode.Kp &&
        _navigationDataGeneration == generation && !_objectCardTransitionPending;

    private void GuardOwnedKpCopyClose(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !HasKpCopyToSettle) return;
        args.Cancel = true;
        if (!_startupClosed) StatusText.Text = "Дождитесь сохранения или нажмите F5 для сверки копии КП.";
    }

    private void ReportOwnedKpCopyFailure(Exception ex, bool showDialog)
    {
        LogError(ex);
        if (_startupClosed) return;
        var reason = ex is Microsoft.Data.SqlClient.SqlException { Number: 8622 }
            ? "SQL не смог адресно прочитать исходное КП (8622). Проверьте индексы для S‑01."
            : ex.Message;
        var message = _kpCopyPending is null ? "Копия КП: " + reason :
            "Результат копирования пока не подтверждён. Нажмите F5 для сверки без повторной записи. " + reason;
        StatusText.Text = message;
        if (showDialog) MessageBox.Show(this, message, "Создать копию КП", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async Task RunOwnedKpCopyAsync(DocRow doc, string nonce)
    {
        if (_kpCopyBusy || _startupClosed || nonce != ScopedShellNonce) return;
        if (!_kpCopyCloseGuard)
        {
            Closing += GuardOwnedKpCopyClose;
            _kpCopyCloseGuard = true;
        }
        var allowed = CanOfferOwnedKpCopy(doc);
        var visit = _estimateOpenGeneration;
        var page = PageHost.Content;
        _kpCopyBusy = true;
        try
        {
            if (_kpCopyPending is { } previous)
            {
                var sameSource = previous.Origin.Source.Id == doc.Id && previous.Origin.Source.ObjectId == doc.ObjectId;
                await FinishOwnedKpCopyAsync(previous, allowOpen: sameSource);
                return; // A recovery command cannot open a new form or repeat the INSERT.
            }
            if (!allowed || !CanLeaveScopedEstimate() || _serverConn is not { } server ||
                _sqlConnectionString is not { } connection ||
                _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } folder ||
                CaptureDocumentFileRoute(connection) is not { Nonce: not null, Cursor: { } floor } route)
                throw new SqlWriteDependencyException("Откройте обычное КП без незавершённых правок.");

            var origin = new KpCopyOrigin(route, server, PageHost.Content, doc, folder, _navigationDataGeneration);
            bool OriginalCurrent() => KpCopyViewCurrent(origin, origin.Generation) &&
                _objects.Any(o => ReferenceEquals(o, folder)) && DocumentLocallyCurrent(doc) &&
                CanStartDocumentMutation(doc) && !ArchiveSharesBusyShell() && !HasKpApplicationToSettle &&
                !_kpArchiveBusy && _kpArchivePending is null && !_objectArchiveBusy && _objectArchivePending is null;
            if (!OriginalCurrent()) throw new SqlWriteDependencyException("Сначала завершите текущую команду или обновите список.");
            var basis = await SqlKpCopyCommand.CaptureAsync(connection, nonce, doc.ObjectId, doc.Id, floor);
            if (!OriginalCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                basis.ObjectId != doc.ObjectId || basis.SourceId != doc.Id || basis.Name != folder.Name ||
                !Equals(DocumentMetadata(doc), DocumentMetadata(basis.SourceDocument)))
                throw new SqlWriteDependencyException("Исходное КП изменилось. Откройте копирование заново.");

            var dialog = new ContractDialog(basis.Name, [(doc.Id, basis.SourceDocument.Title, "kp")],
                basis.Companies, [new ObjectTag("", "— обычный")], kind: "kp", copyFromId: doc.Id,
                defaultCompany: basis.SourceCompanyId ?? 0L, allowCopy: true, allowExcelImport: false) { Owner = this };
            dialog.Title = dialog.CaptionText.Text = "Создать копию КП (вариант)";
            dialog.KindCombo.IsEnabled = dialog.EmptyRadio.IsEnabled =
                dialog.CopyRadio.IsEnabled = dialog.SourceCombo.IsEnabled = false;
            if (dialog.ShowDialog() != true) return;
            if (dialog.ImportExcelRequested ||
                dialog.Result is not { Kind: "kp", BaseContractId: null, AgreementId: null, AnnexNumber: "" } value ||
                value.CopyFrom != doc.Id || !OriginalCurrent() ||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Источник или параметры копии изменились. Откройте команду заново.");

            var input = new SqlServerWorkspace.NewContractData("kp", value.Number, value.Date, value.Name, value.CompanyId, null);
            var command = new SqlKpCopyCommand(nonce, basis, input, Guid.NewGuid(), _kpCopySession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_kpCopySession, basis.Cursor.ProtocolEpoch,
                submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
            var pending = new PendingKpCopy(origin, command);
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            _kpCopyPending = pending;
            try
            {
                ticket = _shellTrashOrder.Reserve();
                ack = await queue.EnqueueScoped(prepared, ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _kpCopyPending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }

            if (!ack.RequiresScopedReconciliation(_kpCopySession, command.Intent) && !ack.Saved)
            {
                _kpCopyPending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Копирование КП отклонено.");
            }
            if (SqlWriteReceipt.IsConfirmed(_kpCopySession, command.Intent, ack.ScopedResult))
                _kpCopyPending = pending with { Confirmed = ack.ScopedResult };
            await FinishOwnedKpCopyAsync(_kpCopyPending!);
        }
        catch (Exception ex)
        {
            if (DocumentsWorkspaceSurface.IsVisible && visit == _estimateOpenGeneration && ReferenceEquals(page, PageHost.Content))
                ReportOwnedKpCopyFailure(ex, showDialog: true);
            else ReportOwnedKpCopyFailure(ex, showDialog: false);
        }
        finally { _kpCopyBusy = false; }
    }

    private async Task RecoverOwnedKpCopyAsync()
    {
        if (_kpCopyBusy)
        {
            if (!_startupClosed) StatusText.Text = "Дождитесь завершения копирования КП.";
            return;
        }
        if (_kpCopyPending is not { } pending) return;
        _kpCopyBusy = true;
        try { await FinishOwnedKpCopyAsync(pending); }
        catch (Exception ex) { ReportOwnedKpCopyFailure(ex, showDialog: false); }
        finally { _kpCopyBusy = false; }
    }

    private async Task FinishOwnedKpCopyAsync(PendingKpCopy pending, bool allowOpen = true)
    {
        var origin = pending.Origin;
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Вернитесь в исходное подключение копии КП.");
        var route = origin.Route;
        var intent = pending.Command.Intent;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(route.Connection, route.Nonce!, intent));
        if (SqlWriteReceipt.IsConfirmedNonApplication(_kpCopySession, intent, result, journalOnly: true))
        {
            _kpCopyPending = null;
            if (!_startupClosed) StatusText.Text = "Копия КП не создана. Для новой попытки снова откройте команду.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_kpCopySession, intent, result);
        _kpCopyPending = pending with { Confirmed = result };
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Подключение копии КП изменилось.");
        var read = await pending.Command.ReadConfirmedAsync(route.Connection, _kpCopySession, result);
        _kpCopyPending = null;
        const string savedElsewhere = "Копия КП создана, но открытая карточка или её данные изменились. Обновите список (F5).";

        if (!allowOpen || !KpCopyViewCurrent(origin, origin.Generation) ||
            !DocumentLocallyCurrent(origin.Source) || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            read.Superseded || read.Id == origin.Source.Id || read.Navigation is not { } fresh ||
            fresh.Object.Archived || fresh.Object.Id != origin.Folder.Id || fresh.RestoredDocumentId != read.Id ||
            fresh.Documents.SingleOrDefault(d => d.Id == read.Id && d.ObjectId == fresh.Object.Id) is not { } target ||
            !OrdinaryCopyKp(target))
        {
            if (!_startupClosed) StatusText.Text = savedElsewhere;
            return;
        }
        PublishScopedObjectRows(fresh);
        RefreshNavigation();
        // Rebuilding the tree raises synchronous callbacks. Recheck ownership after them.
        if (KpCopyViewCurrent(origin, origin.Generation + 1) &&
            read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            _objects.Any(o => ReferenceEquals(o, fresh.Object)) && _docs.Any(d => ReferenceEquals(d, target)))
            OpenEstimate(target.Id);
        else if (!_startupClosed) StatusText.Text = savedElsewhere;
    }
}
