using System.Diagnostics;
using System.IO;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private CancellationTokenSource? _summaryExportCancellation;

    // A pinned workbook may still publish when the owner advances to a floor
    // already covered by its snapshot, but not after a newer observation.
    private bool CanExportOwnedProgress(SqlWriteFeedCursor? cursor) =>
        cursor is { IsPartial: false } &&
        _ownedKs2LaunchCursor is { } launch && cursor.IsCompletedContinuationOf(launch) &&
        (_ownedProgressObserved is not { } observed || cursor.IsCompletedContinuationOf(observed)) &&
        (EmbeddedEditor.ScopedReadCursor is not { } editor || cursor.IsCompletedContinuationOf(editor));

    private async void SummaryExport_Click(object sender, RoutedEventArgs e)
    {
        if (_summaryExportCancellation is not null || _summaryCancellation is not null ||
            !IsVisible || SummaryPage.Visibility != Visibility.Visible ||
            (_ownedKs2Nonce is null ? string.IsNullOrWhiteSpace(_summaryRevision) :
                !CanExportOwnedProgress(_ownedProgressCursor))) return;
        var summary = _summary;
        var totals = _totals;
        if (summary is null || totals is null || _summaryActs.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "Сначала откройте сводную: нет данных.",
                "Сводная в Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Snapshot collections are replaced on reload, never edited by the UI.
        // Capture the act order, title and date before the dialog/worker.
        var acts = _summaryActs.OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
        var title = _title;
        var date = DateTime.Today;
        var version = _summaryVersion;
        var nonce = _ownedKs2Nonce;
        var cursor = _ownedProgressCursor;
        var kinds = _ownedProgressKinds;
        var connection = _connectionString;
        var contract = _contractId;
        var owner = Window.GetWindow(this);
        using var cancellation = new CancellationTokenSource();
        _summaryExportCancellation = cancellation;
        var token = cancellation.Token;
        var originalContent = SummaryExportButton.Content;
        SummaryExportButton.IsEnabled = false;
        ExportFilePublication.PreparedExport? prepared = null;
        bool IsCurrent() => !token.IsCancellationRequested && version == _summaryVersion &&
            IsLoaded && IsVisible && SummaryPage.Visibility == Visibility.Visible &&
            ReferenceEquals(summary, _summary) && nonce == _ownedKs2Nonce &&
            connection == _connectionString && contract == _contractId &&
            ReferenceEquals(kinds, _ownedProgressKinds) &&
            ReferenceEquals(cursor, _ownedProgressCursor) &&
            (nonce is null || CanExportOwnedProgress(cursor));
        try
        {
            var invalid = Path.GetInvalidFileNameChars();
            var path = ContractDocumentSave.Destination(owner, "Сохранить в Excel",
                "Excel (*.xlsx)|*.xlsx", ".xlsx",
                string.Concat(("Сводная — " + title).Select(c => invalid.Contains(c) ? ' ' : c)).Trim());
            if (path is null || !IsCurrent()) return;
            var destination = Path.GetFullPath(path);
            SummaryExportButton.Content = "Формирование Excel…";
            var timer = Stopwatch.StartNew();
            prepared = await Task.Run(() => ExportFilePublication.Stage(destination, stream =>
            {
                using var book = KsProgressWorkbook.Create(summary, totals, acts, title, date, token);
                token.ThrowIfCancellationRequested();
                KsProgressExcelVerification.SaveAndVerify(book, stream, summary, totals, acts, token);
                token.ThrowIfCancellationRequested();
            }), token);
            var renderMs = timer.ElapsedMilliseconds;
            if (!IsCurrent()) return;

            // The owned refresh poll is suspended for this export. The
            // displayed floor alone cannot detect another client's changes
            // during the dialog or rendering. Reuse its bounded no-change
            // checkpoint, without rereading the summary or holding SQL open
            // while publishing the file.
            if (nonce is not null)
            {
                var checkpoint = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                    SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                        probeCursor: cursor, probeKinds: kinds), token);
                if (!checkpoint.Unchanged || checkpoint.HistoryLost)
                    throw new SqlWriteDependencyException("Данные сводной изменились. Обновите сводную и повторите экспорт.");
                if (!IsCurrent()) return;
            }

            // Commit point: after this check publication is allowed to finish.
            // Navigation cannot start another export until this one exits.
            timer.Restart();
            if (nonce is null)
                await Task.Run(prepared.Publish);
            else
                prepared.Publish();
            Trace.WriteLine($"KS progress export: render+stage={renderMs}ms; publish={timer.ElapsedMilliseconds}ms");
            if (!IsCurrent()) return;
            try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true }); }
            catch { /* The saved workbook is valid without a viewer. */ }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrent())
                MessageBox.Show(owner, ex.Message, "Сводная в Excel", MessageBoxButton.OK, MessageBoxImage.Warning);
            else Trace.WriteLine("KS progress export failed after navigation: " + ex.GetType().Name);
        }
        finally
        {
            if (prepared is not null) await Task.Run(prepared.Dispose);
            _summaryExportCancellation = null;
            SummaryExportButton.Content = originalContent;
            SummaryExportButton.IsEnabled = true;
        }
    }
}
