using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool SummaryRoundTripCurrent(SummaryRoundTripUi.Target target) =>
        _scopedReadNonce is null && MainWindow.LegacySummaryRoundTripCurrent(target.ConnectionString) &&
        _visibleEstimateMode == "summary" && !LinkedSummaryWorkPending && SummarySnapshotReady && !_summaryCellWorkerActive &&
        _sqlConnectionString == target.ConnectionString && _contractId == target.ContractId &&
        _summaryRevision == target.Revision;

    private bool SummaryRoundTripCanImport(SummaryRoundTripUi.Target target) =>
        SummaryRoundTripCurrent(target) && SummaryWriteReady && _estimate is { Locked: false } &&
        !_doc.IsStage && MainWindow.GetSummaryRoundTripUndo(target.ConnectionString) is not null && SummaryRoundTripUi.PilotWritable(target.ConnectionString);

    internal void SummaryExcelMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _summaryExcelCancellation is not null || LinkedSummaryWorkPending || !SummarySnapshotReady || _summaryCellWorkerActive) return;
        // Both downloads reuse their existing exporters. Never expose the
        // legacy import in an owned session, even though Excel is editable locally.
        if (_scopedReadNonce is not null)
        {
            var nonce = _scopedReadNonce;
            var visit = _summaryFeedVisit;
            var cursor = _scopedSummaryCursor;
            var document = _doc;
            bool Current() => !LinkedSummaryWorkPending && nonce == _scopedReadNonce && visit == _summaryFeedVisit &&
                ReferenceEquals(cursor, _scopedSummaryCursor) && ReferenceEquals(document, _doc);
            SummaryRoundTripUi.OpenMenu(button, false,
                () => { if (Current()) _ = ExportSummaryExcelAsync(calculation: true); },
                import: null, report: () => { if (Current()) SummaryExcel_Click(sender, e); });
            AddSummaryWorkbookExchange(button, Current);
            _ = AddScopedPriceExchangeAsync(button, Current);
            return;
        }
        var target = new SummaryRoundTripUi.Target(_sqlConnectionString, _contractId, _summaryRevision);
        if (!SummaryRoundTripCurrent(target)) return;
        SummaryRoundTripUi.OpenMenu(button, SummaryRoundTripCanImport(target),
            () => _ = SummaryRoundTripAsync(target, false),
            () => _ = SummaryRoundTripAsync(target, true),
            () => { if (SummaryRoundTripCurrent(target)) SummaryExcel_Click(sender, e); });
    }

    private async Task SummaryRoundTripAsync(SummaryRoundTripUi.Target target, bool import)
    {
        if (_scopedReadNonce is not null || _summaryExcelCancellation is not null || !SummaryRoundTripCurrent(target) ||
            import && !SummaryRoundTripCanImport(target)) return;
        if (!GridEditInteraction.TryCommitEditor(SummaryGrid) || !SummaryRoundTripCurrent(target)) return;
        using var cancellation = new CancellationTokenSource();
        _summaryExcelCancellation = cancellation;
        var token = cancellation.Token;
        if (SummaryExcelButton is { } button) button.IsEnabled = false;
        try
        {
            if (!import)
            {
                await SummaryRoundTripUi.ExportAsync(Window.GetWindow(this), target, token,
                    () => SummaryRoundTripCurrent(target));
                return;
            }
            var undo = MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)
                ?? throw new InvalidOperationException("История отмены недоступна для этого подключения.");
            var request = await SummaryRoundTripUi.ReadPreviewAsync(Window.GetWindow(this), target, token,
                () => SummaryRoundTripCanImport(target));
            if (request is null || token.IsCancellationRequested) return;
            if (!SummaryRoundTripCanImport(target) || !ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                throw new InvalidOperationException("Сводная изменилась. Откройте импорт заново.");
            if (!SummaryRoundTripUi.Confirm(Window.GetWindow(this), request.Preview)) return;
            if (token.IsCancellationRequested || !SummaryRoundTripCanImport(target) ||
                !ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                throw new InvalidOperationException("Документ изменился после предпросмотра.");
            await RunSummaryWriteAsync(target.Revision, async expected =>
            {
                if (_scopedReadNonce is not null || !MainWindow.LegacySummaryRoundTripCurrent(target.ConnectionString) ||
                    _sqlConnectionString != target.ConnectionString || _contractId != target.ContractId ||
                    expected != target.Revision || token.IsCancellationRequested || !ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                    throw new InvalidOperationException("Документ изменился до импорта.");
                var result = await Task.Run(() => SqlServerSummaryExcel.Apply(target.ConnectionString,
                    target.ContractId, request.File, request.Preview));
                if (ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                    undo.RecordChange(target.ContractId, result.Before, result.After);
                return (result.Revision, $"Из Excel загружено полей: {result.Changed}.");
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!_detached) SetStatus("Excel: " + ex.Message, true); }
        finally
        {
            _summaryExcelCancellation = null;
            if (!_detached && SummaryExcelButton is { } current)
                current.IsEnabled = !LinkedSummaryWorkPending && SummarySnapshotReady;
        }
    }
}
