using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real Summary, exact fresh disposable native fixture. A single independent SQL
// lock holds the first writer; actual routed gestures use the normal editor/FIFO.
// No direct editor admission, synthetic receipt, DML, retry or per-gesture wait.
internal static class RuntimeSummaryWorkBurstChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Database="GmcSmetaPilot_Test_Dot_WorkSummaryC_20261225";
    private static readonly Guid DatabaseGuid=Guid.Parse("0e144422-a3b3-41b1-9998-3bea21998d7a");
    private static readonly Guid Epoch=Guid.Parse("11a539a1-8d2d-4230-b4a1-5c514a53adc9");
    private const string Deployment="2fb940e1e99f46469ff2bd0ca9b9fd9e";
    private const int Document=30072;
    private static readonly long[] Ids=[71124,71125,71126,71127,71128,71129,71130];
    private sealed record Edit(long Id,string Field,double After)
    {
        internal SqlWriteTarget Target=>new(SqlWriteEntity.Position,Id,Field);
        internal string Column=>Field=="work_cost"?"w_ucost":"w_usell";
        internal string SumColumn=>Field=="work_cost"?"w_wcost":"w_wsell";
    }
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why)
    {if(!condition)throw new InvalidOperationException("SUMMARY_WORK_BURST: "+why);}
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>
        [row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
         row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==DatabaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the reviewed untouched WorkSummaryC fixture");
        object? State(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        Need(Idle()&&!Unsafe()&&State("_estimate") is EstimateDocument {ContractId:Document,SmrMode:"pos",Locked:false} &&
            State("_scopedCursor") is SqlWriteFeedCursor floor&&floor.ProtocolEpoch==Epoch&&!floor.IsPartial &&
            History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&JournalCount()==0,"fresh exact pos-mode owner/history required");
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing real session"));
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle()&&State("_costSummaryData") is CostSummaryData&&Equals(State("_visibleEstimateMode"),"summary"),"native Summary opening");
        Need(!Unsafe()&&Idle()&&Equals(State("_summaryMode"),"kp")&&State("_scopedCursor") is SqlWriteFeedCursor current&&
            State("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&current.IsSameCompletedCheckpoint(summary),"exact ordinary current Summary opening");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");
        var warm=(CostSummaryData)State("_costSummaryData")!;
        grid.UpdateLayout();
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        var original=ReadRows();
        var edits=Ids.Select((id,i)=>new Edit(id,i%2==0?"work_cost":"work_sell",7d+i)).ToArray();
        Need(original.Keys.Select(k=>k.Item1).Distinct().Count()==47 && Ids.All(id=>
            original[(id,"parent_id")].Value is null&&original[(id,"work_cost")].Value is null&&original[(id,"work_sell")].Value is null&&
            original[(id,"procurement_count")].MatchesNative(0L)&&original[(id,"qty")].Value is double q&&q>0&&
            Row(id) is {Kind:"pos",IsFact:false,IsWork:false,HasKids:false,IsTransport:false,MemberIds:[var physical]}&&physical==id),
            "seed or singleton native work row changed; no retry/replay");
        var source=grid.ItemsSource;
        var chosenMarks=(State("_summaryMissingChecked") as HashSet<string>)?.ToHashSet(StringComparer.Ordinal);
        Need(State("_summaryMissingOn") is false&&chosenMarks is not null&&chosenMarks.Contains("nowcost")&&chosenMarks.Contains("nowsell"),
            "exact unfiltered opening with default chosen work-missing marks required");
        // Confirmed unfiltered rows do not mark a NULL unit. The admitted joint
        // row preview uses the chosen missing marks, so its untouched NULL is
        // U+2014, not a fake numeric zero. Use the same typed unit formatter.
        (string Cost,string Sell) Units(CostSummaryRow native,bool heldRow)=>
            (SummaryMoneyDisplay.Unit(native.UWcost,false,false,markMissing:heldRow&&chosenMarks!.Contains("nowcost")&&native.NowCost).Text,
             SummaryMoneyDisplay.Unit(native.UWsell,false,false,markMissing:heldRow&&chosenMarks!.Contains("nowsell")&&native.NowSell).Text);
        var groupMembers=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.IsSystemHeader&&r.MemberIds.Any(Ids.Contains))
            .ToDictionary(r=>r.SystemId,r=>r.MemberIds.ToHashSet());
        Need(groupMembers.Count>0&&Ids.All(id=>groupMembers.Values.Count(g=>g.Contains(id))==1),"reviewed system groups not mounted");
        DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible);
        Need(!Column("w_ucost").IsReadOnly&&!Column("w_usell").IsReadOnly,"both actual work unit editors must be visible");
        // Precompute independent expected images from exact native seed only. They
        // are never injected into the editor; no test calculation delays the series.
        var frames=new CostSummaryData[edits.Length+1];frames[0]=warm;
        for(int count=1;count<frames.Length;count++)
        {
            var changes=edits.Take(count).Select(e=>new SqlWriteChange(e.Target,original[(e.Id,e.Field)],SqlWriteValue.From(e.After))).ToArray();
            var post=SqlServerCostSummary.PreparedMoneyRows(warm,edits.Take(count).Select(e=>e.Id).ToArray(),changes);
            Need(post.Count==count,"no canonical work preview for seed prefix "+count);
            frames[count]=warm with{Rows=warm.Rows.Select(r=>post.GetValueOrDefault(r.Id,r)).ToArray()};
        }
        bool ExactPaint(int count,bool pending=false)
        {
            var expected=frames[count];var amounts=CostSummaryAmounts.Calculate(expected);
            foreach(var e in edits)
            {
                var row=Row(e.Id);var native=expected.Rows.Single(r=>r.Id==e.Id);
                var unit=Units(native,pending&&edits.Take(count).Any(a=>a.Id==e.Id));
                if(row.PreviewWorkCostText!=unit.Cost||row.PreviewWorkSellText!=unit.Sell||
                   !Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell)))return false;
            }
            foreach(var pair in groupMembers)
            {
                var rows=expected.Rows.Where(r=>pair.Value.Contains(r.Id)).ToArray();
                var group=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==pair.Key);
                if(group is null||!Paint(group).SequenceEqual(Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell))))return false;
            }
            var total=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsTotalRow);
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            return total is not null&&Paint(total).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell))&&
                tiles.All(v=>panel.FindName(v.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(v.Item2));
        }
        void ReportPaint(int count,string phase)
        {
            var expected=frames[count];var amounts=CostSummaryAmounts.Calculate(expected);
            foreach(var e in edits)
            {
                var row=Row(e.Id);var native=expected.Rows.Single(r=>r.Id==e.Id);
                var unit=Units(native,phase=="held"&&edits.Take(count).Any(a=>a.Id==e.Id));
                string[] got=[row.PreviewWorkCostText,row.PreviewWorkSellText,..Paint(row)];
                string[] want=[unit.Cost,unit.Sell,
                    ..Values(native.MCost,native.MSell,native.WCost,native.WSell)];
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} row={e.Id} exact={got.SequenceEqual(want)} got='{string.Join("|",got)}' want='{string.Join("|",want)}'");
            }
            foreach(var pair in groupMembers)
            {
                var rows=expected.Rows.Where(r=>pair.Value.Contains(r.Id)).ToArray();
                var group=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==pair.Key);
                var got=group is null?Array.Empty<string>():Paint(group);
                var want=Values(rows.Sum(r=>r.MCost),rows.Sum(r=>r.MSell),rows.Sum(r=>r.WCost),rows.Sum(r=>r.WSell));
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} group={pair.Key} exact={got.SequenceEqual(want)} got='{string.Join("|",got)}' want='{string.Join("|",want)}'");
            }
            var total=grid.Items.OfType<EstimateView.SummaryRow>().SingleOrDefault(r=>r.IsTotalRow);
            var actualTotal=total is null?Array.Empty<string>():Paint(total);
            var expectedTotal=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
            Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} total exact={actualTotal.SequenceEqual(expectedTotal)} got='{string.Join("|",actualTotal)}' want='{string.Join("|",expectedTotal)}'");
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            foreach(var tile in tiles)
            {
                var value=panel.FindName(tile.Item1) as TextBlock;var want=Money.Format(tile.Item2);
                Console.WriteLine($"SUMMARY_WORK_COMPONENT phase={phase} tile={tile.Item1} exact={value is {IsVisible:true}&&value.Text==want} visible={value?.IsVisible} got='{value?.Text}' want='{want}'");
            }
            var drafts=(State("_summaryMoneyDrafts") as IDictionary)?.Values.Cast<object>().ToArray()??[];
            var painted=(State("_summaryPaintedGroups") as ICollection)?.Count;
            Console.WriteLine($"SUMMARY_WORK_FRAME phase={phase} drafts={drafts.Length} complete={drafts.Count(d=>Member(d,"Complete") is true)} fixed_document={drafts.Count(d=>Member(d,"FixedDocument") is true)} painted_groups={painted} generation={State("_summaryDraftGeneration")} aggregate_pending={Member(State("_summaryMoneyRequest"),"IsPending")} retry={State("_summaryRetryFrame") is not null} deferred={State("_summaryDeferredRows") is not null} read_only_shape={State("_summaryReadOnlyShape")} source_same={ReferenceEquals(source,grid.ItemsSource)} sale_sort={State("_summarySort")} search_dirty={State("_summarySearchDirty")} owner_same={ReferenceEquals(State("_scopedSummaryOwner"),State("_scopedCursor"))} basis_same={ReferenceEquals(State("_summaryFeedBasis"),State("_scopedSummaryCursor"))} aggregate_basis_same={ReferenceEquals(Member(Member(State("_summaryAggregateBaseline"),"AmountSnapshot"),"Data"),State("_costSummaryData"))} display_missing={State("_summaryDisplayMissing") is not null}");
        }
        if(!ExactPaint(0)){ReportPaint(0,"opening");Need(false,"opening row/group/total/six tile comparison is not exact");}
        object? burst=null,queue=null;
        SqlWritePreparedCommand[] HeldCommands(int count)
        {
            Need(burst is not null&&ReferenceEquals(burst,State("_scopedCellBurst"))&&ReferenceEquals(queue,State("_scopedQueue"))&&
                queue is ContractCellSaveQueue {PendingCount:>0,Blocked:false}&&!Unsafe()&&History("_scopedUndo").Length==0&&
                ReferenceEquals(source,grid.ItemsSource),"not the same unpublished native FIFO after gesture "+count);
            var accepted=((IEnumerable)Member(burst,"Accepted")!).Cast<object>().ToArray();
            Need(accepted.Length==count&&accepted.All(x=>Member(x,"Completion") is Task {IsCompleted:false}),"not all exact commands pending before first ACK");
            var commands=accepted.Select(x=>(SqlWritePreparedCommand)Member(x,"Command")!).ToArray();
            for(int i=0;i<commands.Length;i++)
                Need(commands[i].Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true,IsIndependentLiteralPrice:true} &&
                    commands[i].Intent.Changes is [var change]&&change.Target==edits[i].Target&&change.Expected.Value is null&&change.Desired.MatchesNative(edits[i].After)&&
                    commands.Take(i).All(c=>!c.DomainScope.ConflictsWith(commands[i].DomainScope)),"not exact disjoint common work command "+i);
            Need(commands.Select(c=>c.Intent.OperationId).Distinct().Count()==count,"native command IDs not unique");
            return commands;
        }
        var times=new List<(double Next,double Enter,bool RowPaint)>();var nextClock=Stopwatch.StartNew();SqlWritePreparedCommand[] held=[];
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND p.work_cost IS NULL AND p.work_sell IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id)",conn,tx);
                hold.Parameters.AddWithValue("@id",edits[0].Id);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==edits[0].Id,"first exact writer row not locked");
                nextClock.Restart();
                for(int i=0;i<edits.Length;i++)
                {
                    Gesture(edits[i],i);
                    if(i==0){burst=State("_scopedCellBurst");queue=State("_scopedQueue");}
                    held=HeldCommands(i+1);
                }
                var paintClock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||ExactPaint(edits.Length,pending:true)||paintClock.Elapsed>TimeSpan.FromSeconds(3),"combined visible native work sums before SQL release");
                ReportPaint(edits.Length,"held");
                Need(ExactPaint(edits.Length,pending:true),"combined row/group/total/six tiles missing before ACK");
                held=HeldCommands(edits.Length);
                Console.WriteLine($"SUMMARY_WORK_BURST_PENDING edits={edits.Length} one_fifo=true all_no_ack=true exact_row_group_total_six_tiles=true combined_render_ms={paintClock.Elapsed.TotalMilliseconds:F1}");
                foreach(var e in edits)
                {
                    var row=Row(e.Id);var col=Column(e.Column);grid.ScrollIntoView(row,col);grid.UpdateLayout();
                    Need(VisibleText(ScopedEnterHarness.VisibleCell(grid,row,col)).Contains(Money.Format((decimal)e.After)),"actual unit template missing value "+e.Id);
                    var amount=frames[^1].Rows.Single(r=>r.Id==e.Id);var money=Sum(e.Field=="work_cost"?amount.WCost:amount.WSell);
                    var sumCol=Column(e.SumColumn);grid.ScrollIntoView(row,sumCol);grid.UpdateLayout();
                    Need(VisibleText(ScopedEnterHarness.VisibleCell(grid,row,sumCol)).Contains(money),"actual work amount template missing value "+e.Id);
                }
                held=HeldCommands(edits.Length);
            }
            catch
            {
                ReportInputs();
                Console.WriteLine($"SUMMARY_WORK_BURST_PARTIAL committed_gestures={times.Count} pending_commands={(Member(burst,"Accepted") as ICollection)?.Count} queue_pending={(queue as ContractCellSaveQueue)?.PendingCount} unsafe={Unsafe()} no_retry=true");
                throw;
            }
            finally{tx.Rollback();}
        }
        // No retries, even if a gesture or paint failed. The held lock is always
        // released; the disposable fixture is inspected by the coordinator.
        Program.PumpUntil(()=>Unsafe()||Idle(),"work FIFO native settle");
        var confirmed=History("_scopedUndo");var opIds=new HashSet<Guid>();
        Need(!Unsafe()&&confirmed.Length==edits.Length&&History("_scopedRedo").Length==0,"seven individual confirmed undo steps missing");
        var desired=new Dictionary<(long,string),SqlWriteValue>(original);
        for(int i=0;i<edits.Length;i++)
        {
            Need(confirmed[i].Command.Intent.OperationId==held[i].Intent.OperationId,"receipt not from held ticket");
            VerifyReceipt(confirmed[i],edits[i],false);desired[(edits[i].Id,edits[i].Field)]=SqlWriteValue.From(edits[i].After);
        }
        Confirm(desired);Need(ExactPaint(edits.Length),"settled native work paint differs");
        for(int i=edits.Length-1;i>=0;i--)HistoryAction(true,i,i);
        for(int i=0;i<edits.Length;i++)HistoryAction(false,i,i+1);
        for(int i=edits.Length-1;i>=0;i--)HistoryAction(true,i,i);
        Confirm(original);
        Need(opIds.Count==edits.Length*4&&JournalCount()==opIds.Count&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==edits.Length,"exact 28 individual journal receipts and restore required");
        ReportInputs();
        double maxEnter=times.Max(t=>t.Enter),maxNext=times.Skip(1).Max(t=>t.Next);
        Console.WriteLine($"SUMMARY_WORK_BURST_RESULT edits={edits.Length} journal={opIds.Count} exact_native=true exact_restore=true own_undo_redo=true enter_max_ms={maxEnter:F1} next_max_ms={maxNext:F1} under_50ms={maxEnter<50&&maxNext<50} pass={maxEnter<500&&maxNext<500}");
        return maxEnter<500&&maxNext<500?0:1;

        void ReportInputs()
        {
            for(int i=0;i<times.Count;i++)Console.WriteLine($"SUMMARY_WORK_BURST_INPUT row={edits[i].Id} field={edits[i].Field} enter_return_ms={times[i].Enter:F1} {(i==0?"first_editor_ms":"enter_to_next_editor_ms")}={times[i].Next:F1} immediate_row_money={times[i].RowPaint}");
        }
        void Gesture(Edit e,int index)
        {
            var row=Row(e.Id);var col=Column(e.Column);grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("Missing real cell "+e.Id);
            var input=e.After.ToString("R",CultureInfo.InvariantCulture);
            GridEditingChecks.Click(cell,1);
            Need(cell.IsKeyboardFocusWithin&&!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"single click missed "+e.Id);
            var typed=GridEditingChecks.TypeAtCell(cell,input[..1]);var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input[..1],"first key refused "+e.Id+" "+e.Field);
            var ready=nextClock.Elapsed.TotalMilliseconds;
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Need(editor!.Text==input&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"editor lost input "+e.Id);
            int commits=0;bool canceled=false;
            void End(object? _,DataGridCellEditEndingEventArgs args)
            {if(ReferenceEquals(args.Row.Item,row)&&ReferenceEquals(args.Column,col)&&args.EditAction==DataGridEditAction.Commit){commits++;canceled|=args.Cancel;}}
            grid.CellEditEnding+=End;var enterClock=Stopwatch.StartNew();
            try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;}
            var elapsed=enterClock.Elapsed.TotalMilliseconds;nextClock.Restart();
            Need(commits==1&&!canceled&&!cell.IsEditing,"Enter did not commit exactly once "+e.Id);
            var native=frames[index+1].Rows.Single(r=>r.Id==e.Id);
            times.Add((ready,elapsed,Paint(row).SequenceEqual(Values(native.MCost,native.MSell,native.WCost,native.WSell))));
        }
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Edit e,bool inverse)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(cmd.Adapter is SqlPurchasePriceKeyCommand&&opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null&&
                receipt.Changes is [var change]&&change.Target==e.Target&&change.Before.MatchesNative(inverse?e.After:null)&&change.After.MatchesNative(inverse?null:e.After),"exact own work receipt mismatch "+e.Id);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&
                r.GetByte(2)==1&&!r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"actual journal mismatch");
        }
        void HistoryAction(bool undo,int index,int prefix)
        {
            var from=undo?"_scopedUndo":"_scopedRedo";var to=undo?"_scopedRedo":"_scopedUndo";int n=History(from).Length,m=History(to).Length;
            var button=(Button)page.FindName(undo?"UndoButton":"RedoButton");Need(n>0&&button.IsEnabled,"real own inverse unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History(from).Length==n-1,"real own "+(undo?"Undo":"Redo"));
            Need(!Unsafe()&&History(from).Length==n-1&&History(to).Length==m+1,"own history not moved exactly once");
            var e=edits[index];VerifyReceipt(History(to)[^1],e,undo);desired[(e.Id,e.Field)]=SqlWriteValue.From(undo?null:e.After);
            Confirm(desired);Need(ExactPaint(prefix),"exact own inverse dependent paint mismatch "+e.Id);
        }
        void Confirm(IReadOnlyDictionary<(long,string),SqlWriteValue> expected)
        {
            var actual=ReadRows();Need(actual.Count==expected.Count&&expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"native work or untouched field changed");
        }
        long JournalCount()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return Convert.ToInt64(sql.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        Dictionary<(long,string),SqlWriteValue> ReadRows()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using var sql=new SqlCommand("SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.qty,p.price,p.purchase_price,p.work_price,p.work_cost,p.work_sell,p.formulas,(SELECT COUNT_BIG(*) FROM dbo.procurement pr WHERE pr.position_id=p.id) procurement_count FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id",conn,tx);
            sql.Parameters.AddWithValue("@doc",document);var rows=new Dictionary<(long,string),SqlWriteValue>();
            using(var r=sql.ExecuteReader())while(r.Read())
            {
                var id=Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture);
                for(int i=1;i<r.FieldCount;i++)rows.Add((id,r.GetName(i)),SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i)));
            }
            tx.Commit();return rows;
        }
    }
    private static IEnumerable<string> VisibleText(DependencyObject? element)
    {
        if(element is null)yield break;
        if(element is TextBlock {IsVisible:true} label)yield return label.Text;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)foreach(string text in VisibleText(VisualTreeHelper.GetChild(element,i)))yield return text;
    }
}
