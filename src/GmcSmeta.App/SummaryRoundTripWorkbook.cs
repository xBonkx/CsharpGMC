using System.IO;
using ClosedXML.Excel;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Read the editable v1 workbook, not the existing displayed report.
/// No calculated value or formula is executed by this reader.</summary>
internal static class SummaryRoundTripWorkbook
{
    internal static SummaryRoundTrip.ReadResult Read(XLWorkbook book)
    {
        if (!book.Worksheets.TryGetWorksheet(SummaryRoundTrip.Sheet, out var sheet) ||
            !book.Worksheets.TryGetWorksheet(SummaryRoundTrip.Meta, out var meta))
            throw new InvalidDataException("Выберите XLSX, выгруженный для редактирования сводной.");

        string Literal(IXLCell cell)
        {
            var value = ReadCell(cell);
            if (value.Invalid || value.Formula is not null || value.Number is not null || value.Text is null)
                throw new InvalidDataException("Неверное служебное поле XLSX.");
            return value.Text;
        }

        var last = sheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastMeta = meta.LastRowUsed()?.RowNumber() ?? 0;
        if (last > SummaryRoundTrip.MaxRows || lastMeta > SummaryRoundTrip.MaxRows)
            throw new InvalidDataException("Слишком много строк XLSX.");
        var headers = Enumerable.Range(1, SummaryRoundTrip.Headers.Count)
            .Select(c => ReadCell(sheet.Cell(SummaryRoundTrip.HeaderRow, c))).ToArray();
        var metadata = new List<SummaryRoundTrip.Metadata>();
        for (var r = 2; r <= lastMeta; r++)
        {
            var key = ReadCell(meta.Cell(r, 1));
            var system = ReadCell(meta.Cell(r, 2));
            var baseline = ReadCell(meta.Cell(r, 3));
            if (!key.Blank || !system.Blank || !baseline.Blank)
                metadata.Add(new(key, system, baseline));
        }
        var rows = new List<SummaryRoundTrip.Row>();
        for (var r = SummaryRoundTrip.HeaderRow + 1; r <= last; r++)
            rows.Add(new(r, Enumerable.Range(1, SummaryRoundTrip.IdColumn)
                .Select(c => ReadCell(sheet.Cell(r, c))).ToArray()));

        return SummaryRoundTrip.Read(Literal(meta.Cell(1, 1)), Literal(meta.Cell(1, 2)),
            headers, metadata, rows);
    }

    private static SummaryRoundTrip.Cell ReadCell(IXLCell cell)
    {
        var formula = cell.HasFormula ? cell.FormulaA1 : null;
        var value = cell.HasFormula ? cell.CachedValue : cell.Value;
        if (value.IsBlank) return new(Formula: formula);
        if (value.IsText) return new(Text: value.GetText(), Formula: formula);
        if (value.IsNumber)
        {
            try { return new(Number: (decimal)value.GetNumber(), Formula: formula); }
            catch (OverflowException) { return new(Formula: formula, Invalid: true); }
        }
        return new(Formula: formula, Invalid: true);
    }
}
