using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private sealed record QueuedBuyEdit(SqlServerProcurement.InlineChange Change, string Label);
    private sealed class BuyCellSession(string revision, int attachment, int generation, DateTime day,
        List<ProcurementPreviewRow> rows, CellWriteBaseline? baseline)
    {
        public string BaseRevision { get; } = revision;
        public string WriteRevision { get; set; } = revision;
        public CellWriteBaseline? WriteBaseline { get; set; } = baseline;
        public CellWriteBaseline? CommittedBaseline { get; set; }
        public int Attachment { get; } = attachment;
        public int Generation { get; } = generation;
        public DateTime Day { get; } = day;
        public List<ProcurementPreviewRow> Rows { get; } = rows;
        public List<QueuedBuyEdit> Edits { get; } = new();
        public int Confirmed { get; set; }
        public int Processed { get; set; }
        public Dictionary<int, string> Rejected { get; } = new();
        public HashSet<long> ConflictedRows { get; } = new();
        public string? IsolatedFailure { get; set; }
        public bool ForceFullReadback { get; set; }
        public bool Reconciling { get; set; }
        public string? PreviewError { get; set; }
        public string? UnfinishedInput { get; set; }
        public Window? Owner { get; set; }
    }

    private BuyCellSession? _buyCellSession;
    private FrameworkElement? _buyEditorElement;
    private bool BuyQueueContextCurrent(BuyCellSession session) =>
        LegacyBuyAdmissionCurrent && ReferenceEquals(_buyCellSession, session) && IsLoaded && !_needsReloadAfterAttach &&
        session.Attachment == _attachmentGeneration && session.Generation == _reloadGeneration &&
        session.Day == DateTime.Today && _snapshotDay == session.Day && _snapshotCanWrite &&
        ReferenceEquals(session.Rows, _allRows) && _revision == session.BaseRevision;

    private bool CanEditQueuedBuyCells => _buyCellSession is { Reconciling: false, PreviewError: null, IsolatedFailure: null } session &&
        IsVisible && IsEnabled && BuyQueueContextCurrent(session);

    private bool TryEnqueueBuyCell(ProcurementPreviewRow row, SqlServerProcurement.InlineChange change)
    {
        var existing = _buyCellSession;
        if (!(CanStartOperation || CanEditQueuedBuyCells) || row.SnapshotRow is not { } raw ||
            !CurrentBuyingRow(row)) return false;
        var session = existing ?? new BuyCellSession(_revision, _attachmentGeneration, _reloadGeneration, _snapshotDay, _allRows,
            BuyBaselineAt(_revision));
        if (session.Edits.Count >= 10000)
        {
            SetStatus("Очередь заполнена. Завершите сверку закупок.");
            return false;
        }
        ProcurementPreviewRow preview;
        try
        {
            var projected = SqlServerProcurement.PreviewInlineChange(raw, change, session.Day);
            preview = BuildBuyPreview(projected, row.RowNumber, row.GroupNumber, row.OriginalIndex);
        }
        catch (Exception ex) { SetStatus("Неверная правка: " + ex.Message); return false; }

        if (existing is null)
        {
            _buyCellSession = session;
            _batchBusy = true;
            _buySnapshotMayReuse = false;
            CancelBuyFilter();
            CancelMovementHistory();
            UpdateHistoryButtons();
            if (ProcurementSupplierButton is not null) ProcurementSupplierButton.IsEnabled = false;
            if (ProcurementStatusButton is not null) ProcurementStatusButton.IsEnabled = false;
            if (SaveDetailButton is not null) SaveDetailButton.IsEnabled = false;
            session.Owner = Window.GetWindow(this);
            if (session.Owner is not null) session.Owner.Closing += BuyQueueClosing;
        }
        session.Edits.Add(new(change, row.BuyName));
        if (existing is null) _ = DrainBuyCellsAsync(session);
        try
        {
            row.ApplyInlinePreview(preview);
            // Keep the existing row object/group membership until final readback.
            _publishedBuyFilter = null;
            _categoryRefreshPending = true;
            SetStatus("Фоновая запись…");
        }
        catch (Exception ex)
        {
            session.PreviewError = ex.Message;
            SetStatus("Ошибка предварительного отображения: " + ex.Message);
        }
        return true;
    }

    private void BuyQueueClosing(object? sender, CancelEventArgs e)
    {
        if (_buyCellSession is null) return;
        e.Cancel = true;
        SetStatus("Завершите ввод и дождитесь сверки перед закрытием.");
    }

    private void CaptureUnfinishedBuyEditor()
    {
        if ((_buyCellSession is null && _scopedBuyInlineEditorAfter is null) ||
            _buyEditSnapshot is not { } original) return;
        var value = _buyEditorElement switch
        {
            TextBox box => box.Text,
            ComboBox combo => combo.SelectedValue?.ToString(),
            ContentPresenter presenter => FindVisualChild<ComboBox>(presenter)?.SelectedValue?.ToString()
                ?? FindVisualChild<TextBox>(presenter)?.Text,
            _ => null
        };
        if (value is null) return;
        var input = $"{original.Row.PositionId} · {original.Row.BuyName} · {original.Column.Header}: {value}";
        if (_buyCellSession is { } session) session.UnfinishedInput = input;
        else QueueScopedBuyRecovery(input, "Редактор закрыт до отправки второй правки.");
    }

    private void QueueScopedBuyRecovery(string input, string reason)
    {
        var owner = Window.GetWindow(this);
        var text = $"Договор ID {_contractId}\nВторая правка не отправлена. {reason}\n" +
            $"Сверьте данные перед повторным вводом.\n\n{input}";
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => ShowBuyRecoveryText(owner, text)));
    }

    private async Task DrainBuyCellsAsync(BuyCellSession session)
    {
        string? failure = null;
        bool unknown = false;
        var undo = MainWindow.GetSummaryRoundTripUndo(_connectionString);
        void RejectIsolated(QueuedBuyEdit edit, string error)
        {
            session.Rejected.Add(session.Processed++, error);
            session.ConflictedRows.Add(edit.Change.PositionId);
            session.IsolatedFailure ??= error;
            session.ForceFullReadback = true;
            SetStatus("Часть правок отклонена. Сохраняются независимые правки…");
        }
        try
        {
            // Unwind the WPF commit without delaying the first SQL write.
            await Task.Yield();
            while (true)
            {
                if (!BuyQueueContextCurrent(session))
                    throw new InvalidOperationException("Контекст закупок изменился.");
                if (session.PreviewError is { } previewError)
                    throw new InvalidOperationException(previewError);
                if (session.Processed < session.Edits.Count)
                {
                    var edit = session.Edits[session.Processed];
                    var revision = session.WriteRevision;
                    var baseline = session.WriteBaseline;
                    var afterConflict = session.IsolatedFailure is not null;
                    var direct = CellWriteBaseline.SupportsProcurementInline(edit.Change.Field);
                    if (afterConflict && (!direct || baseline is null))
                        throw new InvalidOperationException("Связанные правки требуют сверки.");
                    if (afterConflict && session.ConflictedRows.Contains(edit.Change.PositionId))
                    {
                        RejectIsolated(edit, "Правка не отправлена: эта строка уже имеет конфликт.");
                        continue;
                    }
                    // Share the estimate's existing per-document writer gate.
                    // SQL and receipt creation remain on the worker; no COMMIT
                    // is cancelled if the pane is hidden during the write.
                    var gate = ContractSqlWriteLock.For(_connectionString, _contractId);
                    await gate.WaitAsync();
                    try
                    {
                        if (!BuyQueueContextCurrent(session))
                            throw new InvalidOperationException("Контекст закупок изменился до записи.");
                        unknown = true;
                        var saved = await Task.Run(() => SqlServerProcurement.SaveInlineChange(
                            _connectionString, _contractId, edit.Change, revision, baseline, afterConflict));
                        unknown = false;
                        if (!saved.Saved)
                        {
                            var error = saved.Error ?? "SQL отклонил правку.";
                            if (direct && saved.IsolatedCellConflict)
                            {
                                RejectIsolated(edit, error);
                                continue;
                            }
                            throw new InvalidOperationException(error);
                        }
                        session.Processed++;
                        session.Confirmed++;
                        session.WriteRevision = saved.Revision;
                        session.WriteBaseline = saved.CellBaseline;
                        session.CommittedBaseline = saved.CommittedDocumentBaseline;
                        session.ForceFullReadback |= saved.MergedConcurrentChanges;
                        // Use only actual transaction receipts. Other database
                        // sessions must never enter this application's history.
                        if (saved.CellBefore is { } before && saved.CellAfter is { } after &&
                            undo is not null && ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(_connectionString)))
                            await Task.Run(() =>
                            {
                                if (SqlServerProcurement.IsExistingInlineReceipt(edit.Change, before, after))
                                    undo.RecordChange(_contractId, before, after);
                                else if (!before.Equals(after))
                                    undo.ReconcilePublishedDocument(_contractId, saved.CommittedDocumentBaseline);
                            });
                    }
                    catch
                    {
                        if (unknown && undo is not null &&
                            ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(_connectionString)))
                            undo.Forget(_contractId);
                        throw;
                    }
                    finally { gate.Release(); }
                    SetStatus("Фоновая запись…");
                    continue;
                }

                // Reuse the failure path to capture the unfinished editor
                // and perform a full authoritative reload, without replay.
                if (session.IsolatedFailure is { } isolatedFailure)
                    throw new InvalidOperationException(isolatedFailure);
                if (!BuyQueueContextCurrent(session))
                    throw new InvalidOperationException("Контекст закупок изменился.");
                if (session.Processed < session.Edits.Count || session.PreviewError is not null)
                    continue;
                if (_buyEditSnapshot is not null || GridEditInteraction.EditingCellContent(BuyGrid) is not null)
                {
                    SetStatus("Записи подтверждены. Завершите текущую ячейку для сверки.");
                    await Task.Delay(180); // only while an editor actually blocks publication
                    continue;
                }
                if ((BuyGrid.ItemsSource is ListCollectionView { IsEditingItem: true } &&
                    !BuyGrid.CommitEdit(DataGridEditingUnit.Row, true)) ||
                    GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
                {
                    SetStatus("Завершите редактирование строки для сверки.");
                    await Task.Delay(180); // validation blocks row commit; do not spin
                    continue;
                }
                if (session.Processed < session.Edits.Count || _buyEditSnapshot is not null)
                    continue;
                var checkpoint = session.Processed;
                var ids = session.Edits.Select(edit => edit.Change.PositionId).Distinct().ToArray();
                var checkpointRevision = session.WriteRevision;

                // Ordinary sparse readback is a checkpoint, not a blocking edit
                // phase. Do not write newer edits until this read returns; they
                // are still accepted locally and retain FIFO order.
                bool CheckpointCurrent() => BuyQueueContextCurrent(session) &&
                    session.PreviewError is null &&
                    session.Processed == checkpoint && session.Edits.Count == checkpoint &&
                    _buyEditSnapshot is null && !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid) &&
                    BuyGrid.ItemsSource is ListCollectionView { IsEditingItem: false };

                bool PermitPublication()
                {
                    if (!CheckpointCurrent()) return false;
                    // From here publication is synchronous on the Dispatcher.
                    session.Reconciling = true;
                    return true;
                }

                bool published = false;
                try
                {
                    SetStatus("Сверка… можно продолжать ввод");
                    // A merged receipt may include a colleague's other rows.
                    // Never publish just our delta and bless the full baseline.
                    if (!session.ForceFullReadback)
                        published = await TryPatchCommittedBuyRowsAsync(ids, checkpointRevision, PermitPublication,
                            session.CommittedBaseline);
                }
                catch (Exception)
                {
                    // A read/presentation error must never retry a confirmed write.
                    // If publication already began, the only safe fallback is a
                    // full authoritative snapshot.
                }
                if (published) break;
                if (!session.Reconciling)
                {
                    if (!BuyQueueContextCurrent(session))
                        throw new InvalidOperationException("Контекст закупок изменился во время сверки.");
                    if (session.PreviewError is { } checkpointError)
                        throw new InvalidOperationException(checkpointError);
                    if (!CheckpointCurrent())
                        continue; // newer edits/editor: discard the stale readback
                }

                // Structural mismatch, oversized delta or conflicting revision:
                // block inline input only for the full, authoritative reload.
                session.Reconciling = true;
                _revision = "";
                SetStatus("Полная сверка закупок…");
                await RefreshCommittedBuyRowsAsync(ids, session.WriteRevision, forceFull: true);
                break;
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            session.Reconciling = true;
            CaptureUnfinishedBuyEditor();
            if (IsLoaded && session.Attachment == _attachmentGeneration)
            {
                try
                {
                    BuyGrid.CancelEdit(DataGridEditingUnit.Cell);
                    BuyGrid.CancelEdit(DataGridEditingUnit.Row);
                }
                catch (Exception cancel)
                {
                    failure += " · Редактор: " + cancel.Message;
                }
                finally
                {
                    _buyEditSnapshot = null;
                    _buyEditorElement = null;
                }
            }
            _revision = "";
            _buySnapshotMayReuse = false;
            _needsReloadAfterAttach = true;
            if (IsLoaded && session.Attachment == _attachmentGeneration)
            {
                try { await ReloadAsync(preserveStatus: true, requiredReadback: true); }
                catch (Exception reload) { failure += " · Сверка: " + reload.Message; }
            }
        }
        finally
        {
            if (session.Owner is not null) session.Owner.Closing -= BuyQueueClosing;
            if (ReferenceEquals(_buyCellSession, session))
            {
                _buyCellSession = null;
                _batchBusy = false;
            }
        }
        if (IsLoaded)
        {
            try
            {
                UpdateHistoryButtons();
                PublishBuySelection();
                if (_needsReloadAfterAttach && IsVisible) ResumeVisibleBuyReads();
                else if (_categoryRefreshPending && IsVisible) RequestBuyFilter();
            }
            catch (Exception presentation)
            {
                _revision = "";
                _needsReloadAfterAttach = true;
                failure = (failure is null ? "Записи подтверждены, ошибка отображения" : failure) + " · " + presentation.Message;
            }
        }
        if (failure is null)
        {
            SetStatus($"Закупки сохранены · {session.Confirmed} правок");
            return;
        }
        SetStatus("Очередь закупок остановлена: " + failure);
        if (session.Rejected.Count > 0 || session.Processed < session.Edits.Count || session.UnfinishedInput is not null)
            ShowBuyQueueRecovery(session, failure, unknown);
    }

    private void ShowBuyQueueRecovery(BuyCellSession session, string failure, bool unknown)
    {
        var text = $"Договор ID {_contractId}\n{failure}\nСравните с серверными данными перед повторным вводом.\n" +
            (unknown ? "Запись, отмеченная неизвестным исходом, могла сохраниться.\n" : "") +
            string.Join("\n", session.Edits.Select((edit, index) => (edit, index))
                .Where(x => x.index >= session.Processed || session.Rejected.ContainsKey(x.index))
                .Select(x => $"{x.edit.Change.PositionId} · {x.edit.Label} · {x.edit.Change.Field}: {x.edit.Change.Input}" +
                    (session.Rejected.TryGetValue(x.index, out var reason) ? " · " + reason :
                        unknown && x.index == session.Processed ? " · Исход записи неизвестен" : " · Не отправлена"))) +
            (session.UnfinishedInput is { } input ? "\nНезавершённая ячейка: " + input : "");
        ShowBuyRecoveryText(session.Owner, text);
    }

    private static void ShowBuyRecoveryText(Window? owner, string text)
    {
        var dialog = new Window
        {
            Title = "Закупки — неподтверждённый ввод", Width = 700, Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false
        };
        if (owner is { IsLoaded: true }) dialog.Owner = owner;
        var panel = new DockPanel { Margin = LayoutSpacing.Get("LayoutSmallPickerInset") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var copy = new Button { Content = "Копировать", Padding = LayoutSpacing.Get("LayoutRecoveryActionPadding") };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException)
            { MessageBox.Show(dialog, "Буфер обмена занят, повторите копирование."); }
        };
        var close = new Button { Content = "Закрыть", IsCancel = true, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap"), Padding = LayoutSpacing.Get("LayoutRecoveryActionPadding") };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = panel;
        dialog.ShowDialog();
    }
}
