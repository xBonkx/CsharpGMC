using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A disposable restored database with NO existing stage on the reviewed
// parent. Seed via the actual production adapters, not INSERT/UPDATE SQL.
// Stage creation is a lifecycle operation (no ordinary cell Undo); this
// database is intentionally discarded after the separate WPF check.
internal static class RuntimeLeafStageFixtureChecks
{
    internal const int Parent=38;
    internal const string Database="GmcSmetaPilot_Test_Dot_LeafStage_20261225";
    internal static readonly Guid DatabaseGuid=Guid.Parse("915a046b-2e5f-43a9-8490-b695783f9d0e");
    private const string DatabaseB="GmcSmetaPilot_Test_Dot_LeafStageB_20261225";
    private static readonly Guid DatabaseGuidB=Guid.Parse("8ffa24b6-36df-4b64-9305-fbe68a0b3220");
    private const string DatabaseC="GmcSmetaPilot_Test_Dot_LeafStageC_20261225";
    private static readonly Guid DatabaseGuidC=Guid.Parse("b34f40aa-e344-4bdb-b89c-a305afdcce57");
    internal static readonly long[] Sources=[16483,16484];
    private const long SourceSystem=1641;
    private static void Require(bool pass,string message)
    { if(!pass)throw new InvalidOperationException(message); }

    internal static bool IsTarget(string database,Guid guid)=>
        ((database==Database && guid==DatabaseGuid) || (database==DatabaseB && guid==DatabaseGuidB) || (database==DatabaseC && guid==DatabaseGuidC)) && Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES";

    internal static void RequireSetup(string database,Guid guid,int document)
    {
        // A/B already produced durable native edits. Never set them up again.
        Require(IsTarget(database,guid) && database==DatabaseC && guid==DatabaseGuidC && document==Parent &&
            Environment.GetEnvironmentVariable("GMC_INPUT_LEAF_STAGE_FIXTURE_SETUP")=="1" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_LEAF_STAGE_ONLY")!="1",
            "Exact fresh approved fixture and parent38 required for stage setup.");
    }

