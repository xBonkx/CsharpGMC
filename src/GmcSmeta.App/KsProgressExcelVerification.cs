using System.IO;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Audit saved Excel against the accepted program snapshot. Annotate mismatches
/// without altering their values or formulas. No SQL access or user-data writes.</summary>
internal static class KsProgressExcelVerification
{
    private sealed record Issue(string Address, string Field, string Expected, string Actual, string Detail);

    internal static int SaveAndVerify(XLWorkbook book, Stream stream,
        SqlServerActs.SummaryData summary, ContractTotals totals,
        IReadOnlyList<SqlServerActs.ActInfo> acts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Loaded workbooks can retain a clean but stale formula cache. Force every
        // formula to recalculate, including dependent footer cells, before saving.
        book.RecalculateAllFormulas();
        token.ThrowIfCancellationRequested();
        book.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        using var saved = new XLWorkbook(stream);
        var issues = Verify(saved.Worksheet(1), summary, totals, acts, token);
        token.ThrowIfCancellationRequested();
        if (issues.Count == 0) return 0;

        // Annotate the actual reopened file. Never replace or repair the offending values.
        var sheet = saved.Worksheet(1);
        var report = saved.Worksheets.Add("Контроль");
        report.Cell(1, 1).Value = $"Обнаружено расхождений: {issues.Count}. Исходные данные — программа.";
        report.Range(1, 1, 1, 5).Merge();
        report.Cell(1, 1).Style.Font.Bold = true;
        report.Cell(1, 1).Style.Font.FontColor = XLColor.FromHtml("#991B1B");
        report.Cell(1, 1).Style.Alignment.WrapText = true;
        report.Row(1).Height = 32;
        XlsxExport.Header(report, 2, new[] { "Ячейка", "Столбец", "В программе", "В Excel", "Причина" });
        var red = XLColor.FromHtml("#FECACA");
        var darkRed = XLColor.FromHtml("#991B1B");
        // No spacer row: show the warning beside the existing date in row 2.
        // Keep the summary caption and all column headers untouched.
        var notice = sheet.Range(2, 1, 2, 11 + acts.Count);
        notice.Style.Fill.BackgroundColor = red;
        var dateCell = sheet.Cell(2, 1);
        dateCell.Value = $"{dateCell.GetString()}   ·   Внимание: расхождений — {issues.Count}. Подробности на листе «Контроль».";
        dateCell.Style.Font.FontColor = darkRed;
        dateCell.Style.Font.Bold = true;
        dateCell.Style.Alignment.WrapText = false;
        dateCell.Style.Alignment.ShrinkToFit = true;
        for (int i = 0; i < issues.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var issue = issues[i];
            var cell = sheet.Cell(issue.Address);
            cell.Style.Fill.BackgroundColor = red;
            cell.Style.Font.FontColor = darkRed;
            var r = i + 3;
            report.Cell(r, 1).Value = issue.Address;
            report.Cell(r, 2).Value = issue.Field;
            report.Cell(r, 3).Value = issue.Expected;
            report.Cell(r, 4).Value = issue.Actual;
            report.Cell(r, 5).Value = issue.Detail;
            report.Cell(r, 1).Style.Fill.BackgroundColor = red;
        }
        report.Column(1).Width = 12;
        report.Column(2).Width = 24;
        report.Column(3).Width = 32;
        report.Column(4).Width = 32;
        report.Column(5).Width = 48;
        report.Range(3, 2, issues.Count + 2, 5).Style.Alignment.WrapText = true;
        report.Rows(3, issues.Count + 2).AdjustToContents();
        report.SheetView.FreezeRows(2);
        // Keep the clean file one-sheet; warnings are persisted only when needed.
        // Write separately before replacing the staging stream (the reopened workbook owns it).
        using var annotated = new MemoryStream();
        saved.RecalculateAllFormulas();
        saved.SaveAs(annotated, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        token.ThrowIfCancellationRequested();
        annotated.Position = 0;
        stream.Position = 0;
        stream.SetLength(0);
        annotated.CopyTo(stream);
        return issues.Count;
    }

    private static List<Issue> Verify(IXLWorksheet sheet, SqlServerActs.SummaryData summary,
        ContractTotals totals, IReadOnlyList<SqlServerActs.ActInfo> acts, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var issues = new List<Issue>();
        void Add(IXLCell cell, string expected, string actual, string detail)
        {
            var field = cell.Address.RowNumber < KsProgressWorkbook.HeaderRow ? "Шапка / структура" :
                sheet.Cell(KsProgressWorkbook.HeaderRow, cell.Address.ColumnNumber).GetString();
            issues.Add(new Issue(cell.Address.ColumnLetter + cell.Address.RowNumber, field, expected, actual, detail));
        }
        if (acts.Count != summary.Acts.Count ||
            !acts.ToHashSet().SetEquals(summary.Acts))
            Add(sheet.Cell(3, 1), "Состав актов программы", "Другой состав", "Состав актов отличается от сводной.");

        Text(sheet.Cell(3, 1), KsProgressWorkbook.ProgressCaption(totals, acts));

        int offset = 7 + acts.Count;
        var headers = new[] { "№", "Наименование", "Ед.", "По смете", "Цена", "Сумма по смете" }
            .Concat(acts.Select(a => "КС № " + a.Number))
            .Concat(new[] { "Сдано всего", "Сдано, руб.", "Остаток", "Остаток, руб.", "Выдано на объект" }).ToArray();
        for (int c = 1; c <= headers.Length; c++)
            Text(sheet.Cell(KsProgressWorkbook.HeaderRow, c), headers[c - 1]);

        // Independently walk the source system/position IDs, not the renderer's row DTOs.
        // Section headers are not positions. Each source position must appear exactly once.
        var bySystem = summary.Positions.ToLookup(p => p.SystemId);
        var seen = new HashSet<long>();
        int row = KsProgressWorkbook.FirstDataRow;
        foreach (var (system, sectionHeader) in summary.Systems)
        {
            token.ThrowIfCancellationRequested();
            Text(sheet.Cell(row, 2), sectionHeader ? system.Name :
                (system.IsSub ? "      ↳  " : "") + system.Name);
            for (int c = 1; c <= headers.Length; c++)
                if (c != 2) Blank(sheet.Cell(row, c));
            row++;
            if (sectionHeader) continue;

            foreach (var p in bySystem[system.SystemId])
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(p.PositionId))
                    Add(sheet.Cell(row, 2), "Одна позиция", p.Name, "Повтор позиции в исходной сводной.");
                var numberCell = sheet.Cell(row, 1);
                if (KsProgressWorkbook.TryNumericPositionNumber(p.NumText, out var number))
                {
                    if (numberCell.HasFormula || !numberCell.Value.IsNumber ||
                        numberCell.Value.GetNumber() != number)
                        Add(numberCell, p.NumText, numberCell.Value.ToString(),
                            "Номер позиции должен быть точным целым числом.");
                }
                else if (numberCell.Value.IsNumber)
                    Add(numberCell, p.NumText, numberCell.Value.ToString(),
                        "Составной номер должен сохраняться как текст.");
                else Text(numberCell, p.NumText);
                Text(sheet.Cell(row, 2), p.Name);
                Text(sheet.Cell(row, 3), p.Unit);
                Number(sheet.Cell(row, 4), p.QtyByKp, 6);
                Number(sheet.Cell(row, 5), p.Price, 6);
                Number(sheet.Cell(row, 6), p.QtyByKp * p.Price, 2, formula: true);
                for (int i = 0; i < acts.Count; i++)
                {
                    var qty = p.PerAct.GetValueOrDefault(acts[i].Id);
                    var cell = sheet.Cell(row, 7 + i);
                    if (qty == 0m) Blank(cell);
                    else Number(cell, qty, 6);
                }
                Number(sheet.Cell(row, offset), p.Done, 6, formula: true);
                Number(sheet.Cell(row, offset + 1), p.DoneSum, 2);
                Number(sheet.Cell(row, offset + 2), p.Left, 6, formula: true);
                Number(sheet.Cell(row, offset + 3), p.LeftSum, 2);
                Number(sheet.Cell(row, offset + 4), p.Issued, 6);
                row++;
            }
        }
        if (seen.Count != summary.Positions.Count)
            Add(sheet.Cell(row, 2), summary.Positions.Count.ToString(), seen.Count.ToString(),
                "Не все исходные позиции присутствуют в Excel.");

