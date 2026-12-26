using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using ClosedXML.Excel;
using GmcSmeta.App;

internal static class XlsxPublicationChecks
{
    internal static void Run()
    {
        var publisher = typeof(XlsxExport).GetMethod("PublishWorkbook", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Shared workbook publication missing.");
        var filled = typeof(XlsxExport).GetMethod("CreateFilledWorkbook", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Generated workbook factory missing.");
        const string noGenerated = "В книге не создан ни один лист.";
        const string noPrepared = "В книге нет листов.";
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"gmc-xlsx-publication-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(root);
        try
        {
            int generatedCalls = 0, preparedCalls = 0;
            Func<XLWorkbook> generated = () =>
            {
                generatedCalls++;
                return (XLWorkbook)Invoke(filled, (Action<XLWorkbook>)(book =>
                {
                    var sheet = book.Worksheets.Add("Данные");
                    sheet.Column(1).Width = 3;
                    sheet.Cell("A1").Value = "Длинное название для ширины колонки";
                    sheet.Cell("A2").Value = "=1+1";
                    var amounts = book.Worksheets.Add("Итоги");
                    amounts.Cell("A1").Value = 2;
                    amounts.Cell("A2").FormulaA1 = "A1*3";
                }))!;
            };
            Func<XLWorkbook> preformatted = () =>
            {
                preparedCalls++;
                var book = new XLWorkbook();
                var sheet = book.Worksheets.Add("Шаблон");
                sheet.Column(1).Width = 11;
                sheet.Column(2).Width = 39;
                sheet.Range("A1:B1").Merge();
                sheet.Cell("A1").Value = "Длинный текст готового шаблона, который не должен менять заданную ширину столбцов";
                sheet.Cell("A1").Style.Font.Bold = true;
                sheet.Cell("A2").Value = 10.25;
                sheet.Cell("B2").FormulaA1 = "A2*2";
                sheet.PageSetup.PrintAreas.Add("A1:B3");
                return book;
            };
            string rawPath = Path.Combine(root, "generated.xlsx");
            Publish(rawPath, generated, true, noGenerated);
            Require(generatedCalls == 1, "Generated factory did not run exactly once.");
            using (var workbook = new XLWorkbook(rawPath))
            {
                Require(workbook.Worksheets.Count == 2, "Generated workbook lost a sheet.");
                var data = workbook.Worksheet("Данные");
                Require(data.Column(1).Width > 3 && data.Cell("A1").GetString() == "Длинное название для ширины колонки" &&
                    data.Cell("A2").GetString() == "=1+1" && !data.Cell("A2").HasFormula,
                    "Generated auto-fit or literal data changed.");
                var amounts = workbook.Worksheet("Итоги");
                Require(amounts.Cell("A1").GetDouble() == 2d && amounts.Cell("A2").FormulaA1 == "A1*3" &&
                    amounts.Cell("A2").GetDouble() == 6d, "Generated numeric/formula data changed.");
            }
            string preparedPath = Path.Combine(root, "preformatted.xlsx");
            Publish(preparedPath, preformatted, false, noPrepared);
            Require(preparedCalls == 1, "Preformatted factory did not run exactly once.");
            using (var workbook = new XLWorkbook(preparedPath))
            {
                var sheet = workbook.Worksheet("Шаблон");
                Require(Math.Abs(sheet.Column(1).Width-11)<.01 && Math.Abs(sheet.Column(2).Width-39)<.01 &&
                    sheet.MergedRanges.Any(range => range.RangeAddress.ToString().Contains("A1:B1",StringComparison.Ordinal)) &&
                    sheet.Cell("A1").Style.Font.Bold, "Preformatted template widths/merge/style changed.");
                Require(sheet.Cell("A2").GetDouble() == 10.25d && sheet.Cell("B2").FormulaA1 == "A2*2" &&
                    sheet.Cell("B2").GetDouble() == 20.5d, "Preformatted numeric/formula data changed.");
            }

            byte[] generatedBytes = File.ReadAllBytes(rawPath), preparedBytes = File.ReadAllBytes(preparedPath);
            byte[] original = [0x12,0x34,0x56];
            string wrong = Path.Combine(root, "wrong.txt");
            string uncheckedSibling = wrong + ".xlsx";
            File.WriteAllBytes(wrong, original);
            File.WriteAllBytes(uncheckedSibling, original);
            bool invalid = false;
            try { Publish(wrong, generated, true, noGenerated); }
            catch (InvalidDataException ex) { invalid = ex.Message.Contains(".xlsx"); }
            Require(invalid && generatedCalls == 1 &&
                File.ReadAllBytes(wrong).SequenceEqual(original) && File.ReadAllBytes(uncheckedSibling).SequenceEqual(original),
                "Invalid extension invoked factory or changed an unapproved target.");

            bool empty = false;
            try { Publish(preparedPath, () => new XLWorkbook(), false, noPrepared); }
            catch (InvalidOperationException ex) { empty = ex.Message == noPrepared; }
            Require(empty && File.ReadAllBytes(preparedPath).SequenceEqual(preparedBytes), "Empty book changed existing XLSX.");

            bool failedFill = false;
            try
            {
                Publish(rawPath, () => (XLWorkbook)Invoke(filled,
                    (Action<XLWorkbook>)(book =>
                    {
                        book.Worksheets.Add("Частичные данные");
                        throw new InvalidOperationException("fill failure");
                    }))!, true, noGenerated);
            }
            catch (InvalidOperationException ex) { failedFill = ex.Message == "fill failure"; }
            Require(failedFill && File.ReadAllBytes(rawPath).SequenceEqual(generatedBytes) &&
                !Directory.EnumerateFiles(root, ".gmc-export-*").Any(), "Failed fill changed original or left a staged file.");
            Console.WriteLine("PASS shared XLSX publication: generated auto-fit, template geometry, actual reopened values/formulas, invalid/empty/failed factory targets unchanged");
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) != root)
                    throw new InvalidOperationException("Unexpected file outside isolated test directory.");
                File.Delete(file);
            }
            Directory.Delete(root);
        }

        void Publish(string destination, Func<XLWorkbook> create, bool autoFit, string emptyMessage) =>
            Invoke(publisher,destination,create,autoFit,emptyMessage);
    }

    private static object? Invoke(MethodInfo method, params object[] arguments)
    {
        try { return method.Invoke(null, arguments); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
