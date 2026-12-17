using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private CancellationTokenSource? _summaryExcelCancellation;

    internal async void SummaryExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_summaryExcelCancellation is not null) return;
        if (!SummarySnapshotReady || _summaryCellWorkerActive ||
            SummaryGrid?.ItemsSource is not ObservableCollection<SummaryRow> rows)
        {
            SetStatus("Обновите сводную перед выгрузкой.", true);
            return;
        }
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var document = _estimate;
        var displayedDocument = _doc;
        var cursor = _scopedSummaryCursor;
        var owner = _scopedCursor;
        var observed = _summaryFeedObserved;
        var kinds = _summaryFeedKinds;
        var data = _costSummaryData;
        var amounts = _summaryPublishedAmounts;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var viewGeneration = _summaryViewRestoreGeneration;
        var options = nonce is null ? null : CaptureSummaryProjectionOptions();
        bool CurrentOwnedBasis() =>
            nonce is not null && nonce == _scopedReadNonce && IsLoaded && IsVisible &&
            _visibleEstimateMode == "summary" && SummarySnapshotReady && !_summaryCellWorkerActive &&
            !_summarySearchProjection.IsPending && !_summaryProjection.IsPending &&
            _summaryDeferredRows is null && !HasGridEdit(SummaryGrid) &&
            GridEditInteraction.EditingCellContent(SummaryGrid) is null &&
            contract == _contractId && connection == _sqlConnectionString &&
            visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            viewGeneration == _summaryViewRestoreGeneration &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(displayedDocument, _doc) && ReferenceEquals(data, _costSummaryData) &&
            data is not null && ReferenceEquals(amounts?.Data, data) &&
            ReferenceEquals(amounts, _summaryPublishedAmounts) &&
            ReferenceEquals(rows, SummaryGrid?.ItemsSource) &&
            cursor is { IsPartial: false } && ReferenceEquals(cursor, _scopedSummaryCursor) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(cursor, _summaryFeedBasis) &&
            observed is { IsPartial: false } && observed.IsCompletedContinuationOf(cursor) &&
            ReferenceEquals(observed, _summaryFeedObserved) && kinds is not null &&
            ReferenceEquals(kinds, _summaryFeedKinds) && options is not null &&
            SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options);
        if (nonce is not null && !CurrentOwnedBasis())
        {
            SetStatus("Обновите сводную перед выгрузкой.", true);
            return;
        }
        // Capture the displayed report before the modal save dialog. A later
        // refresh cannot mix rows, totals or title from a different view.
        var snapshot = rows.Select(row => row with { MemberIds = row.MemberIds.ToArray() }).ToArray();
        var title = "Сводная — " + (_estimate?.Title ?? _contractId.ToString());
        using var cancellation = new CancellationTokenSource();
        _summaryExcelCancellation = cancellation;
        var token = cancellation.Token;
        // The retained observation has already proved the displayed basis
        // unchanged. Probe from that exact observation, not a newer owner.
        SqlWriteFeedCursor? validatedCursor = null;
        async Task RequireFresh(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (nonce is null || observed is not { IsPartial: false } || kinds is null || data is null)
                throw new SqlWriteDependencyException("Нет полного снимка экспорта сводной.");
            validatedCursor = await SqlKpExportProjection.VerifyAsync(connection, nonce, observed, kinds,
                (conn, tx, inner) =>
                {
                    var fresh = SqlServerCostSummary.Summary(conn, contract, out var totals, out _, inner,
                        transaction: tx, rehearsalSchema: 32);
                    if (totals is null || totals.Id != contract)
                        throw new SqlWriteDependencyException("Документ сводной больше недоступен.");
                    return fresh;
                }, fresh => SqlKpExportProjection.SameSummary(data, fresh), ct);
        }
        bool CurrentExport() => !token.IsCancellationRequested && CurrentOwnedBasis() &&
            (validatedCursor is null || validatedCursor.IsCompletedContinuationOf(_summaryFeedObserved) &&
                validatedCursor.IsCompletedContinuationOf(_scopedCursor));
        if (nonce is not null && ReferenceEquals(_scopedEstimatePollOwner, SummaryPanel))
            _scopedEstimatePollCancellation?.Cancel();
        if (SummaryExcelButton is { } button) button.IsEnabled = false;
        try
        {
            await ContractDocumentSave.XlsxAsync(Window.GetWindow(this), title,
                () => SummaryDisplayedExcel.Create(snapshot, token), token,
                isCurrent: nonce is null ? null : CurrentExport,
                requireFresh: nonce is null ? null : RequireFresh);
        }
        finally
        {
            _summaryExcelCancellation = null;
            if (!_detached && SummaryExcelButton is { } current)
                current.IsEnabled = SummarySnapshotReady;
        }
    }
}