    // The creation receipt is tied to this unique audit operation, not a
    // guessed MAX(id), the latest stage, or another user's document.
    internal static void RequireCreationMarker(SqlConnection conn,SqlTransaction tx,int stage,Guid operation)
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
        using var reader=cmd.ExecuteReader();
        Require(reader.Read() && SqlInteger.ReadInt64(reader,0)==stage && !reader.Read() && !reader.NextResult(),
            "Stage does not have the exact committed fixture-creation marker.");
    }

    internal static int Run(string connection,string nonce,int document)
    {
        RequireSetup(new SqlConnectionStringBuilder(connection).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),document);
        var session=Guid.NewGuid();
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        SqlLinkedFinancialGraph.Snapshot parentBefore;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var owner=SqlFinancialGraphOriginal.Capture(conn,tx,Parent,nonce,estimateCells:true);
            parentBefore=owner.Graph;
            Require(owner.Identity is {ContractId:Parent,ObjectId:12,CompanyId:2,Kind:"kp",StageOf:null,
                AgreementId:null,BaseContractId:null,Locked:false,Form:""} &&
                !parentBefore.HasOtherContract && !parentBefore.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine),
                "Reviewed parent must have no existing physical stages or acts.");
            foreach(var id in Sources)
            {
                bool Is(string field,object? value)=>parentBefore.Cells[new(SqlWriteEntity.Position,id,field)].MatchesNative(value);
                Require(Is("system_id",SourceSystem) && Is("parent_id",null) && Is("stage_src",null) &&
                    Is("out_of_kp",false) && Is("qty",1d) && Is("price",0d) &&
                    parentBefore.Cells[new(SqlWriteEntity.Position,id,"formulas")].Value is string {Length:0} &&
                    !parentBefore.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && p.Value.MatchesNative(id)),
                    "Exact ordinary zero-sale source changed.");
            }
            tx.Commit();
        }
        void ParentUnchanged(SqlTransaction tx)
        {
            var after=SqlLinkedFinancialGraph.Read(conn,tx,Parent);
            Require(parentBefore.Cells.All(p=>after.Cells.TryGetValue(p.Key,out var value) && p.Value.Equals(value)),
                "Fixture setup changed preexisting parent native cells.");
        }

        SqlWriteExecutionResult Confirm(ISqlWriteAdapter adapter,SqlWriteIntent intent)
        {
            var result=SqlWriteExecutor.ExecutePrepared(connection,SqlWriteExecutor.Prepare(intent,adapter));
            if(result.State==SqlWriteExecutionState.Unconfirmed)
                result=SqlWriteExecutor.ReconcileOwnedSchema32(connection,nonce,intent); // never resend the intent
            _=SqlWriteReceipt.RequireConfirmed(session,intent,result);
            return result;
        }

        var creationOriginal=SqlStageCreationCommand.CaptureOwnedSchema32Async(connection,nonce,Parent,rest:false).GetAwaiter().GetResult();
        Require(creationOriginal.FullId==Parent && creationOriginal.ObjectId==12 &&
            creationOriginal.AgreementId is null && creationOriginal.Members.Count==0 && !creationOriginal.Rest,
            "Fixture must start with an empty stage group.");
        var creation=SqlStageCreationCommand.CreateOwnedSchema32(nonce,creationOriginal,Guid.NewGuid(),session);
        var createdResult=Confirm(creation,creation.Intent);
        int stage=checked((int)creation.ReadConfirmedCreatedIdAsync(connection,session,createdResult).GetAwaiter().GetResult());
        Require(stage>0 && stage!=Parent && stage!=40,"Unexpected generated fixture stage.");
        SqlLinkedFinancialGraph.Snapshot emptyStage;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            RequireCreationMarker(conn,tx,stage,creation.Intent.OperationId);
            emptyStage=SqlLinkedFinancialGraph.Read(conn,tx,stage);
            Require(!emptyStage.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.System or SqlWriteEntity.Position or SqlWriteEntity.Act or SqlWriteEntity.ActLine),
                "Created regular stage must be empty.");
            ParentUnchanged(tx);tx.Commit();
        }

        var original=SqlStageAllocationCommand.CaptureOwnedSchema32Async(connection,nonce,Parent,stage,Sources).GetAwaiter().GetResult();
        Require(original.Group.Members is [var member] && member.Id==stage && !member.Locked && !member.Rest && !member.HasTarget &&
            original.Rows.Count==Sources.Length && original.Rows.Select(r=>r.Id).SequenceEqual(Sources) &&
            original.Rows.All(r=>r.Source is [{SystemId:SourceSystem,ParentId:null,SourceId:null}] &&
                r.Source[0].Quantity.MatchesNative(1d) && r.Destination(stage).Count==0 && r.Allocations.Count==0),
            "Fixture allocation does not have the exact two unallocated ordinary roots.");
        var allocation=SqlStageAllocationCommand.CreateOwnedSchema32(nonce,original,
            Sources.Select(id=>new SqlStageAllocationCommand.Input(stage,id,1m,Inline:false)),Guid.NewGuid(),session);
        var allocated=Confirm(allocation,allocation.Intent);

        long[] Verify(SqlStageAllocationCommand writer,SqlWriteExecutionResult execution,bool present)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,writer.Intent,execution);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var values=writer.ReadReceiptValues(conn,tx,default);
            Require(values.Count==receipt.Changes.Count && receipt.Changes.All(c=>
                values.TryGetValue(c.Target,out var value) && value.Equals(c.After)),"Exact native allocation receipt differs.");
            var native=SqlStageAllocationCommand.Read(conn,tx,Parent,[stage],Sources);
            Require(native.Rows.Select(r=>r.Id).SequenceEqual(Sources),"Fixture allocation source membership changed.");
            long[] ids=[];
            if(present)
            {
                ids=native.Rows.Select(r=>
                {
                    Require(r.Destination(stage) is [var copy] && copy.SourceId==r.Id &&
                        copy.SourceSystem==SourceSystem && copy.ParentId is null && !copy.HasSourceRow &&
                        copy.Quantity.MatchesNative(1d) && copy.Formulas.MatchesNative("{}"),
                        "Native inherited stage position differs.");
                    return r.Destination(stage)[0].Id;
                }).ToArray();
                var owner=SqlFinancialGraphOriginal.Capture(conn,tx,stage,nonce,estimateCells:true);
                var model=LinkedStageClientMoney.TryRead(conn,tx,owner,default);
                Require(SqlFinancialGraphCommand.HasLinkedRootPublicationGraph(owner with {ClientStageMoney=model}) &&
                    owner.Identity.StageOf==Parent && ids.Distinct().Count()==Sources.Length &&
                    owner.Graph.Cells.Keys.Count(k=>k is {Entity:SqlWriteEntity.Position,Field:"system_id"})==Sources.Length &&
                    ids.All(id=>owner.Graph.Cells[new(SqlWriteEntity.Position,id,"price")].MatchesNative(0d)),
                    "New leaf stage does not have the exact native editable basis.");
            }
            else
                Require(native.Rows.All(r=>r.Destination(stage).Count==0 && r.Allocations.Count==0) &&
                    SqlLinkedFinancialGraph.Same(emptyStage,SqlLinkedFinancialGraph.Read(conn,tx,stage)),
                    "Own allocation inverse did not restore the exact empty stage, including its created section.");
            ParentUnchanged(tx);
            tx.Commit();
            return ids;
        }

        _=Verify(allocation,allocated,present:true);
        // The real allocation inverse owns the just-created positions and
        // section. Exercise it, then use its exact own inverse to recreate
        // the fixture. The physical IDs need not be the same on redo.
        var inverse=allocation.CreateInverse(session,allocated,Guid.NewGuid());
        var removed=Confirm(inverse,inverse.Intent);
        _=Verify(inverse,removed,present:false);
        var redo=inverse.CreateInverse(session,removed,Guid.NewGuid());
        var restored=Confirm(redo,redo.Intent);
        var ids=Verify(redo,restored,present:true);
        Console.WriteLine($"LEAF_FIXTURE_READY parent={Parent} stage={stage} sources={string.Join(',',Sources)} rows={string.Join(',',ids)} "+
            $"creation_op={creation.Intent.OperationId:D} allocation_redo_op={redo.Intent.OperationId:D} exact_allocation_inverse=True");
        return 0;
    }
}