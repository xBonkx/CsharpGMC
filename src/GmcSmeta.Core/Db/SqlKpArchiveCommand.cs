using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // One lifecycle adapter for an independent KP or one complete ordinary KP/stage group.
    // The existing inverse is explicit «Вернуть в работу», not per-cell edit Undo.
    internal sealed class SqlKpArchiveCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_archive";
        internal const int MaxStages = 32;
        internal string FixtureNonce { get; }
        internal long ObjectId => originals[DocumentId].ObjectId;
        internal int DocumentId { get; }
        internal IReadOnlyList<int> DocumentIds { get; }
        internal bool IsGroup => DocumentIds.Count > 1;
        internal bool RetainsActiveStages { get; }
        private bool WritesMarker(int id) => !RetainsActiveStages || id == DocumentId;
        internal SqlWriteIntent Intent { get; }
        internal SqlWriteFeedCursor Cursor { get; }
        public string Kind => FixtureKind;
        internal bool Archive { get; }

        private readonly Dictionary<int, KpArchiveState> originals;
        private readonly string? marker;
        private readonly string? originalRestProof;

        private SqlKpArchiveCommand(string nonce, SqlWriteFeedCursor cursor, int documentId,
            Dictionary<int, KpArchiveState> before, string? restProof, bool archive, Guid operation, Guid session, bool retainsActiveStages)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial)
                throw new SqlWriteDependencyException("Требуется подтверждённый снимок архива КП.");
            FixtureNonce = nonce;
            Cursor = cursor;
            DocumentId = documentId;
            originals = before;
            originalRestProof = restProof;
            DocumentIds = Array.AsReadOnly(before.Keys.Order().ToArray());
            Archive = archive;
            RetainsActiveStages = retainsActiveStages;
            foreach (var (id,member) in before)
                if (WritesMarker(id)) RequireOriginalState(member, archive);
            marker = archive ? DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            Intent = new(operation, session, Kind,
                before.Where(p=>WritesMarker(p.Key)).Select(p => new SqlWriteChange(Target(p.Key, "kp_archive_marker"),
                    SqlWriteValue.From(p.Value.Marker), SqlWriteValue.From(marker))),
                before.SelectMany(p => new SqlWriteExpectation[] {
                    new(Target(p.Key, "kp_archive_original"), SqlWriteValue.From(SqlActSignatureCommand.Digest(p.Value))),
                    new(Target(p.Key, "kp_archive_key_exists"), SqlWriteValue.From(p.Value.MarkerExists))
                }).Concat(restProof is null ? [] : [
                    new SqlWriteExpectation(Target(documentId, "kp_archive_rest_original"), SqlWriteValue.From(restProof))
                ]), protocolEpoch: cursor.ProtocolEpoch);
        }

        private static SqlWriteTarget Target(int id, string field) => new(SqlWriteEntity.Contract, id, field);

        private static void RequireOriginalState(KpArchiveState before, bool archive)
        {
            if (archive)
            {
                if (before.Marker is not null || before.Header[^2].Value is not null || before.Header[^1].Value is not (null or ""))
                    throw new SqlWriteDependencyException("КП уже в архиве или связано с договором.");
            }
            else if (!before.MarkerExists || before.Marker is null)
                throw new SqlWriteDependencyException("КП больше не находится в архиве.");
        }

        // Separate restore of an historically archived root with active dependents
        // is preserved. If any stage is archived, only the complete eligible group
        // may be restored; never publish an active root with archived children.
        internal static DocRow[]? SelectDisplayedStages(DocRow root, IEnumerable<DocRow> documents)
        {
            var stages = documents.Where(d => d.StageOf == root.Id).OrderBy(d => d.Id).ToArray();
            var historical = root.IsKpArchived && stages.All(d => !d.IsKpArchived);
            bool Eligible(DocRow d) => d.Id > 0 && d.ObjectId == root.ObjectId && d.Kind == "kp" &&
                d.Locked == d.StageRest && d.BaseContractId is null && d.CompanyId == root.CompanyId &&
                d.LegalIdentity is { AgreementId: null, AnnexNumber: "" } &&
                (d.Id != root.Id && historical ? !d.IsKpArchived :
                    d.IsKpArchived == root.IsKpArchived && d.KpArchivedOn == root.KpArchivedOn);
            return stages.Length <= MaxStages && root.StageOf is null && root.StageNo == 0 && !root.StageRest && Eligible(root) &&
                stages.Count(d => d.StageRest) <= 1 &&
                stages.All(d => d.Id != root.Id && d.StageNo > 0 && Eligible(d)) &&
                stages.Select(d => d.Id).Distinct().Count() == stages.Length &&
                stages.Select(d => d.StageNo).Distinct().Count() == stages.Length &&
                !documents.Any(d => (!historical || stages.Length != 0) && d.BaseContractId == root.Id ||
                    stages.Any(stage => d.StageOf == stage.Id || d.BaseContractId == stage.Id))
                ? stages : null;
        }

        internal static Task<SqlKpArchiveCommand> CaptureAsync(string connection, string nonce,
            SqlWriteFeedCursor displayed, DocRow doc, Guid operation, Guid session, CancellationToken token = default,
            IReadOnlyList<DocRow>? stages = null)
        {
            var requested = (stages ?? []).ToArray();
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
                var cursor = checkpoint.Cursor;
                if (!cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                    throw new SqlWriteDependencyException("Архивирование КП не допущено в этом подключении.");
                if (requested.Length > 0 &&
                    SelectDisplayedStages(doc, requested)?.Length != requested.Length)
                    throw new SqlWriteDependencyException("Не подтверждён целый набор этапов КП.");
                var expected = requested.Prepend(doc).ToArray();
                foreach (var row in expected)
                {
                    var current = Workspace.ReadDocumentMetadata(conn, row.Id, ct, tx);
                    if (current is null || current with { Total = row.Total, Materials = row.Materials,
                            Smr = row.Smr, Positions = row.Positions } != row)
                        throw new SqlWriteDependencyException("КП или этап изменились. Обновите список.");
                }
                // Compare native marker keys and all member headers, not only the
                // normalized 32-character display labels.
                var archive = !doc.IsKpArchived;
                var retainsActive = !archive && requested.Length != 0 && requested.All(d=>!d.IsKpArchived);
                var before = ReadStates(conn, tx, doc.Id, expected.Select(d => d.Id).ToArray(), archive,
                    out var restProof, snapshot: true, token: ct, retainsActiveStages:retainsActive);
                return new SqlKpArchiveCommand(nonce, cursor, doc.Id, before, restProof, archive, operation, session,retainsActive);
            }, token);
        }

        // Exact incoming contract set: include every direct stage/base reference,
        // even wrong-kind or foreign-object records. Their physical headers must
        // then agree. Nested links to an admitted child are rejected by the
        // common member reader. Take native range fences on write.
        private static bool MatchesGroupMembership(SqlConnection conn, SqlTransaction tx, int root,
            IReadOnlyList<int> ids, bool snapshot)
        {
            var hold = snapshot ? "" : ",UPDLOCK,HOLDLOCK";
            // The runtime already installs these leading relation indexes.
            // Separate seeks fence both ranges without scanning other owners.
            using var cmd = new SqlCommand($"""
                SELECT TOP(@limit) id FROM (
                    SELECT id FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){hold}) WHERE stage_of=@root
                    UNION
                    SELECT id FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){hold}) WHERE base_contract_id=@root
                ) d ORDER BY id;
                """, conn, tx);
            cmd.Parameters.Add("@limit", SqlDbType.Int).Value = MaxStages + 1;
            cmd.Parameters.Add("@root", SqlDbType.BigInt).Value = root;
            using var reader = cmd.ExecuteReader();
            var expected = ids.Where(id => id != root).Order().ToArray();
            foreach (var id in expected)
                if (!reader.Read() || SqlInteger.RequireInt64(reader.GetValue(0)) != id) return false;
            return !reader.Read() && !reader.NextResult();
        }

        private static bool MatchesCompleteGroupMembership(SqlConnection conn, SqlTransaction tx, int root,
            IReadOnlyList<int> ids, bool snapshot) =>
            MatchesGroupMembership(conn, tx, root, ids, snapshot) &&
            ids.Where(id => id != root).All(id => MatchesGroupMembership(conn, tx, id, [id], snapshot));

        private static void RequireNoStage(SqlConnection conn, SqlTransaction tx, int root, bool snapshot)
        {
            // A root-only historical restore is valid only when there truly
            // are no stages. Never mistake an undisplayed active child for absence.
            var hint=snapshot?" WITH(FORCESEEK(IX_s1_subject_stage(stage_of)))":
                " WITH(FORCESEEK(IX_s1_subject_stage(stage_of)),UPDLOCK,HOLDLOCK)";
            using var cmd=new SqlCommand("SELECT TOP(1) id FROM dbo.contracts"+hint+" WHERE stage_of=@root;",conn,tx);
            cmd.Parameters.Add("@root",SqlDbType.BigInt).Value=root;
            if(cmd.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Изменился полный набор этапов КП.");
        }

        private static Dictionary<int, KpArchiveState> ReadStates(SqlConnection conn, SqlTransaction tx,
            int root, IReadOnlyList<int> ids, bool archive, out string? restProof, bool snapshot = false,
            CancellationToken token = default, bool retainsActiveStages=false)
        {
            restProof = null;
            var group = ids.Count > 1;
            if (group && !MatchesCompleteGroupMembership(conn, tx, root, ids, snapshot))
                throw new SqlWriteDependencyException("Состав этапов КП изменился.");
            if (!group && !archive) RequireNoStage(conn, tx, root, snapshot);
            var states = ids.Order().ToDictionary(id => id, id =>
                ReadKpArchiveState(conn, tx, id, KpArchiveKey(id), archive: archive, legalEnabled: true,
                    snapshot: snapshot, groupRoot: group ? root : null));
            var owner = states[root];
            if (owner.Locked != false || owner.StageRest != false || owner.Header[20].Value is not null ||
                owner.Header[4].Value is not (null or 0))
                throw new SqlWriteDependencyException("Подписанное или заблокированное КП не переносится в архив или обратно.");
            if (group)
            {
                // Native header: [2] company_id, [20] stage_sum, [28] locked_by,
                // [29] locked_at; legal values are the final two fields. The
                // only admitted locked member is a genuine automatic remainder,
                // never a signed or manually locked ordinary stage.
                var rests = states.Where(p => p.Value.StageRest == true).ToArray();
                if (rests.Length > 1 || owner.StageRest != false ||
                    states.Values.Any(s => s.ObjectId != owner.ObjectId || s.ObjectArchived != false ||
                    s.StageRest is null || s.Locked != s.StageRest || s.BaseContractId is not null ||
                    s.Header[^2].Value is not null || s.Header[^1].Value is not "" ||
                    s.Header[20].Value is not null || !s.Header[2].Equals(owner.Header[2])) ||
                    states.Where(p=>p.Key!=root).Any(p=>retainsActiveStages ? p.Value.Marker is not null :
                        !StringComparer.Ordinal.Equals(p.Value.Marker,owner.Marker)) ||
                    states.Where(p=>p.Key!=root).Any(p=>p.Value.Header[4].Value is not int number || number<=0) ||
                    states.Where(p=>p.Key!=root).Select(p=>p.Value.Header[4]).Distinct().Count()!=ids.Count-1)
                    throw new SqlWriteDependencyException("Архив группы доступен только для обычных неподписанных КП и этапов.");
                if (rests.Length == 1)
                {
                    var (restId, rest) = rests[0];
                    if (!rest.Header[28].MatchesNative(SqlServerStages.RestAutomaticLockOwner) ||
                        rest.Header[29].Value is null)
                        throw new SqlWriteDependencyException("Не подтверждена штатная блокировка вычисляемого остатка.");
                    restProof = SqlServerStages.ReadRestArchiveProof(conn, tx, root, restId, token);
                }
            }
            // Also verify original independent roots for signed/foreign acts,
            // not just grouped roots. This proof applies before/after journal.
            RequireGroupGraph(conn, tx, root, ids.Count);
            return states;
        }

        private static void RequireGroupGraph(SqlConnection conn, SqlTransaction tx, int root, int count)
        {
            // The common structural proof includes native incoming stage links
            // and the exact source system/position relationship. No active-marker
            // predicate here: the identical proof must succeed after archive too.
            // Every group document's State, Identity, Membership, Structure and
            // Aggregate scope is exclusively reserved through the terminal check.
            using var cmd = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts c
                JOIN dbo.contracts r ON r.id=COALESCE(c.stage_of,c.id) AND r.object_id=c.object_id
                WHERE (c.id=@root OR c.stage_of=@root)
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=c.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
                """ + SqlSectionOrderOriginal.OwnedStructureGraphSql, conn, tx);
            cmd.Parameters.Add("@root", SqlDbType.BigInt).Value = root;
            if (SqlInteger.RequireInt64(cmd.ExecuteScalar()!) != count)
                throw new SqlWriteDependencyException("Обнаружены неподдерживаемые связи КП или этапов.");
        }

        internal bool ArePublishedMarkers(SqlConnection conn, SqlTransaction tx, IEnumerable<DocRow> rows, Guid session,
            SqlWriteExecutionResult result, CancellationToken token)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            Dictionary<int,KpArchiveState> observed;
            try
            {
                observed=ReadStates(conn,tx,DocumentId,DocumentIds,Archive,out _,snapshot:true,token:token,
                    retainsActiveStages:RetainsActiveStages);
            }
            catch (Exception ex) when (ex is InvalidOperationException or DBConcurrencyException or System.IO.InvalidDataException)
            { return false; }
            var byId = rows.Where(d => originals.ContainsKey(d.Id)).ToDictionary(d => d.Id);
            foreach (var id in DocumentIds)
            {
                if (!byId.TryGetValue(id, out var row) || row.Kind != "kp" || row.IsKpArchived != Archive ||
                    row.ObjectId != ObjectId || row.StageOf != originals[id].StageOf ||
                    row.StageRest != (originals[id].StageRest == true) || row.StageRest && !row.Locked ||
                    (Archive || IsGroup) && row.BaseContractId is not null) return false;
                // ReadStates already verified the physical PK, native value
                // and exact owner in this very Snapshot. No duplicate marker read.
                var native=observed[id];
                if (WritesMarker(id))
                {
                    if (native.MarkerExists!=Archive ||
                        !receipt.Changes.Single(c=>c.Target==Target(id,"kp_archive_marker")).After.MatchesNative(native.Marker))
                        return false;
                }
                else if (!MatchesRetainedMarker(originals[id].MarkerExists,native.MarkerExists,native.Marker)) return false;
            }
            return true;
        }

        // Kept for the existing standalone KP acceptance checks.
        internal bool IsPublishedMarker(SqlConnection conn, SqlTransaction tx, DocRow? row, Guid session,
            SqlWriteExecutionResult result, CancellationToken token) =>
            ArePublishedMarkers(conn, tx, row is null ? [] : [row], session, result, token);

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

        internal static bool MatchesRetainedMarker(bool existed, bool actualExists, string? actual) =>
            existed==actualExists && actual is null;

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
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)
            }.Concat(DocumentIds.SelectMany(id => new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Structure,
                SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Exclusive))
                .Append(SqlPlainPositionRead.FieldScope(Target(id, "kp_archive_marker"), SqlWriteLockMode.Exclusive)))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("KP archive requires the executor's terminal receipt proof.");

        private static bool SameNativeState(KpArchiveState expected, KpArchiveState actual) =>
            expected == (actual with { Header = expected.Header }) && expected.Header.SequenceEqual(actual.Header);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var before = ReadStates(conn, tx, DocumentId, DocumentIds, Archive, out var beforeRestProof,retainsActiveStages:RetainsActiveStages);
            if (!StringComparer.Ordinal.Equals(originalRestProof, beforeRestProof))
                throw new SqlWriteDependencyException("Изменились исходные количества или строки остатка.");
            foreach (var (id, native) in before)
            {
                if (WritesMarker(id)) RequireOriginalState(native, Archive);
                if (!SameNativeState(originals[id], native))
                    throw new SqlWriteDependencyException("Реквизиты или исходное состояние архива КП изменились.");
            }
            foreach (var (id, native) in before)
                if (WritesMarker(id)) ApplyKpArchiveMarker(conn, tx, id, KpArchiveKey(id), archived: Archive, marker, native);
            var receipt = new SqlWriteReceipt(intent, before.Where(p=>WritesMarker(p.Key)).Select(p => new SqlWriteAppliedChange(
                Target(p.Key, "kp_archive_marker"), SqlWriteValue.From(p.Value.Marker), SqlWriteValue.From(marker))));
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            var after = ReadStates(conn, tx, DocumentId, DocumentIds, Archive, out var afterRestProof,retainsActiveStages:RetainsActiveStages);
            if (!StringComparer.Ordinal.Equals(beforeRestProof, afterRestProof) ||
                DocumentIds.Any(id => !SameNativeState(WritesMarker(id)?before[id] with { MarkerExists = Archive, Marker = marker }:before[id], after[id])))
                throw new DBConcurrencyException("Состояние КП или этапов изменилось при записи в архиве.");
            return receipt;
        }
    }
}
