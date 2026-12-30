using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    private readonly Guid _scopedShipmentSession = Guid.NewGuid();
    private sealed record ScopedShipmentPending(SqlWritePreparedCommand Command, SqlWriteFeedCursor BasisCursor,
        long TargetShipmentId, string SuccessMessage, SqlWriteExecutionResult? Result = null, bool JournalRecovery = false);
    private ScopedShipmentPending? _pendingScopedShipment;

    private static bool ScopedKindEnabled(ObjectSnapshot obj, string kind) =>
        obj.EnabledKinds?.Contains(kind) == true;

    private bool ScopedKindEnabled(string kind) => _scopedNonce is not null && _objectSnapshot is { } obj &&
        ScopedKindEnabled(obj, kind);

    private bool CanStartScopedWrite => _scopedNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        !_building && !_quantityBusy && !_shipmentExportBusy && !_needsReloadAfterAttach &&
        _pendingScopedShipment is null && _shipmentReadback is null &&
        _objectSnapshot is { Cursor: { IsPartial: false }, EnabledKinds: not null } &&
        _objectSnapshot.Day == DateTime.Today;

    private bool ScopedCanCreate => _scopedNonce is not null &&
        ScopedKindEnabled(SqlServerShipments.OwnedShipmentCreate.FixtureKind);

    private static bool ScopedCanEditFixedHeader(SqlServerShipments.ShipmentInfo current, ObjectSnapshot obj) =>
        current.Fixed && current.Lines is > 0 and <= SqlServerShipments.MaxOwnedFixedHeaderLines &&
        obj.FixedHeaderRangesReady && ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentHeader.FixtureKind);

    private bool ScopedHeaderEditable() => _scopedNonce is not null &&
        _objectSnapshot is { } obj && ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentHeader.FixtureKind) &&
        Current is { } current && (!current.Fixed || IsEditingFixed && ScopedCanEditFixedHeader(current,obj));

    private static bool ScopedCanRemoveDraftRows(SqlServerShipments.ShipmentInfo current, ObjectSnapshot obj) =>
        !current.Fixed && current.Lines is > 0 and <= SqlServerShipments.MaxOwnedDraftRemovalLines &&
        ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind) &&
        ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentHeader.FixtureKind) &&
        ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentDelete.FixtureKind);

    private static bool ScopedCanAddDraftRows(SqlServerShipments.ShipmentInfo current, ObjectSnapshot obj) =>
        !current.Fixed && current.Lines is >=0 and <SqlServerShipments.MaxOwnedDraftAdditionLines &&
        obj.DraftAdditionRangesReady && ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentAddRows.FixtureKind) &&
        ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind) &&
        ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentHeader.FixtureKind) &&
        ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentDelete.FixtureKind);

    private bool TryCaptureScopedDraftAddition(SqlServerShipments.ShipmentInfo current,ObjectSnapshot obj,
        out ShipmentPreviewRow[] selected, bool onlyStock = false)
    {
        selected=[];
        if(!ScopedCanAddDraftRows(current,obj) || _shipmentId!=current.Id ||
            !ReferenceEquals(obj.Cursor,_scopedShipmentCursor) ||
            _scopedPublishedPrintLines is not { } lines || lines.Count!=current.Lines ||
            lines.Any(line=>line.LineId<=0 || line.PositionId<=0 || line.ContractId<=0 || line.SystemId<=0 ||
                line.QuantityBits is null || line.Kind is not ("main" or "dop")) ||
            lines.Select(line=>line.LineId).Distinct().Count()!=lines.Count ||
            lines.Select(line=>line.PositionId).Distinct().Count()!=lines.Count || HeaderDirty())return false;
        var maximum=Math.Min(SqlServerShipments.MaxOwnedDraftAdditionSelection,
            SqlServerShipments.MaxOwnedDraftAdditionLines-current.Lines);
        if (GridSelectionScope.HasSelection(LinesGrid))
        {
            // Invalid or excessive selection is never treated as an empty selection.
            if(LinesGrid.SelectedCells.Count==0 || LinesGrid.SelectedCells.Count>maximum*LinesGrid.Columns.Count)return false;
            var rows=GridSelectionScope.Rows(LinesGrid);
            if(rows.Length is 0 || rows.Length>maximum)return false;
            selected=rows.OfType<ShipmentPreviewRow>().ToArray();
            if(selected.Length!=rows.Length)return false;
        }
        else
        {
            // Both buttons can offer ALL currently displayed matching rows.
            // Keep at most one extra candidate: an over-limit scope is never truncated.
            if(HasShipmentGridEdit() || LinesGrid.ItemsSource is not ListCollectionView { IsEditingItem:false } view)
                return false;
            selected=DisplayedDraftAdditions(view,maximum,onlyStock);
            if(selected.Length==0)return false;
        }
        return selected.Select(row=>row.PositionId).Distinct().Count()==selected.Length &&
            selected.All(row=>!row.InShipment && row.WriteEvidence is { Line:null } evidence &&
                evidence.Candidate.PositionId==row.PositionId && evidence.Candidate.ContractId==row.ContractId &&
                evidence.Candidate.SystemId==row.SystemId && !string.IsNullOrEmpty(evidence.Candidate.Name) && row.Suggested>0.000001m &&
                !EstimateStatistics.IsWorkName(evidence.Candidate.Name) && ShipmentQuantityPolicy.IsValidEdit(row.Suggested) &&
                CurrentShipmentSourceRow(row) && (!onlyStock || MatchesStockQuantity(row)));
    }

    // Display projection only; not write permission. Selection, owner, receipt and source
    // evidence are admitted separately by the shared draft-add route.
    internal ShipmentPreviewRow[] DisplayedDraftAdditions(ListCollectionView view,int maximum,bool onlyStock)
    {
        var rows=view.OfType<ShipmentPreviewRow>().Where(row=>RowVisible(row) && !row.InShipment &&
            (onlyStock ? ShipmentQuantityPolicy.FromAvailableStock(row.Stock,row.Remaining) : row.Suggested)>0.000001m)
            .Take(maximum+1).ToArray();
        return rows.Length<=maximum ? rows : [];
    }

    private static bool MatchesStockQuantity(ShipmentPreviewRow row) =>
        row.Suggested>0.000001m && row.Suggested==ShipmentQuantityPolicy.FromAvailableStock(row.Stock,row.Remaining);

    private void RefreshScopedDraftAddButton()
    {
        if(_scopedNonce is null)return;
        RefreshScopedFixButton();
        AddRowsButton.IsEnabled=StockRowsButton.IsEnabled=false;
        if(!CanStartScopedWrite || !ReadAdmissionCurrent || Current is not { } current || _objectSnapshot is not { } obj)return;
        if(GridSelectionScope.HasSelection(LinesGrid))
        {
            AddRowsButton.IsEnabled=TryCaptureScopedDraftAddition(current,obj,out var selected);
            StockRowsButton.IsEnabled=AddRowsButton.IsEnabled && selected.All(MatchesStockQuantity);
        }
        else
        {
            AddRowsButton.IsEnabled=TryCaptureScopedDraftAddition(current,obj,out _);
            StockRowsButton.IsEnabled=TryCaptureScopedDraftAddition(current,obj,out _,onlyStock:true);
        }
    }

    private void ApplyScopedShipmentPermissions(SqlServerShipments.ShipmentInfo current, ObjectSnapshot obj)
    {
        if (_scopedNonce is null) return;
        var header = ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentHeader.FixtureKind) &&
            (!current.Fixed || IsEditingFixed && ScopedCanEditFixedHeader(current,obj));
        NumberBox.IsEnabled = DateBox.IsEnabled = SaveHeaderButton.IsEnabled = header;
        RecipientBox.IsEnabled = IssuedByBox.IsEnabled = header;
        EditFixedButton.Visibility = ScopedCanEditFixedHeader(current,obj) && !IsEditingFixed
            ? Visibility.Visible : Visibility.Collapsed;
        FinishFixedButton.Visibility = IsEditingFixed ? Visibility.Visible : Visibility.Collapsed;
        DeleteShipmentButton.IsEnabled = ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentDelete.FixtureKind) &&
            !current.Fixed;
        // Draft additions are admitted only after the current native snapshot
        // and exact row scope are published. Fix is separately admitted after its native proof.
        AddRowsButton.IsEnabled = StockRowsButton.IsEnabled = false;
        RemoveRowsButton.IsEnabled = ScopedCanRemoveDraftRows(current, obj);
        QtyColumn.IsReadOnly = !ScopedCanEditDraftQuantity(current,obj) || !_rows.Any(row=>row.CanEditDraftQuantity);
        FixedCheck.IsEnabled = false;
    }

    private void RefreshScopedShipmentPermissions()
    {
        if (_scopedNonce is null || _objectSnapshot is not { } obj) return;
        NewShipmentButton.IsEnabled = ScopedKindEnabled(obj, SqlServerShipments.OwnedShipmentCreate.FixtureKind);
        if (Current is { } current)
            ApplyScopedShipmentPermissions(current, obj);
        else
        {
            NumberBox.IsEnabled = DateBox.IsEnabled = RecipientBox.IsEnabled = IssuedByBox.IsEnabled =
                SaveHeaderButton.IsEnabled = DeleteShipmentButton.IsEnabled = false;
            AddRowsButton.IsEnabled = StockRowsButton.IsEnabled = RemoveRowsButton.IsEnabled = false;
            QtyColumn.IsReadOnly = true;
            FixedCheck.IsEnabled = false;
            EditFixedButton.Visibility = FinishFixedButton.Visibility = Visibility.Collapsed;
        }
    }

    private bool ScopedVisitCurrent(long attachment, long load, SqlWriteFeedCursor basis, long selectionGeneration) =>
        IsLoaded && IsVisible && ReadAdmissionCurrent && !_building && _quantityBusy &&
        attachment == _attachmentGeneration && load == _loadGeneration &&
        selectionGeneration == _shipmentSelectionGeneration && ReferenceEquals(_objectSnapshot?.Cursor, basis);

    private async Task RunScopedShipmentPrepareAsync(Func<Task<SqlWritePreparedCommand>> prepare,
        long targetShipmentId, string successMessage, Func<bool>? targetCurrent = null,bool deferGridEdit=false)
    {
        if (!CanStartScopedWrite || _scopedNonce is not { } nonce ||
            _objectSnapshot is not { Cursor: { IsPartial: false } cursor } basis ||
            basis.Day != DateTime.Today || _pendingScopedShipment is not null) return;
        var attachment = _attachmentGeneration;
        var load = _loadGeneration;
        var visit = _receiptVisibilityGeneration;
        var selection = _shipmentSelectionGeneration;
        _quantityBusy = true;
        if(!deferGridEdit)IsEnabled=false;
        _shipmentSnapshotMayReuse = false;
        CancelScopedShipmentPoll();
        try
        {
            if(deferGridEdit)
            {
                // Reserve before yielding, just as the old single-cell edit.
                // Never disable/rebind the DataGrid inside CellEditEnding.
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                if(!ScopedVisitCurrent(attachment,load,cursor,selection) || targetCurrent?.Invoke()==false ||
                    GridEditInteraction.EditingCellContent(LinesGrid) is not null ||
                    !LinesGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row,true) || HasShipmentGridEdit())
                { SetStatus("Ввод не подтверждён. В SQL ничего не записано.");return; }
            }
            IsEnabled = false;
            SetStatus("Сохранение…");
            var prepared = await prepare();
            if (!ScopedVisitCurrent(attachment, load, cursor, selection) || _pendingScopedShipment is not null ||
                targetCurrent?.Invoke() == false) return;
            var pending = new ScopedShipmentPending(prepared, cursor, targetShipmentId, successMessage);
            _pendingScopedShipment = pending;
            _needsReloadAfterAttach = true;
            await CompleteScopedShipmentPendingAsync(pending, nonce);
        }
        catch (Exception ex)
        {
            if (_pendingScopedShipment is null)
            {
                _needsReloadAfterAttach = targetCurrent is not null;
                SetStatus(ex.Message);
                if (_needsReloadAfterAttach && IsLoaded && IsVisible)
                    await ReloadAsync(preserveStatus: true);
            }
        }
        finally
        {
            _building = false;
            _quantityBusy = false;
            IsEnabled = ReadAdmissionCurrent;
            RefreshScopedDraftAddButton();
            if (attachment != _attachmentGeneration ||
                visit != _receiptVisibilityGeneration && _shipmentReadback is not null)
                ResumeShipmentReadIfNeeded();
        }
    }

    private async Task CreateScopedShipmentAsync()
    {
        if (!CanStartScopedWrite || !RequireSavedHeader() || !ScopedCanCreate ||
            _scopedNonce is not { } nonce ||
            _objectSnapshot is not { Cursor: { IsPartial: false } cursor } ||
            _objectSnapshot.Day != DateTime.Today) return;
        var originalShipments = _shipments.ToArray();
        var operation = Guid.NewGuid();
        await RunScopedShipmentPrepareAsync(async () =>
        {
            var command = await SqlServerShipments.PrepareOwnedShipmentCreateAsync(_connectionString, nonce,
                _objectId, cursor, originalShipments, operation, _scopedShipmentSession);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }, 0, "Ведомость создана.");
    }

    private async Task DeleteScopedShipmentAsync()
    {
        if (!CanStartScopedWrite || !RequireSavedHeader() || Current is not { Fixed: false } current ||
            !ScopedKindEnabled(SqlServerShipments.OwnedShipmentDelete.FixtureKind) ||
            _scopedNonce is not { } nonce ||
            _objectSnapshot is not { Cursor: { IsPartial: false } cursor } ||
            _objectSnapshot.Day != DateTime.Today) return;
        var visibleLines = _scopedPublishedPrintLines;
        if (visibleLines is null || visibleLines.Count != current.Lines)
        {
            SetStatus("Нет точного снимка состава ведомости. Обновите выдачу.");
            return;
        }
        if (!Ask("Удаление ведомости",
            $"Удалить черновик {SqlServerShipments.TitleOf(current.Number)} от {current.Date:dd.MM.yyyy}?\n" +
            $"Строк в ведомости: {current.Lines}. Смета и складские движения не изменятся.\n" +
            "Восстановление черновика не предусмотрено.")) return;
        if (!CanStartScopedWrite || Current is not { } selected || !Equals(selected, current) ||
            !ReferenceEquals(visibleLines, _scopedPublishedPrintLines) ||
            !ReferenceEquals(cursor, _objectSnapshot?.Cursor)) return;
        var operation = Guid.NewGuid();
        await RunScopedShipmentPrepareAsync(async () =>
        {
            var command = await SqlServerShipments.PrepareOwnedShipmentDeleteAsync(_connectionString, nonce,
                _objectId, cursor, current, visibleLines, operation, _scopedShipmentSession);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }, current.Id, "Ведомость удалена.");
    }

    private async Task AddScopedDraftRowsAsync(bool onlyStock = false)
    {
        if(!CanStartScopedWrite || !ReadAdmissionCurrent || !RequireSavedHeader() || Current is not { Fixed:false } current ||
            _scopedNonce is not { } nonce || _objectSnapshot is not { Cursor:{IsPartial:false} cursor } basis ||
            !ScopedCanAddDraftRows(current,basis) || _scopedPublishedPrintLines is not { } visibleLines ||
            !TryCaptureScopedDraftAddition(current,basis,out var selected,onlyStock))return;
        var fromFilter=!GridSelectionScope.HasSelection(LinesGrid);
        var view=LinesGrid.ItemsSource;
        var filter=(EffectiveShipmentFilter,DocumentFilter.SelectedItem,RowSearch.Text);
        var evidence=selected.Select(row=>row.WriteEvidence!).ToArray();
        bool CurrentTarget()=>Equals(Current,current) && ReferenceEquals(basis,_objectSnapshot) &&
            ReferenceEquals(visibleLines,_scopedPublishedPrintLines) && ReferenceEquals(cursor,_scopedShipmentCursor) &&
            !HeaderDirty() && (fromFilter ? !GridSelectionScope.HasSelection(LinesGrid) &&
                ReferenceEquals(view,LinesGrid.ItemsSource) && filter==(EffectiveShipmentFilter,DocumentFilter.SelectedItem,RowSearch.Text) &&
                TryCaptureScopedDraftAddition(current,basis,out var visible,onlyStock) && visible.SequenceEqual(selected)
                : CurrentShipmentSelection(selected));
        if(fromFilter && !Ask(onlyStock ? "Добавление со склада" : "Добавление в ведомость", onlyStock
            ? $"Добавить в черновик позиции со складским остатком из текущего фильтра: {selected.Length}?"
            : $"Добавить {selected.Length} позиций из всех отфильтрованных строк?"))return;
        if(!CanStartScopedWrite || !CurrentTarget())return;
        var operation=Guid.NewGuid();
        // The native writer receives only the frozen, individually witnessed positions.
        // On stock-only rows its normal suggestion is exactly the displayed stock quantity.
        await RunScopedShipmentPrepareAsync(async ()=>
        {
            var command=await SqlServerShipments.PrepareOwnedShipmentAddRowsAsync(_connectionString,nonce,
                _objectId,cursor,current,visibleLines,evidence,operation,_scopedShipmentSession);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },current.Id,$"Добавлено {selected.Length} строк, количества сохранены.",CurrentTarget);
    }

    private async Task RemoveScopedDraftRowsAsync()
    {
        if (!CanStartScopedWrite || !RequireSavedHeader() || Current is not { Fixed: false } current ||
            _scopedNonce is not { } nonce || _objectSnapshot is not { Cursor: { IsPartial: false } cursor } basis ||
            !ScopedCanRemoveDraftRows(current, basis) || _scopedPublishedPrintLines is not { } visibleLines ||
            visibleLines.Count != current.Lines) return;
        var selected = GridSelectionScope.Rows(LinesGrid).OfType<ShipmentPreviewRow>().ToArray();
        if (!CurrentShipmentSelection(selected) || selected.Length > SqlServerShipments.MaxOwnedDraftRemovalSelection ||
            selected.Any(row => !row.InShipment || row.WriteEvidence?.Line is null))
        {
            SetStatus("Выделите от 1 до 64 доступных строк текущего черновика.");
            return;
        }
        var ids = selected.Select(row => row.PositionId).ToArray();
        bool CurrentTarget() => Equals(Current, current) &&
            ReferenceEquals(visibleLines, _scopedPublishedPrintLines) && ReferenceEquals(cursor, _objectSnapshot?.Cursor) &&
            CurrentShipmentSelection(selected);
        if (!Ask("Удаление строк",
            $"Убрать {ids.Length} поз. из ведомости {SqlServerShipments.TitleOf(current.Number)}?\n" +
            "Смета и складские движения не изменятся.")) return;
        if (!CanStartScopedWrite || !CurrentTarget() || !RequireSavedHeader()) return;
        var operation = Guid.NewGuid();
        await RunScopedShipmentPrepareAsync(async () =>
        {
            var command = await SqlServerShipments.PrepareOwnedShipmentRemoveRowsAsync(_connectionString, nonce,
                _objectId, cursor, current, visibleLines, ids, operation, _scopedShipmentSession);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }, current.Id, $"Убрано {ids.Length} строк одной транзакцией.", CurrentTarget);
    }

    private async Task SaveScopedHeaderAsync()
    {
        if (!CanStartScopedWrite || !ScopedHeaderEditable() || Current is not { } current || !HeaderDirty()) return;
        var number = NumberBox.Text.Trim();
        var recipient = RecipientBox.Text.Trim();
        var issuedBy = IssuedByBox.Text.Trim();
        if (number.Length == 0 || DateBox.SelectedDate is not { } date)
        {
            SetStatus("Укажите номер и корректную дату ведомости.");
            return;
        }
        if (!ScopedKindEnabled(SqlServerShipments.OwnedShipmentHeader.FixtureKind) ||
            _scopedNonce is not { } nonce ||
            _objectSnapshot is not { Cursor: { IsPartial: false } cursor } ||
            _objectSnapshot.Day != DateTime.Today) return;
        var scope = current.Fixed ? CaptureWholeShipmentScope(current) :
            new SqlServerShipments.RowWriteScope(_objectId, current, Array.Empty<SqlServerShipments.RowWriteEvidence>());
        var fixedLines = current.Fixed ? _scopedPublishedPrintLines : null;
        if (scope is null || current.Fixed && (fixedLines is null || fixedLines.Count != current.Lines))
        {
            SetStatus("Нет полного снимка состава ведомости. Обновите данные.");
            return;
        }
        var operation = Guid.NewGuid();
        await RunScopedShipmentPrepareAsync(async () =>
        {
            var command = await SqlServerShipments.PrepareOwnedShipmentHeaderAsync(_connectionString, nonce,
                _objectId, cursor, current, scope, number, date, recipient, issuedBy,
                operation, _scopedShipmentSession, displayedLines: fixedLines);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        }, current.Id, "Реквизиты сохранены.", current.Fixed
            ? () => Equals(Current,current) && ReferenceEquals(fixedLines,_scopedPublishedPrintLines) : null);
    }

    private async Task CompleteScopedShipmentPendingAsync(ScopedShipmentPending pending, string nonce)
    {
        var session = _scopedShipmentSession;
        var intent = pending.Command.Intent;
        var result = pending.Result;
        if (result is null)
        {
            SetStatus("Сохранение…");
            result = await Task.Run(() => SqlWriteExecutor.ExecutePrepared(_connectionString, pending.Command));
            if (!SqlWriteReceipt.IsConfirmed(session, intent, result) &&
                !SqlWriteReceipt.IsConfirmedNonApplication(session, intent, result, journalOnly: false))
            {
                pending = pending with { JournalRecovery = true };
                _pendingScopedShipment = pending;
                result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, intent));
            }
        }
        if (SqlWriteReceipt.IsConfirmed(session, intent, result))
        {
            await ReadbackConfirmedScopedShipmentAsync(pending, result);
            return;
        }
        if (SqlWriteReceipt.IsConfirmedNonApplication(session, intent, result, journalOnly: pending.JournalRecovery))
        {
            _pendingScopedShipment = null;
            if (IsLoaded) await ReloadAsync(preserveStatus: true);
            SetStatus("Запись не выполнена: операция отклонена или данные уже изменены. Обновите ведомость.");
            return;
        }
        _pendingScopedShipment = pending with { JournalRecovery = true };
        SetStatus("Исход записи неизвестен. Не повторяйте запись; нажмите «Обновить» для сверки.");
    }

    private async Task ReadbackConfirmedScopedShipmentAsync(ScopedShipmentPending pending, SqlWriteExecutionResult result)
    {
        var confirmed = pending with { Result = result };
        _pendingScopedShipment = confirmed;
        long? createdId = null;
        var create=confirmed.Command.Adapter as SqlServerShipments.OwnedShipmentCreate;
        var addition=confirmed.Command.Adapter as SqlServerShipments.OwnedShipmentAddRows;
        if (create is not null || addition is not null)
        {
            try
            {
                var hydrated = create is not null
                    ? await create.HydrateConfirmedAsync(_connectionString, _scopedShipmentSession, result)
                    : await addition!.HydrateConfirmedAsync(_connectionString,_scopedShipmentSession,result);
                if (!ReferenceEquals(_pendingScopedShipment, confirmed)) return;
                confirmed = confirmed with { Result = hydrated };
                _pendingScopedShipment = confirmed;
                if(create is not null)createdId = create.ConfirmedId(_scopedShipmentSession, hydrated);
            }
            catch (Exception ex)
            {
                // Commit is known. Keep its exact receipt and only retry the
                // artifact read on Refresh; do not dispatch the prepared write.
                if (ReferenceEquals(_pendingScopedShipment, confirmed))
                    SetStatus("SQL-запись подтверждена, но идентификатор не прочитан: " + ex.Message +
                        ". Нажмите «Обновить». Не повторяйте запись.");
                return;
            }
        }
        var target = createdId ?? confirmed.TargetShipmentId;
        if (target <= 0) target = _shipmentId;
        _shipmentReadback = new ShipmentReadback(target, confirmed.SuccessMessage,
            Committed: true, MustMatchTarget: createdId.HasValue);
        SetStatus("SQL-запись подтверждена. Сверка ведомости…");
        if (IsLoaded) await ReloadAsync(preserveStatus: true);
    }

    private async Task RecoverScopedShipmentPendingAsync(ScopedShipmentPending pending)
    {
        if (_scopedNonce is not { } nonce || _quantityBusy || _building || HasShipmentGridEdit()) return;
        var attachment = _attachmentGeneration;
        var visit = _receiptVisibilityGeneration;
        _quantityBusy = true;
        IsEnabled = false;
        CancelScopedShipmentPoll();
        try
        {
            SetStatus("Сверка записи ведомости…");
            var result = pending.Result ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent));
            if (!ReferenceEquals(pending, _pendingScopedShipment)) return;
            var updated = pending with { Result = result, JournalRecovery = true };
            if (SqlWriteReceipt.IsConfirmed(_scopedShipmentSession, pending.Command.Intent, result))
            {
                await ReadbackConfirmedScopedShipmentAsync(updated, result);
            }
            else if (SqlWriteReceipt.IsConfirmedNonApplication(_scopedShipmentSession, pending.Command.Intent, result,
                journalOnly: true))
            {
                _pendingScopedShipment = null;
                await ReloadAsync(preserveStatus: true);
                SetStatus("Запись не выполнена: операция отклонена или данные уже изменены. Обновите ведомость.");
            }
            else
            {
                // A failed journal query does not settle an unknown COMMIT.
                // Keep the prepared identity, but query the journal again on
                // the next Refresh instead of replaying the stale result.
                _pendingScopedShipment = updated with { Result = null };
                SetStatus("Исход записи не подтверждён. Не повторяйте запись.");
            }
        }
        catch (Exception ex)
        {
            SetStatus("Сверка не выполнена: " + ex.Message);
        }
        finally
        {
            _building = false;
            _quantityBusy = false;
            IsEnabled = ReadAdmissionCurrent;
            RefreshScopedDraftAddButton();
            if (attachment != _attachmentGeneration ||
                visit != _receiptVisibilityGeneration && _shipmentReadback is not null)
                ResumeShipmentReadIfNeeded();
        }
    }

    private bool VerifyScopedShipmentReadback(ScopedShipmentPending pending, ShipmentSnapshot snapshot)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет квитанции записи ведомости.");
        var adapter = pending.Command.Adapter;
        if(SqlShipmentFixAdmission.IsKind(pending.Command.Intent.Kind))
            return VerifyScopedFixReadback(pending,snapshot);
        if (adapter is SqlServerShipments.OwnedShipmentCreate create)
            return create.MatchesReadback(snapshot.Object.Shipments, _scopedShipmentSession, result);
        if (adapter is SqlServerShipments.OwnedShipmentDelete delete)
            return delete.MatchesReadback(snapshot.Object.Shipments, _scopedShipmentSession, result);
        if (adapter is SqlServerShipments.OwnedShipmentHeader header)
            return header.MatchesReadback(snapshot.Object.Shipments, _scopedShipmentSession, result);
        if (adapter is SqlServerShipments.OwnedShipmentRemoveRows removed)
            return snapshot.ShipmentId == pending.TargetShipmentId &&
                removed.MatchesReadback(snapshot.Object.Shipments, snapshot.PrintLines, _scopedShipmentSession, result);
        if (adapter is SqlServerShipments.OwnedShipmentAddRows added)
            return snapshot.ShipmentId == pending.TargetShipmentId &&
                added.MatchesReadback(snapshot.Object.Shipments,snapshot.PrintLines,_scopedShipmentSession,result);
        if(adapter is SqlServerShipments.OwnedShipmentDraftQuantity quantity)
            return snapshot.ShipmentId==pending.TargetShipmentId &&
                quantity.MatchesReadback(snapshot.Object.Shipments,snapshot.PrintLines,_scopedShipmentSession,result);
        return false;
    }
}
