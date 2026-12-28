using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The pure presentation proof shares an actual prepared typed intent and
// exact row references, without invoking SQL or any production writer.
internal static class SummarySingleWorkDisplayChecks
{
    internal static void Run()
    {
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SUMMARY_SINGLE_WORK_DISPLAY: "+why);}
        var native=new CostSummaryRow(1,3,"leaf","pc",2m,"",0m,5.36m,0m,0m,true,false,true,true,
            null,2.675m,null,null,false,null,false,false){ProcurementIdentityKnown=true};
        var data=new CostSummaryData([(3L,"system",false)],[native],[],[],0m);
        var post=native with {UWcost=7m,WCost=14m,NowCost=false};
        IReadOnlyDictionary<long,CostSummaryRow> rows=new Dictionary<long,CostSummaryRow>{{1,post}};
        var row=new EstimateView.SummaryRow{PositionId=1,SystemId=3,MemberIds=[1],Name="leaf",Unit="pc"};
        var marks=new HashSet<string>{"nowcost","nowsell"};
        var display=EstimateView.FullSummaryMoneyLabel(row,post,SummaryMoneyDisplay.ActiveMarkKinds(true,marks),5.35m);
        var ordinary=EstimateView.FullSummaryMoneyLabel(row,post,SummaryMoneyDisplay.ActiveMarkKinds(false,marks),5.35m);
        Need(display.WorkSellText=="\u2014"&&display.WorkSellMark&&
            ordinary.WorkSellText==""&&!ordinary.WorkSellMark&&
            ordinary.WorkCostText==display.WorkCostText&&ordinary.WorkCostRaw==display.WorkCostRaw&&
            ordinary.WorkSellRaw==display.WorkSellRaw&&ordinary.WCostText==display.WCostText&&
            ordinary.WSellText==display.WSellText&&ordinary.TotalCostText==display.TotalCostText&&
            ordinary.TotalSellText==display.TotalSellText&&ordinary.MSellText==display.MSellText,
            "inactive missing menu painted a NULL sibling, or changed financial amounts");
        var scalarOwner=new EstimateRow(RowKind.Position,1,1,1,false,"1","leaf","pc",2m,2.675m,5.35m,null,false,""){SystemId=3};
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),7,1,1);
        var identity=ScopedEnterHarness.Number(cursor,12,1,scalarOwner,"work_price",null).Identity;
        var original=new SqlScopedNumericCell(identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(null),SqlWriteValue.From(null));
        var adapter=SqlPurchasePriceKeyCommand.CreateOwnedLogical(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),Guid.NewGuid(),"7",requireInEstimate:true);
        var command=SqlWriteExecutor.Prepare(adapter.Intent,adapter);
        Need(adapter.RequiresOwnedSummaryWorkJournalProof&&adapter.IsIndependentLiteralPrice&&command.Intent.Changes.Count==1,"native one-work typed command required");
        bool current=true;
        var loan=new EstimateView.SummarySingleWorkDisplay(row,data,rows,post,command,display,()=>current);
        var finish=row.BeginSalePricePreview(Money.Format(7m),"w_ucost",money:new(()=>display));
        Need(ReferenceEquals(row.OwnMoney,display)&&ReferenceEquals(loan.Reuse(row,data,rows,post,command),display),
            "scalar and joint consumers did not use the same display reference");
        row.SetBurstPriceMoney(display);
        Need(ReferenceEquals(row.ShownMoney.Value,display)&&row.PreviewWorkCostText==Money.Format(7m)&&
            row.PreviewWorkSellText=="\u2014"&&row.PreviewWorkSellMark&&row.PreviewMarkupText==""&&
            display.MSellText==Money.Format(5.35m)&&display.WCostText==Money.Format(14m)&&
            display.TotalCostText==Money.Format(14m)&&display.TotalSellText==Money.Format(5.35m),
            "raw cents, missing sibling, work amount or markup changed");
        Need(loan.Reuse(row with{},data,rows,post,command) is null&&loan.Reuse(row,data with{},rows,post,command) is null&&
            loan.Reuse(row,data,new Dictionary<long,CostSummaryRow>{{1,post}},post,command) is null&&
            loan.Reuse(row,data,rows,post with{},command) is null&&
            loan.Reuse(row,data,rows,post,SqlWriteExecutor.Prepare(adapter.Intent,adapter)) is null,
            "equal but foreign references borrowed detached display");
        current=false;
        Need(loan.Reuse(row,data,rows,post,command) is null,"retired owner reused display");
        current=true;
        finish(PendingCellOutcome.Uncertain);
        Need(ReferenceEquals(row.OwnMoney,row)&&loan.Reuse(row,data,rows,post,command) is null,"unknown value retained forecast");
        row.ClearSalePricePreview();
        var sibling=EstimateView.FullSummaryMoneyLabel(row,post with{UWsell=21m,WSell=42m,NowSell=false},marks,5.35m);
        Need(sibling.WorkSellText==Money.Format(21m)&&!sibling.WorkSellMark&&sibling.MarkupText=="200,00"&&
            sibling.MSellText==Money.Format(5.35m)&&sibling.TotalSellText==Money.Format(47.36m),
            "positive sibling or distinct canonical total changed");
    }
}
