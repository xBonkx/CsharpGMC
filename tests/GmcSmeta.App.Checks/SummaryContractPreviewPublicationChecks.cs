using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static class SummaryContractPreviewPublicationChecks
{
    internal static void Run()
    {
        var previous=EstimateUiSettings.CheckProfileDirectory;
        var profile=Path.Combine(Path.GetTempPath(),"summary-contract-label-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
        var host=new Window {Width=1100,Height=550,ShowInTaskbar=false};
        try
        {
            // Same guarded offline view as the existing price-exchange check.
            const string address="Data Source=invalid.invalid;Initial Catalog=master;Integrated Security=true";
            using var conn=new SqlConnection(address);
            var view=new EstimateView(conn,new DocRow(7,1,"kp","KP","","","","",false,0,0,0,0),address);
            var panel=EstimateView.EnsureSummaryView((Border)view.FindName("SummaryPanel"),view);
            view.RetentionCostMode("summary");host.Content=view;host.Show();
            var refreshing=typeof(EstimateView).GetField("_refreshing",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Program.PumpUntil(()=>!(bool)refreshing.GetValue(view)!,"settled offline estimate");
            var paint=typeof(EstimateView).GetMethod("SummaryFillTiles",BindingFlags.NonPublic|BindingFlags.Instance)!;
            var first=new ContractTotals(7,"kp","",20m,100m,20m,120m,144m,24m,1);
            var second=first with {Materials=125m,Smr=25m,Net=150m,Total=180m,Vat=30m,DiscountAmount=2m};
            bool Paint(ContractTotals contract,bool provisional,Func<bool> owner)
            {
                var data=new CostSummaryData([],[],[],[],contract.Smr){DocumentTotals=contract};
                var a=data.Amounts;
                return (bool)paint.Invoke(view,[a.MaterialCost,a.MaterialSell,a.WorkCost,a.WorkSell,data,a,false,0,0,0,null,
                    owner,provisional?contract:null])!;
            }
            Require(Paint(first,true,()=>true),"First provisional summary did not publish.");
            var detail=panel.SummaryTileSellDetail;var tile=panel.SummaryTileSell;
            var detailDescriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))!;
            var tooltipDescriptor=DependencyPropertyDescriptor.FromProperty(FrameworkElement.ToolTipProperty,typeof(Border))!;
            var details=new List<string>();var tips=new List<object?>();
            EventHandler trackDetail=(_,_)=>details.Add(detail.Text);
            EventHandler trackTip=(_,_)=>tips.Add(tile.ToolTip);
            detailDescriptor.AddValueChanged(detail,trackDetail);tooltipDescriptor.AddValueChanged(tile,trackTip);
            try
            {
                Require(Paint(second,true,()=>true),"Second provisional summary did not publish.");
                var expectedDetail=$"К оплате: {Money.Format(second.Total)} · предварительно";
                var expectedTip=$"Предварительно до сверки: к оплате {Money.Format(second.Total)} ₽, " +
                    $"НДС {Money.Format(second.Vat)} ₽, скидка {Money.Format(second.DiscountAmount)} ₽, СМР {Money.Format(second.Smr)} ₽.";
                Require(details.SequenceEqual([expectedDetail]) && tips.Count==1 && Equals(tips[0],expectedTip) &&
                    detail.Text==expectedDetail && Equals(tile.ToolTip,expectedTip),
                    "A successor provisional frame must write only the final detail and tooltip, never an intermediate ordinary label.");
                details.Clear();tips.Clear();
                Require(!Paint(first,true,()=>false) && details.Count==0 && tips.Count==0 &&
                    detail.Text==expectedDetail && Equals(tile.ToolTip,expectedTip),"A stale owner must not change either label.");
                Require(Paint(second,false,()=>true) && details.Count==1 && tips.Count==1 && detail.Text!=expectedDetail &&
                    !Equals(tile.ToolTip,expectedTip),"Ordinary authoritative paint must still replace both provisional labels.");
            }
            finally {detailDescriptor.RemoveValueChanged(detail,trackDetail);tooltipDescriptor.RemoveValueChanged(tile,trackTip);}
        }
        finally {host.Content=null;host.Close();EstimateUiSettings.CheckProfileDirectory=previous;Directory.Delete(profile,true);}
        Console.WriteLine("PASS Summary provisional sell labels: one final detail and tooltip notification, stale owner refused, ordinary paint retained.");
    }

    internal static void RunFinalDiscount()
    {
        foreach(var outcome in new[]{"confirm","reject","unknown","zero","displaced"}) FinalDiscountScenario(outcome);
    }

    private static void FinalDiscountScenario(string outcome)
    {
        const int id=27,obj=14,system=7;
        const decimal net=1234.57m,oldRate=5.125m;
        var rate=outcome=="zero"?0m:12.345678901m;
        var oldPaid=DiscountPolicy.Payable(net,oldRate);
        var totals=new ContractTotals(id,"kp","kp",20m,net,0m,net,oldPaid,Money.VatIncluded(oldPaid,20m),1,
            DiscountPercent:oldRate,DiscountAmount:DiscountPolicy.Amount(net,oldRate));
        var root=new EstimateRow(RowKind.Position,1,1,31,false,"1","QA","m",1m,net,net,100m,false,""){SystemId=system};
        var doc=new EstimateDocument(id,"Fixture","","","","kp",20m,false,false,"",1,1,[root],[root],totals)
            {RoundRows=true,SmrMode="sum",SupportsFinalDiscount=true,Statistics=new(net,0m,0m)};
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(EstimateView);
        var panel=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        h.Set("_estimate",null);page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);h.Set("_estimate",doc);
        var cs=(string)h.Get("_sqlConnectionString")!;
        using var conn=new SqlConnection(cs);
        var original=new SqlContractDiscountCommand.Original(h.Cursor.ProtocolEpoch,id,obj,0,"",null,(double)oldRate,[],"fixture")
            {Standalone=new(new(null,null,null,"kp"),totals)};
        h.Set("_scopedDiscountOriginal",original);
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlContractDiscountCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);h.Set("_summaryFeedKinds",kinds);
        foreach(var key in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})h.Set(key,h.Cursor);
        var record=new CostSummaryRow(root.Id,system,root.Name,root.Unit,1m,"",100m,net,0m,0m,
            false,false,true,true,100m,net,null,null,false,100m,false,false){ProcurementIdentityKnown=true};
        var data=new CostSummaryData([(system,"system",false)],[record],[],[],0)
            {Origin=CostSummaryOrigin.From(conn,id),DocumentTotals=totals,RoundClientRows=true};
        h.Set("_costSummaryData",data);h.Set("_summaryRevision",h.Get("_serverRevision"));
        h.Set("_summaryMode","kp");h.Set("_summarySort","kp");
        type.GetMethod("SummaryRebuild",priv)!.Invoke(page,[false,null]);
        h.Window.Activate();h.Window.UpdateLayout();
        var rows=panel.SummaryGrid.ItemsSource;var projection=h.Get("_summaryAggregateBaseline");
        var oldDetail=panel.SummaryTileSellDetail.Text;var oldTip=panel.SummaryTileSell.ToolTip;
        var gross=panel.SummaryTileSellValue.Text;var cost=panel.SummaryTileCostValue.Text;
        Require(oldDetail.Contains(Money.Format(oldPaid)) && oldPaid!=net &&
            (bool)type.GetMethod("ScopedDiscountReady",priv)!.Invoke(page,[doc])!,"exact warm discount owner was not ready");
        var input=EstimateDiscountInput.FromPercent(new(net,oldPaid,net,0m,false,oldRate,true),true,rate,false,false)!;
        var paid=DiscountPolicy.Payable(net,rate);
        var expected=totals with {Total=paid,Vat=Money.VatIncluded(paid,totals.VatRate),
            DiscountAmount=DiscountPolicy.Amount(net,rate),DiscountPercent=rate};
        var task=(Task)type.GetMethod("ApplyScopedDiscountAsync",priv)!.Invoke(page,
            [doc,input,cs,id,(Func<bool>)(()=>ReferenceEquals(doc,h.Get("_estimate")))])!;
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"native final discount held");
        var command=h.Submitted.Single();var native=command.Intent.Changes.Single();
        Require(command.Adapter is SqlContractDiscountCommand && native.Target.Field=="discount_percent" &&
            native.Expected.MatchesNative((double)oldRate) && native.Desired.MatchesNative((double)rate) &&
            panel.SummaryTileSellDetail.Text.Contains(Money.Format(paid)) &&
            panel.SummaryTileSell.ToolTip?.ToString()?.Contains(Money.Format(expected.Vat))==true &&
            panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost &&
            ReferenceEquals(rows,panel.SummaryGrid.ItemsSource) && ReferenceEquals(projection,h.Get("_summaryAggregateBaseline")),
            "native rate, immediate payable or unchanged Summary rows/cost/gross");
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        Require(history.Count==0,"preview invented Undo");
        if(outcome is "reject" or "unknown" or "displaced")
        {
            if(outcome=="displaced")
            {
                h.Set("_summaryFeedVisit",(int)h.Get("_summaryFeedVisit")!+1);
                panel.SummaryTileSellDetail.Text="New visit";panel.SummaryTileSell.ToolTip="New visit";
            }
            h.RejectNext(outcome=="unknown");
            ScopedEnterHarness.Wait(()=>task.IsCompleted,"native refusal/unknown finished");
            task.GetAwaiter().GetResult();
            Require(h.Submitted.Length==1 && history.Count==0 &&
                panel.SummaryTileSellDetail.Text==(outcome=="displaced"?"New visit":oldDetail) &&
                Equals(panel.SummaryTileSell.ToolTip,outcome=="displaced"?"New visit":oldTip) &&
                panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost,
                "failed/unknown discount left stale payable or replayed/erased another visit");
        }
        else
        {
            h.AckNext();
            ScopedEnterHarness.Wait(()=>task.IsCompleted,"own discount receipt followed by offline readback attempt");
            task.GetAwaiter().GetResult();
            Require(history.Any(step=>ReferenceEquals(step.Command,command) &&
                SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,step.Result)),"missing own discount receipt");
            // Controlled authoritative paint after the held writer's terminal
            // receipt. No live SQL readback is claimed by this offline fixture.
            var persisted=original with {Rate=(double)rate,Standalone=original.Standalone! with {Totals=expected}};
            SqlContractDiscountCommand.RequireStandalonePersisted(original,rate,persisted);
            var observed=data with {DocumentTotals=expected};
            h.Set("_estimate",doc with {Totals=expected});h.Set("_scopedDiscountOriginal",persisted);
            h.Set("_scopedCursor",h.Cursor);h.Set("_scopedReadNonce",h.Nonce);h.Set("_costSummaryData",observed);
            var a=observed.Amounts;
            var paint=type.GetMethod("SummaryFillTiles",priv)!;
            Require((bool)paint.Invoke(page,[a.MaterialCost,a.MaterialSell,a.WorkCost,a.WorkSell,observed,a,false,0,1,1,null,
                (Func<bool>)(()=>true),null])!,"authoritative Summary paint refused");
            Require((rate==0m ? !panel.SummaryTileSellDetail.Text.Contains("К оплате") :
                panel.SummaryTileSellDetail.Text.Contains(Money.Format(paid)) && !panel.SummaryTileSellDetail.Text.Contains("предварительно")) &&
                panel.SummaryTileSellValue.Text==gross && panel.SummaryTileCostValue.Text==cost,
                "confirmed or cleared payable label was not canonical");
        }
        Console.WriteLine("PASS Summary final discount held FIFO: "+outcome+"; exact payable, receipt/rollback, gross/cost unchanged");
    }

    private static void Require(bool ok,string message)
    {if(!ok)throw new InvalidOperationException(message);}
}
