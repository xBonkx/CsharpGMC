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

    // The existing navigation projection also carries incoming legal/base
    // links outside the financial stage graph. Never retire a reader on a
    // known linked or protected source just because its company is editable.
    internal bool IsCurrentUnlinkedEmptyKpSource(int contract,int owner,long? company,EstimateView page) =>
        IsCurrentEstimatePage(contract,owner,page) &&
        _docs.SingleOrDefault(d=>d.Id==contract) is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,
            BaseContractId:null,LegalIdentity:{AgreementId:null,AnnexNumber:""}} current &&
        current.ObjectId==owner && current.CompanyId==company && _objects.Any(o=>o.Id==owner&&!o.Archived) &&
        !_docs.Any(d=>d.BaseContractId==contract || d.StageOf==contract);

    private async Task RunOwnedPrimaryEmptyKpAsync(string nonce)
    {
        if (_emptyKpBusy || _objectCreateBusy || _startupClosed || nonce != ScopedShellNonce || CurrentMode != NavigationMode.Kp) return;
        if (ScopedShellCursor is not { IsPartial: false } cursor || _serverConn is not { } server)
        {
            ReportEmptyKp("Список объектов ещё не подтверждён. Обновите его (F5) и повторите.");
            return;
        }
        var generation = _navigationDataGeneration;
        var objects = _objects.Where(o => !o.Archived).ToArray();
        // A visible document or object card may supply the parent. From the
        // empty page, require an explicit choice rather than using a hidden selection.
        var target = PageHost.Content is EstimateView || ReferenceEquals(PageHost.Content, ObjectPage)
            ? _selectedObject : null;
        if (target is null || !objects.Any(o => ReferenceEquals(o, target)))
        {
            long? selectedId = null;
            var page = PageHost.Content;
            var visit = _estimateOpenGeneration;
            while (true)
            {
                var picker = new SectionPickerDialog(objects.Select(o => ((long)o.Id,
                    string.IsNullOrWhiteSpace(o.Address) ? o.Name : $"{o.Name} — {o.Address}")),
                    "Новое КП", objects.Length == 0 ? "Создайте первый объект для КП." :
                        "Выберите объект, в котором нужно создать КП.",
                    action: "Продолжить", fieldName: "Объект",
                    createAction: _emptyKpPending is null ? "+ Новый объект" : null, selectedId: selectedId) { Owner = this };
                if (picker.ShowDialog() != true) return;
                if (!picker.CreateRequested)
                {
                    if (picker.SelectedSectionId is not long selected) return;
                    target = objects.SingleOrDefault(o => o.Id == selected);
                    break;
                }
                bool SamePage() => !_startupClosed && CurrentMode == NavigationMode.Kp && nonce == ScopedShellNonce &&
                    ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content) &&
                    visit == _estimateOpenGeneration && !_emptyKpBusy && _emptyKpPending is null;
                if (!SamePage() || generation != _navigationDataGeneration || !ReferenceEquals(cursor, ScopedShellCursor))
                {
                    ReportEmptyKp("Список объектов изменился. Откройте «Новое КП» ещё раз.");
                    return;
                }
                ObjectRow? created = null;
                await RunOwnedObjectCreateAsync(nonce, onCreated: obj => created = obj);
                if (!SamePage() || ScopedShellCursor is not { IsPartial: false } current) return;
                objects = _objects.Where(o => !o.Archived).ToArray();
                if (created is not null && !objects.Any(o => ReferenceEquals(o, created))) return;
                selectedId = created is not null ? created.Id :
                    _objectCreatePending is null && generation == _navigationDataGeneration ? picker.SelectedSectionId : null;
                generation = _navigationDataGeneration;
                cursor = current;
            }
        }
        if (target is null || generation != _navigationDataGeneration ||
            !ReferenceEquals(cursor, ScopedShellCursor) || !ReferenceEquals(server, _serverConn) ||
            nonce != ScopedShellNonce || !CanOfferEmptyKp(target, CurrentMode) ||
            !_objects.Any(o => ReferenceEquals(o, target)))
        {
            ReportEmptyKp("Список объектов изменился. Откройте «Новое КП» ещё раз.");
            return;
        }
        await RunOwnedEmptyKpAsync(target, nonce, fromTree: true);
    }

    private bool EmptyKpPageCurrent(ObjectHeaderContext origin, long visit, object server, long generation)
    {
        // The modal picker/form pumps idle work. A read-only hidden prewarm
        // may have started meanwhile, but only the original route may retire
        // its exact reader before the normal strict file/transfer guards.
        var route = origin.Route;
        if (!_startupClosed && !origin.Page && _navigationDataGeneration == generation &&
            ReferenceEquals(server, _serverConn) && CurrentMode == NavigationMode.Kp && !_objectCardTransitionPending &&
            route.ScopedOwner is { } source && ReferenceEquals(PageHost.Content, source) &&
            route.Connection == _sqlConnectionString && route.Nonce is { } nonce && nonce == ScopedShellNonce &&
            route.NavigationGeneration == _estimateOpenGeneration && ScopedShellCursor?.IsCompletedContinuationOf(route.Cursor) == true &&
            !source.CanTransferDocument)
            source.TryRetireHiddenMaterialsPrewarmForDocumentDeparture(route.Connection, nonce);
        return DocumentFileRouteCurrent(origin.Route) && _navigationDataGeneration == generation &&
            ReferenceEquals(server, _serverConn) && CurrentMode == NavigationMode.Kp && !_objectCardTransitionPending &&
            (PageHost.Content is not EstimateView editor || editor.CanTransferDocument) &&
            (!origin.Page || visit == _emptyKpPageVisit && ObjectPage.IsVisible && ReferenceEquals(PageHost.Content, ObjectPage) &&
                _openDocumentId is null && _selectedObject?.Id == origin.Object.Id && _displayedObjectId == origin.Object.Id);
    }

    private void ReportEmptyKp(string message, bool show = true)
    {
        if (_startupClosed) return;
        StatusText.Text = "Новое КП: " + message;
        if (show) MessageBox.Show(this, message, "Новое КП", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void EmptyKpClosing(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !_emptyKpBusy && _emptyKpPending is null) return;
        args.Cancel = true;
        if (_emptyKpBusy) return;
        var pending = _emptyKpPending!;
        if (pending.Origin.Route.Connection != _sqlConnectionString || pending.Origin.Route.Nonce != ScopedShellNonce)
        {
            ReportEmptyKp("Для сверки КП вернитесь в исходное подключение.");
            return;
        }
        _ = RunOwnedEmptyKpAsync(pending.Origin.Object, pending.Origin.Route.Nonce!, closeRecovery: true);
    }

    private async Task RunOwnedEmptyKpAsync(ObjectRow obj, string nonce, bool closeRecovery = false, bool fromTree = false)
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
                var sameObject = previous.Origin.Object.Id == obj.Id;
                await ResolveEmptyKpAsync(previous, allowOpen: !closeRecovery && sameObject);
                if (!closeRecovery && !sameObject && _emptyKpPending is null)
                    ReportEmptyKp("Прежняя операция сверена. Повторите команду для выбранной папки.");
                return; // a recovery click never opens a new form or repeats the INSERT
            }
            if (closeRecovery) return;
            // A picker can admit the ordinary KP while its hidden Materials
            // prewarm starts. Retire only that current passive read; never
            // bypass CanLeaveScopedEstimate or CaptureOwnedObjectHeaderContext.
            if (CanOfferEmptyKp(obj, CurrentMode) && _objects.Any(o => ReferenceEquals(o, obj)) && !_objectCardTransitionPending &&
                ReferenceEquals(server, _serverConn) && _sqlConnectionString is { } activeConnection && nonce == ScopedShellNonce &&
                PageHost.Content is EstimateView editor && !editor.CanTransferDocument)
                editor.TryRetireHiddenMaterialsPrewarmForDocumentDeparture(activeConnection, nonce);
            if (!CanLeaveScopedEstimate())
            {
                ReportEmptyKp("Завершите текущую правку и сверку, затем повторите создание КП.");
                return;
            }
            if (!CanOfferEmptyKp(obj, CurrentMode) ||
                CaptureOwnedObjectHeaderContext(obj, nonce, page: !fromTree) is not { } origin ||
                origin.Route.Cursor is not { } displayed)
            {
                ReportEmptyKp("Папка или подключение изменились. Обновите список и откройте «Новое КП» заново.");
                return;
            }
            var visit = _emptyKpPageVisit;
            bool Current() => EmptyKpPageCurrent(origin, visit, server, origin.DataGeneration) &&
                (!origin.Page || ReferenceEquals(_selectedObject, obj)) && _objects.Any(o => ReferenceEquals(o, obj));
            if (!Current()) throw new SqlWriteDependencyException("Папка изменилась. Откройте «Новое КП» заново.");
            var connection = origin.Route.Connection;
            SqlEmptyKpCreateCommand.Basis basis;
            try { basis = await SqlEmptyKpCreateCommand.CaptureAsync(connection, nonce, obj.Id, displayed); }
            catch (SqlEmptyKpFolderIndex.CaptureFailure capture)
            {
                bool SameVisit() => _emptyKpPending is null && Current() && ReferenceEquals(displayed,ScopedShellCursor);
                if (!SameVisit()) return;
                LogError(capture);
                string diagnostic;
                try { diagnostic = await capture.DescribeAsync(connection,nonce); }
                catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or System.Data.DataException)
                {
                    diagnostic = SqlEmptyKpFolderIndex.Describe(null,null,null);
                }
                if (SameVisit()) ReportEmptyKp(diagnostic);
                return;
            }
            if (!Current() || basis.ObjectId != obj.Id || !StringComparer.Ordinal.Equals(basis.Name, obj.Name) ||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Изменились папка или данные формы. Откройте «Новое КП» заново.");
            bool CanStartExcel() => basis.CanImportExcel && CanOpenExcelImport && !_shellTrashBusy && _excelCreatePending is null;
            // Tag is hidden on the normal New form; the SQL core inherits it from the object.
            var dialog = new ContractDialog(basis.Name, [], basis.Companies, [new ObjectTag("", "— обычный")],
                defaultCompany: basis.DefaultCompanyId, allowCopy: false, allowExcelImport: CanStartExcel()) { Owner = this };
            dialog.KindCombo.IsEnabled = false;
            if (dialog.ShowDialog() != true) return;
            if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Не подтверждена прежняя папка. Откройте команду заново.");
            if (dialog.ImportExcelRequested)
            {
                if (!CanStartExcel())
                    throw new SqlWriteDependencyException("Завершите текущую запись или сверку импорта Excel.");
                await ImportExcelForObjectAsync(obj.Id, () => _excelCreatePending is null && Current());
                return; // File/preview cancellation must not fall through to empty KP creation.
            }
            if (dialog.Result is not { Kind: "kp", BaseContractId: null, CopyFrom: null, AgreementId: null, AnnexNumber: "" } value)
                throw new SqlWriteDependencyException("Не подтверждена прежняя папка или форма пустого КП. Откройте команду заново.");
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
            var reason = ex is Microsoft.Data.SqlClient.SqlException { Number: 8622 }
                ? "SQL не смог построить адресный план (8622)."
                : ex.Message;
            ReportEmptyKp(_emptyKpPending is null ? reason :
                "Откройте «Новое КП» для сверки прежней операции без повторной записи. " + reason, show: !closeRecovery);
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
        // Do not settle or publish a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Изменилось подключение КП.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_emptyKpSession, intent, result, journalOnly: true))
        {
            _emptyKpPending = null;
            ReportEmptyKp("КП не создано. Для новой попытки снова откройте «Новое КП».", show: allowOpen);
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_emptyKpSession, intent, result);
        _emptyKpPending = pending with { Confirmed = result };
        if (!SameShell()) throw new SqlWriteDependencyException("Изменилось подключение КП.");
        var read = await pending.Command.ReadConfirmedAsync(route.Connection, _emptyKpSession, result);
        _emptyKpPending = null;
        var origin = pending.Origin;
        bool Current(long generation) => EmptyKpPageCurrent(origin, pending.Visit, pending.Server, generation);
        if (!allowOpen) return;
        if (!Current(origin.DataGeneration) || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
        {
            ReportEmptyKp("КП создано, но папка или открытая страница изменилась. Обновите список (F5).");
            return;
        }
        if (read.Superseded || read.Navigation is not { } fresh || fresh.Object.Id != origin.Object.Id ||
            fresh.Object.Archived || fresh.RestoredDocumentId != read.Id ||
            fresh.Documents.SingleOrDefault(d => d.Id == read.Id && d.ObjectId == fresh.Object.Id) is not
                { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null } target)
        {
            ReportEmptyKp("КП создано, но документ или объект уже изменился. Обновите список (F5).");
            return;
        }
        PublishScopedObjectRows(fresh);
        RefreshNavigation();
        // Rebuilding WPF nodes raises synchronous callbacks. An equal ID is not a new visit's permission.
        if (Current(origin.DataGeneration + 1) && read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            _objects.Any(o => ReferenceEquals(o, fresh.Object)) && _docs.Any(d => ReferenceEquals(d, target)))
            OpenEstimate(target.Id);
        else ReportEmptyKp("КП создано, но открытая страница изменилась. Обновите список (F5).");
    }
}
