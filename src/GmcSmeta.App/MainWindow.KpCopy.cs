using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _kpCopySession = Guid.NewGuid();
    private bool _kpCopyBusy, _kpCopyCloseGuard;
    private PendingKpCopy? _kpCopyPending;
    private OwnKpCopyUndo? _kpCopyUndo;
    private sealed record KpCopyOrigin(DocumentFileRoute Route, object Server, object? Page, DocRow Source,
        ObjectRow Folder, long Generation, TreeKpCopyAdmission? TreeAdmission = null);
    // An ordinary source selected in the tree need not mount its own editor.
    // This witness is only the exact current shell/menu; the native capture
    // still proves the source, destination membership and adapter before the form.
    private sealed record TreeKpCopyAdmission(object Server, object? Page, long Visit, long Selection,
        SqlWriteFeedCursor Floor, Func<bool> TargetCurrent, DocRow? RetainedOwner);
    private sealed record PendingKpCopy(KpCopyOrigin Origin, SqlKpCopyCommand Command, Guid Session,
        SqlWriteExecutionResult? Confirmed = null, bool IsUndo = false);
    private sealed record OwnKpCopyUndo(KpCopyOrigin Origin, int TargetId, SqlKpCopyCommand Command,
        SqlWriteExecutionResult Receipt, Guid Session, Task<bool?> SchemaEligible);

    private bool HasKpCopyToSettle => _kpCopyBusy || _kpCopyPending is not null;

    private static bool OrdinaryCopyKp(DocRow doc) =>
        doc is { Kind: "kp", IsStage: false, StageNo: 0, StageRest: false, IsKpArchived: false,
            BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" } };

    private string? KpCopyCapabilityIssue(DocRow doc)
    {
        if (!DocumentsWorkspaceSurface.IsVisible || _openDocumentId != doc.Id ||
            PageHost.Content is not EstimateView owner)
            return "Сначала откройте это КП.";
        if (_sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { IsPartial: false } cursor)
            return "Допуск копирования ещё не подтверждён для открытого КП. Обновите КП (F5).";
        return owner.OwnedKpCopyCapabilityIssue(connection, nonce, cursor);
    }

    private bool KpCopyCapabilityCurrent(DocRow doc) => KpCopyCapabilityIssue(doc) is null;

    internal string? OwnedKpCopyUnavailableReason(DocRow doc)
    {
        if (_startupClosed) return "Приложение закрывается.";
        if (_kpCopyBusy) return "Дождитесь завершения операции с копией КП.";
        if (_kpCopyPending is not null) return "Сначала нажмите F5 для сверки предыдущей операции с копией КП.";
        if (HasForwardTrashToSettle) return "Дождитесь завершения или сверки переноса КП в корзину.";
        if (CurrentMode != NavigationMode.Kp) return "Откройте это КП в разделе КП.";
        if (!OrdinaryCopyKp(doc) && !SqlKpCopyCommand.IsRemainderSource(doc) && !SqlKpCopyCommand.IsRegularStageSource(doc))
            return "Для копирования выберите самостоятельное КП, этап или расчётный остаток.";
        if (KpCopyCapabilityIssue(doc) is { } issue) return issue;
        if (!DocumentLocallyCurrent(doc) || !_objects.Any(o => o.Id == doc.ObjectId && !o.Archived))
            return "КП или его объект изменились. Обновите список (F5).";
        return CanStartDocumentMutation(doc) ? null : "Завершите редактирование и дождитесь подтверждения записи.";
    }

    internal bool CanOfferOwnedKpCopy(DocRow doc) => OwnedKpCopyUnavailableReason(doc) is null;

    private bool CanPrepareOwnedKpCopyFromTree(DocRow doc) =>
        CanJoinClosedOrdinaryCopyPair(doc) ||
        !_startupClosed && !_objectCardTransitionPending && !HasKpCopyToSettle &&
        (!HasForwardTrashToSettle || CanJoinReverseFirstTrash(doc)) &&
        CurrentMode == NavigationMode.Kp && _openDocumentId != doc.Id &&
        _sqlConnectionString is not null && ScopedShellNonce is not null &&
        ScopedShellCursor is { IsPartial: false } && (OrdinaryCopyKp(doc) || SqlKpCopyCommand.IsRemainderSource(doc) || SqlKpCopyCommand.IsRegularStageSource(doc)) &&
        (PageHost.Content is not EstimateView { CanTransferDocument: false } || CanKeepIndependentEstimateForKpTrash(doc)) &&
        DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived);

    private void BindOwnedKpCopyFromTree(ContextMenu menu, MenuItem item, DocRow doc, string nonce,
        Func<bool> targetCurrent)
    {
        SqlWriteFeedCursor? admission = null;
        var originVisit = _estimateOpenGeneration;
        var originalSelection = _treeSelectionVersion;
        bool OriginalCurrent() => originVisit == _estimateOpenGeneration && originalSelection == _treeSelectionVersion &&
            nonce == ScopedShellNonce && targetCurrent() && CanPrepareOwnedKpCopyFromTree(doc);
        menu.Opened += async (_, _) =>
        {
            admission = null;
            if (!OriginalCurrent() || _sqlConnectionString is not { } connection ||
                ScopedShellCursor is not { } shown) return;
            using var cancellation = new CancellationTokenSource();
            void LostMenu(object sender, RoutedEventArgs args) => cancellation.Cancel();
            menu.Closed += LostMenu;
            try
            {
                var ready = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
                {
                    var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token, displayed: shown);
                    return checkpoint.Cursor.IsCompletedContinuationOf(shown) &&
                        checkpoint.EnabledKinds.Contains(SqlKpCopyCommand.FixtureKind) &&
                        SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token) ? checkpoint.Cursor : null;
                }, cancellation.Token);
                if (ready is null || cancellation.IsCancellationRequested || !menu.IsOpen || !OriginalCurrent() ||
                    !ready.IsCompletedContinuationOf(ScopedShellCursor)) return;
                // Keep the displayed shell floor; the probe may have observed a
                // newer completed checkpoint that the tree has not published yet.
                admission = shown;
                item.ToolTip = null;
                item.IsEnabled = true;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex) { LogError(ex); }
            finally { menu.Closed -= LostMenu; }
        };
        item.Click += (_, _) =>
        {
            if (admission is not { } shown || !OriginalCurrent() || _sqlConnectionString is not { } connection ||
                !(ScopedShellCursor?.IsCompletedContinuationOf(shown) == true)) return;
            if(CanJoinClosedOrdinaryCopyPair(doc))
            {
                _=TryStartClosedOrdinaryCopyPair(doc,targetCurrent);
                return;
            }
            if (OrdinaryCopyKp(doc) && _serverConn is { } server)
            {
                var retained = CanKeepIndependentEstimateForKpTrash(doc) && _openDocumentId is int open
                    ? _docs.SingleOrDefault(row => row.Id == open) : null;
                var treeAdmission = new TreeKpCopyAdmission(server, PageHost.Content, originVisit,
                    originalSelection, shown, targetCurrent, retained);
                _ = RunOwnedKpCopyAsync(doc, nonce, treeAdmission);
                return;
            }
            // The existing specialised stage/remainder route retains its full editor proof.
            OpenEstimate(doc.Id);
            if (!targetCurrent() || PageHost.Content is not EstimateView view ||
                !_documentNodes.TryGetValue(doc.Id, out var node) ||
                !ReferenceEquals(NavigationTree.SelectedItem, node)) return;
            var visit = _estimateOpenGeneration;
            var selection = _treeSelectionVersion;
            view.RunAfterOwnedEstimateRead(doc, connection, nonce, () =>
            {
                if (visit != _estimateOpenGeneration || selection != _treeSelectionVersion || !targetCurrent() ||
                    !ReferenceEquals(NavigationTree.SelectedItem, node) ||
                    ScopedShellCursor?.IsCompletedContinuationOf(shown) != true) return Task.CompletedTask;
                if (CanOfferOwnedKpCopy(doc)) return RunOwnedKpCopyAsync(doc, nonce);
                StatusText.Text = OwnedKpCopyUnavailableReason(doc);
                return Task.CompletedTask;
            }, showEstimateTab: false);
        };
    }

    private bool TreeKpCopyCurrent(DocRow doc, string nonce, TreeKpCopyAdmission admission) =>
        !_startupClosed && !_objectCardTransitionPending && _kpCopyPending is null &&
        (!HasForwardTrashToSettle || CanJoinReverseFirstTrash(doc)) &&
        CurrentMode == NavigationMode.Kp && DocumentsWorkspaceSurface.IsVisible &&
        OrdinaryCopyKp(doc) && _openDocumentId != doc.Id &&
        ReferenceEquals(admission.Server, _serverConn) && ReferenceEquals(admission.Page, PageHost.Content) &&
        admission.Visit == _estimateOpenGeneration && admission.Selection == _treeSelectionVersion &&
        nonce == ScopedShellNonce && ScopedShellCursor?.IsCompletedContinuationOf(admission.Floor) == true &&
        (admission.RetainedOwner is null ? PageHost.Content is not EstimateView { CanTransferDocument: false } :
            IndependentCopyOwnerCurrent(doc, nonce, admission)) &&
        admission.TargetCurrent() && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived);

    private bool IndependentCopyOwnerCurrent(DocRow target, string nonce, TreeKpCopyAdmission admission) =>
        admission.RetainedOwner is { } retained && IsKpTrashCandidate(target) && IsKpTrashCandidate(retained) &&
        retained.ObjectId != target.ObjectId && retained.Id != target.Id &&
        ReferenceEquals(admission.Server, _serverConn) && admission.Page is EstimateView owner &&
        ReferenceEquals(owner, PageHost.Content) && _openDocumentId == retained.Id &&
        IsCurrentEstimatePage(retained.Id, retained.ObjectId, owner) && owner.MatchesDocumentIdentity(retained) &&
        DocumentLocallyCurrent(retained) && admission.Visit == _estimateOpenGeneration && admission.Selection == _treeSelectionVersion &&
        owner.ScopedNonce == nonce && nonce == ScopedShellNonce &&
        ScopedShellCursor?.IsCompletedContinuationOf(admission.Floor) == true &&
        (owner.CanTransferDocument || owner.CanKeepMountedDuringIndependentKpTrash);

    private DocumentFileRoute? CaptureKpCopyRoute(string connection, DocRow doc, string nonce, TreeKpCopyAdmission? admission)
    {
        if (admission?.RetainedOwner is null) return CaptureDocumentFileRoute(connection);
        if (connection != _sqlConnectionString || !IndependentCopyOwnerCurrent(doc, nonce, admission) ||
            admission.Page is not EstimateView owner || ScopedShellCursor is not { IsPartial: false } floor)
            return null;
        return new(connection, owner, nonce, admission.Visit, floor);
    }

    private bool KpCopyShellCurrent(KpCopyOrigin origin) =>
        !_startupClosed && ReferenceEquals(origin.Server, _serverConn) &&
        origin.Route.Connection == _sqlConnectionString && origin.Route.Nonce == ScopedShellNonce &&
        ScopedShellCursor?.IsCompletedContinuationOf(origin.Route.Cursor) == true;

    private bool KpCopyViewCurrent(KpCopyOrigin origin, long generation) =>
        KpCopyShellCurrent(origin) && (origin.TreeAdmission?.RetainedOwner is null ? DocumentFileRouteCurrent(origin.Route) :
            IndependentCopyOwnerCurrent(origin.Source, origin.Route.Nonce!, origin.TreeAdmission)) && DocumentsWorkspaceSurface.IsVisible &&
        ReferenceEquals(PageHost.Content, origin.Page) && CurrentMode == NavigationMode.Kp &&
        _navigationDataGeneration == generation && !_objectCardTransitionPending;

    private void GuardOwnedKpCopyClose(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !HasKpCopyToSettle) return;
        args.Cancel = true;
        if (!_startupClosed) StatusText.Text = "Дождитесь завершения операции или нажмите F5 для сверки копии КП.";
    }

    private void ReportOwnedKpCopyFailure(Exception ex, bool showDialog)
    {
        LogError(ex);
        if (_startupClosed) return;
        var reason = ex is Microsoft.Data.SqlClient.SqlException { Number: 8622 }
            ? "SQL не смог адресно прочитать исходное КП (8622). Проверьте индексы для S‑01."
            : ex.Message;
        var message = _kpCopyPending is not { } pending ? "Копия КП: " + reason :
            (pending.Confirmed is null ? "Результат операции пока не подтверждён. " :
                "Запись подтверждена журналом, но список пока не обновлён. ") +
            "Нажмите F5 для сверки без повторной записи. " + reason;
        StatusText.Text = message;
        if (showDialog) MessageBox.Show(this, message, "Создать копию КП", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowKpCopyNotice(string message)
    {
        if (_startupClosed) return;
        StatusText.Text = message;
        KpCopyNoticeText.Text = message;
        KpCopyNotice.Visibility = Visibility.Visible;
    }

    private void DismissKpCopyNotice_Click(object sender, RoutedEventArgs e) =>
        KpCopyNotice.Visibility = Visibility.Collapsed;

    private async Task RunOwnedKpCopyAsync(DocRow doc, string nonce,
        TreeKpCopyAdmission? treeAdmission = null)
    {
        if (_kpCopyBusy || _startupClosed || nonce != ScopedShellNonce) return;
        if (!_kpCopyCloseGuard)
        {
            Closing += GuardOwnedKpCopyClose;
            _kpCopyCloseGuard = true;
        }
        bool SourceCurrent() => treeAdmission is null ? KpCopyCapabilityCurrent(doc) :
            TreeKpCopyCurrent(doc, nonce, treeAdmission);
        var allowed = treeAdmission is null ? CanOfferOwnedKpCopy(doc) : SourceCurrent();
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
            if (!allowed || (treeAdmission?.RetainedOwner is null && !CanLeaveScopedEstimate()) || _serverConn is not { } server ||
                _sqlConnectionString is not { } connection ||
                _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } folder ||
                CaptureKpCopyRoute(connection, doc, nonce, treeAdmission) is not { Nonce: not null, Cursor: { } floor } route)
                throw new SqlWriteDependencyException("Откройте КП или остаток без незавершённых правок.");

            var origin = new KpCopyOrigin(route, server, PageHost.Content, doc, folder, _navigationDataGeneration, treeAdmission);
            bool OriginalCurrent() => KpCopyViewCurrent(origin, origin.Generation) &&
                SourceCurrent() && _objects.Any(o => ReferenceEquals(o, folder)) && DocumentLocallyCurrent(doc) &&
                CanStartDocumentMutation(doc) && !ArchiveSharesBusyShell() && !HasKpApplicationToSettle &&
                !_kpArchiveBusy && _kpArchivePending is null && !_objectArchiveBusy && _objectArchivePending is null;
            if (!OriginalCurrent()) throw new SqlWriteDependencyException("Сначала завершите текущую команду или обновите список.");
            var basis = await SqlKpCopyCommand.CaptureAsync(connection, nonce, doc.ObjectId, doc.Id, floor,
                expectedFullId: doc.StageOf, regularStage: SqlKpCopyCommand.IsRegularStageSource(doc));
            if (!OriginalCurrent() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
                basis.ObjectId != doc.ObjectId || basis.SourceId != doc.Id || basis.Name != folder.Name ||
                !Equals(DocumentMetadata(doc), DocumentMetadata(basis.SourceDocument)))
                throw new SqlWriteDependencyException("Исходное КП изменилось. Откройте копирование заново.");

            var dialog = new ContractDialog(basis.Name, [(doc.Id, basis.SourceDocument.Title, "kp")],
                basis.Companies, [new ObjectTag("", "Как в исходном КП")], kind: "kp", copyFromId: doc.Id,
                defaultCompany: basis.SourceCompanyId ?? 0L, allowCopy: true, allowExcelImport: false) { Owner = this };
            dialog.Title = dialog.CaptionText.Text = doc.StageRest ? "Создать КП из остатка" : doc.IsStage ? "Создать самостоятельное КП из этапа" : "Создать копию КП (вариант)";
            dialog.KindCombo.IsEnabled = dialog.EmptyRadio.IsEnabled =
                dialog.CopyRadio.IsEnabled = dialog.SourceCombo.IsEnabled = false;
            dialog.TagCombo.IsEnabled = false;
            if (dialog.ShowDialog() != true) return;
            if (dialog.ImportExcelRequested ||
                dialog.Result is not { Kind: "kp", BaseContractId: null, AgreementId: null, AnnexNumber: "" } value ||
                value.CopyFrom != doc.Id || !OriginalCurrent() ||
                !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Источник или параметры копии изменились. Откройте команду заново.");

            var input = new SqlServerWorkspace.NewContractData("kp", value.Number, value.Date, value.Name, value.CompanyId, null);
            var command = new SqlKpCopyCommand(nonce, basis, input, Guid.NewGuid(), _kpCopySession);
            if (treeAdmission?.RetainedOwner is not null) ShowKpCopyNotice("Создаём копию КП. Текущая смета остаётся открытой.");
            await SubmitOwnedKpCopyAsync(new(origin, command,_kpCopySession));
        }
        catch (Exception ex)
        {
            if(_closedOrdinaryCopyPair is {} pair)
            {
                ReportOwnedKpCopyFailure(ex,showDialog:false);
                ShowCopyPairNotice(pair,second:false,StatusText.Text);
            }
            else if (treeAdmission?.RetainedOwner is not null)
            {
                ReportOwnedKpCopyFailure(ex, showDialog: false);
                ShowKpCopyNotice(StatusText.Text);
            }
            else if (DocumentsWorkspaceSurface.IsVisible && visit == _estimateOpenGeneration && ReferenceEquals(page, PageHost.Content))
                ReportOwnedKpCopyFailure(ex, showDialog: true);
            else ReportOwnedKpCopyFailure(ex, showDialog: false);
        }
        finally
        {
            ClosedOrdinaryCopyPair? pair=null;
            try{pair=await DrainCopyPairBeforeUnlockAsync();}
            finally
            {
                _kpCopyBusy=false;
                try{if(pair is not null)FinishCopyPairPresentation(pair);}
                finally{ClearSettledClosedOrdinaryShellCopy();}
            }
        }
    }

    internal bool CanOfferOwnedKpCopyUndo(DocRow doc) =>
        !HasKpCopyToSettle && !HasForwardTrashToSettle && _kpCopyUndo is { } own &&
        (!own.SchemaEligible.IsCompletedSuccessfully || own.SchemaEligible.Result != false) &&
        own.TargetId == doc.Id && own.Origin.Folder.Id == doc.ObjectId && own.Session==own.Command.Intent.ClientSessionId &&
        KpCopyCapabilityCurrent(doc) && OrdinaryCopyKp(doc) && !doc.Locked &&
        KpCopyShellCurrent(own.Origin) && CurrentMode == NavigationMode.Kp &&
        DocumentsWorkspaceSurface.IsVisible && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc);

    private bool KpCopyUndoAffects(int documentId) =>
        _kpCopyPending is { IsUndo: true } pending && pending.Origin.Source.Id == documentId &&
        pending.Origin.Route.Nonce == ScopedShellNonce && pending.Origin.Route.Connection == _sqlConnectionString;

    internal async Task RunOwnedKpCopyUndoAsync(DocRow doc)
    {
        if (!CanOfferOwnedKpCopyUndo(doc) || _kpCopyUndo is not { } own ||
            _sqlConnectionString is not { } connection || _serverConn is not { } server ||
            CaptureDocumentFileRoute(connection) is not { Nonce: not null, Cursor: { } displayed } route ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } folder)
            return;
        var origin = new KpCopyOrigin(route, server, PageHost.Content, doc, folder, _navigationDataGeneration);
        bool OriginalCurrent() => KpCopyViewCurrent(origin, origin.Generation) &&
            ReferenceEquals(own, _kpCopyUndo) && KpCopyCapabilityCurrent(doc) &&
            _objects.Any(o => ReferenceEquals(o, folder)) && DocumentLocallyCurrent(doc) &&
            CanStartDocumentMutation(doc) && !ArchiveSharesBusyShell() && !HasKpApplicationToSettle &&
            !_kpArchiveBusy && _kpArchivePending is null && !_objectArchiveBusy && _objectArchivePending is null;

        var disabled = false;
        _kpCopyBusy = true;
        try
        {
            if (!OriginalCurrent()) return;
            var eligible = await own.SchemaEligible;
            if (!OriginalCurrent()) return;
            if (eligible is null)
            {
                // A failed read-only preview is not a refusal or a lost copy receipt.
                // Retry only once on this explicit Undo action, never a write.
                own = own with
                {
                    SchemaEligible = ReadOwnedKpCopyUndoEligibilityAsync(own.Command, connection, own.Session,own.Receipt, displayed)
                };
                _kpCopyUndo = own;
                _ = ObserveOwnedKpCopyUndoEligibilityAsync(own);
                eligible = await own.SchemaEligible;
            }
            if (!OriginalCurrent()) return;
            if (eligible != true)
            {
                if (eligible is null) StatusText.Text = "Не удалось проверить возможность отмены. Повторите команду.";
                return;
            }
            if (!OriginalCurrent() || MessageBox.Show(this,
                    $"Отменить создание копии «{doc.NavigationName}»? Будет удалена только неизменённая копия. Исходное КП останется.",
                    "Отмена создания копии КП", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!OriginalCurrent()) throw new SqlWriteDependencyException("Открытое КП изменилось.");
            var undo = await own.Command.PrepareOwnUndoAsync(connection, own.Session,
                own.Receipt, Guid.NewGuid(), displayed, doc.Id);
            CancelNavigationRefresh();
            if (!RootLayout.IsEnabled || !OriginalCurrent())
                throw new SqlWriteDependencyException("Открытое КП изменилось. Отмена не отправлена.");
            disabled = true;
            RootLayout.IsEnabled = false;
            if (!OriginalCurrent())
                throw new SqlWriteDependencyException("В КП есть незавершённые правки. Отмена не отправлена.");
            await SubmitOwnedKpCopyAsync(new(origin, undo, own.Session,IsUndo: true));
        }
        catch (Exception ex)
        {
            ReportOwnedKpCopyFailure(ex, showDialog: false);
        }
        finally
        {
            if (disabled && !_startupClosed) RootLayout.IsEnabled = true;
            _kpCopyBusy = false;
        }
    }

    private async Task SubmitOwnedKpCopyAsync(PendingKpCopy pending)
    {
        var command = pending.Command;
        var session=pending.Session;
        if(session!=command.Intent.ClientSessionId||!pending.IsUndo&&session!=_kpCopySession)
            throw new SqlWriteDependencyException("Владелец операции копирования изменился.");
        var connection = pending.Origin.Route.Connection;
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        if (pending.Origin.TreeAdmission is { RetainedOwner: not null } admission &&
            (admission.Page is not EstimateView retained ||
             !IndependentCopyOwnerCurrent(pending.Origin.Source, pending.Origin.Route.Nonce!, admission) ||
             !retained.CanAdmitIndependentShellCopy(prepared)))
            throw new SqlWriteDependencyException("Независимость копирования от текущей записи не подтверждена.");
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, command.Intent.ProtocolEpoch!.Value,
            submitted => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submitted))));
        OrderedWriteGate.Ticket? ticket = null;
        ContractCellSaveQueue.Receipt ack;
        var closed = PrepareClosedOrdinaryShellCopy(pending,prepared);
        if(HasForwardTrashToSettle && closed?.ReverseFirst is null)
            throw new SqlWriteDependencyException("Независимое копирование КП не подтверждено. Дождитесь переноса.");
        if(closed is not null)_closedOrdinaryShellCopy=closed;
        _kpCopyPending = pending;
        try
        {
            try
            {
                ticket = closed is null ? _shellTrashOrder.Reserve() : _shellTrashOrder.Reserve(prepared.DomainScope);
                var completion = queue.EnqueueScoped(prepared, ticket);
                if(closed is not null)
                {
                    closed.NativePending=ticket.HasQueueAdmission;
                    if(ticket.HasQueueAdmission && closed.ReverseFirst is {} first)
                        closed.Trash=first.Prepared;
                }
                ack = await completion;
            }
            finally
            {
                if(closed is not null)closed.NativePending=false;
                ticket?.DiscardIfUnused();
                await queue.SealScopedAndDrainAsync();
            }
        }
        catch
        {
            if (ticket?.HasQueueAdmission != true) _kpCopyPending = null;
            else SuspendOwnedUndoTarget(pending); // An admitted exception leaves the outcome unknown.
            throw;
        }

        if (!ack.RequiresScopedReconciliation(session, command.Intent) && !ack.Saved)
        {
            _kpCopyPending = null;
            if(ActiveCopyPair(command) is {} pair)RecordCopyPairNonApplication(pair,command);
            throw new SqlWriteDependencyException(pending.IsUndo
                ? "Отмена копии не выполнена: копия изменена, имеет связи или её безопасное удаление не подтверждено."
                : ack.Error ?? "Копирование КП отклонено.");
        }
        if (ticket?.HasQueueAdmission == true)
            pending = SuspendOwnedUndoTarget(pending);
        if (SqlWriteReceipt.IsConfirmed(session, command.Intent, ack.ScopedResult))
            _kpCopyPending = pending with { Confirmed = ack.ScopedResult };
        await FinishOwnedKpCopyAsync(_kpCopyPending!);
    }

    private PendingKpCopy SuspendOwnedUndoTarget(PendingKpCopy pending)
    {
        if (!pending.IsUndo) return pending;
        var origin = pending.Origin;
        var target = origin.Source.Id;
        // The layout is disabled during submission. Detach this exact editor only
        // after application, or when it is unsafe to assume the copy still exists.
        // CanOpenOwnedFiles may become false due to an unrelated background read.
        if (KpCopyShellCurrent(origin) && _openDocumentId == target &&
            _estimateOpenGeneration == origin.Route.NavigationGeneration &&
            ReferenceEquals(PageHost.Content, origin.Page) && CurrentMode == NavigationMode.Kp &&
            DocumentsWorkspaceSurface.IsVisible)
        {
            ShowEmptyPage();
            if (PageHost.Content is null && _estimateOpenGeneration == origin.Route.NavigationGeneration + 1 &&
                CaptureDocumentFileRoute(origin.Route.Connection) is { } emptyRoute)
                pending = pending with { Origin = origin with { Page = null, Route = emptyRoute } };
        }
        _estimateCache.Remove(target);
        _estimateCacheOrder.Remove(target);
        return _kpCopyPending = pending;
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
        catch (Exception ex)
        {
            ReportOwnedKpCopyFailure(ex,showDialog:false);
            if(ActiveCopyPair(pending.Command) is {} pair)
                ShowCopyPairNotice(pair,ReferenceEquals(pending.Command,pair.SecondCommand),StatusText.Text);
        }
        finally
        {
            ClosedOrdinaryCopyPair? pair=null;
            try{pair=await DrainCopyPairBeforeUnlockAsync();}
            finally
            {
                _kpCopyBusy=false;
                try{if(pair is not null)FinishCopyPairPresentation(pair);}
                finally{ClearSettledClosedOrdinaryShellCopy();}
            }
        }
    }

    private async Task FinishOwnedKpCopyAsync(PendingKpCopy pending, bool allowOpen = true,ClosedOrdinaryCopyPair? secondSlot=null)
    {
        var pair=ActiveCopyPair(pending.Command);
        var session=pending.Session;
        if(session!=pending.Command.Intent.ClientSessionId||
            !ReferenceEquals(secondSlot is null?_kpCopyPending:secondSlot.SecondPending,pending)||
            secondSlot is not null&&(!ReferenceEquals(secondSlot,pair)||pending.IsUndo||session!=secondSlot.Session))
            throw new SqlWriteDependencyException("Владелец ожидающей копии изменился.");
        void SetPending(PendingKpCopy? next)
        {
            var current=secondSlot is null?_kpCopyPending:secondSlot.SecondPending;
            if(current is null||!ReferenceEquals(current.Command,pending.Command)||current.Session!=session)
                throw new SqlWriteDependencyException("Владелец ожидающей копии изменился.");
            if(secondSlot is null)_kpCopyPending=next;
            else secondSlot.SecondPending=next;
        }
        var origin = pending.Origin;
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Вернитесь в исходное подключение копии КП.");
        var route = origin.Route;
        var intent = pending.Command.Intent;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(route.Connection, route.Nonce!, intent));
        // Do not settle or report a recovery result into another shell state.
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Подключение копии КП изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(session, intent, result, journalOnly: true))
        {
            SetPending(null);
            if(pair is not null){RecordCopyPairNonApplication(pair,pending.Command);return;}
            if (!_startupClosed) StatusText.Text = pending.IsUndo
                ? "Создание копии не отменено. Запись не повторялась."
                : "Копия КП не создана. Для новой попытки снова откройте команду.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(session, intent, result);
        SetPending(pending with { Confirmed = result });
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Подключение копии КП изменилось.");
        if (pending.IsUndo)
        {
            await FinishOwnedKpCopyUndoAsync(origin);
            return;
        }
        var overlap = OverlappingClosedCopy(pending.Command);
        using var publication = pair is null?await EnterClosedOrdinaryPublicationAsync(overlap):await EnterCopyPairPublicationAsync();
        if (!KpCopyShellCurrent(origin)) throw new SqlWriteDependencyException("Изменилось подключение копии КП.");
        SqlEmptyKpCreateCommand.PublishedResult read;
        try{read=await pending.Command.ReadConfirmedAsync(route.Connection,session,result);}
        catch{if(pair is not null)pair.ProjectionInvalid=true;throw;}
        var retained = origin.TreeAdmission?.RetainedOwner is not null ? origin.Page as EstimateView : null;
        // Preserve the exact foreign shell receipt for the mounted price FIFO
        // before publication. A real durable copy must not erase A own Undo.
        var retainedReceipt = retained is null || (!read.Superseded && read.Id != origin.Source.Id &&
            IndependentCopyOwnerCurrent(origin.Source, route.Nonce!, origin.TreeAdmission!) &&
            retained.TryRetainIndependentKpCopyReceipt(pending.Command, session, result, read));
        SetPending(null);
        _kpCopyUndo = null;
        const string savedElsewhere = "Копия КП создана, но открытая карточка или её данные изменились. Обновите список (F5).";

        if (!allowOpen || !retainedReceipt ||
            (pair is not null?!CopyPairPublicationCurrent(pair,pending):overlap is null ? !KpCopyViewCurrent(origin, origin.Generation) : !ClosedOrdinaryPublicationCurrent(overlap,copy:true)) ||
            !DocumentLocallyCurrent(origin.Source) || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            read.Superseded || read.Id == origin.Source.Id || read.Navigation is not { } fresh ||
            fresh.Object.Archived || fresh.Object.Id != origin.Folder.Id || fresh.RestoredDocumentId != read.Id ||
            fresh.Documents.SingleOrDefault(d => d.Id == read.Id && d.ObjectId == fresh.Object.Id) is not { } target ||
            !OrdinaryCopyKp(target))
        {
            if(pair is not null)
            {
                pair.ProjectionInvalid=true;
                RecordCopyPairApplied(pair,pending,result,read.Cursor,read.Id);
                return;
            }
            if (!_startupClosed)
            {
                if (retained is not null || overlap is not null) ShowKpCopyNotice($"Копия КП создана (ID {read.Id}). Обновите список F5.");
                else StatusText.Text = savedElsewhere;
            }
            return;
        }
        PublishScopedObjectRows(fresh);
        RefreshNavigation();
        if(pair is not null)
        {
            AdvanceCopyPairPublication(pair);
            RecordCopyPairApplied(pair,pending,result,read.Cursor,read.Id,fresh.Object,target);
            return; // exact copy pair never opens either target while its peer is pending
        }
        if(overlap is not null)
        {
            AdvanceClosedOrdinaryPublication(overlap);
            if (KpCopyShellCurrent(origin) && _objects.Any(o => ReferenceEquals(o, fresh.Object)) &&
                _docs.Any(d => ReferenceEquals(d, target)))
            {
                var own = new OwnKpCopyUndo(origin, target.Id, pending.Command, result,session,
                    ReadOwnedKpCopyUndoEligibilityAsync(pending.Command, route.Connection,session, result, read.Cursor));
                _kpCopyUndo = own;
                _ = ObserveOwnedKpCopyUndoEligibilityAsync(own);
                ShowKpCopyNotice($"Копия КП создана (ID {target.Id}). Список обновлён.");
            }
            else ShowKpCopyNotice($"Копия КП создана (ID {read.Id}). Обновите список F5.");
            return; // the other closed shell operation owns its own publication
        }
        if (retained is not null)
        {
            // Independent mode is sticky: never move away from A, even if
            // its FIFO also finished while B was being committed.
            if (KpCopyShellCurrent(origin) && _objects.Any(o => ReferenceEquals(o, fresh.Object)) &&
                _docs.Any(d => ReferenceEquals(d, target)))
            {
                var own = new OwnKpCopyUndo(origin, target.Id, pending.Command, result,session,
                    ReadOwnedKpCopyUndoEligibilityAsync(pending.Command, route.Connection,session, result, read.Cursor));
                _kpCopyUndo = own;
                _ = ObserveOwnedKpCopyUndoEligibilityAsync(own);
                ShowKpCopyNotice($"Копия КП создана (ID {target.Id}). Текущая смета остаётся открытой.");
            }
            else ShowKpCopyNotice($"Копия КП создана (ID {read.Id}). Обновите список F5.");
            return;
        }
        // Rebuilding the tree raises synchronous callbacks. Recheck ownership after them.
        if (KpCopyViewCurrent(origin, origin.Generation + 1) &&
            read.Cursor.IsCompletedContinuationOf(ScopedShellCursor) &&
            _objects.Any(o => ReferenceEquals(o, fresh.Object)) && _docs.Any(d => ReferenceEquals(d, target)))
        {
            OpenEstimate(target.Id);
            if (_openDocumentId == target.Id && PageHost.Content is EstimateView editor &&
                editor.ScopedNonce == route.Nonce && KpCopyShellCurrent(origin))
            {
                var own = new OwnKpCopyUndo(origin, target.Id, pending.Command, result,session,
                    ReadOwnedKpCopyUndoEligibilityAsync(pending.Command, route.Connection,session, result, read.Cursor));
                _kpCopyUndo = own;
                _ = ObserveOwnedKpCopyUndoEligibilityAsync(own);
            }
        }
        else if (!_startupClosed) StatusText.Text = savedElsewhere;
    }

    private async Task<bool?> ReadOwnedKpCopyUndoEligibilityAsync(SqlKpCopyCommand command, string connection,Guid session,
        SqlWriteExecutionResult result, SqlWriteFeedCursor confirmed)
    {
        try
        {
            return await command.ReadUndoSchemaEligibilityAsync(connection, session, result, confirmed)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogError(ex);
            return null;
        }
    }

    private async Task ObserveOwnedKpCopyUndoEligibilityAsync(OwnKpCopyUndo own)
    {
        // Never revive a superseded copy; only a proven false removes this exact receipt.
        if (await own.SchemaEligible != false || !ReferenceEquals(_kpCopyUndo, own)) return;
        _kpCopyUndo = null;
        if (KpCopyShellCurrent(own.Origin) && _openDocumentId == own.TargetId &&
            DocumentsWorkspaceSurface.IsVisible && CurrentMode == NavigationMode.Kp &&
            PageHost.Content is EstimateView editor && editor.ScopedNonce == own.Origin.Route.Nonce)
            StatusText.Text = "Копия КП создана. Для этой базы автоматическая отмена недоступна.";
    }

    private async Task FinishOwnedKpCopyUndoAsync(KpCopyOrigin origin)
    {
        var route = origin.Route;
        var id = origin.Source.Id;
        var displayed = RequireScopedShellCursor();
        var read = await SqlFeedSnapshot.RunOwnedSchema32Async(route.Connection, route.Nonce!, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var exists = Workspace.ReadDocumentMetadata(conn, id, ct, tx) is not null;
            Workspace.ScopedObjectNavigation? fresh = null;
            if (!exists)
                try { fresh = Workspace.ReadScopedObjectNavigation(conn, tx, origin.Folder.Id, null, cursor, ct); }
                catch (SqlWriteDependencyException) { } // Object may have been removed or archived after commit.
            return (Cursor: cursor, Exists: exists, Navigation: fresh);
        }, default);
        if (!KpCopyShellCurrent(origin) || !read.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
            throw new SqlWriteDependencyException("Изменилось подключение. Сверьте отмену через F5.");
        _kpCopyPending = null;
        _kpCopyUndo = null;
        if (read.Exists || !KpCopyViewCurrent(origin, origin.Generation) || read.Navigation is not { } current ||
            current.Documents.Any(d => d.Id == id))
        {
            StatusText.Text = "Отмена подтверждена журналом. Для актуального списка нажмите F5.";
            return;
        }
        PublishScopedObjectRows(current);
        RefreshNavigation();
        StatusText.Text = "Создание копии КП отменено. Исходное КП не затронуто.";
    }
}
