using System.Globalization;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Render the accepted summary snapshot without touching WPF controls
/// or querying SQL. The caller owns the returned workbook.</summary>
internal static class KsProgressWorkbook
{
    // Title, date, progress, then table headings. No spacer row.
    internal const int HeaderRow = 4;
    internal const int FirstDataRow = HeaderRow + 1;
    // Explicit currency symbol, independent of the workstation currency locale.
    private const string MoneyFormat = "#,##0.00 \"₽\"";

    internal static XLWorkbook Create(SqlServerActs.SummaryData summary, ContractTotals totals,
        IReadOnlyList<SqlServerActs.ActInfo> acts, string title, DateTime date, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var book = new XLWorkbook { CalculateMode = XLCalculateMode.Auto };
        try
        {
            var sheet = book.Worksheets.Add("Лист1");
            var headers = new List<string> { "№", "Наименование", "Ед.", "По смете", "Цена", "Сумма по смете" };
            headers.AddRange(acts.Select(a => "КС № " + a.Number));
            headers.AddRange(new[] { "Сдано всего", "Сдано, руб.", "Остаток", "Остаток, руб.", "Выдано на объект" });
            sheet.Cell(1, 1).Value = title + " — сводная по выполнению";
            sheet.Cell(1, 1).Style.Font.Bold = true;
            sheet.Cell(2, 1).Value = $"на {date:dd.MM.yyyy}";
            sheet.Cell(3, 1).Value = ProgressCaption(totals, acts);
            XlsxExport.Header(sheet, HeaderRow, headers);
            int index = FirstDataRow;
            var actColumns = acts.Select((act, i) => (act.Id, Column: 7 + i))
                .ToDictionary(a => a.Id, a => a.Column);
            foreach (var row in VisibleSummaryRows(summary))
            {
                token.ThrowIfCancellationRequested();
                if (row.IsSection)
                {
                    sheet.Cell(index, 2).Value = row.Name;
                    sheet.Range(index, 1, index, headers.Count).Style.Font.Bold = true;
                    sheet.Range(index, 1, index, headers.Count).Style.Fill.BackgroundColor =
                        ClosedXML.Excel.XLColor.FromHtml("#EEF2F7");
                    index++;
                    continue;
                }
                var numberCell = sheet.Cell(index, 1);
                if (TryNumericPositionNumber(row.Num, out var number))
                {
                    numberCell.Value = number;
                    numberCell.Style.NumberFormat.Format = "0";
                }
                else numberCell.Value = row.Num;
                sheet.Cell(index, 2).Value = row.Name;
                sheet.Cell(index, 3).Value = row.Unit;
                sheet.Cell(index, 4).Value = (double)row.QtyRaw;
                sheet.Cell(index, 5).Value = (double)row.PriceRaw;
                sheet.Cell(index, 6).FormulaA1 = $"D{index}*E{index}";
                foreach (var (actId, quantity) in row.PerAct)
                    if (quantity != 0m && actColumns.TryGetValue(actId, out var column))
                        sheet.Cell(index, column).Value = (double)quantity;
                var offset = 7 + acts.Count;
                // Same quantity rules as KsProgressProjection: all displayed acts,
                // including drafts and corrections; preserve negative remaining quantities.
                var doneLetter = sheet.Cell(index, offset).Address.ColumnLetter;
                sheet.Cell(index, offset).FormulaA1 = acts.Count > 0
                    ? $"SUM(G{index}:{sheet.Cell(index, offset - 1).Address.ColumnLetter}{index})" : "0";
                sheet.Cell(index, offset + 1).Value = (double)row.DoneSumRaw;
                sheet.Cell(index, offset + 2).FormulaA1 = $"D{index}-{doneLetter}{index}";
                sheet.Cell(index, offset + 3).Value = (double)row.LeftSumRaw;
                sheet.Cell(index, offset + 4).Value = (double)row.IssuedRaw;
                sheet.Range(index, 4, index, offset + 4).Style.NumberFormat.Format = "#,##0.######";
                // Excel keeps the decimal separator in 0.### for whole values.
                // Decide from the displayed precision, including values rounding to zero.
                foreach (var column in Enumerable.Range(7, acts.Count).Prepend(4)
                             .Append(offset).Append(offset + 2).Append(offset + 4))
                {
                    var cell = sheet.Cell(index, column);
                    if (cell.IsEmpty()) continue;
                    var raw = column == offset ? (double)row.DoneRaw
                        : column == offset + 2 ? (double)row.LeftRaw : cell.GetDouble();
                    var displayed = Math.Round(raw, 6, MidpointRounding.AwayFromZero);
                    if (displayed == Math.Truncate(displayed))
                        cell.Style.NumberFormat.Format = "#,##0";
                }
                sheet.Cell(index, 5).Style.NumberFormat.Format = MoneyFormat;
                sheet.Cell(index, 6).Style.NumberFormat.Format = MoneyFormat;
                sheet.Cell(index, offset + 1).Style.NumberFormat.Format = MoneyFormat;
                sheet.Cell(index, offset + 3).Style.NumberFormat.Format = MoneyFormat;
                if (row.FullyClosed)
                    sheet.Range(index, 1, index, headers.Count).Style.Fill.BackgroundColor =
                        ClosedXML.Excel.XLColor.FromHtml("#DCFCE7");
                index++;
            }
            // как в Python export_summary_excel: Сдано, руб. = 8+n, Остаток, руб. = 10+n
            sheet.Cell(index, 2).Value = "ИТОГО материалы";
            foreach (var column in new[] { 6, 8 + acts.Count, 10 + acts.Count })
            {
                var letter = sheet.Cell(FirstDataRow, column).Address.ColumnLetter;
                sheet.Cell(index, column).FormulaA1 = index > FirstDataRow
                    ? $"SUM({letter}{FirstDataRow}:{letter}{index - 1})" : "0";
            }
            sheet.Range(index, 2, index, headers.Count).Style.Font.Bold = true;
            sheet.Range(index, 6, index, 6).Style.NumberFormat.Format = MoneyFormat;
            sheet.Cell(index, 8 + acts.Count).Style.NumberFormat.Format = MoneyFormat;
            sheet.Cell(index, 10 + acts.Count).Style.NumberFormat.Format = MoneyFormat;
            index++;
            sheet.Cell(index, 2).Value = "СМР";
            sheet.Cell(index, 6).Value = (double)totals.Smr;
            for (var i = 0; i < acts.Count; i++)
            {
                sheet.Cell(index, 7 + i).Value = (double)acts[i].Smr;
                sheet.Cell(index, 7 + i).Style.NumberFormat.Format = MoneyFormat;
            }
            // The individual act SMR values are the inputs; do not reconstruct gross act totals
            // or historical material prices from today's estimate.
            var lastActLetter = sheet.Cell(index, Math.Max(7, 6 + acts.Count)).Address.ColumnLetter;
            var smrDoneLetter = sheet.Cell(index, 8 + acts.Count).Address.ColumnLetter;
            sheet.Cell(index, 8 + acts.Count).FormulaA1 = acts.Count > 0
                ? $"SUM(G{index}:{lastActLetter}{index})" : "0";
            sheet.Cell(index, 10 + acts.Count).FormulaA1 = $"F{index}-{smrDoneLetter}{index}";
            sheet.Range(index, 2, index, headers.Count).Style.Font.Bold = true;
            sheet.Range(index, 6, index, 6).Style.NumberFormat.Format = MoneyFormat;
            sheet.Cell(index, 8 + acts.Count).Style.NumberFormat.Format = MoneyFormat;
            sheet.Cell(index, 10 + acts.Count).Style.NumberFormat.Format = MoneyFormat;
            index++;
            sheet.Cell(index, 2).Value = "Сумма акта (с НДС)";
            for (var i = 0; i < acts.Count; i++)
            {
                sheet.Cell(index, 7 + i).Value = (double)acts[i].Total;
                sheet.Cell(index, 7 + i).Style.Font.Bold = true;
                sheet.Cell(index, 7 + i).Style.NumberFormat.Format = MoneyFormat;
            }
            sheet.Range(index, 2, index, headers.Count).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(HeaderRow);
            sheet.SheetView.FreezeColumns(2);

            token.ThrowIfCancellationRequested();
            ApplyLayout(sheet, index, headers.Count, token);
            token.ThrowIfCancellationRequested();
            return book;
        }
        catch
        {
            book.Dispose();
            throw;
        }
    }

