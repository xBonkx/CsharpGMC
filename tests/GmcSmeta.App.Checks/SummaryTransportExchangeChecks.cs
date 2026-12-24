using System.IO;
using System.Reflection;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static class SummaryTransportExchangeChecks
{
    internal static void Run()
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        var cursor=new SqlWriteFeedCursor(epoch,12,2,9);
        const string note="Поставщик: 2 рейса по 5,50 ₽";
        SqlTotalsArticleOriginal Original(string? calculation=note,double? sale=14,bool locked=false,bool stage=false,long? company=null)
        {
            var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From(null)).ToArray();
            values[(int)SqlTotalsArticle.TransportCost]=SqlWriteValue.From(11d);
            values[(int)SqlTotalsArticle.TransportAmount]=SqlWriteValue.From(sale);
            var owner=company is null ? null : new SqlSectionIdentity(7,92,epoch,"kp","kp",company,null,null,"",null,null,null,locked,true);
            return (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic)
                .Single().Invoke([7L,92L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(locked),
                    SqlWriteValue.From("sum"),true,SqlWriteValue.From(calculation),owner,false,stage,false,false]);
        }
        var data=new CostSummaryData([],[],[("Транспорт",11m,14m,"trans")],[],0m);
        SqlSummaryPriceExchange.Source? Capture(SqlTotalsArticleOriginal o,CostSummaryData d) =>
            SqlSummaryPriceExchange.CaptureTransport(o,d,cursor,"server","db",nonce);
        var original=Original();
        var source=Capture(original,data) ?? throw new Exception("Missing ordinary transport.");
        Check(Capture(Original(locked:true),data) is null && Capture(Original(stage:true),data) is null &&
            Capture(original,data with { Extra=[] }) is null,"Unproved display/identity admitted");
        using var book=SummaryPriceExchangeWorkbook.Create(source);
        var ws=book.Worksheet("Транспорт КП");
        Check(SummaryPriceExchangeWorkbook.Changes(book,source).Count==0,"Untouched book changed");
        ws.Cell("F3").Value="9,125"; ws.Cell("F4").Value=32d;
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".xlsx");
        IReadOnlyDictionary<long,string> changes;
        try { book.SaveAs(path); changes=SummaryPriceExchangeWorkbook.Read(path,source); }
        finally { File.Delete(path); }
        var display=SummaryPriceExchangeWorkbook.Preview(source,changes);
        Check(changes.Count==2 && display.ApplicableCount==3 &&
            display.Changes.Any(c=>c.Edit.Field=="transport_note" && Equals(c.Current,note)) &&
            display.Changes.All(c=>c.Edit.PositionId is null && c.Edit.SystemId is null),"Missing transport side effect in preview");
        var cmd=SqlSummaryPriceExchange.TransportCommand(source,changes,nonce,session);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var inverse=cmd.CreateInverse(session,result,Guid.NewGuid());
        var actual=original.Advance(receipt);
        Check(cmd.Intent.AtomicGroupId is not null && cmd.Intent.Changes.Count==3 &&
            cmd.Intent.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Contract && c.Target.Id==7) &&
            actual.Value(SqlTotalsArticle.TransportCost).MatchesNative(9.125d) &&
            actual.Value(SqlTotalsArticle.TransportAmount).MatchesNative(32d) && actual.TransportNote!.MatchesNative("") &&
            inverse.Intent.Changes.All(c=>receipt.Changes.Any(r=>r.Target==c.Target && r.Before.Equals(c.Desired) && r.After.Equals(c.Expected))),
            "Mixed amounts/note do not share one reversible receipt");
        Refuse<InvalidOperationException>(()=>cmd.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        Refuse<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        var other=Capture(Original("Изменён расчёт"),data)!;
        Refuse<InvalidDataException>(()=>SummaryPriceExchangeWorkbook.Changes(book,other));
        ws.Cell("G1").Value="NULL"; Refuse<InvalidDataException>(()=>SummaryPriceExchangeWorkbook.Changes(book,source));
        ws.Cell("G1").Value="manual-cost:clear-calculation";
        ws.Cell("F3").Value=11d;
        var onlySale=SummaryPriceExchangeWorkbook.Changes(book,source);
        var keep=SqlSummaryPriceExchange.TransportCommand(source,onlySale,nonce,session);
        Check(onlySale.Count==1 && keep.Intent.Changes.Single(c=>c.Target.Field=="transport_note").Desired.MatchesNative(note),
            "Sale-only edit cleared existing calculation");
        ws.Cell("F4").FormulaA1="1+2"; Refuse<InvalidDataException>(()=>SummaryPriceExchangeWorkbook.Changes(book,source));
        var empty=Capture(Original(sale:null),data with { Extra=[("Транспорт",11m,0m,"trans")] })!;
        Refuse<SqlWriteDependencyException>(()=>SqlSummaryPriceExchange.TransportCommand(empty,
            new Dictionary<long,string> { [(long)SqlTotalsArticle.TransportAmount]="0",[(long)SqlTotalsArticle.TransportCost]="1" },nonce,session));
        // Existing physical transport workbook and confirmation for a genuinely
        // standalone company KP. Neither company nor editable blank is inferred
        // from the untrusted file.
        var company=Capture(Original(company:30),data)??throw new Exception("Missing company transport source.");
        using var companyBook=SummaryPriceExchangeWorkbook.Create(company);
        var companySheet=companyBook.Worksheet(1);
        Check(SummaryPriceExchangeWorkbook.Changes(companyBook,company).Count==0,"Untouched company book changed.");
        companySheet.Cell("F3").Clear(); companySheet.Cell("F4").Clear();
        IReadOnlyDictionary<long,string> cleared;
        try { companyBook.SaveAs(path); cleared=SummaryPriceExchangeWorkbook.Read(path,company); }
        finally { File.Delete(path); }
        var clearPreview=SummaryPriceExchangeWorkbook.Preview(company,cleared);
        Check(cleared.Count==2 && cleared[(long)SqlTotalsArticle.TransportCost]=="" &&
            cleared[(long)SqlTotalsArticle.TransportAmount]=="0" &&
            clearPreview.Changes.Any(c=>c.Edit.Field=="transport_cost" && c.Edit.New is null) &&
            clearPreview.Changes.Any(c=>c.Edit.Field=="transport_amount" && Equals(c.Edit.New,"0")) &&
            clearPreview.Changes.Any(c=>c.Edit.Field=="transport_note"),"Blank cost/sale not shown as native NULL/zero.");
        var clear=SqlSummaryPriceExchange.TransportCommand(company,cleared,nonce,session);
        Check(clear.Intent.Changes.Single(c=>c.Target.Field=="transport_cost").Desired.Value is null &&
            clear.Intent.Changes.Single(c=>c.Target.Field=="transport_amount").Desired.MatchesNative(0d) &&
            clear.Intent.Expectations.Any(e=>e.Target.Field=="company_id" && e.Expected.MatchesNative(30L)),
            "Company transport not retained in the typed change.");
        Refuse<InvalidDataException>(()=>SummaryPriceExchangeWorkbook.Changes(companyBook,source));
        Refuse<InvalidDataException>(()=>SummaryPriceExchangeWorkbook.Changes(companyBook,Capture(Original(company:31),data)!));

    }
    private static void Check(bool test,string message) { if (!test) throw new Exception(message); }
    private static void Refuse<T>(Action action) where T:Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Invalid transport result accepted");
    }
}
