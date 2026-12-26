using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A real toolbar confirmation, held production FIFO and bound WPF grids.
// No SQL: ScopedEnterHarness substitutes only the execution transport.
internal static class SummarySystemTransferFrameChecks
{
    internal static void Run()
    {
        const int id=41,obj=14;
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        void Need(bool ok,string detail) {if(!ok)throw new InvalidOperationException("held system-transfer: "+detail);}
        EstimateRow Head(int sy,int order,decimal amount)=>new EstimateRow(RowKind.System,0,order,0,false,"","S"+sy,"",0,0,10,null,false,
            EstimateReader.SystemSmrNote(amount,null)){SystemId=sy,SystemSmrBasis=(amount,null)};
        EstimateRow Pos(int sy,int key,int order)=>new EstimateRow(RowKind.Position,1,order,key,false,key.ToString(),"P"+key,"u",1,10,10,null,false,""){SystemId=sy};
        var a=Head(7,0,0m);var b=Head(8,2,70m);var x=Pos(7,1,1);var y=Pos(8,2,3);
        var header=new ContractTotals(id,"kp","kp",0,20,70,90,90,0,2);
        var doc=new EstimateDocument(id,"Held transfer","kp","","","kp",0,false,false,"",2,2,[a,x,b,y],[x,y],header){
            RoundRows=true,SmrMode="systems",Statistics=EstimateReader.Statistics(header),
            NativeSectionOrders=new Dictionary<int,int?>{[7]=0,[8]=1},NativeSectionSources=new Dictionary<int,long?>{[7]=null,[8]=null}};
        Console.WriteLine("held transfer: opening offline WPF harness");
        using var h=new ScopedEnterHarness(doc);var page=h.Page;
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,priv)!.Invoke(page,args);
        Call("InitializeScopedEstimateFeed");
        _=((EstimateRowViewIndex)typeof(EstimateView).GetProperty("RowViewIndex",priv)!.GetValue(page)!).ByPositionId;
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlSystemSmrTransferCommand.FixtureKind,SqlTotalsArticleCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);
        var owner=new SqlSectionIdentity(id,obj,h.Cursor.ProtocolEpoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var values=SqlTotalsArticlePolicy.Articles.Select(_=>SqlWriteValue.From((object?)null)).ToArray();
        var original=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(priv).Single().Invoke(
            [(long)id,(long)obj,h.Cursor.ProtocolEpoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),SqlWriteValue.From("systems"),true,null,owner,false,false,false,false]);
        var transfer=(SqlSystemSmrTransferOriginal)typeof(SqlSystemSmrTransferOriginal).GetConstructors(priv).Single().Invoke(
            [original,new[]{new SqlSystemSmrTransfer.Entry(7,12m,SqlWriteValue.From((object?)null))},null,null,"exact-native-source",null]);
        var adapter=SqlSystemSmrTransferCommand.CreateOwnedSchema32(h.Nonce,transfer,Guid.NewGuid(),h.Session,Guid.NewGuid());
        var writer=SqlWriteExecutor.Prepare(adapter.Intent,adapter);
        Need(AcceptedMoneyImage.FromSystemTransfer(doc with {Rows=[a,x,b with {SystemSmrBasis=null},y]},transfer,writer,default) is null &&
            AcceptedMoneyImage.FromSystemTransfer(doc with {MoneyFromStages=true},transfer,writer,default) is null &&
            AcceptedMoneyImage.FromSystemTransfer(doc with {Locked=true},transfer,writer,default) is null,"incomplete/signed/derived image admitted");
        var panel=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        var totals=(EstimateTotalsPanel)Call("EnsureTotalsView")!;
        void Switch(string mode,bool seed=false)
        {
            if(seed)h.Set("_estimate",null);
            ((RadioButton)page.FindName(mode switch {"summary"=>"SummaryModeTab","estimate"=>"EstimateModeTab",_=>"TotalsModeTab"})).IsChecked=true;
            if(seed)h.Set("_estimate",doc);
            h.Window.UpdateLayout();
            Need(Equals(h.Get("_visibleEstimateMode"),mode),"blocked "+mode);
        }
        Switch("summary",true);
        var records=doc.PositionsInOrder.Select(r=>new CostSummaryRow(r.Id,r.SystemId,r.Name,r.Unit,1,"",5,10,0,0,
            false,false,true,true,5,10,null,null,false,5,false,false){ProcurementIdentityKnown=true}).ToArray();
        var data=new CostSummaryData([(7,"S7",false),(8,"S8",false)],records,[],[],70m){RoundClientRows=true,DocumentTotals=header};
        h.Set("_summaryMode","kp");h.Set("_costSummaryData",data);h.Set("_scopedSummaryTransfer",transfer);
        foreach(var name in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})h.Set(name,h.Cursor);
        h.Set("_summaryFeedKinds",kinds);h.Set("_summaryRevision",h.Get("_serverRevision"));Call("SummaryRebuild",false,null);
        Switch("totals",true);
        var t=SqlServerCostTotals.ProjectTotals(data.Amounts,header,0,false,false,true,0,0,0,0,0,0,0);
        Call("PublishScopedTotals",new SqlServerCostTotals.OwnedTotals(t,original,h.Cursor,kinds,false){Document=header},
            h.Cursor,h.Get("_serverRevision"),null,null);
        Switch("summary",true);h.Window.UpdateLayout();
        Console.WriteLine("held transfer: source and warm Totals mounted");
        var baseline=h.Get("_summaryAggregateBaseline");var bound=panel.SummaryGrid.ItemsSource;var tBound=totals.TotalsGrid.ItemsSource;
        Call("SummaryUpdateTransferButton");
        Need(panel.SummaryTransferSmrButton.IsEnabled,"real transfer button refused");
        bool confirmed=false;Exception? dialogError=null;
        var started=System.Diagnostics.Stopwatch.StartNew();
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>
        {
            var dialog=Application.Current.Windows.OfType<SummaryTransferConfirmDialog>()
                .SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,h.Window));
            if(dialog is null)return;
            try
            {
                if(started.Elapsed>TimeSpan.FromSeconds(5))
                    throw new TimeoutException("Timed out waiting for mounted transfer confirmation");
                confirmed=true;
                dialog.DialogResult=true;
            }
            catch(Exception ex){dialogError=ex;if(dialog.IsVisible)dialog.DialogResult=false;}
            finally {timer.Stop();}
        };
        Console.WriteLine("held transfer: clicking real confirmation");
        timer.Start();
        try {panel.SummaryTransferSmrButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        finally {timer.Stop();}
        if(dialogError is not null)throw new InvalidOperationException("Held transfer confirmation failed",dialogError);
        Need(confirmed,"confirmation did not open");
        Console.WriteLine("held transfer: confirmation returned");
        bool SourceShows(decimal sum)=>panel.SummaryTileWorkDetail.Text.Contains(Money.Format(sum),StringComparison.Ordinal);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && SourceShows(82m),"WPF transfer: 12 changed + 70 untouched");
        Need(confirmed && ReferenceEquals(doc,h.Get("_estimate")) && ReferenceEquals(baseline,h.Get("_summaryAggregateBaseline")) &&
            ReferenceEquals(bound,panel.SummaryGrid.ItemsSource),"preview replaced a writable source or recomputed the grid");
        var accepted=h.Get("_acceptedCellTab")!;
        var image=accepted.GetType().GetField("Image",priv)!.GetValue(accepted) as EstimateDocument;
        Need(image?.Totals.Smr==82m && image.Totals.Total==102m,"canonical image excludes untouched system");
        Switch("totals");
        ScopedEnterHarness.Wait(()=>totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Any(r=>r.SellDisplay==Money.Format(102m)) ||
            totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Any(r=>r.SellDisplay==Money.Format(82m)),"held Totals monetary row");
        Need(ReferenceEquals(tBound,totals.TotalsGrid.ItemsSource),"Totals grid replaced");
        Switch("estimate");
        ScopedEnterHarness.Wait(()=>((DataGrid)page.FindName("EstimateGrid")).Items.OfType<EditableEstimateRow>()
            .Any(r=>r.IsSystem && r.Source.SystemId==7 && r.DisplayNote==EstimateReader.SystemSmrNote(12m,null)),"held KP system note");
        Switch("summary");Need(SourceShows(82m) && ReferenceEquals(bound,panel.SummaryGrid.ItemsSource),"source return");
        Need(h.Submitted.Length==1 && ReferenceEquals(doc,h.Get("_estimate")),"unexpected retry or pre-ACK adoption");
        h.RejectNext();
        ScopedEnterHarness.Wait(()=>SourceShows(70m) && !SourceShows(82m),"refusal restores authoritative Summary");
        Need(h.Submitted.Length==1,"refusal replayed");
    }
}
