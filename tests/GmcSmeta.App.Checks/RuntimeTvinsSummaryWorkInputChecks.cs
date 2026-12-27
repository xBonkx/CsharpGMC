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

// Exact live-user TVINS company Summary work_sell shape, from a private fresh
// archive restore. Two genuine direct inputs while the first root is held,
// then a natural next editor and both own native inverse receipts.
internal static class RuntimeTvinsSummaryWorkInputChecks
{
    internal const string Flag="GMC_INPUT_TVINS_SUMMARY_WORK_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag) is "1" or "natural" or "filtered" or "filtered-profile";
    private static bool NaturalRequested=>Environment.GetEnvironmentVariable(Flag)=="natural";
    private static bool FilteredRequested=>Environment.GetEnvironmentVariable(Flag) is "filtered" or "filtered-profile";
    private static bool FilteredProfileRequested=>Environment.GetEnvironmentVariable(Flag)=="filtered-profile";
    // Two separately pinned single-use fixtures; no caller-supplied identity.
    private sealed record Fixture(string Database,string Deployment,Guid DatabaseGuid,Guid Epoch,string Marker);
    private static readonly Fixture HeldFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsWork_20261227A","45699ac1ea23435fa21b58792803038f",
        Guid.Parse("cf9e9ca1-86fa-4d15-a707-42c27aa7c26d"),Guid.Parse("51a88866-6a12-45c4-954f-8d1c3b56cf49"),"finalQAContextTvinsWorkA-attempt.json");
    private static readonly Fixture NaturalFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsWork_20261227B","fa90f1aa07fb4069aa14f2b8e36b97b2",
        Guid.Parse("35acb488-ce3e-4d65-bcee-3115af28e680"),Guid.Parse("412c14b3-3c11-4e8c-8bf9-3dd1c643e8aa"),"finalQAContextTvinsWorkB-attempt.json");
    // Separate immutable target: only the reviewed pure-system-filter control.
    private static readonly Fixture FilteredFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsWorkFiltered_20261227B","3d11291e7db344b7a705f8ac60b9dee4",
        Guid.Parse("c72876ba-4545-4c3a-9572-ed43355b1c1a"),Guid.Parse("6004800c-57b9-4232-8009-708fa2bd1732"),"finalQAContextTvinsWorkFilteredB-attempt.json");
    // Separate one-use profiling target, never reuse the verified fixed B.
    private static readonly Fixture FilteredProfileFixture=new("GmcSmetaPilot_Test_Dot_FinalQA_ContextTvinsWorkFiltered_20261227C","15f9a40129c94adbb46616a9674b185d",
        Guid.Parse("d6be7026-7f7a-4db9-80b1-9746e8feb38c"),Guid.Parse("649e8b26-9e36-43ca-9ba9-6ba87d525747"),"finalQAContextTvinsWorkFilteredC-attempt.json");
    private static Fixture Reviewed=>FilteredProfileRequested?FilteredProfileFixture:FilteredRequested?FilteredFixture:NaturalRequested?NaturalFixture:HeldFixture;
    private static string Database=>Reviewed.Database;
    private static string Deployment=>Reviewed.Deployment;
    private static Guid DatabaseGuid=>Reviewed.DatabaseGuid;
    private static Guid Epoch=>Reviewed.Epoch;
    private const int Document=20066,ObjectId=10016,Positions=1248,Systems=90;
    private const long A=58123,B=57967,C=57173,FilterSystem=32559;
    private static readonly long[] Targets=[A,B];private static readonly double[] Desired=[123d,234d];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",Reviewed.Marker);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TVINS_SUMMARY_WORK: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&guid==DatabaseGuid&&
            deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),"exact pristine TVINS archive fixture required; never replay");
    }
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static SqlWriteTarget Target(long id,string field="work_sell")=>new(SqlWriteEntity.Position,id,field);
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,string Procurement,HashSet<long> ExactProcurement);
    private static Native Read(string cs,string nonce)
    {
        var baseline=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,document:Document,objectId:ObjectId,positions:Positions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        var floor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(floor.IsSameCompletedCheckpoint(baseline.Cursor),"graph/procurement snapshot differs");
        using var cmd=new SqlCommand("""
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.procurement pr ON p.id=pr.position_id JOIN dbo.suppliers v ON v.id=pr.supplier_id
            WHERE s.contract_id=@doc AND p.id IN(@a,@b,@c) AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                AND pr.cost_price IS NULL AND NULLIF(v.name,N'') IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id)
            ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@a",A);cmd.Parameters.AddWithValue("@b",B);cmd.Parameters.AddWithValue("@c",C);
        using var r=cmd.ExecuteReader();var digest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read()){w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);
        });
        Need(r.NextResult(),"native exact procurement target witness missing");var seen=new HashSet<long>();while(r.Read())Need(seen.Add(r.GetInt64(0)),"duplicate procurement witness");
        Need(seen.SetEquals([A,B,C])&&r.NextResult()&&r.Read()&&r.GetInt64(0)==baseline.Journal&&!r.Read()&&!r.NextResult(),"exact positive procurement/NULL fact/supplier/independent root proof differs");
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
        Need(before.Header.Journal==0&&graph.Cells[new(SqlWriteEntity.Contract,Document,"smr_mode")].MatchesNative("sum")&&
            graph.Cells.Keys.Count(k=>k.Entity==SqlWriteEntity.System&&k.Field=="contract_id")==Systems&&graph.Cells[Target(A,"work_cost")].MatchesNative(1300d)&&
            graph.Cells[Target(B,"work_cost")].MatchesNative(500d)&&graph.Cells[Target(C,"work_cost")].MatchesNative(1300d)&&new[]{A,B,C}.All(id=>graph.Cells[Target(id)].Value is null),"exact live-user raw NULL originals differ");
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
            new[]{A,B,C}.All(id=>original.Rows.Single(r=>r.Id==id) is {UWsell:null,ProcurementIdentityKnown:true,NativeProcurementId:>0,Fact:false,FactPrice:null,Kids:false,Work:false}),
            "exact native displayed TVINS work-only rows differ");
        if(FilteredRequested)
        {
            // Genuine WPF picker/checkbox controls. The system ID is pinned,
            // the caption is looked up only on this current owner, never logged.
            Need(S("_summarySelectedSystems") is HashSet<long>{Count:0}&&S("_summaryMissingOn") is false&&
                pane.FindName("SummarySearch") is TextBox {Text.Length:0},"fresh unfiltered Summary expected");
            var full=grid.Items.OfType<EstimateView.SummaryRow>().Where(r=>r.Kind=="pos").SelectMany(r=>r.MemberIds).Order().ToArray();
            Need(full.SequenceEqual(original.Rows.Select(r=>r.Id).Order()),"exact unfiltered full membership differs");
            var wanted=original.Rows.Where(r=>r.SystemId==FilterSystem).Select(r=>r.Id).Order().ToArray();
            Need(wanted.SequenceEqual([57173L,57338L,57545L,57958L,57967L,58122L,58123L,81191L])&&new[]{A,B,C}.All(wanted.Contains)&&wanted.Length<full.Length,"exact B1 native membership differs");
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
        }
        var frames=new[]{original,SqlServerCostSummary.PreviewCell(original,[A],"w_usell","123"),original};
        frames[2]=SqlServerCostSummary.PreviewCell(frames[1],[B],"w_usell","234");
        var column=grid.Columns.Single(c=>c.SortMemberPath=="w_usell");
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos"&&r.PositionId==id&&r.MemberIds.SequenceEqual([id]));
        bool Gate(long id)=>typeof(EstimateView).GetMethod("SummaryBurstScalarReady",Members)!.Invoke(page,[Row(id),"w_usell",false]) is true;
        bool NativeGate(long id)=>typeof(EstimateView).GetMethod("CurrentCompanyWorkRoot",Members)?.Invoke(page,[Row(id),"work_sell"]) is CostSummaryRow;
        Console.WriteLine($"TVINS_WORK_GATE phase=opening A={Gate(A)} B={Gate(B)} C={Gate(C)} proofA={NativeGate(A)} proofB={NativeGate(B)} proofC={NativeGate(C)} {State()}");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,A,B,C,StartedUtc=DateTime.UtcNow});
        bool ExactFrame(int count)
        {
            if(FilteredRequested)return FilteredFrame(count);
            var data=frames[count];var amounts=CostSummaryAmounts.Calculate(data);
            bool rows=Targets.All(id=>{var n=data.Rows.Single(r=>r.Id==id);return Paint(Row(id)).SequenceEqual(Values(n.MCost,n.MSell,n.WCost,n.WSell))&&
                Row(id).PreviewWorkSellText==SummaryMoneyDisplay.Unit(n.UWsell,false,false).Text;});
            bool groups=Targets.Select(id=>data.Rows.Single(r=>r.Id==id).SystemId).Distinct().All(sys=>
            {
                var group=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==sys);
                var members=data.Rows.Where(r=>r.SystemId==sys).ToArray();return Paint(group).SequenceEqual(Values(members.Sum(r=>r.MCost),members.Sum(r=>r.MSell),members.Sum(r=>r.WCost),members.Sum(r=>r.WSell)));
            });
            bool total=Paint(grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow)).SequenceEqual(Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell));
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),("SummaryTileCostValue",amounts.TotalCost),
                ("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            int painted=tiles.Count(t=>pane.FindName(t.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(t.Item2));
            Console.WriteLine($"TVINS_WORK_FRAME count={count} rows={rows} groups={groups} total={total} tiles={painted}/6");return rows&&groups&&total&&painted==6;
        }
        bool FilteredFrame(int count)
        {
            // Same rule already verified for actual filtered Summary tiles:
            // six tiles and footer represent the filtered leaves, not full
            // document extras. PreviewCell provides all canonical amounts.
            var native=frames[count].Rows.Where(r=>r.SystemId==FilterSystem).ToArray();
            var actual=grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
            var shown=actual.Where(r=>r.Kind=="pos").ToArray();
            var targetRows=shown.Where(r=>r.MemberIds.Length==1&&r.MemberIds[0]==r.PositionId).ToArray();
            bool filter=native.Length==8&&S("_summarySelectedSystems") is HashSet<long> selected&&selected.SetEquals([FilterSystem])&&
                targetRows.Length==shown.Length&&shown.SelectMany(r=>r.MemberIds).Order().SequenceEqual(native.Select(r=>r.Id).Order())&&
                S("_summaryMissingOn") is false&&pane.FindName("SummarySearch") is TextBox{Text.Length:0};
            bool leaves=filter&&native.All(n=>targetRows.SingleOrDefault(r=>r.PositionId==n.Id) is {} row&&
                Paint(row).SequenceEqual(Values(n.MCost,n.MSell,n.WCost,n.WSell))&&
                (!Targets.Contains(n.Id)||row.PreviewWorkSellText==SummaryMoneyDisplay.Unit(n.UWsell,false,false).Text));
            decimal mc=native.Sum(r=>r.MCost),ms=native.Sum(r=>r.MSell),wc=native.Sum(r=>r.WCost),ws=native.Sum(r=>r.WSell);
            string[] expected=Values(mc,ms,wc,ws);
            bool heading=actual.Where(r=>r.IsSystemHeader&&r.SystemId==FilterSystem).ToArray() is [var group]&&Paint(group).SequenceEqual(expected);
            bool footer=actual.Where(r=>r.IsTotalRow).ToArray() is [var total]&&Paint(total).SequenceEqual(expected);
            (string,decimal)[] tiles=[("SummaryTileMatValue",ms),("SummaryTileWorkValue",ws),("SummaryTileCostValue",mc+wc),
                ("SummaryTileSellValue",ms+ws),("SummaryTileMatMarginValue",ms-mc),("SummaryTileWorkMarginValue",ws-wc)];
            int painted=tiles.Count(t=>pane.FindName(t.Item1) is TextBlock value&&value.IsVisible&&value.Text==Money.Format(t.Item2));
            Console.WriteLine($"TVINS_FILTERED_WORK_FRAME count={count} leaves={leaves} heading={heading} footer={footer} tiles={painted}/6 exact_filter={filter} all8_visible={shown.Length==8}");
            return leaves&&heading&&footer&&painted==6&&filter;
        }
        bool physicalSelection=false,typedAttempt=false;
        TextBox? TryOpenEditor(long id,string first,DataGridColumn? targetColumn=null,RuntimeLargeSummaryWorkInputChecks.GestureProbe? probe=null)
        {
            var selectedColumn=targetColumn??column;
            physicalSelection=false;typedAttempt=false;
            EstimateView.SummaryRow row;using(probe?.Phase("row_lookup"))row=Row(id);
            if(probe is not null)probe.TargetVisible(ScopedEnterHarness.VisibleCell(grid,row,selectedColumn) is not null);
            using(probe?.Phase("scroll_into_view"))grid.ScrollIntoView(row,selectedColumn);
            using(probe?.Phase("update_layout"))grid.UpdateLayout();
            DataGridCell? cell;using(probe?.Phase("cell_lookup"))cell=ScopedEnterHarness.VisibleCell(grid,row,selectedColumn);
            if(cell is null){if(FilteredRequested)return null;throw new InvalidOperationException("actual cell not mounted "+id);}
            using(probe?.Phase("click"))GridEditingChecks.Click(cell,1);
            physicalSelection=!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,selectedColumn);
            if(!physicalSelection){if(FilteredRequested)return null;Need(false,"single click missed "+id);}
            typedAttempt=true;
            using(probe?.Phase("typing_route"))
            {
                var typed=GridEditingChecks.TypeAtCell(cell,first);var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                return typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==first?editor:null;
            }
        }
        TextBox OpenEditor(long id,string first,DataGridColumn? targetColumn=null,RuntimeLargeSummaryWorkInputChecks.GestureProbe? probe=null)=>TryOpenEditor(id,first,targetColumn,probe)??
            throw new InvalidOperationException("first digit refused "+id+" "+State());
        double Gesture(long id,string text,out double editorMs,long previousEnter=0,DataGridColumn? targetColumn=null,
            RuntimeLargeSummaryWorkInputChecks.GestureProbe? probe=null,RuntimeSummaryWorkColdProfile? profile=null)
        {
            var selectedColumn=targetColumn??column;
            var start=Stopwatch.GetTimestamp();var editor=OpenEditor(id,text[..1],selectedColumn,probe);editorMs=Stopwatch.GetElapsedTime(previousEnter==0?start:previousEnter).TotalMilliseconds;
            var result=FinishEditor(id,text,editor,selectedColumn,probe,profile);
            Need(result.Accepted,"Enter not accepted "+id+" "+State());return result.Elapsed;
        }
        (double Elapsed,bool Accepted) FinishEditor(long id,string text,TextBox editor,DataGridColumn selectedColumn,
            RuntimeLargeSummaryWorkInputChecks.GestureProbe? probe=null,RuntimeSummaryWorkColdProfile? profile=null)
        {
            if(text.Length>1)using(probe?.Phase("remaining_composition"))TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor,text[1..]));
            Need(editor.Text==text,"actual editor composition differs");var row=Row(id);int commits=0;bool cancelled=false;
            void End(object? _,DataGridCellEditEndingEventArgs args){if(ReferenceEquals(args.Row.Item,row)&&ReferenceEquals(args.Column,selectedColumn)&&args.EditAction==DataGridEditAction.Commit){commits++;cancelled|=args.Cancel;}}
            using var coldCommit=profile?.ObserveCommit(grid,row,
                grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==row.SystemId),
                grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow));
            grid.CellEditEnding+=End;coldCommit?.Begin();var watch=Stopwatch.StartNew();
            try{using(probe?.Phase("enter_route"))ScopedEnterHarness.Enter(grid,probe is null?null:probe.RecordPhase);}
            finally{coldCommit?.Finish();grid.CellEditEnding-=End;}
            return (watch.Elapsed.TotalMilliseconds,commits==1&&!cancelled&&GridEditInteraction.EditingCellContent(grid) is null);
        }
        bool ExactCommand(SqlWritePreparedCommand cmd,int index,bool inverse=false)
        {
            return cmd.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.WorkSell} work&&
                (work.RequiresOwnedSummaryWorkJournalProof || FilteredRequested&&work.IsOwnedSummarySupplierWorkCost&&cmd.Intent.AtomicGroupId is not null)&&
                cmd.Intent.Changes is [var change]&&change.Target==Target(Targets[index])&&
                change.Expected.Equals(SqlWriteValue.From(inverse?Desired[index]:(object?)null))&&change.Desired.Equals(SqlWriteValue.From(inverse?(object?)null:Desired[index]));
        }
        void NativeImage(int count,long journal)
        {
            var actual=Read(cs,nonce);var cells=actual.Header.Graph.Cells;
            var desired=Targets.Take(count).Select((id,i)=>(Target(id),SqlWriteValue.From(Desired[i]))).ToDictionary(p=>p.Item1,p=>p.Item2);
            Need(actual.Header.Journal==journal&&actual.Procurement==before.Procurement&&cells.Count==graph.Cells.Count&&
                graph.Cells.All(p=>cells.TryGetValue(p.Key,out var value)&&value.Equals(desired.TryGetValue(p.Key,out var v)?v:p.Value))&&
                S("_scopedCursor") is SqlWriteFeedCursor shown&&shown.IsSameCompletedCheckpoint(actual.Header.Cursor),"native work/other graph/procurement or completed cursor differs");
        }
        var ops=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;Need(ExactCommand(cmd,index,inverse)&&ops.Add(cmd.Intent.OperationId)&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is {Changes.Count:1},"exact scalar own work receipt missing");
            var change=receipt!.Changes.Single();Need(change.Target==Target(Targets[index])&&change.Before.Equals(cmd.Intent.Changes[0].Expected)&&change.After.Equals(cmd.Intent.Changes[0].Desired),"raw NULL/value receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            q.Parameters.AddWithValue("@op",cmd.Intent.OperationId);q.Parameters.AddWithValue("@session",session);using var r=q.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
                !r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable own work receipt differs");
        }
        if(FilteredRequested)return FilteredPair();
        int FilteredPair()
        {
            Need(ExactFrame(0),"initial filtered leaves, heading, footer or tiles differ; no write");
            // Instantiates only the existing buffered observer/JIT counters.
            // No app editor, calculator or layout method is warmed here.
            var profile=FilteredProfileRequested?new RuntimeSummaryWorkColdProfile():null;
            bool bOpened=false,bAccepted=false,aImmediate=false,frameImmediate=false,pendingAtB=false,bSelected=false,bTyped=false,directPairBeforeAck=false;double bEditorMs=0,bEnterMs=0;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using var hold=new SqlCommand("""
                        SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK) JOIN dbo.systems s ON s.id=p.system_id
                        WHERE p.id=@id AND s.contract_id=@doc AND p.system_id=@sys AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                            AND p.work_cost=1300 AND p.work_sell IS NULL;
                        """,conn,tx);hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",Document);hold.Parameters.AddWithValue("@sys",FilterSystem);hold.CommandTimeout=5;
                    Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==A,"exact first filtered raw NULL root lock missing");
                    var firstRow=Row(A);double aEnterMs,firstEditorMs;long enterReturned;
                    using(var aProbe=profile?.Gesture(grid,A,"work_sell",0))
                    {
                        aEnterMs=Gesture(A,"123",out firstEditorMs,probe:aProbe,profile:profile);enterReturned=Stopwatch.GetTimestamp();
                    }
                    aImmediate=firstRow.PreviewWorkSellText==SummaryMoneyDisplay.Unit(123m,false,false).Text;
                    pendingAtB=S("_scopedWritePending") is true||page.HasUnsettledCacheWrites;
                    // No Dispatcher wait, SQL query or diagnostic gate between A and this one real first digit.
                    // The optional observer is buffered; no phase logging while SQL is held.
                    using(var bProbe=profile?.Gesture(grid,B,"work_sell",1))
                    {
                        var editor=TryOpenEditor(B,"2",column,bProbe);bEditorMs=Stopwatch.GetElapsedTime(enterReturned).TotalMilliseconds;
                        bOpened=editor is not null;bSelected=physicalSelection;bTyped=typedAttempt;
                        if(editor is not null)
                        {
                            var result=FinishEditor(B,"234",editor,column,bProbe,profile);bEnterMs=result.Elapsed;bAccepted=result.Accepted;
                        }
                    }
                    if(!bAccepted&&GridEditInteraction.EditingCellContent(grid) is not null)
                    {
                        // Only the actual unsubmitted B editor may be cancelled.
                        Need(ReferenceEquals(grid.CurrentCell.Item,Row(B)),"unexpected live editor; no retry or cancellation");
                        grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                    }
                    if(bAccepted&&M(S("_scopedCellBurst"),"Accepted") is IEnumerable staged)
                    {
                        var actual=staged.Cast<object>().ToArray();
                        var commands=actual.Select(x=>(SqlWritePreparedCommand)M(x,"Command")!).ToArray();
                        directPairBeforeAck=commands.Length==2&&ExactCommand(commands[0],0)&&ExactCommand(commands[1],1)&&
                            commands.All(c=>c.Adapter is SqlPurchasePriceKeyCommand{RequiresOwnedSummaryWorkJournalProof:true})&&
                            !commands[0].DomainScope.ConflictsWith(commands[1].DomainScope)&&actual.All(x=>M(x,"Completion") is Task{IsCompleted:false});
                    }
                    frameImmediate=ExactFrame(bAccepted?2:1);
                    Console.WriteLine($"TVINS_FILTERED_WORK_HELD first_editor_ms={firstEditorMs:F2} enterA_ms={aEnterMs:F2} enterA_to_B_attempt_ms={bEditorMs:F2} B_selected={bSelected} B_typed={bTyped} B_editor={bOpened} B_enter={bAccepted} enterB_ms={bEnterMs:F2} A_immediate={aImmediate} frame_immediate={frameImmediate} pending_at_B={pendingAtB} exact_direct_pair_before_ack={directPairBeforeAck} history_before_release={History().Length} gateB={grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="pos"&&r.PositionId==B)&&Gate(B)} proofB={grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>r.Kind=="pos"&&r.PositionId==B)&&NativeGate(B)} {State()}");
                    Need(History().Length==0,"held A unexpectedly reached terminal receipt before release; stop without replay");
                }
                finally{tx.Rollback();}
            }
            // Refusal is a measured RED, not a thrown synthetic exception. Only
            // a known owned receipt may be inverted, never replay either gesture.
            var count=bAccepted?2:1;
            Wait("settle only the actual filtered A/B submissions",Ready);
            Need(History().Length==count&&History(false).Length==0,"unexpected owned history; do not invert unknown operation");
            for(int i=0;i<count;i++)Receipt(History()[i],i,false);
            NativeImage(count,count);bool finalFrame=ExactFrame(count);
            for(int i=count-1;i>=0;i--)
            {
                int left=i;CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                Wait("actual own filtered work toolbar Undo",()=>Ready()&&History().Length==left&&History(false).Length==count-left);
                Receipt(History(false)[^1],i,true);NativeImage(left,count*2-left);finalFrame&=ExactFrame(left);
            }
            Need(ops.Count==count*2,"exact own native filtered work receipts missing");
            if(profile is not null)
            {
                // Print only at terminal, after native/Undo verification. Phase
                // scopes are inclusive and diagnostic overhead is not a clean
                // latency benchmark. The existing StartupTrace records SQL ACK.
                profile.Report();
                Console.WriteLine("TVINS_FILTERED_WORK_PROFILE actual_filtered_owner=true phases_buffered=true no_app_prewarm=true native_ack_separate=true");
            }
            bool pass=pendingAtB&&bSelected&&bTyped&&bAccepted&&directPairBeforeAck&&aImmediate&&frameImmediate&&finalFrame;
            Console.WriteLine($"TVINS_SUMMARY_WORK_FILTERED_RESULT pending_at_B={pendingAtB} exact_direct_pair_before_ack={directPairBeforeAck} B_selected={bSelected} B_typed={bTyped} B_editor={bOpened} B_enter={bAccepted} A_immediate={aImmediate} frame_immediate={frameImmediate} final_frames={finalFrame} native_restore=true procurement_unchanged=true graph_cells={graph.Cells.Count} receipts={ops.Count} pass={pass}");
            return pass?0:1;
        }
        SqlWritePreparedCommand[] held=[];
        bool immediateA=false,immediateBoth=false,tabsPass=true,noopPass=true,naturalHeld=false;
        bool SelectTab(string from,string tabName,string destination,string panelName)
        {
            var tab=(RadioButton)page.FindName(tabName);var watch=Stopwatch.StartNew();
            bool correctOwner=Equals(S("_visibleEstimateMode"),from);
            bool pending=page.HasUnsettledCacheWrites||S("_scopedWritePending") is true||S("_saveAwaitingReadback") is true;
            string? refusal=null;
            if(tab.IsEnabled)
                try{((ISelectionItemProvider)new RadioButtonAutomationPeer(tab).GetPattern(PatternInterface.SelectionItem)!).Select();}
                catch(Exception ex){refusal=ex.Message;}
            var elapsed=watch.Elapsed.TotalMilliseconds;
            bool selected=correctOwner&&tab.IsChecked==true&&Equals(S("_visibleEstimateMode"),destination)&&
                page.FindName(panelName) is FrameworkElement {IsVisible:true};
            Console.WriteLine($"TVINS_WORK_TAB from={from} to={destination} selected={selected} enabled={tab.IsEnabled} ms={elapsed:F2} pending_at_click={pending} refusal={refusal} {State()}");
            return selected;
        }
        try
        {
        if(NaturalRequested)
        {
            // No held SQL, no timer or Dispatcher wait between gestures. All
            // receipt observations are taken only after A and B have returned.
            var rowA=Row(A);var enterA=Gesture(A,"123",out var first);long enterReturned=Stopwatch.GetTimestamp();
            immediateA=rowA.PreviewWorkSellText==SummaryMoneyDisplay.Unit(123m,false,false).Text;
            var enterB=Gesture(B,"234",out var next,enterReturned);
            immediateBoth=ExactFrame(2);
            var accepted=(M(S("_scopedCellBurst"),"Accepted") as IEnumerable)?.Cast<object>().ToArray()??[];
            var staged=accepted.Select(x=>(SqlWritePreparedCommand)M(x,"Command")!).ToArray();
            held=History().Select(x=>x.Command).Concat(staged).DistinctBy(x=>x.Intent.OperationId).ToArray();
            Need(held.Length<=2&&held.All(c=>Enumerable.Range(0,2).Any(i=>ExactCommand(c,i))),"unexpected native natural command before tabs");
            naturalHeld=History().Length==0&&staged.Length==2&&accepted.All(x=>M(x,"Completion") is Task {IsCompleted:false});
            Console.WriteLine($"TVINS_WORK_NATURAL_PAIR first_editor_ms={first:F2} enterA_ms={enterA:F2} enterA_to_B_editor_ms={next:F2} enterB_ms={enterB:F2} A_immediate={immediateA} combined_immediate={immediateBoth} pending2_before_ack={naturalHeld} known_prepared={held.Length}");
            // Real accessibility selection invokes the existing visible WPF
            // Checked handler; do not artificially wait for native settlement.
            tabsPass&=SelectTab("summary","MaterialsModeTab","materials","MaterialsPanel");
            tabsPass&=SelectTab("materials","EstimateModeTab","estimate","EstimateTablePanel");
            tabsPass&=SelectTab("estimate","SummaryModeTab","summary","SummaryPanel");
        }
        else
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            try
            {
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK) JOIN dbo.systems s ON s.id=p.system_id
                    WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
                        AND p.work_cost=1300 AND p.work_sell IS NULL;
                    """,conn,tx);hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
                Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==A,"exact first raw NULL root lock missing");
                var rowA=Row(A);var enterA=Gesture(A,"123",out var first);long enterReturned=Stopwatch.GetTimestamp();
                immediateA=rowA.PreviewWorkSellText==SummaryMoneyDisplay.Unit(123m,false,false).Text;
                var enterB=Gesture(B,"234",out var next,enterReturned); // no Dispatcher pump or native probe between actual A and B
                immediateBoth=ExactFrame(2);
                var burst=S("_scopedCellBurst");var accepted=((IEnumerable)M(burst,"Accepted")!).Cast<object>().ToArray();
                held=accepted.Select(x=>(SqlWritePreparedCommand)M(x,"Command")!).ToArray();
                Need(held.Length==2&&ExactCommand(held[0],0)&&ExactCommand(held[1],1)&&!held[0].DomainScope.ConflictsWith(held[1].DomainScope)&&
                    accepted.All(x=>M(x,"Completion") is Task {IsCompleted:false}),"two exact independent native commands not reserved before first ACK");
                Console.WriteLine($"TVINS_WORK_HELD first_editor_ms={first:F2} enterA_ms={enterA:F2} enterA_to_B_editor_ms={next:F2} enterB_ms={enterB:F2} A_immediate={immediateA} combined_immediate={immediateBoth} pending2=true no_ack=true");
                // The exact two accepted operations still own their native history;
                // verify own terminal and both inverses even if immediate paint was red.
            }
            finally{tx.Rollback();}
        }
        }
        catch(Exception failure)
        {
            // Never repeat a gesture after the marker. Release the holder first,
            // then allow only an already submitted operation to reach terminal.
            Console.WriteLine($"TVINS_WORK_GESTURE_REFUSED {failure.Message} {State()}");
            try
            {
                Program.PumpUntil(()=>Failed()||!page.HasUnsettledCacheWrites&&!page.CacheReadOrWriteInProgress,"settle already-submitted operation after refusal; no replay");
                var terminal=Read(cs,nonce);Console.WriteLine($"TVINS_WORK_REFUSAL_TERMINAL journal={terminal.Header.Journal} rawA={terminal.Header.Graph.Cells[Target(A)].Value} rawB={terminal.Header.Graph.Cells[Target(B)].Value} {State()}");
            }
            catch(Exception terminal){Console.WriteLine($"TVINS_WORK_REFUSAL_TERMINAL_UNKNOWN {terminal.Message}; do not replay");}
            throw;
        }
        if(NaturalRequested&&!Equals(S("_visibleEstimateMode"),"summary"))
        {
            // A rejected tab change is still RED; after known native terminal
            // return once only to inspect the two own histories and restore.
            Wait("known actual terminal despite tab refusal",()=>!page.CacheReadOrWriteInProgress&&
                !page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&History().Length==2);
            SelectTab((string)S("_visibleEstimateMode")!,"SummaryModeTab","summary","SummaryPanel");
        }
        Wait("both native own work receipts and Summary current",()=>Ready()&&History().Length==2&&History(false).Length==0);
        for(int i=0;i<2;i++)
        {
            var actual=History()[i];
            Need(NaturalRequested?held.Where(c=>ExactCommand(c,i)).All(c=>c.Intent.OperationId==actual.Command.Intent.OperationId):
                actual.Command.Intent.OperationId==held[i].Intent.OperationId,"actual prepared operation identity changed");
            Receipt(actual,i,false);
        }
        NativeImage(2,2);Need(ExactFrame(2),"current settled rows/tiles differ");
        if(NaturalRequested)
        {
            var workCost=grid.Columns.Single(c=>c.SortMemberPath=="w_ucost");
            try
            {
                var enter=Gesture(C,"1300",out var noopEditor,targetColumn:workCost);
                Wait("same actual raw work cost closes without write",Ready);
                Need(History().Length==2&&History(false).Length==0,"same raw literal unexpectedly changed own history");
                Console.WriteLine($"TVINS_WORK_NATURAL_NOOP id={C} field=work_cost editor_ms={noopEditor:F2} enter_ms={enter:F2} history_unchanged=true");
                foreach(var digit in new[]{"7","8"})
                {
                    var clock=Stopwatch.StartNew();var editor=OpenEditor(C,digit,workCost);double ms=clock.Elapsed.TotalMilliseconds;
                    Need(editor.Text==digit&&grid.CancelEdit(DataGridEditingUnit.Cell),"unsubmitted work cost editor cancel failed");grid.CancelEdit(DataGridEditingUnit.Row);
                    Console.WriteLine($"TVINS_WORK_NATURAL_CANCEL id={C} digit={digit} first_digit_ms={ms:F2} editor=true no_commit=true");
                }
            }
            catch(Exception failure)
            {
                noopPass=false;Console.WriteLine($"TVINS_WORK_NATURAL_NOOP_REFUSED {failure.Message} {State()}");
                // Cancel only an unsubmitted editor, never repeat a native write.
                if(GridEditInteraction.EditingCellContent(grid) is not null){grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
            }
            Wait("natural no-op/cancel terminal without write",Ready);Need(History().Length==2&&History(false).Length==0,"unexpected own no-op history; stop without inverse of unknown operation");
            NativeImage(2,2);
        }
        else
        {
            var nextClock=Stopwatch.StartNew();var draft=OpenEditor(C,"7");double natural=nextClock.Elapsed.TotalMilliseconds;Need(draft.Text=="7"&&grid.CancelEdit(DataGridEditingUnit.Cell),"unsubmitted next editor cancel failed");grid.CancelEdit(DataGridEditingUnit.Row);
            Wait("natural third editor cancelled with no write",Ready);NativeImage(2,2);
            Console.WriteLine($"TVINS_WORK_NATURAL_NEXT id={C} first_digit_ms={natural:F2} editor=true no_commit=true");
        }
        for(int index=1;index>=0;index--)
        {
            int left=index;CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
            Wait("actual own work undo",()=>Ready()&&History().Length==left&&History(false).Length==2-left);
            Receipt(History(false)[^1],index,true);NativeImage(left,4-left);Need(ExactFrame(left),"undo visible frame differs");
        }
        Need(ops.Count==4,"exact four durable own forward/inverse operations required");Need(immediateA&&immediateBoth,"row/group/total/six tiles not immediate before held ACK (native own Undo restored)");
        Need(!NaturalRequested||tabsPass&&noopPass,"actual tab/no-op/cancel path refused (known own writes restored)");
        if(NaturalRequested)Console.WriteLine($"TVINS_SUMMARY_WORK_NATURAL_RESULT rapid2=true pending2_before_ack={naturalHeld} immediate_dependent_money=true tabs3=true same_literal_noop=true cancel_reopen=true exact_native_NULL_restore=true procurement_unchanged=true graph_cells={graph.Cells.Count} receipts=4 pass=True");
        else Console.WriteLine("TVINS_SUMMARY_WORK_RESULT direct2_before_ack=true immediate_dependent_money=true natural_next_editor=true exact_native_NULL_restore=true procurement_unchanged=true receipts=4 pass=True");
        return 0;
    }
}
