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

    // Both workbook formats bind unusable cached results to the same physical
    // sheet/row spans consumed by the ordinary import preview.
    private sealed class FormulaCacheIssues
    {
        private int count;
        private readonly HashSet<string> unverified=new(StringComparer.Ordinal);
        internal void Unverified(string sheet)=>unverified.Add(sheet);
        private readonly Dictionary<string,SortedSet<int>> review=new(StringComparer.Ordinal);

        internal void Check(string sheet,int row,int column,string formula,bool invalid,
            IReadOnlyList<IReadOnlyList<object?>> rows)
        {
            object? At(int r,int c)=>r>=0 && r<rows.Count && c>=0 && c<rows[r].Count ? rows[r][c] : null;
            var cached=At(row,column);
            if(invalid || cached is null || cached is string text && string.IsNullOrWhiteSpace(text))
            { Record(sheet,row+1); return; }
            if(cached is double number && ExcelLegacyFormulas.TryCheck(formula,At,out double computed))
            {
                if(!double.IsFinite(computed) || Math.Abs(computed-number)>1e-12*Math.Max(1,Math.Abs(number)))
                    Record(sheet,row+1);
                return;
            }
            if(!review.TryGetValue(sheet,out var pending))review[sheet]=pending=new();
            pending.Add(row+1);
        }
        private readonly Dictionary<string,HashSet<int>> invalidFormulaRows=new(StringComparer.Ordinal);

        internal void Record(string sheet,int row)
        {
            if(!invalidFormulaRows.TryGetValue(sheet,out var rows))
                invalidFormulaRows[sheet]=rows=new();
            if(rows.Add(row))count++;
        }

        internal ExcelImportResult Annotate(ExcelImportResult result)
        {
            foreach(var block in result.Blocks)
                if(unverified.Contains(block.Sheet))
                {
                    block.FormulaReview=$"Лист «{block.Sheet}». Версия XLS не поддерживает проверку формул. Пересчитайте книгу в Excel и вручную сверьте объёмы.";
                    result.Notes.Add(block.FormulaReview);
                }
                else if(review.TryGetValue(block.Sheet,out var pending) && block.FirstRow<=block.LastRow)
                {
                    var lines=pending.GetViewBetween(block.FirstRow,block.LastRow);
                    if(lines.Count==0)continue;
                    block.FormulaReview=$"Лист «{block.Sheet}». Сверьте сохранённые результаты формул со строками Excel {string.Join(", ",lines.Take(12))}{(lines.Count>12?"…":"")}.";
                    result.Notes.Add(block.FormulaReview);
                }
            if(count==0)return result;
            result.Notes.Add($"Формулы без сохранённого результата, с устаревшим значением или с ошибкой расчёта или ссылки обнаружены в {count} строках. " +
                "Откройте файл в Excel, исправьте ошибки, пересчитайте и сохраните его перед повторным импортом.");
            foreach(var block in result.Blocks)
                if(invalidFormulaRows.TryGetValue(block.Sheet,out var rows) &&
                    rows.Any(row => row >= block.FirstRow && row <= block.LastRow))
                {
                    block.HasUnusableFormulaCache=true;
                    block.Checks.Add(new(false,"В строках КП есть формулы с устаревшим значением, без сохранённого результата или с ошибкой расчёта или ссылки. " +
                        "Исправьте ошибки, пересчитайте и сохраните файл в Excel перед импортом."));
                }
            return result;
        }
    }

    private static ExcelImportResult ReadOpenXml(string path, Stream stream, CancellationToken ct)
    {
        using var workbook = new XLWorkbook(stream);
        var issues=new FormulaCacheIssues();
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
                var formulas=new List<ExcelLegacyFormulas.Cell>();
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
                        if(formula)formulas.Add(new(r-1,c-1,cell.FormulaA1,
                            value.IsBlank || value.IsError || cell.NeedsRecalculation ||
                            cell.FormulaA1.Contains("#REF!",StringComparison.OrdinalIgnoreCase)));
                        if (value.IsBlank) continue;
                        values[c - 1] = value.IsNumber ? value.GetNumber() :
                            value.IsDateTime ? value.GetDateTime() :
                            value.IsBoolean ? value.GetBoolean() : value.ToString();
                    }
                    rows.Add(values);
                }
                foreach(var f in formulas)
                {
                    ct.ThrowIfCancellationRequested();
                    issues.Check(sheet.Name,f.Row,f.Column,f.Expression,f.Invalid,rows);
                }
                yield return (sheet.Name, rows);
            }
        }
        return issues.Annotate(ExcelImportParser.ParseWorkbook(path, Sheets(), ct));
    }

    private static ExcelImportResult ReadLegacy(string path, Stream stream, CancellationToken ct)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var formulas=ExcelLegacyFormulas.Read(stream,ct);
        stream.Position=0;
        using var reader = ExcelReaderFactory.CreateBinaryReader(stream);
        var issues=new FormulaCacheIssues();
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
                    for (var c = 0; c < values.Length; c++)
                    {
                        values[c] = reader.GetValue(c);
                        // ExcelDataReader 3.7 exposes BIFF error caches separately
                        // from GetValue (which is null for both errors and blanks).
                        if(values[c] is null && reader.GetCellError(c) is not null)
                            issues.Record(reader.Name,count);
                    }
                    rows.Add(values);
                }
                if(formulas is null || !formulas.TryGetValue(reader.Name,out var cells))
                    issues.Unverified(reader.Name);
                else
                    foreach(var f in cells)
                    {
                        ct.ThrowIfCancellationRequested();
                        issues.Check(reader.Name,f.Row,f.Column,f.Expression,f.Invalid,rows);
                    }
                yield return (reader.Name, rows);
            } while (reader.NextResult());
        }
        return issues.Annotate(ExcelImportParser.ParseWorkbook(path, Sheets(), ct));
    }
}
