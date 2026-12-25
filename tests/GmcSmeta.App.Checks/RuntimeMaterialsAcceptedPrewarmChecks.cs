using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real completed or still-running hidden native read, actual pending
// routed quantity, first visible Materials loan. Dispatcher priority is
// test orchestration only.
internal static class RuntimeMaterialsAcceptedPrewarmChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairH_20261225",Deployment="55322ef524514b8da7967e7ca7d01530";
    private static readonly Guid DatabaseGuid=Guid.Parse("6e97a58e-b1b1-4c9d-baa8-d21c1f905c11"),Epoch=Guid.Parse("f96bc048-09f9-4a1c-8889-a37e31835620");
    private const int Document=30072,A=71133,B=71134;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("ACCEPTED_PREWARM: "+why);}
    private static bool Same(object? before,object? after)=>SqlWriteValue.From(before).MatchesNative(after);
    private static Dictionary<(long,string),object?> ReadNative(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT p.id,p.qty,p.price,p.purchase_price,p.work_price,p.work_cost,p.work_sell,p.formulas,p.name,p.unit "+
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id IN (@a,@b) "+
            "AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.area_manual IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id",conn);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@a",A);cmd.Parameters.AddWithValue("@b",B);
        using var reader=cmd.ExecuteReader();var result=new Dictionary<(long,string),object?>();
        while(reader.Read())for(int i=1;i<reader.FieldCount;i++)
            result.Add((reader.GetInt64(0),reader.GetName(i)),reader.IsDBNull(i)?null:reader.GetValue(i));
        Need(result.Count==18,"exact two native roots missing");
        return result;
    }

    // Real completed native packet; priority only selects the natural gap before
    // the hidden dispatcher formatter has published. No SQL hold, edit or DML.
    private static int RunClean(EstimateView page,string connection,string nonce,int document)
    {
        // Two separate exact fixtures: 47 complete native cell originals,
        // or 2,547 native roots with the actual 2,500-root budget refusal.
        // The latter preserves that refusal; it does not invent a cell role.
        bool large=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM_LARGE")=="1";
        string database=large?"GmcSmetaPilot_Test_Dot_MaterialsCleanPrewarmLarge2_20261226":"GmcSmetaPilot_Test_Dot_MaterialsCleanPrewarmB_20261226";
        string deploy=large?"a1b5af3ec8d148459073e7dc5e59c0d0":"dc482f37ce6d4a52beb12053808608e0";
        Guid guid=Guid.Parse(large?"492331ae-e77b-4d6e-8c59-ba92ab8bc5c1":"baa3ffc8-2e65-4b37-8edc-211c410dd145");
        Guid epoch=Guid.Parse(large?"03829da3-1e6c-44fe-a5e1-1e923c0b8942":"de0be2c1-f8e7-4994-ace9-014129ce5193");
        int roots=large?2547:47;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM_PENDING")!="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var suppliedGuid) && suppliedGuid==guid &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deploy &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed clean prewarm fixture only");
        long Journal()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
            return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>page.HasUnsettledCacheWrites || State("_scopedUnresolved") is not null ||
            State("_saveError") is not null || State("_serverConflict") is true;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var doc=State("_estimate") as EstimateDocument;
        var revision=page.ServerRevision;
        Need(Journal()==0 && floor is {IsPartial:false} && floor.ProtocolEpoch==epoch &&
            doc is {Locked:false,MoneyFromStages:false} && doc.PositionsInOrder.Count==roots && !Unsafe(),"exact fresh native owner");
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"qty")],2d)&&Same(baseline[(A,"price")],11d)&&Same(baseline[(B,"qty")],2d)&&Same(baseline[(B,"price")],0d),"exact native baseline changed");
        bool Current()=>!Unsafe() && ReferenceEquals(floor,State("_scopedCursor")) &&
            ReferenceEquals(doc,State("_estimate")) && revision==page.ServerRevision;
        EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
        bool Unpublished()=>State("_materialsData") is null && panel()?.MaterialsGrid.ItemsSource is null;
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||!Unpublished(),"actual hidden native task starts");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(Current() && prewarm is not null && Unpublished() && Member(prewarm,"Read") is Task,"actual hidden prewarm not exercised");
        var task=(Task)Member(prewarm,"Read")!;
        bool done=false;Exception? failure=null;
        Action exercise=()=>
        {
            try
            {
                Need(Current() && task.IsCompletedSuccessfully && ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm")) &&
                    Unpublished() && State("_materialsLoading") is true && ReferenceEquals(floor,Member(prewarm,"Owner")),
                    "natural completed-unpublished native packet not exercised");
                var packet=Member(task,"Result");
                var data=Member(packet,"Data") as CostMaterialsData;
                var cursor=Member(packet,"Cursor") as SqlWriteFeedCursor;
                var cells=Member(packet,"Cells");
                var financial=Member(packet,"Financial");
                var markup=Member(packet,"Markup");var suppliers=Member(packet,"Suppliers");
                var planLeaf=Member(packet,"PlanLeaf");
                bool budget=Member(packet,"CellsRootBudgetExceeded") is true;
                var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                Need(data is not null && data.Positions.Count==roots && financial is not null &&
                    (large ? cells is null && budget && planLeaf is null : cells is not null && !budget) &&
                    checkpoint is not null && ReferenceEquals(cursor,checkpoint.Cursor) &&
                    checkpoint.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>),
                    $"complete exact Materials native packet missing: rows={data?.Positions.Count} cells={cells is not null} financial={financial is not null} checkpoint={checkpoint is not null} cursor_ref={ReferenceEquals(cursor,checkpoint?.Cursor)} floor={checkpoint?.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>)} root_budget={budget} plan_leaf={planLeaf is not null}");
                var a=data!.Positions.Single(p=>p.Id==A);var b=data.Positions.Single(p=>p.Id==B);
                Need(a.Qty==2m&&a.Price==11m&&b.Qty==2m&&b.Price==0m &&
                    a.NativeReadValues?.SalePair is {} rawA && b.NativeReadValues?.SalePair is {} rawB &&
                    Same(rawA.Qty,baseline[(A,"qty")]) && Same(rawA.Price,baseline[(A,"price")]) &&
                    Same(rawB.Qty,baseline[(B,"qty")]) && Same(rawB.Price,baseline[(B,"price")]),"native control bits changed");
                var oldLoad=(int)State("_materialsLoadVersion")!;
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
                Need(Current() && Equals(State("_visibleEstimateMode"),"summary") && Unpublished() &&
                    State("_materialsAcceptedPrewarm") is null && ReferenceEquals(prewarm,State("_materialsCleanPrewarm")),
                    $"clean completed task not retained: version={State("_materialsLoadVersion")} old={oldLoad} loading={State("_materialsLoading")}");
                Program.PumpUntil(()=>Unsafe() || State("_summaryLoading") is false && State("_costSummaryData") is CostSummaryData,
                    "actual Summary publishes independently");
                Need(Current() && Unpublished() && ReferenceEquals(prewarm,State("_materialsCleanPrewarm")) &&
                    State("_scopedSummaryCursor") is SqlWriteFeedCursor sum && sum.IsSameCompletedCheckpoint(floor!),
                    "Summary replaced parent floor or Materials packet");
                var timer=System.Diagnostics.Stopwatch.StartNew();
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                Need(Current() && Equals(State("_visibleEstimateMode"),"materials"),"actual first Materials switch refused");
                Program.PumpUntil(()=>Unsafe()|| State("_materialsLoading") is false && State("_materialsData") is CostMaterialsData &&
                    Equals(State("_materialsRevision"),revision),"first authoritative Materials publication");
                var ms=timer.Elapsed.TotalMilliseconds;
                Need(Current() && State("_materialsCleanPrewarm") is null &&
                    ReferenceEquals(data,State("_materialsData")) && ReferenceEquals(cursor,State("_scopedMaterialsCursor")) &&
                    ReferenceEquals(cells,State("_scopedMaterialsCells")) && ReferenceEquals(financial,State("_scopedMaterialsFinancial")) &&
                    ReferenceEquals(markup,State("_scopedMaterialsMarkup")) && ReferenceEquals(suppliers,State("_scopedMaterialsSupplier")) &&
                    ReferenceEquals(planLeaf,State("_materialsPlanLeaf")) &&
                    (int)State("_materialsLoadVersion")==unchecked(oldLoad+2),"native data/cursor/originals or absent cell role were replaced rather than retained");
                var view=panel()!;var grid=view.MaterialsGrid;
                var rows=GridViewportOffsets.VisibleItems(grid).OfType<EstimateView.MaterialsRow>()
                    .Where(r=>r.Source is not null&&!r.IsSub).ToArray();
                var native=data.Positions.ToDictionary(p=>p.Id);
                var raw=OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(data);
                Need(grid.IsVisible&&rows.Length>0&&rows.All(r=>
                {
                    var p=r.Source!;var value=MaterialsProjection.Position(p);
                    return ReferenceEquals(native[p.Id],p) && r.QtyText==NumberText.QtyText(p.Qty) &&
                        r.PriceText==Money.Format(p.Price) && r.PendingAmountText==Money.Format(raw?.Invoke(p)?.Amount??value.Amount) &&
                        r.PendingPurchaseAmount==(value.CostSum is decimal cost?Money.Format(cost):"");
                }),"visible Materials native leaf amounts differ");
                var totals=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(data.Positions),data.TransportAmount,data.TransportCost);
                var margin=view.MatTileMarginValue.Text;
                Need(view.MatTileRevValue.Text==Money.Format(totals.Rev) &&
                    view.MatTileCostValue.Text==(totals.Cost==0m?"\u043d\u0435 \u0432\u043d\u0435\u0441\u0435\u043d\u0430":Money.Format(totals.Cost)) &&
                    (totals.Cov==0m?margin=="-":margin.StartsWith(Money.Format(totals.Cov-totals.Cost),StringComparison.Ordinal) &&
                        margin.EndsWith(((totals.Cov-totals.Cost)/totals.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%",StringComparison.Ordinal)),
                    "Materials tiles differ from exact native packet");
                var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                    .SelectMany(System.IO.File.ReadLines).ToArray();
                int Count(string key)=>traces.Count(s=>s.Contains(","+key+",",StringComparison.Ordinal));
                int full=Count("materials_scoped_native_full_read"),reused=Count("materials_clean_prewarm_native_reused"),retained=Count("materials_clean_prewarm_retained");
                int budgetReused=Count("materials_clean_prewarm_budget_reused");
                var nativeEnd=ReadNative(connection,nonce);
                Need(full==1 && retained==1 && reused==1 && budgetReused==(large?1:0) && Journal()==0 &&
                    baseline.All(p=>nativeEnd.TryGetValue(p.Key,out var value)&&Same(p.Value,value)),
                    "expected one full native read, one guarded reuse, no writes");
                Console.WriteLine($"CLEAN_PREWARM_RESULT rows={roots} full_reads={full} retained={retained} guarded_reuse={reused} root_budget_reused={budgetReused} cells_absent={cells is null} native_ref=True cursor_ref=True originals_ref=True visible={rows.Length} exact_tiles=True journal=0 ready_ms={ms:F1} pass=True");
            }
            catch(Exception ex){failure=ex;}
            finally{done=true;}
        };
        _=task.ContinueWith(_=>page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send),TaskContinuationOptions.ExecuteSynchronously);
        Program.PumpUntil(()=>done,"clean prewarm real tab navigation");
        if(failure is not null)throw new InvalidOperationException("Clean prewarm scenario failed or was not exercised; no writes",failure);
        return 0;
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_TOTALS_SUMMARY_METADATA_READONLY")=="1")
            return RuntimeTotalsSummaryMetadataChecks.Run(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_TOTALS_METADATA_READONLY")=="1")
            return RuntimeSummaryTotalsMetadataChecks.Run(page,connection,nonce,document);
        if(Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_CLEAN_PREWARM") == "1")
            return RunClean(page,connection,nonce,document);
        bool pendingMode=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM_PENDING")=="1";
        string database=pendingMode?"GmcSmetaPilot_Test_Dot_PosPairPendingLarge_20261225":Database;
        string deployment=pendingMode?"f392a2cc96d04c05a3cdec90e00bc550":Deployment;
        Guid databaseGuid=pendingMode?Guid.Parse("e28a415f-ab1b-4cb2-82e8-097be64a3002"):DatabaseGuid;
        Guid epoch=pendingMode?Guid.Parse("9bd7edc8-e193-4640-8102-0671e8654eea"):Epoch;
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==databaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==deployment &&
            (!pendingMode || Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var suppliedEpoch) && suppliedEpoch==epoch) &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed disposable prewarm fixture and trace directory only");
        if(pendingMode)
        {
            using var seed=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",seed);
            Need(Convert.ToInt64(journal.ExecuteScalar(),CultureInfo.InvariantCulture)==0,"pending prewarm fixture has operations; no replay");
        }
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        Need(floor is {IsPartial:false} && floor.ProtocolEpoch==epoch && History("_scopedUndo").Length==0 && !Unsafe(),"fresh actual owner/history required");
        var session=(Guid)State("_scopedSession")!;
        var doc=(EstimateDocument)State("_estimate")!;
        Need(!pendingMode || doc.PositionsInOrder.Count==2547,"exact large ordinary prewarm fixture required");
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"qty")],2d)&&Same(baseline[(A,"price")],11d)&&Same(baseline[(B,"qty")],2d)&&Same(baseline[(B,"price")],0d),"fixture baseline already changed; no retry");
        var desired=new Dictionary<(long,string),object?>(baseline){[(A,"qty")]=3d};
        bool NativeExact(Dictionary<(long,string),object?> expected)
        {var read=ReadNative(connection,nonce);return expected.All(p=>read.TryGetValue(p.Key,out var value)&&Same(p.Value,value));}
        var post=EstimateEditPreview.TryCreate(doc,[new(A,"qty","3")])??throw new InvalidOperationException("Exact KP quantity oracle unavailable");
        var kp=(DataGrid)page.FindName("EstimateGrid");
        var row=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==A&&!r.IsSystem&&!r.IsSub);
        var col=kp.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="qty");
        kp.ScrollIntoView(row,col);kp.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(kp,row,col);
        Need(cell is not null,"actual physical quantity cell not visible");
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||State("_materialsData") is not null,"actual hidden prewarm read started");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(prewarm is not null && State("_materialsData") is null && Member(prewarm,"Read") is Task,"hidden native prewarm already published or not started; scenario not exercised");
        var nativeTask=(Task)Member(prewarm,"Read")!;
        if(pendingMode)Need(!nativeTask.IsCompleted,"pending native task already completed; scenario not exercised");
        Guid operation=Guid.Empty;bool held=false,done=false;Exception? failure=null;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id "+
                "WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
            hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
            Need(Convert.ToInt64(hold.ExecuteScalar())==A,"exact A hold refused");
            // Real input for the pending case is queued immediately while the
            // actual original native task runs; the completed control retains
            // its old continuation ordering. No fake task or production delay.
            Action exercise=()=>
            {
                try
                {
                    Need((pendingMode?!nativeTask.IsCompleted:nativeTask.IsCompletedSuccessfully) && ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm")) &&
                        State("_materialsData") is null && ReferenceEquals(floor,Member(prewarm,"Owner")),"prewarm retired/replaced before actual input");
                    (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,CostMaterialsData Native) ValidatePacket()
                    {
                        Need(nativeTask.IsCompletedSuccessfully,"native task failed while accepted input held");
                        var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                        var native=Member(Member(nativeTask,"Result"),"Data") as CostMaterialsData;
                        Need(checkpoint is not null && checkpoint.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>) && native is not null,"completed packet is not the exact old checkpoint");
                        var oldA=native!.Positions.Single(p=>p.Id==A);var oldB=native.Positions.Single(p=>p.Id==B);
                        Need(oldA.Qty==2m&&oldA.Price==11m&&oldB.Qty==2m&&oldB.Price==0m && (!pendingMode||native.Positions.Count>=2500),"prewarm native before-image mismatch");
                        return (checkpoint!,native);
                    }
                    // Preserve the completed-control proof before writing;
                    // a pending task must supply that same proof after switch.
                    (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint,CostMaterialsData Native)? completed=pendingMode?null:ValidatePacket();
                    GridEditingChecks.Click(cell!,1);Need(!cell!.IsEditing,"single click opened editor");
                    var typed=GridEditingChecks.TypeAtCell(cell,"3");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(kp));
                    Need(typed.Handled && editor is {IsKeyboardFocusWithin:true,Text:"3" },"real first digit refused");
                    ScopedEnterHarness.Enter(kp);
                    var accept=(Member(State("_scopedCellBurst"),"Accepted") as IEnumerable)?.Cast<object>().ToArray();
                    Need(accept is [var input] && Member(input,"Completion") is Task {IsCompleted:false} &&
                        Member(input,"Command") is SqlWritePreparedCommand,"actual accepted pending qty missing");
                    var command=(SqlWritePreparedCommand)Member(accept![0],"Command")!;operation=command.Intent.OperationId;
                    var target=new SqlWriteTarget(SqlWriteEntity.Position,A,"qty");
                    Need(command.Intent.ClientSessionId==session && command.Intent.Changes.Any(c=>c.Target==target&&Same(c.Expected.Value,2d)&&Same(c.Desired.Value,3d)),"accepted native target differs");
                    bool pendingAtSwitch=!nativeTask.IsCompleted;
                    if(pendingMode)Need(pendingAtSwitch,"native task already completed at actual switch; pending case not exercised");
                    var switchTimer=System.Diagnostics.Stopwatch.StartNew();
                    ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                    Need(Equals(State("_visibleEstimateMode"),"materials"),"actual Materials switch refused");
                    Console.WriteLine($"ACCEPTED_PREWARM_SWITCH pending_native={pendingAtSwitch} ms={switchTimer.Elapsed.TotalMilliseconds:F1}");
                    EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
                    if(pendingMode && !nativeTask.IsCompleted)Need(State("_materialsData") is null && panel()?.MaterialsGrid.ItemsSource is null,"unproved native rows mounted");
                    if(pendingMode)Program.PumpUntil(()=>Unsafe()||nativeTask.IsCompleted,"same pending native task completes");
                    Need(!Unsafe(),"unsafe state while actual native task held");
                    var (checkpoint,native)=completed??ValidatePacket();
                    EstimateView.MaterialsRow? Mat(long id)=>panel()?.MaterialsGrid.Items.OfType<EstimateView.MaterialsRow>().SingleOrDefault(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsSub);
                    var tiles=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(native.Positions.Select(p=>p.Id==A?p with {Qty=3m}:p)),native.TransportAmount,native.TransportCost);
                    bool Paint()=>panel() is {} view && view.MaterialsGrid.IsVisible && Mat(A) is {Source:{Qty:3m,Price:11m}} a &&
                        a.PendingAmountText==Money.Format(33m) && Mat(B) is {Source:{Qty:2m,Price:0m}} &&
                        view.MatTileRevValue.Text==Money.Format(tiles.Rev) && (tiles.Cost==0m||view.MatTileCostValue.Text==Money.Format(tiles.Cost));
                    Program.PumpUntil(()=>Unsafe()||Paint(),"first actual accepted Materials frame");
                    var tab=State("_acceptedCellTab");var coldRead=Member(tab,"ColdMaterialsRead");
                    var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                        .SelectMany(System.IO.File.ReadLines).ToArray();
                    int Count(string phase)=>traces.Count(line=>line.Contains(","+phase+",",StringComparison.Ordinal));
                    var reused=Count("accepted_materials_prewarm_native_reused");
                    var pendingReused=Count("accepted_materials_prewarm_pending_native_reused");
                    var waits=Count("accepted_materials_prewarm_native_wait");
                    held=!Unsafe()&&Paint()&&ReferenceEquals(native,Member(tab,"ColdMaterials"))&&ReferenceEquals(checkpoint,Member(coldRead,"Item1"))&&
                        State("_materialsData") is null&&Member(accept[0],"Completion") is Task {IsCompleted:false}&&History("_scopedUndo").Length==0&&reused==1&&
                        (!pendingMode||pendingAtSwitch&&waits==1&&pendingReused==1);
                    Console.WriteLine($"ACCEPTED_PREWARM_HELD exact_frame={Paint()} same_native_ref={ReferenceEquals(native,Member(tab,"ColdMaterials"))} same_checkpoint_ref={ReferenceEquals(checkpoint,Member(coldRead,"Item1"))} reused={reused} pending_wait={waits} pending_reused={pendingReused} obsolete_formatter_skipped={Count("accepted_materials_prewarm_formatter_superseded")} pass={held}");
                }
                catch(Exception ex){failure=ex;}
                finally{done=true;}
            };
            if(pendingMode)_=page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send);
            else _=nativeTask.ContinueWith(_=>page.Dispatcher.InvokeAsync(exercise,DispatcherPriority.Send),TaskContinuationOptions.ExecuteSynchronously);
            try{Program.PumpUntil(()=>done,"actual prewarm accepted visit");}
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual quantity receipt");
        Need(!Unsafe()&&Idle(),"unknown actual quantity completion; no retry");
        var history=History("_scopedUndo");
        if(history.Length==0){Need(NativeExact(baseline),"unconfirmed native difference");throw new InvalidOperationException("Prewarm test not exercised",failure);}
        Need(history.Length==1 && history[0].Command.Intent.OperationId==operation &&
            SqlWriteReceipt.IsConfirmed(session,history[0].Command.Intent,history[0].Result) && NativeExact(desired),"wrong own receipt/native state; no inverse");
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual KP own history");
        var footer=(TextBlock)page.FindName("TotalText");
        bool footerExact=footer.Text==post.Totals.Total.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true},"own undo route unavailable");
        ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own inverse");
        var redo=History("_scopedRedo");
        bool restore=!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&NativeExact(baseline);
        Console.WriteLine($"ACCEPTED_PREWARM_RESULT held={held} own_receipt=true footer={footerExact} exact_restore={restore} pass={held&&footerExact&&restore&&failure is null}");
        if(failure is not null)Console.WriteLine(failure);
        return held&&footerExact&&restore&&failure is null?0:1;
    }
}