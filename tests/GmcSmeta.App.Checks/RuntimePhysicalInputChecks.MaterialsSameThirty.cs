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

// Native 30-entry mixed Same campaign. Each selected key/physical root is
// independent. Repeated keys are deliberately NOT counted in this mixed
// campaign: the existing typed mixed command proof forbids overlap.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string MaterialsSameThirtyFlag="GMC_INPUT_MATERIALS_SAME_THIRTY";
    private const string ThirtyManifest="GMC_MATERIALS_SAME_THIRTY_MANIFEST";
    private const string ThirtyDb="GmcSmetaPilot_Test_Dot_MaterialsSameThirty_20261229B";
    private const int ThirtyDoc=20066;
    private const int ThirtyGroupCount=10,ThirtyEntries=30;
    private sealed record ThirtyFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","materials-same-thirty-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record ThirtyStep(bool Group,long[] Ids,string Field,string Input,EstimateView.MaterialsRow Row,DataGridColumn Column,
        SqlWriteChange[] Numbers,SqlWriteAppliedChange[] Expected);
    private sealed record ThirtyNative(SqlLinkedFinancialGraph.Snapshot Graph,long Journal,string? Collateral);
    private static void ThirtyNeed(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException("MATERIALS_SAME_THIRTY "+why+"; no replay");
    }
    private static ThirtyFixture ThirtyTarget(string connection,int document)
    {
        string E(string n)=>Environment.GetEnvironmentVariable(n)??"";
        var parts=E(ThirtyManifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            "GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES",MaterialsSameThirtyFlag};
        ThirtyNeed(parts.Length==5&&document==ThirtyDoc&&E("GMC_COST_DOCUMENT")=="20066"&&E(MaterialsSameThirtyFlag)=="1"&&
            E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&E(n)!=""),"clean explicit isolated native diagnostic");
        if(!Guid.TryParse(parts[2],out var guid)||guid==Guid.Empty||!Guid.TryParse(parts[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("MATERIALS_SAME_THIRTY invalid native manifest");
        var f=new ThirtyFixture(parts[0],parts[1],guid,parts[3],epoch);
        var cs=new SqlConnectionStringBuilder(connection);
        ThirtyNeed(f.Database==ThirtyDb&&f.Database==cs.InitialCatalog&&f.DataSource.Length>0&&f.DataSource==cs.DataSource&&
            f.Deployment.Length==32&&f.Deployment.All(Uri.IsHexDigit)&&E("GMC_COST_DEPLOYMENT")==f.Deployment&&
            Guid.TryParse(E("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==f.DatabaseGuid&&
            Guid.TryParse(E("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==f.Epoch&&!File.Exists(f.Marker),
            "fresh dedicated manifest required");
        return f;
    }
    internal static void RequireMaterialsSameThirtyTarget(string connection,int document)=>_ = ThirtyTarget(connection,document);

    private static int RunMaterialsSameThirty(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=ThirtyTarget(connection,document);
        ThirtyNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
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
                $"slots={M(M(M(burst,"GroupLane"),"Reservations"),"Count")} readback_failure={M(burst,"ReadbackFailure") is not null} undo={History().Length}";
        }
        void Wait(Func<bool> done,string operation)
        {
            var watch=Stopwatch.StartNew();
            Program.PumpUntil(()=>Failed()||done()||watch.ElapsedMilliseconds>55000,operation);
            ThirtyNeed(!Failed()&&done(),operation+" owner refused or deadline "+State());
        }

        // Full native financial graph and an independent raw digest of every
        // actual document header/system/position/procurement column except
        // the exact selected numeric targets. No names/prices in the digest.
        var changed=new Dictionary<long,string>();
        ThirtyNative Native(bool collateral=false)
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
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
                        if(table<3)ThirtyNeed(reader.NextResult(),"native collateral packet shape");
                    }
                    ThirtyNeed(!reader.NextResult(),"no unexpected native packet");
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
            ThirtyNeed(check.ExecuteScalar() is true,"actual SQL identity differs");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            ThirtyNeed(cp.Cursor is {IsPartial:false,Version:0}&&cp.Cursor.ProtocolEpoch==fixture.Epoch&&!cp.HistoryLost&&
                opening.Identity is {ContractId:ThirtyDoc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(cp.Cursor),"exact fresh TVINS owner");
            tx.Commit();
        }
        ThirtyNeed(Native().Journal==0&&History().Length==0&&History("_scopedRedo").Length==0,"fresh history/journal");
        var session=(Guid)S("_scopedSession")!;
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Wait(()=>Idle()&&S("_materialsData") is CostMaterialsData,"open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");var button=(Button)panel.FindName("MaterialsGroupingButton");
        ThirtyNeed(button.IsEnabled&&button.IsLoaded&&button.IsVisible&&Equals(S("_materialsMode"),"kp")&&
            Equals(S("_materialsSort"),"kp")&&((TextBox)panel.FindName("MaterialsSearch")).Text=="","actual default Materials toolbar");
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
            .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,button));
        try{menu.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
        finally{menu.IsOpen=false;}
        Wait(()=>Idle()&&Equals(S("_materialsMode"),"same")&&grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.IsGroup),
            "actual Same projection");
        var data=(CostMaterialsData)S("_materialsData")!;
        var basis=S("_scopedMaterialsFinancial");
        var f=M(basis,"Original") as SqlFinancialGraphOriginal;
        var roots=M(basis,"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        var numbers=M(basis,"GroupPrices") as IReadOnlyDictionary<(long,string),SqlScopedNumericCell>;
        var identity=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        ThirtyNeed(f is not null&&f.Identity==opening.Identity&&!f.EstimateCells&&roots is not null&&numbers is not null&&identity is not null&&
            identity.Owner==opening.Identity&&identity.Nonce==nonce&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor cursor&&
            S("_scopedCursor") is SqlWriteFeedCursor parent&&cursor.IsSameCompletedCheckpoint(parent)&&cursor.ProtocolEpoch==fixture.Epoch&&
            ReferenceEquals(parent,S("_scopedIdentityCursor")),"exact native current group+physical role");
        var physical=data.Positions.ToDictionary(p=>p.Id);
        var groups=data.Positions.Where(p=>p.ParentId is null).ToLookup(p=>MaterialsMerge.IdentityKey(p.Name,p.Unit));
        var nativeGroups=identity!.Rows.Values.Where(r=>r.Parent is null&&r.Outside!=true)
            .ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        SqlWriteValue Raw(long id,string field)=>opening.Graph.Cells[Target(id,field)];
        string[] exactFields=["system_id","parent_id","stage_src","out_of_kp","name","unit","qty","price","purchase_price","work_price","formulas"];
        bool Common(long id)
        {
            if(!physical.TryGetValue(id,out var source)||source is not {ParentId:null,Work:false,IsAreaSummary:false,Fact:null}||
                !identity.Rows.TryGetValue(id,out var row)||row is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false}||
                identity.HasChildren(id)||SqlEstimateIdentityOriginal.Summary(row)||data.Positions.Any(p=>p.ParentId==id)||
                source.NativeSaleValues is not {} sale||source.NativeCostValues is not {SupplierKnown:true} costs||
                Raw(id,"formulas").Value is not (null or "{}"))return false;
            return exactFields.All(field=>f!.Graph.Cells.TryGetValue(Target(id,field),out var raw)&&raw.Equals(Raw(id,field)))&&
                row.System==source.SystemId&&(row.Name.Value as string??"")==source.Name&&(row.Unit.Value as string??"")==source.Unit&&
                sale.MatchesSaleBefore("qty",Raw(id,"qty"))&&sale.MatchesSaleBefore("price",Raw(id,"price"))&&
                costs.MatchesBefore("purchase_price",Raw(id,"purchase_price"))&&costs.MatchesBefore("cost_price",SqlWriteValue.From(null));
        }
        bool FiniteRaw(long id,string field)=>Raw(id,field).Value is double v&&double.IsFinite(v)&&v>=0&&v<1000000000;
        bool GroupNumber(long id,string field)
        {
            if(!Common(id)||!FiniteRaw(id,field)||!numbers!.TryGetValue((id,field),out var cell)||
                !cell.GroupMaterialPriceOnly||cell.Identity.NumericOwner!=identity.Owner||cell.PositionId!=id||
                cell.Identity.ProtocolEpoch!=fixture.Epoch||cell.Identity.SystemId!=physical[id].SystemId||
                cell.Identity.ObjectId!=10016||cell.ContractId!=document||
                (cell.Identity.Name.Value as string??"")!=physical[id].Name||(cell.Identity.Unit.Value as string??"")!=physical[id].Unit||
                !identity.Rows[id].Catalog.Equals(cell.Identity.CatalogId)||!cell.Value.Equals(Raw(id,field))||
                !cell.FormulaEvidence.Equals(SqlFormulaKeyEvidence.Read(Raw(id,"formulas"),field))||
                !SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(cell))return false;
            return SqlPositionNumericPolicy.Column(cell.Field)==field;
        }
        bool Scalar(long id,string field)=>Common(id)&&FiniteRaw(id,field)&&roots!.CanReserve(f!,id,field)&&
            roots.Operands.TryGetValue(id,out var operand)&&operand.ProcurementId==physical[id].NativeProcurementId&&operand.Fact.Value is null&&
            operand.Quantity?.Equals(Raw(id,"qty"))==true&&operand.Sale.Price.Equals(Raw(id,"price"))&&
            operand.Plan.Price.Equals(Raw(id,"purchase_price"));
        var shown=grid.Items.OfType<EstimateView.MaterialsRow>().ToArray();
        long[] Ids(EstimateView.MaterialsRow r)=>r.IsGroup?r.MemberIds.Order().ToArray():[r.PositionId];
        bool Full(EstimateView.MaterialsRow r)
        {
            var ids=Ids(r);
            if(r.Parent is not null||r.IsSystemHeader||r.IsSub||r.IsWork||ids.Any(id=>id<=0)||ids.Distinct().Count()!=ids.Length)return false;
            var key=MaterialsMerge.IdentityKey(r.Name,r.Unit);
            return groups[key].Select(p=>p.Id).Order().SequenceEqual(ids)&&nativeGroups[key].Select(p=>p.Id).Order().SequenceEqual(ids)&&
                (r.IsGroup?ids.Length is >=2 and <=8:!r.HasChildren&&ids.Length==1&&ReferenceEquals(r.Source,physical.GetValueOrDefault(ids[0])));
        }
        var groupRows=shown.Where(r=>r.IsGroup&&Full(r)).ToArray();
        var scalarRows=shown.Where(r=>!r.IsGroup&&Full(r)).ToArray();
        var rowOrder=shown.Select((row,index)=>(row,index)).ToDictionary(p=>p.row,p=>p.index);
        int lastRow=-1;
        // Exact eligibility is unchanged. For the coherent mixed sequence
        // choose the nearest eligible mounted row, not a document-wide jump
        // forced by separate group/quantity/price candidate enumerations.
        IEnumerable<EstimateView.MaterialsRow> Nearby(IEnumerable<EstimateView.MaterialsRow> rows)=>
            lastRow<0?rows:rows.OrderBy(r=>Math.Abs(rowOrder[r]-lastRow)).ThenBy(r=>rowOrder[r]);
        // Preflight eligibility is native/immutable, not a private WPF
        // admission probe. Include only exact complete members and disjoint
        // real group keys; deterministic first eligible mounted row.
        var used=new HashSet<long>();var keys=new HashSet<(string,string)>();
        var steps=new List<ThirtyStep>();
        DataGridColumn Column(string field)=>grid.Columns.Single(c=>Equals(c.Header,field switch{
            "qty"=>"\u041a\u043e\u043b-\u0432\u043e","price"=>"\u0426\u0435\u043d\u0430 \u043a\u043b\u0438\u0435\u043d\u0442\u0443",
            _=>"\u0417\u0430\u043a\u0443\u043f \u0437\u0430 \u0435\u0434."}));
        bool Unused(EstimateView.MaterialsRow r)=>!keys.Contains(MaterialsMerge.IdentityKey(r.Name,r.Unit))&&Ids(r).All(id=>!used.Contains(id));
        void Add(EstimateView.MaterialsRow row,string field,bool group)
        {
            var ids=Ids(row);double wanted=field=="qty"?20+steps.Count:9000+steps.Count*13;
            while(ids.Any(id=>Raw(id,field).MatchesNative(wanted)))wanted++;
            var input=wanted.ToString("R",CultureInfo.InvariantCulture);
            var changes=ids.Select(id=>new SqlWriteChange(Target(id,field),Raw(id,field),SqlWriteValue.From(wanted))).ToArray();
            ThirtyNeed(changes.All(c=>!c.Expected.Equals(c.Desired)),"no no-op count padding");
            var expected=changes.SelectMany(c=>
            {
                var raw=Raw(c.Target.Id,"formulas");
                var witness=group?SqlFormulaKeyEvidence.Read(raw,field):raw;
                return new[]{new SqlWriteAppliedChange(Target(c.Target.Id,group?"formula_"+field:"formulas"),witness,witness),
                    new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)};
            }).ToArray();
            ThirtyNeed(keys.Add(MaterialsMerge.IdentityKey(row.Name,row.Unit))&&ids.All(used.Add),"disjoint complete selected key");
            foreach(var id in ids)changed.Add(id,field);
            steps.Add(new(group,ids,field,input,row,Column(field),changes,expected));
            lastRow=rowOrder[row];
        }
        for(int i=0;i<ThirtyGroupCount;i++)
        {
            var field=i%2==0?"price":"purchase_price";
            var group=Nearby(groupRows).FirstOrDefault(r=>Unused(r)&&Ids(r).All(id=>GroupNumber(id,field)));
            ThirtyNeed(group is not null,$"preflight only {steps.Count} exact eligible slots; no edit or marker");
            Add(group!,field,true);
            var qty=Nearby(scalarRows).FirstOrDefault(r=>Unused(r)&&Scalar(r.PositionId,"qty"));
            ThirtyNeed(qty is not null,$"preflight only {steps.Count} exact eligible slots; no edit or marker");
            Add(qty!,"qty",false);
            var sale=Nearby(scalarRows).FirstOrDefault(r=>Unused(r)&&Scalar(r.PositionId,"price"));
            ThirtyNeed(sale is not null,$"preflight only {steps.Count} exact eligible slots; no edit or marker");
            Add(sale!,"price",false);
        }
        ThirtyNeed(steps.Count==ThirtyEntries&&used.Count<=100&&keys.Count==ThirtyEntries&&
            steps.Count(s=>s.Group&&s.Field=="price")==5&&steps.Count(s=>s.Group&&s.Field=="purchase_price")==5&&
            steps.Count(s=>!s.Group&&s.Field=="qty")==10&&steps.Count(s=>!s.Group&&s.Field=="price")==10,"exact 30 real values and bounded native membership");
        var baseline=Native(collateral:true);
        ThirtyNeed(baseline.Journal==0&&SqlLinkedFinancialGraph.Same(opening.Graph,baseline.Graph)&&History().Length==0,
            "grouping and native preflight did not write");
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            System.Text.Json.JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,
                Document=document,Session=session,Plan=steps.Select(s=>new{s.Group,s.Ids,s.Field}).ToArray(),StartedUtc=DateTime.UtcNow});
            marker.Flush(true);
        }
        Console.WriteLine($"MATERIALS_SAME_THIRTY_PLAN inputs=30 groups=10 singleton=20 physical_members={used.Count} complete_group_rows={groupRows.Length} complete_singleton_rows={scalarRows.Length} repeat_keys=0");

        (long[] Ids,string Field)[] Reservations()
        {
            var burst=S("_scopedCellBurst");
            if(M(burst,"GroupLane") is {} lane&&M(lane,"Reservations") is System.Collections.IEnumerable slots)
                return slots.Cast<object>().Select(r=>((long[])M(r,"MemberIds")!, (string)M(r,"Field")!)).ToArray();
            return [];
        }
        bool ExactReserved(int n)
        {
            var slots=Reservations();
            return slots.Length==n&&slots.Select((r,i)=>r.Field==steps[i].Field&&r.Ids.SequenceEqual(steps[i].Ids)).All(x=>x);
        }
        var samples=steps.Select((step,i)=>new Sample(new(i+1,step.Field,step.Ids[0],true)){Input=step.Input}).ToArray();
        var start=new long[ThirtyEntries];var ready=new long[ThirtyEntries];var enter=new long[ThirtyEntries];var returned=new long[ThirtyEntries];
        var navInitiallyVisible=new bool[ThirtyEntries];var navReady=new bool[ThirtyEntries];
        var navScroll=new double[ThirtyEntries];var navLayout=new double[ThirtyEntries];var navDispatcher=new double[ThirtyEntries];var navTotal=new double[ThirtyEntries];
        var navRequests=new int[ThirtyEntries];var publishedSource=grid.ItemsSource;
        long fenceEnd=0,release=0;int attempts=0,accepted=0,navigationReached=0,locatorFailed=0;bool blocked=false;
        bool ExactViewportOwner(ThirtyStep step) => ReferenceEquals(grid.ItemsSource,publishedSource) &&
            grid.Items.Contains(step.Row) && step.Column.Visibility==Visibility.Visible &&
            (step.Group?step.Row.IsGroup&&step.Row.MemberIds.Order().SequenceEqual(step.Ids):
                !step.Row.IsGroup&&step.Ids is [var id]&&step.Row.PositionId==id&&ReferenceEquals(step.Row.Source,physical[id]));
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
                Console.WriteLine($"MATERIALS_SAME_THIRTY_LOCATOR index={i+1} requests={navRequests[i]} owner={ExactViewportOwner(step)} row_realized={realized is not null} "+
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
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.id=@id AND sy.contract_id=@doc
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0;
                    """,c,tx){CommandTimeout=3};
                hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);
                foreach(var id in steps[0].Ids){idParam.Value=id;ThirtyNeed(Convert.ToInt64(hold.ExecuteScalar())==id,"real complete first group row lock");}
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
                        ThirtyNeed(ExactReserved(1),"first actual group reservation");
                        // The ONLY deliberate pump between measured inputs:
                        // prove actual SQL A waits, not a mocked delayed task.
                        var fence=Stopwatch.StartNew();
                        Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||fence.ElapsedMilliseconds>3000,"actual first SQL writer held");
                        fenceEnd=Stopwatch.GetTimestamp();
                        ThirtyNeed(blocked&&!Failed()&&ExactReserved(1)&&History().Length==0,"actual first writer pending");
                    }
                    if(!ok)break; // no retry, skipped target, ACK wait or fallback
                }
                accepted=Reservations().Length;
                ThirtyNeed(accepted<=attempts&&ExactReserved(accepted)&&History().Length==0,"exact only actual reserved prefix");
                var pending=Native(collateral:true);
                ThirtyNeed(pending.Journal==0&&SqlLinkedFinancialGraph.Same(baseline.Graph,pending.Graph)&&pending.Collateral==baseline.Collateral&&
                    (accepted==0||blocked&&Convert.ToInt32(inspect.ExecuteScalar())>0),"all entries before SQL ACK, actual first row/group native fence");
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
            Console.WriteLine($"MATERIALS_SAME_THIRTY_PHASE index={i+1} group={steps[i].Group} members={steps[i].Ids.Length} field={steps[i].Field} "+
                $"reason={(i+1==locatorFailed?"viewport_not_realized_before_input":sample.Reason)} ready={sample.Ready} committed={sample.Committed} initial_visible={navInitiallyVisible[i]} viewport_ready={navReady[i]} "+
                $"nav_requests={navRequests[i]} native_scroll_ms={navScroll[i]:F2} layout_ms={navLayout[i]:F2} viewport_dispatcher_ms={navDispatcher[i]:F2} navigation_total_ms={navTotal[i]:F2} "+
                $"click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} "+
                $"editor_gesture_ms={Ms(start[i],ready[i]):F2} enter_ms={sample.EnterMs:F2} next_from_prev_enter_ms={(i>0?Ms(enter[i-1],ready[i]):double.NaN):F2} "+
                $"includes_explicit_fence={i==1} preview_key_ms={sample.PreviewKeyMs:F2} bubble_key_ms={sample.BubbleKeyMs:F2}");
        }
        var warm=samples.Take(attempts).Skip(1).ToArray();
        int symbolAttempts=samples.Take(attempts).Count(s=>double.IsFinite(s.FirstSymbolMs));
        Console.WriteLine($"MATERIALS_SAME_THIRTY_PREACK requested=30 viewport_targets={navigationReached} locator_failed_index={locatorFailed} "+
            $"gesture_dispatches={attempts} actual_first_symbol_attempts={symbolAttempts} admitted={accepted} first_native_hold={blocked} journal=0 "+
            $"first_explicit_fence_ms={Ms(returned[0],fenceEnd):F2} cold_editor_ms={Ms(start[0],ready[0]):F2} cold_enter_ms={samples[0].EnterMs:F2} "+
            $"warm_enter={SStats(warm.Where(s=>s.Committed).Select(s=>s.EnterMs))} warm_first_symbol={SStats(warm.Where(s=>s.Ready).Select(s=>s.FirstSymbolMs))} "+
            $"warm_native_scroll={SStats(Enumerable.Range(1,Math.Max(0,navigationReached-1)).Where(i=>navRequests[i]>0).Select(i=>navScroll[i]))} "+
            $"warm_navigation={SStats(Enumerable.Range(1,Math.Max(0,navigationReached-1)).Select(i=>navTotal[i]))} "+
            $"normal_next={SStats(Enumerable.Range(2,Math.Max(0,attempts-2)).Select(i=>Ms(enter[i-1],ready[i])))} "+
            $"normal_next_visible={SStats(Enumerable.Range(2,Math.Max(0,attempts-2)).Where(i=>navInitiallyVisible[i]).Select(i=>Ms(enter[i-1],ready[i])))}");
        if(accepted==0)
        {
            ThirtyNeed(!Failed()&&Idle()&&Native().Journal==0&&SqlLinkedFinancialGraph.Same(baseline.Graph,Native().Graph),"empty actual admitted prefix differs");
            Console.WriteLine($"{(locatorFailed>0?"NOT_EXERCISED_VIEWPORT":samples[0].Reason=="native_begin_canceled"?"RED_NATIVE_ADMISSION":"RED_OR_NOT_EXERCISED")} "+
                $"MATERIALS_SAME_THIRTY accepted=0 journal=0 locator_failed_index={locatorFailed}");
            return 1;
        }
        Wait(()=>Idle()&&History().Length==accepted,"exact admitted prefix settled");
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
            ThirtyNeed(ops.Add(intent.OperationId)&&(intent.AtomicGroupId is not null)==step.Group&&
                (step.Group?h.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true} writer&&writer.MatchesOwnedGroupComposition(step.Ids):
                h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true})&&
                SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(expected),"exact native group/root receipt");
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var query=new SqlCommand("SELECT receipt FROM dbo.gmc_write_operations WHERE client_session_id=@s AND operation_id=@o AND outcome=1 AND receipt_version=@v AND request_hash=@h",c);
            query.Parameters.AddWithValue("@s",session);query.Parameters.AddWithValue("@o",intent.OperationId);
            query.Parameters.AddWithValue("@v",SqlWriteReceiptCodec.Version);query.Parameters.AddWithValue("@h",Convert.FromHexString(intent.RequestFingerprint));
            ThirtyNeed(query.ExecuteScalar() is byte[] bytes&&SqlWriteReceiptCodec.Decode(bytes,intent).Changes.SequenceEqual(expected),"durable actual receipt");
        }
        var post=Native(collateral:true);var history=History();
        ThirtyNeed(post.Journal==accepted&&post.Collateral==baseline.Collateral&&SqlLinkedFinancialGraph.Same(Expected(accepted),post.Graph),"complete expected native postimage and collateral");
        for(int i=0;i<accepted;i++)Verify(history[i],i,false);
        for(int i=accepted-1;i>=0;i--)
        {
            ThirtyNeed(!Failed()&&GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid),"no unknown/stranded draft before Undo");
            var undo=(Button)page.FindName("UndoButton");ThirtyNeed(undo.IsEnabled,"actual own inverse available");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int left=i;Wait(()=>Idle()&&History().Length==left,"own toolbar inverse");
            var after=Native(collateral:i==0);
            ThirtyNeed(History("_scopedRedo").Length==accepted-i&&after.Journal==2*accepted-i&&SqlLinkedFinancialGraph.Same(Expected(i),after.Graph)&&
                (i!=0||after.Collateral==baseline.Collateral),"exact actual inverse prefix and entire original restoration");
            Verify(History("_scopedRedo")[^1],i,true);
        }
        bool pass=attempts==ThirtyEntries&&symbolAttempts==ThirtyEntries&&accepted==ThirtyEntries&&samples.All(s=>s.Committed);
        string classification=pass?"PASS":locatorFailed>0||samples.Take(attempts).Any(s=>s.Reason=="not_visible")?
            "NOT_EXERCISED_VIEWPORT_PREFIX_RESTORED":"RED_PREFIX_RESTORED";
        Console.WriteLine($"{classification} MATERIALS_SAME_THIRTY gesture_dispatches={attempts} actual_first_symbol_attempts={symbolAttempts} locator_failed_index={locatorFailed} admitted={accepted} "+
            $"actual_receipts={2*accepted} own_undo={accepted} original_graph_and_collateral_restored=true "+
            $"native_settle_ms_after_release={Ms(release,settled):F2} repeat_keys=0");
        return pass?0:1;
    }
}
