using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
namespace GmcSmeta.App;

/// <summary>Отмена/повтор правок сметы: кнопки, Ctrl+Z/Ctrl+Y и маршрутизация клавиш.</summary>
public partial class EstimateView
{
    private bool OwnsProcurementHistoryToolbar =>
        _scopedReadNonce is not null && _isContract && _activeContractWorkspace == "procurement";

    // Presentation only, at an actual owned FIFO/mandatory-readback fence.
    // ScopedHistoryReady remains authoritative for both keyboard and toolbar.
    // Do not touch the separate procurement/local-section history routes or
    // perform the full toolbar requery in the fast Enter path.
    private void DisableOrdinaryEstimateHistoryWhileBusy()
    {
        if (_scopedReadNonce is null || _visibleEstimateMode != "estimate" ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null ||
            OwnsProcurementHistoryToolbar || _blankBurst is { StartsWithSection:true }) return;
        if (UndoButton.IsEnabled) UndoButton.IsEnabled = false;
        if (RedoButton.IsEnabled) RedoButton.IsEnabled = false;
    }

    private void UpdateUndoButtons()
    {
        TryResumeDeferredMaterialsView();
        if (_isKp && TransferRatesButton is { IsVisible: true }) CommandManager.InvalidateRequerySuggested();
        var procurementHistory = OwnsProcurementHistoryToolbar;
        UndoButton.ToolTip = procurementHistory ? "Отменить своё действие в закупках" : "Отменить последнее действие (Ctrl+Z)";
        RedoButton.ToolTip = procurementHistory ? "Вернуть отменённое действие в закупках" : "Вернуть отменённое (Ctrl+Y)";
        if (procurementHistory)
        {
            var pane = _detached ? null : _contractProcurementPane;
            UndoButton.IsEnabled = pane?.CanUseOwnHistoryToolbar(true) == true;
            RedoButton.IsEnabled = pane?.CanUseOwnHistoryToolbar(false) == true;
            return;
        }
        if (_scopedReadNonce is not null)
        {
            if (_blankBurst is { StartsWithSection:true })
            {
                UndoButton.IsEnabled = PendingSectionHistoryReady(true);
                RedoButton.IsEnabled = PendingSectionHistoryReady(false);
                return;
            }
            UndoButton.IsEnabled = ScopedHistoryReady(true);
            if (CanReplayLocalSection()) RedoButton.IsEnabled = true;
            else RedoButton.IsEnabled = ScopedHistoryReady(false);
            return;
        }
        var canEdit = _estimate?.Locked == false && !_serverConflict &&
            Volatile.Read(ref _pendingWrites) == 0 && !HasUnsettledCacheWrites && !_materialsBusy && !_summaryBusy &&
            !_materialsViewProjection.IsPending && !_summarySearchProjection.IsPending &&
            !_materialsSearchProjection.IsPending;
        UndoButton.IsEnabled = canEdit && MainWindow.Undo?.CanUndo(_contractId) == true;
        RedoButton.IsEnabled = canEdit && MainWindow.Undo?.CanRedo(_contractId) == true;
    }

    private async void Undo_Click(object sender, RoutedEventArgs e) => await UndoRedoAsync(undo: true);
    private async void Redo_Click(object sender, RoutedEventArgs e) => await UndoRedoAsync(undo: false);

