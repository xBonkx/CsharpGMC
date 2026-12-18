using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _emptyKpSession = Guid.NewGuid();
    private PendingEmptyKp? _emptyKpPending;
    private bool _emptyKpBusy, _emptyKpEventsInstalled;
    private long _emptyKpPageVisit;
    private sealed record PendingEmptyKp(ObjectHeaderContext Origin, long Visit,
        object Server, SqlEmptyKpCreateCommand Command, SqlWriteExecutionResult? Confirmed = null);

    private bool CanOfferEmptyKp(ObjectRow obj, NavigationMode mode) =>
        mode == NavigationMode.Kp && !obj.Archived && ScopedShellNonce is not null &&
        ScopedShellCursor is { IsPartial: false };

    private bool EmptyKpPageCurrent(ObjectHeaderContext origin, long visit, object server, long generation) =>
        DocumentFileRouteCurrent(origin.Route) && _navigationDataGeneration == generation &&
        ReferenceEquals(server, _serverConn) && visit == _emptyKpPageVisit && ObjectPage.IsVisible &&
        CurrentMode == NavigationMode.Kp && ReferenceEquals(PageHost.Content, ObjectPage) && !_objectCardTransitionPending &&
        _openDocumentId is null && _selectedObject?.Id == origin.Object.Id && _displayedObjectId == origin.Object.Id;

    private void EmptyKpClosing(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !_emptyKpBusy && _emptyKpPending is null) return;
        args.Cancel = true;
        if (_emptyKpBusy) return;
        var pending = _emptyKpPending!;
        if (pending.Origin.Route.Connection != _sqlConnectionString || pending.Origin.Route.Nonce != ScopedShellNonce)
        {
            StatusText.Text = "Для сверки КП вернитесь в исходное подключение.";
            return;
        }
        _ = RunOwnedEmptyKpAsync(pending.Origin.Object, pending.Origin.Route.Nonce!, closeRecovery: true);
    }

    private async Task RunOwnedEmptyKpAsync(ObjectRow obj, string nonce, bool closeRecovery = false)
    {
        if (_emptyKpBusy || _startupClosed || _serverConn is not { } server || nonce != ScopedShellNonce) return;
        if (!_emptyKpEventsInstalled)
        {
            Closing += EmptyKpClosing;
            ObjectPage.IsVisibleChanged += (_, _) => ++_emptyKpPageVisit;
            _emptyKpEventsInstalled = true;
        }
        _emptyKpBusy = true;
        try
        {
            if (_emptyKpPending is { } previous)
            {
                await ResolveEmptyKpAsync(previous, allowOpen: !closeRecovery);
                return; // a recovery click never opens a new form or repeats the INSERT
            }
            if (closeRecovery || !CanOfferEmptyKp(obj, CurrentMode) ||
                CaptureOwnedObjectHeaderContext(obj, nonce, page: true) is not { } origin ||
                origin.Route.Cursor is not { } displayed) return;
            var visit = _emptyKpPageVisit;
            bool Current() => EmptyKpPageCurrent(origin, visit, server, origin.DataGeneration) &&
                ReferenceEquals(_selectedObject, obj) && _objects.Any(o => ReferenceEquals(o, obj));
            if (!Current()) return;
            var connection = origin.Route.Connection;
            var basis = await SqlEmptyKpCreateCommand.CaptureAsync(connection, nonce, obj.Id, displayed);
            if (!Current() || basis.ObjectId != obj.Id || !StringComparer.Ordinal.Equals(basis.Name, obj.Name) ||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            // Tag is hidden on the normal New form; the SQL core inherits it from the object.
            var dialog = new ContractDialog(basis.Name, [], basis.Companies, [new ObjectTag("", "— обычный")],
                defaultCompany: basis.DefaultCompanyId, allowCopy: false, allowExcelImport: false) { Owner = this };
            dialog.KindCombo.IsEnabled = false;
            if (dialog.ShowDialog() != true || dialog.ImportExcelRequested ||
                dialog.Result is not { Kind: "kp", BaseContractId: null, CopyFrom: null, AgreementId: null, AnnexNumber: "" } value ||
                !Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            var input = new SqlServerWorkspace.NewContractData("kp", value.Number, value.Date, value.Name, value.CompanyId, null);
            var command = new SqlEmptyKpCreateCommand(nonce, basis, input, Guid.NewGuid(), _emptyKpSession);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_emptyKpSession, basis.Cursor.ProtocolEpoch,
                submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
            var pending = new PendingEmptyKp(origin, visit, server, command);
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            _emptyKpPending = pending;
            try
            {
                ticket = _shellTrashOrder.Reserve();
                ack = await queue.EnqueueScoped(prepared, ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _emptyKpPending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            var unknown = ack.RequiresScopedReconciliation(_emptyKpSession, command.Intent);
            if (!unknown && !ack.Saved)
            {
                _emptyKpPending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Запись КП отклонена.");
            }
            if (!unknown) _emptyKpPending = pending with { Confirmed = ack.ScopedResult };
            await ResolveEmptyKpAsync(_emptyKpPending!);
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (!_startupClosed) StatusText.Text = _emptyKpPending is null ? "Новое КП: " + ex.Message :
                "Откройте «Новое КП» для сверки прежней операции без повторной записи. " + ex.Message;
        }
        finally { _emptyKpBusy = false; }
    }

    private async Task ResolveEmptyKpAsync(PendingEmptyKp pending, bool allowOpen = true)
    {
        var route = pending.Origin.Route;
        var intent = pending.Command.Intent;
        bool SameShell() => !_startupClosed && route.Connection == _sqlConnectionString &&
            route.Nonce == ScopedShellNonce && ScopedShellCursor?.IsCompletedContinuationOf(route.Cursor) == true;
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение КП.");
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(route.Connection, route.Nonce!, intent));
        if (SqlWriteReceipt.IsConfirmedNonApplication(_emptyKpSession, intent, result, journalOnly: true))
        {
            _emptyKpPending = null;
            StatusText.Text = "КП не создано. Для новой попытки снова откройте «Новое КП».";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_emptyKpSession, intent, result);
        _emptyKpPending = pending with { Confirmed = result };
        if (!SameShell()) throw new SqlWriteDependencyException("Изменилось подключение КП.");
        var read = await pending.Command.ReadConfirmedAsync(route.Connection, _emptyKpSession, result);
        _emptyKpPending = null;
        var origin = pending.Origin;
        bool Current(long generation) => EmptyKpPageCurrent(origin, pending.Visit, pending.Server, generation);
        if (!allowOpen || !Current(origin.DataGeneration) || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
        if (read.Superseded || read.Navigation is not { } fresh || fresh.Object.Id != origin.Object.Id ||
            fresh.Object.Archived || fresh.RestoredDocumentId != read.Id ||
            fresh.Documents.SingleOrDefault(d => d.Id == read.Id && d.ObjectId == fresh.Object.Id) is not
                { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null } target)
        {
            StatusText.Text = "Создание подтверждено, но документ или объект уже изменился. Обновите список.";
            return;
        }
        PublishScopedObjectRows(fresh);
        RefreshNavigation();
        // Rebuilding WPF nodes raises synchronous callbacks. An equal ID is not a new visit's permission.
        if (Current(origin.DataGeneration + 1) && read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            _objects.Any(o => ReferenceEquals(o, fresh.Object)) && _docs.Any(d => ReferenceEquals(d, target)))
            OpenEstimate(target.Id);
    }
}
