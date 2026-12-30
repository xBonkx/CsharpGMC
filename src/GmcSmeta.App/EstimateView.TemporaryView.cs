using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// Python kp_editor.py's temporary "Вид" and table zoom. All operations in
/// view projection operations are presentation-only. Explicit row marking uses the shared SQL formatting writer.
/// </summary>
public partial class EstimateView
{
    private string _temporarySort = EstimateViewProjection.DocumentOrder;
    private bool _flatTemporaryView;
    private bool _ordinaryComponentsCollapsed;
    private bool _noPriceTemporaryView;
    private readonly Dictionary<int, int> _frozenTemporaryOrder = new();

    private void EstimateGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_initialEstimateOpening is not null) { e.Handled = true; return; }
        if (EstimateGrid is null) return;
        var keyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        if (keyboard && (Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox ||
            GridEditInteraction.IsEditorInput(Keyboard.FocusedElement as DependencyObject)))
            return; // the active editor owns its native menu
        if (keyboard && GridEditInteraction.HasActiveCellEditor(EstimateGrid))
        {
            e.Handled = true; // focus transfer is not permission to open a row mutation menu
            return;
        }
        var menuVisit = _scopedEstimateVisit;
        var targetCell = ContextMenuTarget.TargetCell(EstimateGrid, e);
        // A keyboard invocation must not fall back to a previously selected row.
        if (keyboard && (!EstimateGrid.IsKeyboardFocusWithin ||
            (EstimateGrid.Items.Count > 0 && (!targetCell.IsValid ||
                !EstimateGrid.SelectedItems.Contains(targetCell.Item) ||
                !ReferenceEquals(EstimateGrid.CurrentItem, targetCell.Item)))))
        {
            e.Handled = true;
            return;
        }
        var hit = ContextMenuTarget.SelectRow<EditableEstimateRow>(EstimateGrid, e);
        if (menuVisit != _scopedEstimateVisit || hit is null && (EstimateGrid.Items.Count > 0 || _rows.Count > 0 ||
            EstimateGrid.SelectedItems.Count > 0))
        {
            e.Handled = true;
            return;
        }
        var selected = hit;
        if (_moveReadbackPending)
        {
            // While a burst is saving, expose only the compatible move
            // commands. The normal menu's write guards remain unchanged.
            OpenQueuedMoveContextMenu(e, selected);
            return;
        }
        var primary = EstimateGrid.SelectedItem as EditableEstimateRow;
        var sameAnchor = ReferenceEquals(selected, primary);
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selection.Any(row => row.IsPendingInsert))
        {
            var draftMenu = new ContextMenu { PlacementTarget = EstimateGrid,
                Placement = keyboard ? PlacementMode.Bottom : PlacementMode.MousePoint };
            if (selection.Length == 1 && _blankBurst is { } burst && CanBufferBlank(selected,burst))
            {
                var append = ContextMenuIcons.Create("Добавить строку","RowPlus",true,"Insert");
                append.Click += (_,_) => { if (ReferenceEquals(_blankBurst,burst) && CanBufferBlank(selected,burst)) AddRow_Click(this,new RoutedEventArgs()); };
                draftMenu.Items.Add(append);
                if (burst.StartsWithSection && CanExtendSection(burst,selected,true))
                {
                    var child = ContextMenuIcons.Create("Добавить подраздел","Indent",true,"Ctrl+Alt+Insert");
                    child.Click += (_,_) => { if (ReferenceEquals(_blankBurst,burst) && CanExtendSection(burst,selected,true)) AddSubsection_Click(this,new RoutedEventArgs()); };
                    draftMenu.Items.Add(child);
                }
            }
            var delete = new MenuItem { Header = selection.Length > 1 ? $"Удалить выделенные ({selection.Length})…" : "Удалить",
                InputGestureText = "Del", IsEnabled = CanDeletePendingDrafts(selection) };
            ContextMenuIcons.Set(delete, "Trash", true);
            delete.Click += (_, _) =>
            {
                if (CanDeletePendingDrafts(selection)) DeletePosition_Click(this, new RoutedEventArgs());
            };
            draftMenu.Items.Add(delete);
            e.Handled = true;
            draftMenu.IsOpen = true;
            return;
        }
        var revision = _serverRevision;
        var document = _estimate;
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        bool RealRowsPresent() => selection.Length <= 32
            ? selection.All(row => row.IsVirtual || _rows.Contains(row))
            : GridRowSequence.MissingReferences(_rows, selection.Where(row => !row.IsVirtual).ToArray()) is null;
        bool SelectionCurrent() => menuVisit == _scopedEstimateVisit && !_detached && IsLoaded && IsEnabled && ReferenceEquals(document, _estimate) &&
            _visibleEstimateMode == "estimate" && contractId == _contractId && connection == _sqlConnectionString &&
            ReferenceEquals(primary, EstimateGrid.SelectedItem) &&
            ContextMenuTarget.MenuScopeCurrent(EstimateGrid, selection, selected) &&
            RealRowsPresent();
        bool CanWrite() => CanAppendImport(revision) && !HasUnsettledCacheWrites;
        var canWrite = CanWrite();
        var realSelected = selected is { IsVirtual: false } && _rows.Contains(selected);
        var allReal = selection.Length > 0 && selection.All(row => !row.IsVirtual) && RealRowsPresent();
        var nSel = selection.Count(r => !r.IsVirtual);
        var singleReal = realSelected && allReal && selection.Length == 1;
        var positionsOnly = allReal && selection.All(row => !row.IsSystem && !row.IsAreaSummary && row.Id > 0);
        var rootsOnly = positionsOnly && selection.All(row =>
            row.Source.ParentPositionId is null && !row.Source.OutOfKp);
        var ordinaryAnchor = singleReal && !selected!.IsAreaSummary;
        var clipboardPreview = ReadClipboardMenuAvailability();
        bool ScopedPasteReady() => _scopedReadNonce is not null && ordinaryAnchor && targetCell.IsValid &&
            (clipboardPreview.Kind == ClipboardMenuKind.InternalHint ? CanStartScopedClipboardRoot(selected) :
                CanPasteScopedNumber(selected!, Field(targetCell.Column)) || CanStartScopedExcelTablePaste(selected));
        bool PasteReady() => _scopedReadNonce is null
            ? CanWrite() && ordinaryAnchor && targetCell.IsValid : ScopedPasteReady();
        var sectionContext = document is not null && singleReal && selected is { IsSystem: true }
            ? CaptureScopedSectionContext(document, selected) : null;
        var positionOrderBasis = document is not null && selected is { IsSystem: false }
            ? CaptureScopedPositionOrderBasis(document, selection) : null;
        bool ScopedOrderReady() => document is not null &&
            (selected is { IsSystem: true }
                ? sectionContext is not null && ScopedSectionContextCurrent(sectionContext, reorder: true)
                : positionOrderBasis is not null && ScopedPositionOrderBasisCurrent(positionOrderBasis));
        bool ScopedRenameReady() => sectionContext is not null &&
            ScopedSectionContextCurrent(sectionContext, reorder: false);
        bool ScopedSystemSmrReady() => sectionContext is not null && !_scopedSystemAmountPromptBusy &&
            ScopedSystemAmountReady(sectionContext);
        var emptyDocument = hit is null && _rows.Count == 0 && selection.Length == 0;
        var menu = new ContextMenu();
        if (HasCellRecovery)
        {
            var recoveryItem = new MenuItem { Header = "Несохранённые правки…" };
            recoveryItem.Click += (_, _) => ShowCellRecoveryReport(Window.GetWindow(this));
            menu.Items.Add(recoveryItem);
            menu.Items.Add(new Separator());
        }
        MenuItem Add(string title, Action action, bool enabled = true, string shortcut = "",
            bool write = true, bool needsAnchor = true, string? glyph = null, bool danger = false,
            Func<bool>? writeGuard = null, ItemsControl? parent = null)
        {
            var item = new MenuItem
            {
                Header = title, IsEnabled = enabled && (!needsAnchor || sameAnchor),
                InputGestureText = shortcut
            };
            if (glyph is not null) ContextMenuIcons.Set(item, glyph, danger);
            item.Click += (_, _) =>
            {
                // No action may silently retarget after a refresh or selection change.
                if (!item.IsEnabled || !SelectionCurrent() ||
                    (write && (writeGuard is not null ? !writeGuard() : (!CanWrite() || revision != _serverRevision))))
                {
                    SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
                    return;
                }
                action();
            };
            (parent ?? menu).Items.Add(item);
            return item;
        }
        void AddScopedPasteHint(MenuItem item)
        {
            if (_scopedReadNonce is null || item.IsEnabled) return;
            item.ToolTip = clipboardPreview.Kind == ClipboardMenuKind.InternalHint
                ? ScopedClipboardPasteHint(clipboardPreview, selected) : ScopedExcelTablePasteHint;
            ToolTipService.SetShowOnDisabled(item, true);
        }
        void ExplainDisabled(MenuItem item, Func<string> reason)
        {
            if (item.IsEnabled) return;
            item.ToolTip = reason();
            ToolTipService.SetShowOnDisabled(item, true);
        }
        string DuplicateDisabledReason()
        {
            if (document?.Locked == true)
                return "Смета подписана и заблокирована.";
            if (_scopedReadNonce is not null)
                return ScopedDuplicateDisabledHint;
            if (!canWrite)
                return "Дождитесь сохранения или обновления сметы.";
            return "Выберите обычные позиции или комплектующие без заголовков и групп.";
        }
        string ToSectionsDisabledReason()
        {
            if (document?.Locked == true)
                return "Смета подписана и заблокирована.";
            if (_scopedReadNonce is not null)
                return "В S-01 выберите обычные верхние позиции КП из допустимых разделов без чужих и вложенных связей.";
            if (!canWrite)
                return "Дождитесь сохранения или обновления сметы.";
            return "Превратить в раздел можно только верхние позиции одной системы.";
        }
        string CopySystemDisabledReason()
        {
            if (document?.Locked == true)
                return "Смета подписана и заблокирована.";
            if (_scopedReadNonce is not null)
                return ScopedSystemSelectionIssue() ?? "Выберите систему или подраздел в обычном КП и дождитесь сохранения. Из этапа можно скопировать систему в другое обычное КП.";
            if (!canWrite)
                return "Дождитесь сохранения или обновления сметы.";
            return "Выберите одну систему или её позицию.";
        }
        async void PasteAtTarget()
        {
            // A numeric clipboard column writes from CurrentCell, not SelectedItem.
            // Never paste into the old cell if the menu was opened on another one.
            if (!targetCell.IsValid || !ReferenceEquals(targetCell.Item, selected) ||
                !EstimateGrid.Columns.Contains(targetCell.Column))
            {
                SetStatus("Выберите конкретную ячейку для вставки.", true);
                return;
            }
            if (!EstimateGrid.CurrentCell.Equals(targetCell))
            {
                if (selection.Length != 1)
                {
                    SetStatus("Для вставки выберите одну начальную ячейку.", true);
                    return;
                }
                EstimateGrid.CurrentCell = targetCell;
            }
            if (!EstimateGrid.CurrentCell.Equals(targetCell) || !PasteReady() ||
                revision != _serverRevision || !SelectionCurrent())
            {
                SetStatus("Ячейка или данные изменились. Повторите вставку.", true);
                return;
            }
            await PasteRowsAsync(clipboardPreview);
        }
        // Python kp_editor._context_menu: тот же порядок и те же подписи.
        bool RootInsertReady() => _scopedReadNonce is not null
            ? BlankInsertActionReady(selected)
            : CanWrite() && revision == _serverRevision;
        Add("Добавить строку", () => AddRow_Click(this, new RoutedEventArgs()),
            _scopedReadNonce is not null ? BlankInsertActionReady(selected) :
            canWrite && (ordinaryAnchor || (singleReal && IsAreaStructuralAnchor(selected!)) || (emptyDocument && CanAutoCreateFirstSection())),
            "Insert", needsAnchor: !emptyDocument, glyph: "RowPlus", writeGuard: RootInsertReady);
        if (realSelected)
        {
            var block = selection.Length > 1 && IsRealCommandSelection(selection, allowAreaSummary: true) &&
                selection.All(row => !row.IsSystem) && IsDragPilot();
            Add("Переместить вверх", () => MoveUp_Click(this, new RoutedEventArgs()),
                canWrite && CanReorderEstimateRows && (selection.Length == 1 || block) || ScopedOrderReady(), "Alt+↑",
                needsAnchor: !block, writeGuard: _scopedReadNonce is null ? null : ScopedOrderReady);
            Add("Переместить вниз", () => MoveDown_Click(this, new RoutedEventArgs()),
                canWrite && CanReorderEstimateRows && (selection.Length == 1 || block) || ScopedOrderReady(), "Alt+↓",
                needsAnchor: !block, writeGuard: _scopedReadNonce is null ? null : ScopedOrderReady);
            if (selected is { IsSystem: true } && selection.Length == 1)
                Add("Переместить раздел…", async () => await MoveSectionToAnchorAsync(),
                    canWrite && CanReorderEstimateRows && IsDragPilot() || ScopedOrderReady(),
                    writeGuard: _scopedReadNonce is null ? null : ScopedOrderReady);
        }
        if (realSelected && selected is { IsSystem: false })
            Add("Добавить комплектующее (без цены)",
                () => AddComponent_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is not null ? CanStartScopedPositionInsert(selected,component:true) :
                    canWrite && ordinaryAnchor && selected is { IsSystem: false }, "Shift+Insert", glyph: "Stage",
                writeGuard: _scopedReadNonce is null ? null : () => CanStartScopedPositionInsert(selected,component:true));
        var catalogNonce = _scopedReadNonce;
        bool CatalogReady() => catalogNonce == _scopedReadNonce && (catalogNonce is null
            ? CanWrite() && revision == _serverRevision
            : menuVisit == _scopedEstimateVisit && CanOpenScopedCatalogFromEstimate());
        // Viewing prices/history needs only the live document owner. A block
        // of real selected rows is not an insertion anchor; use the existing
        // read-only catalog route explicitly, never select a row for the user.
        var catalogBlockBrowse = catalogNonce is not null && allReal && selection.Length > 1;
        Add(catalogNonce is null || !catalogBlockBrowse && HasScopedCatalogInsertCapability ? "Из справочника…" : "Справочник (просмотр)…",
            async () =>
            {
                if(catalogBlockBrowse) await OpenScopedCatalogFromEstimateAsync(browseOnly:true);
                else AddFromCatalog_Click(this, new RoutedEventArgs());
            },
            (ordinaryAnchor || catalogBlockBrowse || catalogNonce is not null && emptyDocument) && CatalogReady(),
            "Ctrl+K", glyph: "Book", needsAnchor: !emptyDocument && !catalogBlockBrowse, writeGuard: CatalogReady);
        var createSystem = Add("Добавить систему", () => AddSection_Click(this, new RoutedEventArgs()), _scopedReadNonce is not null ? CanStartScopedSystemCreate() : canWrite && (ordinaryAnchor || emptyDocument),
            "Ctrl+Shift+Insert", needsAnchor: false, glyph: "Layers",
            writeGuard: _scopedReadNonce is null ? null : CanStartScopedSystemCreate);
        if (_scopedReadNonce is not null) ExplainDisabled(createSystem, ScopedSystemCreateUnavailableReason);
        if (realSelected)
        {
            var createSubsection = Add("Добавить подраздел в систему", () => AddSubsection_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is not null ? CanStartScopedSubsectionCreate() : canWrite && ordinaryAnchor,
                "Ctrl+Alt+Insert", needsAnchor: _scopedReadNonce is null, glyph: "Indent",
                writeGuard: _scopedReadNonce is null ? null : CanStartScopedSubsectionCreate);
            if (_scopedReadNonce is not null) ExplainDisabled(createSubsection, ScopedSystemCreateUnavailableReason);
        }
        menu.Items.Add(new Separator());
        if (realSelected)
            Add(nSel > 1 ? $"Копировать строки ({nSel})" : "Копировать", CopySelectedRows,
                _estimate?.Locked == false && allReal && selection.All(row => !row.IsAreaSummary), "Ctrl+C", write: false, needsAnchor: false, glyph: "Copy");
        if (clipboardPreview.Kind == ClipboardMenuKind.ExternalHint)
        {
            var pasteExternal = Add("Вставить из Excel", PasteAtTarget,
                PasteReady(), "Ctrl+V", glyph: "Download", writeGuard: _scopedReadNonce is null ? null : ScopedPasteReady);
            AddScopedPasteHint(pasteExternal);
            if (realSelected && rootsOnly && !selected!.IsSystem)
                Add(nSel > 1 ? $"Заменить выделенные ({nSel}) строками из Excel"
                        : "Заменить эту строку строками из Excel",
                    async () => await ReplaceRowsAsync(clipboardPreview),
                    _scopedReadNonce is null ? canWrite : CanStartScopedExcelReplacement(selection),
                    "Ctrl+Shift+V", needsAnchor: false, glyph: "Copy",
                    writeGuard: _scopedReadNonce is null ? null : () => CanStartScopedExcelReplacement(selection));
        }
        else if (clipboardPreview.Kind == ClipboardMenuKind.InternalHint && ClipboardRows.Count > 0)
        {
            var pasteInternal = Add($"Вставить скопированные ({ClipboardRows.Count})",
                PasteAtTarget, PasteReady(), "Ctrl+V", glyph: "Download",
                writeGuard: _scopedReadNonce is null ? null : ScopedPasteReady);
            AddScopedPasteHint(pasteInternal);
        }
        else if (clipboardPreview.Kind == ClipboardMenuKind.UnknownText)
        {
            var pasteUnknown = Add("Вставить из буфера обмена", PasteAtTarget,
                PasteReady(), "Ctrl+V", glyph: "Download", writeGuard: _scopedReadNonce is null ? null : ScopedPasteReady);
            AddScopedPasteHint(pasteUnknown);
        }
        if (realSelected && selected is { IsSystem: false })
        {
            bool ScopedDuplicateReady() => _scopedReadNonce is not null && positionsOnly &&
                TryPlanScopedDuplicate(selection) is not null;
            var scopedDuplicateReady = _scopedReadNonce is not null && ScopedDuplicateReady();
            var duplicate = Add(nSel > 1 ? $"Дублировать выделенные ({nSel})" : "Копия строки",
                () => Duplicate_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is null ? canWrite && positionsOnly : scopedDuplicateReady,
                "Ctrl+D", needsAnchor: false, glyph: "Duplicate",
                writeGuard: _scopedReadNonce is null ? null : ScopedDuplicateReady);
            ExplainDisabled(duplicate, DuplicateDisabledReason);
            bool IndentReady(bool makeSub) => _scopedReadNonce is not null
                ? CanStartScopedIndent(selected, makeSub)
                : CanWrite() && CanPlaceEstimateRows && selection.Length == 1 && CanIndentRow(selected, makeSub);
            var makeComponent = selected.Source.ParentPositionId is null;
            var indent = Add(makeComponent ? "Сделать комплектующим строки выше" : "Сделать обычной строкой",
                () => _ = IndentSelectedAsync(makeComponent), IndentReady(makeComponent),
                makeComponent ? "Ctrl+]" : "Ctrl+[", glyph: makeComponent ? "Indent" : "Outdent",
                writeGuard: () => IndentReady(makeComponent));
            ExplainDisabled(indent, () => selection.Length != 1
                ? "Изменить вложенность можно только у одной строки. Снимите остальное выделение."
                : document?.Locked == true ? "Смета подписана и заблокирована."
                : "Вложенность недоступна для выбранной строки или текущего вида сметы. Выберите обычную позицию в порядке КП после завершения записи.");
            var toSections = Add("Превратить в раздел", () => ToSections_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is not null ? CanStartScopedPositionToSection(selection) :
                    canWrite && rootsOnly && selection.All(row => row.Source.SystemId == selected.Source.SystemId),
                needsAnchor: false, glyph: "Layers",
                writeGuard: _scopedReadNonce is null ? null : () => CanStartScopedPositionToSection(selection));
            ExplainDisabled(toSections, ToSectionsDisabledReason);
            Add("Перенести в другую систему…", () => MoveSection_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is not null ? CanStartScopedPositionTransferFromPicker(selection) : canWrite && positionsOnly && CanPlaceEstimateRows,
                "Ctrl+M", needsAnchor: false, glyph: "Layers",
                writeGuard: _scopedReadNonce is null ? null : () => CanStartScopedPositionTransferFromPicker(selection));
            if ((canWrite || _scopedReadNonce is not null) && CanStartPriceLike() && ordinaryAnchor && sameAnchor && !selected.IsSub &&
                selected.Source is { ParentPositionId: null, OutOfKp: false } source &&
                !string.IsNullOrWhiteSpace(source.Name) &&
                (PriceLikeBatchPlan.PositivePrice(source.Price) || PriceLikeBatchPlan.PositivePrice(source.PurchasePrice)) &&
                _estimate is { } snapshot)
            {
                var sourceId = selected.Id;
                var priceNonce = _scopedReadNonce;
                var priceCursor = _scopedCursor;
                var priceOriginals = _scopedCells;
                var priceFinancial = _scopedEstimateFinancial;
                bool PriceContextCurrent() => menuVisit == _scopedEstimateVisit &&
                    ReferenceEquals(snapshot, _estimate) && priceNonce == _scopedReadNonce && CanStartPriceLike() &&
                    (priceNonce is null ? CanWrite() && revision == _serverRevision :
                        ReferenceEquals(priceCursor, _scopedCursor) &&
                        ReferenceEquals(priceOriginals, _scopedCells) &&
                        ReferenceEquals(priceFinancial, _scopedEstimateFinancial));
                var prices = new MenuItem { Header = "Цена для одинаковых строк" };
                var notice = new MenuItem { Header = "Поиск одинаковых строк…", IsEnabled = false };
                prices.Items.Add(notice);
                menu.Items.Add(prices);
                bool started = false;
                prices.SubmenuOpened += async (senderItem, args) =>
                {
                    if (started || !ReferenceEquals(args.OriginalSource, prices)) return;
                    started = true;
                    bool Current() => menu.IsOpen && SelectionCurrent() && PriceContextCurrent();
                    if (!Current()) { notice.Header = "Данные изменились. Откройте меню заново."; return; }
                    try
                    {
                        // Only the immutable published document goes to the worker, never grid rows.
                        var preview = await Task.Run(() => PriceLikeBatchPlan.Preview(snapshot.PositionsInOrder, sourceId));
                        if (!Current()) { notice.Header = "Данные изменились. Откройте меню заново."; return; }
                        var culture = CultureInfo.GetCultureInfo("ru-RU");
                        void AddPrice(string field, string caption, decimal price, int count)
                        {
                            if (count == 0) return;
                            bool Ready() => PriceContextCurrent() &&
                                (priceNonce is null || ScopedPriceLikeReady(preview, field));
                            Add($"{caption} {price.ToString("N2", culture)} ₽ — всем таким же строкам ({count})",
                                () => _ = SavePriceLikeAsync(sourceId, field, preview.ExpectedPlan(field), SelectionCurrent),
                                count <= PriceLikeBatchPlan.MaxChanges && Ready(), glyph: field == "price" ? "Check" : null,
                                writeGuard: Ready, parent: prices);
                        }
                        AddPrice("price", "Цену", preview.ClientPrice, preview.ClientCount);
                        if (preview.PurchasePrice is decimal purchase)
                            AddPrice("purchase_price", "Закупочную цену", purchase, preview.PurchaseCount);
                        if (prices.Items.Count > 1) prices.Items.Remove(notice);
                        else notice.Header = "Нет одинаковых строк с другой ценой";
                    }
                    catch (Exception ex)
                    {
                        prices.Items.Clear();
                        notice.Header = "Не удалось сравнить цены: " + ex.Message;
                        prices.Items.Add(notice);
                    }
                };
            }
        }
        if (realSelected)
        {
            var copySystem = Add("Копировать систему…", () => CopySection_Click(this, new RoutedEventArgs()),
                _scopedReadNonce is not null ? CanStartScopedSystemCopy(selected) :
                    canWrite && ordinaryAnchor && CopySourceSystem(selected) is not null,
                needsAnchor: _scopedReadNonce is null, glyph: "Copy",
                writeGuard: _scopedReadNonce is null ? null : () => CanStartScopedSystemCopy(selected));
            ExplainDisabled(copySystem, CopySystemDisabledReason);
            if (selected is { IsSystem: true, IsVirtual: false })
            {
                Add("Переименовать систему", () => RenameSection_Click(this, new RoutedEventArgs()),
                    canWrite && ordinaryAnchor || ScopedRenameReady(), "F2", glyph: "Edit",
                    writeGuard: _scopedReadNonce is null ? null : ScopedRenameReady);
                if (sectionContext is not null && document?.SmrMode == "systems")
                    Add("Изменить сумму СМР системы…", () => _ = EditScopedSystemAmountAsync(sectionContext),
                        ScopedSystemSmrReady(), glyph: "Edit", writeGuard: ScopedSystemSmrReady);
            }
        }
        if (selected is { IsAreaSummary: true, IsVirtual: false })
        {
            bool AreaRowReady() => document is not null && singleReal && CanExpandOwnScopedArea(document, selected.Id);
            var expandArea = Add("Развернуть эту строку м² обратно", () =>
            {
                if (_scopedReadNonce is not null) _ = ExpandOwnScopedAreaAsync(selected.Id, SelectionCurrent);
                else ExpandArea(selected.Id);
            }, _scopedReadNonce is null ? canWrite && singleReal : AreaRowReady(),
                glyph: "Undo", writeGuard: _scopedReadNonce is null ? null : AreaRowReady);
            if (_scopedReadNonce is not null && document is not null)
                ExplainDisabled(expandArea, () => singleReal && sameAnchor
                    ? ScopedAreaUnavailableReason(document, undo: true)
                    : "Выберите одну итоговую строку м² и откройте меню заново.");
        }
        if (document is not null && EstimateColorIds(document, selection) is { Length: > 0 } colorIds)
        {
            var colors = ContextMenuIcons.Create("Цвет строки", "Edit");
            colors.IsEnabled = FillEstimateColorItems(colors.Items, document, revision, selection, colorIds, SelectionCurrent);
            menu.Items.Add(colors);
        }
        menu.Items.Add(new Separator());
        if (realSelected)
        {
            var bulkPositions = nSel > 1 && positionsOnly;
            var areaDelete=singleReal && selected!.IsAreaSummary && _scopedReadNonce is not null;
            var singleRow = ordinaryAnchor || areaDelete;
            var scopedCopy = _scopedReadNonce is not null && singleRow && selected is { IsSystem: true };
            Add(scopedCopy && CanDeleteOwnScopedSystemCopy(selected) ? "Удалить свою копию системы…" : bulkPositions ? $"Удалить выделенные ({nSel})…" : "Удалить",
                singleRow && selected is { IsSystem: true }
                    ? () => DeleteSection_Click(this, new RoutedEventArgs())
                    : () => DeletePosition_Click(this, new RoutedEventArgs()),
                scopedCopy ? CanDeleteScopedSection(selected) :
                    (singleRow || bulkPositions) && (positionsOnly || areaDelete ? CanQueuePositionDelete(selection) : canWrite), "Del",
                needsAnchor: !bulkPositions, glyph: "Trash", danger: true,
                writeGuard: scopedCopy ? () => CanDeleteScopedSection(selected) :
                    positionsOnly || areaDelete ? () => CanQueuePositionDelete(selection) : null);
        }
        // Python: висячий разделитель в конце меню не рисуется.
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator)
            menu.Items.RemoveAt(menu.Items.Count - 1);
        ContextMenuTarget.OpenRowMenu(EstimateGrid, e, menu);
    }

    private void OpenQueuedMoveContextMenu(ContextMenuEventArgs e, EditableEstimateRow? selected)
    {
        e.Handled = true;
        if (!CanQueueContextMove || selected is null || !IsLiveDragRow(selected)) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (!DragSelectionCurrent(selection) || !selection.Contains(selected) ||
            (selection.Any(r => r.IsSystem) && (selection.Length != 1 || !selected.IsSystem))) return;
        var lease = PinMovePicker();
        if (lease is null) return;
        var preview = lease.Preview;
        var menu = new ContextMenu { PlacementTarget = EstimateGrid,
            Placement = e.CursorLeft < 0 && e.CursorTop < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint };
        // Closed may occur before MenuItem.Click. Release the menu pin on the
        // next dispatcher turn; each modal handler takes its own pin.
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(new Action(() => lease.Dispose()),
            System.Windows.Threading.DispatcherPriority.Background);
        void AddMove(string title, Action run, string shortcut = "")
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcut };
            item.Click += (_, _) =>
            {
                if (!CanQueueContextMove || !ReferenceEquals(preview, _movePreview) ||
                    !DragSelectionCurrent(selection))
                {
                    SetStatus("Выбор или данные изменились. Откройте меню снова.", true);
                    return;
                }
                // Release the menu pin synchronously before opening a dialog.
                lease.Dispose();
                run();
            };
            menu.Items.Add(item);
        }
        AddMove("Переместить вверх", () => MoveUp_Click(this, new RoutedEventArgs()), "Alt+↑");
        AddMove("Переместить вниз", () => MoveDown_Click(this, new RoutedEventArgs()), "Alt+↓");
        if (selected.IsSystem)
            AddMove("Переместить раздел…", QueueSectionJumpFromPicker);
        else
            AddMove("Перенести в другую систему…", QueuePositionMoveFromPicker, "Ctrl+M");
        try { menu.IsOpen = true; }
        catch { lease.Dispose(); throw; }
    }

    // Python common.view_button: «Группировка» и «Сортировка» — два отдельных меню
    // у двух кнопок; выбор меняет только вид таблицы, не порядок строк в КП.
    private void GroupMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        void SetGrouping(string mode)
        {
            if (!CanChangeEstimateView()) return;
            _temporaryGroupMode = mode;
            _flatTemporaryView = mode == "list";
            if (mode is EstimateGroups.Same or EstimateGroups.Type)
                _flatTemporaryView = false;
            _frozenTemporaryOrder.Clear();
            _frozenGroupedOrder.Clear();
            ApplyFilter();
        }
        var modes = new (string Key, string Title)[]
        {
            ("kp", "По системам — как в КП"),
            (EstimateGroups.Same, "Одинаковые позиции вместе — редактировать сразу все"),
            (EstimateGroups.Type, "По типу изделия — воздуховоды, клапаны, решётки…"),
            ("list", "Одним списком, без систем"),
        };
        var contract = _contractId;
        GridSortMenu.ShowGrouping(button, modes, _flatTemporaryView ? "list" : _temporaryGroupMode,
            () => !_detached && _contractId == contract && _visibleEstimateMode == "estimate",
            SetGrouping, ResetView, CollapseNestedRows, ExpandAllRows);
    }

    private bool CanChangeEstimateView()
    {
        if (_detached || _estimate is null) return false;
        if (_bulkInsertPreview is not null)
        {
            SetStatus("Дождитесь сверки вставленных строк с SQL Server.", false);
            return false;
        }
        if (!HasActiveEstimateEdit()) return true;
        SetStatus("Завершите редактирование ячейки перед изменением вида.", true);
        return false;
    }

    

    private void CollapseNestedRows()
    {
        if (!CanChangeEstimateView()) return;
        _ordinaryComponentsCollapsed = true;
        // Python collapse_nested keeps system/type headings open, but folds
        // their nested area summaries and combined duplicate-position groups.
        // ApplyFilter uses these sets, not EditableEstimateRow.IsCollapsed alone.
        _collapsedSectionIds.Clear();
        _estimateSearchDisclosure.ExpandSearchSections();
        _collapsedTypeKeys.Clear();
        _expandedGroupKeys.Clear();
        _expandedAreaSummaries.Clear();
        foreach (var row in _rows)
        {
            if (row.IsSystem) row.IsCollapsed = false;
            else if (row.IsAreaSummary) row.IsCollapsed = true;
        }
        ApplyFilter();
    }

    private void ExpandAllRows()
    {
        if (!CanChangeEstimateView()) return;
        _ordinaryComponentsCollapsed = false;
        // Python tree.expandAll: expand real systems, area rows, type headings
        // and every synthetic multi-position group in the current projection.
        _collapsedSectionIds.Clear();
        _estimateSearchDisclosure.ExpandSearchSections();
        _collapsedTypeKeys.Clear();
        _expandedGroupKeys.Clear();
        foreach (var row in _rows)
        {
            if (row.IsSystem) row.IsCollapsed = false;
            else if (row.IsAreaSummary)
            {
                _expandedAreaSummaries.Add(row.Id);
                row.IsCollapsed = false;
            }
        }
        ApplyFilter(expandAllGroups: true);
    }

    // Resolve only actual positions of the captured document; virtual group IDs
    // are never SQL targets. Section selection matches the materials policy.
    private static long[] EstimateColorIds(EstimateDocument snapshot, IReadOnlyList<EditableEstimateRow> selection)
    {
        if (selection.Count == 0 || selection.Any(row => row.IsPendingInsert || row.IsTypeHeader))
            return Array.Empty<long>();
        var byId = snapshot.Rows.Where(row => !row.IsSystem && row.Id > 0).ToDictionary(row => (long)row.Id);
        var bySystem = byId.Values.Where(row => !row.IsSub && !row.OutOfKp)
            .ToLookup(row => row.SystemId, row => (long)row.Id);
        var ids = new HashSet<long>();
        foreach (var row in selection)
        {
            if (row.IsGroup)
            {
                if (row.GroupMemberIds.Any(id => !byId.ContainsKey(id))) return Array.Empty<long>();
                ids.UnionWith(row.GroupMemberIds);
            }
            else if (row.IsSystem)
                ids.UnionWith(bySystem[row.Source.SystemId]);
            else
            {
                if (row.IsVirtual || !byId.ContainsKey(row.Id)) return Array.Empty<long>();
                ids.Add(row.Id);
            }
        }
        return ids.Order().ToArray();
    }

    private bool FillEstimateColorItems(ItemCollection items, EstimateDocument snapshot, string revision,
        EditableEstimateRow[] selection, long[] ids, Func<bool> selectionCurrent)
    {
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var nonce = _scopedReadNonce;
        var cursor = _scopedCursor;
        var originals = _scopedCells;
        var inlineStages = _inlineStagesOn;
        var stageSnapshot = inlineStages ? _inlineStagesData : null;
        string[] GroupKeys() => selection.Where(row => row.IsGroup).Select(row => row.GroupKey)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        long[] SystemIds() => selection.Where(row => row.IsSystem && !row.IsGroup && !row.IsTypeHeader)
            .Select(row => (long)row.Source.SystemId).Distinct().Order().ToArray();
        var groupKeys = GroupKeys();
        var systemIds = SystemIds();
        var visit = _scopedEstimateVisit;
        var source = EstimateGrid.ItemsSource;
        bool OwnerCurrent() => !_detached && !_doc.IsStage && ReferenceEquals(snapshot, _estimate) &&
            visit == _scopedEstimateVisit && ReferenceEquals(source, EstimateGrid.ItemsSource) &&
            contract == _contractId && connection == _sqlConnectionString && revision == _serverRevision &&
            nonce == _scopedReadNonce && inlineStages == _inlineStagesOn &&
            ReferenceEquals(stageSnapshot, _inlineStagesOn ? _inlineStagesData : null) &&
            (nonce is null || ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(originals, _scopedCells)) &&
            GroupKeys().SequenceEqual(groupKeys) && SystemIds().SequenceEqual(systemIds);
        bool ViewCurrent() => selectionCurrent() && OwnerCurrent();
        bool Current() => ViewCurrent() && EstimateColorIds(snapshot, selection).SequenceEqual(ids);
        bool CanWriteColor() => ids.Length > 0 &&
            (nonce is not null
                ? groupKeys.Length + systemIds.Length <= SqlNoteWriteBatchAdapter.MaxEstimateColorPositions &&
                    EstimateWriteStateCurrent() && !GridEditInteraction.HasActiveCellEditor(EstimateGrid) &&
                    ScopedColorReady(snapshot, ids)
                : CanAppendImport(revision) && !HasUnsettledCacheWrites);
        bool CanApply() => Current() && CanWriteColor();
        FillRowColorItems(items, async color =>
        {
            if (!CanApply())
            {
                SetStatus("Выбор или исходный цвет изменились. Откройте меню снова.", true);
                return;
            }
            if (nonce is not null)
            {
                // Once clicked, the original mounted rows own the command.
                // Moving the selection during preparation is not a cancellation.
                bool TargetsCurrent() => OwnerCurrent() && IsLoaded && IsEnabled && EstimateTablePanel.IsVisible &&
                    EstimateGrid.Items.OfType<EditableEstimateRow>().ToHashSet(ReferenceEqualityComparer.Instance)
                        .IsSupersetOf(selection) && EstimateColorIds(snapshot, selection).SequenceEqual(ids);
                await SaveScopedColorAsync(snapshot, ids, color, groupKeys, systemIds,
                    () => TargetsCurrent() && CanWriteColor(), TargetsCurrent);
                return;
            }
            var baseline = _cellWriteBaselineRevision == revision &&
                _cellWriteBaseline?.ContractId == contract ? _cellWriteBaseline : null;
            if (baseline is null)
            {
                SetStatus("Не подтверждён исходный снимок цвета строк. Обновите смету.", true);
                return;
            }
            await RunEstimateMutationAsync("Сохранение цвета строк…", expected =>
            {
                if (expected != revision)
                    return SqlServerDatabase.SaveResult.Fail("Смета изменилась. Повторите действие.", expected);
                var result = SqlServerCostOperations.SetCostFormatting(connection, contract, ids,
                    "cost_color", color, expected, baseline);
                return result.WriteReceipt ?? new SqlServerDatabase.SaveResult(true, null, result.Revision);
            }, color.Length == 0 ? "Цвет снят" : "Цвет строк сохранён", Current);
        }, CanApply);
        // The caller resolved these targets on this same synchronous opening.
        // The click rechecks the selection before freezing its targets.
        return ViewCurrent() && CanWriteColor();
    }

    private void EstimateColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _estimate is not { } snapshot || _doc.IsStage ||
            !(_scopedReadNonce is not null ? ScopedEstimateReady(snapshot) : CanAppendImport(_serverRevision)) ||
            GridEditInteraction.HasActiveCellEditor(EstimateGrid)) return;
        var revision = _serverRevision;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var selectedIds = EstimateColorIds(snapshot, selection);
        if (selectedIds.Length == 0)
        {
            SetStatus("Выделите позиции, систему или группу для изменения цвета.", true);
            return;
        }
        if (_scopedReadNonce is not null && selectedIds.Length > SqlNoteWriteBatchAdapter.MaxEstimateColorPositions)
        {
            SetStatus($"Выбрано {selectedIds.Length} строк; предел атомарной заливки S-01 — {SqlNoteWriteBatchAdapter.MaxEstimateColorPositions}.", true);
            return;
        }
        bool SelectionCurrent() => EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
            .SequenceEqual(selection, ReferenceEqualityComparer.Instance) &&
            selection.All(row => EstimateGrid.Items.Contains(row));
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        FillEstimateColorItems(menu.Items, snapshot, revision, selection, selectedIds, SelectionCurrent);
        menu.IsOpen = true;
    }

    private void SortMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var sorts = new (string Key, string Title)[]
        {
            (EstimateViewProjection.DocumentOrder, "Исходный порядок (как в КП)"),
            (EstimateViewProjection.ByNumber, "По номеру позиции (по возрастанию)"),
            (EstimateViewProjection.ByName, "По названию (А → Я)"),
            (EstimateViewProjection.ByAmount, "По сумме — дорогие сверху"),
            (EstimateViewProjection.ByPrice, "По цене — дорогие сверху"),
            (EstimateViewProjection.ByQuantity, "По количеству — больше сверху"),
            (EstimateViewProjection.ByColor, "По цвету")
        };
        // Include the actual header-selected direction when it is not one of
        // the default toolbar choices; do not falsely check the opposite sort.
        var current = _temporarySort;
        if (current != EstimateViewProjection.DocumentOrder && !sorts.Any(option => option.Key == current))
        {
            var field = EstimateViewProjection.SortField(current);
            var label = sorts.FirstOrDefault(option => option.Key == field).Title ?? "По выбранной колонке";
            var direction = EstimateViewProjection.IsDescending(current) ? "по убыванию" : "по возрастанию";
            sorts = sorts.Append((current, $"Текущая сортировка: {label.Split('—')[0].Trim()} ({direction})")).ToArray();
        }
        var contract = _contractId;
        GridSortMenu.Show(button, sorts, current, EstimateViewProjection.DocumentOrder,
            () => !_detached && _contractId == contract && _visibleEstimateMode == "estimate",
            SetTemporarySort, frozenOrder: true, additionalCommands:AddScopedColorOrderItem);
    }

    

    private void NoPriceFilter_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeEstimateView()) return;
        _noPriceTemporaryView = !_noPriceTemporaryView;
        _frozenTemporaryOrder.Clear();
        _frozenGroupedOrder.Clear();
        ApplyFilter();
    }

    private void ResetView_Click(object sender, RoutedEventArgs e) => ResetView();

    private void ResetView()
    {
        if (!CanChangeEstimateView()) return;
        ResetTemporaryView();
        ApplyFilter();
    }

    private void ResetTemporaryView()
    {
        _temporarySort = EstimateViewProjection.DocumentOrder;
        _temporaryGroupMode = EstimateViewProjection.DocumentOrder;
        _flatTemporaryView = false;
        _ordinaryComponentsCollapsed = false;
        _noPriceTemporaryView = false;
        _frozenTemporaryOrder.Clear();
        _frozenGroupedOrder.Clear();
    }

    private void RefreshTemporaryViewControls()
    {
        if (NoPriceFilterButton is null || ResetViewButton is null ||
            GroupButton is null || SortButton is null) return;

        var missing = _rows.Count(r => r.HasNoPrice);
        NoPriceFilterButton.Content = $"Без цены: {missing}";
        NoPriceFilterButton.Visibility = missing > 0 || _noPriceTemporaryView
            ? Visibility.Visible : Visibility.Collapsed;
        NoPriceFilterButton.Background = _noPriceTemporaryView
            ? new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE))
            : Brushes.White;
        NoPriceFilterButton.BorderBrush = _noPriceTemporaryView
            ? new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB))
            : new SolidColorBrush(Color.FromRgb(0xD0, 0xD7, 0xE2));
        var groupOn = _flatTemporaryView ||
            _temporaryGroupMode != EstimateViewProjection.DocumentOrder;
        var sortOn = _temporarySort != EstimateViewProjection.DocumentOrder;
        RefreshEstimateSortIndicators();
        var active = groupOn || sortOn || _noPriceTemporaryView || _ordinaryComponentsCollapsed;
        ResetViewButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        // Python sync_view_button: подпись кнопки постоянна, активный вид подсвечен синим.
        StyleBlue(GroupButton, groupOn);
        StyleBlue(SortButton, sortOn);
        SortButton.ToolTip = sortOn
            ? "Сортировка временная. Вернуть — «Исходный порядок»"
            : "Порядок строк на экране";
        GroupButton.ToolTip = groupOn
            ? "Временная группировка. Порядок строк в КП, Excel и печати не меняется"
            : "Как показать строки: по системам, одинаковые вместе, по типу, списком";
    }

    private void StyleBlue(Button button, bool on)
    {
        button.FontWeight = FontWeights.Normal;
        if (on)
        {
            button.Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xF0, 0xFE));
            button.BorderBrush = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            button.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x40, 0xAF));
        }
        else
        {
            // Restore each button's own style; only the active view has a blue border.
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
            button.ClearValue(Control.ForegroundProperty);
        }
    }

    private void EstimateView_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control ||
            e.OriginalSource is not DependencyObject source ||
            EstimateGrid is null || !IsInside(source, EstimateGrid))
            return;

        ChangeEstimateZoom(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private bool TryZoomShortcut(KeyEventArgs e, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.Control || EstimateGrid is null ||
            !EstimateGrid.IsKeyboardFocusWithin ||
            Keyboard.FocusedElement is TextBox) return false;
        var delta = e.Key switch
        {
            Key.OemPlus or Key.Add => 1,
            Key.OemMinus or Key.Subtract => -1,
            Key.D0 or Key.NumPad0 => 0,
            _ => int.MinValue
        };
        if (delta == int.MinValue) return false;
        ChangeEstimateZoom(delta);
        e.Handled = true;
        return true;
    }

    private void ChangeEstimateZoom(int step)
    {
        var old = Math.Clamp(_uiSettings.TableZoom, 0.8, 1.8);
        var next = step == 0 ? 1.0
            : Math.Clamp(Math.Round(old + step * 0.1, 2), 0.8, 1.8);
        if (Math.Abs(old - next) < 0.001)
        {
            SetStatus($"Масштаб таблицы {Math.Round(next * 100)} % — предел", false);
            return;
        }
        _uiSettings.TableZoom = next;
        ApplyEstimateZoom();
        SaveEstimateUiSettings();
        SetStatus($"Масштаб таблицы {Math.Round(next * 100)} % · Ctrl + 0 — обычный", false);
    }

    private void ApplyEstimateZoom()
    {
        if (EstimateGrid is null) return;
        var zoom = EstimateVisualPolicy.NormalizeZoom(_uiSettings.TableZoom);
        var baseSize = (double)FindResource("UiBodySize");
        var headerRatio = (double)FindResource("UiEstimateHeaderZoomRatio");
        var font = EstimateVisualPolicy.TableFont(baseSize, headerRatio, zoom);
        EstimateGrid.FontSize = font.Body;
        if (EstimateColumnsButton is not null)
        {
            EstimateColumnsButton.ToolTip = $"Какие столбцы показывать\nМасштаб таблицы: {Math.Round(zoom * 100)} % · Ctrl+колесо, Ctrl+0 — сброс";
            System.Windows.Automation.AutomationProperties.SetHelpText(EstimateColumnsButton,
                $"Масштаб таблицы: {Math.Round(zoom * 100)} %. Ctrl+0 — сброс.");
        }
        var baseHeader = TryFindResource(typeof(DataGridColumnHeader)) as Style;
        var header = new Style(typeof(DataGridColumnHeader))
        {
            BasedOn = baseHeader
        };
        header.Setters.Add(new Setter(Control.FontSizeProperty, font.Header));
        EstimateGrid.ColumnHeaderStyle = header;

        // Python common.set_alignment: headers follow the delegate alignment.
        // Base each column style on the current zoomed header; never override
        // the semantic colours of dynamically added stage columns.
        Style AlignedHeader(HorizontalAlignment alignment)
        {
            var style = new Style(typeof(DataGridColumnHeader)) { BasedOn = header };
            style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, alignment));
            return style;
        }
        var center = AlignedHeader(HorizontalAlignment.Center);
        var right = AlignedHeader(HorizontalAlignment.Right);
        var left = AlignedHeader(HorizontalAlignment.Left);
        foreach (var column in EstimateGrid.Columns)
        {
            var stageIndex = _inlineStageColumns.IndexOf(column);
            if (stageIndex >= 0)
            {
                column.HeaderStyle = CreateInlineStageHeaderStyle(stageIndex,
                    stageIndex == _inlineStageColumns.Count - 1);
                continue;
            }
            column.HeaderStyle = column.Header?.ToString() switch
            {
                "№" or "Ед." or "Кол-во" => center,
                "Цена" or "Сумма" or "Закупка" or "Работа за ед." or "Работа всего" => right,
                _ => left
            };
        }
    }
}
