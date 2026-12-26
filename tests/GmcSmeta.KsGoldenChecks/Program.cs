using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json;
using ClosedXML.Excel;
using PdfSharp.Pdf.IO;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static partial class Program
{
    // Entire suite is OFFLINE: no connection string, SQL reader, or write is used.
    // These are synthetic oracle checks, NOT evidence of Python runtime or SQL Pilot parity.
    private static int _passed;
    private static int _failed;
    private static int _skipped;

    [STAThread]
    private static int Main()
    {
        Check("money oracle: one-kopeck errors must fail", CheckMoneyOracle);
        Check("money: round_rows vs rows_exact at half kopeck", CheckRounding);
        Check("money: split SMR across systems without residual loss", CheckSystemSmr);
        foreach (var count in new[] { 300, 2500, 10000 })
        {
            var frozenCount = count;
            Check("money: deterministic " + count + " rows", () => CheckLargeMoney(frozenCount));
        }

        foreach (var form in new[] { "standard", "dns", "r4" })
        {
            var frozenForm = form;
            Check(form + ": KS2/KS3 XLSX, VOR XLSX and PDF with 2 rows",
                () => CheckDocuments(frozenForm, 2, includePdf: true));
            Check(form + ": KS2/KS3 XLSX and VOR XLSX with 300 rows",
                () => CheckDocuments(frozenForm, 300, includePdf: false));
            Check(form + ": signed/unsigned multi-DS group and formulas",
                () => CheckMultiDs(frozenForm));
            Check(form + ": VOR numeric quantities without dangling separator",
                () => CheckVorQuantityFormat(frozenForm));
            Check(form + ": KS2 numeric quantities without dangling separator or precision loss",
                () => CheckKs2QuantityFormat(frozenForm));
            Check(form + ": VOR numbering and act/section boundaries",
                () => CheckVorNumbering(frozenForm, 12));
            foreach(var count in new[] { 2,300 })
            {
                var frozenCount=count;
                Check(form + ": VOR print footer with " + count + " rows",
                    () => CheckVorPrintFooter(frozenForm,frozenCount));
            }
        }

        foreach (var form in new[] { "dns", "r4" })
        {
            var frozenForm = form;
            Check(form + ": frozen KS3 gross opening balance", () => CheckOpening(frozenForm));
        }

        Check("standard: VOR 2500 positions with mixed sections", () => CheckVorNumbering("standard", 2500));
        Check("DNS: KS2 section numbering skips no-system heading", CheckDnsSectionNumbering);
        Check("all acts: scoped print snapshots preserve membership and original order", CheckScopedReports);
        Check("v31: KS2/KS3 discount and fixed total formulas", CheckAdjustments);
        Check("v31: KS2 section amounts, duplicate names and remainder", CheckSectionAmounts);
        Check("standard: original form geometry, print, signatures and unchanged money", CheckStandardForm);
        foreach (var companyForm in new[] { "standard", "dns", "r4" })
        {
            var form = companyForm;
            Check(form + ": selected legal company owns both headers", () => CheckSelectedCompanyHeaders(form));
        }
        Check("standard: compact signatures without duplicate signing lines", CheckCompactSignatures);
        Check("standard: optional DS rows survive XLSX roundtrip", () => CheckOptionalSupplementRows("standard"));
        Check("DNS: optional DS rows survive XLSX roundtrip", () => CheckOptionalSupplementRows("dns"));
        Check("R4: tagged original form, portrait KS3 and short signatories", CheckR4Form);
        Check("DNS: XLSX formulas preserve half-kopeck round_rows", CheckDnsRoundRows);
        Check("DNS: cumulative formulas, prior years and XLSX roundtrip", CheckDnsCumulativeFormulas);
        Check("KS3: single portrait A4 page for all supported forms", CheckKs3SinglePage);
        Check("KS2: multiline descriptions and printable width across all forms", CheckKs2MultilineDescriptions);
        Check("R4: positional SMR is printed as work rows", CheckR4PositionSmr);
        Check("Dneprovsky: external customer KS/PDF template must fail closed",
            CheckDneprovsky);
        var pythonOracle = Environment.GetEnvironmentVariable("GMC_KS_PY_ORACLE");
        if (string.IsNullOrWhiteSpace(pythonOracle))
        {
            _skipped++;
            Console.WriteLine("SKIP real Python Act oracle: GMC_KS_PY_ORACLE is not set");
        }
        else
            Check("real Python Act model monetary oracle", () => CheckPythonOracle(pythonOracle));
        Console.WriteLine("RESULT pass=" + _passed + " fail=" + _failed +
            " skip=" + _skipped + "; Windows Excel/print preview and SQL Pilot NOT RUN by this executable");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string label, Action action)
    {
        try
        {
            action();
            _passed++;
            Console.WriteLine("PASS " + label);
        }
        catch (Exception error)
        {
            _failed++;
            Console.Error.WriteLine("FAIL " + label + " :: " +
                error.GetType().Name + ": " + error.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static void MoneyEquals(decimal expected, decimal actual, string label)
    {
        // Workbook numeric cells are read through double; compare their exact
        // monetary cents, without granting a full kopeck of tolerance.
        Assert(decimal.Round(expected, 2, MidpointRounding.AwayFromZero) ==
            decimal.Round(actual, 2, MidpointRounding.AwayFromZero),
            label + ": expected " + expected.ToString("0.00", CultureInfo.InvariantCulture) +
            ", actual " + actual.ToString("0.00", CultureInfo.InvariantCulture));
    }

    private static void CheckMoneyOracle()
    {
        MoneyEquals(0.68m, (decimal)0.68d, "exact displayed cents");
        foreach (var (expected, actual) in new[] { (0.68m, 0.67m), (0.67m, 0.68m), (33.34m, 33.33m) })
        {
            bool rejected = false;
            try { MoneyEquals(expected, actual, "intentional one-kopeck mismatch"); }
            catch (InvalidDataException) { rejected = true; }
            Assert(rejected, "Money oracle accepted a one-kopeck mismatch");
        }
    }

    private static void CheckRounding()
    {
        var rows = new[] { (Quantity: 1m, Price: 0.335m),
                           (Quantity: 1m, Price: 0.335m) };
        Assert(KsFinancialPolicy.Materials(rows, false, true) == 0.68m,
            "round_rows half-up must be exactly 0.68");
        Assert(KsFinancialPolicy.Materials(rows, true, false) == 0.67m,
            "rows_exact sum then round must be exactly 0.67");
        var vatTop = KsFinancialPolicy.Calculate(1000m, 200m, 30m, 20m,
            20m, true, 5);
        MoneyEquals(1500.05m, vatTop.Gross, "VAT on top plus 5 kopecks");
        MoneyEquals(1250.05m, vatTop.Ks3Net, "KS3 net with adjustment");
        var included = KsFinancialPolicy.Calculate(1000m, 200m, 30m, 20m,
            20m, false);
        MoneyEquals(1250m, included.Gross, "VAT included gross");
        MoneyEquals(208.33m, included.Vat, "VAT extracted from gross");
    }

    private static void CheckSystemSmr()
    {
        var lines = new[]
        {
            new KsActAllocation.Line(1, 1m, 1m, 0m),
            new KsActAllocation.Line(2, 1m, 1m, 0m),
            new KsActAllocation.Line(3, 1m, 1m, 0m)
        };
        var allocation = KsActAllocation.Split(lines, 100m, false);
        MoneyEquals(33.33m, allocation[1], "system 1");
        MoneyEquals(33.33m, allocation[2], "system 2");
        MoneyEquals(33.34m, allocation[3], "last system residual");
        MoneyEquals(100m, allocation.Values.Sum(), "allocated total");
    }

    private static void CheckLargeMoney(int count)
    {
        var rows = Enumerable.Range(0, count)
            .Select(_ => (Quantity: 2m, Price: 4.25m)).ToArray();
        var material = KsFinancialPolicy.Materials(rows, false, true);
        MoneyEquals(8.5m * count, material, "material " + count);
        var calculation = KsFinancialPolicy.Calculate(material, 50m,
            12.25m, 5.75m, 20m, true);
        MoneyEquals(8.5m * count + 68m, calculation.Net, "net " + count);
        MoneyEquals(decimal.Round(calculation.Net * 0.20m, 2,
            MidpointRounding.ToEven), calculation.Vat, "vat " + count);
        MoneyEquals(calculation.Net + calculation.Vat, calculation.Gross,
            "gross " + count);
    }

    private static string ObjectName(string form) => form switch
    {
        "dns" => "ДНС",
        "r4" => "Р4",
        _ => "Обычный тестовый объект"
    };

    private static SqlServerKsPrintData.Package Fixture(
        string form, int count, bool multiDs = false, string? overrideName = null)
    {
        var date = new DateTime(2026, 11, 21);
        var docs = new List<SqlServerKsContractScope.Document>
        {
            new(1, 10, "main", "42", "Договор №42", null,
                form == "standard" ? "default" : form, 20m, "", "sum")
        };
        if (multiDs)
            docs.Add(new SqlServerKsContractScope.Document(2, 10, "dop", "1",
                "ДС №1", 1, form == "standard" ? "default" : form, 20m, "", "sum"));
        var calc = KsFinancialPolicy.Calculate(count * 200m, 50m,
            12.25m, 5.75m, 20m, form == "dns");
        var acts = Enumerable.Range(0, multiDs ? 2 : 1)
            .Select(i => new SqlServerActs.ActInfo(
                11 + i, multiDs ? "1." + (i + 1) : "1",
                date.AddDays(i), date.AddDays(-20), date.AddDays(i),
                i == 0, count, calc.Gross, i == 0 ? 1 : 2,
                "Договор №42", calc.Ks3Net, calc.Vat, calc.Materials,
                calc.Smr, calc.Transport, calc.Pnr, 20m,
                form == "dns", 0, false, true)).ToList();
        var scope = new SqlServerKsContractScope.Scope(1, "42", docs, acts);
        var report = new KsGroupReport("1", "42", date, date.AddDays(-20),
            date.AddDays(multiDs ? 1 : 0),
            calc.Ks3Net * acts.Count, calc.Vat * acts.Count,
            calc.Gross * acts.Count, calc.Ks3Net * acts.Count,
            calc.Ks3Net * acts.Count, acts,
            Array.Empty<KsPreviousGroup>());
        var customer = new SqlServerKsRequisites.Values(10,
            overrideName ?? ObjectName(form), "ООО Тестовый заказчик",
            "Синтетический адрес, корпус 1", "ООО Тестовый заказчик",
            "Директор", "И.И. Иванов", "Технический заказчик",
            "ООО Тестовый технадзор", "Инженер", "П.П. Петров",
            "Монтаж систем вентиляции", "2026-01-10", "");
        var contractors = docs.ToDictionary(d => d.Id,
            d => new SqlServerKsPrintData.Contractor(d.Id, "2026-01-10",
                "ООО Тестовый подрядчик", "ООО Тестовый подрядчик",
                "Директор", "С.С. Сидоров"));
        var lines = acts.SelectMany(a => Enumerable.Range(1, count)
            .Select(i => new SqlServerKsPrintData.Line(a.Id,
                i % 2 == 0 ? "Система П1" : "Система В1",
                i == 1 ? "Изделие 1 " + new string('А', 125) : "Изделие " + i,
                "шт", i.ToString(CultureInfo.InvariantCulture),
                2m, 100m, 0m, false, "БО-1", "БО-1"))).ToList();
        return new SqlServerKsPrintData.Package(scope, report, customer,
            lines, contractors);
    }

    private static void CheckAdjustments()
    {
        foreach(var manual in new[]{false,true})
        {
            var original=Fixture("standard",2);
            var act=original.Report.Acts[0];
            var calc=KsFinancialPolicy.Calculate(act.Materials,act.Smr,act.Transport,act.Pnr,act.VatRate,false,
                discountPercent:manual?0m:5m,manualTotalCents:manual?41234:-1);
            var updated=act with {Total=calc.Gross,Vat=calc.Vat,Ks3Net=calc.Ks3Net,
                DiscountPercent=manual?0m:5m,DiscountOverride=manual,ManualTotalCents=manual?41234:-1};
            var scope=original.Scope with {Acts=new[]{updated}};
            var report=original.Report with {Acts=new[]{updated},PeriodGross=calc.Gross,PeriodVat=calc.Vat,
                PeriodNet=calc.Ks3Net,YearNet=calc.Ks3Net,SinceStartNet=calc.Ks3Net};
            using var book=KsCustomerForms.Create(original with{Scope=scope,Report=report});
            var sheet=book.Worksheets.First();
            var adjustment=sheet.CellsUsed().Single(c=>c.GetString()==(manual?"Корректировка до согласованной суммы:":"Скидка 5%:"));
            var final=sheet.CellsUsed().Single(c=>c.GetString()==(manual?"ВСЕГО С УЧЁТОМ КОРРЕКТИРОВКИ:":"ВСЕГО С УЧЁТОМ СКИДКИ:"));
            var finalCell=sheet.Cell(final.Address.RowNumber,8);
            Assert(sheet.Cell(adjustment.Address.RowNumber,8).FormulaA1.Contains("ROUND(",StringComparison.Ordinal),"adjustment must be formula");
            MoneyEquals(calc.Gross,(decimal)finalCell.GetDouble(),"KS2 discounted gross");
            MoneyEquals(calc.Gross,(decimal)book.Worksheets.Last().Cell("G29").GetDouble(),"KS3 discounted gross");
            // A manual total remains fixed even when the preceding formula changes.
            var quantity=sheet.CellsUsed().First(c=>c.GetString().StartsWith("Изделие 1",StringComparison.Ordinal));
            sheet.Cell(quantity.Address.RowNumber,6).Value=3;
            MoneyEquals(manual?calc.Gross:calc.Gross+95m,(decimal)finalCell.GetDouble(),"recalculated payable");
        }
    }

    private static void CheckSectionAmounts()
    {
        var original=Fixture("standard",2);
        var act=original.Report.Acts[0] with
        {
            SmrBySystem=true,
            SectionAmountsJson="""{"smr":{"101":10,"102":15,"103":15,"0":10},"transport":{"101":2.25,"103":5,"0":5}}"""
        };
        var package=original with
        {
            Scope=original.Scope with {Acts=new[]{act}},
            Report=original.Report with {Acts=new[]{act}},
            Lines=original.Lines.Select((line,i)=>line with {SystemId=101+i,Section="Одинаковое название"}).ToList(),
            Sections=new SqlServerKsPrintData.Section[]
            {
                new(101,act.ContractId,"Одинаковое название"),
                new(102,act.ContractId,"Одинаковое название"),
                new(103,act.ContractId,"Раздел без материалов"),
                new(999,999,"Чужой договор")
            }
        };
        var sections=package.SectionsFor(act);
        Assert(ReferenceEquals(sections,package.SectionsFor(act)),"Same print snapshot must reuse section calculation");
        var revisedAct=act with { SectionAmountsJson="""{"smr":{"101":1},"transport":{"101":2}}""" };
        var revisedSections=package.SectionsFor(revisedAct);
        MoneyEquals(1m,revisedSections.Sum(x=>x.Smr),"changed allocation must not reuse old projection");
        MoneyEquals(2m,revisedSections.Sum(x=>x.Transport),"changed transport must not reuse old projection");
        Assert(sections.Count==3,"three sections, including empty allocated section");
        Assert(sections[0].Lines.Count==1&&sections[1].Lines.Count==1&&sections[2].Lines.Count==0,
            "group by ID, not name");
        MoneyEquals(40m,sections.Sum(s=>s.Smr),"distributed SMR");
        MoneyEquals(7.25m,sections.Sum(s=>s.Transport),"distributed delivery");
        using var book=KsCustomerForms.Create(package);
        var sheet=book.Worksheets.First();
        var smr=sheet.CellsUsed().Where(c=>c.GetString()=="СМР:").ToList();
        var delivery=sheet.CellsUsed().Where(c=>c.GetString()=="ТРАНСПОРТНЫЕ РАСХОДЫ:").ToList();
        Assert(smr.Count==3&&delivery.Count==2,"section rows");
        MoneyEquals(40m,smr.Sum(c=>(decimal)sheet.Cell(c.Address.RowNumber,8).GetDouble()),"printed SMR");
        MoneyEquals(7.25m,delivery.Sum(c=>(decimal)sheet.Cell(c.Address.RowNumber,8).GetDouble()),"printed delivery");
        var workTotal=sheet.CellsUsed().Single(c=>c.GetString()=="СТОИМОСТЬ РАБОТ:");
        var deliveryTotal=sheet.CellsUsed().Single(c=>c.GetString()=="ИТОГО ТРАНСПОРТНЫЕ РАСХОДЫ:");
        MoneyEquals(act.Smr,(decimal)sheet.Cell(workTotal.Address.RowNumber,8).GetDouble(),"SMR including remainder");
        MoneyEquals(act.Transport,(decimal)sheet.Cell(deliveryTotal.Address.RowNumber,8).GetDouble(),"delivery including remainder");
        MoneyEquals(act.Total,(decimal)book.Worksheets.Last().Cell("G29").GetDouble(),"KS3 no double counting");
        var pdf=KsPdfForms.Create(package);
        using var stream=new MemoryStream(pdf);
        using var loaded=PdfReader.Open(stream,PdfDocumentOpenMode.Import);
        Assert(loaded.PageCount>=2,"section PDF opens");
    }

    private static void CheckDocuments(string form, int count, bool includePdf)
    {
        var package = Fixture(form, count);
        using (var book = KsCustomerForms.Create(package))
        {
            Assert(book.Worksheets.Count == 2, "Expected one KS2 and one KS3");
            var act = book.Worksheets.Single(w =>
                w.Name.StartsWith("кс-2", StringComparison.OrdinalIgnoreCase));
            var summary = book.Worksheets.Single(w =>
                w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
            Assert(act.CellsUsed().Any(c =>
                c.GetString().Contains("Изделие 1", StringComparison.Ordinal)),
                "First KS2 line was lost");
            Assert(act.CellsUsed().Any(c =>
                c.GetString().Contains("Заказчик", StringComparison.Ordinal)),
                "Customer details missing");
            Assert(act.CellsUsed().Any(c =>
                !string.IsNullOrEmpty(c.FormulaA1)),
                "No KS2 monetary formula");
            if (form == "standard" && count > 255)
            {
                var equipment = act.Column(3).CellsUsed().Single(c =>
                    c.GetString() == "ИТОГО СТОИМОСТЬ ОБОРУДОВАНИЯ:");
                var subtotal = act.Cell(equipment.Address.RowNumber, 8);
                Assert(act.Column(9).IsHidden && subtotal.FormulaA1 == "SUM(I32:I33)",
                    "Large KS2 equipment total must sum hidden batches within Excel's argument limit");
                MoneyEquals(package.Report.Acts[0].Materials, (decimal)subtotal.GetDouble(),
                    "Large KS2 equipment subtotal after applying the standard template");
            }
            var totalCell = form == "dns" ? "G32" : "G29";
            MoneyEquals(package.Report.PeriodGross,
                (decimal)summary.Cell(totalCell).GetDouble(),
                "KS3 " + form + " period gross");
            Roundtrip(book, form + "_KS2_KS3_" + count + ".xlsx", count == 2 || form == "standard");
        }

        using (var vor = KsVorForms.Create(package, package.Report.Acts[0].Id))
        {
            var ws = vor.Worksheets.First();
            var target = ws.CellsUsed().FirstOrDefault(c =>
                c.GetString().Contains("Изделие 1", StringComparison.Ordinal));
            Assert(target is not null, "VOR has no first position");
            var quantityColumn = form switch
            {
                "dns" => 6, "r4" => 8, _ => 4
            };
            MoneyEquals(2m, (decimal)ws.Cell(target.Address.RowNumber,
                quantityColumn).GetDouble(), "VOR position 1 quantity");
            Assert(ws.Row(target.Address.RowNumber).Height > 20,
                "Long VOR position has insufficient row height");
            Roundtrip(vor, form + "_VOR_" + count + ".xlsx", count == 2);
        }

        if (includePdf)
        {
            var pdf = KsPdfForms.Create(package);
            Assert(pdf.Length > 1500 && pdf[0] == (byte)'%' &&
                pdf[1] == (byte)'P' && pdf[2] == (byte)'D' &&
                pdf[3] == (byte)'F', "PDF magic/length invalid");
            using var stream = new MemoryStream(pdf);
            using var loaded = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
            Assert(loaded.PageCount >= 2, "KS2 and KS3 require PDF pages");
            var output = SamplePath(form + "_KS2_KS3.pdf");
            if (output is not null) GmcSmeta.Core.ExportFilePublication.WriteBytes(output, pdf);
        }
    }

    private static void CheckMultiDs(string form)
    {
        var package = Fixture(form, 2, multiDs: true);
        Assert(package.Scope.Documents.Count == 2 &&
            package.Report.Acts[0].Signed && !package.Report.Acts[1].Signed,
            "Fixture must cover main+DS and signed+unsigned");
        using var book = KsCustomerForms.Create(package);
        Assert(book.Worksheets.Count == 3, "Two KS2 sheets plus one KS3 required");
        var summary = book.Worksheets.Single(w =>
            w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
        Assert(summary.CellsUsed().Any(c =>
            c.FormulaA1.Contains("кс-2", StringComparison.OrdinalIgnoreCase)),
            "Grouped KS3 must link both KS2 sheets");
        MoneyEquals(package.Report.PeriodGross,
            (decimal)summary.Cell(form == "dns" ? "G32" : "G29").GetDouble(),
            "Multi-DS group gross");
        Roundtrip(book, form + "_MULTI_DS.xlsx", writeArtifact: true);
    }

    private static void CheckKs2MultilineDescriptions()
    {
        const string name = "Защита воздуховодов\nСостав работ:\n1. Монтаж стоек\n2. Монтаж стали\n\n3. Проверка креплений";
        foreach (var form in new[] { "standard", "dns", "r4" })
        {
            var original=Fixture(form,2);
            var package=original with
            {
                Lines=original.Lines.Select((line,i)=>i==0 ? line with { Name=name } : line).ToArray()
            };
            using var book=KsCustomerForms.Create(package);
            void Verify(XLWorkbook workbook)
            {
                var sheet=workbook.Worksheets.First();
                var cell=sheet.Column(form=="r4"?4:3).CellsUsed().Single(c=>c.GetString()==name);
                Assert(cell.Style.Alignment.WrapText, form+" wrap text");
                Assert(sheet.Row(cell.Address.RowNumber).Height>=88, form+" six explicit lines need adequate height");
                Assert(sheet.PageSetup.PagesWide==1 && sheet.PageSetup.PagesTall==0,
                    form+" KS2 print all columns on one page across");
                Assert(sheet.PageSetup.PrintAreas.Single().RangeAddress.LastAddress.ColumnNumber==8,
                    form+" all eight KS2 columns must print");
            }
            Verify(book);
            Roundtrip(book,form+"_MULTILINE.xlsx",writeArtifact:false,verifyReopened:Verify);
        }
    }

    private static void CheckKs3SinglePage()
    {
        foreach (var form in new[] { "standard", "dns", "r4" })
        {
            var original = Fixture(form, 2);
            var report = original.Report with { Deductions = new Ks3Deductions(10m, 20m) };
            using var book = KsCustomerForms.Create(original with { Report = report });
            void Verify(XLWorkbook workbook)
            {
                var summary = workbook.Worksheets.Single(w =>
                    w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
                Assert(summary.PageSetup.PageOrientation == XLPageOrientation.Portrait,
                    form + " KS3 portrait");
                Assert(summary.PageSetup.PaperSize == XLPaperSize.A4Paper, form + " KS3 A4");
                Assert(summary.PageSetup.PagesWide == 1 && summary.PageSetup.PagesTall == 1,
                    form + " KS3 must fit one page");
                Assert(summary.PageSetup.PrintAreas.Single().RangeAddress.LastAddress.ColumnNumber == 9,
                    form + " KS3 history columns must remain outside print area");
            }
            Verify(book);
            Roundtrip(book, form + "_SINGLE_PAGE.xlsx", writeArtifact: false, verifyReopened: Verify);
        }
    }

    private static void CheckDnsCumulativeFormulas()
    {
        var original=Fixture("dns",2);
        var g=original.Report;
        var history=new[]
        {
            new KsPreviousGroup("2", new DateTime(g.Date.Year-1,12,20),100m,20m,120m),
            new KsPreviousGroup("3", new DateTime(g.Date.Year,10,20),200m,40m,240m)
        };
        var package=original with
        {
            Report=g with { Previous=history, SinceStartNet=g.PeriodNet+300m, YearNet=g.PeriodNet+200m }
        };
        using var book=KsCustomerForms.Create(package);
        var summary=book.Worksheets.Last();
        Assert(summary.Cell("D29").FormulaA1.Length>0 && summary.Cell("F29").FormulaA1.Length>0,
            "DNS cumulative cells must contain formulas");
        Assert(summary.Cell("D28").FormulaA1.Length>0 && summary.Cell("F28").FormulaA1.Length>0,
            "DNS cumulative totals must follow the same formulas");
        Assert(summary.Cell("J27").GetDouble()==g.Date.Year-1 &&
            summary.Cell("K27").GetDouble()==g.Date.Year, "Prior act years must be visible");
        MoneyEquals(g.PeriodNet+300m,(decimal)summary.Cell("D29").GetDouble(),"DNS inception net");
        MoneyEquals(g.PeriodNet+200m,(decimal)summary.Cell("F29").GetDouble(),"DNS current year net");
        summary.Cell("J29").Value=150;
        MoneyEquals(g.PeriodNet+350m,(decimal)summary.Cell("D29").GetDouble(),"DNS prior year edit");
        MoneyEquals(g.PeriodNet+200m,(decimal)summary.Cell("F29").GetDouble(),"Prior year must not affect year net");
        summary.Cell("K29").Value=250;
        MoneyEquals(g.PeriodNet+400m,(decimal)summary.Cell("D29").GetDouble(),"DNS current year edit");
        MoneyEquals(g.PeriodNet+250m,(decimal)summary.Cell("F29").GetDouble(),"DNS current year edit");
        Roundtrip(book,"dns_CUMULATIVE.xlsx",writeArtifact:true,verifyReopened: reopened =>
        {
            var ws=reopened.Worksheets.Last();
            MoneyEquals(g.PeriodNet+400m,(decimal)ws.Cell("D29").GetDouble(),"Reopened inception formula");
            MoneyEquals(g.PeriodNet+250m,(decimal)ws.Cell("F29").GetDouble(),"Reopened current year formula");
        });
    }

    private static void CheckOpening(string form)
    {
        var original = Fixture(form, 2);
        var package = original with
        {
            Report = original.Report with
            {
                SinceStartNet = 1289.45m,
                YearNet = 1089.45m,
                GrossCumulative = true,
                Previous = new[] { new KsPreviousGroup("0",
                    new DateTime(2026, 10, 20), 100m, 20m, 120m) }
            }
        };
        using var book = KsCustomerForms.Create(package);
        var summary = book.Worksheets.Single(w =>
            w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
        MoneyEquals(1289.45m, (decimal)summary.Cell(
            form == "dns" ? "D29" : "D26").GetDouble(),
            "KS3 inception gross opening");
        MoneyEquals(1089.45m, (decimal)summary.Cell(
            form == "dns" ? "F29" : "F26").GetDouble(),
            "KS3 current-year gross opening");
        Roundtrip(book, form + "_OPENING.xlsx", writeArtifact: true);
    }

    private static void CheckPythonOracle(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        Assert(root.GetProperty("oracle").GetString() == "archived-python-smeta.db.Act",
            "Oracle must come from archived Python Act model");
        var cases = root.GetProperty("cases");
        Assert(cases.GetArrayLength() >= 6, "Required Python money cases are missing");
        foreach (var item in cases.EnumerateArray())
        {
            var label = item.GetProperty("name").GetString() ?? "unnamed";
            var amounts = item.GetProperty("rows").EnumerateArray()
                .Select(x => (Quantity: x.GetProperty("qty").GetDecimal(),
                    Price: x.GetProperty("price").GetDecimal())).ToArray();
            var exact = item.GetProperty("rows_exact").GetBoolean();
            var roundRows = item.GetProperty("round_rows").GetBoolean();
            var material = KsFinancialPolicy.Materials(amounts, exact, roundRows);
            MoneyEquals(item.GetProperty("materials").GetDecimal(), material,
                label + " Python materials");
            var calculated = KsFinancialPolicy.Calculate(material,
                item.GetProperty("smr").GetDecimal(),
                item.GetProperty("transport").GetDecimal(),
                item.GetProperty("pnr").GetDecimal(),
                item.GetProperty("vat_rate").GetDecimal(),
                item.GetProperty("form").GetString() == "dns",
                item.GetProperty("adjustment_cents").GetInt64());
            MoneyEquals(item.GetProperty("net").GetDecimal(), calculated.Net,
                label + " Python net");
            MoneyEquals(item.GetProperty("total").GetDecimal(), calculated.Gross,
                label + " Python gross");
            MoneyEquals(item.GetProperty("vat").GetDecimal(), calculated.Vat,
                label + " Python VAT");
        }
    }

    private static void CheckScopedReports()
    {
        var original=Fixture("standard",2500,multiDs:true);
        // Deliberately interleave acts and reverse the report order.
        var source=original.Lines.OrderBy(l=>l.PositionNumber,StringComparer.Ordinal)
            .ThenByDescending(l=>l.ActId).ToArray();
        var snapshot=original with { Lines=source };
        var first=snapshot.Report.Acts[0];
        var second=snapshot.Report.Acts[1];
        var reports=new[]
        {
            snapshot.Report with { Acts=new[]{second} },
            snapshot.Report with { Acts=new[]{first} },
            snapshot.Report with { Acts=new[]{second,first} }
        };
        // Warm the original package before making copies, then verify every
        // copy has its own membership index (record copies must not inherit it).
        foreach(var act in snapshot.Report.Acts)
        {
            var indexed=snapshot.LinesFor(act.Id);
            Assert(indexed.SequenceEqual(source.Where(l=>l.ActId==act.Id)),"Indexed original order");
            Assert(ReferenceEquals(indexed,snapshot.LinesFor(act.Id)),"Repeated line lookup");
        }
        var scoped=SqlServerKsPrintData.ScopeReports(snapshot,reports);
        Assert(scoped.Count==reports.Length,"Report count changed");
        for(int i=0;i<reports.Length;i++)
        {
            var ids=reports[i].Acts.Select(a=>a.Id).ToHashSet();
            Assert(scoped[i].Lines.SequenceEqual(source.Where(l=>ids.Contains(l.ActId))),
                "Scoped report lost, duplicated or reordered lines");
            foreach(var act in snapshot.Report.Acts)
                Assert(scoped[i].LinesFor(act.Id).SequenceEqual(
                    source.Where(l=>ids.Contains(l.ActId)&&l.ActId==act.Id)),
                    "Scoped copy inherited unrelated act lines");
            Assert(ReferenceEquals(scoped[i].Report,reports[i]) &&
                ReferenceEquals(scoped[i].Scope,snapshot.Scope) &&
                ReferenceEquals(scoped[i].Contractors,snapshot.Contractors) &&
                ReferenceEquals(scoped[i].Sections,snapshot.Sections),
                "Report snapshot lost shared legal context");
        }
        Assert(ReferenceEquals(snapshot.Lines,source),"Source lines were replaced");
        Assert(SqlServerKsPrintData.ScopeReports(snapshot,Array.Empty<KsGroupReport>()).Count==0,
            "Empty report list should remain empty");
    }

    private static void CheckVorNumbering(string form,int count)
    {
        var original=Fixture(form,count,multiDs:true);
        var selected=original.Report.Acts[0].Id;
        var lines=original.Lines.Select((line,i)=>line with
        {
            Name="VOR-SERIAL-"+i,
            PositionNumber=(145+i).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Section=(i%4) switch { 0=>"Система П1",1=>"Без системы",2=>"Система В1",_=>"Система П1" },
            Quantity=i%11==0?0m:i%13==0?-1m:line.Quantity
        }).ToArray();
        var package=original with { Lines=lines };
        using var book=KsVorForms.Create(package,selected);
        var sheet=form=="r4"?book.Worksheet("ВОР"):book.Worksheet(1);
        int row=form=="r4"?7:form=="dns"?3:10;
        int nameCol=form=="r4"?6:form=="dns"?4:2;
        int qtyCol=form=="r4"?8:form=="dns"?6:4;
        int serial=0,sectionNumber=0;
        foreach(var group in lines.Where(l=>l.ActId==selected&&l.Quantity>0m).GroupBy(l=>l.Section))
        {
            if(group.Key!="Без системы")
            {
                var heading=form=="dns"?"Раздел "+(++sectionNumber)+". "+group.Key:group.Key;
                Assert(sheet.Cell(row,nameCol).GetString()==heading,"VOR section order");
                if(form=="dns")
                    {
                    Assert(sheet.Cell(row,1).GetString()=="","DNS section must not have a source position number");
                    Assert(sheet.Cell(row,2).GetDouble()==++serial,"DNS heading serial");
                }
                else
                    Assert(sheet.Cell(row,1).GetString()=="","Heading must not consume a position serial");
                row++;
            }
            foreach(var line in group)
            {
                Assert(sheet.Cell(row,nameCol).GetString()==line.Name,"VOR line order or act scope");
                Assert(sheet.Cell(row,form=="dns"?2:1).GetDouble()==++serial,"VOR serial sequence");
                if(form=="dns")
                    Assert(sheet.Cell(row,1).GetString()==line.PositionNumber,"DNS source estimate number in column A");
                if(form=="r4")
                    Assert(sheet.Cell(row,3).GetString()==(line.OutsideKp?"":line.PositionNumber),"R4 source estimate number in column C");
                Assert((decimal)sheet.Cell(row,qtyCol).GetDouble()==line.Quantity,"VOR quantity");
                row++;
            }
        }
        var actualNames=sheet.Column(nameCol).CellsUsed()
            .Select(c=>c.GetString()).Where(x=>x.StartsWith("VOR-SERIAL-",StringComparison.Ordinal)).ToArray();
        Assert(actualNames.Length==lines.Count(l=>l.ActId==selected&&l.Quantity>0m),
            "VOR included another act or nonpositive quantity");
        Roundtrip(book,form+"_VOR_SERIAL_"+count+".xlsx",false);
    }

    private static void CheckDnsSectionNumbering()
    {
        var original=Fixture("dns",12);
        var package=original with { Lines=original.Lines.Select((line,i)=>line with
        {
            Section=(i%4) switch { 0=>"Без системы",1=>"П1",2=>"В1",_=>"П2" }
        }).ToArray() };
        using var book=KsCustomerForms.Create(package);
        var sheet=book.Worksheets.Single(w=>w.Name.StartsWith("кс-2",StringComparison.OrdinalIgnoreCase));
        var headings=sheet.Column(3).CellsUsed().Select(c=>c.GetString())
            .Where(s=>s.StartsWith("Раздел ",StringComparison.Ordinal)).ToArray();
        Assert(headings.SequenceEqual(new[]{"Раздел 1. П1","Раздел 2. В1","Раздел 3. П2"}),
            "DNS section numbering or group order changed");
    }

    private static void CheckVorPrintFooter(string form,int count)
    {
        var package=Fixture(form,count);
        using var book=KsVorForms.Create(package,package.Report.Acts[0].Id);
        using var stream=new MemoryStream();
        book.SaveAs(stream);
        stream.Position=0;
        // Verify the actual XLSX XML, not just the in-memory ClosedXML
        // flags: the print engine reads these attributes and footer fields.
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read,leaveOpen:true);
        using var sheetStream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet=XDocument.Load(sheetStream);
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var setup=sheet.Root!.Element(ns+"pageSetup")!;
        Assert((string?)setup.Attribute("firstPageNumber")=="1",form+" first page must be 1");
        Assert(IsTrue(setup.Attribute("useFirstPageNumber")),form+" explicit first-page number");
        // ClosedXML 0.104.2 omits fitToWidth when PagesWide==1 (its writer emits
        // fitToWidth only for PagesWide != 1); ECMA-376 defaults fitToWidth to 1,
        // so require the fit-to-page switch instead and tolerate the defaulted attr.
        Assert(IsTrue(sheet.Root.Element(ns+"sheetPr")?.Element(ns+"pageSetUpPr")?.Attribute("fitToPage")),
            form+" fit-to-page mode must be enabled");
        var fitToWidth=(string?)setup.Attribute("fitToWidth");
        Assert(fitToWidth is null || fitToWidth=="1",form+" print width");
        var hf=sheet.Root.Element(ns+"headerFooter");
        var first=hf?.Element(ns+"firstFooter")?.Value??"";
        var odd=hf?.Element(ns+"oddFooter")?.Value??"";
        Assert(string.IsNullOrWhiteSpace(first),form+" first footer must be blank");
        if(form=="dns")
        {
            Assert(string.IsNullOrWhiteSpace(odd),"DNS must remain without page numbering");
        }
        else
        {
            Assert(IsTrue(hf?.Attribute("differentFirst")),form+" different first page");
            Assert(!IsTrue(hf?.Attribute("differentOddEven")),form+" subsequent pages share footer");
            Assert(odd.Contains("Страница") && odd.Contains("&P"),form+" dynamic page number");
            Assert(odd.StartsWith(form=="r4"?"&C":"&R",StringComparison.Ordinal),
                form+" original footer alignment");
            if(form=="r4") Assert(odd.Contains("&N"),"R4 must retain total page count");
        }

        var output = SamplePath(form + "_VOR_print_" + count + ".xlsx");
        if (output is not null)
            GmcSmeta.Core.ExportFilePublication.WriteBytes(output, stream.ToArray());

        static bool IsTrue(XAttribute? attribute) => attribute?.Value is "1" or "true";
    }

    private static void CheckVorQuantityFormat(string form)
    {
        var cases = new (decimal Input, decimal Expected, string Display, string Format)[]
        {
            (648m, 648m, "648", "#,##0"),
            (680m, 680m, "680", "#,##0"),
            (562m, 562m, "562", "#,##0"),
            (344m, 344m, "344", "#,##0"),
            (1m, 1m, "1", "#,##0"),
            (993.6m, 993.6m, "993.6", "#,##0.####"),
            (1142.64m, 1142.64m, "1,142.64", "#,##0.####"),
            (0.12345m, 0.1235m, "0.1235", "#,##0.####"),
            (999.99996m, 1000m, "1,000", "#,##0"),
            (0.00001m, 0m, "0", "#,##0"),
        };
        var original=Fixture(form,cases.Length);
        var lines=original.Lines.Select((line,i)=>line with
            { Name="VOR-QTY-"+i, Quantity=cases[i].Input }).ToList();
        var package=original with { Lines=lines };
        using var book=KsVorForms.Create(package,package.Report.Acts[0].Id);
        using var stream=new MemoryStream();
        book.SaveAs(stream);
        stream.Position=0;
        using var reopened=new XLWorkbook(stream);
        var sheet=form=="r4"?reopened.Worksheet("ВОР"):reopened.Worksheet(1);
        var nameCol=form=="r4"?6:form=="dns"?4:2;
        var qtyCol=form=="r4"?8:form=="dns"?6:4;
        for(var i=0;i<cases.Length;i++)
        {
            var label="VOR-QTY-"+i;
            var name=sheet.Column(nameCol).CellsUsed().Single(c=>c.GetString()==label);
            var cell=sheet.Cell(name.Address.RowNumber,qtyCol);
            var expected=cases[i];
            Assert(cell.DataType==XLDataType.Number,label+" must remain numeric");
            Assert((decimal)cell.GetDouble()==expected.Expected,label+" quantity changed");
            Assert(cell.Style.NumberFormat.Format==expected.Format,label+" number format");
            Assert(cell.GetFormattedString(CultureInfo.InvariantCulture)==expected.Display,
                label+" displayed as "+cell.GetFormattedString(CultureInfo.InvariantCulture));
        }
        var output = SamplePath(form + "_VOR_quantities.xlsx");
        if (output is not null)
            GmcSmeta.Core.ExportFilePublication.WriteBytes(output, stream.ToArray());
    }

    private static void CheckDnsRoundRows()
    {
        var original = Fixture("dns", 2);
        var lines = original.Lines.Select(x => x with
            { Quantity = 1m, Price = 0.335m }).ToList();
        var materials = KsFinancialPolicy.Materials(
            lines.Select(x => (x.Quantity, x.Price)), false, true);
        MoneyEquals(0.68m, materials, "DNS rounded materials");
        var calc = KsFinancialPolicy.Calculate(materials, 50m,
            12.25m, 5.75m, 20m, true);
        var act = original.Report.Acts[0] with
        {
            Materials = calc.Materials, Ks3Net = calc.Ks3Net,
            Total = calc.Gross, Vat = calc.Vat
        };
        var revised = original with
        {
            Lines = lines,
            Scope = original.Scope with { Acts = new[] { act } },
            Report = original.Report with
            {
                Acts = new[] { act }, PeriodNet = calc.Ks3Net,
                PeriodGross = calc.Gross, PeriodVat = calc.Vat,
                YearNet = calc.Ks3Net, SinceStartNet = calc.Ks3Net
            }
        };
        using var book = KsCustomerForms.Create(revised);
        var ks2 = book.Worksheets.First(w =>
            w.Name.StartsWith("кс-2", StringComparison.OrdinalIgnoreCase));
        Assert(ks2.CellsUsed().Count(c =>
            c.FormulaA1.StartsWith("ROUND(F", StringComparison.OrdinalIgnoreCase)) >= 2,
            "DNS round_rows must print rounded individual position formulas");
        var ks3 = book.Worksheets.First(w =>
            w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
        MoneyEquals(calc.Gross, (decimal)ks3.Cell("G32").GetDouble(),
            "DNS half-kopeck reconciled KS3 gross");
    }

    private static void CheckR4PositionSmr()
    {
        var original = Fixture("r4", 2);
        var doc = original.Scope.Documents[0] with { SmrMode = "pos" };
        var lines = original.Lines.Select((x, i) =>
            x with { WorkPrice = i == 0 ? 25m : 0m }).ToList();
        var package = original with
        {
            Lines = lines,
            Scope = original.Scope with { Documents = new[] { doc } }
        };
        using var book = KsCustomerForms.Create(package);
        var ks2 = book.Worksheets.Single(w =>
            w.Name.StartsWith("кс-2", StringComparison.OrdinalIgnoreCase));
        Assert(ks2.CellsUsed().Any(c =>
            c.GetString().Contains("Монтаж: Изделие 1", StringComparison.Ordinal)),
            "R4 positional SMR must appear as a separate work line");
        var ks3 = book.Worksheets.Single(w =>
            w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase));
        MoneyEquals(package.Report.PeriodGross,
            (decimal)ks3.Cell("G29").GetDouble(), "R4 positional SMR KS3");
    }

    private static void CheckDneprovsky()
    {
        var package = Fixture("standard", 2, overrideName: "Днепровский");
        try
        {
            using var book = KsCustomerForms.Create(package);
            throw new InvalidDataException("Customer KS form silently fell back");
        }
        catch (NotSupportedException) { /* expected fail-closed */ }
        try
        {
            var pdf = KsPdfForms.Create(package);
            throw new InvalidDataException("Customer PDF silently fell back: " + pdf.Length);
        }
        catch (NotSupportedException) { /* expected fail-closed */ }
        // VOR currently maps Dneprovsky to the standard VOR workbook,
        // matching Python export_vor's default dispatch. Customer approval
        // is missing; this is NOT a native Dneprovsky golden pass.
    }

    private static string? SamplePath(string name)
    {
        var directory = Environment.GetEnvironmentVariable("GMC_KS_GOLDEN_OUTPUT");
        if (string.IsNullOrWhiteSpace(directory)) return null;
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, name);
    }

    private static void Roundtrip(XLWorkbook book, string artifactName, bool writeArtifact,
        Action<XLWorkbook>? verifyReopened = null)
    {
        using var data = new MemoryStream();
        book.SaveAs(data);
        Assert(data.Length > 2000, "XLSX package unexpectedly small");
        data.Position = 0;
        using (var zip = new ZipArchive(data, ZipArchiveMode.Read, leaveOpen: true))
        {
            using var xml = zip.GetEntry("xl/workbook.xml")!.Open();
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var names = XDocument.Load(xml).Descendants(ns + "definedName").ToArray();
            Assert(!names.Any(n => (string?)n.Attribute("name") is "Область_печати" or "Заголовки_для_печати"),
                "Localized built-in aliases cause Excel name-conflict dialogs");
            for (var i = 0; i < book.Worksheets.Count; i++)
                Assert(names.Count(n => (string?)n.Attribute("name") == "_xlnm.Print_Area" &&
                    (string?)n.Attribute("localSheetId") == i.ToString(CultureInfo.InvariantCulture)) == 1,
                    "Exactly one OOXML built-in print area is required for sheet " + i);
        }
        data.Position = 0;
        using var reopened = new XLWorkbook(data);
        Assert(reopened.Worksheets.Count == book.Worksheets.Count,
            "XLSX roundtrip lost worksheets");
        foreach (var sheet in reopened.Worksheets)
        {
            Assert(sheet.PageSetup.PrintAreas.Any(),
                "Missing print area after XLSX save/reopen: " + sheet.Name);
            Assert(sheet.CellsUsed().Any(),
                "Empty worksheet after XLSX save/reopen: " + sheet.Name);
        }
        verifyReopened?.Invoke(reopened);
        if (writeArtifact)
        {
            var output = SamplePath(artifactName);
            if (output is not null)
                GmcSmeta.Core.ExportFilePublication.WriteBytes(output, data.ToArray());
        }
    }
}
