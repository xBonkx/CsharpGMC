using System.Data;
using System.IO;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// CTX-034.03: actual computed-rest button/card/header and protected opening.
// Separately restored exact test copies; NEVER reuse a consumed rest or group run.
internal static class RuntimeComputedRestChecks
{
    internal static bool SetupRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_COMPUTED_REST_SETUP")=="1";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_COMPUTED_REST_ONLY")=="1";
    private sealed record Fixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,string Manifest);
    private static readonly Fixture FixtureC=new("GmcSmetaPilot_Test_Dot_ComputedRest_20261227C",
        Guid.Parse("f7d3ec0f-7022-495b-9322-bbd484229b8a"),"49eb0e3d013044f3b1a52f0c5f729818",
        Guid.Parse("17aba1e3-3d58-464a-bc88-53b62081d703"),"computedRestC-created.json");
    private static readonly Fixture FixtureD=new("GmcSmetaPilot_Test_Dot_ComputedRest_20261227D",
        Guid.Parse("a091d711-e836-41e1-8035-6dcd0a431ae4"),"0f804006c2844257914bf31df9b93c75",
        Guid.Parse("512a3372-3b4d-4385-96d8-a5b0463ae079"),"computedRestD-created.json");
    private static Fixture? _fixture;
    private static Fixture CurrentFixture=>_fixture??throw new InvalidOperationException("Exact computed-rest fixture not selected");
    private static string Database=>CurrentFixture.Database;
    private static Guid DatabaseGuid=>CurrentFixture.DatabaseGuid;
    private static string Deployment=>CurrentFixture.Deployment;
    private static Guid Epoch=>CurrentFixture.Epoch;
    private const int Parent=38,Obj=12;
    private static readonly long[] Sources=[16483,16484];
    private const long SystemId=1641;
    private static readonly decimal[] Allocated=[0.25m,0.5m];
    private static string ManifestPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",CurrentFixture.Manifest);
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)
        ??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("COMPUTED_REST_UI: "+why);}
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private sealed record Manifest(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,int Document,long Stage,Guid Creation,Guid Allocation,long[] Copies,long Journal);
    private sealed record Native(SqlServerStages.ScopedDistribution Distribution,SqlLinkedFinancialGraph.Snapshot Graph,long Journal);
    private sealed record RestRow(long Copy,long Source,long SourceSystem,double Quantity,SqlWriteValue Price);

    // Pure gate before the common entry point even opens a startup connection.
    internal static void RequireTarget(string catalog,Guid databaseGuid,string deployment,Guid epoch,int document)
    {
        var selected=new[]{FixtureC,FixtureD}.SingleOrDefault(f=>f.Database==catalog&&f.DatabaseGuid==databaseGuid&&
            f.Deployment==deployment&&f.Epoch==epoch)
            ??throw new InvalidOperationException("Exact reviewed computed-rest fixture required");
        Need(SetupRequested!=RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            document==Parent&&(_fixture is null||ReferenceEquals(_fixture,selected)),"exact fresh computed-rest fixture required");
        _fixture=selected;
        Need(SetupRequested?!File.Exists(ManifestPath):File.Exists(ManifestPath),"wrong setup/run manifest; do not replay");
    }
    private static void Guard(string connection,string nonce,int document,bool setup)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(SetupRequested==setup&&SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),
            "exact owned runtime lease required");
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var proof=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status
                    WHERE database_id=DB_ID() AND database_guid=@guid)
                THEN 1 ELSE 0 END);
            """,conn,tx);
        proof.Parameters.AddWithValue("@db",Database);proof.Parameters.AddWithValue("@guid",DatabaseGuid);
        proof.Parameters.AddWithValue("@server",Environment.MachineName);
        Need(proof.ExecuteScalar() is true,"wrong native database identity");tx.Commit();
    }
    private static long Journal(SqlConnection conn,SqlTransaction tx)
    {
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        return (long)count.ExecuteScalar()!;
    }
    private static void JournalReceipt(SqlConnection conn,SqlTransaction tx,Guid session,SqlWriteIntent intent,SqlWriteReceipt receipt)
    {
        using var cmd=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn,tx);
        cmd.Parameters.AddWithValue("@op",intent.OperationId);cmd.Parameters.AddWithValue("@session",session);
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
            SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),
            "exact durable native receipt mismatch");
    }
    private static SqlWriteExecutionResult Confirm(string cs,string nonce,Guid session,ISqlWriteAdapter adapter,SqlWriteIntent intent)
    {
        var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(intent,adapter));
        if(result.State==SqlWriteExecutionState.Unconfirmed)
            result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent); // never resend
        _=SqlWriteReceipt.RequireConfirmed(session,intent,result);return result;
    }
    private static SqlLinkedFinancialGraph.Snapshot ParentSource(SqlConnection conn,SqlTransaction tx,string nonce,bool noStage)
    {
        var owner=SqlFinancialGraphOriginal.Capture(conn,tx,Parent,nonce,estimateCells:true);
        var graph=owner.Graph;
        Need(owner.Identity is {ContractId:Parent,ObjectId:Obj,CompanyId:2,Kind:"kp",StageOf:null,
            AgreementId:null,BaseContractId:null,Locked:false,Form:""} &&
            (!noStage||!graph.HasOtherContract)&&!graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine),
            "parent native owner/stages/acts differ");
        foreach(long id in Sources)
        {
            bool Is(string field,object? v)=>graph.Cells[P(id,field)].MatchesNative(v);
            Need(Is("system_id",SystemId)&&Is("parent_id",null)&&Is("stage_src",null)&&Is("qty",1d)&&
                Is("price",0d)&&Is("out_of_kp",false)&&Is("formulas","")&&
                !graph.Cells.Any(k=>k.Key.Entity==SqlWriteEntity.Position&&k.Key.Field=="parent_id"&&k.Value.MatchesNative(id)),
                "reviewed parent source root differs");
        }
        return graph;
    }
    internal static int Setup(string cs,string nonce,int document)
    {
        Guard(cs,nonce,document,setup:true);
        Guid session=Guid.NewGuid();SqlLinkedFinancialGraph.Snapshot before;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            Need(Journal(conn,tx)==0,"setup not pristine");
            before=ParentSource(conn,tx,nonce,noStage:true);
            tx.Commit();
        }
        var original=SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,Parent,rest:false).GetAwaiter().GetResult();
        Need(original.FullId==Parent&&original.ObjectId==Obj&&original.AgreementId is null&&original.Epoch==Epoch&&
            original.Members.Count==0&&!original.Rest,"unexpected group before stage creation");
        var creation=SqlStageCreationCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session);
        var created=Confirm(cs,nonce,session,creation,creation.Intent);
        long stage=creation.ReadConfirmedCreatedIdAsync(cs,session,created).GetAwaiter().GetResult();
        Need(stage>0&&stage!=Parent,"wrong generated regular stage");
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            JournalReceipt(conn,tx,session,creation.Intent,created.Receipt!);
            Need(creation.ReadCreatedId(conn,tx,Parent,creation.Intent.OperationId)==stage,"creation marker mismatch");
            tx.Commit();
        }
        var captured=SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,Parent,stage,Sources).GetAwaiter().GetResult();
        Need(captured.Group.Epoch==Epoch&&captured.Group.ObjectId==Obj&&
            captured.Group.Members is [var member]&&member.Id==stage&&!member.Rest&&!member.Locked&&!member.HasTarget&&
            captured.Rows.Select(r=>r.Id).SequenceEqual(Sources)&&
            captured.Rows.All(r=>r.Source is [{SystemId:SystemId,ParentId:null,SourceId:null}]&&
                r.Source[0].Quantity.MatchesNative(1d)&&r.Destination(stage).Count==0&&r.Allocations.Count==0),
            "unexpected original stage allocation");
        var cmd=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,captured,Sources.Select((id,i)=>
            new SqlStageAllocationCommand.Input(stage,id,Allocated[i],Inline:false)),Guid.NewGuid(),session);
        var result=Confirm(cs,nonce,session,cmd,cmd.Intent);
        long[] copies;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            JournalReceipt(conn,tx,session,cmd.Intent,result.Receipt!);
            var values=cmd.ReadReceiptValues(conn,tx,default);
            Need(values.Count==result.Receipt!.Changes.Count&&result.Receipt.Changes.All(c=>
                values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),"native setup allocation receipt mismatch");
            var read=SqlStageAllocationCommand.Read(conn,tx,Parent,[stage],Sources);
            copies=read.Rows.Select((r,i)=>
            {
                Need(r.Id==Sources[i]&&r.Destination(stage) is [var copy]&&copy.SourceId==r.Id&&copy.SourceSystem==SystemId&&
                    copy.ParentId is null&&!copy.HasSourceRow&&copy.Quantity.MatchesNative((double)Allocated[i]),
                    "native setup inherited allocation mismatch");
                return r.Destination(stage)[0].Id;
            }).ToArray();
            var after=ParentSource(conn,tx,nonce,noStage:false);
            Need(before.Cells.Where(k=>k.Key.Entity==SqlWriteEntity.Position)
                .All(k=>after.Cells.TryGetValue(k.Key,out var value)&&k.Value.Equals(value))&&Journal(conn,tx)==2,
                "setup changed original parent position cells or extra journal");
            tx.Commit();
        }
        var manifest=new Manifest(Database,DatabaseGuid,Deployment,Epoch,Parent,stage,creation.Intent.OperationId,
            cmd.Intent.OperationId,copies,2);
        using(var file=new FileStream(ManifestPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(file,manifest);
        Console.WriteLine($"COMPUTED_REST_SETUP parent={Parent} stage={stage} copies={string.Join(",",copies)} journal=2");
        return 0;
    }
    private static Native Read(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native cursor differs");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Parent);
        var count=Journal(conn,tx);tx.Commit();
        var data=SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,Parent,cursor).GetAwaiter().GetResult();
        Need(data.Cursor.IsSameCompletedCheckpoint(cursor)&&data.FullMutationProblem is null,"parent distribution/read checkpoint differs");
        return new(data,graph,count);
    }
    private static void CheckSetup(string cs,string nonce,Manifest manifest)
    {
        Need(manifest.Database==Database&&manifest.DatabaseGuid==DatabaseGuid&&manifest.Deployment==Deployment&&
            manifest.Epoch==Epoch&&manifest.Document==Parent&&manifest.Stage>0&&manifest.Stage!=Parent&&manifest.Journal==2&&
            manifest.Copies.Length==2&&manifest.Copies.Distinct().Count()==2&&manifest.Creation!=manifest.Allocation&&
            manifest.Creation!=Guid.Empty&&manifest.Allocation!=Guid.Empty,"wrong setup manifest");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        Need(Journal(conn,tx)==2,"setup already used; no replay");
        using(var marker=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.change_log l
            JOIN dbo.contracts s ON s.id=l.entity_id AND s.stage_of=@parent
            JOIN dbo.gmc_write_operations j ON j.operation_id=@op AND j.outcome=1
            WHERE l.contract_id=s.id AND l.entity=N'contract' AND l.action=N'create'
                AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
                AND s.id=@stage AND s.kind=N'kp' AND s.locked=0 AND s.stage_rest=0 AND s.stage_sum IS NULL
                AND j.receipt_version=@version AND DATALENGTH(j.receipt)>0;
            """,conn,tx))
        {
            marker.Parameters.AddWithValue("@parent",Parent);marker.Parameters.AddWithValue("@op",manifest.Creation);
            marker.Parameters.AddWithValue("@stage",manifest.Stage);marker.Parameters.AddWithValue("@marker",SqlActLifecycleCommand.CreationMarker(manifest.Creation));
            marker.Parameters.AddWithValue("@version",SqlWriteReceiptCodec.Version);
            Need((long)marker.ExecuteScalar()! ==1,"wrong setup creation marker");
        }
        using(var receipt=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op AND outcome=1 AND receipt_version=@v AND DATALENGTH(receipt)>0",conn,tx))
        {
            receipt.Parameters.AddWithValue("@op",manifest.Allocation);receipt.Parameters.AddWithValue("@v",SqlWriteReceiptCodec.Version);
            Need((long)receipt.ExecuteScalar()! ==1,"setup allocation journal missing");
        }
        var original=SqlStageAllocationCommand.Read(conn,tx,Parent,[manifest.Stage],Sources);
        for(int i=0;i<Sources.Length;i++)
            Need(original.Rows[i].Id==Sources[i]&&original.Rows[i].Destination(manifest.Stage) is [var copy]&&
                copy.Id==manifest.Copies[i]&&copy.Quantity.MatchesNative((double)Allocated[i]),"wrong setup inherited qty");
        tx.Commit();
    }

    private static RestRow[] NativeRestRows(string cs,string nonce,long rest,Native baseline)
    {
        var expected=baseline.Distribution.Rows.Select(row=>(Row:row,Quantity:StageAllocationCommandPolicy.ComputedRest(row.Rest)))
            .Where(x=>x.Quantity>0m).ToDictionary(x=>x.Row.SrcId);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var state=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@id AND object_id=@obj AND kind=N'kp'
                AND stage_of=@parent AND stage_rest=1 AND locked=1 AND agreement_id IS NULL AND base_contract_id IS NULL;
            """,conn,tx))
        {
            state.Parameters.AddWithValue("@id",rest);state.Parameters.AddWithValue("@obj",Obj);state.Parameters.AddWithValue("@parent",Parent);
            Need((long)state.ExecuteScalar()! ==1,"computed document is not the required locked rest");
        }
        var actual=new List<RestRow>();
        using(var cmd=new SqlCommand("""
            SELECT p.id,p.stage_src,s.stage_sys_src,p.qty,p.price
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@rest AND p.parent_id IS NULL ORDER BY p.stage_src;
            """,conn,tx))
        {
            cmd.Parameters.AddWithValue("@rest",rest);
            using var reader=cmd.ExecuteReader();
            while(reader.Read())
            {
                Need(!reader.IsDBNull(1)&&!reader.IsDBNull(2)&&!reader.IsDBNull(3),"unlinked or missing computed root");
                long copy=SqlInteger.ReadInt64(reader,0),source=SqlInteger.ReadInt64(reader,1),system=SqlInteger.ReadInt64(reader,2);
                var quantity=reader.GetDouble(3);var price=SqlWriteValue.From(reader.IsDBNull(4)?null:reader.GetValue(4));
                Need(expected.Remove(source,out var e)&&system==e.Row.SystemId&&quantity.Equals((double)e.Quantity)&&
                    baseline.Graph.Cells.TryGetValue(P(source,"price"),out var originalPrice)&&originalPrice.Equals(price),
                    "derived native root qty/price/source differs");
                actual.Add(new(copy,source,system,quantity,price));
            }
        }
        Need(expected.Count==0&&actual.Count>0&&actual.Select(r=>r.Copy).Distinct().Count()==actual.Count,"incomplete computed root set");
        tx.Commit();return actual.ToArray();
    }
    private static void VerifyParent(Native before,Native after,long rest,long count)
    {
        Need(after.Journal==count&&after.Distribution.Remaining is {Rest:true,Locked:true,EmptyAutomaticRestCandidate:false} remaining&&remaining.Id==rest&&
            before.Distribution.Stages.Select(s=>s.Id).SequenceEqual(after.Distribution.Stages.Select(s=>s.Id))&&
            before.Graph.Cells.All(k=>after.Graph.Cells.TryGetValue(k.Key,out var value)&&k.Value.Equals(value)),
            "creation/navigation changed original parent or existing regular stage");
        var rows=after.Distribution.Rows.ToDictionary(r=>r.SrcId);
        Need(rows.Count==before.Distribution.Rows.Count&&before.Distribution.Rows.All(r=>rows.TryGetValue(r.SrcId,out var n)&&
            n.SystemId==r.SystemId&&n.Qty==r.Qty&&n.Price==r.Price&&n.Rest==r.Rest&&n.PerStage.SequenceEqual(r.PerStage)),
            "parent allocation changed during computed rest creation/navigation");
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        Guard(cs,nonce,document,setup:false);
        var manifest=JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath))
            ??throw new InvalidOperationException("No setup manifest");
        CheckSetup(cs,nonce,manifest);
        var baseline=Read(cs,nonce);
        Need(baseline.Journal==2&&baseline.Distribution.Remaining is null&&
            baseline.Distribution.Stages is [var ordinary]&&ordinary.Id==manifest.Stage&&!ordinary.Locked&&!ordinary.Rest,
            "wrong initial parent distribution");
        for(int i=0;i<Sources.Length;i++)
        {
            var r=baseline.Distribution.Rows.Single(r=>r.SrcId==Sources[i]);
            Need(r.Qty==1m&&r.PerStage.SequenceEqual(new[]{Allocated[i]})&&r.Rest==1m-Allocated[i],"wrong initial rest source");
        }
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("Actual MainWindow required");
        var host=(ContentControl)main.FindName("PageHost");
        EstimateView Current()=>host.Content as EstimateView??throw new InvalidOperationException("No mounted estimate");
        object? F(EstimateView view,string key)=>Get(view,key);
        bool Idle(EstimateView view)=>!view.CacheReadOrWriteInProgress&&!view.HasUnsettledCacheWrites&&!view.NestedCacheAsyncInProgress;
        bool Failed(EstimateView view)=>F(view,"_serverConflict") is true||F(view,"_saveError") is not null||F(view,"_scopedUnresolved") is not null;
        DocRow Metadata(EstimateView view)=>F(view,"_doc") as DocRow??throw new InvalidOperationException("No visible metadata");
        void Wait(string phase,Func<bool> until)
        {
            Program.PumpUntil(()=>until()||host.Content is EstimateView p&&Failed(p),phase);
            Need(until()&&host.Content is EstimateView p&&!Failed(p),phase+" refused, no replay");
        }
        string[] grids=["EstimateGrid","MaterialsGrid","SummaryGrid","TotalsGrid"];
        bool ActiveDraft(EstimateView view)=>F(view,"EditingPendingPercentHeader") is true||
            grids.Any(name=>view.FindName(name) is DataGrid g&&GridEditInteraction.EditingCellContent(g) is not null);
        void TransferState(EstimateView view,string phase)
        {
            bool active=(bool)typeof(EstimateView).GetMethod("HasActiveEstimateEdit",Members)!.Invoke(view,null)!;
            var gridState=grids.Select(name=>
            {
                if(view.FindName(name) is not DataGrid g)return name+":absent";
                return $"{name}:visible={g.IsVisible},editor={GridEditInteraction.EditingCellContent(g) is not null},"+
                    $"pending={GridEditInteraction.HasPendingEdit(g)},layout_block={GridEditInteraction.HasLayoutBlockingEdit(g)}";
            });
            string hostIdentity=host.Content is EstimateView mounted
                ? (F(mounted,"_doc") as DocRow)?.Id.ToString(CultureInfo.InvariantCulture)??"metadata_pending"
                : host.Content?.GetType().Name??"none";
            Console.WriteLine($"COMPUTED_REST_TRANSFER phase={phase} current={hostIdentity} owner={Metadata(view).Id} "+
                $"same_host={ReferenceEquals(host.Content,view)} transfer={view.CanTransferDocument} clean_open={view.CanLeaveCleanOpening} "+
                $"busy={view.CacheReadOrWriteInProgress} unsettled={view.HasUnsettledCacheWrites} nested_async={view.NestedCacheAsyncInProgress} "+
                $"nested={view.HasNestedCacheActivity} recovery={view.HasCellRecovery} active_estimate_edit={active} "+
                $"percent_draft={F(view,"EditingPendingPercentHeader") is true} focus={Keyboard.FocusedElement?.GetType().Name} "+
                string.Join(";",gridState));
        }
        void TransferReady(EstimateView view,string phase)
        {
            TransferState(view,phase+"_before");
            // Do not mistake a new real editor or recovery ledger for an async
            // opening. No test edit was submitted on the ordinary stage.
            var watch=System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Program.PumpUntil(()=>!ReferenceEquals(host.Content,view)||Failed(view)||
                    ActiveDraft(view)||view.HasCellRecovery||view.CanTransferDocument,phase+" transfer readiness");
            }
            finally
            {
                TransferState(view,phase+"_after");
                Console.WriteLine($"COMPUTED_REST_TRANSFER_WAIT phase={phase} ms={watch.Elapsed.TotalMilliseconds:F2}");
            }
            Need(ReferenceEquals(host.Content,view)&&!Failed(view)&&!ActiveDraft(view)&&
                !view.HasCellRecovery&&view.CanTransferDocument,phase+" transfer guard refused; no bypass or cancellation");
        }
        EstimateView Opened(long id,bool rest)
        {
            Wait("exact mounted document "+id,()=>host.Content is EstimateView v&&v.IsLoaded&&Idle(v)&&
                Metadata(v).Id==id&&Metadata(v).StageRest==rest&&F(v,"_estimate") is EstimateDocument d&&d.ContractId==id);
            return Current();
        }
        void ParentReady()
        {
            var v=Current();v.RequestInlineStages();
            Wait("parent stage distribution ready",()=>ReferenceEquals(v,host.Content)&&Metadata(v).Id==Parent&&Idle(v)&&
                F(v,"_inlineStagesData") is not null&&F(v,"_inlineStagesLoading") is false);
        }
        void CheckOwner(EstimateView v,Native native)
        {
            Need(F(v,"_inlineStagesData") is {} owner&&Get(owner,"ScopedCursor") is SqlWriteFeedCursor c&&
                F(v,"_scopedCursor") is SqlWriteFeedCursor k&&c.IsCompletedContinuationOf(k)&&
                c.IsSameCompletedCheckpoint(native.Distribution.Cursor), "displayed owner/checkpoint mismatch");
        }
        ParentReady();CheckOwner(page,baseline);
        var session=(Guid)F(page,"_scopedSession")!;
        var button=(Button)page.FindName("InlineRestButton");
        Need(button.IsVisible&&button.IsEnabled,"actual create-rest button disabled/missing");
        // Preserve the exact pre-click original only to verify the durable
        // receipt after the one actual UI click; never dispatch this witness.
        var original=SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,Parent,rest:true).GetAwaiter().GetResult();
        Need(original.FullId==Parent&&original.ObjectId==Obj&&original.Epoch==Epoch&&original.Rest&&
            original.Members is [var sourceStage]&&sourceStage.Id==manifest.Stage&&!sourceStage.Rest&&!sourceStage.Locked,
            "wrong pre-click creation witness");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait("actual Create Rest and authoritative publication",()=>ReferenceEquals(host.Content,page)&&Idle(page)&&
            F(page,"_inlineStagesData") is {} snapshot&&Get(snapshot,"Rest") is SqlServerStages.StageInfo);
        var stage=(SqlServerStages.StageInfo)Get(F(page,"_inlineStagesData"),"Rest")!;long rest=stage.Id;
        Need(rest>0&&rest!=Parent&&rest!=manifest.Stage&&stage.Rest&&stage.Locked&&!stage.EmptyAutomaticRestCandidate&&
            !button.IsVisible,"rest card/document or create button state differs");
        var after=Read(cs,nonce);VerifyParent(baseline,after,rest,3);CheckOwner(page,after);
        Guid operation;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            byte[] fingerprint,encoded;
            using(var journal=new SqlCommand("SELECT operation_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE client_session_id=@session",conn,tx))
            {
                journal.Parameters.AddWithValue("@session",session);using var r=journal.ExecuteReader();
                Need(r.Read()&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1,"actual create-rest receipt missing");
                operation=r.GetGuid(0);fingerprint=(byte[])r.GetValue(1);encoded=(byte[])r.GetValue(4);
                Need(!r.Read(),"expected exactly one own creation");
            }
            var expectedCommand=SqlStageCreationCommand.CreateOwnedSchema32(nonce,original,operation,session);
            Need(fingerprint.SequenceEqual(Convert.FromHexString(expectedCommand.Intent.RequestFingerprint)),
                "actual UI create-rest request differs from exact pre-click native witness");
            var receipt=SqlWriteReceiptCodec.Decode(encoded,expectedCommand.Intent);
            Need(receipt.OperationId==operation&&receipt.ClientSessionId==session&&
                expectedCommand.ReadCreatedId(conn,tx,Parent,operation)==rest,"actual rest creation identity differs");
            tx.Commit();
        }
        var roots=NativeRestRows(cs,nonce,rest,baseline);
        Need(roots.Single(r=>r.Source==Sources[0]).Quantity==0.75&&roots.Single(r=>r.Source==Sources[1]).Quantity==0.5,
            "exact reviewed derived quantities differ");
        Console.WriteLine($"COMPUTED_REST_CREATED id={rest} operation={operation:D} native_roots={roots.Length} exact_qty=true parent_unchanged=true journal=3");
        Button Card(EstimateView v,long id)=>((Dictionary<long,(TextBlock Amount,TextBlock Status,Button Button)>)F(v,"_inlineStageCardText")!)[id].Button;
        MenuItem OpenItem(ContextMenu menu,bool restMenu)
        {
            var enabled=menu.Items.OfType<MenuItem>().Where(i=>i.IsEnabled).ToArray();
            if(restMenu)Need(enabled.Length==1,"nonempty rest unexpectedly exposes an enabled mutation/delete");
            var open=enabled.SingleOrDefault(i=>i.Header is string header&&header.StartsWith("Открыть",StringComparison.Ordinal));
            return open??throw new InvalidOperationException("Actual stage Open item missing");
        }
        MenuItem OpenCard(EstimateView parent,long id,bool restMenu)
        {
            var card=Card(parent,id);
            var menu=CostTabToolbarChecks.OpenMenu(card,()=>card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            var open=OpenItem(menu,restMenu);
            menu.IsOpen=false;open.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));return open;
        }
        void CheckComputed(EstimateView computed)
        {
            var dto=(EstimateDocument)F(computed,"_estimate")!;
            Need(Metadata(computed).Id==rest&&Metadata(computed).StageOf==Parent&&Metadata(computed).StageRest&&
                Metadata(computed).Locked&&dto.Locked,"computed rest did not open under read-only lock");
            var rootDtos=dto.Rows.Where(r=>!r.IsSystem&&!r.IsSub).ToDictionary(r=>(long)r.Id);
            Need(rootDtos.Count==roots.Length&&roots.All(r=>rootDtos.TryGetValue(r.Copy,out var row)&&
                row.Qty==Money.FromDouble(r.Quantity)&&row.Price==(r.Price.Value is double price?Money.FromDouble(price):0m)),
                "opened computed root rows differ from native rest");
            var grid=(DataGrid)computed.FindName("EstimateGrid");
            if(!grid.Items.OfType<EditableEstimateRow>().Any(r=>rootDtos.ContainsKey(r.Id)&&!r.IsVirtual))
                CostTabToolbarChecks.Choose((Button)computed.FindName("GroupButton"),"Развернуть всё");
            var row=grid.Items.OfType<EditableEstimateRow>().First(r=>rootDtos.ContainsKey(r.Id)&&!r.IsVirtual);
            var quantity=grid.Columns.Single(c=>c.SortMemberPath=="qty");
            grid.ScrollIntoView(row,quantity);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,quantity);
            Need(cell is not null,"actual computed-rest qty cell not realized");
            GridEditingChecks.Click(cell!,1);
            _=GridEditingChecks.TypeAtCell(cell!,"9");
            Need(GridEditInteraction.EditingCellContent(grid) is null&&!cell!.IsEditing&&
                computed.FindName("UndoButton") is Button {IsEnabled:false}&&
                computed.FindName("RedoButton") is Button {IsEnabled:false}&&Idle(computed),
                "computed rest admitted edit/history");
        }
        var staleOpen=OpenCard(page,rest,true);
        CheckComputed(Opened(rest,true));VerifyParent(baseline,Read(cs,nonce),rest,3);
        Console.WriteLine("COMPUTED_REST_CARD_OPEN exact=true readonly=true nonempty_delete_absent=true");
        // Return through the existing workspace navigation; then exercise the
        // independently wired REAL header menu rather than calling a private method.
        main.RetentionOpen(Parent);var parent=Opened(Parent,false);ParentReady();CheckOwner(parent,Read(cs,nonce));
        var grid=(DataGrid)parent.FindName("EstimateGrid");
        var column=((List<DataGridColumn>)F(parent,"_inlineStageColumns")!).Last();
        var root=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.IsVirtual);
        grid.ScrollIntoView(root,column);grid.UpdateLayout();
        var header=CostTabToolbarChecks.Walk<DataGridColumnHeader>(grid).Single(h=>ReferenceEquals(h.Column,column));
        var headerMenu=CostTabToolbarChecks.OpenMenu(Card(parent,rest),
            ()=>header.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)),header);
        var headerOpen=OpenItem(headerMenu,true);headerMenu.IsOpen=false;
        headerOpen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        CheckComputed(Opened(rest,true));VerifyParent(baseline,Read(cs,nonce),rest,3);
        Console.WriteLine("COMPUTED_REST_HEADER_OPEN exact=true readonly=true nonempty_delete_absent=true");
        // A stale captured rest menu from a prior mounted page must not open
        // it over the current ordinary stage. Use that ordinary stage's real
        // card Open to establish the other owner first.
        main.RetentionOpen(Parent);parent=Opened(Parent,false);ParentReady();
        OpenCard(parent,manifest.Stage,false);
        var regular=Opened(manifest.Stage,false);
        TransferReady(regular,"regular_before_stale");
        staleOpen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TransferState(regular,"after_stale_card");
        headerOpen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        TransferState(regular,"after_stale_header");
        bool pumped=false;regular.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>pumped=true));
        Wait("stale rest menus retired",()=>pumped);
        Need(ReferenceEquals(host.Content,regular)&&Metadata(regular).Id==manifest.Stage,"stale rest menu navigated over current owner");
        Console.WriteLine("COMPUTED_REST_STALE_OPEN current_ordinary_stage_exact=true");
        TransferReady(regular,"final_parent_return");
        if(Get(main,"_estimateCache") is Dictionary<int,EstimateView> cache&&cache.TryGetValue(Parent,out var target))
            TransferState(target,"cached_parent_before_return");
        main.RetentionOpen(Parent);
        TransferState(host.Content as EstimateView??regular,"final_return_requested");
        _=Opened(Parent,false);ParentReady();var final=Read(cs,nonce);
        VerifyParent(baseline,final,rest,3);CheckOwner(Current(),final);
        _=NativeRestRows(cs,nonce,rest,baseline);
        TransferState(Current(),"final_parent_opened");
        Console.WriteLine("COMPUTED_REST_UI PASS: actual create button, exact one native receipt, native derived quantities, card/header open, protected typing/delete/history and stale menu no-op; signed/archive/empty-delete separate.");
        return 0;
    }
}
