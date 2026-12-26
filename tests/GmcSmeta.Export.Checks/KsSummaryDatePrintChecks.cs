using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

internal static class KsSummaryDatePrintChecks
{
    internal static void Run(Func<string,string,int,SqlServerKsPrintData.Package> fixture)
    {
        var original=fixture("default","Учебный объект",1);
        var date=new DateTime(2026,12,4);
        var from=new DateTime(2026,11,1);
        var to=new DateTime(2026,11,30);
        var accepted=original with {Report=original.Report with {Key="12-Отчёт",Date=date,PeriodFrom=from,PeriodTo=to}};
        string stem=Path.Combine(Path.GetTempPath(),$"gmc-ks-summary-date-{Guid.NewGuid():N}");
        string workbookPath=stem+".xlsx",pdfPath=stem+".pdf";
        try
        {
            using(var workbook=KsCustomerForms.Create(accepted))
            {
                workbook.RecalculateAllFormulas();
                ExportFilePublication.Write(workbookPath,stream=>workbook.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true}));
            }
            using(var workbook=new XLWorkbook(workbookPath))
            {
                var sheet=workbook.Worksheet(2);
                Require(sheet.Cell("C18").GetString()=="12-Отчёт"&&sheet.Cell("D18").GetDateTime()==date&&
                    sheet.Cell("F18").GetDateTime()==from&&sheet.Cell("G18").GetDateTime()==to,
                    "Reopened KS3 document ID/date or report period changed.");
                Require(sheet.Cell("G12").GetString()=="42"&&sheet.Cell("G13").GetDouble()==1&&
                    sheet.Cell("H13").GetDouble()==1&&sheet.Cell("I13").GetDouble()==2026,"Existing agreement fields changed.");
                foreach(var (address,amount) in new[]{("G27",208.33m),("G28",41.67m),("G29",250m)})
                {
                    var cell=sheet.Cell(address);
                    Require(cell.HasFormula&&cell.CachedValue.IsNumber&&Program.CentsEqual(cell.CachedValue.GetNumber(),amount),"Reopened KS3 amount changed: "+address);
                }
            }
            ExportFilePublication.WriteBytes(pdfPath,KsPdfForms.Create(accepted));
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(pdfPath));
            var pages=pdf.GetPages().Select(page=>string.Concat(page.Text.Where(ch=>!char.IsWhiteSpace(ch)))).ToArray();
            string summary=pages.Single(p=>p.Contains("СПРАВКАОСТОИМОСТИВЫПОЛНЕННЫХРАБОТИЗАТРАТ",StringComparison.Ordinal));
            Require(summary.Contains("КС-3№12-Отчётот04.12.2026",StringComparison.Ordinal)&&
                summary.Contains("Договор№42от01.01.2026Период:01.11.2026—30.11.2026",StringComparison.Ordinal),"PDF KS3 own document date or existing contract/period lost.\n"+summary);
            Require(summary.Contains("Всегоработизатрат208,33208,33208,33",StringComparison.Ordinal)&&
                summary.Contains("НДСзапериод41,67",StringComparison.Ordinal)&&summary.Contains("ИТОГОсНДС250,00",StringComparison.Ordinal),"PDF KS3 existing amounts changed.\n"+summary);
            Require(summary.Contains("И.И.Иванов",StringComparison.Ordinal)&&summary.Contains("С.С.Сидоров",StringComparison.Ordinal),"PDF KS3 signers lost.");
            string act=pages.Single(p=>p.Contains("АКТОПРИЁМКЕВЫПОЛНЕННЫХРАБОТ",StringComparison.Ordinal));
            Require(act.Contains("КС-2№1от21.11.2026Договор№42от01.01.2026Период:01.11.2026—21.11.2026",StringComparison.Ordinal)&&
                !act.Contains("04.12.2026",StringComparison.Ordinal),"Own KS3 date overwritten into unrelated KS2 document.");
            Console.WriteLine("PASS KS3 PDF/XLSX: report 12-Отчёт dated 04.12.2026; separate period 01.11–30.11, KS2 21.11, contract 01.01; original net208.33/VAT41.67/gross250 and signers");
        }
        finally
        {
            File.Delete(workbookPath);
            File.Delete(pdfPath);
        }
    }

    private static void Require(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
