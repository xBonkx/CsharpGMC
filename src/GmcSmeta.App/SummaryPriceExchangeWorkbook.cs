using System.Globalization;
using System.IO;
using System.IO.Compression;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

// Distinct from the calculation/legacy workbooks. Only column F is editable.
// A sorted/removed/duplicated member or any changed original refuses the whole file.
internal static class SummaryPriceExchangeWorkbook
{
    private const string Sheet = "Цены материалов";
    private const string Format = "GMC:S01:summary-material-client-price:1";
    private static readonly string[] Headers = ["Позиция", "Раздел", "Наименование", "Ед.", "Было", "Новая цена клиенту", "Система"];
    private static string[] Metadata(SqlSummaryPriceExchange.Source s) =>
        [Format, $"КП:{s.Contract.ToString(CultureInfo.InvariantCulture)}", $"Объект:{s.Object.ToString(CultureInfo.InvariantCulture)}",
            "Форма:" + s.Form, s.Owner, s.Graph];
    private static string[] Originals(SqlSummaryPriceExchange.Row r) =>
        ["P:" + r.Id.ToString(CultureInfo.InvariantCulture), r.Section, r.Name, r.Unit,
            r.Price is decimal p ? SqlSummaryPriceExchange.PriceText(p) : "нет цены", "S:" + r.System.ToString(CultureInfo.InvariantCulture)];

    internal static XLWorkbook Create(SqlSummaryPriceExchange.Source source)
    {
        var book = new XLWorkbook();
        var sheet = book.AddWorksheet(Sheet);
        var meta = Metadata(source);
        for (var c = 0; c < meta.Length; c++) sheet.Cell(1,c+1).Value = meta[c];
        sheet.Row(1).Hide();
        for (var c = 0; c < Headers.Length; c++) sheet.Cell(2,c+1).Value = Headers[c];
        sheet.Row(2).Style.Font.Bold = true;
        for (var i = 0; i < source.Rows.Length; i++)
        {
            var r = source.Rows[i];
            var fields = Originals(r);
            for (var c = 0; c < fields.Length; c++) sheet.Cell(i+3,c == 5 ? 7 : c+1).Value = fields[c];
            // Plain text preserves significant digits when Excel re-saves an untouched workbook.
            if (r.Price is decimal p) sheet.Cell(i+3,6).Value = SqlSummaryPriceExchange.PriceText(p);
        }
        sheet.Range(3,6,2+source.Rows.Length,6).Style.Fill.BackgroundColor = XLColor.LightYellow;
        sheet.Columns(1,7).Width = 19; sheet.Column(2).Width = 34; sheet.Column(3).Width = 52;
        sheet.Column(7).Hide(); sheet.SheetView.FreezeRows(2);
        return book;
    }

    internal static IReadOnlyDictionary<long,string> Read(string path, SqlSummaryPriceExchange.Source source)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > 8_000_000) throw Invalid();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
        {
            if (zip.Entries.Count > 250 || zip.Entries.Any(e => e.Length > 20_000_000) ||
                zip.Entries.Sum(e => e.Length) > 24_000_000) throw Invalid();
        }
        stream.Position = 0;
        using var book = new XLWorkbook(stream);
        return Changes(book, source);
    }

    internal static IReadOnlyDictionary<long,string> Changes(XLWorkbook book, SqlSummaryPriceExchange.Source source)
    {
        if (book.Worksheets.Count != 1 || !book.Worksheets.TryGetWorksheet(Sheet, out var sheet) ||
            sheet.MergedRanges.Any() || sheet.LastRowUsed()?.RowNumber() != 2+source.Rows.Length ||
            sheet.LastColumnUsed()?.ColumnNumber() != 7 || !sheet.Cell(1,7).IsEmpty()) throw Invalid();
        static string Text(IXLCell cell) => cell.HasFormula ? throw Invalid() : cell.DataType switch
        { XLDataType.Blank => "", XLDataType.Text => cell.GetString(), _ => throw Invalid() };
        var meta = Metadata(source);
        for (var c = 0; c < meta.Length; c++) if (Text(sheet.Cell(1,c+1)) != meta[c]) throw Invalid();
        for (var c = 0; c < Headers.Length; c++) if (Text(sheet.Cell(2,c+1)) != Headers[c]) throw Invalid();
        var changes = new Dictionary<long,string>();
        for (var i = 0; i < source.Rows.Length; i++)
        {
            var r = source.Rows[i];
            var fields = Originals(r);
            for (var c = 0; c < fields.Length; c++)
                if (Text(sheet.Cell(i+3,c == 5 ? 7 : c+1)) != fields[c]) throw Invalid();
            var cell = sheet.Cell(i+3,6);
            if (cell.HasFormula) throw Invalid();
            var input = cell.DataType == XLDataType.Number
                ? cell.GetDouble().ToString("R",CultureInfo.InvariantCulture) : Text(cell);
            if (input.Length == 0 && r.Price is null) continue;
            if (input.Length is 0 or > 22 || !decimal.TryParse(input.Replace(',','.'),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var amount) || amount > NumberText.MaxNumber ||
                decimal.Round(amount,6) != amount || (decimal)(double)amount != amount)
                throw new InvalidDataException($"Строка {i+3}: нужна цена от 0 до триллиона (до 6 знаков), без формул.");
            if (amount != r.Price) changes.Add(r.Id,SqlSummaryPriceExchange.PriceText(amount));
        }
        if (changes.Count > 256) throw new InvalidDataException("За один импорт можно изменить не более 256 цен.");
        return changes;
    }

    internal static SummaryRoundTripPlan.Preview Preview(SqlSummaryPriceExchange.Source s, IReadOnlyDictionary<long,string> prices) =>
        new(new(s.Contract,s.Object,""),"",s.Rows.Where(r => prices.ContainsKey(r.Id)).Select(r =>
            new SummaryRoundTripPlan.Change(new(r.Id,r.System,r.Name,r.Unit,"price",r.Price,prices[r.Id]),
                r.Section + ": " + r.Name,r.Price,SummaryRoundTripPlan.Status.Apply)).ToArray());

    private static InvalidDataException Invalid() =>
        new("Нужна исходная S-01 книга цен этого КП. Состав, реквизиты или исходные цены отличаются; ничего не загружено.");
}
