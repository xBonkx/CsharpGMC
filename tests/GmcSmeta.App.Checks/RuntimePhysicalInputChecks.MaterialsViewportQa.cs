using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A read-only native Materials viewport reproduction of Chaos 29122026 slots 36-38.
// The original strict VisibleCell oracle is used unchanged; extra geometry is diagnostic only.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaMaterialsViewportFlag="GMC_INPUT_FINALQA_MATERIALS_VIEWPORT";
    private const string MaterialsViewportDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextViewport_20261229A";
    private static readonly Guid MaterialsViewportGuid=new("62979c87-903d-4b23-a68f-0bd512874ec3");
    private static readonly Guid MaterialsViewportEpoch=new("1c65b1df-ec53-4a78-ab9c-2de3328ccdd1");
    private const string MaterialsViewportDeployment="a08584e0edc84955afde74af3a7dda1e";
    private static readonly long[] MaterialsViewportIds=[81210,57487,57465];

    private static int RunFinalQaMaterialsViewport(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaMaterialsViewportFlag};
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("MATERIALS_VIEWPORT "+why);}
        Need(Env(FinalQaMaterialsViewportFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==MaterialsViewportDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==MaterialsViewportGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==MaterialsViewportEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==MaterialsViewportDb&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_fresh_read_only_fixture");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true||page.HasCellRecovery;
        int History(string key)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(key)!).Count();
        (SqlFinancialGraphOriginal Native,SqlWriteFeedCursor Cursor,long Journal,int Positions,int Systems) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var native=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(cp.Cursor.ProtocolEpoch==MaterialsViewportEpoch&&!cp.Cursor.IsPartial&&native.Identity is
                {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                native.Identity.ProtocolEpoch==MaterialsViewportEpoch&&!native.Graph.HasOtherContract,"exact_native_owner");
            using var cmd=new SqlCommand("""
                SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                       (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc),
                       (SELECT COUNT(*) FROM dbo.systems WHERE contract_id=@doc);
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);
            long j;int p,s;
            using(var r=cmd.ExecuteReader()){Need(r.Read(),"native_count");j=r.GetInt64(0);p=r.GetInt32(1);s=r.GetInt32(2);}
            // The original native roots are pinned separately from the WPF rows.
            var expected=new[]{
                (Id:81210L,System:32642L,Order:9,SystemOrder:84,Proc:4649L,Supplier:9L,Qty:2d,Sale:1995d,Plan:700d),
                (Id:57487L,System:32603L,Order:1,SystemOrder:45,Proc:4411L,Supplier:1L,Qty:1d,Sale:7736d,Plan:4632.4399999999996d),
                (Id:57465L,System:32633L,Order:1,SystemOrder:75,Proc:4389L,Supplier:1L,Qty:1d,Sale:7736d,Plan:4632.4399999999996d)};
            bool Value(long id,string field,object? value)=>native.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var scalar)&&scalar.MatchesNative(value);
            Need(expected.All(e=>Value(e.Id,"system_id",e.System)&&Value(e.Id,"qty",e.Qty)&&Value(e.Id,"price",e.Sale)&&
                Value(e.Id,"purchase_price",e.Plan)&&Value(e.Id,"unit","\u0448\u0442")&&Value(e.Id,"formulas","{}")&&
                Value(e.Id,"work_price",null)&&Value(e.Id,"work_cost",1300d)&&Value(e.Id,"work_sell",null)&&
                Value(e.Id,"parent_id",null)&&Value(e.Id,"stage_src",null)&&Value(e.Id,"out_of_kp",false)),"exact_native_root_fields");
            using(var side=new SqlCommand("""
                SELECT p.id,p.[order],sy.[order],p.area_manual,pr.id,pr.supplier_id,pr.cost_price,ci.[key],
                    (SELECT COUNT_BIG(*) FROM dbo.positions ch WHERE ch.parent_id=p.id),p.name,p.unit
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                LEFT JOIN dbo.procurement pr ON pr.position_id=p.id LEFT JOIN dbo.catalog_items ci ON ci.id=p.catalog_item_id
                WHERE sy.contract_id=@doc AND p.id IN (81210,57487,57465)
                ORDER BY p.id,pr.id;
                """,conn,tx))
            {
                side.Parameters.AddWithValue("@doc",document);
                using var r=side.ExecuteReader();int n=0;
                foreach(var e in expected.OrderBy(e=>e.Id))
                {
                    Need(r.Read()&&Convert.ToInt64(r.GetValue(0))==e.Id&&Convert.ToInt32(r.GetValue(1))==e.Order&&
                        Convert.ToInt32(r.GetValue(2))==e.SystemOrder&&r.IsDBNull(3)&&Convert.ToInt64(r.GetValue(4))==e.Proc&&
                        Convert.ToInt64(r.GetValue(5))==e.Supplier&&r.IsDBNull(6)&&!r.IsDBNull(7)&&r.GetInt64(8)==0&&
                        r.GetString(7)==Catalog.Key(r.GetString(9),r.GetString(10)),"exact_native_procurement_order_catalog");
                    n++;
                }
                Need(n==3&&!r.Read(),"exact_native_leaf_membership");
            }
            tx.Commit();return (native,cp.Cursor,j,p,s);
        }
        Program.PumpUntil(()=>Idle()||Unsafe(),"read-only Materials owner");
        Need(!Unsafe()&&Idle(),"settled_initial_owner");
        var opening=Read();
        var raw=ReadNative(connection,nonce,document,MaterialsViewportIds,includeNotes:true,includeCatalog:true);
        var proc=ClickCommitProcurement(connection,nonce,document,MaterialsViewportIds);
        bool Label(long id,long catalog,string sha)=>raw.TryGetValue((id,"name"),out var value)&&value is string name&&
            !EstimateStatistics.IsWorkName(name)&&raw.TryGetValue((id,"catalog_item_id"),out var cat)&&cat is not null&&
            Convert.ToInt64(cat,CultureInfo.InvariantCulture)==catalog&&
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Unicode.GetBytes(name)))==sha;
        Need(opening is {Journal:0,Positions:1248,Systems:90}&&raw.Count==27&&proc.Length==3&&
            Label(81210,1783,"C2035D9D35DBA31392D445BD9FFC16EA0D8B6BE3AF9936EBD1D4719F0542B70A")&&
            Label(57487,45009,"C07609F2B433090146BE8306BEF2902945C6E7CCFCDAFB562F7100B697A419CE")&&
            Label(57465,45009,"C07609F2B433090146BE8306BEF2902945C6E7CCFCDAFB562F7100B697A419CE")&&
            History("_scopedUndo")==0&&History("_scopedRedo")==0,"pristine_exact_native_leaf_inputs");
        Need(page.FindName("MaterialsModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual_materials_tab");
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle()&&Equals(State("_visibleEstimateMode"),"materials")&&State("_materialsData") is CostMaterialsData,"actual Materials mount");
        Need(!Unsafe()&&Idle(),"settled_materials_owner");
        page.UpdateLayout();
        var grid=(DataGrid)((FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child).FindName("MaterialsGrid");
        var source=grid.ItemsSource;var data=State("_materialsData");var floor=State("_scopedCursor");var tabCursor=State("_scopedMaterialsCursor");
        var session=State("_scopedSession");var revision=page.ServerRevision;
        var viewer=GridViewportOffsets.FindScrollViewer(grid);var viewport=GridViewportOffsets.FindViewport(viewer);
        var window=Window.GetWindow(page);
        Need(window is {Width:1500,Height:900}&&grid.IsLoaded&&grid.IsVisible&&viewer is not null&&viewport is not null&&
            floor is SqlWriteFeedCursor parent&&parent.IsSameCompletedCheckpoint(opening.Cursor)&&
            tabCursor is SqlWriteFeedCursor tab&&tab.IsSameCompletedCheckpoint(parent),"normal_mounted_viewport_checkpoint");
        string? Field(DataGridColumn c)=>RuntimeInputBurstChecks.NativeField("Materials",string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)
            ??RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"");
        bool Owner(object item,DataGridColumn column)=>!Unsafe()&&Idle()&&Equals(State("_visibleEstimateMode"),"materials")&&
            page.ServerRevision==revision&&Equals(State("_scopedSession"),session)&&ReferenceEquals(State("_scopedCursor"),floor)&&
            ReferenceEquals(State("_scopedMaterialsCursor"),tabCursor)&&ReferenceEquals(State("_materialsData"),data)&&
            ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(GridViewportOffsets.FindScrollViewer(grid),viewer)&&
            ReferenceEquals(GridViewportOffsets.FindViewport(viewer),viewport)&&GridSelectionScope.IsCurrentRow(grid,item)&&
            grid.Columns.Any(c=>ReferenceEquals(c,column))&&!GridEditInteraction.HasPendingEdit(grid);
        var targets=new[]{(Id:81210L,Field:"qty"),(Id:57487L,Field:"name"),(Id:57465L,Field:"price")};
        var prepared=targets.Select(t=>(t.Id,t.Field,Item:grid.Items.Cast<object>().Single(r=>PhysicalId(r)==t.Id),
            Column:grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&Field(c)==t.Field))).ToArray();
        Need(prepared.All(t=>Owner(t.Item,t.Column)),"all_three_exact_mounted_targets");
        ClaimChaos(document,57487); // exact new GUID/epoch/document, one diagnostic attempt
        Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEWPORT_START J=0 window={window!.ActualWidth:F2}x{window.ActualHeight:F2} grid={grid.ActualWidth:F2}x{grid.ActualHeight:F2} rows={grid.Items.Count} frozen={grid.FrozenColumnCount} row_virtual={grid.EnableRowVirtualization} col_virtual={grid.EnableColumnVirtualization} unit={VirtualizingPanel.GetScrollUnit(grid)} mode={VirtualizingPanel.GetVirtualizationMode(grid)}"));
        bool allImmediate=true,owners=true,allSelectionClean=true;
        foreach(var target in prepared)
        {
            var requested=Stopwatch.GetTimestamp();
            // The same ordinary Input dispatcher turn as the physical chaos loop.
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                double queueMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                var item=target.Item;var col=target.Column;
                if(!Owner(item,col)){owners=false;Console.WriteLine($"MATERIALS_VIEWPORT_RETIRED row={target.Id} field={target.Field}");return;}
                var initial=Probe("initial",item,col);
                int layoutEvents=0,scrollEvents=0,loadedRows=0,unloadedRows=0;
                void Layout(object? _,EventArgs __)=>layoutEvents++;
                void Scroll(object _,ScrollChangedEventArgs __)=>scrollEvents++;
                void LoadedRow(object? _,DataGridRowEventArgs __)=>loadedRows++;
                void UnloadedRow(object? _,DataGridRowEventArgs __)=>unloadedRows++;
                grid.LayoutUpdated+=Layout;viewer!.ScrollChanged+=Scroll;grid.LoadingRow+=LoadedRow;grid.UnloadingRow+=UnloadedRow;
                try
                {
                    int fits=0,visibleItems=0;double fitMs=0,visibleMs=0;
                    void Observe(string phase,double ms){if(phase=="document_viewport_fit"){fits++;fitMs+=ms;}else if(phase=="viewport_visible_items"){visibleItems++;visibleMs+=ms;}}
                    double nativeMs,explicitMs;
                    string nativeRow;
                    using(GridEditInteraction.ObserveInputPhases(grid,Observe))
                    {
                        var clock=Stopwatch.StartNew();
                        grid.ScrollIntoView(item,col);nativeMs=clock.Elapsed.TotalMilliseconds;
                        // Passive row-generator observation only; do not realize anything here.
                        nativeRow=grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow r?
                            $"{ReferenceEquals(r.Item,item)}/{r.Template is not null}/{r.IsMeasureValid}/{r.IsArrangeValid}":"absent";
                        clock.Restart();grid.UpdateLayout();explicitMs=clock.Elapsed.TotalMilliseconds;
                    }
                    var immediate=Probe("immediate",item,col);
                    allImmediate&=immediate is not null;owners&=Owner(item,col);
                    Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEWPORT_SCROLL row={target.Id} field={target.Field} initial={initial is not null} queue_ms={queueMs:F2} native_ms={nativeMs:F2} explicit_layout_ms={explicitMs:F2} native_row_ref_template_measure_arrange={nativeRow} layout_events={layoutEvents} scroll_events={scrollEvents} loading_rows={loadedRows} unloading_rows={unloadedRows} fit_count={fits} fit_ms={fitMs:F2} visible_frame_count={visibleItems} visible_frame_ms={visibleMs:F2} owner={Owner(item,col)} instant={immediate is not null}"));
                    DataGridCell? visible=immediate;
                    if(immediate is null&&Owner(item,col))
                    {
                        // Observe the next real Render/Loaded/Background turn exactly once.
                        // No second ScrollIntoView, UpdateLayout, selection or timing credit.
                        bool render=false,loaded=false,background=false,timedOut=false;
                        var frame=new DispatcherFrame();var dispatcher=grid.Dispatcher;
                        var renderOp=dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>render=true));
                        var loadedOp=dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>loaded=true));
                        var endOp=dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{background=true;frame.Continue=false;}));
                        var timeout=new DispatcherTimer(DispatcherPriority.Send,dispatcher){Interval=TimeSpan.FromSeconds(1)};
                        timeout.Tick+=(_,_)=>{timedOut=true;frame.Continue=false;};
                        fits=0;fitMs=0;visibleItems=0;visibleMs=0;layoutEvents=0;scrollEvents=0;loadedRows=0;unloadedRows=0;
                        var deferred=Stopwatch.StartNew();timeout.Start();
                        try{using(GridEditInteraction.ObserveInputPhases(grid,Observe))Dispatcher.PushFrame(frame);}
                        finally
                        {
                            timeout.Stop();
                            foreach(var operation in new[]{renderOp,loadedOp,endOp})if(operation.Status==DispatcherOperationStatus.Pending)operation.Abort();
                        }
                        owners&=Owner(item,col);
                        if(Owner(item,col))visible=Probe("deferred",item,col);
                        Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEWPORT_DEFERRED row={target.Id} field={target.Field} elapsed_ms={deferred.Elapsed.TotalMilliseconds:F2} render_priority={render} loaded_priority={loaded} background={background} timeout={timedOut} owner={Owner(item,col)} layout_events={layoutEvents} scroll_events={scrollEvents} loading_rows={loadedRows} unloading_rows={unloadedRows} fit_count={fits} fit_ms={fitMs:F2} visible_frame_count={visibleItems} visible_frame_ms={visibleMs:F2} late_visible={visible is not null} instant_credit=False no_second_scroll=True"));
                    }
                    if(visible is not null&&Owner(item,col))
                    {
                        GridEditingChecks.Click(visible,1); // real selection ONLY; no typed key, BeginEdit or writer.
                        bool clean=ReferenceEquals(grid.CurrentCell.Item,item)&&ReferenceEquals(grid.CurrentCell.Column,col)&&
                            visible.IsKeyboardFocusWithin&&!visible.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null&&Owner(item,col);
                        allSelectionClean&=clean;
                        Console.WriteLine($"MATERIALS_VIEWPORT_CLICK row={target.Id} field={target.Field} clean={clean} late={immediate is null}");
                    }
                    else{allSelectionClean=false;Console.WriteLine($"MATERIALS_VIEWPORT_CLICK row={target.Id} field={target.Field} skipped=true inaccessible_or_retired=True");}
                    if(!Owner(item,col))owners=false;
                }
                finally{grid.LayoutUpdated-=Layout;viewer!.ScrollChanged-=Scroll;grid.LoadingRow-=LoadedRow;grid.UnloadingRow-=UnloadedRow;}
            }));
            if(!owners)break;
        }
        var final=Read();var finalRaw=ReadNative(connection,nonce,document,MaterialsViewportIds,includeNotes:true,includeCatalog:true);
        bool nativeExact=final is {Journal:0,Positions:1248,Systems:90}&&final.Cursor.IsSameCompletedCheckpoint(opening.Cursor)&&
            SqlLinkedFinancialGraph.Same(opening.Native.Graph,final.Native.Graph)&&raw.Count==finalRaw.Count&&
            raw.All(p=>finalRaw.TryGetValue(p.Key,out var value)&&SqlWriteValue.From(p.Value).MatchesNative(value))&&
            SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,MaterialsViewportIds))&&
            History("_scopedUndo")==0&&History("_scopedRedo")==0&&!Unsafe()&&Idle();
        Console.WriteLine($"MATERIALS_VIEWPORT_TERMINAL all_immediate={allImmediate} owners={owners} selection_clean={allSelectionClean} native_exact={nativeExact} journal={final.Journal} no_input_or_write=True no_replay=True");
        return allImmediate&&owners&&allSelectionClean&&nativeExact?0:1;

        DataGridCell? Probe(string phase,object item,DataGridColumn col)
        {
            // Record the exact unchanged oracle's conjuncts. Never use our
            // diagnostic geometry as an alternate click/admission authority.
            var result=ScopedEnterHarness.VisibleCell(grid,item,col);
            var row=grid.ItemContainerGenerator.ContainerFromItem(item) as DataGridRow;
            bool rowRef=row is not null&&ReferenceEquals(row.Item,item),rowVisible=row?.IsVisible==true;
            bool rowIntersection=rowRef&&viewport is not null&&GridViewportOffsets.RowY(row!,viewport,requireIntersection:true) is not null;
            var content=rowRef?col.GetCellContent(item):null;
            bool contentVisible=content is {IsVisible:true,ActualWidth:>0,ActualHeight:>0};
            bool contentAncestor=content is not null&&viewport?.IsAncestorOf(content)==true;
            var cell=ViewportOwningCell(content);
            bool cellVisible=cell?.IsVisible==true,cellColumn=ReferenceEquals(cell?.Column,col),cellContext=ReferenceEquals(cell?.DataContext,item);
            bool cellRow=cell is not null&&row?.IsAncestorOf(cell)==true;
            Rect area=Rect.Empty,clipped=Rect.Empty;DataGridCell? hit=null;
            bool finite=false,intersects=false;
            if(content is not null&&viewport is not null&&contentAncestor)
            {
                area=content.TransformToAncestor(viewport).TransformBounds(new Rect(content.RenderSize));
                finite=double.IsFinite(area.X)&&double.IsFinite(area.Y);
                if(finite)
                {
                    clipped=area;clipped.Intersect(new Rect(viewport.RenderSize));
                    intersects=!clipped.IsEmpty&&clipped.Width>0&&clipped.Height>0;
                    if(intersects)hit=ViewportOwningCell(viewport.InputHitTest(new Point(clipped.X+clipped.Width/2,clipped.Y+clipped.Height/2)) as DependencyObject);
                }
            }
            bool hitSame=cell is not null&&ReferenceEquals(hit,cell);
            string first=!grid.IsVisible?"grid_hidden":col.Visibility!=Visibility.Visible?"column_hidden":!rowRef?"row_missing_or_recycled":
                !rowVisible?"row_hidden":viewport is null?"viewport_missing":!rowIntersection?"row_outside":!contentVisible?"content_missing_hidden_or_empty":
                !contentAncestor?"content_not_in_viewport":!cellVisible?"cell_missing_or_hidden":!cellColumn?"cell_column_retired":!cellContext?"cell_context_retired":
                !cellRow?"cell_not_in_row":!finite?"nonfinite_geometry":!intersects?"content_clipped":!hitSame?"center_hit_other":"none";
            Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEWPORT_GUARDS phase={phase} row={PhysicalId(item)} field={Field(col)} actual={result is not null} first_failed={first} owner={Owner(item,col)} grid_visible={grid.IsVisible} column_visible={col.Visibility==Visibility.Visible} generator={grid.ItemContainerGenerator.Status} row_ref={rowRef} row_visible={rowVisible} row_intersection={rowIntersection} row_measure={row?.IsMeasureValid} row_arrange={row?.IsArrangeValid} row_height={row?.ActualHeight:F2} content_visible_size={contentVisible} content_ancestor={contentAncestor} cell_visible={cellVisible} cell_column={cellColumn} cell_context={cellContext} cell_row={cellRow} finite={finite} clipped={intersects} hit_same={hitSame} hit_row={(hit?.DataContext is {} h?PhysicalId(h):0)} hit_field={(hit is null?"-":Field(hit.Column))} area={area.ToString(CultureInfo.InvariantCulture)} intersection={clipped.ToString(CultureInfo.InvariantCulture)} h_offset={viewer?.HorizontalOffset:F2} v_offset={viewer?.VerticalOffset:F2} viewport_w={viewer?.ViewportWidth:F2} viewport_h={viewer?.ViewportHeight:F2} extent_w={viewer?.ExtentWidth:F2} extent_h={viewer?.ExtentHeight:F2} column_mode={col.Width.UnitType} column_actual={col.ActualWidth:F2} column_min={col.MinWidth:F2} display_index={col.DisplayIndex}"));
            return result;
        }
    }

    private static DataGridCell? ViewportOwningCell(DependencyObject? node)
    {
        for(;node is not null;node=node switch
        {
            Visual v=>VisualTreeHelper.GetParent(v),
            FrameworkContentElement c=>c.Parent,
            ContentElement c=>ContentOperations.GetParent(c),
            _=>null
        })
        {
            if(node is DataGridCell cell)return cell;
            if(node is DataGridRow or DataGrid)return null;
        }
        return null;
    }
}
