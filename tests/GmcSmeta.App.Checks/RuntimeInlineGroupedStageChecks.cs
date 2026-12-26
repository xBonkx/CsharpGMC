using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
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

// Native parent distribution, not a leaf estimate or a simulated editor.
// A setup/run pair owns one exact fresh restored database. Never reuse it.
internal static class RuntimeInlineGroupedStageChecks
{
    internal static bool SetupRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_INLINE_GROUP_STAGE_SETUP")=="1";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable("GMC_INPUT_INLINE_GROUP_STAGE_ONLY")=="1";
    private sealed record Fixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,string Manifest,bool TraceRequired,bool Transfer=false);
    private static readonly Fixture FixtureA=new("GmcSmetaPilot_Test_Dot_InlineGroupStage_20261227A",
        Guid.Parse("2fd240ca-23a0-44d8-a424-b3c6d40641fa"),"25b4bdc1b187476a950d362be2627277",
        Guid.Parse("ee4e6331-41a9-4c73-8cdb-66ceb1cd39c6"),"inlineGroupStageA-created.json",false);
    private static readonly Fixture FixtureB=new("GmcSmetaPilot_Test_Dot_InlineGroupStage_20261227B",
        Guid.Parse("22bddd3a-b057-4829-8d44-de6d17e288c5"),"510e04614ff84dfabfdb16062fc9a4f4",
        Guid.Parse("a72aaccd-9066-4d4e-aa44-f4d3fedea94d"),"inlineGroupStageB-created.json",true);
    private static readonly Fixture FixtureTransferA=new("GmcSmetaPilot_Test_Dot_StageTransfer_20261227A",
        Guid.Parse("bab189e9-874e-4db4-a100-f8b044c93ce5"),"243ef40b541c4a9e9a269f65fa987e33",
        Guid.Parse("b1c15ae2-27fa-4207-9d01-965ab3e6a3fd"),"stageTransferA-created.json",false,true);
    private static readonly Fixture FixtureTransferB=new("GmcSmetaPilot_Test_Dot_StageTransfer_20261227B",
        Guid.Parse("8e854ca3-411c-4d2c-a6d8-f39f3427aec0"),"12e823a4734f45648f6f7e5c7ae7fa15",
        Guid.Parse("1ea3075e-02a5-4124-b8d4-eb1f957fafa6"),"stageTransferB-created.json",false,true);
    private static Fixture? _fixture;
    private static Fixture CurrentFixture=>_fixture??throw new InvalidOperationException("Exact inline stage fixture not selected");
    private static string Database=>CurrentFixture.Database;
    private static Guid DatabaseGuid=>CurrentFixture.DatabaseGuid;
    private static string Deployment=>CurrentFixture.Deployment;
    private static Guid Epoch=>CurrentFixture.Epoch;
    private const int Parent=27,Obj=2;
    private static readonly long[] Sources=[12362,14059];
    private static readonly long[] Systems=[1231,1341];
    private static readonly double[] FullQty=[12d,6d];
    private const decimal UnitPrice=624m,Original=0.25m,Other=0.5m;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Get(object? obj,string name)=>obj?.GetType().GetField(name,Members)?.GetValue(obj)
        ??obj?.GetType().GetProperty(name,Members)?.GetValue(obj);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("INLINE_GROUP_STAGE: "+why);}
    private static string N2(decimal n)=>n.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
    private static SqlWriteTarget P(long id,string field)=>new(SqlWriteEntity.Position,id,field);
    private static string ManifestPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",CurrentFixture.Manifest);
    internal sealed record Manifest(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,int Document,
        long[] Group,long Stage,long OtherStage,Guid StageOperation,Guid OtherStageOperation,
        Guid AllocationOperation,Guid OtherAllocationOperation,long[] Copies,long[] OtherCopies,long Journal);
    internal sealed record Native(SqlServerStages.ScopedDistribution Distribution,SqlLinkedFinancialGraph.Snapshot Graph,long Journal);

    // Called before the runtime opens even its ordinary startup connection.
    internal static void RequireTarget(string catalog,Guid databaseGuid,string deployment,Guid epoch,int document)
    {
        var selected=new[]{FixtureA,FixtureB,FixtureTransferA,FixtureTransferB}.SingleOrDefault(f=>f.Database==catalog&&f.DatabaseGuid==databaseGuid&&
            f.Deployment==deployment&&f.Epoch==epoch)
            ??throw new InvalidOperationException("Exact reviewed inline stage fixture identity required");
        var transfer=Environment.GetEnvironmentVariable("GMC_INPUT_INLINE_GROUP_STAGE_TRANSFER");
        Need(selected.Transfer?transfer=="1":string.IsNullOrEmpty(transfer),
            "transfer mode requires its separately reviewed fresh test fixture");
        Need(SetupRequested!=RunRequested && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            document==Parent&&(_fixture is null||ReferenceEquals(_fixture,selected))&&
            (!RunRequested||!selected.TraceRequired||StartupTrace.Enabled), "exact fresh isolated setup/run identity and requested trace required");
        _fixture=selected;
        Need(SetupRequested?!File.Exists(ManifestPath):File.Exists(ManifestPath),"wrong setup/run manifest; do not replay");
    }
    private static void Guard(string connection,string nonce,int document,bool setup)
    {
        RequireTarget(new SqlConnectionStringBuilder(connection).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        Need(SetupRequested==setup && SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),
            "wrong setup/run mode or native nonce");
        // The shared entry point verified administrative target identity
        // before selecting the runtime lease. Never recreate an install
        // capability under an already active runtime launch.
        Need(SqlRuntimeAdmission.Active,"exact runtime lease required");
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
        proof.Parameters.AddWithValue("@db",Database);
        proof.Parameters.AddWithValue("@server",Environment.MachineName);
        proof.Parameters.AddWithValue("@guid",DatabaseGuid);
        Need(proof.ExecuteScalar() is true,"exact native runtime database GUID changed");
        tx.Commit();
    }
    private static long Journal(SqlConnection conn,SqlTransaction tx)
    {
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        return (long)count.ExecuteScalar()!;
    }
    private static long Journal(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        long value=Journal(conn,tx);tx.Commit();return value;
    }
    private static void CreationMarker(SqlConnection conn,SqlTransaction tx,long stage,Guid operation)
    {
        using var cmd=new SqlCommand("""
            SELECT TOP(2) s.id
            FROM dbo.change_log l JOIN dbo.contracts s ON s.id=l.entity_id AND s.stage_of=@parent
            JOIN dbo.gmc_write_operations j ON j.operation_id=@op AND j.outcome=1
            WHERE l.contract_id=s.id AND l.entity=N'contract' AND l.action=N'create'
                AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
                AND s.id=@stage AND s.kind=N'kp' AND s.locked=0 AND s.stage_rest=0 AND s.stage_sum IS NULL
                AND j.receipt_version=@version AND DATALENGTH(j.receipt)>0;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@parent",Parent);cmd.Parameters.AddWithValue("@op",operation);
        cmd.Parameters.AddWithValue("@stage",stage);cmd.Parameters.AddWithValue("@marker",SqlActLifecycleCommand.CreationMarker(operation));
        cmd.Parameters.AddWithValue("@version",SqlWriteReceiptCodec.Version);
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&SqlInteger.ReadInt64(r,0)==stage&&!r.Read()&&!r.NextResult(),"stage creation marker differs");
    }
    internal static void VerifyJournal(SqlConnection conn,SqlTransaction? tx,Guid session,SqlWriteIntent intent,SqlWriteExecutionResult result)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
        using var cmd=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn,tx);
        cmd.Parameters.AddWithValue("@op",intent.OperationId);cmd.Parameters.AddWithValue("@session",session);
        using var r=cmd.ExecuteReader();
        Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&
            SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),
            "actual journal/receipt differs");
    }
    private static SqlWriteExecutionResult Confirm(string cs,string nonce,Guid session,ISqlWriteAdapter adapter,SqlWriteIntent intent)
    {
        var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(intent,adapter));
        if(result.State==SqlWriteExecutionState.Unconfirmed)
            result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,intent); // never replay
        _=SqlWriteReceipt.RequireConfirmed(session,intent,result);
        return result;
    }

    private static (long[] Group,SqlLinkedFinancialGraph.Snapshot Graph) ParentIdentity(SqlConnection conn,SqlTransaction tx,string nonce,bool noStages)
    {
        var owner=SqlFinancialGraphOriginal.Capture(conn,tx,Parent,nonce,estimateCells:true);
        var graph=owner.Graph;
        Need(owner.Identity is {ContractId:Parent,ObjectId:Obj,CompanyId:2,Kind:"kp",StageOf:null,
            AgreementId:null,BaseContractId:null,Locked:false,Form:""} &&
            (!noStages||!graph.HasOtherContract)&&!graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine),
            "parent owner/acts changed");
        for(int i=0;i<Sources.Length;i++)
        {
            long id=Sources[i];bool Is(string field,object? v)=>graph.Cells[P(id,field)].MatchesNative(v);
            Need(Is("system_id",Systems[i])&&Is("parent_id",null)&&Is("stage_src",null)&&Is("qty",FullQty[i])&&
                Is("price",(double)UnitPrice)&&Is("out_of_kp",false)&&Is("formulas","")&&
                !graph.Cells.Any(k=>k.Key.Entity==SqlWriteEntity.Position&&k.Key.Field=="parent_id"&&k.Value.MatchesNative(id)),
                "native root source identity/price changed");
        }
        var dto=EstimateReader.LoadSqlAsync(conn,Parent,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        var group=EstimateGroups.Prepare(dto.Rows).Groups.SingleOrDefault(g=>Sources.All(id=>g.Members.Any(r=>r.Id==id)));
        Need(group is not null && group.Members.Count>=69&&group.Members.Select(r=>r.Id).Distinct().Count()==group.Members.Count &&
            group.Members.Where(r=>Sources.Contains(r.Id)).All(r=>r.ParentPositionId is null && r.Price==UnitPrice),
            "exact same-key positively priced group unavailable");
        return (group!.Members.Select(r=>(long)r.Id).ToArray(),graph);
    }

    internal static int Setup(string cs,string nonce,int document)
    {
        Guard(cs,nonce,document,setup:true);
        Guid session=Guid.NewGuid();long[] group;SqlLinkedFinancialGraph.Snapshot parentBefore;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            Need(Journal(conn,tx)==0,"setup not pristine");
            (group,parentBefore)=ParentIdentity(conn,tx,nonce,noStages:true);
            tx.Commit();
        }
        (long Id,Guid Operation) Create(int expectedMembers)
        {
            var original=SqlStageCreationCommand.CaptureOwnedSchema32Async(cs,nonce,Parent,rest:false).GetAwaiter().GetResult();
            Need(original.FullId==Parent&&original.ObjectId==Obj&&original.AgreementId is null&&
                original.Epoch==Epoch&&original.Members.Count==expectedMembers&&!original.Rest,"unexpected group before creation");
            var cmd=SqlStageCreationCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session);
            var result=Confirm(cs,nonce,session,cmd,cmd.Intent);
            long id=cmd.ReadConfirmedCreatedIdAsync(cs,session,result).GetAwaiter().GetResult();
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            VerifyJournal(conn,tx,session,cmd.Intent,result);CreationMarker(conn,tx,id,cmd.Intent.OperationId);
            tx.Commit();return(id,cmd.Intent.OperationId);
        }
        var stage=Create(0);var other=Create(1);
        Need(stage.Id>0&&other.Id>0&&stage.Id!=other.Id&&stage.Id!=Parent&&other.Id!=Parent,"wrong created stage IDs");
        (long[] Copies,Guid Operation) Allocate(long id,decimal qty)
        {
            var original=SqlStageAllocationCommand.CaptureOwnedSchema32Async(cs,nonce,Parent,id,Sources).GetAwaiter().GetResult();
            Need(original.Group.Epoch==Epoch&&original.Group.ObjectId==Obj&&original.Group.Members.Count==2&&
                original.Group.Members.All(m=>!m.Rest&&!m.Locked&&!m.HasTarget)&&
                original.Rows.Select(r=>r.Id).SequenceEqual(Sources)&&
                original.Rows.All(r=>r.Source.Count==1&&r.Destination(id).Count==0),"native allocation originals differ");
            var cmd=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,original,
                Sources.Select(source=>new SqlStageAllocationCommand.Input(id,source,qty,Inline:false)),Guid.NewGuid(),session);
            var result=Confirm(cs,nonce,session,cmd,cmd.Intent);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            VerifyJournal(conn,tx,session,cmd.Intent,result);
            var values=cmd.ReadReceiptValues(conn,tx,default);
            Need(values.Count==result.Receipt!.Changes.Count&&result.Receipt.Changes.All(c=>
                values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),"native setup allocation receipt differs");
            var read=SqlStageAllocationCommand.Read(conn,tx,Parent,[id],Sources);
            var copies=read.Rows.Select((r,i)=>
            {
                Need(r.Id==Sources[i]&&r.Destination(id) is [var copy]&&copy.SourceId==r.Id&&copy.SourceSystem==Systems[i]&&
                    copy.ParentId is null&&!copy.HasSourceRow&&copy.Quantity.MatchesNative((double)qty),"native setup allocation differs");
                return r.Destination(id)[0].Id;
            }).ToArray();
            tx.Commit();return(copies,cmd.Intent.OperationId);
        }
        var allocated=Allocate(stage.Id,Original);var allocatedOther=Allocate(other.Id,Other);
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var (afterMembers,graph)=ParentIdentity(conn,tx,nonce,noStages:false);
            Need(group.SequenceEqual(afterMembers) && parentBefore.Cells.Where(k=>k.Key.Entity==SqlWriteEntity.Position)
                .All(k=>graph.Cells.TryGetValue(k.Key,out var value)&&k.Value.Equals(value)),
                "stage creation changed original parent position cells");
            Need(Journal(conn,tx)==4,"expected four setup receipts");
            tx.Commit();
        }
        var manifest=new Manifest(Database,DatabaseGuid,Deployment,Epoch,Parent,group,stage.Id,other.Id,
            stage.Operation,other.Operation,allocated.Operation,allocatedOther.Operation,allocated.Copies,allocatedOther.Copies,4);
        using(var file=new FileStream(ManifestPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(file,manifest);
        Console.WriteLine($"INLINE_STAGE_SETUP doc={Parent} group_members={group.Length} A={Sources[0]} B={Sources[1]} stage={stage.Id} other={other.Id} copyA={allocated.Copies[0]} copyB={allocated.Copies[1]} journal=4");
        return 0;
    }

    internal static Native Read(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"native cursor not exact");
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,Parent);
        var journal=Journal(conn,tx);
        tx.Commit();
        // These reads run only on a quiescent isolated fixture, not in the timed
        // input interval. Separate capture must retain exactly that cursor.
        var data=SqlServerStages.CaptureOwnedStageDistributionAsync(cs,nonce,Parent,cursor).GetAwaiter().GetResult();
        Need(data.Cursor.IsCompletedContinuationOf(cursor)&&cursor.IsCompletedContinuationOf(data.Cursor)&&
            data.FullMutationProblem is null,"native stage projection differs from checkpoint");
        return new(data,graph,journal);
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        Guard(cs,nonce,document,setup:false);
        var manifest=JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath))
            ??throw new InvalidOperationException("No setup manifest");
        Need(manifest.Database==Database&&manifest.DatabaseGuid==DatabaseGuid&&manifest.Deployment==Deployment&&
            manifest.Epoch==Epoch&&manifest.Document==Parent&&manifest.Journal==4&&
            manifest.Copies.Length==2&&manifest.OtherCopies.Length==2&&
            manifest.Copies.Concat(manifest.OtherCopies).Distinct().Count()==4,"wrong fixture manifest");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            CreationMarker(conn,tx,manifest.Stage,manifest.StageOperation);
            CreationMarker(conn,tx,manifest.OtherStage,manifest.OtherStageOperation);
            Need(Journal(conn,tx)==manifest.Journal,"setup used already; do not replay");
            var read=SqlStageAllocationCommand.Read(conn,tx,Parent,[manifest.Stage,manifest.OtherStage],Sources);
            for(int i=0;i<Sources.Length;i++)
            {
                var root=read.Rows[i];
                Need(root.Id==Sources[i]&&root.Destination(manifest.Stage) is [var a]&&a.Id==manifest.Copies[i]&&
                    a.Quantity.MatchesNative((double)Original)&&root.Destination(manifest.OtherStage) is [var b]&&
                    b.Id==manifest.OtherCopies[i]&&b.Quantity.MatchesNative((double)Other),"native created targets differ");
            }
            tx.Commit();
        }
        var baseline=Read(cs,nonce);
        if(CurrentFixture.Transfer)
            return RuntimeStageSelectionTransferChecks.Run(page,cs,nonce,manifest,baseline);
        int index=baseline.Distribution.Stages.ToList().FindIndex(s=>s.Id==manifest.Stage);
        int otherIndex=baseline.Distribution.Stages.ToList().FindIndex(s=>s.Id==manifest.OtherStage);
        Need(index>=0&&otherIndex>=0&&index!=otherIndex&&baseline.Distribution.Stages.Count==2&&
            baseline.Journal==4,"wrong stage membership before mount");
        object? F(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Failed()=>F("_serverConflict") is true||F("_saveError") is not null||F("_scopedUnresolved") is not null;
        bool Pending()=>F("_stageEditSession") is not null&&F("_scopedWritePending") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(string phase,Func<bool> until)
        {
            Program.PumpUntil(()=>Failed()||until(),phase);
            Need(!Failed()&&until(),phase+" failed; no replay");
        }
        var session=(Guid)F("_scopedSession")!;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        page.RequestInlineStages();
        Wait("inline parent distribution",()=>Idle()&&F("_inlineStagesData") is not null&&F("_inlineStagesLoading") is false);
        CostTabToolbarChecks.Choose((Button)page.FindName("GroupButton"),"Одинаковые позиции вместе");
        CostTabToolbarChecks.Choose((Button)page.FindName("GroupButton"),"Развернуть всё");
        Wait("grouped inline projection",()=>F("_temporaryGroupMode") as string==EstimateGroups.Same&&
            grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsGroup&&manifest.Group.SequenceEqual(r.GroupMemberIds)));
        Need(History().Length==0&&History(false).Length==0,"history not fresh");
        EditableEstimateRow Row(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsVirtual);
        EditableEstimateRow Group()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsGroup&&manifest.Group.SequenceEqual(r.GroupMemberIds));
        DataGridColumn Column()=>((List<DataGridColumn>)F("_inlineStageColumns")!)[index];
        var expected=baseline.Distribution.Rows.ToDictionary(r=>r.SrcId);
        Need(Sources.All(id=>expected[id].Price==UnitPrice&&expected[id].PerStage[index]==Original&&
            expected[id].PerStage[otherIndex]==Other),"stage display basis differs from independent SQL");
        void Advance(long id,decimal qty)
        {
            var old=expected[id];var values=(decimal[])old.PerStage.Clone();values[index]=qty;
            expected[id]=old with {PerStage=values,Rest=old.Qty-values.Sum()};
        }
        void Frame(bool preview)
        {
            foreach(long id in Sources)
            {
                var r=expected[id];var row=Row(id);
                Need(row.StageDisplay.SequenceEqual(StageAllocationPresentation.CellLabels(r.PerStage,r.Rest))&&
                    row.StageOverrun==(r.Rest<-StageAllocationPresentation.Epsilon),"member labels/rest/overrun differ");
            }
            var values=new decimal[2];decimal rest=0;
            foreach(long id in manifest.Group)
            {
                var r=expected[id];for(int i=0;i<values.Length;i++)values[i]+=r.PerStage[i];rest+=r.Rest;
            }
            var g=Group();
            Need(g.StageDisplay.SequenceEqual(StageAllocationPresentation.CellLabels(values,rest))&&
                g.StageOverrun==(rest<-StageAllocationPresentation.Epsilon),"group labels/rest/overrun differ");
            decimal remainder=expected.Values.Sum(r=>Math.Max(0m,r.Rest)*r.Price);
            var summary=((TextBlock)page.FindName("InlineStagesSummary")).Text;
            Need(summary.Contains(N2(remainder),StringComparison.Ordinal),"visible remaining amount differs");
            if(preview)
            {
                decimal amount=expected.Values.Sum(r=>r.PerStage[index]*r.Price);
                var card=((Dictionary<long,(TextBlock Amount,TextBlock Status,Button Button)>)F("_inlineStageCardText")!)[manifest.Stage];
                Need(card.Status.Text.Contains(N2(amount),StringComparison.Ordinal),"visible provisional stage sum differs");
            }
        }
        void NativeValues(Native actual,long count)
        {
            Need(actual.Journal==count && actual.Distribution.Stages.Select(s=>s.Id).SequenceEqual(
                baseline.Distribution.Stages.Select(s=>s.Id)), "unexpected journal/stage membership");
            var rows=actual.Distribution.Rows.ToDictionary(r=>r.SrcId);
            Need(rows.Count==expected.Count&&expected.All(k=>rows.TryGetValue(k.Key,out var r)&&
                r.Qty==k.Value.Qty&&r.Price==k.Value.Price&&r.Rest==k.Value.Rest&&r.PerStage.SequenceEqual(k.Value.PerStage)),
                "full independent native distribution differs");
        }
        Frame(false);var owner=F("_inlineStagesData");
        Need(Get(owner,"ScopedCursor") is SqlWriteFeedCursor stageCursor && F("_scopedCursor") is SqlWriteFeedCursor parentCursor &&
            stageCursor.ProtocolEpoch==Epoch&&stageCursor.IsCompletedContinuationOf(parentCursor)&&
            stageCursor.IsCompletedContinuationOf(baseline.Distribution.Cursor)&&
            baseline.Distribution.Cursor.IsCompletedContinuationOf(stageCursor),"exact displayed stage/parent checkpoint differs");
        double firstEnter=0;var nextClock=Stopwatch.StartNew();
        var observations=new List<string>();
        static double Ms(long start)=>Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        void Gesture(int member,decimal quantity)
        {
            var row=Row(Sources[member]);var column=Column();var loc=Stopwatch.StartNew();
            long findStart=Stopwatch.GetTimestamp();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column);bool visible=cell is not null;
            double initialFind=Ms(findStart),scrollMs=0,layoutMs=0,finalFind=0;
            if(cell is null)
            {
                long start=Stopwatch.GetTimestamp();grid.ScrollIntoView(row,column);scrollMs=Ms(start);
                start=Stopwatch.GetTimestamp();grid.UpdateLayout();layoutMs=Ms(start);
                start=Stopwatch.GetTimestamp();cell=ScopedEnterHarness.VisibleCell(grid,row,column);finalFind=Ms(start);
            }
            double locateMs=loc.Elapsed.TotalMilliseconds;
            Need(cell is not null,"stage target cell not realized");
            string text=quantity.ToString(CultureInfo.InvariantCulture);
            var key=Stopwatch.StartNew();GridEditingChecks.Click(cell!,1);
            Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column),
                "single click did not only select target");
            var typed=GridEditingChecks.TypeAtCell(cell,text[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            double nextMs=nextClock.Elapsed.TotalMilliseconds;
            Need(typed?.Handled==true&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==text[..1],"first typed gesture did not open stage editor");
            if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
            Need(NumberText.Parse(editor!.Text)==quantity,"actual editor value differs");
            double keyMs=key.Elapsed.TotalMilliseconds;
            var phases=new List<(string Name,double Ms)>(4);
            var enter=Stopwatch.StartNew();
            ScopedEnterHarness.Enter(grid,(name,ms)=>phases.Add((name,ms)));
            double enterMs=enter.Elapsed.TotalMilliseconds;
            if(member==0){firstEnter=enterMs;nextClock=enter;}
            long observerStart=Stopwatch.GetTimestamp();
            Advance(Sources[member],quantity);
            Need(Pending()&&ReferenceEquals(owner,F("_inlineStagesData"))&&!Failed()&&
                Get(F("_stageEditSession"),"Accepted") is int accepted && accepted==member+1,
                "accepted editor did not retain exact stage owner/accepted count");
            Frame(true);
            double observerMs=Ms(observerStart);
            // The assertions really run between inputs; retain their cost
            // separately from the routed Enter/scroll measurements. No log I/O
            // from this harness until both one-shot inputs were attempted.
            observations.Add($"INLINE_STAGE_HELD root={Sources[member]} visible={visible} locate_ms={locateMs:F2} initial_find_ms={initialFind:F2} scroll_ms={scrollMs:F2} layout_ms={layoutMs:F2} final_find_ms={finalFind:F2} key_ms={keyMs:F2} enter_ms={enterMs:F2} prior_enter_to_editor_ms={(member==0?"n/a":nextMs.ToString("F2",CultureInfo.InvariantCulture))} observer_ms={observerMs:F2} trace={StartupTrace.Enabled} immediate_group=true immediate_cards=true");
            foreach(var part in phases)
                observations.Add($"INLINE_STAGE_ENTER_PHASE root={Sources[member]} phase={part.Name} elapsed_ms={part.Ms:F3}");
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND p.stage_src=@src AND s.contract_id=@stage",conn,tx);
            hold.Parameters.AddWithValue("@id",manifest.Copies[0]);hold.Parameters.AddWithValue("@src",Sources[0]);
            hold.Parameters.AddWithValue("@stage",manifest.Stage);hold.CommandTimeout=5;
            Need(Convert.ToInt64(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==manifest.Copies[0],"exact native supplied stage row hold missing");
            try
            {
                Gesture(0,2m);Gesture(1,3m);
                foreach(var observation in observations)Console.WriteLine(observation);
                Need(Pending()&&Journal(cs,nonce)==baseline.Journal&&History().Length==0,
                    "both local edits must precede SQL acknowledgment");
                Console.WriteLine($"INLINE_STAGE_HELD_PAIR first_enter_ms={firstEnter:F2} queued=2 committed=0 group_members={manifest.Group.Length}");
            }
            finally{tx.Rollback();} // read lock only
        }
        Wait("two stage receipts and readback",()=>Idle()&&History().Length==2&&F("_inlineStagesData") is not null);
        Frame(false);NativeValues(Read(cs,nonce),6);
        var confirmed=History();
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            for(int i=0;i<confirmed.Length;i++)
            {
                var (cmd,result)=confirmed[i];
                Need(cmd.Adapter is SqlStageAllocationCommand&&
                    cmd.Intent.Changes.All(c=>c.Target.Id==Sources[i]),"wrong addressed stage command");
                VerifyJournal(conn,tx,session,cmd.Intent,result);
                var values=((SqlStageAllocationCommand)cmd.Adapter).ReadReceiptValues(conn,tx,default);
                Need(values.Count==result.Receipt!.Changes.Count&&result.Receipt.Changes.All(c=>
                    values.TryGetValue(c.Target,out var value)&&value.Equals(c.After)),"exact native stage receipt differs");
            }
            tx.Commit();
        }
        long count=6;
        void Reverse(bool undo,int member,decimal qty)
        {
            string name=undo?"UndoButton":"RedoButton";int prior=History().Length;
            Need(page.FindName(name) is Button {IsEnabled:true},name+" unavailable");
            ((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Advance(Sources[member],qty);
            Wait("real "+name,()=>Idle()&&History().Length==prior+(undo?-1:1)&&F("_inlineStagesData") is not null);
            Frame(false);NativeValues(Read(cs,nonce),++count);
            var (cmd,result)=History(!undo)[^1];
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            VerifyJournal(conn,null,session,cmd.Intent,result);
            Need(cmd.Adapter is SqlStageAllocationCommand&&cmd.Intent.Changes.All(c=>c.Target.Id==Sources[member]),"wrong own history targets");
        }
        Reverse(true,1,Original);Reverse(false,1,3m);Reverse(true,1,Original);Reverse(true,0,Original);
        var restored=Read(cs,nonce);
        Need(SqlLinkedFinancialGraph.Same(baseline.Graph,restored.Graph)&&History().Length==0,"complete own graph not restored");
        Console.WriteLine("INLINE_GROUP_STAGE PASS: two physical inputs held before ACK, group/rest/cards exact, own Undo/Redo and native graph restored; conflict/modal/tab navigation separate.");
        Console.WriteLine($"INLINE_GROUP_STAGE_NATIVE journal_delta={restored.Journal-baseline.Journal} peer_roots_exact=true full_graph_restored=true");
        return 0;
    }
}
