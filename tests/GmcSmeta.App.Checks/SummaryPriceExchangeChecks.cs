using System.IO;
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
    }
    private static void Require(bool ok,string error) { if (!ok) throw new Exception(error); }
}
