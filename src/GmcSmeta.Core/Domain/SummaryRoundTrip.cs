using System.Globalization;
using System.Text.Json;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only contract for Python's editable GMC-Smeta Summary v1.
/// Neither reading nor planning an edit evaluates a workbook formula or writes SQL.</summary>
public static class SummaryRoundTrip
{
    public const string Format = "GMC-Smeta Summary v1";
    public const string CompactFormat = "GMC-Smeta Summary v2";
    public const string Sheet = "Сводная";
    public const string Meta = "_GMC";
    public const int HeaderRow = 3;
    public const int IdColumn = 21;
    public const int MaxRows = 100_000;
    private const decimal MaxInput = 1_000_000_000_000m;
    // Excel preserves only fifteen decimal digits of a numeric identifier.
    private const decimal MaxExcelId = 999_999_999_999_999m;

    public static IReadOnlyList<string> Headers { get; } = Array.AsReadOnly(new[]
    {
        "Система", "Наименование", "Ед.", "Кол-во", "Поставщик",
        "Материалы · план за ед.", "Материалы · факт за ед.", "Материалы · клиенту за ед.",
        "Материалы · закуп Σ", "Материалы · клиенту Σ", "Маржа материалов",
        "СМР · закуп за ед.", "СМР · клиенту за ед.", "СМР · закуп Σ", "СМР · клиенту Σ",
        "Маржа работ", "Наценка СМР, %", "Итого · закуп Σ", "Итого · клиенту Σ", "Итого · маржа"
    });

    // The compact layout preserves all column indices and formulas. A distinct
    // format marker avoids silently feeding new captions to older v1 readers.
    public static IReadOnlyList<string> CompactHeaders { get; } = Array.AsReadOnly(new[]
    {
        "Система", "Наименование", "Ед.", "Кол-во", "Поставщик",
        "Мат. план\n₽/ед.", "Мат. факт\n₽/ед.", "Мат. клиенту\n₽/ед.",
        "Мат. закупка\n₽", "Мат. клиенту\n₽", "Маржа\nматериалов, ₽",
        "СМР закупка\n₽/ед.", "СМР клиенту\n₽/ед.", "СМР закупка\n₽", "СМР клиенту\n₽",
        "Маржа\nработ, ₽", "Наценка\nСМР, %", "Итого закупка\n₽", "Итого клиенту\n₽", "Общая маржа\n₽"
    });

    private static readonly (string Field, int Column)[] Inputs =
        [("name", 2), ("unit", 3), ("qty", 4), ("supplier", 5), ("purchase_price", 6),
         ("price", 8), ("work_cost", 12), ("work_sell", 13)];
    private static readonly (string Field, int Column)[] Transport =
        [("transport_cost", 6), ("transport_amount", 8)];

    public sealed record Cell(string? Text = null, decimal? Number = null, string? Formula = null, bool Invalid = false)
    {
        public bool Blank => Text is null && Number is null && Formula is null && !Invalid;
    }

    public sealed record Identity(long ContractId, long ObjectId, string CreatedAt);
    public sealed record Metadata(Cell Key, Cell System, Cell Baseline);
    public sealed record Row(int Number, IReadOnlyList<Cell> Cells);
    public sealed record Edit(long? PositionId, long? SystemId, string? OriginalName, string? OriginalUnit,
        string Field, object? Old, object? New, decimal? QuantityBasis = null);
    public sealed record ReadResult(Identity Document, IReadOnlyList<Edit> Edits);
    private sealed record Saved(long? PositionId, long? SystemId, Dictionary<string, object?> Values);