/// <summary>Report of the current view, not an editable round-trip workbook.</summary>
internal static class SummaryDisplayedExcel
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    internal static XLWorkbook Create(IReadOnlyList<EstimateView.SummaryRow> rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var book = new XLWorkbook();
        try
        {
            var sheet = book.Worksheets.Add("Лист1");
            Fill(sheet, rows, token);
            token.ThrowIfCancellationRequested();
            sheet.Columns().AdjustToContents(1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
            return book;
        }
        catch
        {
            book.Dispose();
            throw;
        }
    }

    internal static void Fill(IXLWorksheet sheet, IReadOnlyList<EstimateView.SummaryRow> rows,
        CancellationToken token = default)
    {
        var captions = new[]
        {
            "Наименование", "Ед.", "Кол-во",
            "Мат. закупка\n₽/ед.", "Мат. клиенту\n₽/ед.",
            "Мат. закупка\n₽", "Мат. клиенту\n₽",
            "СМР закупка\n₽/ед.", "СМР клиенту\n₽/ед.",
            "СМР закупка\n₽", "СМР клиенту\n₽",
            "Итого закупка\n₽", "Итого клиенту\n₽",
            "Маржа\nматериалов, ₽", "Маржа\nработ, ₽", "Наценка\nСМР, %",
        };
        for (var c = 1; c <= captions.Length; c++)
            sheet.Cell(1, c).Value = captions[c - 1];
        var header = sheet.Range(1, 1, 1, captions.Length);
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.FromHtml("#253041");
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#F0F1F3");
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        header.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        header.Style.Alignment.WrapText = true;
        header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        header.Style.Border.BottomBorderColor = XLColor.FromHtml("#BFC5CD");
        sheet.Row(1).Height = 32;
        var index = 2;
        foreach (var r in rows)
        {
            token.ThrowIfCancellationRequested();
            sheet.Cell(index, 1).Value = r.Name;
            sheet.Cell(index, 2).Value = r.Unit;
            var values = new[]
            {
                r.QtyText, r.CostUnitText, r.PriceUnitText, r.MCostText, r.MSellText,
                r.WorkCostText, r.WorkSellText, r.WCostText, r.WSellText,
                r.TotalCostText, r.TotalSellText, r.MatMarginText, r.WorkMarginText, r.MarkupText
            };
            for (int i = 0; i < values.Length; i++)
                WriteDisplayedNumber(sheet.Cell(index, i + 3), values[i], i == 0);
            if (r.Kind is "system" or "total")
            {
                var band = sheet.Range(index, 1, index, captions.Length);
                band.Style.Font.Bold = true;
                band.Style.Fill.BackgroundColor = XLColor.FromHtml("#E5E7EB");
                band.Style.Border.TopBorder = XLBorderStyleValues.Thin;
                band.Style.Border.TopBorderColor = XLColor.FromHtml("#BFC5CD");
            }
            index++;
        }
        sheet.SheetView.FreezeRows(1);
    }

    private static void WriteDisplayedNumber(IXLCell cell, string text, bool quantity)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        // Parse only the already formatted Russian display numbers, never
        // evaluate formulas or turn unknown markers into zero.
        var normalized = text.Replace("\u00a0", "").Replace("\u202f", "")
            .Replace(" ", "").Replace('−', '-');
        if (decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                Ru, out var value))
        {
            cell.Value = (double)value;
            cell.Style.NumberFormat.Format = quantity
                ? (value == decimal.Truncate(value) ? "#,##0" : "#,##0.###")
                : "#,##0.00";
        }
        else cell.Value = text;
    }
}
