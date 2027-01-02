using System.Diagnostics;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A natural large KP / cost opening, no artificial wait, prewarm, editor or DML.
// Observe real provider commands, actual realized rows and exact published native
// source references. Timing excludes the test's independent amount checks.
internal static class RuntimeCostOpeningReadOnlyChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("COST_OPENING_READONLY: "+why);}
    private static string Sum(decimal amount)=>Math.Abs(amount)>=0.005m?Money.Format(amount):"";


    // Separate controlled WPF evidence; a faulted/cancelled TaskCompletionSource and
    // replaced collection exercise UI fences, not a native SQL server failure.
    internal sealed record ControlledOwnerEvidence(string Scenario, string ControlScope,
        int InitialRows, int RowsAtSignal, int TerminalRows, int AddsAfterSignal,
        bool Mounted, bool SourceOwnedAtSignal, bool NoEditorAtSignal,
        bool PendingAtSignal, bool ExpectedTerminal, bool ExactCleanup, bool NoPendingWrites)
    {
        public bool Witnessed => InitialRows > 0 && RowsAtSignal > 0 &&
            TerminalRows == RowsAtSignal && AddsAfterSignal == 0 &&
            (ControlScope == "detached-bind" || Mounted) && SourceOwnedAtSignal &&
            NoEditorAtSignal && PendingAtSignal && ExpectedTerminal && ExactCleanup &&
            NoPendingWrites;
    }

    internal static void RecordControlledOwner(ControlledOwnerEvidence evidence)
    {
        Console.WriteLine("MATERIALS_CONTROLLED_OWNER_WITNESS " +
            System.Text.Json.JsonSerializer.Serialize(evidence));
        Need(evidence.Witnessed, "controlled WPF owner witness incomplete: " + evidence.Scenario);
    }

    internal const string ManagedOpeningFlag="GMC_INPUT_MANAGED_COST_OPENING_READONLY";
    internal const string ManagedOwnerManifest="GMC_INPUT_MANAGED_READONLY_OWNER_MANIFEST";
    internal const string ManagedOwnerManifestSha="GMC_INPUT_MANAGED_READONLY_OWNER_SHA256";
    internal static bool ManagedRequested => new[]{ManagedOpeningFlag,ManagedOwnerManifest,ManagedOwnerManifestSha}
        .Any(name=>Environment.GetEnvironmentVariable(name) is not null);

    // The managed stand has one authenticated global lease and a native nonzero
    // checkpoint; neither an environment flag nor a manifest hash is authority.
    // The existing disposable backend is NOT that adapter. Keep the dedicated
    // selector fail-closed until the shared managed backend can mount this
    // exact owner via ordinary runtime admission, verify the live lease and
    // native prefix, and independently compare the terminal checkpoint/hashes.
    internal static void ValidateManagedSelector(string? sectionScenario)
    {
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {ManagedOpeningFlag,ManagedOwnerManifest,ManagedOwnerManifestSha};
        string? path=Environment.GetEnvironmentVariable(ManagedOwnerManifest);
        string? sha=Environment.GetEnvironmentVariable(ManagedOwnerManifestSha);
        Need(sectionScenario is null && Environment.GetEnvironmentVariable(ManagedOpeningFlag)=="1" &&
            !string.IsNullOrWhiteSpace(path) && System.IO.Path.IsPathFullyQualified(path) &&
            sha is {Length:64} && sha.All(Uri.IsHexDigit) &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) && !allowed.Contains(name)),
            "managed read-only opening requires one exclusive selector and exact manifest pin");
        // A selector alone never authorizes SQL or WPF. The owned handshake
        // independently verifies the host, private files and one-shot gate.
    }

    // Shared observer for the actual existing Materials opening: no delay,
    // fabricated rows or editor. A missing early render/collection event is
    // NOT evidence. The legacy runner still reports its existing checks; the
    // managed adapter may later require this stronger proof before acceptance.
    private sealed class MaterialsCascadeWitness : IDisposable
    {
        private readonly EstimateView page;
        private readonly Func<DataGrid?> findGrid;
        private readonly Func<bool> pending;
        private DataGrid? grid;
        private DependencyPropertyDescriptor? sourceDescriptor;
        private System.Collections.IList? source;
        private INotifyCollectionChanged? notifications;
        private EstimateView.MaterialsRow[]? firstRows;
        private (long System,string Amount,string Cost,string Margin)[] headers=[];
        private DataGridCellInfo firstCurrent;
        private DataGridCellInfo[] firstSelection=[];
        private IInputElement? firstFocus;
        private GridViewportOffsets? firstOffsets;
        private long turn;
        private readonly Dictionary<long,int> additions=new();
        private int sourceChanges,initialMounted,firstMounted,firstVisible,measuredBudget,removedBeforeFirst,added;
        private bool missed,invalid,turnSeen,disposed;
        private bool firstFocusInGrid;
        private readonly bool managed;
        private bool earlyEditFence,postEditOpen;
        private DataGridCellInfo gestureCell;
        internal MaterialsCascadeWitness(EstimateView page,Func<DataGrid?> findGrid,Func<bool> pending,bool managed=false)
        {
            this.page=page;this.findGrid=findGrid;this.pending=pending;this.managed=managed;
            page.LayoutUpdated+=Discover;
            page.Dispatcher.Hooks.OperationStarted+=OperationStarted;
            CompositionTarget.Rendering+=Rendered;
            Discover(null,EventArgs.Empty);
        }
        private void OperationStarted(object? sender,DispatcherHookEventArgs args)
        {
            if(page.Dispatcher.CheckAccess()){turn++;turnSeen=true;if(managed)Discover(null,EventArgs.Empty);}
        }
        private void Discover(object? sender,EventArgs args)
        {
            if(findGrid() is not DataGrid actual)return;
            if(grid is not null){if(!ReferenceEquals(grid,actual))invalid=true;return;}
            grid=actual;
            sourceDescriptor=DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty,typeof(DataGrid));
            if(sourceDescriptor is null){missed=true;return;}
            sourceDescriptor.AddValueChanged(grid,SourceChanged);
            if(grid.ItemsSource is not null)missed=true; // Already mounted: not an observed cold first frame.
        }
        private void SourceChanged(object? sender,EventArgs args)
        {
            if(grid is null)return;
            sourceChanges++;
            if(source is not null){invalid=true;return;}
            if(grid.ItemsSource is not System.Collections.IList list || list is not INotifyCollectionChanged changed)
                {invalid=true;return;}
            source=list;notifications=changed;initialMounted=list.Count;
            changed.CollectionChanged+=CollectionChanged;
        }
        private void CollectionChanged(object? sender,NotifyCollectionChangedEventArgs args)
        {
            if(args.Action==NotifyCollectionChangedAction.Add && args.NewItems is {Count:>0} append)
            {
                added+=append.Count;
                additions[turn]=additions.GetValueOrDefault(turn)+append.Count;
            }
            else if(firstRows is null && args.Action==NotifyCollectionChangedAction.Remove && args.OldItems is {Count:>0} trim)
                removedBeforeFirst+=trim.Count; // Actual variable-height viewport may trim the unrendered tail.
            else invalid=true; // No replacement/reset masquerading as append.
        }
        private void Rendered(object? sender,EventArgs args)
        {
            if(firstRows is not null || grid is null || source is null || !pending() ||
                !grid.IsVisible || !ReferenceEquals(grid.ItemsSource,source))return;
            var shown=GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.MaterialsRow>().ToArray();
            if(shown.Length==0)return;
            var prefix=source.Cast<object>().OfType<EstimateView.MaterialsRow>().ToArray();
            if(prefix.Length!=source.Count){invalid=true;return;}
            firstRows=prefix;firstMounted=source.Count;firstVisible=shown.Length;
            measuredBudget=OpeningGridRows.MeasuredViewportBudget(grid);
            headers=prefix.Where(r=>r.IsSystemHeader)
                .Select(r=>(r.SystemId,r.AmountText,r.CostSumText,r.MarginText)).ToArray();
            firstCurrent=grid.CurrentCell;firstSelection=grid.SelectedCells.ToArray();
            firstFocusInGrid=grid.IsKeyboardFocusWithin;firstFocus=Keyboard.FocusedElement;
            firstOffsets=GridViewportOffsets.Capture(grid);
            if(managed)page.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(ExerciseEarlyEditorFence));
        }
        private void ExerciseEarlyEditorFence()
        {
            if(disposed||grid is null||source is null||!pending()||!ReferenceEquals(grid.ItemsSource,source))return;
            var target=source.Cast<object>().OfType<EstimateView.MaterialsRow>()
                .LastOrDefault(r=>r.Source is not null&&!r.IsSub&&!r.IsGroup&&!r.IsSystemHeader);
            var col=grid.Columns.FirstOrDefault(c=>c.Visibility==Visibility.Visible&&
                RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")=="price"&&!c.IsReadOnly);
            if(target is null||col is null)return;
            grid.ScrollIntoView(target,col);grid.UpdateLayout();
            if(!pending()||!ReferenceEquals(grid.ItemsSource,source))return;
            static DataGridCell? FindCell(DependencyObject root,DataGridColumn column)
            {
                if(root is DataGridCell cell && ReferenceEquals(cell.Column,column))return cell;
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                    if(FindCell(VisualTreeHelper.GetChild(root,i),column) is {} found)return found;
                return null;
            }
            if(grid.ItemContainerGenerator.ContainerFromItem(target) is not DataGridRow row ||
                FindCell(row,col) is not {} cell || !cell.IsVisible)return;
            var info=new DataGridCellInfo(target,col);
            grid.CurrentCell=info;grid.SelectedCells.Clear();grid.SelectedCells.Add(info);
            cell.Focus();Keyboard.Focus(cell);
            if(!pending()||!ReferenceEquals(grid.ItemsSource,source)||!grid.CurrentCell.Equals(info)||
                !grid.IsKeyboardFocusWithin)return;
            bool began=grid.BeginEdit();
            if(began)
            {
                grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
                invalid=true;return; // A real premature editor was admitted; no typed value or submit.
            }
            earlyEditFence=GridEditInteraction.EditingCellContent(grid) is null && !page.HasUnsettledCacheWrites;
            if(!earlyEditFence)return;
            gestureCell=info;firstCurrent=grid.CurrentCell;firstSelection=grid.SelectedCells.ToArray();
            firstFocusInGrid=grid.IsKeyboardFocusWithin;firstFocus=Keyboard.FocusedElement;
            firstOffsets=GridViewportOffsets.Capture(grid);
        }
        internal RuntimeManagedReadOnlyHandshake.Criteria Report(CostMaterialsData native,DataGrid actual,bool hiddenPrewarm=false)
        {
            var final=actual.ItemsSource as System.Collections.IList;
            bool retained=firstRows is {Length:>0} prefix && final is not null &&
                final.Count>=prefix.Length && prefix.Select((r,i)=>ReferenceEquals(r,final[i])).All(x=>x);
            var expected=MaterialsTileTotals.CountBySystem(native.Positions).BySystem;
            bool headersExact=headers.Length>0 && headers.All(h=>expected.TryGetValue(h.System,out var totals) &&
                h.Amount==Money.Format(totals.Rev) &&
                h.Cost==(totals.Cost!=0m?Money.Format(Money.Round2(totals.Cost)):"") &&
                h.Margin==(totals.Cost!=0m?Money.Format(Money.Round2(totals.Cov-totals.Cost)):""));
            int max=additions.Values.DefaultIfEmpty(0).Max();
            bool countExact=final is not null && initialMounted-removedBeforeFirst+added==final.Count;
            bool sourceExact=!missed && !invalid && sourceChanges==1 &&
                ReferenceEquals(actual,grid) && ReferenceEquals(final,source);
            bool viewportExact=firstVisible>0 && firstMounted==firstVisible+4 &&
                measuredBudget>=firstMounted && final is not null && firstMounted<final.Count;
            bool portionsExact=turnSeen && added>0 && max is >0 and <=64 && countExact;
            bool selectionWitnessed=firstCurrent.IsValid && firstSelection.Length>0;
            bool selectionRetained=selectionWitnessed && actual.CurrentCell.IsValid &&
                ReferenceEquals(firstCurrent.Item,actual.CurrentCell.Item) &&
                ReferenceEquals(firstCurrent.Column,actual.CurrentCell.Column) &&
                firstSelection.Length==actual.SelectedCells.Count &&
                firstSelection.All(c=>actual.SelectedCells.Any(a=>ReferenceEquals(c.Item,a.Item)&&ReferenceEquals(c.Column,a.Column)));
            bool focusRetained=firstFocusInGrid && actual.IsKeyboardFocusWithin &&
                ReferenceEquals(firstFocus,Keyboard.FocusedElement);
            var offsets=GridViewportOffsets.Capture(actual);
            bool scrollWitnessed=firstOffsets is { } o && (o.Vertical!=0 || o.Horizontal!=0);
            bool scrollRetained=scrollWitnessed && offsets==firstOffsets;
            // Do not infer stale/failed coverage from a positive opening. Only
            // actual pre-publication refusal and post-publication editor count.
            if(managed&&earlyEditFence&&selectionRetained&&focusRetained&&gestureCell.IsValid&&
                actual.CurrentCell.Equals(gestureCell)&&!pending()&&!page.HasUnsettledCacheWrites)
            {
                bool began=actual.BeginEdit();
                postEditOpen=began&&GridEditInteraction.EditingCellContent(actual) is not null;
                if(began){actual.CancelEdit(DataGridEditingUnit.Cell);actual.CancelEdit(DataGridEditingUnit.Row);}
            }
            Console.WriteLine($"MATERIALS_CASCADE_WITNESS first_visible={firstVisible} first_mounted={firstMounted} "+
                $"measured_budget={measuredBudget} full_mounted={final?.Count??0} added={added} "+
                $"dispatch_turns={additions.Count} max_additions_per_turn={max} "+
                $"same_collection={sourceExact} prefix_refs={retained} exact_header_sums={headersExact} "+
                $"viewport_plus4={viewportExact} portions_le64={portionsExact} "+
                $"selection_witnessed={selectionWitnessed} selection_retained={selectionRetained} "+
                $"focus_retained={focusRetained} scroll_witnessed={scrollWitnessed} scroll_retained={scrollRetained} "+
                $"early_edit_fence_witnessed={earlyEditFence} post_publication_editor={postEditOpen} hidden_prewarm_witnessed={hiddenPrewarm} stale_failed_owner_witnessed=false current_pass=false");
            return new(viewportExact,portionsExact,sourceExact&&retained,headersExact,
                selectionRetained,focusRetained,scrollRetained,earlyEditFence&&postEditOpen,hiddenPrewarm,false);
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            page.LayoutUpdated-=Discover;
            page.Dispatcher.Hooks.OperationStarted-=OperationStarted;
            CompositionTarget.Rendering-=Rendered;
            if(grid is not null)sourceDescriptor?.RemoveValueChanged(grid,SourceChanged);
            if(notifications is not null)notifications.CollectionChanged-=CollectionChanged;
        }
    }
    internal static int Run(ContentControl host,TreeViewItem node,string connection,DocRow document)
    {
        Need(document.Id==30072 && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES",
            "reviewed large disposable KP required");
        Observe(host,node,connection,document,null,null);
        return 0;
    }
    internal static RuntimeManagedReadOnlyHandshake.Observation RunManaged(ContentControl host,TreeViewItem node,string connection,
        DocRow document,RuntimeManagedReadOnlyHandshake.Owner owner,Func<bool> admissionCurrent)
    {
        Need(admissionCurrent()&&document.Id==owner.DocumentId&&document.ObjectId==owner.ObjectId&&
            document is {Kind:"kp",Locked:false,BaseContractId:null,IsStage:false,StageRest:false,IsKpArchived:false},
            "admitted managed ordinary owner");
        return Observe(host,node,connection,document,owner,admissionCurrent);
    }
    private static RuntimeManagedReadOnlyHandshake.Observation Observe(ContentControl host,TreeViewItem node,string connection,
        DocRow document,RuntimeManagedReadOnlyHandshake.Owner? managed,Func<bool>? admissionCurrent)
    {
        string phase="kp";
        using var provider=new F61NetworkSqlTrace(new SqlConnectionStringBuilder(connection).InitialCatalog,()=>Volatile.Read(ref phase));
        var opening=Stopwatch.StartNew();
        node.IsSelected=true;
        Program.PumpUntil(()=>host.Content is EstimateView p && p.MatchesDocumentIdentity(document) &&
            !p.CacheReadOrWriteInProgress && !p.HasUnsettledCacheWrites && !string.IsNullOrEmpty(p.ServerRevision),"large native KP");
        var page=(EstimateView)host.Content;
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>admissionCurrent?.Invoke()==false || page.HasUnsettledCacheWrites || page.HasCellRecovery || State("_scopedUnresolved") is not null ||
            State("_saveError") is not null || State("_serverConflict") is true;
        var parent=(EstimateDocument)State("_estimate")!;
        var owner=(SqlWriteFeedCursor)State("_scopedCursor")!;
        var revision=page.ServerRevision;
        Need(parent.ContractId==document.Id && parent.Positions>=2500 && !owner.IsPartial && !Unsafe(),"exact large native owner");
        if(managed is not null)
            Need(owner.IsSameCompletedCheckpoint(managed.Cursor)&&
                parent.NativePositionOrders is {} nativePositions&&nativePositions.Keys.Select(x=>(long)x).Order().SequenceEqual(managed.PositionIds)&&
                parent.NativeSectionOrders is {} nativeSystems&&nativeSystems.Keys.Select(x=>(long)x).Order().SequenceEqual(managed.SystemIds),
                "managed exact native parent roster");
        bool Current()=>ReferenceEquals(host.Content,page) && ReferenceEquals(State("_estimate"),parent) &&
            ReferenceEquals(State("_scopedCursor"),owner) && page.ServerRevision==revision && !Unsafe();
        FrameworkElement? Panel(string name)=>((Border)page.FindName(name)).Child as FrameworkElement;
        DataGrid? Grid(string panel,string grid)=>Panel(panel)?.FindName(grid) as DataGrid;
        string Text(FrameworkElement panel,string name)=>((TextBlock)panel.FindName(name)).Text;
        int Version(string mode)=>(int)State(mode=="materials"?"_materialsLoadVersion":"_summaryLoadVersion")!;
        void ReportSql(string mode,double first,double ready,int visible,int mounted,int versionBefore,int versionAfter,string prewarm,bool early,
            (F61NetworkSqlTrace.Sample[] Completed,string[] UnfinishedPhases) evidence)
        {
            var samples=evidence.Completed.Where(s=>s.Phase==mode && s.Kind=="command").ToArray();
            // Provider events are phase-attributed, not tied to the exact owned packet.
            // Optional unsupported reads or independent journal polls can finish after
            // publication. Keep failed/pending counts separate; never claim full SQL
            // completion or a duplicate-free server trace from partial observations.
            var failed=evidence.Completed.Count(s=>s.Phase==mode && s.Failed);
            var unfinished=evidence.UnfinishedPhases.Count(p=>p==mode);
            var wall=samples.Length==0?0:Stopwatch.GetElapsedTime(samples.Min(s=>s.StartedTimestamp),samples.Max(s=>s.FinishedTimestamp)).TotalMilliseconds;
            Console.WriteLine($"COST_OPENING_READONLY mode={mode} first_visible_ms={first:F1} native_published_ms={ready:F1} visible={visible} mounted={mounted} prewarm={prewarm} passive_first={early} same_packet=True version_before={versionBefore} version_after={versionAfter} provider_commands_completed={samples.Length} provider_failed={failed} provider_unfinished={unfinished} provider_complete={failed==0 && unfinished==0} provider_sum_ms={samples.Sum(s=>s.Ms):F1} provider_span_ms={wall:F1} exact_tiles=True clean=True");
        }
        Console.WriteLine($"COST_OPENING_PARENT doc={document.Id} rows={parent.Positions} native_published_ms={opening.Elapsed.TotalMilliseconds:F1}");

        // The normal KP prewarm may already have loaded Materials. Do not cancel
        // or force it just to manufacture a cold measurement.
        var matBefore=State("_materialsData") as CostMaterialsData;
        var loan=Member(State("_materialsAcceptedPrewarm"),"Read") as Task;
        var prewarm=matBefore is not null?"ready":loan is not null || State("_materialsLoading") is true?"pending":"cold";
        bool pendingHidden=managed is not null&&matBefore is null&&loan is {IsCompleted:false}&&
            Grid("MaterialsPanel","MaterialsGrid") is not {IsVisible:true};
        using var cascade=new MaterialsCascadeWitness(page,()=>Grid("MaterialsPanel","MaterialsGrid"),
            ()=>Current() && State("_checkedMaterialsOpening") is not null && State("_materialsData") is null,managed is not null);
        var mv=Version("materials");
        Volatile.Write(ref phase,"materials");
        var timer=Stopwatch.StartNew();
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe() || Grid("MaterialsPanel","MaterialsGrid") is {IsVisible:true} g &&
            GridViewportOffsets.VisibleItems(g).OfType<EstimateView.MaterialsRow>().Any(r=>r.Source is not null && !r.IsSub),
            "first actual Materials viewport");
        Need(Current(),"Materials opening owner lost");
        var matFirst=timer.Elapsed.TotalMilliseconds;
        var mg=Grid("MaterialsPanel","MaterialsGrid")!;
        var mo=State("_checkedMaterialsOpening");
        var md=(CostMaterialsData?)(Member(mo,"Data")??State("_materialsData"));
        Need(md is not null,"first Materials frame has no native packet");
        var ms=mg.ItemsSource;
        var matVisible=GridViewportOffsets.VisibleItems(mg).OfType<EstimateView.MaterialsRow>().ToArray();
        var matMounted=mg.Items.Count;
        var matRows=matVisible.Where(r=>r.Source is not null && !r.IsSub && !r.IsGroup && !r.IsSystemHeader)
            .Select(r=>(r.Source,r.Name,r.Unit,r.QtyText,r.PriceText,Amount:r.PendingAmountText,Cost:r.PendingPurchaseAmount)).ToArray();
        Need(matRows.Length>0,"no visible native Materials leaf");
        Program.PumpUntil(()=>Unsafe() || State("_materialsLoading") is false &&
            State("_materialsData") is CostMaterialsData && State("_materialsRevision") is string r && r==revision,
            "authoritative Materials packet");
        var matReady=timer.Elapsed.TotalMilliseconds;
        Volatile.Write(ref phase,"between");
        var matEvidence=provider.CaptureEvidence();
        var matEnd=(CostMaterialsData)State("_materialsData")!;
        var matCursor=(SqlWriteFeedCursor)State("_scopedMaterialsCursor")!;
        Need(Current() && matCursor.IsSameCompletedCheckpoint(owner) && ReferenceEquals(md,matEnd) &&
            ReferenceEquals(ms,mg.ItemsSource) && (matBefore is null || ReferenceEquals(matBefore,matEnd)) &&
            Version("materials")<=mv+1,"Materials duplicated or replaced the exact opening packet");
        if(loan is not null)Need(loan.IsCompletedSuccessfully && ReferenceEquals(Member(Member(loan,"Result"),"Data"),matEnd),
            "Materials did not consume the existing native prewarm task");
        var matNative=matEnd.Positions.ToDictionary(p=>p.Id);
        var matRaw=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(matEnd);
        foreach(var seen in matRows)
        {
            var p=seen.Source!;
            var expected=MaterialsProjection.Position(p);
            Need(ReferenceEquals(matNative[p.Id],p) && seen.Name==p.Name && seen.Unit==p.Unit &&
                seen.QtyText==NumberText.QtyText(p.Qty) && seen.PriceText==Money.Format(p.Price) &&
                seen.Amount==Money.Format(matRaw?.Invoke(p)?.Amount??expected.Amount) &&
                seen.Cost==(expected.CostSum is decimal cost?Money.Format(cost):""),"first Materials leaf differs from exact native row");
        }
        var mt=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(matEnd.Positions),matEnd.TransportAmount,matEnd.TransportCost);
        var mp=Panel("MaterialsPanel")!;
        var marginText=Text(mp,"MatTileMarginValue");
        Need(Text(mp,"MatTileRevValue")==Money.Format(mt.Rev) &&
            Text(mp,"MatTileCostValue")== (mt.Cost==0m?"\u043d\u0435 \u0432\u043d\u0435\u0441\u0435\u043d\u0430":Money.Format(mt.Cost)) &&
            (mt.Cov==0m?marginText=="-":marginText.StartsWith(Money.Format(mt.Cov-mt.Cost),StringComparison.Ordinal) &&
                marginText.EndsWith(((mt.Cov-mt.Cost)/mt.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%",StringComparison.Ordinal)),
            "Materials totals differ from native packet");
        ReportSql("materials",matFirst,matReady,matVisible.Length,matMounted,mv,Version("materials"),prewarm,mo is not null,matEvidence);
        var criteria=cascade.Report(matEnd,mg,pendingHidden && loan is {IsCompletedSuccessfully:true});
        cascade.Dispose();
        if(managed is not null)
        {
            Need(Current()&&!page.HasUnsettledCacheWrites&&GridEditInteraction.EditingCellContent(mg) is null,
                "managed observer left a pending edit");
            // The independently run controlled WPF fixture reports typed fault,
            // cancellation and replacement observations. They are not a native
            // SQL failure or an owned managed observation; never infer that
            // this positive run witnessed them merely from a fixture PASS.
            // Single positive owner does not exercise canceled/stale replacement.
            // Keep the exact missing criterion open; the host must independently
            // prove terminal J/CT/prefix/owner/collateral and receipt absence.
            bool full=criteria.ViewportPlus4&&criteria.PortionsLe64&&criteria.SameCollection&&criteria.ExactHeaderSums&&
                criteria.SelectionRetained&&criteria.FocusRetained&&criteria.ScrollRetained&&criteria.EarlyEditFenceWitnessed&&
                (managed.TaskId!="980"||criteria.HiddenPrewarmWitnessed)&&criteria.StaleFailedOwnerWitnessed;
            return new(criteria,full);
        }

        var sv=Version("summary");
        Volatile.Write(ref phase,"summary");
        timer.Restart();
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe() || Grid("SummaryPanel","SummaryGrid") is {IsVisible:true} g &&
            GridViewportOffsets.VisibleItems(g).OfType<EstimateView.SummaryRow>().Any(r=>r.IsPositionRow && r.MemberIds.Length==1),
            "first actual Summary viewport");
        Need(Current(),"Summary opening owner lost");
        var sumFirst=timer.Elapsed.TotalMilliseconds;
        var sg=Grid("SummaryPanel","SummaryGrid")!;
        var so=State("_summaryOpening");
        var sd=(CostSummaryData?)(Member(so,"Data")??State("_costSummaryData"));
        var earlyCursor=Member(so,"Cursor") as SqlWriteFeedCursor;
        Need(sd is not null,"first Summary frame has no native packet");
        var ss=sg.ItemsSource;
        var sumVisible=GridViewportOffsets.VisibleItems(sg).OfType<EstimateView.SummaryRow>().ToArray();
        var sumMounted=sg.Items.Count;
        var sumRows=sumVisible.Where(r=>r.IsPositionRow && r.MemberIds.Length==1)
            .Select(r=>(Id:r.MemberIds[0],r.Name,r.Unit,r.QtyText,r.MCostText,r.MSellText,r.WCostText,r.WSellText,r.TotalCostText,r.TotalSellText)).ToArray();
        Need(sumRows.Length>0,"no visible native Summary leaf");
        Program.PumpUntil(()=>Unsafe() || State("_summaryLoading") is false &&
            State("_costSummaryData") is CostSummaryData && State("_summaryRevision") is string r && r==revision,
            "authoritative Summary packet");
        var sumReady=timer.Elapsed.TotalMilliseconds;
        Volatile.Write(ref phase,"after");
        var sumEvidence=provider.CaptureEvidence();
        var sumEnd=(CostSummaryData)State("_costSummaryData")!;
        var sumCursor=(SqlWriteFeedCursor)State("_scopedSummaryCursor")!;
        Need(Current() && sumCursor.IsSameCompletedCheckpoint(owner) && ReferenceEquals(State("_scopedSummaryOwner"),owner) &&
            ReferenceEquals(sd,sumEnd) && ReferenceEquals(ss,sg.ItemsSource) &&
            (earlyCursor is null || ReferenceEquals(earlyCursor,sumCursor)) && Version("summary")==sv+1,
            "Summary duplicated or replaced the exact opening packet");
        var sumNative=sumEnd.Rows.ToDictionary(p=>p.Id);
        var sumRaw=OrdinarySalePublication<CostSummaryRow>.OpeningAccessor(sumEnd);
        foreach(var seen in sumRows)
        {
            var p=sumNative[seen.Id];var raw=sumRaw?.Invoke(p)?.Amount;
            Need(seen.Name==p.Name && seen.Unit==p.Unit && seen.QtyText==NumberText.QtyText(p.Qty) &&
                seen.MCostText==Sum(p.MCost) && seen.MSellText==Sum(raw??p.MSell) &&
                seen.WCostText==Sum(p.WCost) && seen.WSellText==Sum(p.WSell) &&
                seen.TotalCostText==Sum(p.MCost+p.WCost) && seen.TotalSellText==Sum(p.WSell==0m?raw??p.MSell:p.MSell+p.WSell),
                "first Summary leaf differs from exact native row");
        }
        var amounts=CostSummaryAmounts.Calculate(sumEnd);
        var sp=Panel("SummaryPanel")!;
        (string Name,decimal Value)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
            ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
            ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
        Need(tiles.All(tile=>Text(sp,tile.Name)==Money.Format(tile.Value)),"Summary six tiles differ from native packet");
        ReportSql("summary",sumFirst,sumReady,sumVisible.Length,sumMounted,sv,Version("summary"),"cold",so is not null,sumEvidence);
        Need(Current() && !page.HasUnsettledCacheWrites,"opening diagnostic left any write");
        return new(criteria,false);
    }
}
