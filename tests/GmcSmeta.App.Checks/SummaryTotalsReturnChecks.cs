using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Real warm WPF panels, current feed visibility observers, held native FIFO.
// This does not open a database or substitute an editor's original.
internal static class SummaryTotalsReturnChecks
{
    private const BindingFlags Priv=BindingFlags.Instance|BindingFlags.NonPublic;
    internal static void Run()
    {
        EqualFiguresReplaceOwner();
        foreach(bool sourceSummary in new[]{true,false})
            foreach(var outcome in new[]{"ack","reject","unknown"}) Scenario(sourceSummary,outcome);
    }

    private static void EqualFiguresReplaceOwner()
    {
        var row=new EstimateView.TotalsRow {SellText="1"};
        var first=new EstimateView.TotalsRow {SellText="2"};
        var next=new EstimateView.TotalsRow {SellText="2"};
        var notify=new List<string?>();
        row.PropertyChanged+=(_,e)=>notify.Add(e.PropertyName);
        row.SetPendingFigures(first);
        row.SetPendingFigures(next);
        row.ClearPendingFigures(first);
        if(row.SellDisplay!="2" || !notify.SequenceEqual(new[]{"SellDisplay"}))
            throw new InvalidOperationException("Identical paint did not replace just the display owner");
        row.ClearPendingFigures(next);
        if(row.SellDisplay!="1" || !notify.SequenceEqual(new[]{"SellDisplay","SellDisplay"}))
            throw new InvalidOperationException("The owning token did not restore the confirmed row");
    }

