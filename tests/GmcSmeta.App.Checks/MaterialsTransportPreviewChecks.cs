using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class MaterialsTransportPreviewChecks
{
    // Controlled WPF callback boundary: no SQL, no synthetic receipt accepted
    // by the native writer, real Materials controls and canonical frame only.
    internal static void Run(EstimateView page)
    {
        const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From(a switch
        {
            SqlTotalsArticle.TransportCost=>5d,SqlTotalsArticle.TransportAmount=>10d,
            SqlTotalsArticle.PnrAmount=>5d,SqlTotalsArticle.SmrAmount=>100d,_=>0d
        })).ToArray();
        SqlTotalsArticleOriginal Original(bool staged=false)=> (SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal)
            .GetConstructors(Private).Single().Invoke([1L,9L,epoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),
                SqlWriteValue.From("sum"),true,SqlWriteValue.From(""),null,false,staged,false,false]);
        var original=Original();
        var totals=Totals.WithClientArticles(new ContractTotals(1,"kp","kp",22,350,100,0,0,0,2,10,5,7),false,10,5);
        var estimate=new EstimateDocument(1,"Test","KP","Object","Company","kp",22,false,false,"",1,2,[],[],totals)
            {SmrMode="sum",RoundRows=true,Statistics=EstimateReader.Statistics(totals)};
        CostMaterialsPosition[] rows=[new(11,2,null,"A","ea",2,100,40,null,"", "", "",false),
            new(12,2,null,"B","ea",3,50,20,null,"", "", "",false)];
        var data=new CostMaterialsData([(2L,"Section",false,null)],rows,10,5,false){TransportNoteJson=""};
        // Force native rounding to go through the same authoritative article
        // reducer; the preview cannot use raw dialog decimal strings instead.
        var command=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,original,Guid.NewGuid(),session,
            12.3456m,25.1256m,"",[],Guid.NewGuid());
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var frame=EstimateView.PrepareMaterialsTransportPreview(prepared,estimate,original,data)
            ??throw new Exception("Exact ordinary transport preview unavailable");
        decimal V(SqlTotalsArticle article)=>Money.FromDouble((double)command.Intent.Changes.Single(c=>c.Target==original.Target(article)).Desired.Value!);
        var nativeCost=V(SqlTotalsArticle.TransportCost);var nativeSale=V(SqlTotalsArticle.TransportAmount);
        Require(ReferenceEquals(frame.Before,data)&&ReferenceEquals(frame.After.Positions,rows)&&ReferenceEquals(frame.Document.Rows,estimate.Rows),
            "transport preview copied rows or lost exact display source");
        Require(frame.After.TransportAmount==nativeSale&&frame.After.TransportCost==nativeCost&&frame.Document.Totals.Transport==nativeSale,
            "native transport postimage differs from the accepted article values");
        var expectedContract=Totals.WithClientArticles(totals,false,nativeSale,totals.Pnr);
        Require(frame.Document.Totals==expectedContract&&totals.Transport==10&&data.TransportAmount==10&&data.TransportCost==5,
            "preview must not change native source and must include exact VAT/discount/contract total");
        Require(EstimateView.PrepareMaterialsTransportPreview(prepared,estimate,Original(staged:true),data) is null,
            "stage/linked owner must not borrow standalone preview");
        Require(EstimateView.PrepareMaterialsTransportPreview(prepared,estimate,original,data with {TransportCost=6m}) is null&&
            EstimateView.PrepareMaterialsTransportPreview(prepared,estimate,original,data with {TransportAmount=11m}) is null&&
            EstimateView.PrepareMaterialsTransportPreview(prepared,estimate,original,data with {TransportNoteJson="changed"}) is null,
            "changed native baseline must refuse display lease");
        var counts=MaterialsTileTotals.Count(rows);
        var view=(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        var button=(Button)view.FindName("MatTileTrans");button.ApplyTemplate();
        TextBlock Text(string name)=>(TextBlock)view.FindName(name);
        TextBlock TemplateText(string name)=>(TextBlock)button.Template.FindName(name,button);
        var rev=Text("MatTileRevValue");var cost=Text("MatTileCostValue");var margin=Text("MatTileMarginValue");
        var trans=TemplateText("MatTileTransValue");var caption=TemplateText("MatTileTransCaption");
        var label=Text("MatContractPreview");
        object Capture()=>new {Rev=rev.Text,Cost=cost.Text,Margin=margin.Text,Transport=trans.Text,Caption=caption.Text,
            Tooltip=button.ToolTip?.ToString(),Preview=label.Text,PreviewTip=label.ToolTip?.ToString(),label.Visibility};
        void PaintBaseline()
        {
            typeof(EstimateView).GetMethod("MaterialsFillTiles",Private)!.Invoke(page,[counts,data,null]);
            typeof(EstimateView).GetMethod("HideMaterialsContractPreview",Private)!.Invoke(page,null);
        }
        foreach(var outcome in new[]{PendingCellOutcome.Confirmed,PendingCellOutcome.Rejected,PendingCellOutcome.Uncertain})
        {
            PaintBaseline();var before=Capture();var lease=page.BindMaterialsTransportDisplay(frame,counts,()=>true);
            Require(Equals(Capture(),before),"visible values moved before FIFO admission");
            lease.Accepted(); // SQL ACK is deliberately NOT delivered yet.
            var shown=Capture();var (r,c,covered)=MaterialsTileTotals.IncludeTransport(counts,nativeSale,nativeCost);
            Require(rev.Text==Money.Format(r)&&cost.Text==Money.Format(c)&&margin.Text.StartsWith(Money.Format(covered-c),StringComparison.Ordinal)&&
                trans.Text.Contains(Money.Format(nativeCost),StringComparison.Ordinal)&&caption.Text.Contains(Money.Format(nativeSale),StringComparison.Ordinal)&&
                label.Visibility==Visibility.Visible&&label.Text.Contains(Money.Format(expectedContract.Total),StringComparison.Ordinal),
                "six dependent transport/customer/cost/margin/contract labels must paint before ACK");
            Require(label.ToolTip?.ToString()?.Contains(label.Text,StringComparison.Ordinal)==true&&
                label.ToolTip?.ToString()?.Contains(Money.Format(expectedContract.Vat),StringComparison.Ordinal)==true&&
                label.ToolTip?.ToString()?.Contains(Money.Format(expectedContract.DiscountAmount),StringComparison.Ordinal)==true,
                "provisional contract must carry exact VAT and discount");
            lease.Outcome(outcome);
            Require(Equals(Capture(),outcome==PendingCellOutcome.Confirmed?shown:before),"wrong confirmed/refused/unknown transport display state");
            lease.Accepted(); // duplicate admission notification must not repaint.
            Require(Equals(Capture(),outcome==PendingCellOutcome.Confirmed?shown:before),"settled transport preview repainted");
        }
        PaintBaseline();bool owns=true;
        var stale=page.BindMaterialsTransportDisplay(frame,counts,()=>owns);stale.Accepted();owns=false;
        PaintBaseline();rev.Text="new owner";var later=Capture();stale.Outcome(PendingCellOutcome.Uncertain);
        Require(Equals(Capture(),later),"old transport callback overwrote newer owner");
        PaintBaseline();
        Console.WriteLine("PASS ordinary Materials transport: exact 6 visible labels before ACK, confirmed/Rejected/Unknown and stale owner");
    }

    private static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
}
