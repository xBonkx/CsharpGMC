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

// One actual independent Materials Same sale, followed by own toolbar Undo,
// Redo and final Undo. The async trace separately proves whether each inverse
// used the selected sparse path: a functional pass alone is not sparse proof.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string MaterialsSameSaleHistoryFlag="GMC_INPUT_MATERIALS_SAME_SALE_HISTORY";
    private const string SaleHistoryManifest="GMC_MATERIALS_SAME_SALE_HISTORY_MANIFEST";
    private const string SaleHistoryDb="GmcSmetaPilot_Test_Dot_MaterialsSameSaleHistory_20261229";
    private const int SaleHistoryDoc=20066;
    private const long SaleHistoryId=57966,SaleHistoryProcurement=4270;
    private sealed record SaleHistoryFixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","materials-same-sale-history-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private sealed record SaleHistoryNative(SqlLinkedFinancialGraph.Snapshot Graph,long Journal,string? Collateral);
    private static void SaleHistoryNeed(bool ok,string why)
    {
        if(!ok)throw new InvalidOperationException("MATERIALS_SAME_SALE_HISTORY "+why+"; no replay");
    }
    private static SaleHistoryFixture SaleHistoryTarget(string connection,int document)
    {
        string E(string n)=>Environment.GetEnvironmentVariable(n)??"";
        var parts=E(SaleHistoryManifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",
            "GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES",MaterialsSameSaleHistoryFlag};
        SaleHistoryNeed(parts.Length==5&&document==SaleHistoryDoc&&E("GMC_COST_DOCUMENT")=="20066"&&E(MaterialsSameSaleHistoryFlag)=="1"&&
            E("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&E("GMC_INPUT_PHYSICAL_MIXED")=="1"&&E("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&E(n)!=""),"clean explicit isolated native diagnostic");
        if(!Guid.TryParse(parts[2],out var guid)||guid==Guid.Empty||!Guid.TryParse(parts[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("MATERIALS_SAME_SALE_HISTORY invalid native manifest");
        var f=new SaleHistoryFixture(parts[0],parts[1],guid,parts[3],epoch);
        var cs=new SqlConnectionStringBuilder(connection);
        SaleHistoryNeed(f.Database==SaleHistoryDb+"B"&&f.Database==cs.InitialCatalog&&f.DataSource.Length>0&&f.DataSource==cs.DataSource&&
            f.Deployment.Length==32&&f.Deployment.All(Uri.IsHexDigit)&&E("GMC_COST_DEPLOYMENT")==f.Deployment&&
            Guid.TryParse(E("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==f.DatabaseGuid&&
            Guid.TryParse(E("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==f.Epoch&&!File.Exists(f.Marker),
            "fresh dedicated manifest required");
        return f;
    }
    internal static void RequireMaterialsSameSaleHistoryTarget(string connection,int document)=>_ = SaleHistoryTarget(connection,document);

    private static int RunMaterialsSameSaleHistory(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=SaleHistoryTarget(connection,document);
        SaleHistoryNeed(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active&&StartupTrace.LiveInputEnabled,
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
            SaleHistoryNeed(!Failed()&&done(),operation+" owner refused or deadline "+State());
        }

        // Full native financial graph and an independent raw digest of every
        // actual document header/system/position/procurement column except
        // the exact selected numeric targets. No names/prices in the digest.
        var changed=new Dictionary<long,string>();
        SaleHistoryNative Native(bool collateral=false)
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
                        if(table<3)SaleHistoryNeed(reader.NextResult(),"native collateral packet shape");
                    }
                    SaleHistoryNeed(!reader.NextResult(),"no unexpected native packet");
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
            SaleHistoryNeed(check.ExecuteScalar() is true,"actual SQL identity differs");
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,document,nonce,estimateCells:true);
            SaleHistoryNeed(cp.Cursor is {IsPartial:false,Version:0}&&cp.Cursor.ProtocolEpoch==fixture.Epoch&&!cp.HistoryLost&&
                opening.Identity is {ContractId:SaleHistoryDoc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(cp.Cursor),"exact fresh TVINS owner");
            tx.Commit();
        }
        SaleHistoryNeed(Native().Journal==0&&History().Length==0&&History("_scopedRedo").Length==0,"fresh history/journal");
        var session=(Guid)S("_scopedSession")!;
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Wait(()=>Idle()&&S("_materialsData") is CostMaterialsData,"open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");var button=(Button)panel.FindName("MaterialsGroupingButton");
        SaleHistoryNeed(button.IsEnabled&&button.IsLoaded&&button.IsVisible&&Equals(S("_materialsMode"),"kp")&&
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
        SaleHistoryNeed(f is not null&&f.Identity==opening.Identity&&!f.EstimateCells&&roots is not null&&numbers is not null&&identity is not null&&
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

        const long id=SaleHistoryId;
        SaleHistoryNeed(Common(id)&&FiniteRaw(id,"qty")&&FiniteRaw(id,"price")&&
            Raw(id,"qty").Equals(SqlWriteValue.From(3d))&&Raw(id,"price").Equals(SqlWriteValue.From(1120d))&&
            Raw(id,"purchase_price").Equals(SqlWriteValue.From(560d))&&Raw(id,"formulas").Equals(SqlWriteValue.From("{}"))&&
            SqlFormulaKeyEvidence.Read(Raw(id,"formulas"),"price").Value is null&&
            physical[id].NativeProcurementId==SaleHistoryProcurement&&identity!.Rows[id].System==32562&&
            groups[MaterialsMerge.IdentityKey(physical[id].Name,physical[id].Unit)].Select(p=>p.Id).SequenceEqual([id])&&
            nativeGroups[MaterialsMerge.IdentityKey(physical[id].Name,physical[id].Unit)].Select(p=>p.Id).SequenceEqual([id])&&
            roots!.CanReserve(f!,id,"price")&&roots.Operands.TryGetValue(id,out var mountedOperand)&&
            mountedOperand is {ProcurementId:SaleHistoryProcurement,Fact.Value:null,Quantity:not null}&&
            mountedOperand.Sale.Price.Equals(Raw(id,"price"))&&mountedOperand.Quantity.Equals(Raw(id,"qty"))&&
            mountedOperand.Plan.Formulas.Equals(Raw(id,"formulas"))&&mountedOperand.Sale.Formulas.Equals(Raw(id,"formulas")),
            "exact expected positive-procurement NULL-fact literal singleton role");
        var markup=M(S("_scopedMaterialsMarkup"),"Originals") as IReadOnlyDictionary<long,SqlMaterialMarkupOriginal>;
        var parentRoots=M(S("_scopedEstimateFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        SaleHistoryNeed(markup?.TryGetValue(id,out var markupOperand)==true&&ReferenceEquals(markupOperand,roots.Operands[id])&&
            parentRoots?.Operands.GetValueOrDefault(id) is {ProcurementId:SaleHistoryProcurement,Fact.Value:null,Quantity:not null} parentOperand&&
            parentOperand.Quantity.Equals(Raw(id,"qty"))&&parentOperand.Sale.Price.Equals(Raw(id,"price"))&&
            parentOperand.Plan.Formulas.Equals(Raw(id,"formulas")),"both exact parent and mounted material native role");
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            var native=SqlMaterialMarkupOriginal.ReadCurrent(c,tx,document,[id],
                snapshotRead:true,token:default,includeQuantity:true,
                includeWork:roots.Operands[id].WorkCost is not null&&roots.Operands[id].WorkSell is not null,
                includeWorkPrice:roots.Operands[id].WorkPrice is not null);
            SaleHistoryNeed(native.Count==1&&SqlFinancialGraphCommand.SameFinancialRootOperands(roots.Operands[id],native[0],
                requireWorkPrice:roots.Operands[id].WorkPrice is not null)&&native[0].ProcurementId==SaleHistoryProcurement&&
                native[0].Fact.Value is null,"fresh selected raw operand agrees with mounted witness");
            tx.Commit();
        }
        var rows=grid.Items.OfType<EstimateView.MaterialsRow>()
            .Where(r=>r.PositionId==id&&!r.IsGroup&&!r.IsSub&&!r.IsSystemHeader).Take(2).ToArray();
        SaleHistoryNeed(rows.Length==1&&rows[0] is {Parent:null,HasChildren:false,HasFact:false}&&
            ReferenceEquals(rows[0].Source,physical[id])&&grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.IsGroup&&r.MemberIds.Length>=2),
            "actual mounted physical singleton and a real disjoint group");
        var row=rows[0];
        var column=grid.Columns.Single(c=>Equals(c.Header,"\u0426\u0435\u043d\u0430 \u043a\u043b\u0438\u0435\u043d\u0442\u0443"));
        var items=grid.ItemsSource;
        bool ExactViewport()=>ReferenceEquals(grid.ItemsSource,items)&&grid.Items.Contains(row)&&
            ReferenceEquals(row.Source,physical[id])&&column.Visibility==Visibility.Visible;
        var nav=Stopwatch.StartNew();
        for(int pass=0;pass<3&&nav.ElapsedMilliseconds<=250&&ExactViewport()&&
            ScopedEnterHarness.VisibleCell(grid,row,column) is null;pass++)
        {
            if(pass>0&&grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow actual&&ReferenceEquals(actual.Item,row))actual.BringIntoView();
            grid.ScrollIntoView(row,column);grid.UpdateLayout();
            if(ScopedEnterHarness.VisibleCell(grid,row,column) is not null)break;
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.Input,grid.Dispatcher){Interval=TimeSpan.FromMilliseconds(16)};
            timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();
            try{Dispatcher.PushFrame(frame);}finally{timer.Stop();}
        }
        SaleHistoryNeed(ExactViewport()&&ScopedEnterHarness.VisibleCell(grid,row,column) is not null,
            "NOT_EXERCISED_VIEWPORT before any write");
        changed.Add(id,"price");
        var baseline=Native(collateral:true);
        SaleHistoryNeed(baseline.Journal==0&&baseline.Collateral is not null&&SqlLinkedFinancialGraph.Same(baseline.Graph,opening.Graph)&&
            History().Length==0&&History("_scopedRedo").Length==0&&!Failed()&&Idle(),"fresh exact graph and collateral");
        var target=Target(id,"price");var raw=Raw(id,"price");var desired=SqlWriteValue.From(1121d);
        var mapTarget=Target(id,"formulas");var map=Raw(id,"formulas");
        var expected=baseline.Graph.ProjectCell(new(target,raw,desired));
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            System.Text.Json.JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,
                Document=document,Session=session,Position=id,StartedUtc=DateTime.UtcNow});
            marker.Flush(true);
        }
        var ops=new HashSet<Guid>();
        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,bool inverse,bool changedSale)
        {
            var intent=h.Command.Intent;var receipt=h.Result.Receipt;
            var changes=new[]{new SqlWriteAppliedChange(mapTarget,map,map),
                new SqlWriteAppliedChange(target,changedSale?raw:desired,changedSale?desired:raw)};
            SaleHistoryNeed(ops.Add(intent.OperationId)&&intent.AtomicGroupId is null&&
                h.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} writer&&
                SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&receipt is not null&&receipt.Changes.SequenceEqual(changes)&&
                (!inverse||writer.OwnFinancialSaleHistoryValue(receipt,session)?.Target==target),"exact typed sole sale and unchanged raw-map receipt");
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var query=new SqlCommand("SELECT receipt FROM dbo.gmc_write_operations WHERE client_session_id=@s AND operation_id=@o AND outcome=1 AND receipt_version=@v AND request_hash=@h",c);
            query.Parameters.AddWithValue("@s",session);query.Parameters.AddWithValue("@o",intent.OperationId);
            query.Parameters.AddWithValue("@v",SqlWriteReceiptCodec.Version);query.Parameters.AddWithValue("@h",Convert.FromHexString(intent.RequestFingerprint));
            SaleHistoryNeed(query.ExecuteScalar() is byte[] bytes&&SqlWriteReceiptCodec.Decode(bytes,intent).Changes.SequenceEqual(changes),
                "durable actual receipt");
        }
        void VerifyNative(int journal,bool changedSale)
        {
            var now=Native(collateral:true);var nativeValue=changedSale?desired:raw;
            SaleHistoryNeed(now.Journal==journal&&now.Collateral==baseline.Collateral&&
                SqlLinkedFinancialGraph.Same(changedSale?expected:baseline.Graph,now.Graph),"exact full graph and raw peer/collateral");
            var mounted=((CostMaterialsData)S("_materialsData")!).Positions.Where(p=>p.Id==id).ToArray();
            var shown=grid.Items.OfType<EstimateView.MaterialsRow>().Where(r=>r.PositionId==id&&!r.IsGroup&&!r.IsSub).ToArray();
            var currentTab=M(S("_scopedMaterialsFinancial"),"Original") as SqlFinancialGraphOriginal;
            var currentParent=M(S("_scopedEstimateFinancial"),"Original") as SqlFinancialGraphOriginal;
            SaleHistoryNeed(mounted is [{NativeProcurementId:SaleHistoryProcurement,Fact:null} actual]&&
                shown is [var display]&&ReferenceEquals(display.Source,actual)&&actual.NativeSaleValues?.MatchesSaleBefore("price",nativeValue)==true&&
                actual.Price==(changedSale?1121m:1120m)&&display.Price==actual.Price&&
                currentTab?.Graph.Cells.GetValueOrDefault(target)?.Equals(nativeValue)==true&&
                currentParent?.Graph.Cells.GetValueOrDefault(target)?.Equals(nativeValue)==true&&
                S("_scopedMaterialsCursor") is SqlWriteFeedCursor tc&&S("_scopedCursor") is SqlWriteFeedCursor pc&&tc.IsSameCompletedCheckpoint(pc),
                "mounted actual price, native sidecars and same terminal owners");
        }
        StartupTrace.LiveMark("live_ui_materials_same_sale_history_test_forward_start");
        var sample=new Sample(new(1,"price",id,true)){Input="1121"};
        var initial=Stopwatch.StartNew();
        SaleHistoryNeed(Gesture(grid,row,column,sample,()=>{},requireVisible:true)&&sample.Committed,
            "actual one click/first symbol/Enter refused; no replay");
        Wait(()=>Idle()&&History().Length==1,"actual sale receipt settled");
        VerifyReceipt(History().Single(),inverse:false,changedSale:true);
        VerifyNative(1,true);
        StartupTrace.LiveMark("live_ui_materials_same_sale_history_test_forward_done");
        Console.WriteLine($"MATERIALS_SAME_SALE_HISTORY_FORWARD enter_ms={sample.EnterMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} settle_ms={initial.Elapsed.TotalMilliseconds:F2} journal=1");
        for(int n=2;n<=4;n++)
        {
            bool undo=n%2==0;
            SaleHistoryNeed(!Failed()&&Idle()&&GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid),
                "no unknown or stranded input");
            var control=(Button)page.FindName(undo?"UndoButton":"RedoButton");
            SaleHistoryNeed(control.IsEnabled,"actual own toolbar inverse available");
            StartupTrace.LiveMark("live_ui_materials_same_sale_history_test_inverse_start");
            var loadBefore=Convert.ToInt64(S("_materialsLoadVersion"));
            var elapsed=Stopwatch.StartNew();
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>Idle()&&History().Length==(undo?0:1)&&History("_scopedRedo").Length==(undo?1:0),"own actual toolbar inverse");
            var ms=elapsed.Elapsed.TotalMilliseconds;
            VerifyReceipt(History(undo?"_scopedRedo":"_scopedUndo").Single(),inverse:true,changedSale:!undo);
            VerifyNative(n,!undo);
            var loadAfter=Convert.ToInt64(S("_materialsLoadVersion"));
            StartupTrace.LiveMark("live_ui_materials_same_sale_history_test_inverse_done");
            Console.WriteLine($"MATERIALS_SAME_SALE_HISTORY_INVERSE index={n-1} undo={undo} settle_ms={ms:F2} materials_load_version_delta={loadAfter-loadBefore} journal={n}");
        }
        Console.WriteLine("PASS_FUNCTIONAL MATERIALS_SAME_SALE_HISTORY actual_receipts=4 own_undo=2 own_redo=1 original_graph_and_collateral_restored=true trace_required_for_sparse=true");
        return 0;
    }
}