        // Totals use the program's decimal source amounts, not sums of Excel cells.
        Text(sheet.Cell(row, 2), "ИТОГО материалы");
        Number(sheet.Cell(row, 6), summary.Positions.Sum(p => p.QtyByKp * p.Price), 2, formula: true);
        Number(sheet.Cell(row, offset + 1), summary.Positions.Sum(p => p.DoneSum), 2, formula: true);
        Number(sheet.Cell(row, offset + 3), summary.Positions.Sum(p => p.LeftSum), 2, formula: true);
        for (int c = 1; c <= headers.Length; c++)
            if (c != 2 && c != 6 && c != offset + 1 && c != offset + 3) Blank(sheet.Cell(row, c));
        row++;
        var smrDone = acts.Sum(a => a.Smr);
        Text(sheet.Cell(row, 2), "СМР");
        Number(sheet.Cell(row, 6), totals.Smr, 2);
        for (int i = 0; i < acts.Count; i++) Number(sheet.Cell(row, 7 + i), acts[i].Smr, 2);
        Number(sheet.Cell(row, offset + 1), smrDone, 2, formula: true);
        Number(sheet.Cell(row, offset + 3), totals.Smr - smrDone, 2, formula: true);
        for (int c = 1; c <= headers.Length; c++)
            if (c != 2 && c != 6 && !(c >= 7 && c < offset) &&
                c != offset + 1 && c != offset + 3) Blank(sheet.Cell(row, c));
        row++;
        Text(sheet.Cell(row, 2), "Сумма акта (с НДС)");
        for (int i = 0; i < acts.Count; i++) Number(sheet.Cell(row, 7 + i), acts[i].Total, 2);
        for (int c = 1; c <= headers.Length; c++)
            if (c != 2 && !(c >= 7 && c < offset)) Blank(sheet.Cell(row, c));
        if (sheet.LastRowUsed()?.RowNumber() != row || sheet.LastColumnUsed()?.ColumnNumber() != headers.Length)
        {
            var actualRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
            var actualColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
            var extra = sheet.CellsUsed().Where(c => c.Address.RowNumber > row ||
                c.Address.ColumnNumber > headers.Length).ToArray();
            foreach (var cell in extra)
                Add(cell, "(пусто)", cell.Value.ToString(), "Лишняя ячейка вне границ сводной.");
            if (extra.Length == 0)
                Add(sheet.Cell(row, 2), $"{row} × {headers.Length}",
                    $"{actualRow} × {actualColumn}", "Не совпадают границы таблицы.");
        }
        return issues;

