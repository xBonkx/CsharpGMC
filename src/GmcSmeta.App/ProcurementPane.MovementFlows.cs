using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Procurement-pane actions kept apart from the shared WPF data-grid editor.</summary>
public partial class ProcurementPane
{
    private bool _openingScopedReceipt;

    private bool CanOpenScopedReceipt(ProcurementPreviewRow[] selected) =>
        !_openingScopedReceipt && ReceiptContextReady(selected,out _);

    private bool ScopedMovementContextReady(ProcurementPreviewRow[] selected,out SqlServerProcurement.ScopedBuySnapshot basis,
        out SqlServerProcurement.BuyRow displayed)
    {
        basis=null!;displayed=null!;
        if (!(CanStartScopedExtraDeletion && !_controlExportBusy && !_ownedSheetPreviewBusy &&
            !HasUnsubmittedBuyDetails() && selected is [var row] && CurrentBuyingSelection(selected) &&
            CurrentBuyingRow(row) && _scopedBuySnapshot is { } candidate && candidate.ContractId == _contractId &&
            row.SnapshotRow is { ProcurementId: long procurement } native &&
            candidate.ReviewedRows?.Includes(native.PositionId, procurement) != false &&
            candidate.Snapshot.Rows.Any(current => ReferenceEquals(current, native)) &&
            _scopedBuyHistoryCursor is { IsPartial: false } observed && observed.IsCompletedContinuationOf(candidate.Cursor)))
            return false;
        basis=candidate;displayed=native;return true;
    }

    private bool ReceiptContextReady(ProcurementPreviewRow[] selected,out ProcurementMovementDialog.ReceiptMode mode)
    {
        mode=ProcurementMovementDialog.ReceiptMode.Ordinary;
        if(!ScopedMovementContextReady(selected,out var basis,out var displayed))return false;
        var row=selected[0];
        mode=displayed.Received==0m ? ProcurementMovementDialog.ReceiptMode.ScopedFirst :
            displayed.TwoIndependentArrivals ? ProcurementMovementDialog.ReceiptMode.ScopedThird :
            ProcurementMovementDialog.ReceiptMode.ScopedSecond;
        return mode switch
        {
            ProcurementMovementDialog.ReceiptMode.ScopedThird => SqlServerProcurement.CanSelectThirdReceipt(basis,row.PositionId),
            ProcurementMovementDialog.ReceiptMode.ScopedSecond => SqlServerProcurement.CanSelectNextReceipt(basis,row.PositionId),
            _=>SqlServerProcurement.CanSelectFirstReceipt(basis,row.PositionId)
        };
    }

