using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KpInternalMarginExportChecks
{
    internal static void Run()
    {
        foreach (bool systemsMode in new[] {false,true})
        {
            var (document, header) = Fixture(systemsMode);
            IReadOnlyDictionary<int,decimal>? smr = systemsMode
                ? new Dictionary<int,decimal> { [101]=20m, [102]=45m } : null;
            string path = Path.Combine(Path.GetTempPath(), $"gmc-kp-internal-{Guid.NewGuid():N}.xlsx");
            try
            {
                using (var workbook = KpExcelForms.Create(document, header, internalPrices:true, smrBySystem:smr))
                {
                    workbook.RecalculateAllFormulas();
                    ExportFilePublication.Write(path, stream =>
                        workbook.SaveAs(stream, new SaveOptions { EvaluateFormulasBeforeSaving = true }));
                }
                using var reopened = new XLWorkbook(path);
                var sheet = reopened.Worksheet("КП");
                int missing = Line(sheet, "Закуп неизвестен"), zero = Line(sheet, "Нулевая закупка"),
                    known = Line(sheet, "Закуп известен");
                foreach (int col in new[] {5,6,9})
                    Require(!sheet.Cell(missing,col).HasFormula && sheet.Cell(missing,col).CachedValue.IsBlank,
                        "An unknown purchase was treated as zero in the printed row.");
                CheckNumber(sheet.Cell(missing,7),100m);
                CheckFormula(sheet.Cell(missing,8),"G"+missing+"*D"+missing,200m);
                CheckNumber(sheet.Cell(zero,5),0m);
                CheckFormula(sheet.Cell(zero,6),"E"+zero+"*D"+zero,0m);
                CheckFormula(sheet.Cell(zero,9),"H"+zero+"-F"+zero,150m);
                CheckNumber(sheet.Cell(known,5),15m);
                CheckFormula(sheet.Cell(known,6),"E"+known+"*D"+known,60m);
                CheckFormula(sheet.Cell(known,9),"H"+known+"-F"+known,40m);

                // Historical internal subtotal (also in PDF): full retail
                // minus known purchases. It is intentionally not the sum of
                // the row margins whose purchase prices are known.
                int material = Line(sheet, "ИТОГО ЗА МАТЕРИАЛ:");
                CheckNumber(sheet.Cell(material,6),60m);
                CheckNumber(sheet.Cell(material,8),450m);
                CheckFormula(sheet.Cell(material,9),"H"+material+"-F"+material,390m);
                int smrRow = Line(sheet, systemsMode ? "ИТОГО СМР:" : "СМР:");
                CheckNumber(sheet.Cell(smrRow,8),65m);
                int gross = Line(sheet, "ИТОГО, с учетом НДС 20%:");
                CheckNumber(sheet.Cell(gross,8),515m);

                // The ordinary-price form and its system-SMR subtotal stay
                // untouched, including unknown-purchase positions' retail.
                using var regular = KpExcelForms.Create(document, header, smrBySystem:smr);
                regular.RecalculateAllFormulas();
                var regularSheet = regular.Worksheet("КП");
                CheckNumber(regularSheet.Cell(Line(regularSheet, "ИТОГО ЗА МАТЕРИАЛ:"),6),450m);
                CheckNumber(regularSheet.Cell(Line(regularSheet, "ИТОГО, с учетом НДС 20%:"),6),515m);
            }
            finally { File.Delete(path); }
        }
        Console.WriteLine("PASS internal KP XLSX: NULL purchase/margin blank, explicit zero and known formulas retained; material subtotal and regular/system SMR totals unchanged");
    }

    private static (EstimateDocument, DocRow) Fixture(bool systemsMode)
    {
        EstimateRow[] rows =
        [
            new(RowKind.System,0,0,0,false,"1","В1","",0m,0m,350m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,1,10,false,"2","Закуп неизвестен","шт",2m,100m,200m,null,false,"") {SystemId=101},
            new(RowKind.Position,1,2,11,false,"3","Нулевая закупка","шт",3m,50m,150m,0m,false,"") {SystemId=101},
            new(RowKind.System,0,3,0,false,"4","В2","",0m,0m,100m,null,false,"") {SystemId=102},
            new(RowKind.Position,1,4,12,false,"5","Закуп известен","шт",4m,25m,100m,15m,false,"") {SystemId=102}
        ];
        var totals = new ContractTotals(1,"main","std",20m,450m,65m,515m,515m,0m,3);
        var document = new EstimateDocument(1,"КП проверка","КП","Учебный объект","Учебная организация",
            "std",20m,false,false,"",2,3,rows,rows.Where(r=>!r.IsSystem).ToArray(),totals)
            { SmrMode = systemsMode ? "systems" : "pos" };
        var header = new DocRow(1,100,"main","КП","КП проверка","","42","01.11.2026",false,450m,65m,515m,3);
        return (document,header);
    }

    private static int Line(IXLWorksheet sheet, string label) =>
        sheet.CellsUsed().Single(c => c.Address.ColumnNumber == 2 && !c.HasFormula && c.GetString() == label).Address.RowNumber;

    private static void CheckFormula(IXLCell cell, string formula, decimal amount)
    {
        Require(cell.HasFormula && cell.FormulaA1 == formula, "Formula missing or changed: " + cell.Address);
        CheckNumber(cell, amount);
    }

    private static void CheckNumber(IXLCell cell, decimal amount)
    {
        var cached = cell.CachedValue;
        Require(cached.IsNumber && Math.Abs(cached.GetNumber() - (double)amount) < .00000001,
            "Unexpected cached amount: " + cell.Address);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
