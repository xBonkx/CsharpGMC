using System.IO;
using ClosedXML.Excel;
using GmcSmeta.App;

internal static partial class Program
{
    private static void CheckR4Form()
    {
        var original = Fixture("r4", 2);
        var package = original with { Contractors = original.Contractors.ToDictionary(p => p.Key,
            p => p.Value with { LegalName = p.Value.CompanyName + ", полный юридический адрес" }),
            Lines = original.Lines.Select((line,index)=>index==0 ? line with { Name="Монтаж оборудования" } : line).ToArray() };
        // Deliberately populated supplement data must not leak into R4.
        var withSupplements = package.Report.Acts.Select(act => act with
            { DsNo = "№ 2", DsDate = "2026-10-05", DsExtra = "R4 supplement sentinel" }).ToArray();
        package = package with { Scope = package.Scope with { Acts = withSupplements },
            Report = package.Report with { Acts = withSupplements } };
        using var book = KsCustomerForms.Create(package);
        using var stream = typeof(KsCustomerForms).Assembly.GetManifestResourceStream("GmcSmeta.App.Templates.ks_r4_template.xlsx")!;
        using var template = new XLWorkbook(stream);
        var act = book.Worksheets.First();
        var summary = book.Worksheets.Last();
        Assert(KsCustomerForms.Resolve(package) == KsCustomerForms.Form.R4, "Use the existing r4 tag");
        Assert(summary.PageSetup.PageOrientation == XLPageOrientation.Portrait, "R4 KS3 original portrait");
        Assert(act.PageSetup.PageOrientation == XLPageOrientation.Landscape, "R4 KS2 original landscape");
        for (var i = 1; i <= 9; i++)
            Assert(Math.Abs(summary.Column(i).Width - template.Worksheet(2).Column(i).Width) < 0.0001,
                "R4 KS3 original column " + i);
        Assert(summary.PageSetup.Margins.Left == template.Worksheet(2).PageSetup.Margins.Left,
            "R4 original print margins");
        Assert(act.Cell("B7").GetString().Contains("\nГенподрядчик:") &&
            act.Cell("B7").GetString().Contains("\nОбъект:"), "Approved R4 header roles");
        // Locate labels after the variable-length body has shifted the footer.
        var approvalCaption = template.Worksheet(1).Cell("C104").GetString().Trim();
        foreach (var sheet in book.Worksheets.Take(book.Worksheets.Count - 1))
        {
            var technical = sheet.Column(3).CellsUsed().Single(c => c.GetString().Trim() == "Технический заказчик").Address.RowNumber;
            var approval = sheet.Column(3).CellsUsed().Single(c => c.GetString().Trim() == approvalCaption).Address.RowNumber;
            Assert(sheet.Cell(technical + 1, 3).GetString().Trim() == "Рекомендует к подписанию", "R4 approval label");
            Assert(sheet.Cell(technical + 2, 3).GetString().Replace('«', '"').Replace('»', '"').Trim() == "Руководитель проекта ООО \"ФОРМА\"", "R4 technical project lead role");
            Assert(sheet.Cell(technical + 2, 5).GetString().Trim() == "Цой К.А.", "R4 technical project lead name");
            Assert(sheet.Cell(approval + 1, 3).GetString().Replace('«', '"').Replace('»', '"').Trim() == "Ведущий инженер ПТО ООО \"ФОРМА\"", "R4 estimate approval role");
            Assert(sheet.Cell(approval + 1, 5).GetString().Trim() == "Забава З.А.", "R4 estimate approval name");
        }
        var subcontractor = act.Column(3).CellsUsed().Single(c => c.GetString().Trim() == "Субподрядчик");
        Assert(!act.Cell(subcontractor.Address.RowNumber + 1, 3).GetString().Contains("юридический адрес"),
            "Short legal company name in the signature, full name only in header");
        Assert(!summary.Cell("B39").GetString().Contains("юридический адрес"), "R4 KS3 signature must fit original line");
        Assert(act.Cell("A15").IsEmpty() && summary.Cell("A15").IsEmpty(),
            "Do not insert generic fields into the approved R4 blank row");
        foreach (var sheet in book.Worksheets)
        {
            Assert(sheet.Cell("J15").IsEmpty(), "R4 must not emit supplements outside the print area");
            Assert(!sheet.CellsUsed(XLCellsUsedOptions.Contents).Any(cell =>
                cell.GetString().Contains("R4 supplement sentinel") ||
                cell.GetString().Contains("№2 от 05.10.2026")), "R4 omits supplement metadata");
        }
        Assert(!act.DefinedNames.Contains("Область_печати") && !summary.DefinedNames.Contains("Область_печати"),
            "Localized built-in names must not be emitted as custom names");
        MoneyEquals(package.Report.PeriodGross, (decimal)summary.Cell("G29").GetDouble(), "R4 form gross unchanged");
        MoneyEquals(package.Report.PeriodVat, (decimal)summary.Cell("G28").GetDouble(), "R4 form VAT unchanged");
        var work=act.Column(6).CellsUsed().Single(c=>c.GetString()=="Итого СМР:");
        var material=act.Column(6).CellsUsed().Single(c=>c.GetString()=="Итого материалы:");
        MoneyEquals(200m+package.Report.Acts[0].Smr+package.Report.Acts[0].Pnr,
            (decimal)act.Cell(work.Address.RowNumber,8).GetDouble(),"Priced work positions belong in SMR subtotal");
        MoneyEquals(package.Report.Acts[0].Materials-200m+package.Report.Acts[0].Transport,
            (decimal)act.Cell(material.Address.RowNumber,8).GetDouble(),"R4 material subtotal excludes printed work positions");
        // Codes are fixed by the approved R4 form even when dynamic party text differs.
        void CheckCodes(XLWorkbook output)
        {
            void Code(IXLWorksheet sheet, string address, string expected)
            {
                var cell = sheet.Cell(address);
                Assert(cell.DataType == XLDataType.Text && cell.GetString() == expected &&
                    cell.Style.NumberFormat.Format == "@", "Fixed R4 code: " + sheet.Name + "!" + address);
            }
            foreach (var sheet in output.Worksheets)
            {
                var isAct = sheet.Name.StartsWith("кс-2", StringComparison.OrdinalIgnoreCase);
                Code(sheet, isAct ? "F6" : "G5", isAct ? "0322005" : "0322001");
                Code(sheet, isAct ? "F7" : "G7", "91195995");
                Code(sheet, isAct ? "F8" : "G8", "29759616");
            }
        }
        CheckCodes(book);
        using (var savedCodes = new MemoryStream())
        {
            book.SaveAs(savedCodes);
            savedCodes.Position = 0;
            using var reopenedCodes = new XLWorkbook(savedCodes);
            CheckCodes(reopenedCodes);
        }
        Roundtrip(book, "r4_ORIGINAL_FORM.xlsx", writeArtifact: true);
        var newPackage = package with { Scope = package.Scope with
            { OptionalDeductionsActIds = package.Report.Acts.Select(a => a.Id).ToHashSet() } };
        using var fresh = KsCustomerForms.Create(newPackage);
        var freshSummary = fresh.Worksheets.Last();
        Assert(freshSummary.Row(30).IsHidden && freshSummary.Row(31).IsHidden && freshSummary.Row(32).IsHidden,
            "New R4 groups start without deductions");
        var manualPackage = newPackage with { Report = newPackage.Report with
            { Deductions = new GmcSmeta.Core.Domain.Ks3Deductions(100m, 0m) } };
        using var manual = KsCustomerForms.Create(manualPackage);
        var manualSummary = manual.Worksheets.Last();
        Assert(!manualSummary.Row(30).IsHidden && manualSummary.Row(31).IsHidden && !manualSummary.Row(32).IsHidden,
            "Only populated deduction rows and payable are shown");
        MoneyEquals(100m, (decimal)manualSummary.Cell("G30").GetDouble(), "R4 manual advance");
        MoneyEquals(package.Report.PeriodGross - 100m, (decimal)manualSummary.Cell("G32").GetDouble(), "R4 manual payable");
    }
}
