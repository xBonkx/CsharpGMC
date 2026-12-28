using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

// A single actual ordinary company KP; no per-input SQL/readback waits. This
// is a delayed-first-SQL adversarial acceptance run, not a natural speed claim.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TvinsEstimate30Flag="GMC_INPUT_TVINS_ESTIMATE_HELD_30";
    private const int Held30Doc=20066,Held30Count=30;
    private const string Held30Db="GmcSmetaPilot_Test_Dot_TvinsEstimate30_20261229BAdaptive";
    private const string Held30Manifest="GMC_TVINS_ESTIMATE_HELD_30_MANIFEST";
    private static readonly Guid Held30Guid=new("832809fd-5d5c-4161-bc38-6a7540d31836");
    private static readonly Guid Held30Epoch=new("4c1467a2-c297-4661-b409-3b627f25de4d");
    private const string Held30Deployment="69dde8c5ddfb4e8bab949d6f8bd0a7b3";
    private static readonly long[] Held30Ids=[57958,58123,57967,57173,57338,57545,58122,81191,57957,58124,
        57968,57973,57174,57337,57365,57544,58121,81192,57356,57362,57513,57536,57952,58126,57966,57969,57979,57170,57332,57533];
    // Independent restore preflight, not values manufactured by the WPF oracle.
    private static readonly double[] Held30RawPrices=[115059,6690,2380,12391.4,1176,15704,11277,18180,115059,6690,
        2380,1716,12391.4,1176,1485,15704,11277,18180,250,1250,11428,12288,29946,6690,1120,1648,2262,4375.4,672,11974];
    private static readonly int[] Held30Systems=[32559,32559,32559,32559,32559,32559,32559,32559,32560,32560,
        32560,32560,32560,32560,32560,32560,32560,32560,32561,32561,32561,32561,32562,32562,32562,32562,32562,32562,32562,32562];

    private sealed record Held30Fixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","tvins-estimate-held30-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private static Held30Fixture RequireHeld30Fixture(string connection,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var fields=Env(Held30Manifest).Split('|');var wire=new SqlConnectionStringBuilder(connection);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){TvinsEstimate30Flag,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("HELD30 "+cause);}
        Need(Env(TvinsEstimate30Flag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            fields.Length==5&&wire.InitialCatalog==Held30Db&&fields[0]==Held30Db&&fields[1]==wire.DataSource&&wire.DataSource=="localhost"&&
            document==Held30Doc&&Env("GMC_COST_DOCUMENT")=="20066"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!=""),"exclusive native TVINS fixture, selector and manifest");
        if(!Guid.TryParse(fields[2],out var guid)||!Guid.TryParse(fields[4],out var epoch)||guid==Guid.Empty||epoch==Guid.Empty)
            throw new InvalidOperationException("HELD30 missing fresh GUID/epoch");
        var fixture=new Held30Fixture(fields[0],fields[1],guid,fields[3],epoch);
        Need(fixture.DatabaseGuid==Held30Guid&&fixture.Epoch==Held30Epoch&&fixture.Deployment==Held30Deployment&&
            fixture.Deployment==Env("GMC_COST_DEPLOYMENT")&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==fixture.DatabaseGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==fixture.Epoch&&
            !File.Exists(fixture.Marker),"fresh single-use approved identity");
        return fixture;
    }

    internal static void ValidateTvinsEstimate30Selector(string connection,int document)
    {
        if(Environment.GetEnvironmentVariable(TvinsEstimate30Flag) is not null)
            _=RequireHeld30Fixture(connection,document);
    }

    private sealed record Held30Frame(SqlFinancialGraphOriginal Native,SqlWriteFeedCursor Cursor,object?[][] Procurement,
        long Journal,long Applied,int Unique,int Clients,bool ReceiptsExact);

    private static int RunTvinsEstimateHeld30(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=RequireHeld30Fixture(connection,document);
        void Need(bool condition,string cause){if(!condition)throw new InvalidOperationException("HELD30 "+cause);}
        object? S(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>page.HasCellRecovery||S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(stack)!).ToArray();
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.Enabled,
            "official runtime startup lease and opt-in trace");
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual KP opening");
        var doc=S("_estimate") as EstimateDocument;var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var basis=S("_scopedEstimateFinancial");var original=basis is null?null:Member(basis,"Original") as SqlFinancialGraphOriginal;
        var series=basis is null?null:Member(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var session=S("_scopedSession") is Guid sid?sid:Guid.Empty;
        var floor=S("_scopedCursor") as SqlWriteFeedCursor;
        Need(!Unsafe()&&doc is {ContractId:Held30Doc,Locked:false,MoneyFromStages:false,SmrMode:"sum",Rows.Count:1338}&&
            identity is not null&&original is not null&&series is not null&&session!=Guid.Empty&&floor is {IsPartial:false,Version:0}&&
            ReferenceEquals(floor,S("_scopedIdentityCursor"))&&identity.Owner==original.Identity&&identity.Nonce==nonce&&
            original.Identity is {ContractId:Held30Doc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
            original.Identity.ProtocolEpoch==fixture.Epoch&&!original.Graph.HasOtherContract&&
            History().Length==0&&History("_scopedRedo").Length==0&&Equals(S("_visibleEstimateMode"),"estimate"),
            "current ordinary company parent native owner");

        var grid=(DataGrid)page.FindName("EstimateGrid");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="price"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        Need(grid.IsLoaded&&grid.IsVisible&&grid.IsEnabled&&!grid.IsReadOnly&&GridViewportOffsets.FindScrollViewer(grid) is not null,
            "actual mounted editable price grid");
        var mounted=grid.Items.Cast<object>().ToArray();
        var counts=mounted.Select(PhysicalId).Where(id=>id>0).GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        bool Candidate(object item)
        {
            if(item is not EditableEstimateRow row||PhysicalId(row)<=0||counts.GetValueOrDefault(row.Id)!=1||
                !identity!.Rows.TryGetValue(row.Id,out var native)||native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}||
                identity.HasChildren(row.Id)||SqlEstimateIdentityOriginal.Summary(native)||native.Manual.Value is not null||
                EstimateStatistics.IsWorkName(row.Name)||!series!.CanReserve(original!,row.Id,"price")||
                !original!.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"price"),out var price)||
                price.Value is not double value||!double.IsFinite(value)||value<0||value>1e8||
                !original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"formulas"),out var rawMap)||
                rawMap.Value is not (null or "" or "{}")||!MatchesText("price",Displayed(row,"price"),Money.FromDouble(value).ToString("0.##",CultureInfo.InvariantCulture)))
                return false;
            return true;
        }
        // Freeze the reviewed first 30 physical rows in actual displayed
        // order. Ordinary system headings may break that span; report each
        // real click or auto-advance and never substitute another target.
        var indexes=Enumerable.Range(0,mounted.Length).Where(i=>Candidate(mounted[i])).ToArray();
        Need(indexes.Length>=Held30Count,"not 30 exact native physically mounted literal roots");
        int best=0,length=0;
        for(int i=0;i<indexes.Length;i++)
        {
            if(i==0||indexes[i]!=indexes[i-1]+1)length=0;
            if(++length>best)best=length;
        }
        var chosen=indexes.Where(i=>Held30Ids.Contains(PhysicalId(mounted[i]))).ToArray();
        Need(chosen.Length==Held30Count&&chosen.Select(i=>PhysicalId(mounted[i])).SequenceEqual(Held30Ids),
            "exact reviewed native first 30 root order not mounted; no substitute");
        var rows=chosen.Select(i=>(EditableEstimateRow)mounted[i]).ToArray();
        long[] ids=rows.Select(r=>(long)r.Id).ToArray();
        var changes=rows.Select((r,i)=>
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,r.Id,"price");
            var from=original!.Graph.Cells[target];
            // Unique exact integer literals, different from each original.
            Need(from.MatchesNative(Held30RawPrices[i])&&r.Source.SystemId==Held30Systems[i],
                "independently reviewed root price/system preimage differs at "+i);
            double desired=850001+i;
            if(from.MatchesNative(desired))desired+=1000;
            return new SqlWriteChange(target,from,SqlWriteValue.From(desired));
        }).ToArray();
        Need(ids.Distinct().Count()==Held30Count&&changes.All(c=>!c.Expected.Equals(c.Desired)),"distinct real native changes");
        string[] literals=changes.Select(c=>((double)c.Desired.Value!).ToString("0",CultureInfo.InvariantCulture)).ToArray();
        Console.WriteLine($"HELD30_PLAN eligible={indexes.Length} longest_actual_contiguous={best} chosen_contiguous={chosen.Zip(chosen.Skip(1)).All(p=>p.Second==p.First+1)} ids={string.Join('|',ids)}");

        Held30Frame ReadFrame(IReadOnlyCollection<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>? owns=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using(var q=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@g)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@d AND p.epoch=@e) THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                q.Parameters.Add("@db",SqlDbType.NVarChar,128).Value=fixture.Database;
                q.Parameters.Add("@g",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
                q.Parameters.Add("@d",SqlDbType.NVarChar,32).Value=fixture.Deployment;
                q.Parameters.Add("@e",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
                Need(q.ExecuteScalar() is true,"actual SQL identity differs");
            }
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var native=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&
                native.Identity==original!.Identity&&!native.Graph.HasOtherContract,"exact native owner/generation");
            var procurement=ClickCommitProcurement(conn,tx,document,ids);
            long journal,applied;int unique,clients;
            using(var q=new SqlCommand("SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations",conn,tx))
            using(var r=q.ExecuteReader())
            {Need(r.Read(),"native journal counts");journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);clients=r.GetInt32(3);}
            bool receipts=true;
            foreach(var step in owns??Array.Empty<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>())
            {
                using var q=new SqlCommand("""
                    SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                        CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,DATALENGTH(notification) AS notification_length,
                        CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                    FROM dbo.gmc_write_operations WHERE operation_id=@op
                    """,conn,tx);
                q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                SqlWriteJournalResult stored;
                using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                    stored=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
                receipts&=stored.State==SqlWriteJournalState.Recorded&&stored.Receipt is {} exact&&
                    step.Result.Receipt is {} receipt&&exact.Changes.SequenceEqual(receipt.Changes);
            }
            tx.Commit();return new(native,checkpoint.Cursor,procurement,journal,applied,unique,clients,receipts);
        }
        var before=ReadFrame();
        Need(before.Journal==0&&before.Applied==0&&floor!.IsSameCompletedCheckpoint(before.Cursor)&&
            SqlLinkedFinancialGraph.Same(before.Native.Graph,original!.Graph)&&changes.All(c=>before.Native.Graph.Cells[c.Target].Equals(c.Expected)),
            "fresh native graph, actual raw company literal preimages and J0");
        var marker=fixture.Marker;Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            System.Text.Json.JsonSerializer.Serialize(file,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,Document=document,
                Session=session,Positions=ids,StartedUtc=DateTime.UtcNow});
            file.Flush(true);
        }

        // Hold one actual independent root without DML, against its exact
        // document system. All edits below are real single click, first symbol,
        // routed composition and native Enter. Never wait for idle per cell.
        int attempts=0,accepted=0,painted=0,auto=0,manualScroll=0;
        DispatcherOperation? originalKickoff=null;
        bool exactKickoffPinned=false;
        DispatcherPriority? kickoffPriorityBefore=null;
        DispatcherOperationStatus? kickoffStatusBefore=null;
        double previousEnter=double.NaN;long previousEnterStart=0,previousEnterReturn=0;
        var enterTimes=new List<double>();var nextTimes=new List<double>();var returnTimes=new List<double>();
        var firstTimes=new List<double>();var scrollTimes=new List<double>();
        var buffered=new List<(int Index,long Id,bool Committed,bool Paint,bool PreAck,bool Auto,double Scroll,double Click,double First,double Enter,double Next,HeldThirtyPhases Timing)>(Held30Count);
        string? refusalObservation=null;
        var owner=grid.ItemsSource;var span=Stopwatch.StartNew();
        using(var holdConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var holdTransaction=holdConnection.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using(var hold=new SqlCommand("SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=@id AND system_id=@system AND parent_id IS NULL AND stage_src IS NULL",holdConnection,holdTransaction){CommandTimeout=3})
                {
                    hold.Parameters.Add("@id",SqlDbType.BigInt).Value=ids[0];
                    hold.Parameters.Add("@system",SqlDbType.BigInt).Value=rows[0].Source.SystemId;
                    Need(Convert.ToInt64(hold.ExecuteScalar())==ids[0],"actual read-only first root lock");
                }
                try
                {
                for(int i=0;i<Held30Count;i++)
                {
                    attempts++;
                    var row=rows[i];var target=changes[i].Target;var text=literals[i];
                    Need(!Unsafe()&&History().Length==0&&ReferenceEquals(owner,grid.ItemsSource)&&
                        ReferenceEquals(grid.Items[chosen[i]],row),"WPF owner drift before "+i);
                    var (cell,nav)=ObserveHeldThirtyViewport(grid,row,col);
                    var timing=new HeldThirtyPhases(nav);
                    // Preserve the original native+explicit-layout scroll
                    // phase, with the extra locator and observer reported apart.
                    double scroll=nav.NativeScrollMs+nav.ExplicitLayoutMs;
                    if(!nav.InitiallyVisible)manualScroll++;
                    scrollTimes.Add(scroll);
                    Need(cell is not null,"actual cell realization failed "+i);
                    bool automatic=i>0&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&cell!.IsKeyboardFocusWithin;
                    var click=Stopwatch.StartNew();
                    if(!automatic)GridEditingChecks.Click(cell!,1);else auto++;
                    var clickMs=click.Elapsed.TotalMilliseconds;timing.ClickMs=clickMs;
                    bool Current()=>ReferenceEquals(owner,grid.ItemsSource)&&ReferenceEquals(grid.CurrentCell.Item,row)&&
                        ReferenceEquals(grid.CurrentCell.Column,col)&&ReferenceEquals(cell!.DataContext,row);
                    Need(Current()&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,
                        "single selection not clean "+i);
                    DataGridBeginningEditEventArgs? begun=null;
                    void NativeBegin(object? _,DataGridBeginningEditEventArgs e)
                    {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))begun=e;}
                    grid.BeginningEdit+=NativeBegin;
                    var keyAt=Stopwatch.GetTimestamp();var first=Stopwatch.StartNew();TextCompositionEventArgs typed;
                    try{typed=GridEditingChecks.TypeAtCell(cell,text[..1]);}
                    finally{grid.BeginningEdit-=NativeBegin;}
                    double firstMs=first.Elapsed.TotalMilliseconds;firstTimes.Add(firstMs);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    bool ready=typed.Handled&&begun is {Cancel:false}&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&
                        editor.Text==text[..1]&&Current()&&History().Length==0;
                    var readyAt=Stopwatch.GetTimestamp();timing.FirstSymbolMs=HeldThirtyElapsed(keyAt,readyAt);
                    timing.FromEnterStartMs=HeldThirtyElapsed(previousEnterStart,readyAt);
                    timing.FromEnterReturnMs=HeldThirtyElapsed(previousEnterReturn,readyAt);
                    // The original strict metric remains start-of-Enter to
                    // next editor. The return axis is additional evidence.
                    double nextMs=i==0?double.NaN:span.Elapsed.TotalMilliseconds-previousEnter;
                    if(i>0){nextTimes.Add(nextMs);returnTimes.Add(timing.FromEnterReturnMs);}
                    if(!ready)
                    {
                        refusalObservation=$"HELD30_REFUSAL index={i+1} ready=false native_begin={begun is not null} canceled={begun?.Cancel} first_ms={firstMs:F2} native_flags={GridEditInteraction.NativeReadbackEditorFlags(grid,GridEditInteraction.EditingCellContent(grid)):X4} "+timing.Evidence;
                        break; // no retry of refused/uncertain raw input
                    }
                    if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
                    Need(Current()&&ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))&&
                        MatchesText("price",editor!.Text,text),"routed composition owner mismatch "+i);
                    int commitEvents=0;bool canceled=false;
                    void End(object? _,DataGridCellEditEndingEventArgs e)
                    {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commitEvents++;canceled|=e.Cancel;}}
                    grid.CellEditEnding+=End;
                    previousEnter=span.Elapsed.TotalMilliseconds;var enter=Stopwatch.StartNew();previousEnterStart=Stopwatch.GetTimestamp();
                    try{ScopedEnterHarness.Enter(grid);}
                    finally{previousEnterReturn=Stopwatch.GetTimestamp();grid.CellEditEnding-=End;}
                    double enterMs=enter.Elapsed.TotalMilliseconds;enterTimes.Add(enterMs);
                    bool committed=commitEvents==1&&!canceled&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                    bool immediate=MatchesText("price",Displayed(row,"price"),text);
                    // Observe the first native operation just once. The test
                    // never changes its priority, pumps for it or posts work.
                    if(i==0 && committed && S("_scopedCellBurst") is {} firstBurst &&
                        Member(firstBurst,"FinancialRootKickoff") is {} pending && Member(pending,"Operation") is DispatcherOperation operation)
                    {
                        originalKickoff=operation;
                        exactKickoffPinned=ReferenceEquals(Member(pending,"Tail"),Member(firstBurst,"Preparation")) &&
                            ReferenceEquals(operation.Dispatcher,grid.Dispatcher);
                        kickoffPriorityBefore=operation.Priority;
                        kickoffStatusBefore=operation.Status;
                    }
                    buffered.Add((i+1,target.Id,committed,immediate,History().Length==0,automatic,scroll,clickMs,firstMs,enterMs,nextMs,timing));
                    if(!committed||Unsafe())break;
                    accepted++;if(immediate)painted++;
                }
                }
                finally
                {
                    // Preserve each observation even on a fail-closed exit,
                    // but do not place console I/O between real routed gestures.
                    foreach(var x in buffered)
                        Console.WriteLine($"HELD30_INPUT index={x.Index} id={x.Id} admitted={x.Committed} paint={x.Paint} pre_ack={x.PreAck} auto={x.Auto} scroll_ms={x.Scroll:F2} click_ms={x.Click:F2} first_ms={x.First:F2} enter_ms={x.Enter:F2} next_ms={x.Next:F2} "+x.Timing.Evidence);
                    if(refusalObservation is not null)Console.WriteLine(refusalObservation);
                }
                Need(attempts==Held30Count&&accepted==Held30Count&&History().Length==0&&!Unsafe(),"30 real routed admissions while first SQL held");
                // Prove actual SQL's lock wait AND exact local reservations;
                // local presentation alone is not evidence that SQL is pending.
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",holdConnection,holdTransaction){CommandTimeout=2};
                bool blocked=false;var wait=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||wait.ElapsedMilliseconds>=3000,"actual native worker blocked on first row");
                var burst=S("_scopedCellBurst");
                var reservations=burst is null?null:Member(burst,"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>;
                using var journalConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var j=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",journalConnection);
                Need(blocked&&!Unsafe()&&reservations is not null&&reservations.Select(r=>r.Change).SequenceEqual(changes)&&
                    Member(burst!,"GroupLane") is null&&History().Length==0&&(long)j.ExecuteScalar()! ==0L,
                    "exact 30 independent native reservations and first worker blocked, real J0");
                Console.WriteLine($"HELD30_PREACK attempts={attempts} admitted={accepted} paint={painted} exact_reservations={Held30Count} journal=0 sql_blocked=true real_clicks={Held30Count-auto} native_auto={auto} manual_scroll={manualScroll}");
            }
            finally{holdTransaction.Rollback();} // read-only row lock; release exactly once
        }

        var settlement=Stopwatch.StartNew();
        Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==Held30Count,"30 durable native receipts after read-only lock released");
        Need(!Unsafe()&&Idle(),"postimage unsettled/unknown; never replay");
        var forward=History();var seen=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var change=changes[i];var formula=new SqlWriteTarget(SqlWriteEntity.Position,change.Target.Id,"formulas");
            var map=before.Native.Graph.Cells[formula];var intent=h.Command.Intent;var receipt=h.Result.Receipt;
            SqlWriteAppliedChange[] exact=[new(formula,map,map),new(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)];
            Need((inverse||h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&
                seen.Add(intent.OperationId)&&intent.AtomicGroupId is null&&!h.Result.AlreadyRecorded&&
                SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(exact),
                "exact own formula witness and literal receipt "+i+" inverse="+inverse);
        }
        bool FrameMatches(Held30Frame frame,bool restored,long journal)
        {
            var expected=restored?new Dictionary<SqlWriteTarget,SqlWriteValue>():changes.ToDictionary(x=>x.Target,x=>x.Desired);
            var a=before.Native.Graph;var b=frame.Native.Graph;
            return a.OwnerId==b.OwnerId&&!b.HasOtherContract&&a.Cells.Count==b.Cells.Count&&
                a.Cells.All(p=>b.Cells.TryGetValue(p.Key,out var value)&&value.Equals(expected.GetValueOrDefault(p.Key,p.Value)))&&
                SameClickProcurement(before.Procurement,frame.Procurement)&&frame.ReceiptsExact&&
                frame.Journal==journal&&frame.Applied==journal&&frame.Unique==journal&&frame.Clients==1&&
                S("_scopedCursor") is SqlWriteFeedCursor published&&published.IsSameCompletedCheckpoint(frame.Cursor);
        }
        Need(forward.Length==Held30Count&&History("_scopedRedo").Length==0,"exact forward history");
        for(int i=0;i<Held30Count;i++)VerifyReceipt(forward[i],i,false);
        var after=ReadFrame(forward);
        Need(FrameMatches(after,false,Held30Count),"native full graph+procurements+durable receipt postimage differs");
        Console.WriteLine($"HELD30_FORWARD receipts={forward.Length} graph_cells={after.Native.Graph.Cells.Count} durable={after.ReceiptsExact} settle_after_release_ms={settlement.Elapsed.TotalMilliseconds:F2}");

        // No inverse on a failed or uncertain run. One real Undo per known
        // operation, through the actual toolbar, with no synthetic restoration.
        for(int i=Held30Count-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");
            Need(!Unsafe()&&Idle()&&undo.IsVisible&&undo.IsEnabled&&History().Length==i+1,"own Undo unavailable "+i);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Unsafe()||Idle()&&History().Length==i&&History("_scopedRedo").Length==Held30Count-i,"own authoritative inverse "+i);
            Need(!Unsafe()&&Idle(),"inverse unresolved/failed "+i);
            VerifyReceipt(History("_scopedRedo")[^1],i,true);
        }
        var reversed=History("_scopedRedo");
        var terminal=ReadFrame(forward.Concat(reversed).ToArray());
        Need(History().Length==0&&reversed.Length==Held30Count&&seen.Count==Held30Count*2&&FrameMatches(terminal,true,Held30Count*2),
            "complete native preimage and exact 60 durable own receipts not restored");
        double P95(IEnumerable<double> values)
        {var a=values.Order().ToArray();return a[(int)Math.Ceiling(a.Length*.95)-1];}
        Console.WriteLine($"HELD30_TERMINAL attempts={attempts} admitted={accepted} painted={painted} own_forward={forward.Length} own_undo={reversed.Length} durable={terminal.ReceiptsExact} graph_restored=true journal={terminal.Journal} enter_p95_ms={P95(enterTimes):F2} enter_max_ms={enterTimes.Max():F2} next_editor_p95_ms={P95(nextTimes):F2} next_editor_max_ms={nextTimes.Max():F2} first_warm_p95_ms={P95(firstTimes.Skip(1)):F2} scroll_p95_ms={P95(scrollTimes):F2} all_pre_ack=true no_replay=true");
        var exactStartTimes=buffered.Select(x=>x.Timing.FromEnterStartMs).Where(double.IsFinite).ToArray();
        Console.WriteLine(FormattableString.Invariant($"HELD30_NEXT_AXES count={exactStartTimes.Length} start_p95_ms={P95(exactStartTimes):F2} start_max_ms={exactStartTimes.Max():F2} return_p95_ms={P95(returnTimes):F2} return_max_ms={returnTimes.Max():F2} strict_start_50ms={exactStartTimes.Length==Held30Count-1&&exactStartTimes.All(ms=>ms<=50d)}"));
        bool examined=exactKickoffPinned && kickoffPriorityBefore==DispatcherPriority.Background && kickoffStatusBefore==DispatcherOperationStatus.Pending;
        bool unexpected=examined && originalKickoff!.Priority!=DispatcherPriority.Background;
        Console.WriteLine($"HELD30_ADAPTIVE_KICKOFF exact_pin={exactKickoffPinned} before={kickoffPriorityBefore?.ToString()??"none"}/{kickoffStatusBefore?.ToString()??"none"} terminal_priority={originalKickoff?.Priority.ToString()??"none"} terminal_status={originalKickoff?.Status.ToString()??"none"} outcome={(!examined?"not_exercised":unexpected?"unexpected_priority_change":"same_tab_not_promoted")}");
        return painted==Held30Count&&!unexpected?0:1; // only after own exact inverses/J60
    }
}
