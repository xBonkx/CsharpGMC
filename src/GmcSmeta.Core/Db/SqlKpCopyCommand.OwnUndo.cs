using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlKpCopyCommand
{
    private sealed record Inverse(SqlWriteIntent Forward,SqlKpCopyReceiptMap Map,byte[] Payload);
    private readonly Inverse? inverse;

    // Do not hold an already confirmed copy's publication for the optional Undo preview.
    internal Task<bool> ReadUndoSchemaEligibilityAsync(string connection, Guid owner,
        SqlWriteExecutionResult result, SqlWriteFeedCursor confirmed, CancellationToken token = default)
    {
        if (inverse is not null || !confirmed.IsCompletedContinuationOf(basis.Cursor)) throw Changed();
        _ = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, FixtureNonce, (conn, tx, ct) =>
        {
            using var timing=StartupTrace.LiveMeasure("s01_sql_kp_copy_undo_schema_preview");
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, confirmed);
            return SqlKpCopyUndoSql.IsSnapshotSchemaEligible(conn, tx, ct);
        }, token);
    }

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
        var letters=SqlKpCopyUndoSql.RequireSchema(conn,tx);
        if(!undo.Payload.AsSpan().SequenceEqual(SqlKpCopyReceiptMap.ReadForUndo(conn,tx,undo.Forward)) ||
            !HasExpectedTarget(conn,tx,basis.ObjectId,id,beforeCommit:true,default) ||
            !StringComparer.Ordinal.Equals(undo.Map.DestinationDigest,
                SqlKpCopyDestinationProof.Read(conn,tx,basis.ObjectId,undo.Map)))
            throw SqlKpCopyDestinationProof.Changed();
        SqlKpCopyUndoSql.RequireNoIncoming(conn,tx,undo.Map,removed:false,letters);
        SqlKpCopyUndoSql.RemoveOnlyMappedRows(conn,tx,basis.ObjectId,undo.Map);
        var audit=SqlServerWorkspace.LogOwnKpCopyUndo(conn,tx,id,basis.ObjectId,intent.OperationId,undo.Forward.OperationId);
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        SqlWriteReceiptStore.RecordKpCopy(conn,tx,this,receipt);
        if(SqlKpCopyUndoSql.RequireSchema(conn,tx)!=letters) throw SqlKpCopyDestinationProof.Changed();
        SqlKpCopyUndoSql.RequireNoIncoming(conn,tx,undo.Map,removed:true,letters);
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
    private const string LetterArchiveTables = "N'gmc_letters',N'gmc_letter_files',N'gmc_letter_history',N'gmc_letter_releases',N'gmc_letter_sending'";
    private const string LetterArchivePresent = "EXISTS(SELECT 1 FROM sys.tables t WHERE t.schema_id=SCHEMA_ID(N'dbo') AND t.name IN(" + LetterArchiveTables + "))";

    // These are the reviewed current SqlServerLetters.Schema and
    // SqlServerMetalWarehouse.Schema tables, not a prefix/name whitelist.
    // Letter payload/history link ObjectId, ContractId and AgreementId only;
    // files/releases/sending refer to a letter GUID. Metal movements bind
    // object-level stock to private material/lot IDs; the register is an
    // opaque workbook, not an estimate-position graph. Full-contract removal
    // admits only these exact letter shapes and separately proves their soft links.
    // Hash the ordered native columns, defaults, computed/check definitions,
    // primary key and outgoing FK shapes. Names of auto constraints/indexes,
    // business content and current identity counter are intentionally absent.
    // Any new column, computed relationship, changed key or external FK
    // invalidates this exact exception until its semantics are reviewed.
    private const string SystemOnlyAuxiliaryShapes = """
        (N'gmc_letter_files',0x82C0251408BEE540E6100EA25C19979D7D31925565250E559441D239C8F47DB3),
        (N'gmc_letter_history',0x1DC296D89CDC8519F3528C5207822703C54ADA8C729DEBA337BD87EBFB6475CE),
        (N'gmc_letter_releases',0x71012AC2504990A50C5A55E6E43DE3D755E4530738280935F4EDD7CB73DEF5FA),
        (N'gmc_letter_sending',0xD44C81607E4AD51B7EBC9CC366B3F875E8D5D332923FE866807B80610F0FE7E4),
        (N'gmc_letters',0x2C0AA822F251967F9B854B3832F1AD097C139BF125BC60416448015B6FAD908B),
        (N'gmc_metal_lots',0x4BA7177E86174F3EAF16C43FF24D86B61753EF606AE6FE2659E9D40FA7986D15),
        (N'gmc_metal_materials',0x2BCE3F827487B333D21175853403B114139447DA49DFA0B96B80FD2CE95BE7B6),
        (N'gmc_metal_movements',0xD8C5693D7CC120A6445E4F8BACC5E53F576A126186CB89598308874B6420310E),
        (N'gmc_metal_opening',0xF509798518820621A077208F2BE4F2677C561BD63257916ECACBF16DE53EEC7F),
        (N'gmc_metal_register',0xBAE3DAB4D65BA93EA7270D3115893DCDCC6F439FE3B0EC925EEBDC8E65A297C1),
        (N'gmc_metal_register_history',0xD271CD486F5CEC7EC3249D237908262D35D226EEAAEA0CB5FD74DD416618D1AA)
        """;
    private const string SystemOnlyAuxiliaryShapeMatch = """
        EXISTS(SELECT 1 FROM (VALUES
        """ + SystemOnlyAuxiliaryShapes + """
        ) auxiliary(tbl,shape) WHERE auxiliary.tbl=t.name COLLATE Latin1_General_100_BIN2
        AND auxiliary.shape=HASHBYTES('SHA2_256',(
            SELECT JSON_QUERY((SELECT c.column_id,c.name,c.system_type_id,c.user_type_id,c.max_length,c.precision,c.scale,c.is_nullable,c.is_identity,c.is_computed,c.is_hidden,c.is_sparse,c.is_column_set,c.generated_always_type,c.encryption_type,
                CONVERT(nvarchar(80),ic.seed_value) seed,CONVERT(nvarchar(80),ic.increment_value) increment,cc.definition computed,cc.is_persisted,dc.definition [default]
                FROM sys.columns c LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
                LEFT JOIN sys.computed_columns cc ON cc.object_id=c.object_id AND cc.column_id=c.column_id
                LEFT JOIN sys.default_constraints dc ON dc.object_id=c.default_object_id
                WHERE c.object_id=t.object_id ORDER BY c.column_id FOR JSON PATH,INCLUDE_NULL_VALUES)) columns,
            JSON_QUERY((SELECT ck.definition,ck.parent_column_id,ck.is_disabled,ck.is_not_trusted,ck.is_not_for_replication
                FROM sys.check_constraints ck WHERE ck.parent_object_id=t.object_id ORDER BY ck.parent_column_id,ck.definition COLLATE Latin1_General_100_BIN2 FOR JSON PATH,INCLUDE_NULL_VALUES)) checks,
            JSON_QUERY((SELECT c.name,k.key_ordinal,i.is_unique,i.is_disabled,i.is_hypothetical,i.has_filter,i.allow_row_locks
                FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                WHERE i.object_id=t.object_id AND i.is_primary_key=1 AND k.key_ordinal>0 ORDER BY k.key_ordinal FOR JSON PATH,INCLUDE_NULL_VALUES)) pk,
            JSON_QUERY((SELECT p.name parent_column,SCHEMA_NAME(rtab.schema_id) target_schema,rtab.name target_table,r.name target_column,n.constraint_column_id,
                f.delete_referential_action,f.update_referential_action,f.is_disabled,f.is_not_trusted,f.is_not_for_replication
                FROM sys.foreign_keys f JOIN sys.foreign_key_columns n ON n.constraint_object_id=f.object_id
                JOIN sys.columns p ON p.object_id=n.parent_object_id AND p.column_id=n.parent_column_id
                JOIN sys.tables rtab ON rtab.object_id=n.referenced_object_id
                JOIN sys.columns r ON r.object_id=n.referenced_object_id AND r.column_id=n.referenced_column_id
                WHERE f.parent_object_id=t.object_id ORDER BY p.name COLLATE Latin1_General_100_BIN2,rtab.name COLLATE Latin1_General_100_BIN2,r.name COLLATE Latin1_General_100_BIN2,n.constraint_column_id FOR JSON PATH,INCLUDE_NULL_VALUES)) fks
            FOR JSON PATH,WITHOUT_ARRAY_WRAPPER,INCLUDE_NULL_VALUES)))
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
            """ + SqlWriteProtocolAdmission.MetadataVisiblePredicate +
            // Negative graph proof must see the complete catalog. Reuse the
            // existing optional destructive-route metadata predicate; no DDL
            // or database permission changes, and no global write gate.
            " AND " + SqlServerWorkspace.SqlEmptyKpTrashCommand.IncomingMetadataVisiblePredicate + """
            ) AND NOT EXISTS(SELECT 1 FROM sys.tables t WHERE t.is_ms_shipped=0 AND
                (t.schema_id<>SCHEMA_ID(N'dbo') OR t.is_external=1 OR t.is_memory_optimized=1 OR t.temporal_type<>0 OR t.is_filetable=1
                  OR (t.name NOT IN(
            """ + KnownTables + ") AND NOT (" +
            (systemOnly ? "" : "t.name IN(" + LetterArchiveTables + ") AND ") + SystemOnlyAuxiliaryShapeMatch + ")" + """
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
        return ReadSchemaEligibility(conn, tx, token, out _);
    }

    // Same exact metadata proof as publication and actual Undo, but within
    // the idle administrative transaction. This is diagnostic, not consent
    // to remove any particular copy or a reason to block safe creation.
    internal static bool IsAdministrativeSchemaEligible(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("KP copy activation requires the administrative transaction.");
        return ReadSchemaEligibility(conn, tx, default, out _);
    }

    internal static bool RequireSchema(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.Serializable)
            throw SqlKpCopyDestinationProof.Changed();
        if(!ReadSchemaEligibility(conn, tx, default, out var letters))
            throw new SqlWriteDependencyException("Отмена КП недоступна: не подтверждены адресные индексы, состав таблиц или входящие FK.");
        return letters;
    }

    private static bool ReadSchemaEligibility(SqlConnection conn, SqlTransaction tx, CancellationToken token, out bool letters)
    {
        letters = false;
        using var cmd = new SqlCommand(SchemaSql() + "SELECT CONVERT(bit,CASE WHEN " + LetterArchivePresent +
            " THEN 1 ELSE 0 END);", conn, tx) { CommandTimeout = 30 };
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using (var reader = SqlReadCancellation.ExecuteReader(cmd, token))
        {
            if (!reader.Read() || !SqlFlag.Read(reader, 0) || reader.Read() || !reader.NextResult() || !reader.Read()) return false;
            letters = SqlFlag.Read(reader, 0);
            if (reader.Read() || reader.NextResult()) return false;
        }
        // A partial archive is not the reviewed five-table shape. Reuse its
        // native owner and trusted-key proof; do not install or repair here.
        return !letters || SqlLetterOwnerRanges.ReadStatus(conn,tx,token).Ready;
    }

    internal static string DependencySql(bool removed,bool snapshotPreview=false,bool withProcurement=false)
    {
        var hint=snapshotPreview?" WITH (FORCESEEK)":" WITH (HOLDLOCK,FORCESEEK)";
        var probes=Incoming.Select(edge=>
        {
            var table="dbo."+edge.Table+" d"+hint;
            var target= edge.Target==Side.Contract ? " WHERE d.["+edge.Column+"]=@target" :
                " JOIN @"+Table(edge.Target)+" m ON d.["+edge.Column+"]=m.id";
            var own=edge.AllowOwnChildren && !removed ?
                " AND NOT EXISTS(SELECT 1 FROM @"+Table(edge.Target)+" own WHERE own.id=d.id)" :
                withProcurement && !removed && edge.Table == "procurement" ?
                " AND NOT EXISTS(SELECT 1 FROM @procurement own WHERE own.id=d.id)" : "";
            return "EXISTS(SELECT 1 FROM "+table+target+own+")";
        }).ToList();
        probes.Add("EXISTS(SELECT 1 FROM dbo.meta"+hint+" WHERE [key]=@archive)");
        if (withProcurement)
            probes.Add(removed ? "EXISTS(SELECT 1 FROM @procurement m JOIN dbo.procurement d"+hint+" ON d.id=m.id)" :
                "EXISTS(SELECT 1 FROM @procurement m WHERE NOT EXISTS(SELECT 1 FROM dbo.procurement d"+hint+
                " JOIN @positions own ON own.id=d.position_id WHERE d.id=m.id))");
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
        return MapsSql+(withProcurement ? ProcurementMapSql : "")+
            string.Concat(probes.Select(p=>"IF "+p+" THROW 51007,'Own KP graph has dependent or surviving rows',1;\n"));
    }

    internal static void RequireNoIncoming(SqlConnection conn,SqlTransaction tx,SqlKpCopyReceiptMap map,bool removed,bool letters)
    {
        RequireTreeEdges(conn,tx,map.TargetId,map.Sections.Select(s=>s.Target).ToArray(),
            map.Positions.Select(p=>p.Target).ToArray(),removed,default);
        if(letters) SqlServerTrash.RequireNoIncomingCopyLetterOwners(conn,tx,map.TargetId);
    }

    internal static void RequireTreeEdges(SqlConnection conn,SqlTransaction tx,long document,long[] systems,
        long[] positions,bool removed,CancellationToken token,long[]? procurement=null,bool ordinaryPopulatedAreaCorrelation=false)
    {
        var preview=tx.IsolationLevel==IsolationLevel.Snapshot;
        // Only the ordinary live-tree capture has the exact already-proved
        // systems.id uniqueness and positive allowed-own owner predicate.
        if(ordinaryPopulatedAreaCorrelation && (removed || procurement is not null || systems.Length==0 ||
            !ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)))
            throw new SqlWriteDependencyException("Invalid ordinary populated area-origin capture.");
        using var cmd=BindTargets(conn,tx,document,systems,positions,DependencySql(removed,preview,procurement is not null));
        cmd.Parameters.Add("@archive",SqlDbType.NVarChar,64).Value=SqlServerWorkspace.OwnKpArchiveKey(document);
        if (procurement is not null) BindProcurement(cmd, procurement);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var physicalTiming=StartupTrace.MeasureOrdinaryKpTrashDetail("tree_physical_edges");
        try { cmd.ExecuteNonQuery(); }
        catch (SqlException ex) when (procurement is not null && ex.Number==51007)
        { throw new SqlWriteDependencyException("Не подтверждены точные закупки и входящие связи удаляемого КП."); }
        physicalTiming?.Dispose();
        using (StartupTrace.MeasureOrdinaryKpTrashDetail("tree_semantic_edges"))
            RequireSemanticDeletionEdges(conn,tx,document,positions,systems,allowOwnedAreaOrigins:!removed,
                requireSchema:false,token:token,snapshotPreview:preview,ordinaryPopulatedAreaCorrelation:ordinaryPopulatedAreaCorrelation);
    }

    // One NO ACTION delete per table, with explicit mapped rows only. A
    // same-table parent FK checks at statement end; systems before contract.
    private const string DeleteMappedPositions="""
        DELETE p FROM @positions m JOIN dbo.positions p ON p.id=m.id
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@target
            JOIN @systems s ON s.id=sy.id OPTION (FORCE ORDER, LOOP JOIN);
        IF @@ROWCOUNT<>@positionCount THROW 51007,'Own KP position deletion mismatch',1;
        """;
    private const string DeleteMappedSystems="""
        DELETE sy FROM @systems m JOIN dbo.systems sy ON sy.id=m.id WHERE sy.contract_id=@target OPTION (FORCE ORDER, LOOP JOIN);
        IF @@ROWCOUNT<>@systemCount THROW 51007,'Own KP section deletion mismatch',1;
        """;
    private const string DeleteMappedHeader="""
        DELETE FROM dbo.contracts WHERE id=@target AND object_id=@owner;
        IF @@ROWCOUNT<>1 THROW 51007,'Own KP deletion mismatch',1;
        """;
    internal const string RemovalSql=MapsSql+DeleteMappedPositions+"\n"+DeleteMappedSystems+"\n"+DeleteMappedHeader;

    // Unlike the copy-only inverse, the normal native installation can
    // have reviewed cascades. Pin membership before the first DELETE and
    // verify the owner ranges are empty immediately before deleting parents.
    private static readonly string ReviewedTreeRemovalSql=MapsSql+"""
        IF EXISTS(SELECT 1 FROM dbo.systems s WITH(HOLDLOCK,FORCESEEK) WHERE s.contract_id=@target
            AND NOT EXISTS(SELECT 1 FROM @systems own WHERE own.id=s.id))
            OR EXISTS(SELECT 1 FROM @systems s JOIN dbo.positions p WITH(HOLDLOCK,FORCESEEK) ON p.system_id=s.id
            WHERE NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=p.id))
            THROW 51007,'KP tree membership changed',1;
        """+DeleteMappedPositions+"""
        IF EXISTS(SELECT 1 FROM @systems s JOIN dbo.positions p WITH(HOLDLOCK,FORCESEEK) ON p.system_id=s.id)
            THROW 51007,'KP section is not empty',1;
        """+DeleteMappedSystems+"""
        IF EXISTS(SELECT 1 FROM dbo.systems WITH(HOLDLOCK,FORCESEEK) WHERE contract_id=@target)
            THROW 51007,'KP document is not empty',1;
        """+DeleteMappedHeader;

    internal static void RemoveOnlyMappedRows(SqlConnection conn,SqlTransaction tx,long owner,SqlKpCopyReceiptMap map)
    {
        RemoveOwnedTree(conn,tx,owner,map.TargetId,map.Sections.Select(s=>s.Target).ToArray(),
            map.Positions.Select(p=>p.Target).ToArray());
    }

    internal static void RemoveOwnedTree(SqlConnection conn,SqlTransaction tx,long owner,long document,
        long[] systems,long[] positions,bool checkedCascade=false)
    {
        using var cmd=BindTargets(conn,tx,document,systems,positions,checkedCascade ? ReviewedTreeRemovalSql : RemovalSql);
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
        cmd.Parameters.Add("@positionCount",SqlDbType.Int).Value=positions.Length;
        cmd.Parameters.Add("@systemCount",SqlDbType.Int).Value=systems.Length;
        cmd.ExecuteNonQuery();
    }

    private const string ProcurementMapSql="""
        DECLARE @procurement TABLE(id bigint PRIMARY KEY);
        INSERT @procurement SELECT id FROM OPENJSON(@procurementJson) WITH(id bigint '$');
        """;

    private static void BindProcurement(SqlCommand cmd,long[] procurement) =>
        cmd.Parameters.Add("@procurementJson",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(procurement);

    // Before the existing position deletion, remove exactly the owned
    // procurement rows, then re-prove the remaining tree (now without them).
    internal static void RemoveOwnedProcurement(SqlConnection conn,SqlTransaction tx,long document,
        long[] systems,long[] positions,long[] procurement)
    {
        using var cmd=BindTargets(conn,tx,document,systems,positions,MapsSql+ProcurementMapSql+"""
            DELETE d FROM @procurement m JOIN dbo.procurement d ON d.id=m.id
                JOIN @positions own ON own.id=d.position_id OPTION(FORCE ORDER,LOOP JOIN);
            IF @@ROWCOUNT<>@count THROW 51007,'Own KP procurement deletion mismatch',1;
            """);
        BindProcurement(cmd,procurement);
        cmd.Parameters.Add("@count",SqlDbType.Int).Value=procurement.Length;
        cmd.ExecuteNonQuery();
        RequireTreeEdges(conn,tx,document,systems,positions,removed:false,default);
        RequireRetiredProcurement(conn,tx,procurement,forWrite:true,default);
    }

    internal static void RequireRetiredProcurement(SqlConnection conn,SqlTransaction tx,long[] procurement,
        bool forWrite,CancellationToken token)
    {
        var hint=forWrite?" WITH(HOLDLOCK,FORCESEEK)":" WITH(FORCESEEK)";
        using var cmd=new SqlCommand(ProcurementMapSql+"SELECT CONVERT(bit,CASE WHEN NOT EXISTS("+
            "SELECT 1 FROM @procurement m JOIN dbo.procurement d"+hint+" ON d.id=m.id) THEN 1 ELSE 0 END);",conn,tx);
        BindProcurement(cmd,procurement);
        if (SqlReadCancellation.Scalar(cmd,token) is not true)
            throw new SqlWriteDependencyException("Исходная закупка КП сохранилась или используется повторно.");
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