    /// <summary>
    /// Ленивый undo-базлайн: снимок «до правки» нужен только перед первой
    /// локальной записью, а не при открытии документа и фоновых перезагрузках.
    /// </summary>
    private async Task EnsureUndoBaselineAsync()
    {
        var undo = MainWindow.Undo;
        if (_scopedReadNonce is not null || undo is null || _contractId <= 0 ||
            Interlocked.CompareExchange(ref _undoCheckpointNeeded, 1, 0) != 0) return;
        var prepared = false;
        try
        {
            var expectedRevision = _serverRevision;
            if (string.IsNullOrWhiteSpace(expectedRevision)) return;
            var baseline = _cellWriteBaselineRevision == expectedRevision &&
                _cellWriteBaseline?.ContractId == _contractId ? _cellWriteBaseline : null;
            var snapshot = await Task.Run(() =>
            {
                using var timing = StartupTrace.Measure("undo_first_edit_baseline");
                // The published image is sufficient for history reconciliation;
                // the writer must still perform its own SQL comparison.
                return baseline?.ReadbackSnapshot ??
                    SqlServerUndo.ReadConsistent(_sqlConnectionString, _contractId, expectedRevision);
            }).ConfigureAwait(false);
            if (snapshot is not null && _serverRevision == expectedRevision &&
                ReferenceEquals(undo, MainWindow.Undo))
            {
                prepared = undo.PrepareLocalCheckpoint(_contractId, snapshot);
            }
        }
        catch
        {
            // Undo is auxiliary: an unavailable checkpoint cannot block the
            // write, but it must not make a later server snapshot a local step.
        }
        finally
        {
            if (!prepared) Interlocked.Exchange(ref _undoCheckpointNeeded, 0);
        }
    }

    private async Task UndoRedoAsync(bool undo)
    {
        if (OwnsProcurementHistoryToolbar)
        {
            if (!_detached) _contractProcurementPane?.UseOwnHistoryToolbar(undo);
            UpdateUndoButtons();
            return;
        }
        if (_scopedReadNonce is not null)
        {
            if (!await TryPendingSectionHistoryAsync(undo)) await ScopedUndoRedoAsync(undo);
            return;
        }
        var history = MainWindow.Undo;
        if (history is null || !ActiveEstimateWriter() || _estimate?.Locked != false || _serverConflict)
        {
            SetStatus("Отмена недоступна: документ заблокирован или есть конфликт SQL.", true);
            return;
        }
        if (Volatile.Read(ref _pendingWrites) > 0 || _refreshing || HasUnsettledCacheWrites || _materialsBusy || _summaryBusy ||
            _materialsViewProjection.IsPending || _summarySearchProjection.IsPending ||
            _materialsSearchProjection.IsPending)
        {
            SetStatus("Сохранение или обновление ещё выполняется.", false);
            return;
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        UpdateUndoButtons();
        var status = UndoManager.ApplyStatus.Indeterminate;
        await _writeLock.WaitWithoutBaselineAsync();
        try
        {
            if (_serverConflict || !ActiveEstimateWriter() || !ReferenceEquals(history, MainWindow.Undo))
            {
                // No SQL was dispatched: retain this exact local history.
                status = UndoManager.ApplyStatus.Nothing;
                SetStatus("Документ изменился до отмены. Команда не отправлена.", true);
            }
            else
            {
                var result = await Task.Run(() =>
                {
                    string? revision;
                    var applied = undo
                        ? history.DoUndo(_contractId, out revision)
                        : history.DoRedo(_contractId, out revision);
                    return (Status: applied, Revision: revision);
                });
                status = result.Status;
                if (status == UndoManager.ApplyStatus.Applied)
                {
                    if (string.IsNullOrWhiteSpace(result.Revision))
                        throw new InvalidOperationException("SQL Server не подтвердил ревизию отмены.");
                    _serverRevision = result.Revision;
                    _saveAwaitingReadback = true;
                }
            }
        }
        catch (Exception ex)
        {
            history.Forget(_contractId);
            status = UndoManager.ApplyStatus.Indeterminate;
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Отмена не подтверждена SQL Server: " + ex.Message;
            SetStatus(_saveError, true);
        }
        finally
        {
            _writeLock.Release();
            Interlocked.Decrement(ref _pendingWrites);
        }

        // Apply() already published the restored in-memory baseline, so the
        // reload below must not take another full undo snapshot.
        Interlocked.Exchange(ref _undoCheckpointNeeded, 0);

        switch (status)
        {
            case UndoManager.ApplyStatus.Applied:
                SetStatus(undo ? "Действие отменено" : "Действие возвращено", false);
                break;
            case UndoManager.ApplyStatus.Moved:
                _serverConflict = true;
                _saveError = "Данные этой правки изменились на сервере. Действие не отменено, чужие изменения сохранены.";
                SetStatus(_saveError, true);
                break;
            case UndoManager.ApplyStatus.Failed:
                SetStatus("Отмена заблокирована: документ подписан, связан с выдачей или снимок не восстановлен.", true);
                break;
            case UndoManager.ApplyStatus.Indeterminate:
                _serverConflict = true;
                _saveAwaitingReadback = true;
                _saveError ??= "Исход COMMIT неизвестен. Не повторяй отмену до обновления.";
                SetStatus(_saveError, true);
                break;
            default:
                _reloadTimer.Start();
                DetachSaveCloseGuard();
                UpdateUndoButtons();
                return;
        }
        _reloadTimer.Start();
        await ReloadDocumentAsync();
        UpdateUndoButtons();
    }

    private bool TryFocusVisibleGridSearch()
    {
        // Only the three visible estimate/cost grids own this shortcut.
        if (_isContract && _activeContractWorkspace is not ("estimate" or "costs")) return false;
        (TextBox? Search, DataGrid? Grid) target = _visibleEstimateMode switch
        {
            "estimate" => (EstimateSearch, EstimateGrid),
            "materials" => (MaterialsSearch, MaterialsGrid),
            "summary" => (SummarySearch, SummaryGrid),
            _ => default
        };
        return GridSearchShortcut.TryFocus(target.Search, target.Grid,
            Keyboard.FocusedElement as DependencyObject);
    }

    private void EstimateView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F &&
            TryFocusVisibleGridSearch())
        {
            e.Handled = true;
            return;
        }
        // PreviewKeyDown tunnels through the entire visual tree. Once the
        // active page is a live SQL Server procurement/cost/shipments editor,
        // its own keyboard commands must not trigger estimate Ctrl+Z/F/etc.
        if (_isContract && _activeContractWorkspace != "estimate") return;
        var modifiers = Keyboard.Modifiers;
        var ctrl = modifiers == ModifierKeys.Control;
        var ctrlShift = modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        var inTable = EstimateGrid.IsKeyboardFocusWithin;
        // A real cell editor (or search box) owns its normal Ctrl+C/V/Z and
        // typing shortcuts. Never replace a cell's text by pasting SQL rows.
        if (Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox ||
            GridEditInteraction.IsEditorInput(Keyboard.FocusedElement as DependencyObject)) return;
        if (TryZoomShortcut(e, modifiers)) return;
        // WPF reports Alt combinations as SystemKey.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_initialEstimateOpening is not null && IsOneShotEstimateShortcut(key, modifiers, inTable) && key != Key.F1)
        {
            e.Handled = true; // selection and navigation are live; mutation needs the complete native readback
            return;
        }
        // A held shortcut must not enqueue repeated inserts, duplicates,
        // destructive operations or repeated modal dialogs.
        if (e.IsRepeat && IsOneShotEstimateShortcut(key, modifiers, inTable))
        {
            e.Handled = true;
            return;
        }
        if (inTable && ctrl && e.Key == Key.V && GridEditInteraction.TryPasteInEditingCell(EstimateGrid))
        {
            e.Handled = true;
            return;
        }

