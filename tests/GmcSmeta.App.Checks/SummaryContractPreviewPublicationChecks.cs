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
        SummarySystemTransferFrameChecks.Run();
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

    private static void Require(bool ok,string message)
    {if(!ok)throw new InvalidOperationException(message);}
}
