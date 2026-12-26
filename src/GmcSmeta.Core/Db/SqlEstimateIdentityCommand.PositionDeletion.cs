using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // One ordinary root, optionally with its own single procurement. The
    // historic row ID is NOT a generated ID and is never substituted on Undo.
    private sealed record PositionRemoval(long Id,long? Procurement);
    internal bool IsPositionRemoval => resize?.Removal is not null;

    internal static bool SupportsPositionRemoval(SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal financial,long id) =>
        identity.Owner is { Schema32Fixture:true,Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,
            BaseContractId:null,AnnexNumber:"" } && identity.EstimateCells &&
        financial.HistoricalSale is null && financial.EstimateCells && identity.Owner==financial.Identity &&
        identity.Nonce==financial.FixtureNonce && financial.Graph.OwnerId==identity.Owner.ContractId &&
        identity.Rows.TryGetValue(id,out var row) && row is { Parent:null,SourceOwner:null,StageSource:null,Outside:false } &&
        !identity.HasChildren(id) && !SqlEstimateIdentityOriginal.Summary(row);

    internal static Task<SqlWritePreparedCommand> PreparePositionRemovalAsync(string connection,SqlEstimateIdentityOriginal owner,
        SqlFinancialGraphOriginal financial,EstimateDocument document,EstimateRow displayed,SqlWriteFeedCursor shown,Guid session) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var id=(long)displayed.Id;
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                !SupportsPositionRemoval(owner,financial,id) || DependentReplacement(financial.Graph) ||
                document.ContractId!=owner.Owner.ContractId || document.Locked ||
                document.MoneyFromStages || document.NativePositionOrders is not {} orders || orders.Count!=document.Positions ||
                displayed.SortKey<0 || displayed.SortKey>=document.Rows.Count || !ReferenceEquals(document.Rows[displayed.SortKey],displayed) ||
                displayed.IsSystem || displayed.IsSub || displayed.IsAreaSummary || displayed.OutOfKp ||
                owner.Rows[id].System!=displayed.SystemId) throw RemovalChanged();
            var system=owner.Rows[id].System;
            var source=ReadResize(conn,tx,owner,[system],[id],[],ct);
            var peers=orders.Where(e=>e.Value.SystemId==system).ToArray();
            if(peers.Length!=source.Orders.Count || peers.Any(e=>!source.Orders.TryGetValue(e.Key,out var order) ||
                e.Value.Order!=order || e.Value.ParentId!=source.Parents[e.Key] ||
                source.Parents[e.Key] is long parent && (!source.Parents.TryGetValue(parent,out var grandParent) || grandParent.HasValue)) ||
                source.Tables[1].Count>1 || source.Tables[2].Count!=0 || source.Tables[3].Count!=0) throw RemovalChanged();
            var native=source.Tables[0].Single();
            if(!MatchesResizeDisplayed(owner.Rows[id],native) || new[]{"price","purchase_price"}.Any(f=>
                !financial.Graph.Cells.TryGetValue(Target(id,f),out var value) || !value.MatchesNative(native[f]))) throw RemovalChanged();
            var removal=new PositionRemoval(id,source.Tables[1].Count==0?null:Number(source.Tables[1][0]));
            RequirePositionRemovalBoundary(conn,tx,owner.Owner,removal,false,ct);
            var cmd=new SqlEstimateIdentityCommand(owner,new ResizePlan([system],source,[],null,[],removal),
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
                OR (@q IS NOT NULL AND (
                    OBJECTPROPERTY(OBJECT_ID(N'dbo.procurement'),N'TableHasIdentity')<>1
                    OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.procurement') AND is_computed=1)
                    OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.procurement'))
                    OR EXISTS(SELECT 1 FROM sys.triggers WHERE parent_id=OBJECT_ID(N'dbo.procurement') AND is_disabled=0)
                    OR (@absent=1 AND EXISTS(SELECT 1 FROM dbo.procurement q{hold} WHERE q.id=@q))));
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
        cmd.Parameters.Add("@q",SqlDbType.BigInt).Value=(object?)removal.Procurement??DBNull.Value;
        cmd.Parameters.Add("@absent",SqlDbType.Bit).Value=absent;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        if(SqlReadCancellation.Scalar(cmd,ct) is not null)throw RemovalChanged();
    }

    private byte[] ResizeArtifact(ResizeState state)
    {
        if(resize!.Removal is not {} removal)return EncodeResizeProof(Intent,Nonce,state.Ids,state.Digest);
        // Bind the non-empty historic ID token to its actual (possibly empty) state.
        return EncodeResizeProof(Intent,Nonce,[removal.Id],state.Digest)
            .Append(PositionRemovalState(state,removal)).ToArray();
    }

    private static byte PositionRemovalState(ResizeState state,PositionRemoval removal) =>
        state.Ids.Length==0?(byte)0:state.Ids is [var id] && id==removal.Id?(byte)1:throw RemovalChanged();

    private void RequirePositionRemovalArtifact(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,
        ResizeState state,PositionRemoval removal,CancellationToken ct)
    {
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,request,SqlWriteGeneratedIds.PayloadBytes(1)+33,ct);
        if(bytes is null || bytes[^1]!=PositionRemovalState(state,removal))throw RemovalChanged();
        VerifyResizeProof(bytes[..^1],request,Nonce,[removal.Id],state.Digest);
    }
}
