using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class SummaryRoundTripExportChecks
{
    internal static void Run()
    {
        var material = new CostSummaryRow(7, 8, "=Материал", "шт", 2m, "=Поставщик",
            13.01m, 20m, 0m, 6.01m, false, false, true, false,
            5m, 10m, null, 3.005m, true, 4m, true, false, FactPrice: 5m);
        var summary = new CostSummaryData([(8L, "П1", false)], [material],
            [("Транспорт", 0m, 30m, "trans"), ("Монтаж", 2m, 0m, "works")], [], 6m);
        var snapshot = new SummaryRoundTripExport.Snapshot(new(12, 4, "2026-11-29T00:00:00"),
            "КП", summary, null, 30m);
        var scoped=new SummaryRoundTripPlan.Snapshot(new(snapshot.Identity,snapshot.Title,false,false,false,false,false,
            snapshot.TransportCost,snapshot.TransportAmount),summary,new Dictionary<long,SummaryRoundTripPlan.Dependencies>{{7,new(false,true)}},"");
        using(var export=SummaryScopedRoundTripWorkbook.Create(scoped,"owner-A",default))
        {
            using var tmp=new System.IO.MemoryStream();export.SaveAs(tmp);tmp.Position=0;
            using var physical=new XLWorkbook(tmp);
            Require(SummaryScopedRoundTripWorkbook.Read(physical,scoped,"owner-A",default).Edits.Count==0,"Physical unchanged scoped XLSX");
            var tab=physical.Worksheet(SummaryRoundTrip.Sheet);
            tab.Cell("B5").Value="Изделие";tab.Cell("D5").Value=3d;tab.Cell("H5").Value=21d;
            tab.Cell("E5").Value="Поставка";
            var scopedEdits=SummaryScopedRoundTripWorkbook.Read(physical,scoped,"owner-A",default).Edits;
            Require(scopedEdits.Select(e=>e.Field).ToHashSet().SetEquals(new[]{"name","qty","price","supplier"}) &&
                scopedEdits.All(e=>e.PositionId==7 && e.SystemId==8),"All candidate changes must stay together.");
            void Reject(string stamp)
            {
                try{_=SummaryScopedRoundTripWorkbook.Read(physical,scoped,stamp,default);}
                catch(System.IO.InvalidDataException){return;}
                throw new Exception("Stale, tampered or foreign workbook accepted.");
            }
            Reject("owner-B");
            tab.Cell("E5").FormulaA1="1+1";Reject("owner-A");tab.Cell("E5").Value="Поставка";
            tab.Cell("G5").Value=16d;Reject("owner-A");tab.Cell("G5").Value=5d;
            physical.Worksheet(SummaryRoundTrip.Meta).Cell("C3").Value="{}";Reject("owner-A");
            Require(physical.Worksheet(SummaryRoundTrip.Meta).Cell("A1").GetString()==SummaryScopedRoundTripWorkbook.Format,
                "Legacy marker must not escape scoped parsing.");
        }
        using(var formulas=SummaryScopedRoundTripWorkbook.Create(scoped,"owner-A",default))
        {
            // Simulate an Excel-saved calculated cell; only this test creates
            // the stored result. The application reader never evaluates it.
            formulas.Worksheet(SummaryRoundTrip.Sheet).Cell("D5").FormulaA1="2+3";
            using var saved=new System.IO.MemoryStream();
            formulas.SaveAs(saved,new SaveOptions{EvaluateFormulasBeforeSaving=true});saved.Position=0;
            using var imported=new XLWorkbook(saved);
            var proposed=SummaryScopedRoundTripWorkbook.Read(imported,scoped,"owner-A",default).Edits;
            Require(proposed is [{Field:"qty",New:5m}],"Cached numeric formula must be imported only as the saved literal.");
        }
        using var book = SummaryRoundTripExport.Create(snapshot);
        using var bytes = new System.IO.MemoryStream();
        book.SaveAs(bytes);
        bytes.Position = 0;
        using var reopened = new XLWorkbook(bytes);
        var ws = reopened.Worksheet(SummaryRoundTrip.Sheet);
        var meta = reopened.Worksheet(SummaryRoundTrip.Meta);
        Require(meta.Visibility == XLWorksheetVisibility.VeryHidden, "Metadata not hidden.");
        Require(meta.Cell("A1").GetString() == SummaryRoundTrip.CompactFormat, "Compact format marker.");
        Require(ws.Range("F2:K2").IsMerged() && ws.Range("L2:Q2").IsMerged() &&
            ws.Range("R2:T2").IsMerged(), "Material, work and total header bands.");
        Require(ws.Cell("F3").GetString() == "Мат. план\n₽/ед." &&
            ws.Cell("T3").GetString() == "Общая маржа\n₽", "Compact captions.");
        Require(ws.Cell("F3").Style.Fill.BackgroundColor == ws.Cell("L3").Style.Fill.BackgroundColor &&
            ws.Cell("L3").Style.Fill.BackgroundColor == ws.Cell("T3").Style.Fill.BackgroundColor,
            "Header uses one neutral palette.");
        Require(ws.Cell("F5").Style.Fill.BackgroundColor == XLColor.FromHtml("#F2F4F6") &&
            ws.Cell("G5").Style.Fill.BackgroundColor == XLColor.White,
            "Editable input and calculated values are subtly distinguished.");
        using (var legacy = SummaryRoundTripExport.Create(snapshot))
        {
            legacy.Worksheet(SummaryRoundTrip.Meta).Cell("A1").Value = SummaryRoundTrip.Format;
            var oldSheet = legacy.Worksheet(SummaryRoundTrip.Sheet);
            for (int c = 1; c <= SummaryRoundTrip.Headers.Count; c++)
                oldSheet.Cell(SummaryRoundTrip.HeaderRow, c).Value = SummaryRoundTrip.Headers[c - 1];
            Require(SummaryRoundTripWorkbook.Read(legacy).Edits.Count == 0, "Legacy headers remain importable.");
        }
        Require(ws.Cell("B5").GetString() == "=Материал" && !ws.Cell("B5").HasFormula, "Name not literal.");
        Require(ws.Cell("E5").GetString() == "=Поставщик" && !ws.Cell("E5").HasFormula, "Supplier not literal.");
        Require(ws.Cell("F5").GetDouble() == 4 && ws.Cell("G5").GetDouble() == 5, "Plan and fact mixed.");
        Require(ws.Cell("AB5").GetDouble() == 13.01 && ws.Cell("AF5").GetDouble() == 6.01,
            "Exact untouched totals lost.");
        Require(ws.Cell("J5").FormulaA1 == SummaryRoundTrip.ClientTotalFormula("price", 5) &&
            ws.Cell("O5").FormulaA1 == SummaryRoundTrip.PreservedWorkSellFormula(5), "Client total formula.");
        Require(SummaryRoundTripWorkbook.Read(reopened).Edits.Count == 0, "Untouched workbook contains edits.");
        ws.Cell("E5").Value = "Новый";
        ws.Cell("O5").Value = 8d;
        var edits = SummaryRoundTripWorkbook.Read(reopened).Edits;
        Require(edits.Count == 2 && edits.Any(e => e.Field == "supplier" && Equals(e.New, "Новый")) &&
            edits.Any(e => e.Field == "work_sell" && Equals(e.New, 4m) && e.QuantityBasis == 2m),
            "Edited workbook cannot return typed changes.");
        // Raw persisted values can exceed the normal six-decimal display projection.
        // An untouched export still represents the original financial sums.
        var precise = snapshot with { TransportAmount = 30.000000123m,
            Summary = summary with { Rows = [material with { Qty = 2.000000123m, UPrice = 10.000000321m }] } };
        using (var rawBook = SummaryRoundTripExport.Create(precise))
        {
            var rawSheet = rawBook.Worksheet(SummaryRoundTrip.Sheet);
            Require(rawSheet.Cell("D5").GetDouble() == (double)2.000000123m, "Raw quantity lost.");
            Require(rawSheet.Cell("H6").GetDouble() == (double)30.000000123m &&
                rawSheet.Cell("Z6").GetDouble() == 30d, "Raw transport or original amount lost.");
            Require(SummaryRoundTripWorkbook.Read(rawBook).Edits.Count == 0, "Precise untouched workbook contains edits.");
        }
        using (var calculation = SummaryRoundTripExport.Create(snapshot, calculationOnly: true))
        {
            using var calculationBytes = new System.IO.MemoryStream();
            calculation.SaveAs(calculationBytes);
            calculationBytes.Position = 0;
            using var actual = new XLWorkbook(calculationBytes);
            var sheet = actual.Worksheet(SummaryRoundTrip.Sheet);
            Require(!actual.Worksheets.TryGetWorksheet(SummaryRoundTrip.Meta, out _) && sheet.Cell("U5").IsEmpty(),
                "Calculation download contains hidden import identity.");
            Require(sheet.Cell("J5").FormulaA1 == ws.Cell("J5").FormulaA1 &&
                sheet.Cell("AB5").GetDouble() == 13.01, "Calculation lost formulas or exact totals.");
            try
            {
                _ = SummaryRoundTripWorkbook.Read(actual);
                throw new Exception("Calculation-only download must not be importable.");
            }
            catch (System.IO.InvalidDataException) { }
        }
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            using var unused = SummaryRoundTripExport.Create(snapshot, cancelled.Token);
            throw new Exception("Cancelled export must not create workbook.");
        }
        catch (OperationCanceledException) { }
        try
        {
            using var unused = SummaryRoundTripExport.Create(snapshot with { TransportAmount = 31m });
            throw new Exception("Mismatched snapshot accepted.");
        }
        catch (System.IO.InvalidDataException) { }
        Console.WriteLine("Editable summary workbook identity, original values and changed fields OK.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
