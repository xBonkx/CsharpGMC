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
        _controlExportBusy = true;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var basis = _scopedBuySnapshot;
        var observed = _scopedBuyHistoryCursor;
        var visit = _controlExportVisibilityGeneration;
        bool IsCurrent() => IsLoaded && IsVisible && visit == _controlExportVisibilityGeneration &&
            attachment == _attachmentGeneration &&
            (nonce is null ? LegacyBuyAdmissionCurrent : ScopedBuyReportReady && generation == _reloadGeneration &&
                ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
                // Keep the published view, not just its values: A → B → A invalidates A's pending export.
                ReferenceEquals(filter, _publishedBuyFilter) && filter == CurrentBuyFilter());
        SetStatus("Подготовка выгрузки контроля…");
        try
        {
            var snapshot = await Task.Run(() => nonce is null
                ? ProcurementControlExport.Read(_connectionString, _contractId)
                : ProcurementControlExport.ReadOwned(_connectionString, nonce, _contractId, observed!));
            if (!IsCurrent()) return;
            var dialog = new SaveFileDialog
            {
                Title = "Выгрузка контроля оборудования",
                Filter = "Excel (*.xlsx)|*.xlsx|PDF (*.pdf)|*.pdf",
                FileName = $"Контроль оборудования — {snapshot.Document.ObjectName} — {DateTime.Today:dd.MM.yyyy}.xlsx",
                AddExtension = true, OverwritePrompt = true
            };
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
                snapshot.ReadCursor, snapshot.ReadKinds)) return;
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
        var selectedIds = SelectedBuyingIds().ToHashSet();
        var selectionVersion = _scopedBuySelectionVersion;
        if (nonce is not null && GridSelectionScope.HasSelection(BuyGrid) && selectedIds.Count == 0) return;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var basis = _scopedBuySnapshot;
        var observed = _scopedBuyHistoryCursor;
        var visit = _controlExportVisibilityGeneration;
        bool IsCurrent() => IsLoaded && IsVisible && visit == _controlExportVisibilityGeneration &&
            (nonce is null ? operation!.IsCurrent() :
                ScopedBuyReportReady && attachment == _attachmentGeneration && generation == _reloadGeneration &&
                ReferenceEquals(basis, _scopedBuySnapshot) && ReferenceEquals(observed, _scopedBuyHistoryCursor) &&
                selectionVersion == _scopedBuySelectionVersion && selectedIds.SetEquals(SelectedBuyingIds()));

        _controlExportBusy = true;
        SetStatus("Подготовка заявки в цех…");
        try
        {
            var snapshot = await Task.Run(() =>
            {
                var report = nonce is null
                    ? ProcurementRequestPlanner.ReadReport(_connectionString, _contractId,
                        ProcurementRequestPlanner.ReportKind.Shop, operation!.Revision,
                        documentBaseline: operation.WriteBaseline)
                    : ProcurementRequestPlanner.ReadOwnedReportOnWorker(_connectionString, nonce, _contractId,
                        ProcurementRequestPlanner.ReportKind.Shop, observed!);
                var positions = ProcurementRequestPlanner.SelectShopRows(report.Rows, selectedIds);
                if (nonce is not null && selectedIds.Count != 0)
                {
                    // Ignore rows already ineligible on screen, but do not let
                    // a changed selection become a smaller or expanded request.
                    var displayedSelection = ProcurementRequestPlanner.SelectShopRows(basis!.Snapshot.Rows, selectedIds)
                        .Where(row => selectedIds.Contains(row.PositionId)).Select(row => row.PositionId).ToHashSet();
                    if (displayedSelection.Count == 0 || !displayedSelection.SetEquals(positions.Select(row => row.PositionId)))
                        throw new InvalidOperationException("Состав выбранных позиций изменился. Обновите закупки.");
                }
                var selectedOnly = positions.Any(p => selectedIds.Contains(p.PositionId));
                return (info: report.Document, positions, selectedOnly,
                    cursor: report.ReadCursor, kinds: report.ReadKinds);
            });
            if (!IsCurrent()) return;
            if (snapshot.positions.Count == 0)
            {
                SetStatus("Нет позиций для цеха: назначьте статус «Заявка в цех».");
                return;
            }
            var preview = new ProcurementShopOrderPreview(snapshot.info,
                ProcurementRequestPlanner.ShopPrintRows(snapshot.positions), snapshot.selectedOnly)
            { Owner = Window.GetWindow(this) };
            var previewAccepted = preview.ShowDialog() == true;
            if (!IsCurrent()) return;
            if (!previewAccepted) { SetStatus("Печать заявки отменена."); return; }
            var file = new SaveFileDialog
            {
                Title = "Заявка в цех",
                Filter = "PDF (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                FileName = $"Заявка в цех — {snapshot.info.ObjectName} — {DateTime.Today:dd.MM.yyyy}.pdf",
                AddExtension = true,
                OverwritePrompt = true
            };
            var fileAccepted = file.ShowDialog(Window.GetWindow(this)) == true;
            if (!IsCurrent()) return;
            if (!fileAccepted) { SetStatus("Печать заявки отменена."); return; }
            var lines = preview.Lines;
            var number = preview.Number;
            var due = preview.Due;
            var destination = file.FileName;
            if (!await PublishBuyReportAsync(destination, stream =>
                stream.Write(ProcurementPdfExport.CreateShopOrder(snapshot.info, lines, number, due)),
                nonce is null ? null : IsCurrent, _connectionString, nonce,
                snapshot.cursor, snapshot.kinds)) return;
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
        SqlWriteFeedCursor? cursor, IReadOnlySet<string>? kinds)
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
        await ProcurementRequestPlanner.RequireOwnedReportCurrentAsync(connectionString, nonce, cursor, kinds);
        if (!isCurrent()) return false;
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
