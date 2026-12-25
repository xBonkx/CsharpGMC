using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The first linked literal sale slice uses the real, restored large KP and its
// production editor, reservation/FIFO, SQL graph writer, readback and history.
// The RuntimeInputBurstChecks caller owns the disposable database identity check.
internal static class RuntimeLinkedPriceSeriesChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const int Count=3;
    private const double BudgetMs=50;
    private sealed record ScrollObservation(long Id,double LocateBeforeMs,double ScrollCallMs,double LayoutMs,double LocateAfterMs,
        int Loaded,int Unloaded,int Layouts,int ViewportChanges,double VerticalDelta,double HorizontalDelta);
    private sealed record Candidate(EditableEstimateRow Row,string Input,SqlWriteChange Change,decimal Price,decimal Amount)
    {
        internal long Id=>Row.Id;
    }
    private static object? Get(object o,string key)=>o.GetType().GetField(key,Members)?.GetValue(o) ??
        o.GetType().GetProperty(key,Members)?.GetValue(o);

    // Diagnostic only, AFTER the measured real opening. Reuse the common
    // stock 1-page / bounded four-item A/B option rather than changing the
    // production XAML. Count any immediate cache realization separately from
    // the real Enter/click/type timings; do not scroll, wait or pick a new row.
    private static void ApplyCacheTrial(DataGrid grid,Func<bool> ownerCurrent)
    {
        if(!ownerCurrent())throw new InvalidOperationException("Linked cache A/B owner not current.");
        RuntimeViewportCacheOption.Report(grid,"linked_before_apply");
        var source=grid.ItemsSource;
        var cell=grid.CurrentCell;
        var selected=grid.SelectedItems.Cast<object>().ToArray();
        var offsets=GridViewportOffsets.Capture(grid)??throw new InvalidOperationException("No linked cache viewport.");
        var anchors=GridViewportOffsets.CaptureReferenceAnchors(grid,cell.IsValid?cell.Item:null);
        int loaded=0,unloaded=0,layouts=0;
        void Load(object? sender,DataGridRowEventArgs e)=>loaded++;
        void Unload(object? sender,DataGridRowEventArgs e)=>unloaded++;
        void Layout(object? sender,EventArgs e)=>layouts++;
        grid.LoadingRow+=Load;grid.UnloadingRow+=Unload;grid.LayoutUpdated+=Layout;
        double applyMs,layoutMs;
        try
        {
            var watch=Stopwatch.StartNew();
            RuntimeViewportCacheOption.Apply(grid);
            applyMs=watch.Elapsed.TotalMilliseconds; // includes existing option snapshot/report
            watch.Restart();
            grid.UpdateLayout(); // charge immediate prefetch outside the input interval
            layoutMs=watch.Elapsed.TotalMilliseconds;
        }
        finally
        {
            grid.LoadingRow-=Load;grid.UnloadingRow-=Unload;grid.LayoutUpdated-=Layout;
        }
        static bool SameAnchor(GridViewportOffsets.ReferenceAnchor? before,GridViewportOffsets.ReferenceAnchor? after) =>
            before is { } a ? after is { } b && ReferenceEquals(a.Item,b.Item) && Math.Abs(a.Y-b.Y)<=.1 : after is null;
        var current=grid.CurrentCell;
        var now=GridViewportOffsets.Capture(grid);
        var next=GridViewportOffsets.CaptureReferenceAnchors(grid,current.IsValid?current.Item:null);
        if(!ownerCurrent() || !ReferenceEquals(source,grid.ItemsSource) ||
            current.IsValid!=cell.IsValid || !ReferenceEquals(cell.Item,current.Item) || !ReferenceEquals(cell.Column,current.Column) ||
            !selected.SequenceEqual(grid.SelectedItems.Cast<object>(),ReferenceEqualityComparer.Instance) ||
            now is null || Math.Abs(now.Vertical-offsets.Vertical)>.1 || Math.Abs(now.Horizontal-offsets.Horizontal)>.1 ||
            !SameAnchor(anchors?.Current,next?.Current) || !SameAnchor(anchors?.Top,next?.Top))
            throw new InvalidOperationException("Diagnostic cache option changed the exact mounted owner/selection/viewport.");
        Console.WriteLine($"LINKED_CACHE_PREFETCH post_open=true apply_with_report_ms={applyMs:F2} layout_ms={layoutMs:F2} "+
            $"loaded={loaded} unloaded={unloaded} layout_notifications={layouts} same_owner_selection_anchor=true");
        RuntimeViewportCacheOption.Report(grid,"linked_before_series");
    }

    internal static int Run(EstimateView page,string connection,string nonce)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")!="13" ||
            Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_PRICE_SERIES_ONLY")!="1")
            throw new InvalidOperationException("Linked price series diagnostic requires the authorized disposable real KP 13");
        bool narrowOnly=Environment.GetEnvironmentVariable("GMC_LINKED_PRICE_SERIES_NARROW_ONLY")=="1";
        bool cacheTest=Environment.GetEnvironmentVariable("GMC_LINKED_PRICE_CACHE_TEST")=="1";
        if(cacheTest && !narrowOnly)throw new InvalidOperationException("Cache A/B requires the same reviewed narrow linked roots.");
        var exactIds=narrowOnly?
            (Environment.GetEnvironmentVariable("GMC_LINKED_SALE_EFFECT_POSITIONS")??"6361,6378,6394,6410")
                .Split(',').Select(x=>long.Parse(x,CultureInfo.InvariantCulture)).ToHashSet():new HashSet<long>();
        if(narrowOnly&&(exactIds.Count is <2 or >30||exactIds.Any(id=>id<=0)))
            throw new InvalidOperationException("Choose 2-30 reviewed native linked roots");
        int targetCount=narrowOnly?exactIds.Count:Count;
        object? Field(string key)=>Get(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>Field("_serverConflict") is true || Field("_saveError") is not null || Field("_scopedUnresolved") is not null;
        string State()=> $"idle={Idle()} conflict={Failed()} pending={Field("_pendingWrites")} readback={Field("_saveAwaitingReadback")} reader={Field("_reloadCancellation") is not null}";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)
                (Field("_scopedUndo")??throw new InvalidOperationException("Missing own history"))).ToArray();
        static object[] Accepted(object burst)=>((System.Collections.IEnumerable)
            (Get(burst,"Accepted")??throw new InvalidOperationException("Missing FIFO entries"))).Cast<object>().ToArray();
        static bool Outstanding(object? burst)=>burst is not null &&
            (Get(burst,"Preparation") is Task {IsCompleted:false} ||
                Accepted(burst).Any(entry=>Get(entry,"Completion") is Task {IsCompleted:false}));

        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(Idle,"linked price authoritative KP");
        if(Failed())throw new InvalidOperationException("Unresolved preceding edit; never replay: "+State());
        var document=Field("_estimate") as EstimateDocument??throw new InvalidOperationException("Missing real KP");
        var financial=Field("_scopedEstimateFinancial")??throw new InvalidOperationException("Missing authoritative financial owner");
        var original=Get(financial,"Original") as SqlFinancialGraphOriginal??throw new InvalidOperationException("Missing graph");
        var series=Get(financial,"LinkedPriceSeries") as SqlFinancialGraphCommand.LinkedLiteralPriceSeries;
        if(original.Identity.ContractId!=13 || original.Identity.CompanyId is not >0 ||
            original.Identity.Locked || document.Locked || !document.MoneyFromStages ||
            document.ContractId!=13 || !original.Graph.HasOtherContract ||
            original.FixtureNonce!=nonce || page.CacheRowWeight<2500)
            throw new InvalidOperationException("Expected actual large unsigned linked company KP 13");
        if(series is null)
        {
            Console.WriteLine($"LINKED_CANDIDATES ready=0 literal=0 selected=0/{targetCount} blocker=no_captured_linked_price_series");
            return 1;
        }
        var grid=(DataGrid)page.FindName("EstimateGrid");
        page.UpdateLayout();
        if(cacheTest)
            ApplyCacheTrial(grid,()=>Idle() && !Failed() && ReferenceEquals(document,Field("_estimate")) &&
                ReferenceEquals(financial,Field("_scopedEstimateFinancial")));
        var col=grid.Columns.SingleOrDefault(c=>c.SortMemberPath=="price" && !c.IsReadOnly && c.Visibility==Visibility.Visible);
        if(col is null)
        {
            Console.WriteLine($"LINKED_CANDIDATES ready=0 literal=0 selected=0/{targetCount} blocker=price_column_hidden_or_readonly");
            return 1;
        }
        var readyMethod=typeof(EstimateView).GetMethod("LinkedPriceSeriesEditorReady",Members)!;
        var seen=new HashSet<long>();
        var candidates=new List<Candidate>();
        int readyCount=0,literalCount=0,displayed=0;
        // Count exact eligible physical rows on this mounted document in grid
        // order. No artificial fixture rows/command preparations or SQL in this scan.
        foreach(var row in grid.Items.OfType<EditableEstimateRow>())
        {
            if(row.IsSystem || row.IsGroup || row.IsSub || row.IsVirtual || row.IsAreaSummary || row.OutOfKp ||
                !seen.Add(row.Id))continue;
            displayed++;
            if(narrowOnly)
            {
                if(!exactIds.Contains(row.Id))continue;
            }
            else
            {
                object?[] args=[row,null,null];
                if(readyMethod.Invoke(page,args) is not true || !ReferenceEquals(args[1],financial) || !ReferenceEquals(args[2],series))continue;
            }
            readyCount++;
            string input;
            try {input=Money.Round2(row.Source.Price+1.25m).ToString("0.00",CultureInfo.InvariantCulture);}
            catch(OverflowException){continue;}
            if(!series.TryLiteral(original,document,row.Source,input,out var change) ||
                change.Desired.Value is not double desired)continue;
            var price=Money.FromDouble(desired);
            var amount=Money.Amount(row.Source.Qty,price);
            literalCount++;
            if(candidates.Count<targetCount)candidates.Add(new(row,input,change,price,amount));
        }
        Console.WriteLine($"LINKED_CANDIDATES displayed_roots={displayed} ready={readyCount} literal={literalCount} selected={candidates.Count}/{targetCount} narrow_only={narrowOnly}");
        if(candidates.Count<2 || narrowOnly&&candidates.Count!=targetCount)
        {
            Console.WriteLine("LINKED_BLOCKER exact reviewed linked candidates not all eligible; no alternate write");
            return 1;
        }
        bool failed=candidates.Count!=targetCount, latency=true;
        if(failed)Console.WriteLine("LINKED_BLOCKER fewer than three eligible literal roots; two-root evidence only");
        // Full independent canonical prefix, computed before the timed real
        // inputs. The narrow optimized sparse projection is not this oracle.
        var parentOracles=new Dictionary<long,EstimateDocument>();
        var sectionOracles=new Dictionary<long,Dictionary<int,string>>();
        var headerRowsSource=grid.ItemsSource;
        Dictionary<int,EditableEstimateRow> Headers()=>grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsSystem)
            .GroupBy(r=>r.Source.SystemId).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var headerRows=Headers();
        var materialsLabel=page.FindName("MaterialsText") as TextBlock;
        var totalLabel=page.FindName("TotalText") as TextBlock;
        var vatLabel=page.FindName("VatText") as TextBlock;
        if(narrowOnly)
        {
            var prices=new Dictionary<int,decimal>();
            var affected=new HashSet<int>();
            foreach(var c in candidates)
            {
                prices.Add(c.Row.Id,c.Price);affected.Add(c.Row.Source.SystemId);
                var section=document.Rows.SingleOrDefault(r=>r.IsSystem&&r.SystemId==c.Row.Source.SystemId);
                if(section?.ParentSystemId is {} parent)affected.Add(parent);
                var projected=document.Rows.Select(r=>!r.IsSystem&&prices.TryGetValue(r.Id,out decimal sell)?
                    r with{Price=sell,Amount=Money.Amount(r.Qty,sell)}:r).ToArray();
                var canonical=EstimateDeletePreview.Calculate(document,projected,document.RoundRows!.Value);
                parentOracles.Add(c.Id,canonical with{Statistics=EstimateReader.Statistics(canonical.Totals)});
                var expectedHeaders=canonical.Rows.Where(r=>r.IsSystem&&affected.Contains(r.SystemId))
                    .ToDictionary(r=>r.SystemId,r=>EstimateVisualPolicy.AmountText(r.Amount));
                if(expectedHeaders.Count!=affected.Count)throw new InvalidOperationException("Missing full canonical affected section");
                sectionOracles.Add(c.Id,expectedHeaders);
            }
        }
        bool HeaderExact(Candidate candidate,bool authoritativeRebind=false)
        {
            if(!parentOracles.TryGetValue(candidate.Id,out var expected))return false;
            if(authoritativeRebind)
            {
                // SetDocument may replace individual rows in the same bound
                // collection. An unchanged ItemsSource is not a terminal
                // row-identity witness. Re-index the live grid outside timing.
                var live=Headers();
                int replaced=sectionOracles[candidate.Id].Keys.Count(id=>headerRows.TryGetValue(id,out var oldRow)&&
                    live.TryGetValue(id,out var newRow)&&!ReferenceEquals(oldRow,newRow));
                Console.WriteLine($"LINKED_HEADER_FINAL same_source={ReferenceEquals(headerRowsSource,grid.ItemsSource)} replaced_sections={replaced}");
                headerRows=live;
            }
            else if(!ReferenceEquals(headerRowsSource,grid.ItemsSource))return false;
            string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
            if(materialsLabel?.Text!=N2(expected.VatTop?expected.Totals.Materials:expected.Statistics.Materials)||
                totalLabel?.Text!=N2(expected.Totals.Total)||
                vatLabel is null||!vatLabel.Text.EndsWith(N2(expected.Totals.Vat)+" ₽",StringComparison.Ordinal))
            {
                if(authoritativeRebind)Console.WriteLine("LINKED_HEADER_FINAL mismatch=totals");
                return false;
            }
            // Keep the actual rendered header model references by system and
            // precompute the full canonical oracle outside the measured Input
            // turn. Never re-enumerate the entire real grid for each assertion.
            foreach(var section in sectionOracles[candidate.Id])
                if(!headerRows.TryGetValue(section.Key,out var visible)||visible.DisplayAmountText!=section.Value)
                {
                    if(authoritativeRebind)Console.WriteLine($"LINKED_HEADER_FINAL mismatch=live_section section={section.Key}");
                    return false;
                }
            return true;
        }
        var headerBeforeSql=new HashSet<long>();
        var session=(Guid)Field("_scopedSession")!;
        var oldHistory=History();
        var actual=new List<Candidate>();
        var phases=new List<(string Name,double Ms)>();
        var timings=new List<(string Target,double Enter,double Next,bool Transition)>();
        var messages=new List<string>();
        bool scrollDiagnostic=cacheTest || Environment.GetEnvironmentVariable("GMC_LINKED_PRICE_SCROLL_PHASES")=="1";
        var scrollObservations=new List<ScrollObservation>();
        var scrollAppPhases=new List<(long Id,string Phase,double Ms)>();
        object? burst=null;
        Stopwatch? previousEnter=null;
        bool Paint(Candidate c,EditableEstimateRow row)=>
            row.PreviewPriceText==(c.Price==0m?"-":EstimateVisualPolicy.Money(c.Price)) &&
            row.DisplayAmount==(c.Amount==0m?(decimal?)null:c.Amount) &&
            row.DisplayAmountText==EstimateVisualPolicy.AmountText(c.Amount);

        foreach(var c in candidates)
        {
            bool transition=previousEnter is not null;
            bool pendingBefore=Outstanding(burst);
            string target="unknown";
            double headerCheckMs=0;
            var begin=Stopwatch.StartNew();
            TextBox? editor;
            if(narrowOnly)
            {
                editor=null;
                // One ordinary dispatcher Input turn, same real click/text
                // gestures, no private BeginEdit or editor.Text assignment.
                grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                {
                    if(actual.Count>0&&Outstanding(burst))
                    {
                        var check=Stopwatch.StartNew();
                        if(HeaderExact(actual[^1]))headerBeforeSql.Add(actual[^1].Id);
                        headerCheckMs=check.Elapsed.TotalMilliseconds;
                    }
                    var locate=scrollDiagnostic?Stopwatch.StartNew():null;
                    var cell=ScopedEnterHarness.VisibleCell(grid,c.Row,col);
                    double locateBefore=locate?.Elapsed.TotalMilliseconds??0;
                    target=cell is null?"target_scroll":"target_visible";
                    if(cell is null)
                    {
                        if(!scrollDiagnostic){grid.ScrollIntoView(c.Row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,c.Row,col);}
                        else
                        {
                            int loaded=0,unloaded=0,layouts=0,scrolls=0;
                            double v=0,h=0;
                            var viewport=GridViewportOffsets.FindScrollViewer(grid);
                            void Load(object? _,DataGridRowEventArgs e)=>loaded++;
                            void Unload(object? _,DataGridRowEventArgs e)=>unloaded++;
                            void Layout(object? _,EventArgs e)=>layouts++;
                            void Scroll(object sender,ScrollChangedEventArgs e)
                            {
                                if(viewport is null||!ReferenceEquals(e.OriginalSource,viewport))return;
                                scrolls++;v+=Math.Abs(e.VerticalChange);h+=Math.Abs(e.HorizontalChange);
                            }
                            ScrollChangedEventHandler observe=Scroll;
                            grid.LoadingRow+=Load;grid.UnloadingRow+=Unload;grid.LayoutUpdated+=Layout;
                            grid.AddHandler(ScrollViewer.ScrollChangedEvent,observe,true);
                            try
                            {
                                using var applicationPhases=GridEditInteraction.ObserveInputPhases(grid,
                                    (phase,ms)=>scrollAppPhases.Add((c.Id,phase,ms)));
                                var watch=Stopwatch.StartNew();grid.ScrollIntoView(c.Row,col);double scrollCall=watch.Elapsed.TotalMilliseconds;
                                watch.Restart();grid.UpdateLayout();double layout=watch.Elapsed.TotalMilliseconds;
                                watch.Restart();cell=ScopedEnterHarness.VisibleCell(grid,c.Row,col);double after=watch.Elapsed.TotalMilliseconds;
                                scrollObservations.Add(new(c.Id,locateBefore,scrollCall,layout,after,loaded,unloaded,layouts,scrolls,v,h));
                            }
                            finally
                            {
                                grid.LoadingRow-=Load;grid.UnloadingRow-=Unload;grid.LayoutUpdated-=Layout;
                                grid.RemoveHandler(ScrollViewer.ScrollChangedEvent,observe);
                            }
                        }
                    }
                    if(cell is null)return;
                    var source=grid.ItemsSource;
                    bool Current()=>ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(grid.CurrentCell.Item,c.Row)&&
                        ReferenceEquals(grid.CurrentCell.Column,col)&&ReferenceEquals(cell.DataContext,c.Row);
                    GridEditingChecks.Click(cell,1);
                    if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing)return;
                    var typed=GridEditingChecks.TypeAtCell(cell,c.Input[..1]);
                    var actualEditor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    if(typed.Handled&&actualEditor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&actualEditor.Text==c.Input[..1]&&Current())
                    {
                        if(c.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,actualEditor,c.Input[1..]));
                        if(Current()&&ReferenceEquals(actualEditor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))&&
                            NumberText.Parse(actualEditor.Text)==c.Price)editor=actualEditor;
                    }
                }));
            }
            else editor=ScopedEnterHarness.Begin(grid,c.Row,col,(name,ms)=>
            {
                phases.Add((name,ms));
                if(name is "target_visible" or "target_scroll")target=name;
            });
            double beginMs=begin.Elapsed.TotalMilliseconds;
            double nextMs=previousEnter?.Elapsed.TotalMilliseconds??beginMs;
            bool pendingAtEditor=Outstanding(burst);
            if(editor is null)
            {
                messages.Add($"LINKED_BLOCKED row={c.Id} first_attempt=true target={target} begin_ms={beginMs:F1} pending_before={pendingBefore} pending_at_editor={pendingAtEditor} {State()}");
                if(GridEditInteraction.EditingCellContent(grid) is not null)
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                failed=true;break; // no retry, fallback or replay
            }
            if(target=="unknown" || transition && (!pendingBefore || !pendingAtEditor))failed=true;
            if(!narrowOnly)editor.Text=c.Input;
            var enter=Stopwatch.StartNew();previousEnter=enter;
            ScopedEnterHarness.Enter(grid);
            double enterMs=enter.Elapsed.TotalMilliseconds;
            var current=Field("_scopedCellBurst");
            bool reserved=current is not null && (burst is null || ReferenceEquals(current,burst)) &&
                ReferenceEquals(Get(current,"LinkedPriceSeries"),series) &&
                Get(current,"AddressedPurchaseLane") is false &&
                Get(current,"CompanyRows") is HashSet<long> ids && ids.SetEquals(actual.Select(x=>x.Id).Append(c.Id));
            if(!reserved)
            {
                messages.Add($"LINKED_FALLBACK row={c.Id} first_attempt=true exact_reserved_lane=false; never replay {State()}");
                if(GridEditInteraction.EditingCellContent(grid) is not null)
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                failed=true;break;
            }
            burst=current;actual.Add(c);
            bool immediate=Paint(c,c.Row);
            bool headerNow=narrowOnly&&Outstanding(burst)&&HeaderExact(c);
            if(headerNow)headerBeforeSql.Add(c.Id);
            timings.Add((target,enterMs,nextMs,transition));
            messages.Add($"LINKED_ENTER row={c.Id} first_attempt=true target={target} pending_before={pendingBefore} pending_at_editor={pendingAtEditor} "+
                $"enter_ms={enterMs:F1} next_ms={nextMs:F1} begin_ms={beginMs:F1} header_oracle_check_ms={headerCheckMs:F2} immediate={immediate} header_exact_at_enter={headerNow} price={c.Row.PreviewPriceText} amount={c.Row.DisplayAmountText}");
            if(!immediate)failed=true;
            if(enterMs>BudgetMs || transition && nextMs>BudgetMs)latency=false;
        }
        if(narrowOnly&&actual.Count>0)
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                if(Outstanding(burst)&&HeaderExact(actual[^1]))headerBeforeSql.Add(actual[^1].Id);
            }));
        foreach(var message in messages)Console.WriteLine(message);
        foreach(var observation in scrollObservations)
            Console.WriteLine($"LINKED_SCROLL_PHASE row={observation.Id} locate_before_ms={observation.LocateBeforeMs:F2} "+
                $"scroll_call_ms={observation.ScrollCallMs:F2} layout_ms={observation.LayoutMs:F2} locate_after_ms={observation.LocateAfterMs:F2} "+
                $"loaded={observation.Loaded} unloaded={observation.Unloaded} layout_notifications={observation.Layouts} "+
                $"viewport_changes={observation.ViewportChanges} vertical_delta={observation.VerticalDelta:F2} horizontal_delta={observation.HorizontalDelta:F2}");
        if(narrowOnly)Console.WriteLine($"LINKED_HEADER exact_before_sql_or_next_input={headerBeforeSql.Count}/{targetCount} full_canonical_oracle=true");
        foreach(var phase in scrollAppPhases.GroupBy(p=>(p.Id,p.Phase)))
            Console.WriteLine($"LINKED_SCROLL_APP_PHASE row={phase.Key.Id} phase={phase.Key.Phase} inclusive_ms={phase.Sum(p=>p.Ms):F2} count={phase.Count()}");
        foreach(var group in phases.GroupBy(x=>x.Name))
        {
            var times=group.Select(x=>x.Ms).Order().ToArray();
            Console.WriteLine($"BEGIN_PHASE LinkedPrice {group.Key} n={times.Length} p95_ms={P95(times):F1} max_ms={times[^1]:F1}");
        }
        foreach(var target in new[]{"target_visible","target_scroll"})
        {
            var group=timings.Where(t=>t.Transition && t.Target==target).ToArray();
            var next=group.Select(t=>t.Next).Order().ToArray();
            Console.WriteLine($"TARGET LinkedPrice {target} n={next.Length} next_p95_ms={P95(next):F1} next_max_ms={Max(next):F1} enter_max_ms={Max(group.Select(t=>t.Enter).ToArray()):F1}");
        }
        if(cacheTest)RuntimeViewportCacheOption.Report(grid,"linked_after_series");
        var settle=Stopwatch.StartNew();
        Program.PumpUntil(Idle,"linked price real SQL/graph readback");
        Console.WriteLine($"LINKED_SETTLED submitted={actual.Count}/{targetCount} ms={settle.Elapsed.TotalMilliseconds:F1} {State()}");
        if(Failed() || actual.Count!=targetCount)failed=true;

        var entries=burst is null?Array.Empty<object>():Accepted(burst);
        var history=History();
        bool historyExact=history.Length==oldHistory.Length+actual.Count && history.Take(oldHistory.Length)
            .Select(h=>h.Command.Intent.OperationId).SequenceEqual(oldHistory.Select(h=>h.Command.Intent.OperationId));
        bool chain=entries.Length==actual.Count;
        var terminal=original.Graph;
        int confirmed=0;
        // Check the actual committed SQL graph and exact journal in one disposable
        // database snapshot after UI settling, never during the latency loop.
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            for(int i=0;i<Math.Min(entries.Length,actual.Count);i++)
            {
                var entry=entries[i];var c=actual[i];
                var cmd=(SqlWritePreparedCommand)Get(entry,"Command")!;
                var receipt=Get(entry,"ConfirmedReceipt") as SqlWriteReceipt;
                var task=(Task<ContractCellSaveQueue.Receipt>)Get(entry,"Completion")!;
                var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,c.Id,"formulas");
                bool exact=Equals(Get(entry,"Id"),c.Id) && Equals(Get(entry,"Field"),"price") &&
                    cmd.Adapter is SqlFinancialGraphCommand graph &&
                    ReferenceEquals(Get(graph,"priceSeries"),series) &&
                    SqlLinkedFinancialGraph.Same(terminal,graph.Original.Graph) &&
                    terminal.Cells.TryGetValue(mapTarget,out var map) &&
                    cmd.Intent.Changes.Contains(new(mapTarget,map,narrowOnly?
                        SqlServerDatabase.PrepareScopedPurchasePrice(c.Change.Expected,map,c.Input,"price").Formulas:map)) &&
                    (!narrowOnly||graph.IsAddressedLinkedSale&&graph.PrepareScope(graph.Intent).Requests.Count<=512) &&
                    cmd.Intent.Changes.Contains(c.Change) &&
                    graph.ExpectedGraph.Cells.TryGetValue(c.Change.Target,out var post) && post.Equals(c.Change.Desired) &&
                    receipt is not null && task.IsCompletedSuccessfully && task.Result.ScopedResult is { } result &&
                    SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) &&
                    ReferenceEquals(receipt,result.Receipt);
                if(cmd.Adapter is SqlFinancialGraphCommand nextGraph)terminal=nextGraph.ExpectedGraph;
                else chain=false;
                chain &= exact;
                int index=oldHistory.Length+i;
                bool ownHistory=index<history.Length && ReferenceEquals(history[index].Command,cmd) &&
                    SqlWriteReceipt.IsConfirmed(session,cmd.Intent,history[index].Result) &&
                    ReferenceEquals(receipt,history[index].Result.Receipt);
                historyExact &= ownHistory;
                using var journal=new SqlCommand(
                    "SELECT client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@id",conn,tx);
                journal.Parameters.AddWithValue("@id",cmd.Intent.OperationId);
                using var reader=journal.ExecuteReader();
                bool committed=false;
                if(reader.Read() && reader.GetGuid(0)==session &&
                    ((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint)) &&
                    reader.GetInt32(2)==SqlWriteReceiptCodec.Version && reader.GetByte(3)==1 && !reader.IsDBNull(4))
                {
                    var persisted=SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),cmd.Intent);
                    committed=receipt is not null && persisted.Changes.SequenceEqual(receipt.Changes) && !reader.Read();
                }
                var scoped=cmd.Adapter as SqlFinancialGraphCommand;
                Console.WriteLine($"LINKED_RECEIPT row={c.Id} exact_ack_chain={exact} own_history={ownHistory} exact_journal={committed} addressed={scoped?.IsAddressedLinkedSale} scope_count={scoped?.PrepareScope(scoped.Intent).Requests.Count}");
                if(exact && ownHistory && committed)confirmed++;else failed=true;
            }
            var native=SqlLinkedFinancialGraph.Read(conn,tx,13);
            bool nativeExact=chain && SqlLinkedFinancialGraph.Same(terminal,native);
            bool nativeRoots=actual.All(c=>native.Cells.TryGetValue(c.Change.Target,out var value) && value.Equals(c.Change.Desired));
            tx.Commit();
            var finalRows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsVirtual && !r.IsSystem && !r.IsSub)
                .ToLookup(r=>(long)r.Id);
            bool published=actual.All(c=>finalRows[c.Id].Take(2).ToArray() is [var row] &&
                row.Source.Price==c.Price && row.Source.Amount==c.Amount && Paint(c,row));
            bool headerPublished=!narrowOnly||actual.Count>0&&HeaderExact(actual[^1],authoritativeRebind:true);
            if(!nativeExact || !nativeRoots || !historyExact || !published || !headerPublished || confirmed!=targetCount)failed=true;
            var allNext=timings.Where(t=>t.Transition).Select(t=>t.Next).Order().ToArray();
            Console.WriteLine($"RESULT LinkedPrice confirmed={confirmed}/{targetCount} native_exact={nativeExact} native_roots={nativeRoots} "+
                $"history_exact={historyExact} published={published} header_published={headerPublished} header_before_sql={headerBeforeSql.Count}/{targetCount} functional_pass={!failed} latency_budget_pass={latency} "+
                $"p95_next_ms={P95(allNext):F1} max_next_ms={Max(allNext):F1} max_enter_ms={Max(timings.Select(t=>t.Enter).ToArray()):F1} budget_ms={BudgetMs}");
        }
        if(narrowOnly&&!failed&&history.Length>oldHistory.Length&&history[^1].Command.Adapter is SqlFinancialGraphCommand last)
        {
            // Own Undo/Redo actually execute; compare all native cells to the
            // pre-last and terminal graph, not just displayed text.
            foreach(bool inverse in new[]{true,false})
            {
                string name=inverse?"UndoButton":"RedoButton";
                if(Failed()||page.FindName(name) is not Button {IsEnabled:true} button)
                {failed=true;Console.WriteLine($"LINKED_HISTORY {name} blocked=true");break;}
                int before=History().Length;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>Idle()&&History().Length==before+(inverse?-1:1),"linked own "+name);
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                var actualGraph=SqlLinkedFinancialGraph.Read(conn,tx,13);
                bool exact=SqlLinkedFinancialGraph.Same(inverse?last.Original.Graph:terminal,actualGraph);
                tx.Commit();
                Console.WriteLine($"LINKED_HISTORY {name} native_full_exact={exact} other_roots_preserved={exact}");
                if(!exact||Failed()){failed=true;break;}
            }
        }
        return failed||!latency?1:0;
    }

    private static double P95(double[] sorted)=>sorted.Length==0?double.NaN:sorted[(int)Math.Ceiling(sorted.Length*.95)-1];
    private static double Max(double[] values)=>values.Length==0?double.NaN:values.Max();
}
