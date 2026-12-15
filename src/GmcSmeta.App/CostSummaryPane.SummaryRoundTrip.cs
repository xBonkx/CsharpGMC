using System.Threading;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class CostSummaryPane
{
    private CancellationTokenSource? _roundTripCancellation;
    private bool RoundTripCurrent(SummaryRoundTripUi.Target target, long attachment, long generation) =>
        MainWindow.LegacySummaryRoundTripCurrent(target.ConnectionString) &&
        CanUseSnapshot && CostTabs.SelectedIndex == 2 && _connectionString == target.ConnectionString &&
        _contractId == target.ContractId && _revision == target.Revision &&
        attachment == Interlocked.Read(ref _attachmentGeneration) && generation == _loadGeneration;
    private bool RoundTripCanImport(SummaryRoundTripUi.Target target, long attachment, long generation) =>
        RoundTripCurrent(target, attachment, generation) && !_readOnly &&
        MainWindow.GetSummaryRoundTripUndo(target.ConnectionString) is not null && SummaryRoundTripUi.PilotWritable(target.ConnectionString);

    private void SummaryRoundTripMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || _roundTripCancellation is not null || !CanUseSnapshot) return;
        var target = new SummaryRoundTripUi.Target(_connectionString, _contractId, _revision);
        var attachment = Interlocked.Read(ref _attachmentGeneration);
        var generation = _loadGeneration;
        if (!RoundTripCurrent(target, attachment, generation)) return;
        SummaryRoundTripUi.OpenMenu(button, RoundTripCanImport(target, attachment, generation),
            () => _ = RoundTripAsync(target, attachment, generation, false),
            () => _ = RoundTripAsync(target, attachment, generation, true),
            () => { if (RoundTripCurrent(target, attachment, generation)) Export_Click(sender, e); });
    }

    private async Task RoundTripAsync(SummaryRoundTripUi.Target target, long attachment, long generation, bool import)
    {
        if (_roundTripCancellation is not null || !RoundTripCurrent(target, attachment, generation) ||
            import && !RoundTripCanImport(target, attachment, generation)) return;
        if (!GridEditInteraction.TryCommitEditor(SummaryGrid) || !RoundTripCurrent(target, attachment, generation)) return;
        using var cancellation = new CancellationTokenSource();
        _roundTripCancellation = cancellation;
        var token = cancellation.Token;
        RoutedEventHandler unload = (_, _) => cancellation.Cancel();
        Unloaded += unload;
        try
        {
            if (!import)
            {
                await SummaryRoundTripUi.ExportAsync(Window.GetWindow(this), target, token,
                    () => RoundTripCurrent(target, attachment, generation));
                return;
            }
            var undo = MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)
                ?? throw new InvalidOperationException("История отмены недоступна для этого подключения.");
            var request = await SummaryRoundTripUi.ReadPreviewAsync(Window.GetWindow(this), target, token,
                () => RoundTripCanImport(target, attachment, generation));
            if (request is null || token.IsCancellationRequested) return;
            if (!RoundTripCanImport(target, attachment, generation) || !ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                throw new InvalidOperationException("Сводная изменилась. Откройте импорт заново.");
            if (!SummaryRoundTripUi.Confirm(Window.GetWindow(this), request.Preview)) return;
            if (token.IsCancellationRequested || !RoundTripCanImport(target, attachment, generation) ||
                !ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                throw new InvalidOperationException("Документ изменился после предпросмотра.");
            using var operation = BeginCostOperation();
            if (operation is null) return;
            // Capture the operation revision on the dispatcher before sending SQL.
            if (ServerRevision() != target.Revision)
                throw new InvalidOperationException("Ревизия изменилась до импорта.");
            SetStatus("Загрузка изменений сводной…");
            var result = await Task.Run(() => SqlServerSummaryExcel.Apply(target.ConnectionString,
                target.ContractId, request.File, request.Preview));
            if (ReferenceEquals(undo, MainWindow.GetSummaryRoundTripUndo(target.ConnectionString)))
                undo.RecordChange(target.ContractId, result.Before, result.After);
            if (_attached && attachment == Interlocked.Read(ref _attachmentGeneration) &&
                _connectionString == target.ConnectionString && _contractId == target.ContractId)
            {
                _revision = result.Revision;
                SetStatus($"Из Excel загружено полей: {result.Changed}. Выполняется сверка…");
            }
            // CostOperation.Dispose requires a full readback after any write attempt.
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (_attached) SetStatus("Excel: " + ex.Message); }
        finally
        {
            Unloaded -= unload;
            _roundTripCancellation = null;
        }
    }
}
