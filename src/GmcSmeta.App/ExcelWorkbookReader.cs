using System.IO;
using ClosedXML.Excel;
using ExcelDataReader;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Reads cached spreadsheet values; never evaluates arbitrary Excel formulas.</summary>
internal static class ExcelWorkbookReader
{
    public static ExcelImportResult Read(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ReadCore(path, stream, ct);
    }

    // One read-only handle for the digest and the parser, without a second
    // workbook copy. On Windows the sharing mode denies concurrent writes
    // and replacement until the detached import result has been produced.
    public static (string Fingerprint, ExcelImportResult Result) ReadWithFingerprint(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var fingerprint = SqlServerExcelExistingUpdate.FileFingerprint(stream, ct);
        stream.Position = 0;
        var result = ReadCore(path, stream, ct);
        ct.ThrowIfCancellationRequested();
        return (fingerprint, result);
    }

    private static ExcelImportResult ReadCore(string path, Stream stream, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".xls" => ReadLegacy(path, stream, ct),
            ".xlsx" or ".xlsm" => ReadOpenXml(path, stream, ct),
            _ => throw new NotSupportedException("Ожидается Excel .xlsx, .xlsm или .xls.")
        };
    }

    private static ExcelImportResult ReadOpenXml(string path, Stream stream, CancellationToken ct)
    {
        using var workbook = new XLWorkbook(stream);
        var invalidFormulaCache = 0;
        var invalidFormulaRows = new Dictionary<string, HashSet<int>>();
        IEnumerable<(string Sheet, IReadOnlyList<IReadOnlyList<object?>> Rows)> Sheets()
        {
            foreach (var sheet in workbook.Worksheets)
            {
                ct.ThrowIfCancellationRequested();
                var used = sheet.RangeUsed(XLCellsUsedOptions.Contents);
                if (used is null) { yield return (sheet.Name, Array.Empty<IReadOnlyList<object?>>()); continue; }
                var lastRow = used.RangeAddress.LastAddress.RowNumber;
                var lastCol = used.RangeAddress.LastAddress.ColumnNumber;
                if (lastRow > 200_000 || lastCol > 300)
                    throw new InvalidDataException($"Лист «{sheet.Name}» слишком большой: {lastRow} строк, {lastCol} колонок.");
                var rows = new List<IReadOnlyList<object?>>(lastRow);
                for (var r = 1; r <= lastRow; r++)
                {
                    if ((r & 63) == 0) ct.ThrowIfCancellationRequested();
                    var values = new object?[lastCol];
                    for (var c = 1; c <= lastCol; c++)
                    {
                        var cell = sheet.Cell(r, c);
                        // CachedValue reads the value written by Excel; calling Value on a
                        // formula can trigger ClosedXML recalculation and change parity.
                        bool formula=cell.HasFormula;
                        var value = formula ? cell.CachedValue : cell.Value;
                        // Neither an error cache nor an old numeric cache with a broken
                        // reference proves the source quantity. Never evaluate it here.
                        if (formula && (value.IsBlank || value.IsError ||
                            cell.FormulaA1.Contains("#REF!",StringComparison.OrdinalIgnoreCase)))
                        {
                            invalidFormulaCache++;
                            if (!invalidFormulaRows.TryGetValue(sheet.Name, out var missing))
                                invalidFormulaRows[sheet.Name] = missing = new();
                            missing.Add(r);
                        }
                        if (value.IsBlank) continue;
                        values[c - 1] = value.IsNumber ? value.GetNumber() :
                            value.IsDateTime ? value.GetDateTime() :
                            value.IsBoolean ? value.GetBoolean() : value.ToString();
                    }
                    rows.Add(values);
                }
                yield return (sheet.Name, rows);
            }
        }
        var result = ExcelImportParser.ParseWorkbook(path, Sheets(), ct);
        if (invalidFormulaCache > 0)
        {
            result.Notes.Add($"Формулы без сохранённого результата или с ошибкой расчёта или ссылки: {invalidFormulaCache}. " +
                "Откройте файл в Excel, исправьте ссылки, пересчитайте и сохраните его перед повторным импортом.");
            foreach (var block in result.Blocks)
                if (invalidFormulaRows.TryGetValue(block.Sheet, out var rows) &&
                    rows.Any(row => row >= block.FirstRow && row <= block.LastRow))
                {
                    block.HasUnusableFormulaCache=true;
                    block.Checks.Add(new(false, "В строках КП есть формулы без сохранённого результата или с ошибкой расчёта или ссылки. " +
                        "Исправьте ссылки, пересчитайте и сохраните файл в Excel перед импортом."));
                }
        }
        return result;
    }

    private static ExcelImportResult ReadLegacy(string path, Stream stream, CancellationToken ct)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        using var reader = ExcelReaderFactory.CreateBinaryReader(stream);
        IEnumerable<(string Sheet, IReadOnlyList<IReadOnlyList<object?>> Rows)> Sheets()
        {
            do
            {
                var rows = new List<IReadOnlyList<object?>>();
                var count = 0;
                while (reader.Read())
                {
                    if ((++count & 63) == 0) ct.ThrowIfCancellationRequested();
                    if (count > 200_000 || reader.FieldCount > 300)
                        throw new InvalidDataException("Лист .xls превышает ограничение размера.");
                    var values = new object?[reader.FieldCount];
                    for (var c = 0; c < values.Length; c++) values[c] = reader.GetValue(c);
                    rows.Add(values);
                }
                yield return (reader.Name, rows);
            } while (reader.NextResult());
        }
        return ExcelImportParser.ParseWorkbook(path, Sheets(), ct);
    }
}
