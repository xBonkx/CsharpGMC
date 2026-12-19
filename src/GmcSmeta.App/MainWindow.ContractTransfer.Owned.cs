using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using TransferCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractTransferCommand;

namespace GmcSmeta.App;

public partial class EstimateView
{
    internal long OwnedTransferVisit => _scopedEstimateVisit;
    internal bool OwnsAnnexTransfer(DocRow doc) =>
        ReferenceEquals(_doc, doc) && _scopedReadNonce is not null &&
        _scopedFeedKinds?.Contains(TransferCommand.FixtureKind) == true &&
        !_detached && IsLoaded && !_serverConflict && CanTransferDocument;
}

public partial class MainWindow
{
    private readonly Guid _contractTransferSession = Guid.NewGuid();
    private bool _contractTransferBusy, _contractTransferCloseGuard;
    private PendingContractTransfer? _contractTransferPending;
    private sealed record PendingContractTransfer(DocumentFileRoute Route, object Server, EstimateView Owner,
        long Visit, long Generation, ObjectRow Source, ObjectRow Target, DocRow Annex,
        TransferCommand Command, SqlWriteExecutionResult? Confirmed = null);

    private bool HasOwnedContractTransferToSettle => _contractTransferBusy || _contractTransferPending is not null;

    internal bool CanOfferOwnedContractTransfer(DocRow doc, EstimateView owner) =>
        !HasOwnedContractTransferToSettle && SqlWriteProtocolAdmission.IsFixture32Kind(TransferCommand.FixtureKind) &&
        !_startupClosed && !HasKpApplicationToSettle && !ArchiveSharesBusyShell() &&
        !_objectArchiveBusy && _objectArchivePending is null && !_kpArchiveBusy && _kpArchivePending is null &&
        CurrentMode == NavigationMode.Contracts && ScopedShellNonce == owner.ScopedNonce &&
        ScopedShellCursor is { IsPartial:false } &&
        doc is { Kind:"main", Locked:false, StageOf:null, StageNo:0, StageRest:false, BaseContractId:null,
            LegalIdentity:{ ActiveCard:true, AgreementId:>0 } } &&
        owner.OwnsAnnexTransfer(doc) && IsCurrentEstimatePage(doc.Id, doc.ObjectId, owner) &&
        CanStartDocumentMutation(doc) && !_objectCardTransitionPending &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
        _docs.Count(d => d.ObjectId == doc.ObjectId) == 1 &&
        !_docs.Any(d => d.BaseContractId == doc.Id || d.StageOf == doc.Id) &&
        _objects.Any(o => IsEmptyTransferTarget(o, doc.ObjectId));

    private bool IsEmptyTransferTarget(ObjectRow candidate, int sourceId) =>
        !candidate.Archived && candidate.Id != sourceId &&
        _objects.Any(o => ReferenceEquals(o,candidate)) && !_docs.Any(d => d.ObjectId == candidate.Id);

    private ObjectRow? PickOwnedTransferDestination(IReadOnlyList<ObjectRow> candidates)
    {
        var dialog = new Window
        {
            Owner=this, Title="Выбор папки назначения", Width=510,
            SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner
        };
        DynamicFormLayout.Apply(dialog);
        var panel = new StackPanel();
        panel.Children.Add(WorkspaceWindowUi.Heading("Перенос приложения"));
        panel.Children.Add(DynamicFormLayout.Secondary("Пустая карточка назначения", "LayoutFormGroupHeadingGap"));
        var picker = new ComboBox { ItemsSource=candidates, DisplayMemberPath="Name", SelectedIndex=-1 };
        System.Windows.Automation.AutomationProperties.SetName(picker,"Пустая карточка назначения");
        DynamicFormLayout.Field(picker);
        panel.Children.Add(picker);
        var actions = new WrapPanel { HorizontalAlignment=HorizontalAlignment.Right };
        var cancel = new Button { Content="Отмена", IsCancel=true, MinWidth=100 };
        var select = new Button { Content="Выбрать", IsEnabled=false, IsDefault=false, MinWidth=110 };
        picker.SelectionChanged += (_,_) => select.IsEnabled=picker.SelectedItem is ObjectRow;
        select.Click += (_,_) => { if (picker.SelectedItem is ObjectRow) dialog.DialogResult=true; };
        DynamicFormLayout.StyleActions(select,cancel);
        actions.Children.Add(cancel);
        actions.Children.Add(select);
        dialog.Content=DynamicFormLayout.WithFooter(panel,actions);
        ModalFormKeyboard.Configure(dialog,picker,cancel,picker,cancel,select);
        return dialog.ShowDialog() == true ? picker.SelectedItem as ObjectRow : null;
    }

