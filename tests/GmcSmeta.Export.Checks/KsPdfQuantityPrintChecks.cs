using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsPdfQuantityPrintChecks
{
    internal static void Run(Func<string,string,int,SqlServerKsPrintData.Package> fixture)
    {
        var original=fixture("default","Учебный объект",4);
        var lines=original.Lines.Select((line,i)=>i switch
        {
            0=>line with {Name="Микрообъём",Quantity=.00004m,Price=1000000m,WorkPrice=0m,WorkCode=""},
            1=>line with {Name="Дробный объём",Quantity=1.123456m,Price=10m,WorkPrice=0m,WorkCode=""},
            2=>line with {Name="Длинное количество",Quantity=12345.123456789m,Price=.25m,WorkPrice=0m,WorkCode=""},
            _=>line with {Name="Целый объём",Quantity=2m,Price=5m,WorkPrice=0m,WorkCode=""}
        }).ToArray();
        decimal materials=3147.51m, vat=524.59m, net=2622.92m;
        var act=original.Report.Acts.Single() with
        {
            Signed=false, Materials=materials, Smr=0m, Total=materials, Vat=vat, Ks3Net=net, RoundRows=true
        };
        var accepted=original with
        {
            Lines=lines,
            Scope=original.Scope with {Acts=[act]},
            Report=original.Report with {Acts=[act],PeriodNet=net,PeriodVat=vat,PeriodGross=materials,YearNet=net,SinceStartNet=net}
        };

        string stem=Path.Combine(Path.GetTempPath(),$"gmc-ks-qty-{Guid.NewGuid():N}");
        string workbookPath=stem+".xlsx",pdfPath=stem+".pdf";
        try
        {
            using(var workbook=KsCustomerForms.Create(accepted))
            {
                workbook.RecalculateAllFormulas();
                ExportFilePublication.Write(workbookPath,stream=>
                    workbook.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true}));
            }
            using(var workbook=new XLWorkbook(workbookPath))
            {
                var sheet=workbook.Worksheet(1);
                string[] expectedQty=["0.00004","1.123456","12,345.123456789","2"];
                decimal[] expectedAmount=[40m,11.23m,3086.28m,10m];
                for(int i=0;i<lines.Length;i++)
                {
                    var line=lines[i];
                    int row=sheet.Column(3).CellsUsed().Single(c=>c.GetString()==line.Name).Address.RowNumber;
                    var quantity=sheet.Cell(row,6);
                    var amount=sheet.Cell(row,8);
                    Require(quantity.GetDouble()==(double)line.Quantity &&
                        quantity.GetFormattedString(CultureInfo.InvariantCulture)==expectedQty[i] &&
                        amount.HasFormula && amount.CachedValue.IsNumber &&
                        decimal.Round((decimal)amount.CachedValue.GetNumber(),2,MidpointRounding.AwayFromZero)==expectedAmount[i],
                        "Existing accepted XLSX quantity/row amount changed: "+line.Name);
                }
            }

            ExportFilePublication.WriteBytes(pdfPath,KsPdfForms.Create(accepted));
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(pdfPath));
            var printed=pdf.GetPages().SelectMany(page=>CoordinateRows(
                page.Letters.Where(letter=>!string.IsNullOrWhiteSpace(letter.Value))
                    .Select(letter=>(Text:letter.Value,X:letter.StartBaseLine.X,Y:letter.StartBaseLine.Y)))).ToArray();
            Require(printed.Any(r=>r.Contains("Микрообъёмшт0,000041000000,0040,00"))&&
                printed.Any(r=>r.Contains("Дробныйобъёмшт1,12345610,0011,23"))&&
                printed.Any(r=>r.Contains("Длинноеколичествошт12345,1234567890,253086,28"))&&
                printed.Any(r=>r.Contains("Целыйобъёмшт25,0010,00")),
                "Decoded PDF row lost precision, clipped a quantity or changed a monetary amount.\n"+string.Join("\n",printed));
            Require(printed.Any(r=>r.Contains("3147,51",StringComparison.Ordinal)), "Existing total absent in PDF.");
            Require(printed.Any(r=>r.Contains("И.И.Иванов",StringComparison.Ordinal))&&
                printed.Any(r=>r.Contains("С.С.Сидоров",StringComparison.Ordinal)), "Existing signer captions absent in PDF.");
            Console.WriteLine("PASS KS2 PDF/XLSX: accepted .00004, 1.123456, 12345.123456789 and whole qty decoded on amount rows, original money and signers");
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