    private async Task OpenScopedReceiptAsync(ProcurementPreviewRow[] selected, string defaultDocument,
        SqlServerProcurement.ThirdReceiptOffer? thirdOffer=null)
    {
        if (_openingScopedReceipt || !ReceiptContextReady(selected,out var mode) || _scopedBuySnapshot is not { } basis ||
            _scopedBuyHistoryCursor is not { } observed || _scopedBuyNonce is not { } nonce ||
            Window.GetWindow(this) is not { IsLoaded: true } owner ||
            mode==ProcurementMovementDialog.ReceiptMode.ScopedThird &&
            thirdOffer?.MatchesScreen(nonce,basis,observed,selected[0].PositionId)!=true) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var connection = _connectionString;
        bool SameVisit() => IsLoaded && IsVisible && owner.IsLoaded &&
            ReferenceEquals(owner, Window.GetWindow(this)) && connection == _connectionString &&
            attachment == _attachmentGeneration && visit == _controlExportVisibilityGeneration;
        bool Current() => SameVisit() && generation == _reloadGeneration &&
            selection == _scopedBuySelectionVersion &&
            ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
            ReceiptContextReady(selected,out var currentMode) && currentMode==mode;
        void RefuseChangedSelection()
        {
            if (SameVisit()) SetStatus("Выбор или данные изменились. Приход не отправлен.");
        }
        _openingScopedReceipt = true;
        try
        {
            if (!Current()) return;
            // Same single-row form and queue for all routes. First/second
            // stock is proved after input; third has already resolved its
            // exact menu-local offer and will revalidate under writer locks.
            var dialog = new ProcurementMovementDialog("in", selected, defaultDocument: defaultDocument, receiptMode: mode) { Owner = owner };
            if (dialog.ShowDialog() != true) return;
            if (!Current() || dialog.Items is not [var item] || item.PositionId != selected[0].PositionId ||
                dialog.MovementDate is not { } date || dialog.DirectToSite)
            { RefuseChangedSelection(); return; }

            SetStatus(mode switch
            {
                ProcurementMovementDialog.ReceiptMode.ScopedThird=>"Проверка третьего прихода…",
                ProcurementMovementDialog.ReceiptMode.ScopedSecond=>"Проверка исходной квитанции и второго прихода…",
                _=>"Проверка первого прихода…"
            });
            var command = mode switch
            {
                ProcurementMovementDialog.ReceiptMode.ScopedThird=>thirdOffer!.CreateCommand(nonce,basis,observed,
                    item,date,dialog.Document,dialog.Note,_scopedBuySession),
                ProcurementMovementDialog.ReceiptMode.ScopedSecond=>await SqlServerProcurement.PrepareNextReceiptAsync(connection, nonce, basis, observed,
                    item, date, dialog.Document, dialog.Note, _scopedBuySession),
                _=>await SqlServerProcurement.PrepareFirstReceiptAsync(connection, nonce, basis, observed,
                    item, date, dialog.Document, dialog.Note, _scopedBuySession)
            };
            var expectedKind=mode switch
            {
                ProcurementMovementDialog.ReceiptMode.ScopedThird=>SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind,
                ProcurementMovementDialog.ReceiptMode.ScopedSecond=>SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind,
                _=>SqlServerProcurement.OwnedFirstReceipt.FixtureKind
            };
            if (!Current() || command.PositionId != item.PositionId || command.Kind != expectedKind)
            { RefuseChangedSelection(); return; }
            if (!SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis, reviewedEdit: true))
                SetStatus("Приход не отправлен. Обновите закупки и повторите ввод.");
        }
        catch (SqlWriteDependencyException ex)
        {
            ReportPreparationFailure("Приход не отправлен: " + ex.Message);
        }
        catch (Exception)
        {
            ReportPreparationFailure("Не удалось подготовить приход. Обновите закупки и повторите ввод.");
        }
        finally { _openingScopedReceipt = false; }
        void ReportPreparationFailure(string reason)
        {
            if (!SameVisit()) return;
            SetStatus(_pendingScopedBuy?.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt
                ? "Приход ожидает сверки. Используйте «Сверить запись закупок»; не повторяйте ввод."
                : reason);
        }
    }

    private bool ObjectReturnContextReady(ProcurementPreviewRow[] selected)=>
        ScopedMovementContextReady(selected,out var basis,out var displayed) &&
        SqlServerProcurement.CanSelectObjectReturn(basis,displayed.PositionId);

    private bool CanOpenScopedObjectReturn(ProcurementPreviewRow[] selected)=>
        !_openingScopedReceipt && ObjectReturnContextReady(selected);

    private void OpenScopedObjectReturn(ProcurementPreviewRow[] selected,SqlServerProcurement.ObjectReturnOffer offer)
    {
        if(!CanOpenScopedObjectReturn(selected) || _scopedBuySnapshot is not {} basis || _scopedBuyHistoryCursor is not {} observed ||
            _scopedBuyNonce is not {} nonce || Window.GetWindow(this) is not {IsLoaded:true} owner ||
            !offer.MatchesScreen(nonce,basis,observed,selected[0].PositionId))return;
        var attachment=_attachmentGeneration;var generation=_reloadGeneration;var selection=_scopedBuySelectionVersion;
        var visit=_controlExportVisibilityGeneration;var connection=_connectionString;
        bool SameVisit()=>IsLoaded && IsVisible && owner.IsLoaded && ReferenceEquals(owner,Window.GetWindow(this)) &&
            connection==_connectionString && attachment==_attachmentGeneration && visit==_controlExportVisibilityGeneration;
        bool Current()=>SameVisit() && generation==_reloadGeneration && selection==_scopedBuySelectionVersion &&
            ReferenceEquals(basis,_scopedBuySnapshot) && ReferenceEquals(observed,_scopedBuyHistoryCursor) && ObjectReturnContextReady(selected);
        void Refuse(string reason){if(SameVisit())SetStatus(reason);}
        _openingScopedReceipt=true;
        try
        {
            if(!Current())return;
            var dialog=new ProcurementMovementDialog("back",selected,receiptMode:ProcurementMovementDialog.ReceiptMode.ScopedObjectReturn){Owner=owner};
            if(dialog.ShowDialog()!=true)return;
            if(!Current() || dialog.Items is not [var item] || item.PositionId!=selected[0].PositionId ||
                dialog.MovementDate is not {} date || dialog.DirectToSite)
            {Refuse("Выбор или данные изменились. Возврат не отправлен.");return;}
            if(!ConfirmMovementReturn(owner,"back",dialog.Items,date))return;
            if(!Current() || !offer.MatchesScreen(nonce,basis,observed,item.PositionId))
            {Refuse("Выбор или данные изменились. Возврат не отправлен.");return;}
            var command=offer.CreateCommand(nonce,basis,observed,item,date,dialog.Document,dialog.Note,_scopedBuySession);
            if(!Current() || command.PositionId!=item.PositionId || command.Kind!=SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind)
            {Refuse("Выбор или данные изменились. Возврат не отправлен.");return;}
            if(!SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command),basis,reviewedEdit:true))
                Refuse("Возврат не отправлен. Обновите закупки и повторите ввод.");
        }
        catch(SqlWriteDependencyException ex){ReportPreparationFailure("Возврат не отправлен: "+ex.Message);}
        catch(Exception){ReportPreparationFailure("Не удалось подготовить возврат. Обновите закупки.");}
        finally{_openingScopedReceipt=false;}
        void ReportPreparationFailure(string reason)=>Refuse(_pendingScopedBuy?.Command.Adapter is SqlServerProcurement.OwnedFirstReceipt
            ? "Возврат ожидает сверки. Используйте «Сверить запись закупок»; не повторяйте ввод.":reason);
    }

    private static bool ConfirmMovementReturn(Window? owner,string kind,IReadOnlyList<SqlServerProcurement.MovementInput> items,DateTime? date)=>
        MessageBox.Show(owner,
            $"{SqlServerProcurement.MovementKindLabel(kind)}: {items.Count} позиций, дата {date:dd.MM.yyyy}.\n" +
            $"Количество по строкам: {string.Join("; ", items.Take(8).Select(item => $"{item.PositionId}: {item.Quantity:0.######}"))}" +
            (items.Count > 8 ? "; …" : "") + "\nИзменятся остатки и статусы выбранных позиций. Провести возврат?",
            "Подтверждение возврата", MessageBoxButton.YesNo, MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;

    private bool CanUndoSelectedReceipt(out ScopedBuyHistory? step, out ProcurementPreviewRow? position,
        out SqlServerProcurement.MovementHistoryRow? movement)
    {
        step = ScopedBuyHistoryTop(undo: true);
        position = SelectedHistoryRow();
        movement = MovementHistoryGrid?.SelectedItem as SqlServerProcurement.MovementHistoryRow;
        return position is not null && CurrentBuyingRow(position) &&
            ReferenceEquals(position, _publishedMovementHistoryRow) && MovementHistoryExpander?.IsExpanded == true &&
            movement is { Kind: "in" or "back", ShipmentId: null } && movement.PositionId == position.PositionId &&
            _movementHistoryObservedCursor is { IsPartial: false } movementCursor &&
            movementCursor.IsCompletedContinuationOf(_scopedBuyHistoryCursor) && CanScopedBuyHistory(undo: true) &&
            step is { Command.Adapter: SqlServerProcurement.OwnedFirstReceipt { IsUndo: false } original,
                FirstReceipt: { MatchesCurrent: true } proof } &&
            original.MovementKind==movement.Kind && original.PositionId == movement.PositionId && proof.MovementId == movement.Id &&
            proof.OperationId == original.Intent.OperationId;
    }

    private void UndoSelectedReceipt()
    {
        if (!CanUndoSelectedReceipt(out var step, out var position, out var movement) ||
            Window.GetWindow(this) is not { IsLoaded: true } owner) return;
        var basis = _scopedBuySnapshot;
        var buyCursor = _scopedBuyHistoryCursor;
        var movementCursor = _movementHistoryObservedCursor;
        var visit = _controlExportVisibilityGeneration;
        var selectedPosition = _scopedBuySelectionVersion;
        var selectedMovement = _movementHistorySelectionVersion;
        var movementLabel=movement!.Kind=="back"?"возврат":"приход";
        if (MessageBox.Show(owner,
                $"Отменить свой {movementLabel} на {movement.Qty:0.###} {position!.Unit}?\n" +
                $"Позиция: {position.EstimateName}\nДата: {movement.Date:dd.MM.yyyy}\n" +
                "Остаток и статус будут пересчитаны.",
                movement.Kind=="back"?"Отмена своего возврата":"Отмена своего прихода", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;
        // A modal confirmation can pump queued reloads and selection events.
        // Never undo a different receipt just because it is now at the top.
        if (!owner.IsLoaded || !ReferenceEquals(owner, Window.GetWindow(this)) ||
            visit != _controlExportVisibilityGeneration || selectedPosition != _scopedBuySelectionVersion ||
            selectedMovement != _movementHistorySelectionVersion || !ReferenceEquals(basis, _scopedBuySnapshot) ||
            !ReferenceEquals(buyCursor, _scopedBuyHistoryCursor) || !ReferenceEquals(movementCursor, _movementHistoryObservedCursor) ||
            !CanUndoSelectedReceipt(out var current, out var currentPosition, out var currentMovement) ||
            !ReferenceEquals(step, current) || !ReferenceEquals(position, currentPosition) ||
            !ReferenceEquals(movement, currentMovement))
        {
            SetStatus(movement.Kind=="back"?"Выбор или история изменились. Возврат не отменён.":"Выбор или история изменились. Приход не отменён.");
            return;
        }
        RunScopedBuyHistory(undo: true, step);
    }

    private async Task OpenMovementDialogAsync(ProcurementPreviewRow clicked, string kind, string defaultDocument = "")
    {
        using var operation = TryBeginOperation();
        if (operation is null) return;
        if (!CurrentBuyingRow(clicked))
        { SetStatus("Выбор изменился. Повторите действие."); return; }
        var chosen = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (!CurrentBuyingSelection(chosen) || !chosen.Contains(clicked, ReferenceEqualityComparer.Instance))
        { SetStatus("Выделите только актуальные строки закупок."); return; }
        var allowed = chosen.Select(row => row.PositionId).ToHashSet();
        var dialog = new ProcurementMovementDialog(kind, chosen, defaultDocument: defaultDocument)
        { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        var items = dialog.Items.ToArray();
        if (items.Length == 0 || items.Any(item => !allowed.Contains(item.PositionId)) ||
            !CurrentBuyingSelection(chosen)) { SetStatus("Выбор изменился. Движение отменено."); return; }
        var date = dialog.MovementDate;
        var document = dialog.Document;
        var note = dialog.Note;
        var direct = dialog.DirectToSite;
        if (kind is "back" or "back_supplier")
        {
            if (!ConfirmMovementReturn(Window.GetWindow(this),kind,items,date)) return;
            if (!operation.IsCurrent() || !CurrentBuyingSelection(chosen))
            { SetStatus("Выбор или данные изменились. Возврат отменён."); return; }
        }
        SetStatus($"Проведение движения: {items.Length} позиций…");
        try
        {
            var revision = operation.BeginWrite();
            string committedRevision;
            CellWriteBaseline? committedBaseline;
            if (kind == "out")
            {
                var (_, receipt) = await Task.Run(() =>
                    SqlServerProcurement.IssueViaListBatch(
                        _connectionString, _contractId, items,
                        date!.Value, string.IsNullOrWhiteSpace(note) ? document : note,
                        direct, revision, operation.WriteBaseline));
                committedRevision = receipt.Revision;
                committedBaseline = receipt.CommittedDocumentBaseline;
            }
            else
            {
                var result = await Task.Run(() => SqlServerProcurement.AddMovements(
                    _connectionString, _contractId, items, kind,
                    date, document, note, revision, operation.WriteBaseline));
                if (!result.Saved)
                {
                    SetStatus("Движение не проведено: " + result.Error);
                    await TryReloadAsync(preserveStatus: true);
                    return;
                }
                committedRevision = result.Revision;
                committedBaseline = result.CommittedDocumentBaseline;
            }
            await RefreshCommittedBuyRowsAsync(items.Select(item => item.PositionId).ToArray(), committedRevision,
                committedBaseline: committedBaseline);
            SetStatus($"{SqlServerProcurement.MovementKindLabel(kind)}: {items.Length} позиций. " +
                "Остатки и статусы перечитаны из SQL Server.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Движение не подтверждено: " + ex.Message +
                ". При обрыве связи на COMMIT результат неопределён: проверьте историю перед повтором.");
            await TryReloadAsync(preserveStatus: true);
        }
    }

    private async void MovementEdit_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation || _historyRevision != _revision ||
            SelectedHistoryRow() is not ProcurementPreviewRow position ||
            MovementHistoryGrid.SelectedItem is not SqlServerProcurement.MovementHistoryRow movement)
            return;
        var error = SqlServerProcurement.MovementDeletionError(movement, position.PositionId);
        if (error is not null) { SetStatus(error); return; }
        using var operation = TryBeginOperation();
        if (operation is null) return;
        var dialog = new ProcurementMovementDialog(movement.Kind, new[] { position }, movement)
        { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        MovementEditButton.IsEnabled = false;
        MovementDeleteButton.IsEnabled = false;
        try
        {
            if (!CurrentHistoryTarget(position, movement, operation.Revision))
                throw new InvalidOperationException("Запись истории изменилась.");
            var item = dialog.Items.Single();
            if (item.PositionId != position.PositionId) throw new InvalidOperationException("Неверная позиция.");
            var date = dialog.MovementDate;
            var document = dialog.Document;
            var note = dialog.Note;
            if (movement.Kind is "back" or "back_supplier")
            {
                if (MessageBox.Show(Window.GetWindow(this),
                    $"Изменить «{movement.KindLabel}» для позиции «{position.EstimateName}»?\n" +
                    $"{movement.Qty:0.######} → {item.Quantity:0.######} {position.Unit}. " +
                    "Изменятся складские остатки и статус позиции.",
                    "Подтверждение изменения возврата", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
                if (!CurrentHistoryTarget(position, movement, operation.Revision))
                    throw new InvalidOperationException("Запись истории изменилась.");
            }
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.EditMovement(
                _connectionString, _contractId, position.PositionId, movement.Id,
                item.Quantity, date, document, note, revision, operation.WriteBaseline));
            if (!result.Saved)
            {
                SetStatus("Движение не изменено: " + result.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }

            await RefreshCommittedBuyRowsAsync(new[] { position.PositionId }, result.Revision,
                committedBaseline: result.CommittedDocumentBaseline);
            SetStatus("Движение изменено, остатки перечитаны.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Редактирование не подтверждено: " + ex.Message +
                ". Если связь оборвалась при COMMIT, проверьте историю перед повтором.");
            await TryReloadAsync(preserveStatus: true);
        }
        finally { UpdateHistoryButtons(); }
    }
}
