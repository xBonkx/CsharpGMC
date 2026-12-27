using System.Data;
using System.Diagnostics;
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

// The two independently visible Materials toolbar axes must compose while
// their actual read-only detached projection is pending. No SQL hold, writer,
// private apply method, generated table, retry, or forced projection delay.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaMaterialsViewRaceFlag="GMC_INPUT_FINALQA_MATERIALS_VIEW_RACE";
    private const string ViewRaceDatabase="GmcSmetaPilot_Test_Dot_FinalQA_ContextMaterialsViewRace_20261229A";
    private static readonly Guid ViewRaceGuid=new("619d6cca-eb21-4092-9ef9-57bef5b34a52"),ViewRaceEpoch=new("dcd15c9b-04b5-4054-937c-00e5cb65928f");
    private const string ViewRaceDeployment="f0fab21bca644bdabdf5fa9b4a00c110";
    private const string ViewRaceFixedDatabase="GmcSmetaPilot_Test_Dot_FinalQA_ContextMaterialsViewRace_20261229B";
    private static readonly Guid ViewRaceFixedGuid=new("de2b53de-da6e-4925-b1bc-209b398cdcc9"),ViewRaceFixedEpoch=new("801d11d1-2f4f-434b-b228-a0718dd10330");
    private const string ViewRaceFixedDeployment="e1eb09cb9adc4ad3bbcb61d3014a40f6";
    private const string ViewRaceGroupCaption="\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435";
    private const string ViewRaceSortCaption="\u041f\u043e \u0437\u0430\u043a\u0443\u043f\u0443 \u2014 \u0434\u043e\u0440\u043e\u0433\u0438\u0435 \u0441\u0432\u0435\u0440\u0445\u0443";
    private sealed record MaterialsViewRaceRow(bool Header,bool Group,bool Sub,long Position,long System,string Members,
        string Name,string Unit,string Qty,string Price,string Cost,string Sale,string Margin,string Number,bool Expanded);
    private sealed record MaterialsViewRaceImage(string Mode,string Sort,MaterialsViewRaceRow[] Rows,string[] Tiles)
    {
        internal int Groups=>Rows.Count(r=>r.Group);
        internal bool Same(MaterialsViewRaceImage other)=>Mode==other.Mode&&Sort==other.Sort&&
            Rows.SequenceEqual(other.Rows)&&Tiles.SequenceEqual(other.Tiles);
    }
    private sealed record MaterialsViewRaceNative(SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,long Journal,
        int Applied,int Unique,(long Id,long System,long? Parent,int? Order,long? Stage,bool? Outside)[] Positions,
        (long Id,long? Parent,int? Order,long? Stage)[] Sections);
    private static int RunFinalQaMaterialsViewRace(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaMaterialsViewRaceFlag};
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("MATERIALS_VIEW_RACE "+cause);}
        bool fixedB=Env(FinalQaMaterialsViewRaceFlag)=="2";
        string fixtureDatabase=fixedB?ViewRaceFixedDatabase:ViewRaceDatabase,fixtureDeployment=fixedB?ViewRaceFixedDeployment:ViewRaceDeployment;
        Guid fixtureGuid=fixedB?ViewRaceFixedGuid:ViewRaceGuid,fixtureEpoch=fixedB?ViewRaceFixedEpoch:ViewRaceEpoch;
        Need((Env(FinalQaMaterialsViewRaceFlag)=="1"||fixedB)&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&fixtureGuid!=Guid.Empty&&fixtureEpoch!=Guid.Empty&&fixtureDeployment.Length==32&&
            Env("GMC_COST_DEPLOYMENT")==fixtureDeployment&&Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==fixtureGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==fixtureEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==fixtureDatabase&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact fresh read-only TVINS");
        object? State(string key)=>Member(page,key);
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        int History(string key)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(key)!).Count();
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>=TimeSpan.FromSeconds(25),name);
            Need(!Unsafe()&&done(),name+" timeout/guard");
        }
        MaterialsViewRaceNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var native=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(cp.Cursor.ProtocolEpoch==fixtureEpoch&&!cp.Cursor.IsPartial&&native.Identity is
                {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                native.Identity.ProtocolEpoch==fixtureEpoch&&!native.Graph.HasOtherContract,"exact native owner");
            using var cmd=new SqlCommand("""
                SELECT p.id,p.system_id,p.parent_id,p.[order],p.stage_src,p.out_of_kp
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT id,parent_id,[order],stage_sys_src FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
                SELECT COUNT_BIG(*),COUNT(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id) FROM dbo.gmc_write_operations;
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);
            var positions=new List<(long,long,long?,int?,long?,bool?)>();
            var sections=new List<(long,long?,int?,long?)>();long journal;int applied,unique;
            using(var r=cmd.ExecuteReader())
            {
                while(r.Read())positions.Add((Convert.ToInt64(r.GetValue(0)),Convert.ToInt64(r.GetValue(1)),
                    r.IsDBNull(2)?null:Convert.ToInt64(r.GetValue(2)),r.IsDBNull(3)?null:Convert.ToInt32(r.GetValue(3)),
                    r.IsDBNull(4)?null:Convert.ToInt64(r.GetValue(4)),r.IsDBNull(5)?null:Convert.ToBoolean(r.GetValue(5))));
                Need(r.NextResult(),"native sections");
                while(r.Read())sections.Add((Convert.ToInt64(r.GetValue(0)),r.IsDBNull(1)?null:Convert.ToInt64(r.GetValue(1)),
                    r.IsDBNull(2)?null:Convert.ToInt32(r.GetValue(2)),r.IsDBNull(3)?null:Convert.ToInt64(r.GetValue(3))));
                Need(r.NextResult()&&r.Read(),"native journal");
                journal=r.GetInt64(0);applied=r.GetInt32(1);unique=r.GetInt32(2);
            }
            tx.Commit();return new(native,cp.Cursor,journal,applied,unique,positions.ToArray(),sections.ToArray());
        }
        WaitFor(Idle,"original mounted");
        var opening=Read();
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var displayed=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession");
        long[] roots=[57958,58123,57967,57173,57338,57545,58122,81191,57957];
        double[] prices=[115059,6690,2380,12391.4,1176,15704,11277,18180,115059];
        Need(doc is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum"}&&
            displayed is not null&&identity is not null&&floor is not null&&identity.Owner==displayed.Identity&&
            opening.Original.Identity==displayed.Identity&&identity.Nonce==nonce&&session is Guid sid&&sid!=Guid.Empty&&
            ReferenceEquals(floor,State("_scopedIdentityCursor"))&&floor.IsSameCompletedCheckpoint(opening.Cursor)&&
            opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&SqlLinkedFinancialGraph.Same(displayed.Graph,opening.Original.Graph)&&
            opening.Positions.Length==1248&&opening.Sections.Length==90&&History("_scopedUndo")==0&&History("_scopedRedo")==0&&
            roots.Select((id,i)=>opening.Original.Graph.Cells[new(SqlWriteEntity.Position,id,"price")].MatchesNative(prices[i])).All(v=>v),
            "fresh native original and complete parent");
        ClaimChaos(document,0); // unique fresh target; do not replay this observation
        var matTab=(RadioButton)page.FindName("MaterialsModeTab");
        Need(matTab.IsEnabled&&matTab.IsVisible,"actual Materials tab");
        matTab.IsChecked=true;
        WaitFor(()=>Idle()&&Equals(State("_visibleEstimateMode"),"materials")&&State("_materialsData") is CostMaterialsData,"actual Materials mounted");
        page.UpdateLayout();
        var panel=(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var data=(CostMaterialsData)State("_materialsData")!;
        var costCursor=State("_scopedMaterialsCursor") as SqlWriteFeedCursor;
        var revision=page.ServerRevision;
        var visit=State("_materialsFeedVisit");
        var slot=(GridSearchRequestSlot)State("_materialsViewProjection")!;
        Button ButtonNamed(string name)=>(Button)panel.FindName(name);
        string Mode()=>(string)State("_materialsMode")!;
        string Sort()=>(string)State("_materialsSort")!;
        bool Current()=>!Unsafe()&&!page.HasUnsettledCacheWrites&&Equals(State("_visibleEstimateMode"),"materials")&&
            ReferenceEquals(floor,State("_scopedCursor"))&&ReferenceEquals(costCursor,State("_scopedMaterialsCursor"))&&
            ReferenceEquals(data,State("_materialsData"))&&Equals(visit,State("_materialsFeedVisit"))&&
            Equals(session,State("_scopedSession"))&&page.ServerRevision==revision&&Equals(State("_materialsRevision"),revision)&&
            grid.IsVisible&&History("_scopedUndo")==0&&History("_scopedRedo")==0;
        Need(costCursor is {IsPartial:false}&&costCursor.IsCompletedContinuationOf(floor!)&&Current()&&Idle()&&
            Mode()=="kp"&&Sort()=="kp"&&((TextBox)panel.FindName("MaterialsSearch")).Text==""&&
            ((ToggleButton)panel.FindName("MaterialsNoCostToggle")).IsChecked!=true&&((ToggleButton)panel.FindName("MaterialsNoPriceToggle")).IsChecked!=true,
            "ordinary unfiltered current Materials owner");
        var group=ButtonNamed("MaterialsGroupingButton");var sort=ButtonNamed("MaterialsSortingButton");var reset=ButtonNamed("MaterialsResetViewButton");
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        ContextMenu Open(Button owner)
        {
            Need(Current()&&owner.IsLoaded&&owner.IsVisible&&owner.IsEnabled,"actual visible toolbar owner "+owner.Name);
            owner.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
                .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,owner));
        }
        void Pick(Button owner,string caption,Action? immediatelyBefore=null)
        {
            var menu=Open(owner);
            try
            {
                var item=menu.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,caption));
                Need(menu.IsOpen&&menu.Items.Contains(item)&&owner.IsEnabled&&Current(),"exact actual toolbar choice");
                int routed=0;item.Click+=(_,_)=>routed++;
                immediatelyBefore?.Invoke(); // no dispatcher pump before the same actual routed callback
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Need(routed==1&&Current(),"one routed menu click under same owner");
            }
            finally{menu.IsOpen=false;}
        }
        MaterialsViewRaceImage Image()
        {
            Need(Current()&&Idle()&&!slot.IsPending&&(!fixedB||State("_requestedMaterialsView") is null),"settled actual Materials view and retired desired request");
            var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Select(r=>new MaterialsViewRaceRow(
                r.IsSystemHeader,r.IsGroup,r.IsSub,r.PositionId,r.SystemId,string.Join('|',r.MemberIds),
                r.Name,r.Unit,r.PreviewQtyText,r.PriceRaw,r.PendingCostText,r.PendingSaleText,r.PendingMarginText,r.Num,r.IsDisplayedExpanded)).ToArray();
            string Tile(string name)=>((TextBlock)panel.FindName(name)).Text;
            return new(Mode(),Sort(),rows,[Tile("MatTileRevValue"),Tile("MatTileCostValue"),Tile("MatTileMarginValue"),
                (State("MatTileTransValue") as TextBlock)?.Text??""]);
        }
        void Settle(string phase)=>WaitFor(()=>Current()&&Idle()&&!slot.IsPending,phase);
        void Reset()
        {
            if(Mode()=="kp"&&Sort()=="kp")return;
            Need(Current()&&reset.IsLoaded&&reset.IsVisible&&reset.IsEnabled,"actual reset visible");
            reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle("reset");
            Need(Mode()=="kp"&&Sort()=="kp","reset published both axes");
        }
        var original=Image();
        Need(original.Rows.Length>100&&original.Mode=="kp"&&original.Sort=="kp","native ordinary starting rows");
        // Settled user-visible control, not a reconstruction of application sorting.
        Pick(group,ViewRaceGroupCaption);Settle("settled control group");var grouped=Image();
        Need(grouped.Mode=="same"&&grouped.Sort=="kp"&&grouped.Groups>original.Groups,"real duplicate grouping positive");
        Pick(sort,ViewRaceSortCaption);Settle("settled control sort");var expected=Image();
        Need(expected.Mode=="same"&&expected.Sort=="cost_down"&&expected.Groups==grouped.Groups&&
            expected.Tiles.SequenceEqual(grouped.Tiles)&&expected.Tiles.SequenceEqual(original.Tiles)&&
            !expected.Rows.Select(r=>(r.Header,r.Group,r.Position,r.System,r.Members)).SequenceEqual(grouped.Rows.Select(r=>(r.Header,r.Group,r.Position,r.System,r.Members))),
            "distinct real group AND sorting control");
        Console.WriteLine($"MATERIALS_VIEW_RACE_CONTROL rows={expected.Rows.Length} groups={expected.Groups} mode={expected.Mode} sort={expected.Sort} display_reordered=True tiles_exact=True");
        Reset();Need(Image().Same(original),"original restored after settled control");

        // Only the fixed candidate observes the actual current request's
        // immutable desired pair (no invocation of its private predicate).
        bool Desired(string mode,string order)=>State("_requestedMaterialsView") is {} requested&&
            Member(requested,"Options") is {} options&&Equals(Member(options,"Mode"),mode)&&Equals(Member(options,"Sort"),order);
        (bool Overlap,bool Exact) Rapid(bool groupingFirst)
        {
            string phase=groupingFirst?"group_then_sort":"sort_then_group";
            Need(Current()&&Idle()&&!slot.IsPending&&Mode()=="kp"&&Sort()=="kp","rapid start exact");
            bool firstPending=false,pendingAtSecond=false,secondRequestChanged=false,firstDesiredExact=false,secondDesiredExact=false;
            object? firstRequest=null;
            var first=groupingFirst?group:sort;
            var second=groupingFirst?sort:group;
            long origin=Stopwatch.GetTimestamp();
            double firstReturn=0,secondStart=0;
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                Pick(first,groupingFirst?ViewRaceGroupCaption:ViewRaceSortCaption);
                firstRequest=Member(slot,"_current");
                firstPending=slot.IsPending&&firstRequest is GridSearchRequestSlot.Request {IsCurrent:true}&&Mode()=="kp"&&Sort()=="kp";
                firstDesiredExact=!fixedB||!firstPending||Desired(groupingFirst?"same":"kp",groupingFirst?"kp":"cost_down");
                firstReturn=Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
            }));
            // One ordinary Input turn. Higher priority worker completion may
            // naturally win; in that case report non-overlap, not a reproduced bug.
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                Need(Current(),"same native owner before next genuine click");
                Pick(second,groupingFirst?ViewRaceSortCaption:ViewRaceGroupCaption,()=>
                {
                    pendingAtSecond=firstPending&&slot.IsPending&&ReferenceEquals(firstRequest,Member(slot,"_current"))&&
                        firstRequest is GridSearchRequestSlot.Request {IsCurrent:true}&&Mode()=="kp"&&Sort()=="kp";
                    secondStart=Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
                });
                secondRequestChanged=!ReferenceEquals(firstRequest,Member(slot,"_current"));
                secondDesiredExact=!fixedB||!pendingAtSecond||
                    (slot.IsPending?Desired("same","cost_down"):Mode()=="same"&&Sort()=="cost_down");
            }));
            Settle("latest real view "+phase);
            var final=Image();
            bool exact=final.Same(expected)&&firstDesiredExact&&secondDesiredExact;
            bool secondApplied=groupingFirst?final.Sort=="cost_down":final.Mode=="same";
            bool firstLost=groupingFirst?final.Mode!="same":final.Sort!="cost_down";
            Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEW_RACE_RESULT {phase} first_pending={firstPending} actual_overlap={pendingAtSecond} second_request_changed={secondRequestChanged} first_desired_exact={firstDesiredExact} second_desired_exact={secondDesiredExact} first_return_ms={firstReturn:F2} second_click_ms={secondStart:F2} mode={final.Mode} sort={final.Sort} rows={final.Rows.Length} groups={final.Groups} second_applied={secondApplied} first_lost={firstLost} exact_control={exact} tiles_exact={final.Tiles.SequenceEqual(expected.Tiles)} no_artificial_hold=True"));
            Reset();Need(Image().Same(original),"original restored after "+phase);
            return(pendingAtSecond,exact);
        }
        var forward=Rapid(true);
        var reverse=Rapid(false);
        var terminal=Read();
        bool native=terminal.Journal==0&&terminal.Applied==0&&terminal.Unique==0&&
            terminal.Cursor.IsSameCompletedCheckpoint(opening.Cursor)&&SqlLinkedFinancialGraph.Same(opening.Original.Graph,terminal.Original.Graph)&&
            terminal.Positions.SequenceEqual(opening.Positions)&&terminal.Sections.SequenceEqual(opening.Sections)&&Current()&&Idle()&&Image().Same(original);
        bool exercised=fixedB?forward.Overlap&&reverse.Overlap:forward.Overlap||reverse.Overlap;
        bool pass=exercised&&forward.Exact&&reverse.Exact&&native;
        Console.WriteLine($"MATERIALS_VIEW_RACE_TERMINAL fixed_mode={fixedB} forward_overlap={forward.Overlap} forward_exact={forward.Exact} reverse_overlap={reverse.Overlap} reverse_exact={reverse.Exact} native_graph_and_order_exact={native} journal={terminal.Journal} exercised={exercised} pass={pass} no_replay=True");
        return pass?0:1; // no overlap is not a regression PASS
    }
}