        // A template cell can be editing before its inner control takes focus.
        // Consume structural commands during that gap, never reinterpret them as row writes.
        if (inTable && GridEditInteraction.HasActiveCellEditor(EstimateGrid) &&
            (IsOneShotEstimateShortcut(key, modifiers, inTable) || (ctrl && key == Key.C)))
        {
            e.Handled = true;
            return;
        }

        // Row shortcuts must act on the current selected anchor, not a row
        // that remained selected after a refresh or focus change. The empty
        // document still allows its existing creation routes.
        if (inTable && (IsOneShotEstimateShortcut(key, modifiers, inTable) &&
                key != Key.F1 && key != Key.Z && key != Key.Y || ctrl && key == Key.C) &&
            EstimateGrid.Items.Count > 0 &&
            !ContextMenuTarget.KeyboardCell(EstimateGrid).IsValid)
        {
            e.Handled = true;
            SetStatus("Выберите актуальную ячейку или строку.", true);
            return;
        }

        // Use the same focused-cell and command-selection contract as the
        // context menu. A column header, scrollbar or nested grid may have
        // focus while CurrentCell still refers to an old selected row.
        ClipboardMenuAvailability? replacementClipboard = inTable && ctrlShift && key == Key.V &&
            _scopedReadNonce is not null ? ReadClipboardMenuAvailability() : null;
        if (inTable && IsEditingClipboardShortcut(key, modifiers) &&
            !CanRunEditingClipboardShortcut(key, modifiers, replacementClipboard))
        {
            e.Handled = true;
            SetStatus(_scopedReadNonce is not null && key == Key.V && modifiers == ModifierKeys.Control &&
                !_detached && _estimate is not null && IsLoaded && IsEnabled && EstimateGrid.IsEnabled &&
                EstimateGrid.Items.Count > 0
                ? ReadClipboardMenuAvailability().Kind == ClipboardMenuKind.InternalHint
                    ? ScopedClipboardPasteRefusal() : ScopedExcelTablePasteHint
                : "Выбери актуальную строку и заверши сохранение перед командой.", true);
            return;
        }

