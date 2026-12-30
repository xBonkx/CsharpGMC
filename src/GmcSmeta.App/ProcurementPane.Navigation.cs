using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private readonly GridGroupExpansion<string> _procurementGroups = new(StringComparer.Ordinal);

    private static string? ProcurementGroupKey(ToggleButton toggle) =>
        (toggle.DataContext as CollectionViewGroup)?.Items.OfType<ProcurementPreviewRow>().FirstOrDefault()?.GroupIdentity;

    private void RestoreProcurementGroup(ToggleButton toggle)
    {
        var key = ProcurementGroupKey(toggle);
        if (key is null) toggle.IsChecked = true;
        else _procurementGroups.Restore(key, expanded => toggle.IsChecked = expanded);
    }

    private void ProcurementGroupToggle_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle) RestoreProcurementGroup(toggle);
    }

    private void ProcurementGroupToggle_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ToggleButton toggle) RestoreProcurementGroup(toggle);
    }

    private void ProcurementGroupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || ProcurementGroupKey(toggle) is not string key) return;
        _procurementGroups.Record(key, toggle.IsChecked == true);
    }

    private void ClearProcurementSearch_Click(object sender, RoutedEventArgs e)
    {
        GridSearchDebounce.ClearAndFocus(ProcurementSearchBox);
    }

    private void ProcurementFilterLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ProcurementChips is null || ProcurementFilterTail is null) return;
        var stacked = e.NewSize.Width < 1170;
        Grid.SetColumnSpan(ProcurementChips, stacked ? 2 : 1);
        Grid.SetRow(ProcurementFilterTail, stacked ? 1 : 0);
        Grid.SetColumn(ProcurementFilterTail, stacked ? 0 : 1);
        Grid.SetColumnSpan(ProcurementFilterTail, stacked ? 2 : 1);
    }

    private static ContextMenu ToolbarMenu(object sender) => new()
    {
        PlacementTarget = sender as UIElement,
        Placement = PlacementMode.Bottom
    };

    private static void MenuAction(ContextMenu menu, string label, RoutedEventHandler action,
        string? glyph = null, bool danger = false, string shortcut = "", bool enabled = true)
    {
        var item = glyph is null ? new MenuItem { Header = label } :
            ContextMenuIcons.Create(label, glyph, shortcut: shortcut, danger: danger);
        item.IsEnabled = enabled;
        item.Click += action;
        menu.Items.Add(item);
    }

    private static void MenuChoice(ContextMenu menu, string label, bool selected, Action action)
    {
        var item = new MenuItem { Header = label, IsCheckable = true, IsChecked = selected };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    // Every selected row needs its own displayed original. Only the order
    // dialogue may collect the additional fields for its existing atomic group.
    private bool TryGetScopedBulkField(ProcurementPreviewRow[] selected, SqlProcurementField field,
        out SqlProcurementFieldOriginal[] originals, bool reviewedOrder = false)
    {
        originals = [];
        if (!CanStartScopedBuyCell || GridEditInteraction.HasPendingEdit(BuyGrid) ||
            _scopedBuySnapshot is not { } basis ||
            selected.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
            !CurrentBuyingSelection(selected)) return false;
        return TryGetValidatedScopedBulkField(basis, selected, field, out originals, reviewedOrder);
    }

    // Only the synchronous menu opening reuses this local proof. Every click and
    // other caller goes through the full selection/row-membership check above.
    private sealed record ScopedBulkFieldSelection(ProcurementPreviewRow[] Rows,
        SqlServerProcurement.ScopedBuySnapshot Basis, SqlWriteFeedCursor? Observed,
        object? ItemsSource, object AllRows, int Attachment, int Generation, long SelectionVersion);

    private bool ScopedBulkFieldSelectionCurrent(ScopedBulkFieldSelection proof) =>
        CanStartScopedBuyCell && !GridEditInteraction.HasPendingEdit(BuyGrid) &&
        ReferenceEquals(proof.Basis, _scopedBuySnapshot) && ReferenceEquals(proof.Observed, _scopedBuyHistoryCursor) &&
        ReferenceEquals(proof.ItemsSource, BuyGrid.ItemsSource) && ReferenceEquals(proof.AllRows, _allRows) &&
        proof.Attachment == _attachmentGeneration && proof.Generation == _reloadGeneration &&
        proof.SelectionVersion == _scopedBuySelectionVersion;

    private ScopedBulkFieldSelection? CaptureScopedBulkFieldSelection(ProcurementPreviewRow[] selected)
    {
        if (!CanStartScopedBuyCell || GridEditInteraction.HasPendingEdit(BuyGrid) ||
            _scopedBuySnapshot is not { } basis ||
            selected.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions) return null;
        var proof = new ScopedBulkFieldSelection(selected, basis, _scopedBuyHistoryCursor,
            BuyGrid.ItemsSource, _allRows, _attachmentGeneration, _reloadGeneration, _scopedBuySelectionVersion);
        return !CurrentBuyingSelection(selected) || !ScopedBulkFieldSelectionCurrent(proof) ? null : proof;
    }

    private bool TryGetValidatedScopedBulkField(SqlServerProcurement.ScopedBuySnapshot basis,
        ProcurementPreviewRow[] selected, SqlProcurementField field,
        out SqlProcurementFieldOriginal[] originals, bool reviewedOrder = false)
    {
        originals = [];
        var reviewed = basis.ReviewedRows;
        // Direct text groups require the full ordinary-root owner. The existing
        // order dialogue keeps its independent reviewed-order route.
        var directTextBulk = !reviewedOrder &&
            (field is SqlProcurementField.Responsible or SqlProcurementField.InvoiceRef or SqlProcurementField.OrderRef or
                SqlProcurementField.Note or SqlProcurementField.Replacement);
        if (directTextBulk && (selected.Length < 2 || reviewed is not null ||
            !basis.WriteScope || !basis.ProjectionAdmitted || basis.Cursor.IsPartial ||
            HasUnsubmittedBuyDetails())) return false;
        // A confirmed bulk readback can replace the row under the lower
        // details form. Do not start it over input that has not been submitted.
        if (reviewed is null && (field is SqlProcurementField.Stage or SqlProcurementField.DueDate) &&
            HasUnsubmittedBuyDetails()) return false;
        if (reviewed is not null && (!basis.WriteScope || HasUnsubmittedBuyDetails() ||
            field is not (SqlProcurementField.Stage or SqlProcurementField.DueDate or SqlProcurementField.Supplier) &&
            (!reviewedOrder || !ScopedOrderFields.Contains(field)))) return false;
        if (field == SqlProcurementField.DueDate)
        {
            if (!basis.TryCaptureDueDates(selected.Select(r =>
                    r.SnapshotRow?.PositionId == r.PositionId ? r.SnapshotRow : null).ToArray(), out var dates))
                return false;
            originals = dates.ToArray();
            return true;
        }
        var found = new SqlProcurementFieldOriginal[selected.Length];
        for (var i = 0; i < selected.Length; i++)
        {
            if (!basis.Originals.TryGetValue((selected[i].PositionId, field), out var original) ||
                original.ProtocolEpoch != basis.Cursor.ProtocolEpoch ||
                (reviewed is not null || field == SqlProcurementField.Supplier || directTextBulk) &&
                    (original.PositionId != selected[i].PositionId || original.ContractId != basis.ContractId ||
                     original.Field != field || selected[i].SnapshotRow is not { Work: false } ||
                     selected[i].SnapshotRow?.ProcurementId != original.ProcurementId) ||
                reviewed is not null && !reviewed.Includes(original.PositionId, original.ProcurementId)) return false;
            if (directTextBulk && (selected[i].SnapshotRow is not
                    { PositionId: > 0, ProcurementId: > 0, Work: false, ParentPositionId: null, OutOfKp: false } native ||
                native.PositionId != selected[i].PositionId || original.Identity.SystemId != native.SystemId ||
                original.Identity.ParentId is not null || original.Identity.StageSourceId is not null ||
                original.NativeParentId is not null || original.LegalOutOfKp != false || original.LegalBase is not null ||
                original.LegalOwner is not { Kind: "kp", Schema32Fixture: true, Locked: false, StageOf: null,
                    BaseContractId: null, AgreementId: null, AnnexNumber: "", Form: "" or "kp" } ||
                !original.Value.MatchesNative(field switch
                {
                    SqlProcurementField.Responsible => native.Responsible,
                    SqlProcurementField.InvoiceRef => native.InvoiceRef,
                    SqlProcurementField.OrderRef => native.OrderRef,
                    SqlProcurementField.Replacement => native.Replacement,
                    _ => native.Note
                }) || field == SqlProcurementField.OrderRef && original.Companion?.MatchesNative(native.Stage)!=true)) return false;
            found[i] = original;
        }
        if (directTextBulk && (found.Select(o=>o.PositionId).Distinct().Count()!=found.Length ||
            found.Select(o=>o.ProcurementId).Distinct().Count()!=found.Length)) return false;
        originals = found;
        return true;
    }

    private bool PopulateScopedBulkStatusMenu(ContextMenu menu, ProcurementPreviewRow[] selection,
        bool includeSupplier = false)
    {
        if (_scopedBuySnapshot is not { } basis) return false;
        var openingProof = CaptureScopedBulkFieldSelection(selection);
        bool TryGetOpeningField(SqlProcurementField field, out SqlProcurementFieldOriginal[] originals)
        {
            originals = [];
            return openingProof is not null && ReferenceEquals(openingProof.Basis, basis) &&
                ScopedBulkFieldSelectionCurrent(openingProof) &&
                TryGetValidatedScopedBulkField(openingProof.Basis, openingProof.Rows, field, out originals);
        }
        var hasStage = TryGetOpeningField(SqlProcurementField.Stage, out var stages);
        var hasDue = TryGetOpeningField(SqlProcurementField.DueDate, out var dates);
        var hasResponsible = TryGetOpeningField(SqlProcurementField.Responsible, out var responsible);
        var hasBulkInvoice = TryGetOpeningField(SqlProcurementField.InvoiceRef, out var bulkInvoices);
        var hasBulkOrder = TryGetOpeningField(SqlProcurementField.OrderRef, out var bulkOrders);
        var hasBulkNote = TryGetOpeningField(SqlProcurementField.Note, out var bulkNotes);
        var hasBulkReplacement = TryGetOpeningField(SqlProcurementField.Replacement, out var bulkReplacements);
        var hasOrder = TryGetScopedOrderOriginals(selection, out _);
        var hasShop = hasOrder && TryGetScopedShopSupplier(basis, out _);
        var hasReceipt = CanOpenScopedReceipt(selection);
        var hasObjectReturn=CanOpenScopedObjectReturn(selection);
        var thirdCandidate=hasReceipt && ReceiptContextReady(selection,out var receiptMode) &&
            receiptMode==ProcurementMovementDialog.ReceiptMode.ScopedThird;
        SqlServerProcurement.ThirdReceiptOffer? thirdOffer=null;
        var thirdItems=new List<MenuItem>(2);
        SqlProcurementFieldOriginal[] suppliers = [];
        var hasSupplier = includeSupplier && TryGetScopedSupplierSelection(selection, out suppliers);
        var canRequest = includeSupplier && !_controlExportBusy && ScopedBuyReportReady;
        var hasInvoice = includeSupplier && selection is [var row] && ReferenceEquals(row, SelectedHistoryRow()) &&
            CanEditScopedBuyInvoice();
        if (!hasStage && !hasDue && !hasResponsible && !hasBulkInvoice && !hasBulkOrder && !hasBulkNote && !hasBulkReplacement && !hasOrder && !hasSupplier && !hasReceipt && !hasObjectReturn && !canRequest && !hasInvoice) return false;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selectionVersion = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var owner = Window.GetWindow(this);

        bool IsCurrentContext() => ReferenceEquals(basis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
            generation == _reloadGeneration &&
            selectionVersion == _scopedBuySelectionVersion;

        bool IsCurrent(SqlProcurementField field, SqlProcurementFieldOriginal[] originals) =>
            IsCurrentContext() && visit == _controlExportVisibilityGeneration &&
            owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
            TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current);

        if (includeSupplier)
        {
            MenuAction(menu, "Поставщик для выделенных…", (_, _) =>
            {
                if (IsCurrent(SqlProcurementField.Supplier, suppliers))
                    AssignScopedBuySupplier(selection);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "Building", enabled: hasSupplier);
            MenuAction(menu, "Заявка поставщику…", async (_, _) =>
            {
                if (IsCurrentContext() && visit == _controlExportVisibilityGeneration &&
                    owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
                    CurrentBuyingSelection(selection))
                    await OpenScopedSupplierRequestAsync();
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "File", enabled: canRequest);
            if (!hasBulkInvoice) AddScopedBuyInvoiceAction(menu, selection);
            menu.Items.Add(new Separator());
        }

        void Submit(SqlProcurementField field, SqlProcurementFieldOriginal[] originals, string input)
        {
            var textLabel = field switch
            {
                SqlProcurementField.Responsible => "Ответственный",
                SqlProcurementField.InvoiceRef => "Номер счёта",
                SqlProcurementField.OrderRef => "Номер заказа",
                SqlProcurementField.Note => "Примечание закупки",
                SqlProcurementField.Replacement => "Замена",
                _ => null
            };
            var recovery = textLabel is null ? null :
                $"Договор ID {basis.ContractId} · позиции: {string.Join(", ",originals.Select(o=>o.PositionId))}\n{textLabel}: {input}";
            void Recover()
            {
                if (recovery is not null && input.Length!=0 && owner is { IsLoaded: true })
                    ShowBuyRecoveryText(owner, "Результат не подтверждён. Сохраните введённый текст и сверьте текущие данные; не повторяйте запись до сверки.\n\n"+recovery);
            }
            if (!IsCurrent(field, originals))
            { SetStatus("Данные или выбор изменились. Откройте меню заново."); Recover(); return; }
            try
            {
                var command = SqlProcurementFieldCommand.CreateOwnedSchema32Group(_scopedBuyNonce!,
                    originals, Guid.NewGuid(), _scopedBuySession,
                    originals.ToDictionary(o => o.PositionId, _ => input), _snapshotDay, Guid.NewGuid());
                if (textLabel is not null && command.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)))
                { SetStatus("Нет изменений."); return; }
                // The same adapter checks the whole operation's domain budget
                // before queue admission; no rebase, prefix or second FIFO.
                var submitted = textLabel is not null
                    ? SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent,command),basis,reviewedEdit:true,recoveryInput:recovery)
                    : basis.ReviewedRows is null ? SubmitScopedBuyCommand(command, basis) :
                    SubmitScopedBuyCommand(command, basis, reviewedEdit: true);
                if (!submitted) { SetStatus("Контекст закупок изменился."); Recover(); }
            }
            catch (Exception ex) { SetStatus(ex.Message); Recover(); }
        }

        foreach (var option in StageOptions)
        {
            var code = option.Code;
            MenuAction(menu, option.Label, (_, _) => Submit(SqlProcurementField.Stage, stages, code),
                enabled: hasStage);
        }
        menu.Items.Add(new Separator());
        MenuAction(menu, "Ожидаем поставку к…", (_, _) =>
        {
            if (!IsCurrent(SqlProcurementField.DueDate, dates))
            { SetStatus("Данные или выбор изменились. Откройте меню заново."); return; }
            var common = dates[0].InputText;
            var initial = dates.All(original => original.InputText == common) ? common : "";
            var prompt = new PromptDialog("Ожидаем поставку",
                "Дата: 25.11, 25.11.2026 или +7. Пустое поле оставит сроки без изменений.", initial, affectedRows: dates.Length)
            { Owner = owner };
            if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.Value) && prompt.Value != initial)
                Submit(SqlProcurementField.DueDate, dates, prompt.Value);
        }, "History", enabled: hasDue);
        var dated = dates.Count(original => original.Value.Value is DateTime);
        MenuAction(menu, "Очистить срок поставки…", (_, _) =>
        {
            if (!IsCurrent(SqlProcurementField.DueDate, dates))
            { SetStatus("Данные или выбор изменились. Откройте меню заново."); return; }
            if (MessageBox.Show(owner!, $"Убрать срок поставки у выбранных позиций? Позиций со сроком: {dated}.",
                "Срок поставки", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                Submit(SqlProcurementField.DueDate, dates, "");
        }, enabled: hasDue && dated > 0);
        void AddDirectTextActions(SqlProcurementField field, SqlProcurementFieldOriginal[] originals,
            string title, string setAction, string clearAction, string entry, string clearQuestion, string countLabel,
            string setNotice = "", string clearNotice = "")
        {
            MenuAction(menu, setAction, (_, _) =>
            {
                if (!IsCurrent(field, originals))
                {SetStatus("Данные или выбор изменились. Откройте меню заново.");return;}
                var common=originals[0].InputText;
                var initial=originals.All(o=>o.InputText==common)?common:"";
                var multiline=field is SqlProcurementField.Note or SqlProcurementField.Replacement;
                var lengthHint=multiline?"":" (до 128 символов)";
                var prompt=new PromptDialog(title,
                    $"{entry} для {originals.Length} позиций{lengthHint}. Пустое поле не изменяет данные.{setNotice}",
                    initial,affectedRows:originals.Length,multiline:multiline){Owner=owner};
                // WPF can normalize line endings in the displayed text. Merely
                // opening and accepting the field must not rewrite native multiline text.
                var published=prompt.RawValue;
                if(prompt.ShowDialog()==true && !string.IsNullOrWhiteSpace(prompt.Value) && prompt.RawValue!=published)
                    Submit(field,originals,prompt.RawValue);
            });
            var assigned=originals.Count(o=>o.InputText.Length!=0);
            MenuAction(menu, clearAction, (_, _) =>
            {
                if (!IsCurrent(field, originals))
                {SetStatus("Данные или выбор изменились. Откройте меню заново.");return;}
                if(MessageBox.Show(owner!,$"{clearQuestion} у выбранных {originals.Length} позиций? {countLabel}: {assigned}.{clearNotice}",
                    title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
                    Submit(field,originals,"");
            },enabled:assigned>0);
        }
        if (hasResponsible)
            AddDirectTextActions(SqlProcurementField.Responsible,responsible,"Ответственный",
                "Ответственный для выделенных…","Снять ответственного…","Введите ответственного","Снять ответственного","Назначено");
        if (hasBulkInvoice)
            AddDirectTextActions(SqlProcurementField.InvoiceRef,bulkInvoices,"Номер счёта",
                "Номер счёта для выделенных…","Очистить номер счёта…","Введите номер счёта","Очистить номер счёта","Заполнено");
        if (hasBulkOrder)
            AddDirectTextActions(SqlProcurementField.OrderRef,bulkOrders,"Номер заказа",
                "Номер заказа для выделенных…","Очистить номер заказа…","Введите номер заказа","Очистить номер заказа","Заполнено",
                " Этап «Не заказано», «Не заказываем» или «План» станет «Заказано», остальные этапы сохранятся.",
                " Этапы закупок не изменятся.");
        if (hasBulkNote)
            AddDirectTextActions(SqlProcurementField.Note,bulkNotes,"Примечание закупки",
                "Примечание закупки для выделенных…","Очистить примечание закупки…","Введите примечание закупки","Очистить примечание закупки","Заполнено",
                " Текст заменит примечание всех выбранных позиций. Замена и другие реквизиты не меняются.",
                " Замена останется без изменений.");
        if (hasBulkReplacement)
            AddDirectTextActions(SqlProcurementField.Replacement,bulkReplacements,"Замена",
                "Замена для выделенных…","Очистить замену…","Указать замену","Очистить замену","Заполнено",
                " Текст заменит поле «Замена» всех выбранных позиций. Примечание и другие реквизиты не изменятся.",
                " Примечание останется без изменений.");
        MenuAction(menu, "Заказ / оплата…", (_, _) =>
        {
            if (IsCurrentContext() && visit == _controlExportVisibilityGeneration &&
                owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) && CurrentBuyingSelection(selection))
                OpenScopedBuyOrder(selection);
            else SetStatus("Данные или выбор изменились. Откройте меню заново.");
        }, "File", shortcut: "F4", enabled: hasOrder);
        void AddReceipt(string label, string defaultDocument = "", string? glyph = null)
        {
            MenuAction(menu, label, async (_, _) =>
            {
                if (IsCurrentContext() && visit == _controlExportVisibilityGeneration &&
                    owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
                    CanOpenScopedReceipt(selection) && (!thirdCandidate || thirdOffer is not null))
                    await OpenScopedReceiptAsync(selection, defaultDocument, thirdOffer);
                else SetStatus("Приход доступен только для одной актуальной позиции с разрешённым сценарием склада.");
            }, glyph, enabled: hasReceipt && !thirdCandidate);
            if(thirdCandidate && menu.Items[menu.Items.Count-1] is MenuItem item)
            {
                thirdItems.Add(item);
                item.ToolTip="Проверяются два исходных прихода…";
                ToolTipService.SetShowOnDisabled(item,true);
            }
        }
        AddReceipt("Пришло на склад…", glyph: "Download");
        MenuAction(menu, "Отдать в цех…", (_, _) =>
        {
            if (IsCurrentContext() && visit == _controlExportVisibilityGeneration &&
                owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) && CurrentBuyingSelection(selection))
                OpenScopedBuyShop(selection);
            else SetStatus("Данные или выбор изменились. Откройте меню заново.");
        }, "Settings", enabled: hasShop);
        // Same as the legacy «in» action: only prefill the editable document.
        AddReceipt("Изготовлено → на склад…", "из цеха");
        if(thirdCandidate)
        {
            bool CurrentThird()=>menu.IsOpen && IsCurrentContext() && visit==_controlExportVisibilityGeneration &&
                owner is { IsLoaded:true } && ReferenceEquals(owner,Window.GetWindow(this)) &&
                !_openingScopedReceipt && ReceiptContextReady(selection,out var mode) &&
                mode==ProcurementMovementDialog.ReceiptMode.ScopedThird;
            BindScopedMovementOfferProbe<SqlServerProcurement.ThirdReceiptOffer>(menu,thirdItems,CurrentThird,async token=>
            {
                if(_scopedBuyNonce is not {} nonce || _scopedBuyHistoryCursor is not {} observed)return null;
                var offer=await SqlServerProcurement.CaptureThirdReceiptOfferAsync(_connectionString,nonce,basis,observed,
                    selection[0].PositionId,token);
                return CurrentThird() && _scopedBuyHistoryCursor is {} current &&
                    offer.MatchesScreen(nonce,basis,current,selection[0].PositionId)?offer:null;
            },offer=>thirdOffer=offer,"Не удалось подтвердить два исходных прихода.");
        }

        SqlServerProcurement.ObjectReturnOffer? returnOffer=null;
        MenuAction(menu,"Возврат с объекта…",(_,_) =>
        {
            if(IsCurrentContext() && visit==_controlExportVisibilityGeneration &&
                owner is {IsLoaded:true} && ReferenceEquals(owner,Window.GetWindow(this)) &&
                CanOpenScopedObjectReturn(selection) && returnOffer is {} offer)
                OpenScopedObjectReturn(selection,offer);
            else SetStatus("Возврат доступен только для одной подтверждённой независимой выдачи.");
        },enabled:false);
        if(menu.Items[menu.Items.Count-1] is MenuItem returnItem)
        {
            returnItem.ToolTip=hasObjectReturn?"Проверяются исходные приход и выдача…":"Требуется одна независимая выданная позиция КП.";
            ToolTipService.SetShowOnDisabled(returnItem,true);
            if(hasObjectReturn)
            {
                bool CurrentReturn()=>menu.IsOpen && IsCurrentContext() && visit==_controlExportVisibilityGeneration &&
                    owner is {IsLoaded:true} && ReferenceEquals(owner,Window.GetWindow(this)) && CanOpenScopedObjectReturn(selection);
                BindScopedMovementOfferProbe<SqlServerProcurement.ObjectReturnOffer>(menu,[returnItem],CurrentReturn,async token=>
                {
                    if(_scopedBuyNonce is not {} nonce || _scopedBuyHistoryCursor is not {} observed)return null;
                    var offer=await SqlServerProcurement.CaptureObjectReturnOfferAsync(_connectionString,nonce,basis,observed,
                        selection[0].PositionId,token);
                    return CurrentReturn() && _scopedBuyHistoryCursor is {} current &&
                        offer.MatchesScreen(nonce,basis,current,selection[0].PositionId)?offer:null;
                },offer=>returnOffer=offer,"Не удалось подтвердить исходную независимую выдачу.");
            }
        }
        return true;
    }

    // One menu-local probe lifecycle for both bounded stock offers. No grid
    // scans, no enabled command while a native check is pending or stale.
    private static void BindScopedMovementOfferProbe<TOffer>(ContextMenu menu,IReadOnlyList<MenuItem> items,
        Func<bool> current,Func<CancellationToken,Task<TOffer?>> prepare,Action<TOffer> publish,string failure)
        where TOffer:class
    {
        var cancellation=new CancellationTokenSource();
        var started=false;
        void CloseProbe(object sender,RoutedEventArgs args)
        {
            menu.Opened-=Probe;
            menu.Closed-=CloseProbe;
            cancellation.Cancel();
            if(!started)cancellation.Dispose();
        }
        async void Probe(object sender,RoutedEventArgs args)
        {
            menu.Opened-=Probe;started=true;
            try
            {
                if(!current())return;
                var offer=await prepare(cancellation.Token);
                if(offer is null || !current())return;
                publish(offer);
                foreach(var item in items){item.ToolTip=null;item.IsEnabled=true;}
            }
            catch(OperationCanceledException){}
            catch(SqlWriteDependencyException ex){if(current())foreach(var item in items)item.ToolTip=ex.Message;}
            catch(Exception){if(current())foreach(var item in items)item.ToolTip=failure;}
            finally{menu.Closed-=CloseProbe;cancellation.Dispose();}
        }
        menu.Closed+=CloseProbe;
        menu.Opened+=Probe;
    }

    private void ProcurementStatusMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            var scopedMenu = ToolbarMenu(sender);
            if (PopulateScopedBulkStatusMenu(scopedMenu,
                GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray()))
                scopedMenu.IsOpen = true;
            return;
        }
        if (!CanStartOperation || SelectedBuyingIds().Count == 0) return;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var ids = SelectedBuyingIds().OrderBy(id => id).ToArray();
        bool CurrentSelection()
        {
            if (CanStartOperation && _attachmentGeneration == attachment && _revision == revision &&
                _reloadGeneration == generation && CurrentBuyingSelection(selection) &&
                SelectedBuyingIds().OrderBy(id => id).SequenceEqual(ids)) return true;
            SetStatus("Данные или выбор изменились. Откройте меню заново.");
            return false;
        }

        var menu = ToolbarMenu(sender);
        foreach (var option in StageOptions)
        {
            var code = option.Code;
            MenuAction(menu, option.Label, async (_, _) =>
            {
                if (CurrentSelection())
                    await ApplyBulkProcAsync(null, code == "none" ? "" : code, "Статус обновлён");
            });
        }
        menu.Items.Add(new Separator());
        void Movement(string label, string kind, string? glyph = null, string document = "") =>
            MenuAction(menu, label, (_, _) =>
            {
                if (CurrentSelection() && GridSelectionScope.Primary(BuyGrid) is ProcurementPreviewRow row &&
                    ids.Contains(row.PositionId))
                    _ = OpenMovementDialogAsync(row, kind, defaultDocument: document);
            }, glyph, enabled: GridSelectionScope.Primary(BuyGrid) is ProcurementPreviewRow selected &&
                                ids.Contains(selected.PositionId));

        Movement("На складе — пришло…", "in");
        Movement("Выдано на объект…", "out");
        Movement("Возврат с объекта…", "back");
        Movement("Возврат поставщику…", "back_supplier");
        Movement("Изготовлено → на склад…", "in", document: "из цеха");
        MenuAction(menu, "Ожидаем поставку к…", (s, e) =>
        {
            if (CurrentSelection()) ProcurementBulkDue_Click(s, e);
        }, "History");
        menu.IsOpen = true;
    }

    private async void ProcurementBulkDue_Click(object sender, RoutedEventArgs e)
    {
        if (!CanStartOperation || SelectedBuyingIds().Count == 0) return;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var ids = SelectedBuyingIds().ToArray();
        var prompt = new PromptDialog("Ожидаем поставку", "Дата: 25.11, 25.11.2026 или +7 (пусто — очистить)", "", allowDefault: false)
        { Owner = Window.GetWindow(this) };
        if (prompt.ShowDialog() != true) return;
        if (!CanStartOperation || _revision != revision || attachment != _attachmentGeneration ||
            generation != _reloadGeneration || !CurrentBuyingSelection(selection) ||
            !SelectedBuyingIds().SequenceEqual(ids))
        { SetStatus("Данные или выбор изменились. Повторите назначение срока."); return; }
        if (!ProcurementDisplay.TryParseDue(prompt.Value, DateTime.Today, out var due))
        {
            SetStatus("Некорректная дата поставки.");
            return;
        }
        await ApplyBulkProcAsync(null, null, "Срок поставки обновлён", due, due is null);
    }

    private void ProcurementGroupMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var attachment = _attachmentGeneration;
        GridSortMenu.ShowGrouping(button, ProcurementViewPlanner.Modes, _viewMode,
            () => IsLoaded && IsVisible && attachment == _attachmentGeneration && !_batchBusy,
            key => { _viewMode = key; RequestBuyFilter(); },
            reset: () => { _viewMode = _viewSort = "kp"; RequestBuyFilter(); }, nameWrap: true);
    }

    private void ProcurementSortMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var attachment = _attachmentGeneration;
        GridSortMenu.Show(button, ProcurementViewPlanner.Sorts, _viewSort, "kp",
            () => IsLoaded && IsVisible && attachment == _attachmentGeneration && !_batchBusy,
            key => { _viewSort = key; RequestBuyFilter(); });
    }

    // «Ещё» and the row's right-click menu share the same exact one-row route.
    private void AddScopedBuyInvoiceAction(ContextMenu menu, ProcurementPreviewRow[] selected)
    {
        var invoiceBasis = _scopedBuySnapshot;
        var invoiceSelection = _scopedBuySelectionVersion;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var visit = _controlExportVisibilityGeneration;
        var owner = Window.GetWindow(this);
        var row = selected is [var only] ? only : null;
        SqlProcurementFieldOriginal? exact = null;
        var offered = row is not null && ReferenceEquals(row, SelectedHistoryRow()) &&
            CanEditScopedBuyInvoice() && TryGetScopedBuyOriginal(row, "invoice_ref", out exact);
        MenuAction(menu, "Номер счёта…", (_, _) =>
        {
            if (offered && row is not null && ReferenceEquals(row, SelectedHistoryRow()) &&
                owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
                ReferenceEquals(invoiceBasis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                generation == _reloadGeneration && invoiceSelection == _scopedBuySelectionVersion &&
                visit == _controlExportVisibilityGeneration && CurrentBuyingSelection(selected) &&
                CanEditScopedBuyInvoice() && TryGetScopedBuyOriginal(row, "invoice_ref", out var current) &&
                ReferenceEquals(exact, current))
                EditScopedBuyInvoice();
            else SetStatus("Данные или выбор изменились. Откройте меню заново.");
        }, enabled: offered);
    }

    private void ProcurementMore_Click(object sender, RoutedEventArgs e)
    {
        if (_batchBusy) return;
        var menu = ToolbarMenu(sender);
        var canWrite = CanStartOperation;
        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        var ids = SelectedBuyingIds();
        var extraSelected = ids.Count > 0 && selected.All(row => row.OutOfKp && !row.IsSub);
        var singleExtra = selected.Length == 1 && extraSelected;
        var revision = _revision;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var menuVisit = _controlExportVisibilityGeneration;
        var primary = GridSelectionScope.Primary(BuyGrid);
        var rows = _allRows;
        RoutedEventHandler Guard(RoutedEventHandler action) => (s, args) =>
        {
            if (CanStartOperation && _revision == revision && attachment == _attachmentGeneration &&
                generation == _reloadGeneration && ReferenceEquals(rows, _allRows) &&
                ReferenceEquals(primary, GridSelectionScope.Primary(BuyGrid)) &&
                (selected.Length == 0 ? !GridSelectionScope.HasSelection(BuyGrid) : CurrentBuyingSelection(selected)))
                action(s, args);
            else SetStatus("Данные или выбор изменились. Откройте меню заново.");
        };
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Докупили (нет в смете)…", Guard(ProcurementAddExtra_Click), "Plus",
                enabled: canWrite && (selected.Length == 0 || ids.Count == 1));
        else
        {
            var createBasis = _scopedBuySnapshot;
            var createSelection = _scopedBuySelectionVersion;
            MenuAction(menu, "Докупили (нет в смете)…", async (_, _) =>
            {
                if (ReferenceEquals(createBasis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                    generation == _reloadGeneration && createSelection == _scopedBuySelectionVersion &&
                    CanAddScopedExtra(selected))
                    await AddScopedExtraAsync(selected);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "Plus", enabled: CanAddScopedExtra(selected));
        }
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Изменить докупленное…", Guard(ProcurementEditExtra_Click), "Edit", enabled: canWrite && singleExtra);
        else
        {
            var editBasis = _scopedBuySnapshot;
            var editSelection = _scopedBuySelectionVersion;
            MenuAction(menu, "Изменить докупленное…", async (_, _) =>
            {
                if (ReferenceEquals(editBasis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                    generation == _reloadGeneration && editSelection == _scopedBuySelectionVersion &&
                    CanEditScopedExtra(selected))
                    await EditScopedExtraAsync(selected);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "Edit", enabled: CanEditScopedExtra(selected));
        }
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Удалить докупленное…", Guard(ProcurementDeleteExtra_Click), "Trash", danger: true,
                enabled: canWrite && extraSelected);
        else
        {
            var deleteBasis = _scopedBuySnapshot;
            var deleteSelection = _scopedBuySelectionVersion;
            MenuAction(menu, "Удалить докупленное…", async (_, _) =>
            {
                if (ReferenceEquals(deleteBasis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                    generation == _reloadGeneration && deleteSelection == _scopedBuySelectionVersion &&
                    CanDeleteScopedExtras(selected))
                    await DeleteScopedExtrasAsync(selected);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "Trash", danger: true, enabled: CanDeleteScopedExtras(selected));
        }
        MenuAction(menu, "Допсоглашение из докупленного…", Guard(ProcurementExtraDop_Click), "FilePlus",
            enabled: canWrite && _allRows.Any(row => row.OutOfKp && !row.IsSub));
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Отдать в цех…", Guard(ProcurementToShop_Click), "Settings", enabled: canWrite && ids.Count > 0);
        else
        {
            var shopBasis = _scopedBuySnapshot;
            var shopSelection = _scopedBuySelectionVersion;
            var shopOwner = Window.GetWindow(this);
            MenuAction(menu, "Отдать в цех…", (_, _) =>
            {
                if (ReferenceEquals(shopBasis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                    generation == _reloadGeneration && menuVisit == _controlExportVisibilityGeneration &&
                    shopSelection == _scopedBuySelectionVersion && shopOwner is { IsLoaded: true } &&
                    ReferenceEquals(shopOwner, Window.GetWindow(this)) && CurrentBuyingSelection(selected))
                    OpenScopedBuyShop(selected);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "Settings", enabled: shopBasis is not null && TryGetScopedShopSupplier(shopBasis, out _) &&
                TryGetScopedOrderOriginals(selected, out _));
        }
        MenuAction(menu, "Заявка в цех (печать)…", ProcurementShopOrder_Click, "File",
            enabled: !_controlExportBusy && (_scopedBuyNonce is null || ScopedBuyReportReady));
        menu.Items.Add(new Separator());
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Заказ / оплата…", Guard(ProcurementOrder_Click), "File", shortcut: "F4", enabled: canWrite && ids.Count > 0);
        else
        {
            var basis = _scopedBuySnapshot;
            var orderSelection = _scopedBuySelectionVersion;
            MenuAction(menu, "Заказ / оплата…", (_, _) =>
            {
                if (ReferenceEquals(basis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
                    generation == _reloadGeneration && menuVisit == _controlExportVisibilityGeneration &&
                    orderSelection == _scopedBuySelectionVersion && CurrentBuyingSelection(selected))
                    OpenScopedBuyOrder(selected);
                else SetStatus("Данные или выбор изменились. Откройте меню заново.");
            }, "File", shortcut: "F4", enabled: TryGetScopedOrderOriginals(selected, out _));
        }
        if (_scopedBuyNonce is null)
            MenuAction(menu, "Загрузить контроль оборудования из Excel…", Guard(ImportPlan_Click), "Upload", enabled: canWrite);
        else
            MenuAction(menu, "Предпросмотр импорта контроля из Excel…", ImportPlan_Click, "Upload",
                enabled: !_ownedSheetPreviewBusy && ScopedBuyReportReady);
        MenuAction(menu, "Сохранить в Excel / PDF…", ProcurementExport_Click, "Download",
            enabled: !_controlExportBusy && (_scopedBuyNonce is null || ScopedBuyReportReady));
        MenuAction(menu, _pendingScopedBuy is null ? "Обновить" : "Сверить запись закупок", ProcurementRefresh_Click, "Refresh");
        if (_scopedBuyNonce is not null)
        {
            AddScopedBuyInvoiceAction(menu, selected);
            var undoStep = ScopedBuyHistoryTop(true);
            var redoStep = ScopedBuyHistoryTop(false);
            // Hiding and returning can leave both the snapshot and stack unchanged.
            bool HistoryMenuCurrent() => menuVisit == _controlExportVisibilityGeneration &&
                attachment == _attachmentGeneration && generation == _reloadGeneration;
            MenuAction(menu, "Отменить мою правку закупок", (_, _) =>
            {
                if (HistoryMenuCurrent())
                    RunScopedBuyHistory(true, undoStep);
                else SetStatus("История закупок изменилась. Откройте меню заново.");
            }, enabled: HistoryMenuCurrent() && CanScopedBuyHistory(true));
            MenuAction(menu, "Повторить мою правку закупок", (_, _) =>
            {
                if (HistoryMenuCurrent())
                    RunScopedBuyHistory(false, redoStep);
                else SetStatus("История закупок изменилась. Откройте меню заново.");
            }, enabled: HistoryMenuCurrent() && CanScopedBuyHistory(false));
        }
        menu.Items.Add(new Separator());
        MenuChoice(menu, "Только незакрытые", _openOnly, () => { _openOnly = !_openOnly; RequestBuyFilter(); });
        MenuChoice(menu, "Без закупочной цены", _missingCost, () => { _missingCost = !_missingCost; RequestBuyFilter(); });
        MenuChoice(menu, "Показать денежные колонки", _showMoney, () =>
        {
            _showMoney = !_showMoney;
            var visibility = _showMoney ? Visibility.Visible : Visibility.Collapsed;
            ProcCostColumn.Visibility = ProcPriceColumn.Visibility = ProcMarginColumn.Visibility = visibility;
        });
        MenuAction(menu, "Как в КП (сброс вида)", (_, _) =>
        {
            _viewMode = _viewSort = "kp";
            RequestBuyFilter();
        });
        menu.IsOpen = true;
    }

    private async void ProcurementSaveDetails_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null) { SaveScopedBuyDetails(); return; }
        if (!CanStartOperation || SelectedHistoryRow() is not ProcurementPreviewRow row || !CurrentDetailTarget(row))
        {
            SetStatus("Выбор или данные изменились. Проверьте поля выбранной позиции.");
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;
        var replacement = ReplacementDetail.Text.Trim();
        var responsible = ResponsibleDetail.Text.Trim();
        var direct = DirectDetail.IsChecked == true;
        if (responsible.Length > 128)
        {
            SetStatus("Ответственный: не более 128 символов.");
            return;
        }

        SaveDetailButton.IsEnabled = false;
        try
        {
            if (!CurrentDetailTarget(row))
                throw new InvalidOperationException("Поля относятся к другой позиции. Запись не начата.");
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.SetProc(
                _connectionString, _contractId, new[] { row.PositionId }, null, null, null,
                null, null, null, replacement, null, direct, revision, responsible: responsible, documentBaseline: operation.WriteBaseline));

            if (!result.Saved) { SetStatus("Не сохранено: " + result.Error); await TryReloadAsync(preserveStatus: true); return; }
            await RefreshCommittedBuyRowsAsync(new[] { row.PositionId }, result.Revision,
                committedBaseline: result.CommittedDocumentBaseline);
            SetStatus("Данные позиции сохранены.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Сохранение не подтверждено: " + ex.Message);
            await TryReloadAsync(preserveStatus: true);
        }
        finally
        {

            SaveDetailButton.IsEnabled = _snapshotCanWrite && SelectedHistoryRow() is { } selected && CurrentDetailTarget(selected);
        }
    }
}
