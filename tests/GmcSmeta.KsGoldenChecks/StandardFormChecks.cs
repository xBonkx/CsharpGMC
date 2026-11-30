using ClosedXML.Excel;
using GmcSmeta.App;

internal static partial class Program
{
    private static void CheckStandardForm()
    {
        var package = Fixture("standard", 12, multiDs: true);
        package = package with { Contractors = package.Contractors.ToDictionary(p => p.Key,
            p => p.Value with { ContractDate = "2026-04-08" }) };
        using var book = KsCustomerForms.Create(package);
        var act = book.Worksheets.First();
        var summary = book.Worksheets.Last();
        // ClosedXML exposes content width; the XLSX width includes its 0.71 padding.
        Assert(Math.Abs(act.Column(3).Width + 0.710625 - 68.42578125) < 0.02,
            "Original KS2 description width: " + act.Column(3).Width);
        Assert(act.Cell("C29").GetString() == "Наименование работ", "Original KS2 table anchor");
        Assert(act.Cell("C29").Style.Font.FontName == "Times New Roman", "Original KS2 font");
        Assert(act.Cell("A6").GetString().Contains("Тестовый заказчик"), "Customer copied into original header");
        Assert(act.Cell("F12").GetDouble() == 8 && act.Cell("G12").GetDouble() == 4 && act.Cell("H12").GetDouble() == 2026,
            "Contract date is split into original day/month/year cells");
        Assert(act.Cell("E25").GetString() == "№1.1", "Act number is preserved");
        Assert(act.PageSetup.FirstRowToRepeatAtTop == 29 && act.PageSetup.LastRowToRepeatAtTop == 31,
            "Only the original three table heading rows repeat");
        Assert(act.PageSetup.PageOrientation == XLPageOrientation.Landscape, "KS2 landscape");
        Assert(summary.PageSetup.PageOrientation == XLPageOrientation.Portrait, "KS3 portrait");
        Assert(act.PageSetup.PagesWide == 1 && act.PageSetup.PagesTall == 0 &&
            summary.PageSetup.PagesWide == 1 && summary.PageSetup.PagesTall == 0,
            "The amount column must never spill onto a separate horizontal page");
        Assert(Math.Abs(summary.Column(2).Width + 0.710625 - 24.7109375) < 0.02,
            "Original KS3 column width: " + summary.Column(2).Width);
        Assert(summary.PageSetup.PrintAreas.Single().RangeAddress.LastAddress.ColumnNumber == 9,
            "Print the complete original nine-column form, exclude history helpers");
        Assert(summary.Cell("G25").IsMerged(), "Original period column spans G:I");
        Assert(act.Column(1).CellsUsed().Any(c => c.GetString().Contains("Заказчик - Директор")),
            "KS2 customer signature precedes contractor in the original full-width layout");
        Assert(summary.Column(2).CellsUsed().Any(c => c.GetString().Contains("Тестовый технадзор")),
            "Optional second signatory is retained");
        MoneyEquals(package.Report.PeriodGross, (decimal)summary.Cell("G29").GetDouble(), "Template gross");
        MoneyEquals(package.Report.PeriodVat, (decimal)summary.Cell("G28").GetDouble(), "Template VAT");
        MoneyEquals(package.Report.SinceStartNet, (decimal)summary.Cell("D25").GetDouble(), "Template cumulative");
        Roundtrip(book, "standard_ORIGINAL_FORM.xlsx", writeArtifact: true);
    }
}
