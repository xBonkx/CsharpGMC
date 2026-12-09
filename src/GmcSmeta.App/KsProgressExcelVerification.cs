using System.IO;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Fail-closed export acceptance against the original accepted program snapshot.
/// No SQL access, no UI reads, no modification of the workbook or user data.</summary>
internal static class KsProgressExcelVerification
{
    internal static void SaveAndVerify(XLWorkbook book, Stream stream,
        SqlServerActs.SummaryData summary, ContractTotals totals,
        IReadOnlyList<SqlServerActs.ActInfo> acts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        book.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true });
        token.ThrowIfCancellationRequested();
        stream.Position = 0;
        using var saved = new XLWorkbook(stream);
        Verify(saved.Worksheet(1), summary, totals, acts, token);
        token.ThrowIfCancellationRequested();
    }

    internal static void Verify(IXLWorksheet sheet, SqlServerActs.SummaryData summary,
        ContractTotals totals, IReadOnlyList<SqlServerActs.ActInfo> acts, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (acts.Count != summary.Acts.Count ||
            !acts.ToHashSet().SetEquals(summary.Acts))
            throw Failure("состав актов отличается от сводной.");

        Text(sheet.Cell(3, 1), KsProgressWorkbook.ProgressCaption(totals, acts));

        int offset = 7 + acts.Count;
        var headers = new[] { "№", "Наименование", "Ед.", "По смете", "Цена", "Сумма по смете" }
            .Concat(acts.Select(a => "КС № " + a.Number))
            .Concat(new[] { "Сдано всего", "Сдано, руб.", "Остаток", "Остаток, руб.", "Выдано на объект" }).ToArray();
        for (int c = 1; c <= headers.Length; c++)
            Text(sheet.Cell(5, c), headers[c - 1]);

        // Independently walk the source system/position IDs, not the renderer's row DTOs.
        // Section headers are not positions. Each source position must appear exactly once.
        var bySystem = summary.Positions.ToLookup(p => p.SystemId);
        var seen = new HashSet<long>();
        int row = 6;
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
                if (!seen.Add(p.PositionId)) throw Failure("повтор позиции в исходной сводной.");
                Text(sheet.Cell(row, 1), p.NumText);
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
            throw Failure("не все позиции исходной сводной присутствуют в Excel.");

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
            throw Failure("не совпадают границы таблицы.");
    }

    private static void Number(IXLCell cell, decimal expected, int decimals, bool formula = false)
    {
        if (cell.HasFormula != formula)
            throw Failure($"{cell.Address}: ожидалось {(formula ? "вычисление формулой" : "исходное число")}.");
        // Check the saved formula cache as well as the reopened cell value.
        // Excel numbers are binary doubles; compare decimal precision, never a loose ruble tolerance.
        if (formula) Compare(cell, cell.CachedValue, expected, decimals);
        Compare(cell, cell.Value, expected, decimals);
    }

    private static void Compare(IXLCell cell, XLCellValue actual, decimal expected, int decimals)
    {
        if (!actual.IsNumber || !double.IsFinite(actual.GetNumber()))
            throw Failure($"{cell.Address}: отсутствует корректное число.");
        decimal value;
        try { value = (decimal)actual.GetNumber(); }
        catch (OverflowException) { throw Failure($"{cell.Address}: число вне допустимого диапазона."); }
        if (decimal.Round(value, decimals, MidpointRounding.AwayFromZero) !=
            decimal.Round(expected, decimals, MidpointRounding.AwayFromZero))
            throw Failure($"{cell.Address}: по программе {expected}, в Excel {value}.");
    }

    private static void Text(IXLCell cell, string expected)
    {
        if (cell.HasFormula || cell.GetString() != expected)
            throw Failure($"{cell.Address}: не совпадает строка или заголовок.");
    }

    private static void Blank(IXLCell cell)
    {
        if (cell.HasFormula || !cell.IsEmpty())
            throw Failure($"{cell.Address}: ожидалась пустая ячейка.");
    }

    private static InvalidDataException Failure(string detail) =>
        new("Сводная Excel не сохранена: контроль соответствия не пройден. " + detail);
}
