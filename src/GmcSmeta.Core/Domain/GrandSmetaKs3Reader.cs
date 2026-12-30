using System.Globalization;

namespace GmcSmeta.Core.Domain;

/// <summary>Extracts a printed KS-3 summary as read-only evidence. Cached Excel results are not recalculated,
/// and none of these methods can establish group membership or admit a financial write.</summary>
public static class GrandSmetaKs3Reader
{
    private const int Columns = 11; // Audited A:K logical print area; ignore helper columns.
    public const string Form = "0322001";

    public static GrandSmetaKs3Preview ReadFile(string path, CancellationToken ct = default)
    {
        using var book = GrandSmetaExcelWorkbook.Open(path, ct, out var sourceSha256);
        GrandSmetaKs3Preview? preview = null;
        int scannedRows = 0, sheets = 0;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (++sheets > GrandSmetaExcelWorkbook.MaxSheets) throw new InvalidDataException("Слишком много листов для предпросмотра КС-3.");
            if (!GrandSmetaExcelWorkbook.Visible(book)) continue;
            var rows = new List<GrandSmetaExcelCell[]>();
            var physicalRows = new List<int>();
            bool form = false;
            while (book.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (++scannedRows > GrandSmetaExcelWorkbook.MaxRows) throw new InvalidDataException("Превышен лимит строк предпросмотра КС-3.");
                var row = Enumerable.Range(0, Columns).Select(i => GrandSmetaExcelWorkbook.Cell(book, i)).ToArray();
                if (row.Any(c => Label(c.Raw) == "форма по окуд") && row.Any(c => c.IsForm(Form))) form = true;
                rows.Add(row);
                physicalRows.Add(book.Depth + 1);
            }
            if (!form) continue;
            if (preview is not null) throw new InvalidDataException("Найдено несколько видимых справок КС-3. Выберите справку явно.");
            preview = ParseSheet(book.Name, rows, physicalRows) with { SourceSha256 = sourceSha256 };
        } while (book.NextResult());
        return preview ?? throw new InvalidDataException("Не найден видимый лист КС-3 формы 0322001.");
    }

    private static GrandSmetaKs3Preview ParseSheet(string sheet, List<GrandSmetaExcelCell[]> rows, IReadOnlyList<int> physicalRows)
    {
        var issues = new List<string>();
        var report = IdentityMarkerRow(rows.Count, label => label == "справка", "заголовок «Справка»", out var reportMarkerUnique);
        int beforeReport = report >= 0 ? report : 0;
        var contract = IdentityMarkerRow(beforeReport, label => label is "договор подряда" or "договор подряда (контракт)",
            "реквизиты договора", out var contractMarkerUnique);
        string? contractNumber = null;
        DateOnly? contractDate = null;
        if (contract >= 0)
        {
            var number = UniqueCell(Cells(contract, Math.Min(contract + 2, beforeReport)).Where(p => Label(p.Cell.Raw) == "номер"), "номер договора");
            var date = UniqueCell(Cells(contract, Math.Min(contract + 3, beforeReport)).Where(p => Label(p.Cell.Raw) == "дата"), "дата договора");
            contractNumber = Identifier(number is {} n ? Next(n.Row, n.Column).Raw : "");
            contractDate = Date(date is {} d ? Next(d.Row, d.Column) : new("", null));
        }
        var objects = ScopeRows("объект", "Объект").ToArray();
        // These are two different scopes. An explicit but invalid Object marker
        // is not absence: only a truly absent Object label may fall back.
        if (objects.Length == 0) objects = ScopeRows("стройка", "Стройка").ToArray();
        var scope = objects.Length == 1 ? objects[0] : null;
        if (scope is null) issues.Add("Не указан однозначный объект/стройка.");

        string? documentNumber = null;
        DateOnly? documentDate = null, from = null, to = null;
        if (report >= 0)
        {
            var start = Math.Max(0, report - 4);
            var headers = Cells(start, report).ToArray();
            if (!headers.Any(p => Label(p.Cell.Raw) == "отчетный период"))
                issues.Add("Не найден однозначный заголовок отчётного периода.");
            else
            {
                var number = UniqueColumn(headers.Where(p => Label(p.Cell.Raw) is "номер" or "номер документа"), "номер справки");
                var date = UniqueColumn(headers.Where(p => Label(p.Cell.Raw) is "дата" or "дата составления"), "дата справки");
                var first = UniqueColumn(headers.Where(p => Label(p.Cell.Raw) == "с"), "начало периода");
                var last = UniqueColumn(headers.Where(p => Label(p.Cell.Raw) == "по"), "конец периода");
                if (number >= 0 && date >= 0 && first >= 0 && last >= 0 &&
                    new[]{number, date, first, last}.Distinct().Count() == 4)
                {
                    documentNumber = Identifier(rows[report][number].Raw);
                    documentDate = Date(rows[report][date]);
                    from = Date(rows[report][first]);
                    to = Date(rows[report][last]);
                }
            }
        }
        if (contractNumber is null || contractDate is null) issues.Add("Неполные реквизиты договора.");
        if (documentNumber is null || documentDate is null || from is null || to is null || from > to)
            issues.Add("Неполные реквизиты справки или отчётного периода.");
        GrandSmetaKs3Identity? identity = null;
        if (reportMarkerUnique && contractMarkerUnique && contractNumber is not null && contractDate is {} cd && scope is not null &&
            documentNumber is not null && documentDate is {} dd && from is {} f && to is {} t && f <= t)
            identity = new(contractNumber, cd, scope, documentNumber, dd, f, t);

        var amountHeaders = Cells(Math.Max(0, report + 1), rows.Count)
            .Where(p => Label(p.Cell.Raw) is "за отчетный период" or "в том числе за отчетный период").ToArray();
        var amountColumn = UniqueColumn(amountHeaders, "колонка стоимости за отчётный период");
        var amountHeader = amountHeaders.Length == 1 ? amountHeaders[0].Row : -1;
        if (amountHeader < 0 && amountColumn >= 0) issues.Add("Повтор заголовка стоимости за отчётный период.");
        int netRow = -1, vatRow = -1, grossRow = -1;
        if (amountHeader >= 0 && amountColumn >= 0)
        {
            netRow = TotalRow("итог без НДС", s => s is "итого" or "итого без ндс");
            vatRow = TotalRow("НДС", s => s is "ндс" or "сумма ндс" || s.StartsWith("ндс ", StringComparison.Ordinal));
            grossRow = TotalRow("всего с НДС", s => s is "всего" or "всего с ндс" || s.StartsWith("всего с ндс ", StringComparison.Ordinal));
            if (netRow >= 0 && vatRow >= 0 && grossRow >= 0 && !(netRow < vatRow && vatRow < grossRow))
                issues.Add("Нарушена последовательность итоговых строк.");
        }
        var net = Amount(netRow, "итог без НДС"); var vat = Amount(vatRow, "НДС"); var gross = Amount(grossRow, "всего с НДС");
        ValidateTotals(net, vat, gross, issues);
        // Preserve additional printed cumulative columns as independent evidence. Missing or duplicate
        // cumulative values must not be filled from the current period or selected for group matching.
        var cumulative = new List<GrandSmetaKs3CumulativeEvidence>();
        if (amountHeader >= 0 && amountColumn >= 0 && netRow > amountHeader && netRow < vatRow && vatRow < grossRow)
        {
            var columns = Cells(amountHeader, amountHeader + 1)
                .Select(p => (p.Column, p.Cell, Scope: CumulativeScope(p.Cell.Raw)))
                .Where(p => p.Scope.HasValue).ToArray();
            foreach (var column in columns)
            {
                var review = new List<string>();
                if (columns.Count(c => c.Scope == column.Scope) != 1)
                    review.Add("Повтор заголовка накопительной стоимости: требуется ручная сверка колонки.");
                var columnNet = ReadAmount(netRow, column.Column, "итог без НДС", review);
                var columnVat = ReadAmount(vatRow, column.Column, "НДС", review);
                var columnGross = ReadAmount(grossRow, column.Column, "всего с НДС", review);
                ValidateTotals(columnNet, columnVat, columnGross, review);
                cumulative.Add(new(column.Scope!.Value, physicalRows[amountHeader], column.Column + 1, column.Cell.Raw,
                    physicalRows[netRow], physicalRows[vatRow], physicalRows[grossRow],
                    columnNet, columnVat, columnGross, review.AsReadOnly()));
            }
        }
        return new(sheet, identity, net, vat, gross, issues.AsReadOnly()) { CumulativeColumns = cumulative.AsReadOnly() };

        // Preserve the physical anchor for independent amount evidence. A row
        // with two identity markers remains an ambiguous legal identity even
        // though both markers share that same physical row.
        int IdentityMarkerRow(int end, Func<string, bool> predicate, string field, out bool unique)
        {
            var row = UniqueRow(Enumerable.Range(0, end).Where(i => rows[i].Any(c => predicate(Label(c.Raw)))), field);
            unique = row >= 0 && UniqueCell(Cells(row, row + 1).Where(p => predicate(Label(p.Cell.Raw))), field) is not null;
            return row;
        }

        int UniqueRow(IEnumerable<int> source, string field)
        {
            var values = source.Distinct().Take(2).ToArray();
            if (values.Length == 1) return values[0];
            issues.Add($"Не найдено однозначное поле: {field}.");
            return -1;
        }
        int UniqueColumn(IEnumerable<(int Row, int Column, GrandSmetaExcelCell Cell)> source, string field) =>
            UniqueRow(source.Select(p => p.Column), field);
        (int Row, int Column, GrandSmetaExcelCell Cell)? UniqueCell(IEnumerable<(int Row, int Column, GrandSmetaExcelCell Cell)> source, string field)
        {
            var values = source.Take(2).ToArray();
            if (values.Length == 1) return values[0];
            issues.Add($"Не найдено однозначное поле: {field}.");
            return null;
        }
        IEnumerable<(int Row, int Column, GrandSmetaExcelCell Cell)> Cells(int start, int end)
        {
            for (int r = start; r < end; r++)
                for (int c = 0; c < Columns; c++)
                    yield return (r, c, rows[r][c]);
        }
        GrandSmetaExcelCell Next(int r, int c)
        {
            var values = rows[r].Skip(c + 1).Where(cell => !string.IsNullOrWhiteSpace(cell.Raw)).Take(2).ToArray();
            return values.Length == 1 ? values[0] : new("", null);
        }
        IEnumerable<GrandSmetaKs3Scope?> ScopeRows(string label, string scopeLabel)
        {
            foreach (var p in Cells(0, beforeReport))
            {
                string raw = p.Cell.Raw.Trim();
                if (Label(raw) == label)
                {
                    var name = Identifier(Next(p.Row, p.Column).Raw);
                    yield return name is null ? null : new(scopeLabel, name);
                }
                else
                {
                    int split = raw.IndexOf(':');
                    if (split < 0) split = raw.IndexOf(" - ", StringComparison.Ordinal);
                    if (split >= 0 && Label(raw[..split]) == label)
                    {
                        var name = Identifier(raw[(split + 1)..].TrimStart(' ', '-'));
                        yield return name is null ? null : new(scopeLabel, name);
                    }
                }
            }
        }
        int TotalRow(string field, Func<string, bool> predicate) =>
            UniqueRow(Cells(amountHeader + 1, rows.Count)
                .Where(p => p.Column < amountColumn && predicate(Label(p.Cell.Raw))).Select(p => p.Row), field);
        GrandSmetaXmlScalar Amount(int row, string field) => ReadAmount(row, amountColumn, field, issues);
        GrandSmetaXmlScalar ReadAmount(int row, int column, string field, List<string> review)
        {
            var scalar = GrandSmetaXmlParser.Scalar(row >= 0 && column >= 0 ? rows[row][column].Raw : "");
            if (scalar.DecimalValue is not {} value)
                review.Add($"Нет сохранённого числового значения: {field}. Пересохраните/пересчитайте книгу в Excel.");
            else if (decimal.Round(value, 2) != value)
                review.Add($"Сохранённое значение содержит доли копейки: {field}.");
            return scalar;
        }
    }

    private static void ValidateTotals(GrandSmetaXmlScalar net, GrandSmetaXmlScalar vat,
        GrandSmetaXmlScalar gross, List<string> review)
    {
        if (net.DecimalValue is {} nAmount && vat.DecimalValue is {} vAmount && gross.DecimalValue is {} gAmount)
        {
            try
            {
                if (nAmount + vAmount != gAmount) review.Add("Сохранённые итоги не сходятся: без НДС + НДС ≠ всего.");
            }
            catch (OverflowException) { review.Add("Слишком большие итоговые суммы."); }
        }
    }

    private static GrandSmetaKs3CumulativeScope? CumulativeScope(string raw) => Label(raw) switch
    {
        "с начала проведения работ" or "с начала работ" => GrandSmetaKs3CumulativeScope.SinceStart,
        "с начала года" => GrandSmetaKs3CumulativeScope.SinceYear,
        _ => null
    };

    private static string Label(string raw) =>
        string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .TrimEnd(':').Trim().ToLowerInvariant().Replace('ё','е');
    private static string? Identifier(string raw) => string.IsNullOrWhiteSpace(raw) || raw == "#ERROR!" ? null : raw.Trim();
    private static DateOnly? Date(GrandSmetaExcelCell cell) =>
        cell.Value is DateTime date && date.TimeOfDay == TimeSpan.Zero ? DateOnly.FromDateTime(date) :
        DateOnly.TryParseExact(cell.Raw.Trim(), ["d.M.yyyy", "dd.MM.yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var value) ? value : null;

    /// <summary>Only exact single-act evidence is proposed; even one candidate requires explicit human confirmation.
    /// No subset-sum search or legal/group eligibility inference is performed.</summary>
    public static IReadOnlyList<GrandSmetaKs2SummaryEvidence> FindCandidates(
        GrandSmetaKs3Preview preview, IEnumerable<GrandSmetaKs2SummaryEvidence> knownActs)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(knownActs);
        if (preview.ReviewReasons.Count != 0 || preview.Identity is null ||
            preview.Net.DecimalValue is not {} net || preview.Vat.DecimalValue is not {} vat ||
            preview.Total.DecimalValue is not {} total) return [];
        return Array.AsReadOnly(knownActs.GroupBy(a => a.ActId)
            .Where(g => g.Key > 0 && g.Count() == 1).Select(g => g.Single())
            .Where(a => a.Identity == preview.Identity && a.Net == net && a.Vat == vat && a.Total == total)
            .ToArray());
    }
}

