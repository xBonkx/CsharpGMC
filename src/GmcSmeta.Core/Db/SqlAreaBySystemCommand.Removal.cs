using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    private readonly ReopenedSource.Removal? removal;
    private readonly Inverse? priorRemoval;
    private readonly bool restoring;
    internal bool IsRemovalHistory => removal is not null;
    internal bool RestoresRemoval => restoring;

    // Candidate is confined to the reviewed synthetic LocalDB module.
    // No installation or permission changes from the application.
    private static bool HasRemovalModule(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var cmd=new SqlCommand("""
            SELECT OBJECT_DEFINITION(p.object_id)
            FROM sys.procedures p JOIN sys.crypt_properties cp ON cp.major_id=p.object_id AND cp.class=1
            JOIN sys.certificates c ON c.thumbprint=cp.thumbprint
            WHERE p.object_id=OBJECT_ID(N'dbo.RestoreOwnAreaDeletionV2',N'P')
              AND SERVERPROPERTY('IsLocalDB')=1 AND c.name=N'AreaRestoreCert' AND cp.crypt_type='SPVC'
              AND HAS_PERMS_BY_NAME(N'dbo.RestoreOwnAreaDeletionV2','OBJECT','EXECUTE')=1
              AND HAS_PERMS_BY_NAME(N'dbo.systems','OBJECT','ALTER')=0
              AND HAS_PERMS_BY_NAME(N'dbo.positions','OBJECT','ALTER')=0
              AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.positions'))=24
              AND NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.positions')
                  AND (is_hidden=1 OR is_computed=1 OR system_type_id<>user_type_id))
            """,conn,tx);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        if(SqlReadCancellation.Scalar(cmd,token) is not string sql) return false;
        var start=sql.IndexOf("CREATE PROCEDURE",StringComparison.Ordinal);
        if(start<0) return false;
        var bytes=System.Text.Encoding.Unicode.GetBytes(sql[start..].Replace("\r","").Trim());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))==
            "1994DB349769D607031903F93016F51EBEFF12E6E471D3DA9FBC01697CC9D1AA";
    }

    internal static ReopenedSource.Removal? ReadRemoval(SqlConnection conn,SqlTransaction tx,string nonce,
        Inspection observed,Guid session,long summary,CancellationToken token)
    {
        if(tx.IsolationLevel!=IsolationLevel.Snapshot || !HasRemovalModule(conn,tx,token) ||
            !Original.SupportsWholeCreation(conn,tx,token)) return null;
        var plan=ReopenedSource.ResolveRemoval(nonce,observed,session,summary,
            (id,size)=>SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,id,size,token));
        if(plan is not null) CheckRemovalEdges(conn,tx,plan,false,token);
        return plan;
    }

    private static CellWriteBaseline RemovalImage(ReopenedSource.Removal plan,bool deleted) =>
        deleted ? plan.Deleted : plan.Basis.ProjectCollapsed([plan.Summary,plan.Section]);

    internal static SqlAreaBySystemCommand PrepareRemoval(string nonce,ReopenedSource.Removal plan,
        Guid operation,Guid session) => new(nonce,plan,operation,session,false,null);

    private SqlAreaBySystemCommand(string nonce,ReopenedSource.Removal plan,Guid operation,Guid session,
        bool restore,Inverse? previous)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || operation==plan.Origin.OperationId ||
            session!=plan.Origin.ClientSessionId || operation==previous?.Source.OperationId ||
            previous is not null && previous.Source.ClientSessionId!=session || restore && previous is null)
            throw new SqlWriteDependencyException("Не подтверждена собственная операция удаления м².");
        FixtureNonce=nonce;
        original=plan.Basis;
        removal=plan;
        priorRemoval=previous;
        restoring=restore;
        previouslyExpanded=[];
        before=RemovalImage(plan,deleted:restore);
        protectedOriginal=ProtectedOriginal.Capture(original,original.Image.DocumentFingerprintV1(),GeneratedCount);
        var contract=original.Identity.ContractId;
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,contract,"m2_removal");
        var dependencies=original.Identity.Dependencies()
            .Append(new(new(SqlWriteEntity.Contract,contract,"m2_source_operation"),SqlWriteValue.From(plan.Origin.OperationId)))
            .Append(new(new(SqlWriteEntity.Contract,contract,"m2_native_preimage"),SqlWriteValue.From(protectedOriginal.Digest)))
            .Append(new(new(SqlWriteEntity.Contract,contract,"m2_owner_sid"),SqlWriteValue.From(original.Principal)));
        if(previous is not null)
            dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,contract,"m2_previous"),SqlWriteValue.From(previous.Source.OperationId)));
        Intent=new(operation,session,FixtureKind,
            [new(target,SqlWriteValue.From(before.DocumentFingerprintV1()),
                SqlWriteValue.From(RemovalImage(plan,deleted:!restore).DocumentFingerprintV1()))],
            dependencies,protocolEpoch:original.Identity.ProtocolEpoch);
    }

    internal SqlAreaBySystemCommand ReverseRemoval(SqlWriteExecutionResult result,Guid operation,Guid session)
    {
        if(removal is null) throw new InvalidOperationException();
        var previous=HistoryIds(result,session);
        if(!previous.Ids.SequenceEqual(new[]{removal.Summary,removal.Section}))
            throw new SqlWriteDependencyException("Изменились ID собственной группы м².");
        return new(FixtureNonce,removal,operation,session,!restoring,previous);
    }

    private static void CheckRemovalEdges(SqlConnection conn,SqlTransaction tx,ReopenedSource.Removal plan,
        bool deleted,CancellationToken token)
    {
        long[] positions=[plan.Summary,..plan.Children];
        SqlServerDatabase.RequireAreaTargetEdges(conn,tx,plan.Section,empty:deleted,
            removedSummaries:deleted?positions:null,removedSystem:deleted,token:token);
        SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,plan.Basis.Identity.ContractId,positions,[plan.Section],
            allowOwnedAreaOrigins:false,requireSchema:false,token:token,snapshotPreview:tx.IsolationLevel==IsolationLevel.Snapshot);
    }

    private SqlWriteReceipt ApplyRemoval(SqlConnection conn,SqlTransaction tx,ReopenedSource.Removal plan)
    {
        if(!HasRemovalModule(conn,tx,default) || !Original.SupportsWholeCreation(conn,tx,default))
            throw new SqlWriteDependencyException("Не подтверждена схема связей м².");
        var collapsed=RemovalImage(plan,false);
        var verified=ReopenedSource.ResolveRemoval(FixtureNonce,new(original.Identity,collapsed,original.Principal),
            Intent.ClientSessionId,plan.Summary,(id,size)=>SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,id,size,default));
        if(verified is null || verified.Origin!=plan.Origin || verified.Section!=plan.Section ||
            !verified.Children.SequenceEqual(plan.Children) || !Original.MatchesImage(verified.Deleted,plan.Deleted))
            throw new SqlWriteDependencyException("Исходный состав группы м² изменился.");
        if(priorRemoval is not null) RequireStored(conn,tx,priorRemoval,default);
        CheckRemovalEdges(conn,tx,plan,restoring,default);
        var deletion=restoring ? priorRemoval!.Source : new SqlWriteGeneratedIds.RequestIdentity(Intent);
        using var cmd=new SqlCommand("dbo.RestoreOwnAreaDeletionV2",conn,tx){CommandType=CommandType.StoredProcedure};
        cmd.Parameters.Add("@undo",SqlDbType.Bit).Value=restoring;
        cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=deletion.OperationId;
        cmd.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=deletion.ClientSessionId;
        cmd.Parameters.Add("@hash",SqlDbType.Binary,32).Value=Convert.FromHexString(deletion.RequestFingerprint);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@section",SqlDbType.BigInt).Value=plan.Section;
        cmd.Parameters.Add("@summary",SqlDbType.BigInt).Value=plan.Summary;
        cmd.Parameters.Add("@origin",SqlDbType.UniqueIdentifier).Value=plan.Origin.OperationId;
        cmd.ExecuteNonQuery();
        SqlServerDatabase.AreaLog(conn,tx,original.Identity.ContractId,original.Identity.ObjectId,
            $"{original.Title} — {(restoring?"восстановлена":"удалена")} группа м² ({plan.Children.Count})");
        var receipt=new SqlWriteReceipt(Intent,Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            { GeneratedIdentity=EncodeProtectedIds([plan.Section,plan.Summary]) };
        SqlWriteReceiptStore.Record(conn,tx,Intent,receipt);
        RequireStored(conn,tx,new(new(Intent),[plan.Summary,plan.Section]),default);
        RequireCurrent(conn,tx,RemovalImage(plan,!restoring));
        CheckRemovalEdges(conn,tx,plan,!restoring,default);
        return receipt;
    }
}
