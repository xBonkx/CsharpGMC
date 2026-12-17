using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Procurement control XLSX/PDF exports and workshop PDF from SQL contract scope.</summary>
public partial class ProcurementPane
{
    private bool _controlExportBusy;
    private int _controlExportVisibilityGeneration;
    private readonly int _buyReportObjectId;
    private readonly Func<SqlWriteFeedCursor?>? _scopedBuyReportOwner;

    private SqlWriteFeedCursor? ScopedBuyReportFloor(SqlWriteFeedCursor? observed) =>
        ProcurementRequestPlanner.CompleteReportFloor(observed, _scopedBuyReportOwner?.Invoke());

    // A hidden pane can become visible again without unloading or changing
    // its data generation. Do not revive a report from the previous visit.
    private void InvalidateBuyReportVisit() => ++_controlExportVisibilityGeneration;

    // Reports are read-only even when no row has a writable original.
    // Keep the displayed generation and any newer observed sparse ACK.
    private bool ScopedBuyReportReady =>
        _scopedBuyNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        !_batchBusy && !_buyFilterPending && !_categoryRefreshPending &&
        !_needsReloadAfterAttach && _pendingScopedBuy is null && _ordinaryReloadCancellation is null &&
        _buyEditSnapshot is null && _buyCellSession is null && !HasUnsubmittedBuyDetails() &&
        !GridEditInteraction.HasPendingEdit(BuyGrid) && _snapshotDay == DateTime.Today &&
        _scopedBuySnapshot is { Cursor.IsPartial: false } basis &&
        _scopedBuyHistoryCursor is { IsPartial: false } observed &&
        observed.IsCompletedContinuationOf(basis.Cursor);

    private async void ProcurementExport_Click(object sender, RoutedEventArgs e)
    {
        if (_controlExportBusy || !BuyReadAdmissionCurrent || !IsLoaded) return;
        if (!IsVisible) return;
        var nonce = _scopedBuyNonce;
        var filter = nonce is null ? null : _publishedBuyFilter;
        if (nonce is not null && (!ScopedBuyReportReady || filter is null || filter != CurrentBuyFilter()))
        {
            SetStatus("Сначала завершите ввод и обновите закупки.");
            return;
        }
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var basis = _scopedBuySnapshot;
        var observed = _scopedBuyHistoryCursor;
        var visit = _controlExportVisibilityGeneration;
        var window = Window.GetWindow(this);
        var launchFloor = nonce is null ? null : ScopedBuyReportFloor(observed);
        if (nonce is not null && launchFloor is null)
        {
            SetStatus("Нет актуального снимка закупок. Обновите таблицу.");
            return;
        }
        _controlExportBusy = true;
        bool IsCurrent() => IsLoaded && IsVisible && visit == _controlExportVisibilityGeneration &&
            attachment == _attachmentGeneration &&
            (nonce is null ? LegacyBuyAdmissionCurrent : ScopedBuyReportReady && generation == _reloadGeneration &&
                ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
                // Keep the published view, not just its values: A → B → A invalidates A's pending export.
                ReferenceEquals(filter, _publishedBuyFilter) && filter == CurrentBuyFilter() &&
                ReferenceEquals(window, Window.GetWindow(this)) && ScopedBuyReportFloor(observed) is not null);
        SetStatus("Подготовка выгрузки контроля…");
        try
        {
            if (nonce is not null && !IsCurrent()) return;
            var snapshot = await Task.Run(() =>
            {
                if (nonce is null) return ProcurementControlExport.Read(_connectionString, _contractId);
                var report = ProcurementControlExport.ReadOwned(_connectionString, nonce, _contractId, launchFloor!);
                ProcurementRequestPlanner.RequireShownReportRows(report.OwnedReport!, _buyReportObjectId, basis!.Snapshot.Rows, null);
                return report;
            });
            if (!IsCurrent() || nonce is not null && snapshot.OwnedReport?.ReadCursor
                ?.IsCompletedContinuationOf(ScopedBuyReportFloor(observed)) != true) return;
            var dialog = new SaveFileDialog
            {
                Title = "Выгрузка контроля оборудования",
                Filter = "Excel (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf",
                FileName = $"Контроль оборудования — {snapshot.Document.ObjectName} — {DateTime.Today:dd.MM.yyyy}.xlsx",
                AddExtension = true, OverwritePrompt = true
            };
            if (nonce is not null && !IsCurrent()) return;
            if (dialog.ShowDialog(Window.GetWindow(this)) != true || !IsCurrent()) return;
            var path = dialog.FileName;
            var pdf = dialog.FilterIndex == 2;
            if (!await PublishBuyReportAsync(path, stream =>
            {
                if (pdf)
                    stream.Write(ProcurementPdfExport.CreateControl(snapshot, withMoney: false));
                else
                {
                    using var workbook = ProcurementControlExport.CreateWorkbook(snapshot, withMoney: false);
                    workbook.SaveAs(stream);
                }
            }, nonce is null ? null : IsCurrent, _connectionString, nonce,
                snapshot.OwnedReport, null, () => ScopedBuyReportFloor(observed))) return;
            if (IsCurrent())
            {
                SetStatus("Контроль оборудования сохранён: " + path);
                TryOpenExport(path);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrent()) SetStatus("Экспорт не выполнен: " + ex.Message);
        }
        finally { _controlExportBusy = false; }
    }

