using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class ShipmentQuantityPrintChecks
{
    internal static void Run()
    {
        SqlServerShipmentPrintData.Line[] lines =
        [
            new("КП А","В1","Микрообъём","шт",.0004m,"Примечание А",false),
            new("КП А","В1","Дробный объём","шт",1.123456m,"Примечание Б",false),
            new("КП Б","В2","Целый объём","шт",2m,"=1+1",false)
        ];
        Require(lines.All(line=>ShipmentQuantityPolicy.IsValidEdit(line.Quantity)),
            "Fixture quantities were not valid according to the existing issuance policy.");
        var snapshot = new SqlServerShipmentPrintData.Snapshot("7",new DateTime(2026,12,27),"Учебный объект",
            "Получатель","Выдавший","Учебный список",false,lines);
        string stem=Path.Combine(Path.GetTempPath(),$"gmc-shipment-quantity-{Guid.NewGuid():N}");
        string workbookPath=stem+".xlsx",pdfPath=stem+".pdf";
        try
        {
            using(var workbook=ShipmentExcelForms.Create(snapshot))
                ExportFilePublication.Write(workbookPath,stream=>workbook.SaveAs(stream));
            using(var workbook=new XLWorkbook(workbookPath))
            {
                var sheet=workbook.Worksheet(1);
                string[] expected=["0.0004","1.123456","2"];
                for(int i=0;i<lines.Length;i++)
                {
                    var line=lines[i];
                    int r=sheet.CellsUsed().Single(c=>c.Address.ColumnNumber==2&&c.GetString()==line.Name).Address.RowNumber;
                    Require(sheet.Cell(r,3).GetString()==line.Unit&&sheet.Cell(r,4).GetDouble()==(double)line.Quantity&&
                        sheet.Cell(r,4).GetFormattedString(CultureInfo.InvariantCulture)==expected[i]&&
                        sheet.Cell(r,5).GetString()==""&&sheet.Cell(r,6).GetString()==line.Note&&!sheet.Cell(r,6).HasFormula,
                        "Shipment row quantity/unit/receipt/notes changed: "+line.Name);
                }
                Require(sheet.CellsUsed().Any(c=>c.Address.ColumnNumber==2&&c.GetString()=="КП А · В1")&&
                    sheet.CellsUsed().Any(c=>c.Address.ColumnNumber==2&&c.GetString()=="КП Б · В2"),
                    "Existing multi-document grouping changed.");
            }
            ExportFilePublication.WriteBytes(pdfPath,ShipmentPdfForms.Create(snapshot));
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(pdfPath));
            var printed=pdf.GetPages().SelectMany(page=>CoordinateRows(
                page.Letters.Where(letter=>!string.IsNullOrWhiteSpace(letter.Value))
                    .Select(letter=>(Text:letter.Value,X:letter.StartBaseLine.X,Y:letter.StartBaseLine.Y)))).ToArray();
            Require(printed.Any(r=>r.Contains("Микрообъёмшт0,0004ПримечаниеА",StringComparison.Ordinal))&&
                printed.Any(r=>r.Contains("Дробныйобъёмшт1,123456ПримечаниеБ",StringComparison.Ordinal))&&
                printed.Any(r=>r.Contains("Целыйобъёмшт2=1+1",StringComparison.Ordinal)),
                "Decoded PDF shipment row lost accepted quantity or original note.\n"+string.Join("\n",printed));
            Require(printed.Any(r=>r.Contains("КПА·В1",StringComparison.Ordinal))&&
                printed.Any(r=>r.Contains("КПБ·В2",StringComparison.Ordinal)),
                "Decoded PDF grouping changed.\n"+string.Join("\n",printed));
            Console.WriteLine("PASS shipment PDF/XLSX: six-place accepted quantities, whole, grouped document/system and literal notes preserved");
        }
        finally
        {
            File.Delete(workbookPath);
            File.Delete(pdfPath);
        }
    }

    private static IEnumerable<string> CoordinateRows(IEnumerable<(string Text,double X,double Y)> glyphs)
    {
        var ordered=glyphs.OrderByDescending(glyph=>glyph.Y).ToArray();
        for(int i=0;i<ordered.Length;)
        {
            int first=i++;
            while(i<ordered.Length&&ordered[first].Y-ordered[i].Y<=4)i++;
            yield return string.Concat(string.Concat(ordered[first..i].OrderBy(glyph=>glyph.X).Select(glyph=>glyph.Text))
                .Where(ch=>!char.IsWhiteSpace(ch)));
        }
    }

    private static void Require(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
