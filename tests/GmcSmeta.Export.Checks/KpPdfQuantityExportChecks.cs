using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KpPdfQuantityExportChecks
{
    internal static void Run()
    {
        EstimateRow[] rows =
        [
            new(RowKind.System,0,0,0,false,"1","Вентиляция","",0m,0m,61.23456m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,1,10,false,"2","Микрообъём","шт",.0004m,100000m,40m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,2,11,false,"3","Дробный объём","шт",1.123456m,10m,11.23456m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,3,12,false,"4","Целый объём","шт",2m,5m,10m,null,false,"") {SystemId=101}
        ];
        var totals = new ContractTotals(1,"main","std",20m,61.23m,0m,61.23m,61.23m,0m,3);
        var document = new EstimateDocument(1,"КП проверка","КП","Учебный объект","Учебная организация",
            "std",20m,false,false,"",1,3,rows,rows.Where(r=>!r.IsSystem).ToArray(),totals) { SmrMode = "pos" };
        var header = new DocRow(1,100,"main","КП","КП проверка","","42","01.11.2026",false,61.23m,0m,61.23m,3);
        string stem = Path.Combine(Path.GetTempPath(), $"gmc-kp-qty-{Guid.NewGuid():N}");
        string workbookPath = stem + ".xlsx", pdfPath = stem + ".pdf";
        try
        {
            using (var workbook = KpExcelForms.Create(document, header))
            {
                workbook.RecalculateAllFormulas();
                ExportFilePublication.Write(workbookPath, stream =>
                    workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true }));
            }
            using (var workbook = new XLWorkbook(workbookPath))
            {
                var sheet = workbook.Worksheet("КП");
                CheckExcelRow(sheet,"Микрообъём",.0004m,40m);
                CheckExcelRow(sheet,"Дробный объём",1.123456m,11.23456m);
                CheckExcelRow(sheet,"Целый объём",2m,10m);
                int material = Line(sheet,"ИТОГО ЗА МАТЕРИАЛ:");
                Require(sheet.Cell(material,6).GetFormattedString(System.Globalization.CultureInfo.InvariantCulture)
                    .Contains("61.23"), "Existing displayed material amount changed.");
            }

            var bytes = KpPdfForms.Create(document, header);
            ExportFilePublication.WriteBytes(pdfPath, bytes);
            // Independently decode actual glyphs in the saved PDF. Match the
            // quantity and money on the same baseline row, not anywhere else.
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(pdfPath));
            var printed = pdf.GetPages().SelectMany(page => CoordinateRows(
                page.Letters.Where(letter => !string.IsNullOrWhiteSpace(letter.Value))
                    .Select(letter => (Text: letter.Value, X: letter.StartBaseLine.X, Y: letter.StartBaseLine.Y)))).ToArray();
            Require(printed.Any(r => r.Contains("Микрообъёмшт0,0004100000,00₽40,00₽",StringComparison.Ordinal)),
                "PDF lost fractional .0004 quantity on the corresponding 40.00 row.\n"+string.Join("\n",printed));
            Require(printed.Any(r => r.Contains("Дробныйобъёмшт1,12345610,00₽11,23₽",StringComparison.Ordinal)),
                "PDF lost 6-place fractional quantity or money rounding on the corresponding row.\n"+string.Join("\n",printed));
            Require(printed.Any(r => r.Contains("Целыйобъёмшт25,00₽10,00₽",StringComparison.Ordinal)),
                "Whole quantity or amount changed.\n"+string.Join("\n",printed));
            Require(printed.Any(r => r.Contains("ИТОГОЗАМАТЕРИАЛ:61,23₽",StringComparison.Ordinal)),
                "Existing displayed PDF material total changed.\n"+string.Join("\n",printed));
            Console.WriteLine("PASS KP PDF/XLSX quantity: decoded same-row .0004 and 1.123456, whole quantity and monetary totals preserved");
        }
        finally
        {
            File.Delete(workbookPath);
            File.Delete(pdfPath);
        }
    }

    private static void CheckExcelRow(IXLWorksheet sheet, string label, decimal qty, decimal amount)
    {
        int row = Line(sheet,label);
        var saved = sheet.Cell(row,6).CachedValue;
        Require(sheet.Cell(row,4).GetDouble() == (double)qty &&
            sheet.Cell(row,6).HasFormula && saved.IsNumber &&
            Math.Abs(saved.GetNumber() - (double)amount) < .00000001,
            "Existing XLSX numeric quantity or amount changed: "+label);
    }

    private static int Line(IXLWorksheet sheet,string label) =>
        sheet.CellsUsed().Single(c => c.Address.ColumnNumber == 2 && !c.HasFormula &&
            c.GetString() == label).Address.RowNumber;

    private static IEnumerable<string> CoordinateRows(IEnumerable<(string Text, double X, double Y)> glyphs)
    {
        // Same baseline tolerance as the existing ContractExport PDF tests.
        var ordered = glyphs.OrderByDescending(glyph => glyph.Y).ToArray();
        for (int i=0; i<ordered.Length;)
        {
            int first=i++;
            while (i<ordered.Length && ordered[first].Y-ordered[i].Y<=4) i++;
            string text=string.Concat(ordered[first..i].OrderBy(glyph=>glyph.X).Select(glyph=>glyph.Text));
            yield return string.Concat(text.Where(ch=>!char.IsWhiteSpace(ch)));
        }
    }

    private static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
