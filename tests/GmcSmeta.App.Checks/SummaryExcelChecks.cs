using ClosedXML.Excel;
using GmcSmeta.App;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryExcelChecks
{
    internal static void Run()
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Сводная");
        SummaryDisplayedExcel.Fill(sheet, new[]
        {
            new Row { Kind = "system", Name = "Система", QtyText = "2 поз." },
            new Row { Name = "=1+2", Unit = "шт", QtyText = "1,25",
                CostUnitText = "1\u00a0234,50", PriceUnitText = "—",
                MCostText = "1\u202f543,12", WorkSellText = "0,00",
                MatMarginText = "−15,00", MarkupText = "50,00" },
            new Row { Name = "Вторая", QtyText = "2", WorkCostText = "" },
            new Row { Kind = "total", Name = "ИТОГО", TotalCostText = "1 543,12" },
        });
        using var stream = new System.IO.MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        using var reopened = new XLWorkbook(stream);
        var saved = reopened.Worksheet(1);
        Require(saved.Cell("D1").GetString() == "Мат. закупка\n₽/ед." &&
            saved.Cell("P1").GetString() == "Наценка\nСМР, %", "Displayed report captions.");
        Require(saved.Cell("A1").Style.Fill.BackgroundColor == saved.Cell("P1").Style.Fill.BackgroundColor &&
            saved.Cell("A2").Style.Fill.BackgroundColor == XLColor.FromHtml("#E5E7EB"),
            "Displayed report uses neutral header and subtotal bands.");
        Require(saved.Cell("A3").DataType == XLDataType.Text && !saved.Cell("A3").HasFormula &&
            saved.Cell("A3").GetString() == "=1+2", "Names must remain literal.");
        Require(saved.Cell("C2").GetString() == "2 поз.", "Group label lost.");
        Require(saved.Cell("C3").DataType == XLDataType.Number && saved.Cell("C3").GetDouble() == 1.25, "Quantity not numeric.");
        Require(saved.Cell("C4").Style.NumberFormat.Format == "#,##0", "Whole quantity separator.");
        Require(saved.Cell("D3").DataType == XLDataType.Number && saved.Cell("D3").GetDouble() == 1234.5, "Money not numeric.");
        Require(saved.Cell("E3").GetString() == "—", "Missing marker lost.");
        Require(saved.Cell("F3").GetDouble() == 1543.12, "Narrow space parsing.");
        Require(saved.Cell("I3").DataType == XLDataType.Number && saved.Cell("I3").GetDouble() == 0, "Zero lost.");
        Require(saved.Cell("H4").IsEmpty(), "Missing value must remain blank.");
        Require(saved.Cell("N3").GetDouble() == -15 && saved.Cell("P3").GetDouble() == 50, "Margin/markup.");
        Require(saved.Cell("L5").GetDouble() == 1543.12 && saved.Cell("A5").Style.Font.Bold, "Total or style lost.");
        using (var created = SummaryDisplayedExcel.Create(new[] { new Row { Name = "Контроль", QtyText = "1,25" } },
                   CancellationToken.None))
        {
            Require(created.Worksheet(1).Name == "Лист1" && created.Worksheet(1).Cell("C2").GetDouble() == 1.25,
                "Background workbook preserves sheet and quantity.");
        }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                using var unused = SummaryDisplayedExcel.Create(Array.Empty<Row>(), cancelled.Token);
                throw new Exception("Cancelled summary export must not create workbook.");
            }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("Summary displayed XLSX numeric cells and missing markers OK.");
        CheckKsProgress();
        SummaryRoundTripExportChecks.Run();
    }

    private static void CheckKsProgress()
    {
        var acts = new[] {
            new GmcSmeta.Core.Db.SqlServerActs.ActInfo(101, "1", new DateTime(2026, 11, 1),
                null, null, true, 1, 50m),
            new GmcSmeta.Core.Db.SqlServerActs.ActInfo(102, "2", new DateTime(2026, 11, 2),
                null, null, false, 1, 20m)
        };
        var systems = new List<(GmcSmeta.Core.Db.SqlServerActs.SummarySystem System, bool SectionHeader)>
            { (new(1, "П1", false), false), (new(2, "Пустая", false), true) };
        var positions = new[] {
            new GmcSmeta.Core.Db.SqlServerActs.SummaryRow(1, 1, "1", "Позиция", "шт",
                5m, 10m, 5m, 50m, 0m, 0m, 5m,
                new Dictionary<long, decimal> { [101] = 5m }),
            new GmcSmeta.Core.Db.SqlServerActs.SummaryRow(2, 1, "2", "Остаток", "шт",
                4m, 10m, 1m, 10m, 3m, 30m, 4m,
                new Dictionary<long, decimal> { [102] = 1m })
        };
        var summary = new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, systems, positions);
        var totals = new GmcSmeta.Core.Domain.ContractTotals(1, "main", "", 0m,
            90m, 0m, 90m, 90m, 0m, 2);
        using var book = KsProgressWorkbook.Create(summary, totals, acts, "Объект", new DateTime(2026,11,28));
        using var bytes = new System.IO.MemoryStream();
        Require(KsProgressExcelVerification.SaveAndVerify(book, bytes, summary, totals, acts, CancellationToken.None) == 0,
            "Clean export must have no audit issues.");
        bytes.Position = 0;
        using var reopened = new XLWorkbook(bytes);
        var sheet = reopened.Worksheet(1);
        Require(reopened.Worksheets.Count == 1, "Clean export must not contain a control sheet.");
        // The audit marks each damaged cell in the saved file and retains the actual data.
        void MustMark(Action<IXLWorksheet> corrupt, string label, params string[] addresses)
        {
            using var source = new System.IO.MemoryStream(bytes.ToArray());
            using var damaged = new XLWorkbook(source);
            corrupt(damaged.Worksheet(1));
            using var output = new System.IO.MemoryStream();
            var count = KsProgressExcelVerification.SaveAndVerify(damaged, output, summary, totals, acts,
                CancellationToken.None);
            Require(count > 0, "Audit failed to detect: " + label);
            output.Position = 0;
            using var annotated = new XLWorkbook(output);
            Require(annotated.Worksheets.Count == 2, "Audit sheet missing: " + label);
            var report = annotated.Worksheet("Контроль");
            Require(annotated.Worksheet(1).Cell("A2").GetString().Contains("расхождений"),
                "Discrepant export must show a visible warning.");
            Require(count >= addresses.Length, "Audit missed a dependent cell: " + label +
                "; actual entries: " + string.Join(", ", report.Column(1).CellsUsed().Select(c => c.GetString())));
            foreach (var address in addresses)
            {
                Require(annotated.Worksheet(1).Cell(address).Style.Fill.BackgroundColor ==
                    XLColor.FromHtml("#FECACA"), "Missing red cell: " + address);
                Require(report.Column(1).CellsUsed().Any(c => c.GetString() == address),
                    "Missing audit entry: " + address);
            }
            if (label == "one kopeck")
                Require(Math.Abs(annotated.Worksheet(1).Cell("J6").GetDouble() - 50.01) < 0.000001,
                    "Audit must not repair or hide the original erroneous value.");
        }
        MustMark(ws => ws.Cell("A6").Value = "1", "position number stored as text", "A6");
        MustMark(ws => ws.Cell("J6").Value = 50.01, "one kopeck", "J6", "J9");
        MustMark(ws => ws.Cell("D6").Value = 5.000001, "one millionth of quantity", "D6", "K6");
        MustMark(ws => ws.Cell("K6").Value = 0, "missing remainder formula", "K6");
        MustMark(ws => ws.Cell("K7").FormulaA1 = "D7-I7+0.001", "wrong remainder formula", "K7");
        MustMark(ws => { ws.Cell("G6").Clear(XLClearOptions.Contents); ws.Cell("H6").Value = 5; },
            "quantity assigned to wrong act despite identical total", "G6", "H6");
        MustMark(ws => ws.Cell("L9").FormulaA1 = "31", "wrong material footer", "L9");
        MustMark(ws => ws.Cell("A12").Value = "Extra position", "extra row", "A12");
        MustMark(ws => ws.Cell("A3").Value = "Wrong financial overview", "overview totals", "A3");
        Require(sheet.Cell("A1").GetString() == "Объект — сводная по выполнению", "Captured title.");
        Require(sheet.Cell("A2").GetString() == "на 28.11.2026", "Captured date.");
        Require(sheet.Cell("A3").GetString().StartsWith("Материалы:") &&
            sheet.Cell("A4").GetString() == "№" && sheet.Cell("B5").GetString() == "П1",
            "Exactly four header rows, without a blank row before the table.");
        Require(sheet.Row(1).Height == 16 && sheet.Row(2).Height == 13 && sheet.Row(3).Height == 13 &&
            sheet.Cell("A1").Style.Font.FontSize == 11 && sheet.Cell("A2").Style.Font.FontSize == 9 &&
            sheet.Cell("A3").Style.Font.FontSize == 9 && sheet.Cell("A4").Style.Font.FontSize == 9 &&
            sheet.Cell("A3").Style.Alignment.Horizontal == XLAlignmentHorizontalValues.Left &&
            sheet.SheetView.SplitRow == 4 && sheet.SheetView.SplitColumn == 2,
            "Compact title, date, progress caption and frozen table header.");
        Require(sheet.Cell("G6").GetDouble() == 5 && sheet.Cell("H6").IsEmpty(), "Sparse act columns.");
        Require(sheet.Cell("H7").GetDouble() == 1 && sheet.Cell("G7").IsEmpty(), "Second act.");
        Require(sheet.Cell("A6").DataType == XLDataType.Number && sheet.Cell("A6").GetDouble() == 1 &&
            sheet.Cell("A7").DataType == XLDataType.Number && sheet.Cell("A7").GetDouble() == 2,
            "Plain position numbers are numeric after saving.");
        var literalPositions = new[] { positions[0] with { NumText = "8.1.2" },
            positions[1] with { NumText = "002" } };
        var literalSummary = new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, systems, literalPositions);
        using (var literalBook = KsProgressWorkbook.Create(literalSummary, totals, acts, "Нумерация", new DateTime(2026, 11, 28)))
        {
            using var literalBytes = new System.IO.MemoryStream();
            Require(KsProgressExcelVerification.SaveAndVerify(literalBook, literalBytes, literalSummary, totals,
                acts, CancellationToken.None) == 0, "Literal numbering passes the audit.");
            literalBytes.Position = 0;
            using var literalSaved = new XLWorkbook(literalBytes);
            var ws = literalSaved.Worksheet(1);
            Require(ws.Cell("A6").DataType == XLDataType.Text && ws.Cell("A6").GetString() == "8.1.2" &&
                ws.Cell("A7").DataType == XLDataType.Text && ws.Cell("A7").GetString() == "002",
                "Hierarchy and leading zeros are not destroyed.");
        }
        Require(sheet.Cell("B8").GetString() == "Пустая", "Empty header retained.");
        Require(sheet.Cell("F9").GetDouble() == 90 && sheet.Cell("J9").GetDouble() == 60 &&
            sheet.Cell("L9").GetDouble() == 30, "Summary totals.");
        Require(sheet.Column(1).Width == 6 && sheet.Column(2).Width == 50 && sheet.Column(3).Width == 7,
            "Number, name and unit widths must not grow with report title.");
        Require(sheet.Range("A1:M1").IsMerged() && sheet.Range("A3:M3").IsMerged(),
            "Report headings span the table.");
        Require(sheet.Cell("G4").GetString() == "КС № 1" && sheet.Cell("H4").GetString() == "КС № 2",
            "Act headings explicitly identify KS numbers.");
        Require(sheet.Cell("B6").Style.Alignment.WrapText && sheet.Row(4).Height == 26 &&
            sheet.Row(6).Height >= 15 && sheet.Row(6).Height < 20,
            "Compact rows preserve wrapping and two-line headers.");
        foreach (var address in new[] { "A4", "B5", "B6", "H6", "B7", "B9", "M11" })
        {
            var border = sheet.Cell(address).Style.Border;
            Require(border.TopBorder == XLBorderStyleValues.Thin &&
                border.BottomBorder == XLBorderStyleValues.Thin &&
                border.LeftBorder == XLBorderStyleValues.Thin &&
                border.RightBorder == XLBorderStyleValues.Thin, "Missing table grid: " + address);
        }
        foreach (var address in new[] { "F6", "F7", "I6", "I7", "K6", "K7", "F9", "J9", "L9", "J10", "L10" })
            Require(sheet.Cell(address).HasFormula, "Expected formula: " + address);
        Require(sheet.Cell("F6").GetDouble() == 50 && sheet.Cell("F7").GetDouble() == 40 &&
            sheet.Cell("J10").GetDouble() == 0 && sheet.Cell("L10").GetDouble() == 0,
            "Formula values match original amounts.");
        Require(!sheet.Cell("J6").HasFormula && !sheet.Cell("G11").HasFormula &&
            sheet.Cell("G11").GetDouble() == 50 && sheet.Cell("H11").GetDouble() == 20,
            "Historical money and actual gross act amounts remain authoritative.");
        // ClosedXML does not reliably invalidate dependency caches on reopened files.
        // Simulate Excel automatic calculation explicitly; assert the actual results unchanged.
        sheet.Cell("D6").Value = 6;
        reopened.RecalculateAllFormulas();
        Require(sheet.Cell("F6").GetDouble() == 60 && sheet.Cell("F9").GetDouble() == 100,
            "Editing estimate quantity recalculates amount and material total.");
        Require(sheet.Cell("I6").GetDouble() == 5 && sheet.Cell("K6").GetDouble() == 1,
            "Changing estimate quantity recalculates remaining quantity.");
        sheet.Cell("D6").Value = 5;
        sheet.Cell("H6").Value = 2;
        reopened.RecalculateAllFormulas();
        Require(sheet.Cell("I6").GetDouble() == 7 && sheet.Cell("K6").GetDouble() == -2,
            "Additional act quantity recalculates completion and preserves a negative remainder.");
        sheet.Cell("H6").Clear(XLClearOptions.Contents);
        reopened.RecalculateAllFormulas();
        Require(sheet.Cell("I6").GetDouble() == 5 && sheet.Cell("K6").GetDouble() == 0,
            "Blank act quantities count as zero.");
        sheet.Cell("G10").Value = 10;
        reopened.RecalculateAllFormulas();
        Require(sheet.Cell("J10").GetDouble() == 10 && sheet.Cell("L10").GetDouble() == -10,
            "SMR totals and remaining balance recalculate.");
        sheet.Cell("G10").Value = 0;
        reopened.RecalculateAllFormulas();
        using (var empty = KsProgressWorkbook.Create(
                   new GmcSmeta.Core.Db.SqlServerActs.SummaryData(Array.Empty<GmcSmeta.Core.Db.SqlServerActs.ActInfo>(),
                       Array.Empty<(GmcSmeta.Core.Db.SqlServerActs.SummarySystem, bool)>(),
                       Array.Empty<GmcSmeta.Core.Db.SqlServerActs.SummaryRow>()),
                   totals, Array.Empty<GmcSmeta.Core.Db.SqlServerActs.ActInfo>(), "Пустая", new DateTime(2026, 11, 28)))
        {
            var emptySheet = empty.Worksheet(1);
            foreach (var address in new[] { "F5", "H5", "J5", "H6", "J6" })
                Require(emptySheet.Cell(address).HasFormula && emptySheet.Cell(address).GetDouble() == 0,
                    "Empty report formulas must not reference themselves: " + address);
        }
        var noActs = Array.Empty<GmcSmeta.Core.Db.SqlServerActs.ActInfo>();
        var unstarted = positions[0] with { Done = 0m, DoneSum = 0m, Left = 5m, LeftSum = 50m,
            PerAct = new Dictionary<long, decimal>() };
        using (var noActBook = KsProgressWorkbook.Create(
                   new GmcSmeta.Core.Db.SqlServerActs.SummaryData(noActs, systems, new[] { unstarted }),
                   totals, noActs, "Без КС", new DateTime(2026, 11, 28)))
        {
            var ws = noActBook.Worksheet(1);
            Require(ws.Cell("G6").HasFormula && ws.Cell("G6").GetDouble() == 0 &&
                ws.Cell("I6").HasFormula && ws.Cell("I6").GetDouble() == 5,
                "No-act report must have zero completed quantity and full remaining quantity.");
        }
        var nestedSystems = new List<(GmcSmeta.Core.Db.SqlServerActs.SummarySystem System, bool SectionHeader)>
        {
            (new(1, "Родитель", false), true),
            (new(2, "Подсистема", true, 1), false),
            (new(1, "Родитель", false), false)
        };
        var nestedPositions = new[] { positions[0], positions[1] with { SystemId = 2 } };
        var nested = new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, nestedSystems, nestedPositions);
        using (var nestedBook = KsProgressWorkbook.Create(nested, totals, acts, "Вложенные системы", new DateTime(2026, 11, 28)))
        {
            using var nestedBytes = new System.IO.MemoryStream();
            KsProgressExcelVerification.SaveAndVerify(nestedBook, nestedBytes, nested, totals, acts, CancellationToken.None);
            Require(nestedBook.Worksheet(1).Cell("F10").GetDouble() == 90,
                "Parent heading never duplicates its own positions or sums.");
        }
        // Act price may differ from the current estimate price; do not reconstruct paid money
        // from quantity times today's price. Include signed/draft and fractional amounts.
        var historicalActs = new[] { acts[0] with { Smr = 12.34m }, acts[1] with { Smr = 5.67m } };
        var historicalRow = positions[0] with { QtyByKp = 6m, DoneSum = 43.21m, Left = 1m, LeftSum = 10m };
        using (var history = KsProgressWorkbook.Create(
                   new GmcSmeta.Core.Db.SqlServerActs.SummaryData(historicalActs, systems, new[] { historicalRow }),
                   totals with { Smr = 25m }, historicalActs, "Разные цены", new DateTime(2026, 11, 28)))
        {
            using var historyBytes = new System.IO.MemoryStream();
            KsProgressExcelVerification.SaveAndVerify(history, historyBytes,
                new GmcSmeta.Core.Db.SqlServerActs.SummaryData(historicalActs, systems, new[] { historicalRow }),
                totals with { Smr = 25m }, historicalActs, CancellationToken.None);
            historyBytes.Position = 0;
            using var savedHistory = new XLWorkbook(historyBytes);
            var ws = savedHistory.Worksheet(1);
            Require(ws.Cell("F8").HasFormula && ws.Cell("J8").HasFormula && ws.Cell("L8").HasFormula &&
                Math.Abs(ws.Cell("F8").GetDouble() - 60) < 0.000001 &&
                Math.Abs(ws.Cell("J8").GetDouble() - 43.21) < 0.000001 &&
                Math.Abs(ws.Cell("L8").GetDouble() - 10) < 0.000001,
                "Material totals preserve the application's historical act and remainder amounts.");
            Require(Math.Abs(ws.Cell("J9").GetDouble() - 18.01) < 0.000001 &&
                Math.Abs(ws.Cell("L9").GetDouble() - 6.99) < 0.000001 &&
                ws.Cell("G10").GetDouble() == 50 && ws.Cell("H10").GetDouble() == 20,
                "SMR and gross act amounts retain the snapshot's financial semantics.");
        }
        var longName = string.Join(" ", Enumerable.Repeat("Вентилятор центробежный канальный с шумоглушителем", 8));
        var manyRows = Enumerable.Range(1, 220).Select(i =>
            new GmcSmeta.Core.Db.SqlServerActs.SummaryRow(i, 1, i.ToString(), i == 220 ? longName : "Позиция", "компл",
                1234.125m, i == 220 ? 123456789012.34m : 10m, 1m, 10m, 1233.125m, 12331.25m, 4m,
                new Dictionary<long, decimal> { [101] = 1m })).ToArray();
        using (var layoutBook = KsProgressWorkbook.Create(
                   new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, systems, manyRows),
                   totals, acts, new string('Д', 300), new DateTime(2026, 11, 28)))
        {
            using var layoutBytes = new System.IO.MemoryStream();
            layoutBook.SaveAs(layoutBytes);
            layoutBytes.Position = 0;
            using var savedLayout = new XLWorkbook(layoutBytes);
            var layout = savedLayout.Worksheet(1);
            Require(layout.Column(1).Width == 6 && layout.Column(2).Width == 50,
                "Long report title and names must not expand the table.");
            Require(layout.Cell("B225").GetString() == longName && layout.Row(225).Height > 60,
                "Long name is intact and has enough wrapped lines.");
            Require(layout.Column(5).Width > sheet.Column(5).Width && layout.Column(5).Width <= 28,
                "Large money values beyond row 200 affect numeric column width.");
            Require(layout.Cell("E225").GetDouble() == 123456789012.34 &&
                layout.SheetView.SplitRow == 4 && layout.SheetView.SplitColumn == 2,
                "Layout preserves numbers and frozen panes.");
        }
        foreach (var address in new[] { "D6", "G6", "I6", "K6", "M6" })
            Require(sheet.Cell(address).Style.NumberFormat.Format == "#,##0",
                "Whole quantities must not have a trailing decimal separator: " + address);
        const string rubles = "#,##0.00 \"₽\"";
        foreach (var address in new[] { "E6", "F6", "J6", "L6", "F9", "J9", "L9",
                     "F10", "G10", "H10", "J10", "L10", "G11", "H11" })
            Require(sheet.Cell(address).Style.NumberFormat.Format == rubles &&
                sheet.Cell(address).DataType == XLDataType.Number,
                "Money is numeric, with ruble sign and two decimals: " + address);
        foreach (var address in new[] { "D6", "G6", "I6", "K6", "M6", "H7" })
            Require(!sheet.Cell(address).Style.NumberFormat.Format.Contains("₽"),
                "Quantity must not be formatted as money: " + address);
        var fractional = new GmcSmeta.Core.Db.SqlServerActs.SummaryRow(3, 1, "3", "Дробные", "м2",
            43.804m, 10m, 37.357m, 383.57m, 6.447m, 64.47m, 0.0001m,
            new Dictionary<long, decimal> { [101] = 38.357m, [102] = -1m });
        using (var fractionalBook = KsProgressWorkbook.Create(
                   new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, systems, new[] { fractional }),
                   totals, acts, "Дробные", new DateTime(2026, 11, 28)))
        {
            using var fractionalBytes = new System.IO.MemoryStream();
            KsProgressExcelVerification.SaveAndVerify(fractionalBook, fractionalBytes,
                new GmcSmeta.Core.Db.SqlServerActs.SummaryData(acts, systems, new[] { fractional }),
                totals, acts, CancellationToken.None);
            fractionalBytes.Position = 0;
            using var savedFractions = new XLWorkbook(fractionalBytes);
            var fractions = savedFractions.Worksheet(1);
            foreach (var address in new[] { "D6", "G6", "I6", "K6" })
                Require(fractions.Cell(address).Style.NumberFormat.Format == "#,##0.######",
                    "Fractional quantity precision retained: " + address);
            Require(fractions.Cell("D6").GetDouble() == 43.804 &&
                fractions.Cell("G6").GetDouble() == 38.357 &&
                Math.Abs(fractions.Cell("I6").GetDouble() - 37.357) < 0.000001 &&
                Math.Abs(fractions.Cell("K6").GetDouble() - 6.447) < 0.000001,
                "Fractional quantities remain numeric and unchanged.");
            Require(fractions.Cell("H6").Style.NumberFormat.Format == "#,##0" &&
                fractions.Cell("M6").Style.NumberFormat.Format == "#,##0.######" &&
                fractions.Cell("M6").GetDouble() == 0.0001, "Negative integers and sub-thousandth quantities preserve displayed precision.");
        }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            using var cancelled = KsProgressWorkbook.Create(summary, totals, acts, "", DateTime.Today, cancellation.Token);
            throw new Exception("Cancelled export must not create workbook.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("KS progress workbook totals, sparse cells, captured date and cancellation OK.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
