using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

internal static class ContractExportExtensionChecks
{
    internal static void Run(Func<string,string,int,SqlServerKsPrintData.Package> fixture)
    {
        var stage=typeof(ContractDocumentSave).GetMethod("StageDocument",BindingFlags.Static|BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Shared contract export stage missing.");
        var root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),$"gmc-contract-extension-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(root);
        int renders=0;
        Action<Stream> xlsx=stream=>
        {
            renders++;
            using var book=KsCustomerForms.Create(fixture("default","Учебный объект",1));
            book.RecalculateAllFormulas();
            book.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true});
        };
        Action<Stream> pdf=stream=>
        {
            renders++;
            stream.Write(KsPdfForms.Create(fixture("default","Учебный объект",1)));
        };
        try
        {
            string goodXlsx=Path.Combine(root,"valid.XLSX"),goodPdf=Path.Combine(root,"valid.PDF");
            using(var prepared=Stage(goodXlsx,".xlsx",xlsx)) prepared.Publish();
            using(var book=new XLWorkbook(goodXlsx))
            {
                var cell=book.Worksheet(2).Cell("G29");
                Require(book.Worksheets.Count==2&&cell.HasFormula&&cell.CachedValue.IsNumber&&
                    Program.CentsEqual(cell.CachedValue.GetNumber(),250m),"Actual validated XLSX was not preserved.");
            }
            using(var prepared=Stage(goodPdf,".pdf",pdf)) prepared.Publish();
            using(var document=UglyToad.PdfPig.PdfDocument.Open(File.ReadAllBytes(goodPdf)))
                Require(document.NumberOfPages>=2&&document.GetPages().Any(page=>
                    string.Concat(page.Text.Where(ch=>!char.IsWhiteSpace(ch))).Contains("ИТОГОсНДС250,00",StringComparison.Ordinal)),
                    "Actual validated PDF was not preserved.");
            var existingXlsx=File.ReadAllBytes(goodXlsx);
            var existingPdf=File.ReadAllBytes(goodPdf);
            RequireRejected(goodPdf,".xlsx",xlsx);
            RequireRejected(goodXlsx,".pdf",pdf);
            string noExtension=Path.Combine(root,"existing");
            File.WriteAllBytes(noExtension,[1,2,3]);
            RequireRejected(noExtension,".xlsx",xlsx);
            Require(renders==2&&File.ReadAllBytes(goodXlsx).SequenceEqual(existingXlsx)&&
                File.ReadAllBytes(goodPdf).SequenceEqual(existingPdf)&&File.ReadAllBytes(noExtension).SequenceEqual(new byte[]{1,2,3})&&
                Directory.EnumerateFiles(root).Count()==3&&!Directory.EnumerateFiles(root,".gmc-export-*").Any(),
                "Wrong extension rendered output, changed a destination, or leaked a staged/unchecked sibling.");
            var single=fixture("default","Учебный объект",1);
            string vorPath=Path.Combine(root,"VOR.xlsx"),allPath=Path.Combine(root,"all.xlsx");
            using(var prepared=Stage(vorPath,".xlsx",stream=>
            {
                using var book=KsVorForms.Create(single,1);
                book.SaveAs(stream);
            })) prepared.Publish();
            using(var book=new XLWorkbook(vorPath))
            {
                var sheet=book.Worksheet(1);
                var item=sheet.Column(2).CellsUsed().Single(c=>c.GetString()=="Изделие 1");
                Require(sheet.Cell(item.Address.RowNumber,4).GetDouble()==2d,"Existing VOR quantity changed.");
            }
            using(var prepared=Stage(allPath,".xlsx",stream=>
            {
                using var book=KsCustomerForms.CreateAll([single,fixture("default","Учебный объект",2)]);
                book.RecalculateAllFormulas();
                book.SaveAs(stream,new SaveOptions {EvaluateFormulasBeforeSaving=true});
            })) prepared.Publish();
            using(var book=new XLWorkbook(allPath))
            {
                Require(book.Worksheets.Count==4&&book.Worksheets.Select(w=>w.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==4,
                    "Existing all-act workbook lost a pair.");
                foreach(var (index,amount) in new[]{(2,250m),(4,450m)})
                {
                    var cell=book.Worksheet(index).Cell("G29");
                    Require(cell.HasFormula&&cell.CachedValue.IsNumber&&Program.CentsEqual(cell.CachedValue.GetNumber(),amount),
                        "Existing all-act summary amount changed.");
                }
            }
            Console.WriteLine("PASS shared contract export: valid uppercase XLSX/PDF reopened at 250.00; mismatched XLSX→PDF/PDF→XLSX/no extension rejected before renderer or stage, existing bytes unchanged; VOR quantity 2 and all-act pairs 250.00/450.00 reopened");
        }
        finally
        {
            foreach(var file in Directory.EnumerateFiles(root))
            {
                if(Path.GetDirectoryName(Path.GetFullPath(file))!=root)throw new InvalidOperationException("Unexpected file outside isolated test directory.");
                File.Delete(file);
            }
            Directory.Delete(root);
        }

        ExportFilePublication.PreparedExport Stage(string destination,string extension,Action<Stream> renderer)
        {
            try{return (ExportFilePublication.PreparedExport)stage.Invoke(null,[destination,extension,renderer])!;}
            catch(TargetInvocationException ex) when(ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
        void RequireRejected(string path,string extension,Action<Stream> renderer)
        {
            bool rejected=false;
            try {using var unexpected=Stage(path,extension,renderer);}
            catch(InvalidDataException ex){rejected=ex.Message.Contains(extension,StringComparison.Ordinal);}
            Require(rejected,"Wrong destination extension accepted: "+path);
        }
    }

    private static void Require(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