    // The exported overview text is a snapshot too; use the same caption for acceptance.
    internal static string ProgressCaption(ContractTotals totals, IReadOnlyList<SqlServerActs.ActInfo> acts)
    {
        var matClosed = acts.Sum(a => a.Materials);
        var smrClosed = acts.Sum(a => a.Smr);
        var signed = acts.Where(a => a.Signed).Sum(a => a.Total);
        return $"Материалы: сдано {Money.Format(matClosed)} из {Money.Format(totals.Materials)} " +
            $"({PctOf(matClosed, totals.Materials):0.0}%)   ·   СМР: {Money.Format(smrClosed)} из " +
            $"{Money.Format(totals.Smr)} ({PctOf(smrClosed, totals.Smr):0.0}%)   ·   Всего: " +
            $"{Money.Format(signed)} из {Money.Format(totals.Total)} ({PctOf(signed, totals.Total):0.0}%)";
    }

    // Only canonical integers are numbers. Hierarchical identifiers, leading zeros
    // and identifiers beyond Excel's 15-digit precision must remain literal.
    internal static bool TryNumericPositionNumber(string text, out long number)
    {
        number = 0;
        return text.Length is > 0 and <= 15 &&
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
            number.ToString(CultureInfo.InvariantCulture) == text;
    }