    public static ReadResult Read(string version, string identityJson, IReadOnlyList<Cell> headers,
        IReadOnlyList<Metadata> metadata, IReadOnlyList<Row> rows)
    {
        var expectedHeaders = version switch
        {
            Format => Headers,
            CompactFormat => CompactHeaders,
            _ => throw new InvalidDataException("Формат сводной не поддерживается.")
        };
        if (headers.Count != expectedHeaders.Count || headers.Where((cell, index) =>
            cell.Invalid || cell.Formula is not null || cell.Number is not null || cell.Text != expectedHeaders[index]).Any())
            throw new InvalidDataException("Изменены заголовки или порядок столбцов сводной.");
        if (metadata.Count > MaxRows || rows.Count > MaxRows)
            throw new InvalidDataException("Слишком много строк сводной.");
        var document = ReadIdentity(identityJson);
        var saved = new Dictionary<string, Saved>(StringComparer.Ordinal);
        foreach (var m in metadata)
        {
            var key = Key(m.Key);
            var transport = key == "transport";
            var positionId = transport ? (long?)null : Id(m.Key);
            var system = transport ? (long?)null : Id(m.System);
            if (transport && !m.System.Blank)
                throw new InvalidDataException("Неверная системная ссылка транспорта.");
            if (!saved.TryAdd(key, new Saved(positionId, system,
                ReadBaseline(Literal(m.Baseline), transport ? Transport : Inputs))))
                throw new InvalidDataException("Повторная строка служебных данных.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var edits = new List<Edit>();
        foreach (var row in rows)
        {
            if (row.Number <= HeaderRow || row.Cells.Count != IdColumn)
                throw new InvalidDataException("Неверная структура строки сводной.");
            var keyCell = row.Cells[IdColumn - 1];
            if (keyCell.Blank && row.Cells.All(c => c.Blank)) continue;
            var key = Key(keyCell);
            if (key is "system" or "extra" or "total" or "contract_smr") continue;
            if (!saved.TryGetValue(key, out var baseline) || !seen.Add(key))
                throw new InvalidDataException($"Строка {row.Number}: неизвестная или повторная позиция.");
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            var bases = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var work = baseline.PositionId is not null &&
                EstimateStatistics.IsWorkName((string)baseline.Values["name"]!);
            foreach (var (field, column) in baseline.PositionId is null ? Transport : Inputs)
            {
                var cell = row.Cells[column - 1];
                if (field == "price" && work && cell.Blank) continue;
                var value = ReadInput(cell, field, row.Number);
                values.Add(field, value);
            }
            if (baseline.PositionId is not null)
            {
                foreach (var (field, column) in new[] { ("price", 10), ("work_sell", 15) })
                {
                    var cell = row.Cells[column - 1];
                    if (!values.ContainsKey(field) || cell.Blank ||
                        cell.Formula is not null && (SameFormula(cell.Formula, ClientTotalFormula(field, row.Number)) ||
                            field == "work_sell" && SameFormula(cell.Formula, PreservedWorkSellFormula(row.Number)) ||
                            field == "price" && SameFormula(cell.Formula, LegacyMaterialTotalFormula(row.Number))))
                        continue;
                    if (ReadInput(cell, field, row.Number) is not decimal total) continue;
                    var qty = (decimal)values["qty"]!;
                    var rate = values[field] as decimal?;
                    if (qty == 0)
                    {
                        if (total != 0) throw new InvalidDataException($"Строка {row.Number}: количество равно нулю.");
                        continue;
                    }
                    if (Math.Abs((rate ?? 0m) * qty - total) <= 0.005000001m) continue;
                    if (!Equal(rate, baseline.Values[field]))
                        throw new InvalidDataException($"Строка {row.Number}: сумма расходится с изменённой ценой за единицу.");
                    var newRate = total / qty;
                    if (newRate < 0 || newRate > MaxInput)
                        throw new InvalidDataException($"Строка {row.Number}: цена за единицу вне диапазона.");
                    values[field] = newRate;
                    bases[field] = qty;
                }
            }
            foreach (var (field, value) in values)
                if (!Equal(value, baseline.Values[field]))
                    edits.Add(new Edit(baseline.PositionId, baseline.SystemId,
                        baseline.Values.GetValueOrDefault("name") as string,
                        baseline.Values.GetValueOrDefault("unit") as string,
                        field, baseline.Values[field], value,
                        bases.TryGetValue(field, out var basis) ? basis : null));
        }
        // A missing row is not a request to delete a position or silently skip it.
        if (seen.Count != saved.Count)
            throw new InvalidDataException("В файле отсутствуют исходные строки. Выгрузите сводную заново.");
        return new ReadResult(document, edits.AsReadOnly());
    }

    private static Identity ReadIdentity(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != 3 ||
            root[0].ValueKind != JsonValueKind.Number || !root[0].TryGetInt64(out var contract) || contract <= 0 ||
            root[1].ValueKind != JsonValueKind.Number || !root[1].TryGetInt64(out var obj) || obj <= 0 ||
            root[2].ValueKind != JsonValueKind.String ||
            root[2].GetString() is not { } created ||
            !DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            throw new InvalidDataException("Неверная идентификация документа в XLSX.");
        return new Identity(contract, obj, created);
    }

    private static Dictionary<string, object?> ReadBaseline(string json, (string Field, int Column)[] fields)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Неверный исходный снимок строки.");
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var expected = fields.Select(f => f.Field).ToHashSet(StringComparer.Ordinal);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (!expected.Contains(property.Name) || result.ContainsKey(property.Name))
                throw new InvalidDataException("Неизвестное или повторное исходное поле.");
            var cell = property.Value.ValueKind switch
            {
                JsonValueKind.Null => new Cell(),
                JsonValueKind.String => new Cell(Text: property.Value.GetString()),
                JsonValueKind.Number when property.Value.TryGetDecimal(out var number) => new Cell(Number: number),
                _ => new Cell(Invalid: true)
            };
            // Metadata must use the exact expected primitive, not a coerced string.
            if (IsText(property.Name) ? cell.Text is null : cell.Text is not null)
                throw new InvalidDataException("Неверный тип исходного поля.");
            result.Add(property.Name, ReadInput(cell, property.Name, 0));
        }
        if (result.Count != expected.Count)
            throw new InvalidDataException("Неполный исходный снимок строки.");
        return result;
    }