public sealed record GrandSmetaKs3Scope(string Label, string Name);
public sealed record GrandSmetaKs3Identity(string ContractNumber, DateOnly ContractDate, GrandSmetaKs3Scope Scope,
    string DocumentNumber, DateOnly DocumentDate, DateOnly PeriodFrom, DateOnly PeriodTo);
public sealed record GrandSmetaKs3Preview(string Sheet, GrandSmetaKs3Identity? Identity,
    GrandSmetaXmlScalar Net, GrandSmetaXmlScalar Vat, GrandSmetaXmlScalar Total, IReadOnlyList<string> ReviewReasons)
{
    public string FormNumber => GrandSmetaKs3Reader.Form;
    /// <summary>Exact source-file fingerprint; neither group membership nor import receipt is implied.</summary>
    public string? SourceSha256 { get; init; }
    /// <summary>Separate cached cumulative evidence; never used to establish a current-period group candidate.</summary>
    public IReadOnlyList<GrandSmetaKs3CumulativeEvidence> CumulativeColumns { get; init; } = Array.Empty<GrandSmetaKs3CumulativeEvidence>();
}

public enum GrandSmetaKs3CumulativeScope { SinceStart, SinceYear }
public sealed record GrandSmetaKs3CumulativeEvidence(GrandSmetaKs3CumulativeScope Scope, int HeaderRow, int Column,
    string HeaderText, int NetRow, int VatRow, int TotalRow, GrandSmetaXmlScalar Net, GrandSmetaXmlScalar Vat,
    GrandSmetaXmlScalar Total, IReadOnlyList<string> ReviewReasons);

public sealed record GrandSmetaKs2SummaryEvidence(long ActId, GrandSmetaKs3Identity Identity, decimal Net, decimal Vat, decimal Total);
