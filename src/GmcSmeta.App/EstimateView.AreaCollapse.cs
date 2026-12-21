using System.Data;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Reversible Python area.collapse/expand on test SQL Server only.</summary>
public partial class EstimateView
{
    private readonly HashSet<int> _expandedAreaSummaries = new();

    private bool CanTransformArea =>
        _estimate is { } snapshot && _isKp && !_doc.IsStage && !_doc.StageRest &&
        CanChangeHeader(snapshot, _serverRevision, false);

    private void CollapseAreaSystem_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync();
        else TransformArea(whole: false);
    }

    private void CollapseAreaWhole_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(whole: true);
        else TransformArea(whole: true);
    }

    private void CollapseAreaRectSystem_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(rectangularOnly: true);
        else TransformArea(whole: false, rectangularOnly: true);
    }

    private void CollapseAreaRectWhole_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null) _ = CollapseScopedAreaAsync(rectangularOnly: true, whole: true);
        else TransformArea(whole: true, rectangularOnly: true);
    }

    private void ExpandAreaAll_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedReadNonce is not null) _ = ExpandOwnScopedAreaAsync();
        else ExpandArea(null);
    }

    private void TransformArea(bool whole, bool rectangularOnly = false)
    {
        if (!CanTransformArea || _estimate is not { } snapshot) return;
        var revision = _serverRevision;
        var subject = whole ? "на всё КП" : "по системам";
        var scope = rectangularOnly ? "прямоугольные воздуховоды и фасонку" : "воздуховоды, фасонку и изоляцию";
        var policy = rectangularOnly
            ? "Круглые и смешанные детали останутся отдельными строками. Изоляция и огнезащита — по прежним правилам. "
            : "";
        if (MessageBox.Show(Window.GetWindow(this),
            $"Свернуть {scope} в м² {subject}?\n\n" +
            policy + "Исходные позиции сохранятся вложенными строками. " +
            "Позиции с актами, закупками, движениями или комплектующими будут пропущены. " +
            "При ошибке SQL отменит все изменения.",
            "Сворачивание в м²", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _ = ExecuteAreaTransformAsync(snapshot, whole, null, false, revision, rectangularOnly);
    }

    private void ExpandArea(long? only)
    {
        if (!CanTransformArea || _estimate is not { } snapshot) return;
        var revision = _serverRevision;
        if (MessageBox.Show(Window.GetWindow(this),
            "Вернуть вложенные позиции в исходные системы и порядок? " +
            "Их прежние цены и количества сохранятся, сводные строки м² удалятся. " +
            "При связанных актах и выдачах операция полностью отменится.",
            "Развернуть м²", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _ = ExecuteAreaTransformAsync(snapshot, false, only, true, revision);
    }

    private async Task ExecuteAreaTransformAsync(EstimateDocument snapshot, bool whole, long? only, bool expand, string revision, bool rectangularOnly = false)
    {
        if (!CanTransformArea || !CommandWriteCurrent(snapshot, revision)) return;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus(expand ? "Разворачивание м²…" : "Сворачивание м²…", false);
        await _writeLock.WaitWithoutBaselineAsync();
        var saved = false;
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || _doc.IsStage)
                throw new InvalidOperationException("Смета изменилась после подтверждения.");
            var baseline = _cellWriteBaselineRevision == revision &&
                _cellWriteBaseline?.ContractId == _contractId ? _cellWriteBaseline : null;
            if (baseline is null)
                throw new DBConcurrencyException("Не подтверждён исходный снимок м². Обновите смету.");
            var result = await Task.Run(() => expand
                ? SqlServerDatabase.ExpandArea(_sqlConnectionString, _contractId, only, revision, baseline)
                : SqlServerDatabase.CollapseArea(_sqlConnectionString, _contractId, whole, revision, rectangularOnly, baseline));
            if (!result.Saved)
            {
                // A rejected mode switch is a normal validation error,
                // not an unconfirmed save or a concurrent modification.
                if (result.Revision == revision)
                    SetStatus("м²: " + result.Error, true);
                else
                {
                    _saveError = "м²: " + result.Error;
                    _serverConflict = true;
                    SetStatus(_saveError, true);
                }
                return;
            }
            if (result.WriteReceipt is { } receipt)
                AcceptMoveReceipt(receipt);
            _serverRevision = result.Revision;
            _saveAwaitingReadback = true;
            _expandedAreaSummaries.Clear();
            SetStatus(expand
                ? $"Развёрнуто: {result.Rows} позиций из {result.Groups} сводных строк."
                : $"Свёрнуто: {result.Rows} позиций → {result.Groups} групп. " +
                  $"Пропущено связанных: {result.Skipped}; без площади: {result.NoArea}.",
                false);
            saved = true;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            MainWindow.Undo?.Forget(_contractId);
            _saveError = "Преобразование м² не подтверждено: " + ex.Message;
            SetStatus(_saveError, true);
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
                _reloadTimer.Start();
        }
        if (saved && Volatile.Read(ref _pendingWrites) == 0) await ReloadDocumentAsync();
    }
}
