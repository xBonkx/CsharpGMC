using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A1829: real mounted ordinary Summary group rates, actual single-click /
// first-symbol / Enter route. Deliberately hold the production FIFO executor;
// the only transport is ScopedEnterHarness's nonexistent pipe.
internal static class SummaryGroupedWorkEnterChecks
{
    internal static void Run()
    {
        const int contract=41,obj=14;
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        var sale=Environment.GetEnvironmentVariable("GMC_SUMMARY_GROUP_WORK_HELD")=="sell";
        var firstColumn=sale?"w_usell":"w_ucost";
        var nextColumn=sale?"w_ucost":"w_usell";
        var nativeField=sale?"work_sell":"work_cost";
        var nativePolicy=sale?SqlPositionNumericField.WorkSell:SqlPositionNumericField.WorkCost;
        void Need(bool condition,string message)
        { if(!condition)throw new InvalidOperationException("Grouped SMR: "+message); }
        var roots=Enumerable.Range(1,6).Select(id=>new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"P"+id,"u",2,10,20,5,false,""){SystemId=7+(id-1)/2}).ToArray();
        var systems=new[]{7L,8L,9L};
        var ordered=systems.SelectMany((sy,i)=>new[]{new EstimateRow(RowKind.System,0,i,0,false,"","S"+sy,"",
            0,0,40,null,false,""){SystemId=(int)sy}}.Concat(roots.Where(r=>r.SystemId==sy))).ToArray();
        var totals=new ContractTotals(contract,"kp","",0,120,0,120,120,0,6);
        var doc=new EstimateDocument(contract,"Held grouped SMR","KP","","","",0,false,false,"",3,6,ordered,roots,totals){
            RoundRows=true,SmrMode="sum",Statistics=EstimateReader.Statistics(totals)};
        using var h=new ScopedEnterHarness(doc);
        var page=h.Page;
        object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,priv)!.Invoke(page,args);
        bool Ready(string name)=>(bool)typeof(EstimateView).GetProperty(name,priv)!.GetValue(page)!;
        var panel=EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"),page);
        h.Set("_estimate",null);
        Call("InitializeScopedEstimateFeed");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        var grid=panel.SummaryGrid;
        h.WaitMountedCostGrid(grid);
        h.Set("_estimate",doc);
        var records=roots.Select(row=>new CostSummaryRow(row.Id,row.SystemId,row.Name,row.Unit,row.Qty,"",
            10,20,0,0,false,false,true,true,5,10,null,null,false,5,false,false){ProcurementIdentityKnown=true}).ToArray();
        var data=new CostSummaryData(systems.Select(id=>(id,"S"+id,false)).ToArray(),records,[],[],0)
            {RoundClientRows=true,DocumentTotals=totals};
        var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
        foreach(var root in roots)
        {
            foreach(var (f,v) in new (string,double?)[]{("qty",2),("price",10),("purchase_price",5),("work_price",null),("area_manual",null)})
                numbers.Add((root.Id,f),ScopedEnterHarness.Number(h.Cursor,contract,obj,root,f,v,noCatalog:true));
            var identity=numbers[(root.Id,"qty")].Identity;
            numbers.Add((root.Id,"work_cost"),new(identity,SqlPositionNumericField.WorkCost,SqlWriteValue.From(null),SqlWriteValue.From(null)));
            numbers.Add((root.Id,"work_sell"),new(identity,SqlPositionNumericField.WorkSell,SqlWriteValue.From(null),SqlWriteValue.From(null)));
        }
        var suppliers=roots.ToDictionary(r=>(long)r.Id,r=>new SqlServerCostSummary.SummarySupplierWitness(
            0,null,"",null,r.SystemId,obj,r.Name,r.Unit,"",null));
        var cells=typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            .Single(c=>c.GetParameters().Length==3).Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),numbers,
                new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells",cells);h.Set("_scopedSummaryNumbers",cells);
        h.Set("_scopedSummarySuppliers",suppliers);h.Set("_summaryMode","kp");h.Set("_costSummaryData",data);
        foreach(var k in new[]{"_scopedSummaryOwner","_scopedSummaryCursor","_summaryFeedObserved","_summaryFeedBasis"})
            h.Set(k,h.Cursor);
        h.Set("_summaryFeedKinds",h.Get("_scopedFeedKinds"));h.Set("_summaryRevision",h.Get("_serverRevision"));
        Call("SummaryRebuild",false,null);
        var columns=grid.Columns.Where(c=>c.SortMemberPath is "w_ucost" or "w_usell").ToDictionary(c=>c.SortMemberPath);
        foreach(var column in columns.Values)column.Visibility=Visibility.Visible;
        var groups=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsSystemHeader).ToDictionary(r=>r.SystemId);
        var positions=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").ToArray();
        var total=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
        var source=grid.ItemsSource;
        Need(systems.All(sy=>groups[sy].MemberIds.SequenceEqual(roots.Where(r=>r.SystemId==sy).Select(r=>(long)r.Id))) &&
            positions.Length==6 && grid.IsLoaded && grid.IsVisible && ReferenceEquals(Window.GetWindow(grid),h.Window),
            "mounted exact group membership absent");
        string[] Paint(EstimateView.SummaryRow r)=>[r.ShownMoney.Value.WCostText,r.ShownMoney.Value.WSellText,
            r.PreviewTotalCostText,r.PreviewTotalSellText,r.PreviewWorkCostText,r.PreviewWorkSellText,r.PreviewMarkupText];
        var baseline=groups.Values.Concat(positions).Append(total).ToDictionary(r=>r,Paint,(IEqualityComparer<EstimateView.SummaryRow>)ReferenceEqualityComparer.Instance);
        var tileNames=new[]{"SummaryTileMatValue","SummaryTileWorkValue","SummaryTileCostValue","SummaryTileSellValue",
            "SummaryTileMatMarginValue","SummaryTileWorkMarginValue"};
        string[] Tiles()=>tileNames.Select(n=>((TextBlock)panel.FindName(n)).Text).ToArray();
        var initialTiles=Tiles();
        Need(initialTiles.SequenceEqual(new[]{120m,0,60,120,60,0}.Select(Money.Format)),"unexpected baseline tiles");
        bool Initial()=>ReferenceEquals(source,grid.ItemsSource)&&baseline.All(x=>Paint(x.Key).SequenceEqual(x.Value))&&
            Tiles().SequenceEqual(initialTiles);
        var expectedTiles=(sale?new[]{120m,28,60,120,60,0}:new[]{120m,0,88,120,60,-28}).Select(Money.Format).ToArray();
        string Rate(EstimateView.SummaryRow r)=>sale?r.PreviewWorkSellText:r.PreviewWorkCostText;
        string Work(EstimateView.SummaryRow r)=>sale?r.ShownMoney.Value.WSellText:r.ShownMoney.Value.WCostText;
        string Total(EstimateView.SummaryRow r)=>sale?r.PreviewTotalSellText:r.PreviewTotalCostText;
        bool FrameA()=>ReferenceEquals(source,grid.ItemsSource)&&Rate(groups[7])==Money.Format(7m)&&
            Work(groups[7])==Money.Format(28m)&&Total(groups[7])==Money.Format(sale?68m:48m)&&
            positions.Where(r=>r.SystemId==7).All(r=>Rate(r)==Money.Format(7m)&&
                Work(r)==Money.Format(14m)&&Total(r)==Money.Format(sale?34m:24m)&&
                r.WorkCostText==baseline[r][4]&&r.WorkSellText==baseline[r][5]&&
                (sale?r.PreviewWorkCostText==baseline[r][4]:r.PreviewWorkSellText==baseline[r][5]))&&
            baseline.Where(x=>!ReferenceEquals(x.Key,total)&&x.Key.SystemId!=7).All(x=>Paint(x.Key).SequenceEqual(x.Value))&&
            Work(total)==Money.Format(28m)&&Total(total)==Money.Format(sale?148m:88m)&&
            Tiles().SequenceEqual(expectedTiles);
        // Observe the actual existing display worker/idle publication,
        // not an arbitrary sleep or a wait for a guessed monetary result.
        var request=(GridSearchRequestSlot)h.Get("_summaryMoneyRequest")!;
        bool DisplaySettled()=>!request.IsPending && h.Get("_summaryFramePosted") is false;
        static object? Member(object? value,string name)=>value?.GetType().GetProperty(name,
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)?.GetValue(value);
        void ReportFrame(string phase,SqlWritePreparedCommand first)
        {
            var drafts=(System.Collections.IDictionary)h.Get("_summaryMoneyDrafts")!;
            var draft=drafts[first.Intent.OperationId];
            var projected=Member(draft,"Rows") as IReadOnlyDictionary<long,CostSummaryRow>;
            Console.WriteLine($"GROUP_SMR_PAINT phase={phase} current={ReferenceEquals(h.Get("_costSummaryData"),data)} source={ReferenceEquals(grid.ItemsSource,source)} frameA={FrameA()} initial={Initial()} pending={request.IsPending} deferred={h.Get("_summaryRetryFrame") is not null} posted={h.Get("_summaryFramePosted")} editing={GridEditInteraction.EditingCellContent(grid) is not null} rowEditing={(grid.Items as System.ComponentModel.IEditableCollectionView)?.IsEditingItem} drafts={drafts.Count} draftComplete={Member(draft,"Complete")} fixedDocument={Member(draft,"FixedDocument")} awaitStandalone={Member(draft,"AwaitStandaloneGroup")} acceptedTab={h.Get("_acceptedCellTab") is not null} previewOwner={h.Get("_summarySalePreviewOwner") is not null}");
            if(projected is not null)
            {
                foreach(var (id,r) in projected)
                    Console.WriteLine($"GROUP_SMR_DRAFT phase={phase} id={id} native_work_cost={r.UWcost} native_work_sell={r.UWsell} work_cost={r.WCost} work_sell={r.WSell} material_cost={r.MCost} material_sell={r.MSell} known_procurement={r.ProcurementIdentityKnown} procurement_id={r.NativeProcurementId} fact={r.Fact} fact_price={r.FactPrice} kids={r.Kids} component={r.ComponentCost} work={r.Work} supplier={r.Supplier}");
                // Diagnostic of the very same native proof in the existing worker;
                // never pass this detached test result back to production.
                var mask=(CostMissingPrice)Member(Call("CaptureSummaryProjectionOptions"),"MissingMask")!;
                var overlay=SqlServerCostSummary.OverlaySummaryMoney(data,[projected],mask,out var sameMembers,default);
                var command=(SqlPurchasePriceKeyCommand)first.Adapter;
                Console.WriteLine($"GROUP_SMR_LEAF_PROOF phase={phase} field={nativeField} ordinary={Ready("OrdinaryEstimateMoneyOwner")} requiresUnsigned={SqlPositionNumericPolicy.RequiresUnsigned(command.Field)} nativeUnsigned={SqlServerCostSummary.UnsignedMaterialOwner(first,contract)} group={command.RequiresOwnedSummarySaleJournalProof} exactMembers={command.MatchesOwnedGroupComposition(projected.Keys)} sameMissingMembers={sameMembers} overlay={overlay is not null} mode={h.Get("_summaryMode")} sort={h.Get("_summarySort")} unfiltered={Ready("ScopedSummaryUnfiltered")}");
            }
            foreach(var r in groups.Values.Concat(positions).Append(total))
                Console.WriteLine($"GROUP_SMR_ROW phase={phase} kind={r.Kind} system={r.SystemId} id={r.PositionId} rateC={r.PreviewWorkCostText} rateS={r.PreviewWorkSellText} sums=[{string.Join("|",Paint(r))}] baseline=[{string.Join("|",baseline[r])}]");
            foreach(var (name,index) in tileNames.Select((name,index)=>(name,index)))
                Console.WriteLine($"GROUP_SMR_TILE phase={phase} name={name} actual={Tiles()[index]} expectedA={expectedTiles[index]} baseline={initialTiles[index]}");
        }
        var events=new List<string>();
        void State(string phase,EstimateView.SummaryRow r,string field)=>
            events.Add($"GROUP_SMR_GATE phase={phase} system={r.SystemId} col={field} writePending={h.Get("_scopedWritePending")} pendingWrites={h.Get("_pendingWrites")} worker={h.Get("_summaryCellWorkerActive")} burst={h.Get("_scopedCellBurst") is not null} snapshot={Ready("SummarySnapshotReady")} inputReady={Call("ScopedSummaryInputReady",doc)} cellAllowed={Call("SummaryCellAllowed",r,field)} burstScalar={Call("SummaryBurstScalarReady",r,field,false)} submitted={h.Submitted.Length} owner={ReferenceEquals(h.Get("_costSummaryData"),data)} mounted={ReferenceEquals(grid.ItemsSource,source)}");
        (bool Accepted,bool Opened) Gesture(string label,EstimateView.SummaryRow row,string field,string input)
        {
            var col=columns[field];
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            bool alreadyVisible=cell is not null;
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            Need(cell is not null,"missing mounted target "+label);
            var sw=Stopwatch.StartNew();
            GridEditingChecks.Click(cell!,1);
            var selected=ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&
                cell!.IsKeyboardFocusWithin&&!cell.IsEditing;
            DataGridBeginningEditEventArgs? begun=null;
            void ObserveBegin(object? _,DataGridBeginningEditEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))begun=e;}
            grid.BeginningEdit+=ObserveBegin;
            var clickMs=sw.Elapsed.TotalMilliseconds;sw.Restart();
            System.Windows.Input.TextCompositionEventArgs typed;
            try{typed=GridEditingChecks.TypeAtCell(cell!,input);}
            finally{grid.BeginningEdit-=ObserveBegin;}
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool opened=selected&&typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input;
            var firstSymbol=sw.Elapsed.TotalMilliseconds;
            int commits=0;bool canceled=false;double enter=0;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
            if(opened)
            {
                grid.CellEditEnding+=End;
                sw.Restart();
                try{ScopedEnterHarness.Enter(grid);}
                finally{grid.CellEditEnding-=End;enter=sw.Elapsed.TotalMilliseconds;}
            }
            var accepted=opened&&commits==1&&!canceled&&GridEditInteraction.EditingCellContent(grid) is null;
            events.Add($"GROUP_SMR_GESTURE label={label} system={row.SystemId} col={field} realized={alreadyVisible} selected={selected} click_ms={clickMs:F2} first_symbol_ms={firstSymbol:F2} native_begin_seen={begun is not null} canceled={begun?.Cancel} typed={typed.Handled} opened={opened} commits={commits} commit_cancel={canceled} enter_ms={enter:F2} accepted={accepted}");
            if(!accepted && editor is not null)Need(grid.CancelEdit(DataGridEditingUnit.Cell),"could not safely cancel rejected draft");
            return (accepted,opened);
        }
        h.Window.Activate();
        grid.ScrollIntoView(groups[7],columns[firstColumn]);grid.UpdateLayout();
        Need(Ready("SummarySnapshotReady")&&Initial(),"unready initial source");
        State("initial",groups[7],firstColumn);
        var a=Gesture("A",groups[7],firstColumn,"7");
        var watch=Stopwatch.StartNew();
        if(!a.Accepted)foreach(var entry in events)Console.WriteLine(entry);
        Need(a.Accepted,"first ordinary grouped SMR edit refused");
        State("after-A-enter-before-next",groups[8],nextColumn);
        var b=Gesture("B-immediate",groups[8],nextColumn,"8");
        State("after-B",groups[8],nextColumn);
        ScopedEnterHarness.Wait(()=>h.Submitted.Length>=1,"A actual grouped FIFO dispatch");
        var queueMs=watch.Elapsed.TotalMilliseconds;
        var first=h.Submitted[0];
        bool canonical=false,restored=false,blocked=false;
        try
        {
            Need(first.Intent.Changes.SequenceEqual(new[]{1L,2L}.Select(id=>new SqlWriteChange(
                new(SqlWriteEntity.Position,id,nativeField),SqlWriteValue.From(null),SqlWriteValue.From(7d)))) &&
                first.Intent.AtomicGroupId is not null &&
                first.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummarySaleJournalProof:true} native &&
                native.Field==nativePolicy && native.MatchesOwnedGroupComposition([1L,2L]),"A exact native group intent mismatch");
            var locked=first.Intent.Expectations.Where(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,contract,"locked")).ToArray();
            var unsigned=SqlServerCostSummary.UnsignedMaterialOwner(first,contract);
            Console.WriteLine($"GROUP_SMR_NATIVE field={nativeField} locked_expectations={locked.Length} unsigned={unsigned} requiresUnsigned={SqlPositionNumericPolicy.RequiresUnsigned(nativePolicy)}");
            Need(sale?locked.Length==1 && locked[0].Expected.Value is false && unsigned:locked.Length==0 && !unsigned,
                "unexpected native signature/lock witness for the two planning fields");
            State("A-held",groups[9],nextColumn);
            var c=Gesture("C-A-held",groups[9],nextColumn,"9");
            State("after-C",groups[9],nextColumn);
            foreach(var entry in events)Console.WriteLine(entry);
            blocked=!b.Accepted&&!c.Accepted&&h.Submitted.Length==1;
            Need(blocked,"unexpected group continuation; preserve native receipt and inspect separately");
            ReportFrame("after-C-before-worker-settle",first);
            ScopedEnterHarness.Wait(DisplaySettled,"A actual owned display worker settled");
            canonical=FrameA();
            ReportFrame("preACK-worker-settled",first);
            Console.WriteLine($"GROUP_SMR_FRAME A_enter_to_first_observed_queue_ms={queueMs:F2} canonical={canonical} first_intents={h.Submitted.Length} B_no_submit={!b.Accepted} C_no_submit={!c.Accepted} owner_unchanged={ReferenceEquals(h.Get("_costSummaryData"),data)}");
        }
        finally
        {
            // The test owns the actual dispatched fake executor. Never leave a
            // held first operation unconfirmed merely because its paint oracle
            // failed; use a definite rejection and collect that terminal result.
            try
            {
                h.RejectNext();
                ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false && DisplaySettled(),"A controlled rejection and display settled");
                restored=Initial();
                ReportFrame("definite-rejection",first);
                Need(h.Submitted.Length==1 && ((System.Collections.ICollection)h.Get("_scopedUndo")!).Count==0,
                    "rejected attempt has receipt, replay or extra writer");
                Console.WriteLine($"GROUP_SMR_DIAGNOSTIC terminal=true A_refused_exact_restored={restored} B_C_disjoint_group_key_refused={blocked} writes={h.Submitted.Length} controlled_rejection receipts=0 undo=0");
            }
            finally {h.FinishLinkedQuantityFixture();}
        }
        // This pass closes only the affected leaf display + exact rejection.
        // Keep the separate independent-group input failure explicit.
        Need(canonical && restored && blocked,
            $"canonical_preACK={canonical} exact_restore={restored} next_independent_group={!blocked}");
        Console.WriteLine($"PASS grouped SMR {nativeField} preACK paint: affected leaf rates/sums, group/footer/six tiles; rejection exact. OPEN independent group input: B/C refused before native submit.");

    }
}
