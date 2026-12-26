using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Document-wide actions, grouped as Python kp_editor.btn_more.</summary>
public partial class EstimateView
{
    internal bool OffersOwnedLegalTransfer(string connection, string nonce, SqlWriteFeedCursor floor) =>
        CanOpenOwnedFiles(connection, nonce) && !_estimateReadbackPublicationPending &&
        _scopedFeedCursor?.IsCompletedContinuationOf(floor) == true &&
        _scopedFeedKinds?.Contains(SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind) == true;

    internal bool OffersOwnedKpArchive(string connection, string nonce, SqlWriteFeedCursor floor) =>
        CanOpenOwnedFiles(connection, nonce) && !_estimateReadbackPublicationPending &&
        _scopedFeedCursor?.IsCompletedContinuationOf(floor) == true &&
        _scopedFeedKinds?.Contains(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind) == true;

    private ContextMenu? _documentActionsMenu;

    internal string? OwnedKpCopyCapabilityIssue(string connection, string nonce, SqlWriteFeedCursor cursor)
    {
        if (!CanTransferDocument)
            return "Завершите редактирование и дождитесь подтверждения записи.";
        if (!CanOpenOwnedFiles(connection, nonce) || _estimateReadbackPublicationPending ||
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) != true || _scopedFeedKinds is not { } kinds)
            return "Допуск копирования ещё не подтверждён для открытого КП. Обновите КП (F5).";
        return kinds.Contains(SqlKpCopyCommand.FixtureKind) ? null :
            "На этом подключении S-01 копирование КП не разрешено.";
    }

    // A sibling surface can prove availability for navigation only. Submission
    // and Undo callers use the default estimate-only predicates.
    private bool EstimateActionSurface(bool forMenuNavigation) =>
        _visibleEstimateMode == "estimate" ? EstimateTablePanel.IsVisible :
        forMenuNavigation && _isKp && DocumentHeaderLayout.IsVisible &&
        ScopedContractHeaderPanel() is { IsVisible: true } && CanTransferDocument;

    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        if (_documentActionsMenu is { IsOpen: true } open)
        {
            open.IsOpen = false;
            return;
        }
        if (sender is not Button button || _estimate is not { } snapshot ||
            Window.GetWindow(this) is not MainWindow main || _detached) return;

        var revision = _serverRevision;
        var document = _doc;
        var stageMode = _inlineStagesOn;
        bool Current() => !_detached && IsLoaded && IsEnabled &&
            ReferenceEquals(snapshot, _estimate) && revision == _serverRevision &&
            ReferenceEquals(document, _doc) &&
            main.IsCurrentEstimatePage(_contractId, _objectId, this);
        bool Settled() => Current() && CanTransferDocument && !_serverConflict &&
            !string.IsNullOrWhiteSpace(revision) && revision == _publishedEstimateRevision;
        bool Write(bool allowLocked) => Current() && CanChangeHeader(snapshot, revision, allowLocked);
        var ordinary = !_doc.IsStage && !_doc.StageRest;
        var kp = ordinary && _isKp;
        var annex = ordinary && _doc.Kind == "main";
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };

        var refresh = new List<Action>();
        var visit = _scopedEstimateVisit;
        var nonce = _scopedReadNonce;
        bool SameVisit() => Current() && visit == _scopedEstimateVisit && nonce == _scopedReadNonce;
        bool Waiting() => CacheReadOrWriteInProgress || NestedCacheAsyncInProgress || _saveAwaitingReadback;

        void Group(string name)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = name, IsEnabled = false });
        }
        void Add(string caption, RoutedEventHandler handler, string? glyph,
            Func<bool> allowed, bool visible = true, bool danger = false, Func<string>? disabledReason = null)
        {
            if (!visible) return;
            var item = glyph is null ? new MenuItem { Header = caption }
                : ContextMenuIcons.Create(caption, glyph, danger: danger);
            void Update()
            {
                item.IsEnabled = allowed();
                item.ToolTip = item.IsEnabled ? null :
                    HasCellRecovery && CanOfferDocumentSwitchRecovery ? "Откройте «Несохранённые правки…» и проверьте введённые значения." :
                    HasActiveEstimateEdit() ? "Завершите редактирование строки." :
                    Waiting() ? "Дождитесь сохранения или обновления сметы." : disabledReason?.Invoke();
                if (item.ToolTip is not null) ToolTipService.SetShowOnDisabled(item, true);
            }
            Update();
            refresh.Add(Update);
            item.Click += (s, args) =>
            {
                if (!item.IsEnabled || !allowed())
                {
                    SetStatus("Документ или выбор изменились. Откройте меню снова.", true);
                    return;
                }
                menu.IsOpen = false;
                handler(s, args);
            };
            menu.Items.Add(item);
        }

        var actionCursor = _scopedCursor;
        var actionConnection = _sqlConnectionString;
        var actionPanel = ScopedContractHeaderPanel();
        var actionMode = _visibleEstimateMode;
        var costVisits = (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);
        bool ActionDocumentCurrent() => Current() && nonce == _scopedReadNonce &&
            actionConnection == _sqlConnectionString && ReferenceEquals(actionCursor, _scopedCursor);
        bool ActionOriginCurrent() => ActionDocumentCurrent() && visit == _scopedEstimateVisit && actionMode == _visibleEstimateMode &&
            ReferenceEquals(actionPanel, ScopedContractHeaderPanel()) &&
            costVisits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);

        void AddEstimateAction(string caption, RoutedEventHandler handler, string glyph, Func<bool, bool> scopedReady,
            Func<string> reason, bool visible = true, bool scopedOnly = false, bool applicable = true)
        {
            if (nonce is null && scopedOnly) return;
            bool SourceReady() => applicable && (nonce is null ? Write(false) :
                ActionOriginCurrent() && scopedReady(actionMode != "estimate"));
            Add(caption, (s, args) =>
            {
                if (!SourceReady()) return;
                if (nonce is not null && actionMode != "estimate")
                {
                    // Same Checked path as the user's click. A tab switch may start
                    // a refresh or be refused; never replay this action on a new image.
                    EstimateModeTab.IsChecked = true;
                    if (!ActionDocumentCurrent() || _visibleEstimateMode != "estimate" ||
                        !EstimateTablePanel.IsVisible || !CanTransferDocument || !scopedReady(false))
                    {
                        if (Current()) SetStatus("Состояние сметы изменилось. Ничего не записано. Откройте «Действия» снова.", true);
                        return;
                    }
                }
                handler(s, args);
            }, glyph, SourceReady, visible, disabledReason: nonce is null ? null : reason);
        }

        Group("Документ");
        if (nonce is not null && HasCellRecovery)
        {
            var reportVersion = DocumentSwitchRecoveryVersion;
            Add("Несохранённые правки…", (_, _) => ShowCellRecoveryReport(main), "History",
                () => SameVisit() && reportVersion == DocumentSwitchRecoveryVersion && CanOfferDocumentSwitchRecovery,
                disabledReason: () => "Дождитесь сверки. Все правки можно посмотреть через контекстное меню таблицы.");
        }
        if (nonce is not null && _visibleEstimateMode == "estimate" && HasGridEdit(EstimateGrid))
        {
            var cell = EstimateGrid.CurrentCell;
            var rows = EstimateGrid.ItemsSource;
            Add("Завершить редактирование строки", (_, _) =>
            {
                if (!GridEditInteraction.TryCommitEditor(EstimateGrid) && SameVisit())
                    SetStatus("Проверьте значение в редактируемой строке.", true);
            }, "Check", () => SameVisit() && EstimateGrid.IsVisible && HasGridEdit(EstimateGrid) &&
                ReferenceEquals(rows, EstimateGrid.ItemsSource) && EstimateGrid.CurrentCell.Equals(cell));
        }
        var propertiesPanel = ScopedContractHeaderPanel();
        Add(_scopedReadNonce is null ? "Свойства: номер, дата, организация, НДС…" :
                IsLinkedApplicationHeader(document) ? "Свойства: название и примечание приложения…" : "Свойства: название, организация, примечание…",
            EditTitle_Click, "Edit", () => ordinary && (_scopedReadNonce is null
                ? Write(false) : Current() && ReferenceEquals(propertiesPanel, ScopedContractHeaderPanel()) &&
                    CanStartScopedContractHeader(snapshot)), ordinary,
            disabledReason: _scopedReadNonce is null ? null : ScopedHeaderUnavailableReason);
        Add("Название этапа…", EditTitle_Click, "Edit", () => _scopedReadNonce is null
            ? Write(false) : Current() && CanStartScopedChildStageRename(snapshot), document.IsStage && !document.StageRest,
            disabledReason: _scopedReadNonce is null ? null : ScopedChildStageRenameUnavailableReason);
        Add(snapshot.Locked ? "Снять блокировку сметы" : "Заблокировать — смета подписана",
            (s, args) =>
            {
                // Closing the popup can run WPF callbacks before this handler. Never
                // interpret the old "unlock" caption as "sign" on a new snapshot.
                if (ActionDocumentCurrent() && visit == _scopedEstimateVisit) LockToggle_Click(s, args);
                else if (main.IsCurrentEstimatePage(document.Id, document.ObjectId, this))
                    SetStatus("Смета изменилась. Откройте «Действия» снова.", true);
            }, "Check", () => Current() && (_scopedReadNonce is null
                ? Write(true) : CanStartScopedContractLock(snapshot)) && (!_isKp || snapshot.Locked),
            !_doc.StageRest && (!_isKp || snapshot.Locked));
        Add("Создать копию КП (вариант)…", CopyContract_Click, "Duplicate",
            () => _scopedReadNonce is null ? Write(true) : Current() && CanTransferDocument && main.CanOfferOwnedKpCopy(document), kp || _scopedReadNonce is not null && SqlKpCopyCommand.IsRegularStageSource(document),
            disabledReason: _scopedReadNonce is null
                ? () => "Откройте обычное КП без незавершённых правок. Для копирования нужен допуск на этом подключении."
                : () => main.OwnedKpCopyUnavailableReason(document) ?? "Документ или выбор изменились. Откройте меню снова.");
        var copyUndoNonce = _scopedReadNonce;
        var copyUndoVisit = _scopedEstimateVisit;
        bool UndoCopyCurrent() => kp && copyUndoNonce is not null && copyUndoNonce == _scopedReadNonce &&
            copyUndoVisit == _scopedEstimateVisit && Settled() && main.CanOfferOwnedKpCopyUndo(document);
        if (UndoCopyCurrent())
            Add("Отменить создание этой копии КП…", (_, _) => _ = main.RunOwnedKpCopyUndoAsync(document), "Undo", UndoCopyCurrent);
        Add("Создать КП из остатка…", CopyContract_Click, "Duplicate",
            () => _scopedReadNonce is null ? Settled() && main.CanCopyStageRest(_contractId, _objectId)
                : Current() && CanTransferDocument && main.CanOfferOwnedKpCopy(document), _doc.StageRest && _isKp,
            disabledReason: _scopedReadNonce is null ? null : () =>
                main.OwnedKpCopyUnavailableReason(document) ?? "Документ или выбор изменились. Откройте меню снова.");
        Add(_scopedReadNonce is null ? "Оформить как приложение (закупки, выдача, КС)…" :
            "Оформить как приложение к существующему договору…", MakeContract_Click, "Check",
            () => _scopedReadNonce is null ? Write(false) : Current() && main.CanOfferOwnedKpApplication(document), kp);
        Add("Создать допсоглашение к этому приложению…", CreateDop_Click, "FilePlus",
            () => _scopedReadNonce is null ? Write(true) : Current() && CanTransferDocument && main.CanOfferOwnedEmptyDop(document), annex);
        Add("Перенести в другой договор / группу…", MoveContract_Click, null,
            () => _scopedReadNonce is null ? Write(true) : Current() && CanTransferDocument && main.CanOfferOwnedLegalTransfer(document), annex,
            disabledReason: _scopedReadNonce is null ? null : () =>
                "Для переноса нужны неподписанное основное приложение, завершённое сохранение и допуск переноса на этом подключении S-01.");
        Add("Этапы — вычесть приложения из КП (режим вкл / выкл)", ToggleInlineStages_Click, "Layers",
            () => Settled() && !_inlineStageCommandBusy && _inlineStagesOn == stageMode, kp);
        Add("Сравнить с другим документом…", CompareDocs_Click, "List",
            () => Settled() && (_scopedReadNonce is null || main.CanOfferOwnedEstimateComparison(document, this)),
            disabledReason: () => "Для сравнения нужны два доступных документа объекта. Приложение можно сравнить с обычным КП или другим приложением того же договора.");
        Group("Цены");
        Add(_scopedReadNonce is null ? "Скопировать расценки" : "Скопировать расценки…",
            TransferRates_Click, "Download",
            () => _scopedReadNonce is null ? Write(false) : Current() && CanOpenScopedRateTransfer(), kp,
            disabledReason: _scopedReadNonce is null ? null : () =>
                "Для переноса нужны обычные КП одного объекта и разрешённая операция S-01.");
        var discountNonce = _scopedReadNonce;
        var discountVisit = _scopedEstimateVisit;
        var discountOriginal = _scopedDiscountOriginal;
        var discountFinancial = _scopedEstimateFinancial;
        bool DiscountOwnerCurrent() => Current() && discountNonce == _scopedReadNonce &&
            (discountNonce is null || DocumentHeaderLayout.IsVisible &&
                discountVisit == _scopedEstimateVisit && ReferenceEquals(discountOriginal, _scopedDiscountOriginal) &&
                ReferenceEquals(discountFinancial, _scopedEstimateFinancial));
        Add("Скидка на всю смету…", (_, _) => Discount_Click(DiscountOwnerCurrent), "Download",
            () => ordinary && DiscountOwnerCurrent() &&
                (discountNonce is null ? CanChangeHeader(snapshot, revision, false)
                    : ScopedDiscountReady(snapshot) || ScopedPriceDiscountReady(snapshot)));
        AddEstimateAction("Цены работ из справочника (где пусто)", FillWork_Click, "Book",
            nav => ScopedFillWorkUnavailableReason(snapshot, nav) is null,
            () => ScopedFillWorkUnavailableReason(snapshot, actionMode != "estimate") ?? "Откройте меню снова.", applicable: ordinary);
        Group("Изменения проекта (спецификация)");
        AddEstimateAction(_scopedExcelAppendOriginal is null ? "Проверить и загрузить строки из Excel…" : "Загрузить строки из файла Excel…",
            ImportFile_Click, "Upload", nav => CanRequestScopedExcelAppend(snapshot, nav),
            () => ScopedExcelAppendUnavailableReason(snapshot), kp, scopedOnly: true);
        var specificationNonce = _scopedReadNonce;
        var specificationVisit = _scopedEstimateVisit;
        bool SpecificationMenuCurrent() => Current() && specificationNonce == _scopedReadNonce &&
            specificationVisit == _scopedEstimateVisit;
        Add(SpecificationUpdateCaption, (s, args) =>
            {
                if (SpecificationMenuCurrent()) SpecificationUpdate_Click(s, args);
            }, "Upload", () => SpecificationMenuCurrent() && CanOpenSpecificationUpdate(), kp,
            disabledReason: SpecificationUpdateUnavailableReason);
        Add("Отчёты по прежним изм. спецификации…", SpecHistory_Click, "History", Current);
        void AddCollapse(string caption, RoutedEventHandler handler, bool rectangularOnly = false, bool whole = false) =>
            AddEstimateAction(caption, handler, "Layers",
                nav => CanStartScopedArea(snapshot, rectangularOnly, whole, nav),
                () => ScopedAreaUnavailableReason(snapshot, false, rectangularOnly, whole, actionMode != "estimate"), kp);
        AddCollapse("Свернуть воздуховоды и изоляцию в м² — по системам", CollapseAreaSystem_Click);
        AddCollapse("Свернуть в м² — одной группой на всё КП", CollapseAreaWhole_Click, whole: true);
        AddCollapse("Свернуть только прямоугольные в м² — по системам", CollapseAreaRectSystem_Click, rectangularOnly: true);
        AddCollapse("Свернуть только прямоугольные в м² — на всё КП", CollapseAreaRectWhole_Click, rectangularOnly: true, whole: true);
        AddEstimateAction("Развернуть м² обратно в строки", ExpandAreaAll_Click, "Undo",
            nav => CanExpandOwnScopedArea(snapshot, forMenuNavigation: nav),
            () => ScopedAreaUnavailableReason(snapshot, undo: true, forMenuNavigation: actionMode != "estimate"), kp);
        Group("Прочее");
        Add("История изменений документа…", ShowHistory_Click, "History", Current);
        Add("Сохранить ссылку на расчёт в папку…", SaveDocumentLink_Click, "Folder", Settled);
        if (kp && _scopedReadNonce is { } archiveNonce)
            Add("Перенести КП в архив…", (_, _) => main.ArchiveOwnedKpFromEstimate(document, this, archiveNonce), "Check",
                () => Current() && main.CanOfferOwnedEstimateKpArchive(document, this, archiveNonce),
                disabledReason: () => "Для архива нужно самостоятельное неподписанное КП без связанных этапов и завершённое сохранение.");
        menu.Items.Add(new Separator());
        if (_scopedReadNonce is not null && SqlRuntimeAdmission.Active && MainWindow.IsEmptyKpTrashCandidate(document))
        {
            var transfer = ContextMenuIcons.Create("Перенести пустое КП в корзину…", "Trash", false, danger: true);
            var hasContents = snapshot.Positions != 0 || snapshot.Systems != 0;
            transfer.ToolTip = hasContents ? "В этом КП есть позиции или разделы. В корзину можно перенести только пустое КП." :
                MainWindow.EmptyKpTrashUnavailable;
            ToolTipService.SetShowOnDisabled(transfer, true);
            menu.Items.Add(transfer);
            if (!hasContents)
                menu.Opened += async (_, _) => await main.EnableProbedEmptyKpTrashAsync(transfer, document,
                    () => menu.IsOpen && ReferenceEquals(_documentActionsMenu, menu) && Current());
            transfer.Click += (_, _) =>
            {
                if (!transfer.IsEnabled || !Current() || !CanTransferDocument) return;
                menu.IsOpen = false;
                _ = main.RunOwnedEmptyKpTrashAsync(document);
            };
        }
        else if (_scopedReadNonce is not null && document.Kind == "dop")
        {
            var delete = ContextMenuIcons.Create("Удалить документ…", "Trash", false, danger: true);
            delete.ToolTip = MainWindow.ScopedDocumentDeleteUnavailable;
            ToolTipService.SetShowOnDisabled(delete, true);
            menu.Items.Add(delete);
            menu.Opened += async (_, _) => await main.EnableProbedEmptyDopTrashAsync(delete, document,
                () => menu.IsOpen && ReferenceEquals(_documentActionsMenu, menu) && Current());
            delete.Click += (_, _) =>
            {
                if (!delete.IsEnabled || !Current()) return;
                menu.IsOpen = false;
                _ = main.RunOwnedEmptyDopTrashAsync(document, delete);
            };
        }
        else Add("Удалить документ…", DeleteContract_Click, "Trash", () => _scopedReadNonce is null && ordinary && Write(false),
            danger: true, disabledReason: _scopedReadNonce is null ? null : () => MainWindow.ScopedDocumentDeleteUnavailable);

        // Re-evaluate the original predicates once after a transient load/save.
        // Never rebind a menu opened for an older revision to a new snapshot.
        if (nonce is not null && Waiting())
        {
            var pending = new System.Windows.Threading.DispatcherTimer
                { Interval = TimeSpan.FromMilliseconds(250) };
            pending.Tick += (_, _) =>
            {
                if (!menu.IsOpen || !ReferenceEquals(_documentActionsMenu, menu) || !SameVisit())
                {
                    pending.Stop();
                    menu.IsOpen = false;
                    return;
                }
                if (Waiting()) return;
                pending.Stop();
                foreach (var update in refresh) update();
            };
            menu.Opened += (_, _) => pending.Start();
            menu.Closed += (_, _) => pending.Stop();
        }
        _documentActionsMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_documentActionsMenu, menu)) _documentActionsMenu = null;
        };
        menu.IsOpen = true;
    }
}
