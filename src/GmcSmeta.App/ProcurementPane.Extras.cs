using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Safe extra procurement flows: create, edit, delete and supplement.</summary>
public partial class ProcurementPane
{
    private async void ProcurementAddExtra_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            await AddScopedExtraAsync(GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray());
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var current = GridSelectionScope.Primary(BuyGrid) as ProcurementPreviewRow;
        if (GridSelectionScope.HasSelection(BuyGrid) &&
            (GridSelectionScope.Rows(BuyGrid).Length != 1 || current is null || !CurrentBuyingRow(current)))
        { SetStatus("Выберите один раздел через его позицию или снимите выделение."); return; }
        var dialog = new ProcurementExtraDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        SetStatus("Создание позиции вне КП…");
        try
        {
            var (name, unit, quantity, cost) = (dialog.PositionName, dialog.Unit, dialog.Quantity, dialog.PurchaseCost);
            var system = current?.SystemId;
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.AddExtra(
                _connectionString, _contractId, system, name, unit, quantity, cost, revision));
            if (!result.Saved)
            {
                SetStatus("Не добавлено: " + result.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }

            await RequireCommittedBuySnapshotAsync();
            var created = _allRows.FirstOrDefault(x => x.PositionId == result.Id);
            if (created is not null)
            {
                GridSelectionScope.SelectRows(BuyGrid, new[] { created });
                BuyGrid.ScrollIntoView(created);
            }
            SetStatus("Докупленная позиция создана; она не входит в КП и КС.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Создание не подтверждено: " + ex.Message +
                ". При потере связи проверьте таблицу до повторения.");
            await TryReloadAsync(preserveStatus: true);
        }

    }

    private bool CanAddScopedExtra(ProcurementPreviewRow[] selected) =>
        CanStartScopedExtraDeletion && (selected.Length == 0 ? !GridSelectionScope.HasSelection(BuyGrid) :
            selected.Length == 1 && CurrentBuyingSelection(selected));

    private async Task AddScopedExtraAsync(ProcurementPreviewRow[] selected)
    {
        if (!CanAddScopedExtra(selected) || _scopedBuySnapshot is not { } basis ||
            _scopedBuyNonce is not { } nonce) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = _scopedBuySelectionVersion;
        bool Current() => ReferenceEquals(basis, _scopedBuySnapshot) &&
            attachment == _attachmentGeneration && generation == _reloadGeneration &&
            selection == _scopedBuySelectionVersion && CanAddScopedExtra(selected);
        var dialog = new ProcurementExtraDialog { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        if (!Current()) { SetStatus("Данные или выбор изменились. Повторите ввод."); return; }
        try
        {
            SqlServerProcurement.OwnedExtraCreate command;
            _batchBusy = true;
            try
            {
                UpdateScopedBuyGrid();
                SetStatus("Подготовка создания позиции вне КП…");
                command = await SqlServerProcurement.PrepareOwnedExtraCreateAsync(_connectionString, nonce, basis,
                    selected.SingleOrDefault()?.SystemId, dialog.PositionName, dialog.Unit, dialog.Quantity,
                    dialog.PurchaseCost, Guid.NewGuid(), _scopedBuySession);
            }
            finally
            {
                _batchBusy = false;
                UpdateScopedBuyGrid();
                UpdateHistoryButtons();
            }
            if (!Current() || !SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis))
                SetStatus("Данные или выбор изменились. Создание не отправлено.");
        }
        catch (Exception ex) { SetStatus("Создание не отправлено: " + ex.Message); }
    }

    private async void ProcurementEditExtra_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            await EditScopedExtraAsync(GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray());
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var row = GridSelectionScope.Primary(BuyGrid) as ProcurementPreviewRow;
        if (row is null || !row.OutOfKp || row.IsSub || GridSelectionScope.Rows(BuyGrid).Length != 1 || !CurrentBuyingRow(row))
        {
            SetStatus("Выберите одну строку «вне КП».");
            return;
        }
        var dialog = new ProcurementExtraDialog(row) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var (name, unit, quantity) = (dialog.PositionName, dialog.Unit, dialog.Quantity);
            var revision = operation.BeginWrite();
            var result = await Task.Run(() => SqlServerProcurement.EditExtra(
                _connectionString, _contractId, row.PositionId, name, unit, quantity, revision));
            if (!result.Saved) { SetStatus("Изменение не сохранено: " + result.Error); await TryReloadAsync(preserveStatus: true); return; }

            await RequireCommittedBuySnapshotAsync();
            var updated = _allRows.FirstOrDefault(x => x.PositionId == row.PositionId);
            if (updated is not null)
            {
                GridSelectionScope.SelectRows(BuyGrid, new[] { updated });
                BuyGrid.ScrollIntoView(updated);
            }
            SetStatus("Дополнительная закупка изменена.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Не удалось подтвердить редактирование: " + ex.Message);
            await TryReloadAsync(preserveStatus: true);
        }

    }

    private bool CanEditScopedExtra(ProcurementPreviewRow[] selected) =>
        CanStartScopedExtraDeletion && ScopedBuyReportReady && selected.Length == 1 &&
        selected[0].OutOfKp && !selected[0].IsSub &&
        selected[0].SnapshotRow?.NativeExtraQuantity is not null && CurrentBuyingSelection(selected);

    private async Task EditScopedExtraAsync(ProcurementPreviewRow[] selected)
    {
        if (!CanEditScopedExtra(selected) || _scopedBuySnapshot is not { } basis ||
            _scopedBuyNonce is not { } nonce) return;
        var row = selected[0];
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = _scopedBuySelectionVersion;
        bool Current() => ReferenceEquals(basis, _scopedBuySnapshot) &&
            attachment == _attachmentGeneration && generation == _reloadGeneration &&
            selection == _scopedBuySelectionVersion && CanEditScopedExtra(selected);
        try
        {
            SqlServerProcurement.ExtraEditOriginal original;
            _batchBusy = true;
            try
            {
                UpdateScopedBuyGrid();
                SetStatus("Проверка исходной дополнительной закупки…");
                original = await SqlServerProcurement.CaptureOwnedExtraEditAsync(_connectionString, nonce, basis, row.PositionId);
            }
            finally
            {
                _batchBusy = false;
                UpdateScopedBuyGrid();
                UpdateHistoryButtons();
            }
            if (!Current()) { SetStatus("Данные или выбор изменились. Обновите закупки."); return; }
            if (!GmcSmeta.Core.Domain.ProcurementDisplay.TryParseNumber(row.Qty, out var initialQuantity))
            { SetStatus("Нет корректного отображённого количества."); return; }
            var dialog = new ProcurementExtraDialog(row, original.Values.Name) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            if (!Current()) { SetStatus("Данные или выбор изменились. Изменение не отправлено."); return; }
            var command = SqlServerProcurement.OwnedExtraEdit.Create(nonce, original,
                dialog.PositionName, dialog.Unit, dialog.Quantity, initialQuantity, Guid.NewGuid(), _scopedBuySession);
            if (!SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis))
                SetStatus("Данные или выбор изменились. Изменение не отправлено.");
        }
        catch (Exception ex) { SetStatus("Изменение не отправлено: " + ex.Message); }
    }

    private void ProcurementDeleteExtra_Click(object sender, RoutedEventArgs e) =>
        ProcurementDeleteExtras_Click(sender, e);

    private async void ProcurementExtraDop_Click(object sender, RoutedEventArgs e)
    {
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var roots = _allRows.Where(x => x.OutOfKp && !x.IsSub).Select(x => x.PositionId).OrderBy(id => id).ToArray();
        var count = roots.Length;
        if (count == 0) { SetStatus("Дополнительных закупок вне КП нет."); return; }
        if (MessageBox.Show(Window.GetWindow(this),
                $"Создать допсоглашение из докупленного ({count} строк)?\n\n" +
                "Движения и поставки перенесутся с исходными ID. " +
                "Цены подставятся из справочника или закупки; проверьте их в «Смете».",
                "Допсоглашение из докупленного",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;

        SetStatus("Создание допсоглашения из докупленного…");
        try
        {
            var revision = operation.BeginWrite();
            var result = await Task.Run(() =>
                SqlServerProcurement.CreateDopFromExtras(_connectionString, _contractId, revision, roots));
            if (!result.Saved) { SetStatus("Допсоглашение не создано: " + result.Error); await TryReloadAsync(preserveStatus: true); return; }

            await RequireCommittedBuySnapshotAsync();
            SetStatus($"ДС № {result.Id} создано из докупленного. " +
                "Обновите дерево документов и проверьте цены в «Смете», укажите номер в свойствах.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Создание ДС не подтверждено: " + ex.Message +
                ". Проверьте дерево документов перед повтором, чтобы избежать дублей.");
            await TryReloadAsync(preserveStatus: true);
        }

    }
}
