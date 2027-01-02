using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.IO;
using System.Reflection;
using System.Windows.Threading;

internal static class SummaryRoundTripExportChecks
{
    internal static void Run()
    {
        bool staleCalculation=Environment.GetEnvironmentVariable("GMC_686_STALE_CALC_EXPORT")=="1";
        if(staleCalculation && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")) ||
            GmcSmeta.Core.Isolation.IsolatedProfile.Active))
            throw new InvalidOperationException("686 requires isolated test process without SQL/demo profile.");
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
            if(staleCalculation) CheckWholeCalculation(actual,snapshot);
            try
            {
                _ = SummaryRoundTripWorkbook.Read(actual);
                throw new Exception("Calculation-only download must not be importable.");
            }
            catch (System.IO.InvalidDataException) { }
        }
        if(staleCalculation) CheckStaleCalculationSave(snapshot);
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

    private static void CheckWholeCalculation(XLWorkbook reopened,SummaryRoundTripExport.Snapshot snapshot)
    {
        var sheet=reopened.Worksheet(SummaryRoundTrip.Sheet);
        string SumWhole(string column)=>string.Join("+",new[]{"system","extra","transport"}
            .Select(kind=>$"SUMIF($U$4:$U$7,\"{kind}\",{column}4:{column}7)"));
        Require(sheet.Cell("U4").GetString()=="system" && sheet.Cell("U5").IsEmpty() &&
            sheet.Cell("U6").GetString()=="transport" && sheet.Cell("U7").GetString()=="extra" &&
            sheet.Cell("U8").GetString()=="total" && sheet.Cell("U9").GetString()=="contract_smr" &&
            sheet.Cell("J4").FormulaA1=="SUM(J5:J5)" && sheet.Cell("R8").FormulaA1==SumWhole("R") &&
            sheet.Cell("S8").FormulaA1==SumWhole("S"),
            "686 calculation section and grand formula must include each system/transport/work article once, not the physical child again.");
        // Evaluate the physical saved workbook as reopened without changing any input.
        reopened.RecalculateAllFormulas();
        bool Amount(string address,decimal expected)=>Math.Abs(sheet.Cell(address).GetDouble()-(double)expected)<1e-9;
        var source=snapshot.Summary;
        var cost=source.Rows.Sum(r=>r.MCost+r.WCost)+source.Extra.Sum(e=>e.Cost);
        var sale=source.Rows.Sum(r=>r.MSell+r.WSell)+source.Extra.Sum(e=>e.Sell);
        // The workbook's position/article sale is not the document SMR policy.
        // This fixture deliberately has 6.01 position work vs 6.00 contract SMR.
        Require(cost==15.01m && sale==56.01m && source.TotalCost==cost && source.Amounts.PositionSell==sale &&
            source.TotalSell==56m && source.SmrContract==6m &&
            Amount("J4",20m) && Amount("R4",13.01m) && Amount("S4",26.01m) &&
            Amount("R6",0m) && Amount("S6",30m) && Amount("R7",2m) && Amount("S7",0m) &&
            Amount("R8",cost) && Amount("S8",sale) && Amount("O9",source.SmrContract),
            "686 saved calculation must preserve whole position/article totals 15.01/56.01 and separate contract SMR 6.00.");
        Console.WriteLine("PASS 686 reopened calculation totals: section 13.01/26.01, transport 0/30, work article 2/0, grand 15.01/56.01, separate contract SMR 6.00.");
    }

    // Execute the same actual staged-file SaveAsync used by calculation-only
    // Summary export, but after its dialog boundary with our private destination.
    // Never invoke a success path (it would open an external workbook viewer).
    private static void CheckStaleCalculationSave(SummaryRoundTripExport.Snapshot snapshot)
    {
        var folder=Directory.CreateTempSubdirectory("gmc-686-calculation-export-");
        var destination=Path.Combine(folder.FullName,"owned-previous.xlsx");
        var dispatcher=Dispatcher.CurrentDispatcher;
        var previous=SynchronizationContext.Current;
        var dispatcherThread=Environment.CurrentManagedThreadId;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var freshness=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? save=null;
        int ownerRevision=11, capturedRevision=ownerRevision, renders=0, freshCalls=0, renderThread=0, rendered=0;
        var checks=new List<(bool Owner,bool Stage,int Thread)>();
        try
        {
            using(var old=new XLWorkbook())
            {
                old.AddWorksheet("Previous").Cell("A1").Value="original owned synthetic workbook";
                old.SaveAs(destination);
            }
            var oldBytes=File.ReadAllBytes(destination);
            string[] Stages()=>Directory.GetFiles(folder.FullName,".gmc-export-*.xlsx");
            bool Current()
            {
                bool owner=Volatile.Read(ref ownerRevision)==capturedRevision;
                // The normal callback is only reached after Stage closed its
                // stream. An unexpected render/stage failure must not pop a UI
                // error dialog; the held-freshness witness below still fails.
                bool stage=Volatile.Read(ref rendered)==1 && Stages().Length==1;
                checks.Add((owner,stage,Environment.CurrentManagedThreadId));
                return owner && stage;
            }
            Task RequireFresh(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                freshCalls++;
                entered.TrySetResult(Environment.CurrentManagedThreadId==dispatcherThread);
                return freshness.Task; // deterministic synthetic authoritative proof; never open SQL
            }
            void Render(Stream stream)
            {
                Interlocked.Increment(ref renders);renderThread=Environment.CurrentManagedThreadId;
                using var calculation=SummaryRoundTripExport.Create(snapshot,calculationOnly:true);
                calculation.SaveAs(stream);stream.Flush();stream.Position=0;
                using var reopened=new XLWorkbook(stream);
                if(reopened.Worksheets.Count!=1 || reopened.Worksheets.TryGetWorksheet(SummaryRoundTrip.Meta,out _))
                    throw new InvalidDataException("686 staged calculation XLSX must not contain import metadata.");
                Volatile.Write(ref rendered,1);
            }
            var method=typeof(ContractDocumentSave).GetMethod("SaveAsync",BindingFlags.NonPublic|BindingFlags.Static)!
                ??throw new InvalidOperationException("686 exact shared save entry point missing.");
            save=(Task<bool>)method.Invoke(null,[null,destination,".xlsx",(Action<Stream>)Render,CancellationToken.None,
                (Func<bool>)Current,(Func<CancellationToken,Task>)RequireFresh])!;
            Program.PumpUntil(()=>entered.Task.IsCompleted || save.IsCompleted,"686 real staged export reaches held freshness");
            Require(entered.Task.IsCompletedSuccessfully && entered.Task.Result && !save.IsCompleted &&
                renders==1 && renderThread!=dispatcherThread && freshCalls==1 && checks.SequenceEqual([(true,true,dispatcherThread)]),
                "686 actual exporter did not stage once and hold authoritative freshness on its owning dispatcher.");
            Require(File.ReadAllBytes(destination).SequenceEqual(oldBytes),"686 staged calculation overwrote old bytes before freshness.");
            var stagePath=Stages().Single();
            using(var stage=new XLWorkbook(stagePath))
            {
                var sheet=stage.Worksheet(SummaryRoundTrip.Sheet);
                Require(!stage.Worksheets.TryGetWorksheet(SummaryRoundTrip.Meta,out _) && sheet.Cell("U5").IsEmpty() &&
                    sheet.Cell("J5").FormulaA1==SummaryRoundTrip.ClientTotalFormula("price",5) && sheet.Cell("AB5").GetDouble()==13.01,
                    "686 actual staged workbook differs from the calculation-only XLSX proof.");
                CheckWholeCalculation(stage,snapshot);
            }
            Interlocked.Increment(ref ownerRevision); // document/visit captured by the caller is now stale
            freshness.SetResult(true); // the held read itself succeeded; it cannot re-authorize the old owner
            Program.PumpUntil(()=>save.IsCompleted,"686 obsolete owner after freshness cannot publish");
            Require(!save.GetAwaiter().GetResult() && renders==1 && freshCalls==1 &&
                checks.SequenceEqual([(true,true,dispatcherThread),(false,true,dispatcherThread)]) &&
                File.ReadAllBytes(destination).SequenceEqual(oldBytes) && Stages().Length==0 &&
                Directory.EnumerateFileSystemEntries(folder.FullName).SequenceEqual([destination]),
                "686 changed owner must reject after freshness, preserve exact prior bytes, and dispose its staged XLSX.");
            Console.WriteLine("PASS 686 calculation-only actual SaveAsync: held freshness success + stale captured owner, prior XLSX bytes exact, no staged file left (no SQL/dialog/viewer).");
        }
        finally
        {
            // Never strand a worker if an assertion fails before release, and
            // never delete outside the exact uniquely owned synthetic folder.
            Interlocked.Increment(ref ownerRevision);
            freshness.TrySetResult(true);
            try
            {
                if(save is not null && !save.IsCompleted)
                    Program.PumpUntil(()=>save.IsCompleted,"686 release failed fixture save");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                File.Delete(destination);
                // Any remnant is a failure already reported above, not a way
                // to make the actual publication cleanup assertion pass.
                foreach(var path in Directory.GetFiles(folder.FullName,".gmc-export-*.xlsx")) File.Delete(path);
                Directory.Delete(folder.FullName,recursive:false);
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
