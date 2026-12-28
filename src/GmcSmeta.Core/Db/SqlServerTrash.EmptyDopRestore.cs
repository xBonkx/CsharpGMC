using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using RestoreIdentity = GmcSmeta.Core.Db.SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    private static (List<ColumnMeta> Columns, Dictionary<string, object?> Row) ReadCompleteEmptyContractRow(
        SqlConnection conn, SqlTransaction tx, JsonElement envelope)
    {
        var columns = LoadColumns(conn, tx, ["contracts"])["contracts"];
        var rows=SnapshotRows(envelope,"contracts",columns);
        if(!HasCompleteSnapshotColumns(columns,rows))
            throw new InvalidDataException("Состав полей пустого документа корзины не соответствует текущей схеме.");
        return (columns,rows.Single());
    }

    /// <summary>Restores only a verified empty DS to its exact, still-active MAIN and legal card.
    /// There is no standalone/replacement object path. Register only with its paired trash adapter.</summary>
    internal sealed class SqlEmptyDopTrashRestoreCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_empty_dop_restore";
        internal string FixtureNonce { get; }
        public string Kind => FixtureKind;
        internal SqlWriteIntent Intent { get; }
        internal long ObjectId => original.Evidence.ObjectId;
        internal bool AffectsLiveContract(long id) => id == original.Evidence.ParentMainId;

        internal sealed record Original(TrashEntry Entry, string Digest, string PayloadDigest, SqlWriteFeedCursor Cursor,
            EmptyDopEvidence Evidence, EmptyDopFamilyWitness Family, JsonElement Envelope);

        private readonly Original original;
        private readonly SqlWriteScopePlan scope;

        internal SqlEmptyDopTrashRestoreCommand(string nonce, Original source, Guid operation, Guid session)
        {
            RequireOriginal(nonce, source, operation);
            original = source with { Envelope = source.Envelope.Clone() };
            FixtureNonce = nonce;
            var snapshot = new SqlWriteTarget(SqlWriteEntity.Trash, source.Entry.Id, "snapshot");
            var target = new SqlWriteTarget(SqlWriteEntity.Object, ObjectId, "empty_dop_restored");
            var proof = LifecycleProof(source);
            Intent = new(operation, session, FixtureKind,
                [new(snapshot, SqlWriteValue.From(source.Digest), SqlWriteValue.From(null)),
                 new(target, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
                [proof], protocolEpoch: source.Cursor.ProtocolEpoch);
            scope = new(LifecycleScopes(source, proof.Target).Concat(Intent.Changes.Select(change =>
                SqlPlainPositionRead.FieldScope(change.Target, SqlWriteLockMode.Exclusive))));
        }

        internal static void RequireOriginal(string nonce, Original source, Guid operation)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || source.Cursor.IsPartial ||
                source.Cursor.ProtocolEpoch == Guid.Empty || source.Entry.Id <= 0 || source.Entry.Kind != "contract" ||
                source.Entry.Rows != 0 || source.Evidence != RequireEmptyDopEnvelope(source.Envelope) ||
                source.Digest.Length != 64 || source.PayloadDigest.Length != 64 || operation == source.Evidence.OperationId)
                throw InvalidEmptyDop();
        }

        internal static SqlWriteExpectation LifecycleProof(Original source) =>
            new(new(SqlWriteEntity.Trash, source.Entry.Id, "empty_dop_restore_basis"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new
                { source.Digest, source.PayloadDigest, source.Evidence, source.Family })));

        // Restore and irreversible discard must pin exactly the same retained
        // legal family, even though discard changes only the trash snapshot.
        internal static IReadOnlyList<SqlWriteScopeRequest> LifecycleScopes(Original source, SqlWriteTarget proof)
        {
            List<SqlWriteScopeRequest> requests =
            [
                new(new(SqlWriteEntity.Trash, source.Entry.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Object, source.Evidence.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object, source.Evidence.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                SqlPlainPositionRead.FieldScope(proof, SqlWriteLockMode.Shared)
            ];
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
            {
                var legalMode = role == SqlWriteScopeRole.Membership ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared;
                requests.Add(new(new(SqlWriteEntity.Agreement, source.Evidence.AgreementId, role), legalMode));
                requests.Add(new(new(SqlWriteEntity.Contract, source.Evidence.ParentMainId, role), legalMode));
                requests.Add(new(new(SqlWriteEntity.Contract, source.Evidence.OldId, role), SqlWriteLockMode.Exclusive));
            }
            foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Aggregate })
                requests.Add(new(new(SqlWriteEntity.Contract, source.Evidence.OldId, role), SqlWriteLockMode.Exclusive));
            return requests;
        }

        internal static Task<Original> CaptureOwnedEntryAsync(string connection, string nonce, TrashEntry displayed,
            SqlWriteFeedCursor shown, CancellationToken token = default, bool forForget = false) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var cursor = RequireCursor(conn, tx, shown, ct);
                SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: false, ct);
                using var record = ReadStageRestoreRecord(conn, tx, displayed.Id, token: ct);
                if (!SameTrashMetadata(record.Entry, displayed)) throw InvalidEmptyDop();
                return ReadBefore(conn, tx, record, cursor, nonce, forWrite: false, ct, forForget);
            }, token);

        private static SqlWriteFeedCursor RequireCursor(SqlConnection conn, SqlTransaction tx, SqlWriteFeedCursor shown,
            CancellationToken token)
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, shown);
            if (shown.IsPartial || !cursor.IsCompletedContinuationOf(shown))
                throw new SqlWriteDependencyException("Изменилось поколение или история корзины ДС.");
            return cursor;
        }

        internal static Original ReadBefore(SqlConnection conn, SqlTransaction tx, StageRestoreRecord record,
            SqlWriteFeedCursor cursor, string nonce, bool forWrite, CancellationToken token, bool forForget = false)
        {
            if (record.Entry.Kind != "contract" || record.Entry.Rows != 0 || record.Entry.DeletedAt is null ||
                (!forForget && record.Entry.DaysLeft <= 0) || string.IsNullOrWhiteSpace(record.Entry.DeletedBy))
                throw InvalidEmptyDop();
            var envelope = record.Document.RootElement;
            var evidence = RequireEmptyDopEnvelope(envelope);
            // On the discard write path ForgetCore checks external dependencies
            // under the same held locks immediately before DML.
            var family = ReadProtectedFamily(conn, tx, cursor, nonce, evidence, envelope, record.Entry.Id,
                record.PayloadDigest, forWrite, token, checkExternal: !(forForget && forWrite), allowRetainedMain: !forForget);
            return new(record.Entry, record.Digest, record.PayloadDigest, cursor, evidence, family, envelope.Clone());
        }

        private static EmptyDopFamilyWitness ReadProtectedFamily(SqlConnection conn, SqlTransaction tx,
            SqlWriteFeedCursor cursor, string nonce, EmptyDopEvidence evidence, JsonElement envelope,
            long trashId, string payloadDigest, bool forWrite, CancellationToken token, bool checkExternal,bool allowRetainedMain)
        {
            SqlEmptyDopTrashCommand.RequireSourceReceipt(conn, tx, cursor.ProtocolEpoch, nonce, evidence,
                payloadDigest, trashId, token);
            var contribution=allowRetainedMain ? ReadNonneutralEmptyDopContribution(envelope) : null;
            var family = ReadEmptyDopFamilyWitness(conn, tx, cursor, evidence, null, forWrite, token,
                allowRetainedMain: allowRetainedMain,contribution:contribution);
            if (family.RetainedActs is { SelectedContribution: null } acts) RequireNeutralEmptyDop(envelope, acts.VatRateBits);
            SqlEmptyDopTrashCommand.RequireDocumentShape(conn, tx, evidence, forWrite, present: false, token);
            if (checkExternal) _ = RequireNoExternalDependencies(conn, tx, envelope);
            return family;
        }

        internal static void VerifyForgottenFamily(SqlConnection conn, SqlTransaction tx, Original source,
            string nonce, CancellationToken token)
        {
            SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: true, token);
            if (ReadProtectedFamily(conn, tx, source.Cursor, nonce, source.Evidence, source.Envelope,
                source.Entry.Id, source.PayloadDigest, forWrite: true, token, checkExternal: true, allowRetainedMain: false) != source.Family)
                throw InvalidEmptyDop();
        }

        private static void RequireTrashAbsent(SqlConnection conn, SqlTransaction tx, long trashId, bool forWrite,
            CancellationToken token)
        {
            var hold = forWrite ? " WITH(HOLDLOCK)" : "";
            using var cmd = new SqlCommand("SELECT CONVERT(bit, CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.trash" +
                hold + " WHERE id=@id) THEN 1 ELSE 0 END);", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
            if (!SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token))) throw InvalidEmptyDop();
        }

        private string AuditDetails(RestoreIdentity ids) => FormattableString.Invariant(
            $"Восстановлено ДС | S1:{Intent.OperationId:N}:trash:{original.Entry.Id}:root:{ids.RootId}:owner:{ids.ObjectId}");

        private IReadOnlyList<SqlWriteAppliedChange> Applied() => Intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)).ToArray();

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Восстановление ДС требует терминальной квитанции общего исполнителя.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if (!ReferenceEquals(conn, tx.Connection) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
                throw new InvalidOperationException("Требуется допущенная транзакция записи S-01.");
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, FixtureNonce);
            SqlWriteProtocolAdmission.RequireEpoch(conn, tx, intent);
            // A READ COMMITTED writer must not run a Snapshot-only cursor.
            var cursor = original.Cursor;
            SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: true, default);
            using var record = ReadStageRestoreRecord(conn, tx, original.Entry.Id, forWrite: true);
            var current = ReadBefore(conn, tx, record, cursor, FixtureNonce, forWrite: true, default);
            if (current.Digest != original.Digest || current.PayloadDigest != original.PayloadDigest ||
                current.Evidence != original.Evidence || current.Family != original.Family)
                throw new SqlWriteDependencyException("Корзина или исходное основание ДС изменились после подтверждения.");

            var (columns, row) = ReadCompleteEmptyContractRow(conn, tx, current.Envelope);
            if (!row.Remove("id")) throw InvalidEmptyDop();
            // No alternative destination or rewritten fields. SQL generates only the new document ID.
            var id = InsertRow(conn, tx, "contracts", columns, row);
            if (id is <= 0 or > int.MaxValue || id == original.Evidence.OldId || id == original.Evidence.ParentMainId)
                throw InvalidEmptyDop();
            using (var del = new SqlCommand("DELETE dbo.trash WHERE id=@id", conn, tx))
            {
                del.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Entry.Id;
                if (SqlDmlCount.Execute(del) != 1) throw InvalidEmptyDop();
            }
            var ids = new RestoreIdentity(id, ObjectId, 0);
            ids = ids with { AuditId = Log(conn, tx, "contract", id, "restore", AuditDetails(ids), captureId: true) };
            var generated = ids.Encode(intent, FixtureNonce);
            var receipt = new SqlWriteReceipt(intent, Applied()) { GeneratedIdentity = generated };
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (ReadTerminal(conn, tx, cursor, generated, forWrite: true, default) != ids)
                throw InvalidEmptyDop();
            return receipt;
        }

        private RestoreIdentity ReadTerminal(SqlConnection conn, SqlTransaction tx, SqlWriteFeedCursor cursor,
            byte[]? expectedGenerated, bool forWrite, CancellationToken token)
        {
            if (forWrite) SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: true, token);
            var generated = SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), RestoreIdentity.PayloadBytes, token);
            if (generated is null || expectedGenerated is not null && !generated.AsSpan().SequenceEqual(expectedGenerated))
                throw InvalidEmptyDop();
            var ids = RestoreIdentity.Decode(generated, Intent, FixtureNonce);
            if (ids.ObjectId != ObjectId) throw InvalidEmptyDop();
            var restored = JsonSerializer.SerializeToElement(DumpContracts(conn, tx, [ids.RootId]), JsonOptions);
            RequireRestoredEmptyDopRows(original.Envelope, restored, ids.RootId);
            if (ReadEmptyDopFamilyWitness(conn, tx, cursor, original.Evidence, ids.RootId, forWrite, token, allowRetainedMain: true, contribution: original.Family.RetainedActs?.SelectedContribution) != original.Family)
                throw InvalidEmptyDop();
            // Recheck the new row as well: no trigger may have attached unseen collateral data.
            SqlEmptyDopTrashCommand.RequireDocumentShape(conn, tx, original.Evidence with { OldId = ids.RootId },
                forWrite, present: true, token);
            SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, ids.RootId);
            _ = RequireNoExternalDependencies(conn, tx, restored);
            SqlEmptyDopTrashCommand.RequireDocumentShape(conn, tx, original.Evidence, forWrite, present: false, token);
            RequireTrashAbsent(conn, tx, original.Entry.Id, forWrite, token);
            RequireExactAudit(conn, tx, ids, token);
            return ids;
        }

        private void RequireExactAudit(SqlConnection conn, SqlTransaction tx, RestoreIdentity ids, CancellationToken token)
        {
            using var cmd = new SqlCommand("""
                SELECT entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log WHERE id=@id;
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = ids.AuditId;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            var exact = new SqlNativeValueWitness(bufferedSqlText: true);
            if (!reader.Read() || !exact.Matches(reader, 0, SqlWriteValue.From("contract")) ||
                !exact.Matches(reader, 1, SqlWriteValue.From(ids.RootId)) ||
                !exact.Matches(reader, 2, SqlWriteValue.From("restore")) ||
                !exact.Matches(reader, 3, SqlWriteValue.From(AuditDetails(ids))) ||
                !exact.Matches(reader, 4, SqlWriteValue.From(ids.RootId)) ||
                !exact.Matches(reader, 5, SqlWriteValue.From(ids.ObjectId)) || reader.Read() || reader.NextResult())
                throw InvalidEmptyDop();
        }

        internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(SqlConnection conn,
            SqlTransaction tx, SqlWriteFeedCursor? cursor, byte[]? expectedGenerated, CancellationToken token,
            out long restoredId)
        {
            if (cursor?.IsCompletedContinuationOf(original.Cursor) != true)
                throw new SqlWriteDependencyException("Изменилась история корзины ДС.");
            try { restoredId = ReadTerminal(conn, tx, cursor, expectedGenerated, forWrite: false, token).RootId; }
            catch (InvalidDataException ex)
            {
                throw new SqlWriteDependencyException("Восстановление подтверждено журналом, но результат не сверился. " + ex.Message);
            }
            return Applied().ToDictionary(change => change.Target, change => change.After);
        }

        internal Task<long> ReadConfirmedRestoredIdAsync(string connection, Guid owner, SqlWriteExecutionResult result,
            CancellationToken token = default)
        {
            var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, FixtureNonce, (conn, tx, ct) =>
            {
                var cursor = RequireCursor(conn, tx, original.Cursor, ct);
                return ReadTerminal(conn, tx, cursor, ack.GeneratedIdentity, forWrite: false, ct).RootId;
            }, token);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (!ReferenceEquals(intent, Intent))
                throw new ArgumentException("Exact owned DS restore intent required.");
        }
    }
}
