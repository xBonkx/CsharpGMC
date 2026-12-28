using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

// Native 30 real ordinary company Summary price inputs. Each timed input
// owns one distinct physical root and the same exact financial FIFO.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SummaryPriceThirtyFlag="GMC_INPUT_SUMMARY_PRICE_THIRTY";
    private const string SummaryPriceThirtyManifest="GMC_SUMMARY_PRICE_THIRTY_MANIFEST";
    private const string SummaryPriceThirtyDb="GmcSmetaPilot_Test_Dot_SummaryPriceThirty_20261229";
    private const int SummaryPriceThirtyDoc=20066;
    private const int SummaryPriceThirtyEntries=30;
    private sealed record SummaryPriceThirtyFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","summary-price-thirty-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SummaryPriceThirtyStep(bool Group,long[] Ids,string Field,string Input,EstimateView.SummaryRow Row,DataGridColumn Column,
        SqlWriteChange[] Numbers,SqlWriteAppliedChange[] Expected);
    private sealed record SummaryPriceThirtyNative(SqlLinkedFinancialGraph.Snapshot Graph,long Journal,string? Collateral);
    private static void SummaryPriceThirtyNeed(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException("SUMMARY_PRICE_THIRTY "+why+"; no replay");
    }
    private static SummaryPriceThirtyFixture SummaryPriceThirtyTarget(string connection,int document)
    {
        string E(string n)=>Environment.GetEnvironmentVariable(n)??"";
        var parts=E(SummaryPriceThirtyManifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            "GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES",SummaryPriceThirtyFlag};
        SummaryPriceThirtyNeed(parts.Length==5&&document==SummaryPriceThirtyDoc&&E("GMC_COST_DOCUMENT")=="20066"&&E(SummaryPriceThirtyFlag)=="1"&&
            E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&E(n)!=""),"clean explicit isolated native diagnostic");
        if(!Guid.TryParse(parts[2],out var guid)||guid==Guid.Empty||!Guid.TryParse(parts[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("SUMMARY_PRICE_THIRTY invalid native manifest");
        var f=new SummaryPriceThirtyFixture(parts[0],parts[1],guid,parts[3],epoch);
        var cs=new SqlConnectionStringBuilder(connection);
        SummaryPriceThirtyNeed(f.Database==SummaryPriceThirtyDb&&f.Database==cs.InitialCatalog&&f.DataSource.Length>0&&f.DataSource==cs.DataSource&&
            f.Deployment.Length==32&&f.Deployment.All(Uri.IsHexDigit)&&E("GMC_COST_DEPLOYMENT")==f.Deployment&&
            Guid.TryParse(E("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==f.DatabaseGuid&&
            Guid.TryParse(E("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==f.Epoch&&!File.Exists(f.Marker),
            "fresh dedicated manifest required");
        return f;
    }
    internal static void RequireSummaryPriceThirtyTarget(string connection,int document)=>_ = SummaryPriceThirtyTarget(connection,document);

    internal static int RunSummaryPriceThirty(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SummaryPriceThirtyTarget(connection,document);
        SummaryPriceThirtyNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
            "official exact startup lease and ISO build async trace required");
        object? M(object? o,string n)=>o is null?null:Member(o,n);
        object? S(string n)=>M(page,n);
        bool Failed()=>S("_scopedUnresolved") is not null||S("_saveError") is not null||S("_serverConflict") is true||page.HasCellRecovery;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            S(stack) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        string State()
        {
            var burst=S("_scopedCellBurst");
            return $"unsafe={Failed()} conflict={S("_serverConflict")} save_error={S("_saveError") is not null} unresolved={S("_scopedUnresolved") is not null} "+
                $"recovery={M(S("_cellRecovery"),"Count")} queue_blocked={M(S("_scopedQueue"),"Blocked")} awaiting={S("_saveAwaitingReadback")} "+
                $"pending_write={S("_scopedWritePending")} receipts={M(S("_scopedCellReadbacks"),"Count")} running={M(burst,"Running")} "+
                $"accepted={M(M(burst,"Accepted"),"Count")} next={M(burst,"Next")} pending={M(M(burst,"Pending"),"Count")} "+
                $"slots={M(M(burst,"FinancialReservations"),"Count")} readback_failure={M(burst,"ReadbackFailure") is not null} undo={History().Length}";
        }
        void Wait(Func<bool> done,string operation)
        {
            var watch=Stopwatch.StartNew();
            Program.PumpUntil(()=>Failed()||done()||watch.ElapsedMilliseconds>55000,operation);
            SummaryPriceThirtyNeed(!Failed()&&done(),operation+" owner refused or deadline "+State());
        }

        // Full native financial graph and an independent raw digest of every
        // actual document header/system/position/procurement column except
        // the exact selected numeric targets. No names/prices in the digest.
        var changed=new Dictionary<long,string>();
        SummaryPriceThirtyNative Native(bool collateral=false)
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
            var graph=SqlLinkedFinancialGraph.Read(c,tx,document);
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            var journal=(long)q.ExecuteScalar()!;
            string? digest=null;
            if(collateral)
            {
                using var other=new SqlCommand("""
                    SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
                    SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                    SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                    SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                        JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.id;
                    """,c,tx);
                other.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
                using var reader=other.ExecuteReader();
                digest=SqlWriteFingerprint.ComputeEvidence(w=>
                {
                    for(int table=0;table<4;table++)
                    {
                        w.Write(table);w.Write(reader.FieldCount);
                        while(reader.Read())
                        {
                            w.Write(true);
                            string? omitted=table==2?changed.GetValueOrDefault(Convert.ToInt64(reader["id"])):null;
                            for(int i=0;i<reader.FieldCount;i++)
                            {
                                string field=reader.GetName(i);w.Write(field);bool skip=field==omitted;w.Write(skip);
                                if(!skip)SqlNativeValueWitness.WriteEvidence(w,reader,i);
                            }
                        }
                        w.Write(false);
                        if(table<3)SummaryPriceThirtyNeed(reader.NextResult(),"native collateral packet shape");
                    }
                    SummaryPriceThirtyNeed(!reader.NextResult(),"no unexpected native packet");
                });
            }
            tx.Commit();return new(graph,journal,digest);
        }
        Wait(Idle,"original native owner");
        SqlFinancialGraphOriginal opening;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,c,tx);
            check.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=fixture.Database;
            check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
            check.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=fixture.Deployment;
            check.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
            SummaryPriceThirtyNeed(check.ExecuteScalar() is true,"actual SQL identity differs");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SummaryPriceThirtyNeed(cp.Cursor is {IsPartial:false,Version:0}&&cp.Cursor.ProtocolEpoch==fixture.Epoch&&!cp.HistoryLost&&
                opening.Identity is {ContractId:SummaryPriceThirtyDoc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(cp.Cursor),"exact fresh TVINS owner");
            tx.Commit();
        }
        SummaryPriceThirtyNeed(Native().Journal==0&&History().Length==0&&History("_scopedRedo").Length==0,"fresh history/journal");
        var session=(Guid)S("_scopedSession")!;
        SummaryPriceThirtyNeed(session!=Guid.Empty,"actual owned session");
        bool SummaryReady()=>Idle()&&Equals(S("_visibleEstimateMode"),"summary")&&S("SummarySnapshotReady") is true&&
            S("_summaryProjection") is {} projection&&M(projection,"IsPending") is false&&
            S("_summarySearchProjection") is {} search&&M(search,"IsPending") is false&&
            S("_summaryDeferredRows") is null&&S("_summaryPendingView") is null&&
            S("_costSummaryData") is CostSummaryData owned&&S("_summaryAggregateBaseline") is EstimateView.SummaryProjection {Filtered:false} published&&
            published.Shown==owned.Rows.Count&&ReferenceEquals(published.AmountSnapshot.Data,owned)&&ReferenceEquals(published.AmountSnapshot,S("_summaryPublishedAmounts"));
        SummaryPriceThirtyNeed(page.FindName("SummaryModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"actual Summary destination");
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Wait(SummaryReady,"actual unfiltered Summary publication");
        SummaryPriceThirtyNeed(Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("ScopedSummaryUnfiltered") is true,
            "exact default system/document order, unfiltered Summary");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");
        var data=(CostSummaryData)S("_costSummaryData")!;
        var basis=S("_scopedSummaryFinancial");var parentBasis=S("_scopedEstimateFinancial");
        var f=M(basis,"Original") as SqlFinancialGraphOriginal;var p=M(parentBasis,"Original") as SqlFinancialGraphOriginal;
        var roots=M(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var parentRoots=M(parentBasis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var numbers=M(S("_scopedSummaryNumbers"),"Numbers") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        var plans=S("_scopedSummaryPlans") as IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        SummaryPriceThirtyNeed(f is not null&&p is not null&&f.Identity==opening.Identity&&p.Identity==opening.Identity&&
            !f.EstimateCells&&p.EstimateCells&&roots is not null&&parentRoots is not null&&plans is not null&&numbers is not null&&
            identity is {EstimateCells:true}&&identity.Rows.Count==1248&&identity.Owner==opening.Identity&&identity.Nonce==nonce&&
            data.Rows.Count==431&&SqlLinkedFinancialGraph.Same(opening.Graph,p.Graph)&&
            S("_scopedSummaryCursor") is SqlWriteFeedCursor cursor&&S("_scopedCursor") is SqlWriteFeedCursor parent&&
            cursor.IsSameCompletedCheckpoint(parent)&&cursor.ProtocolEpoch==fixture.Epoch&&ReferenceEquals(parent,S("_scopedIdentityCursor")),
            "exact TVINS parent and Summary financial roots/checkpoint");
        var physical=data.Rows.ToDictionary(r=>r.Id);
        var shown=grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
        SummaryPriceThirtyNeed(shown.Where(r=>r.Kind=="pos").Select(r=>r.PositionId).Order().SequenceEqual(physical.Keys.Order())&&
            shown.Where(r=>r.Kind=="pos").All(r=>r.MemberIds.SequenceEqual([r.PositionId])),"complete mounted physical roots, no aggregate-as-input");
        var col=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&c.SortMemberPath=="m_uprice");
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        string[] exactFields=["system_id","parent_id","stage_src","out_of_kp","name","unit","qty","price","purchase_price","work_price","formulas"];
        bool Eligible(EstimateView.SummaryRow row)
        {
            if(row is not {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,SupplierMixed:false,SupplierGroupKey:null,MemberIds:[var id]}||
                id<=0||row.PositionId!=id||!physical.TryGetValue(id,out var native)||
                native is not {ProcurementIdentityKnown:true,NativeProcurementId:>0,FactPrice:null,Fact:false,Kids:false,Work:false,NativeCostValues:{SupplierKnown:true} costs,NativeSaleValues:{} sale}||
                !identity!.Rows.TryGetValue(id,out var raw)||raw is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}||
                identity.HasChildren(id)||SqlEstimateIdentityOriginal.Summary(raw)||raw.Manual.Value is not null||
                Raw(id,"formulas").Value is not (null or "{}")||Raw(id,"qty").Value is not double quantity||
                !double.IsFinite(quantity)||quantity<=0||quantity>100000||Raw(id,"price").Value is not double price||
                !double.IsFinite(price)||price<0||price>1000000000||
                numbers!.TryGetValue((id,"price"),out var n)&&!n.GroupMaterialPriceOnly||
                !roots!.CanReserve(f!,id,"price")||!roots.Operands.TryGetValue(id,out var operand)||
                !plans!.TryGetValue(id,out var plan)||!ReferenceEquals(operand,plan)||operand.ProcurementId!=native.NativeProcurementId||
                operand.Fact.Value is not null||!parentRoots!.Operands.TryGetValue(id,out var parentOperand)||
                !SqlFinancialGraphCommand.SameFinancialRootOperands(parentOperand,operand,requireWorkPrice:false)||
                !raw.Catalog.Equals(operand.Sale.Identity.CatalogId)||
                operand.Quantity?.Equals(Raw(id,"qty"))!=true||!operand.Sale.Price.Equals(Raw(id,"price"))||
                !operand.Plan.Price.Equals(Raw(id,"purchase_price"))||!operand.Plan.Formulas.Equals(Raw(id,"formulas"))||
                !sale.MatchesSaleBefore("qty",Raw(id,"qty"))||!sale.MatchesSaleBefore("price",Raw(id,"price"))||
                !costs.MatchesBefore("purchase_price",Raw(id,"purchase_price"))||!costs.MatchesBefore("cost_price",SqlWriteValue.From(null))||
                raw.System!=row.SystemId||row.SystemId!=native.SystemId||!raw.Name.MatchesNative(row.Name)||!raw.Unit.MatchesNative(row.Unit)||
                row.Name!=native.Name||row.Unit!=native.Unit||row.SupplierRaw!=native.Supplier||
                row.QtyRaw!=NumberText.QtyText(native.Qty)||row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw||
                row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw||
                native.Plan!=native.UCost||SqlMaterialMarkupOriginal.SummaryPlanDisplay(operand.Plan.Price)!=native.Plan||
                Money.FromDouble(quantity)!=native.Qty||Money.FromDouble(price)!=native.UPrice)return false;
            return exactFields.All(field=>f!.Graph.Cells.TryGetValue(Target(id,field),out var v)&&v.Equals(Raw(id,field)));
        }
        // Exact first 30 reviewed native ordinary sale roots of this clean
        // archive. Retain their actual mounted document order; no replacement
        // by a different native root, group, formula or alternate writer.
        long[] reviewed=[57958,58123,57967,57173,57338,57545,58122,81191,57957,58124,
            57968,57973,57174,57337,57365,57544,58121,81192,57356,57362,
            57513,57536,57952,58126,57966,57969,57979,57170,57332,57533];
        var eligible=shown.Where(Eligible).ToArray();
        var candidateSet=reviewed.ToHashSet();
        var candidates=eligible.Where(r=>candidateSet.Contains(r.PositionId)).ToArray();
        // Real writer scope and raw scalar projection only. Never invoke a
        // private WPF editor-admission method to choose the plan or hide a refusal.
        var used=new HashSet<long>();var scopes=new List<SqlWriteScopePlan>();var steps=new List<SummaryPriceThirtyStep>();
        foreach(var row in candidates)
        {
            long id=row.PositionId;double wanted=90000+steps.Count*13;
            while(Raw(id,"price").MatchesNative(wanted))wanted++;
            var input=wanted.ToString("R",CultureInfo.InvariantCulture);
            var change=new SqlWriteChange(Target(id,"price"),Raw(id,"price"),SqlWriteValue.From(wanted));
            if(!roots!.TryProject(f!,id,"price",input,null,out var ticket)||ticket is null||ticket.Previous is not null||ticket.PriceFormulaKey||
                ticket.Change!=change||roots.ReservationScope(f!,ticket) is not {} scope||scopes.Any(s=>s.ConflictsWith(scope))||!used.Add(id))continue;
            scopes.Add(scope);changed.Add(id,"price");
            var formula=Raw(id,"formulas");
            steps.Add(new(false,[id],"price",input,row,col,[change],[new(Target(id,"formulas"),formula,formula),new(change.Target,change.Expected,change.Desired)]));
            if(steps.Count==SummaryPriceThirtyEntries)break;
        }
        Console.WriteLine($"SUMMARY_PRICE_THIRTY_ELIGIBLE native={identity!.Rows.Count} canonical={data.Rows.Count} eligible_in_view={eligible.Length} reviewed_eligible={candidates.Length} selected={steps.Count} purchase_present=True");
        if(steps.Count!=SummaryPriceThirtyEntries)
        {
            SummaryPriceThirtyNeed(!Failed()&&Idle()&&Native().Journal==0&&History().Length==0,"incomplete native eligibility caused no write");
            Console.WriteLine($"NOT_EXERCISED_INSUFFICIENT_NATIVE_ELIGIBILITY requested=30 exact={steps.Count} missing_ids={string.Join(',',reviewed.Where(id=>!used.Contains(id)))} no_marker_or_write=True");
            return 3;
        }
        SummaryPriceThirtyNeed(used.SetEquals(reviewed)&&used.Count==SummaryPriceThirtyEntries&&scopes.Count==SummaryPriceThirtyEntries,"exact reviewed distinct roots and independent typed SQL scopes");
        var baseline=Native(collateral:true);
        SummaryPriceThirtyNeed(baseline.Journal==0&&SqlLinkedFinancialGraph.Same(opening.Graph,baseline.Graph)&&History().Length==0,"no write during exact preflight");
        Console.WriteLine("SUMMARY_PRICE_THIRTY_PLAN inputs=30 physical_sale_values=30 native_groups=False mixed_routes=False");
        (long[] Ids,string Field)[] Reservations()
        {
            var burst=S("_scopedCellBurst");
            if(M(burst,"FinancialRootBasis") is not null&&M(burst,"GroupLane") is null&&
                M(burst,"FinancialReservations") is IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> slots)
                return slots.Select(r=>(new[]{r.Position},r.Field)).ToArray();
            return [];
        }
        bool ExactReserved(int n)
        {
            var slots=Reservations();return slots.Length==n&&slots.Select((r,i)=>r.Field==steps[i].Field&&r.Ids.SequenceEqual(steps[i].Ids)).All(x=>x);
        }
        var samples=steps.Select((step,i)=>new Sample(new(i+1,step.Field,step.Ids[0],true)){Input=step.Input}).ToArray();
        var start=new long[SummaryPriceThirtyEntries];var ready=new long[SummaryPriceThirtyEntries];var enter=new long[SummaryPriceThirtyEntries];var returned=new long[SummaryPriceThirtyEntries];
        var navInitiallyVisible=new bool[SummaryPriceThirtyEntries];var navReady=new bool[SummaryPriceThirtyEntries];
        var navScroll=new double[SummaryPriceThirtyEntries];var navLayout=new double[SummaryPriceThirtyEntries];var navDispatcher=new double[SummaryPriceThirtyEntries];var navTotal=new double[SummaryPriceThirtyEntries];
        var navRequests=new int[SummaryPriceThirtyEntries];var publishedSource=grid.ItemsSource;
        long fenceEnd=0,release=0;int attempts=0,accepted=0,navigationReached=0,locatorFailed=0;bool blocked=false;
        bool ExactViewportOwner(SummaryPriceThirtyStep step) => ReferenceEquals(grid.ItemsSource,publishedSource) &&
            grid.Items.OfType<EstimateView.SummaryRow>().Any(r=>ReferenceEquals(r,step.Row))&&step.Column.Visibility==Visibility.Visible &&
            step.Row.Kind=="pos"&&!step.Row.IsMerged&&step.Ids is [var id]&&step.Row.PositionId==id&&
            step.Row.MemberIds.SequenceEqual(step.Ids)&&physical.TryGetValue(id,out var native)&&native.Name==step.Row.Name&&native.Unit==step.Row.Unit;
        // Before the FIRST click or symbol only, realize the actual expected
        // row and column. WPF ScrollIntoView may post measured layout work;
        // a cached DataGridRow alone is not a clickable viewport cell.
        // No BeginEdit, no synthetic row, no SQL-ACK/idle wait, no retry of
        // an input: once Gesture is called the target is spent.
        bool Locate(int i)
        {
            var step=steps[i];var total=Stopwatch.StartNew();
            try
            {
                if(!ExactViewportOwner(step))return false;
                navInitiallyVisible[i]=ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null;
                if(navInitiallyVisible[i])return navReady[i]=true;
                for(int pass=0;pass<3&&total.ElapsedMilliseconds<=250&&!Failed()&&ExactViewportOwner(step);pass++)
                {
                    navRequests[i]++;
                    long begun=Stopwatch.GetTimestamp();
                    // A realized but clipped row may need its actual native
                    // BringIntoView before the column-specific scroll.
                    if(pass>0&&grid.ItemContainerGenerator.ContainerFromItem(step.Row) is DataGridRow actual&&ReferenceEquals(actual.Item,step.Row))
                        actual.BringIntoView();
                    grid.ScrollIntoView(step.Row,step.Column);
                    navScroll[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    begun=Stopwatch.GetTimestamp();grid.UpdateLayout();
                    navLayout[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)
                        return navReady[i]=true;
                    if(pass==2||total.ElapsedMilliseconds>250)break;
                    // Yield only a real bounded viewport/layout turn, while A
                    // still physically owns its held SQL transaction. We
                    // never wait for Idle() or for a pending SQL operation.
                    begun=Stopwatch.GetTimestamp();
                    var frame=new DispatcherFrame();
                    var timer=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
                    timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
                    timer.Start();
                    try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
                    navDispatcher[i]+=Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                    if(ExactViewportOwner(step)&&ScopedEnterHarness.VisibleCell(grid,step.Row,step.Column) is not null)
                        return navReady[i]=true;
                }
                var realized=grid.ItemContainerGenerator.ContainerFromItem(step.Row) as DataGridRow;
                var content=step.Column.GetCellContent(step.Row);
                var viewport=GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid));
                Console.WriteLine($"SUMMARY_PRICE_THIRTY_LOCATOR index={i+1} requests={navRequests[i]} owner={ExactViewportOwner(step)} row_realized={realized is not null} "+
                    $"row_owner={ReferenceEquals(realized?.Item,step.Row)} row_visible={realized?.IsVisible} "+
                    $"row_intersects={realized is not null&&viewport is not null&&GridViewportOffsets.RowY(realized,viewport,requireIntersection:true) is not null} "+
                    $"content_visible={content?.IsVisible} content_width={content?.ActualWidth} content_height={content?.ActualHeight} "+
                    $"content_in_viewport={content is not null&&viewport?.IsAncestorOf(content)==true}");
                return false;
            }
            finally{navTotal[i]=total.Elapsed.TotalMilliseconds;}
        }
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("""
                    SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK)
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND p.system_id=@sys AND sy.contract_id=@doc
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0;
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=steps[0].Row.SystemId;
                SqlWriteClientAdmission.RequireOwnedFixture(c,tx,nonce);
                foreach(var id in steps[0].Ids){idParam.Value=id;SummaryPriceThirtyNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"real exact first physical row lock");}
                Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
                using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    System.Text.Json.JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,
                        Document=document,Session=session,Plan=steps.Select(s=>new{s.Ids,s.Field}).ToArray(),StartedUtc=DateTime.UtcNow});
                    marker.Flush(true);
                }
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                for(int i=0;i<steps.Count;i++)
                {
                    if(Failed())break;
                    navigationReached=i+1;
                    if(!Locate(i)){locatorFailed=i+1;break;}
                    attempts++;
                    int k=i;start[k]=Stopwatch.GetTimestamp();
                    bool ok=Gesture(grid,steps[k].Row,steps[k].Column,samples[k],()=>ready[k]=Stopwatch.GetTimestamp(),
                        requireVisible:true,enterStarting:()=>enter[k]=Stopwatch.GetTimestamp());
                    returned[k]=Stopwatch.GetTimestamp();
                    if(k==0&&ok)
                    {
                        SummaryPriceThirtyNeed(ExactReserved(1),"first actual financial scalar reservation");
                        // The ONLY deliberate pump between measured inputs:
                        // prove actual SQL A waits, not a mocked delayed task.
                        var fence=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,"actual first SQL writer held");
                        fenceEnd=Stopwatch.GetTimestamp();
                        SummaryPriceThirtyNeed(blocked&&!Failed()&&ExactReserved(1)&&History().Length==0,"actual first writer pending");
                    }
                    if(!ok)break; // no retry, skipped target, ACK wait or fallback
                }
                accepted=Reservations().Length;
                SummaryPriceThirtyNeed(accepted<=attempts&&ExactReserved(accepted)&&History().Length==0,"exact only actual reserved prefix");
                var pending=Native(collateral:true);
                SummaryPriceThirtyNeed(pending.Journal==0&&SqlLinkedFinancialGraph.Same(baseline.Graph,pending.Graph)&&pending.Collateral==baseline.Collateral&&
                    (accepted==0||blocked&&Convert.ToInt32(inspect.ExecuteScalar())>0),"all entries before SQL ACK, actual first physical row native fence");
            }
            finally{release=Stopwatch.GetTimestamp();tx.Rollback();}
        }
        double Ms(long a,long b)=>a>0&&b>=a?Stopwatch.GetElapsedTime(a,b).TotalMilliseconds:double.NaN;
        string SStats(IEnumerable<double> values)
        {
            var a=values.Where(double.IsFinite).Order().ToArray();
            if(a.Length==0)return "n=0";
            double P(double v)=>a[Math.Clamp((int)Math.Ceiling(a.Length*v)-1,0,a.Length-1)];
            return $"n={a.Length}:p50={P(0.5):F2}:p95={P(0.95):F2}:max={a[^1]:F2}";
        }
        foreach(var sample in samples.Take(navigationReached))
        {
            int i=sample.Slot.Index-1;
            Console.WriteLine($"SUMMARY_PRICE_THIRTY_PHASE index={i+1} group={steps[i].Group} members={steps[i].Ids.Length} field={steps[i].Field} "+
                $"reason={(i+1==locatorFailed?"viewport_not_realized_before_input":sample.Reason)} ready={sample.Ready} committed={sample.Committed} initial_visible={navInitiallyVisible[i]} viewport_ready={navReady[i]} "+
                $"nav_requests={navRequests[i]} native_scroll_ms={navScroll[i]:F2} layout_ms={navLayout[i]:F2} viewport_dispatcher_ms={navDispatcher[i]:F2} navigation_total_ms={navTotal[i]:F2} "+
                $"click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} "+
                $"editor_gesture_ms={Ms(start[i],ready[i]):F2} enter_ms={sample.EnterMs:F2} next_from_prev_enter_ms={(i>0?Ms(enter[i-1],ready[i]):double.NaN):F2} "+
                $"includes_explicit_fence={i==1} preview_key_ms={sample.PreviewKeyMs:F2} bubble_key_ms={sample.BubbleKeyMs:F2}");
            if(sample.EditorPhases is {} phases)
                Console.WriteLine($"SUMMARY_PRICE_THIRTY_ROUTED index={i+1} phases="+string.Join('|',phases.Select(phase=>$"{phase.Key}:{phase.Value.Ms:F2}:{phase.Value.Count}")));
        }
        var warm=samples.Take(attempts).Skip(1).ToArray();
        int symbolAttempts=samples.Take(attempts).Count(s=>double.IsFinite(s.FirstSymbolMs));
        Console.WriteLine($"SUMMARY_PRICE_THIRTY_PREACK requested=30 viewport_targets={navigationReached} locator_failed_index={locatorFailed} "+
            $"gesture_dispatches={attempts} actual_first_symbol_attempts={symbolAttempts} admitted={accepted} first_native_hold={blocked} journal=0 "+
            $"first_explicit_fence_ms={Ms(returned[0],fenceEnd):F2} cold_editor_ms={Ms(start[0],ready[0]):F2} cold_enter_ms={samples[0].EnterMs:F2} "+
            $"warm_enter={SStats(warm.Where(s=>s.Committed).Select(s=>s.EnterMs))} warm_first_symbol={SStats(warm.Where(s=>s.Ready).Select(s=>s.FirstSymbolMs))} "+
            $"warm_native_scroll={SStats(Enumerable.Range(1,Math.Max(0,navigationReached-1)).Where(i=>navRequests[i]>0).Select(i=>navScroll[i]))} "+
            $"warm_navigation={SStats(Enumerable.Range(1,Math.Max(0,navigationReached-1)).Select(i=>navTotal[i]))} "+
            $"normal_next={SStats(Enumerable.Range(2,Math.Max(0,attempts-2)).Select(i=>Ms(enter[i-1],ready[i])))} "+
            $"normal_next_visible={SStats(Enumerable.Range(2,Math.Max(0,attempts-2)).Where(i=>navInitiallyVisible[i]).Select(i=>Ms(enter[i-1],ready[i])))}");
        if(accepted==0)
        {
            SummaryPriceThirtyNeed(!Failed()&&Idle()&&Native().Journal==0&&SqlLinkedFinancialGraph.Same(baseline.Graph,Native().Graph),"empty actual admitted prefix differs");
            Console.WriteLine($"{(locatorFailed>0?"NOT_EXERCISED_VIEWPORT":samples[0].Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED")} "+
                $"SUMMARY_PRICE_THIRTY accepted=0 journal=0 locator_failed_index={locatorFailed}");
            return 1;
        }
        Wait(()=>SummaryReady()&&History().Length==accepted,"exact admitted prefix settled");
        long settled=Stopwatch.GetTimestamp();
        var ops=new HashSet<Guid>();
        SqlLinkedFinancialGraph.Snapshot Expected(int count)
        {
            var graph=baseline.Graph;
            foreach(var change in steps.Take(count).SelectMany(s=>s.Numbers))graph=graph.ProjectCell(change);
            return graph;
        }
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var step=steps[i];var intent=h.Command.Intent;var receipt=h.Result.Receipt;
            var expected=inverse?step.Expected.Select(c=>new SqlWriteAppliedChange(c.Target,c.After,c.Before)).ToArray():step.Expected;
            SummaryPriceThirtyNeed(ops.Add(intent.OperationId)&&intent.AtomicGroupId is null && h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} &&
                SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(expected),"exact independent native sale scalar receipt");
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var query=new SqlCommand("SELECT receipt FROM dbo.gmc_write_operations WHERE client_session_id=@s AND operation_id=@o AND outcome=1 AND receipt_version=@v AND request_hash=@h",c);
            query.Parameters.AddWithValue("@s",session);query.Parameters.AddWithValue("@o",intent.OperationId);
            query.Parameters.AddWithValue("@v",SqlWriteReceiptCodec.Version);query.Parameters.AddWithValue("@h",Convert.FromHexString(intent.RequestFingerprint));
            SummaryPriceThirtyNeed(query.ExecuteScalar() is byte[] bytes&&SqlWriteReceiptCodec.Decode(bytes,intent).Changes.SequenceEqual(expected),"durable actual receipt");
        }
        var nativeReadStarted=Stopwatch.GetTimestamp();var post=Native(collateral:true);var nativeReadMs=Stopwatch.GetElapsedTime(nativeReadStarted).TotalMilliseconds;
        var history=History();
        SummaryPriceThirtyNeed(post.Journal==accepted&&post.Collateral==baseline.Collateral&&SqlLinkedFinancialGraph.Same(Expected(accepted),post.Graph),"complete expected native postimage and collateral");
        for(int i=0;i<accepted;i++)
        {
            Verify(history[i],i,false);
            var row=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.Kind=="pos"&&r.PositionId==steps[i].Ids[0]&&r.MemberIds.SequenceEqual(steps[i].Ids));
            SummaryPriceThirtyNeed(MatchesText("price",Displayed(row,"price"),steps[i].Input),"actual canonical price after native readback");
        }
        for(int i=accepted-1;i>=0;i--)
        {
            SummaryPriceThirtyNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid),"no unknown/stranded draft before Undo");
            var undo=(Button)page.FindName("UndoButton");SummaryPriceThirtyNeed(undo.IsEnabled,"actual own inverse available");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>SummaryReady()&&History().Length==left,"own toolbar inverse");
            var after=Native(collateral:i==0);
            SummaryPriceThirtyNeed(History("_scopedRedo").Length==accepted-i&&after.Journal==2*accepted-i&&SqlLinkedFinancialGraph.Same(Expected(i),after.Graph)&&
                (i!=0||after.Collateral==baseline.Collateral),"exact actual inverse prefix and entire original restoration");
            Verify(History("_scopedRedo")[^1],i,true);
        }
        bool pass=attempts==SummaryPriceThirtyEntries&&symbolAttempts==SummaryPriceThirtyEntries&&accepted==SummaryPriceThirtyEntries&&samples.All(s=>s.Committed);
        string classification=pass?"PASS":locatorFailed>0||samples.Take(attempts).Any(s=>s.Reason=="not_visible")?
            "NOT_EXERCISED_VIEWPORT_PREFIX_RESTORED":"RED_PREFIX_RESTORED";
        Console.WriteLine($"{classification} SUMMARY_PRICE_THIRTY gesture_dispatches={attempts} actual_first_symbol_attempts={symbolAttempts} locator_failed_index={locatorFailed} admitted={accepted} "+
            $"actual_receipts={2*accepted} own_undo={accepted} original_graph_and_collateral_restored=true "+
            $"native_settle_ms_after_release={Ms(release,settled):F2} full_native_read_ms={nativeReadMs:F2} repeat_keys=0");
        return pass?0:1;
    }
}
