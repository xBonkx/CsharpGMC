using System.Globalization;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only, cached-value preview of the confirmed GRAND KS-2 print layout.
/// A row match establishes identity, not admissibility for financial posting.</summary>
public static class GrandSmetaKs2Reader
{
    private const int Columns = 15; // A:O only. Print helper columns to the right are not additional positions.
    /// <summary>Inspect a workbook without XML; every position remains unresolved for explicit manual mapping.</summary>
    public static GrandSmetaKs2Preview ReadFile(string path, CancellationToken ct = default) => ReadCore(path, null, ct);

    public static GrandSmetaKs2Preview ReadFile(string path, GrandSmetaXmlEstimate estimate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(estimate);
        return ReadCore(path, estimate, ct);
    }

    private static GrandSmetaKs2Preview ReadCore(string path, GrandSmetaXmlEstimate? estimate, CancellationToken ct)
    {
        using var book = GrandSmetaExcelWorkbook.Open(path, ct, out var sourceSha256);
        var xml = estimate?.Chapters.SelectMany(c => c.Positions).ToLookup(p => p.Number, StringComparer.Ordinal);
        GrandSmetaKs2Preview? preview = null;
        int scannedRows = 0, sheets = 0;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (++sheets > GrandSmetaExcelWorkbook.MaxSheets) throw new InvalidDataException("Слишком много листов для предпросмотра КС-2.");
            if (!GrandSmetaExcelWorkbook.Visible(book)) continue;
            bool okud = false, inTable = false;
            int lastHeaderRow = -1;
            var header = new int[] { -100, -100, -100, -100 };
            List<(int Row, string[] Cells)> data = [];
            List<GrandSmetaKs2EvidenceRow> nonPositions = [];
            while (book.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (++scannedRows > GrandSmetaExcelWorkbook.MaxRows) throw new InvalidDataException("Превышен лимит строк предпросмотра КС-2.");
                var row = book.Depth + 1;
                string Cell(int i) => GrandSmetaExcelWorkbook.Cell(book, i).Raw;
                if (!okud)
                {
                    // A numeric cell with an Excel zero-padding format can contain 322005.
                    okud = Enumerable.Range(0, Math.Min(Columns, book.FieldCount)).Any(i =>
                        GrandSmetaExcelWorkbook.Cell(book, i).IsForm("0322005"));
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
                var cells = Enumerable.Range(0, Columns).Select(Cell).ToArray();
                var a = cells[0]; var b = cells[1]; var c3 = cells[2]; var d4 = cells[3];
                // Require the complete numbered A:O legend in both routes.
                // A partial number pattern is still evidence for manual review,
                // even if the provided XML cannot identify its B/C/D fields.
                if (row == lastHeaderRow + 1 &&
                    cells.Select((cell, i) => cell == (i + 1).ToString(CultureInfo.InvariantCulture)).All(matches => matches) &&
                    (xml is null || !xml[b].Any(p => p.Code == c3 && p.Caption == d4))) continue;
                // Keep source evidence for review, separately from matched positions.
                // A section, printed total or footer must never be treated as another position or summed automatically.
                bool detail = d4.Length != 0 && cells[6].Length != 0 && cells[7].Length != 0;
                if (!IsPositive(a) && !IsPositive(b) && !(detail && c3.Length != 0))
                {
                    if (cells.Any(cell => cell.Length != 0))
                        nonPositions.Add(new(row, Array.AsReadOnly(cells)));
                    continue;
                }
                data.Add((row, cells));
            }
            if (!okud) continue;
            if (!inTable || data.Count == 0)
                throw new InvalidDataException($"Лист «{book.Name}»: форма 0322005 найдена, но таблица A:O с позициями не распознана.");
            if (preview is not null) throw new InvalidDataException("Найдено несколько листов КС-2. Выберите акт явно.");
            var repeatedAct = Duplicates(data.Select(r => ActOrdinalKey(r.Cells[0])));
            var repeatedXml = Duplicates(data.Select(r => r.Cells[1].Trim()));
            var positions = data.Select(r =>
            {
                var s = r.Cells;
                var actNumber = s[0].Trim(); var sourceNumber = s[1].Trim();
                var issues = new List<string>();
                if (!IsPositive(actNumber)) issues.Add("Не указан корректный номер строки акта (A).");
                if (!IsPositive(sourceNumber)) issues.Add("Не указан корректный номер позиции сметы (B).");
                if (repeatedAct.Contains(ActOrdinalKey(actNumber))) issues.Add("Повтор номера строки акта (A).");
                if (repeatedXml.Contains(sourceNumber)) issues.Add("Повтор номера сметной позиции в акте (B).");
                var position = xml is null ? Array.Empty<GrandSmetaXmlPosition>() : xml[sourceNumber].Take(2).ToArray();
                if (xml is null) issues.Add("XML-основание не предоставлено: требуется ручное сопоставление Code, Caption, Units.");
                else if (position.Length == 0) issues.Add("Номер B отсутствует в XML.");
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
            preview = new(book.Name, Array.AsReadOnly(positions))
            {
                HasXmlBasis = xml is not null,
                SourceSha256 = sourceSha256,
                NonPositionRows = nonPositions.AsReadOnly()
            };
        } while (book.NextResult());
        return preview ?? throw new InvalidDataException("Не найден видимый лист КС-2 формы 0322005.");
    }

    private static HashSet<string> Duplicates(IEnumerable<string> values) =>
        values.GroupBy(x => x, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    private static bool TryPositiveNumber(string text, out int number) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;

    private static bool IsPositive(string text) => TryPositiveNumber(text, out _);

    // Only A is a positive ordinal. Keep its original spelling in the DTO and
    // leave B as an exact external identity; invalid A keeps its prior raw key.
    private static string ActOrdinalKey(string text) => TryPositiveNumber(text, out var number)
        ? number.ToString(CultureInfo.InvariantCulture) : text.Trim();
    private static void Compare(string actual, string expected, string field, List<string> issues)
    {
        if (string.IsNullOrWhiteSpace(actual) || !string.Equals(actual.Trim(), expected.Trim(), StringComparison.Ordinal))
            issues.Add($"Поле {field} не совпало с XML или не заполнено.");
    }
}

public sealed record GrandSmetaKs2Preview(string Sheet, IReadOnlyList<GrandSmetaKs2Row> Rows)
{
    public bool HasXmlBasis { get; init; }
    /// <summary>Exact source-file fingerprint for later explicit duplicate review; not an import receipt.</summary>
    public string? SourceSha256 { get; init; }
    /// <summary>Unclassified visible-table source evidence, not financial totals or additional position rows.</summary>
    public IReadOnlyList<GrandSmetaKs2EvidenceRow> NonPositionRows { get; init; } = Array.Empty<GrandSmetaKs2EvidenceRow>();
}

/// <summary>Decoded cached A:O values at their physical worksheet row. No formula evaluation or classification.</summary>
public sealed record GrandSmetaKs2EvidenceRow(int SheetRow, IReadOnlyList<string> Cells);

public sealed record GrandSmetaKs2Row(int SheetRow, string ActRowNumber, string EstimateNumber,
    string Code, string Caption, string Unit,
    GrandSmetaXmlScalar ActualQuantity, GrandSmetaXmlScalar Coefficient, GrandSmetaXmlScalar AdjustedQuantity,
    GrandSmetaXmlScalar BaseUnitPrice, GrandSmetaXmlScalar BaseCoefficients, GrandSmetaXmlScalar BaseCost,
    GrandSmetaXmlScalar PriceIndex, GrandSmetaXmlScalar CurrentCost,
    GrandSmetaXmlPosition? MatchedPosition, IReadOnlyList<string> ReviewReasons);
