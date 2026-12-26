using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A separate exact fresh fixture shares the real native two-stage setup.
// Never call the writer directly here: the actual selection button owns it.
internal static class RuntimeStageSelectionTransferChecks
{
    private static readonly long[] Sources=[12362,14059];
    private static readonly long[] SourceSystems=[1231,1341];
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)
        ??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("STAGE_TRANSFER_UI: "+why);}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible,"actual button unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));

    internal static int Run(EstimateView page,string cs,string nonce,
        RuntimeInlineGroupedStageChecks.Manifest manifest,RuntimeInlineGroupedStageChecks.Native baseline)
    {
        Need(manifest.Document==27&&baseline.Journal==4&&baseline.Distribution.Stages.Count==2&&
            baseline.Distribution.Remaining is null,"wrong two-stage test preimage");
        object? F(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Failed()=>F("_serverConflict") is true||F("_saveError") is not null||F("_scopedUnresolved") is not null||page.HasCellRecovery;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            Program.PumpUntil(()=>Failed()||until(),phase);
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var session=(Guid)F("_scopedSession")!;
        var index=baseline.Distribution.Stages.ToList().FindIndex(s=>s.Id==manifest.Stage);
        var otherIndex=baseline.Distribution.Stages.ToList().FindIndex(s=>s.Id==manifest.OtherStage);
        Need(index>=0&&otherIndex>=0&&index!=otherIndex,"wrong stage IDs");
        string fromName=baseline.Distribution.Stages[index].Name,toName=baseline.Distribution.Stages[otherIndex].Name;
        var expected=baseline.Distribution.Rows.ToDictionary(r=>r.SrcId);
        Need(Sources.All(id=>expected[id].PerStage[index]==0.25m&&expected[id].PerStage[otherIndex]==0.5m),
            "unexpected distribution before transfer");
        page.RequestInlineStages();
        Wait("inline selection stage snapshot",()=>Idle()&&F("_inlineStagesData") is not null&&F("_inlineStagesLoading") is false);
        CostTabToolbarChecks.Choose((Button)page.FindName("GroupButton"),"По системам");
        CostTabToolbarChecks.Choose((Button)page.FindName("GroupButton"),"Развернуть всё");
        Wait("actual real rows available",()=>Idle()&&Sources.All(id=>grid.Items.OfType<EditableEstimateRow>().Any(r=>!r.IsVirtual&&r.Id==id)));
        Need(History().Length==0&&History(false).Length==0,"history not fresh");
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsVirtual);
        var panel=(Panel)page.FindName("InlineStagesSelectionButtons");
        Button? TransferButton()=>panel.Children.OfType<Button>().SingleOrDefault(b=>b.Content is string text&&text.StartsWith("Между этапами",StringComparison.Ordinal));
        void ButtonState(string phase)
        {
            var snapshot=F("_inlineStagesData");
            var stages=Get(snapshot,"Stages") as IEnumerable<SqlServerStages.StageInfo>??Array.Empty<SqlServerStages.StageInfo>();
            var feed=F("_scopedFeedKinds") as IEnumerable<string>??Array.Empty<string>();
            var buttons=panel.Children.OfType<Button>().Select(b=>$"{b.Content}:visible={b.IsVisible}:enabled={b.IsEnabled}");
            var stageReady=snapshot is not null&&(bool)typeof(EstimateView).GetMethod("ScopedStageReady",Members)!
                .Invoke(page,[snapshot,false,false])!;
            Console.WriteLine($"STAGE_TRANSFER_BUTTONS phase={phase} selected={grid.SelectedItems.Count} panel_visible={panel.IsVisible} "+
                $"grid_visible={grid.IsVisible} owner_ready={stageReady} bulk_allowed={F("BulkStageAllowed")} "+
                $"feed_allocation={feed.Contains(SqlStageAllocationCommand.FixtureKind)} "+
                $"eligible_stages={stages.Count(s=>!s.Locked&&!s.Rest&&s.StageSum is null)} "+
                $"snapshot_current={ReferenceEquals(F("_selectionButtonsSnapshot"),snapshot)} busy={page.CacheReadOrWriteInProgress} "+
                $"unsettled={page.HasUnsettledCacheWrites} nested={page.NestedCacheAsyncInProgress} "+
                $"buttons={string.Join("|",buttons)}");
        }
        void Select()
        {
            if(page.FindName("InlineStagesPanelBody") is FrameworkElement {Visibility:Visibility.Collapsed})
                Click((Button)page.FindName("InlineStagesCollapseButton"));
            ButtonState("before_clear");
            int selectionEvents=0;
            SelectionChangedEventHandler observe=(_,e)=>{if(ReferenceEquals(e.OriginalSource,grid))selectionEvents++;};
            grid.SelectionChanged+=observe;
            try
            {
                grid.SelectedItems.Clear();
                ButtonState("cleared");
                Need(panel.Children.Count==0,"empty real selection left stage buttons");
                var first=Row(Sources[0]);var column=grid.Columns.Single(c=>c.SortMemberPath=="qty");
                grid.ScrollIntoView(first,column);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,first,column);
                Need(cell is not null,"first actual selection cell not realized");
                GridEditingChecks.Click(cell!,1);
                ButtonState("first_routed_click");
                Need(!cell!.IsEditing&&grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).SequenceEqual([Sources[0]]),
                    "single click must select the actual first row without editing");
                var firstButton=TransferButton();
                Need(firstButton is not null,"selection event did not create transfer button");
                var second=Row(Sources[1]);Need(first.Source.SystemId==SourceSystems[0]&&second.Source.SystemId==SourceSystems[1]&&
                    !first.IsSub&&!first.IsSystem&&!second.IsSub&&!second.IsSystem,"non-root selection");
                grid.SelectedItems.Add(second);
                ButtonState("second_selection");
                Need(selectionEvents>=2&&ReferenceEquals(firstButton,TransferButton()),
                    "actual WPF row selection events missing or current snapshot buttons unnecessarily rebuilt");
            }
            finally{grid.SelectionChanged-=observe;}
            Need(grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).Order().SequenceEqual(Sources),
                "actual grid multi-selection differs");
            var selected=(IReadOnlyList<long>)typeof(EstimateView).GetMethod("SelectedStageSourceIds",Members)!.Invoke(page,null)!;
            Need(selected.SequenceEqual(Sources),"actual stage selection resolver differs");
            try{Wait("selected transfer enabled",()=>Idle()&&TransferButton() is {IsVisible:true,IsEnabled:true});}
            finally{ButtonState("after_ready");}
        }
        void Frame(RuntimeInlineGroupedStageChecks.Native actual,bool moved,long journal)
        {
            Need(actual.Journal==journal&&actual.Distribution.Stages.Select(s=>s.Id).SequenceEqual(baseline.Distribution.Stages.Select(s=>s.Id)),
                "unexpected journal/stage membership");
            var rows=actual.Distribution.Rows.ToDictionary(r=>r.SrcId);
            Need(rows.Count==expected.Count,"unexpected root membership");
            foreach(var pair in expected)
            {
                var a=pair.Value;Need(rows.TryGetValue(pair.Key,out var b),"missing independent native row");
                var qty=(decimal[])a.PerStage.Clone();
                bool selected=Sources.Contains(pair.Key);
                if(moved&&selected){qty[index]=0m;qty[otherIndex]=0.75m;}
                Need(b!.SystemId==a.SystemId&&b.SystemName==a.SystemName&&b.Name==a.Name&&b.Unit==a.Unit&&
                    b.Qty==a.Qty&&b.Price==a.Price&&b.Rest==a.Rest&&b.PerStage.SequenceEqual(qty)&&
                    (moved&&selected||b.StageFormulas.SequenceEqual(a.StageFormulas)),
                    "independent native row/remaining/other allocation differs: "+pair.Key);
                if(selected)
                    Need(Row(pair.Key).StageDisplay.SequenceEqual(StageAllocationPresentation.CellLabels(qty,a.Rest)),
                        "visible allocation or remaining differs");
            }
            var owner=F("_inlineStagesData");
            Need(Get(owner,"ScopedCursor") is SqlWriteFeedCursor c&&F("_scopedCursor") is SqlWriteFeedCursor k&&
                c.IsCompletedContinuationOf(k)&&c.IsSameCompletedCheckpoint(actual.Distribution.Cursor),"UI checkpoint differs");
            var cardTexts=(Dictionary<long,(TextBlock Amount,TextBlock Status,Button Button)>)F("_inlineStageCardText")!;
            foreach(var total in actual.Distribution.Totals)
                Need(cardTexts[total.Id].Amount.Text.Contains(N2(total.Total),StringComparison.Ordinal),
                    "visible stage card differs from native total");
            var remainder=expected.Values.Sum(r=>Math.Max(0m,r.Rest)*r.Price);
            Need(((TextBlock)page.FindName("InlineStagesSummary")).Text.Contains(N2(remainder),StringComparison.Ordinal),
                "visible parent remainder differs");
        }
        Frame(baseline,false,4);Select();
        var ownerWindow=Window.GetWindow(page)??throw new InvalidOperationException("actual parent window unavailable");

        // Test actual modal buttons. Poll only our owner HWND/window; never
        // approve an unrelated, stale or inaccurately worded confirmation.
        void ChooseTransfer(bool accept)
        {
            int pickers=0;bool confirmation=false;Exception? dialogError=null;
            var handled=new HashSet<Window>();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_) =>
            {
                var windows=Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible&&ReferenceEquals(w.Owner,ownerWindow)&&!handled.Contains(w)).ToArray();
                if(windows.Length==0)return;
                var w=windows[0];handled.Add(w);
                try
                {
                    Need(windows.Length==1,"ambiguous owned modal windows");
                    if(w is SectionPickerDialog picker)
                    {
                        Need(pickers<2,"unexpected third stage picker");
                        var box=Visuals<ComboBox>(picker).Single();
                        var ids=box.Items.Cast<object>().Select(o=>(long)Get(o,"Id")!).ToArray();
                        long target=pickers==0?manifest.Stage:manifest.OtherStage;
                        Need(pickers==0?ids.Length==2&&ids.ToHashSet().SetEquals([manifest.Stage,manifest.OtherStage]):
                            ids.SequenceEqual([manifest.OtherStage]),"actual picker choices do not match exact stages");
                        var go=Visuals<Button>(picker).Single(b=>!b.IsCancel);
                        Need(!go.IsEnabled&&picker.SelectedSectionId is null,"picker permits implicit choice");
                        box.SelectedItem=box.Items.Cast<object>().Single(o=>(long)Get(o,"Id")! == target);
                        Need(picker.SelectedSectionId==target&&go.IsEnabled,"actual stage selection failed");
                        pickers++;Click(go);return;
                    }
                    Need(pickers==2&&w.Title=="Распределение этапов","unexpected actual confirmation");
                    var text=string.Join("\n",Visuals<TextBlock>(w).Select(t=>t.Text));
                    var buttons=Visuals<Button>(w).ToArray();
                    Need(text.Contains($"Перенести весь объём 2 позиций из «{fromName}» в «{toName}»?",StringComparison.Ordinal),
                        "confirmation lacks exact row count, source or destination");
                    Need(buttons.Single(b=>b.IsDefault).Content?.ToString()=="Нет","unsafe confirmation default");
                    var answer=buttons.Single(b=>b.Content?.ToString()==(accept?"Да":"Нет"));
                    confirmation=true;timer.Stop();Click(answer);
                }
                catch(Exception ex)
                {
                    dialogError=ex;timer.Stop();
                    // Only close our own detected test modal without accepting.
                    if(w.IsVisible)w.Close();
                }
            };
            timer.Start();
            try
            {
                Click(TransferButton()??throw new InvalidOperationException("actual transfer button missing"));
                Program.PumpUntil(()=>confirmation||dialogError is not null||Failed(),"actual transfer pickers and confirmation");
            }
            finally{timer.Stop();}
            if(dialogError is not null)throw new InvalidOperationException("actual owned transfer modal refused",dialogError);
            Need(pickers==2&&confirmation&&!Failed(),"actual modal path not completed; no replay");
        }
        ChooseTransfer(false);
        Wait("cancel settles",()=>Idle()&&History().Length==0&&History(false).Length==0);
        var canceled=RuntimeInlineGroupedStageChecks.Read(cs,nonce);
        Frame(canceled,false,4);Need(SqlLinkedFinancialGraph.Same(baseline.Graph,canceled.Graph),"cancel mutated native graph");
        Console.WriteLine("STAGE_TRANSFER_CANCEL actual_two_pickers=true default_no=true native_journal_delta=0");

        Select();ChooseTransfer(true);
        Wait("real transfer receipt and publication",()=>Idle()&&History().Length==1&&History(false).Length==0&&F("_inlineStagesData") is not null);
        var forwarded=RuntimeInlineGroupedStageChecks.Read(cs,nonce);
        Frame(forwarded,true,5);
        var opIds=new HashSet<Guid>();
        SqlStageAllocationCommand.Original Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step)
        {
            var cmd=step.Command;
            Need(cmd.Adapter is SqlStageAllocationCommand {TransferPositionCount:2}&&opIds.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.All(c=>Sources.Contains(c.Target.Id))&&cmd.Intent.Changes.Select(c=>c.Target.Id).Distinct().Count()==2,
                "unexpected addressed transfer command");
            var allocation=(SqlStageAllocationCommand)cmd.Adapter;
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            var values=allocation.ReadReceiptValues(conn,tx,default);
            Need(values.Count==receipt.Changes.Count&&receipt.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),
                "native receipt or physical row readback differs");
            // This original is the actual transaction's OUTPUT-verified
            // postimage. ReadReceiptValues above rechecks its committed
            // physical identities; it is not guessed from a later SELECT.
            var committed=Get(allocation,"confirmedReadback") as SqlStageAllocationCommand.Original
                ??throw new InvalidOperationException("missing confirmed native transfer postimage");
            tx.Commit();
            return committed;
        }
        var forwardStep=History()[0];
        var committedMove=Verify(forwardStep);
        var oldCopies=manifest.Copies.ToHashSet();
        var targetCopies=manifest.OtherCopies.ToHashSet();
        Need(committedMove.Rows.Count==2&&committedMove.Rows.All(r=>Sources.Contains(r.Id)&&
            r.Destination(manifest.Stage).Count==0&&r.Destination(manifest.OtherStage) is [var dest]&&
            dest.Id==manifest.OtherCopies[Array.IndexOf(Sources,r.Id)]&&dest.Quantity.MatchesNative(0.75d)),
            "source retired/target retained native quantity differs");
        var expectedPositions=baseline.Graph.Cells.Where(k=>k.Key.Entity==SqlWriteEntity.Position&&!oldCopies.Contains(k.Key.Id)).ToDictionary();
        foreach(var id in targetCopies)
            expectedPositions[new(SqlWriteEntity.Position,id,"qty")]=SqlWriteValue.From(0.75d);
        var actualPositions=forwarded.Graph.Cells.Where(k=>k.Key.Entity==SqlWriteEntity.Position).ToDictionary();
        Need(expectedPositions.Count==actualPositions.Count&&expectedPositions.All(k=>actualPositions.TryGetValue(k.Key,out var v)&&v.Equals(k.Value)),
            "forward changed unselected positions, target metadata/formulas, or native identities");
        // Parent and unrelated graph cells must not be changed. Stage header
        // and section SMR are derived values and are checked by the existing
        // atomic allocation receipt/card readback plus exact inverse below.
        Need(baseline.Graph.Cells.Keys.Where(k=>k.Entity!=SqlWriteEntity.Position).ToHashSet().SetEquals(
            forwarded.Graph.Cells.Keys.Where(k=>k.Entity!=SqlWriteEntity.Position)),
            "non-position graph membership changed during transfer");
        var parentCells=baseline.Graph.Cells.Where(k=>k.Key.Entity!=SqlWriteEntity.Position&&
            !(k.Key.Entity==SqlWriteEntity.Contract&&(k.Key.Id==manifest.Stage||k.Key.Id==manifest.OtherStage)&&
                k.Key.Field is "smr_amount" or "transport_amount")&&
            !(k.Key.Entity==SqlWriteEntity.System&&k.Key.Field=="smr_amount"&&
                (baseline.Graph.Cells[new(SqlWriteEntity.System,k.Key.Id,"contract_id")].MatchesNative(manifest.Stage)||
                 baseline.Graph.Cells[new(SqlWriteEntity.System,k.Key.Id,"contract_id")].MatchesNative(manifest.OtherStage)))).ToArray();
        Need(parentCells.All(k=>forwarded.Graph.Cells.TryGetValue(k.Key,out var v)&&v.Equals(k.Value)),
            "forward changed original parent/unrelated graph cells");
        Console.WriteLine($"STAGE_TRANSFER_MOVED operation={forwardStep.Command.Intent.OperationId:D} selected=2 qty=.25->0,.5->.75 parent_rest_exact=true journal=5");

        Click((Button)page.FindName("UndoButton"));
        Wait("real own Undo transfer",()=>Idle()&&History().Length==0&&History(false).Length==1&&F("_inlineStagesData") is not null);
        var restored=RuntimeInlineGroupedStageChecks.Read(cs,nonce);
        Frame(restored,false,6);
        var inverseStep=History(false)[^1];
        var committedInverse=Verify(inverseStep);
        var forwardReceipt=forwardStep.Result.Receipt!;
        var inverseReceipt=inverseStep.Result.Receipt!;
        Need(inverseReceipt.Changes.Count==forwardReceipt.Changes.Count&&inverseReceipt.Changes.All(c=>
            forwardReceipt.Changes.Any(f=>f.Target==c.Target&&f.Before.Equals(c.After)&&f.After.Equals(c.Before))),
            "own inverse not exactly the forward receipt");
        var oldToNew=new Dictionary<long,long>();
        var before=(SqlStageAllocationCommand.Original)Get(forwardStep.Command.Adapter,"original")!;
        foreach(var source in Sources)
        {
            var a=before.Rows.Single(r=>r.Id==source);var b=committedInverse.Rows.Single(r=>r.Id==source);
            Need(a.Source.SequenceEqual(b.Source)&&a.Destination(manifest.Stage) is [var old]&&
                b.Destination(manifest.Stage) is [var recreated]&&old.Id==manifest.Copies[Array.IndexOf(Sources,source)]&&
                recreated.Id!=old.Id&&recreated.Id>0&&recreated.SourceId==source&&(old with {Id=recreated.Id})==recreated&&
                a.Destination(manifest.OtherStage).SequenceEqual(b.Destination(manifest.OtherStage))&&
                oldToNew.TryAdd(old.Id,recreated.Id),"receipt-backed recreated native source/target identity or raw metadata differs");
        }
        Need(oldToNew.Values.Distinct().Count()==Sources.Length&&oldToNew.Values.All(id=>!oldCopies.Contains(id)&&!targetCopies.Contains(id)),
            "ambiguous/reused regenerated physical IDs");
        var mapped=baseline.Graph.Cells.ToDictionary(k=>k.Key.Entity==SqlWriteEntity.Position&&oldToNew.TryGetValue(k.Key.Id,out var id)
            ?new SqlWriteTarget(k.Key.Entity,id,k.Key.Field):k.Key,k=>k.Value);
        Need(mapped.Count==restored.Graph.Cells.Count&&mapped.All(k=>restored.Graph.Cells.TryGetValue(k.Key,out var v)&&v.Equals(k.Value)),
            "exact mapped inverse did not restore native graph including parent, sections and nonselected IDs");
        Need(restored.Distribution.Totals.SequenceEqual(baseline.Distribution.Totals),"stage native totals not restored");
        Console.WriteLine($"STAGE_TRANSFER_UNDO operation={inverseStep.Command.Intent.OperationId:D} mapped={string.Join(",",oldToNew.Select(p=>$"{p.Key}->{p.Value}"))} native_graph_restored=true journal=6");
        Console.WriteLine("STAGE_SELECTION_TRANSFER PASS: cancel no write; real two-row selection across systems, two pickers, default No, one exact transfer receipt and own inverse receipt; regenerated source copy identities verified; parent and nonselected native graph restored.");
        return 0;
    }
}