    private static decimal PctOf(decimal part, decimal whole) =>
        whole == 0m ? 0m : part / whole * 100m;

    private static void ApplyLayout(IXLWorksheet sheet, int lastRow, int lastColumn, CancellationToken token)
    {
        // The title and summary belong to the whole table, not to the number column.
        for (var row = 1; row <= 3; row++)
        {
            sheet.Range(row, 1, row, lastColumn).Merge();
            var cell = sheet.Cell(row, 1);
            cell.Style.Alignment.WrapText = false;
            cell.Style.Alignment.ShrinkToFit = true;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Font.FontSize = row == 1 ? 11 : 9;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        }
        sheet.Row(1).Height = 16;
        sheet.Row(2).Height = 13;
        sheet.Row(3).Height = 13;
        sheet.Column(1).Width = 6;
        sheet.Column(2).Width = 50;
        sheet.Column(3).Width = 7;
        for (var column = 4; column <= lastColumn; column++)
        {
            token.ThrowIfCancellationRequested();
            // Include totals and rows beyond 200, but exclude the long report heading.
            // Fit values, not the long captions; headers are allowed to wrap.
            // Footer money in the act columns is included in the measurement.
            var minWidth = column == 6 || column == lastColumn ? 11 : 8;
            sheet.Column(column).AdjustToContents(FirstDataRow, lastRow, minWidth, 28);
        }
        var table = sheet.Range(HeaderRow, 1, lastRow, lastColumn);
        table.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        // Explicit cell borders remain visible on filled section and completed rows.
        table.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        table.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        table.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        sheet.Range(FirstDataRow, 2, lastRow, 2).Style.Alignment.WrapText = true;
        sheet.Range(HeaderRow, 1, HeaderRow, lastColumn).Style.Font.FontSize = 9;
        sheet.Row(HeaderRow).Height = 26;
        // ClosedXML auto-height does not measure soft wraps. Measure the same font
        // explicitly, keeping the cell value intact and allowing for word boundaries.
        var engine = ClosedXML.Graphics.DefaultGraphicEngine.Instance.Value;
        var available = sheet.Column(2).Width * engine.GetMaxDigitWidth(sheet.Style.Font, 96) - 12;
        for (var row = FirstDataRow; row <= lastRow; row++)
        {
            token.ThrowIfCancellationRequested();
            var cell = sheet.Cell(row, 2);
            var lines = 0;
            foreach (var paragraph in cell.GetString().Replace("\r", "").Split('\n'))
            {
                lines++;
                double used = 0;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var width = engine.GetTextWidth(word + " ", cell.Style.Font, 96);
                    if (used > 0 && used + width > available) { lines++; used = 0; }
                    while (width > available) { lines++; width -= available; }
                    used += width;
                }
            }
            // Compact single-line rows; grow only when the name actually wraps.
            var lineHeight = Math.Max(14, engine.GetTextHeight(cell.Style.Font, 96) * 0.75);
            sheet.Row(row).Height = Math.Min(409, Math.Max(15, lines * lineHeight + 1));
        }
    }

    private sealed record SummaryExportRow(
        bool IsSection, string Num, string Name, string Unit,
        decimal QtyRaw, decimal PriceRaw, decimal DoneRaw, decimal DoneSumRaw,
        decimal LeftRaw, decimal LeftSumRaw, decimal IssuedRaw, bool FullyClosed,
        IReadOnlyDictionary<long, decimal> PerAct);

    private static IEnumerable<SummaryExportRow> VisibleSummaryRows(SqlServerActs.SummaryData summary)
    {
        foreach (var (system, sectionHeader, positions) in KsWorkspaceProjection.ExportSummaryGroups(summary))
        {
            yield return new SummaryExportRow(true, "", sectionHeader
                ? system.Name : (system.IsSub ? "      ↳  " : "") + system.Name, "", 0m, 0m, 0m, 0m, 0m, 0m, 0m,
                false, new Dictionary<long, decimal>());
            // A parent heading is only a heading, even when its system has its own positions.
            if (sectionHeader) continue;
            foreach (var p in positions)
                yield return new SummaryExportRow(false, p.NumText, p.Name, p.Unit,
                    p.QtyByKp, p.Price, p.Done, p.DoneSum, p.Left, p.LeftSum, p.Issued,
                    Math.Abs(p.Left) <= 0.000001m, p.PerAct);
        }
    }
}
