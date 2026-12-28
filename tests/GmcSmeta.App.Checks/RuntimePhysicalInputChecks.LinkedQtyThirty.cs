using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using QuantitySeries=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;
using CopyWitness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.App.Checks;

// The actual supplied large linked parent, not ordinary stand-in positions.
// Exactly thirty distinct native parent roots and thirty distinct proved
// Rest17 copies; never seed, substitute, repeat or pad a missing physical role.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string LinkedQtyThirtyFlag="GMC_INPUT_LINKED_REST_QTY30_HELD";
    internal const string LinkedQtyThirtyManifest="GMC_INPUT_LINKED_REST_QTY30_MANIFEST";
    // A/B are consumed (J60 exact restore; B proved exact holder PAGE wait).
    // C is the only reviewed live selector for the corrected diagnostic.
    private const string LinkedQtyThirtyDb="GmcSmetaPilot_TxMeasure_20261229LinkedQty30C";
    private const int LinkedQtyThirtyDocument=13,LinkedQtyThirtyRest=17,LinkedQtyThirtyCount=30;

    private sealed record LinkedQtyThirtyNative(SqlFinancialGraphOriginal Financial,SqlEstimateIdentityOriginal Identity,
        SqlWriteFeedCursor Cursor,EstimateDocument Parent,EstimateDocument Rest,long Journal,long Applied,int Unique,int Clients,
        CopyWitness[]? Copies);

    // Observes the same existing real viewport route. One ScrollIntoView and
    // the same explicit UpdateLayout on a miss, never a new realization,
    // retry, dispatcher pump, focus change or conditional layout candidate.
    private readonly record struct HeldThirtyRowGeometry(bool Exact,bool Visible,bool Intersects,bool Template,bool Measure,bool Arrange)
    {
        internal string Text=>$"{Exact}/{Visible}/{Intersects}/{Template}/{Measure}/{Arrange}";
    }
    private sealed record HeldThirtyViewport(bool InitiallyVisible,bool TargetHit,double LocateBeforeMs,double NativeScrollMs,
        double ExplicitLayoutMs,double LocateAfterMs,double ObserverMs,double TotalMs,HeldThirtyRowGeometry BeforeLayout,HeldThirtyRowGeometry AfterLayout)
    {
        internal double LocatorMs=>LocateBeforeMs+LocateAfterMs;
        internal double ResidualMs=>TotalMs-LocatorMs-NativeScrollMs-ExplicitLayoutMs-ObserverMs;
        internal string Evidence=>FormattableString.Invariant(
            $"locate_before_ms={LocateBeforeMs:F2} native_scroll_ms={NativeScrollMs:F2} explicit_layout_ms={ExplicitLayoutMs:F2} locate_after_ms={LocateAfterMs:F2} viewport_observer_ms={ObserverMs:F2} nav_total_ms={TotalMs:F2} nav_residual_ms={ResidualMs:F2} target_hit={TargetHit} row_after_scroll={BeforeLayout.Text} row_after_layout={AfterLayout.Text}");
    }
    private static double HeldThirtyElapsed(long start,long end)=>start>0&&end>=start?Stopwatch.GetElapsedTime(start,end).TotalMilliseconds:double.NaN;
    private static (DataGridCell? Cell,HeldThirtyViewport Observation) ObserveHeldThirtyViewport(DataGrid grid,object item,DataGridColumn column)
    {
        var started=Stopwatch.GetTimestamp();
        var cell=ScopedEnterHarness.VisibleCell(grid,item,column);
        var located=Stopwatch.GetTimestamp();bool visible=cell is not null;
        HeldThirtyRowGeometry Inspect()
        {
            if(grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row || !ReferenceEquals(row.Item,item))return default;
            var viewport=GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid));
            return new(true,row.IsVisible,viewport is not null&&GridViewportOffsets.RowY(row,viewport,requireIntersection:true) is not null,
                row.Template is not null,row.IsMeasureValid,row.IsArrangeValid);
        }
        double native=0,layout=0,afterLocate=0,observe;
        HeldThirtyRowGeometry before,after;
        if(!visible)
        {
            var a=Stopwatch.GetTimestamp();grid.ScrollIntoView(item,column);var b=Stopwatch.GetTimestamp();
            native=HeldThirtyElapsed(a,b);before=Inspect();var c=Stopwatch.GetTimestamp();
            grid.UpdateLayout();var d=Stopwatch.GetTimestamp();layout=HeldThirtyElapsed(c,d);
            after=Inspect();var e=Stopwatch.GetTimestamp();
            cell=ScopedEnterHarness.VisibleCell(grid,item,column);var f=Stopwatch.GetTimestamp();
            afterLocate=HeldThirtyElapsed(e,f);observe=HeldThirtyElapsed(b,c)+HeldThirtyElapsed(d,e);
        }
        else
        {
            var a=Stopwatch.GetTimestamp();before=after=Inspect();observe=HeldThirtyElapsed(a,Stopwatch.GetTimestamp());
        }
        return (cell,new(visible,cell is not null,HeldThirtyElapsed(started,located),native,layout,afterLocate,observe,
            HeldThirtyElapsed(started,Stopwatch.GetTimestamp()),before,after));
    }
    private sealed class HeldThirtyPhases(HeldThirtyViewport viewport)
    {
        internal HeldThirtyViewport Viewport{get;}=viewport;
        internal double ClickMs=double.NaN,FirstSymbolMs=double.NaN,FromEnterStartMs=double.NaN,FromEnterReturnMs=double.NaN;
        internal double TransitionResidualMs=>FromEnterReturnMs-Viewport.TotalMs-ClickMs-FirstSymbolMs;
        internal string Evidence=>FormattableString.Invariant($"next_from_enter_start_ms={FromEnterStartMs:F2} next_from_enter_return_ms={FromEnterReturnMs:F2} transition_residual_ms={TransitionResidualMs:F2} detail_click_ms={ClickMs:F2} detail_first_symbol_ms={FirstSymbolMs:F2} ")+Viewport.Evidence;
    }

    private sealed record LinkedQtyThirtyFixture(string Mode,Guid Guid,Guid Epoch,string Deployment,string Marker);
    private static readonly Guid LinkedQtyThirtyGuid=new("716e0606-0bd5-4e77-be84-1bc10392533d");
    private static readonly Guid LinkedQtyThirtyEpoch=new("bd85cd03-780b-4627-89b5-6f39e73d26df");
    private const string LinkedQtyThirtyDeployment="3de243d88da6482582f56fc6ef4ce775";

    // Run before every other selector/setup/SQL path, and recheck when the
    // owned real window is mounted. A manifest elsewhere never grants replay
    // or a different target; the marker stays in the fixed fixture directory.
    internal static void ValidateLinkedQtyThirtySelector()
    {
        if(Environment.GetEnvironmentVariable(LinkedQtyThirtyFlag) is not null||
            Environment.GetEnvironmentVariable(LinkedQtyThirtyManifest) is not null)
            _=RequireLinkedQtyThirtyFixture(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")??"",
                int.Parse(Environment.GetEnvironmentVariable("GMC_COST_DOCUMENT")??"",CultureInfo.InvariantCulture));
    }

    private static LinkedQtyThirtyFixture RequireLinkedQtyThirtyFixture(string connection,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){LinkedQtyThirtyFlag,LinkedQtyThirtyManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES",
            "GMC_INPUT_PHYSICAL_DISPATCHER_PHASES"};
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("LINKED_QTY30 "+cause);}
        var mode="linked-rest-qty30-held";var wire=new SqlConnectionStringBuilder(connection);
        var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"GMC_S01_Dot_20261225");
        var path=Path.GetFullPath(Env(LinkedQtyThirtyManifest));
        Need(string.Equals(path,Path.Combine(directory,"linkedQty30C20261229-reviewed-manifest.json"),StringComparison.OrdinalIgnoreCase),
            "exact reviewed manifest path");
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        string M(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(M("DatabaseGuid"));var epoch=Guid.Parse(M("Epoch"));var deployment=M("Deployment");
        Need(Env(LinkedQtyThirtyFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            M("Mode")==mode&&M("Database")==LinkedQtyThirtyDb&&M("DataSource")=="localhost"&&wire.DataSource=="localhost"&&
            wire.InitialCatalog==LinkedQtyThirtyDb&&wire.IntegratedSecurity&&!wire.TrustServerCertificate&&
            guid==LinkedQtyThirtyGuid&&epoch==LinkedQtyThirtyEpoch&&deployment==LinkedQtyThirtyDeployment&&
            Env("GMC_COST_DOCUMENT")=="13"&&document==LinkedQtyThirtyDocument&&Env("GMC_COST_DEPLOYMENT")==deployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid)&&actualGuid==guid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch)&&actualEpoch==epoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!=""),"exclusive fresh owned fixture manifest");
        var marker=Path.Combine(directory,guid.ToString("N")+".linkedqty30.consumed");
        Need(!File.Exists(marker),"never replay consumed fixture");
        return new(mode,guid,epoch,deployment,marker);
    }

    internal static int RunLinkedQtyThirty(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=RequireLinkedQtyThirtyFixture(connection,document);
        var (mode,guid,epoch,deployment,marker)=fixture;
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("LINKED_QTY30 "+cause);}
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,"exact owned startup runtime lease");
        object? S(string name)=>Member(page,name);
        bool Unsafe()=>page.HasCellRecovery||S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||
            S("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string name)
        {Program.PumpUntil(()=>Unsafe()||done(),name);Need(!Unsafe()&&done(),name);}
        SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        var session=S("_scopedSession") is Guid sid?sid:Guid.Empty;
        var operations=new List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>();
        var phase="opening";
        LinkedQtyThirtyNative Read(long[]? prove=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default,sealLinkedRead:true);
            var financial=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true,sealLinkedRead:true);
            Need(cp.Cursor.ProtocolEpoch==epoch&&!cp.Cursor.IsPartial&&!cp.HistoryLost&&financial.Identity is
                {ContractId:13,ObjectId:2,Kind:"kp",CompanyId:2,Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
                financial.Identity.ProtocolEpoch==epoch&&financial.Graph.HasOtherContract&&financial.Graph.HasCompleteNativeSnapshot,
                "exact native linked company owner/checkpoint");
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,financial.Identity,default,estimateCells:true);
            var parent=EstimateReader.LoadSqlAsync(conn,document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
            var rest=EstimateReader.LoadSqlAsync(conn,LinkedQtyThirtyRest,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
            CopyWitness[]? copies=null;
            if(prove is not null)
            {
                copies=CopyWitness.Capture(conn,tx,financial,cp,prove,default);
                Need(copies is not null&&copies.Length==prove.Length&&copies.All(c=>c.RestStage==LinkedQtyThirtyRest&&c.IsNativeFor(financial,cp.Cursor,c.Root))&&
                    copies.Select(c=>c.Root).ToHashSet().SetEquals(prove),"native global Rest-copy/absence range proof");
            }
            using var q=new SqlCommand("""
                SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id)
                FROM dbo.gmc_write_operations;
                SELECT CASE WHEN (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@guid THEN 1 ELSE 0 END;
                SELECT operation_id,client_session_id FROM dbo.gmc_write_operations;
                """,conn,tx);
            q.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=guid;
            long count,applied;int unique,clients;
            using(var r=q.ExecuteReader())
            {
                Need(r.Read(),"native journal");
                count=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);
                Need(!r.Read()&&r.NextResult()&&r.Read()&&r.GetInt32(0)==1&&!r.Read()&&r.NextResult(),"native database GUID");
                var ids=new Dictionary<Guid,Guid>();while(r.Read())ids.Add(r.GetGuid(0),r.GetGuid(1));
                Need(ids.Count==operations.Count&&ids.Keys.ToHashSet().SetEquals(operations.Select(x=>x.Command.Intent.OperationId))&&
                    ids.Values.All(v=>v==session)&&!r.NextResult(),"only exact recorded own operations");
            }
            foreach(var (cmd,res) in operations)
            {
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,res);
                using var a=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@sid AND outcome=1",conn,tx);
                a.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=cmd.Intent.OperationId;
                a.Parameters.Add("@sid",SqlDbType.UniqueIdentifier).Value=session;
                Need(res.Receipt!.GeneratedIdentity is {} artifact&&a.ExecuteScalar() is byte[] persisted&&persisted.SequenceEqual(artifact),
                    "persisted quantity artifact differs from own receipt");
            }
            tx.Commit();
            return new(financial,identity,cp.Cursor,parent,rest,count,applied,unique,clients,copies);
        }

        try
        {
            Wait(Idle,"real linked opening");
            var shown=S("_estimate") as EstimateDocument;var tabBasis=S("_scopedEstimateFinancial");
            var basis=tabBasis is null?null:Member(tabBasis,"Original") as SqlFinancialGraphOriginal;
            var tree=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
            var series=tabBasis is null?null:Member(tabBasis,"LinkedQuantities") as QuantitySeries;
            var floor=S("_scopedCursor") as SqlWriteFeedCursor;
            Need(session!=Guid.Empty&&History().Length==0&&History(false).Length==0&&shown is
                {ContractId:13,Locked:false,MoneyFromStages:true,SmrMode:"sum",RoundRows:not null}&&
                basis is not null&&tree is not null&&series is {HasRestCopies:true}&&floor is {IsPartial:false,Version:0}&&
                ReferenceEquals(S("_scopedIdentityCursor"),floor)&&ReferenceEquals(Member(tabBasis!,"Cursor"),floor)&&
                Equals(S("_visibleEstimateMode"),"estimate")&&page.CacheRowWeight>=2500,"actual linked quantity role absent");
            var grid=(DataGrid)page.FindName("EstimateGrid");
            var column=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
            var openingIds=new HashSet<long>();var allPhysical=new HashSet<long>();
            var candidates=new List<(EditableEstimateRow Row,long Copy,SqlWriteChange Change,string Input)>();
            var topology=basis!.Graph.LinkedTopology(default);
            int copiedEligible=0,allEligible=0;
            phase="exact mounted candidate roles";
            foreach(var row in grid.Items.OfType<EditableEstimateRow>())
            {
                if(row is not {IsSystem:false,IsGroup:false,IsVirtual:false,IsSub:false,IsAreaSummary:false,OutOfKp:false,Source.ParentPositionId:null}||
                    !openingIds.Add(row.Id)||row.Source.Price<=0m||!series!.CanReserve(tree!,basis,shown!,floor!,row.Source))continue;
                allEligible++;
                if(!series.HasRestCopy(row.Id))continue;
                copiedEligible++;
                var incoming=topology.Incoming(row.Id);
                if(candidates.Count==LinkedQtyThirtyCount||incoming.Count!=1||allPhysical.Contains(row.Id)||allPhysical.Contains(incoming[0])||
                    incoming[0]==row.Id)continue;
                var text=(row.Source.Qty+1m).ToString("0.################",CultureInfo.InvariantCulture);
                if(!series.TryLiteral(tree!,basis,shown!,floor!,row.Source,text,out var change))continue;
                Need(change.Target==P(row.Id,"qty")&&change.Expected.Equals(basis.Graph.Cells[change.Target])&&
                    !change.Desired.Equals(change.Expected)&&change.Desired.Value is double,"candidate scalar");
                allPhysical.Add(row.Id);allPhysical.Add(incoming[0]);candidates.Add((row,incoming[0],change,text));
            }
            Console.WriteLine($"LINKED_QTY30_CANDIDATES mounted_eligible={allEligible} copied_eligible={copiedEligible} selected={candidates.Count}/30 disjoint_physical={allPhysical.Count}");
            Need(candidates.Count==LinkedQtyThirtyCount&&allPhysical.Count==2*LinkedQtyThirtyCount&&
                2*LinkedQtyThirtyCount<=SqlLinkedFinancialGraph.MaxLinkedTerminalPositions&&LinkedQtyThirtyCount<=SqlWriteQueueMode.MaxPendingCommands,
                "insufficient exact actual copied roots; no padding or alternate write");
            var ids=candidates.Select(x=>(long)x.Row.Id).ToArray();
            var expected=candidates.Select(x=>x.Change).ToArray();
            phase="native independent opening proof";
            var opening=Read(ids);var graph=opening.Financial.Graph;
            Need(opening is {Journal:0,Applied:0,Unique:0,Clients:0}&&graph.Cells.Count==79255&&opening.Parent.Positions==2698&&
                opening.Identity.Rows.Count==tree!.Rows.Count&&opening.Identity.Rows.All(kv=>tree.Rows.TryGetValue(kv.Key,out var row)&&row==kv.Value)&&
                floor!.IsSameCompletedCheckpoint(opening.Cursor)&&opening.Financial.Identity==basis.Identity&&
                SqlLinkedFinancialGraph.Same(graph,basis.Graph)&&opening.Parent.Totals==shown!.Totals&&
                opening.Copies!.Count()==LinkedQtyThirtyCount&&candidates.All(c=>opening.Copies.Any(w=>w.Root==c.Row.Id&&w.Copy==c.Copy&&
                    w.MatchesIdentity(tree.Rows[c.Row.Id])&&w.NativeValues[c.Change.Target].Equals(c.Change.Expected))),
                "full exact native opening/graph/identity/Rest witness");
            Console.WriteLine("LINKED_QTY30_NATIVE_OPEN graph="+graph.Cells.Count+" identity="+opening.Identity.Rows.Count+
                " copies="+string.Join(",",candidates.Select(c=>$"{c.Row.Id}:{c.Copy}"))+" J0=true");

            var samples=new List<(Sample Sample,bool BeforeAck,bool Immediate)>();
            var measured=new Dictionary<int,HeldThirtyPhases>();
            var accepted=new List<int>();var usedIds=new HashSet<long>();object? burst=null;
            bool held=false,nativeKeyWait=false,nativePageWait=false,submittedIncomplete=false,grantedExactKey=false,grantedExactPage=false,
                aggregateBeforeAck=false,heldPaintExact=false;
            double aggregateAfterLastMs=double.NaN,firstBlockedAfterLastMs=double.NaN,firstSubmittedAfterLastMs=double.NaN;
            string holderLocks="<not_observed>",blockedLocks="<not_observed>",pollError="";
            EstimateDocument? heldProjection=null;
            var timer=Stopwatch.StartNew();double previousEnter=0;long previousEnterStart=0,previousEnterReturn=0;
            var affected=new HashSet<int>();
            string? refusal=null;
            phase="held real native lock and physical gestures";
            using(var lockConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var hold=lockConn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using var lockRow=new SqlCommand("""
                        SELECT p.qty FROM dbo.positions p WITH(XLOCK,ROWLOCK,INDEX(1),FORCESEEK)
                        WHERE p.id=@id AND EXISTS(SELECT 1 FROM dbo.systems s WHERE s.id=p.system_id AND s.contract_id=@doc);
                        """,lockConn,hold){CommandTimeout=5};
                    lockRow.Parameters.Add("@id",SqlDbType.BigInt).Value=ids[0];lockRow.Parameters.Add("@doc",SqlDbType.Int).Value=document;
                    Need(expected[0].Expected.MatchesNative(lockRow.ExecuteScalar()),"exact first held root");
                    using(var stream=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {JsonSerializer.Serialize(stream,new{guid,epoch,deployment,document,ids,session,mode,StartedUtc=DateTime.UtcNow});stream.Flush(true);}
                    Window.GetWindow(page)?.Activate();

                    for(int i=0;i<candidates.Count;i++)
                    {
                        var c=candidates[i];var r=c.Row;
                        var sample=new Sample(new Slot(i+1,"qty",r.Id,true)){Input=c.Input,NativeBefore=c.Change.Expected.Value};
                        bool beforeAck=History().Length==0&&History(false).Length==0&&!Unsafe();
                        var watch=Stopwatch.StartNew();var (cell,nav)=ObserveHeldThirtyViewport(grid,r,column);
                        var timing=new HeldThirtyPhases(nav);measured.Add(i+1,timing);
                        sample.InitiallyVisible=nav.InitiallyVisible;sample.ScrollMs=watch.Elapsed.TotalMilliseconds;
                        if(cell is null){sample.Reason="not_visible";samples.Add((sample,false,false));refusal=sample.Reason;break;}
                        bool Current()=>ReferenceEquals(grid.CurrentCell.Item,r)&&ReferenceEquals(grid.CurrentCell.Column,column)&&ReferenceEquals(cell.DataContext,r);
                        var clickAt=Stopwatch.GetTimestamp();GridEditingChecks.Click(cell,1);
                        timing.ClickMs=HeldThirtyElapsed(clickAt,Stopwatch.GetTimestamp());
                        if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null)
                        {sample.Reason="single_click_selection_or_focus";samples.Add((sample,false,false));refusal=sample.Reason;break;}
                        var keyAt=Stopwatch.GetTimestamp();var symbol=GridEditingChecks.TypeAtCell(cell,c.Input[..1]);
                        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        sample.Ready=symbol.Handled&&Current()&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==c.Input[..1];
                        var readyAt=Stopwatch.GetTimestamp();timing.FirstSymbolMs=HeldThirtyElapsed(keyAt,readyAt);
                        timing.FromEnterStartMs=HeldThirtyElapsed(previousEnterStart,readyAt);
                        timing.FromEnterReturnMs=HeldThirtyElapsed(previousEnterReturn,readyAt);
                        // Preserve the original return-anchor report as well.
                        sample.NextMs=i==0?double.NaN:timer.Elapsed.TotalMilliseconds-previousEnter;
                        beforeAck&=History().Length==0;
                        if(!sample.Ready){sample.Reason="first_symbol_not_ready";samples.Add((sample,beforeAck,false));refusal=sample.Reason;break;}
                        if(c.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,c.Input[1..]));
                        if(!Current()||editor!.Text!=c.Input){sample.Reason="composition_or_owner_lost";samples.Add((sample,beforeAck,false));refusal=sample.Reason;break;}
                        bool canceled=false;
                        void Observe(object? _,DataGridCellEditEndingEventArgs e)
                        {if(ReferenceEquals(e.Row.Item,r)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit){sample.CommitEvents++;canceled|=e.Cancel;}}
                        grid.CellEditEnding+=Observe;watch.Restart();previousEnterStart=Stopwatch.GetTimestamp();
                        try{ScopedEnterHarness.Enter(grid);}
                        finally{previousEnterReturn=Stopwatch.GetTimestamp();grid.CellEditEnding-=Observe;sample.EnterMs=watch.Elapsed.TotalMilliseconds;previousEnter=timer.Elapsed.TotalMilliseconds;}
                        sample.Committed=sample.CommitEvents==1&&!canceled&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                        var qty=Money.FromDouble((double)c.Change.Desired.Value!);
                        bool immediate=r.PreviewQtyText==EstimateVisualPolicy.Quantity(qty)&&r.DisplayAmount==Money.Amount(qty,r.Source.Price);
                        sample.Reason=sample.Committed?"routed_commit_accepted":"routed_commit_refused";
                        samples.Add((sample,beforeAck,immediate));
                        if(!sample.Committed){refusal=sample.Reason;break;}
                        accepted.Add(i);usedIds.Add(r.Id);
                        burst??=S("_scopedCellBurst");
                        if(burst is null||!ReferenceEquals(burst,S("_scopedCellBurst"))||!ReferenceEquals(Member(burst,"LinkedQuantities"),series)||
                            Member(burst,"CompanyRows") is not HashSet<long> roots||!roots.SetEquals(usedIds)||History().Length!=0||Unsafe())
                        {refusal="exact_local_fifo_or_no_ack_lost";break;}
                        // No background pump, SQL, output or retry between gestures.
                    }
                    if(GridEditInteraction.EditingCellContent(grid) is not null)
                    {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                    if(accepted.Count!=0&&!Unsafe())
                    {
                        phase="actual independent SQL wait and aggregate publication before ACK";
                        // Only after the last actual gesture do we observe
                        // real queue submission and actual native position waits.
                        // A pending task alone, or a foreign wait, is not proof.
                        bool ExactFirstSubmitted()
                        {
                            var entries=burst is null?null:Member(burst,"Accepted") as IList;
                            return entries is [var first]&&first is not null&&
                                Member(first,"Command") is SqlWritePreparedCommand {Adapter:SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true}} cmd&&
                                cmd.Intent.Changes.Any(c=>c.Equals(expected[0]))&&
                                cmd.Intent.Expectations.Any(x=>x.Target==P(ids[0],"linked_qty_rest_copy")&&x.Expected.MatchesNative(candidates[0].Copy))&&
                                Member(first,"Completion") is Task<ContractCellSaveQueue.Receipt> {IsCompleted:false}&&
                                Member(first,"ConfirmedReceipt") is null&&History().Length==0&&
                                S("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0}&&
                                ReferenceEquals(burst,S("_scopedCellBurst"))&&Member(burst!,"CompanyRows") is HashSet<long> heldRows&&heldRows.SetEquals(usedIds);
                        }
                        // Match an actual same-holder KEY wait, or the actual
                        // position PAGE S wait on the sole IX page owned by our
                        // exact single-row XLOCK. B measured this precise shape.
                        // Both require the recorded index1 HOBT and resource;
                        // a foreign page/table/lock or pending task is not proof.
                        using var poll=new SqlCommand("""
                            SELECT COUNT_BIG(CASE WHEN w.resource_type=N'KEY' THEN 1 END),
                                COUNT_BIG(CASE WHEN w.resource_type=N'PAGE' THEN 1 END)
                            FROM sys.dm_exec_requests r
                            JOIN sys.dm_tran_locks w ON w.request_session_id=r.session_id AND w.resource_database_id=DB_ID()
                            JOIN sys.dm_tran_locks h ON h.request_session_id=@@SPID AND h.resource_database_id=w.resource_database_id
                                AND h.resource_type=w.resource_type AND h.resource_associated_entity_id=w.resource_associated_entity_id
                                AND h.resource_description=w.resource_description
                            JOIN sys.partitions p ON p.hobt_id=h.resource_associated_entity_id AND p.object_id=OBJECT_ID(N'dbo.positions')
                            WHERE r.database_id=DB_ID() AND r.blocking_session_id=@@SPID AND r.wait_type LIKE N'LCK[_]M[_]%'
                                AND p.index_id=1 AND h.request_status=N'GRANT'
                                AND ((w.resource_type=N'KEY' AND w.request_status IN (N'WAIT',N'CONVERT')
                                    AND h.request_mode IN (N'U',N'X',N'RangeS-U',N'RangeX-X')
                                    AND h.resource_associated_entity_id=@keyHobt AND h.resource_description=@keyResource)
                                OR (w.resource_type=N'PAGE' AND w.request_status=N'WAIT' AND w.request_mode=N'S'
                                    AND r.wait_type=N'LCK_M_S' AND h.request_mode=N'IX'
                                    AND h.resource_associated_entity_id=@pageHobt AND h.resource_description=@pageResource));
                            """,lockConn,hold){CommandTimeout=2};
                        // Record ALL granted index1 position KEY/PAGE locks,
                        // not a truncated sample. The page proof demands one
                        // KEY X and one PAGE IX on the same clustered HOBT.
                        // The sole test lock is the exact first root XLOCK.
                        var keys=new List<(long Hobt,string Mode,string Resource)>();
                        var pages=new List<(long Hobt,string Mode,string Resource)>();
                        try
                        {
                            using var locks=new SqlCommand("""
                                SELECT h.resource_type,h.request_mode,h.request_status,
                                    p.index_id,h.resource_description,p.hobt_id
                                FROM sys.dm_tran_locks h
                                JOIN sys.partitions p ON p.hobt_id=h.resource_associated_entity_id AND p.object_id=OBJECT_ID(N'dbo.positions')
                                WHERE h.request_session_id=@@SPID AND h.resource_database_id=DB_ID()
                                ORDER BY h.resource_type,h.request_mode,p.index_id,h.resource_description;
                                """,lockConn,hold){CommandTimeout=2};
                            using var reader=locks.ExecuteReader();
                            var actual=new List<string>();
                            while(reader.Read())
                            {
                                string type=reader.GetString(0),lockMode=reader.GetString(1),status=reader.GetString(2);int index=reader.GetInt32(3);
                                string resource=reader.IsDBNull(4)?"?":reader.GetString(4);
                                long hobt=reader.GetInt64(5);
                                if(actual.Count<32)actual.Add($"{type}/{lockMode}/{status}/index{index}/hobt{hobt}/{resource.Trim()}");
                                if(status=="GRANT"&&index==1&&type=="KEY")keys.Add((hobt,lockMode,resource));
                                if(status=="GRANT"&&index==1&&type=="PAGE")pages.Add((hobt,lockMode,resource));
                            }
                            holderLocks=string.Join(";",actual);
                            grantedExactKey=keys.Count==1&&keys[0].Mode=="X"&&keys[0].Hobt>0&&keys[0].Resource!="?"&&
                                !string.IsNullOrWhiteSpace(keys[0].Resource);
                            grantedExactPage=grantedExactKey&&pages.Count==1&&pages[0].Mode=="IX"&&pages[0].Hobt==keys[0].Hobt&&
                                pages[0].Resource!="?"&&!string.IsNullOrWhiteSpace(pages[0].Resource);
                        }
                        catch(SqlException ex){pollError="own_key:"+ex.Number.ToString(CultureInfo.InvariantCulture);}
                        poll.Parameters.Add("@keyHobt",SqlDbType.BigInt).Value=grantedExactKey?keys[0].Hobt:-1L;
                        poll.Parameters.Add("@keyResource",SqlDbType.NVarChar,256).Value=grantedExactKey?keys[0].Resource:"";
                        poll.Parameters.Add("@pageHobt",SqlDbType.BigInt).Value=grantedExactPage?pages[0].Hobt:-1L;
                        poll.Parameters.Add("@pageResource",SqlDbType.NVarChar,256).Value=grantedExactPage?pages[0].Resource:"";
                        var deadline=Stopwatch.StartNew();
                        Program.PumpUntil(()=>
                        {
                            bool first=ExactFirstSubmitted();
                            if(!submittedIncomplete&&first)
                            {submittedIncomplete=true;firstSubmittedAfterLastMs=timer.Elapsed.TotalMilliseconds-previousEnter;}
                            if(!nativeKeyWait&&!nativePageWait&&first&&grantedExactKey&&pollError.Length==0)
                                try
                                {
                                    using var waits=poll.ExecuteReader();
                                    if(waits.Read()&&History().Length==0&&ExactFirstSubmitted())
                                    {
                                        nativeKeyWait=waits.GetInt64(0)>0;
                                        nativePageWait=grantedExactPage&&waits.GetInt64(1)>0;
                                        if(nativeKeyWait||nativePageWait)firstBlockedAfterLastMs=timer.Elapsed.TotalMilliseconds-previousEnter;
                                    }
                                }
                                catch(SqlException ex){pollError="wait:"+ex.Number.ToString(CultureInfo.InvariantCulture);}
                            if(!aggregateBeforeAck&&S("_rootSaleMoney") is {} money&&Member(money,"Applied") is int count&&
                                count==accepted.Count&&S("_rootSalePublished") is int published&&published==accepted.Count&&History().Length==0)
                            {aggregateBeforeAck=true;aggregateAfterLastMs=timer.Elapsed.TotalMilliseconds-previousEnter;heldProjection=Member(money,"Document") as EstimateDocument;}
                            return Unsafe()||(nativeKeyWait||nativePageWait)&&submittedIncomplete&&aggregateBeforeAck||deadline.Elapsed>TimeSpan.FromSeconds(8);
                        },"linked quantity30 actual held prefix");
                        // Independent diagnostic: show the actual blocker wait
                        // and wait-side resource/mode/status even if strict
                        // matching was absent. Not a substitute success rule.
                        try
                        {
                            using var detail=new SqlCommand("""
                                SELECT TOP(32) r.wait_type,r.wait_resource,w.resource_type,w.request_mode,w.request_status,
                                    ISNULL(p.index_id,-1),w.resource_description
                                FROM sys.dm_exec_requests r
                                LEFT JOIN sys.dm_tran_locks w ON w.request_session_id=r.session_id AND w.resource_database_id=DB_ID()
                                    AND w.request_status<>N'GRANT'
                                LEFT JOIN sys.partitions p ON p.hobt_id=w.resource_associated_entity_id AND p.object_id=OBJECT_ID(N'dbo.positions')
                                WHERE r.database_id=DB_ID() AND r.blocking_session_id=@@SPID
                                ORDER BY r.session_id,w.resource_type,w.request_mode;
                                """,lockConn,hold){CommandTimeout=2};
                            using var reader=detail.ExecuteReader();
                            var actual=new List<string>();
                            while(reader.Read())
                                actual.Add(string.Join("/",Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?"?":
                                    Convert.ToString(reader.GetValue(i),CultureInfo.InvariantCulture))));
                            blockedLocks=string.Join(";",actual);
                        }
                        catch(SqlException ex){pollError+=(pollError.Length==0?"":";")+"detail:"+ex.Number.ToString(CultureInfo.InvariantCulture);}
                        if(heldProjection is not null)
                        {
                            foreach(var i in accepted)
                            {
                                int system=candidates[i].Row.Source.SystemId;
                                var section=heldProjection.Rows.Single(h=>h.IsSystem&&h.SystemId==system);
                                affected.Add(system);if(section.ParentSystemId is int parent)affected.Add(parent);
                            }
                            var labels=EstimateView.FormatEstimateMoneyLabels(heldProjection,provisional:true);
                            string Actual(string control)=>((TextBlock)page.FindName(control)).Text;
                            heldPaintExact=Actual("TotalText")==labels.Total&&Actual("MaterialsText")==labels.Materials&&Actual("VatText")==labels.Vat&&
                                affected.All(id=>{var section=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==id);
                                    var expectedAmount=heldProjection.Rows.Single(r=>r.IsSystem&&r.SystemId==id).Amount;
                                    return section.OwnsSectionAmountPreview(expectedAmount)&&section.DisplayAmountText==EstimateVisualPolicy.AmountText(expectedAmount);});
                        }
                        held=grantedExactKey&&(nativeKeyWait||grantedExactPage&&nativePageWait)&&
                            submittedIncomplete&&ExactFirstSubmitted()&&pollError.Length==0;
                    }
                }
                finally{hold.Rollback();}
            }
            foreach(var (sample,beforeAck,immediate) in samples)
                Console.WriteLine(FormattableString.Invariant($"LINKED_QTY30_GESTURE index={sample.Slot.Index} root={sample.Slot.Id} ready={sample.Ready} committed={sample.Committed} immediate={immediate} before_ack={beforeAck} initially_visible={sample.InitiallyVisible} scroll_ms={sample.ScrollMs:F2} next_editor_ms={sample.NextMs:F2} enter_ms={sample.EnterMs:F2} reason={sample.Reason} ")+
                    measured[sample.Slot.Index].Evidence);
            var startNext=measured.Values.Select(p=>p.FromEnterStartMs).Where(double.IsFinite).Order().ToArray();
            var returnNext=measured.Values.Select(p=>p.FromEnterReturnMs).Where(double.IsFinite).Order().ToArray();
            static double Percentile(double[] values)=>values.Length==0?double.NaN:values[(int)Math.Ceiling(values.Length*.95)-1];
            Console.WriteLine(FormattableString.Invariant($"LINKED_QTY30_NEXT_AXES count={startNext.Length} start_p95_ms={Percentile(startNext):F2} start_max_ms={(startNext.LastOrDefault(double.NaN)):F2} return_p95_ms={Percentile(returnNext):F2} return_max_ms={(returnNext.LastOrDefault(double.NaN)):F2} strict_start_50ms={startNext.Length==LinkedQtyThirtyCount-1&&startNext.All(ms=>ms<=50d)}"));
            Console.WriteLine($"LINKED_QTY30_LOCK_DIAGNOSTIC granted_exact_key={grantedExactKey} granted_exact_same_hobt_page={grantedExactPage} holder=[{holderLocks}] blocked_requests=[{blockedLocks}] diagnostic_error=[{pollError}]");
            Console.WriteLine(FormattableString.Invariant($"LINKED_QTY30_HELD attempted={samples.Count} admitted={accepted.Count} first_submitted_incomplete={submittedIncomplete} submitted_after_last_ms={firstSubmittedAfterLastMs:F2} exact_native_key_wait={nativeKeyWait} exact_native_page_wait={nativePageWait} first_native_blocked={held} aggregate_before_ack={aggregateBeforeAck} aggregate_paint={heldPaintExact} aggregate_after_last_ms={aggregateAfterLastMs:F2} blocked_after_last_ms={firstBlockedAfterLastMs:F2} no_intergesture_wait=True refusal={refusal}"));

            phase="exact forward receipts and native terminal";
            Wait(Idle,"own actual linked quantity settlement");
            var forwards=History();var prefix=graph;
            Need(forwards.Length==accepted.Count&&History(false).Length==0,"actual accepted prefix and history differ");
            bool scopeDisjoint=true;
            void Add((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
            {
                var (cmd,res)=step;var change=expected[index];var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,res);
                Need(!res.AlreadyRecorded&&cmd.Adapter is SqlEstimateIdentityCommand writer&&writer.IsLinkedRestCopyQuantity&&
                    writer.IsLinkedIndependentQuantity&&cmd.Intent.ProtocolEpoch==epoch&&operations.All(x=>x.Command.Intent.OperationId!=cmd.Intent.OperationId)&&
                    receipt.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray() is [var delta]&&delta.Target==change.Target&&
                    delta.Before.Equals(inverse?change.Desired:change.Expected)&&delta.After.Equals(inverse?change.Expected:change.Desired)&&
                    receipt.GeneratedIdentity is {} payload&&writer.DecodeProof(payload,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent)).Keys.SequenceEqual([change.Target.Id]),
                    "one exact own linked quantity receipt");
                if(!inverse)
                    Need(series!.OwnReceipt((SqlEstimateIdentityCommand)cmd.Adapter,receipt,session,tree!) is {} own&&own.Target==change.Target&&
                        own.Before.Equals(change.Expected)&&own.After.Equals(change.Desired)&&
                        cmd.Intent.Expectations.Any(x=>x.Target==P(change.Target.Id,"linked_qty_rest_copy")&&x.Expected.MatchesNative(candidates[index].Copy)),
                        "native copied root dependency");
                if(!inverse)scopeDisjoint&=operations.All(x=>!x.Command.DomainScope.ConflictsWith(cmd.DomainScope));
                operations.Add(step);
            }
            for(int i=0;i<forwards.Length;i++)
            {Need(accepted[i]==i,"nonconsecutive prefix forbidden");Add(forwards[i],i,false);prefix=prefix.ProjectCell(expected[i]);}
            var terminal=Read(ids); // independently verify graph, all native root/copy ranges and durable receipts in one Snapshot
            bool ExactIdentity(LinkedQtyThirtyNative native,int count)=>opening.Identity.Rows.Count==native.Identity.Rows.Count&&
                opening.Identity.Rows.All(kv=>native.Identity.Rows.TryGetValue(kv.Key,out var row)&&row==
                    (ids.Take(count).Contains(kv.Key)?kv.Value with{Quantity=expected[Array.IndexOf(ids,kv.Key)].Desired}:kv.Value));
            bool Exact(LinkedQtyThirtyNative native,SqlLinkedFinancialGraph.Snapshot want,int count)=>native.Journal==operations.Count&&
                native.Applied==operations.Count&&native.Unique==operations.Count&&native.Clients==(operations.Count==0?0:1)&&
                SqlLinkedFinancialGraph.Same(native.Financial.Graph,want)&&ExactIdentity(native,count)&&native.Rest.Totals==opening.Rest.Totals&&
                S("_scopedCursor") is SqlWriteFeedCursor published&&published.IsSameCompletedCheckpoint(native.Cursor)&&
                S("_estimate") is EstimateDocument current&&current.Totals==native.Parent.Totals;
            bool ExactCopyValues(LinkedQtyThirtyNative native,int count)=>native.Copies is {Length:LinkedQtyThirtyCount}&&
                native.Copies.All(w=>opening.Copies!.Single(x=>x.Root==w.Root) is {} prior&&w.Copy==prior.Copy&&
                    w.NativeValues.Count==prior.NativeValues.Count&&w.NativeValues.All(kv=>prior.NativeValues.TryGetValue(kv.Key,out var value)&&
                        kv.Value.Equals(kv.Key==P(w.Root,"qty")&&Array.IndexOf(ids,w.Root)<count?expected[Array.IndexOf(ids,w.Root)].Desired:value)));
            Need(Exact(terminal,prefix,forwards.Length)&&ExactCopyValues(terminal,forwards.Length),
                "full raw native terminal / unchanged Rest copy / identity / published total mismatch");
            bool retained=S("_scopedEstimateFinancial") is {} currentBasis&&Member(currentBasis,"LinkedQuantities") is QuantitySeries {FromOwnReadback:true};
            bool heldMatchesNative=heldProjection is not null&&heldProjection.Totals==terminal.Parent.Totals&&
                affected.All(id=>heldProjection.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount==terminal.Parent.Rows.Single(h=>h.IsSystem&&h.SystemId==id).Amount);
            Console.WriteLine($"LINKED_QTY30_NATIVE_FORWARD journal={operations.Count} graph={graph.Cells.Count} identity={terminal.Identity.Rows.Count} retained={retained} held_matches_native={heldMatchesNative} rest_unchanged=True scope_disjoint={scopeDisjoint}");

            phase="own actual Undo all proved prefix";
            for(int i=forwards.Length-1;i>=0;i--)
            {
                Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"own Undo unavailable");
                CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
                int remaining=i;
                Wait(()=>Idle()&&History().Length==remaining&&History(false).Length==forwards.Length-remaining,"own inverse");
                Add(History(false)[^1],i,true);
            }
            var restored=Read(ids);
            Need(Exact(restored,graph,0)&&restored.Parent.Totals==opening.Parent.Totals&&ExactCopyValues(restored,0),
                "complete raw linked native/copy/range restore");
            bool all=accepted.Count==LinkedQtyThirtyCount&&samples.Count==LinkedQtyThirtyCount&&samples.All(s=>s.Sample.Committed&&s.BeforeAck&&s.Immediate)&&
                held&&aggregateBeforeAck&&heldPaintExact&&retained&&heldMatchesNative&&scopeDisjoint&&operations.Count==2*LinkedQtyThirtyCount&&refusal is null;
            Console.WriteLine($"LINKED_QTY30_RESULT attempted={samples.Count} admitted={accepted.Count} own_forward={forwards.Length} own_undo={forwards.Length} journal={operations.Count} native_restored=True pass={all}");
            return all?0:1;
        }
        catch(Exception ex)
        {
            Console.WriteLine($"LINKED_QTY30_FAILURE phase={phase} consumed={File.Exists(marker)} operation_count={operations.Count} reason={ex.GetType().Name}: {ex.Message} no_replay=True");
            return 1;
        }
    }
}
