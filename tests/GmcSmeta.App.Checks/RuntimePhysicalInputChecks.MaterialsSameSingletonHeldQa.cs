using System.Data;
using System.Diagnostics;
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

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string MaterialsSameSingletonHeldQaFlag="GMC_INPUT_MATERIALS_SAME_SINGLETON_HELD";
    internal const string MaterialsSameSingletonHeldQaManifest="GMC_INPUT_MATERIALS_SAME_SINGLETON_HELD_MANIFEST";
    private const string MaterialsSameSingletonHeldQaDb="GmcSmetaPilot_Test_Dot_MaterialsSameSingletonHeld_20261229";
    private static string MaterialsSameSingletonHeldRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225");
    private static string MaterialsSameSingletonHeldReviewedManifest=>Path.Combine(MaterialsSameSingletonHeldRoot,
        "materialsSameSingletonHeld20261229-reviewed-manifest.json");
    private static string MaterialsSameSingletonHeldMarker(Guid guid)=>Path.Combine(MaterialsSameSingletonHeldRoot,
        guid.ToString("N")+".materials-same-singleton-held.consumed");
    internal static bool MaterialsSameSingletonHeldRequested=>
        Environment.GetEnvironmentVariable(MaterialsSameSingletonHeldQaFlag) is not null ||
        Environment.GetEnvironmentVariable(MaterialsSameSingletonHeldQaManifest) is not null;
    internal static void RequireMaterialsSameSingletonHeldTarget(string connection,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){MaterialsSameSingletonHeldQaFlag,MaterialsSameSingletonHeldQaManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        var requested=Env(MaterialsSameSingletonHeldQaManifest);
        if(!Path.IsPathFullyQualified(requested) || !string.Equals(Path.GetFullPath(requested),
            MaterialsSameSingletonHeldReviewedManifest,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("MATERIALS_SAME_LABEL_HELD_QA fixed reviewed manifest required");
        using var manifest=JsonDocument.Parse(File.ReadAllText(MaterialsSameSingletonHeldReviewedManifest));
        string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Pin("DatabaseGuid"));var epoch=Guid.Parse(Pin("Epoch"));
        var builder=new SqlConnectionStringBuilder(connection);
        if(Env(MaterialsSameSingletonHeldQaFlag)!="1" || Env("GMC_INPUT_DISPOSABLE_COPY")!="YES" ||
            Env("GMC_INPUT_PHYSICAL_MIXED")!="1" || Env("GMC_INPUT_PHYSICAL_NATIVE_PHASES")!="1" || !StartupTrace.LiveInputEnabled ||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) &&
                !allowed.Contains(k) && Env(k)!="") || document!=20066 || Env("GMC_COST_DOCUMENT")!="20066" ||
            builder.InitialCatalog!=MaterialsSameSingletonHeldQaDb || Pin("Database")!=MaterialsSameSingletonHeldQaDb ||
            Pin("DataSource")!="localhost" || builder.DataSource!="localhost" ||
            guid==Guid.Empty || guid!=Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")) ||
            epoch==Guid.Empty || epoch!=Guid.Parse(Env("GMC_COST_EPOCH")) || Pin("Deployment").Length!=32 ||
            !Pin("Deployment").All(Uri.IsHexDigit) || Pin("Deployment")!=Env("GMC_COST_DEPLOYMENT") ||
            File.Exists(MaterialsSameSingletonHeldMarker(guid)))
            throw new InvalidOperationException("MATERIALS_SAME_LABEL_HELD_QA exact fresh dedicated fixture required");
    }

    internal static int RunMaterialsSameSingletonHeldQa(EstimateView page,string connection,string nonce,int document)
    {
        RequireMaterialsSameSingletonHeldTarget(connection,document);
        static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("MATERIALS_SAME_LABEL_HELD_QA "+why);}
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){MaterialsSameSingletonHeldQaFlag,MaterialsSameSingletonHeldQaManifest,
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED","GMC_INPUT_PHYSICAL_NATIVE_PHASES"};
        var manifestPath=MaterialsSameSingletonHeldReviewedManifest;
        using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));
        string Pin(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var guid=Guid.Parse(Pin("DatabaseGuid"));var epoch=Guid.Parse(Pin("Epoch"));
        var builder=new SqlConnectionStringBuilder(connection);
        Need(Env(MaterialsSameSingletonHeldQaFlag)=="1" && Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && Env("GMC_INPUT_PHYSICAL_MIXED")=="1" &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(k)&&Env(k)!="") && document==20066 && Env("GMC_COST_DOCUMENT")=="20066" &&
            builder.InitialCatalog==MaterialsSameSingletonHeldQaDb && Pin("Database")==MaterialsSameSingletonHeldQaDb && Pin("DataSource")==builder.DataSource &&
            guid!=Guid.Empty && guid==Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")) && epoch!=Guid.Empty && epoch==Guid.Parse(Env("GMC_COST_EPOCH")) &&
            Pin("Deployment").Length==32 && Pin("Deployment")==Env("GMC_COST_DEPLOYMENT") &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && SqlRuntimeAdmission.Active,"exact_fixture");
        object? State(string key)=>Member(page,key);
        var session=(Guid)State("_scopedSession")!;
        bool Unsafe()=>page.HasCellRecovery || State("_saveError") is not null || State("_scopedUnresolved") is not null || State("_serverConflict") is true ||
            State("_scopedQueue") is ContractCellSaveQueue q&&q.Blocked;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool MaterialsReady()=>Idle() && Equals(State("_visibleEstimateMode"),"materials") &&
            State("_materialsData") is CostMaterialsData && State("_materialsLoading") is false && State("_materialsBusy") is false &&
            State("_materialsSearchDirty") is false && State("_materialsFilterDeferred") is false &&
            State("_materialsProjection") is {} projection && Member(projection,"IsPending") is false &&
            State("_materialsViewProjection") is {} view && Member(view,"IsPending") is false &&
            State("_materialsSearchProjection") is {} search && Member(search,"IsPending") is false;
        bool SameReady()=>MaterialsReady() && Equals(State("_materialsMode"),"same") && Equals(State("_materialsSort"),"kp") &&
            State("_materialsData") is CostMaterialsData data && State("_materialsOrderedPublished") is {} ordered &&
            Equals(Member(ordered,"Mode"),"same") && ReferenceEquals(Member(ordered,"Data"),data) &&
            ReferenceEquals(Member(ordered,"Rows"),State("_materialsBuilt")) &&
            ReferenceEquals(State("_materialsCachedPositions"),data.Positions);
        void Wait(Func<bool> done,string why){Program.PumpUntil(()=>Unsafe()||done(),why);Need(!Unsafe()&&done(),why);}
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(stack)!).ToArray();
        SameLabelNative Native()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var q=new SqlCommand("""
                SELECT CASE WHEN DB_NAME()=@db AND EXISTS(SELECT 1 FROM sys.database_recovery_status
                    WHERE database_id=DB_ID() AND database_guid=@g)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@dep AND p.epoch=@epoch)
                    THEN COUNT_BIG(*) ELSE -1 END FROM dbo.gmc_write_operations
                """,conn,tx);
            q.Parameters.Add("@g",SqlDbType.UniqueIdentifier).Value=guid;
            q.Parameters.Add("@db",SqlDbType.NVarChar,128).Value=MaterialsSameSingletonHeldQaDb;
            q.Parameters.Add("@dep",SqlDbType.NVarChar,32).Value=Pin("Deployment");
            q.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=epoch;
            var journal=Convert.ToInt64(q.ExecuteScalar());
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(journal>=0 && !cp.HistoryLost && !cp.Cursor.IsPartial && cp.Cursor.ProtocolEpoch==epoch &&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null} &&
                graph.Identity.ProtocolEpoch==epoch && !graph.Graph.HasOtherContract,"exact_native_owner");
            var identity=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,default,estimateCells:true);
            tx.Commit();return new(graph,identity,cp.Cursor,journal);
        }
        Wait(Idle,"original_idle");
        Need(page.FindName("MaterialsModeTab") is RadioButton {IsVisible:true,IsEnabled:true},"materials_button");
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Wait(MaterialsReady,"materials_mounted");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=CostTabToolbarChecks.Named<DataGrid>(panel,"MaterialsGrid");
        if(!Equals(State("_materialsMode"),"same"))
            CostTabToolbarChecks.Choose(CostTabToolbarChecks.Named<Button>(panel,"MaterialsGroupingButton"),"\u041e\u0434\u0438\u043d\u0430\u043a\u043e\u0432\u044b\u0435 \u0432\u043c\u0435\u0441\u0442\u0435");
        Wait(SameReady,"same_materials_unfiltered_publication");
        Need(((TextBox)panel.FindName("MaterialsSearch")).Text=="" &&
            !((System.Windows.Controls.Primitives.ToggleButton)panel.FindName("MaterialsNoCostToggle")).IsChecked.GetValueOrDefault() &&
            !((System.Windows.Controls.Primitives.ToggleButton)panel.FindName("MaterialsNoPriceToggle")).IsChecked.GetValueOrDefault() &&
            page.GetType().GetMethod("ExportFilter",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)?.Invoke(page,null) is {} filter &&
            Member(filter,"SystemId") is null,"actual filter is clear");
        page.UpdateLayout();
        var opening=Native();var data=(CostMaterialsData)State("_materialsData")!;
        var visible=grid.Items.OfType<EstimateView.MaterialsRow>().ToArray();
        var neighbor=visible.SingleOrDefault(r=>r.Parent is null && r.IsGroup && !r.IsSystemHeader &&
            r.MemberIds.Order().SequenceEqual([81191L,81192L]));
        var costKeys=data.Positions.Where(p=>p.ParentId is null).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        var groups=visible.Where(r=>r.Parent is null&&!r.IsSystemHeader&&!r.IsSub).ToLookup(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit));
        Console.WriteLine($"MATERIALS_SAME_LABEL_HELD_PREFLIGHT native={opening.Identity.Rows.Count} journal={opening.Journal} canonical={data.Positions.Count} groups={groups.Count}/{costKeys.Count} merged={visible.Count(r=>r.IsGroup)} history={History().Length}/{History("_scopedRedo").Length}");
        Need(session!=Guid.Empty,"clean_session");
        Need(opening.Journal==0,"clean_journal");
        Need(opening.Identity.Rows.Count==1248,"exact_native_row_count");
        Need(History().Length==0 && History("_scopedRedo").Length==0,"clean_history");
        Need(State("_scopedCursor") is SqlWriteFeedCursor floor && floor.IsSameCompletedCheckpoint(opening.Cursor),"clean_checkpoint");
        Need(neighbor is not null,"exact_mounted_merged_neighbor_81191_81192");
        var otherIds=neighbor!.MemberIds.ToArray();
        var neighborKey=MaterialsMerge.IdentityKey(neighbor.Name,neighbor.Unit);
        Need(groups[neighborKey].Single()==neighbor && costKeys[neighborKey].Select(r=>r.Id).Order().SequenceEqual(otherIds.Order()) &&
            opening.Identity.SummaryGroup(neighborKey).SequenceEqual(otherIds.Order()),"exact_complete_merged_neighbor");
        var parentBasis=State("_scopedEstimateFinancial");var costBasis=State("_scopedMaterialsFinancial");
        bool Retained(object? basis,long id)=>basis is not null && Member(basis,"Original") is SqlFinancialGraphOriginal graph &&
            Member(basis,"FinancialRoots") is SqlFinancialGraphCommand.FinancialRootSeries roots &&
            roots.MatchesIdentityOriginal(graph,(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!,id,"name") &&
            roots.MatchesIdentityOriginal(graph,(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!,id,"unit");
        var nativeKeys=opening.Identity.Rows.Values.Where(r=>r.Parent is null && r.Outside!=true)
            .ToLookup(r=>MaterialsMerge.IdentityKey(r.Name.Value as string,r.Unit.Value as string));
        // These are reviewed exact native physical roots in the restored TVINS
        // fixture (one procured, one with proven absence). No chosen fallback
        // root, empty or changed native form can silently replace them.
        var requested=new[]{(Id:71171L,System:32594L,Catalog:55175L,Procurement:(long?)4604L,Field:"name",Sale:5496d,Plan:3297.6d),
            (Id:68663L,System:32647L,Catalog:161L,Procurement:(long?)null,Field:"unit",Sale:0d,Plan:1000000d)};
        Need(Equals(State("_materialsSort"),"kp") && State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal displayed &&
            displayed.Owner==opening.Identity.Owner,"exact native and document order");
        var samples=new List<Sample>();
        var ids=requested.Select(p=>p.Id).ToArray();
        var source=(SqlEstimateIdentityOriginal)State("_scopedEstimateIdentity")!;
        var tab=(SqlFinancialGraphOriginal)Member(costBasis!,"Original")!;
        var roots=(SqlFinancialGraphCommand.FinancialRootSeries)Member(costBasis!,"FinancialRoots")!;
        var parent=(SqlFinancialGraphOriginal)Member(parentBasis!,"Original")!;
        var parentRoots=(SqlFinancialGraphCommand.FinancialRootSeries)Member(parentBasis!,"FinancialRoots")!;
        Need(source.EstimateCells && source.Owner==opening.Graph.Identity && source.Nonce==nonce &&
            !tab.EstimateCells && parent.EstimateCells && tab.Identity==source.Owner && parent.Identity==source.Owner &&
            tab.FixtureNonce==nonce && parent.FixtureNonce==nonce && !tab.Graph.HasOtherContract && !parent.Graph.HasOtherContract &&
            State("_scopedCursor") is SqlWriteFeedCursor floorCursor && ReferenceEquals(floorCursor,State("_scopedIdentityCursor")) &&
            State("_scopedMaterialsCursor") is SqlWriteFeedCursor materialsCursor &&
            ReferenceEquals(materialsCursor,State("_materialsFeedBasis")) && ReferenceEquals(materialsCursor,Member(costBasis!,"Cursor")) &&
            ReferenceEquals(floorCursor,Member(parentBasis!,"Cursor")) && materialsCursor.IsSameCompletedCheckpoint(opening.Cursor) &&
            floorCursor.IsSameCompletedCheckpoint(opening.Cursor) &&
            State("_materialsFeedObserved") is SqlWriteFeedCursor observed && observed.IsSameCompletedCheckpoint(opening.Cursor),
            "exact_Materials_parent_typed_roles_and_checkpoint");
        SqlWriteValue Opening(long id,string field)=>opening.Graph.Graph.Cells[new(SqlWriteEntity.Position,id,field)];
        string[] exactFields=["system_id","parent_id","stage_src","out_of_kp","name","unit","qty","price","purchase_price","formulas"];
        // SQL providers may expose the same native integral ID as any
        // supported integer width, or an exact integral decimal. Never
        // round a fractional ID or convert a non-NULL fact into NULL.
        static long NativeIntegralId(object value)=>value switch
        {
            long l=>l,int i=>i,short s=>s,byte b=>b,
            decimal d when d==decimal.Truncate(d) && d>=long.MinValue && d<=long.MaxValue=>(long)d,
            _=>throw new InvalidDataException("Expected exact native integral ID")
        };
        var procurements=new Dictionary<long,(long? Id,long? Supplier,object? Fact)>();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            Need(cp.Cursor.IsSameCompletedCheckpoint(opening.Cursor)&&!cp.HistoryLost,"exact_procurement_checkpoint");
            using var q=new SqlCommand("""
                SELECT p.id,pr.id,pr.supplier_id,pr.cost_price
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
                WHERE s.contract_id=@doc AND p.id IN (@first,@second)
                ORDER BY p.id,pr.id
                """,conn,tx);
            q.Parameters.Add("@doc",SqlDbType.BigInt).Value=document;
            q.Parameters.Add("@first",SqlDbType.BigInt).Value=requested[0].Id;
            q.Parameters.Add("@second",SqlDbType.BigInt).Value=requested[1].Id;
            using(var r=q.ExecuteReader())
                while(r.Read())
                {
                    Need(!r.IsDBNull(0),"native_position_id_required");
                    Need(procurements.TryAdd(NativeIntegralId(r.GetValue(0)),
                        (r.IsDBNull(1)?null:NativeIntegralId(r.GetValue(1)),
                            r.IsDBNull(2)?null:NativeIntegralId(r.GetValue(2)),r.IsDBNull(3)?null:r.GetValue(3))),
                            "duplicate_native_procurement");
                }
            Need(procurements.Count==2,"both_exact_native_procurement_roles");
            tx.Commit();
        }
        foreach(var target in requested)
        {
            var raw=opening.Identity.Rows[target.Id];
            var row=visible.Single(r=>r.Parent is null && !r.IsGroup && !r.IsSub && !r.IsSystemHeader && !r.HasChildren && r.PositionId==target.Id);
            var key=MaterialsMerge.IdentityKey(row.Name,row.Unit);
            var native=costKeys[key].Single();
            Need(groups[key].Single()==row && ReferenceEquals(row.Source,native) &&
                !data.Positions.Any(p=>p.ParentId==target.Id),"exact_real_Materials_top_singleton_"+target.Id);
            var operand=roots.Operands[target.Id];var parentOperand=parentRoots.Operands[target.Id];
            var procurement=procurements[target.Id];
            Need(procurement.Id==target.Procurement && procurement.Fact is null &&
                procurement.Supplier==(target.Procurement is null?null:12L) &&
                native.NativeProcurementId==procurement.Id && native.NativeCostValues is {SupplierKnown:true} costs &&
                costs.SupplierId==procurement.Supplier && costs.MatchesBefore("purchase_price",Opening(target.Id,"purchase_price")) &&
                costs.MatchesBefore("cost_price",SqlWriteValue.From(null)) &&
                native.NativeSaleValues is {} sale && sale.MatchesSaleBefore("qty",Opening(target.Id,"qty")) &&
                sale.MatchesSaleBefore("price",Opening(target.Id,"price")) && sale.MatchesSaleDisplay(native.Qty,native.Price) &&
                native.Plan==SqlMaterialMarkupOriginal.SummaryPlanDisplay(Opening(target.Id,"purchase_price")) &&
                operand.ProcurementId==procurement.Id && operand.Fact.Value is null &&
                operand.Sale.Price.Equals(Opening(target.Id,"price")) && operand.Plan.Price.Equals(Opening(target.Id,"purchase_price")) &&
                operand.Quantity?.Equals(Opening(target.Id,"qty"))==true &&
                operand.Plan.Formulas.Equals(Opening(target.Id,"formulas")) &&
                SqlFinancialGraphCommand.SameFinancialRootOperands(operand,parentOperand,requireWorkPrice:false) &&
                exactFields.All(f=>tab.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,target.Id,f),out var actual) &&
                    actual.Equals(Opening(target.Id,f)) && parent.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,target.Id,f),out var other) &&
                    other.Equals(Opening(target.Id,f))),"exact_selected_Materials_raw_operands_"+target.Id);
            Need(raw==source.Rows[target.Id] && raw is {Parent:null,StageSource:null,SourceOwner:null,Outside:false} &&
                raw.System==target.System && raw.Catalog.MatchesNative(target.Catalog) && raw.Manual.Value is null && raw.Quantity.MatchesNative(1d) &&
                raw.Name.MatchesNative(row.Name) && raw.Unit.MatchesNative(row.Unit) && !opening.Identity.HasChildren(raw.Id) &&
                !otherIds.Contains(raw.Id) && opening.Graph.Graph.Cells[new(SqlWriteEntity.Position,target.Id,"price")].MatchesNative(target.Sale) &&
                opening.Graph.Graph.Cells[new(SqlWriteEntity.Position,target.Id,"purchase_price")].MatchesNative(target.Plan) &&
                nativeKeys[MaterialsMerge.IdentityKey(row.Name,row.Unit)].Single().Id==target.Id &&
                native.Id==target.Id && native.NativeProcurementId==target.Procurement && native is
                    {ParentId:null,Work:false,Fact:null,IsAreaSummary:false,NativeCostValues:{SupplierKnown:true}} &&
                Area.EmptyExtra(raw.Extra.Value as string) && !EstimateStatistics.IsWorkName(row.Name) &&
                Area.AutoArea(row.Name,row.Unit).Value is null && Retained(parentBasis,target.Id) && Retained(costBasis,target.Id) &&
                roots.CanReserveIndependentIdentity(tab,source,target.Id,target.Field,[]) &&
                SqlFinancialGraphCommand.SameFinancialRootOperands(roots.Operands[target.Id],
                    ((SqlFinancialGraphCommand.FinancialRootSeries)Member(parentBasis!,"FinancialRoots")!).Operands[target.Id],requireWorkPrice:false) &&
                SqlEstimateIdentityCommand.SupportsMaterialsSameSingletonText(source,data,native,target.Field,target.Procurement),
                "reviewed singleton "+target.Id);
            var before=(string)(target.Field=="name"?raw.Name.Value:raw.Unit.Value)!;
            var after=target.Field=="name"?"QA held singleton "+guid.ToString("N"):"qa"+guid.ToString("N")[..4];
            Need(before!=after && !costKeys.Contains(MaterialsMerge.IdentityKey(target.Field=="name"?after:row.Name,target.Field=="unit"?after:row.Unit)) &&
                !nativeKeys.Contains(MaterialsMerge.IdentityKey(target.Field=="name"?after:row.Name,target.Field=="unit"?after:row.Unit)) &&
                Area.AutoArea(target.Field=="name"?after:row.Name,target.Field=="unit"?after:row.Unit).Value is null,"unique candidate input");
            samples.Add(new(new Slot(samples.Count+1,target.Field,target.Id,true)){Input=after,NativeBefore=before});
        }
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&
            (RuntimeInputBurstChecks.NativeField("Materials",string.IsNullOrWhiteSpace(c.SortMemberPath)?c.Header?.ToString()??"":c.SortMemberPath)
             ??RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??""))==f);
        EstimateView.MaterialsRow UI(long id)=>grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.Parent is null&&!r.IsGroup&&!r.IsSub&&!r.IsSystemHeader&&!r.HasChildren&&r.PositionId==id);
        var procIds=opening.Identity.Rows.Values.Where(r=>r.Parent is null).Select(r=>r.Id).ToArray();
        var proc=ClickCommitProcurement(connection,nonce,document,procIds);
        var marker=MaterialsSameSingletonHeldMarker(guid);
        Need(!File.Exists(marker),"unused reviewed fixture");

        var expected=opening.Identity.Rows.ToDictionary(p=>p.Key,p=>p.Value);
        var expectedCells=opening.Graph.Graph.Cells.ToDictionary(p=>p.Key,p=>p.Value);
        var seen=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int ix,bool inverse)
        {
            var sample=samples[ix];var target=requested[ix];long id=target.Id;var field=target.Field;
            var before=inverse?sample.Input:(string)sample.NativeBefore!;var after=inverse?(string)sample.NativeBefore!:sample.Input;
            var receipt=SqlWriteReceipt.RequireConfirmed(session,step.Command.Intent,step.Result);
            Need(!step.Result.AlreadyRecorded && seen.Add(receipt.OperationId) && step.Command.Adapter is SqlEstimateIdentityCommand &&
                receipt.Changes is [var change] && change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field) &&
                change.Before.MatchesNative(before) && change.After.MatchesNative(after) && receipt.GeneratedIdentity is not null,"own receipt "+id);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,step.Command.Intent,step.Result);
            var bytes=receipt.GeneratedIdentity!;
            var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,bytes.Length,default);
            Need(payload is not null&&payload.AsSpan().SequenceEqual(bytes),"durable generated catalog id");
            var cmd=(SqlEstimateIdentityCommand)step.Command.Adapter;
            var delta=cmd.DecodeProof(bytes,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent));
            var old=(long)expected[id].Catalog.Value!;
            Need(delta.Count==1 && delta.TryGetValue(id,out var d) && d.Before==old && d.After is >0,"exact generated delta");
            var catalog=delta[id].After!.Value;
            Need(!inverse || catalog==target.Catalog,"undo original catalog");
            var changed=field=="name"?expected[id] with {Name=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(catalog)}:
                expected[id] with {Unit=SqlWriteValue.From(after),Catalog=SqlWriteValue.From(catalog)};
            if(!inverse)Need(cmd.CompanyFinancialRootTextAfter(source,receipt,session)==changed,"typed shared financial label receipt");
            expected[id]=changed;
            expectedCells[new(SqlWriteEntity.Position,id,field)]=SqlWriteValue.From(after);
            var catalogCell=new SqlWriteTarget(SqlWriteEntity.Position,id,"catalog_id");
            if(expectedCells.ContainsKey(catalogCell))expectedCells[catalogCell]=SqlWriteValue.From(catalog);
            using var read=new SqlCommand("SELECT [key] FROM dbo.catalog_items WHERE id=@id",conn,tx);
            read.Parameters.AddWithValue("@id",catalog);
            Need(Equals(read.ExecuteScalar(),Catalog.Key((string)changed.Name.Value!,(string)changed.Unit.Value!)),"exact catalog lookup");
            tx.Commit();
        }
        void Readback()
        {
            var native=Native();
            Need(native.Journal==seen.Count && native.Identity.Rows.Count==expected.Count &&
                expected.All(p=>native.Identity.Rows.TryGetValue(p.Key,out var value)&&value==p.Value) &&
                native.Graph.Graph.Cells.Count==expectedCells.Count && expectedCells.All(p=>native.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)) &&
                SameClickProcurement(proc,ClickCommitProcurement(connection,nonce,document,procIds)) &&
                State("_scopedCursor") is SqlWriteFeedCursor shown && shown.IsSameCompletedCheckpoint(native.Cursor) &&
                grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.Parent is null&&r.IsGroup&&!r.IsSystemHeader&&r.MemberIds.Order().SequenceEqual(otherIds.Order())),"exact full readback");
            foreach(var target in requested)
                Need(UI(target.Id).Name==(string)expected[target.Id].Name.Value! && UI(target.Id).Unit==(string)expected[target.Id].Unit.Value!,"actual canonical mounted label");
            Console.WriteLine($"MATERIALS_SAME_LABEL_HELD_NATIVE J={native.Journal} identity={native.Identity.Rows.Count} graph={native.Graph.Graph.Cells.Count} procurement={proc.Length} neighbor_restored=True");
        }
        var first=samples[0];var second=samples[1];double nextEditor=double.NaN;long enter=0;
        var protectedColumn=Col("name");
        var protectedCell=ScopedEnterHarness.VisibleCell(grid,neighbor,protectedColumn);
        for(int pass=0;protectedCell is null&&pass<3;pass++)
        {
            grid.ScrollIntoView(neighbor,protectedColumn);grid.UpdateLayout();
            protectedCell=ScopedEnterHarness.VisibleCell(grid,neighbor,protectedColumn);
        }
        Need(protectedCell is not null,"actual_merged_negative_cell_not_realized_before_marker");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                // Execute the reviewed schema-32 SELECT against its exact
                // system_id and physical root BEFORE consuming the test. A
                // column/fixture/preflight error cannot have entered WPF.
                using var hold=new SqlCommand("SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=@id AND system_id=@sys AND parent_id IS NULL AND stage_src IS NULL",conn,tx){CommandTimeout=3};
                hold.Parameters.AddWithValue("@id",requested[0].Id);hold.Parameters.AddWithValue("@sys",requested[0].System);
                Need(Convert.ToInt64(hold.ExecuteScalar())==requested[0].Id,"exact held physical first root");
                using(var file=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(file,leaveOpen:true)){writer.WriteLine(session.ToString("D"));writer.Flush();file.Flush(true);}
                // The merged neighbor must refuse the actual first symbol,
                // not an unmounted/off-screen locator. Never send Enter.
                var negative=protectedCell!;
                Need(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,neighbor,protectedColumn),negative),"exact mounted negative cell");
                var items=grid.ItemsSource;
                GridEditingChecks.Click(negative,1);
                bool CurrentNegative()=>ReferenceEquals(grid.ItemsSource,items)&&ReferenceEquals(grid.CurrentCell.Item,neighbor)&&
                    ReferenceEquals(grid.CurrentCell.Column,protectedColumn)&&ReferenceEquals(negative.DataContext,neighbor)&&
                    negative.IsKeyboardFocusWithin;
                Need(CurrentNegative()&&!negative.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null,
                    "actual_merged_negative_cell_selected_and_focused");
                DataGridBeginningEditEventArgs? begun=null;
                void ObserveNegative(object? sender,DataGridBeginningEditEventArgs e)
                {if(ReferenceEquals(e.Row.Item,neighbor)&&ReferenceEquals(e.Column,protectedColumn))begun=e;}
                grid.BeginningEdit+=ObserveNegative;
                TextCompositionEventArgs typed;
                try{typed=GridEditingChecks.TypeAtCell(negative,"X");}
                finally{grid.BeginningEdit-=ObserveNegative;}
                bool denied=(begun is {Cancel:true} || negative.IsReadOnly || protectedColumn.IsReadOnly) &&
                    CurrentNegative()&&!negative.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
                if(!denied && (negative.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null))
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                Need(denied && History().Length==0 && Native().Journal==0,"actual_merged_first_symbol_refused_J0");
                Console.WriteLine($"MATERIALS_SAME_LABEL_HELD_NEGATIVE mounted=true focused=true begin_seen={begun is not null} canceled={begun?.Cancel} cell_readonly={negative.IsReadOnly} handled={typed.Handled} J=0");
                Need(Gesture(grid,UI(first.Slot.Id),Col(first.Slot.Field),first,editorReady:()=>{},enterStarting:()=>enter=Stopwatch.GetTimestamp()),"first real gesture "+first.Reason);
                var burst=State("_scopedCellBurst");
                Need(burst is not null && Member(burst,"FinancialRootBasis") is not null && History().Length==0,"first common FIFO reservation before ACK");
                Need(Gesture(grid,UI(second.Slot.Id),Col(second.Slot.Field),second,editorReady:()=>{
                    nextEditor=Stopwatch.GetElapsedTime(enter).TotalMilliseconds;
                    Need(ReferenceEquals(burst,State("_scopedCellBurst"))&&History().Length==0,"same pending native owner at second editor");
                },enterStarting:()=>{}),"second real gesture "+second.Reason);
                Need(ReferenceEquals(burst,State("_scopedCellBurst")) && Member(burst!,"FinancialTextReservations") is System.Collections.IDictionary {Count:2} &&
                    History().Length==0 && Displayed(UI(first.Slot.Id),first.Slot.Field)==first.Input && Displayed(UI(second.Slot.Id),second.Slot.Field)==second.Input,
                    "two reserved and immediately painted slots before ACK");
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var watch=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||watch.ElapsedMilliseconds>=2500,"actual held first SQL writer");
                Need(blocked && History().Length==0 && Native().Journal==0,"actual SQL block, no first ACK or write before next editor");
                Console.WriteLine($"MATERIALS_SAME_LABEL_HELD first_enter_ms={first.EnterMs:F1} second_editor_ms={nextEditor:F1} second_enter_ms={second.EnterMs:F1} reservations=2 blocked=True journal=0 merged_refused=True");
                foreach(var sample in samples)
                    Console.WriteLine($"MATERIALS_SAME_LABEL_HELD_PHASE index={sample.Slot.Index} visible={sample.InitiallyVisible} native_scroll_ms={(sample.ScrollPhase?.NativeMs??0):F2} explicit_layout_ms={(sample.ScrollPhase?.LayoutMs??0):F2} click_ms={sample.ClickMs:F2} first_symbol_ms={sample.FirstSymbolMs:F2} enter_ms={sample.EnterMs:F2}");
            }
            finally{tx.Rollback();}
        }
        Wait(()=>SameReady()&&History().Length==2,"actual pair settled");
        Receipt(History()[0],0,false);Receipt(History()[1],1,false);Readback();
        for(int i=1;i>=0;i--)
        {
            Need(page.FindName("UndoButton") is Button {IsEnabled:true,IsVisible:true},"actual own undo available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>SameReady()&&History().Length==i&&History("_scopedRedo").Length==2-i,"own undo settled");
            Receipt(History("_scopedRedo")[^1],i,true);Readback();
        }
        Need(expected.All(p=>opening.Identity.Rows[p.Key]==p.Value)&&expectedCells.All(p=>opening.Graph.Graph.Cells[p.Key].Equals(p.Value)),"full original restored");
        Console.WriteLine("MATERIALS_SAME_LABEL_HELD_PROVED forward=2 undo=2 J=4 original_restored=True");
        return 0;
    }
}
