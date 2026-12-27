using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native WPF events, actual Totals page and its normal FIFO. Only the DB delegate is held.
internal static class TotalsEnterChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_TOTALS_ARTICLE_PREFIX_CHECK") == "1")
        {
            foreach (var end in new[] { "confirm", "reject", "unknown" }) Scenario(articleFrame:end);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TAB_DRAFT_CHECK") == "1")
        {
            Scenario(discardDraft:true);
            return;
        }
        Scenario(discardDraft:true); Scenario(failedDraft:true,reject:true);Scenario(failedDraft:true,unknown:true);Scenario(); Scenario(reject:true); Scenario(unknown:true); Scenario(locked:true); Scenario(linked:true); Scenario(headerSource:true);
    }

    private static void Scenario(bool reject=false,bool unknown=false,bool locked=false,bool linked=false,bool headerSource=false,bool discardDraft=false,bool failedDraft=false,string? articleFrame=null)
    {
        const int id=27, obj=14;
        var header=new ContractTotals(id,"kp","kp",0,100,10,117,117,0,1,4,3);
        var mode=headerSource ? "percent" : "sum";
        var position=new EstimateRow(RowKind.Position,1,1,31,false,"1","Материал","шт",1,100,100,50,false,""){ SystemId=8 };
        var doc=new EstimateDocument(id,"Fixture","КП","","","kp",0,false,locked,"",1,1,[position],[position],header)
            {SmrMode=mode,SmrPercent=headerSource ? 10m : 0m,RoundRows=true,MoneyFromStages=linked,Statistics=new(100,10,0)};
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        h.Window.Activate();
        if (discardDraft || articleFrame is not null)
        {
            // No published document during initial selection: do not start a DB read.
            h.Set("_estimate",null);
            ((RadioButton)page.FindName("TotalsModeTab")).IsChecked=true;
            var mounted=(EstimateTotalsPanel)typeof(EstimateView).GetMethod("EnsureTotalsView",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(page,null)!;
            h.WaitMountedCostGrid(mounted.TotalsGrid);
            h.Set("_estimate",doc);
        }
        else
        {
            h.Set("_visibleEstimateMode","totals");
            ((FrameworkElement)page.FindName("EstimateTablePanel")).Visibility=Visibility.Collapsed;
            ((FrameworkElement)page.FindName("TotalsPanel")).Visibility=Visibility.Visible;
        }
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        var cells=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!;
        h.Set("_scopedCells",Activator.CreateInstance(cells,priv|BindingFlags.Public,null,
            [new Dictionary<long,SqlNoteWriteBaseline>(),new Dictionary<(long,string),SqlScopedNumericCell>(),
             new Dictionary<(long,string),SqlNoteWriteBaseline>()],null));
        var view=(EstimateTotalsPanel)typeof(EstimateView).GetMethod("EnsureTotalsView",priv)!.Invoke(page,null)!;
        var kinds=new HashSet<string>{SqlTotalsArticleCommand.FixtureKind};
        h.Set("_scopedFeedKinds",kinds);
        var values=SqlTotalsArticlePolicy.Articles.Select(a=>SqlWriteValue.From((double)(a switch {
            SqlTotalsArticle.TransportAmount=>4,SqlTotalsArticle.PnrAmount=>3,SqlTotalsArticle.SmrAmount=>10,SqlTotalsArticle.SmrPercent when headerSource=>10,_=>0}))).ToArray();
        var original=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(priv).Single().Invoke(
            [(long)id,(long)obj,h.Cursor.ProtocolEpoch,SqlWriteValue.From("kp"),values,SqlWriteValue.From(locked),
                SqlWriteValue.From(mode),true,null,null,false,linked,false,false]);
        var data=SqlServerCostTotals.ProjectTotals(new(50,0,5,0,0,0,100,10),header,0,false,locked,!locked && !headerSource,0,3,0,4,0,0,0);
        var pub=new SqlServerCostTotals.OwnedTotals(data,original,h.Cursor,kinds,false){Document=header};
        typeof(EstimateView).GetMethod("PublishScopedTotals",priv)!.Invoke(page,[pub,h.Cursor,h.Get("_serverRevision"),null,null]);
        var grid=view.TotalsGrid; var source=grid.ItemsSource;
        h.Window.UpdateLayout();
        var rows=grid.Items.OfType<EstimateView.TotalsRow>().ToDictionary(r=>r.Key.Length>0?r.Key:r.Kind);

        if(headerSource)
        {
            // Warm native seven-line publication, no opening Summary or SQL transport.
            h.Set("_scopedArticleOriginal",original);
            h.Set("_estimate",null); page.RetentionCostMode("estimate"); h.Set("_estimate",doc);
            typeof(EstimateView).GetMethod("PublishEstimateMoney",priv)!.Invoke(page,[doc,false]);
            typeof(EstimateView).GetMethod("SetSmrControls",priv)!.Invoke(page,[doc]);
            var pnr=(TextBox)page.FindName("PnrEdit"); h.Window.UpdateLayout();
            Check(pnr.Focus(),"native КП footer focus"); pnr.Text="13";
            pnr.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(pnr)!,Environment.TickCount,Key.Enter)
                {RoutedEvent=Keyboard.KeyDownEvent});
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"native КП PNR writer held");
            Check(h.Submitted[0].Intent.Changes.Single().Target.Field=="pnr_amount","wrong header writer");
            ((RadioButton)page.FindName("TotalsModeTab")).IsChecked=true;
            ScopedEnterHarness.Wait(()=>view.TotalsTileSellValue.Text==Money.Format(127m),"held header on warm Итоги");
            Check(ReferenceEquals(grid.ItemsSource,source) && rows["pnr"].SellDisplay==Money.Format(13m) &&
                rows["mat"].SellDisplay==Money.Format(100m) && h.Submitted.Length==1 &&
                ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0,"warm projection changed rows, receipts or Undo");
            var tab=h.Get("_acceptedCellTab")!;
            Check(tab.GetType().GetField("SummaryAmounts",priv)!.GetValue(tab) is null && pub.Opening is null,
                "article projection rebuilt the unrelated Summary");
            h.RejectNext(); ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"definitive rejection");
            Check(h.Submitted.Length==1 && h.Get("_serverConflict") is true && view.TotalsTileSellValue.Text==Money.Format(117m),
                "refused header left its prediction on Итоги");
            return;
        }

        DataGridCell Select(string key,string field)
        {
            var row=rows[key];var column=grid.Columns.Single(c=>c.SortMemberPath==field);
            grid.ScrollIntoView(row,column); grid.UpdateLayout(); grid.CurrentCell=new(row,column);
            for(DependencyObject? node=column.GetCellContent(row);node is not null;node=VisualTreeHelper.GetParent(node))
                if(node is DataGridCell cell) { Check(cell.Focus(),"no focus: "+key+"/"+field);return cell; }
            throw new Exception("Unrealized Totals cell: "+key+"/"+field);
        }
        bool Type(DataGridCell cell,string input)
        {
            var args=new TextCompositionEventArgs(Keyboard.PrimaryDevice,new TextComposition(InputManager.Current,cell,input))
                {RoutedEvent=TextCompositionManager.PreviewTextInputEvent};
            cell.RaiseEvent(args); grid.UpdateLayout();
            return args.Handled && cell.IsEditing && GridEditInteraction.FindTextEditor(cell) is { } editor && editor.Text==input;
        }
        if (articleFrame is not null)
        {
            var keys = new[] { "pnr", "trans", "other" };
            var native = new[] { "pnr_cost", "transport_cost", "other_cost" };
            var inputs = new[] { 13, 24, 11 };
            var installed = typeof(EstimateView.TotalsRow).GetField("_pendingFigures",priv)!;
            var figures = new object?[keys.Length];
            var baseline = data.ArticleSubtotals();
            var subtotal = baseline.Cost;
            var baselineMargin = rows["total"].MarginText;
            var initialMargin = keys.Select(k=>rows[k].MarginText).ToArray();
            for (int i=0; i<keys.Length; i++)
            {
                Check(Type(Select(keys[i],"cost"),inputs[i].ToString()),"independent cost editor blocked: "+keys[i]);
                ScopedEnterHarness.Enter(grid);
                if (i==0) ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"first cost dispatch");
                subtotal+=inputs[i];
                figures[i]=installed.GetValue(rows[keys[i]]);
                Check(figures[i] is not null && rows[keys[i]].CostDisplay==Money.Format(inputs[i]) &&
                    rows["total"].CostDisplay==Money.Format(subtotal) && view.TotalsTileCostValue.Text==Money.Format(subtotal) &&
                    view.TotalsTileSellValue.Text==Money.Format(baseline.Sell) && h.Submitted.Length==1 &&
                    ReferenceEquals(grid.ItemsSource,source),"stale/missing pre-ACK figures or concurrent SQL");
                for (int j=0; j<i; j++) Check(ReferenceEquals(figures[j],installed.GetValue(rows[keys[j]])),
                    "reformatted an unchanged prefix article: "+keys[j]);
            }
            if (articleFrame=="confirm")
            {
                var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                for (int i=0; i<keys.Length; i++)
                {
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next exact cost receipt");
                    var command=h.Submitted[i]; var change=command.Intent.Changes.Single();
                    Check(change.Target.Field==native[i] && change.Expected.MatchesNative(0d) &&
                        change.Desired.MatchesNative((double)inputs[i]),"wrong native input or FIFO order");
                    h.AckNext();
                    ScopedEnterHarness.Wait(()=>history.Any(step=>ReferenceEquals(step.Command,command) &&
                        SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,step.Result)),"own confirmed cost receipt");
                }
            }
            else
            {
                h.RejectNext(articleFrame=="unknown");
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"cost refusal/unknown settled");
                Check(h.Submitted.Length==1 && ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0 &&
                    rows["total"].CostDisplay==Money.Format(baseline.Cost) && rows["total"].MarginText==baselineMargin &&
                    view.TotalsTileCostValue.Text==Money.Format(baseline.Cost) &&
                    keys.Select(k=>rows[k].MarginText).SequenceEqual(initialMargin) &&
                    keys.All(k=>installed.GetValue(rows[k]) is null),"stale cost overlay, suffix replay or fabricated Undo");
            }
            Console.WriteLine("PASS Totals independent article prefix: "+articleFrame+"; three accepted edits pre-ACK, one distinct article built per step");
            return;
        }

        Check(Type(Select("pnr","sell"),"13")==(!locked && !linked),"PNR keyboard entry or signed/linked guard");
        if(locked || linked) {Check(h.Submitted.Length==0,"protected amount was dispatched");return;}
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"first Totals article dispatched");
        var first=h.Submitted.Single();var a=first.Intent.Changes.Single();
        Check(a.Target.Field=="pnr_amount" && a.Expected.MatchesNative(3d) && a.Desired.MatchesNative(13d),"wrong first source");
        Check(Type(Select("trans","sell"),"24"),"next first character lost while PNR writer is held");
        if(failedDraft)
        {
            h.FailWithUnsubmittedCostDraft(grid,null,"transport_amount","24",unknown);
            Check(view.TotalsTileSellValue.Text==Money.Format(117m),"failed first article must not keep derived totals");
            return;
        }
        if(discardDraft)
        {
            h.DiscardGridDraftAndSwitch(grid,"EstimateModeTab","estimate",()=>rows["pnr"].SellDisplay==Money.Format(13m),preview:false);
            return;
        }
        ScopedEnterHarness.Enter(grid);
        Check(ReferenceEquals(grid.ItemsSource,source) && h.Submitted.Length==1 && rows["pnr"].SellDisplay==Money.Format(13m) &&
            rows["trans"].SellDisplay==Money.Format(24m) && view.TotalsTileSellValue.Text==Money.Format(147m),"pending rows, total or FIFO");
        if(reject || unknown)
        {
            h.RejectNext(unknown);
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"failed Totals FIFO completed without replay");
            Check(view.TotalsTileSellValue.Text==Money.Format(117m),"refusal kept predicted total");
            Check(!Type(Select("reserve","cost"),"9") && h.Submitted.Length==1,"sent an overlapping or unproved suffix after failure");
            return;
        }
        h.AckNext();
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==2,"transport after own PNR");
        var b=h.Submitted[1].Intent.Changes.Single();
        Check(b.Target.Field=="transport_amount" && b.Expected.MatchesNative(4d) && b.Desired.MatchesNative(24d) &&
            h.Submitted[1].Intent.OperationId!=first.Intent.OperationId,"transport did not retain its own original/receipt");
        h.AckNext();
        using var read=h.HoldConfirmedReadback();
        Check(!Type(Select("mat","sell"),"999") && !read.IsCancellationRequested,"ineligible row disturbed required readback");
        Check(!Type(Select("pnr","sell"),"31") && !read.IsCancellationRequested,"repeat stole the readback of its own native target");
        var target=Select("reserve","cost");
        var click=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent};
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(click,1);
        target.RaiseEvent(click);grid.UpdateLayout();
        Check(!target.IsEditing && !grid.BeginEdit(click) && !read.IsCancellationRequested,
            "a single click must not start an edit or disturb the required readback");
        Check(Type(target,"9") && read.IsCancellationRequested,"first digit waited for confirmed readback");
        h.FinishObsoleteRead(read);
        Check(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))?.Text=="9","obsolete read displaced the new editor");
        ScopedEnterHarness.Enter(grid);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==3,"reserve after held read");
        Check(h.Submitted[2].Intent.Changes.Single().Target.Field=="reserve_cost" &&
            rows["reserve"].CostDisplay==Money.Format(9m),"wrong resumed field or lost visible price");
        h.AckNext();
    }

    private static void Check(bool ok,string message) { if(!ok)throw new Exception("Totals Enter: "+message); }
}
