using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private enum QueueQuantityResult { Accepted, Rejected, Fallback }
    private sealed record QueuedQuantity(long PositionId, decimal Qty, string Formula,
        bool AllowOver, string Input, string Label, ActChargeKind? Charge = null);
    private sealed class QuantitySession(ActCommandTarget target, SqlServerActs.ActSheetData sheet,
        SqlServerActs.ActDetails details)
    {
        public ActCommandTarget Target { get; } = target;
        public KsQuantityPreview Preview { get; } = new(sheet);
        public SqlServerActs.ActDetails PreviewDetails { get; set; } = details;
        public string? ChargeWarning { get; set; }
        public List<QueuedQuantity> Edits { get; } = new();
        public int Confirmed { get; set; }
        public bool Reconciling { get; set; }
        public TaskCompletionSource? PlanningEnded { get; set; }
        public bool Planning => PlanningEnded is not null;
        public string? PresentationFailure { get; set; }
        public Window? Owner { get; set; }
        public Dictionary<long, KsRowVm>? PositionRows { get; set; }
        public bool TotalsPending { get; set; }
    }
    private QuantitySession? _quantitySession;
    private bool CanEditQueuedQuantity => _quantitySession is { Reconciling: false, Planning: false, PresentationFailure: null } session &&
        !_signingAct && !_loadingAct && !_loadFailed && !_building && !_signed && !_contractLocked &&
        !string.IsNullOrEmpty(_revision) && QuantityTargetCurrent(session);

    private bool QuantityTargetCurrent(QuantitySession session) =>
        ReferenceEquals(_quantitySession, session) && IsLoaded &&
        _connectionString == session.Target.ConnectionString && _contractId == session.Target.ContractId &&
        _actId == session.Target.ActId &&
        KsReadRevisionPolicy.IsSameGeneration(session.Target.ReadGeneration, session.Target.AttachmentGeneration,
            _actLoadGeneration, _exportAttachmentGeneration);

    private void QuantityQueueClosing(object? sender, CancelEventArgs e)
    {
        if (_quantitySession is null) return;
        e.Cancel = true;
        SetStatus("Завершите ввод и дождитесь сверки КС-2 перед закрытием.", true);
    }

    private QueueQuantityResult TryQueueQuantity(KsRowVm row, TextBox editor,
        ActQuantityInput.Parsed input, int step)
    {
        var existing = _quantitySession;
        if (existing is not null && !CanEditQueuedQuantity) return QueueQuantityResult.Rejected;
        var target = existing?.Target ?? CaptureActCommand();
        if (target is null || _sheet is null || _details is null) return QueueQuantityResult.Rejected;
        var session = existing ?? new QuantitySession(target, _sheet, _details);
        if (session.Edits.Count >= 10000)
        {
            SetStatus("Очередь КС-2 заполнена. Завершите сверку.", true);
            return QueueQuantityResult.Rejected;
        }
        KsQuantityPreview.Plan plan;
        try { plan = session.Preview.Prepare(row.PositionId, input.Quantity, input.Formula); }
        catch (Exception ex) { SetStatus(ex.Message, true); return QueueQuantityResult.Rejected; }
        if (plan.RequiresLegacy)
        {
            if (existing is null) return QueueQuantityResult.Fallback;
            SetStatus("Для удаления или добавления доппозиции дождитесь сверки. Esc — завершить ввод.", true);
            return QueueQuantityResult.Rejected;
        }
        var allowOver = plan.Over.Count > 0;
        if (allowOver)
        {
            var planning=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.PlanningEnded=planning;
            bool accepted;
            try
            {
                accepted = Confirm("Больше, чем по смете",
                    "Превышение остатка в позициях:\n" +
                    string.Join("\n", plan.Over.Take(10).Select(p =>
                        p.Name + " · доступно " + Qty(Math.Max(0m, p.QtyByKp - p.ClosedByOthers)))) +
                    "\nПродолжить?");
            }
            finally { session.PlanningEnded=null; planning.TrySetResult(); }
            if (!accepted) return QueueQuantityResult.Rejected;
            if (existing is not null ? !CanEditQueuedQuantity :
                !IsCurrentActCommand(session.Target)) return QueueQuantityResult.Rejected;
        }
        var order = step == 0 ? Array.Empty<long>() : VisiblePositionOrder();
        var raw = editor.Text;
        if (existing is null) BeginQuantitySession(session);
        session.Edits.Add(new(row.PositionId, input.Quantity, input.Formula, allowOver, raw, row.Name));
        if (existing is null) _ = DrainQuantityQueueAsync(session);
        try
        {
            session.Preview.Apply(plan);
            DetachQuantityEditor();
            PublishQuantityPreview(plan.Rows);
            // Keep WPF's subsequent binding commit from replacing the numeric display
            // with the expression; the original expression is retained in NowRaw.
            editor.Text = row.Now;
        }
        catch (Exception ex)
        {
            // The drain owns recovery even if local presentation fails before sending SQL.
            session.PresentationFailure = ex.Message;
            DetachQuantityEditor();
            SetStatus("Ошибка предварительного пересчёта: " + ex.Message, true);
            return QueueQuantityResult.Accepted;
        }
        if (step != 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (QuantityTargetCurrent(session) && CanEditQueuedQuantity)
                    StepRow(row.PositionId, step, order, queued: true);
            }));
        SetStatus($"Сохранение КС-2… {session.Edits.Count - session.Confirmed} правок");
        return QueueQuantityResult.Accepted;
    }

    private void PublishQuantityPreview(IReadOnlyList<SqlServerActs.ActSheetRow> changes)
    {
        var session = _quantitySession!;
        if (_rows is not null)
        {
            var index = session.PositionRows ??= _rows.Where(r => !r.IsSection)
                .ToDictionary(r => r.PositionId);
            foreach (var p in changes)
            {
                if (!index.TryGetValue(p.PositionId, out var vm)) continue;
                var projected = MakeQuantityPreviewRow(p);
                vm.Now = projected.Now;
                vm.NowValue = projected.NowValue;
                vm.NowRaw = projected.NowRaw;
                vm.NowToolTip = projected.NowToolTip;
                vm.Left = projected.Left;
                vm.LeftRaw = projected.LeftRaw;
                vm.InAct = projected.InAct;
                vm.Price = projected.Price;
                vm.Amount = projected.Amount;
                vm.AmountRaw = projected.AmountRaw;
                RefreshActSameGroupQuantity(vm);
                vm.Warn = projected.Warn;
                vm.OverLeft = projected.OverLeft;
            }
        }
        UpdateSelectionQty();
        ScheduleQuantityTotals(session);
    }

    private void BeginQuantitySession(QuantitySession session)
    {
        _quantitySession = session;
        _inSave = true;
        session.Owner = Window.GetWindow(this);
        if (session.Owner is not null) session.Owner.Closing += QuantityQueueClosing;
    }

    private void ScheduleQuantityTotals(QuantitySession session)
    {
        // Keep the cell update synchronous, but never scan/project the whole
        // act or recalculate section totals on the keyboard commit path.
        // Retain the last visible total until the worker has a new estimate.
        TotalValue.ToolTip = null;
        TotalTaxLine.Text = "Предварительно · пересчёт…";
        TotLine.Text = "Итоги на сверке…";
        if (!session.TotalsPending) _ = UpdateQuantityTotalsAsync(session);
    }

    private async Task UpdateQuantityTotalsAsync(QuantitySession session)
    {
        session.TotalsPending = true;
        try
        {
            while (QuantityTargetCurrent(session) && !session.Reconciling)
            {
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                if (!QuantityTargetCurrent(session) || session.Reconciling ||
                    session.PresentationFailure is not null) return;
                // Snapshot on the dispatcher: the mutable preview is owned by
                // the edit session. Only detached data reaches the worker.
                var version = session.Edits.Count;
                var snapshot = session.Preview.Snapshot();
                var details = session.PreviewDetails;
                if (Current is not { } current) return;
                var positional = _isPosSmr;
                var roundRows = _roundRows;
                var (sections, amounts) = await Task.Run(() =>
                {
                    var projection = ProjectActSections(snapshot, details, positional, roundRows)
                        .ToDictionary(section => section.SystemId);
                    var financial = KsQuantityPreview.FinancialAmounts(snapshot, details, current);
                    return (projection, financial);
                });
                if (!QuantityTargetCurrent(session) || session.Reconciling ||
                    session.PresentationFailure is not null) return;
                if (version != session.Edits.Count) continue;
                if (_rows is not null)
                    foreach (var vm in _rows.Where(r => r.IsSection))
                        if (sections.TryGetValue(vm.SystemId, out var section))
                        {
                            vm.Name = section.Name;
                            vm.InAct = section.InAct;
                            vm.Amount = SectionAmountText(section);
                        }
                ShowProvisionalTotals(amounts,positional);
                return;
            }
        }
        catch (Exception)
        {
            // A preliminary display is optional; the independent SQL writer
            // and mandatory authoritative readback still own correctness.
            if (QuantityTargetCurrent(session) && !session.Reconciling)
            {
                MatValue.Text = "Сверка…";
                TotalValue.Text = "Сверка…";
                TotalTaxLine.Text = "Ожидание подтверждения SQL";
                TotLine.Text = "Предварительные итоги недоступны · Ожидание сверки";
            }
        }
        finally { session.TotalsPending = false; }
    }

    private void ShowProvisionalTotals(KsFinancialPolicy.Amounts amounts,bool positional)
    {
        TotalValue.ToolTip = null;
        MatValue.Text = Money.Format(amounts.Materials);
        if (positional && !SmrInput.IsKeyboardFocusWithin)
            SmrInput.Text = Money.Format(amounts.Smr);
        TotalValue.Text = Money.Format(amounts.Gross);
        TotalTaxLine.Text = "Предварительно · НДС " + Money.Format(amounts.Vat);
        TotLine.Text = "Предварительно: материалы " + MatValue.Text +
            " · СМР " + Money.Format(amounts.Smr) + " · Итого " + TotalValue.Text + " · сверка…";
    }

    private KsRowVm MakeQuantityPreviewRow(SqlServerActs.ActSheetRow p)
    {
        var shown = ActQuantityFormulas.Display(p.LineFormula ?? "", RefNumbers());
        var left = p.OutOfKp ? 0m : p.QtyByKp - p.ClosedByOthers - p.LineQty;
        var inAct = p.LineId.HasValue;
        var now = p.LineQty != 0m || shown.Length > 0 ? Qty(p.LineQty) : "";
        var amount = inAct ? LineAmount(p.LineQty, p.LinePrice) : 0m;
        return new KsRowVm
        {
            Now = now, NowValue = p.LineQty,
            NowRaw = shown.Length > 0 ? shown : KsQuantityDisplay.Editor(p.LineQty, now.Length != 0),
            NowToolTip = shown, Left = p.OutOfKp ? "" : Math.Abs(left) > 0.000000001m ? Qty(left) : "—",
            LeftRaw = left, InAct = inAct,
            Price = Money.Format(inAct ? p.LinePrice : p.Price),
            Amount = inAct ? Money.Format(amount) : "",
            AmountRaw = amount,
            Warn = p.TrackIssues && p.ClosedByOthers + p.LineQty - p.Issued > 0.000001m,
            OverLeft = left < -0.000000001m,
        };
    }

    private async Task DrainQuantityQueueAsync(QuantitySession session)
    {
        string? failure = null;
        bool unknown = false;
        try
        {
            // Let WPF finish the current commit; coalesce rapid typing into one session.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            while (true)
            {
                if (!QuantityTargetCurrent(session))
                    throw new InvalidOperationException("Акт изменился или закрыт.");
                if (session.PlanningEnded is { } planning) { await planning.Task; continue; }
                if (session.PresentationFailure is { } presentationFailure)
                    throw new InvalidOperationException(presentationFailure);
                if (session.Confirmed < session.Edits.Count)
                {
                    var edit = session.Edits[session.Confirmed];
                    var revision = _revision;
                    if (edit.Charge is { } charge)
                    {
                        var chargeBaseline = ActBaselineAt(revision);
                        unknown = true;
                        var chargeSaved = await RunActWriteAsync(() =>
                            SaveQueuedCharge(session.Target, revision, charge, edit.Qty, chargeBaseline));
                        unknown = false;
                        if (!chargeSaved.Saved) throw new InvalidOperationException(chargeSaved.Error ?? "Запись суммы отклонена.");
                        session.Confirmed++;
                        if (!QuantityTargetCurrent(session))
                            throw new InvalidOperationException("Контекст акта изменился после записи.");
                        _revision = chargeSaved.Revision;
                        RememberActWriteReceipt(chargeSaved);
                        continue;
                    }
                    var following = session.Edits.Skip(session.Confirmed + 1)
                        .TakeWhile(next => next.Charge is null)
                        .Take(SqlServerActs.QuantityWriteBatchLimit - 1)
                        .Select(next => new SqlServerActs.ActQuantityEdit(next.PositionId, next.Qty, next.Formula, next.AllowOver))
                        .ToArray();
                    var baseline = ActBaselineAt(revision);
                    unknown = true;
                    var saved = await RunActWriteAsync(() => SqlServerActs.SetQtyWithFormula(
                        session.Target.ConnectionString, session.Target.ActId, edit.PositionId, edit.Qty,
                        edit.Formula, revision, edit.AllowOver, session.Target.ContractId, following, baseline));
                    unknown = false;
                    if (!saved.Saved) throw new InvalidOperationException(saved.Error ?? "Запись отклонена.");
                    session.Confirmed += 1 + following.Length;
                    if (!QuantityTargetCurrent(session))
                        throw new InvalidOperationException("Контекст акта изменился после записи.");
                    _revision = saved.Revision;
                    RememberActWriteReceipt(saved);
                    continue;
                }
                // An idle queue may reconcile immediately. Wait only while an
                // actual editor or modal confirmation prevents publication.
                if (session.Confirmed < session.Edits.Count) continue;
                if (session.Planning || _qtyEditor is not null || ChargeEditorActive() ||
                    System.Windows.Data.CollectionViewSource.GetDefaultView(ActGrid.ItemsSource) is IEditableCollectionView { IsEditingItem: true })
                {
                    await Task.Delay(180); // blocked editor; no busy-spin
                    continue;
                }
                if (session.PresentationFailure is { } finalPresentationFailure)
                    throw new InvalidOperationException(finalPresentationFailure);
                if (!QuantityTargetCurrent(session))
                    throw new InvalidOperationException("Контекст акта изменился.");
                var confirmedCount = session.Confirmed;
                var preview = session.Preview.Snapshot();
                // A slow readback must not block typing. Publish only if the
                // user has not started another edit while SQL was reading.
                var publishing = false;
                if (!await RefreshChangedRowsAsync(session.Edits[^1].PositionId, preview, () =>
                {
                    if (!QuantityTargetCurrent(session) || session.Edits.Count != confirmedCount ||
                        session.Planning || session.PresentationFailure is not null || _qtyEditor is not null || ChargeEditorActive() ||
                        System.Windows.Data.CollectionViewSource.GetDefaultView(ActGrid.ItemsSource) is IEditableCollectionView { IsEditingItem: true })
                        return false;
                    session.Reconciling = true;
                    publishing = true;
                    return true;
                }))
                    throw new InvalidOperationException("Не удалось сверить акт после записи.");
                if (!publishing) continue;
                SetStatus(session.ChargeWarning ?? $"КС-2 сохранена · {session.Confirmed} правок",
                    session.ChargeWarning is not null);
                break;
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            session.Reconciling = true;
            if (QuantityTargetCurrent(session))
            {
                // Capture an active, not-yet-committed editor too.
                if (_qtyEditor is { } active && ActGrid.CurrentCell.Item is KsRowVm row)
                    session.Edits.Add(new(row.PositionId, 0m, "", false, active.Text, row.Name));
                CaptureActiveChargeForRecovery(session);
                ActGrid.CancelEdit(DataGridEditingUnit.Cell);
                ActGrid.CancelEdit(DataGridEditingUnit.Row);
                DetachQuantityEditor();
                _revision = "";
                _actsRevision = "";
            }
        }
        finally
        {
            if (session.Owner is not null) session.Owner.Closing -= QuantityQueueClosing;
            if (ReferenceEquals(_quantitySession, session))
            {
                _quantitySession = null;
                _inSave = false;
            }
        }
        if (failure is null) return;
        // Never retry an uncertain SQL commit. Read the actual server state first.
        if (IsLoaded && _contractId == session.Target.ContractId && _actId == session.Target.ActId &&
            _connectionString == session.Target.ConnectionString)
            await ReloadAsync(session.Target.ActId, reuseList: false, requiredReadback: true);
        SetStatus("Очередь КС-2 остановлена: " + failure, true);
        if (session.Confirmed < session.Edits.Count)
            ShowQuantityRecovery(session, failure, unknown);
    }

    private void RefreshQuantityFilterIfNeeded()
    {
        if (_rows is null) return;
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(ActGrid.ItemsSource);
        if (view is null) return;
        if (RefreshActSameGroupAfterQuantity()) return;
        if (!CaptureActFilter().Active)
        {
            // All may have been selected while the quantity write was busy.
            // Its confirmed readback is now a safe place to drop an old filter.
            if (view.Filter is not null) PreserveQuantityViewport(() => view.Filter = null);
            return;
        }
        var filter = BuildActRowFilter();
        var visible = ActGrid.Items.OfType<KsRowVm>().ToHashSet();
        if (_rows.Any(row => filter(row) != visible.Contains(row)))
            PreserveQuantityViewport(() => view.Filter = filter);
    }

    // Only structural or actual filter membership changes need a collection
    // reset. Restore surviving cells by stable ID, never by row index.
    private void PreserveQuantityViewport(Action refresh)
    {
        static long Identity(KsRowVm row) => row.IsSection ? -row.SystemId : row.PositionId;
        var state = GridSelectionScope.CaptureState<KsRowVm>(ActGrid, Identity);
        var viewport = GridViewportOffsets.Capture(ActGrid);
        var generation = _actLoadGeneration;
        var sheet = _sheet;
        var key = new ViewportKey(_connectionString, _contractId, _actId);
        var filterState = CaptureActFilter();
        var visible = ActGrid.IsVisible;
        refresh();
        var source = _rows;
        bool CurrentView() => IsLoaded && generation == _actLoadGeneration &&
            _connectionString == key.Connection && _contractId == key.Document && _actId == key.Act &&
            ReferenceEquals(_sheet, sheet) && source is not null && ReferenceEquals(_rows, source) &&
            ReferenceEquals(ActGrid.ItemsSource, source) && ActGrid.IsVisible == visible &&
            CaptureActFilter() == filterState &&
            !GridEditInteraction.HasPendingEdit(ActGrid) && GridEditInteraction.EditingCellContent(ActGrid) is null;
        if (!CurrentView()) return;
        GridSelectionScope.RestoreKeyedCellsAndCurrent(ActGrid, ActGrid.Items.OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row)),
            state.Cells.Where(cell => cell.Id != 0).ToArray(), Identity,
            state.CurrentId is { } id && id != 0 && state.Column is { } column ? (id, column) : null,
            currentFirst: true, isCurrent: CurrentView);
        if (CurrentView()) viewport?.Restore(ActGrid, CurrentView);
    }

    private void ShowQuantityRecovery(QuantitySession session, string failure, bool unknown)
    {
        var text = $"Договор ID {session.Target.ContractId}, КС-2 ID {session.Target.ActId}\n" +
            failure + "\nСравните с серверными данными перед повторным вводом.\n" +
            (unknown ? "Последний отправленный пакет мог быть применён сервером.\n" : "") +
            string.Join("\n", session.Edits.Skip(session.Confirmed)
                .Select(e => e.Charge is null ? $"{e.PositionId} · {e.Label}: {e.Input}" : $"{e.Label}: {e.Input}"));
        ShowActRecoveryText(text);
    }

    private void ShowActRecoveryText(string text)
    {
        var dialog = new Window
        {
            Title = "КС-2 — неподтверждённый ввод", Width = 700, Height = 400,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false
        };
        if (Window.GetWindow(this) is { IsLoaded: true } owner) dialog.Owner = owner;
        var panel = new DockPanel { Margin = LayoutSpacing.Get("LayoutSmallPickerInset") };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutCompactFooterGap") };
        var copy = new Button { Content = "Копировать", Padding = LayoutSpacing.Get("LayoutRecoveryActionPadding") };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(dialog, "Буфер обмена занят, повторите копирование.", "КС-2");
            }
        };
        var close = new Button { Content = "Закрыть", IsCancel = true, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap"),
            Padding = LayoutSpacing.Get("LayoutRecoveryActionPadding") };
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
