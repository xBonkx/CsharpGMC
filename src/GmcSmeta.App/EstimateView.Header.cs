using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Шапка и действия документа (kp_editor.py): кнопка «Изменить» (свойства), фаза подготовки КП,
/// «Скопировать расценки», «Сохранить в Excel / PDF», блокировка и правка итоговых карточек.
/// </summary>
public partial class EstimateView
{

    private void TitleText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || !EditTitleButton.IsEnabled) return;
        e.Handled = true;
        EditTitle_Click(EditTitleButton, e);
    }

    private async void EditTitle_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null)
        {
            if (_estimate is { } owned)
            {
                if (_doc.IsStage) await RenameScopedChildKpAsync(owned);
                else await EditScopedContractHeaderAsync(owned);
            }
            else ShowScopedHeaderIssue("Смета ещё загружается. Откройте реквизиты после появления строк.");
            return;
        }
        if (_estimate is not { } snapshot || !CanChangeHeader(snapshot, _serverRevision, false))
        {
            SetStatus("Документ заблокирован, изменился или занят сохранением.", true);
            return;
        }
        if (_doc.IsStage)
        {
            await RenameChildKpAsync(snapshot, _serverRevision);
            return;
        }
        if (Window.GetWindow(this) is MainWindow main)
            main.OpenContractProperties(_doc, _publishedEstimateRevision);
    }

    private bool _stageRenameOpening;

    private async Task RenameChildKpAsync(EstimateDocument snapshot, string revision)
    {
        var document = _doc;
        if (_stageRenameOpening || document.StageRest || document.StageOf is not int fullId ||
            !CanChangeHeader(snapshot, revision, false)) return;
        _stageRenameOpening = true;
        try
        {
            // Read the actual parent name and stage signature at the same
            // revision. Never strip a guessed prefix or edit the parent's name.
            var (parent, stage) = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(_sqlConnectionString);
                if (SqlServerDatabase.Revision(conn) != revision)
                    throw new InvalidOperationException("Смета изменилась. Обновите документ.");
                var parent = Workspace.ReadDocumentMetadata(conn, fullId);
                var stage = SqlServerStages.StagesOf(conn, fullId)
                    .SingleOrDefault(item => item.Id == document.Id);
                if (SqlServerDatabase.Revision(conn) != revision)
                    throw new InvalidOperationException("Смета изменилась. Обновите документ.");
                return (parent, stage);
            });
            if (!ReferenceEquals(document, _doc) || !CanChangeHeader(snapshot, revision, false))
            {
                SetStatus("Документ изменился. Повторите переименование.", true);
                return;
            }
            if (parent is null || stage is null || parent.ObjectId != document.ObjectId)
                throw new InvalidOperationException("Родительское КП или этап больше не найдены.");
            var denial = StageMutationPolicy.Denial(fullId,
                new StageMutationPolicy.State(document.StageOf, stage.Rest, stage.Locked, stage.StageSum,
                    parent.Locked, parent.Kind, parent.StageOf), StageMutationPolicy.Operation.Rename);
            if (denial is not null) throw new InvalidOperationException(denial);

            var name = StageMutationPolicy.EditableName(parent.Name, stage.Name);
            if (PromptChildKpName(name) is not { } newName) return;
            if (StageMutationPolicy.ComposeName(parent.Name, newName).Length > 255)
                throw new InvalidOperationException("Название этапа вместе с названием полного КП не должно превышать 255 символов.");
            if (!ReferenceEquals(document, _doc)) return;
            await SaveHeaderMutationAsync(snapshot, revision, false, () =>
            {
                SqlServerStages.RenameStage(_sqlConnectionString, fullId, document.Id, newName, revision);
                return true;
            }, "Название этапа");
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
            if (!_detached && ReferenceEquals(document, _doc))
                MessageBox.Show(Window.GetWindow(this), ex.Message, "Переименование этапа",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _stageRenameOpening = false; }
    }

    private string? PromptChildKpName(string name)
    {
        var dialog = new PromptDialog("Название этапа", "Название дочернего КП", name)
            { Owner = Window.GetWindow(this) };
        return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Value) && dialog.Value != name
            ? dialog.Value : null;
    }

    // ---------------------------------------------------------------- фаза подготовки КП (sync_kp_phase)
    // One presentation-only slot for document labels. The real snapshot, metadata,
    // navigation owner and write admission remain untouched until native readback.
    private sealed record HeaderLabelPreview(EstimateDocument Owner, DocRow Metadata, long Visit,
        string Connection, string? Nonce, Guid Session, string? Phase, string? Title);
    private HeaderLabelPreview? _headerLabelPreview;
    private HeaderLabelPreview? CurrentHeaderLabelPreview => _headerLabelPreview is { } preview &&
        ReferenceEquals(preview.Owner, _estimate) && ReferenceEquals(preview.Metadata, _doc) &&
        preview.Visit == _scopedEstimateVisit && preview.Connection == _sqlConnectionString &&
        preview.Nonce == _scopedReadNonce && preview.Session == _scopedSession ? preview : null;

    private Task PreviewKpPhaseAsync(EstimateDocument snapshot, string phase, Func<Task> save) =>
        _headerLabelPreview is not null || !ReferenceEquals(snapshot, _estimate) || phase == (snapshot.KpPhase ?? "")
            ? Task.CompletedTask : PreviewHeaderLabelAsync(snapshot, phase, null, _ => save());

    private Task PreviewKpNameAsync(EstimateDocument snapshot, DocRow metadata, string name,
        Func<Action<PendingCellOutcome>, Task> save)
    {
        if (!ReferenceEquals(metadata, _doc) || metadata.Kind != "kp" || !IsOwnedContractHeaderDocument(metadata) ||
            snapshot.Locked || snapshot.ContractId != metadata.Id || snapshot.AnnexDisplayTitle is not null)
            throw new SqlWriteDependencyException("Контекст названия КП изменился.");
        return PreviewHeaderLabelAsync(snapshot, null,
            AgreementPresentation.FormatDocumentTitle(metadata.KindTitle, metadata.Number, metadata.Date, name), save);
    }

    private async Task PreviewHeaderLabelAsync(EstimateDocument snapshot, string? phase, string? title,
        Func<Action<PendingCellOutcome>, Task> save)
    {
        if (_headerLabelPreview is not null || !ReferenceEquals(snapshot, _estimate))
            throw new SqlWriteDependencyException("Контекст реквизитов изменился.");
        var preview = _headerLabelPreview = new(snapshot, _doc, _scopedEstimateVisit,
            _sqlConnectionString, _scopedReadNonce, _scopedSession, phase, title);
        void Refresh()
        {
            if (_detached) return;
            if (title is null) UpdatePhaseButton();
            else if (_estimate is { } current && !_doc.IsStage && current.ContractId == _doc.Id)
                PublishDocumentTitle(current, _doc, null, EstimateVisualPolicy.HeaderText(current.Title,
                    current.AnnexDisplayTitle, current.ObjectName, current.KindTitle, current.Company));
        }
        void Clear()
        {
            if (!ReferenceEquals(preview, _headerLabelPreview)) return;
            _headerLabelPreview = null;
            Refresh(); // render the current authoritative owner, not the captured old caption
        }
        try
        {
            Refresh();
            await save(outcome => { if (outcome != PendingCellOutcome.Confirmed) Clear(); });
        }
        finally { Clear(); }
    }

    private void UpdatePhaseButton()
    {
        if (PhaseButton is null) return;
        var visible = _isKp && !_doc.IsStage && !_doc.StageRest && _estimate is not null;
        PhaseButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible) return;
        var pending = _headerLabelPreview?.Phase;
        var key = CurrentHeaderLabelPreview?.Phase ?? _estimate!.KpPhase;
        var (phase, number, color) = PhaseInfo(key);
        PhaseButtonText.Text = $"{number} · {phase.Split(" · ")[0]}";
        PhaseGlyph.Data = (Geometry)FindResource(key == "sent" ? "GlyphCheck" : "GlyphHistory");
        var stroke = new SolidColorBrush(Color.FromRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        stroke.Freeze();
        PhaseGlyph.Stroke = stroke;
        var admitted = _scopedReadNonce is null || ScopedContractHeaderAdmitted;
        PhaseButton.IsEnabled = PhasePresentationReady(_estimate!);
        PhaseButton.ToolTip = _estimate!.Locked ? "КП подписано. Изменять этап подготовки нельзя." :
            !admitted ? ScopedHeaderUnavailableReason() :
            pending is not null ? "Этап подготовки сохраняется." :
            $"Подготовка КП: {phase}\nНажмите, чтобы выбрать этап подготовки";
        ToolTipService.SetShowOnDisabled(PhaseButton, true);
        CommandManager.InvalidateRequerySuggested();
    }

    private static (string Title, string Number, int Color) PhaseInfo(string key) => key switch
    {
        "volumes" => ("Объёмы · Дима", "1", 0x64748B),
        "prices" => ("Цены · Наташа", "2", 0x2563EB),
        "review" => ("СМР и проверка · Андрей Викторович", "3", 0xD97706),
        "ready" => ("Готово к отправке", "4", 0x0891B2),
        "sent" => ("Отправлено заказчику", "5", 0x16A34A),
        _ => ("Этап подготовки не указан", "?", 0x94A3B8),
    };

    private static readonly RoutedCommand KpPhaseMenuCommand = new();

    // Keep the existing immediate pending/locked presentation gate. WPF
    // combines the local IsEnabled value with full command admission.
    private bool PhasePresentationReady(EstimateDocument snapshot) =>
        _isKp && !_doc.IsStage && !_doc.StageRest && !snapshot.Locked &&
        _headerLabelPreview?.Phase is null &&
        (_scopedReadNonce is null || ScopedContractHeaderAdmitted);

    private bool CanOpenKpPhase(EstimateDocument snapshot) =>
        PhasePresentationReady(snapshot) &&
        (_scopedReadNonce is not null
            ? CanStartScopedContractHeader(snapshot)
            : CanChangeHeader(snapshot, _serverRevision, allowLocked: false));

    private void Phase_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate is not { } snapshot || !CanOpenKpPhase(snapshot)) return;
        var button = PhaseButton;
        if (_scopedReadNonce is not null)
        {
            OpenScopedKpPhase(button, snapshot);
            return;
        }
        var revision = _serverRevision;
        if (!CanChangeHeader(snapshot, revision, allowLocked: false)) return;
        OpenKpPhaseMenu(button, snapshot.KpPhase, phase => PreviewKpPhaseAsync(snapshot, phase,
            () => SaveKpPhaseAsync(snapshot, revision, phase)));
    }

    private static void OpenKpPhaseMenu(Button button, string displayed, Func<string, Task> save)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var phaseKey in SqlServerWorkspace.KpWorkflowPhases.Keys)
        {
            var (title, number, _) = PhaseInfo(phaseKey);
            var item = new MenuItem
            {
                Header = $"{number}. {title}",
                IsCheckable = true,
                IsChecked = displayed == phaseKey
            };
            item.Click += async (_, _) => await save(phaseKey);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var none = new MenuItem { Header = "Этап не указан", IsCheckable = true, IsChecked = displayed.Length == 0 };
        none.Click += async (_, _) => await save("");
        menu.Items.Add(none);
        menu.IsOpen = true;
    }

    private Task SaveKpPhaseAsync(EstimateDocument snapshot, string revision, string phase)
    {
        if (!_isKp || _doc.IsStage || _doc.StageRest || phase == (snapshot.KpPhase ?? ""))
            return Task.CompletedTask;
        return SaveHeaderMutationAsync(snapshot, revision, false,
            () => SqlServerWorkspace.SetKpPhase(_sqlConnectionString, _contractId, phase, revision),
            "Этап подготовки");
    }

    private bool CanChangeHeader(EstimateDocument snapshot, string revision, bool allowLocked) =>
        _scopedReadNonce is null && !_detached && IsLoaded && IsEnabled && !_serverConflict && !_doc.StageRest &&
        ReferenceEquals(snapshot, _estimate) && (allowLocked || !snapshot.Locked) &&
        !string.IsNullOrWhiteSpace(revision) && revision == _serverRevision &&
        revision == _publishedEstimateRevision && CanTransferDocument &&
        Window.GetWindow(this) is MainWindow main &&
        main.IsCurrentEstimatePage(_contractId, _objectId, this) &&
        main.CanEditEstimateHeader(_contractId, _objectId);

    // Header changes participate in the same FIFO writer gate as estimate cells.
    // The displayed revision remains fixed, including after a modal confirmation.
    private async Task SaveHeaderMutationAsync(EstimateDocument snapshot, string revision,
        bool allowLocked, Func<bool> writer, string caption)
    {
        if (!CanChangeHeader(snapshot, revision, allowLocked))
        {
            SetStatus("Документ изменился или занят сохранением. Откройте меню заново.", true);
            return;
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus(caption + ": сохранение…", false);
        string? failure = null;
        await _writeLock.WaitAsync();
        try
        {
            if (_serverConflict || _detached || !ReferenceEquals(snapshot, _estimate) ||
                revision != _serverRevision || Window.GetWindow(this) is not MainWindow main ||
                !main.IsCurrentEstimatePage(_contractId, _objectId, this) ||
                !main.CanEditEstimateHeader(_contractId, _objectId))
            {
                failure = "Документ изменился до записи.";
                _saveError = failure;
                _serverConflict = true;
                return;
            }
            await Task.Run(writer);
            // Do not guess the new revision. Prevent queued writes until
            // the authoritative reload publishes the committed snapshot.
            _serverConflict = true;
            _saveAwaitingReadback = true;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = caption + ": запись не подтверждена — " + ex.Message;
            failure = _saveError;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError ?? (caption + ": сверка с SQL Server…"), _saveError is not null);
                _reloadTimer.Start();
            }
        }
        if (Volatile.Read(ref _pendingWrites) == 0)
        {
            _reloadTimer.Stop();
            await ReloadDocumentAsync();
        }
        // Мутация шапки не может отказывать молча: readback стирает transient-статус,
        // поэтому причина отказа показывается модально (как у удаления позиций).
        if (failure is not null)
        {
            MessageBox.Show(Window.GetWindow(this),
                failure + "\n\nДанные перечитаны с SQL Server; неподтверждённая правка не повторялась.",
                "Запись не подтверждена", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------------------------------------------------------- Скопировать расценки (btn_transfer_rates)
    private static readonly RoutedCommand TransferRatesCommand = new();

    private bool CanOpenRateTransfer() => _estimate is { } snapshot && _isKp && !_doc.IsStage && !_doc.StageRest &&
        (_scopedReadNonce is null ? CanChangeHeader(snapshot, _publishedEstimateRevision, false) : CanOpenScopedRateTransfer());

    private string RateTransferUnavailableReason()
    {
        if (_estimate is not { } snapshot) return "Дождитесь загрузки КП.";
        if (snapshot.Locked || _doc.Locked) return "КП заблокировано.";
        if (!_isKp || _doc.IsStage || _doc.StageRest || _doc.IsKpArchived)
            return "Перенос расценок доступен для обычного КП, не этапа или остатка.";
        if (_scopedReadNonce is not null)
        {
            if (!SqlServerRateTransfer.IsOwnedOrdinaryRateKp(_doc))
                return "Перенос расценок доступен для обычного КП без юридических связей.";
            if (_scopedFeedKinds is not null && !ScopedRateTransferAdmitted())
                return "На этом подключении S-01 не разрешена операция переноса расценок.";
            if (snapshot.MoneyFromStages) return "Перенос недоступен для КП, суммы которого рассчитываются из этапов.";
            if (_inlineStagesOn) return "Выключите отображение распределения по этапам.";
        }
        return "Завершите редактирование и дождитесь сверки КП, затем повторите перенос.";
    }

    private void InitializeRateTransferAction()
    {
        // Same live admission as the Actions menu and click handler. A
        // RoutedCommand rechecks after WPF input/focus changes without a poll.
        CommandBindings.Add(new CommandBinding(TransferRatesCommand, TransferRates_Click, (_, e) =>
        {
            e.CanExecute = CanOpenRateTransfer();
            e.Handled = true;
            TransferRatesButton.ToolTip = e.CanExecute
                ? "Скопировать цены из другого КП: СМР или материалы"
                : RateTransferUnavailableReason();
        }));
        ToolTipService.SetShowOnDisabled(TransferRatesButton, true);
        TransferRatesButton.Command = TransferRatesCommand;
        EstimateGrid.SelectionChanged += (_, _) =>
        {
            if (TransferRatesButton.IsVisible) CommandManager.InvalidateRequerySuggested();
        };
    }

    private void TransferRates_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenRateTransfer() || _estimate is not { } snapshot)
        {
            SetStatus(RateTransferUnavailableReason(), true);
            CommandManager.InvalidateRequerySuggested();
            return;
        }
        if (_scopedReadNonce is not null)
        {
            OpenScopedRateTransfer(snapshot);
            return;
        }
        var revision = _publishedEstimateRevision;
        var dialog = new RateTransferDialog(_sqlConnectionString, _contractId, snapshot.Title,
            revision, () => CanChangeHeader(snapshot, revision, false),
            writer => ApplyRateTransferAsync(snapshot, revision, writer))
        {
            Owner = Window.GetWindow(this)
        };
        var accepted = dialog.ShowDialog() == true;
        if (!dialog.WriteAttempted) return;
        if (!accepted) RequireRateTransferReadback();
        else RequestRefresh();
    }

    // ---------------------------------------------------------------- Сохранить в Excel / PDF (btn_export)
    private static readonly RoutedCommand KpExportMenuCommand = new();

    // A confirmed legacy transfer changes the mode and financial totals.
    // Scoped export uses its own consistent, admitted read snapshot.
    private bool KpExportTransferConfirmed(string? nonce, string revision) =>
        nonce is null && _summaryDocumentReadbackPending && _summaryTransferredSystemsRevision == revision;

    private bool KpExportMenuCurrent(MainWindow main, EstimateDocument snapshot, DocRow document,
        string revision, string? nonce, SqlWriteFeedCursor? cursor) =>
        !_detached && IsLoaded && IsEnabled && !_serverConflict &&
        CanTransferDocument && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(document, _doc) &&
        nonce == _scopedReadNonce &&
        (nonce is not null
            ? cursor is { IsPartial: false } && cursor == _scopedCursor && ScopedEstimateReady(snapshot)
            : !string.IsNullOrWhiteSpace(revision) && revision == _serverRevision &&
                (revision == _publishedEstimateRevision || KpExportTransferConfirmed(nonce, revision))) &&
        main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private bool CanOpenKpExportMenu() =>
        _estimate is { } snapshot && Window.GetWindow(this) is MainWindow main &&
        KpExportMenuCurrent(main, snapshot, _doc, _serverRevision, _scopedReadNonce, _scopedCursor);

    private void KeepInputColor(Button button, bool canExecute)
    {
        // Leave command admission intact while the cell editor hands off to the save queue.
        bool keep = !canExecute && _estimate is not null && !_serverConflict && _saveError is null &&
            _scopedUnresolved is null && !HasCellRecovery &&
            (HasDocumentSwitchInput || _scopedCellBurst is not null || _scopedConfirmedReadback is not null);
        if (ResponsiveToolbarPanel.GetKeepInputColor(button) != keep)
            ResponsiveToolbarPanel.SetKeepInputColor(button, keep);
    }

    private void InitializeHeaderMenuActions()
    {
        // Live WPF command requery and the captured popup share the exact
        // existing read owner; no export is initiated by admission checks.
        CommandBindings.Add(new CommandBinding(KpExportMenuCommand, ExportExcelPdf_Click, (_, e) =>
        {
            e.CanExecute = CanOpenKpExportMenu();
            KeepInputColor(ExportButton, e.CanExecute);
            e.Handled = true;
        }));
        ExportButton.Command = KpExportMenuCommand;
        CommandBindings.Add(new CommandBinding(KpPhaseMenuCommand, Phase_Click, (_, e) =>
        {
            e.CanExecute = _estimate is { } snapshot && CanOpenKpPhase(snapshot);
            KeepInputColor(PhaseButton, e.CanExecute);
            e.Handled = true;
        }));
        PhaseButton.Command = KpPhaseMenuCommand;
    }

    private void ExportExcelPdf_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate is not { } snapshot || Window.GetWindow(this) is not MainWindow main) return;
        var revision = _serverRevision;
        var document = _doc;
        var nonce = _scopedReadNonce;
        var cursor = _scopedCursor;
        bool TransferConfirmed() => KpExportTransferConfirmed(nonce, revision);
        bool Current() => KpExportMenuCurrent(main, snapshot, document, revision, nonce, cursor);
        if (!Current())
        {
            SetStatus("Дождитесь сохранения и сверки перед экспортом КП.", false);
            return;
        }
        var menu = new ContextMenu { PlacementTarget = ExportButton, Placement = PlacementMode.Bottom };
        void Item(string header, bool pdf, bool internalPrices = false, bool positional = false, bool vatLine = false)
        {
            var item = new MenuItem { Header = header,
                IsEnabled = !positional || !TransferConfirmed() && snapshot.SmrMode == "pos" };
            item.Click += (_, _) =>
            {
                if (!Current()) { SetStatus("Смета изменилась. Откройте меню экспорта снова.", true); return; }
                main.ExportKpDocument(document, internalPrices: internalPrices, positional: positional,
                    pdf: pdf, vatLine: vatLine, expectedRevision: nonce is null ? revision : null,
                    editorOwnerCurrent: nonce is null ? null : Current);
            };
            menu.Items.Add(item);
        }
        Item("Excel — КП для заказчика", pdf: false);
        Item("PDF — КП для заказчика", pdf: true);
        if (_isKp && nonce is not null)
        {
            Item("Excel — КП с выделением НДС", pdf: false, vatLine: true);
            Item("PDF — КП с выделением НДС", pdf: true, vatLine: true);
        }
        Item("Excel — закуп-розница (для нас)", pdf: false, internalPrices: true);
        Item("Excel — по позициям (СМР «по поз.»)", pdf: false, positional: true);
        menu.IsOpen = true;
    }

    // ---------------------------------------------------------------- Действия документа (btn_more menu)
    private void CopyContract_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && _doc is not null && _estimate is not null)
            main.CopyCurrentDocument(_doc, _publishedEstimateRevision);
    }

    private void MakeContract_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && _doc is not null)
            main.MakeCurrentDocumentContract(_doc, _publishedEstimateRevision);
    }

    private void CreateDop_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && _doc is not null)
            main.CreateDopAgreement(_doc, _publishedEstimateRevision);
    }

    private void MoveContract_Click(object sender,RoutedEventArgs e)
    {
        if(Window.GetWindow(this) is MainWindow main && _doc.Kind=="main")
            main.MoveCurrentContract(_doc, _publishedEstimateRevision);
    }

    private void DeleteContract_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main && _doc is not null)
            main.DeleteCurrentDocument(_doc, _publishedEstimateRevision);
    }

    private void ShowHistory_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.OpenHistory(_contractId);
            return;
        }
        if (_scopedReadNonce is not null) return;
        try
        {
            new HistoryWindow(_sqlConnectionString, contractId: _contractId)
            {
                Owner = Window.GetWindow(this)
            }.ShowDialog();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "История изменений",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveDocumentLink_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
            main.CreateGmcsLink(_doc, _publishedEstimateRevision);
    }

    private void CompareDocs_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not MainWindow main || _doc is not { } doc || _estimate is not { } snapshot)
            return;
        var mode = _visibleEstimateMode;
        var visit = _scopedEstimateVisit;
        var revision = _publishedEstimateRevision;
        bool OwnerCurrent() => !_detached && IsLoaded && mode == _visibleEstimateMode && visit == _scopedEstimateVisit &&
            ReferenceEquals(doc, _doc) && ReferenceEquals(snapshot, _estimate) && revision == _publishedEstimateRevision &&
            main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this);
        main.CompareCurrentDocument(doc, revision, OwnerCurrent);
    }

    // ---------------------------------------------------------------- блокировка (toggle_lock)
    private async void LockToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate is not { } snapshot) return;
        if (_scopedReadNonce is not null)
        {
            await ToggleScopedContractLockAsync(snapshot);
            return;
        }
        var revision = _serverRevision;
        if (!CanChangeHeader(snapshot, revision, allowLocked: true))
        {
            SetStatus("Блокировка: документ изменился или занят сохранением. Откройте меню заново.", true);
            return;
        }
        var toLock = !snapshot.Locked;
        // КП не подписывается как смета. Старую блокировку можно только снять.
        if (_isKp && toLock) return;
        if (!ConfirmContractLock(toLock)) return;
        await SaveHeaderMutationAsync(snapshot, revision, true,
            () => SqlServerWorkspace.SetContractLocked(_sqlConnectionString, _contractId, toLock, revision),
            "Блокировка сметы");
    }

    private bool ConfirmContractLock(bool toLock) =>
        MessageBox.Show(Window.GetWindow(this),
            toLock ? "Заблокировать смету? Цены, количество и строки больше не поменяются случайно."
                : "Снять блокировку? Цены и количество снова можно менять.",
            toLock ? "Заблокировать — смета подписана" : "Снять блокировку",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    // ---------------------------------------------------------------- итоговые карточки (tile_smr / tile_tr / tile_pnr)
    private void RenderSmrHint(EstimateDocument est, bool pendingMode)
    {
        var mode = est.SmrMode;
        var byPos = mode == "pos";
        var bySys = mode == "systems";
        var pct = mode == "percent";
        switch (mode)
        {
            case "pos":
                var emptyWork = pendingMode ? 0 : _rows.Count(r => !r.IsSystem && !r.IsSub && !r.IsVirtual &&
                                                 r.Source.WorkPrice is null or 0m);
                SmrHintText.Text = "сумма работ по строкам" +
                    (emptyWork > 0 ? $" · без цены работы: {emptyWork}" : "");
                break;
            case "systems":
                SmrHintText.Text = $"сумма СМР систем — правится в строках систем";
                break;
            case "percent":
                SmrHintText.Text = $"= {N2(est.Totals.Smr)} ₽";
                break;
            default:
                SmrHintText.Text = est.Statistics.Materials != 0 && est.Statistics.Smr != 0
                    ? $"{est.Statistics.Smr / est.Statistics.Materials * 100m:0.0}% от материалов"
                    : "";
                break;
        }
        if ((pct || bySys || byPos) && est.Statistics.WorkRows != 0)
            SmrHintText.Text += (SmrHintText.Text.Length == 0 ? "" : " · ") +
                $"+ монтаж строками {N2(est.Statistics.WorkRows)}";
        if (est.MoneyFromStages)
        {
            SmrHintText.Text = "сумма СМР этапов и остатка";
        }
        SmrHintText.Visibility = string.IsNullOrEmpty(SmrHintText.Text)
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetSmrControls(EstimateDocument est) => RenderSmrControls(est, pendingMode:false);

    private void RenderSmrControls(EstimateDocument est, bool pendingMode)
    {
        var mode = string.IsNullOrWhiteSpace(est.SmrMode) ? "sum" : est.SmrMode;
        // Restore the stored mode without executing a mutation, including
        // unsupported legacy values: never leave a stale choice from another snapshot.
        _smrComboSilent = true;
        try
        {
            foreach (var option in SmrModeCombo.Items.OfType<ComboBoxItem>())
            {
                if (_scopedReadNonce is null)
                {
                    option.IsEnabled = true;
                    option.ToolTip = null;
                    continue;
                }
                var targetMode = option.Tag as string;
                var plan = targetMode is not null && _scopedModeOriginal is { } original &&
                    original.ContractId == _contractId && original.ProtocolEpoch == _scopedCursor?.ProtocolEpoch
                    ? original.Preview(targetMode) : null;
                option.IsEnabled = targetMode == mode || plan?.Allowed == true;
                option.ToolTip = option.IsEnabled ? null : plan?.RefusalReason ?? "Режим пока недоступен в S-01.";
            }
            SmrModeCombo.SelectedItem = SmrModeCombo.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => (string?)item.Tag == mode);
        }
        finally { _smrComboSilent = false; }
        var byPos = mode == "pos";
        var bySys = mode == "systems";
        var pct = mode == "percent";
        SmrEdit.IsReadOnly = est.Locked || est.MoneyFromStages || (!pct && mode != "sum");
        SmrEdit.ToolTip = byPos
            ? "СМР по позициям: сумма работ по строкам — правится в колонке «Работа за ед.»"
            : bySys ? "СМР по системам: правится в строках систем"
            : pct ? $"Процент от материалов (Enter — сохранить): {NumberText.QtyText(est.SmrPercent)}% = {N2(est.Totals.Smr)} ₽"
            : "СМР: общая сумма (Enter — сохранить)";
        if (est.MoneyFromStages) SmrEdit.ToolTip = "СМР определяется этапами и остатком";
        RenderSmrHint(est, pendingMode);
        SmrCaption.Text = est.MoneyFromStages ? "СМР — сумма этапов" : "Монтаж · СМР";
        TransportCaption.Text = est.MoneyFromStages ? "Транспорт — сумма этапов" : "Транспорт, ₽";
        TransportEdit.ToolTip = est.MoneyFromStages
            ? "Транспорт определяется этапами и остатком"
            : "Транспорт: сумма (Enter — сохранить)";
        // A provisional mode is display only. In particular switching pos→sum
        // must not open the amount editor before exact native confirmation.
        SmrEdit.IsReadOnly |= pendingMode;
        SmrModeCombo.IsEnabled = !pendingMode && !est.Locked && !est.MoneyFromStages;
        TransportEdit.IsReadOnly = est.Locked || est.MoneyFromStages;
        PnrEdit.IsReadOnly = est.Locked;
        if (_scopedReadNonce is not null)
        {
            SmrEdit.IsReadOnly |= !ScopedArticleAvailable(_scopedArticleOriginal, pct ? SqlTotalsArticle.SmrPercent : SqlTotalsArticle.SmrAmount);
            TransportEdit.IsReadOnly |= !ScopedArticleAvailable(_scopedArticleOriginal, SqlTotalsArticle.TransportAmount);
            PnrEdit.IsReadOnly |= !ScopedArticleAvailable(_scopedArticleOriginal, SqlTotalsArticle.PnrAmount);
            SmrModeCombo.IsEnabled &= _scopedModeOriginal is not null &&
                SmrModeCombo.Items.OfType<ComboBoxItem>().Any(item => item.IsEnabled && (string?)item.Tag != mode);
        }
    }

    private bool DiscardHeaderTabDraft(Func<bool> ownerCurrent)
    {
        if (!TotalsFooterPanel.IsVisible) return true;
        var box = new[] { SmrEdit, TransportEdit, PnrEdit }.FirstOrDefault(b => b.IsVisible && b.IsKeyboardFocusWithin && !b.IsReadOnly && b.IsEnabled);
        if (box is null) return true;
        if ((CurrentHeaderPreview ?? _estimate) is not { } shown) return false;
        var text = box == SmrEdit ? shown.SmrMode == "percent" ? NumberText.QtyText(shown.SmrPercent) :
            N2(string.IsNullOrWhiteSpace(shown.SmrMode) || shown.SmrMode == "sum" ? shown.Statistics.Smr : shown.Totals.Smr) :
            N2(box == TransportEdit ? shown.Totals.Transport : shown.Totals.Pnr);
        return GridEditInteraction.TryDiscardTabText(box, text, ownerCurrent);
    }

    private void TotalsEdit_KeyDown(object sender, KeyEventArgs e) =>
        GridEditInteraction.AdvanceTextFieldOnEnter(sender, e);

    private void SmrEdit_Commit(object sender, RoutedEventArgs e)
    {
        if (GridEditInteraction.ConsumeDiscardedTabText(SmrEdit)) return;
        if (_estimate?.SmrMode != "percent")
        {
            SaveTotalsFieldFromEdit(SmrEdit, "smr_amount", _estimate?.Statistics.Smr, "СМР");
            return;
        }
        if (SmrEdit.IsReadOnly) return;
        // The display rounds to three fractional digits. Merely leaving the field
        // must not overwrite a stored percentage with higher precision.
        if (CurrentHeaderPreview is null && SmrEdit.Text.Trim() == NumberText.QtyText(_estimate.SmrPercent)) return;
        SaveTotalsFieldFromEdit(SmrEdit, "smr_percent", _estimate.SmrPercent, "Процент СМР");
    }

    private void TransportEdit_Commit(object sender, RoutedEventArgs e) => SaveTotalsFieldFromEdit(
        TransportEdit, "transport_amount", _estimate?.Totals.Transport, "Транспорт");

    private void PnrEdit_Commit(object sender, RoutedEventArgs e) => SaveTotalsFieldFromEdit(
        PnrEdit, "pnr_amount", _estimate?.Totals.Pnr, "Пусконаладка");

    private sealed record HeaderTotalsInput(SqlTotalsArticleOriginal Original, SqlTotalsArticle Article,
        Func<bool> Current);
    private HeaderTotalsInput? _headerTotalsInput;

    private bool IsPlainHeaderTotalsField(string field, out SqlTotalsArticle article)
    {
        article = default;
        if (_scopedReadNonce is null || _doc is not { Kind: "kp", IsStage: false } ||
            _visibleEstimateMode != "estimate" ||
            _scopedArticleOriginal is not { LegalOwner: null, StageGroup: false } original) return false;
        switch (field)
        {
            case "transport_amount": article = SqlTotalsArticle.TransportAmount; return true;
            case "pnr_amount": article = SqlTotalsArticle.PnrAmount; return true;
            case "smr_amount": article = SqlTotalsArticle.SmrAmount; return original.SmrMode.Value is "sum";
            case "smr_percent": article = SqlTotalsArticle.SmrPercent; return original.SmrMode.Value is "percent";
            default: return false;
        }
    }

    private HeaderTotalsInput? CaptureHeaderTotalsInput(TextBox box, string field)
    {
        if (!IsPlainHeaderTotalsField(field, out var article) || _scopedArticleOriginal is not { } original) return null;
        var document = _estimate;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        // Submit sets its own pending flag before calling the admission guard.
        return new(original, article, () => !_detached && IsLoaded && IsVisible && IsEnabled &&
            TotalsFooterPanel.IsVisible && _visibleEstimateMode == "estimate" &&
            !_serverConflict && (!_saveAwaitingReadback || CurrentHeaderPreview is not null) && _saveError is null && !_refreshing &&
            visit == _scopedEstimateVisit && nonce == _scopedReadNonce && session == _scopedSession &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            cursor is { IsPartial: false } && ReferenceEquals(original, _scopedArticleOriginal) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            _scopedFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true &&
            original.ContractId == _contractId && _publishedEstimateRevision == _serverRevision &&
            ReferenceEquals(box, field is "smr_amount" or "smr_percent" ? SmrEdit :
                field == "transport_amount" ? TransportEdit : PnrEdit) && box.IsVisible && !box.IsReadOnly);
    }

    private bool EditingPendingPercentHeader => _scopedCellBurst is { HeaderOriginal:not null } &&
        TotalsFooterPanel.IsVisible && (SmrEdit.IsKeyboardFocusWithin || TransportEdit.IsKeyboardFocusWithin || PnrEdit.IsKeyboardFocusWithin);

    private EstimateDocument? CurrentHeaderPreview =>
        _scopedCellBurst is { HeaderOriginal:not null, HeaderPreview:{ } projected } burst &&
        ScopedCellBurstCurrent(burst,"estimate") ? projected : null;

    // The percentage editor lives in the КП footer, not the ruble СМР row of Итоги.
    // Borrow only a genuinely warm, same-cut financial snapshot (all nine native
    // values, owner, cursor and rules); never reread or rebase the active editor.
    private SqlServerCostTotals.OwnedTotals? MixedFooterRead(ScopedCellBurst burst,SqlTotalsArticleOriginal header) =>
        OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && burst.Document is {SmrMode:"percent",RoundRows:true} &&
        ReferenceEquals(burst.Document,_estimate) && ReferenceEquals(burst.Cursor,_scopedCursor) && burst.Nonce==_scopedReadNonce &&
        ReferenceEquals(header,_scopedArticleOriginal) &&
        _totalsPublishedRead is {MixedFinancial:{HasExactClientBasis:true} financial,Original:{} native,HistoryLost:false} read &&
        ReferenceEquals(financial.Cursor,read.Cursor) && ReferenceEquals(native,_scopedTotalsGridOriginal) &&
        native.SameMixedHeader(header) && native.ObjectId==_objectId && read.Document==burst.Document.Totals &&
        ReferenceEquals(read.Cursor,_totalsPublishedCursor) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
        read.Cursor.Version==burst.Cursor.Version && read.Cursor.IsCompletedContinuationOf(burst.Cursor) &&
        _totalsFeedObserved is {} seen && seen.Version==read.Cursor.Version && seen.IsCompletedContinuationOf(read.Cursor) &&
        _scopedFeedCursor is {} observed && observed.Version==burst.Cursor.Version && observed.IsCompletedContinuationOf(burst.Cursor) &&
        _totalsRevision==_serverRevision && _publishedEstimateRevision==_serverRevision &&
        ReferenceEquals(read.Totals,_costTotalsData) && read.Totals.SameTotals(_totalsShownData) &&
        !_totalsLoading && !_totalsBindingIncomplete && _totalsPendingDisplay is null &&
        _scopedFeedKinds is {} kinds && read.EnabledKinds.SetEquals(kinds) && kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
        ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && _scopedEstimateIdentity is {EstimateCells:true} tree &&
        tree.Owner==_scopedStructureIdentity && tree.Owner.ContractId==_contractId && tree.Owner.ObjectId==_objectId &&
        tree.Nonce==burst.Nonce ? read : null;

    private bool OwnsFooterMixedPublication(ScopedCellBurst burst,SqlServerCostTotals.OwnedTotals read,FooterMixedPercent footer) =>
        ReferenceEquals(read,MixedFooterRead(burst,footer.Original)) && ReferenceEquals(footer.Cells,_scopedCells) &&
        ReferenceEquals(burst.HeaderOriginal,footer.Original) && burst.Accepted.Count==2 &&
        ReferenceEquals(burst.Accepted[0],footer.First) && burst.Accepted.All(PendingOrConfirmedPrice) &&
        burst.Accepted[footer.ArticleFirst ? 0 : 1].Command is {Adapter:SqlTotalsArticleCommand article} cmd &&
        ReferenceEquals(article.Intent,cmd.Intent) && article.Intent.Changes is [var change] &&
        article.IsIndependentArticle("smr_percent") && change.Target==footer.Original.Target(SqlTotalsArticle.SmrPercent) &&
        footer.Original.Value(SqlTotalsArticle.SmrPercent).Equals(change.Expected) &&
        SqlTotalsArticlePolicy.IsMixedRootPostimage(SqlTotalsArticle.SmrPercent,change.Desired) &&
        change.Desired.Value is double raw && burst.HeaderPreview is {} image &&
        image.SmrMode=="percent" && image.SmrPercent==Money.FromDouble(raw);

    // These are the three independent, typed КП footer boxes; the ruble SMR row
    // on Итоги never becomes a percentage editor. Other cells keep their own gates.
    private bool EnqueueHeaderArticle(HeaderTotalsInput header, string field, decimal? amount, string input, string caption)
    {
        if (!OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || !header.Current() ||
            _estimate is not { SmrMode:"percent" or "sum" } doc || _scopedCursor is not { IsPartial:false } floor ||
            _scopedReadNonce is not { } nonce || _scopedCells is not {} cells ||
            !ScopedArticleAvailable(header.Original,header.Article)) return false;
        var active = _scopedCellBurst;
        // Sum is one exact idle fixed-amount header; no additional mixed or
        // repeated pending command is admitted by this existing FIFO route.
        var sumHeader=doc.SmrMode=="sum";
        if (sumHeader && (header.Article!=SqlTotalsArticle.SmrAmount || field!="smr_amount" || active is not null)) return false;
        var visit = _scopedEstimateVisit;
        bool Owner() => visit==_scopedEstimateVisit && TotalsFooterPanel.IsVisible &&
            ReferenceEquals(header.Original,_scopedArticleOriginal);
        var burst = active ?? new ScopedCellBurst(doc,floor,nonce,_sqlConnectionString,null)
            { HeaderOriginal=header.Original, CostTabOwner=Owner };
        FooterMixedPercent? footer=null;
        EstimateDocument? rootImage=null;
        if (active is not null && header.Article==SqlTotalsArticle.SmrPercent && active.HeaderOriginal is null &&
            active is {Running:true,PurchasePair:null,Accepted:[var root]} && ScopedCellBurstCurrent(active) &&
            !root.Completion.IsCompleted && root.PricePreview is not null && root.Command.Adapter is SqlPurchasePriceKeyCommand number &&
            number.ProjectLiteralEstimateNumber() is {} scalar && scalar.PositionId==root.Id &&
            root.Field is ("qty" or "price") && SqlPositionNumericPolicy.Column(scalar.Field)==root.Field &&
            NavigableCellTab is {Mode:"estimate",Row:EditableEstimateRow row,Image:{} image,ImageCurrent:{} current} tab &&
            ReferenceEquals(tab.Burst,active) && current() && !_cellMoneyWorkerRunning && SharedSaleLayout &&
            ReferenceEquals(row,RowViewIndex.MountedPosition(row.Id)) && row.Id==root.Id &&
            HasPublishedIndependentLeaf(row.Id,burst.Cursor,burst.Nonce) && CanProjectIndependentLeaf(row.Source,root.Field,cells) &&
            row.Source.SortKey >= 0 && row.Source.SortKey < image.Rows.Count && image.Rows[row.Source.SortKey] is {} target &&
            RootPaint(root,row,target) && MixedFooterRead(burst,header.Original) is {} read &&
            read.MixedFinancial!.MatchesMixedRoot(row.Source))
        {
            footer=new(root,header.Original,read,cells,false,Owner);
            rootImage=image;
        }
        else if (!PreparedGroupMoneyReady || (active is null ? !ScopedEstimateReady(doc) : active.FooterMixed is not null ||
            !ReferenceEquals(active.HeaderOriginal,header.Original) ||
            !ScopedCellBurstCurrent(active,"estimate") || active.Accepted.Count >= SqlWriteQueueMode.MaxPendingCommands ||
            !active.Accepted.All(PendingOrConfirmedPrice))) return false;
        var previous=footer is null ? burst.Accepted.LastOrDefault(i => i.Field==field) : null;
        var command=PrepareFifoArticle(nonce,header.Original,header.Article,field,amount,previous);
        var change=command.Intent.Changes.Single();
        if (change.Expected.Equals(change.Desired)) return true;
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        if (!command.IsIndependentArticle(field) || !ScopedQueueIntentCurrent(prepared,burst.Connection,nonce,floor.ProtocolEpoch)) return false;
        // The fixed amount already has the common authoritative article reducer.
        // Carry its very same image to the passive tabs rather than calculating
        // an independent footer then rebuilding the article snapshot again.
        var sumImage=sumHeader ? AcceptedMoneyImage.FromArticles(doc,header.Original,[change]) : null;
        var next=sumHeader ? sumImage?.Document : header.Original.ProjectPercentHeader(rootImage ?? doc,footer is null ?
            burst.Accepted.Select(i => i.Command.Intent.Changes[0]).Append(change) : [change]);
        if (next is null) return false;
        return EnqueueScopedBurstInput(burst,doc.ContractId,field,input,caption,prepared,() =>
        {
            burst.HeaderPreview=next;
            PublishEstimateMoney(next,preserveEditor:true);
            if (sumHeader) SetSmrControls(next);
            else
            {
                SmrHintText.Text=$"= {N2(next.Totals.Smr)} ₽";
                SmrEdit.ToolTip=$"Процент от материалов (Enter — сохранить): {NumberText.QtyText(next.SmrPercent)}% = {N2(next.Totals.Smr)} ₽";
            }
            if (_acceptedCellTab is {} accepted && ReferenceEquals(accepted.Burst,burst))
            {
                if (sumImage is {} exactSum && burst.Accepted is [var firstSum] && ReferenceEquals(firstSum.Command,prepared))
                {
                    accepted.Image=exactSum.Document;
                    accepted.Delta=Task.FromResult<AcceptedMoneyImage?>(exactSum);
                    accepted.ImageCurrent=()=>ReferenceEquals(burst.HeaderPreview,exactSum.Document) &&
                        ReferenceEquals(burst.HeaderOriginal,header.Original) && ReferenceEquals(_scopedArticleOriginal,header.Original) && ReferenceEquals(burst.Document,doc) &&
                        ReferenceEquals(burst.Cursor,floor) && burst.Accepted is [var only] && ReferenceEquals(only,firstSum) &&
                        ReferenceEquals(only.Command,prepared) && PendingOrConfirmedPrice(only);
                }
                else if (footer is {} joined && rootImage is {} rootModel)
                {
                    accepted.Image=next;
                    accepted.Delta=Task.Run(()=>AcceptedMoneyImage.Create(doc,rootModel,[joined.First.Command.Intent.Changes],CancellationToken.None)
                        ?.WithMixedArticle(header.Original,prepared));
                    accepted.ImageCurrent=()=>ReferenceEquals(burst.HeaderPreview,next) && OwnsFooterMixedPublication(burst,joined.Read,joined);
                }
                else if (active is null && header.Article==SqlTotalsArticle.SmrPercent && burst.Accepted is [var first] &&
                    MixedFooterRead(burst,header.Original) is {} warm &&
                    AcceptedMoneyImage.FromArticles(doc,header.Original,command.Intent.Changes,next) is {} articleImage &&
                    articleImage.WarmArticleTotals(warm,burst.Cursor) is not null)
                {
                    bool Basis()=>ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(cells,_scopedCells) &&
                        ReferenceEquals(warm,MixedFooterRead(burst,header.Original));
                    accepted.InputPrefix=new WarmEstimateArticle(first,articleImage,warm,Basis,
                        ()=>Owner() && Basis() && SmrEdit.Text==NumberText.QtyText(next.SmrPercent) &&
                            TotalText.Text==N2(next.Totals.Total) && ReferenceEquals(burst.HeaderPreview,next),warm.MixedFinancial!.MatchesMixedRoot,Footer:true);
                }
            }
            return outcome =>
            {
                if (outcome == PendingCellOutcome.Confirmed || burst.HeaderPreview is null ||
                    !ReferenceEquals(_scopedCellBurst,burst) || !ReferenceEquals(_estimate,doc) ||
                    !ReferenceEquals(_scopedCursor,floor) || _detached) return;
                burst.HeaderPreview=null;
                if (_visibleEstimateMode=="estimate")
                {
                    PublishEstimateMoney(doc,preserveEditor:true);
                    SetSmrControls(doc);
                    // A previous member may have committed; do not present its old
                    // or hypothetical new total as authoritative while recovering.
                    if (outcome == PendingCellOutcome.Uncertain || burst.Accepted.Any(i => i.ConfirmedReceipt is not null))
                        PublishCellMoneyWaiting();
                }
            };
        },footerHandoff:footer);
    }

    private bool IsVisibleHeaderTotalsHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "estimate" && _doc is { Kind: "kp", IsStage: false } &&
        command.Adapter is SqlTotalsArticleCommand && command.Intent.AtomicGroupId is null &&
        command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Contract } change }] &&
        IsPlainHeaderTotalsField(change.Field, out _);

    private bool HeaderTotalsHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step, bool ownDispatch = false) =>
        IsVisibleHeaderTotalsHistory(step.Command) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        EstimateTablePanel.IsVisible && !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
        !string.IsNullOrEmpty(_publishedEstimateRevision) && _publishedEstimateRevision == _serverRevision &&
        (ownDispatch ? _scopedWritePending && Volatile.Read(ref _pendingWrites) == 1 :
            !_scopedWritePending && Volatile.Read(ref _pendingWrites) == 0) && ScopedQueuePending == 0 && _reloadCancellation is null &&
        _scopedArticleOriginal is { } original && original.ContractId == _contractId &&
        _scopedCursor is { IsPartial: false } cursor && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        _scopedFeedKinds?.Contains(step.Command.Adapter.Kind) == true &&
        step.Command.Adapter is SqlTotalsArticleCommand article && article.MatchesReadbackOwner(original) &&
        step.Result.Receipt?.Changes is [var change] && change.Target.Id == original.ContractId &&
        IsPlainHeaderTotalsField(change.Target.Field, out var changedArticle) &&
        (original.Locked.Value is false || !SqlTotalsArticlePolicy.IsClient(changedArticle)) &&
        change.After.Equals(original.Value(changedArticle));

    // This witness belongs only to the exact freshly prepared visible header
    // inverse. Submit checks Idle before reserving its own pending write, then
    // rechecks the same publication and native receipt before taking a FIFO ticket.
    private sealed record HeaderTotalsHistoryInput(bool Undo, SqlWritePreparedCommand Source,
        SqlWritePreparedCommand Inverse, Func<bool> Idle, Func<bool> BeforeAdmission);

    private HeaderTotalsHistoryInput? CaptureHeaderTotalsHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step, SqlWritePreparedCommand inverse)
    {
        if (!HeaderTotalsHistoryPublished(step) || _scopedArticleOriginal is not { } original ||
            _estimate is not { } document || _scopedCursor is not { IsPartial:false } floor ||
            _scopedReadNonce is not { } nonce || Window.GetWindow(this) is not { } window ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession, step.Command.Intent, step.Result) ||
            step.Result.Receipt is not { Changes:[var originalChange] } receipt ||
            inverse.Adapter is not SqlTotalsArticleCommand inverseArticle ||
            !ReferenceEquals(inverseArticle.Intent,inverse.Intent) || !inverseArticle.MatchesReadbackOwner(original) ||
            !inverseArticle.IsIndependentArticle(originalChange.Target.Field) || inverse.Intent.AtomicGroupId is not null ||
            inverse.Intent.Changes is not [var inverseChange] || inverseChange.Target != originalChange.Target ||
            !inverseChange.Expected.Equals(originalChange.After) || !inverseChange.Desired.Equals(originalChange.Before) ||
            inverse.Intent.OperationId == receipt.OperationId) return null;
        var steps = undo ? _scopedUndo : _scopedRedo;
        var visit = _scopedEstimateVisit;
        var metadata = _doc;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        bool Current(bool ownDispatch) => HeaderTotalsHistoryPublished(step,ownDispatch) && visit == _scopedEstimateVisit &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(original, _scopedArticleOriginal) &&
            ReferenceEquals(floor, _scopedCursor) && ReferenceEquals(metadata, _doc) &&
            ReferenceEquals(window, Window.GetWindow(this)) && session == _scopedSession &&
            ReferenceEquals(receipt, step.Result.Receipt) && ScopedQueueIntentCurrent(inverse,connection,nonce,floor.ProtocolEpoch) &&
            steps.Count != 0 && ReferenceEquals(steps[^1].Command, step.Command) &&
            ReferenceEquals(steps[^1].Result, step.Result) && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        return Current(false) ? new(undo,step.Command,inverse,()=>Current(false),()=>Current(true)) : null;
    }

    private async void SaveTotalsFieldFromEdit(TextBox box, string field, decimal? current, string caption)
    {
        if (GridEditInteraction.ConsumeDiscardedTabText(box) || _estimate is not { } snapshot || snapshot.Locked || box.IsReadOnly) return;
        if (CurrentHeaderPreview is { } preview)
            current = field switch { "smr_percent" => preview.SmrPercent, "smr_amount" => preview.Statistics.Smr, "transport_amount" => preview.Totals.Transport,
                "pnr_amount" => preview.Totals.Pnr, _ => current };
        var displayedRevision = _publishedEstimateRevision;
        var text = box.Text.Trim();
        decimal? value;
        if (text.Length == 0)
            value = field == "smr_percent" ? 0m : null;
        else if (NumberText.Parse(text) is { } parsed)
            value = parsed;
        else
        {
            SetStatus($"{caption}: впишите сумму числом", true);
            return;
        }
        if (value is decimal v && v < 0)
        {
            SetStatus($"{caption}: отрицательная сумма недопустима", true);
            return;
        }
        if (value == current || (value is null && current == 0m)) return;
        if (_scopedReadNonce is not null)
        {
            if (text == (current is decimal displayed
                ? field == "smr_percent" ? NumberText.QtyText(displayed) : N2(displayed) : "")) return;
            var header = CaptureHeaderTotalsInput(box, field);
            if (header is null)
            {
                await ApplyScopedArticleAsync(_scopedArticleOriginal, field, value, caption, box.Text);
                return;
            }
            try
            {
                if (EnqueueHeaderArticle(header,field,value,box.Text,caption)) return;
            }
            catch (Exception ex) when (ex is SqlWriteDependencyException or ArgumentException or OverflowException)
            {
                SetStatus(caption + ": " + ex.Message,true);
                return;
            }
            _headerTotalsInput = header;
            try
            {
                await ApplyScopedArticleAsync(header.Original, field, value, caption, box.Text,
                    () => ReferenceEquals(header, _headerTotalsInput) && header.Current());
            }
            finally { if (ReferenceEquals(_headerTotalsInput, header)) _headerTotalsInput = null; }
            return;
        }
        if (!CanChangeHeader(snapshot, displayedRevision, false))
        {
            SetStatus("Итоги не изменены: сначала дождитесь сверки сметы с сервером.", true);
            return;
        }
        await SaveTotalsFieldAsync(field, value, caption, displayedRevision);
    }

    private async Task<bool> SaveTotalsFieldAsync(string field, decimal? value, string caption,
        string? displayedRevision = null)
    {
        var mode = _visibleEstimateMode;
        var expectedRevision = displayedRevision ?? _serverRevision;
        bool Current() => ActiveEstimateWriter() && _visibleEstimateMode == mode &&
            !_serverConflict && !_cellSaveQueue.Blocked && _saveError is null &&
            !string.IsNullOrWhiteSpace(expectedRevision) && expectedRevision == _serverRevision &&
            (mode == "totals" ? _totalsRevision == expectedRevision :
                mode == "estimate" && _publishedEstimateRevision == expectedRevision);
        if (!Current()) return false;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Сохранение… ({pending})", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!Current())
            {
                _saveError ??= "Смета изменилась или недоступна. Сначала обнови её.";
                return false;
            }
            if (displayedRevision is not null && displayedRevision != _serverRevision)
            {
                _saveError = "Итоги изменились до записи. Обнови смету.";
                _serverConflict = true;
                return false;
            }
            var saved = await Task.Run(() => SqlServerCostTotals.SaveTotalsField(
                _sqlConnectionString, _contractId, field, value, expectedRevision));
            if (!saved.Saved)
            {
                _saveError = saved.Error ?? $"{caption} не сохранено";
                _serverConflict = true;
                return false;
            }
            _serverRevision = saved.Revision;
            _saveAwaitingReadback = true;
            return true;
        }
        catch (Exception ex)
        {
            // Неизвестный результат COMMIT: запретить последующие записи до сверки.
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Не удалось подтвердить сохранение: " + ex.Message;
            return false;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? $"{caption}: записано в SQL Server, выполняется сверка…"
                    : "Ошибка записи: " + _saveError, _saveError is not null);
                _reloadTimer.Start();
            }
        }
    }

    private bool IsVisibleSmrModeHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "estimate" && _doc is { Kind: "kp", IsStage: false } &&
        _scopedModeOriginal is not null && command.Adapter is SqlSmrModeCommand &&
        command.Intent.AtomicGroupId is null &&
        command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Contract, Field: "smr_mode" } }];

    private bool SmrModeHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step, bool ownDispatch=false) =>
        IsVisibleSmrModeHistory(step.Command) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        EstimateTablePanel.IsVisible && !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
        !string.IsNullOrEmpty(_publishedEstimateRevision) && _publishedEstimateRevision == _serverRevision &&
        (ownDispatch ? _scopedWritePending && Volatile.Read(ref _pendingWrites)==1 :
            !_scopedWritePending && Volatile.Read(ref _pendingWrites)==0) &&
        ScopedQueuePending == 0 && _reloadCancellation is null &&
        _scopedModeOriginal is { } mode && mode.ContractId == _contractId &&
        _scopedArticleOriginal is { } articles && articles.ContractId == _contractId &&
        _scopedCursor is { IsPartial: false } cursor && mode.ProtocolEpoch == cursor.ProtocolEpoch &&
        _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        _scopedFeedKinds?.Contains(step.Command.Adapter.Kind) == true &&
        step.Command.Adapter is SqlSmrModeCommand modeCommand && SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result) &&
        step.Result.Receipt?.Changes is [var change] && modeCommand.MatchesPublishedMode(mode,articles,change);

    private HeaderTotalsHistoryInput? CaptureSmrModeHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step, SqlWritePreparedCommand inverse)
    {
        if (!SmrModeHistoryPublished(step) || _scopedModeOriginal is not {} original ||
            _scopedCursor is not {} floor || _scopedReadNonce is not {} nonce || Window.GetWindow(this) is not {} window ||
            step.Result.Receipt is not {Changes:[var changed]} receipt ||
            inverse.Adapter is not SqlSmrModeCommand mode || !ReferenceEquals(mode.Intent,inverse.Intent) ||
            !mode.MatchesReadbackOwner(original.Identity) || inverse.Intent.AtomicGroupId is not null ||
            inverse.Intent.Changes is not [var mirror] || mirror.Target!=changed.Target ||
            !mirror.Expected.Equals(changed.After) || !mirror.Desired.Equals(changed.Before) ||
            inverse.Intent.OperationId==receipt.OperationId) return null;
        var steps=undo ? _scopedUndo : _scopedRedo;
        var document=_estimate;var metadata=_doc;var visit=_scopedEstimateVisit;
        var session=_scopedSession;var connection=_sqlConnectionString;var articles=_scopedArticleOriginal;
        bool Current(bool reserved) => SmrModeHistoryPublished(step,reserved) && visit==_scopedEstimateVisit &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(metadata,_doc) && ReferenceEquals(original,_scopedModeOriginal) &&
            ReferenceEquals(articles,_scopedArticleOriginal) && ReferenceEquals(floor,_scopedCursor) &&
            session==_scopedSession && ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(receipt,step.Result.Receipt) &&
            ScopedQueueIntentCurrent(inverse,connection,nonce,floor.ProtocolEpoch) &&
            steps.Count!=0 && ReferenceEquals(steps[^1].Command,step.Command) &&
            ReferenceEquals(steps[^1].Result,step.Result) && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        return Current(false) ? new(undo,step.Command,inverse,()=>Current(false),()=>Current(true)) : null;
    }

    // SAFE sum↔pos changes *only* the representation; the canonical amounts
    // must already agree. Reuse the native totals/rows and the normal footer
    // renderer. No financial fold and no provisional document/editor baseline.
    private (Action Begin,Action<PendingCellOutcome> Complete,Func<bool> Retain)? CaptureSafeSmrModeDisplay(
        EstimateDocument source,SqlWritePreparedCommand prepared)
    {
        if (!OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || source.VatTop || source.ContractId!=_contractId || !ReferenceEquals(source,_estimate) ||
            _doc.LegalIdentity is not {AgreementId:null,ActiveCard:false,AnnexNumber:"",CompanyId:null} ||
            _scopedCursor is not {IsPartial:false} cursor || _scopedReadNonce is not {} nonce ||
            _scopedModeOriginal is not {} original || original.ContractId!=_contractId || original.Identity.ObjectId!=_objectId ||
            original.ProtocolEpoch!=cursor.ProtocolEpoch || original.Identity.LegalOwner is not {Kind:"kp",StageOf:null,CompanyId:null,AgreementId:null,BaseContractId:null,Locked:false} ||
            prepared.Adapter is not SqlSmrModeCommand command ||
            !ReferenceEquals(command.Intent,prepared.Intent) || !command.MatchesReadbackOwner(original.Identity) ||
            prepared.Intent.Changes is not [var delta] || delta.Expected.Value is not string before || delta.Desired.Value is not string after ||
            source.SmrMode!=before || original.Snapshot.CurrentMode!=before || before==after ||
            original.Preview(after) is not {Allowed:true,BeforeSmr:decimal prior,AfterSmr:decimal next} ||
            prior!=next || source.Totals.Smr!=prior || source.Statistics.Smr!=prior || source.Statistics.WorkRows!=0 ||
            CurrentHeaderPreview is not null || _initialEstimateOpening is not null || HasActiveEstimateEdit() ||
            SmrEdit.IsKeyboardFocusWithin || PnrEdit.IsKeyboardFocusWithin || TransportEdit.IsKeyboardFocusWithin) return null;
        var image=source with {SmrMode=after};
        var metadata=_doc;var visit=_scopedEstimateVisit;var session=_scopedSession;var connection=_sqlConnectionString;
        bool Owner() => !_detached && IsLoaded && IsVisible && IsEnabled && _visibleEstimateMode=="estimate" &&
            EstimateTablePanel.IsVisible && TotalsFooterPanel.IsVisible && visit==_scopedEstimateVisit &&
            ReferenceEquals(source,_estimate) && ReferenceEquals(metadata,_doc) && ReferenceEquals(original,_scopedModeOriginal) &&
            ReferenceEquals(cursor,_scopedCursor) && nonce==_scopedReadNonce && session==_scopedSession &&
            connection==_sqlConnectionString && _publishedEstimateRevision==_serverRevision;
        bool painted=false;
        void Paint(EstimateDocument document,bool pending)
        {
            RenderSmrControls(document,pending);
            if(Owner())PublishEstimateMoney(document,preserveEditor:true,preserveLayout:true,provisional:pending);
        }
        void Begin()
        {
            if(painted || !Owner() || _serverConflict || _scopedFeedCursor?.IsSameCompletedCheckpoint(cursor)!=true ||
                _scopedFeedKinds?.Contains(command.Kind)!=true) return;
            painted=true;Paint(image,true);
        }
        void Complete(PendingCellOutcome outcome)
        {
            if(!painted || outcome==PendingCellOutcome.Confirmed) return;
            painted=false;
            if(Owner())Paint(source,false);
        }
        return (Begin,Complete,()=>painted&&Owner());
    }

    // ---------------------------------------------------------------- режим СМР (_save_smr_mode)
    private bool _smrComboSilent;

    private async void SmrModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_smrComboSilent || _estimate is not { } snapshot) return;
        if (SmrModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string mode) return;
        if (mode == snapshot.SmrMode) return;
        var revision = _publishedEstimateRevision;
        if (_scopedReadNonce is not null)
        {
            await ApplyScopedModeAsync(snapshot, mode);
            return;
        }
        if (snapshot.MoneyFromStages || !CanChangeHeader(snapshot, revision, false))
        {
            SetStatus("Режим СМР недоступен: проверьте блокировку, этапы и сверку с сервером.", true);
            SetSmrControls(snapshot);
            return;
        }
        await SaveHeaderMutationAsync(snapshot, revision, false, () =>
        {
            var saved = SqlServerSmrMode.SetSmrMode(_sqlConnectionString, _contractId, mode, revision);
            if (!saved.Saved)
                throw new InvalidOperationException(saved.Error ?? "Режим СМР не изменён");
            return true;
        }, "Режим СМР");
    }
}
