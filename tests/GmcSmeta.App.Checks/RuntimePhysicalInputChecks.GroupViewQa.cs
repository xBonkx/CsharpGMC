using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native mounted ordinary KP presentation audit. No clipboard access, no
// SQL writer, no persisted sort, no synthetic rows/estimate or fake owner.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaViewFlag="GMC_INPUT_FINALQA_GROUP_VIEW";
    private const string ViewDatabase="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid ViewGuid=new("63ACE9F4-FBC5-4A15-8ADE-62D47C3DEF41");
    private static readonly Guid ViewEpoch=new("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const string ViewDeployment="f760f0006bf9444e812ea1c1b722ccd9";

    private static int RunFinalQaGroupView(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaViewFlag};
        void Need(bool condition,string why)
        {
            if(!condition)throw new InvalidOperationException("FINALQA_GROUP_VIEW "+why);
        }
        // Alternate mode accepts only the caller's explicit verified fresh-copy manifest.
        // RuntimeInputBurstChecks already verifies the local server and database GUID
        // with SqlRuntimeInstallTarget before mounting; match the same identity here.
        bool fresh=Env(FinalQaViewFlag)=="2";
        var builder=new SqlConnectionStringBuilder(connection);
        string viewDatabase=ViewDatabase,viewDeployment=ViewDeployment;
        Guid viewGuid=ViewGuid,viewEpoch=ViewEpoch;
        if(fresh)
        {
            var manifest=Env("GMC_TWIN_GROUP_MANIFEST").Split('|');
            Need(manifest.Length==5&&manifest[0].StartsWith("GmcSmetaPilot_TxMeasure_20261228",StringComparison.Ordinal)&&
                manifest[1]==builder.DataSource&&manifest[3].Length==32,"explicit_fresh_Twin_manifest");
            if(!Guid.TryParse(manifest[2],out viewGuid)||viewGuid==Guid.Empty||
               !Guid.TryParse(manifest[4],out viewEpoch)||viewEpoch==Guid.Empty)
                throw new InvalidOperationException("FINALQA_GROUP_VIEW invalid fresh manifest GUID/epoch");
            viewDatabase=manifest[0];viewDeployment=manifest[3];
        }
        Need((Env(FinalQaViewFlag)=="1"||fresh)&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==viewDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==viewGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==viewEpoch&&
            builder.InitialCatalog==viewDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_read_only_disposable_fixture");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        int History()=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State("_scopedUndo")!).Count();
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>=TimeSpan.FromSeconds(25),name);
            Need(!Unsafe()&&done(),name+" timeout/guard");
        }
        (SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,
            (long Id,long System,long? Parent,int? Order,long? Stage,bool? Outside)[] Positions,
            (long Id,long? Parent,int? Order,long? Stage)[] Sections) Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var original=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==viewEpoch&&!checkpoint.Cursor.IsPartial&&
                original.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                original.Identity.ProtocolEpoch==viewEpoch&&!original.Graph.HasOtherContract,"exact_native_view_owner");
            using var cmd=new SqlCommand("""
                SELECT p.id,p.system_id,p.parent_id,p.[order],p.stage_src,p.out_of_kp
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT id,parent_id,[order],stage_sys_src FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
                SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id)
                FROM dbo.gmc_write_operations;
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);
            var positions=new List<(long,long,long?,int?,long?,bool?)>();
            var sections=new List<(long,long?,int?,long?)>();long journal,applied;int unique;
            using(var r=cmd.ExecuteReader())
            {
                while(r.Read())positions.Add((Convert.ToInt64(r.GetValue(0)),Convert.ToInt64(r.GetValue(1)),
                    r.IsDBNull(2)?null:Convert.ToInt64(r.GetValue(2)),r.IsDBNull(3)?null:Convert.ToInt32(r.GetValue(3)),
                    r.IsDBNull(4)?null:Convert.ToInt64(r.GetValue(4)),r.IsDBNull(5)?null:Convert.ToBoolean(r.GetValue(5))));
                Need(r.NextResult(),"native_sections");
                while(r.Read())sections.Add((Convert.ToInt64(r.GetValue(0)),r.IsDBNull(1)?null:Convert.ToInt64(r.GetValue(1)),
                    r.IsDBNull(2)?null:Convert.ToInt32(r.GetValue(2)),r.IsDBNull(3)?null:Convert.ToInt64(r.GetValue(3))));
                Need(r.NextResult()&&r.Read(),"native_journal");
                journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);
            }
            tx.Commit();return (original,checkpoint.Cursor,journal,applied,unique,positions.ToArray(),sections.ToArray());
        }
        WaitFor(Idle,"original_mounted");
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var opening=Read();
        var positions=opening.Positions;var sections=opening.Sections;
        long[] pinnedRoots=[57958,58123,57967,57173,57338,57545,58122,81191,57957];
        double[] pinnedPrices=[115059,6690,2380,12391.4,1176,15704,11277,18180,115059];
        Need(pinnedRoots.Select((id,i)=>opening.Original.Graph.Cells[new(SqlWriteEntity.Position,id,"price")].MatchesNative(pinnedPrices[i])).All(v=>v),"original_user_TVINS_prices_not_consumed_copy");
        Need(doc is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum"}&&
            original is not null&&identity is not null&&floor is not null&&identity.Owner==original.Identity&&
            opening.Original.Identity==original.Identity&&identity.Nonce==nonce&&
            ReferenceEquals(floor,State("_scopedIdentityCursor"))&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&SqlLinkedFinancialGraph.Same(original.Graph,opening.Original.Graph)&&
            positions.Length==1248&&sections.Length==90&&History()==0&&Equals(State("_visibleEstimateMode"),"estimate"),"fresh_exact_TVINS_owner");
        Need(doc!.NativePositionOrders is {} nativePos&&positions.All(p=>nativePos.TryGetValue((int)p.Id,out var n)&&
            n.SystemId==p.System&&n.ParentId==p.Parent&&n.Order==p.Order&&n.StageSource==p.Stage&&n.Outside==p.Outside)&&
            nativePos.Count==positions.Length,"published_native_position_order");
        Need(doc.NativeSectionOrders is {} nativeSections&&nativeSections.Count==sections.Length&&
            sections.All(s=>nativeSections.TryGetValue((int)s.Id,out var order)&&order==s.Order),"published_native_section_order");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var search=(TextBox)page.FindName("EstimateSearch");
        Button Tool(string name)=>(Button)page.FindName(name);
        EditableEstimateRow[] Visible()=>grid.Items.OfType<EditableEstimateRow>().ToArray();
        bool RealRoot(EditableEstimateRow r)=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&r.Source.ParentPositionId is null;
        static (bool System,int Id) Key(EstimateRow r)=>(r.IsSystem,r.Id);
        var originalRows=doc.Rows.ToArray();
        var fullOrder=originalRows.Select(Key).ToArray();
        var roots=originalRows.Where(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp).ToArray();
        var allRealRoots=originalRows.Where(r=>!r.IsSystem&&!r.IsSub).ToArray();
        var allComponents=originalRows.Where(r=>r.IsSub).ToArray();
        var expected=roots.GroupBy(r=>EstimateGroups.Key(r.Name,r.Unit),StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        var rootById=roots.ToDictionary(r=>r.Id);
        var duplicateGroups=expected.Values.Count(v=>v.Length>1);
        Need(roots.Length>100&&duplicateGroups>0&&search.Text.Length==0,"actual_group_and_plain_view_candidate");
        bool Current()=>!Unsafe()&&Equals(State("_visibleEstimateMode"),"estimate")&&ReferenceEquals(doc,State("_estimate"))&&
            ReferenceEquals(floor,State("_scopedCursor"))&&History()==0&&!page.HasUnsettledCacheWrites;
        void Click(Button b)
        {
            Need(b.IsLoaded&&b.IsVisible&&b.IsEnabled,"actual_enabled_button_"+b.Name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        IEnumerable<T> Popup<T>() where T:DependencyObject=>PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<T>(s.RootVisual));
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        ContextMenu Open(Button owner)
        {
            Click(owner);
            return Popup<ContextMenu>().Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,owner));
        }
        void Pick(ContextMenu menu,MenuItem item)
        {
            try
            {
                Need(menu.IsOpen&&item.IsEnabled&&menu.Items.Contains(item),"actual_menu_item");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            finally{menu.IsOpen=false;}
            page.UpdateLayout();
            Need(Current(),"same_owner_after_menu");
        }
        // The checkable items are the fixed, user-visible choices in the
        // actual menu. Never invoke the separate persistent color-order item.
        MenuItem[] Modes(ContextMenu m)=>m.Items.OfType<MenuItem>().Where(i=>i.IsEnabled&&i.IsCheckable).ToArray();
        MenuItem[] Commands(ContextMenu m)=>m.Items.OfType<MenuItem>().Where(i=>i.IsEnabled&&!i.IsCheckable).ToArray();
        void Group(int index,string mode)
        {
            var m=Open(Tool("GroupButton"));
            var choices=Modes(m);
            Need(choices.Length>=4&&index is >=0 and <4,"group_menu_visible_choices");
            Pick(m,choices[index]);
            Need(Equals(State("_temporaryGroupMode"),mode),"group_mode_"+mode);
        }
        void GroupAction(int index)
        {
            var m=Open(Tool("GroupButton"));var commands=Commands(m);
            Need(commands.Length>=3&&index is >=0 and <3,"group_menu_visible_actions");
            Pick(m,commands[index]);
        }
        void Sort(int index,string mode)
        {
            var m=Open(Tool("SortButton"));
            var choices=Modes(m);
            Need(choices.Length>=7&&index is >=0 and <7,"sort_menu_visible_choices");
            Pick(m,choices[index]);
            Need(Equals(State("_temporarySort"),mode),"sort_mode_"+mode);
        }
        void Partition(bool withTypes,bool expanded)
        {
            var rows=Visible();
            var groups=rows.Where(r=>r.IsGroup).ToArray();
            Need(groups.Length==duplicateGroups&&groups.All(r=>r.Id<0&&r.IsVirtual&&r.GroupMemberIds.All(id=>id>0))&&
                groups.Select(r=>r.GroupKey).Distinct(StringComparer.Ordinal).Count()==duplicateGroups,"virtual_group_keys");
            var coverage=new List<long>();
            foreach(var row in groups)
            {
                Need(expected.TryGetValue(row.GroupKey,out var members)&&members.Length>1&&
                    row.GroupMemberIds.Order().SequenceEqual(members.Select(r=>(long)r.Id).Order())&&
                    row.Source.Qty==members.Sum(r=>r.Qty)&&row.Source.Amount==members.Sum(r=>r.Amount)&&
                    row.GroupHasNoPrice==members.Any(r=>r.HasNoPrice),"group_exact_members_and_sums");
                coverage.AddRange(row.GroupMemberIds);
            }
            foreach(var row in rows.Where(RealRoot))
            {
                Need(rootById.TryGetValue(row.Id,out var native)&&ReferenceEquals(row.Source,native),"display_retains_native_row");
                if(expected[EstimateGroups.Key(native.Name,native.Unit)].Length==1)coverage.Add(row.Id);
            }
            Need(coverage.Order().SequenceEqual(roots.Select(r=>(long)r.Id).Order()),"complete_exact_member_partition");
            var actualReal=rows.Where(RealRoot).Select(r=>r.Id).Order();
            Need(actualReal.SequenceEqual((expanded?roots:expected.Values.Where(x=>x.Length==1).SelectMany(x=>x)).Select(r=>r.Id).Order()),"exact_collapsed_or_expanded_real_roots");
            var headers=rows.Where(r=>r.IsTypeHeader).ToArray();
            var types=roots.GroupBy(r=>EstimateGroups.TypeOf(r.Name),StringComparer.Ordinal)
                .ToDictionary(g=>g.Key,g=>g.Sum(r=>r.Amount),StringComparer.Ordinal);
            Need(withTypes?headers.Length==types.Count&&headers.All(r=>r.Id<0&&r.IsVirtual&&types.TryGetValue(r.TypeKey,out var amount)&&r.Source.Amount==amount):headers.Length==0,
                "type_header_exact_sums");
        }
        Need(Current(),"current_before_group_menu");
        var clock=Stopwatch.StartNew();GroupAction(2);
        Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder),"expand_all_exact_document_order");
        Console.WriteLine($"FINALQA_GROUP_OPEN rows={originalRows.Length} roots={roots.Length} duplicate_groups={duplicateGroups} components={allComponents.Length} expand_ms={clock.Elapsed.TotalMilliseconds:F2}");
        clock.Restart();Group(1,EstimateGroups.Same);Partition(false,false);
        Console.WriteLine($"FINALQA_GROUP_SAME ms={clock.Elapsed.TotalMilliseconds:F2} groups={duplicateGroups} amount_exact=true");
        clock.Restart();GroupAction(2);Partition(false,true);
        Console.WriteLine($"FINALQA_GROUP_EXPANDED ms={clock.Elapsed.TotalMilliseconds:F2}");
        GroupAction(1);Partition(false,false);
        Need(!Visible().Any(r=>r.IsSub),"collapse_components");
        clock.Restart();Group(2,EstimateGroups.Type);Partition(true,false);
        Console.WriteLine($"FINALQA_GROUP_TYPE ms={clock.Elapsed.TotalMilliseconds:F2} headers={Visible().Count(r=>r.IsTypeHeader)}");
        GroupAction(2);Partition(true,true);
        // Flat list operates on all physical positions. Compare native
        // root price/order separately and retain every component with its parent.
        Group(3,"list");
        Need(Visible().All(r=>!r.IsSystem&&!r.IsVirtual)&&
            Visible().Select(r=>r.Id).SequenceEqual(originalRows.Where(r=>!r.IsSystem).Select(r=>r.Id)),"flat_document_order");
        var price=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible);
        clock.Restart();Sort(4,EstimateViewProjection.ByPrice);
        var desc=Visible().Where(RealRoot).Select(r=>r.Id).ToArray();
        var expectedDesc=allRealRoots.OrderByDescending(r=>r.Price).ThenBy(r=>r.SortKey).Select(r=>r.Id);
        Need(desc.SequenceEqual(expectedDesc)&&price.SortDirection==System.ComponentModel.ListSortDirection.Descending,"exact_numeric_descending_not_string");
        Console.WriteLine($"FINALQA_GROUP_SORT_PRICE ms={clock.Elapsed.TotalMilliseconds:F2} roots={desc.Length}");
        // Existing DataGrid's physical column handler, via its mounted actual
        // ColumnHeader.OnClick route (not a synthetic OnSorting event).
        grid.UpdateLayout();
        var header=Walk<DataGridColumnHeader>(grid).Single(h=>ReferenceEquals(h.Column,price));
        var onClick=typeof(DataGridColumnHeader).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!;
        // Descending header click resets, next click asc, preserving real rows.
        onClick.Invoke(header,null);page.UpdateLayout();
        Need(Equals(State("_temporarySort"),EstimateViewProjection.DocumentOrder),"header_reset_after_descending");
        clock.Restart();onClick.Invoke(header,null);page.UpdateLayout();
        Need(Visible().Where(RealRoot).Select(r=>r.Id).SequenceEqual(allRealRoots.OrderBy(r=>r.Price).ThenBy(r=>r.SortKey).Select(r=>r.Id))&&
            price.SortDirection==System.ComponentModel.ListSortDirection.Ascending,"exact_numeric_ascending_not_string");
        Console.WriteLine($"FINALQA_GROUP_HEADER_ASC ms={clock.Elapsed.TotalMilliseconds:F2}");
        // Reset returns presentation to full ordinary order (not a SQL command).
        Click(Tool("ResetViewButton"));page.UpdateLayout();
        Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder)&&Tool("ResetViewButton").Visibility==Visibility.Collapsed,
            "reset_full_exact_position_and_section_order");
        var noPrice=allRealRoots.Where(r=>r.HasNoPrice).Select(r=>r.Id).Order().ToArray();
        if(noPrice.Length>0)
        {
            clock.Restart();Click(Tool("NoPriceFilterButton"));page.UpdateLayout();
            Need(Visible().Where(RealRoot).Select(r=>r.Id).Order().SequenceEqual(noPrice)&&
                Equals(State("_noPriceTemporaryView"),true),"no_price_exact_native_roots");
            Console.WriteLine($"FINALQA_GROUP_NO_PRICE ms={clock.Elapsed.TotalMilliseconds:F2} root_count={noPrice.Length}");
            Click(Tool("ResetViewButton"));page.UpdateLayout();
            Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder),"no_price_reset_exact_order");
        }
        else
        {
            Need(Tool("NoPriceFilterButton").Visibility==Visibility.Collapsed,"no_missing_price_button_not_applicable");
            Console.WriteLine("FINALQA_GROUP_NO_PRICE not_applicable_no_native_missing_roots");
        }
        if(fresh)
        {
            // Search via the real TextChanged/timer/request slot, never call the filter handler.
            var query=allRealRoots.First(r=>!string.IsNullOrWhiteSpace(r.Name)).Name;
            var expectedSearch=new EstimateSearchIndex(originalRows).Match(query).Select(Key).ToArray();
            Need(expectedSearch.Length>0&&expectedSearch.Length<fullOrder.Length,"actual_selective_search_candidate");
            clock.Restart();search.Text=query;
            WaitFor(()=>State("_searchPending") is false&&Idle(),"real_estimate_search");
            Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(expectedSearch)&&Current(),"search_exact_native_hierarchy");
            Console.WriteLine($"FINALQA_GROUP_SEARCH ms={clock.Elapsed.TotalMilliseconds:F2} rows={expectedSearch.Length}");
            search.Text="__TWIN_QA_78a018b9_NO_MATCH__";
            WaitFor(()=>State("_searchPending") is false&&Idle(),"real_empty_search");
            Need(Visible().Length==0&&Current(),"search_no_match_exact");
            search.Text="";
            WaitFor(()=>State("_searchPending") is false&&Idle(),"real_clear_search");
            Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder)&&Current(),"search_clear_preserves_order");

            // The profile is isolated by RuntimeInputBurstChecks. Use the actual
            // MenuItem.OnClick path so WPF toggles IsChecked before the handler.
            Need(EstimateUiSettings.CheckProfileDirectory is not null,"private_column_profile_required");
            var columns=Open(Tool("EstimateColumnsButton"));
            var optional=columns.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,TableColumnMenu.Title(price)));
            var clickMenu=typeof(MenuItem).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var originalVisibility=price.Visibility;
            int invoked=0;
            // MenuItem.OnClick changes its checkbox and queues the real Click
            // after rendering. UpdateLayout alone is not a dispatcher pump.
            // Observe that public routed event, after the production handler.
            optional.Click+=(_,_)=>invoked++;
            void ToggleColumn(Visibility desired,string phase)
            {
                int target=invoked+1;
                Need(columns.IsOpen&&optional.IsEnabled&&optional.IsCheckable,"actual_column_menu_open_"+phase);
                clickMenu.Invoke(optional,null);
                Console.WriteLine($"FINALQA_GROUP_COLUMN_CLICK phase={phase} immediate_events={invoked} checked={optional.IsChecked} visibility={price.Visibility}");
                WaitFor(()=>invoked==target,"actual_column_click_dispatched_"+phase);
                page.UpdateLayout();
                Console.WriteLine($"FINALQA_GROUP_COLUMN_ACK phase={phase} events={invoked} checked={optional.IsChecked} visibility={price.Visibility} current={Current()} can_change={TableColumnMenu.CanChange(grid)}");
                Need(optional.IsChecked==(desired==Visibility.Visible)&&price.Visibility==desired&&Current(),"actual_optional_column_"+phase);
            }
            try
            {
                Need(originalVisibility==Visibility.Visible&&optional.IsChecked,"price_visible_at_menu_open");
                ToggleColumn(Visibility.Collapsed,"hidden");
                ToggleColumn(originalVisibility,"restored");
                Need(columns.Items.OfType<MenuItem>().Any(item=>item.IsCheckable&&!item.IsEnabled),"protected_columns_visible_in_menu");
            }
            finally{columns.IsOpen=false;}
            Console.WriteLine("FINALQA_GROUP_COLUMNS real_toggle_restore=true protected_columns=true");
        }
        var stale=Open(Tool("GroupButton"));
        var staleType=Modes(stale)[2];
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        WaitFor(()=>Equals(State("_visibleEstimateMode"),"materials")&&((FrameworkElement)page.FindName("MaterialsPanel")).IsVisible,"materials_tab");
        try{staleType.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}finally{stale.IsOpen=false;}
        Need(Equals(State("_temporaryGroupMode"),EstimateViewProjection.DocumentOrder),"stale_popup_after_tab_does_not_apply");
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        WaitFor(()=>Equals(State("_visibleEstimateMode"),"estimate")&&Idle()&&State("_scopedCursor") is SqlWriteFeedCursor now&&floor!.IsSameCompletedCheckpoint(now)&&State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal currentIdentity&&currentIdentity.Owner==identity!.Owner&&History()==0,"return_original_estimate");
        Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder)&&doc.Totals==((EstimateDocument)State("_estimate")!).Totals,
            "final_exact_order_and_totals");
        if(fresh)
        {
            foreach(var tab in new[]{("MaterialsModeTab","materials","MaterialsPanel"),
                ("SummaryModeTab","summary","SummaryPanel"),("TotalsModeTab","totals","TotalsPanel")})
            {
                clock.Restart();((RadioButton)page.FindName(tab.Item1)).IsChecked=true;
                WaitFor(()=>Equals(State("_visibleEstimateMode"),tab.Item2)&&
                    page.FindName(tab.Item3) is FrameworkElement {IsVisible:true}&&Idle(),"actual_tab_"+tab.Item2);
                Need(State("_scopedCursor") is SqlWriteFeedCursor observed&&floor!.IsSameCompletedCheckpoint(observed)&&History()==0,"tab_exact_owner_"+tab.Item2);
                Console.WriteLine($"FINALQA_GROUP_TAB mode={tab.Item2} ms={clock.Elapsed.TotalMilliseconds:F2}");
            }
            ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
            WaitFor(()=>Equals(State("_visibleEstimateMode"),"estimate")&&Idle()&&State("_scopedCursor") is SqlWriteFeedCursor current&&floor!.IsSameCompletedCheckpoint(current),"actual_return_to_estimate");
            Need(Visible().Select(r=>Key(r.Source)).SequenceEqual(fullOrder)&&History()==0,"all_tabs_return_full_native_order");
        }
        var final=Read();
        bool nativeSame=final.Journal==0&&final.Applied==0&&final.Unique==0&&final.Cursor.IsSameCompletedCheckpoint(opening.Cursor)&&
            SqlLinkedFinancialGraph.Same(final.Original.Graph,opening.Original.Graph)&&positions.SequenceEqual(final.Positions)&&sections.SequenceEqual(final.Sections)&&
            !GridEditInteraction.HasPendingEdit(grid)&&History()==0;
        Console.WriteLine($"FINALQA_GROUP_TERMINAL stale_popup_refused=true native_order_graph_unchanged={nativeSame} journal={final.Journal} writes=0");
        return nativeSame?0:1;
    }
}
