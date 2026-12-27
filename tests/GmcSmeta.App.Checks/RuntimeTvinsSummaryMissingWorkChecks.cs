using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Real Summary missing-work-sale menu: empty mask, exact B1 nowsell membership,
// one idle native edit, then own toolbar Undo. No pre-ACK speed or route claim.
// Distinct fresh supplied-copy identity. A single measured native attempt only.
internal static class RuntimeTvinsSummaryMissingWorkChecks
{
    internal const string Flag="GMC_INPUT_FINALQA_TVINS_MISSING_WORK_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_TvinsMissingWork_20261229B",Deployment="d587aadb2cdc4a8c91ea858a05b77145";
    private static readonly Guid DatabaseGuid=new("2264ac15-1938-4e1f-9d2d-3474cc12ea14"),Epoch=new("855aa8fb-8778-4f02-8a5b-20039bfd1088");
    private const int Document=20066,ObjectId=10016,Positions=1248,Systems=90;
    private const long A=58123,B=57967,C=57173,FilterSystem=32559;
    private static readonly long[] B1=[57173L,57338L,57545L,57958L,57967L,58122L,58123L,81191L];
    private const double Desired=123d;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQATvinsMissingWorkB-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_SUMMARY_MISSING_WORK: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            DatabaseGuid!=Guid.Empty&&Epoch!=Guid.Empty&&Deployment.Length==32&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),"exact pristine TVINS missing-work fixture required; never replay");
    }
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static SqlWriteTarget Target(long id,string field="work_sell")=>new(SqlWriteEntity.Position,id,field);
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,string Procurement,HashSet<long> ExactProcurement);
    private static Native Read(string cs,string nonce)
    {
        var baseline=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,document:Document,objectId:ObjectId,positions:Positions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var floor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(floor.IsSameCompletedCheckpoint(baseline.Cursor),"graph/procurement snapshot differs");
        using var cmd=new SqlCommand("""
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.procurement pr ON p.id=pr.position_id JOIN dbo.suppliers v ON v.id=pr.supplier_id
            WHERE s.contract_id=@doc AND s.id=@sys AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND NULLIF(v.name,N'') IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id)
            ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@sys",FilterSystem);
        using var r=cmd.ExecuteReader();var digest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read()){w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);
        });
        Need(r.NextResult(),"native exact procurement target witness missing");var seen=new HashSet<long>();while(r.Read())Need(seen.Add(r.GetInt64(0)),"duplicate procurement witness");
        Need(seen.SetEquals(B1)&&r.NextResult()&&r.Read()&&r.GetInt64(0)==baseline.Journal&&!r.Read()&&!r.NextResult(),"exact positive procurement/NULL fact/supplier/independent root proof differs");
        r.Close();tx.Commit();return new(baseline,digest,seen);
    }
    private static string Amount(decimal value)=>Math.Abs(value)>=0.005m?Money.Format(value):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Amount(mc),Amount(ms),Amount(wc),Amount(ws),Amount(mc+wc+oc),Amount(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,row.ShownMoney.Value.WCostText,
        row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var before=Read(cs,nonce);var graph=before.Header.Graph;
        Need(before.Header.Journal==0&&graph.Cells.Count==16599&&graph.HasCompleteNativeSnapshot&&
            graph.Cells[new(SqlWriteEntity.Contract,Document,"smr_mode")].MatchesNative("sum")&&
            graph.Cells.Keys.Count(k=>k.Entity==SqlWriteEntity.System&&k.Field=="contract_id")==Systems&&graph.Cells[Target(A,"work_cost")].MatchesNative(1300d)&&
            graph.Cells[Target(B,"work_cost")].MatchesNative(500d)&&graph.Cells[Target(C,"work_cost")].MatchesNative(1300d)&&B1.All(id=>graph.Cells[Target(id)].Value is null&&
                graph.Cells[Target(id,"parent_id")].Value is null&&graph.Cells[Target(id,"stage_src")].Value is null&&
                graph.Cells[Target(id,"system_id")].MatchesNative(FilterSystem)&&graph.Cells[Target(id,"out_of_kp")].MatchesNative(false)&&
                graph.Cells[Target(id,"work_cost")].Value is double rate&&rate>0d),"exact live-user raw NULL originals differ");
        object? S(string name)=>M(page,name);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"summary")&&S("SummarySnapshotReady") is true&&S("_scopedCursor") is SqlWriteFeedCursor floor&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&ReferenceEquals(S("_scopedSummaryOwner"),floor)&&summary.IsCompletedContinuationOf(floor);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string State()=> $"failed={Failed()} ready={Ready()} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} conflict={S("_serverConflict")} undo={History().Length} saveerror={S("_saveError")}";
        void Wait(string phase,Func<bool> current)
        {
            Program.PumpUntil(()=>Failed()||current(),phase);
            Need(!Failed()&&current(),phase+" "+State()+" no replay");
        }
        var session=(Guid)S("_scopedSession")!;Need(!Failed()&&History().Length==0&&History(false).Length==0,"fresh UI history required");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;Wait("open current actual Summary",Ready);
        var pane=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;var grid=(DataGrid)pane.FindName("SummaryGrid");
        var original=(CostSummaryData)S("_costSummaryData")!;var parent=(EstimateDocument)S("_estimate")!;
        Need(parent.SmrMode=="sum"&&!parent.MoneyFromStages&&S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&
            S("_scopedCursor") is SqlWriteFeedCursor current&&current.IsSameCompletedCheckpoint(before.Header.Cursor)&&
            original.Rows.Count==431&&B1.All(id=>original.Rows.Single(r=>r.Id==id) is {UWsell:null,NowSell:true,ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false}),
            "exact native displayed TVINS work-only rows differ");
        // Genuine WPF picker/checkbox controls. The system ID is pinned,
        // the caption is looked up only on this current owner, never logged.
        Need(S("_summarySelectedSystems") is HashSet<long>{Count:0}&&S("_summaryMissingOn") is false&&
            pane.FindName("SummarySearch") is TextBox {Text.Length:0},"fresh unfiltered Summary expected");
        var full=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").SelectMany(r=>r.MemberIds).Order().ToArray();
        Need(full.SequenceEqual(original.Rows.Select(r=>r.Id).Order()),"exact unfiltered full membership differs");
        var wanted=original.Rows.Where(r=>r.SystemId==FilterSystem).Select(r=>r.Id).Order().ToArray();
        Need(wanted.SequenceEqual(B1)&&new[]{A,B,C}.All(wanted.Contains)&&wanted.Length<full.Length,"exact B1 native membership differs");
        var options=(List<(long Id,string Label)>)S("_summarySystemOptions")!;
        var choice=options.Single(o=>o.Id==FilterSystem);
        Need(!string.IsNullOrWhiteSpace(choice.Label)&&options.Count(o=>o.Label==choice.Label)==1,"exact B1 picker label ambiguous");
        IEnumerable<T> Popup<T>() where T:FrameworkElement=>PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(x=>x.RootVisual is not Window and not null).SelectMany(x=>CostTabToolbarChecks.Walk<T>(x.RootVisual));
        void Invoke(Button button)=>((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
        Invoke((Button)pane.FindName("SummarySystemFilter"));
        Program.PumpUntil(()=>Popup<TextBox>().Any(t=>Equals(global::System.Windows.Automation.AutomationProperties.GetName(t),"\u041d\u0430\u0439\u0442\u0438 \u0441\u0438\u0441\u0442\u0435\u043c\u0443")),"actual B1 system picker");
        var search=Popup<TextBox>().Single(t=>Equals(global::System.Windows.Automation.AutomationProperties.GetName(t),"\u041d\u0430\u0439\u0442\u0438 \u0441\u0438\u0441\u0442\u0435\u043c\u0443"));
        ((IValueProvider)new TextBoxAutomationPeer(search).GetPattern(PatternInterface.Value)!).SetValue(choice.Label);
        var box=Popup<CheckBox>().Single(b=>Equals(b.ToolTip,choice.Label));
        Need(box.IsEnabled&&box.IsChecked==false,"actual B1 checkbox not initially available");
        // ToggleButton.OnClick changes its checked state and raises the
        // real Click event (not a synthetic IsChecked assignment).
        typeof(ToggleButton).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(box,null);
        Need(box.IsChecked==true,"actual B1 checkbox did not toggle");
        Invoke(Popup<Button>().Single(b=>Equals(b.Content,"\u0413\u043e\u0442\u043e\u0432\u043e")));
        Wait("actual filtered B1 Summary ready",()=>Ready()&&S("_summarySelectedSystems") is HashSet<long> selected&&selected.SetEquals([FilterSystem])&&
            grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").SelectMany(r=>r.MemberIds).Order().SequenceEqual(wanted));
        Need(ReferenceEquals(original,S("_costSummaryData"))&&S("_summaryMissingOn") is false&&
            pane.FindName("SummarySearch") is TextBox {Text.Length:0},"filter retired exact owner or changed non-system selector");
        Console.WriteLine($"TVINS_WORK_FILTER system={FilterSystem} full={full.Length} visible={wanted.Length} exact_native_owner=true actual_picker=true");
        var expected=SqlServerCostSummary.PreviewCell(original,[A],"w_usell","123");
        Need(expected.Rows.Single(r=>r.Id==A) is {UWsell:123m,NowSell:false}&&
            expected.Rows.Where(r=>r.SystemId==FilterSystem&&CostMissingPriceIndex.MatchesAny(r,CostMissingPrice.WorkSell)).Select(r=>r.Id).Order().SequenceEqual(B1.Where(id=>id!=A)),
            "canonical missing-work change differs before any native action");
        var missing=(Button)pane.FindName("SummaryMissingArrow");var chrome=(Border)pane.FindName("SummaryMissingChrome");
        var toggle=(ToggleButton)pane.FindName("SummaryMissingToggle");var caption=(TextBlock)pane.FindName("SummaryMissingText");
        var allKinds=new HashSet<string>{"noprice","nocost","nowsell","nowcost"};
        HashSet<string> Marks()=>(HashSet<string>)S("_summaryMissingChecked")!;
        EstimateView.SummaryRow[] Rows()=>grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
        long[] Visible()=>Rows().Where(r=>r.Kind=="pos").SelectMany(r=>r.MemberIds).Order().ToArray();
        bool SystemCurrent()=>S("_summaryMode") is "kp"&&S("_summarySort") is "kp"&&S("_summarySelectedSystems") is HashSet<long> sel&&sel.SetEquals([FilterSystem])&&
            pane.FindName("SummarySearch") is TextBox{Text.Length:0};
        CostMissingPrice FlagFor(string key)=>key switch{"noprice"=>CostMissingPrice.MaterialPrice,"nocost"=>CostMissingPrice.MaterialCost,
            "nowsell"=>CostMissingPrice.WorkSell,"nowcost"=>CostMissingPrice.WorkCost,_=>throw new InvalidOperationException("unexpected missing menu key")};
        ContextMenu OpenMissing(CostSummaryData data,IReadOnlySet<string> marks)
        {
            var menu=CostTabToolbarChecks.OpenMenu(missing,()=>Invoke(missing),chrome);
            var items=menu.Items.OfType<MenuItem>().ToArray();var index=new CostMissingPriceIndex(data.Rows);
            try
            {
                Need(menu.IsOpen&&items.Length==4&&items.All(i=>i.IsEnabled&&i.IsCheckable&&i.StaysOpenOnClick&&i.Tag is string k&&allKinds.Contains(k)&&
                    i.IsChecked==marks.Contains(k)&&i.Header?.ToString()?.EndsWith(": "+index.CountAny(FlagFor(k)),StringComparison.Ordinal)==true)&&
                    items.Select(i=>(string)i.Tag).ToHashSet().SetEquals(allKinds),"real missing menu count/check state differs");
                return menu;
            }
            catch{menu.IsOpen=false;throw;}
        }
        // Invoke the actual WPF checkable item's OnClick route (toggling and
        // Click together), not a direct change to the remembered masks.
        void Choose(ContextMenu menu,MenuItem item,bool checkedAfter)
        {
            Need(menu.IsOpen&&item.IsEnabled&&item.IsCheckable&&item.IsChecked!=checkedAfter,"actual current missing item unavailable");
            var key=(string)item.Tag;
            var after=Marks().ToHashSet(StringComparer.Ordinal);
            Need(checkedAfter?after.Add(key):after.Remove(key),"actual remembered mask before click differs");
            // MenuItem.OnClick toggles immediately, but the real Click event is
            // dispatched at Render priority by InvokeClickAfterRender. Wait for
            // that exact public routed event, after the production handler.
            int invoked=0;
            void Observed(object? sender,RoutedEventArgs e){if(ReferenceEquals(sender,item))invoked++;}
            item.Click+=Observed;
            try
            {
                typeof(MenuItem).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(item,null);
                Console.WriteLine($"TVINS_MISSING_WORK_MENU key={key} immediate_clicks={invoked} checked={item.IsChecked} mask_count={Marks().Count}");
                Program.PumpUntil(()=>invoked>0,"actual missing-work menu Click dispatched: "+key);
            }
            finally{item.Click-=Observed;}
            bool inactive=S("_summaryMissingOn") is false;
            Console.WriteLine($"TVINS_MISSING_WORK_MENU_ACK key={key} clicks={invoked} checked={item.IsChecked} mask_exact={Marks().SetEquals(after)} inactive={inactive} visible={Visible().Length} menu_open={menu.IsOpen}");
            Need(invoked==1&&item.IsChecked==checkedAfter&&Marks().SetEquals(after),"actual checkable menu callback/mask differs");
            if(inactive)Need(menu.IsOpen&&Visible().SequenceEqual(B1)&&SystemCurrent(),"actual inactive mask click changed visible rows or system owner");
        }
        void NativeImage(bool applied,long journal)
        {
            var actual=Read(cs,nonce);var cells=actual.Header.Graph.Cells;
            Need(actual.Header.Journal==journal&&actual.Procurement==before.Procurement&&actual.ExactProcurement.SetEquals(B1)&&cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>cells.TryGetValue(p.Key,out var value)&&value.Equals(applied&&p.Key==Target(A)?SqlWriteValue.From(Desired):p.Value))&&
                S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(actual.Header.Cursor),"native work/other graph/procurement or completed cursor differs");
        }
        void Frame(bool applied,CostMissingPrice mask)
        {
            var data=applied?expected:original;
            var native=data.Rows.Where(r=>r.SystemId==FilterSystem&&CostMissingPriceIndex.MatchesAny(r,mask)).OrderBy(r=>r.Id).ToArray();
            var actual=Rows();var shown=actual.Where(r=>r.Kind=="pos").ToArray();var targetRows=shown.Where(r=>r.MemberIds.Length==1&&r.MemberIds[0]==r.PositionId).ToArray();
            var wantedMarks=mask==CostMissingPrice.None?new HashSet<string>():new HashSet<string>{"nowsell"};
            bool filter=Ready()&&SystemCurrent()&&S("_summaryMissingOn") is true&&toggle.IsChecked==true&&Marks().SetEquals(wantedMarks)&&
                targetRows.Length==shown.Length&&shown.SelectMany(r=>r.MemberIds).Order().SequenceEqual(native.Select(r=>r.Id));
            bool leaves=filter&&native.All(n=>
            {
                var unit=SummaryMoneyDisplay.Unit(n.UWsell,false,false,markMissing:wantedMarks.Contains("nowsell")&&n.NowSell);
                return targetRows.SingleOrDefault(r=>r.PositionId==n.Id) is {} row&&
                    Paint(row).SequenceEqual(Values(n.MCost,n.MSell,n.WCost,n.WSell))&&row.PreviewWorkSellText==unit.Text&&
                    row.WorkSellRaw==unit.Raw&&row.PreviewWorkSellMark==unit.Marked;
            });
            decimal mc=native.Sum(r=>r.MCost),ms=native.Sum(r=>r.MSell),wc=native.Sum(r=>r.WCost),ws=native.Sum(r=>r.WSell);
            string[] amounts=Values(mc,ms,wc,ws);
            var headers=actual.Where(r=>r.IsSystemHeader).ToArray();
            bool heading=native.Length==0?headers.Length==0:headers is [var group]&&group.SystemId==FilterSystem&&Paint(group).SequenceEqual(amounts);
            bool footer=actual.Where(r=>r.IsTotalRow).ToArray() is [var total]&&Paint(total).SequenceEqual(amounts);
            bool noExtras=actual.All(r=>r.Kind=="pos"||r.IsSystemHeader||r.IsTotalRow);
            (string,decimal)[] tiles=[("SummaryTileMatValue",ms),("SummaryTileWorkValue",ws),("SummaryTileCostValue",mc+wc),
                ("SummaryTileSellValue",ms+ws),("SummaryTileMatMarginValue",ms-mc),("SummaryTileWorkMarginValue",ws-wc)];
            int painted=tiles.Count(t=>pane.FindName(t.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(t.Item2));
            int count=new CostMissingPriceIndex(data.Rows).CountAny(mask);
            bool captionExact=caption.Text=="\u0411\u0435\u0437 \u0446\u0435\u043d: "+count;
            var authoritative=(CostSummaryData)S("_costSummaryData")!;
            bool source=authoritative.Rows.Count==original.Rows.Count&&authoritative.Rows.Single(r=>r.Id==A).UWsell==(applied?123m:(decimal?)null)&&
                authoritative.Rows.Single(r=>r.Id==A).NowSell==!applied&&authoritative.SmrContract==original.SmrContract;
            Console.WriteLine($"TVINS_MISSING_WORK_FRAME applied={applied} mask={mask} expected={native.Length} shown={shown.Length} filter={filter} leaves={leaves} heading={heading} footer={footer} tiles={painted}/6 caption_exact={captionExact} count={count} source={source} no_extras={noExtras}");
            Need(filter&&leaves&&heading&&footer&&painted==6&&captionExact&&source&&noExtras,"actual missing-work membership/caption/dependent frame differs");
        }
        Need(!toggle.IsChecked.GetValueOrDefault()&&Marks().SetEquals(allKinds)&&SystemCurrent()&&Visible().SequenceEqual(B1),"fresh actual B1/all four checked missing options required");
        // Enabled-but-empty means no matching rows, not 'all prices'.
        var menu=OpenMissing(original,allKinds);
        foreach(var item in menu.Items.OfType<MenuItem>())Choose(menu,item,false);
        menu.IsOpen=false;
        Need(Marks().Count==0&&Visible().SequenceEqual(B1),"inactive mask changes must not filter actual rows");
        typeof(ToggleButton).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(toggle,null);
        Wait("actual active empty missing mask settled",()=>Ready()&&S("_summaryMissingOn") is true);
        Frame(false,CostMissingPrice.None);NativeImage(false,0);
        var active=OpenMissing(original,new HashSet<string>());
        Choose(active,active.Items.OfType<MenuItem>().Single(i=>Equals(i.Tag,"nowsell")),true);
        if(active.IsOpen)active.IsOpen=false;
        Wait("actual work-sale missing mask settled",()=>Ready()&&Marks().SetEquals(["nowsell"]));
        Frame(false,CostMissingPrice.WorkSell);NativeImage(false,0);
        var column=grid.Columns.Single(c=>c.SortMemberPath=="w_usell");
        var row=Rows().Single(r=>r.Kind=="pos"&&r.PositionId==A&&r.MemberIds.SequenceEqual([A]));
        var gate=typeof(EstimateView).GetMethod("SummaryCellAllowed",Members)!.Invoke(page,[row,"w_usell"]) is true;
        Console.WriteLine($"TVINS_MISSING_WORK_IDLE_GATE allowed={gate} {State()}");
        Need(gate,"actual idle missing-work editor admission refused; no action");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,A,StartedUtc=DateTime.UtcNow});
        grid.ScrollIntoView(row,column);grid.UpdateLayout();var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
        Need(cell is not null,"actual missing-work target cell is not mounted");GridEditingChecks.Click(cell!,1);
        Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column),"actual selected missing-work cell differs");
        var typed=GridEditingChecks.TypeAtCell(cell!,"1");var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        Need(typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false,Text:"1"},"real first digit refused");
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,"23"));Need(editor!.Text=="123","actual editor composition differs");
        int commits=0;bool cancelled=false;
        void End(object? _,DataGridCellEditEndingEventArgs args){if(ReferenceEquals(args.Row.Item,row)&&ReferenceEquals(args.Column,column)&&args.EditAction==DataGridEditAction.Commit){commits++;cancelled|=args.Cancel;}}
        grid.CellEditEnding+=End;try{ScopedEnterHarness.Enter(grid,null);}finally{grid.CellEditEnding-=End;}
        Need(commits==1&&!cancelled&&GridEditInteraction.EditingCellContent(grid) is null,"one actual missing-work Enter not accepted; never replay");
        Wait("actual missing-work own forward settled",()=>Ready()&&History().Length==1&&History(false).Length==0);
        var ops=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool inverse)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(cmd.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.WorkSell} work&&
                (work.RequiresOwnedSummaryWorkJournalProof||work.IsOwnedSummarySupplierWorkCost&&cmd.Intent.AtomicGroupId is not null)&&
                cmd.Intent.Changes is [var change]&&change.Target==Target(A)&&change.Expected.Equals(SqlWriteValue.From(inverse?Desired:(object?)null))&&
                change.Desired.Equals(SqlWriteValue.From(inverse?(object?)null:Desired))&&ops.Add(cmd.Intent.OperationId)&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is {Changes.Count:1},"exact scalar own missing-work receipt missing");
            var applied=receipt!.Changes.Single();Need(applied.Target==Target(A)&&applied.Before.Equals(cmd.Intent.Changes[0].Expected)&&applied.After.Equals(cmd.Intent.Changes[0].Desired),"raw NULL/value receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            q.Parameters.AddWithValue("@op",cmd.Intent.OperationId);q.Parameters.AddWithValue("@session",session);using var r=q.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
                !r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable own work receipt differs");
            Console.WriteLine($"TVINS_MISSING_WORK_RECEIPT inverse={inverse} own_scalar=true exact_raw_null=true");
        }
        Receipt(History().Single(),false);NativeImage(true,1);
        Exception? frameError=null;
        try{Frame(true,CostMissingPrice.WorkSell);var forwardMenu=OpenMissing(expected,new HashSet<string>{"nowsell"});forwardMenu.IsOpen=false;}
        catch(Exception ex){frameError=ex;Console.WriteLine("TVINS_MISSING_WORK_FRAME_DEFECT "+ex.Message);}
        var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real own Undo unavailable after confirmed missing-work forward; never replay");
        CostTabToolbarChecks.Click(undo);Wait("real own missing-work Undo settled",()=>Ready()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false).Single(),true);NativeImage(false,2);Frame(false,CostMissingPrice.WorkSell);
        var restored=OpenMissing(original,new HashSet<string>{"nowsell"});restored.IsOpen=false;
        if(frameError is not null)throw new InvalidOperationException("actual missing-work frame differed; confirmed own inverse restored",frameError);
        Need(ops.Count==2,"exact own two native operations missing");
        Console.WriteLine($"TVINS_SUMMARY_MISSING_WORK_RESULT actual_menu=true empty_mask=true nowsell=true native_A_disappears=true native_A_returns=true before=8 after=7 restored=8 receipts=2 graph_cells={graph.Cells.Count} procurement_unchanged=true raw_null_restored=true pass=True");
        return 0;
    }
}
