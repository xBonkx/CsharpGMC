using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

internal static class SpecUpdateReportChecks
{
    internal static void Run()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gmc-spec-revision-{Guid.NewGuid():N}.xlsx");
        try
        {
            var date = new DateTime(2026, 12, 27, 8, 0, 0);
            const string first = """
                [
                    {"pos_id":9007199254740993,"name":"Совпадающая позиция","system":"П1","unit":"м²","old_qty":0.0001,"new_qty":0.0002,"price":12.34,"warn":"=1+1"},
                    {"pos_id":9007199254740995,"name":"Совпадающая позиция","system":"П1","unit":"м²","old_qty":1.123456,"new_qty":1.123457,"price":12.34}
                ]
                """;
            const string second = """
                [
                    {"name":"Новая позиция","system":"П1","unit":"м²","new_qty":0},
                    {"pos_id":null,"name":"Без старого ID","new_qty":2},
                    {"pos_id":"=1+1","name":"Исторический текст ID","new_qty":1}
                ]
                """;
            // Intentionally reverse revision order. IDs come from saved JSON;
            // names and systems are not sufficient to distinguish rows.
            SpecUpdateExcelReport.Export(path,
            [
                new SpecSqlHistory(2, date, "Проверка", "source2.xlsx", "изм. 2", 101.22m, 202.33m, second),
                new SpecSqlHistory(1, date, "Проверка", "source1.xlsx", "изм. 1", 50.11m, 101.22m, first)
            ]);

            using (var workbook = new XLWorkbook(path))
            {
                var sheet = workbook.Worksheet("Изменения");
                string[] expectedHeaders =
                [
                    "Изм.", "Дата", "Пользователь", "Файл", "Вид изменения", "Система", "Старая система",
                    "Наименование", "Ед. изм.", "Количество до", "Количество после", "Цена, ₽",
                    "Примечание", "ID позиции"
                ];
                Require(expectedHeaders.SequenceEqual(Enumerable.Range(1, expectedHeaders.Length)
                    .Select(col => sheet.Cell(1, col).GetString())), "Report headers changed order or ID was not appended.");
                Require(sheet.Cell("H2").GetString() == sheet.Cell("H3").GetString() &&
                    sheet.Cell("A2").GetString() == "изм. 1" &&
                    sheet.Cell("A4").GetString() == "изм. 2", "Duplicate names or revision order changed.");
                CheckTextId(sheet.Cell("N2"), "9007199254740993");
                CheckTextId(sheet.Cell("N3"), "9007199254740995");
                Require(sheet.Cell("N4").GetString() == "" && sheet.Cell("N5").GetString() == "",
                    "Missing source ID was manufactured.");
                CheckTextId(sheet.Cell("N6"), "=1+1");
                Require(sheet.Cell("M2").GetString() == "=1+1" && !sheet.Cell("M2").HasFormula,
                    "Saved report note was not literal.");
                CheckQuantity(sheet.Cell("J2"), .0001, "0.0001");
                CheckQuantity(sheet.Cell("K2"), .0002, "0.0002");
                CheckQuantity(sheet.Cell("J3"), 1.123456, "1.123456");
                CheckQuantity(sheet.Cell("K3"), 1.123457, "1.123457");
                Require(sheet.Cell("J4").GetString() == "" && sheet.Cell("K4").GetDouble() == 0d,
                    "Blank quantity was conflated with explicit zero.");
                Require(sheet.Cell("L2").GetDouble() == 12.34 &&
                    sheet.Cell("L2").Style.NumberFormat.Format == "#,##0.00" &&
                    sheet.Cell("L2").GetFormattedString(CultureInfo.InvariantCulture) == "12.34",
                    "Money or money format changed.");

                var summary = workbook.Worksheet("Ревизии");
                Require(summary.Cell("A2").GetString() == "изм. 1" &&
                    summary.Cell("A3").GetString() == "изм. 2" &&
                    summary.Cell("E2").GetDouble() == 50.11 &&
                    summary.Cell("F2").GetDouble() == 101.22 &&
                    summary.Cell("G2").GetDouble() == 51.11 &&
                    summary.Cell("E3").GetDouble() == 101.22 &&
                    summary.Cell("F3").GetDouble() == 202.33 &&
                    summary.Cell("G3").GetDouble() == 101.11 &&
                    summary.Cell("G3").Style.NumberFormat.Format == "#,##0.00",
                    "Persisted summary order/amounts changed.");
                Require(!sheet.CellsUsed().Any(c => c.HasFormula) && !summary.CellsUsed().Any(c => c.HasFormula),
                    "A saved text value was evaluated as a formula.");
            }
            using var archive = ZipFile.OpenRead(path);
            using var xml = archive.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var doc = XDocument.Load(xml);
            XNamespace ns = doc.Root!.Name.Namespace;
            Require((string?)doc.Root.Element(ns + "autoFilter")?.Attribute("ref") == "A1:N6",
                "Autofilter does not include appended source ID column.");
            Console.WriteLine("PASS specification history XLSX: exact text IDs, 6-place fractional quantities, literal cells, original monetary summary/filter");
        }
        finally { File.Delete(path); }
    }

    private static void CheckTextId(IXLCell cell, string expected) =>
        Require(cell.DataType == XLDataType.Text && cell.GetString() == expected && !cell.HasFormula,
            "Source ID was rounded, transformed or became a formula: " + cell.Address);

    private static void CheckQuantity(IXLCell cell, double expected, string displayed) =>
        Require(cell.GetDouble() == expected && cell.Style.NumberFormat.Format == "#,##0.######" &&
            cell.GetFormattedString(CultureInfo.InvariantCulture) == displayed,
            "Fractional quantity was lost or hidden: " + cell.Address);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
