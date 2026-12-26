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
    private static readonly string[] PlanHeaders = ["Позиция", "Раздел", "Наименование", "Ед.", "Было", "Новая плановая цена закупки", "Система"];
    private static bool HasActual(SqlSummaryPriceExchange.Source source) =>
        source.IsPlan && source.Rows.Any(r=>r.DisplayedFact.HasValue);
    private static string[] Columns(SqlSummaryPriceExchange.Source s) => HasActual(s) ?
        [..PlanHeaders,"Факт по счёту (не изменяется)"] :
        s.IsPlan ? PlanHeaders : s.Transport is null ? Headers : TransportHeaders;
    // Use the canonical displayed price here; the hidden owner stamp and
    // transaction proof preserve the exact native FLOAT independently.
    private static string Actual(SqlSummaryPriceExchange.Row row) =>
        row.DisplayedFact is decimal fact ? SqlSummaryPriceExchange.PriceText(fact) : "нет факта";
    private static readonly string[] TransportHeaders = ["Ключ статьи", "Статья", "Сумма", "Ед.", "Было", "Новая сумма", "Документ"];
    private static string SheetName(SqlSummaryPriceExchange.Source s) => s.IsPlan ? "План закупки" : s.Transport is null ? Sheet : "Транспорт КП";
    private static string[] Metadata(SqlSummaryPriceExchange.Source s)
    {
        var owner=(s.PlanBasis?.Identity.Kind??s.LinkedSale?.Original.Identity.Kind) switch {"dop"=>"ДС","main"=>"Приложение",_=>"КП"};
        string[] fields = [s.IsPlan ? "GMC:S01:summary-material-planned-purchase:1" : s.Transport is null ? Format : "GMC:S01:summary-transport:1",
            $"{owner}:{s.Contract.ToString(CultureInfo.InvariantCulture)}", $"Объект:{s.Object.ToString(CultureInfo.InvariantCulture)}",
            "Форма:" + s.Form, s.Owner, s.Graph];
        // Do not put private supplier/calculator text in a hidden Excel cell.
        // Its exact typed original (including NULL versus "") already participates in s.Graph.
        return s.Transport is null ? fields : [..fields,"manual-cost:clear-calculation"];
    }
    private static string[] Originals(SqlSummaryPriceExchange.Row r,bool transport) =>
        [transport ? SqlTotalsArticlePolicy.Column((SqlTotalsArticle)r.Id) : "P:" + r.Id.ToString(CultureInfo.InvariantCulture),
            r.Section,r.Name,r.Unit,r.Price is decimal p ? SqlSummaryPriceExchange.PriceText(p) : "нет цены",
            (transport ? "КП:" : "S:") + r.System.ToString(CultureInfo.InvariantCulture)];

    internal static XLWorkbook Create(SqlSummaryPriceExchange.Source source)
    {
        var book = new XLWorkbook();
        AddSheet(book,source);
        return book;
    }

    internal static XLWorkbook CreateMixed(SqlSummaryPriceExchange.MixedSource source)
    {
        var book = new XLWorkbook();
        AddSheet(book,source.Sale);
        AddSheet(book,source.Plan);
        if(source.Transport is {} transport)AddSheet(book,transport);
        return book;
    }

    private static void AddSheet(XLWorkbook book,SqlSummaryPriceExchange.Source source)
    {
        if (source.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows) throw Invalid();
        var sheet = book.AddWorksheet(SheetName(source));
        var headers = Columns(source);
        var actual=HasActual(source);
        var meta = Metadata(source);
        for (var c = 0; c < meta.Length; c++) sheet.Cell(1,c+1).Value = meta[c];
        sheet.Row(1).Hide();
        for (var c = 0; c < headers.Length; c++) sheet.Cell(2,c+1).Value = headers[c];
        sheet.Row(2).Style.Font.Bold = true;
        for (var i = 0; i < source.Rows.Length; i++)
        {
            var r = source.Rows[i];
            var fields = Originals(r,source.Transport is not null);
            for (var c = 0; c < fields.Length; c++) sheet.Cell(i+3,c == 5 ? 7 : c+1).Value = fields[c];
            // Plain text preserves significant digits when Excel re-saves an untouched workbook.
            if (r.Price is decimal p) sheet.Cell(i+3,6).Value = SqlSummaryPriceExchange.PriceText(p);
            if (actual) sheet.Cell(i+3,8).Value=Actual(r);
        }
        sheet.Range(3,6,2+source.Rows.Length,6).Style.Fill.BackgroundColor = XLColor.LightYellow;
        sheet.Columns(1,7).Width = 19; sheet.Column(2).Width = 34; sheet.Column(3).Width = 52;
        if (actual) sheet.Column(8).Width=32;
        sheet.Column(7).Hide(); sheet.SheetView.FreezeRows(2);
    }

    internal static IReadOnlyDictionary<long,string> Read(string path, SqlSummaryPriceExchange.Source source) =>
        ReadFile(path,book=>Changes(book,source));

    internal static (IReadOnlyDictionary<long,string> Sale,IReadOnlyDictionary<long,string> Plan) ReadMixed(
        string path,SqlSummaryPriceExchange.MixedSource source) =>
        ReadFile(path,book=>MixedChanges(book,source));

    internal static (IReadOnlyDictionary<long,string> Sale,IReadOnlyDictionary<long,string> Plan,IReadOnlyDictionary<long,string> Transport) ReadMixedAll(
        string path,SqlSummaryPriceExchange.MixedSource source)=>
        ReadFile(path,book=>MixedChangesAll(book,source));

    internal static T ReadFile<T>(string path,Func<XLWorkbook,T> read)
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
        return read(book);
    }

    internal static IReadOnlyDictionary<long,string> Changes(XLWorkbook book, SqlSummaryPriceExchange.Source source)
    {
        if (book.Worksheets.Count != 1 || !book.Worksheets.TryGetWorksheet(SheetName(source), out var sheet))
            throw Invalid();
        return SheetChanges(sheet,source);
    }

    internal static (IReadOnlyDictionary<long,string> Sale,IReadOnlyDictionary<long,string> Plan) MixedChanges(
        XLWorkbook book,SqlSummaryPriceExchange.MixedSource source)
    {
        if(source.Transport is not null)throw Invalid();
        var result=MixedChangesAll(book,source);
        return (result.Sale,result.Plan);
    }

    internal static (IReadOnlyDictionary<long,string> Sale,IReadOnlyDictionary<long,string> Plan,IReadOnlyDictionary<long,string> Transport) MixedChangesAll(
        XLWorkbook book,SqlSummaryPriceExchange.MixedSource source)
    {
        if (book.Worksheets.Count!=(source.Transport is null?2:3) || !book.Worksheets.TryGetWorksheet(SheetName(source.Sale),out var sale) ||
            !book.Worksheets.TryGetWorksheet(SheetName(source.Plan),out var plan)) throw Invalid();
        var sales=SheetChanges(sale,source.Sale);var plans=SheetChanges(plan,source.Plan);
        IReadOnlyDictionary<long,string> transport=new Dictionary<long,string>();
        if(source.Transport is {} header)
        {
            if(!book.Worksheets.TryGetWorksheet(SheetName(header),out var sheet))throw Invalid();
            transport=SheetChanges(sheet,header);
        }
        if((long)sales.Count+plans.Count+transport.Count>source.ChangeLimit)throw Invalid();
        return (sales,plans,transport);
    }

    private static IReadOnlyDictionary<long,string> SheetChanges(IXLWorksheet sheet,SqlSummaryPriceExchange.Source source)
    {
        var actual=HasActual(source);
        if (source.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows || sheet.MergedRanges.Any() || sheet.LastRowUsed()?.RowNumber() != 2+source.Rows.Length ||
            sheet.LastColumnUsed()?.ColumnNumber() != (actual?8:7) ||
            source.Transport is null && !sheet.Cell(1,7).IsEmpty() || actual && !sheet.Cell(1,8).IsEmpty()) throw Invalid();
        static string Text(IXLCell cell) => cell.HasFormula ? throw Invalid() : cell.DataType switch
        { XLDataType.Blank => "", XLDataType.Text => cell.GetString(), _ => throw Invalid() };
        var meta = Metadata(source);
        for (var c = 0; c < meta.Length; c++) if (Text(sheet.Cell(1,c+1)) != meta[c]) throw Invalid();
        var headers = Columns(source);
        for (var c = 0; c < headers.Length; c++) if (Text(sheet.Cell(2,c+1)) != headers[c]) throw Invalid();
        var changes = new Dictionary<long,string>();
        for (var i = 0; i < source.Rows.Length; i++)
        {
            var r = source.Rows[i];
            var fields = Originals(r,source.Transport is not null);
            for (var c = 0; c < fields.Length; c++)
                if (Text(sheet.Cell(i+3,c == 5 ? 7 : c+1)) != fields[c]) throw Invalid();
            if (actual && Text(sheet.Cell(i+3,8))!=Actual(r)) throw Invalid();
            var cell = sheet.Cell(i+3,6);
            if (cell.HasFormula) throw Invalid();
            var input = cell.DataType == XLDataType.Number
                ? cell.GetDouble().ToString("R",CultureInfo.InvariantCulture) : Text(cell);
            if (input.Length == 0)
            {
                if (r.Price is null) continue;
                // As in the original Summary exchange, procurement and
                // transport cost can be cleared to native NULL. The client
                // transport amount instead defaults to zero.
                if (source.IsPlan || source.Transport is not null && r.Id==(long)SqlTotalsArticle.TransportCost)
                { changes.Add(r.Id,string.Empty); continue; }
                if (source.Transport is not null) input="0";
            }
            if (input.Length is 0 or > 22 || !decimal.TryParse(input.Replace(',','.'),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var amount) || amount > NumberText.MaxNumber ||
                decimal.Round(amount,6) != amount || (decimal)(double)amount != amount)
                throw new InvalidDataException($"Строка {i+3}: нужна цена от 0 до триллиона (до 6 знаков), без формул.");
            if (amount != r.Price) changes.Add(r.Id,SqlSummaryPriceExchange.PriceText(amount));
        }
        if (changes.Count > source.ChangeLimit)
            throw new InvalidDataException($"За один импорт можно изменить не более {source.ChangeLimit} цен.");
        return changes;
    }

    internal static SummaryRoundTripPlan.Preview Preview(SqlSummaryPriceExchange.Source s, IReadOnlyDictionary<long,string> prices)
    {
        var transport = s.Transport is not null;
        var rows=s.Rows.Where(r => prices.ContainsKey(r.Id)).Select(r => new SummaryRoundTripPlan.Change(
            new(transport ? null : r.Id,transport ? null : r.System,r.Name,r.Unit,
                transport ? SqlTotalsArticlePolicy.Column((SqlTotalsArticle)r.Id) : s.IsPlan ? "purchase_price" : "price",r.Price,prices[r.Id].Length == 0 ? null : prices[r.Id]),
            r.Section + ": " + r.Name,r.Price,SummaryRoundTripPlan.Status.Apply)).ToList();
        if (s.Transport is { } original && prices.ContainsKey((long)SqlTotalsArticle.TransportCost) &&
            !original.TransportNote!.MatchesNative(""))
        {
            var old = original.TransportNote.Value;
            rows.Add(new(new(null,null,null,null,"transport_note",old,"Очистить"),"Транспорт",old,SummaryRoundTripPlan.Status.Apply));
        }
        return new(new(s.Contract,s.Object,""),"",rows);
    }

    internal static SummaryRoundTripPlan.Preview MixedPreview(SqlSummaryPriceExchange.MixedSource s,
        IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans)
    {
        var sale=Preview(s.Sale,sales);
        return sale with {Changes=sale.Changes.Concat(Preview(s.Plan,plans).Changes).ToArray()};
    }

    internal static SummaryRoundTripPlan.Preview MixedPreviewAll(SqlSummaryPriceExchange.MixedSource source,
        IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans,IReadOnlyDictionary<long,string> transport)
    {
        var preview=MixedPreview(source,sales,plans);
        return source.Transport is {} header?
            preview with {Changes=preview.Changes.Concat(Preview(header,transport).Changes).ToArray()}:preview;
    }

    private static InvalidDataException Invalid() =>
        new("Нужна исходная S-01 книга выбранного вида для этого КП. Состав, реквизиты или исходные цены отличаются; ничего не загружено.");
}