    private async void ProcurementShopOrder_Click(object sender, RoutedEventArgs e)
    {
        if (_controlExportBusy) return;
        var nonce = _scopedBuyNonce;
        using var operation = nonce is null ? TryBeginOperation(readOnly: true) : null;
        if (nonce is null ? operation is null : !ScopedBuyReportReady) return;
        var filter = _publishedBuyFilter;
        if (nonce is not null && (filter is null || filter != CurrentBuyFilter())) return;
        var selectedIds = SelectedBuyingIds().ToHashSet();
        var selectionVersion = _scopedBuySelectionVersion;
        if (nonce is not null && GridSelectionScope.HasSelection(BuyGrid) && selectedIds.Count == 0) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var basis = _scopedBuySnapshot;
        var observed = _scopedBuyHistoryCursor;
        var visit = _controlExportVisibilityGeneration;
        var window = Window.GetWindow(this);
        var launchFloor = nonce is null ? null : ScopedBuyReportFloor(observed);
        if (nonce is not null && launchFloor is null)
        {
            SetStatus("Нет актуального снимка закупок. Обновите таблицу.");
            return;
        }
        bool IsCurrent() => IsLoaded && IsVisible && visit == _controlExportVisibilityGeneration &&
            (nonce is null ? operation!.IsCurrent() :
                ScopedBuyReportReady && attachment == _attachmentGeneration && generation == _reloadGeneration &&
                ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
                selectionVersion == _scopedBuySelectionVersion && selectedIds.SetEquals(SelectedBuyingIds()) &&
                ReferenceEquals(filter, _publishedBuyFilter) && filter == CurrentBuyFilter() &&
                ReferenceEquals(window, Window.GetWindow(this)) && ScopedBuyReportFloor(observed) is not null);

        _controlExportBusy = true;
        SetStatus("Подготовка заявки в цех…");
        try
        {
            if (nonce is not null && !IsCurrent()) return;
            var snapshot = await Task.Run(() =>
            {
                var report = nonce is null
                    ? ProcurementRequestPlanner.ReadReport(_connectionString, _contractId,
                        ProcurementRequestPlanner.ReportKind.Shop, operation!.Revision,
                        documentBaseline: operation.WriteBaseline)
                    : ProcurementRequestPlanner.ReadOwnedReportOnWorker(_connectionString, nonce, _contractId,
                        ProcurementRequestPlanner.ReportKind.Shop, launchFloor!);
                if (nonce is not null)
                    ProcurementRequestPlanner.RequireShownReportRows(report, _buyReportObjectId, basis!.Snapshot.Rows, selectedIds);
                var positions = ProcurementRequestPlanner.SelectShopRows(report.Rows, selectedIds);
                var selectedOnly = positions.Any(p => selectedIds.Contains(p.PositionId));
                return (report, positions, selectedOnly);
            });
            if (!IsCurrent() || nonce is not null && snapshot.report.ReadCursor
                ?.IsCompletedContinuationOf(ScopedBuyReportFloor(observed)) != true) return;
            if (snapshot.positions.Count == 0)
            {
                SetStatus("Нет позиций для цеха: назначьте статус «Заявка в цех».");
                return;
            }
            var preview = new ProcurementShopOrderPreview(snapshot.report.Document,
                ProcurementRequestPlanner.ShopPrintRows(snapshot.positions), snapshot.selectedOnly)
            { Owner = Window.GetWindow(this) };
            if (nonce is not null && !IsCurrent()) return;
            var previewAccepted = preview.ShowDialog() == true;
            if (!IsCurrent()) return;
            if (!previewAccepted) { SetStatus("Печать заявки отменена."); return; }
            var file = new SaveFileDialog
            {
                Title = "Заявка в цех",
                Filter = "PDF (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                FileName = $"Заявка в цех — {snapshot.report.Document.ObjectName} — {DateTime.Today:dd.MM.yyyy}.pdf",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (nonce is not null && !IsCurrent()) return;
            var fileAccepted = file.ShowDialog(Window.GetWindow(this)) == true;
            if (!IsCurrent()) return;
            if (!fileAccepted) { SetStatus("Печать заявки отменена."); return; }
            var lines = preview.Lines;
            var number = preview.Number;
            var due = preview.Due;
            var destination = file.FileName;
            if (!await PublishBuyReportAsync(destination, stream =>
                stream.Write(ProcurementPdfExport.CreateShopOrder(snapshot.report.Document, lines, number, due)),
                nonce is null ? null : IsCurrent, _connectionString, nonce,
                snapshot.report, selectedIds, () => ScopedBuyReportFloor(observed))) return;
            if (IsCurrent())
            {
                SetStatus($"Заявка в цех сохранена: {file.FileName}");
                TryOpenExport(file.FileName);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrent()) SetStatus("Заявка в цех не сохранена: " + ex.Message);
        }
        finally { _controlExportBusy = false; }
    }

    private static async Task<bool> PublishBuyReportAsync(string destination, Action<Stream> render,
        Func<bool>? isCurrent, string connectionString, string? nonce,
        ProcurementRequestPlanner.ReportSnapshot? report, IReadOnlySet<long>? selected,
        Func<SqlWriteFeedCursor?> currentFloor)
    {
        if (nonce is null)
        {
            // Preserve legacy behavior after the destination is accepted.
            await Task.Run(() => ExportFilePublication.Write(destination, render));
            return true;
        }

        if (isCurrent is null) throw new InvalidOperationException("Нет владельца отчёта закупок S-01.");
        // Render into a sibling temporary file off the UI thread. The scoped
        // owner guard reads WPF state only on the captured Dispatcher.
        using var prepared = await Task.Run(() => ExportFilePublication.Stage(destination, render));
        if (!isCurrent()) return false;
        var finalCursor = await ProcurementRequestPlanner.VerifyOwnedReportAsync(connectionString, nonce, report, selected);
        if (!isCurrent() || !finalCursor.IsCompletedContinuationOf(currentFloor())) return false;
        // The small final rename and guard share a Dispatcher turn: do not
        // queue a second worker that can publish after a new visit begins.
        prepared.Publish();
        return true;
    }

    private static void TryOpenExport(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { /* Saved file is valid even if there is no associated viewer. */ }
    }
}
