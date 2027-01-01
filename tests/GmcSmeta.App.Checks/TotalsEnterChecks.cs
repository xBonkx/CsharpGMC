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
        if (Environment.GetEnvironmentVariable("GMC_A1347_HEADER_DRAFT") == "1")
        {
            ScopedEstimateEnterChecks.RunA1347Isolated(()=>Scenario(headerSource:true,headerDraft:true));
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TOTALS_EXPENSE_RESTORE_CHECK") == "1")
        {
            foreach (var end in new[] { "confirm", "reject", "unknown" }) Scenario(articleFrame:end, restoreBaseline:true);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TOTALS_ARTICLE_PROOF_CHECK") == "1")
        {
            foreach (var end in new[] { "confirm", "reject", "unknown" }) Scenario(articleProof:end);
            return;
        }
        if (Environment.GetEnvironmentVariable("GMC_TOTALS_MIXED_FRAME_CHECK") == "1")
        {
            foreach (var frame in new[] { "intact", "displaced", "unproved" }) Scenario(mixedFrame:frame);
            return;
        }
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

    private static void Scenario(bool reject=false,bool unknown=false,bool locked=false,bool linked=false,bool headerSource=false,bool discardDraft=false,bool failedDraft=false,string? articleFrame=null,string? mixedFrame=null,string? articleProof=null,bool restoreBaseline=false,bool headerDraft=false)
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
        if (discardDraft || articleFrame is not null || mixedFrame is not null || articleProof is not null)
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
        var counted = restoreBaseline ? new TotalsOpeningChecks.CountedLines(data.Lines) : null;
        if (counted is not null) data = data with { Lines = counted };
        var pub=new SqlServerCostTotals.OwnedTotals(data,original,h.Cursor,kinds,false){Document=header};
        typeof(EstimateView).GetMethod("PublishScopedTotals",priv)!.Invoke(page,[pub,h.Cursor,h.Get("_serverRevision"),null,null]);
        var grid=view.TotalsGrid; var source=grid.ItemsSource;
        h.Window.UpdateLayout();
        var rows=grid.Items.OfType<EstimateView.TotalsRow>().ToDictionary(r=>r.Key.Length>0?r.Key:r.Kind);

        if (mixedFrame is not null)
        {
            // Frame-only controlled check: use the real mounted Totals
            // projection and its canonical preview, no fabricated SQL receipt.
            // OwnedPnrQuantityChecks separately drives the live mixed FIFO.
            var type=typeof(EstimateView);
            var pendingType=type.GetNestedType("TotalsPendingDisplay",BindingFlags.NonPublic)!;
            var inputType=type.GetNestedType("TotalsTransportInput",BindingFlags.NonPublic)!;
            var cellType=type.GetNestedType("TotalsBatchCell",BindingFlags.NonPublic)!;
            object New(Type t,params object?[] parameters)=>t.GetConstructors(priv|BindingFlags.Public)
                .Single(c=>c.GetParameters().Length==parameters.Length && c.GetParameters()[0].ParameterType!=t).Invoke(parameters);
            var pending=New(pendingType,rows["pnr"]);
            var batchProperty=pendingType.GetProperty("Batch",priv)!;
            var batch=(System.Collections.IList)Activator.CreateInstance(batchProperty.PropertyType)!;
            batchProperty.SetValue(pending,batch);
            h.Set("_totalsPendingDisplay",pending);
            var sellColumn=grid.Columns.Single(c=>c.SortMemberPath=="sell");
            var installed=typeof(EstimateView.TotalsRow).GetField("_pendingFigures",priv)!;
            var project=type.GetMethod("PreviewDirectTotalsTiles",priv)!;
            var owns=(Func<bool>)(()=>ReferenceEquals(h.Get("_totalsPendingDisplay"),pending));
            var root=data.PreviewLine("mat","sell",135m);
            void Paint(string key,SqlTotalsArticle kind,decimal value,CostTotalsData basis,int count,bool exact)
            {
                batch.Add(New(cellType,rows[key],"sell",value));
                var transport=New(inputType,rows[key],sellColumn,original,kind,true,owns,owns,owns);
                project.Invoke(page,[transport,"sell",value,pending,owns,basis,count,true,exact,null]);
            }
            Paint("pnr",SqlTotalsArticle.PnrAmount,13m,root,0,false);
            var prefix=root.PreviewLine("pnr","sell",13m);
            var unchanged=rows.Values.Where(r=>r.Kind=="line" && r.Key!="trans")
                .Select(r=>(Row:r,Figure:installed.GetValue(r))).ToArray();
            Check(unchanged.Length==6 && unchanged.All(p=>p.Figure is not null) &&
                rows["mat"].SellDisplay==Money.Format(135m) && rows["pnr"].SellDisplay==Money.Format(13m),
                "first mixed root frame incomplete");
            if(mixedFrame=="displaced") rows["mat"].SetPendingFigures(null);
            Paint("trans",SqlTotalsArticle.TransportAmount,24m,prefix,1,mixedFrame!="unproved");
            var expected=prefix.PreviewLine("trans","sell",24m);
            var retained=unchanged.Count(p=>ReferenceEquals(p.Figure,installed.GetValue(p.Row)));
            Check(retained==(mixedFrame=="intact" ? 6 : 0),"mixed frame reuse/fallback count: "+retained);
            Check(rows["mat"].SellDisplay==Money.Format(135m) && rows["pnr"].SellDisplay==Money.Format(13m) &&
                rows["trans"].SellDisplay==Money.Format(24m) && rows["total"].SellDisplay==Money.Format(expected.ArticleSubtotals().Sell) &&
                view.TotalsTileSellValue.Text==Money.Format(expected.Total) &&
                ReferenceEquals(grid.ItemsSource,source) && h.Submitted.Length==0,"wrong mixed frame canonical figures");
            type.GetMethod("ClearTotalsPendingDisplay",priv)!.Invoke(page,[pending]);
            Check(rows.Values.All(r=>installed.GetValue(r) is null) &&
                view.TotalsTileSellValue.Text==Money.Format(data.Total) && rows["mat"].SellDisplay==Money.Format(100m) &&
                rows["pnr"].SellDisplay==Money.Format(3m) && rows["trans"].SellDisplay==Money.Format(4m) &&
                ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0,"mixed frame retained rejected figures or invented history");
            Console.WriteLine("PASS mixed Totals frame "+mixedFrame+": retained article figures "+retained+"/6, canonical rollback");
            return;
        }

        if(headerSource)
        {
            // Warm native seven-line publication, no opening Summary or SQL transport.
            h.Set("_scopedArticleOriginal",original);
            h.Set("_estimate",null); page.RetentionCostMode("estimate"); h.Set("_estimate",doc);
            typeof(EstimateView).GetMethod("PublishEstimateMoney",priv)!.Invoke(page,[doc,false,false,false,null]);
            typeof(EstimateView).GetMethod("SetSmrControls",priv)!.Invoke(page,[doc]);
            var pnr=(TextBox)page.FindName("PnrEdit"); h.Window.UpdateLayout();
            Check(pnr.Focus(),"native КП footer focus"); pnr.Text="13";
            pnr.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(pnr)!,Environment.TickCount,Key.Enter)
                {RoutedEvent=Keyboard.KeyDownEvent});
            ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"native КП PNR writer held");
            Check(h.Submitted[0].Intent.Changes.Single().Target.Field=="pnr_amount","wrong header writer");
            int headerLost=0,headerKeyboardLost=0;
            if(headerDraft)
            {
                var acceptedCommand=h.Submitted[0];var acceptedBurst=h.Get("_scopedCellBurst");
                var image=typeof(EstimateView).GetProperty("CurrentHeaderPreview",priv)!.GetValue(page) as EstimateDocument;
                Check(image?.Totals.Pnr==13m&&pnr.IsVisible&&pnr.IsEnabled&&!pnr.IsReadOnly&&pnr.Focus()&&
                    pnr.IsKeyboardFocusWithin,"A1347 real PNR afterimage/editor unavailable");
                pnr.Text="777";
                var draftTab=(RadioButton)page.FindName("TotalsModeTab");
                RoutedEventHandler lost=(_,_)=>headerLost++;
                KeyboardFocusChangedEventHandler keyboardLost=(_,_)=>headerKeyboardLost++;
                pnr.LostFocus+=lost;pnr.LostKeyboardFocus+=keyboardLost;
                try
                {
                    // Real WPF focus transfer invokes the actual preview guard
                    // and then LostFocus on the old footer editor.
                    Check(draftTab.Focus()&&draftTab.IsKeyboardFocusWithin&&!pnr.IsKeyboardFocusWithin&&
                        headerLost>0&&headerKeyboardLost>0&&NumberText.Parse(pnr.Text)==13m&&h.Submitted.Length==1&&
                        ReferenceEquals(h.Submitted[0],acceptedCommand)&&ReferenceEquals(h.Get("_scopedCellBurst"),acceptedBurst)&&
                        ReferenceEquals(typeof(EstimateView).GetProperty("CurrentHeaderPreview",priv)!.GetValue(page),image),
                        "A1347 actual LostFocus restored stale header or retired accepted PNR");
                }
                finally{pnr.LostFocus-=lost;pnr.LostKeyboardFocus-=keyboardLost;}
            }
            ((RadioButton)page.FindName("TotalsModeTab")).IsChecked=true;
            ScopedEnterHarness.Wait(()=>view.TotalsTileSellValue.Text==Money.Format(127m),"held header on warm Итоги");
            Check(ReferenceEquals(grid.ItemsSource,source) && rows["pnr"].SellDisplay==Money.Format(13m) &&
                rows["mat"].SellDisplay==Money.Format(100m) && h.Submitted.Length==1 &&
                ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0,"warm projection changed rows, receipts or Undo");
            var tab=h.Get("_acceptedCellTab")!;
            Check(tab.GetType().GetField("SummaryAmounts",priv)!.GetValue(tab) is null && pub.Opening is null,
                "article projection rebuilt the unrelated Summary");
            if(headerDraft)
            {
                Check(NumberText.Parse(pnr.Text)==13m&&h.Submitted.Length==1&&
                    Equals(h.Get("_visibleEstimateMode"),"totals")&&view.IsVisible,
                    "A1347 header LostFocus replayed the draft or lost its native afterimage");
                Console.WriteLine($"A1347_HEADER_DRAFT_PASS actual_preview_focus=true lost_focus={headerLost} lost_keyboard={headerKeyboardLost} accepted_pnr=13 draft=777 restored=13 submissions=1");
            }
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
        if (articleProof is not null)
        {
            var type=typeof(EstimateView);
            var baseline=data.ArticleSubtotals().Sell;
            var subtotal=baseline;
            const string matchPhase="totals_opening_article_match";
            var openingMatches=0;
            void Observe(string phase,double elapsed) { if(phase==matchPhase) openingMatches++; }
            foreach (var item in new[] { (Key:"pnr",Kind:SqlTotalsArticle.PnrAmount,Before:3m,After:13m),
                (Key:"trans",Kind:SqlTotalsArticle.TransportAmount,Before:4m,After:24m) })
            {
                Check(Type(Select(item.Key,"sell"),item.After.ToString()),"next independent article editor");
                if(item.Key=="pnr")
                {
                    // Same native publication -> no second computation; a new
                    // publication token with identical figures still requires proof.
                    var transport=h.Get("_totalsTransportInput")!;
                    var matches=type.GetMethod("OpeningArticleMatches",priv)!;
                    var capture=type.GetMethod("CaptureProvenTotalsArticle",priv)!;
                    var args=new object?[]{data,rows[item.Key],"sell",original,item.Kind,null};
                    using(GridEditInteraction.ObserveInputPhases(grid,Observe))
                    {
                        openingMatches=0;
                        Check((bool)matches.Invoke(page,args)! && openingMatches==1,"native opening proof");
                        args[^1]=capture.Invoke(page,[transport,"sell"]);
                        Check(args[^1] is not null && (bool)matches.Invoke(page,args)! && openingMatches==1,"same cut recomputed");
                        h.Set("_totalsPublishedRead",pub with {});
                        try { Check((bool)matches.Invoke(page,args)! && openingMatches==2,"displaced publication reused proof"); }
                        finally { h.Set("_totalsPublishedRead",pub); }
                    }
                }
                openingMatches=0;
                using(GridEditInteraction.ObserveInputPhases(grid,Observe)) ScopedEnterHarness.Enter(grid);
                Check(openingMatches==1,"one opening equality check per Enter, got "+openingMatches);
                subtotal+=item.After-item.Before;
                ScopedEnterHarness.Wait(()=>h.Submitted.Length==1,"held first writer");
                Check(rows[item.Key].SellDisplay==Money.Format(item.After) &&
                    rows["total"].SellDisplay==Money.Format(subtotal) && view.TotalsTileSellValue.Text==Money.Format(subtotal) &&
                    ReferenceEquals(grid.ItemsSource,source),"stale dependent figures or wrong source");
            }
            if(articleProof=="confirm")
            {
                var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
                for(var i=0;i<2;i++)
                {
                    ScopedEnterHarness.Wait(()=>h.Submitted.Length==i+1,"next exact receipt");
                    var command=h.Submitted[i];var change=command.Intent.Changes.Single();
                    Check(change.Target.Field==(i==0?"pnr_amount":"transport_amount") &&
                        change.Expected.MatchesNative(i==0?3d:4d) && change.Desired.MatchesNative(i==0?13d:24d),"native FIFO changed");
                    h.AckNext();
                    ScopedEnterHarness.Wait(()=>history.Any(step=>ReferenceEquals(step.Command,command) &&
                        SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,step.Result)),"own confirmed receipt");
                }
            }
            else
            {
                h.RejectNext(articleProof=="unknown");
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"definitive failure or unknown");
                Check(h.Submitted.Length==1 && ((System.Collections.IList)h.Get("_scopedUndo")!).Count==0 &&
                    rows["total"].SellDisplay==Money.Format(baseline) && view.TotalsTileSellValue.Text==Money.Format(baseline),
                    "stale preview, fabricated history or suffix replay");
            }
            Console.WriteLine("PASS Totals native opening article proof: "+articleProof+"; one check per Enter, displaced proof reruns");
            return;
        }
        if (articleFrame is not null)
        {
            var keys = restoreBaseline ? new[] { "reserve", "consumables" } : ["pnr", "trans", "other"];
            var native = restoreBaseline ? new[] { "reserve_cost", "consumables_cost" } : ["pnr_cost", "transport_cost", "other_cost"];
            var inputs = restoreBaseline ? new[] { 17, 26 } : [13, 24, 11];
            var installed = typeof(EstimateView.TotalsRow).GetField("_pendingFigures",priv)!;
            var figures = new object?[keys.Length];
            var baseline = data.ArticleSubtotals();
            var subtotal = baseline.Cost;
            var baselineMargin = rows["total"].MarginText;
            var initialMargin = keys.Select(k=>rows[k].MarginText).ToArray();
            for (int i=0; i<keys.Length; i++)
            {
                Check(Type(Select(keys[i],"cost"),inputs[i].ToString()),"independent cost editor blocked: "+keys[i]);
                if (restoreBaseline && i==0)
                {
                    var type = typeof(EstimateView);
                    var transport = h.Get("_totalsTransportInput")!;
                    var proof = type.GetMethod("CaptureProvenTotalsArticle",priv)!.Invoke(page,[transport,"cost"]);
                    var restore = type.GetMethod("RestoreTileSubtotals",priv)!;
                    Check(proof is not null,"missing warm expense ownership");
                    void CheckScans(CostTotalsData snapshot, int scans)
                    {
                        var before = counted!.Traversals;
                        var amounts = ((decimal Cost,decimal Sell))restore.Invoke(page,[snapshot,transport,"cost",proof])!;
                        Check(amounts==baseline && counted.Traversals-before==scans,
                            $"restore baseline: expected {scans} scans, got {counted.Traversals-before}");
                    }
                    CheckScans(data,0);
                    h.Set("_totalsPublishedRead",pub with {});
                    try { CheckScans(data,1); } finally { h.Set("_totalsPublishedRead",pub); }
                    h.Set("_totalsPublishedCursor",null);
                    try { CheckScans(data,1); } finally { h.Set("_totalsPublishedCursor",h.Cursor); }
                    var visit=(int)h.Get("_totalsFeedVisit")!;
                    h.Set("_totalsFeedVisit",visit+1);
                    try { CheckScans(data,1); } finally { h.Set("_totalsFeedVisit",visit); }
                    CheckScans(data with {DiscountPercent=9m},1);
                }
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
                    if (restoreBaseline)
                    {
                        var step = history.Single(s=>ReferenceEquals(s.Command,command));
                        var inverse = ((SqlTotalsArticleCommand)command.Adapter).CreateInverse(h.Session,step.Result,Guid.NewGuid());
                        Check(inverse.Intent.Changes.SequenceEqual([new SqlWriteChange(change.Target,change.Desired,change.Expected)]),
                            "expense inverse did not restore its own exact native cell");
                    }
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
            Console.WriteLine(restoreBaseline ? $"PASS Totals reserve -> consumables: {articleFrame}; exact restore baseline 0 scans, displaced source 1" :
                "PASS Totals independent article prefix: "+articleFrame+"; three accepted edits pre-ACK, one distinct article built per step");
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
