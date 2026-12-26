using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

internal static class KsVatTopPrintChecks
{
    internal static void Run(Func<string,string,int,SqlServerKsPrintData.Package> fixture)
    {
        var included=fixture("default","Учебный объект",1);
        var original= included.Report.Acts.Single();
        Require(original.Materials+original.Smr==250m && !original.VatOnTop,"Invalid included-VAT control fixture.");
        var act=original with {Signed=false,VatOnTop=true,Ks3Net=249.99m,Vat=50m,Total=299.99m};
        var accepted=included with
        {
            Scope=included.Scope with {Acts=[act]},
            Report=included.Report with {Acts=[act],PeriodNet=act.Ks3Net,PeriodVat=act.Vat,PeriodGross=act.Total,
                YearNet=act.Ks3Net,SinceStartNet=act.Ks3Net}
        };
        string stem=Path.Combine(Path.GetTempPath(),$"gmc-ks-vat-top-{Guid.NewGuid():N}");
        string workbookPath=stem+".xlsx",pdfPath=stem+".pdf",controlPath=stem+"-included.pdf";
        try
        {
            using(var workbook=KsCustomerForms.Create(accepted))
            {
                workbook.RecalculateAllFormulas();
                ExportFilePublication.Write(workbookPath,stream=>workbook.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true}));
            }
            using(var workbook=new XLWorkbook(workbookPath))
            {
                var sheet=workbook.Worksheet(1);
                CheckAmount(sheet,"ИТОГО СТОИМОСТЬ ОБОРУДОВАНИЯ:",200m);
                CheckAmount(sheet,"СТОИМОСТЬ РАБОТ:",50m);
                CheckAmount(sheet,"ИТОГО без НДС:",249.99m);
                CheckAmount(sheet,"НДС 20%:",50m);
                CheckAmount(sheet,"ВСЕГО с НДС 20%:",299.99m);
            }
            ExportFilePublication.WriteBytes(pdfPath,KsPdfForms.Create(accepted));
            var pages=ReadPages(pdfPath);
            var printed=pages.SelectMany(rows=>rows).ToArray();
            int net=Array.FindIndex(printed,r=>r.Contains("ИТОГОбезНДС:249,99",StringComparison.Ordinal));
            int vat=Array.FindIndex(printed,r=>r.Contains("НДСсверху20%50,00",StringComparison.Ordinal));
            int gross=Array.FindIndex(printed,r=>r.Contains("ВСЕГОПОАКТУ,сНДС299,99",StringComparison.Ordinal));
            Require(net>=0 && vat==net+1 && gross==vat+1 &&
                printed.Any(r=>r.Contains("Материалы200,00",StringComparison.Ordinal)) &&
                printed.Any(r=>r.Contains("Строительно-монтажныеработы50,00",StringComparison.Ordinal)),
                "PDF did not preserve the accepted net/VAT/gross order or component amounts.\n"+string.Join("\n",printed));
            Require(pages.Any(rows=>rows.Contains(printed[net])&&rows.Contains(printed[gross])&&
                rows.Any(r=>r.Contains("И.И.Иванов",StringComparison.Ordinal))&&
                rows.Any(r=>r.Contains("С.С.Сидоров",StringComparison.Ordinal))),"Accepted totals and signers not on the same act page.");

            ExportFilePublication.WriteBytes(controlPath,KsPdfForms.Create(included));
            var control=ReadPages(controlPath).SelectMany(rows=>rows).ToArray();
            Require(!control.Any(r=>r.Contains("ИТОГОбезНДС:",StringComparison.Ordinal)) &&
                control.Any(r=>r.Contains("ВтомчислеНДС20%41,67",StringComparison.Ordinal))&&
                control.Any(r=>r.Contains("ВСЕГОПОАКТУ,сНДС250,00",StringComparison.Ordinal)),"Included-VAT PDF control changed.");
            Console.WriteLine("PASS KS standard PDF/XLSX: components 200+50, accepted net 249.99, top VAT 50.00, total 299.99; same-page signers, included VAT 41.67/250.00 unchanged");
        }
        finally
        {
            File.Delete(workbookPath);
            File.Delete(pdfPath);
            File.Delete(controlPath);
        }
    }

    private static void CheckAmount(IXLWorksheet sheet,string caption,decimal expected)
    {
        int row=sheet.Column(3).CellsUsed().Single(c=>c.GetString().Trim()==caption).Address.RowNumber;
        var cell=sheet.Cell(row,8);
        Require(cell.HasFormula&&cell.CachedValue.IsNumber&&Program.CentsEqual(cell.CachedValue.GetNumber(),expected),"Wrong accepted XLSX amount: "+caption);
    }

    private static string[][] ReadPages(string path)
    {
        using var pdf=UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(path));
        return pdf.GetPages().Select(page=>CoordinateRows(page.Letters.Where(letter=>!string.IsNullOrWhiteSpace(letter.Value))
            .Select(letter=>(Text:letter.Value,X:letter.StartBaseLine.X,Y:letter.StartBaseLine.Y))).ToArray()).ToArray();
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
