using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;
using DopCommand = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _emptyKpTrashSession = Guid.NewGuid();
    private bool _emptyKpTrashBusy, _emptyKpTrashCloseGuard;
    // UI-only current phase. Never used as write, owner or recovery authority.
    private string? _kpTrashProgress;
    private PendingEmptyKpTrash? _emptyKpTrashPending;

    private sealed record ForwardTrash(ISqlWriteAdapter Adapter, SqlWriteIntent Intent, SqlWriteFeedCursor Cursor,
        long Id, long ObjectId, string Title, string ObjectName, string Caption,
        Func<SqlConnection, SqlTransaction, Guid, SqlWriteExecutionResult, SqlWriteFeedCursor, CancellationToken, long> ReadConfirmedEntry, long? RetainedMain = null,decimal? ContractTotal=null, int Sections = 0, int Positions = 0, int ProcurementCount = 0, bool HasLegacyArea = false);

    private sealed record PendingEmptyKpTrash(string Connection, string Nonce, object Server, ForwardTrash Command,
        long Visit, long Generation, object? Page, NavigationMode Mode, Guid Session,
        SqlWriteExecutionResult? Confirmed = null);

    internal static string KpTrashCaption(bool hasContents) =>
        hasContents ? "Перенести КП в корзину…" : "Перенести пустое КП в корзину…";
    internal const string KpTrashUnavailable =
        "Для переноса нужны независимое неподписанное КП и возможность полностью восстановить его из корзины.";

    internal bool CanOfferOwnedEmptyKpTrash(DocRow doc) => KpTrashLocalRefusal(doc) is null;

    private string? KpTrashLocalRefusal(DocRow doc)
    {
        if(_startupClosed)return "Окно закрывается.";
        if(_emptyKpTrashPending is not null)return "Сначала сверьте предыдущий перенос в корзину через F5; запись не будет повторена.";
        if(_emptyKpTrashBusy)return "Уже выполняется проверка или перенос КП в корзину.";
        if(HasKpCopyToSettle && !CanJoinClosedOrdinaryShellCopy(doc))
            return "Дождитесь завершения копирования КП; независимый перенос этого объекта не подтверждён.";
        if(!SqlRuntimeAdmission.Active || !TrashCommand.ClientCanPrepare)return "Перенос КП в корзину не допущен в этой установке S-01.";
        if(ScopedShellNonce is null || _serverConn is null || _sqlConnectionString is null)
            return "Перенос КП в корзину требует активного подключения S-01.";
        if(ScopedShellCursor is not {IsPartial:false})return "Не получен полный снимок списка КП. Обновите список (F5).";
        if(CurrentMode!=NavigationMode.Kp)return "Откройте КП в рабочем разделе КП, а не в архиве или договоре.";
        if(!DocumentLocallyCurrent(doc))return "КП изменилось. Обновите список (F5).";
        if(doc.Locked)return "КП подписано или заблокировано. Перенос в корзину запрещён.";
        if(doc.IsKpArchived)return "КП находится в архиве. Сначала верните его в работу.";
        if(!IsKpTrashCandidate(doc))return KpTrashUnavailable;
        if(!_objects.Any(o=>o.Id==doc.ObjectId && !o.Archived))return "Объект изменился или архивирован. Обновите список (F5).";
        return CanStartDocumentMutation(doc)?null:"Завершите текущую правку и сверьте запись; затем повторите перенос КП.";
    }

    private void ShowKpTrashNotice(string message,bool busy=false,bool readingOrWriting=false)
    {
        if(_closedOrdinaryTrashPair is {} pair)
        {
            pair.FirstNotice=message;pair.FirstBusy=busy;
            RenderTrashPairNotice(pair);
            return;
        }
        ShowKpTrashNoticeCore(message,busy,readingOrWriting);
    }

    private void ShowKpTrashNoticeCore(string message,bool busy=false,bool readingOrWriting=false)
    {
        if(_startupClosed)return;
        _kpTrashProgress=busy?message:null;
        StatusText.Text=message; // diagnostics-only collapsed shell status
        KpTrashNoticeText.Text=message;
        KpTrashNoticeProgress.Visibility=readingOrWriting?Visibility.Visible:Visibility.Collapsed;
        KpTrashNoticeDismiss.Visibility=busy?Visibility.Collapsed:Visibility.Visible;
        KpTrashNotice.Visibility=Visibility.Visible;
    }

    private void DismissKpTrashNotice_Click(object sender,RoutedEventArgs e)
    {
        if(!_emptyKpTrashBusy && _kpTrashProgress is null)KpTrashNotice.Visibility=Visibility.Collapsed;
    }

    private void ShowKpTrashBusyOnRefresh(bool closing=false)
    {
        if(_kpTrashProgress is not {} current || _startupClosed)return; // paired DOP unchanged
        StartupTrace.LiveMark(closing?"live_ui_kp_trash_close_busy":"live_ui_kp_trash_refresh_busy");
        StatusText.Text=current;
        KpTrashNoticeText.Text=current;
        KpTrashNotice.Visibility=Visibility.Visible;
    }

    // A confirmed readback may settle without publishing to a changed shell.
    // Never leave that old shell's unfinished notice spinning, never overwrite
    // a terminal notice, and never change pending receipt/owner authority here.
    private void ClearUnsettledKpTrashNotice()
    {
        if(_kpTrashProgress is null)return;
        _kpTrashProgress=null;
        if(_startupClosed)return;
        StartupTrace.LiveMark("live_ui_kp_trash_progress_cleared");
        KpTrashNoticeProgress.Visibility=Visibility.Collapsed;
        KpTrashNoticeDismiss.Visibility=Visibility.Visible;
        KpTrashNotice.Visibility=Visibility.Collapsed;
    }

    private void ReportKpTrashLocalRefusal(string reason,bool ownsProgress=false)
    {
        StartupTrace.LiveMark("live_ui_kp_trash_local_refused");
        // A second stale click must not overwrite an admitted operation's UI.
        if(!ownsProgress && _kpTrashProgress is not null){StartupTrace.LiveMark("live_ui_kp_trash_busy_click_refused");return;}
        ShowKpTrashNotice(reason);
    }

    // All KP menus offer the same command immediately. The exact native capture
    // starts only on click; menu opening neither queries SQL nor prepares a write.
    internal void AddKpTrashToMenu(ContextMenu menu, DocRow doc, bool hasContents,
        Func<bool> current, Func<bool>? ownsMenu = null)
    {
        var item = ContextMenuIcons.Create(KpTrashCaption(hasContents), "Trash", true, danger: true);
        void LocalAvailability()
        {
            var refusal=KpTrashLocalRefusal(doc);
            item.IsEnabled=refusal is null;
            item.ToolTip=refusal??"Проверить и перенести КП в корзину с возможностью восстановления.";
            ToolTipService.SetShowOnDisabled(item,true);
            if(refusal is not null)StartupTrace.LiveMark("live_ui_kp_trash_menu_local_unavailable");
        }
        LocalAvailability(); // no SQL or prepared write in menu construction
        menu.Opened+=(_,_)=>LocalAvailability();
        menu.Items.Add(item);
        var page=PageHost.Content;var server=_serverConn;var connection=_sqlConnectionString;
        var nonce=ScopedShellNonce;var shown=ScopedShellCursor;var visit=_estimateOpenGeneration;
        var generation=_navigationDataGeneration;var mode=CurrentMode;
        bool TargetCurrent()=>current() && (!menu.IsOpen || ownsMenu?.Invoke()!=false) &&
            ReferenceEquals(page,PageHost.Content) && ReferenceEquals(server,_serverConn) &&
            connection==_sqlConnectionString && nonce==ScopedShellNonce && mode==CurrentMode &&
            visit==_estimateOpenGeneration && generation==_navigationDataGeneration &&
            (shown is null || ScopedShellCursor?.IsCompletedContinuationOf(shown)==true);
        item.Click += async (_, _) =>
        {
            using var live=StartupTrace.LiveOperation();
            StartupTrace.LiveMark("live_ui_kp_trash_click");
            if(TargetCurrent())
            {
                menu.IsOpen=false;
                if(TargetCurrent())
                {
                    await RunOwnedEmptyTrashAsync(doc,dop:false);
                    return;
                }
            }
            StartupTrace.LiveMark("live_ui_kp_trash_target_refused");
            ReportKpTrashLocalRefusal(KpTrashLocalRefusal(doc)??"Документ или открытый список изменились. Откройте меню снова.");
        };
    }

    internal static bool IsKpTrashCandidate(DocRow doc) => doc is
    {
        Kind: "kp", Positions: >= 0, IsStage: false, StageRest: false, IsKpArchived: false,
        Locked: false, BaseContractId: null, LegalIdentity: { AgreementId: null, AnnexNumber: "" }
    };

    private bool CanOfferOwnedEmptyDopTrash(DocRow doc) =>
        SqlRuntimeAdmission.Active && SqlWriteProtocolAdmission.IsFixture32Kind(DopCommand.FixtureKind) &&
        SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind) &&
        !_startupClosed && !_emptyKpTrashBusy && _emptyKpTrashPending is null &&
        ScopedShellNonce is not null && ScopedShellCursor is { IsPartial: false } &&
        CurrentMode == NavigationMode.Contracts && doc is
        {
            Kind: "dop", Positions: 0, StageOf: null, StageNo: 0, StageRest: false, Locked: false,
            BaseContractId: > 0, CompanyId: > 0, LegalIdentity: { ActiveCard: true, AgreementId: > 0, AnnexNumber: "" }
        } && doc.CompanyId == doc.LegalIdentity.CompanyId &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) && DocumentLocallyCurrent(doc) &&
        CanStartDocumentMutation(doc) && EmptyDopParentSettled(doc);

    private bool EmptyDopParentSettled(DocRow doc) =>
        _docs.Any(d => d.Id == doc.BaseContractId && d.ObjectId == doc.ObjectId &&
            SqlEmptyDopCreateCommand.SupportsRetainedParent(d) &&
            d.LegalIdentity?.AgreementId == doc.LegalIdentity?.AgreementId && CanStartDocumentMutation(d));

    // A prepared original belongs to a single menu, never to the shell session.
    // Do not recapture a different family when a stale menu item is clicked.
    private sealed record EmptyTrashMenuReview(DocRow Document, object? Page, object Server, string Connection,
        string Nonce, SqlWriteFeedCursor Shown, long Visit, long Generation, ForwardTrash Command, bool Dop)
    {
        internal bool Current(MainWindow shell, DocRow doc) =>
            ReferenceEquals(Document, doc) && ReferenceEquals(Page, shell.PageHost.Content) &&
            ReferenceEquals(Server, shell._serverConn) && Connection == shell._sqlConnectionString &&
            Nonce == shell.ScopedShellNonce && ReferenceEquals(Shown, shell.ScopedShellCursor) &&
            Visit == shell._estimateOpenGeneration && Generation == shell._navigationDataGeneration &&
            shell.CurrentMode == (Dop ? NavigationMode.Contracts : NavigationMode.Kp) && shell.DocumentLocallyCurrent(doc) &&
            (Dop ? Command.Adapter is DopCommand && shell.EmptyDopParentSettled(doc) && Command.RetainedMain == doc.BaseContractId :
                Command.Adapter is TrashCommand trash && Command.RetainedMain is null && IsKpTrashCandidate(doc) &&
                ReferenceEquals(Command.Intent, trash.Intent) && Command.Intent.Kind == trash.Kind &&
                Command.Sections == trash.Basis.Sections && Command.Positions == trash.Basis.Positions &&
                Command.ProcurementCount == trash.Basis.ProcurementCount && Command.HasLegacyArea == trash.Basis.HasLegacyArea) &&
            Command.Id == doc.Id && Command.ObjectId == doc.ObjectId && Command.Cursor.IsCompletedContinuationOf(Shown);
    }

    internal Task EnableProbedEmptyDopTrashAsync(MenuItem item, DocRow doc, Func<bool> menuCurrent) =>
        EnableProbedEmptyTrashAsync(item, doc, dop: true, menuCurrent);

    private async Task EnableProbedEmptyTrashAsync(MenuItem item, DocRow doc, bool dop, Func<bool> menuCurrent)
    {
        if (item.Tag is CancellationTokenSource previous) previous.Cancel();
        item.IsEnabled = false;
        item.Tag = null;
        item.ToolTip = dop ? ScopedDocumentDeleteUnavailable : KpTrashUnavailable;
        bool CanOffer() => dop ? CanOfferOwnedEmptyDopTrash(doc) : CanOfferOwnedEmptyKpTrash(doc);
        if (!menuCurrent() || !CanOffer() ||
            _sqlConnectionString is not { } connection || _serverConn is not { } server ||
            ScopedShellNonce is not { } nonce || ScopedShellCursor is not { } shown) return;
        var page = PageHost.Content;
        var visit = _estimateOpenGeneration;
        var generation = _navigationDataGeneration;
        using var probe = new CancellationTokenSource();
        item.Tag = probe;
        void Cancel(object sender, RoutedEventArgs e) => probe.Cancel();
        item.Unloaded += Cancel;
        try
        {
            // Same Snapshot as the actual command, including both adapters,
            // receipt slot, restorable payload and negative references. No write.
            var command = await CaptureEmptyTrashAsync(connection, nonce, shown, doc, dop, token: probe.Token);
            var review = new EmptyTrashMenuReview(doc, page, server, connection, nonce, shown, visit, generation, command, dop);
            if (probe.IsCancellationRequested || !ReferenceEquals(item.Tag, probe) || !menuCurrent() ||
                !CanOffer() || !review.Current(this, doc)) return;
            if(!dop && HasKpCopyToSettle && command.Adapter is not TrashCommand {Kind:TrashCommand.PopulatedFixtureKind})
            {
                item.ToolTip="Независимый перенос этого КП не подтверждён.";
                return;
            }
            item.Tag = review;
            if (!dop) item.Header = KpTrashCaption(command.Sections > 0);
            item.ToolTip = null;
            item.IsEnabled = true;
        }
        catch (Exception) when (probe.IsCancellationRequested) { }
        catch (SqlWriteDependencyException ex)
        {
            if (!probe.IsCancellationRequested && ReferenceEquals(item.Tag, probe) && menuCurrent())
                item.ToolTip = ex.Message;
        }
        catch (Exception ex) { LogError(ex); }
        finally
        {
            item.Unloaded -= Cancel;
            if (ReferenceEquals(item.Tag, probe)) item.Tag = null;
        }
    }

    private bool EmptyKpTrashAffects(int documentId) =>
        TrashPendingAffects(_emptyKpTrashPending,documentId) || TrashPendingAffects(_closedOrdinaryTrashPair?.Pending,documentId) || TrashPendingAffects(_pairedTrashRecovery,documentId);

    private bool TrashPendingAffects(PendingEmptyKpTrash? pending,int documentId) => pending is not null &&
        pending.Command.Adapter is not SqlServerWorkspace.SqlEmptyObjectTrashCommand &&
        pending.Nonce==ScopedShellNonce && pending.Connection==_sqlConnectionString &&
        pending.Command.Id==documentId;

    internal Task RunOwnedEmptyDopTrashAsync(DocRow doc, MenuItem? item = null) => RunReviewedEmptyTrashAsync(doc, dop: true, item);

    private Task RunReviewedEmptyTrashAsync(DocRow doc, bool dop, MenuItem? item)
    {
        if (item is null) return RunOwnedEmptyTrashAsync(doc, dop);
        var review = item.Tag as EmptyTrashMenuReview;
        item.Tag = null;
        item.IsEnabled = false; // one shot, including cancellation or a known refusal
        if (review is not null && review.Dop == dop && review.Current(this, doc))
            return RunOwnedEmptyTrashAsync(doc, dop, review: review);
        StatusText.Text = "Документ или состав договора изменились. Откройте меню снова.";
        return Task.CompletedTask;
    }

    private async Task<ForwardTrash> CaptureEmptyTrashAsync(string connection, string nonce, SqlWriteFeedCursor shown,
        DocRow doc, bool dop, CancellationToken token = default)
    {
        var operation = Guid.NewGuid();
        if (dop)
        {
            var dopBasis = await DopCommand.CaptureAsync(connection, nonce, shown, doc, operation, _emptyKpTrashSession, token);
            var dopCommand = new DopCommand(nonce, dopBasis);
            return new(dopCommand, dopCommand.Intent, dopBasis.Cursor, dopBasis.Evidence.OldId, dopBasis.Evidence.ObjectId,
                dopBasis.Title, dopBasis.ObjectName, "ДС", dopCommand.ReadConfirmedEntry, dopBasis.Evidence.ParentMainId,dopBasis.Family.RetainedActs?.SelectedContribution?.Totals.Total);
        }
        var basis = await TrashCommand.CaptureOfferedAsync(connection, nonce, shown, doc.Id, doc.ObjectId, token);
        var command = new TrashCommand(nonce, basis, operation, _emptyKpTrashSession);
        return new(command, command.Intent, basis.Cursor, basis.Id, basis.ObjectId, basis.Title, basis.ObjectName,
            "КП", command.ReadConfirmedEntry, Sections: basis.Sections, Positions: basis.Positions, ProcurementCount: basis.ProcurementCount, HasLegacyArea: basis.HasLegacyArea);
    }

    private bool CanKeepIndependentEstimateForKpTrash(DocRow target) =>
        IsKpTrashCandidate(target) && PageHost.Content is EstimateView owner &&
        _openDocumentId is int open && open != target.Id &&
        _docs.FirstOrDefault(row => row.Id == open) is { } current &&
        IsKpTrashCandidate(current) && current.ObjectId != target.ObjectId &&
        owner.MatchesDocumentIdentity(current) && IsCurrentEstimatePage(open, current.ObjectId, owner) &&
        owner.ScopedNonce == ScopedShellNonce && owner.CanKeepMountedDuringIndependentKpTrash &&
        owner.CanStartIndependentShellReceipt;

    private async Task RunOwnedEmptyTrashAsync(DocRow doc, bool dop, EmptyTrashMenuReview? review = null)
    {
        if (!(dop ? CanOfferOwnedEmptyDopTrash(doc) : CanOfferOwnedEmptyKpTrash(doc)) ||
            _sqlConnectionString is not { } connection || _serverConn is not { } server ||
            ScopedShellNonce is not { } nonce || ScopedShellCursor is not { } shown)
        {
            if(!dop)ReportKpTrashLocalRefusal(KpTrashLocalRefusal(doc)??"Нет актуального подключения для переноса КП.");
            return;
        }

        var visit = _estimateOpenGeneration;
        var generation = _navigationDataGeneration;
        var page = PageHost.Content;
        var expectedMode = dop ? NavigationMode.Contracts : NavigationMode.Kp;
        var title = dop ? "Перенос ДС в корзину" : "Перенос КП в корзину";
        string? CurrentRefusal()
        {
            if(_startupClosed || connection!=_sqlConnectionString || nonce!=ScopedShellNonce ||
                visit!=_estimateOpenGeneration || generation!=_navigationDataGeneration ||
                !ReferenceEquals(server,_serverConn) || !ReferenceEquals(PageHost.Content,page) ||
                ScopedShellCursor?.IsCompletedContinuationOf(shown)!=true || !DocumentLocallyCurrent(doc) ||
                CurrentMode!=expectedMode || dop && !EmptyDopParentSettled(doc))
                return "Документ или открытый список изменились. Откройте меню снова.";
            if(!CanStartDocumentMutation(doc) ||
                (!CanLeaveScopedEstimate() && (dop || !CanKeepIndependentEstimateForKpTrash(doc))))
                return "Завершите текущую правку и сверьте запись; затем повторите перенос.";
            if(!dop && HasKpCopyToSettle && !CanJoinClosedOrdinaryShellCopy(doc))
                return "Дождитесь завершения копирования КП; независимый перенос этого объекта не подтверждён.";
            if(ArchiveSharesBusyShell() || _kpArchiveBusy || _kpArchivePending is not null ||
                _objectArchiveBusy || _objectArchivePending is not null || HasKpApplicationToSettle || _objectCardTransitionPending ||
                HasLegalTransferToSettle)
                return "Выполняется другое изменение документов. Завершите его или сверьте результат через F5.";
            return _objects.Any(o=>o.Id==doc.ObjectId && !o.Archived)?null:"Объект изменился или архивирован. Обновите список (F5).";
        }
        bool Current()=>CurrentRefusal() is null;
        bool disabled = false;
        IDisposable? restricted = null;
        ClosedOrdinaryShellTrash? first=null;
        _emptyKpTrashBusy = true;
        InstallEmptyKpTrashCloseGuard();
        try
        {
            if(CurrentRefusal() is {} reason)
            {
                if(!dop)ReportKpTrashLocalRefusal(reason,ownsProgress:true);
                return;
            }
            if(!dop)
            {
                StartupTrace.LiveMark("live_ui_kp_trash_capture_begin");
                ShowKpTrashNotice("Проверяем КП и возможность восстановления из корзины…",busy:true,readingOrWriting:true);
            }
            ForwardTrash command;
            using(dop?null:StartupTrace.LiveMeasure("live_ui_kp_trash_capture"))
                command=review?.Command??await CaptureEmptyTrashAsync(connection,nonce,shown,doc,dop);
            bool ReviewCurrent() => Current() && (review is null || review.Current(this, doc)) &&
                (CanLeaveScopedEstimate() || !dop && command.Adapter is TrashCommand {Kind:TrashCommand.PopulatedFixtureKind} &&
                    CanKeepIndependentEstimateForKpTrash(doc)) &&
                command.Cursor.IsCompletedContinuationOf(ScopedShellCursor);
            if (!ReviewCurrent())
            {
                if(!dop){StartupTrace.LiveMark("live_ui_kp_trash_capture_owner_refused");ReportKpTrashLocalRefusal("Документ изменился во время проверки. Откройте меню снова.",ownsProgress:true);}
                return;
            }
            if(!dop)
            {
                StartupTrace.LiveMark("live_ui_kp_trash_capture_complete");
                ShowKpTrashNotice("КП проверено. Подтвердите перенос в корзину.",busy:true);
            }
            var populated = command.Sections > 0;
            var targetCaption = populated ? command.Caption : $"пустое {command.Caption}";
            // The empty ordinary KP has just this one confirmation. Identical
            // document or object names must still display the exact reviewed IDs.
            var documentLabel = dop ? command.Title : WorkspaceDeletePresentation.TargetLabel(command.Title, command.Id);
            var objectLabel = dop ? command.ObjectName : WorkspaceDeletePresentation.TargetLabel(command.ObjectName, command.ObjectId);
            var question = $"Перенести {targetCaption} «{documentLabel}» из объекта «{objectLabel}» в корзину?\n\n" +
                (command.RetainedMain is long main
                    ? $"Основное приложение (ID {main}) останется в работе. Из корзины ДС можно вернуть только к нему."
                    : "Из корзины его можно восстановить. Другие документы не затрагиваются.");
            if(command.ContractTotal is decimal amount)
                question+=$"\nСумма ДС {Money.Format(amount)} ₽ будет исключена из договора. Итоги остальных документов останутся неизменными.";
            var contents = WorkspaceDeletePresentation.SnapshotDetails(0, command.Sections, command.Positions)
                .ToList();
            if (command.ProcurementCount > 0) contents.Add($"записи закупок: {command.ProcurementCount}");
            if (command.HasLegacyArea) contents.Add("свёртка м² и исходные строки");
            if (populated) question += "\n\n" + string.Join("\n", contents.Select(line => "• " + line));
            bool confirmed;
            using(dop?null:StartupTrace.LiveMeasure("live_ui_kp_trash_confirmation"))
                confirmed = dop || populated ? WorkspaceDeletionDialog.Confirm(this, title, question) :
                    MessageBox.Show(this, question, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) == MessageBoxResult.Yes;
            if(!dop && !confirmed)
            {
                StartupTrace.LiveMark("live_ui_kp_trash_confirmation_cancel");
                ShowKpTrashNotice("Перенос КП отменён. Ничего не изменилось.");
            }
            if (!confirmed) return;
            if(!dop)StartupTrace.LiveMark("live_ui_kp_trash_confirmation_accepted");
            if(populated && !ReviewCurrent())
                throw new SqlWriteDependencyException("Документ изменился после подтверждения. Откройте меню снова.");
            using var detailsTiming=!dop && populated?StartupTrace.LiveMeasure("live_ui_kp_trash_confirmation_details"):null;
            if(populated && new ConfirmDeleteDialog(
                    WorkspaceDeletePresentation.TargetLabel(command.Title, command.Id), contents, "документ")
                { Owner = this }.ShowDialog() != true)
            {
                if(!dop)
                {
                    StartupTrace.LiveMark("live_ui_kp_trash_confirmation_details_cancel");
                    ShowKpTrashNotice("Перенос КП отменён. Ничего не изменилось.");
                }
                return;
            }
            detailsTiming?.Dispose();
            if(!dop && populated)StartupTrace.LiveMark("live_ui_kp_trash_confirmation_details_accepted");
            if (!ReviewCurrent()) throw new SqlWriteDependencyException("Документ изменился. Откройте команду снова.");
            if(!dop)ShowKpTrashNotice("Подготавливаем перенос КП в корзину…",busy:true,readingOrWriting:true);
            using var prepareTiming=dop?null:StartupTrace.LiveMeasure("live_ui_kp_trash_prepare");
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command.Adapter);
            prepareTiming?.Dispose();
            CancelNavigationRefresh();
            if (!RootLayout.IsEnabled || !ReviewCurrent())
                throw new SqlWriteDependencyException("Документ изменился после подтверждения. Обновите список.");
            first=!dop?PrepareReverseFirstTrash(doc,command,prepared,connection,nonce,server):null;
            if(first is not null)restricted=EnterReverseCopyOnlyLayout(first);
            else
            {
                disabled = true;
                RootLayout.IsEnabled = false;
            }
            if (!ReviewCurrent())
                throw new SqlWriteDependencyException("Контекст документа изменился перед записью.");

            await SubmitForwardTrashAsync(connection,nonce,server,command,prepared,ReviewCurrent,
                () => { if (_openDocumentId==doc.Id) ShowEmptyPage(); },first);
        }
        catch (Exception ex)
        {
            if(!dop)StartupTrace.LiveMark(_emptyKpTrashPending is null?"live_ui_kp_trash_refused":"live_ui_kp_trash_reconcile_required");
            ReportEmptyKpTrashFailure(ex,kp:!dop);
        }
        finally
        {
            await JoinTrashPairBeforeReleaseAsync(first);
            restricted?.Dispose();
            if (disabled && !_startupClosed) RootLayout.IsEnabled = true;
            _emptyKpTrashBusy = false;
            if(!dop)ClearUnsettledKpTrashNotice();
            ClearSettledClosedOrdinaryShellCopy();
        }
    }

    private async Task SubmitForwardTrashAsync(string connection,string nonce,object server,ForwardTrash command,
        SqlWritePreparedCommand prepared,Func<bool> ReviewCurrent,Action? onAdmission=null,
        ClosedOrdinaryShellTrash? first=null)
    {
        bool kp=command.Adapter is TrashCommand;
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_emptyKpTrashSession,
            command.Cursor.ProtocolEpoch, input =>
            {
                using var nativeTiming=kp?StartupTrace.LiveMeasure("live_ui_kp_trash_native_execute"):null;
                return Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, input));
            }));
        var pending = new PendingEmptyKpTrash(connection, nonce, server, command,
            _estimateOpenGeneration, _navigationDataGeneration, PageHost.Content, CurrentMode,_emptyKpTrashSession);
        OrderedWriteGate.Ticket? ticket = null;
        ContractCellSaveQueue.Receipt ack;
        try
        {
            if (!ReviewCurrent()) throw new SqlWriteDependencyException("Документ больше не относится к открытому объекту.");
            if(first is not null && (!ReverseFirstTrashCurrent(first) || !ReferenceEquals(first.Prepared,prepared)))
                throw new SqlWriteDependencyException("Рабочая область изменилась перед независимым переносом.");
            _emptyKpTrashPending = pending;
            using var queueTiming=kp?StartupTrace.LiveMeasure("live_ui_kp_trash_queue_admission"):null;
            var overlap=PrepareClosedOrdinaryShellTrash(command,prepared);
            if(HasKpCopyToSettle && command.Adapter is TrashCommand && overlap is null)
                throw new SqlWriteDependencyException("Независимый перенос КП не подтверждён. Дождитесь копирования.");
            ticket = overlap is null && first is null ? _shellTrashOrder.Reserve() : _shellTrashOrder.Reserve(prepared.DomainScope);
            var completion = queue.EnqueueScoped(prepared, ticket);
            if(overlap is not null && ticket.HasQueueAdmission)overlap.Trash=prepared;
            if(first is not null)first.NativePending=ticket.HasQueueAdmission;
            queueTiming?.Dispose();
            if (ticket.HasQueueAdmission) onAdmission?.Invoke();
            if (ticket.HasQueueAdmission)
                pending = _emptyKpTrashPending = pending with
                {
                    Visit = _estimateOpenGeneration,
                    Generation = _navigationDataGeneration,
                    Page = PageHost.Content,
                    Mode = CurrentMode
                };
            // onAdmission may show the empty page and reset the hidden status.
            // Only ordinary KP gets its own visible progress until receipt.
            if(kp && ticket.HasQueueAdmission)
            {
                StartupTrace.LiveMark("live_ui_kp_trash_queue_admitted");
                ShowKpTrashNotice("Переносим КП в корзину. Ожидаем подтверждения SQL Server…",busy:true,readingOrWriting:true);
            }
            using(kp?StartupTrace.LiveMeasure("live_ui_kp_trash_queue_wait"):null)
                ack = await completion;
        }
        catch
        {
            ticket?.DiscardIfUnused();
            if (ticket is null || !ticket.HasQueueAdmission) _emptyKpTrashPending = null;
            throw;
        }
        finally
        {
            if(first is not null)first.NativePending=false;
            using var drainTiming=kp?StartupTrace.LiveMeasure("live_ui_kp_trash_queue_drain"):null;
            await queue.SealScopedAndDrainAsync();
        }
        if(kp)StartupTrace.LiveMark("live_ui_kp_trash_queue_completed");

        if (!ack.RequiresScopedReconciliation(_emptyKpTrashSession, command.Intent) && !ack.Saved)
        {
            _emptyKpTrashPending = null;
            throw new SqlWriteDependencyException(ack.Error ?? "Перенос в корзину отклонён.");
        }
        if (SqlWriteReceipt.IsConfirmed(_emptyKpTrashSession, command.Intent, ack.ScopedResult))
            _emptyKpTrashPending = pending with { Confirmed = ack.ScopedResult };
        await FinishEmptyKpTrashAsync();
    }

    private void InstallEmptyKpTrashCloseGuard()
    {
        if (_emptyKpTrashCloseGuard) return;
        _emptyKpTrashCloseGuard = true;
        Closing += (_, args) =>
        {
            if (!_emptyKpTrashBusy && _emptyKpTrashPending is null) return;
            args.Cancel = true;
            const string message = "Дождитесь переноса в корзину или сверьте результат через F5.";
            if(_kpTrashProgress is not null)ShowKpTrashBusyOnRefresh(closing:true);
            else if(_emptyKpTrashPending?.Command.Adapter is TrashCommand)ShowKpTrashNotice(message);
            else StatusText.Text=message;
        };
    }

    private async Task RecoverEmptyKpTrashAsync()
    {
        if (_emptyKpTrashBusy || _emptyKpTrashPending is null) return;
        bool kp=_emptyKpTrashPending.Command.Adapter is TrashCommand;
        using var recoveryTrace=kp?StartupTrace.LiveOperation():null;
        if(kp)StartupTrace.LiveMark("live_ui_kp_trash_refresh_reconcile");
        _emptyKpTrashBusy = true;
        try { await FinishEmptyKpTrashAsync(); }
        catch (Exception ex) { ReportEmptyKpTrashFailure(ex,kp); }
        finally { PromotePairedTrashRecoveryIfReady(); _emptyKpTrashBusy = false; if(kp)ClearUnsettledKpTrashNotice(); ClearSettledClosedOrdinaryShellCopy(); }
    }

    private void ReportEmptyKpTrashFailure(Exception ex,bool kp=false)
    {
        LogError(ex);
        if (_startupClosed)return;
        var message=_emptyKpTrashPending is null ? ex.Message :
            "Результат переноса не сверён. Нажмите F5; запись не будет повторена. " + ex.Message;
        if(kp)ShowKpTrashNotice(message);
        else StatusText.Text=message;
    }

    private async Task FinishEmptyKpTrashAsync(ClosedOrdinaryTrashPair? second=null)
    {
        var pending = (second is null?_emptyKpTrashPending:second.Pending)
            ?? throw new SqlWriteDependencyException("Нет ожидающего переноса.");
        void SetPending(PendingEmptyKpTrash? next)
        {
            if(second is null)_emptyKpTrashPending=next;
            else second.Pending=next;
        }
        void Notice(string message,bool busy=false,bool readingOrWriting=false)
        {
            if(second is null)ShowKpTrashNotice(message,busy,readingOrWriting);
            else ShowTrashPairSecondNotice(second,message,busy,readingOrWriting);
        }
        var session=pending.Session;
        bool SameShell() => !_startupClosed && ReferenceEquals(pending.Server, _serverConn) &&
            pending.Connection == _sqlConnectionString && pending.Nonce == ScopedShellNonce &&
            ScopedShellCursor?.IsCompletedContinuationOf(pending.Command.Cursor) == true;
        if (!SameShell()) throw new SqlWriteDependencyException("Для сверки вернитесь к исходному подключению S-01.");
        var command = pending.Command;
        bool kp=command.Adapter is TrashCommand;
        if(kp)
            Notice("Проверяем результат переноса КП в журнале SQL Server…",busy:true,readingOrWriting:true);
        using var reconcileTiming=kp && pending.Confirmed is null?StartupTrace.LiveMeasure("live_ui_kp_trash_reconcile"):null;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        reconcileTiming?.Dispose();
        // Do not settle or report a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, result, journalOnly: true))
        {
            SetPending(null);
            if (SameShell())
            {
                var message=$"{command.Caption} не перенесено в корзину. Запись не повторялась.";
                if(kp){StartupTrace.LiveMark("live_ui_kp_trash_confirmed_nonapplication");Notice(message);}
                else StatusText.Text=message;
            }
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(session, command.Intent, result);
        if(kp)
        {
            StartupTrace.LiveMark("live_ui_kp_trash_confirmed");
            Notice("Перенос КП подтверждён. Сверяем запись корзины и обновляем список…",busy:true,readingOrWriting:true);
        }
        SetPending(pending with { Confirmed = result });
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после подтверждения.");
        var visit = pending.Visit;
        var generation = pending.Generation;
        var page = pending.Page;
        var mode = pending.Mode;
        var overlap=OverlappingClosedTrash(command);
        var pair=ActiveTrashPair(command);
        if(second is not null&&!ReferenceEquals(second,pair))
            throw new SqlWriteDependencyException("Владелец второго переноса изменился.");
        using var publication=pair is null?await EnterClosedOrdinaryPublicationAsync(overlap):
            await EnterTrashPairPublicationAsync();
        if(!SameShell())throw new SqlWriteDependencyException("Подключение изменилось после подтверждения.");
        var shown = RequireScopedShellCursor();
        var basis = command;
        bool folder=command.Adapter is SqlServerWorkspace.SqlEmptyObjectTrashCommand;
        (long Entry, SqlWriteFeedCursor Cursor, Workspace.ScopedObjectNavigation? Navigation) loaded;
        try
        {
            using(kp?StartupTrace.LiveMeasure("live_ui_kp_trash_receipt_navigation_snapshot"):null)
                loaded = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown);
                long entry;
                using(kp?StartupTrace.LiveMeasure("live_ui_kp_trash_read_confirmed_entry"):null)
                    entry = command.ReadConfirmedEntry(conn, tx, session, result, cursor, ct);
                if(folder) return (entry,cursor,(Workspace.ScopedObjectNavigation?)null);
                Workspace.ScopedObjectNavigation navigation;
                using(kp?StartupTrace.LiveMeasure("live_ui_kp_trash_read_navigation"):null)
                    navigation = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)basis.ObjectId), null, cursor, ct, mode);
                if (navigation.Documents.Any(d => d.Id == basis.Id))
                    throw new SqlWriteDependencyException("Исходный документ всё ещё в навигации.");
                return (entry,cursor,navigation);
            }, default);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or InvalidDataException)
        {
            LogError(ex);
            SetPending(null); // own commit proven; the live projection is not ours to overwrite
            if(pair is not null)pair.ProjectionInvalid=true;
            if (SameShell())
            {
                if(!folder) InvalidateDeletedDocuments([basis.Id]);
                const string message="Перенос подтверждён журналом, но состояние изменилось. Нажмите F5; не повторяйте запись.";
                if(kp){StartupTrace.LiveMark("live_ui_kp_trash_projection_refused");Notice(message);}
                else StatusText.Text=message;
            }
            return;
        }
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после чтения результата.");
        SetPending(null);
        // Exact typed native read above has already proved B. Retain the
        // certificate on the still-mounted distinct A before any B publication.
        if(command.Adapter is TrashCommand independent &&
            page is EstimateView owner && ReferenceEquals(page,PageHost.Content) &&
            _openDocumentId is int open && _docs.FirstOrDefault(row=>row.Id==open) is {} current &&
            current.ObjectId!=basis.ObjectId && owner.MatchesDocumentIdentity(current) &&
            IsCurrentEstimatePage(open,current.ObjectId,owner) && owner.ScopedNonce==pending.Nonce)
            StartupTrace.LiveMark(owner.TryRetainIndependentKpTrashReceipt(independent,session,result,loaded.Cursor,loaded.Entry)
                ?"live_ui_kp_trash_independent_receipt_retained":"live_ui_kp_trash_independent_receipt_refused");
        if(!folder) InvalidateDeletedDocuments([basis.Id]);
        if ((pair is not null ? !TrashPairPublicationCurrent(pair,command) :
            overlap is null ? visit != _estimateOpenGeneration || generation != _navigationDataGeneration || mode != CurrentMode ||
            !ReferenceEquals(page, PageHost.Content) : !ClosedOrdinaryPublicationCurrent(overlap,copy:false)) ||
            !loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
        {
            if(pair is not null)pair.ProjectionInvalid=true;
            var message=$"{command.Caption} перенесено в корзину. Обновите список через F5.";
            if(kp){StartupTrace.LiveMark("live_ui_kp_trash_publication_owner_refused");Notice(message);}
            else StatusText.Text=message;
            return;
        }
        using(kp?StartupTrace.LiveMeasure("live_ui_kp_trash_publish_navigation"):null)
        {
            if (folder)
            {
                // Confirmed through the original receipt and native absence, not
                // by deleting a same-numbered document or clearing unrelated rows.
                RetainScopedNavigationCursor(loaded.Cursor);
                ++_navigationDataGeneration;
                CancelNavigationRefresh();
                _objects.RemoveAll(o=>o.Id==basis.ObjectId);
                if(ReferenceEquals(page,ObjectPage) && _selectedObject?.Id==basis.ObjectId) ShowEmptyPage();
            }
            else if(loaded.Navigation is { } navigation)
            {
                PublishScopedObjectRows(navigation);
                if (ReferenceEquals(page, ObjectPage) && _selectedObject?.Id == basis.ObjectId)
                    ShowObject(navigation.Object,navigation);
            }
            RefreshNavigation();
            if(overlap is not null)AdvanceClosedOrdinaryPublication(overlap); if(pair is not null)AdvanceTrashPairPublication(pair);
        }
        var success=$"{command.Caption} перенесено в корзину и сверено с SQL Server.";
        if(kp){StartupTrace.LiveMark("live_ui_kp_trash_published");Notice(overlap is null && pair is null ? success : $"{success} Запись №{loaded.Entry} в корзине.");}
        else StatusText.Text=success;
        if(overlap is not null||pair is not null)return; // independent completion never interrupts the other native owner
        MessageBox.Show(this,
            FormattableString.Invariant($"Запись №{loaded.Entry} в корзине: «{basis.Title}», объект «{basis.ObjectName}».\n") +
            "Для восстановления найдите этот номер в столбце «№ записи» в «Корзине» и нажмите «Вернуть».",
            $"{command.Caption} в корзине", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
