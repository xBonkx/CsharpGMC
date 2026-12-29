using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Reviewed candidate only. It is not a permanent-delete command, not a
    // stage/annex delete, and must not be added to the default runtime manifest.
    internal sealed class SqlEmptyKpTrashCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_empty_kp_to_trash";
        internal const string PopulatedFixtureKind = "fixture32_populated_kp_to_trash";
        internal const string ProcurementFixtureKind = "fixture32_populated_kp_procurement_to_trash";
        internal const string LegacyAreaFixtureKind = "fixture32_populated_kp_legacy_area_to_trash";
        internal const string NotRegistered = "Перенос пустого КП в корзину не допущен в этой установке S-01.";
        internal sealed record Original(SqlWriteFeedCursor Cursor, long Id, long ObjectId,
            string Title, string ObjectName, string Digest)
        {
            // Keep historical empty-request fingerprint bytes unchanged. The
            // populated kind is distinct and the digest binds both counts and all rows.
            [System.Text.Json.Serialization.JsonIgnore] internal int Sections { get; init; }
            [System.Text.Json.Serialization.JsonIgnore] internal int Positions { get; init; }
            [System.Text.Json.Serialization.JsonIgnore] internal int ProcurementCount { get; init; }
            [System.Text.Json.Serialization.JsonIgnore] internal bool HasLegacyArea { get; init; }
            internal bool IsPopulated => Sections > 0;
            internal bool HasProcurement => ProcurementCount > 0;
        }

        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => original.HasLegacyArea ? LegacyAreaFixtureKind : original.HasProcurement ? ProcurementFixtureKind :
            original.IsPopulated ? PopulatedFixtureKind : FixtureKind;
        private readonly Original original;
        internal Original Basis => original;
        internal static bool ClientCanPrepare => SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind);

        internal SqlEmptyKpTrashCommand(string nonce, Original original, Guid operation, Guid owner)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || original.Cursor.IsPartial ||
                original.Id <= 0 || original.ObjectId <= 0 || original.Sections < 0 || original.Positions < 0 ||
                original.ProcurementCount < 0 || original.ProcurementCount > original.Positions ||
                original.HasLegacyArea && (original.HasProcurement || !original.IsPopulated || original.Positions==0) ||
                original.Sections == 0 && original.Positions != 0 || string.IsNullOrWhiteSpace(original.Digest))
                throw new ArgumentException("Exact ordinary empty KP snapshot required.");
            FixtureNonce = nonce;
            this.original = original;
            var target = new SqlWriteTarget(SqlWriteEntity.Contract, original.Id, "exists");
            Intent = new(operation, owner, Kind,
                [new(target, SqlWriteValue.From(true), SqlWriteValue.From(false))],
                [new(new(SqlWriteEntity.Contract, original.Id, "trash_snapshot"),
                    SqlWriteValue.From(SqlActSignatureCommand.Digest(original)))],
                protocolEpoch: original.Cursor.ProtocolEpoch);
        }

        internal static bool HasRecoverableCapability(IReadOnlySet<string> enabledKinds, bool generatedSlot) =>
            generatedSlot && enabledKinds.Contains(FixtureKind) &&
            enabledKinds.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind);

        internal static Task<SqlWriteFeedCursor?> ProbeAvailabilityAsync(string connection, string nonce,
            SqlWriteFeedCursor shown, long document, long owner, CancellationToken token = default)
        {
            if (!ClientCanPrepare || document <= 0 || owner <= 0)
                return Task.FromResult<SqlWriteFeedCursor?>(null);
            return SqlFeedSnapshot.RunOwnedSchema32Async<SqlWriteFeedCursor?>(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: shown);
                return checkpoint.Cursor.IsCompletedContinuationOf(shown) &&
                    HasRecoverableCapability(checkpoint.EnabledKinds,
                        SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)) &&
                    HasShape(conn, tx, document, owner, forWrite: false, present: true, ct) ? checkpoint.Cursor : null;
            }, token);
        }

        internal static Task<Original> CaptureAsync(string connection, string nonce, SqlWriteFeedCursor displayed,
            long document, long owner, CancellationToken token = default)
        {
            if (!ClientCanPrepare) throw new SqlWriteDependencyException(NotRegistered);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                    !HasRecoverableCapability(checkpoint.EnabledKinds,
                        SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct)))
                    throw new SqlWriteDependencyException(NotRegistered);
                return Capture(conn, tx, checkpoint.Cursor, document, owner, forWrite: false, ct).Original;
            }, token);
        }

        internal static Task<Original> CaptureOfferedAsync(string connection, string nonce, SqlWriteFeedCursor displayed,
            long document, long owner, CancellationToken token = default) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                using var checkpointTiming=StartupTrace.LiveMeasure("live_ui_kp_trash_capture_checkpoint");
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
                checkpointTiming?.Dispose();
                var enabled = checkpoint.EnabledKinds;
                // Same ordered short-circuit proof; distinguish only the
                // fixed rejection stage, never log actual IDs or SQL values.
                static void RestoreRefused(string phase)
                {
                    StartupTrace.LiveMark(phase);
                    throw new SqlWriteDependencyException("Не подтверждён допуск восстановления КП.");
                }
                if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed))
                    RestoreRefused("live_ui_kp_trash_capture_checkpoint_refused");
                if (!enabled.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind))
                    RestoreRefused("live_ui_kp_trash_capture_restore_kind_refused");
                if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct))
                    RestoreRefused("live_ui_kp_trash_capture_generated_slot_refused");
                using var members = new SqlCommand("""
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id=@id AND DATALENGTH(c.m2_mode)>0) THEN 3
                        WHEN EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                        JOIN dbo.procurement pr ON pr.position_id=p.id WHERE s.contract_id=@id) THEN 2
                        WHEN EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=@id) THEN 1 ELSE 0 END;
                    """,conn,tx);
                members.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
                using var shapeTiming=StartupTrace.LiveMeasure("live_ui_kp_trash_capture_shape_kind");
                var shape=SqlInteger.RequireInt64(SqlReadCancellation.Scalar(members,ct));
                shapeTiming?.Dispose();
                var populated=shape>0;
                var procurement=shape==2;
                var legacyArea=shape==3;
                if (!enabled.Contains(legacyArea ? LegacyAreaFixtureKind : procurement ? ProcurementFixtureKind : populated ? PopulatedFixtureKind : FixtureKind))
                {
                    StartupTrace.LiveMark(legacyArea?"live_ui_kp_trash_capture_legacy_area_kind_refused":
                        procurement?"live_ui_kp_trash_capture_procurement_kind_refused":
                        populated?"live_ui_kp_trash_capture_populated_kind_refused":"live_ui_kp_trash_capture_empty_kind_refused");
                    throw new SqlWriteDependencyException(legacyArea ?
                        "Перенос старого свёрнутого КП м² в корзину не включён в этой установке S-01." : procurement ?
                        "Перенос КП с закупками в корзину не включён в этой установке S-01." : populated ?
                        "Перенос заполненного КП в корзину не включён в этой установке S-01." : NotRegistered);
                }
                using var ordinaryDetails=StartupTrace.TraceOrdinaryKpTrashDetails(populated && !procurement && !legacyArea,forWrite:false);
                return Capture(conn,tx,checkpoint.Cursor,document,owner,forWrite:false,ct,populated,procurement,legacyArea).Original;
            },token);

        internal static bool UseOrdinaryPopulatedScopeBatch(bool populated, bool procurement, bool legacyArea, bool procurementReduction) =>
            populated && !procurement && !legacyArea && !procurementReduction;

        private static (Original Original, Dictionary<string, object?> Dump) Capture(SqlConnection conn,
            SqlTransaction tx, SqlWriteFeedCursor cursor, long document, long owner, bool forWrite,
            CancellationToken token, bool populated = false, bool procurement = false, bool legacyArea = false,
            bool procurementReduction = false)
        {
            string Phase(string stage)=>"live_ui_kp_trash_"+(forWrite?"write_":"capture_")+stage;
            var step="native_shape";
            try
            {
                using(StartupTrace.LiveMeasure(Phase(step)))
                    RequireShape(conn, tx, document, owner, forWrite, present: true, token, populated);
                step="ks_dependency";
                using(StartupTrace.LiveMeasure(Phase(step)))
                    SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, document);
                step="description";
                using var descriptionTiming=StartupTrace.LiveMeasure(Phase(step));
                var info = DescribeContractForDelete(conn, tx, document);
                descriptionTiming?.Dispose();
                SqlServerTrash.RetiredTrashRows? tree = null;
                step="schema";
                using(StartupTrace.LiveMeasure(Phase(step)))
                {
                    if (legacyArea) RequireLegacyAreaActivationPrerequisites(conn,tx,token);
                    else if (procurement) RequireProcurementActivationPrerequisites(conn,tx,token);
                    else if (populated) RequirePopulatedActivationPrerequisites(conn,tx,token);
                }
                step="payload";
                Dictionary<string,object?> dump;
                using(StartupTrace.LiveMeasure(Phase(step)))
                    dump = populated ? SqlServerTrash.CapturePopulatedKpPayload(conn,tx,document,owner,out tree,procurement,legacyArea,
                        batchOrdinaryDeletionScope:UseOrdinaryPopulatedScopeBatch(populated,procurement,legacyArea,procurementReduction),
                        procurementReduction:procurementReduction) :
                        SqlServerTrash.CaptureEmptyKpPayload(conn, tx, document, owner);
                step="tree_edges";
                if (tree is not null)
                {
                    using var treeTiming=StartupTrace.LiveMeasure(Phase(step));
                    SqlKpCopyUndoSql.RequireTreeEdges(conn,tx,document,tree.Systems,tree.Positions,removed:false,token,
                        procurement ? tree.Procurement : null,
                        ordinaryPopulatedAreaCorrelation:UseOrdinaryPopulatedScopeBatch(populated,procurement,legacyArea,procurementReduction));
                }
                token.ThrowIfCancellationRequested();
                step="digest";
                using var digestTiming=StartupTrace.LiveMeasure(Phase(step));
                return (new(cursor, document, owner, info.Title, info.ObjectName, SqlServerTrash.EmptyKpPayloadDigest(dump))
                    { Sections=tree?.Systems.Length??0, Positions=tree?.Positions.Length??0,
                      ProcurementCount=tree?.Procurement.Length??0,HasLegacyArea=legacyArea }, dump);
            }
            catch
            {
                StartupTrace.LiveMark(Phase(step)+"_refused");
                throw;
            }
        }

        // A permitted native cascade is safe only when this very same
        // physical key was proven empty under its range lock. Do not trust
        // an empty sys.foreign_keys result if catalog metadata is hidden.
        private static readonly (string Table, string Column)[] RelatedKeys =
        [
            ("contracts", "stage_of"), ("contracts", "base_contract_id"),
            ("agreement_migration_links", "document_id"), ("systems", "contract_id"),
            ("acts", "contract_id"), ("smr_costs", "contract_id"),
            ("attachments", "contract_id"), ("spec_revisions", "contract_id"),
            ("price_history", "contract_id")
        ];

        // Negative incoming-FK evidence is stronger than ordinary runtime
        // table admission: a hidden external-schema cascade can erase data
        // outside the guarded dbo manifest. Retain the existing DOP-local
        // catalog proof here, for these optional destructive/absence routes
        // only. Never join a DENY's object to a potentially hidden sys.objects.
        internal const string IncomingMetadataVisiblePredicate =
            "ISNULL(HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','VIEW DEFINITION'),0)=1 " +
            "AND NOT EXISTS(SELECT 1 FROM sys.database_permissions denied JOIN sys.user_token tok " +
            "ON tok.principal_id=denied.grantee_principal_id WHERE denied.state=N'D' " +
            "AND denied.permission_name IN (N'VIEW DEFINITION',N'CONTROL'))";

        internal static readonly string SafeIncomingSchemaPredicate =
            SqlWriteProtocolAdmission.MetadataVisiblePredicate + " AND " + IncomingMetadataVisiblePredicate +
            " AND OBJECT_ID(N'dbo.contracts',N'U') IS NOT NULL AND NOT EXISTS (" +
            """
            SELECT 1 FROM sys.foreign_keys f
            WHERE f.referenced_object_id=OBJECT_ID(N'dbo.contracts',N'U')
              AND f.delete_referential_action<>0
              AND NOT EXISTS(
                  SELECT 1 FROM sys.foreign_key_columns fk
                  JOIN sys.columns parent_col ON parent_col.object_id=fk.parent_object_id
                      AND parent_col.column_id=fk.parent_column_id
                  JOIN sys.columns ref_col ON ref_col.object_id=fk.referenced_object_id
                      AND ref_col.column_id=fk.referenced_column_id
                  JOIN (VALUES
            """ + string.Join(",", RelatedKeys.Select(key => $"(OBJECT_ID(N'dbo.{key.Table}',N'U'),N'{key.Column}')")) + """
                  ) incoming(table_id,column_name) ON incoming.table_id=fk.parent_object_id
                      AND incoming.column_name=parent_col.name COLLATE Latin1_General_100_BIN2
                  WHERE fk.constraint_object_id=f.object_id AND fk.constraint_column_id=1
                    AND ref_col.name COLLATE Latin1_General_100_BIN2=N'id'
                    AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns more
                       WHERE more.constraint_object_id=f.object_id AND more.constraint_column_id>1)
              ))
            """;

        // The metadata-only opt-in uses precisely the keys of ShapeSql and
        // NoIncomingRanges, including the archive marker's native text key.
        // These are not rate-transfer or whole-folder membership prerequisites.
        private static readonly string ActivationRangesSql = SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
            RelatedKeys.Select(key => (key.Table,key.Column,TypeId:127,Unique:false)).Concat(
                new (string Table,string Column,int TypeId,bool Unique)[]
                { ("contracts","id",127,true), ("objects","id",127,true), ("meta","key",231,true) }).ToArray(),
            minimumNvarcharBytes:128);

        internal static void RequireActivationPrerequisites(SqlConnection conn, SqlTransaction tx)
        {
            using var schema = new SqlCommand("SELECT CONVERT(bit,CASE WHEN " + SafeIncomingSchemaPredicate +
                " THEN 1 ELSE 0 END);",conn,tx) { CommandTimeout = 5 };
            if (schema.ExecuteScalar() is not true)
                throw new SqlWriteDependencyException("Не подтверждены видимость схемы и безопасные входящие связи КП; манифест не изменён.");
            using var probe = new SqlCommand(ActivationRangesSql,conn,tx) { CommandTimeout = 5 };
            var missing = probe.ExecuteScalar();
            if (missing is not null)
                throw new SqlWriteDependencyException(missing is string key
                    ? $"Не подтверждён пригодный ведущий индекс {key}; манифест не изменён."
                    : "Не подтверждены нативные индексы пустого КП; манифест не изменён.");
        }

        internal static void RequirePopulatedActivationPrerequisites(SqlConnection conn,SqlTransaction tx,
            CancellationToken token=default)
        {
            RequireActivationPrerequisites(conn,tx);
            if (!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn,tx,token))
                throw new SqlWriteDependencyException("Не подтверждены адресные индексы и входящие связи разделов и позиций КП.");
            RequireRestorableNativeColumns(conn,tx,includeTree:true,token);
        }

        internal static void RequireRestorableNativeColumns(SqlConnection conn,SqlTransaction tx,bool includeTree,
            CancellationToken token=default) => RequireRestorableNativeColumns(conn,tx,includeTree,false,token);

        internal static void RequireRestorableNativeColumns(SqlConnection conn,SqlTransaction tx,bool includeTree,
            bool folderOnly, CancellationToken token=default)
        {
            // The common restore inserts every native user column with a new
            // identity. Refuse non-insertable columns before offering a move.
            using var columns=new SqlCommand("""
                SELECT COUNT(*) FROM sys.tables t WHERE t.schema_id=SCHEMA_ID(N'dbo')
                    AND ((@folder=1 AND t.name=N'objects') OR (@folder=0 AND (t.name=N'contracts' OR (@tree=1 AND t.name IN(N'systems',N'positions')))))
                    AND EXISTS(SELECT 1 FROM sys.identity_columns c WHERE c.object_id=t.object_id
                        AND c.name=N'id' AND c.user_type_id=c.system_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                        AND c.increment_value=CONVERT(bigint,1))
                    AND NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=t.object_id
                        AND (c.is_computed=1 OR c.generated_always_type<>0 OR c.is_hidden=1 OR c.user_type_id<>c.system_type_id
                        OR TYPE_NAME(c.system_type_id) NOT IN(N'bit',N'bigint',N'int',N'smallint',N'tinyint',N'float',N'real',
                            N'decimal',N'numeric',N'money',N'smallmoney',N'date',N'datetime',N'datetime2',N'smalldatetime',
                            N'uniqueidentifier',N'varchar',N'nvarchar',N'char',N'nchar',N'text',N'ntext')));
                """,conn,tx);
            if (folderOnly && includeTree) throw new ArgumentException("Only a single empty folder is supported.");
            columns.Parameters.Add("@folder",SqlDbType.Bit).Value=folderOnly;
            columns.Parameters.Add("@tree",SqlDbType.Bit).Value=includeTree;
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(columns,token))!=(includeTree?3:1))
                throw new SqlWriteDependencyException("Не подтверждено восстановление полей заполненного КП.");
        }

        private static readonly string ProcurementRangesSql=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
            [("procurement","id",127,true),("procurement","position_id",127,true),("suppliers","id",127,true)],
            minimumNvarcharBytes:128);

        // The procurement table has only position and directory supplier
        // relationships. Do not silently restore a future FK/soft owner or
        // a native field for which the shared decoder cannot preserve values.
        internal const string ProcurementSchemaSql="""
            SELECT CONVERT(bit,CASE WHEN
                EXISTS(SELECT 1 FROM sys.identity_columns c WHERE c.object_id=OBJECT_ID(N'dbo.procurement',N'U')
                    AND c.name=N'id' AND c.user_type_id=c.system_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                    AND c.increment_value=CONVERT(bigint,1))
                AND (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.procurement',N'U'))=17
                AND NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.procurement',N'U')
                    AND (c.is_computed=1 OR c.generated_always_type<>0 OR c.is_hidden=1 OR c.user_type_id<>c.system_type_id
                    OR NOT ((c.name IN(N'id',N'position_id',N'supplier_id') AND c.system_type_id=TYPE_ID(N'bigint'))
                        OR (c.name=N'cost_price' AND c.system_type_id=TYPE_ID(N'float'))
                        OR (c.name IN(N'paid_date',N'due_date') AND c.system_type_id=TYPE_ID(N'date'))
                        OR (c.name=N'updated_at' AND c.system_type_id=TYPE_ID(N'datetime2'))
                        OR (c.name=N'direct_to_site' AND c.system_type_id=TYPE_ID(N'bit'))
                        OR (c.name IN(N'source',N'stage',N'order_ref',N'invoice_ref',N'responsible',N'replacement',N'note',N'buy_name',N'updated_by')
                            AND c.system_type_id=TYPE_ID(N'nvarchar')))))
                AND NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
                    WHERE c.name=N'procurement_id' AND c.object_id<>OBJECT_ID(N'dbo.procurement',N'U'))
                AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys f WHERE f.referenced_object_id=OBJECT_ID(N'dbo.procurement',N'U'))
                AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys f WHERE f.parent_object_id=OBJECT_ID(N'dbo.procurement',N'U')
                    AND (f.is_disabled=1 OR f.is_not_trusted=1 OR f.is_not_for_replication=1
                    OR (SELECT COUNT(*) FROM sys.foreign_key_columns n WHERE n.constraint_object_id=f.object_id)<>1
                    OR NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns n
                        JOIN sys.columns p ON p.object_id=n.parent_object_id AND p.column_id=n.parent_column_id
                        JOIN sys.columns r ON r.object_id=n.referenced_object_id AND r.column_id=n.referenced_column_id
                        WHERE n.constraint_object_id=f.object_id AND r.name=N'id' AND
                        ((p.name=N'position_id' AND f.referenced_object_id=OBJECT_ID(N'dbo.positions',N'U')) OR
                         (p.name=N'supplier_id' AND f.referenced_object_id=OBJECT_ID(N'dbo.suppliers',N'U'))))))
                THEN 1 ELSE 0 END);
            """;

        internal static void RequireProcurementActivationPrerequisites(SqlConnection conn,SqlTransaction tx,
            CancellationToken token=default)
        {
            RequirePopulatedActivationPrerequisites(conn,tx,token);
            using var schema=new SqlCommand(ProcurementSchemaSql,conn,tx) { CommandTimeout=5 };
            if (SqlReadCancellation.Scalar(schema,token) is not true)
                throw new SqlWriteDependencyException("Не подтверждены нативные поля и связи закупок КП; манифест не изменён.");
            using var indexes=new SqlCommand(ProcurementRangesSql,conn,tx) { CommandTimeout=5 };
            if (SqlReadCancellation.Scalar(indexes,token) is not null)
                throw new SqlWriteDependencyException("Не подтверждены уникальные адресные индексы закупок КП; манифест не изменён.");
        }

        // Old collapsed rows have exactly the same native tables and tree
        // edges. Their additional proof is the complete local metadata graph.
        internal static void RequireLegacyAreaActivationPrerequisites(SqlConnection conn,SqlTransaction tx,
            CancellationToken token=default) => RequirePopulatedActivationPrerequisites(conn,tx,token);

        internal static void RequireLegacyAreaPairAvailable(SqlConnection conn,SqlTransaction tx,bool forWrite,
            CancellationToken token) => RequireReviewedPairAvailable(conn,tx,forWrite,token,LegacyAreaFixtureKind);

        internal static void RequireProcurementPairAvailable(SqlConnection conn,SqlTransaction tx,bool forWrite,
            CancellationToken token) => RequireReviewedPairAvailable(conn,tx,forWrite,token,ProcurementFixtureKind);

        private static void RequireReviewedPairAvailable(SqlConnection conn,SqlTransaction tx,bool forWrite,
            CancellationToken token,string kind)
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters"+
                (forWrite ? " WITH(HOLDLOCK)" : "")+" WHERE enabled=1 AND protocol_version=2 AND "+
                "((DATALENGTH(kind)=DATALENGTH(@move) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@move)) OR "+
                "(DATALENGTH(kind)=DATALENGTH(@restore) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@restore)));",conn,tx);
            cmd.Parameters.Add("@move",SqlDbType.NVarChar,64).Value=kind;
            cmd.Parameters.Add("@restore",SqlDbType.NVarChar,64).Value=SqlStandaloneTrashRestoreCommand.FixtureKind;
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,token))!=2 ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token))
                throw new SqlWriteDependencyException("Не допущена пара проверяемого переноса и восстановления КП.");
            if (kind==LegacyAreaFixtureKind) RequireLegacyAreaActivationPrerequisites(conn,tx,token);
            else RequireProcurementActivationPrerequisites(conn,tx,token);
        }

        internal static string NoIncomingRanges(string hold, string idExpression = "@id",bool allowSystems=false) =>
            string.Concat(RelatedKeys.Where(key=>!allowSystems || key.Table!="systems").Select(key =>
            " AND NOT EXISTS(SELECT 1 FROM dbo." + key.Table + hold + " WHERE " + key.Column + "=" + idExpression + ")"));

        // Separate queries by leading key so the writer doesn't turn a single
        // empty document into a table lock. Missing usable indexes fail closed.
        internal static string ShapeSql(bool forWrite, bool present, bool populated = false)
        {
            var hold = forWrite ? " WITH (HOLDLOCK,FORCESEEK)" : "";
            var root = forWrite ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
            var candidate = present
                ? "EXISTS(SELECT 1 FROM dbo.contracts c" + root +
                  " WHERE c.id=@id AND c.object_id=@owner AND c.locked=0 AND c.kind=N'kp'" +
                  " AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0 AND c.agreement_id IS NULL" +
                  " AND c.base_contract_id IS NULL AND c.stage_sum IS NULL" +
                  (populated ? " AND (c.stage_no IS NULL OR c.stage_no=0) AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)" :
                      " AND c.stage_no IS NULL AND DATALENGTH(c.annex_number)=0") +
                  " AND NOT " + (forWrite ? KpArchiveExistsForContractSql : KpArchiveExistsInSnapshotSql) + ")"
                : "NOT EXISTS(SELECT 1 FROM dbo.contracts" + hold + " WHERE id=@id)" +
                  " AND NOT EXISTS(SELECT 1 FROM dbo.meta" + hold +
                  " WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id) AND [value] IS NOT NULL)";
            return "SELECT CONVERT(bit,CASE WHEN " + SafeIncomingSchemaPredicate + " AND " + candidate +
                " AND EXISTS(SELECT 1 FROM dbo.objects" + hold + " WHERE id=@owner AND archived=0)" +
                NoIncomingRanges(hold,allowSystems:populated && present) +
                " THEN 1 ELSE 0 END);";
        }

        private static bool HasShape(SqlConnection conn, SqlTransaction tx, long document, long owner,
            bool forWrite, bool present, CancellationToken token, bool populated=false)
        {
            using var cmd = new SqlCommand(ShapeSql(forWrite, present, populated), conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = document;
            cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
            return SqlReadCancellation.Scalar(cmd, token) is true;
        }

        private static void RequireShape(SqlConnection conn, SqlTransaction tx, long document, long owner,
            bool forWrite, bool present, CancellationToken token, bool populated=false)
        {
            if (!HasShape(conn, tx, document, owner, forWrite, present, token, populated))
                throw new SqlWriteDependencyException(present
                    ? populated ? "Требуется самостоятельное неподписанное КП без связанных документов." : "Доступно только пустое неподписанное КП без связанных данных."
                    : "Не подтверждено отсутствие исходного КП и его связей.");
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new ArgumentException("Exact reviewed trash request required.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            return new(new[] {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)
            }.Concat(new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership,
                             SqlWriteScopeRole.Structure, SqlWriteScopeRole.Aggregate }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, original.Id, role), SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Перенос КП в корзину требует защищённой квитанции.");

        private void RequireUnchanged(Original current)
        {
            if (current != original)
                throw new SqlWriteDependencyException("КП изменилось после подтверждения. Обновите список.");
        }

        private static void RequireRestoreAdapter(SqlConnection conn, SqlTransaction tx)
        {
            // Held until commit, so a supported writer cannot disable the
            // inverse operation between our last check and the move.
            using var cmd = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WITH (HOLDLOCK)
                WHERE kind=@kind AND protocol_version=2 AND enabled=1
                  AND DATALENGTH(kind)=DATALENGTH(@kind)
                  AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
                """, conn, tx);
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlStandaloneTrashRestoreCommand.FixtureKind;
            if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1)
                throw new SqlWriteDependencyException("Восстановление из корзины не допущено на этом подключении S-01.");
        }

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            if (!SqlWriteProtocolAdmission.IsFixture32Kind(Kind))
                throw new SqlWriteDependencyException(NotRegistered);
            if (!ReferenceEquals(conn, tx.Connection) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
                throw new InvalidOperationException("Expected the admitted S-01 write transaction.");
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
                throw new SqlWriteDependencyException("Не подтверждён журнал ID корзины.");
            RequireRestoreAdapter(conn, tx);

            bool ordinaryDetail=original.IsPopulated && !original.HasProcurement && !original.HasLegacyArea;
            using var beforeDetails=StartupTrace.TraceOrdinaryKpTrashDetails(ordinaryDetail,forWrite:true);
            var before = Capture(conn, tx, original.Cursor, original.Id, original.ObjectId, forWrite: true, default,
                original.IsPopulated, original.HasProcurement, original.HasLegacyArea);
            beforeDetails?.Dispose();
            RequireUnchanged(before.Original);
            var payload = original.HasProcurement || original.HasLegacyArea ?
                SqlServerTrash.MarkReviewedKpPayload(before.Dump,this,original.HasLegacyArea) : before.Dump;
            var trashId = original.IsPopulated ? SqlServerTrash.KeepCapturedKpPayload(conn,tx,original.Title,original.ObjectName,payload) :
                SqlServerTrash.KeepEmptyKpPayload(conn, tx, original.Id, original.ObjectId,
                original.Title, original.ObjectName, before.Dump);
            // The trash insert's triggers must not change the root or introduce
            // data that this deliberately no-cascade command cannot restore.
            using var recaptureDetails=StartupTrace.TraceOrdinaryKpTrashDetails(ordinaryDetail,forWrite:true);
            RequireUnchanged(Capture(conn, tx, original.Cursor, original.Id, original.ObjectId,
                forWrite: true, default, original.IsPopulated, original.HasProcurement,original.HasLegacyArea).Original);
            recaptureDetails?.Dispose();
            if (original.IsPopulated)
            {
                long[] Ids(string table) => ((List<Dictionary<string,object?>>)before.Dump[table]!).Select(row =>
                    SqlInteger.RequireInt64(row["id"])).ToArray();
                if (original.HasProcurement)
                {
                    SqlKpCopyUndoSql.RemoveOwnedProcurement(conn,tx,original.Id,Ids("systems"),Ids("positions"),Ids("procurement"));
                    var withoutProcurement=new Dictionary<string,object?>(before.Dump)
                    { ["procurement"]=new List<Dictionary<string,object?>>() };
                    // The protected procurement move remains on its original transport,
                    // including this reduced (no-procurement) recapture.
                    var reduced=Capture(conn,tx,original.Cursor,original.Id,original.ObjectId,forWrite:true,default,populated:true,procurementReduction:true).Original;
                    if (reduced != (original with {ProcurementCount=0,Digest=SqlServerTrash.EmptyKpPayloadDigest(withoutProcurement)}))
                        throw new SqlWriteDependencyException("При удалении закупок изменились сохраняемые данные КП.");
                }
                SqlKpCopyUndoSql.RemoveOwnedTree(conn,tx,original.ObjectId,original.Id,Ids("systems"),Ids("positions"),checkedCascade:true);
            }
            else RequireSingleDeletion(conn, tx, "contracts", original.Id);
            var audit = Log(conn, tx, "contract", original.Id, "delete",
                FormattableString.Invariant($"{original.ObjectName}: {original.Title} | S1:{intent.OperationId:N}:trash:{trashId}"),
                original.Id, original.ObjectId, captureExact: true)
                ?? throw new DBConcurrencyException("Не подтверждена история переноса КП в корзину.");

            var change = intent.Changes.Single();
            var generated = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [trashId]);
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
                { GeneratedIdentity = generated };
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireMoved(conn, tx, trashId, forWrite: true, default);
            SqlServerTrash.RecheckEmptyKpRestoreDependencies(conn, tx, before.Dump);
            RequireRestoreAdapter(conn, tx);
            using (var verify = new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """, conn, tx))
            {
                verify.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
                verify.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
                using var reader = verify.ExecuteReader();
                RequireExactWorkspaceAudit(reader, audit);
            }
            if (DecodeTrashId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), SqlWriteGeneratedIds.PayloadBytes(1), default), generated) != trashId)
                throw new SqlWriteDependencyException("Не подтверждён ID записи корзины.");
            return receipt;
        }

        private void RequireMoved(SqlConnection conn, SqlTransaction tx, long trashId, bool forWrite, CancellationToken token)
        {
            RequireShape(conn, tx, original.Id, original.ObjectId, forWrite, present: false, token);
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, trashId, forWrite, token);
            var entry = record.Entry;
            if (entry.Kind != "contract" || entry.Title != original.Title || entry.ObjectName != original.ObjectName ||
                entry.Rows != original.Positions || entry.DeletedAt is not DateTime deletedAt || deletedAt > DateTime.Now ||
                entry.DaysLeft <= 0 || string.IsNullOrWhiteSpace(entry.DeletedBy) ||
                (!original.HasProcurement && !original.HasLegacyArea && record.PayloadDigest != original.Digest))
                throw new SqlWriteDependencyException("Не подтверждён восстанавливаемый снимок КП.");
            if (original.IsPopulated)
            {
                var marked=original.HasProcurement || original.HasLegacyArea;
                var tree=marked ? SqlServerTrash.RequireReviewedKpTrashReceipt(conn,tx,record,
                    FixtureNonce,original.Cursor.ProtocolEpoch,forWrite,token,original.HasLegacyArea,Intent) :
                    SqlServerTrash.RequirePopulatedKpPayload(record.Document.RootElement,original.Id,original.ObjectId);
                if(tree.Systems.Length!=original.Sections || tree.Positions.Length!=original.Positions ||
                    tree.Procurement.Length!=original.ProcurementCount)
                    throw new SqlWriteDependencyException("Изменился состав сохранённого КП.");
                if (!marked) SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,tree,forWrite,token);
            }
            else SqlServerTrash.RequireEmptyKpPayload(record.Document.RootElement, original.Id, original.ObjectId);
        }

        internal long DecodeTrashId(byte[]? stored, byte[]? acknowledged)
        {
            if (stored is null || acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(stored))
                throw new InvalidDataException("Не подтверждён собственный ID корзины.");
            return SqlWriteGeneratedIds.Decode(stored, Intent, FixtureNonce, 1).Single();
        }

        internal long ReadConfirmedEntry(SqlConnection conn, SqlTransaction tx, Guid owner,
            SqlWriteExecutionResult result, SqlWriteFeedCursor cursor, CancellationToken token)
        {
            var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            if (!cursor.IsCompletedContinuationOf(original.Cursor))
                throw new SqlWriteDependencyException("Изменилось поколение истории корзины.");
            var trashId = DecodeTrashId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), SqlWriteGeneratedIds.PayloadBytes(1), token), ack.GeneratedIdentity);
            RequireMoved(conn, tx, trashId, forWrite: false, token);
            return trashId;
        }
    }
}
