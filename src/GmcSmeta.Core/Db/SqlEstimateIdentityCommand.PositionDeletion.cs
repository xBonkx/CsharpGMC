using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Stable top-to-bottom order for the receipt; the native preimage owns each
    // procurement's actual parent and its original PK (a separate ID namespace).
    private sealed record PositionRemoval(long[] Ids,long[] ProcurementIds);
    internal bool IsPositionRemoval => resize?.Removal is not null;

    internal static bool SupportsPositionRemoval(SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal financial,
        IReadOnlyList<long> ids) =>
        ids.Count is >0 and <=EstimateDragPlan.MaxPositions && ids.Distinct().Count()==ids.Count &&
        identity.Owner is { Schema32Fixture:true,Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,
            BaseContractId:null,AnnexNumber:"" } && identity.EstimateCells &&
        financial.HistoricalSale is null && financial.EstimateCells && identity.Owner==financial.Identity &&
        identity.Nonce==financial.FixtureNonce && financial.Graph.OwnerId==identity.Owner.ContractId &&
        ids.All(id=>id>0 && identity.Rows.TryGetValue(id,out var row) &&
            row is {System:>0,Parent:null,SourceOwner:null,StageSource:null,Outside:false} &&
            !identity.HasChildren(id) && row.Extra.Value is (null or string) && OrdinarySummaryGroupMetadata(row.Extra.Value as string)) &&
        (financial.Graph is {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false} || !DependentReplacement(financial.Graph));

    internal static Task<SqlWritePreparedCommand> PreparePositionRemovalAsync(string connection,SqlEstimateIdentityOriginal owner,
        SqlFinancialGraphOriginal financial,EstimateDocument document,EstimateRow[] displayed,SqlWriteFeedCursor shown,Guid session) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var ids=displayed.OrderBy(row=>row.SortKey).Select(row=>(long)row.Id).ToArray();
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                !SupportsPositionRemoval(owner,financial,ids) || document.ContractId!=owner.Owner.ContractId || document.Locked ||
                document.MoneyFromStages || document.NativePositionOrders is not {} orders || orders.Count!=document.Positions ||
                displayed.Any(row=>row.SortKey<0 || row.SortKey>=document.Rows.Count || !ReferenceEquals(document.Rows[row.SortKey],row) ||
                    row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || row.ParentPositionId.HasValue ||
                    owner.Rows[row.Id].System!=row.SystemId)) throw RemovalChanged();
            var systems=ids.Select(id=>owner.Rows[id].System).Distinct().ToArray();
            var touched=systems.ToHashSet();
            var source=ReadResize(conn,tx,owner,systems,ids,[],ct);
            var peers=orders.Where(e=>touched.Contains(e.Value.SystemId)).ToArray();
            if(peers.Length!=source.Orders.Count || peers.Any(e=>!source.Orders.TryGetValue(e.Key,out var order) ||
                e.Value.SystemId!=source.Sections[e.Key] || e.Value.Order!=order || e.Value.ParentId!=source.Parents[e.Key] ||
                source.Parents[e.Key] is long parent && (!source.Parents.TryGetValue(parent,out var grandParent) || grandParent.HasValue ||
                    source.Sections[parent]!=e.Value.SystemId)) ||
                source.Tables[1].Select(q=>Number(q,"position_id")).Distinct().Count()!=source.Tables[1].Count ||
                source.Tables[2].Count!=0 || source.Tables[3].Count!=0) throw RemovalChanged();
            foreach(var native in source.Tables[0])
            {
                var id=Number(native);
                if(!MatchesResizeDisplayed(owner.Rows[id],native) || !financial.Graph.Cells.TryGetValue(Target(id,"price"),out var sale) ||
                    !sale.MatchesNative(native["price"]) || !financial.Graph.Cells.TryGetValue(Target(id,"purchase_price"),out var purchase) ||
                    !purchase.MatchesNative(native["purchase_price"])) throw RemovalChanged();
            }
            var procurementIds=source.Tables[1].Select(q=>Number(q)).ToArray();
            if(procurementIds.Any(id=>id<=0) || procurementIds.Distinct().Count()!=procurementIds.Length)throw RemovalChanged();
            var removal=new PositionRemoval(ids,procurementIds);
            RequirePositionRemovalBoundary(conn,tx,owner.Owner,removal,false,ct);
            var cmd=new SqlEstimateIdentityCommand(owner,new ResizePlan(systems,source,[],null,[],removal),
                Guid.NewGuid(),session,null,null);
            return SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        },CancellationToken.None);

    private static SqlWriteDependencyException RemovalChanged() =>
        new("Удаление недоступно: позиция, порядок строк или связи КП изменились.");

    // In addition to ReadResize's exact native family and order, pin the independent
    // document ranges even when restoring into an empty section. Do not cascade
    // through another table's FK to procurement, or adopt a rehomed procurement ID.
    private static void RequirePositionRemovalBoundary(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        PositionRemoval removal,bool absent,CancellationToken ct)
    {
        var hold=tx.IsolationLevel==IsolationLevel.Snapshot?"":" WITH(HOLDLOCK)";
        using var cmd=new SqlCommand($"""
            SELECT 1 WHERE EXISTS(SELECT 1 FROM dbo.contracts d{hold} WHERE d.stage_of=@contract)
                OR EXISTS(SELECT 1 FROM dbo.contracts d{hold} WHERE d.base_contract_id=@contract)
                OR EXISTS(SELECT 1 FROM dbo.acts a{hold} WHERE a.contract_id=@contract)
                OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links l{hold} WHERE l.document_id=@contract)
                OR OBJECTPROPERTY(OBJECT_ID(N'dbo.positions'),N'TableHasIdentity')<>1
                OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.positions') AND is_computed=1)
                OR (@hasProcurement=1 AND (
                    OBJECTPROPERTY(OBJECT_ID(N'dbo.procurement'),N'TableHasIdentity')<>1
                    OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.procurement') AND is_computed=1)
                    OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.procurement'))
                    OR (@absent=1 AND EXISTS(SELECT 1 FROM OPENJSON(@historic) WITH(id bigint '$') k
                        JOIN dbo.procurement q{hold} ON q.id=k.id))));
            SELECT tr.parent_id,CASE WHEN tr.type=N'TR' AND tr.parent_class=1 AND tr.is_instead_of_trigger=0
                    AND tr.is_not_for_replication=0 AND tr.name=N'gmc_v2_guard_'+CONVERT(nvarchar(16),tr.parent_id)
                    AND m.trigger_object_id=tr.object_id
                    AND m.definition_hash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(tr.object_id)))
                THEN OBJECT_DEFINITION(tr.object_id) END
            FROM sys.triggers tr LEFT JOIN dbo.gmc_write_guard_manifest m ON m.table_object_id=tr.parent_id
            WHERE @hasProcurement=1 AND tr.parent_id=OBJECT_ID(N'dbo.procurement') AND tr.is_disabled=0;
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
        var procurement=removal.ProcurementIds.Length!=0;
        cmd.Parameters.Add("@hasProcurement",SqlDbType.Bit).Value=procurement;
        cmd.Parameters.Add("@historic",SqlDbType.NVarChar,-1).Value=absent?JsonSerializer.Serialize(removal.ProcurementIds):"[]";
        cmd.Parameters.Add("@absent",SqlDbType.Bit).Value=absent;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
        if(reader.Read() || !reader.NextResult())throw RemovalChanged();
        // Both normal installers use GuardDdl. Neither a matching name nor a
        // locally altered manifest is proof that a trigger only checks admission.
        if(procurement && (!reader.Read() || reader.IsDBNull(1) ||
            reader.GetString(1).Replace("\r\n","\n",StringComparison.Ordinal)!=
                SqlWriteProtocolSchema.GuardDdl("procurement",reader.GetInt32(0)).Replace("\r\n","\n",StringComparison.Ordinal)))
            throw RemovalChanged();
        if(reader.Read() || reader.NextResult())throw RemovalChanged();
    }

    private byte[] ResizeArtifact(ResizeState state)
    {
        if(resize!.Removal is not {} removal)return EncodeResizeProof(Intent,Nonce,state.Ids,state.Digest);
        // Bind the non-empty historic ID vector to its actual (possibly empty) state.
        return EncodeResizeProof(Intent,Nonce,removal.Ids,state.Digest)
            .Append(PositionRemovalState(state,removal)).ToArray();
    }

    private static byte PositionRemovalState(ResizeState state,PositionRemoval removal) =>
        state.Ids.Length==0?(byte)0:state.Ids.SequenceEqual(removal.Ids)?(byte)1:throw RemovalChanged();

    private void RequirePositionRemovalArtifact(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,
        ResizeState state,PositionRemoval removal,CancellationToken ct)
    {
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,SqlWriteGeneratedIds.PayloadBytes(removal.Ids.Length)+33,ct);
        if(bytes is null || bytes[^1]!=PositionRemovalState(state,removal))throw RemovalChanged();
        VerifyResizeProof(bytes[..^1],request,Nonce,removal.Ids,state.Digest);
    }
}
