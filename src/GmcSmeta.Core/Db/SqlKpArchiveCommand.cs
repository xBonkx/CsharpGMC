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
        private sealed record HistoricalLinkProof(long? BaseId, long? AgreementId, string Digest, KpArchiveState? Parent);
        private readonly HistoricalLinkProof? originalLinkProof;

        private SqlKpArchiveCommand(string nonce, SqlWriteFeedCursor cursor, int documentId,
            Dictionary<int, KpArchiveState> before, string? restProof, HistoricalLinkProof? linkProof,
            bool archive, Guid operation, Guid session, bool retainsActiveStages)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial)
                throw new SqlWriteDependencyException("Требуется подтверждённый снимок архива КП.");
            FixtureNonce = nonce;
            Cursor = cursor;
            DocumentId = documentId;
            originals = before;
            originalRestProof = restProof;
            originalLinkProof = linkProof;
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
                ]).Concat(linkProof is null ? [] : [
                    new SqlWriteExpectation(Target(documentId, "kp_archive_link_original"), SqlWriteValue.From(linkProof.Digest))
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

        internal static bool IsLinkedHistoricalRestore(DocRow root) => root.IsKpArchived &&
            (root.BaseContractId.HasValue || root.LegalIdentity?.AgreementId is not null);

        // Only historical root-only links have this marker-only inverse.
        // Navigation is a candidate filter: the writer proves the same native
        // links, legal card version and entire bounded incoming set again.
        private static bool HistoricalLinkCandidate(DocRow root, IEnumerable<DocRow> documents)
        {
            if (root is not { Id: > 0, ObjectId: > 0, Kind: "kp", IsKpArchived: true, Locked: false,
                    StageOf: null, StageNo: 0, StageRest: false } ||
                root.LegalIdentity is not { AnnexNumber: "" } legal ||
                root.BaseContractId is <= 0 || root.BaseContractId == root.Id ||
                legal.AgreementId is <= 0 ||
                legal.AgreementId.HasValue && (!legal.ActiveCard || legal.CompanyId != root.CompanyId) ||
                documents.Any(d => d.StageOf == root.Id || d.BaseContractId == root.Id ||
                    legal.AgreementId.HasValue && d.Id != root.Id && d.LegalIdentity?.AgreementId == legal.AgreementId))
                return false;
            if (root.BaseContractId is not int parentId) return true;
            var parents = documents.Where(d => d.Id == parentId).ToArray();
            return parents is [{ Kind: "kp", Locked: false, StageOf: null, StageNo: 0, StageRest: false,
                    BaseContractId: null, IsKpArchived: false, LegalIdentity: { AgreementId: null, AnnexNumber: "" } } parent] &&
                parent.ObjectId == root.ObjectId && parent.CompanyId == root.CompanyId &&
                !documents.Any(d => d.StageOf == parentId || d.BaseContractId == parentId && d.Id != root.Id);
        }

        // Separate restore of an historically archived root with active dependents
        // is preserved. If any stage is archived, only the complete eligible group
        // may be restored; never publish an active root with archived children.
        internal static DocRow[]? SelectDisplayedStages(DocRow root, IEnumerable<DocRow> documents)
        {
            var stages = documents.Where(d => d.StageOf == root.Id).OrderBy(d => d.Id).ToArray();
            if (IsLinkedHistoricalRestore(root))
                return stages.Length == 0 && HistoricalLinkCandidate(root, documents) ? [] : null;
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
                    out var restProof, out var linkProof, snapshot: true, token: ct, retainsActiveStages:retainsActive);
                return new SqlKpArchiveCommand(nonce, cursor, doc.Id, before, restProof, linkProof, archive, operation, session,retainsActive);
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
            int root, IReadOnlyList<int> ids, bool archive, out string? restProof, out HistoricalLinkProof? linkProof, bool snapshot = false,
            CancellationToken token = default, bool retainsActiveStages=false)
        {
            restProof = null;
            linkProof = null;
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
            if (!archive && !group)
                linkProof = ReadHistoricalLinkProof(conn, tx, root, owner, snapshot, token);
            // Also verify original independent roots for signed/foreign acts,
            // not just grouped roots. This proof applies before/after journal.
            RequireGroupGraph(conn, tx, root, ids.Count);
            return states;
        }

        // A linked archived KP is not an ordinary independent document. Its
        // marker may be removed only when every referenced native owner is
        // known. More involved legal families/paired documents remain closed.
        // Reuse the same graph, exact membership and native header readers as
        // the existing KP/group route, before and after the journal.
        private static HistoricalLinkProof? ReadHistoricalLinkProof(SqlConnection conn, SqlTransaction tx,
            int root, KpArchiveState owner, bool snapshot, CancellationToken token)
        {
            var agreement = owner.Header[^2].Value as long?;
            var parentId = owner.BaseContractId;
            if (owner.Header[^1].Value is not (null or "") ||
                owner.Header[^2].Value is not (null or long) || agreement is <= 0 ||
                parentId is <= 0 or > int.MaxValue || parentId == root)
                throw InvalidHistoricalLink("root-link-shape");
            if (agreement is null && parentId is null) return null;
            if (owner.ObjectArchived != false) throw InvalidHistoricalLink("inactive-folder");
            if (!SqlExcelCreateCommand.ReviewedLegalShape(conn, tx, token, ds: true, firstMain: true))
                throw InvalidHistoricalLink("owner-index-shape");
            if (!MatchesGroupMembership(conn, tx, root, [root], snapshot))
                throw InvalidHistoricalLink("root-incoming");

            KpArchiveState? parent = null;
            if (parentId is long baseId)
            {
                var id = checked((int)baseId);
                if (!MatchesGroupMembership(conn, tx, id, [id, root], snapshot))
                    throw InvalidHistoricalLink("base-incoming");
                parent = ReadKpArchiveState(conn, tx, id, KpArchiveKey(id), archive: false, legalEnabled: true,
                    snapshot: snapshot);
                if (parent.ObjectId != owner.ObjectId || parent.ObjectArchived != false ||
                    parent.Locked != false || parent.StageRest != false || parent.BaseContractId is not null ||
                    parent.StageOf is not null || parent.Marker is not null || !parent.Header[2].Equals(owner.Header[2]) ||
                    parent.Header[4].Value is not (null or 0) || parent.Header[20].Value is not null ||
                    parent.Header[^2].Value is not null || parent.Header[^1].Value is not (null or ""))
                    throw InvalidHistoricalLink("base-header");
                RequireGroupGraph(conn, tx, id, 1);
            }

            string? legalVersion = null;
            string? legalNumber = null;
            var hold = snapshot ? "" : ",HOLDLOCK";
            if (agreement is long card)
            {
                // Exact same-object active legal card, with no files or
                // migration-era edges. The existing rowversion binds the
                // native legal header without treating display text as evidence.
                using var cmd = new SqlCommand($"""
                    SELECT a.company_id,CONVERT(varchar(16),a.row_version,2),a.number
                    FROM dbo.agreements a WITH(FORCESEEK{hold})
                    WHERE a.id=@agreement AND a.object_id=@object AND a.archived=0
                      AND EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U')
                        AND name=N'row_version' AND system_type_id=TYPE_ID(N'timestamp') AND user_type_id=system_type_id
                        AND max_length=8 AND is_nullable=0 AND is_computed=0)
                      AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WITH(FORCESEEK(IX_s1_subject_migration(agreement_id)){hold})
                        WHERE agreement_id=@agreement)
                      AND NOT EXISTS(SELECT 1 FROM dbo.agreement_files WITH(FORCESEEK(IX_s1_agreement_files_history(agreement_id)){hold})
                        WHERE agreement_id=@agreement);
                    SELECT TOP(2) id FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){hold})
                        WHERE agreement_id=@agreement ORDER BY id;
                    """, conn, tx);
                cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = card;
                cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = owner.ObjectId;
                using var cancellation = SqlReadCancellation.Register(cmd, token);
                using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
                if (!reader.Read() || !owner.Header[2].MatchesNative(reader.IsDBNull(0) ? null : reader.GetValue(0)) ||
                    reader.IsDBNull(1) || reader.GetString(1) is not { Length: 16 } version || reader.IsDBNull(2))
                    throw InvalidHistoricalLink("legal-card");
                legalVersion = version;
                legalNumber = reader.GetString(2);
                if (reader.Read() || !reader.NextResult() || !reader.Read() ||
                    SqlInteger.RequireInt64(reader.GetValue(0)) != root || reader.Read() || reader.NextResult())
                    throw InvalidHistoricalLink("legal-membership");
            }
            // Legal and historical KS-3 ledgers or registered attachments
            // may retain evidence even when no current act/member exists.
            // Reuse the canonical meta keys, excluding all such owners.
            using (var history = new SqlCommand($"""
                SELECT CONVERT(bit, CASE WHEN
                    NOT EXISTS(SELECT 1 FROM dbo.attachments WITH(FORCESEEK(IX_s1_attachments_owner(contract_id)){hold}) WHERE contract_id=@root)
                    AND NOT EXISTS(SELECT 1 FROM dbo.attachments WITH(FORCESEEK(IX_s1_attachments_owner(contract_id)){hold}) WHERE contract_id=@parent)
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta WITH(FORCESEEK{hold}) WHERE [key] IN
                        (@rootOpening,@baseOpening,@legalOpening,@ks3,@order,@deductions,@initial))
                    THEN 1 ELSE 0 END);
                """, conn, tx))
            {
                history.Parameters.Add("@root", SqlDbType.BigInt).Value = root;
                history.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)parentId ?? DBNull.Value;
                string Opening(string? number) => SqlServerKsContractScope.OpeningKey(owner.ObjectId, number?.Trim() ?? "");
                var rootOpening = Opening(owner.Header[0].Value as string);
                // Repeated known keys preserve the exact negative predicate
                // without an unproved address when an optional link is absent.
                void Key(string parameter, string? key) =>
                    history.Parameters.Add(parameter, SqlDbType.NVarChar, 512).Value = key ?? rootOpening;
                Key("@rootOpening", rootOpening);
                Key("@baseOpening", parent is null ? null : Opening(parent.Header[0].Value as string));
                Key("@legalOpening", legalNumber is null ? null : Opening(legalNumber));
                Key("@ks3", agreement is long k1 ? SqlServerKsExplicitGroups.Key(k1) : null);
                Key("@order", agreement is long k2 ? SqlServerKsExplicitGroups.OrderKey(k2) : null);
                Key("@deductions", agreement is long k3 ? SqlServerKsExplicitGroups.OptionalDeductionsKey(k3) : null);
                Key("@initial", agreement is long k4 ? SqlServerKsInitialCosts.Key(k4) : null);
                using var cancellation = SqlReadCancellation.Register(history, token);
                if (!SqlFlag.Require(SqlReadCancellation.Scalar(history, token))) throw InvalidHistoricalLink("legal-history");
            }
            return new(parentId, agreement, SqlActSignatureCommand.Digest(new
                { Root = root, owner.ObjectId, Base = parentId, Agreement = agreement, parent, legalVersion }), parent);
        }

        private static SqlWriteDependencyException InvalidHistoricalLink(string guard)
        {
            var reason = guard switch
            {
                "root-link-shape" => "Некорректны исходные ссылки или номер приложения.",
                "inactive-folder" => "Исходная папка не подтверждена как активная.",
                "owner-index-shape" => "Не подтверждена структура адресных юридических связей.",
                "root-incoming" => "У КП есть другие входящие зависимые документы.",
                "base-incoming" => "У исходного КП есть дополнительные связанные документы.",
                "base-header" => "Исходное КП не является активным неподписанным КП этого владельца.",
                "legal-card" => "Не подтверждена активная юридическая карточка этого объекта и компании.",
                "legal-membership" => "В юридической карточке есть другие документы.",
                "legal-history" => "Обнаружена история КС-3 или прикреплённые документы.",
                _ => "Изменились исходные реквизиты или юридические связи."
            };
            var error = new SqlWriteDependencyException(reason + " Архив и связанные документы не изменены.");
            error.Data["HistoricalLinkGuard"] = guard;
            return error;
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
                observed=ReadStates(conn,tx,DocumentId,DocumentIds,Archive,out _,out var linkProof,snapshot:true,token:token,
                    retainsActiveStages:RetainsActiveStages);
                if (!SameHistoricalLinkProof(originalLinkProof, linkProof)) return false;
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
            }.Concat(HistoricalLinkScopes()).Concat(DocumentIds.SelectMany(id => new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Structure,
                SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate }
                .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Exclusive))
                .Append(SqlPlainPositionRead.FieldScope(Target(id, "kp_archive_marker"), SqlWriteLockMode.Exclusive)))));
        }

        private IEnumerable<SqlWriteScopeRequest> HistoricalLinkScopes()
        {
            if (originalLinkProof is not { } link) yield break;
            if (link.BaseId is long parent)
                foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Structure,
                    SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate })
                    yield return new(new(SqlWriteEntity.Contract, parent, role), SqlWriteLockMode.Shared);
            if (link.AgreementId is long card)
                foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                    yield return new(new(SqlWriteEntity.Agreement, card, role), SqlWriteLockMode.Shared);
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("KP archive requires the executor's terminal receipt proof.");

        private static bool SameNativeState(KpArchiveState expected, KpArchiveState actual) =>
            expected == (actual with { Header = expected.Header }) && expected.Header.SequenceEqual(actual.Header);

        // The digest belongs to the immutable intent. Compare the retained
        // physical parent using the same exact scalar/header equality as the
        // mutated root; never rely only on a serialized representation.
        private static bool SameHistoricalLinkProof(HistoricalLinkProof? expected, HistoricalLinkProof? actual) =>
            expected is null ? actual is null : actual is not null &&
            expected.BaseId == actual.BaseId && expected.AgreementId == actual.AgreementId &&
            StringComparer.Ordinal.Equals(expected.Digest, actual.Digest) &&
            (expected.Parent is null ? actual.Parent is null :
                actual.Parent is not null && SameNativeState(expected.Parent, actual.Parent));

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var before = ReadStates(conn, tx, DocumentId, DocumentIds, Archive, out var beforeRestProof,out var beforeLinkProof,retainsActiveStages:RetainsActiveStages);
            if (!SameHistoricalLinkProof(originalLinkProof, beforeLinkProof)) throw InvalidHistoricalLink("retained-owner-changed");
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
            var after = ReadStates(conn, tx, DocumentId, DocumentIds, Archive, out var afterRestProof,out var afterLinkProof,retainsActiveStages:RetainsActiveStages);
            if (!SameHistoricalLinkProof(beforeLinkProof, afterLinkProof))
                throw new DBConcurrencyException("Изменились исторические связи КП после записи.");
            if (!StringComparer.Ordinal.Equals(beforeRestProof, afterRestProof) ||
                DocumentIds.Any(id => !SameNativeState(WritesMarker(id)?before[id] with { MarkerExists = Archive, Marker = marker }:before[id], after[id])))
                throw new DBConcurrencyException("Состояние КП или этапов изменилось при записи в архиве.");
            return receipt;
        }
    }
}
