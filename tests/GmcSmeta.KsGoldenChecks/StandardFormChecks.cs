using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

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
        CheckCompositionDateLabels(book);
        foreach (var sheet in book.Worksheets.Take(package.Report.Acts.Count))
        {
            var includedVat = sheet.Column(3).CellsUsed().Single(c =>
                c.GetString().StartsWith("в том числе НДС ", StringComparison.Ordinal));
            var vatAmount = sheet.Cell(includedVat.Address.RowNumber, 8);
            Assert(includedVat.Style.Font.Bold && vatAmount.Style.Font.Bold,
                "Included VAT caption and amount must be bold like the gross total");
            Assert(!string.IsNullOrEmpty(vatAmount.FormulaA1), "Included VAT retains its formula");
            Assert(sheet.Cell("A28").IsEmpty(XLCellsUsedOptions.Contents),
                "No duplicated source or DS label above the table");
            foreach (var cell in sheet.Column(1).CellsUsed().Where(c =>
                c.Address.RowNumber >= 32 && c.DataType == XLDataType.Number))
            {
                AssertCentered(cell);
                var row = cell.Address.RowNumber;
                if (sheet.Cell(row, 6).DataType != XLDataType.Number) continue;
                foreach (var col in new[] { 2, 5, 6 }) AssertCentered(sheet.Cell(row, col));
            }
        }
        foreach (var sheet in book.Worksheets)
            Assert(sheet.PageSetup.FirstRowToRepeatAtTop == 0 && sheet.PageSetup.LastRowToRepeatAtTop == 0,
                "Print the heading once, not on subsequent pages");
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
        Roundtrip(book, "standard_ORIGINAL_FORM.xlsx", writeArtifact: true, verifyReopened: reopened =>
        {
            CheckCompositionDateLabels(reopened);
            foreach (var sheet in reopened.Worksheets)
                Assert(sheet.PageSetup.FirstRowToRepeatAtTop == 0 && sheet.PageSetup.LastRowToRepeatAtTop == 0,
                    "Saved workbook must not restore repeating print titles");
        });
    }

    private static void CheckCompositionDateLabels(XLWorkbook book)
    {
        foreach (var act in book.Worksheets.Take(book.Worksheets.Count - 1))
            Assert(act.Cell("F23").GetString() == "Дата составления", "KS2 composition date caption");
        var summary = book.Worksheets.Last();
        Assert(summary.Cell("D16").GetString() == "Дата" && summary.Cell("D17").GetString() == "составления",
            "KS3 full composition date caption");
    }

    private static void CheckOptionalSupplementRows(string form)
    {
        foreach (var multiDs in new[] { false, true })
        {
            var package = Fixture(form, 2, multiDs: multiDs);
            using var book = KsCustomerForms.Create(package);
            using var stream = new System.IO.MemoryStream();
            book.SaveAs(stream);
            stream.Position = 0;
            using var reopened = new XLWorkbook(stream);
            var main = reopened.Worksheets.First();
            var summary = reopened.Worksheets.Last();
            var last = form == "standard" ? 20 : 14;
            for (var row = 13; row <= last; row++)
                Assert(main.Row(row).IsHidden, form + " main act must omit unused DS row " + row);
            Assert(!main.Row(12).IsHidden && !main.Row(last + 1).IsHidden,
                "Main contract date and following header must stay visible");
            var summaryLast = form == "standard" ? 15 : 16;
            for (var row = 15; row <= summaryLast; row++)
                Assert(summary.Row(row).IsHidden == !multiDs, form + " summary DS visibility " + row);
            if (multiDs)
            {
                var supplement = reopened.Worksheets.ElementAt(1);
                Assert(!supplement.Row(13).IsHidden && !supplement.Row(14).IsHidden,
                    "Actual DS number and date must be visible");
                Assert(supplement.Cell("F13").GetString() == "1", "Actual DS number is retained");
                for (var row = 15; row <= last; row++)
                    Assert(supplement.Row(row).IsHidden, "Unused DS slots are omitted: " + row);
            }
            MoneyEquals(package.Report.PeriodGross,
                (decimal)summary.Cell(form == "dns" ? "G32" : "G29").GetDouble(),
                "DS row visibility must not change KS3 gross");
        }

        // Multiple free-text DS entries share a compact wrapped field, not
        // four empty numbered slots. Preserve all explicit entries.
        if (form == "standard")
        {
            var original = Fixture(form, 2);
            var act = original.Report.Acts[0] with { DsNo = "5", DsDate = "2026-04-08",
                DsExtra = "Основание 2\nОснование 3" };
            var package = original with { Report = original.Report with { Acts = new[] { act } } };
            using var book = KsCustomerForms.Create(package);
            using var stream = new System.IO.MemoryStream();
            book.SaveAs(stream);
            stream.Position = 0;
            using var reopened = new XLWorkbook(stream);
            var sheet = reopened.Worksheets.First();
            Assert(sheet.Cell("C13").GetString().Contains("№5 от 08.04.2026") &&
                sheet.Cell("C13").GetString().Contains("Основание 2") &&
                sheet.Cell("C13").GetString().Contains("Основание 3"), "All explicit DS are retained");
            Assert(!sheet.Row(13).IsHidden && !sheet.Row(14).IsHidden, "Wrapped DS field is visible");
            for (var row = 15; row <= 20; row++)
                Assert(sheet.Row(row).IsHidden, "Unused rows after wrapped DS field");
        }
    }

    private static void CheckCompactSignatures()
    {
        var original = Fixture("standard", 2);
        var package = original with { Requisites = original.Requisites with
            { CustomerPosition = "Директор", CustomerOrganization = "ООО Заказчик",
                CustomerName = "Иванов И.И.", SecondRole = "", SecondOrganization = "",
                SecondPosition = "", SecondName = "" } };
        using var book = KsCustomerForms.Create(package);
        using var stream = new System.IO.MemoryStream();
        book.SaveAs(stream);
        stream.Position = 0;
        using var reopened = new XLWorkbook(stream);
        foreach (var sheet in reopened.Worksheets)
        {
            foreach (var label in new[] { "Заказчик - ", "Подрядчик - " })
            {
                var cell = sheet.CellsUsed().Single(c => c.GetString().StartsWith(label, StringComparison.Ordinal));
                Assert(System.Text.RegularExpressions.Regex.Matches(cell.GetString(), @"_{2,}").Count == 1,
                    "One signature line for " + label);
                Assert(cell.Style.Font.Underline == XLFontUnderlineValues.None, "No extra text underline");
                Assert(cell.Style.Border.BottomBorder == XLBorderStyleValues.None, "No extra signature border");
                Assert(cell.IsMerged(), "Signature should span the printable width");
            }
        }
        Assert(reopened.Worksheets.First().CellsUsed().Any(c => c.GetString().Contains("Иванов И.И.")),
            "Customer signatory retained");
        MoneyEquals(package.Report.PeriodGross, (decimal)reopened.Worksheets.Last().Cell("G29").GetDouble(),
            "Signatures do not affect the financial total");
        if (SamplePath("standard-signatures.xlsx") is { } path)
        {
            System.IO.File.WriteAllBytes(path, stream.ToArray());
            System.IO.File.WriteAllBytes(System.IO.Path.ChangeExtension(path, ".pdf"), KsPdfForms.Create(package));
        }
    }

    private static void CheckSelectedCompanyHeaders(string form)
    {
        var original = Fixture(form, 2, multiDs: true);
        var companies = new Dictionary<long, SqlServerAgreements.Company>
        {
            [1] = new(1, "ООО «КОНСОЛЬ»", "ООО «КОНСОЛЬ», адрес 1", "Директор", "Иванов"),
            [2] = new(2, "ООО «ГМЦ СТРОЙ»", "ООО «ГМЦ СТРОЙ», адрес 2", "Директор", "Петров")
        };
        foreach (var company in companies.Values)
        {
            var other = companies.Values.Single(c => c.Id != company.Id);
            var card = new SqlServerAgreements.Values(101, 10, "42", "10.01.2026", company.Id,
                "", "", "", other.FullName, company.Position, company.Signer, original.Requisites);
            var package = original with { LegalAgreements = original.Scope.Documents.ToDictionary(d => d.Id,
                d => KsLegalRequisites.FromLegalCard(d.Id, card, companies)) };
            using var book = KsCustomerForms.Create(package);
            using var stream = new System.IO.MemoryStream();
            book.SaveAs(stream);
            stream.Position = 0;
            using var reopened = new XLWorkbook(stream);
            foreach (var sheet in reopened.Worksheets)
            {
                var text = string.Join("\n", sheet.CellsUsed().Where(c => c.Address.RowNumber <= 12)
                    .Select(c => c.GetString()));
                Assert(text.Contains(company.FullName), form + " correct selected company header");
                Assert(!text.Contains(other.Name), form + " no stale contractor in header");
            }
            MoneyEquals(package.Report.PeriodGross,
                (decimal)reopened.Worksheets.Last().Cell(form == "dns" ? "G32" : "G29").GetDouble(),
                "Company identity does not alter KS3 gross");
            if (SamplePath($"{form}-company-{company.Id}.pdf") is { } path)
                System.IO.File.WriteAllBytes(path, KsPdfForms.Create(package));
        }
    }

    private static void AssertCentered(IXLCell cell)
    {
        Assert(cell.Style.Alignment.Horizontal == XLAlignmentHorizontalValues.Center &&
            cell.Style.Alignment.Vertical == XLAlignmentVerticalValues.Center,
            cell.Address + " must be centered horizontally and vertically");
    }

    private static void CheckKs2QuantityFormat(string form)
    {
        var cases = new (decimal Quantity, string Format, string Display)[]
        {
            (648m, "#,##0", "648"),
            (680m, "#,##0", "680"),
            (562m, "#,##0", "562"),
            (344m, "#,##0", "344"),
            (1m, "#,##0", "1"),
            (968.9700m, "#,##0.00", "968.97"),
            (1114.3155m, "#,##0.0000", "1,114.3155"),
            (0.123456m, "#,##0.000000", "0.123456"),
            (999.99996m, "#,##0.00000", "999.99996"),
        };
        var original = Fixture(form, cases.Length);
        var lines = original.Lines.Select((line, i) => line with
            { Name = "KS2-QTY-" + i, Quantity = cases[i].Quantity }).ToList();
        using var book = KsCustomerForms.Create(original with { Lines = lines });
        using var stream = new System.IO.MemoryStream();
        book.SaveAs(stream);
        stream.Position = 0;
        using var reopened = new XLWorkbook(stream);
        var sheet = reopened.Worksheets.First();
        var nameCol = form == "r4" ? 4 : 3;
        for (var i = 0; i < cases.Length; i++)
        {
            var label = "KS2-QTY-" + i;
            var name = sheet.Column(nameCol).CellsUsed().Single(c => c.GetString() == label);
            var row = name.Address.RowNumber;
            var quantity = sheet.Cell(row, 6);
            var expected = cases[i];
            Assert(quantity.DataType == XLDataType.Number, label + " must remain numeric");
            Assert((decimal)quantity.GetDouble() == expected.Quantity, label + " quantity changed");
            Assert(quantity.Style.NumberFormat.Format == expected.Format, label + " wrong number format");
            var displayed = quantity.GetFormattedString(System.Globalization.CultureInfo.InvariantCulture);
            Assert(displayed == expected.Display, label + " displayed as " + displayed);
            Assert(sheet.Cell(row, 8).FormulaA1.Length > 0, label + " amount formula lost");
            if (form == "standard")
                foreach (var col in new[] { 1, 2, 5, 6 }) AssertCentered(sheet.Cell(row, col));
        }
    }
}
