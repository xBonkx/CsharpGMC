using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlKpCopyCommand
{
    private sealed record Inverse(SqlWriteIntent Forward,SqlKpCopyReceiptMap Map,byte[] Payload);
    private readonly Inverse? inverse;

    internal Task<SqlKpCopyCommand> PrepareOwnUndoAsync(string connection,Guid owner,
        SqlWriteExecutionResult result,Guid operation,SqlWriteFeedCursor displayed,long expectedTarget,CancellationToken token=default)
    {
        if(inverse is not null || operation==Guid.Empty || operation==Intent.OperationId)
            throw SqlKpCopyDestinationProof.Changed();
        _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(!current.IsCompletedContinuationOf(displayed) || current.ProtocolEpoch!=Intent.ProtocolEpoch ||
                !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(FixtureKind))
                throw SqlKpCopyDestinationProof.Changed();
            return CreateUndo(owner,result,operation,SqlKpCopyReceiptMap.ReadStored(conn,tx,Intent,ct),expectedTarget);
        },token);
    }

    internal SqlKpCopyCommand CreateUndo(Guid owner,SqlWriteExecutionResult result,Guid operation,byte[] payload,long expectedTarget)
    {
        if(inverse is not null || operation==Guid.Empty || operation==Intent.OperationId)
            throw SqlKpCopyDestinationProof.Changed();
        var ack=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        var frozen=payload.ToArray();
        if(ack.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(frozen))
            throw SqlKpCopyDestinationProof.Changed();
        var map=SqlKpCopyReceiptMap.Decode(frozen,Intent,FixtureNonce,basis.SourceId);
        if(map.TargetId!=expectedTarget || map.DestinationDigest is null) throw SqlKpCopyDestinationProof.Changed();
        return new(this,operation,owner,new(Intent,map,frozen));
    }

    private SqlKpCopyCommand(SqlKpCopyCommand forward,Guid operation,Guid owner,Inverse undo)
    {
        FixtureNonce=forward.FixtureNonce;
        basis=forward.basis;
        desired=forward.desired;
        inverse=undo;
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,undo.Map.TargetId,"kp_copy_own_undo");
        Intent=new(operation,owner,FixtureKind,
            [new(target,SqlWriteValue.From(undo.Forward.OperationId.ToString("N")),SqlWriteValue.From(null))],
            [new(new(SqlWriteEntity.Contract,undo.Map.TargetId,"kp_copy_own_postimage"),
                SqlWriteValue.From(undo.Map.DestinationDigest)),
             new(new(SqlWriteEntity.Object,basis.ObjectId,"kp_copy_own_owner"),SqlWriteValue.From(basis.ObjectId))],
            protocolEpoch:undo.Forward.ProtocolEpoch);
    }

    private SqlWriteScopePlan UndoScope(long target) => new([
        new(new(SqlWriteEntity.Object,basis.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Object,basis.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
        new(new(SqlWriteEntity.Contract,target,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
        new(new(SqlWriteEntity.Contract,target,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
        new(new(SqlWriteEntity.Contract,target,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
        new(new(SqlWriteEntity.Contract,target,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
    ]);

    private SqlWriteReceipt ApplyUndo(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,Inverse undo)
    {
        var id=undo.Map.TargetId;
        SqlKpCopyUndoSql.RequireSchema(conn,tx);
        if(!undo.Payload.AsSpan().SequenceEqual(SqlKpCopyReceiptMap.ReadForUndo(conn,tx,undo.Forward)) ||
            !HasExpectedTarget(conn,tx,basis.ObjectId,id,beforeCommit:true,default) ||
            !StringComparer.Ordinal.Equals(undo.Map.DestinationDigest,
                SqlKpCopyDestinationProof.Read(conn,tx,basis.ObjectId,undo.Map)))
            throw SqlKpCopyDestinationProof.Changed();
        SqlKpCopyUndoSql.RequireNoIncoming(conn,tx,undo.Map,removed:false);
        SqlKpCopyUndoSql.RemoveOnlyMappedRows(conn,tx,basis.ObjectId,undo.Map);
        var audit=SqlServerWorkspace.LogOwnKpCopyUndo(conn,tx,id,basis.ObjectId,intent.OperationId,undo.Forward.OperationId);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        SqlWriteReceiptStore.RecordKpCopy(conn,tx,this,receipt);
        SqlKpCopyUndoSql.RequireSchema(conn,tx);
        SqlKpCopyUndoSql.RequireNoIncoming(conn,tx,undo.Map,removed:true);
        using var proof=new SqlCommand("""
            SELECT l.id,l.[user],l.entity,l.entity_id,l.action,l.details,l.contract_id,l.object_id
            FROM dbo.change_log l JOIN dbo.objects o ON o.id=l.object_id AND o.archived=0
            WHERE l.id=@audit AND l.ts=@ts;
            """,conn,tx);
        proof.Parameters.Add("@audit",SqlDbType.BigInt).Value=audit.AuditId;
        proof.Parameters.Add("@ts",SqlDbType.DateTime2).Value=audit.Timestamp;
        using var reader=proof.ExecuteReader();
        SqlServerWorkspace.RequireExactWorkspaceAudit(reader,audit);
        return receipt;
    }
}

public static partial class SqlServerWorkspace
{
    internal static WorkspaceAuditEvidence LogOwnKpCopyUndo(SqlConnection conn,SqlTransaction tx,long id,long owner,
        Guid operation,Guid forward) => Log(conn,tx,"contract",id,"undo_kp_copy",
            operation.ToString("N")+":"+forward.ToString("N"),id,owner,captureExact:true) ??
            throw SqlKpCopyDestinationProof.Changed();
    internal static string OwnKpArchiveKey(long id)=>KpArchiveKey(id);
}

internal static partial class SqlKpCopyUndoSql
{
    internal enum Side { Contract,System,Position }
    internal sealed record Edge(string Table,string Column,Side Target,bool AllowOwnChildren=false);
    internal static IReadOnlyList<Edge> Incoming { get; }=Array.AsReadOnly(new Edge[]
    {
        new("contracts","base_contract_id",Side.Contract),new("contracts","stage_of",Side.Contract),
        new("agreement_migration_links","document_id",Side.Contract),
        new("acts","contract_id",Side.Contract),new("attachments","contract_id",Side.Contract),
        new("smr_costs","contract_id",Side.Contract),new("spec_revisions","contract_id",Side.Contract),
        new("price_history","contract_id",Side.Contract),
        new("systems","parent_id",Side.System,true),new("systems","stage_sys_src",Side.System),
        new("positions","parent_id",Side.Position,true),new("positions","stage_src",Side.Position),
        new("act_lines","position_id",Side.Position),new("shipment_lines","position_id",Side.Position),
        new("procurement","position_id",Side.Position),new("movements","position_id",Side.Position)
    });
    private static readonly Edge[] Owners=[new("systems","contract_id",Side.Contract),new("positions","system_id",Side.System)];

    // Extra application tables require an explicit review of semantic links.
    // FK metadata cannot find stage/owner/metadata links defined in code.
    private const string KnownTables = """
        N'meta',N'objects',N'companies',N'contracts',N'systems',N'positions',N'acts',N'act_lines',
        N'change_log',N'catalog_items',N'price_history',N'tags',N'suppliers',N'procurement',
        N'smr_costs',N'shipments',N'shipment_lines',N'movements',N'spec_revisions',N'attachments',
        N'agreements',N'agreement_files',N'agreement_migration_links',N'access_lists',N'cars',N'people',
        N'presence',N'metal_entries',N'trash',N'statements',N'__pilot_provenance',
        N'gmc_write_protocol',N'gmc_write_operations',N'gmc_write_adapters',N'gmc_write_guard_manifest',
        N'gmc_write_runtime',N'gmc_write_runtime_principals'
        """;

    internal static string SchemaSql(bool systemOnly=false,bool requireSeekIndexes=true)
    {
        var reviewed=Incoming.Concat(Owners).Where(edge=>!systemOnly || edge.Target!=Side.Contract ||
            edge.Table=="systems" && edge.Column=="contract_id").ToArray();
        var indexKeys=reviewed.Select(x=>x.Table+"|"+x.Column)
            .Concat(["objects|id","contracts|id","systems|id","positions|id"]);
        if (!systemOnly) indexKeys=indexKeys.Append("meta|key");
        var fks=reviewed.Select(x=>"(N'"+x.Table+"',N'"+x.Column+"',N'"+Table(x.Target)+"')");
        var roots=systemOnly ? "OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')" :
            "OBJECT_ID(N'dbo.contracts'),OBJECT_ID(N'dbo.systems'),OBJECT_ID(N'dbo.positions')";
        // System-copy undo explicitly deletes its own children first and checks
        // there is no remaining incoming edge before deleting their parents.
        var deleteRule=systemOnly ? "fk.delete_referential_action NOT IN (0,1)" : "fk.delete_referential_action<>0";
        return """
            SELECT CONVERT(bit,CASE WHEN (
            """ + SqlWriteProtocolAdmission.MetadataVisiblePredicate + """
            ) AND NOT EXISTS(SELECT 1 FROM sys.tables t WHERE t.is_ms_shipped=0 AND
                (t.schema_id<>SCHEMA_ID(N'dbo') OR t.is_external=1 OR t.is_memory_optimized=1 OR t.temporal_type<>0 OR t.is_filetable=1
                  OR t.name NOT IN(
            """ + KnownTables + """
                )))
            AND NOT EXISTS(SELECT 1 FROM sys.security_policies WHERE is_enabled=1)
            """ + (requireSeekIndexes ? """
            AND NOT EXISTS(SELECT 1 FROM (VALUES
            """ + string.Join(",",indexKeys.Select(s=>{var p=s.Split('|');return "(N'"+p[0]+"',N'"+p[1]+"')";})) + """
            ) wanted(tbl,col) WHERE NOT EXISTS(
                SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+wanted.tbl,N'U') AND i.type IN(1,2)
                    AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1
                    AND k.key_ordinal=1 AND k.is_included_column=0 AND c.name=wanted.col
                    AND c.is_computed=0 AND c.user_type_id=c.system_type_id
                    AND (wanted.tbl=N'meta' AND c.system_type_id=TYPE_ID(N'nvarchar')
                         OR wanted.tbl<>N'meta' AND c.system_type_id=TYPE_ID(N'bigint'))
                    AND (wanted.col<>N'id' AND wanted.tbl<>N'meta'
                         OR i.is_unique=1 AND NOT EXISTS(SELECT 1 FROM sys.index_columns other
                             WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1))))
            """ : "") + """
            AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys fk
                WHERE fk.referenced_object_id IN(
            """ + roots + """
                ) AND (fk.is_disabled=1 OR fk.is_not_trusted=1 OR fk.is_not_for_replication=1
                    OR
            """ + " " + deleteRule + " " + """
                    OR (SELECT COUNT(*) FROM sys.foreign_key_columns n WHERE n.constraint_object_id=fk.object_id)<>1
                    OR NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns n
                        JOIN sys.tables t ON t.object_id=n.parent_object_id AND t.schema_id=SCHEMA_ID(N'dbo')
                        JOIN sys.columns p ON p.object_id=n.parent_object_id AND p.column_id=n.parent_column_id
                        JOIN sys.columns r ON r.object_id=n.referenced_object_id AND r.column_id=n.referenced_column_id
                        JOIN (VALUES
            """ + string.Join(",",fks) + """
                        ) reviewed(tbl,col,target) ON reviewed.tbl=t.name AND reviewed.col=p.name
                            AND OBJECT_ID(N'dbo.'+reviewed.target,N'U')=n.referenced_object_id
                        WHERE n.constraint_object_id=fk.object_id AND r.name=N'id')))
            THEN 1 ELSE 0 END);
            """;
    }

    internal static bool IsSnapshotSchemaEligible(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return ReadSchemaEligibility(conn, tx, token);
    }

    internal static void RequireSchema(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.Serializable)
            throw SqlKpCopyDestinationProof.Changed();
        if(!ReadSchemaEligibility(conn, tx, default))
            throw new SqlWriteDependencyException("Отмена КП недоступна: не подтверждены адресные индексы, состав таблиц или входящие FK.");
    }

    private static bool ReadSchemaEligibility(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        using var cmd = new SqlCommand(SchemaSql(), conn, tx) { CommandTimeout = 30 };
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }

    internal static string DependencySql(bool removed)
    {
        const string hint=" WITH (HOLDLOCK,FORCESEEK)";
        var probes=Incoming.Select(edge=>
        {
            var table="dbo."+edge.Table+" d"+hint;
            var target= edge.Target==Side.Contract ? " WHERE d.["+edge.Column+"]=@target" :
                " JOIN @"+Table(edge.Target)+" m ON d.["+edge.Column+"]=m.id";
            var own=edge.AllowOwnChildren && !removed ?
                " AND NOT EXISTS(SELECT 1 FROM @"+Table(edge.Target)+" own WHERE own.id=d.id)" : "";
            return "EXISTS(SELECT 1 FROM "+table+target+own+")";
        }).ToList();
        probes.Add("EXISTS(SELECT 1 FROM dbo.meta"+hint+" WHERE [key]=@archive)");
        if(removed)
        {
            // Search by the former PK, not just original membership: a
            // relocated retained row does not count as successful removal.
            probes.AddRange([
                "EXISTS(SELECT 1 FROM dbo.contracts"+hint+" WHERE id=@target)",
                "EXISTS(SELECT 1 FROM @systems m JOIN dbo.systems d"+hint+" ON d.id=m.id)",
                "EXISTS(SELECT 1 FROM @positions m JOIN dbo.positions d"+hint+" ON d.id=m.id)",
                "EXISTS(SELECT 1 FROM dbo.systems"+hint+" WHERE contract_id=@target)",
                "EXISTS(SELECT 1 FROM @systems m JOIN dbo.positions d"+hint+" ON d.system_id=m.id)"
            ]);
        }
        // No per-edge probe may choose a scan fallback.
        return MapsSql+string.Concat(probes.Select(p=>"IF "+p+" THROW 51007,'Own KP graph has dependent or surviving rows',1;\n"));
    }

    internal static void RequireNoIncoming(SqlConnection conn,SqlTransaction tx,SqlKpCopyReceiptMap map,bool removed)
    {
        using var cmd=Bind(conn,tx,map,DependencySql(removed));
        cmd.Parameters.Add("@archive",SqlDbType.NVarChar,64).Value=SqlServerWorkspace.OwnKpArchiveKey(map.TargetId);
        cmd.ExecuteNonQuery();
        RequireSemanticDeletionEdges(conn,tx,map.TargetId,map.Positions.Select(p=>p.Target).ToArray(),
            map.Sections.Select(s=>s.Target).ToArray(),allowOwnedAreaOrigins:!removed,requireSchema:false,default);
    }

    // One NO ACTION delete per table, with explicit mapped rows only. A
    // same-table parent FK checks at statement end; systems before contract.
    internal const string RemovalSql=MapsSql+"""
        DELETE p FROM @positions m JOIN dbo.positions p ON p.id=m.id
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@target
            JOIN @systems s ON s.id=sy.id OPTION (FORCE ORDER, LOOP JOIN);
        IF @@ROWCOUNT<>@positionCount THROW 51007,'Own KP position deletion mismatch',1;
        DELETE sy FROM @systems m JOIN dbo.systems sy ON sy.id=m.id WHERE sy.contract_id=@target OPTION (FORCE ORDER, LOOP JOIN);
        IF @@ROWCOUNT<>@systemCount THROW 51007,'Own KP section deletion mismatch',1;
        DELETE FROM dbo.contracts WHERE id=@target AND object_id=@owner;
        IF @@ROWCOUNT<>1 THROW 51007,'Own KP deletion mismatch',1;
        """;

    internal static void RemoveOnlyMappedRows(SqlConnection conn,SqlTransaction tx,long owner,SqlKpCopyReceiptMap map)
    {
        using var cmd=Bind(conn,tx,map,RemovalSql);
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
        cmd.Parameters.Add("@positionCount",SqlDbType.Int).Value=map.Positions.Count;
        cmd.Parameters.Add("@systemCount",SqlDbType.Int).Value=map.Sections.Count;
        cmd.ExecuteNonQuery();
    }

    private static string Table(Side side)=>side switch
    { Side.Contract=>"contracts",Side.System=>"systems",Side.Position=>"positions",_=>throw new ArgumentOutOfRangeException(nameof(side)) };

    private const string MapsSql="""
        SET NOCOUNT ON;
        DECLARE @systems TABLE(id bigint PRIMARY KEY);
        DECLARE @positions TABLE(id bigint PRIMARY KEY);
        INSERT @systems SELECT id FROM OPENJSON(@systemsJson) WITH(id bigint '$');
        INSERT @positions SELECT id FROM OPENJSON(@positionsJson) WITH(id bigint '$');
        """;

    private static SqlCommand Bind(SqlConnection conn,SqlTransaction tx,SqlKpCopyReceiptMap map,string sql)
        => BindTargets(conn,tx,map.TargetId,map.Sections.Select(x=>x.Target),map.Positions.Select(x=>x.Target),sql);

    private static SqlCommand BindTargets(SqlConnection conn,SqlTransaction tx,long target,
        IEnumerable<long> systems,IEnumerable<long> positions,string sql)
    {
        var cmd=new SqlCommand(sql,conn,tx) { CommandTimeout=30 };
        cmd.Parameters.Add("@target",SqlDbType.BigInt).Value=target;
        cmd.Parameters.Add("@systemsJson",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(systems);
        cmd.Parameters.Add("@positionsJson",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(positions);
        return cmd;
    }
}
