using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real routed native Summary group editing with the first complete physical
// group held by a separate read-only SQL transaction. No fake receipts or
// direct private writer/editor admission. Run this exact fixture once only.
internal static class RuntimeSummaryGroupWorkBurstChecks
{
    private const int Document=30072;
    private const string Database="GmcSmetaPilot_Test_Dot_GroupWorkUiB_20261227",Deployment="56fe2900eed14095a35bb117462c4dc4";
    private static readonly Guid DatabaseGuid=Guid.Parse("38b6dd2a-15ce-4d2e-938e-f085d1987fb0"),Epoch=Guid.Parse("843f048c-c6a4-4af7-a358-2055016b9567");
    private const string TabsDatabase="GmcSmetaPilot_Test_Dot_GroupWorkTabs_20261227",TabsDeployment="73ec6b016ac04eff9253a69bd92f7aa8";
    private static readonly Guid TabsDatabaseGuid=Guid.Parse("097e0756-7dab-40be-8989-25e8f1ae3593"),TabsEpoch=Guid.Parse("74991f0f-38c8-4bdc-b9a2-184990752c02");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private sealed record Group(long System,long[] Ids,string Field,double Desired,double? Original)
    {internal string Column=>Field=="work_cost"?"w_ucost":"w_usell";}
    private static readonly Group[] Groups=[new(42949,[71124,71125,71126,71127],"work_cost",7,null),
        new(42950,[71128,71129,71130,71131],"work_sell",8,null),new(42951,[71132,71133,71134,71135],"work_sell",0,312312)];
    private static readonly long[] Ids=Groups.SelectMany(g=>g.Ids).ToArray();
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("REAL_GROUP_WORK_BURST: "+why);}
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
        row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,string Owner,string Systems,
        string OtherPositions,Dictionary<(long,string),SqlWriteValue> Work,Dictionary<(long,string),SqlScopedNumericCell> Numbers,long Journal);
    private static string Digest(SqlDataReader reader,Action<SqlDataReader>? capture,out int count,params string[] omit)
    {
        int rows=0;var hash=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(reader.FieldCount);
            while(reader.Read())
            {
                rows++;writer.Write(true);capture?.Invoke(reader);
                for(int i=0;i<reader.FieldCount;i++)
                {var field=reader.GetName(i);writer.Write(field);if(!omit.Contains(field,StringComparer.Ordinal))SqlNativeValueWitness.WriteEvidence(writer,reader,i);}
            }
            writer.Write(false);
        });count=rows;return hash;
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        bool tabs=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_TABS")=="1";
        var epoch=tabs?TabsEpoch:Epoch;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_BURST")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1"&&document==Document&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==(tabs?TabsDatabase:Database)&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==(tabs?TabsDatabaseGuid:DatabaseGuid)&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")== (tabs?TabsDeployment:Deployment)&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var generation)&&generation==epoch&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact untouched private WPF fixture");
        object? S(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        string State()=> $"unsafe={Unsafe()} pending={S("_scopedWritePending")} writes={S("_pendingWrites")} readback={S("_saveAwaitingReadback")} save_error={S("_saveError")} conflict={S("_serverConflict")} unresolved={S("_scopedUnresolved") is not null}";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            S(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        var session=(Guid)S("_scopedSession")!;
        var ledger=(CellEditRecoveryLedger)S("_cellRecovery")!;
        bool SummaryCurrent()=>Idle()&&!Unsafe()&&Equals(S("_visibleEstimateMode"),"summary")&&
            S("_scopedCursor") is SqlWriteFeedCursor current&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
            current.IsSameCompletedCheckpoint(summary)&&S("_costSummaryData") is CostSummaryData;
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&ledger.Count==0,"fresh real owner/history required");
        // Warm both real sibling tabs for the exact same native owner before
        // entering the group. work_cost/work_sell are not contract work_price,
        // so neither Materials money nor the KP contract amount should change.
        var kpGrid=(DataGrid)page.FindName("EstimateGrid");
        string[] KpPaint()=>kpGrid.Items.OfType<EditableEstimateRow>().Select(r=>$"{r.Id}|{r.Source.SystemId}|{r.PreviewQtyText}|{r.PreviewPriceText}|{r.DisplayAmountText}|{r.PreviewPurchaseText}")
            .Concat(new[]{"MaterialsText","TotalText","VatText"}.Select(n=>((TextBlock)page.FindName(n)).Text)).ToArray();
        DataGrid? matGrid=null;FrameworkElement? matPanel=null;
        string[] MatPaint()=>matGrid!.Items.OfType<EstimateView.MaterialsRow>()
            .Select(r=>$"{r.SystemId}|{r.PositionId}|{string.Join(',',r.MemberIds)}|{r.QtyText}|{r.PriceText}|{r.PendingCostText}|{r.PendingAmountText}|{r.PendingPurchaseAmount}|{r.PendingMarginText}")
            .Concat(new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(n=>((TextBlock)matPanel!.FindName(n)).Text)).ToArray();
        string[]? kpInitial=null,matInitial=null;
        ContractTotals? contractInitial=null;
        if(tabs)
        {
            Need(Equals(S("_visibleEstimateMode"),"estimate")&&((RadioButton)page.FindName("EstimateModeTab")).IsChecked==true&&
                kpGrid.IsVisible&&S("_estimate") is EstimateDocument,"exact initial KP view missing");
            kpGrid.UpdateLayout();Need(GridViewportOffsets.VisibleItems(kpGrid).Any(),"actual initial KP rows missing");
            kpInitial=KpPaint();contractInitial=((EstimateDocument)S("_estimate")!).Totals;
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&S("_materialsData") is CostMaterialsData&&
                S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&S("_scopedCursor") is SqlWriteFeedCursor parent&&material.IsSameCompletedCheckpoint(parent),
                "exact native warm Materials baseline");
            matPanel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
            matGrid=(DataGrid)matPanel.FindName("MaterialsGrid");matGrid.UpdateLayout();
            Need(!Unsafe()&&matGrid.IsVisible&&GridViewportOffsets.VisibleItems(matGrid).Any()&&
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked==true,"actual initial Materials rows missing");
            matInitial=MatPaint();
            Console.WriteLine($"GROUP_UI_TAB_BASELINE kp_rows={kpGrid.Items.Count} materials_rows={matGrid.Items.Count} same_contract_amounts=true");
        }
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||SummaryCurrent(),"current native Summary opening");
        Need(SummaryCurrent()&&Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("_summaryMissingOn") is false,"ordinary unfiltered KP Summary unavailable "+State());
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");grid.UpdateLayout();
        var warm=(CostSummaryData)S("_costSummaryData")!;
        var doc=(EstimateDocument)S("_estimate")!;
        var source=grid.ItemsSource;
        EstimateView.SummaryRow Header(Group g)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==g.System);
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible);
        Need(!Column("w_ucost").IsReadOnly&&!Column("w_usell").IsReadOnly&&Groups.All(g=>Header(g).MemberIds.SequenceEqual(g.Ids))&&
            Ids.All(id=>Row(id) is {Kind:"pos",IsFact:false,IsWork:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&id==physical),"exact complete native group UI membership missing");
        var before=Read();
        Need(before.Journal==0&&before.Cursor.ProtocolEpoch==epoch&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            !before.Graph.HasOtherContract&&before.Graph.HasCompleteNativeSnapshot&&doc is {Locked:false,MoneyFromStages:false,SmrMode:"pos"}&&doc.ContractId==Document&&
            warm.Rows.Count==47&&Groups.All(g=>g.Ids.All(id=>before.Work[(id,g.Field)].MatchesNative(g.Original))),"exact pristine baseline differs; no replay");
        var original=before.Graph;
        var desired=Groups.Select(g=>g.Ids.Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,g.Field),
            before.Work[(id,g.Field)],SqlWriteValue.From(g.Desired))).ToArray()).ToArray();
        // Independent expected physical row products from native raw quantities;
        // no production group preview/preparation is pre-warmed by the oracle.
        var frames=new CostSummaryData[4];frames[0]=warm;
        for(int i=0;i<Groups.Length;i++)
        {
            var g=Groups[i];var rate=Money.FromDouble(g.Desired);
            frames[i+1]=frames[i] with {Rows=frames[i].Rows.Select(r=>
            {
                if(!g.Ids.Contains(r.Id))return r;
                Need(r.SystemId==g.System&&r.ProcurementIdentityKnown&&r.NativeProcurementId is null&&!r.Fact&&!r.Kids&&!r.Work&&r.FactPrice is null&&r.ComponentCost==0m&&
                    original.Cells[new(SqlWriteEntity.Position,r.Id,"qty")].Value is double q&&r.Qty==Money.FromDouble(q),"independent group row preimage differs");
                var amount=Money.Amount(r.Qty,rate,MidpointRounding.ToEven);
                return g.Field=="work_cost"?r with{UWcost=rate,WCost=amount,NowCost=false}:r with{UWsell=rate,WSell=amount,NowSell=false};
            }).ToArray()};
        }
        var leafUnits=Ids.ToDictionary(id=>id,id=>(Row(id).PreviewWorkCostText,Row(id).PreviewWorkSellText));
        var groupUnits=Groups.ToDictionary(g=>g.System,g=>(Header(g).PreviewWorkCostText,Header(g).PreviewWorkSellText));
        bool ExactPaint(int prefix,bool report=false)
        {
            bool ok=true;var frame=frames[prefix];var amounts=CostSummaryAmounts.Calculate(frame);
            foreach(var g in Groups)
            {
                foreach(var id in g.Ids)
                {
                    var row=Row(id);var expected=frame.Rows.Single(r=>r.Id==id);var units=leafUnits[id];
                    if(Array.IndexOf(Groups,g)<prefix)
                    {
                        var text=SummaryMoneyDisplay.Unit(Money.FromDouble(g.Desired),false,false).Text;
                        units=g.Field=="work_cost"?(text,units.Item2):(units.Item1,text);
                    }
                    bool same=Paint(row).SequenceEqual(Values(expected.MCost,expected.MSell,expected.WCost,expected.WSell))&&
                        row.PreviewWorkCostText==units.Item1&&row.PreviewWorkSellText==units.Item2;
                    if(report&&!same)Console.WriteLine($"GROUP_UI_LEAF_MISMATCH id={id} got={string.Join('|',Paint(row))}/{row.PreviewWorkCostText}/{row.PreviewWorkSellText} expected={string.Join('|',Values(expected.MCost,expected.MSell,expected.WCost,expected.WSell))}/{units.Item1}/{units.Item2}");
                    ok&=same;
                }
                var header=Header(g);var group=frame.Rows.Where(r=>g.Ids.Contains(r.Id)).ToArray();var headerUnits=groupUnits[g.System];
                if(Array.IndexOf(Groups,g)<prefix)
                {
                    var text=g.Desired==0?"":Money.Format(Money.FromDouble(g.Desired));
                    headerUnits=g.Field=="work_cost"?(text,headerUnits.Item2):(headerUnits.Item1,text);
                }
                var want=Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell));
                bool sameHeader=Paint(header).SequenceEqual(want)&&header.PreviewWorkCostText==headerUnits.Item1&&header.PreviewWorkSellText==headerUnits.Item2;
                if(report&&!sameHeader)Console.WriteLine($"GROUP_UI_HEADER_MISMATCH system={g.System} got={string.Join('|',Paint(header))}/{header.PreviewWorkCostText}/{header.PreviewWorkSellText} expected={string.Join('|',want)}/{headerUnits.Item1}/{headerUnits.Item2}");
                ok&=sameHeader;
            }
            var footer=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
            var sums=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
            bool total=Paint(footer).SequenceEqual(sums);if(report&&!total)Console.WriteLine($"GROUP_UI_FOOTER_MISMATCH got={string.Join('|',Paint(footer))} expected={string.Join('|',sums)}");
            ok&=total;
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            foreach(var (name,value) in tiles)
            {
                var tile=panel.FindName(name) as TextBlock;bool same=tile is {IsVisible:true}&&tile.Text==Money.Format(value);
                if(report&&!same)Console.WriteLine($"GROUP_UI_TILE_MISMATCH {name}: {tile?.Text} expected {Money.Format(value)}");ok&=same;
            }
            return ok;
        }
        // Compare native displayed operands/amounts separately from raw SQL
        // bits, since the independent expected DOM DTO does not own native
        // replacement evidence for edited work fields.
        bool ExactPublished(int prefix)=>SummaryCurrent()&&S("_scopedCellBurst") is null&&S("_saveAwaitingReadback") is false&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Count==frames[prefix].Rows.Count&&
            frames[prefix].Rows.All(expected=>current.Rows.SingleOrDefault(r=>r.Id==expected.Id) is {} actual&&
                actual.UWcost==expected.UWcost&&actual.UWsell==expected.UWsell&&actual.WCost==expected.WCost&&actual.WSell==expected.WSell&&
                actual.Qty==expected.Qty&&actual.MCost==expected.MCost&&actual.MSell==expected.MSell&&actual.ProcurementIdentityKnown==expected.ProcurementIdentityKnown&&
                actual.NativeProcurementId==expected.NativeProcurementId)&&ExactPaint(prefix);
        Need(ExactPaint(0,report:true),"native initial display differs");
        bool Gesture(Group g,string label,bool refuse=false)
        {
            var row=Header(g);var col=Column(refuse?g.Field=="work_cost"?"w_usell":"w_ucost":g.Column);
            var watch=Stopwatch.StartNew();var cell=ScopedEnterHarness.VisibleCell(grid,row,col);bool visible=cell is not null;
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            var scroll=watch.Elapsed.TotalMilliseconds;Need(cell is not null,"actual mounted group cell missing "+label);
            watch.Restart();GridEditingChecks.Click(cell!,1);
            bool selected=ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing;
            var click=watch.Elapsed.TotalMilliseconds;watch.Restart();
            var input=refuse?"99":g.Desired.ToString(CultureInfo.InvariantCulture);
            var typed=GridEditingChecks.TypeAtCell(cell!,input);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool opened=selected&&typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input;
            var symbol=watch.Elapsed.TotalMilliseconds;int commits=0;bool canceled=false;double enter=0;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
            if(opened&&!refuse)
            {
                grid.CellEditEnding+=End;watch.Restart();
                try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;enter=watch.Elapsed.TotalMilliseconds;}
            }
            bool accepted=opened&&!refuse&&commits==1&&!canceled&&GridEditInteraction.EditingCellContent(grid) is null;
            if(!accepted&&editor is not null)grid.CancelEdit(DataGridEditingUnit.Cell);
            Console.WriteLine($"GROUP_UI_GESTURE {label} system={g.System} visible={visible} scroll_ms={scroll:F2} click_ms={click:F2} first_symbol_ms={symbol:F2} enter_ms={enter:F2} opened={opened} accepted={accepted} {State()}");
            return refuse?!opened:accepted;
        }
        SqlWritePreparedCommand[] Held()=>((System.Collections.IEnumerable?)Member(S("_scopedCellBurst"),"Accepted"))?.Cast<object>()
            .Select(a=>(SqlWritePreparedCommand)Member(a,"Command")!).ToArray()??[];
        bool tabOk=!tabs;
        var held=Array.Empty<SqlWritePreparedCommand>();
        bool HeldUnchanged(object? burst,SqlWritePreparedCommand[] commands,int pendingRecovery) =>
            !Unsafe()&&ReferenceEquals(S("_scopedCellBurst"),burst)&&ReferenceEquals(grid.ItemsSource,source)&&
            Held().SequenceEqual(commands)&&History("_scopedUndo").Length==0&&ledger.Count==pendingRecovery&&
            S("_scopedWritePending") is true&&S("_saveAwaitingReadback") is false;
        string TabState(RadioButton target)
        {
            var accepted=S("CurrentAcceptedCellTab");var navigable=S("NavigableCellTab");
            bool pending=typeof(EstimateView).GetMethod("HasPendingTabWrite",Members)!.Invoke(page,[target]) is true;
            bool? origin=(Member(accepted,"SummaryOriginReturn") as Func<bool>)?.Invoke();
            var view=(System.ComponentModel.IEditableCollectionView)grid.Items;
            return $"mode={S("_visibleEstimateMode")} checked={target.IsChecked} pending_tab={pending} accepted={accepted is not null} navigable={navigable is not null} origin_current={origin} editor={GridEditInteraction.EditingCellContent(grid) is not null} row_edit={view.IsEditingItem} source_same={ReferenceEquals(source,grid.ItemsSource)} {State()}";
        }
        bool Tab(string radio,string mode,FrameworkElement shown,DataGrid targetGrid,Func<bool> expected,
            object? burst,SqlWritePreparedCommand[] commands,int pendingRecovery)
        {
            var target=(RadioButton)page.FindName(radio);
            var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=target};
            var initial=TabState(target);var watch=Stopwatch.StartNew();
            target.RaiseEvent(args);
            var previewMs=watch.Elapsed.TotalMilliseconds;
            if(!args.Handled)target.IsChecked=true;
            var checkedMs=watch.Elapsed.TotalMilliseconds;
            bool displayed=!args.Handled&&target.IsChecked==true&&Equals(S("_visibleEstimateMode"),mode)&&shown.IsVisible;
            bool ready=false;
            if(displayed)
            {
                targetGrid.UpdateLayout();
                Program.PumpUntil(()=>Unsafe()||!HeldUnchanged(burst,commands,pendingRecovery)||
                    (ready=targetGrid.IsVisible&&GridViewportOffsets.VisibleItems(targetGrid).Any()&&expected())||
                    watch.ElapsedMilliseconds>1000,"first exact visible held-group tab "+mode);
            }
            bool ok=displayed&&ready&&HeldUnchanged(burst,commands,pendingRecovery)&&
                GridEditInteraction.EditingCellContent(grid) is null&&!((System.ComponentModel.IEditableCollectionView)grid.Items).IsEditingItem;
            Console.WriteLine($"GROUP_UI_TAB target={mode} preview_ms={previewMs:F2} checked_ms={checkedMs:F2} exact_frame_ms={watch.Elapsed.TotalMilliseconds:F2} preview_refused={args.Handled} visible={displayed} frame={ready} accepted_unchanged={HeldUnchanged(burst,commands,pendingRecovery)} pass={ok} before=[{initial}] after=[{TabState(target)}]");
            return ok;
        }
        bool NavigateHeld()
        {
            var burst=S("_scopedCellBurst");var pendingRecovery=ledger.Count;
            Need(pendingRecovery==0&&HeldUnchanged(burst,held,pendingRecovery)&&
                Member(Member(burst,"SummaryGroupLane"),"Reservations") is System.Collections.ICollection {Count:3},
                "exact held group owner/recovery before tab test");
            // A fourth disjoint visible group is typed but never submitted.
            // Find it by the same live read-only owner gate, then use the real
            // cell click/first-key route; no private BeginEdit or writer.
            var availability=typeof(EstimateView).GetMethod("SummaryGroupWorkAvailable",Members)!;
            var draft=grid.Items.OfType<EstimateView.SummaryRow>().FirstOrDefault(r=>r.IsSystemHeader&&
                !r.MemberIds.Any(Ids.Contains)&&availability.Invoke(page,[r,"w_ucost"]) is true);
            bool draftOpened=false;
            if(draft is not null)
            {
                var column=Column("w_ucost");grid.ScrollIntoView(draft,column);grid.UpdateLayout();
                if(ScopedEnterHarness.VisibleCell(grid,draft,column) is {} cell)
                {
                    GridEditingChecks.Click(cell,1);
                    var typed=GridEditingChecks.TypeAtCell(cell,"777");
                    draftOpened=typed.Handled&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is
                        {IsKeyboardFocusWithin:true,IsReadOnly:false,Text:"777"};
                }
            }
            Console.WriteLine($"GROUP_UI_TAB_DRAFT system={draft?.SystemId} opened={draftOpened} accepted_unchanged={HeldUnchanged(burst,held,pendingRecovery)}");
            Need(HeldUnchanged(burst,held,pendingRecovery),"unsubmitted draft changed accepted group ownership");
            var mat=(FrameworkElement)matPanel!;
            bool matOk=Tab("MaterialsModeTab","materials",mat,matGrid!,()=>MatPaint().SequenceEqual(matInitial!),burst,held,pendingRecovery);
            if(!matOk&&GridEditInteraction.EditingCellContent(grid) is {} editor)
            {
                // Refused preview remains in old tab. Use ordinary Escape,
                // never commit the draft or force navigation; preserve A/B/C.
                Need(HeldUnchanged(burst,held,pendingRecovery),"refused tab changed accepted groups");
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape)
                    {RoutedEvent=Keyboard.KeyDownEvent});
            }
            bool summarize()=>ReferenceEquals(grid.ItemsSource,source)&&ExactPaint(3,report:false);
            bool backMat=Equals(S("_visibleEstimateMode"),"summary")?summarize():
                Tab("SummaryModeTab","summary",panel,grid,summarize,burst,held,pendingRecovery);
            bool kpOk=false,backKp=false;
            if(backMat&&GridEditInteraction.EditingCellContent(grid) is null&&HeldUnchanged(burst,held,pendingRecovery))
            {
                kpOk=Tab("EstimateModeTab","estimate",kpGrid,kpGrid,()=>KpPaint().SequenceEqual(kpInitial!)&&
                    S("_estimate") is EstimateDocument parent&&parent.Totals==contractInitial,burst,held,pendingRecovery);
                backKp=Equals(S("_visibleEstimateMode"),"summary")?summarize():
                    Tab("SummaryModeTab","summary",panel,grid,summarize,burst,held,pendingRecovery);
            }
            Need(Equals(S("_visibleEstimateMode"),"summary")&&GridEditInteraction.EditingCellContent(grid) is null&&
                HeldUnchanged(burst,held,pendingRecovery)&&summarize(),"held tab path did not restore exact Summary owner; no replay");
            Console.WriteLine($"GROUP_UI_TAB_ROUNDTRIP draft_discarded={draftOpened&&matOk} materials={matOk} back_materials={backMat} estimate={kpOk} back_estimate={backKp} exact_accepted=true");
            return draftOpened&&matOk&&backMat&&kpOk&&backKp;
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_cost IS NULL AND p.work_sell IS NULL;",conn,tx){CommandTimeout=5};
                var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);hold.Parameters.Add("@system",SqlDbType.BigInt).Value=Groups[0].System;
                foreach(var id in Groups[0].Ids){idParam.Value=id;Need(Convert.ToInt64(hold.ExecuteScalar())==id,"cannot hold complete exact physical A system");}
                Need(Gesture(Groups[0],"A")&&Gesture(Groups[1],"B-immediate"),"group A/B actual editor refused");
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||clock.ElapsedMilliseconds>3000,"A actual native SQL lock wait");
                Need(blocked&&!Unsafe(),"A was not actually waiting on held physical group "+State());
                Need(Gesture(Groups[2],"C-A-held")&&Gesture(Groups[0],"overlap-refused",true),"independent C or overlapping A control differs");
                clock.Restart();Program.PumpUntil(()=>Unsafe()||Held().Length==3&&ExactPaint(3)||clock.ElapsedMilliseconds>3000,"all complete mounted group amounts before A release");
                held=Held();
                Need(!Unsafe()&&held.Length==3&&held.Select((cmd,i)=>cmd.Intent.Changes.SequenceEqual(desired[i])&&
                    cmd.Intent.AtomicGroupId is not null&&cmd.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummarySaleJournalProof:true} number&&
                    number.MatchesOwnedGroupComposition(Groups[i].Ids)).All(x=>x)&&
                    held.Select((cmd,i)=>held.Take(i).All(prior=>!prior.DomainScope.ConflictsWith(cmd.DomainScope))).All(x=>x)&&
                    Member(Member(S("_scopedCellBurst"),"SummaryGroupLane"),"Members") is IEnumerable<long> reserved&&reserved.ToHashSet().SetEquals(Ids)&&
                    ReferenceEquals(grid.ItemsSource,source)&&History("_scopedUndo").Length==0&&Read().Journal==0,
                    "three exact disjoint native group intents not held before A ACK "+State());
                Need(ExactPaint(3,report:true),"dependent full frame missing while native SQL A is held");
                Console.WriteLine("GROUP_UI_PREACK actual_wait=true accepted=3 full_members=12 journal=0 exact_leaves_groups_footer_six_tiles=true overlap_refused=true");
                if(tabs)
                {
                    tabOk=NavigateHeld();
                    Need(Read().Journal==0&&Convert.ToInt32(inspect.ExecuteScalar())>0,"group ACK arrived before real tab roundtrip");
                }
            }
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==3,"native grouped FIFO, own receipts and readback");
        Need(!Unsafe()&&Idle()&&History("_scopedUndo").Select(h=>h.Command).SequenceEqual(held)&&ledger.Count==0,"native group writes/readback not settled; no replay "+State());
        var saved=History("_scopedUndo");var opIds=new HashSet<Guid>();
        for(int i=0;i<saved.Length;i++)VerifyReceipt(saved[i],i,false);
        SqlLinkedFinancialGraph.Snapshot ExpectedGraph(int prefix)
        {
            var graph=original;
            foreach(var change in desired.Take(prefix).SelectMany(x=>x))graph=graph.ProjectCell(change);
            return graph;
        }
        var expectedGraph=ExpectedGraph(3);
        Same(Read(saved),expectedGraph,3,3,"actual three native group commits");
        if(!ExactPublished(3))ExactPaint(3,report:true);
        Need(ExactPublished(3),"mandatory mounted native grouped readback differs "+State());
        Console.WriteLine("GROUP_UI_SETTLED 3 exact native journal receipts / 12 physical writes, complete mounted Summary, all owner fields preserved");
        for(int i=2;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real group own Undo unavailable at slot "+i);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int prefix=i;Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==prefix,"actual toolbar group own Undo "+(i+1));
            Need(!Unsafe()&&History("_scopedUndo").Length==i&&History("_scopedRedo").Length==3-i&&ledger.Count==0,"group own Undo/readback refused; no retry "+State());
            var inverse=History("_scopedRedo")[^1];VerifyReceipt(inverse,i,true);
            expectedGraph=ExpectedGraph(i);
            Same(Read([inverse,..saved.Take(i)]),expectedGraph,i,6-i,"own inverse "+(i+1));
            if(!ExactPublished(i))ExactPaint(i,report:true);
            Need(ExactPublished(i),"mounted partial own group restoration differs "+State());
            Console.WriteLine($"GROUP_UI_UNDO slot={i+1} preserved_prefix={i} native_exact=true mounted_exact=true");
        }
        Need(tabOk,"held group tab/draft scenario failed, native A/B/C safely restored");
        Console.WriteLine("PASS REAL_GROUP_WORK_BURST three independent actual WPF group entries before SQL ACK, all 6 real ordered group receipts and 24 raw physical changes, complete native graph + mounted original restored by own toolbar Undo; "+
            (tabs?"actual Materials/KP roundtrip and draft cancellation before ACK":"tab switch not exercised"));
        return 0;

        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var (cmd,result)=step;var receipt=result.Receipt;
            var changes=desired[index].Select(c=>new SqlWriteAppliedChange(c.Target,inverse?c.Desired:c.Expected,inverse?c.Expected:c.Desired));
            Need(opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result)&&receipt is not null&&receipt.Changes.SequenceEqual(changes)&&
                cmd.Adapter is SqlPurchasePriceKeyCommand number&&number.MatchesOwnedGroupComposition(Groups[index].Ids),"exact own full native group receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable native journal receipt differs");
        }
        void Same(NativeImage image,SqlLinkedFinancialGraph.Snapshot graph,int prefix,int journal,string phase)
        {
            var work=new Dictionary<(long,string),SqlWriteValue>(before.Work);
            foreach(var change in desired.Take(prefix).SelectMany(x=>x))work[(change.Target.Id,change.Target.Field)]=change.Desired;
            Need(image.Journal==journal&&image.Owner==before.Owner&&image.Systems==before.Systems&&image.OtherPositions==before.OtherPositions&&
                SqlLinkedFinancialGraph.Same(image.Graph,graph)&&image.Work.Count==work.Count&&work.All(x=>image.Work.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),
                phase+": native graph/raw work or unrelated native columns changed");
        }
        NativeImage Read(params (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] terminal)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"native epoch changed");
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
            using var sql=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                    AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=N'pos'
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
                SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                  CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) THEN 1 ELSE 0 END,
                  CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id) THEN 1 ELSE 0 END
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.id IN(42949,42950,42951) ORDER BY p.id;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                """,conn,tx);
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
            string owner,systems,other;long journal;var work=new Dictionary<(long,string),SqlWriteValue>();
            using(var r=sql.ExecuteReader())
            {
                owner=Digest(r,null,out var owners);Need(owners==1&&r.NextResult(),"exact unsigned standalone KP missing");
                systems=Digest(r,null,out int numSystems);Need(numSystems==20&&r.NextResult(),"system set changed");
                int key=r.GetOrdinal("id"),cost=r.GetOrdinal("work_cost"),sell=r.GetOrdinal("work_sell");
                other=Digest(r,row=>{var id=row.GetInt64(key);work.Add((id,"work_cost"),SqlWriteValue.From(row.IsDBNull(cost)?null:row.GetValue(cost)));work.Add((id,"work_sell"),SqlWriteValue.From(row.IsDBNull(sell)?null:row.GetValue(sell)));},out var rows,"work_cost","work_sell");
                Need(rows==47&&r.NextResult(),"physical row set changed");var members=new Dictionary<long,List<long>>();
                while(r.Read())
                {
                    Need(r.IsDBNull(2)&&r.IsDBNull(3)&&!r.GetBoolean(4)&&r.GetInt32(5)==0&&r.GetInt32(6)==0,"group linked/child/procurement/hidden row changed");
                    var sy=r.GetInt64(1);if(!members.TryGetValue(sy,out var ids))members.Add(sy,ids=new());ids.Add(r.GetInt64(0));
                }
                Need(members.Count==3&&Groups.All(g=>members.TryGetValue(g.System,out var ids)&&ids.SequenceEqual(g.Ids))&&r.NextResult()&&r.Read(),"exact complete group membership changed");
                journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"unexpected native Snapshot result");
            }
            var targets=Ids.Select(id=>((long)Document,id)).ToArray();
            var numbers=SqlScopedNumericCell.FromProjection(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkCost,requireInEstimate:true)
                .Concat(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkSell,requireInEstimate:true)).ToArray(),default)
                .ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));
            Need(numbers.Count==24&&numbers.All(x=>x.Value.Value.Equals(work[x.Key]))&&terminal.All(t=>
                t.Command.Adapter is SqlPurchasePriceKeyCommand number&&number.MatchesOrdinarySummaryWorkReadback(conn,tx,t.Result.Receipt!,numbers,default)),"exact group native selector/receipt readback differs");
            tx.Commit();return new(cursor,graph,owner,systems,other,work,numbers,journal);
        }
    }
}
