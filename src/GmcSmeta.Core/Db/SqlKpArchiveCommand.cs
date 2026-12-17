using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Shared standalone KP lifecycle adapter; neither legacy action provides edit Undo.
    internal sealed class SqlKpArchiveCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_archive";
        internal string FixtureNonce { get; }
        internal long ObjectId => original.ObjectId;
        internal int DocumentId { get; }
        internal SqlWriteIntent Intent { get; }
        internal SqlWriteFeedCursor Cursor { get; }
        public string Kind => FixtureKind;
        internal bool Archive { get; }

        private readonly KpArchiveState original;
        private readonly string? marker;
        private readonly string key;

        private SqlKpArchiveCommand(string nonce, SqlWriteFeedCursor cursor, int documentId,
            KpArchiveState before, bool archive, Guid operation, Guid session)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial)
                throw new SqlWriteDependencyException("Требуется подтверждённый снимок архива КП.");
            RequireOriginalState(before, archive);
            FixtureNonce = nonce;
            Cursor = cursor;
            DocumentId = documentId;
            original = before;
            key = KpArchiveKey(documentId);
            Archive = archive;
            marker = archive ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            Intent = new(operation, session, Kind,
                [new(Target("kp_archive_marker"), SqlWriteValue.From(before.Marker), SqlWriteValue.From(marker))],
                [new(Target("kp_archive_original"), SqlWriteValue.From(SqlActSignatureCommand.Digest(before))),
                 new(Target("kp_archive_key_exists"), SqlWriteValue.From(before.MarkerExists))],
                protocolEpoch: cursor.ProtocolEpoch);
        }

        private SqlWriteTarget Target(string field) => new(SqlWriteEntity.Contract, DocumentId, field);

        private static void RequireOriginalState(KpArchiveState before, bool archive)
        {
            if (archive)
            {
                if (before.Marker is not null || before.Header[^2].Value is not null)
                    throw new SqlWriteDependencyException("КП уже в архиве или связано с договором.");
            }
            else if (!before.MarkerExists || before.Marker is null)
                throw new SqlWriteDependencyException("КП больше не находится в архиве.");
        }

        internal static Task<SqlKpArchiveCommand> CaptureAsync(string connection, string nonce,
            SqlWriteFeedCursor displayed, DocRow doc, Guid operation, Guid session, CancellationToken token = default) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
                var cursor = checkpoint.Cursor;
                if (!cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                    throw new SqlWriteDependencyException("Архивирование КП не допущено в этом подключении.");
                var current = Workspace.ReadDocumentMetadata(conn, doc.Id, ct, tx);
                if (current is null || current with { Total = doc.Total, Materials = doc.Materials,
                        Smr = doc.Smr, Positions = doc.Positions } != doc)
                    throw new SqlWriteDependencyException("КП изменилось. Обновите список.");
                // Metadata already matched the visible projection in this Snapshot.
                // Keep the full native marker below; the UI exposes only NVARCHAR(32).
                var archive = !doc.IsKpArchived;
                var before = ReadKpArchiveState(conn, tx, doc.Id, KpArchiveKey(doc.Id),
                    archive, legalEnabled: true, snapshot: true);
                return new SqlKpArchiveCommand(nonce, cursor, doc.Id, before, archive, operation, session);
            }, token);

        internal bool IsPublishedMarker(SqlConnection conn, SqlTransaction tx, DocRow? row, Guid session,
            SqlWriteExecutionResult result, CancellationToken token)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
            if (row is null || row.Kind != "kp" || row.IsKpArchived != Archive ||
                row.Id != DocumentId || row.ObjectId != ObjectId ||
                row.IsStage || row.StageRest || Archive && row.BaseContractId is not null) return false;
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            using var cmd = new SqlCommand("SELECT [key],[value] FROM dbo.meta WHERE [key]=@key;", conn, tx);
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = key;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            return MatchesPublishedMarker(reader, key, Archive, receipt.Changes.Single().After);
        }

        // Do not certify a partial result. The indexed lookup can match a
        // collating alias, and a restore proves absence, not a row with NULL.
        internal static bool MatchesPublishedMarker(DbDataReader reader, string key, bool archive, SqlWriteValue committed)
        {
            if (reader.FieldCount != 2) return false;
            if (!reader.Read()) return !reader.NextResult() && !archive;
            var exact = archive && reader.GetValue(0) is string nativeKey &&
                StringComparer.Ordinal.Equals(nativeKey, key) && committed.MatchesNative(reader.GetValue(1));
            return !reader.Read() && !reader.NextResult() && exact;
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Exact KP archive intent required.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            return new(new[] {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(Target("kp_archive_marker"), SqlWriteLockMode.Exclusive)
            }.Concat(new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Structure, SqlWriteScopeRole.Identity,
                SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, DocumentId, role), SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("KP archive requires the executor's terminal receipt proof.");

        private static bool SameNativeState(KpArchiveState expected, KpArchiveState actual) =>
            expected == (actual with { Header = expected.Header }) && expected.Header.SequenceEqual(actual.Header);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var before = ReadKpArchiveState(conn, tx, DocumentId, key, archive: Archive, legalEnabled: true);
            RequireOriginalState(before, Archive);
            if (!SameNativeState(original, before))
                throw new SqlWriteDependencyException("Реквизиты или исходное состояние архива КП изменились.");
            ApplyKpArchiveMarker(conn, tx, DocumentId, key, archived: Archive, marker, before);
            var receipt = new SqlWriteReceipt(intent, [new(Target("kp_archive_marker"),
                SqlWriteValue.From(before.Marker), SqlWriteValue.From(marker))]);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            var after = ReadKpArchiveState(conn, tx, DocumentId, key, archive: Archive, legalEnabled: true);
            if (!SameNativeState(before with { MarkerExists = Archive, Marker = marker }, after))
                throw new DBConcurrencyException("Состояние КП изменилось при записи в архиве.");
            return receipt;
        }
    }
}
