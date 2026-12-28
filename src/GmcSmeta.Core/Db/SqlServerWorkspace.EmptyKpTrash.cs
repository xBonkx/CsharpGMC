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
        internal const string NotRegistered = "Перенос пустого КП в корзину не допущен в этой установке S-01.";
        internal sealed record Original(SqlWriteFeedCursor Cursor, long Id, long ObjectId,
            string Title, string ObjectName, string Digest)
        {
            // Keep historical empty-request fingerprint bytes unchanged. The
            // populated kind is distinct and the digest binds both counts and all rows.
            [System.Text.Json.Serialization.JsonIgnore] internal int Sections { get; init; }
            [System.Text.Json.Serialization.JsonIgnore] internal int Positions { get; init; }
            internal bool IsPopulated => Sections > 0;
        }

        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => original.IsPopulated ? PopulatedFixtureKind : FixtureKind;
        private readonly Original original;
        internal Original Basis => original;
        internal static bool ClientCanPrepare => SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind);

        internal SqlEmptyKpTrashCommand(string nonce, Original original, Guid operation, Guid owner)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || original.Cursor.IsPartial ||
                original.Id <= 0 || original.ObjectId <= 0 || original.Sections < 0 || original.Positions < 0 ||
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
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
                var enabled = checkpoint.EnabledKinds;
                if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                    !enabled.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind) ||
                    !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct))
                    throw new SqlWriteDependencyException("Не подтверждён допуск восстановления КП.");
                using var members = new SqlCommand("SELECT CONVERT(bit,CASE WHEN EXISTS(" +
                    "SELECT 1 FROM dbo.systems WHERE contract_id=@id) THEN 1 ELSE 0 END);",conn,tx);
                members.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
                var populated=SqlReadCancellation.Scalar(members,ct) is true;
                if (!enabled.Contains(populated ? PopulatedFixtureKind : FixtureKind))
                    throw new SqlWriteDependencyException(populated ?
                        "Перенос заполненного КП в корзину не включён в этой установке S-01." : NotRegistered);
                return Capture(conn,tx,checkpoint.Cursor,document,owner,forWrite:false,ct,populated).Original;
            },token);

        private static (Original Original, Dictionary<string, object?> Dump) Capture(SqlConnection conn,
            SqlTransaction tx, SqlWriteFeedCursor cursor, long document, long owner, bool forWrite,
            CancellationToken token, bool populated = false)
        {
            RequireShape(conn, tx, document, owner, forWrite, present: true, token, populated);
            SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, document);
            var info = DescribeContractForDelete(conn, tx, document);
            SqlServerTrash.RetiredTrashRows? tree = null;
            if (populated) RequirePopulatedActivationPrerequisites(conn,tx,token);
            var dump = populated ? SqlServerTrash.CapturePopulatedKpPayload(conn,tx,document,owner,out tree) :
                SqlServerTrash.CaptureEmptyKpPayload(conn, tx, document, owner);
            if (tree is not null)
                SqlKpCopyUndoSql.RequireTreeEdges(conn,tx,document,tree.Systems,tree.Positions,removed:false,token);
            token.ThrowIfCancellationRequested();
            return (new(cursor, document, owner, info.Title, info.ObjectName, SqlServerTrash.EmptyKpPayloadDigest(dump))
                { Sections=tree?.Systems.Length??0, Positions=tree?.Positions.Length??0 }, dump);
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
            // The common restore inserts every native user column with a new
            // identity. Refuse non-insertable columns before offering a move.
            using var columns=new SqlCommand("""
                SELECT COUNT(*) FROM sys.tables t WHERE t.schema_id=SCHEMA_ID(N'dbo')
                    AND t.name IN(N'contracts',N'systems',N'positions')
                    AND EXISTS(SELECT 1 FROM sys.identity_columns c WHERE c.object_id=t.object_id
                        AND c.name=N'id' AND c.user_type_id=c.system_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                        AND c.increment_value=CONVERT(bigint,1))
                    AND NOT EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=t.object_id
                        AND (c.is_computed=1 OR c.generated_always_type<>0 OR c.is_hidden=1 OR c.user_type_id<>c.system_type_id
                        OR TYPE_NAME(c.system_type_id) NOT IN(N'bit',N'bigint',N'int',N'smallint',N'tinyint',N'float',N'real',
                            N'decimal',N'numeric',N'money',N'smallmoney',N'date',N'datetime',N'datetime2',N'smalldatetime',
                            N'uniqueidentifier',N'varchar',N'nvarchar',N'char',N'nchar',N'text',N'ntext')));
                """,conn,tx);
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(columns,token))!=3)
                throw new SqlWriteDependencyException("Не подтверждено восстановление полей заполненного КП.");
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

            var before = Capture(conn, tx, original.Cursor, original.Id, original.ObjectId, forWrite: true, default, original.IsPopulated);
            RequireUnchanged(before.Original);
            var trashId = original.IsPopulated ? SqlServerTrash.KeepCapturedKpPayload(conn,tx,original.Title,original.ObjectName,before.Dump) :
                SqlServerTrash.KeepEmptyKpPayload(conn, tx, original.Id, original.ObjectId,
                original.Title, original.ObjectName, before.Dump);
            // The trash insert's triggers must not change the root or introduce
            // data that this deliberately no-cascade command cannot restore.
            RequireUnchanged(Capture(conn, tx, original.Cursor, original.Id, original.ObjectId,
                forWrite: true, default, original.IsPopulated).Original);
            if (original.IsPopulated)
            {
                long[] Ids(string table) => ((List<Dictionary<string,object?>>)before.Dump[table]!).Select(row =>
                    SqlInteger.RequireInt64(row["id"])).ToArray();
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
            if (DecodeTrashId(SqlWriteGeneratedIds.Read(conn, tx, intent, 1, default), generated) != trashId)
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
                entry.DaysLeft <= 0 || string.IsNullOrWhiteSpace(entry.DeletedBy) || record.PayloadDigest != original.Digest)
                throw new SqlWriteDependencyException("Не подтверждён восстанавливаемый снимок КП.");
            if (original.IsPopulated)
            {
                var tree=SqlServerTrash.RequirePopulatedKpPayload(record.Document.RootElement,original.Id,original.ObjectId);
                if(tree.Systems.Length!=original.Sections || tree.Positions.Length!=original.Positions)
                    throw new SqlWriteDependencyException("Изменился состав сохранённого КП.");
                SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,tree,forWrite,token);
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
            var trashId = DecodeTrashId(SqlWriteGeneratedIds.Read(conn, tx, Intent, 1, token), ack.GeneratedIdentity);
            RequireMoved(conn, tx, trashId, forWrite: false, token);
            return trashId;
        }
    }
}
