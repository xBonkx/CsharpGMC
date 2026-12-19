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
        internal const string NotRegistered = "Перенос пустого КП в корзину не допущен в этой установке S-01.";
        internal sealed record Original(SqlWriteFeedCursor Cursor, long Id, long ObjectId,
            string Title, string ObjectName, string Digest);

        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly Original original;
        internal Original Basis => original;
        internal static bool ClientCanPrepare => SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind);

        internal SqlEmptyKpTrashCommand(string nonce, Original original, Guid operation, Guid owner)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || original.Cursor.IsPartial ||
                original.Id <= 0 || original.ObjectId <= 0 || string.IsNullOrWhiteSpace(original.Digest))
                throw new ArgumentException("Exact ordinary empty KP snapshot required.");
            FixtureNonce = nonce;
            this.original = original;
            var target = new SqlWriteTarget(SqlWriteEntity.Contract, original.Id, "exists");
            Intent = new(operation, owner, FixtureKind,
                [new(target, SqlWriteValue.From(true), SqlWriteValue.From(false))],
                [new(new(SqlWriteEntity.Contract, original.Id, "trash_snapshot"),
                    SqlWriteValue.From(SqlActSignatureCommand.Digest(original)))],
                protocolEpoch: original.Cursor.ProtocolEpoch);
        }

        internal static Task<Original> CaptureAsync(string connection, string nonce, SqlWriteFeedCursor displayed,
            long document, long owner, CancellationToken token = default)
        {
            if (!ClientCanPrepare) throw new SqlWriteDependencyException(NotRegistered);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                    !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                    !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct))
                    throw new SqlWriteDependencyException(NotRegistered);
                return Capture(conn, tx, checkpoint.Cursor, document, owner, forWrite: false, ct).Original;
            }, token);
        }

        private static (Original Original, Dictionary<string, object?> Dump) Capture(SqlConnection conn,
            SqlTransaction tx, SqlWriteFeedCursor cursor, long document, long owner, bool forWrite,
            CancellationToken token)
        {
            RequireShape(conn, tx, document, owner, forWrite, present: true, token);
            SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, document);
            var info = DescribeContractForDelete(conn, tx, document);
            var dump = SqlServerTrash.CaptureEmptyKpPayload(conn, tx, document, owner);
            token.ThrowIfCancellationRequested();
            return (new(cursor, document, owner, info.Title, info.ObjectName, SqlServerTrash.EmptyKpPayloadDigest(dump)), dump);
        }

        // Separate queries by leading key so the writer doesn't turn a single
        // empty document into a table lock. Missing usable indexes fail closed.
        internal static string ShapeSql(bool forWrite, bool present)
        {
            var hold = forWrite ? " WITH (HOLDLOCK,FORCESEEK)" : "";
            var root = forWrite ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
            string Missing(string table, string key) =>
                " AND NOT EXISTS(SELECT 1 FROM dbo." + table + hold + " WHERE " + key + "=@id)";
            var candidate = present
                ? "EXISTS(SELECT 1 FROM dbo.contracts c" + root +
                  " WHERE c.id=@id AND c.object_id=@owner AND c.locked=0 AND c.kind=N'kp'" +
                  " AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0 AND c.agreement_id IS NULL" +
                  " AND c.base_contract_id IS NULL AND c.stage_no IS NULL AND c.stage_sum IS NULL" +
                  " AND DATALENGTH(c.annex_number)=0" +
                  " AND NOT " + (forWrite ? KpArchiveExistsForContractSql : KpArchiveExistsInSnapshotSql) + ")"
                : "NOT EXISTS(SELECT 1 FROM dbo.contracts" + hold + " WHERE id=@id)" +
                  " AND NOT EXISTS(SELECT 1 FROM dbo.meta" + hold +
                  " WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@id) AND [value] IS NOT NULL)";
            return "SELECT CONVERT(bit,CASE WHEN " + candidate +
                " AND EXISTS(SELECT 1 FROM dbo.objects" + hold + " WHERE id=@owner AND archived=0)" +
                Missing("contracts", "stage_of") + Missing("contracts", "base_contract_id") +
                Missing("agreement_migration_links", "document_id") +
                Missing("systems", "contract_id") + Missing("acts", "contract_id") +
                Missing("smr_costs", "contract_id") + Missing("attachments", "contract_id") +
                Missing("spec_revisions", "contract_id") + Missing("price_history", "contract_id") +
                " THEN 1 ELSE 0 END);";
        }

        private static void RequireShape(SqlConnection conn, SqlTransaction tx, long document, long owner,
            bool forWrite, bool present, CancellationToken token)
        {
            using var cmd = new SqlCommand(ShapeSql(forWrite, present), conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = document;
            cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
            if (SqlReadCancellation.Scalar(cmd, token) is not true)
                throw new SqlWriteDependencyException(present
                    ? "Доступно только пустое неподписанное КП без связанных данных."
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

            var before = Capture(conn, tx, original.Cursor, original.Id, original.ObjectId, forWrite: true, default);
            RequireUnchanged(before.Original);
            var trashId = SqlServerTrash.KeepEmptyKpPayload(conn, tx, original.Id, original.ObjectId,
                original.Title, original.ObjectName, before.Dump);
            // The trash insert's triggers must not change the root or introduce
            // data that this deliberately no-cascade command cannot restore.
            RequireUnchanged(Capture(conn, tx, original.Cursor, original.Id, original.ObjectId,
                forWrite: true, default).Original);
            RequireSingleDeletion(conn, tx, "contracts", original.Id);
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
            using var cmd = new SqlCommand("SELECT kind,title,object_name,[rows],data FROM dbo.trash WHERE id=@id;", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read() || reader.GetString(0) != "contract" || reader.GetString(1) != original.Title ||
                reader.GetString(2) != original.ObjectName || SqlInteger.ReadInt64(reader, 3) != 0 || reader.IsDBNull(4))
                throw new SqlWriteDependencyException("Не подтверждены реквизиты записи корзины.");
            using (var payload = reader.GetTextReader(4))
                if (SqlServerTrash.DigestPayload(payload, token) != original.Digest)
                    throw new SqlWriteDependencyException("Не подтверждён восстанавливаемый снимок КП.");
            if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous trash receipt.");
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