        void Number(IXLCell cell, decimal expected, int decimals, bool formula = false)
        {
            var cached = cell.CachedValue;
            var actual = cell.Value;
            if (cell.HasFormula != formula)
            {
                Add(cell, expected.ToString(), actual.ToString(),
                    formula ? "Отсутствует формула." : "Ожидалось исходное число.");
                return;
            }
            // Compare both the saved result and reopened value at source precision.
            if (formula && !Matches(cached, expected, decimals))
                Add(cell, expected.ToString(), cached.ToString(), "Не совпадает сохранённый результат формулы.");
            else if (!Matches(actual, expected, decimals))
                Add(cell, expected.ToString(), actual.ToString(), "Не совпадает числовое значение.");
        }

        void Text(IXLCell cell, string expected)
        {
            if (cell.HasFormula || cell.GetString() != expected)
                Add(cell, expected, cell.GetString(), "Не совпадает строка или заголовок.");
        }

        void Blank(IXLCell cell)
        {
            if (cell.HasFormula || !cell.IsEmpty())
                Add(cell, "(пусто)", cell.Value.ToString(), "Ожидалась пустая ячейка.");
        }
    }

    private static bool Matches(XLCellValue actual, decimal expected, int decimals)
    {
        if (!actual.IsNumber || !double.IsFinite(actual.GetNumber())) return false;
        decimal value;
        try { value = (decimal)actual.GetNumber(); }
        catch (OverflowException) { return false; }
        return decimal.Round(value, decimals, MidpointRounding.AwayFromZero) ==
            decimal.Round(expected, decimals, MidpointRounding.AwayFromZero);
    }
}