        // Python editor shortcuts: safe navigation and explicit delete
        // confirmation (CanUserDeleteRows remains disabled).
        if (inTable && modifiers == ModifierKeys.None && e.Key == Key.F2 &&
            EstimateGrid.SelectedItem is EditableEstimateRow { IsSystem: true } section)
        {
            e.Handled = true;
            if (!e.IsRepeat && EstimateGrid.SelectedItems.Count == 1 &&
                ReferenceEquals(EstimateGrid.CurrentItem, section) && IsRealCommandRow(section))
                RenameSection_Click(sender, e);
            return;
        }
        if (inTable && modifiers == ModifierKeys.None && e.Key == Key.Delete)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (EstimateGrid.SelectedItem is EditableEstimateRow { IsSystem: true } selectedSection)
            {
                if (EstimateGrid.SelectedItems.Count == 1 &&
                    ReferenceEquals(EstimateGrid.CurrentItem, selectedSection) &&
                    IsRealCommandRow(selectedSection))
                    DeleteSection_Click(sender, e);
            }
            else
                DeletePosition_Click(sender, e);
            return;
        }
        if (inTable && ctrl && e.Key == Key.M)
        {
            e.Handled = true;
            MoveSection_Click(sender, e);
            return;
        }
        if (inTable && ctrl && (e.Key == Key.Oem6 || e.Key == Key.Oem4))
        {
            e.Handled = true;
            if (_scopedReadNonce is not null
                ? EstimateGrid.IsKeyboardFocusWithin && CanStartScopedIndent(EstimateGrid.SelectedItem as EditableEstimateRow, key == Key.Oem6)
                : CanRunStructuralKeyboardCommand(positionInsert: false, allowEmptyRoot: false))
                _ = IndentSelectedAsync(key == Key.Oem6);
            return;
        }

        if (inTable && ctrlShift && e.Key == Key.V)
        {
            e.Handled = true;
            if (replacementClipboard is { } preview) _ = ReplaceRowsAsync(preview);
            else ReplaceRows_Click(sender, e);
            return;
        }
        if (inTable && ctrl)
        {
            if (e.Key == Key.C) { CopySelectedRows(); e.Handled = true; return; }
            if (e.Key == Key.V) { PasteRows_Click(sender, e); e.Handled = true; return; }
            if (e.Key == Key.D) { Duplicate_Click(sender, e); e.Handled = true; return; }
            if (e.Key == Key.K) { AddFromCatalog_Click(sender, e); e.Handled = true; return; }
        }

        // Python kp_editor._shortcuts: fast structural edits without opening
        // "Действия". Existing click handlers enforce locked and SQL checks.
        if (inTable && key == Key.Insert)
        {
            if (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift || ctrlShift ||
                modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
            {
                e.Handled = true;
                var positionInsert = modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift;
                if (_scopedReadNonce is not null)
                {
                    if (ctrlShift)
                    {
                        if (!CanStartScopedSystemCreate()) return;
                    }
                    else if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
                    {
                        if (!CanStartScopedSubsectionCreate()) return;
                    }
                    else
                    {
                        var cell = ContextMenuTarget.KeyboardCell(EstimateGrid);
                        if (modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || !cell.IsValid || cell.Item is not EditableEstimateRow anchor ||
                            !ReferenceEquals(EstimateGrid.SelectedItem, anchor) ||
                            !BlankInsertActionReady(anchor,component:modifiers==ModifierKeys.Shift)) return;
                    }
                }
                else if (!CanRunStructuralKeyboardCommand(positionInsert, allowEmptyRoot: ctrlShift || modifiers == ModifierKeys.None)) return;
            }
            if (modifiers == ModifierKeys.None) { AddRow_Click(sender, e); e.Handled = true; return; }
            if (modifiers == ModifierKeys.Shift) { AddComponent_Click(sender, e); e.Handled = true; return; }
            if (ctrlShift) { AddSection_Click(sender, e); e.Handled = true; return; }
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Alt))
            {
                AddSubsection_Click(sender, e); e.Handled = true; return;
            }
        }
        if (inTable && modifiers == ModifierKeys.Alt)
        {
            if (key == Key.Up) { MoveUp_Click(sender, e); e.Handled = true; return; }
            if (key == Key.Down) { MoveDown_Click(sender, e); e.Handled = true; return; }
        }
        if (e.Key == Key.Z && ctrl)
        {
            Undo_Click(sender, e);
            e.Handled = true;
        }
        else if ((e.Key == Key.Y && ctrl) || (e.Key == Key.Z && ctrlShift))
        {
            Redo_Click(sender, e);
            e.Handled = true;
        }
    }

    // Keyboard structural commands cannot use toolbar fallbacks to an unrelated
    // selected/first system. A genuinely empty document can create its first root.
    private bool CanRunStructuralKeyboardCommand(bool positionInsert, bool allowEmptyRoot)
    {
        if (!ActiveEstimateWriter() || _estimate?.Locked != false || _refreshing ||
            _serverConflict || _cellSaveQueue.Blocked || _saveError is not null ||
            string.IsNullOrWhiteSpace(_publishedEstimateRevision)) return false;
        if (!positionInsert && (HasUnsettledCacheWrites || !CanAppendImport(_serverRevision))) return false;

        // Verify the nearest grid, including when the document has no current cell.
        for (var node = Keyboard.FocusedElement as DependencyObject; node is not null;)
        {
            if (node is DataGrid owner)
            {
                if (!ReferenceEquals(owner, EstimateGrid)) return false;
                break;
            }
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            if (node is null) return false;
        }
        if (!EstimateGrid.IsEnabled || !EstimateGrid.IsKeyboardFocusWithin) return false;
        if (EstimateGrid.Items.Count == 0)
            return allowEmptyRoot && _rows.Count == 0 && EstimateGrid.SelectedItems.Count == 0 &&
                (!positionInsert || CanAutoCreateFirstSection());

        var cell = ContextMenuTarget.KeyboardCell(EstimateGrid);
        if (!cell.IsValid || cell.Item is not EditableEstimateRow anchor ||
            EstimateGrid.SelectedItems.Count != 1 ||
            !ReferenceEquals(EstimateGrid.SelectedItem, anchor))
        {
            SetStatus("Выбери одну актуальную строку для структурной команды.", true);
            return false;
        }
        if (IsRealCommandRow(anchor)) return true;
        if (positionInsert && allowEmptyRoot && IsAreaStructuralAnchor(anchor)) return true;
        // Only the existing optimistic position insert path may target a local draft.
        return positionInsert && CanUsePendingInsertAnchor(anchor);
    }

    private static bool IsEditingClipboardShortcut(Key key, ModifierKeys modifiers) =>
        (modifiers == ModifierKeys.None && key is Key.F2 or Key.Delete) ||
        (modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down) ||
        (modifiers == ModifierKeys.Control && key is Key.C or Key.V or Key.D or Key.M or Key.K) ||
        (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.V);

    private bool CanRunEditingClipboardShortcut(Key key, ModifierKeys modifiers,
        ClipboardMenuAvailability? replacementClipboard)
    {
        if (_detached || !IsLoaded || !IsEnabled || !EstimateGrid.IsEnabled) return false;
        // The scoped catalog can open for browsing even when insertion is
        // unavailable. The shared picker, not the legacy import guard, decides that.
        var scopedCatalog = key == Key.K && modifiers == ModifierKeys.Control && _scopedReadNonce is not null;
        if (scopedCatalog && (_moveReadbackPending || !CanOpenScopedCatalogFromEstimate())) return false;
        if (EstimateGrid.Items.Count == 0)
            return ReferenceEquals(Keyboard.FocusedElement, EstimateGrid) &&
                _rows.Count == 0 && EstimateGrid.SelectedItems.Count == 0 &&
                (scopedCatalog ? _estimate is { Systems: 0, Positions: 0, Rows.Count: 0 } :
                    key == Key.V && modifiers == ModifierKeys.Control &&
                    (_scopedReadNonce is null ? CanAppendImport(_serverRevision) : FirstClipboardShortcutReady()));

        var cell = ContextMenuTarget.KeyboardCell(EstimateGrid);
        if (!cell.IsValid || cell.Item is not EditableEstimateRow anchor) return false;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();

        // F2 on a normal cell belongs to the native DataGrid editor, whose
        // BeginningEdit handler validates the precise field (including grouped
        // or pending insert rows). Section rename is a different row command.
        if (key == Key.F2 && !anchor.IsSystem)
            return selection.Length == 1 && ReferenceEquals(selection[0], anchor);

        if (key == Key.Delete && selection.Any(row => row.IsPendingInsert))
            return selection.Any(row => ReferenceEquals(row, anchor)) && CanDeletePendingDrafts(selection);
        if (key == Key.M)
        {
            if (!selection.Any(row => ReferenceEquals(row, anchor))) return false;
            if (_scopedReadNonce is not null) return CanStartScopedPositionTransferFromPicker(selection);
            // A live move preview has its own selection and queue; the ordinary
            // import guard below correctly refuses other writes during readback.
            if (CanQueueContextMove)
                return !IsMovePickerPinned && DragSelectionCurrent(selection) && selection.All(row => !row.IsSystem);
        }
        var reorder = modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down;
        var areaDelete=key==Key.Delete && _scopedReadNonce is not null && selection.Length==1;
        if (!CommandSelectionCurrent(selection, allowAreaSummary: reorder || areaDelete) || !selection.Any(row => ReferenceEquals(row, anchor)))
            return false;
        if (scopedCatalog)
            return !anchor.IsPendingInsert && selection.Length == 1 && ReferenceEquals(EstimateGrid.SelectedItem, anchor);
        // These commands are already admitted through the scoped row menu.
        // Their native proofs, not the legacy import revision, decide whether to run.
        if (_scopedReadNonce is not null && key == Key.D && modifiers == ModifierKeys.Control)
            return selection.All(row => !row.IsSystem && !row.IsPendingInsert) &&
                TryPlanScopedDuplicate(selection) is not null;
        if (_scopedReadNonce is not null && key == Key.V && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            return replacementClipboard is { Kind: ClipboardMenuKind.ExternalHint } &&
                selection.All(row => !row.IsSystem && !row.IsPendingInsert &&
                    row.Source.ParentPositionId is null && !row.Source.OutOfKp) &&
                CanStartScopedExcelReplacement(selection);
        if (key == Key.C)
            return _estimate?.Locked == false;
        if (key == Key.Delete && selection.All(row => !row.IsSystem))
            return CanQueuePositionDelete(selection);
        if (_scopedReadNonce is not null && key == Key.Delete && anchor.IsSystem)
            return CanDeleteScopedSection(anchor);
        if (_scopedReadNonce is not null && key == Key.V && modifiers == ModifierKeys.Control)
            return selection.Length == 1 && ReferenceEquals(EstimateGrid.SelectedItem, anchor) &&
                (ReadClipboardMenuAvailability().Kind == ClipboardMenuKind.InternalHint
                    ? CanStartScopedClipboardRoot(anchor) : CanPasteScopedNumber(anchor, Field(cell.Column)) ||
                        CanStartScopedExcelTablePaste(anchor));
        if (_scopedReadNonce is not null && key == Key.F2 && anchor.IsSystem)
            return _estimate is { } renameDocument && selection.Length == 1 &&
                ReferenceEquals(EstimateGrid.SelectedItem, anchor) &&
                ScopedStructureReady(renameDocument, selection, reorder: false);
        if (_scopedReadNonce is not null && reorder)
            return _estimate is { } document && (anchor.IsSystem || ScopedPositionOrderAdmitted) &&
                ScopedStructureReady(document, selection, reorder: true);
        if (!CanAppendImport(_serverRevision)) return false;

        var single = selection.Length == 1 && ReferenceEquals(EstimateGrid.SelectedItem, anchor);
        var positionsOnly = selection.All(row => !row.IsSystem);
        return key switch
        {
            Key.F2 => single && anchor.IsSystem,
            Key.Up or Key.Down when modifiers == ModifierKeys.Alt =>
                CanReorderEstimateRows && (single || positionsOnly && IsDragPilot()),
            Key.Delete => single || positionsOnly,
            Key.K => single,
            Key.D => positionsOnly,
            Key.M => positionsOnly && CanPlaceEstimateRows,
            Key.V when modifiers == (ModifierKeys.Control | ModifierKeys.Shift) =>
                positionsOnly && selection.All(row => row.Source.ParentPositionId is null && !row.Source.OutOfKp),
            Key.V => single,
            _ => false
        };
    }

    private static bool IsOneShotEstimateShortcut(Key key, ModifierKeys modifiers, bool inTable)
    {
        if (key == Key.F1 && modifiers == ModifierKeys.None) return true;
        if (modifiers == ModifierKeys.Control && key is Key.Z or Key.Y) return true;
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Z) return true;
        if (!inTable) return false;
        return modifiers switch
        {
            ModifierKeys.None => key is Key.Insert or Key.Delete or Key.F2,
            ModifierKeys.Control => key is Key.V or Key.D or Key.K or Key.M or Key.Oem4 or Key.Oem6,
            ModifierKeys.Shift => key == Key.Insert,
            ModifierKeys.Control | ModifierKeys.Shift => key is Key.Insert or Key.V,
            ModifierKeys.Control | ModifierKeys.Alt => key == Key.Insert,
            ModifierKeys.Alt => key is Key.Up or Key.Down,
            _ => false
        };
    }

    /// <summary>
    /// Блокировка записи документа, которая перед первой правкой готовит
    /// ленивый undo-базлайн. Остальные ожидающие видят уже готовый снимок.
    /// </summary>
    private sealed class UndoAwareWriteLock
    {
        private readonly SemaphoreSlim _inner;
        private readonly Func<Task> _beforeWrite;
        private readonly OrderedWriteGate _order = new();
        private OrderedWriteGate.Ticket? _held;

        public UndoAwareWriteLock(SemaphoreSlim inner, Func<Task> beforeWrite)
        {
            _inner = inner;
            _beforeWrite = beforeWrite;
        }

        public OrderedWriteGate.Ticket Reserve() => _order.Reserve();

        public Task WaitAsync() => WaitReservedAsync(Reserve());

        public async Task WaitReservedAsync(OrderedWriteGate.Ticket reservation, bool baseline = true, bool queued = false)
        {
            var acquired = false;
            try
            {
                await (queued ? reservation.WaitQueuedAsync() : reservation.WaitAsync()).ConfigureAwait(false);
                await _inner.WaitAsync().ConfigureAwait(false);
                acquired = true;
                if (baseline) await _beforeWrite().ConfigureAwait(false);
                _held = reservation;
            }
            catch
            {
                if (acquired) _inner.Release();
                reservation.Dispose();
                throw;
            }
        }

        // Undo/Redo already owns a history baseline; do not create a new one.
        public Task WaitWithoutBaselineAsync() => WaitReservedAsync(Reserve(), baseline: false);

        public void Release()
        {
            var reservation = _held ?? throw new InvalidOperationException("No acquired write reservation.");
            _held = null;
            try { _inner.Release(); }
            finally { reservation.Dispose(); }
        }
    }
}
