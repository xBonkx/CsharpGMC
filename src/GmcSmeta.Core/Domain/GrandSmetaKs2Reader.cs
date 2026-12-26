using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only, cached-value preview of the confirmed GRAND KS-2 print layout.
/// A row match establishes identity, not admissibility for financial posting.</summary>
public static class GrandSmetaKs2Reader
{
    private const int Columns = 15; // A:O only. Print helper columns to the right are not additional positions.
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxRows = 100_000;
    private const int MaxSheets = 128;

    static GrandSmetaKs2Reader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static GrandSmetaKs2Preview ReadFile(string path, GrandSmetaXmlEstimate estimate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(estimate);
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("Недопустимый размер файла КС-2.");
        ct.ThrowIfCancellationRequested();
        using var book = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".xls" => ExcelReaderFactory.CreateBinaryReader(stream),
            ".xlsx" => ExcelReaderFactory.CreateOpenXmlReader(stream),
            _ => throw new NotSupportedException("Ожидается КС-2 в формате XLS или XLSX.")
        };
        var xml = estimate.Chapters.SelectMany(c => c.Positions).ToLookup(p => p.Number, StringComparer.Ordinal);
        GrandSmetaKs2Preview? preview = null;
        int scannedRows = 0, sheets = 0;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (++sheets > MaxSheets) throw new InvalidDataException("Слишком много листов для предпросмотра КС-2.");
            if (!string.Equals(book.VisibleState, "visible", StringComparison.OrdinalIgnoreCase)) continue;
            bool okud = false, inTable = false;
            int lastHeaderRow = -1;
            var header = new int[] { -100, -100, -100, -100 };
            List<(int Row, string[] Cells)> data = [];
            while (book.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (++scannedRows > MaxRows) throw new InvalidDataException("Превышен лимит строк предпросмотра КС-2.");
                var row = book.Depth + 1;
                string Cell(int i) => i >= book.FieldCount ? "" : book.GetValue(i) switch
                {
                    null => book.GetCellError(i) is null ? "" : "#ERROR!",
                    double n => n.ToString("R", CultureInfo.InvariantCulture),
                    object value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
                };
                if (!okud)
                {
                    // A numeric cell with an Excel zero-padding format can contain 322005.
                    okud = Enumerable.Range(0, Math.Min(Columns, book.FieldCount)).Any(i =>
                        Cell(i).Trim() == "0322005" || book.GetValue(i) is double d && d == 322005);
                    continue;
                }
                if (!inTable)
                {
                    string c = Cell(2), d = Cell(3), g = Cell(6), h = Cell(7);
                    static bool Has(string field, string word) => field.Contains(word, StringComparison.OrdinalIgnoreCase);
                    if (Has(c,"обоснован") || Has(c,"шифр") || Has(c,"расценки")) header[0] = row;
                    if (Has(d,"наименован")) header[1] = row;
                    if (Has(g,"единиц") || Has(g,"ед. изм")) header[2] = row;
                    if (Has(h,"количеств")) header[3] = row;
                    inTable = header.All(seen => row - seen <= 5);
                    if (inTable) lastHeaderRow = row;
                    continue;
                }
                var a = Cell(0); var b = Cell(1); var c3 = Cell(2); var d4 = Cell(3);
                // Numbered column legend, not the first act row. Some groups are merged.
                if (row == lastHeaderRow + 1 && a == "1" && b == "2" && c3 == "3" && d4 == "4" &&
                    IsPositive(Cell(6)) && IsPositive(Cell(7)) && !xml[b].Any(p => p.Code == c3 && p.Caption == d4)) continue;
                // Section titles, totals and footers must never become positions simply because a print helper repeats them.
                bool detail = d4.Length != 0 && Cell(6).Length != 0 && Cell(7).Length != 0;
                if (!IsPositive(a) && !IsPositive(b) && !(detail && c3.Length != 0)) continue;
                var cells = Enumerable.Range(0, Columns).Select(Cell).ToArray();
                data.Add((row, cells));
            }
            if (!okud) continue;
            if (!inTable || data.Count == 0)
                throw new InvalidDataException($"Лист «{book.Name}»: форма 0322005 найдена, но таблица A:O с позициями не распознана.");
            if (preview is not null) throw new InvalidDataException("Найдено несколько листов КС-2. Выберите акт явно.");
            var repeatedAct = Duplicates(data.Select(r => r.Cells[0].Trim()));
            var repeatedXml = Duplicates(data.Select(r => r.Cells[1].Trim()));
            var positions = data.Select(r =>
            {
                var s = r.Cells;
                var actNumber = s[0].Trim(); var sourceNumber = s[1].Trim();
                var matches = xml[sourceNumber];
                var issues = new List<string>();
                if (!IsPositive(actNumber)) issues.Add("Не указан корректный номер строки акта (A).");
                if (!IsPositive(sourceNumber)) issues.Add("Не указан корректный номер позиции сметы (B).");
                if (repeatedAct.Contains(actNumber)) issues.Add("Повтор номера строки акта (A).");
                if (repeatedXml.Contains(sourceNumber)) issues.Add("Повтор номера сметной позиции в акте (B).");
                var position = matches.Take(2).ToArray();
                if (position.Length == 0) issues.Add("Номер B отсутствует в XML.");
                else if (position.Length != 1) issues.Add("Номер B неоднозначен в XML.");
                else
                {
                    Compare(s[2], position[0].Code, "Code", issues);
                    Compare(s[3], position[0].Caption, "Caption", issues);
                    Compare(s[6], position[0].Unit, "Units", issues);
                }
                var numbers = s.Skip(7).Select(GrandSmetaXmlParser.Scalar).ToArray();
                if (!numbers[0].DecimalValue.HasValue) issues.Add("Количество текущего акта (H) отсутствует или не является числом.");
                return new GrandSmetaKs2Row(r.Row, actNumber, sourceNumber, s[2], s[3], s[6],
                    numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5], numbers[6], numbers[7],
                    issues.Count == 0 ? position[0] : null, issues.AsReadOnly());
            }).ToArray();
            preview = new(book.Name, Array.AsReadOnly(positions));
        } while (book.NextResult());
        return preview ?? throw new InvalidDataException("Не найден видимый лист КС-2 формы 0322005.");
    }

    private static HashSet<string> Duplicates(IEnumerable<string> values) =>
        values.GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    private static bool IsPositive(string text) => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0;
    private static void Compare(string actual, string expected, string field, List<string> issues)
    {
        if (string.IsNullOrWhiteSpace(actual) || !string.Equals(actual.Trim(), expected.Trim(), StringComparison.Ordinal))
            issues.Add($"Поле {field} не совпало с XML или не заполнено.");
    }
}

public sealed record GrandSmetaKs2Preview(string Sheet, IReadOnlyList<GrandSmetaKs2Row> Rows);

public sealed record GrandSmetaKs2Row(int SheetRow, string ActRowNumber, string EstimateNumber,
    string Code, string Caption, string Unit,
    GrandSmetaXmlScalar ActualQuantity, GrandSmetaXmlScalar Coefficient, GrandSmetaXmlScalar AdjustedQuantity,
    GrandSmetaXmlScalar BaseUnitPrice, GrandSmetaXmlScalar BaseCoefficients, GrandSmetaXmlScalar BaseCost,
    GrandSmetaXmlScalar PriceIndex, GrandSmetaXmlScalar CurrentCost,
    GrandSmetaXmlPosition? MatchedPosition, IReadOnlyList<string> ReviewReasons);