    private static void Scenario(bool sourceSummary,string outcome)
    {
        const int id=41,obj=14,system=7;
        var roots=Enumerable.Range(1,4).Select(n=>new EstimateRow(RowKind.Position,1,n,n,false,n.ToString(),"Узел "+n,"шт",2,10,20,5,false,""){SystemId=system}).ToArray();
        var head=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,80,null,false,""){SystemId=system};
        var header=new ContractTotals(id,"kp","kp",0,80,0,83,83,0,4,0,3);
        var doc=new EstimateDocument(id,"Fixture","КП","","","kp",0,false,false,"",1,4,[head,..roots],roots,header)
        {
            RoundRows=true,SmrMode="sum",Statistics=new(80,0,0),NativeSectionOrders=new Dictionary<int,int?>{[system]=0},
            NativeSectionSources=new Dictionary<int,long?>{[system]=null},NativePositionOrders=roots.ToDictionary(r=>r.Id,r=>(system,(int?)null,(int?)(r.Id-1),(long?)null,(bool?)false))
        };
        using var h=new ScopedEnterHarness(doc); var page=h.Page;
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,Priv)!.Invoke(page,args);
        void Check(bool ok,string detail)
        { if(!ok)throw new InvalidOperationException($"Summary/Totals return {sourceSummary}/{outcome}: {detail}"); }
        // The offline harness binds the isolated nonce after its fake opener;
        // attach the exact production visibility observers for this check.
        Call("InitializeScopedEstimateFeed");
        var kinds=new HashSet<string>{SqlPurchasePriceKeyCommand.FixtureKind,SqlSchema32NoteCommand.CommandKind,SqlTotalsArticleCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var r in roots)
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                numbers.Add((r.Id,f),ScopedEnterHarness.Number(h.Cursor,id,obj,r,f,v,noCatalog:true));
        var cells=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!.GetConstructors(Priv|BindingFlags.Public).Single(c=>c.GetParameters().Length==3)
            .Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells",cells);h.Set("_scopedSummaryNumbers",cells);
        var summary=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        var totals=(EstimateTotalsPanel)Call("EnsureTotalsView")!;
        void Switch(string mode,bool seed=false)
        {
            if(seed)h.Set("_estimate",null);
            ((RadioButton)page.FindName(mode=="summary"?"SummaryModeTab":"TotalsModeTab")).IsChecked=true;
            if(seed)h.Set("_estimate",doc);
            Check((string?)h.Get("_visibleEstimateMode")==mode, "pending confirmation pinned sibling navigation");
            h.Window.UpdateLayout();
        }
        Switch("summary",true);
        var records=roots.Select(row=>new CostSummaryRow(row.Id,system,row.Name,row.Unit,row.Qty,"",row.Qty*5,row.Amount,0,0,
            false,false,true,true,5,row.Price,null,null,false,5,false,false){ProcurementIdentityKnown=true}).ToArray();
        var data=new CostSummaryData([(system,"Раздел",false)],records,[("ПНР",0m,3m,"pnr"),("Транспорт",0m,0m,"trans")],[],0)
            {RoundClientRows=true,DocumentTotals=header};
        var suppliers=roots.ToDictionary(r=>(long)r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(0,null,"",null,system,obj,r.Name,r.Unit,"",null));
        h.Set("_scopedSummarySuppliers",suppliers);h.Set("_summaryMode","kp");h.Set("_costSummaryData",data);
        foreach(var k in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"}) h.Set(k,h.Cursor);
        h.Set("_summaryFeedKinds",kinds);h.Set("_summaryRevision",h.Get("_serverRevision"));Call("SummaryRebuild",false,null);
        Switch("totals",true);
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From((double)(a==SqlTotalsArticle.PnrAmount?3:0))).ToArray();
        var original=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(Priv).Single().Invoke(
            [(long)id,(long)obj,h.Cursor.ProtocolEpoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(false),SqlWriteValue.From("sum"),true,null,null,false,false,false,false]);
        var totalData=SqlServerCostTotals.ProjectTotals(CostSummaryAmounts.Calculate(data),header,0,false,false,true,0,3,0,0,0,0,0);
        var publication=new SqlServerCostTotals.OwnedTotals(totalData,original,h.Cursor,kinds,false){Document=header};
        Call("PublishScopedTotals",publication,h.Cursor,h.Get("_serverRevision"),null,null);
        var sRows=summary.SummaryGrid.ItemsSource;var tRows=totals.TotalsGrid.ItemsSource;
        if(sourceSummary)Switch("summary",true);
        var source=sourceSummary?"summary":"totals";var target=sourceSummary?"totals":"summary";
        h.Window.Activate();h.Window.UpdateLayout();
        var row=summary.SummaryGrid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos" && r.PositionId==1);
        var totalRow=totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="pnr");
        // Compare WPF's actual binding invalidations against each displayed value.
        // A sale change may repaint margin/total, but not a single unchanged cell.
        var observed=new Dictionary<(EstimateView.TotalsRow Row,string Field),object?>();
        var duplicate=new List<string>();
        var transitions=0;
        var properties=new[]{"CostDisplay","SellDisplay","MarginText","PctText","MarginNeg"}
            .ToDictionary(name=>name,name=>typeof(EstimateView.TotalsRow).GetProperty(name)!);
        foreach(var bound in totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>())
        {
            foreach(var (name,property) in properties)observed[(bound,name)]=property.GetValue(bound);
            bound.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName is not {} name || !properties.TryGetValue(name,out var property))return;
                var next=property.GetValue(bound);
                if(Equals(observed[(bound,name)],next))duplicate.Add(bound.Key+"/"+name);
                observed[(bound,name)]=next;
                transitions++;
            };
        }
        var materialLine=totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="mat");
        var subtotal=totals.TotalsGrid.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.IsSubtotal);
        var grid=sourceSummary?summary.SummaryGrid:totals.TotalsGrid;
        var column=grid.Columns.Single(c=>c.SortMemberPath==(sourceSummary?"m_uprice":"sell"));
        var editor=ScopedEnterHarness.Begin(grid,sourceSummary?(object)row:totalRow,column)??throw new InvalidOperationException("Missing real source editor");
        editor.Text=sourceSummary?"15":"13";ScopedEnterHarness.Enter(grid);
        var firstBurst=h.Get("_scopedCellBurst");
        // Synchronous round trip before the Summary worker can publish locally.
        Switch(target);Switch(source);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 && (sourceSummary?summary.SummaryTileSellValue.Text:totals.TotalsTileSellValue.Text)==Money.Format(93),"returned source after local worker, SQL still held");
        Check(ReferenceEquals(firstBurst,h.Get("_scopedCellBurst")) && ReferenceEquals(sRows,summary.SummaryGrid.ItemsSource) &&
            ReferenceEquals(tRows,totals.TotalsGrid.ItemsSource),"own return replaced its bound native row owner");
        var first=h.Submitted.Single();
        Check(first.Intent.Changes.Any(c=>c.Target.Field==(sourceSummary?"price":"pnr_amount") && c.Expected.MatchesNative(sourceSummary?10d:3d) && c.Desired.MatchesNative(sourceSummary?15d:13d)),"wrong native command");
        Switch(target);
        ScopedEnterHarness.Wait(()=>(sourceSummary?totals.TotalsTileSellValue.Text:summary.SummaryTileSellValue.Text)==Money.Format(93),"same accepted money on warm sibling while native writer held");
        if(sourceSummary)Check(materialLine.SellDisplay==Money.Format(90) && subtotal.SellDisplay==Money.Format(93) &&
            totalRow.SellDisplay==Money.Format(3),"wrong material, subtotal or unchanged PNR row on sibling");
        Switch(source);
        Check((sourceSummary?summary.SummaryTileSellValue.Text:totals.TotalsTileSellValue.Text)==Money.Format(93) && h.Submitted.Length==1,
            "return after completed preview lost source values or dispatched again");
        Switch(target);
        if(outcome=="ack")
        {
            h.AckNext();
            // The writer's source is hidden. Retain the receipt for the mandatory
            // refresh, not an input-continuation read lease on the unrelated grid.
            // Observe the actual collector before its queued Background refresh.
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var frame=new System.Windows.Threading.DispatcherFrame();
            void Poll()
            {
                if(h.Get("_scopedWritePending") is false || watch.Elapsed>TimeSpan.FromSeconds(5))frame.Continue=false;
                else page.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,(Action)Poll);
            }
            page.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,(Action)Poll);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
            Check(h.Get("_scopedWritePending") is false && h.Get("_saveAwaitingReadback") is true &&
                h.Get("_inputReadback") is null && h.Get("_scopedCellReadbacks") is System.Collections.IDictionary proofs &&
                proofs.Count==1 && history.Count==1 && ReferenceEquals(history[0].Command,first) &&
                SqlWriteReceipt.IsConfirmed(h.Session,first.Intent,history[0].Result) && h.Submitted.Single()==first,
                "missing own receipt/mandatory readback/history or extra write on return");
        }
        else
        {
            h.RejectNext(outcome=="unknown");ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"failure while source hidden");
            Check(h.Submitted.Length==1 && ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0 && h.Get("_serverConflict") is true,
                "failure/reconciliation replayed write or invented Undo");
            Check(summary.SummaryTileSellValue.Text==Money.Format(83) && totals.TotalsTileSellValue.Text==Money.Format(83),"hidden/visible failed forecast still shown");
            if(sourceSummary)Check(materialLine.SellDisplay==Money.Format(80) && subtotal.SellDisplay==Money.Format(83) &&
                totalRow.SellDisplay==Money.Format(3),"lost native row/untouched article after source failure");
            if(!sourceSummary)Check(totalRow.SellDisplay==(outcome=="unknown"?Money.Format(13)+" ?":Money.Format(3)),"hidden scalar was not settled by its own token");
        }
        Check(transitions>0 && duplicate.Count==0,"unchanged Totals bindings invalidated: "+string.Join(",",duplicate));
        Check(observed.All(pair=>Equals(pair.Value,properties[pair.Key.Field].GetValue(pair.Key.Row))),"a changed Totals binding was not notified");
        Console.WriteLine($"PASS Summary/Totals held return {source}/{outcome}: native owner, warm views, no replay; changed={transitions}, redundant={duplicate.Count}");
    }
}
