using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static class SummaryPriceExchangeChecks
{
    internal static void Run()
    {
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch,7,5,19);
        var owner = new SqlSectionIdentity(1,9,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var cells = new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity e,long id,string f,object? v) => cells[new(e,id,f)] = SqlWriteValue.From(v);
        Set(SqlWriteEntity.Contract,1,"object_id",9L); Set(SqlWriteEntity.Contract,1,"kind","kp");
        Set(SqlWriteEntity.Contract,1,"stage_of",null); Set(SqlWriteEntity.Contract,1,"locked",false);
        Set(SqlWriteEntity.Contract,1,"form",""); Set(SqlWriteEntity.Object,9,"archived",false);
        Set(SqlWriteEntity.System,2,"contract_id",1L); Set(SqlWriteEntity.System,2,"name","Раздел");
        CostSummaryRow Make(long id,double? price)
        {
            void P(string f,object? v) => Set(SqlWriteEntity.Position,id,f,v);
            P("system_id",2L); P("name","Материал " + id); P("unit","м");
            P("parent_id",null); P("stage_src",null); P("out_of_kp",false); P("price",price);
            P("formulas"," { \"purchase_price\": \"=3*4\" } ");
            return new(id,2,"Материал " + id,"м",1m,"",0,0,0,0,false,false,false,false,
                null,(decimal)(price ?? 0),null,null,false,null,false,false);
        }
        var a = Make(10,12.5); var b = Make(11,null); var formula = Make(12,2);
        Set(SqlWriteEntity.Position,12,"formulas","{\"price\":\"=2\"}");
        var summary = new CostSummaryData([(2L,"Раздел",false)],[a,b,formula],[],[],0);
        var original = new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),owner,new(1,cells));
        SqlSummaryPriceExchange.Source? Capture(SqlFinancialGraphOriginal o,CostSummaryData d) =>
            SqlSummaryPriceExchange.Capture(o,d,cursor,"server","db");
        var source = Capture(original,summary) ?? throw new Exception("Missing basis.");
        Require(source.Rows.Length == 2 && Capture(original with { Identity=owner with { Locked=true } },summary) is null &&
            Capture(original,summary with { Rows=[a,a] }) is null,"Unproved owner/membership");
        using var book = SummaryPriceExchangeWorkbook.Create(source);
        using var bytes = new MemoryStream(); book.SaveAs(bytes); bytes.Position = 0;
        using var opened = new XLWorkbook(bytes);
        var ws = opened.Worksheet(1);
        Require(SummaryPriceExchangeWorkbook.Changes(opened,source).Count == 0,"Untouched prices changed");
        ws.Cell("F3").Value = 15.75; ws.Cell("F4").Value = "0,00";
        var changes = SummaryPriceExchangeWorkbook.Changes(opened,source);
        Require(changes.Count == 2 && changes[10] == "15.75" && changes[11] == "0","Null/zero or distinct values lost");
        var path = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            opened.SaveAs(path);
            var fromFile = SummaryPriceExchangeWorkbook.Read(path,source);
            Require(fromFile.Count == 2 && fromFile[11] == "0","Physical XLSX import");
        }
        finally { File.Delete(path); }
        var preview = SummaryPriceExchangeWorkbook.Preview(source,changes);
        Require(preview.ApplicableCount == 2 && preview.Changes[0].Edit.Old is 12.5m && preview.Changes[1].Edit.Old is null,"Preview originals");
        void Reject(SqlSummaryPriceExchange.Source s)
        {
            try { SummaryPriceExchangeWorkbook.Changes(opened,s); } catch (InvalidDataException) { return; }
            throw new Exception("Invalid workbook admitted");
        }
        Reject(source with { Owner="other" }); Reject(source with { Form="other" }); Reject(source with { Graph="stale" });
        ws.Cell("A4").Value = ws.Cell("A3").GetString(); Reject(source); ws.Cell("A4").Value = "P:11";
        ws.Cell("E4").Value = "0"; Reject(source); ws.Cell("E4").Value = "нет цены";
        ws.Cell("F4").FormulaA1 = "2+2"; Reject(source); ws.Cell("F4").Value = 0d;
        ws.Cell("H4").Value = "qty"; Reject(source); ws.Cell("H4").Clear();
        ws.Cell("A1").Value = "legacy"; Reject(source);
        var session = Guid.NewGuid();
        var cmd = SqlFinancialGraphCommand.CreateCells(original,"price",changes,Guid.NewGuid(),session);
        var receipt = new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var confirmed = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        static void NoHistory(Action f)
        {
            try { f(); } catch (InvalidOperationException) { return; }
            throw new Exception("Unconfirmed or foreign history admitted");
        }
        NoHistory(() => cmd.CreateInverse(Guid.NewGuid(),confirmed,Guid.NewGuid()));
        NoHistory(() => cmd.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Require(cmd.MatchesReadback(original with { Graph=cmd.ExpectedGraph }) && !cmd.MatchesReadback(original) &&
            cmd.Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11 &&
                c.Target.Field is "price" or "formulas") &&
            SqlLinkedFinancialGraph.Same(original.Graph,cmd.CreateInverse(session,confirmed,Guid.NewGuid()).ExpectedGraph),
            "Native readback / one own receipt / exact Undo");
        CheckPendingSale(summary,cmd);
        SummaryContractPreviewPublicationChecks.Run();
        var companyOriginal=original with
        {
            Identity=owner with {CompanyId=8}, IndependentCompanyQuantities=new HashSet<long>{10,11,12}
        };
        var companyData=summary with {Origin=new(1,"server","db","fixture",false),
            Rows=summary.Rows.Select(r=>r with {ProcurementIdentityKnown=true}).ToArray()};
        var companySale=Capture(companyOriginal,companyData)??throw new Exception("Missing company sale basis.");
        Require(companySale.CompanySaleBasis==companyOriginal && companySale.Rows.Select(r=>r.Id).SequenceEqual(new long[]{10,11}),
            "Native company standalone rows or formula exclusion changed.");
        using var companyBook=SummaryPriceExchangeWorkbook.Create(companySale);
        Require(SummaryPriceExchangeWorkbook.Changes(companyBook,companySale).Count==0,"Company workbook changed untouched rows.");
        companyBook.Worksheet(1).Cell("F3").Value=15.75;
        companyBook.Worksheet(1).Cell("F4").Value="0,00";
        var companyPath=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            companyBook.SaveAs(companyPath);
            var companyPrices=SummaryPriceExchangeWorkbook.Read(companyPath,companySale);
            var companyCommand=SqlFinancialGraphCommand.CreateSummaryCompanySaleExchange(companySale,companyPrices,Guid.NewGuid(),session);
            var companyReceipt=new SqlWriteReceipt(companyCommand.Intent,companyCommand.Intent.Changes
                .Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            Require(companyPrices.Count==2 && companyPrices[11]=="0" &&
                companyCommand.ExpectedGraph.Cells[new(SqlWriteEntity.Position,10,"formulas")]
                    .Equals(companyOriginal.Graph.Cells[new(SqlWriteEntity.Position,10,"formulas")]) &&
                SqlLinkedFinancialGraph.Same(companyOriginal.Graph,companyCommand.CreateInverse(session,
                    new(SqlWriteExecutionState.ConfirmedApplied,companyReceipt),Guid.NewGuid()).ExpectedGraph),
                "Company physical workbook lost originals or own inverse.");
            try { SummaryPriceExchangeWorkbook.Read(companyPath,source); throw new Exception("Company workbook accepted by ordinary owner."); }
            catch (InvalidDataException) { }
        }
        finally { File.Delete(companyPath); }

        // A separate physical workbook, one atomic PLAN batch (including a native NULL -> 0),
        // preserved neighboring formulas, exact present/absent procurement, one receipt and guarded Undo.
        var planCells=new Dictionary<SqlWriteTarget,SqlWriteValue>(cells);
        void PlanCell(long id,string field,object? v)=>planCells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(v);
        foreach (var row in summary.Rows)
        {
            PlanCell(row.Id,"purchase_price",row.Id==10?1.25d:null); PlanCell(row.Id,"qty",2d);
            PlanCell(row.Id,"formulas",row.Id==12?"{\"purchase_price\":\"=3+4\"}":"{\"price\":\"=3+4\"}");
        }
        var planOriginal=original with {Graph=new(1,planCells)};
        var planData=summary with {Origin=new(1,"server","db","fixture",false),
            Rows=summary.Rows.Select(r=>r with {Qty=2m,Plan=r.Id==10?1.25m:null,UCost=r.Id==10?1.25m:null,
                MCost=r.Id==10?2.50m:0m,ProcurementIdentityKnown=true,NativeProcurementId=r.Id==10?91L:null}).ToArray()};
        var mixedCells=planCells.ToDictionary(c=>c.Key,c=>c.Value);
        foreach(var id in new long[]{10,11})
            mixedCells[new(SqlWriteEntity.Position,id,"formulas")]=SqlWriteValue.From(" { \"qty\": \"=2\" } ");
        var mixedOriginal=planOriginal with {Graph=new(1,mixedCells)};
        var mixedData=planData with {Rows=planData.Rows.Select(r=>r with {NativeProcurementId=null}).ToArray()};
        var mixedNumbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        using(var witness=new System.Data.DataTable())
        {
            foreach(var (name,type) in new (string,Type)[]{("epoch",typeof(Guid)),("system",typeof(long)),("object",typeof(long)),
                ("name",typeof(string)),("unit",typeof(string)),("catalog",typeof(long)),("note",typeof(string)),
                ("contract",typeof(string)),("section",typeof(string)),("form",typeof(string))}) witness.Columns.Add(name,type);
            foreach(var row in mixedData.Rows)
            {
                witness.Rows.Clear();
                witness.Rows.Add(epoch,2L,9L,row.Name,row.Unit,DBNull.Value,DBNull.Value,"КП","Раздел","");
                using var nr=witness.CreateDataReader(); nr.Read();
                var identity=new SqlNoteWriteBaseline(nr,1,row.Id,schema32Fixture:true);
                var map=mixedCells[new(SqlWriteEntity.Position,row.Id,"formulas")];
                foreach(var (field,column) in new[]{(SqlPositionNumericField.SalePrice,"price"),(SqlPositionNumericField.PurchasePrice,"purchase_price")})
                    mixedNumbers[(row.Id,column)]=new(identity,field,mixedCells[new(SqlWriteEntity.Position,row.Id,column)],
                        SqlFormulaKeyEvidence.Read(map,column));
            }
        }
        var mixedOffers=SqlSummaryPriceExchange.CapturePrices(mixedOriginal,mixedData,cursor,"server","db");
        var mixedSource=SqlSummaryPriceExchange.CaptureMixed(mixedOffers.Sale,mixedOffers.Plan,mixedNumbers)
            ?? throw new Exception("Missing ordinary mixed source.");
        var companyMixedOriginal=mixedOriginal with
        {Identity=owner with {CompanyId=8},IndependentCompanyQuantities=new HashSet<long>{10,11,12}};
        var companyMixedOffers=SqlSummaryPriceExchange.CapturePriceOffers(companyMixedOriginal,mixedData,cursor,"server","db",null);
        var companyMixed=companyMixedOffers.Mixed??throw new Exception("Missing ordinary company mixed source.");
        Require(companyMixedOffers.Plan is null && companyMixed.Sale.Owner!=mixedSource.Sale.Owner,
            "Company mixed workbook incorrectly offered standalone plan or reused ordinary owner stamp.");
        var purchasedMixedData=mixedData with {Rows=mixedData.Rows.Select(r=>r.Id==10?
            r with {NativeProcurementId=91L,Supplier="Поставщик"}:r).ToArray()};
        var purchasedProof=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>
        {
            [10]=new(91,17,"manual","Поставщик",2,9,purchasedMixedData.Rows.Single(r=>r.Id==10).Name,"м","",null)
        };
        var purchasedMixed=SqlSummaryPriceExchange.CapturePriceOffers(mixedOriginal,purchasedMixedData,cursor,"server","db",
            mixedNumbers,purchasedProof).Mixed??throw new Exception("Missing existing clean procurement mixed source.");
        Require(purchasedMixed.Plan.Rows.Single(r=>r.Id==10).ProcurementId==91 &&
            purchasedMixed.Plan.Owner!=mixedSource.Plan.Owner,"Existing procurement is not bound to the mixed workbook.");
        var purchasedCompanyOriginal=companyMixedOriginal with {IndependentCompanyQuantities=new HashSet<long>{11,12}};
        var purchasedCompanyOffers=SqlSummaryPriceExchange.CapturePriceOffers(purchasedCompanyOriginal,purchasedMixedData,cursor,"server","db",
            null,purchasedProof);
        var purchasedCompanyMixed=purchasedCompanyOffers.Mixed??throw new Exception("Missing existing company clean procurement mixed source.");
        Require(purchasedCompanyOffers.Plan is null && purchasedCompanyOffers.Sale!.Rows.All(r=>r.Id!=10) &&
            purchasedCompanyMixed.Plan.Rows.Single(r=>r.Id==10).ProcurementId==91 &&
            purchasedCompanyMixed.Sale.Owner!=purchasedMixed.Sale.Owner,"Company purchase leaked to separate sale/plan offer.");
        var actualMixedData=purchasedMixedData with {Rows=purchasedMixedData.Rows.Select(r=>r.Id==10?
            r with {Fact=true,FactPrice=0m,UCost=0m,MCost=0m}:r).ToArray()};
        var actualProof=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>
        {
            [10]=purchasedProof[10] with {NativeInvoiceFact=0d}
        };
        var actualMixed=SqlSummaryPriceExchange.CapturePriceOffers(mixedOriginal,actualMixedData,cursor,"server","db",
            mixedNumbers,actualProof).Mixed??throw new Exception("Missing existing zero-fact mixed source.");
        var actualCompanyMixed=SqlSummaryPriceExchange.CapturePriceOffers(purchasedCompanyOriginal,actualMixedData,cursor,"server","db",
            null,actualProof).Mixed??throw new Exception("Missing company zero-fact mixed source.");
        Require(actualMixed.Plan.Owner!=purchasedMixed.Plan.Owner && actualMixed.Plan.Rows.Single(r=>r.Id==10).DisplayedFact==0m &&
            actualCompanyMixed.Plan.Owner!=purchasedCompanyMixed.Plan.Owner,"Zero fact is not frozen distinctly from NULL.");
        foreach(var (mixedBasis,currentSource) in new[]{(mixedOriginal,mixedSource),(companyMixedOriginal,companyMixed),
            (mixedOriginal,purchasedMixed),(purchasedCompanyOriginal,purchasedCompanyMixed),(mixedOriginal,actualMixed),
            (purchasedCompanyOriginal,actualCompanyMixed)})
        using(var mixedBook=SummaryPriceExchangeWorkbook.CreateMixed(currentSource))
        {
            var untouched=SummaryPriceExchangeWorkbook.MixedChanges(mixedBook,currentSource);
            Require(untouched.Sale.Count+untouched.Plan.Count==0 && mixedBook.Worksheets.Count==2,
                "Mixed workbook changed untouched originals.");
            if (currentSource.Plan.Rows.Any(r=>r.DisplayedFact.HasValue))
            {
                var invoice=mixedBook.Worksheet(2);
                Require(invoice.Cell("H3").GetString()=="0" && invoice.Cell("H4").GetString()=="нет факта",
                    "Fact and missing procurement fact were not displayed separately.");
                invoice.Cell("H3").Value="нет факта";
                try { SummaryPriceExchangeWorkbook.MixedChanges(mixedBook,currentSource); throw new Exception("Edited fact admitted."); }
                catch(InvalidDataException) { }
                invoice.Cell("H3").Value="0";
            }
            mixedBook.Worksheet(1).Cell("F3").Value=15.75;
            mixedBook.Worksheet(2).Cell("F3").Clear();
            mixedBook.Worksheet(2).Cell("F4").Value=0d;
            var mixedPath=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
            try
            {
                mixedBook.SaveAs(mixedPath);
                var edits=SummaryPriceExchangeWorkbook.ReadMixed(mixedPath,currentSource);
                try { SummaryPriceExchangeWorkbook.ReadMixed(mixedPath,currentSource==mixedSource?companyMixed:mixedSource);
                    throw new Exception("Mixed workbook accepted other owner."); }
                catch(InvalidDataException) { }
                Require(edits.Sale.Count==1 && edits.Plan.Count==2 &&
                    SummaryPriceExchangeWorkbook.MixedPreview(currentSource,edits.Sale,edits.Plan).ApplicableCount==3,
                    "Mixed workbook partial changes.");
                var mixedWriter=SqlFinancialGraphCommand.CreateSummaryMixedExchange(currentSource,edits.Sale,edits.Plan,Guid.NewGuid(),session);
                var mixedReceipt=new SqlWriteReceipt(mixedWriter.Intent,mixedWriter.Intent.Changes.Select(c=>
                    new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
                Require(SqlLinkedFinancialGraph.Same(mixedBasis.Graph,mixedWriter.CreateInverse(session,
                    new(SqlWriteExecutionState.ConfirmedApplied,mixedReceipt),Guid.NewGuid()).ExpectedGraph),
                    "Mixed workbook lost its one exact inverse.");
                mixedBook.Worksheet(2).Cell("E4").Value="99";
                try { SummaryPriceExchangeWorkbook.MixedChanges(mixedBook,currentSource); throw new Exception("Stale mixed sheet admitted."); }
                catch(InvalidDataException) { }
            }
            finally { File.Delete(mixedPath); }
        }
        // Physical three-sheet grammar: changing the third sheet may
        // never turn a stale/deleted sheet into a successful two-sheet load.
        var headerValues=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
        headerValues[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
        headerValues[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(14d);
        var headerOriginal=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(
            System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Single().Invoke(
                [1L,9L,epoch,SqlWriteValue.From(""),headerValues,SqlWriteValue.From(false),SqlWriteValue.From("sum"),true,
                SqlWriteValue.From("Расчёт"),null,false,false,false,false]);
        var headerData=new CostSummaryData([],[],[("Транспорт",11m,14m,"trans")],[],0m);
        var header=SqlSummaryPriceExchange.CaptureTransport(headerOriginal,headerData,cursor,"server","db",
            mixedOriginal.FixtureNonce)??throw new Exception("Missing header workbook grammar.");
        var triple=mixedSource with {Transport=header};
        using(var tripleBook=SummaryPriceExchangeWorkbook.CreateMixed(triple))
        {
            Require(tripleBook.Worksheets.Count==3,"Missing transport sheet.");
            var untouched=SummaryPriceExchangeWorkbook.MixedChangesAll(tripleBook,triple);
            Require(untouched.Sale.Count+untouched.Plan.Count+untouched.Transport.Count==0,"Untouched triple changed.");
            tripleBook.Worksheet(1).Cell("F3").Value=23d;
            tripleBook.Worksheet(2).Cell("F3").Value=17d;
            tripleBook.Worksheet(3).Cell("F3").Value=19d;
            var tripleChanges=SummaryPriceExchangeWorkbook.MixedChangesAll(tripleBook,triple);
            Require(tripleChanges.Sale.Count==1 && tripleChanges.Plan.Count==1 && tripleChanges.Transport.Count==1,
                "One change on each sheet must survive the shared parser.");
            try{SummaryPriceExchangeWorkbook.MixedChanges(tripleBook,triple);throw new Exception("Two-sheet route dropped transport.");}
            catch(InvalidDataException){}
            tripleBook.Worksheet(3).Cell("E3").Value="foreign";
            try{SummaryPriceExchangeWorkbook.MixedChangesAll(tripleBook,triple);throw new Exception("Stale transport source admitted.");}
            catch(InvalidDataException){}
        }
        CheckWidePhysicalWorkbook(companyMixedOriginal,mixedData,cursor);
        CheckLegalPhysicalWorkbook(mixedOriginal,purchasedMixedData,cursor,false);
        CheckLegalPhysicalWorkbook(mixedOriginal,purchasedMixedData,cursor,true);
        CheckLegalPhysicalWorkbook(mixedOriginal,actualMixedData,cursor,true,actualProof);
        CheckLegalPhysicalWorkbook(mixedOriginal,purchasedMixedData,cursor,true,mainAnnex:"7");
        CheckLegalPhysicalWorkbook(mixedOriginal,actualMixedData,cursor,true,actualProof,mainAnnex:"7");
        CheckLegalPhysicalWorkbook(mixedOriginal,purchasedMixedData,cursor,true,mainAnnex:"");
        CheckLegalPhysicalWorkbook(mixedOriginal,actualMixedData,cursor,true,actualProof,mainAnnex:"");
        CheckLegalPhysicalWorkbook(mixedOriginal,purchasedMixedData,cursor,true,mainAnnex:"7",planFormula:true);
        SqlSummaryPriceExchange.Source? Plan(CostSummaryData data)=>SqlSummaryPriceExchange.CapturePrices(planOriginal,data,cursor,"server","db").Plan;
        var plan=Plan(planData)??throw new Exception("Missing ordinary plan basis.");
        Require(plan.IsPlan && plan.Rows.Select(r=>r.Id).SequenceEqual(new long[]{10,11}) && Plan(planData with { Origin=null }) is null &&
            Plan(planData with { Rows=[planData.Rows[0] with {NativeProcurementId=0}] }) is null &&
            Plan(planData with { Rows=[planData.Rows[0],planData.Rows[1] with {NativeProcurementId=91}] }) is null &&
            Plan(planData with { Rows=[planData.Rows[0] with {FactPrice=0m}] }) is null &&
            Plan(planData with { Rows=[planData.Rows[0] with {Fact=true}] }) is null &&
            Plan(planData with { Rows=[planData.Rows[0] with {Qty=3m}] }) is null,"Unproved or stale plan basis");
        using var purchase=SummaryPriceExchangeWorkbook.Create(plan);
        var planSheet=purchase.Worksheet(1);
        void InvalidPlan(Action action)
        {
            try {action();} catch (InvalidDataException) {return;} throw new Exception("Invalid plan book admitted.");
        }
        InvalidPlan(()=>SummaryPriceExchangeWorkbook.Changes(purchase,source));
        foreach (var id in new long?[]{null,92})
        {
            var replaced=Plan(planData with {Rows=[planData.Rows[0] with {NativeProcurementId=id},planData.Rows[1],planData.Rows[2]]});
            if (replaced is null) throw new Exception("Missing alternate owned image.");
            InvalidPlan(()=>SummaryPriceExchangeWorkbook.Changes(purchase,replaced));
        }
        InvalidPlan(()=>SummaryPriceExchangeWorkbook.Changes(opened,plan));
        planSheet.Cell("F3").Value="3.50";
        planSheet.Cell("F4").Value="0";
        var temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        IReadOnlyDictionary<long,string> RoundTripPlan()
        {
            purchase.SaveAs(temp);
            return SummaryPriceExchangeWorkbook.Read(temp,plan);
        }
        try
        {
        var batch=RoundTripPlan();
        var batchPreview=SummaryPriceExchangeWorkbook.Preview(plan,batch);
        Require(batchPreview.ApplicableCount==2 && batchPreview.Changes.All(c=>c.Edit.Field=="purchase_price") &&
            batch[10]=="3.5" && batch[11]=="0","Partial or noncanonical batch preview");
        var packed=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,
            batch.Reverse().ToDictionary(p=>p.Key,p=>p.Value),Guid.NewGuid(),session);
        var packedImages=SqlServerCostSummary.PreparedMoneyRows(planData,[10,11],packed.Intent.Changes);
        Require(packedImages.Count==2 && packedImages[10].MCost==7m && packedImages[11].Plan==0m &&
            packedImages[11].MCost==0m && packedImages[11].NoCost==false && planData.Rows[1].Plan is null &&
            packed.Intent.Expectations.Where(e=>e.Target.Field=="material_plan_procurement_id")
                .All(e=>e.Expected.MatchesNative(e.Target.Id==10 ? 91L : null)) &&
            packed.Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,91,"cost_price") && e.Expected.Value is null) &&
            packed.Intent.Expectations.Where(e=>e.Target.Field=="material_plan_procurement_id")
                .Select(e=>e.Target.Id).Order().SequenceEqual(new long[]{10,11}) &&
            packed.Intent.Changes.Where(c=>c.Target.Field=="purchase_price").Select(c=>c.Target.Id)
                .Order().SequenceEqual(new long[]{10,11}) &&
            packed.Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id is 10 or 11 &&
                c.Target.Field is "purchase_price" or "formulas") &&
            packed.MatchesSummaryPlanClearProjection(planData) &&
            !packed.MatchesSummaryPlanClearProjection(planData with { Rows=[planData.Rows[0],planData.Rows[1] with {NativeProcurementId=9}] }),
            "The order, protected range, native null, exact line amount, or absence scope is wrong");
        var applied=packed.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)).ToArray();
        NoHistory(()=>new SqlWriteReceipt(packed.Intent,applied.Where(c=>c.Target.Id!=11)));
        var packedAck=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(packed.Intent,applied));
        var back=packed.CreateInverse(session,packedAck,Guid.NewGuid());
        Require(back.RequiresSummaryClearFactProof && SqlLinkedFinancialGraph.Same(back.ExpectedGraph,planOriginal.Graph) &&
            packed.MatchesReadback(planOriginal with {Graph=packed.ExpectedGraph}) && !packed.MatchesReadback(planOriginal),
            "Partial batch or unguarded inverse");
        var backAck=new SqlWriteReceipt(back.Intent,back.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var again=back.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,backAck),Guid.NewGuid());
        Require(again.RequiresSummaryClearFactProof && SqlLinkedFinancialGraph.Same(again.ExpectedGraph,packed.ExpectedGraph),"Wrong batch Redo");
        NoHistory(()=>packed.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        NoHistory(()=>packed.CreateInverse(Guid.NewGuid(),packedAck,Guid.NewGuid()));
        void BadMember(SqlSummaryPriceExchange.Source incoming,IReadOnlyDictionary<long,string> inputs)
        {
            try { SqlFinancialGraphCommand.CreateSummaryPlanExchange(incoming,inputs,Guid.NewGuid(),session); }
            catch (SqlWriteDependencyException) { return; }
            throw new Exception("Stale, unknown or incomplete batch member admitted");
        }
        BadMember(plan with {Rows=[plan.Rows[0],plan.Rows[1] with {Price=0m}]},batch);
        BadMember(plan with {Rows=[plan.Rows[0],plan.Rows[1] with {Name="Чужая"}]},batch);
        BadMember(plan with {Rows=[plan.Rows[0],plan.Rows[0]]},batch);
        BadMember(plan,new Dictionary<long,string>{{10,"3.5"},{12,"0"}});
        var large=plan with {Rows=Enumerable.Range(1,SqlSummaryPriceExchange.MaxRows)
            .Select(i=>plan.Rows[0] with {Id=i,Price=null}).ToArray()};
        using (var largeBook=SummaryPriceExchangeWorkbook.Create(large))
        {
            foreach(var r in large.Rows) largeBook.Worksheet(1).Cell((int)r.Id+2,6).Value="1";
            Require(SummaryPriceExchangeWorkbook.Changes(largeBook,large).Count==large.Rows.Length,
                "The existing workbook cap must allow a whole plan batch.");
        }
        var oversized=plan with {Rows=Enumerable.Range(1,SqlSummaryPriceExchange.MaxRows+1)
            .Select(i=>plan.Rows[0] with {Id=i,Price=null}).ToArray()};
        InvalidPlan(()=>{ using var limit=SummaryPriceExchangeWorkbook.Create(oversized); });
        // One bad suggestion on a second row rejects the whole workbook.
        planSheet.Cell("F4").FormulaA1="2-2";
        InvalidPlan(()=>SummaryPriceExchangeWorkbook.Changes(purchase,plan));
        planSheet.Cell("F4").Clear();
        var planned=RoundTripPlan();
        var change=SummaryPriceExchangeWorkbook.Preview(plan,planned).Changes.Single();
        Require(change.Edit.Field=="purchase_price" && (decimal?)change.Edit.Old==1.25m && planned.Single().Value=="3.5",
            "Wrong plan workbook field or original");
        var planCmd=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,planned,Guid.NewGuid(),session);
        Require(planCmd.RequiresSummaryClearFactProof && planCmd.Intent.Expectations.Any(x=>x.Target.Id==10 &&
            x.Target.Field=="material_plan_procurement_id" && x.Expected.MatchesNative(91L)),"Missing native procurement range");
        var expected=SqlServerCostSummary.PreparedMoneyRows(planData,[10],planCmd.Intent.Changes);
        Require(expected[10].MCost==7m && expected[10].Plan==3.5m && planData.Rows[0].MCost==2.50m,"Wrong planned line amount");
        var planAck=new SqlWriteReceipt(planCmd.Intent,planCmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=planCmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,planAck),Guid.NewGuid());
        Require(inverse.RequiresSummaryClearFactProof && SqlLinkedFinancialGraph.Same(planOriginal.Graph,inverse.ExpectedGraph),"Ungarded or partial plan Undo");
        NoHistory(()=>planCmd.CreateInverse(session,confirmed,Guid.NewGuid()));
        planSheet.Cell("F3").Value="1.25";planSheet.Cell("F4").Value="0";
        var zero=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,SummaryPriceExchangeWorkbook.Changes(purchase,plan),Guid.NewGuid(),session);
        Require(zero.Intent.Changes.Any(c=>c.Target.Id==11 && c.Target.Field=="purchase_price" && c.Expected.Value is null &&
            c.Desired.MatchesNative(0d)),"NULL -> zero lost");
        // Clearing an entered plan is distinct from entering zero: mixed
        // removal and numeric assignment use the same complete package/Undo.
        planSheet.Cell("F3").Clear();
        var mixed=RoundTripPlan();
        Require(mixed.Count==2 && mixed[10]=="" && mixed[11]=="0","Blank plan must mean native NULL; numeric zero must stay zero.");
        var previewClear=SummaryPriceExchangeWorkbook.Preview(plan,mixed);
        Require(previewClear.Changes.Any(c=>c.Edit.PositionId==10 && c.Edit.New is null),"Plan deletion omitted from confirmation.");
        var cmdClear=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan,mixed,Guid.NewGuid(),session);
        var imagesClear=SqlServerCostSummary.PreparedMoneyRows(planData,[10,11],cmdClear.Intent.Changes);
        Require(imagesClear[10].Plan is null && imagesClear[10].MCost==0m &&
            imagesClear[11].Plan==0m && imagesClear[11].MCost==0m &&
            cmdClear.Intent.Changes.Any(c=>c.Target.Id==10 && c.Target.Field=="purchase_price" &&
                c.Expected.MatchesNative(1.25d) && c.Desired.Value is null),"Cleared price or its monetary preview is incorrect.");
        var ackClear=new SqlWriteReceipt(cmdClear.Intent,cmdClear.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undoClear=cmdClear.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,ackClear),Guid.NewGuid());
        Require(undoClear.RequiresSummaryClearFactProof && SqlLinkedFinancialGraph.Same(planOriginal.Graph,undoClear.ExpectedGraph),
            "Mixed plan clear/set produced unguarded or partial Undo.");
        planSheet.Cell("F4").FormulaA1="2-2";
        InvalidPlan(()=>SummaryPriceExchangeWorkbook.Changes(purchase,plan));
        }
        finally { File.Delete(temp); }
    }
    private static void CheckLegalPhysicalWorkbook(SqlFinancialGraphOriginal original,CostSummaryData data,SqlWriteFeedCursor cursor,bool multipleSystems,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? suppliers=null,string? mainAnnex=null,bool planFormula=false)
    {
        var cells=original.Graph.Cells.ToDictionary();
        var main=mainAnnex is not null;
        var kind=main?"main":"dop";
        cells[new(SqlWriteEntity.Contract,1,"kind")]=SqlWriteValue.From(kind);
        cells[new(SqlWriteEntity.Contract,1,"stage_rest")]=SqlWriteValue.From(false);
        foreach(var row in data.Rows)
            cells[new(SqlWriteEntity.Position,row.Id,"formulas")]=SqlWriteValue.From(null);
        var formulaKey=new SqlWriteTarget(SqlWriteEntity.Position,10,"formulas");
        if (planFormula)
            cells[formulaKey]=SqlWriteValue.From(" { \"qty\": \"=1+1\", \"purchase_price\": \"=1+0.25\" } ");
        if (multipleSystems)
        {
            cells[new(SqlWriteEntity.System,3,"contract_id")]=SqlWriteValue.From(1L);
            cells[new(SqlWriteEntity.System,3,"name")]=SqlWriteValue.From("Вторая система");
            var second=data.Rows[1].Id;
            cells[new(SqlWriteEntity.Position,second,"system_id")]=SqlWriteValue.From(3L);
            data=data with {Systems=[..data.Systems,(3L,"Вторая система",false)],
                Rows=data.Rows.Select(row=>row.Id==second?row with {SystemId=3}:row).ToArray()};
        }
        var basis=original with {Graph=new(1,cells),EstimateCells=true,
            SummaryLink=main?new("Д-20",mainAnnex,null):new("ДС-1","",""),
            Identity=original.Identity with {Kind=kind,CompanyId=8,AgreementId=24,AgreementVersion="00000000000000AA",
                BaseContractId=main?null:20L,BaseNumber=main?null:"Д-20",Number=main?"Д-20":"ДС-1",
                AnnexNumber=mainAnnex??""}};
        var (sale,plan,mixed)=SqlSummaryPriceExchange.CapturePriceOffers(basis,data,cursor,"server","db",null,suppliers);
        Require(sale is null && mixed is null && plan is not null,"DS opened non-plan exchange or lost native plan source.");
        using var book=SummaryPriceExchangeWorkbook.Create(plan!);
        Require(book.Worksheet(1).Cell("B1").GetString()==(main?"Приложение:1":"ДС:1"),"Wrong legal workbook owner caption.");
        if (suppliers is not null)
        {
            Require(book.Worksheet(1).Cell("H3").GetString()=="0" && book.Worksheet(1).Cell("H4").GetString()=="нет факта",
                "DS actual fact was not shown separately from missing fact.");
            book.Worksheet(1).Cell("H3").Value="нет факта";
            try { SummaryPriceExchangeWorkbook.Changes(book,plan!); throw new Exception("Edited DS fact accepted."); }
            catch(InvalidDataException) { }
            book.Worksheet(1).Cell("H3").Value="0";
        }
        book.Worksheet(1).Cell("F3").Clear();
        book.Worksheet(1).Cell("F4").Value=0d;
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            book.SaveAs(path);
            var edits=SummaryPriceExchangeWorkbook.Read(path,plan!);
            var session=Guid.NewGuid();
            var cmd=SqlFinancialGraphCommand.CreateSummaryPlanExchange(plan!,edits,Guid.NewGuid(),session);
            if (suppliers is not null)
            {
                var paint=SqlServerCostSummary.PreparedMoneyRows(data,[10,11],cmd.Intent.Changes)[10];
                Require(paint.Plan is null && paint.Fact && paint.FactPrice==0m && paint.UCost==0m &&
                    cmd.Intent.Expectations.Any(e=>e.Target.Entity==SqlWriteEntity.Procurement && e.Target.Field=="cost_price" && e.Expected.MatchesNative(0d)),
                    "DS workbook changed its actual cost or lost its raw fact.");
            }
            if (planFormula)
            {
                var after=cmd.ExpectedGraph.Cells[formulaKey];
                Require(SqlFormulaKeyEvidence.Read(after,"purchase_price").Value is null &&
                    SqlFormulaKeyEvidence.Read(after,"qty").Equals(SqlFormulaKeyEvidence.Read(cells[formulaKey],"qty")),
                    "Legal workbook lost unrelated formula or failed to replace edited formula.");
            }
            var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            Require(edits.Count==2 && cmd.IsSummaryPlanClear && cmd.IsSummaryAddendumPlanClear!=main &&
                plan!.Rows.Where(row=>edits.ContainsKey(row.Id)).Select(row=>row.System).Distinct().Count()==(multipleSystems?2:1) &&
                cmd.Intent.Expectations.Count(e=>e.Target.Field=="summary_plan_independent_root_owner")==data.Rows.Count &&
                SqlLinkedFinancialGraph.Same(basis.Graph,cmd.CreateInverse(session,
                    new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid()).ExpectedGraph),
                "DS workbook lost complete systems or own inverse.");
        }
        finally { File.Delete(path); }
    }

    private static void CheckWidePhysicalWorkbook(SqlFinancialGraphOriginal original,CostSummaryData data,SqlWriteFeedCursor cursor)
    {
        var cells=original.Graph.Cells.Where(c=>c.Key.Entity!=SqlWriteEntity.Position).ToDictionary();
        var rows=Enumerable.Range(10,SqlSummaryPriceExchange.MaxRows).Select(id=>
        {
            void P(string field,object? value)=>cells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(value);
            P("system_id",2L); P("name","Материал"); P("unit","м");
            P("qty",2d); P("price",10d); P("purchase_price",null);
            P("parent_id",null); P("stage_src",null); P("out_of_kp",false); P("formulas",null);
            P("work_price",null); P("work_sell",null); P("work_cost",null);
            return new CostSummaryRow(id,2,"Материал","м",2m,"",0m,20m,0m,0m,true,false,false,false,
                null,10m,null,null,false,null,false,false) {ProcurementIdentityKnown=true};
        }).ToArray();
        var owner=original with {Graph=new(1,cells),Identity=original.Identity with {CompanyId=8},
            IndependentCompanyQuantities=rows.Select(r=>r.Id).ToHashSet()};
        var source=SqlSummaryPriceExchange.CapturePriceOffers(owner,data with {Rows=rows},cursor,"server","db",null).Mixed
            ?? throw new Exception("Wide owned mixed source unavailable.");
        using var book=SummaryPriceExchangeWorkbook.CreateMixed(source);
        var last=rows.Length+2;
        for(var row=3;row<=last;row++)
        {
            book.Worksheet(1).Cell(row,6).Value=15d;
            book.Worksheet(2).Cell(row,6).Value=5d;
        }
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            book.SaveAs(path);
            var (sale,plan)=SummaryPriceExchangeWorkbook.ReadMixed(path,source);
            Require(sale.Count==rows.Length && plan.Count==rows.Length && plan.TryGetValue(rows[^1].Id,out var input) && input=="5",
                "Wide workbook truncated the last row.");
            var session=Guid.NewGuid();
            var cmd=SqlFinancialGraphCommand.CreateSummaryMixedExchange(source,sale,plan,Guid.NewGuid(),session);
            var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            Require(cmd.Intent.Expectations.Count(e=>e.Target.Field=="material_plan_procurement_id")==rows.Length &&
                SqlLinkedFinancialGraph.Same(owner.Graph,cmd.CreateInverse(session,
                    new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid()).ExpectedGraph),
                "Wide physical workbook lost originals or own inverse.");
            book.Worksheet(2).Cell(last,5).Value="0";
            try { SummaryPriceExchangeWorkbook.MixedChanges(book,source); throw new Exception("Tampered final original admitted."); }
            catch(InvalidDataException) { }
        }
        finally { File.Delete(path); }
    }

    private static void CheckPendingSale(CostSummaryData data,SqlFinancialGraphCommand command)
    {
        var images=SqlServerCostSummary.PreparedMoneyRows(data,[10,11],command.Intent.Changes);
        var previous=EstimateUiSettings.CheckProfileDirectory;
        var profile=Path.Combine(Path.GetTempPath(),"summary-sale-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        EstimateUiSettings.CheckProfileDirectory=profile;
        var host=new Window { Width=1100,Height=550,ShowInTaskbar=false };
        try
        {
            // The guarded offline opener rejects master before opening any connection.
            const string address="Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
            using var conn=new SqlConnection(address);
            var view=new EstimateView(conn,new DocRow(7,1,"kp","КП","","","","",false,0,0,0,0),address);
            var panel=EstimateView.EnsureSummaryView((Border)view.FindName("SummaryPanel"),view);
            view.RetentionCostMode("summary");host.Content=view;host.Show();
            var refreshing=typeof(EstimateView).GetField("_refreshing",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Program.PumpUntil(()=>!(bool)refreshing.GetValue(view)!,"settled offline estimate");
            var first=new EstimateView.SummaryRow {PositionId=10,MemberIds=[10],PriceUnitText="12,50",TotalSellText="12,50"};
            var zero=new EstimateView.SummaryRow {PositionId=11,MemberIds=[11],PriceUnitText="",TotalSellText=""};
            var other=new EstimateView.SummaryRow {PositionId=12,MemberIds=[12],PriceUnitText="не менять"};
            panel.SummaryGrid.ItemsSource=new[]{first,zero,other};
            view.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle); host.UpdateLayout();
            Require(view.BeginSummaryExchangePreview(false,images,()=>false) is null,"Stale owner painted.");
            var finish=view.BeginSummaryExchangePreview(false,images,()=>true)??throw new Exception("No visible sale preview.");
            var price=Money.Format(15.75m);
            Require(first.PreviewSalePriceText==price && first.PreviewTotalSellText==price &&
                first.PriceUnitText=="12,50" && first.TotalSellText=="12,50" && zero.DisplayedPrice(true) is not null &&
                zero.PreviewSalePriceText=="" && other.DisplayedPrice(true) is null,"Wrong pending sale, amount or NULL → zero.");
            var pendingFirst=first.DisplayedPrice(true);var pendingZero=zero.DisplayedPrice(true);
            finish(PendingCellOutcome.Uncertain);
            Require(first.PreviewSalePriceText=="12,50" && first.PreviewTotalSellText=="12,50" &&
                first.PriceUnitText=="12,50" && first.TotalSellText=="12,50" && data.Rows[0].UPrice==12.5m &&
                pendingFirst is not null && pendingFirst.Text==price && ReferenceEquals(first.DisplayedPrice(true),pendingFirst) &&
                pendingZero is not null && ReferenceEquals(zero.DisplayedPrice(true),pendingZero) && zero.PreviewSalePriceText=="",
                "Unknown commit must hide forecast money and retain the original value and pending input identity.");
            finish(PendingCellOutcome.Rejected);
            Require(first.PreviewSalePriceText=="12,50" && first.PreviewTotalSellText=="12,50" &&
                first.DisplayedPrice(true) is null && zero.DisplayedPrice(true) is null,"Rejected batch did not restore its display.");
        }
        finally
        {
            host.Content=null;host.Close();EstimateUiSettings.CheckProfileDirectory=previous;
            Directory.Delete(profile,true);
        }
    }

    private static void Require(bool ok,string error) { if (!ok) throw new Exception(error); }
}
