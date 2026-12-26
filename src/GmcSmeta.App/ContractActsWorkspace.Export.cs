using System.Diagnostics;
using System.IO;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private CancellationTokenSource? _summaryExportCancellation;

    internal sealed record ProgressExportBinding(DocRow Document, string Title, SqlWriteFeedCursor Cursor);
    private Func<ProgressExportBinding?>? _readProgressExportOwner;

    private static bool CoversProgressFloor(SqlWriteFeedCursor? cursor, SqlWriteFeedCursor floor, bool recheck) =>
        cursor?.IsCompletedContinuationOf(floor) == true || recheck && floor.IsCompletedContinuationOf(cursor);

    // Before the final proof, a completely known same-generation advance
    // can still be covered by the final Snapshot. At publication all floors
    // must be covered by that very Snapshot, not merely compatible with it.
    private bool CanExportOwnedProgress(SqlWriteFeedCursor? cursor, bool recheck = false) =>
        cursor is { IsPartial: false } &&
        _ownedKs2LaunchCursor is { } launch && CoversProgressFloor(cursor, launch, recheck) &&
        (_ownedProgressObserved is not { } observed || CoversProgressFloor(cursor, observed, recheck)) &&
        (EmbeddedEditor.ScopedReadCursor is not { } editor || CoversProgressFloor(cursor, editor, recheck));

    private void ExplainSummaryExportBlock(string reason) =>
        MessageBox.Show(Window.GetWindow(this), reason, "Сводная в Excel", MessageBoxButton.OK, MessageBoxImage.Information);

    private async void SummaryExport_Click(object sender, RoutedEventArgs e)
    {
        const string refreshMessage = "Не удалось подтвердить актуальность сводной. Дождитесь обновления или откройте «Сводную» заново.";
        if (_summaryExportCancellation is not null || !IsVisible || SummaryPage.Visibility != Visibility.Visible) return;
        if (_summaryCancellation is not null)
        {
            ExplainSummaryExportBlock("Дождитесь загрузки сводной и повторите экспорт.");
            return;
        }
        if (_ownedKs2Nonce is null ? string.IsNullOrWhiteSpace(_summaryRevision) :
            !CanExportOwnedProgress(_ownedProgressCursor))
        {
            ExplainSummaryExportBlock(refreshMessage);
            return;
        }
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
        var acts = SqlKsProgressExportProjection.InWorkbookOrder(_summaryActs);
        var title = _title;
        var date = DateTime.Today;
        var version = _summaryVersion;
        var nonce = _ownedKs2Nonce;
        var cursor = _ownedProgressCursor;
        var kinds = _ownedProgressKinds;
        var connection = _connectionString;
        var contract = _contractId;
        var owner = Window.GetWindow(this);
        var readOwner = _readProgressExportOwner;
        var boundOwner = nonce is null ? null : readOwner?.Invoke();
        if (nonce is not null && (owner is not { IsLoaded: true } || boundOwner is null ||
            boundOwner.Title != title || boundOwner.Document.Id != contract ||
            !CoversProgressFloor(cursor, boundOwner.Cursor, recheck: true)))
        {
            ExplainSummaryExportBlock(refreshMessage);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _summaryExportCancellation = cancellation;
        var token = cancellation.Token;
        var originalContent = SummaryExportButton.Content;
        SummaryExportButton.IsEnabled = false;
        SqlWriteFeedCursor? verified = null;
        bool OwnedVisitCurrent(SqlWriteFeedCursor? proof)
        {
            var live = readOwner?.Invoke();
            return ReferenceEquals(readOwner, _readProgressExportOwner) && boundOwner is not null && live is not null &&
                ReferenceEquals(owner, Window.GetWindow(this)) && owner is { IsLoaded: true } &&
                ReferenceEquals(boundOwner.Document, live.Document) && live.Title == title && title == _title &&
                ReferenceEquals(totals, _totals) && live.Cursor.IsCompletedContinuationOf(boundOwner.Cursor) &&
                CanExportOwnedProgress(proof ?? cursor, recheck: proof is null) &&
                CoversProgressFloor(proof ?? cursor, live.Cursor, recheck: proof is null);
        }
        bool ViewCurrent() => !token.IsCancellationRequested && version == _summaryVersion &&
            IsLoaded && IsVisible && SummaryPage.Visibility == Visibility.Visible &&
            ReferenceEquals(summary, _summary) && nonce == _ownedKs2Nonce &&
            connection == _connectionString && contract == _contractId &&
            ReferenceEquals(kinds, _ownedProgressKinds) &&
            ReferenceEquals(cursor, _ownedProgressCursor);
        bool IsCurrent() => ViewCurrent() && (nonce is null || OwnedVisitCurrent(verified));
        try
        {
            if (nonce is not null && !IsCurrent()) return;
            var invalid = Path.GetInvalidFileNameChars();
            var path = ContractDocumentSave.Destination(owner, "Сохранить в Excel",
                "Excel (*.xlsx)|*.xlsx", ".xlsx",
                string.Concat(("Сводная — " + title).Select(c => invalid.Contains(c) ? ' ' : c)).Trim());
            if (path is null || !IsCurrent()) return;
            var destination = Path.GetFullPath(path);
            SummaryExportButton.Content = "Формирование Excel…";
            var timer = Stopwatch.StartNew();
            await using var prepared = await Task.Run(() => ExportFilePublication.Stage(destination, stream =>
            {
                using var book = KsProgressWorkbook.Create(summary, totals, acts, title, date, token);
                token.ThrowIfCancellationRequested();
                KsProgressExcelVerification.SaveAndVerify(book, stream, summary, totals, acts, token);
                token.ThrowIfCancellationRequested();
            }), token);
            var renderMs = timer.ElapsedMilliseconds;
            if (!IsCurrent()) return;

            timer.Restart();
            if (nonce is null)
                await Task.Run(prepared.Publish);
            else if (!await prepared.PublishIfProvenAsync(ViewCurrent,
                ct => SqlKpExportProjection.VerifyAsync(connection, nonce, cursor, kinds,
                    (conn, tx, readToken) => SqlKsProgressExportProjection.Read(conn, tx, contract, readToken),
                    fresh => SqlKsProgressExportProjection.SameWorkbookInputs(boundOwner!.Document,
                        totals, summary, acts, fresh, ct), ct),
                proof => OwnedVisitCurrent(verified = proof), token)) return;
            Trace.WriteLine($"KS progress export: render+stage={renderMs}ms; verify+publish={timer.ElapsedMilliseconds}ms");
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
            _summaryExportCancellation = null;
            SummaryExportButton.Content = originalContent;
            SummaryExportButton.IsEnabled = true;
        }
    }
}
