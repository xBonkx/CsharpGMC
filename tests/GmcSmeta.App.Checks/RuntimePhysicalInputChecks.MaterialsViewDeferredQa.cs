using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A single actual ordinary Materials sale, then two real view-menu choices
// while that exact native root's accepted burst still owns readback. No DB
// lock, forced ACK, delayed worker, extra writer, or replay.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaMaterialsViewDeferredFlag="GMC_INPUT_FINALQA_MATERIALS_VIEW_DEFERRED";
    private const string ViewDeferredDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextMaterialsViewDeferred_20261229A";
    private static readonly Guid ViewDeferredGuid=new("76e29300-3691-4fcb-bd2d-666b153ab7b0"),ViewDeferredEpoch=new("94f4b619-20d3-4491-a0eb-888c8dca1cfa");
    private const string ViewDeferredDeployment="6b412ca54ae84d5b9b142a584f1567d2";
    private const long ViewDeferredRoot=57339;
    private const double ViewDeferredOld=152d,ViewDeferredNew=153.25d;

    private static int RunFinalQaMaterialsViewDeferred(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",
            "GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaMaterialsViewDeferredFlag};
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("MATERIALS_VIEW_DEFERRED "+cause);}
        Need(Env(FinalQaMaterialsViewDeferredFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&ViewDeferredGuid!=Guid.Empty&&ViewDeferredEpoch!=Guid.Empty&&ViewDeferredDeployment.Length==32&&
            Env("GMC_COST_DEPLOYMENT")==ViewDeferredDeployment&&Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==ViewDeferredGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==ViewDeferredEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==ViewDeferredDb&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact fresh native fixture");
        object? State(string key)=>Member(page,key);
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true||
            State("_scopedQueue") is ContractCellSaveQueue {Blocked:true}||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(key)!).ToArray();
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>=TimeSpan.FromSeconds(25),name);
            Need(!Unsafe()&&done(),name+" timeout/guard");
        }
        var target=new SqlWriteTarget(SqlWriteEntity.Position,ViewDeferredRoot,"price");
        long[] ids=[ViewDeferredRoot];
        MaterialsViewRaceNative Read()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var native=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(cp.Cursor.ProtocolEpoch==ViewDeferredEpoch&&!cp.Cursor.IsPartial&&native.Identity is
                {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                native.Identity.ProtocolEpoch==ViewDeferredEpoch&&!native.Graph.HasOtherContract,"exact native owner");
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
        var raw=ReadNative(connection,nonce,document,ids,includeCatalog:true,includeNotes:true);
        object? Original(string field)=>raw[(ViewDeferredRoot,field)];
        var proc=ClickCommitProcurement(connection,nonce,document,ids);
        var parentFloor=State("_scopedCursor") as SqlWriteFeedCursor;
        var parentOriginal=Member(State("_scopedEstimateFinancial")!,"Original") as SqlFinancialGraphOriginal;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        var owner=State("_estimate") as EstimateDocument;
        string originalConnection=State("_sqlConnectionString") as string??"";
        long[] nine=[57958,58123,57967,57173,57338,57545,58122,81191,57957];
        double[] prices=[115059,6690,2380,12391.4,1176,15704,11277,18180,115059];
        var nativeRow=opening.Positions.Single(p=>p.Id==ViewDeferredRoot);
        Need(owner is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum"}&&
            parentFloor is {IsPartial:false}&&parentFloor.IsSameCompletedCheckpoint(opening.Cursor)&&
            parentOriginal is not null&&SqlLinkedFinancialGraph.Same(parentOriginal.Graph,opening.Original.Graph)&&
            opening.Journal==0&&opening.Applied==0&&opening.Unique==0&&opening.Positions.Length==1248&&opening.Sections.Length==90&&
            nativeRow.System==32564&&nativeRow.Parent is null&&nativeRow.Order==1&&nativeRow.Stage is null&&nativeRow.Outside==false&&
            nine.Select((id,i)=>opening.Original.Graph.Cells[new(SqlWriteEntity.Position,id,"price")].MatchesNative(prices[i])).All(v=>v)&&
            session!=Guid.Empty&&State("_scopedReadNonce") as string==nonce&&originalConnection.Length!=0&&
            History().Length==0&&History("_scopedRedo").Length==0&&
            SqlWriteValue.From(ViewDeferredOld).MatchesNative(Original("price"))&&SqlWriteValue.From(2d).MatchesNative(Original("qty"))&&
            SqlWriteValue.From(52d).MatchesNative(Original("purchase_price"))&&Equals(Original("formulas"),"{}")&&
            Convert.ToInt64(Original("catalog_item_id"),CultureInfo.InvariantCulture)==226&&Equals(Original("unit"),"\u0448\u0442")&&
            proc.Length==1,"exact native independent sale opening");
        var matTab=(RadioButton)page.FindName("MaterialsModeTab");
        Need(matTab.IsEnabled&&matTab.IsVisible,"actual Materials tab");
        matTab.IsChecked=true;
        WaitFor(()=>Idle()&&Equals(State("_visibleEstimateMode"),"materials")&&State("_materialsData") is CostMaterialsData,"actual Materials opened");
        page.UpdateLayout();
        var panel=(EstimateMaterialsPanel)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var slot=(GridSearchRequestSlot)State("_materialsViewProjection")!;
        var materialBasis=State("_scopedMaterialsFinancial");
        var materialOriginal=materialBasis is null?null:Member(materialBasis,"Original") as SqlFinancialGraphOriginal;
        var nativeRoots=materialBasis is null?null:Member(materialBasis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var data=State("_materialsData");
        bool SameVisit()=>!Unsafe()&&Equals(State("_visibleEstimateMode"),"materials")&&grid.IsVisible&&Equals(State("_scopedSession"),session)&&
            Equals(State("_scopedReadNonce"),nonce)&&Equals(State("_sqlConnectionString"),originalConnection)&&
            State("_estimate") is EstimateDocument {ContractId:20066,Locked:false}&& (State("_scopedCursor") is null||
                State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} cursor&&cursor.ProtocolEpoch==ViewDeferredEpoch);
        bool SettledOwner()=>SameVisit()&&Idle()&&!slot.IsPending&&State("_deferredMaterialsView") is null&&
            State("_requestedMaterialsView") is null&&State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} ownerCursor&&
            State("_scopedMaterialsCursor") is SqlWriteFeedCursor {IsPartial:false} costCursor&&costCursor.IsCompletedContinuationOf(ownerCursor)&&
            ReferenceEquals(costCursor,State("_materialsFeedBasis"))&&State("_materialsFeedObserved") is SqlWriteFeedCursor observed&&
            observed.IsCompletedContinuationOf(costCursor)&&Equals(State("_materialsRevision"),page.ServerRevision);
        string Mode()=>(string)State("_materialsMode")!;
        string Sort()=>(string)State("_materialsSort")!;
        Button ButtonNamed(string name)=>(Button)panel.FindName(name);
        var group=ButtonNamed("MaterialsGroupingButton");var sort=ButtonNamed("MaterialsSortingButton");var reset=ButtonNamed("MaterialsResetViewButton");
        Need(SettledOwner()&&ReferenceEquals(parentFloor,State("_scopedCursor"))&&ReferenceEquals(owner,State("_estimate"))&&
            materialOriginal is not null&&materialOriginal.Identity==opening.Original.Identity&&nativeRoots is not null&&nativeRoots.CanReserve(materialOriginal,ViewDeferredRoot,"price")&&
            nativeRoots.Operands.TryGetValue(ViewDeferredRoot,out var operand)&&operand.ProcurementId==4290&&operand.Fact.Value is null&&
            operand.Sale.Price.MatchesNative(ViewDeferredOld)&&operand.Plan.Price.MatchesNative(52d)&&
            operand.Quantity is {} qty&&qty.MatchesNative(2d)&&Mode()=="kp"&&Sort()=="kp"&&
            ((TextBox)panel.FindName("MaterialsSearch")).Text==""&&State("_acceptedCellTab") is null&&State("_scopedCellBurst") is null,
            "exact mounted ordinary Materials sale capability");
        MaterialsViewRaceImage Image()
        {
            Need(SettledOwner(),"settled actual view");
            var rows=grid.Items.OfType<EstimateView.MaterialsRow>().Select(r=>new MaterialsViewRaceRow(
                r.IsSystemHeader,r.IsGroup,r.IsSub,r.PositionId,r.SystemId,string.Join('|',r.MemberIds),
                r.Name,r.Unit,r.PreviewQtyText,r.PriceRaw,r.PendingCostText,r.PendingSaleText,r.PendingMarginText,r.Num,r.IsDisplayedExpanded)).ToArray();
            string Tile(string name)=>((TextBlock)panel.FindName(name)).Text;
            return new(Mode(),Sort(),rows,[Tile("MatTileRevValue"),Tile("MatTileCostValue"),Tile("MatTileMarginValue"),
                (State("MatTileTransValue") as TextBlock)?.Text??""]);
        }
        var original=Image();
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        bool Pick(Button ownerButton,string caption,Func<bool> before)
        {
            Need(SameVisit()&&ownerButton.IsLoaded&&ownerButton.IsVisible&&ownerButton.IsEnabled,"actual visible toolbar owner");
            ownerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
                .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,ownerButton));
            try
            {
                var item=menu.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,caption));
                if(!before())return false; // no late gesture credited to a retired owner
                int routed=0;item.Click+=(_,_)=>routed++;
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Need(routed==1&&SameVisit(),"one real routed menu action");
                return true;
            }
            finally{menu.IsOpen=false;}
        }
        void Settle(string name)=>WaitFor(SettledOwner,name);
        void Reset()
        {
            if(Mode()=="kp"&&Sort()=="kp")return;
            Need(SettledOwner()&&reset.IsLoaded&&reset.IsVisible&&reset.IsEnabled,"actual reset visible");
            reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle("reset");
            Need(Mode()=="kp"&&Sort()=="kp","reset published both axes");
        }
        var row=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==ViewDeferredRoot&&!r.IsGroup&&!r.IsSub);
        Need(row is {HasChildren:false,Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null,NativeProcurementId:4290}}&&
            row.SystemId==32564&&MatchesText("price",Displayed(row,"price"),"152"),"exact mounted leaf and original sale");
        string? Field(DataGridColumn c)=>RuntimeInputBurstChecks.NativeField("Materials",
            string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath) ??
            RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"");
        var col=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&Field(c)=="price");
        if(ScopedEnterHarness.VisibleCell(grid,row,col) is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();}
        Need(SettledOwner()&&ReferenceEquals(data,State("_materialsData"))&&ScopedEnterHarness.VisibleCell(grid,row,col) is not null,"actual visible initial price cell");
        ClaimChaos(document,0); // unique fresh target, before first possible native mutation
        var sample=new Sample(new Slot(1,"price",ViewDeferredRoot,true)){Input="153.25",NativeBefore=Original("price")};
        object? burst=null;
        bool gesture=Gesture(grid,row,col,sample,requireVisible:true,enterStarting:()=>{});
        burst=State("_scopedCellBurst");

        (bool Pending,bool BeforeAck,bool Accepted) OwnPending()
        {
            if(!SameVisit()||burst is null||!ReferenceEquals(burst,State("_scopedCellBurst"))||
                !ReferenceEquals(Member(burst,"Document"),owner)||!ReferenceEquals(Member(burst,"Cursor"),parentFloor)||
                !ReferenceEquals(Member(burst,"FinancialRootBasis"),materialBasis)||!Equals(Member(burst,"Nonce"),nonce)||
                !Equals(Member(burst,"Connection"),originalConnection))return default;
            var reservations=(Member(burst,"FinancialReservations") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
            if(reservations is not [var ticket]||!Equals(Member(ticket,"Position"),ViewDeferredRoot)||!Equals(Member(ticket,"Field"),"price")||
                Member(ticket,"Change") is not SqlWriteChange c||c.Target!=target||
                !c.Expected.MatchesNative(ViewDeferredOld)||!c.Desired.MatchesNative(ViewDeferredNew))return default;
            var accepted=(Member(burst,"Accepted") as System.Collections.IEnumerable)?.Cast<object>().ToArray()??[];
            if(accepted.Length>1)return default;
            var entry=accepted.SingleOrDefault();
            bool acceptedExact=entry is not null&&Equals(Member(entry,"Id"),ViewDeferredRoot)&&Equals(Member(entry,"Field"),"price")&&
                Member(entry,"Command") is SqlWritePreparedCommand command&&command.Intent.Changes.Count(x=>x.Target==target&&
                    x.Expected.MatchesNative(ViewDeferredOld)&&x.Desired.MatchesNative(ViewDeferredNew))==1;
            if(entry is not null&&!acceptedExact)return default;
            bool pending=page.HasUnsettledCacheWrites||State("_scopedWritePending") is true||State("_saveAwaitingReadback") is true;
            bool preAck=pending&&acceptedExact&&Member(entry!,"Completion") is Task {IsCompleted:false}&&Member(entry!,"ConfirmedReceipt") is null;
            return(pending,preAck,acceptedExact);
        }
        bool DeferredExact(object? choice,string mode,string order)=>choice is not null&&ReferenceEquals(choice,State("_deferredMaterialsView"))&&
            Equals(Member(choice,"Mode"),mode)&&Equals(Member(choice,"Sort"),order)&&Equals(Member(choice,"Contract"),20066)&&
            Equals(Member(choice,"ObjectId"),10016)&&Equals(Member(choice,"Nonce"),nonce)&&Equals(Member(choice,"Connection"),originalConnection)&&
            Equals(Member(choice,"Session"),session)&&Equals(Member(choice,"Epoch"),ViewDeferredEpoch);
        var initial=OwnPending();
        Console.WriteLine(FormattableString.Invariant($"MATERIALS_VIEW_DEFERRED_INPUT committed={gesture} enter_ms={sample.EnterMs:F2} exact_pending={initial.Pending} before_ack={initial.BeforeAck} accepted={initial.Accepted}"));
        object? firstChoice=null;bool firstClicked=false,secondClicked=false,firstDesired=false,secondDesired=false,firstOverlap=false,secondOverlap=false;
        if(gesture&&initial.Pending)
        {
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                if(!OwnPending().Pending)return;
                firstClicked=Pick(group,ViewRaceGroupCaption,()=>
                {
                    var p=OwnPending();firstOverlap=p.Pending;
                    Console.WriteLine($"MATERIALS_VIEW_DEFERRED_PRIOR phase=group pending={p.Pending} before_ack={p.BeforeAck} accepted={p.Accepted}");
                    return p.Pending;
                });
                firstChoice=State("_deferredMaterialsView");firstDesired=firstClicked&&DeferredExact(firstChoice,"same","kp");
            }));
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                if(!firstDesired||!OwnPending().Pending||!DeferredExact(firstChoice,"same","kp"))return;
                secondClicked=Pick(sort,ViewRaceSortCaption,()=>
                {
                    var p=OwnPending();secondOverlap=p.Pending&&DeferredExact(firstChoice,"same","kp");
                    Console.WriteLine($"MATERIALS_VIEW_DEFERRED_PRIOR phase=sort pending={p.Pending} before_ack={p.BeforeAck} accepted={p.Accepted} first_choice_exact={secondOverlap}");
                    return secondOverlap;
                });
                var chosen=State("_deferredMaterialsView");
                secondDesired=secondClicked&&!ReferenceEquals(chosen,firstChoice)&&DeferredExact(chosen,"same","cost_down");
            }));
        }
        bool exercised=firstClicked&&firstOverlap&&firstDesired&&secondClicked&&secondOverlap;
        Console.WriteLine($"MATERIALS_VIEW_DEFERRED_CHOICES first_clicked={firstClicked} first_pending={firstOverlap} first_desired_exact={firstDesired} second_clicked={secondClicked} second_pending={secondOverlap} second_desired_exact={secondDesired} exercised={exercised}");
        Settle("one exact native sale settlement and deferred view");
        var forward=History();
        Need(forward.Length is >=0 and <=1&&History("_scopedRedo").Length==0,"one exact native forward history or none");
        void VerifyStep((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,double before,double after)
        {
            Need(!step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
                step.Result.Receipt!.Changes.Count(c=>c.Target==target&&c.Before.MatchesNative(before)&&c.After.MatchesNative(after))==1,
                "exact own native price receipt");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
            tx.Commit();
        }
        bool VerifyNative(bool changed,int count)
        {
            var current=Read();
            var present=ReadNative(connection,nonce,document,ids,includeCatalog:true,includeNotes:true);
            bool sameRaw=raw.Count==present.Count&&raw.All(p=>present.TryGetValue(p.Key,out var value)&&
                SqlWriteValue.From(p.Key==(ViewDeferredRoot,"price")&&changed?ViewDeferredNew:p.Value).MatchesNative(value));
            bool sameGraph=current.Original.Graph.OwnerId==opening.Original.Graph.OwnerId&&
                current.Original.Graph.Cells.Count==opening.Original.Graph.Cells.Count&&opening.Original.Graph.Cells.All(p=>
                    current.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Key==target&&changed?SqlWriteValue.From(ViewDeferredNew):p.Value));
            return current.Journal==count&&current.Applied==count&&current.Unique==count&&
                current.Positions.SequenceEqual(opening.Positions)&&current.Sections.SequenceEqual(opening.Sections)&&sameRaw&&sameGraph&&
                SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,ids))&&SettledOwner()&&
                State("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(current.Cursor);
        }
        if(forward.Length==0)
        {
            Need(VerifyNative(false,0),"exact refused/no-write native original");
            Console.WriteLine("MATERIALS_VIEW_DEFERRED_TERMINAL forward=False exercised=False restored=True journal=0 no_replay=True");
            return 1;
        }
        VerifyStep(forward[0],ViewDeferredOld,ViewDeferredNew);
        Need(VerifyNative(true,1),"exact sole own forward native graph");
        var actual=Image();
        bool combined=actual.Mode=="same"&&actual.Sort=="cost_down"&&actual.Groups>0;
        // An independent, settled control on the NEW native price, outside
        // the overlap, checks the actual view rather than just the mode fields.
        Reset();
        var saved=grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==ViewDeferredRoot&&!r.IsGroup&&!r.IsSub);
        Need(MatchesText("price",Displayed(saved,"price"),"153.25"),"own native sale visible after reset");
        Need(Pick(group,ViewRaceGroupCaption,SettledOwner),"settled group control");Settle("settled group control");
        Need(Pick(sort,ViewRaceSortCaption,SettledOwner),"settled sort control");Settle("settled sort control");
        var expected=Image();
        bool viewExact=combined&&actual.Same(expected);
        Console.WriteLine($"MATERIALS_VIEW_DEFERRED_FORWARD combined={combined} exact_control={viewExact} rows={actual.Rows.Length} groups={actual.Groups} journal=1 native_exact=True");
        Need(page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own Undo enabled");
        ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(()=>SettledOwner()&&History().Length==0&&History("_scopedRedo").Length==1,"one own native inverse");
        VerifyStep(History("_scopedRedo")[0],ViewDeferredNew,ViewDeferredOld);
        Need(VerifyNative(false,2),"full native inverse exact");
        Reset();
        bool restored=Image().Same(original)&&VerifyNative(false,2);
        Console.WriteLine($"MATERIALS_VIEW_DEFERRED_TERMINAL forward={gesture} exercised={exercised} first_desired_exact={firstDesired} second_desired_exact={secondDesired} view_exact={viewExact} own_inverse=True full_original_restored={restored} journal=2 no_replay=True");
        return gesture&&exercised&&secondDesired&&viewExact&&restored?0:1;
    }
}
