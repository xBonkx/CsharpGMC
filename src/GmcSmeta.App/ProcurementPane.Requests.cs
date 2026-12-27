using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Supplier request and workshop commands, isolated from shared WPF code.</summary>
public partial class ProcurementPane
{
    private async void ProcurementSupplierRequest_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            await OpenScopedSupplierRequestAsync();
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;
        SetStatus("Подготовка заявки поставщику…");
        try
        {
            var snapshot = await Task.Run(() => ProcurementRequestPlanner.ReadReport(
                _connectionString, _contractId, ProcurementRequestPlanner.ReportKind.Supplier, operation.Revision,
                documentBaseline: operation.WriteBaseline));
            if (!operation.IsCurrent()) return;
            var selectedSupplier = (GridSelectionScope.Primary(BuyGrid) as ProcurementPreviewRow)?.Supplier ?? "";
            var dialog = new ProcurementRequestDialog(
                snapshot.Document, snapshot.Rows, snapshot.Children,
                snapshot.Number, selectedSupplier)
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || !dialog.FileSaved)
            {
                SetStatus("Формирование заявки отменено.");
                return;
            }
            if (dialog.MarkedIds.Count > 0)
            {
                var marked = dialog.MarkedIds.ToArray();
                var allowed = snapshot.Rows.Where(row => row.PositionId > 0 && !row.Work &&
                    !row.OutOfKp && !snapshot.Children.Contains(row.PositionId))
                    .Select(row => row.PositionId).ToHashSet();
                if (marked.Distinct().Count() != marked.Length || marked.Any(id => !allowed.Contains(id)))
                {
                    SetStatus("Excel сохранён, но статусы не изменены: позиции не соответствуют снимку заявки.");
                    return;
                }
                var requestNumber = dialog.RequestNumber;
                var revision = operation.BeginWrite();
                var saved = await Task.Run(() => SqlServerProcurement.SetProc(
                    _connectionString, _contractId, marked, null, "ordered",
                    $"Заявка №{(string.IsNullOrWhiteSpace(requestNumber) ? "б/н" : requestNumber)}",
                    null, null, null, null, null, null, revision, documentBaseline: operation.WriteBaseline));
                if (!saved.Saved)
                {
                    SetStatus("Excel сохранён, но строки НЕ отмечены заказанными: " + saved.Error +
                        ". Обновите закупки и проверьте данные перед повтором.");
                    await TryReloadAsync(preserveStatus: true);
                    return;
                }

                await RefreshCommittedBuyRowsAsync(marked, saved.Revision, committedBaseline: saved.CommittedDocumentBaseline);
                SetStatus($"Заявка сохранена; отмечено «Заказано»: {marked.Length} позиций.");
            }
            else
                SetStatus("Заявка Excel сохранена без изменения статусов закупок.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Ошибка заявки: " + ex.Message +
                ". При ошибке после сохранения файла проверьте состояния позиций.");
            await TryReloadAsync(preserveStatus: true);
        }

    }

    private async Task OpenScopedSupplierRequestAsync()
    {
        void RefuseCurrentRequest()
        {
            // Do not replace the status of an already running report or write,
            // or let a retired pane report against a different owner.
            if (!_controlExportBusy && !_batchBusy && _pendingScopedBuy is null &&
                _buyCellSession is null && !_ownedSheetPreviewBusy && IsLoaded && IsVisible && IsEnabled &&
                Window.GetWindow(this) is { IsLoaded: true } &&
                _scopedBuyLaunchCursor is { IsPartial: false } launch &&
                _scopedBuyReportOwner?.Invoke() is { IsPartial: false } live &&
                live.IsCompletedContinuationOf(launch))
                SetStatus("Сначала завершите ввод и обновите закупки.");
        }

        if (_controlExportBusy || !ScopedBuyReportReady ||
            _scopedBuyNonce is not { } nonce || _scopedBuySnapshot is not { } basis ||
            _scopedBuyHistoryCursor is not { } observed)
        {
            RefuseCurrentRequest();
            return;
        }
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var visit = _controlExportVisibilityGeneration;
        var preferred = (GridSelectionScope.Primary(BuyGrid) as ProcurementPreviewRow)?.Supplier ?? "";
        var window = Window.GetWindow(this);
        SqlWriteFeedCursor? CurrentFloor() => ScopedBuyReportFloor(observed);
        if (window is not { IsLoaded: true } || CurrentFloor() is not { } floor)
        {
            RefuseCurrentRequest();
            return;
        }
        bool IsCurrent() => ScopedBuyReportReady && attachment == _attachmentGeneration &&
            generation == _reloadGeneration && visit == _controlExportVisibilityGeneration &&
            ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor);
        bool CanExport() => IsCurrent() && ReferenceEquals(window, Window.GetWindow(this)) &&
            window.IsLoaded && CurrentFloor()?.IsCompletedContinuationOf(floor) == true;
        _controlExportBusy = true;
        var fileSaved = false;
        try
        {
            SetStatus("Подготовка заявки поставщику…");
            var snapshot = await Task.Run(() => ProcurementRequestPlanner.ReadOwnedReportOnWorker(
                _connectionString, nonce, _contractId, ProcurementRequestPlanner.ReportKind.Supplier, floor));
            if (!CanExport() ||
                !ProcurementRequestPlanner.SupplierWorkbookOwnerCurrent(snapshot, _buyReportObjectId, CurrentFloor())) return;
            var dialog = new ProcurementRequestDialog(snapshot.Document, snapshot.Rows, snapshot.Children,
                snapshot.Number, preferred)
            {
                Owner = window,
                ScopedPublication = new(_connectionString, nonce, snapshot, CanExport, CurrentFloor),
                PrepareMarking = (supplier, onlyNew, marked, number) =>
                {
                    if (!IsCurrent())
                        throw new SqlWriteDependencyException("Изменился контекст закупок.");
                    var session = _scopedBuySession;
                    return Task.Run(() =>
                    {
                        var rows = ProcurementRequestPlanner.RequireMarkedRequestRows(snapshot, supplier, onlyNew, marked);
                        var command = SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce, basis, rows,
                            Guid.NewGuid(), session, Guid.NewGuid(), number);
                        return SqlWriteExecutor.Prepare(command.Intent, command);
                    });
                }
            };
            if (!CanExport()) return;
            if (dialog.ShowDialog() != true || !dialog.FileSaved)
            {
                if (IsCurrent()) SetStatus("Формирование заявки отменено.");
                return;
            }
            fileSaved = true;
            if (dialog.MarkedIds.Count == 0)
            {
                if (IsCurrent()) SetStatus("Заявка Excel сохранена без изменения статусов закупок.");
                return;
            }
            if (!IsCurrent())
            {
                if (IsLoaded && IsVisible) SetStatus("Excel сохранён, но статусы не изменены: контекст закупок изменился.");
                return;
            }
            if (dialog.PreparedMarking is not { } prepared ||
                !SubmitScopedBuyPrepared(prepared, basis, reviewedEdit: true))
                SetStatus("Excel сохранён, но статусы не изменены: контекст закупок изменился.");
        }
        catch (Exception ex)
        {
            if (IsLoaded && IsVisible)
                SetStatus((fileSaved ? "Excel сохранён, но отметка не отправлена: " : "Ошибка заявки: ") + ex.Message);
        }
        finally { _controlExportBusy = false; }
    }

    private async void ProcurementToShop_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            OpenScopedBuyShop(GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray());
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var ids = SelectedBuyingIds();
        if (ids.Count == 0) { SetStatus("Выделите позиции для цеха."); return; }
        var prompt = new PromptDialog("Заявка в цех",
            $"Отдать в цех {ids.Count} позиций. Номер заявки (можно пусто):", "", allowDefault: false)
        { Owner = Window.GetWindow(this) };
        if (prompt.ShowDialog() != true) return;

        try
        {
            var rev = operation.BeginWrite();
            var reference = prompt.Value.Trim();
            var result = await Task.Run(() => SqlServerProcurement.SetProc(
                _connectionString, _contractId, ids, SqlServerProcurement.ShopSupplier,
                "shop_queued", reference.Length == 0 ? null : $"цех {reference}",
                null, null, null, null, null, null, rev, documentBaseline: operation.WriteBaseline));
            if (!result.Saved) { SetStatus("Заявка в цех не сохранена: " + result.Error); await TryReloadAsync(preserveStatus: true); return; }

            await RefreshCommittedBuyRowsAsync(ids, result.Revision, committedBaseline: result.CommittedDocumentBaseline);
            SetStatus($"В цех направлено: {ids.Count} позиций.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Неизвестный результат заявки в цех: " + ex.Message +
                ". Проверьте данные SQL Server перед повтором.");
            await TryReloadAsync(preserveStatus: true);
        }

    }

    private static readonly SqlProcurementField[] ScopedOrderFields =
        [SqlProcurementField.OrderRef, SqlProcurementField.Supplier, SqlProcurementField.InvoiceRef, SqlProcurementField.PaidDate];

    private bool TryGetScopedOrderOriginals(ProcurementPreviewRow[] selected,
        out Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]> originals)
    {
        originals = new();
        foreach (var field in ScopedOrderFields)
        {
            if (!TryGetScopedBulkField(selected, field, out var exact, reviewedOrder: true)) return false;
            originals.Add(field, exact);
        }
        return true;
    }

    private bool IsScopedOrderCurrent(SqlServerProcurement.ScopedBuySnapshot basis,
        ProcurementPreviewRow[] selected, Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]> originals,
        int attachment, int generation, long selectionVersion) =>
        ReferenceEquals(basis, _scopedBuySnapshot) && attachment == _attachmentGeneration &&
        generation == _reloadGeneration && selectionVersion == _scopedBuySelectionVersion &&
        TryGetScopedOrderOriginals(selected, out var current) &&
        originals.All(p => p.Value.SequenceEqual(current[p.Key]));

    private void SubmitScopedOrder(SqlServerProcurement.ScopedBuySnapshot basis,
        Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]> originals,
        string? supplierInput, string? stage, string? orderRef, string? invoice,
        DateTime? paid, bool clearPaid, string? source, bool reviewedOrder = false)
    {
        SqlSupplierChoice? supplier = null;
        if (supplierInput is not null && !SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, supplierInput, out supplier))
            throw new InvalidOperationException("Выберите существующего однозначного поставщика.");
        SubmitScopedOrder(basis, originals, supplierInput is not null, supplier, stage, orderRef, invoice, paid,
            clearPaid, source, reviewedOrder);
    }

    private void SubmitScopedOrder(SqlServerProcurement.ScopedBuySnapshot basis,
        Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]> originals,
        bool setSupplier, SqlSupplierChoice? supplier, string? stage, string? orderRef, string? invoice,
        DateTime? paid, bool clearPaid, string? source, bool reviewedOrder = false)
    {
        var command = SqlMixedCellWriteCommand.CreateOwnedOrder(_scopedBuyNonce!, Guid.NewGuid(),
            _scopedBuySession, Guid.NewGuid(), originals, setSupplier, supplier,
            stage, orderRef, invoice, paid, clearPaid, source, _snapshotDay);
        if (command is null || command.Intent.Changes.All(c => c.Expected.Equals(c.Desired)))
        { SetStatus("Нет изменений."); return; }
        var submitted = reviewedOrder && basis.ReviewedRows is not null
            ? SubmitScopedBuyPrepared(command, basis, reviewedEdit: true)
            : SubmitScopedBuyPrepared(command, basis);
        if (!submitted) SetStatus("Контекст закупок изменился.");
    }

    private static bool TryGetScopedShopSupplier(SqlServerProcurement.ScopedBuySnapshot basis,
        out SqlSupplierChoice? supplier) =>
        SqlSupplierChoice.TryResolveDirectoryName(basis.Suppliers, SqlServerProcurement.ShopSupplier, out supplier) &&
        supplier is not null && supplier.ProtocolEpoch == basis.Cursor.ProtocolEpoch &&
        // For a reviewed subset require the canonical existing directory row,
        // never infer it from a similar name or a truncated directory.
        (basis.ReviewedRows is null || string.Equals(supplier.Name, SqlServerProcurement.ShopSupplier,
            StringComparison.Ordinal));

    private void OpenScopedBuyShop(ProcurementPreviewRow[] selected)
    {
        if (_scopedBuySnapshot is not { } basis || !TryGetScopedOrderOriginals(selected, out var originals))
        { SetStatus("Для заявки в цех требуется точный снимок всех выбранных строк закупки."); return; }
        if (!TryGetScopedShopSupplier(basis, out var supplier))
        { SetStatus("Заявка в цех требует однозначной существующей записи «Цех» в справочнике."); return; }
        if (_scopedBuyNonce is not { } nonce) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selectionVersion = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var owner = Window.GetWindow(this);
        var observed = _scopedBuyHistoryCursor;
        bool Current() => nonce == _scopedBuyNonce && owner is { IsLoaded: true } &&
            ReferenceEquals(owner, Window.GetWindow(this)) && visit == _controlExportVisibilityGeneration &&
            ReferenceEquals(observed, _scopedBuyHistoryCursor) && observed is { IsPartial: false } &&
            observed.IsCompletedContinuationOf(basis.Cursor) &&
            IsScopedOrderCurrent(basis, selected, originals, attachment, generation, selectionVersion);
        if (!Current()) return;
        var prompt = new PromptDialog("Заявка в цех",
            $"Отдать в цех {selected.Length} позиций. Номер заявки (можно пусто):", "", allowDefault: false)
        { Owner = owner };
        if (prompt.ShowDialog() != true) return;
        if (!Current())
        { SetStatus("Выбор или данные изменились. Повторите заявку в цех."); return; }
        try
        {
            var reference = prompt.Value.Trim();
            SubmitScopedOrder(basis, originals, true, supplier, "shop_queued",
                reference.Length == 0 ? null : $"цех {reference}", null, null, false, null, reviewedOrder: true);
        }
        catch (Exception ex) { SetStatus("Заявка в цех не отправлена: " + ex.Message); }
    }

    private void OpenScopedBuyOrder(ProcurementPreviewRow[] selected)
    {
        if (_scopedBuySnapshot is not { } basis || !TryGetScopedOrderOriginals(selected, out var originals))
        { SetStatus("Для заказа / оплаты требуется точный снимок всех выбранных строк закупки."); return; }
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selectionVersion = _scopedBuySelectionVersion;
        var visit = _controlExportVisibilityGeneration;
        var owner = Window.GetWindow(this);
        var observed = _scopedBuyHistoryCursor;
        bool Current() => owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this)) &&
            visit == _controlExportVisibilityGeneration && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
            IsScopedOrderCurrent(basis, selected, originals, attachment, generation, selectionVersion);
        if (!Current() || observed is not { IsPartial: false } ||
            !observed.IsCompletedContinuationOf(basis.Cursor) || _scopedBuyNonce is not { } nonce) return;
        var physicalSupplier = basis.Suppliers is null;
        var dialog = physicalSupplier
            ? new ProcurementOrderDialog(selected, [], (search, after, token) =>
                SqlSupplierChoice.ReadDirectoryPageOwnedSchema32Async(_connectionString, nonce, observed, search, after, token), Current)
            : new ProcurementOrderDialog(selected, ScopedSupplierNames(basis));
        dialog.AllowReviewedPaymentClear(selected.Length);
        if (originals[SqlProcurementField.OrderRef].Any(row => row.Value.Value is string { Length: > 0 }))
            dialog.AllowReviewedOrderClear(selected.Length);
        dialog.AllowReviewedInvoiceClear(selected.Length);
        dialog.Owner = owner;
        if (dialog.ShowDialog() != true) return;
        if (!Current())
        { SetStatus("Выбор или данные изменились. Повторите заказ / оплату."); return; }
        try
        {
            if (physicalSupplier)
                SubmitScopedOrder(basis, originals, dialog.ChangesOwnedSupplier, dialog.SelectedOwnedSupplier,
                    dialog.Stage, dialog.OrderRef, dialog.InvoiceRef, dialog.PaidDate, dialog.ClearPaidDate,
                    dialog.Source, reviewedOrder: true);
            else
                SubmitScopedOrder(basis, originals, dialog.Supplier, dialog.Stage, dialog.OrderRef,
                    dialog.InvoiceRef, dialog.PaidDate, dialog.ClearPaidDate, dialog.Source, reviewedOrder: true);
        }
        catch (Exception ex) { SetStatus("Заказ / оплата не отправлены: " + ex.Message); }
    }

    private async void ProcurementOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            OpenScopedBuyOrder(GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray());
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var ids = SelectedBuyingIds();
        if (ids.Count == 0) { SetStatus("Выделите позиции для заказа или оплаты."); return; }
        var selected = _allRows.Where(x => ids.Contains(x.PositionId)).ToArray();
        var names = _allRows.Select(x => x.Supplier).Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!).ToArray();
        var dialog = new ProcurementOrderDialog(selected, names) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        SetStatus("Сохранение заказа / оплаты…");
        try
        {
            var (supplier, chosenStage, order, invoice, paid, clearPaid, source) =
                (dialog.Supplier, dialog.Stage, dialog.OrderRef, dialog.InvoiceRef,
                    dialog.PaidDate, dialog.ClearPaidDate, dialog.Source);
            var revision = operation.BeginWrite();
            var stage = paid is not null && chosenStage is null or "" or "ordered" or "invoice"
                ? "paid" : chosenStage;
            var result = await Task.Run(() => SqlServerProcurement.SetProc(
                _connectionString, _contractId, ids, supplier, stage,
                order, invoice, null, null, null, null, null,
                revision, paidDate: paid, clearPaidDate: clearPaid, explicitSource: source,
                documentBaseline: operation.WriteBaseline));
            if (!result.Saved)
            {
                SetStatus("Заказ / оплата не сохранены: " + result.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }

            await RefreshCommittedBuyRowsAsync(ids, result.Revision, committedBaseline: result.CommittedDocumentBaseline);
            SetStatus($"Заказ / оплата: обновлено {ids.Count} позиций.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Сохранение не подтверждено: " + ex.Message +
                ". При потере связи проверьте значения перед повтором.");
            await TryReloadAsync(preserveStatus: true);
        }

    }

}