    private static bool IsText(string field) => field is "name" or "unit" or "supplier";

    private static object? ReadInput(Cell cell, string field, int row)
    {
        var prefix = $"Строка {row}, {field}: ";
        if (cell.Invalid || cell.Formula is not null && (IsText(field) || cell.Number is null && cell.Text is null))
            throw new InvalidDataException(prefix + "неверный тип или нет сохранённого результата формулы.");
        if (IsText(field))
        {
            var text = (cell.Text ?? cell.Number?.ToString(CultureInfo.InvariantCulture) ?? "").Trim();
            var limit = field == "unit" ? 32 : field == "supplier" ? 255 : 32767;
            if (text.Length > limit || field == "name" && text.Length == 0)
                throw new InvalidDataException(prefix + "проверьте текст.");
            return text;
        }
        if (cell.Number is null && string.IsNullOrWhiteSpace(cell.Text))
        {
            if (field == "qty") throw new InvalidDataException(prefix + "укажите количество.");
            return field is "price" or "transport_amount" ? 0m : null;
        }
        var value = cell.Number;
        if (value is null && cell.Text is { } raw &&
            decimal.TryParse(raw.Trim().Replace(" ", "").Replace("\u00a0", "").Replace(',', '.'),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var parsed))
            value = parsed;
        if (value is null || value < 0 || value > MaxInput)
            throw new InvalidDataException(prefix + "нужно неотрицательное число в допустимом диапазоне.");
        return value.Value;
    }

    private static string Literal(Cell cell)
    {
        if (cell.Invalid || cell.Formula is not null || cell.Number is not null || cell.Text is null)
            throw new InvalidDataException("Служебное поле должно быть текстом, а не формулой.");
        return cell.Text;
    }

    private static long Id(Cell cell)
    {
        if (cell.Invalid || cell.Formula is not null || cell.Text is not null || cell.Number is not decimal id ||
            id <= 0 || id > MaxExcelId || id != decimal.Truncate(id))
            throw new InvalidDataException("Некорректный идентификатор строки XLSX.");
        return (long)id;
    }

    private static string Key(Cell cell) => cell.Text is not null
        ? Literal(cell)
        : Id(cell).ToString(CultureInfo.InvariantCulture);

    private static bool Equal(object? a, object? b) =>
        a is decimal x && b is decimal y
            ? Math.Abs(x - y) <= Math.Max(0.000000001m, Math.Max(Math.Abs(x), Math.Abs(y)) * 0.0000000000001m)
            : Equals(a, b);

    private static bool SameFormula(string actual, string expected) =>
        string.Equals(actual.TrimStart('=').Replace(" ", ""), expected, StringComparison.OrdinalIgnoreCase);

    // C# export keeps the captured, already rounded work total for untouched
    // inputs. The original Python v1 formula remains accepted as well.
    public static string PreservedWorkSellFormula(int row) =>
        $"IF(AND(D{row}=X{row},N(M{row})=N(AE{row})),AF{row},ROUND(D{row}*M{row},2))";

    // Earlier workbooks remain importable; new exports never use a name-derived flag.
    private static string LegacyMaterialTotalFormula(int row) =>
        $"IF(W{row}=1,0,IF(AND(D{row}=X{row},H{row}=Y{row}),Z{row},ROUND(D{row}*H{row},2)))";

    public static string ClientTotalFormula(string field, int row) => field switch
    {
        "work_sell" => $"D{row}*M{row}",
        "price" => $"IF(AND(D{row}=X{row},H{row}=Y{row}),Z{row},ROUND(D{row}*H{row},2))",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
}