    private bool TransferShellCurrent(PendingContractTransfer pending) =>
        !_startupClosed && ReferenceEquals(_serverConn,pending.Server) &&
        _sqlConnectionString == pending.Route.Connection && ScopedShellNonce == pending.Route.Nonce &&
        ScopedShellCursor?.IsCompletedContinuationOf(pending.Route.Cursor) == true;

    private bool TransferOwnerCurrent(PendingContractTransfer pending) =>
        TransferShellCurrent(pending) && TransferOwnerCurrent(pending.Route, pending.Server,
            pending.Owner, pending.Visit, pending.Generation, pending.Source, pending.Annex) &&
        IsEmptyTransferTarget(pending.Target,pending.Source.Id);

    private bool TransferOwnerCurrent(DocumentFileRoute route,object server,EstimateView owner,long visit,
        long generation,ObjectRow source,DocRow doc) =>
        ReferenceEquals(_serverConn,server) && DocumentFileRouteCurrent(route) &&
        _navigationDataGeneration == generation && CurrentMode == NavigationMode.Contracts &&
        !_objectCardTransitionPending && IsCurrentEstimatePage(doc.Id,doc.ObjectId,owner) &&
        owner.OwnedTransferVisit == visit && owner.OwnsAnnexTransfer(doc) &&
        _objects.Any(o => ReferenceEquals(o,source)) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc);

    private async Task MoveOwnedContractAsync(DocRow doc, EstimateView owner)
    {
        if (!CanOfferOwnedContractTransfer(doc,owner) || _serverConn is not { } server ||
            _sqlConnectionString is not { } connection ||
            CaptureDocumentFileRoute(connection) is not { Nonce:{ } nonce, Cursor:{ } shown } route ||
            _objects.SingleOrDefault(o=>o.Id == doc.ObjectId && !o.Archived) is not { } source) return;
        if (!_contractTransferCloseGuard)
        {
            Closing += (_, args) =>
            {
                if (!HasOwnedContractTransferToSettle) return;
                args.Cancel = true;
                StatusText.Text = "Дождитесь переноса или нажмите F5 для сверки перед закрытием.";
            };
            _contractTransferCloseGuard = true;
        }

        _contractTransferBusy = true;
        var layoutDisabled = false;
        var visit=owner.OwnedTransferVisit;
        var generation=_navigationDataGeneration;
        try
        {
            bool OriginalOwner()=>TransferOwnerCurrent(route,server,owner,visit,generation,source,doc);
            var candidates=_objects.Where(o=>IsEmptyTransferTarget(o,source.Id)).OrderBy(o=>o.Name).ToArray();
            if (!OriginalOwner() || candidates.Length == 0) return;
            if (PickOwnedTransferDestination(candidates) is not { } target ||
                !candidates.Any(candidate => ReferenceEquals(candidate,target))) return;
            if (!OriginalOwner() || !IsEmptyTransferTarget(target,source.Id))
                throw new SqlWriteDependencyException("Карточка изменилась. Выберите папку заново.");

            var basis=await TransferCommand.CaptureAsync(connection, nonce, doc, source, target, shown);
            var command=new TransferCommand(nonce,basis,Guid.NewGuid(),_contractTransferSession);
            var pending=new PendingContractTransfer(route,server,owner,visit,generation,
                source,target,doc,command);
            bool Current()=>TransferOwnerCurrent(pending) && basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor);
            if (!Current()) throw new SqlWriteDependencyException("Выбранные карточки изменились.");
            if (MessageBox.Show(this,
                $"Перенести «{AgreementPresentation.FullAnnexTitle(doc)}» из «{basis.Source.Name}» в «{basis.Target.Name}»?\n\n" +
                "В пустой папке будет создана копия юридических реквизитов. Исходная карточка договора останется. " +
                "Штатной отмены переноса нет.",
                "Подтверждение переноса",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) !=
                MessageBoxResult.Yes) return;
            if (!Current()) throw new SqlWriteDependencyException("Карточки изменились после подтверждения.");
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            CancelNavigationRefresh();
            if (!RootLayout.IsEnabled || !Current()) throw new SqlWriteDependencyException("Владелец переноса изменился.");
            layoutDisabled=true;
            RootLayout.IsEnabled=false;

            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_contractTransferSession,basis.Cursor.ProtocolEpoch,
                submitted=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection,submitted))));
            OrderedWriteGate.Ticket? ticket=null;
            ContractCellSaveQueue.Receipt ack;
            try
            {
                // Layout changes can reenter the Dispatcher; check after disabling the controls.
                if (!Current()) throw new SqlWriteDependencyException("Карточки изменились перед сохранением.");
                _contractTransferPending=pending;
                ticket=_shellTrashOrder.Reserve();
                ack=await queue.EnqueueScoped(prepared,ticket);
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _contractTransferPending=null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }

            if (!ack.RequiresScopedReconciliation(_contractTransferSession,command.Intent))
            {
                if (!ack.Saved)
                {
                    _contractTransferPending=null;
                    throw new SqlWriteDependencyException(ack.Error??"Перенос отклонён.");
                }
                _contractTransferPending=pending with { Confirmed=ack.ScopedResult };
                await FinishOwnedContractTransferAsync();
            }
            else StatusText.Text="Исход переноса пока неизвестен. Нажмите F5 для сверки, не повторяйте перенос.";
        }
        catch (Exception ex) { ReportContractTransferError(ex); }
        finally
        {
            if (layoutDisabled && !_startupClosed) RootLayout.IsEnabled=true;
            _contractTransferBusy=false;
        }
    }

    // Shared F5 invokes this before any ordinary workspace reload.
    private async Task RecoverOwnedContractTransferAsync()
    {
        if (_contractTransferBusy || _contractTransferPending is null) return;
        _contractTransferBusy=true;
        try { await FinishOwnedContractTransferAsync(); }
        catch (Exception ex) { ReportContractTransferError(ex); }
        finally { _contractTransferBusy=false; }
    }

    private void ReportContractTransferError(Exception ex)
    {
        LogError(ex);
        if (_startupClosed) return;
        var reason=ex is Microsoft.Data.SqlClient.SqlException { Number:8622 }
            ? "SQL не смог адресно проверить зависимости переноса (8622)." : ex.Message;
        StatusText.Text=_contractTransferPending is null ? reason :
            "Нажмите F5 для сверки переноса без повторной записи. "+reason;
    }

    private async Task FinishOwnedContractTransferAsync()
    {
        var pending=_contractTransferPending!;
        if (!TransferShellCurrent(pending))
            throw new SqlWriteDependencyException("Для сверки вернитесь к исходному подключению S-01.");
        var route=pending.Route;
        var command=pending.Command;
        var result=pending.Confirmed??await Task.Run(()=>
            SqlWriteExecutor.ReconcileOwnedSchema32(route.Connection,route.Nonce!,command.Intent));
        if (SqlWriteReceipt.IsConfirmedNonApplication(_contractTransferSession,command.Intent,result,journalOnly:true))
        {
            _contractTransferPending=null;
            if (TransferShellCurrent(pending)) StatusText.Text="Перенос не выполнен. Для новой попытки снова откройте команду.";
            return;
        }
        _=SqlWriteReceipt.RequireConfirmed(_contractTransferSession,command.Intent,result);
        _contractTransferPending=pending with { Confirmed=result };
        if (!TransferShellCurrent(pending)) throw new SqlWriteDependencyException("Изменилось подключение переноса.");
        var loaded=await command.ReadConfirmedNavigationAsync(route.Connection,_contractTransferSession,result);
        _contractTransferPending=null;
        if (!TransferShellCurrent(pending)) return;
        CancelNavigationRefresh();
        if (!TransferOwnerCurrent(pending) || !loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor) ||
            loaded.Source is not { } from || loaded.Target is not { } to ||
            from.Object.Id != pending.Source.Id || from.Object.Archived || from.Documents.Count != 0 ||
            to.Object.Id != pending.Target.Id || to.Object.Archived || to.RestoredDocumentId != pending.Annex.Id ||
            to.Documents.Count != 1 || to.Documents.SingleOrDefault(d=>d.Id == pending.Annex.Id && d.ObjectId == to.Object.Id)
                is not { Kind:"main", Locked:false, StageOf:null, BaseContractId:null, LegalIdentity:{ ActiveCard:true } legal } moved ||
            legal.AgreementId != loaded.LegalId)
        {
            StatusText.Text="Перенос подтверждён, но открытая карточка или её данные изменились. Обновите список (F5).";
            return;
        }

        // Publish both ends before rebuilding/opening; the old document ID
        // belongs only to the new object and its cached editor must not survive.
        RetainScopedNavigationCursor(loaded.Cursor);
        ++_navigationDataGeneration;
        _objects.RemoveAll(o=>o.Id == from.Object.Id || o.Id == to.Object.Id);
        _objects.Add(from.Object);
        _objects.Add(to.Object);
        _docs.RemoveAll(d=>d.ObjectId == from.Object.Id || d.ObjectId == to.Object.Id);
        _docs.AddRange(to.Documents);
        _estimateCache.Remove(moved.Id);
        _estimateCacheOrder.Remove(moved.Id);
        OpenScopedEstimate(moved,route.Connection,route.Nonce!,rebuildTree:true);
        if (TransferShellCurrent(pending)) StatusText.Text=$"Приложение перенесено в «{to.Object.Name}».";
    }
}
