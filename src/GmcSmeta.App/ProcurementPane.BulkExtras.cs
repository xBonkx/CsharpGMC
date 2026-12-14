using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private async void ProcurementDeleteExtras_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is not null)
        {
            await DeleteScopedExtrasAsync(GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray());
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        var selected = GridSelectionScope.Rows(BuyGrid).OfType<ProcurementPreviewRow>().ToArray();
        if (!CurrentBuyingSelection(selected) || selected.Any(row => !row.OutOfKp || row.IsSub))
        {
            SetStatus("Выделите одну или несколько дополнительных позиций вне КП.");
            return;
        }
        var ids = selected.Select(row => row.PositionId).Distinct().ToArray();

        try
        {
            SetStatus($"Проверка связей для {ids.Length} дополнительных позиций…");
            var preview = await Task.Run(() => SqlServerProcurement.PreviewDeleteExtras(
                _connectionString, _contractId, ids));
            if (!await CheckPreviewRevisionAsync(operation, preview.Revision)) return;
            if (!preview.Decisions.Select(x => x.PositionId).SequenceEqual(ids))
                throw new InvalidOperationException("Предпросмотр не соответствует выделению.");
            var blocked = preview.Decisions.Where(x => x.State == "BLOCKED").ToArray();
            if (blocked.Length > 0)
            {
                var details = string.Join("\n", blocked.Take(12).Select(x =>
                    $"#{x.PositionId} {x.Name}: {x.Reason}"));
                MessageBox.Show(Window.GetWindow(this),
                    $"Удаление отменено для всей группы ({ids.Length} позиций).\n" +
                    $"Заблокировано: {blocked.Length}\n\n{details}" +
                    (blocked.Length > 12 ? "\n… остальные препятствия скрыты." : "") +
                    "\n\nДанные, движения, выдачи и закупочные цены не изменены.",
                    "Удаление докупленного: предпросмотр",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                SetStatus("Удаление заблокировано: " + blocked.Length + " позиций.");
                return;
            }
            if (MessageBox.Show(Window.GetWindow(this),
                    $"Удалить {preview.Allowed} дополнительных закупок одним действием?\n\n" +
                    "Проверены связи с КС, движениями, ведомостями, заявками и ценами. " +
                    "При конфликте все удаления откатываются. Восстановление этих строк не предусмотрено.",
                    "Удаление докупленного: подтверждение",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                SetStatus("Удаление отменено без изменений.");
                return;
            }
            if (!CurrentBuyingSelection(selected))
                throw new InvalidOperationException("Выделение изменилось после предпросмотра.");
            var revision = operation.BeginWrite();
            var saved = await Task.Run(() => SqlServerProcurement.DeleteExtras(
                _connectionString, _contractId, ids, revision));
            if (!saved.Saved)
            {
                SetStatus("Пакетное удаление не выполнено: " + saved.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }

            await RequireCommittedBuySnapshotAsync();
            SetStatus($"Удалено: {ids.Length} дополнительных закупок.");
        }
        catch (Exception ex)
        {
            _revision = "";
            SetStatus("Результат удаления не подтверждён: " + ex.Message +
                ". После сбоя COMMIT требуется повторное чтение SQL, не повторяйте удаление вслепую.");
            await TryReloadAsync(preserveStatus: true);
        }

    }
    private bool CanDeleteScopedExtras(ProcurementPreviewRow[] selected) =>
        CanStartScopedExtraDeletion && selected.Length is > 0 and <= 2500 &&
        selected.All(row => row.OutOfKp && !row.IsSub && row.SnapshotRow is not null) &&
        CurrentBuyingSelection(selected);

    private async Task DeleteScopedExtrasAsync(ProcurementPreviewRow[] selected)
    {
        if (!CanDeleteScopedExtras(selected) || _scopedBuySnapshot is not { } basis ||
            _scopedBuyNonce is not { } nonce) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var selection = _scopedBuySelectionVersion;
        bool Current() => ReferenceEquals(basis, _scopedBuySnapshot) &&
            attachment == _attachmentGeneration && generation == _reloadGeneration &&
            selection == _scopedBuySelectionVersion && CanDeleteScopedExtras(selected);
        try
        {
            SqlServerProcurement.OwnedExtraDeletePreview preview;
            _batchBusy = true;
            try
            {
                UpdateScopedBuyGrid();
                SetStatus("Проверка состава дополнительных закупок…");
                preview = await SqlServerProcurement.CaptureOwnedExtraDeleteAsync(_connectionString, nonce, basis,
                    selected.Select(r => r.PositionId).ToArray(), Guid.NewGuid(), _scopedBuySession);
            }
            finally
            {
                _batchBusy = false;
                UpdateScopedBuyGrid();
                UpdateHistoryButtons();
            }
            if (!Current()) { SetStatus("Данные или выбор изменились. Повторите предпросмотр."); return; }
            if (preview.Command is not { } command)
            {
                var reasons = string.Join("\n", preview.Decisions.Where(r => r.State == "BLOCKED").Take(12)
                    .Select(r => $"#{r.PositionId} {r.Name}: {r.Reason}"));
                MessageBox.Show(Window.GetWindow(this), "Удаление отменено для всей группы.\n" + reasons,
                    "Удаление докупленного", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            var description = string.Join("\n", preview.Decisions.Take(12).Select(r => $"#{r.PositionId} {r.Name}"));
            if (preview.Decisions.Count > 12) description += "\n…";
            if (MessageBox.Show(Window.GetWindow(this),
                $"Удалить {preview.Decisions.Count} дополнительных закупок одним действием?\n\n{description}\n\n" +
                "При изменении исходных данных весь пакет будет отклонён. Отмена удаления не предусмотрена.",
                "Удаление докупленного", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!Current() || !SubmitScopedBuyPrepared(prepared, basis))
                SetStatus("Данные или выбор изменились. Удаление не отправлено.");
        }
        catch (Exception ex) { SetStatus("Удаление не отправлено: " + ex.Message); }
    }

}
