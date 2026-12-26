using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // An explicit lifecycle transition of the reviewed estimate, not a cell
    // edit. Both directions use the same transaction, journal and business DML.
    internal sealed class SqlContractLockCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_contract_lock";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;

        internal sealed record Owner(long ObjectId, string Kind, long? AgreementId,
            long? BaseId, long? StageOf, long? CompanyId, string Form, long? TagId);
        internal sealed record Original(Guid Epoch, long ContractId, Owner Identity,
            bool Locked, string? LockedBy, DateTime? LockedAt, string Content);
        private readonly Original original;
        private readonly SqlWriteScopePlan scope;
        private readonly bool desired;
        private readonly string user;
        private readonly DateTime? at;

        private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

        internal static SqlContractLockCommand Create(string nonce, Original original, bool desired,
            Guid operation, Guid session, string user, DateTime confirmationTime)
        {
            ArgumentNullException.ThrowIfNull(original);
            if (!Guid.TryParseExact(nonce, "N", out _) || original.Epoch == Guid.Empty ||
                original.ContractId <= 0 || original.Identity.ObjectId <= 0 ||
                original.Identity.Kind is not ("kp" or "main" or "dop") ||
                original.Locked == desired || desired && original.Identity.Kind == "kp" ||
                original.Content.Length != 64 || desired && (string.IsNullOrEmpty(user) || user.Length > 64))
                throw new SqlWriteDependencyException("Недоступно точное изменение подписи сметы.");
            return new(nonce, original, desired, operation, session, user, confirmationTime);
        }

        private SqlContractLockCommand(string nonce, Original original, bool desired,
            Guid operation, Guid session, string user, DateTime confirmationTime)
        {
            FixtureNonce = nonce;
            this.original = original;
            this.desired = desired;
            this.user = desired ? user : "";
            at = desired ? DateTime.SpecifyKind(confirmationTime, DateTimeKind.Unspecified) : null;
            var id = original.ContractId;
            Intent = new(operation, session, FixtureKind,
                [
                    new(Target(id, "locked"), SqlWriteValue.From(original.Locked), SqlWriteValue.From(desired)),
                    new(Target(id, "locked_by"), SqlWriteValue.From(original.LockedBy), SqlWriteValue.From(this.user)),
                    new(Target(id, "locked_at"), SqlWriteValue.From(original.LockedAt), SqlWriteValue.From(at))
                ],
                [
                    new(Target(id, "signature_owner"), SqlWriteValue.From(SqlActSignatureCommand.Digest(original.Identity))),
                    new(Target(id, "signature_content"), SqlWriteValue.From(original.Content))
                ], protocolEpoch: original.Epoch);
            var requests = new List<SqlWriteScopeRequest>();
            void Add(SqlWriteEntity entity, long owner, SqlWriteScopeRole role, SqlWriteLockMode mode = SqlWriteLockMode.Shared)
                => requests.Add(new(new(entity, owner, role), mode));
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                Add(SqlWriteEntity.Object, original.Identity.ObjectId, role);
            if (original.Identity.AgreementId is long agreement)
                foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                    Add(SqlWriteEntity.Agreement, agreement, role);
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                Add(SqlWriteEntity.Contract, id, role, SqlWriteLockMode.Exclusive);
            Add(SqlWriteEntity.Contract, id, SqlWriteScopeRole.Identity);
            foreach (var parent in new[] { original.Identity.BaseId, original.Identity.StageOf }.OfType<long>().Distinct())
                foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                    Add(SqlWriteEntity.Contract, parent, role);
            if (original.Identity.TagId is long tag)
                Add(SqlWriteEntity.Tag, tag, SqlWriteScopeRole.Identity);
            else if (original.Identity.Form.Length != 0)
                // No exact tag ID exists to fence an absent nonempty key.
                // Known tags already conflict with update/delete on Tag.Identity;
                // unrelated tag creation must not block their signatures.
                requests.Add(new(new(SqlWriteEntity.Tag, 1, SqlWriteScopeRole.CatalogKey, "tags"), SqlWriteLockMode.Shared));
            scope = new(requests.Concat(Intent.Changes.Select(c =>
                SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        }

        // Do not hash the entire SQL graph on every ordinary refresh. Reuse
        // the displayed projection, re-read it before opening the confirmation,
        // and bind native values from that same complete owned Snapshot.
        internal static Task<Original> CaptureReviewedAsync(string cs, string nonce,
            EstimateDocument displayed, DocRow metadata, SqlWriteFeedCursor cursor,
            CancellationToken token = default) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: cursor);
                if (checkpoint.Cursor.IsPartial || !checkpoint.EnabledKinds.Contains(FixtureKind))
                    throw new SqlWriteDependencyException("Подпись сметы не допущена в S-01.");
                var fresh = EstimateReader.LoadSqlAsync(conn, displayed.ContractId, ct, tx,
                    includeDiscount: true, captureNativeSectionOrders: true).GetAwaiter().GetResult();
                var freshMetadata = Workspace.ReadDocumentMetadata(conn, displayed.ContractId, ct, tx);
                var state = Read(conn, tx, displayed.ContractId, checkpoint.Cursor.ProtocolEpoch, ct, includeContent: true);
                if (freshMetadata is null || MetadataOnly(freshMetadata) != MetadataOnly(metadata) ||
                    state.Identity.ObjectId != metadata.ObjectId || state.Identity.Kind != metadata.Kind ||
                    state.Locked != displayed.Locked || ReviewDigest(displayed) != ReviewDigest(fresh))
                    throw new SqlWriteDependencyException("Смета изменилась. Обновите её перед подтверждением.");
                return state;
            }, token);

        private static DocRow MetadataOnly(DocRow row) =>
            row with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };

        // Internal purchase/formatting changes do not sign customer prices.
        private static string ReviewDigest(EstimateDocument d) =>
            SqlActSignatureCommand.Digest(new
            {
                d.ContractId, d.Title, d.KindTitle, d.ObjectName, d.Company, d.Form,
                d.VatRate, d.VatTop, d.Locked, d.LockedBy, d.Systems, d.Positions,
                Rows = d.Rows.Select(r => r with { PurchasePrice = null, CostColor = "" }),
                d.Totals, d.Statistics, d.SmrMode, d.SmrPercent, d.MoneyFromStages,
                d.RoundRows, d.BasisAllowed, d.PrintManualNumbering, d.KpPhase,
                d.AnnexDisplayTitle, d.SupportsFinalDiscount, d.DeclaredMaterial, d.DeclaredTotal
            });

        // A separate empty DS may be removed from its card without changing
        // a retained signed estimate. Reuse the same native signature reader
        // used by sign/unlock, with exact current legal owner and graph proof.
        internal static string ReadRetainedDopSignature(SqlConnection conn, SqlTransaction tx,
            long id, long objectId, long agreementId, long companyId, long mainId, Guid epoch,
            CancellationToken token,bool allowNumberedMain=false) =>
            RetainedDopSignatureDigest(ReadRetainedLegalContent(conn, tx, id, objectId, agreementId, companyId,
                mainId, epoch, locked:true, token, allowNumberedMain), id, objectId, agreementId, companyId, mainId);

        internal static string ReadRetainedDopContent(SqlConnection conn,SqlTransaction tx,long id,long objectId,
            long? agreementId,long? companyId,long mainId,Guid epoch,bool locked,CancellationToken token,
            bool sectionDeletionLegacy=false,bool sectionDeletionNestedStages=false) =>
            RetainedLegalContentDigest(ReadRetainedLegalContent(conn,tx,id,objectId,agreementId,companyId,
                mainId,epoch,locked,token,allowNumberedMain:true,sectionDeletionLegacy:sectionDeletionLegacy,
                sectionDeletionNestedStages:sectionDeletionNestedStages),
                id,objectId,agreementId,companyId,mainId,"dop",locked,sectionDeletionLegacy);

        internal static string ReadRetainedMainContent(SqlConnection conn, SqlTransaction tx,
            long id, long objectId, long agreementId, long companyId, Guid epoch, bool locked,
            CancellationToken token) =>
            RetainedMainContentDigest(ReadRetainedLegalContent(conn, tx, id, objectId, agreementId, companyId,
                null, epoch, locked, token), id, objectId, agreementId, companyId, locked);

        private static Original ReadRetainedLegalContent(SqlConnection conn, SqlTransaction tx,
            long id, long objectId, long? agreementId, long? companyId, long? mainId, Guid epoch, bool locked,
            CancellationToken token,bool allowNumberedMain=false,bool sectionDeletionLegacy=false,bool sectionDeletionNestedStages=false)
        {
            if(sectionDeletionNestedStages && (!sectionDeletionLegacy || mainId is null))
                throw new ArgumentException("Exact read-only retained DS stage group required.");
            var kind=mainId.HasValue?"dop":"main";
            var sql=sectionDeletionNestedStages ? SqlSectionOrderOriginal.RetainedSectionDeletionDopIdentitySql(agreementId is null) :
                mainId.HasValue ? (sectionDeletionLegacy && agreementId is null ? SqlSectionOrderOriginal.RetainedUnmappedDopIdentitySql :
                allowNumberedMain ? SqlSectionOrderOriginal.RetainedDopIdentitySql : SqlSectionOrderOriginal.RetainedSignedDopIdentitySql)
                : SqlSectionOrderOriginal.RetainedMainIdentitySql;
            using (var identity = new SqlCommand(sql, conn, tx))
            {
                identity.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                using var cancellation = SqlReadCancellation.Register(identity, token);
                using var reader = SqlReadCancellation.ExecuteReader(identity, token);
                var actual = SqlSectionIdentity.ReadOwned(reader, id, token);
                if (actual.ProtocolEpoch != epoch || actual.ObjectId != objectId ||
                    actual.AgreementId != agreementId || actual.CompanyId != companyId ||
                    actual.BaseContractId != mainId || actual.StageOf.HasValue ||
                    actual.Locked != locked || actual.Kind != kind || reader.NextResult())
                    throw new SqlWriteDependencyException("Изменился исходный сохраняемый документ договора.");
            }
            return Read(conn, tx, id, epoch, token, includeContent: true, retainReadLocks: true);
        }

        internal static string RetainedDopSignatureDigest(Original state, long id, long objectId,
            long agreementId, long companyId, long mainId) =>
            RetainedLegalContentDigest(state,id,objectId,agreementId,companyId,mainId,"dop",locked:true);

        internal static string RetainedMainContentDigest(Original state,long id,long objectId,
            long agreementId,long companyId,bool locked) =>
            RetainedLegalContentDigest(state,id,objectId,agreementId,companyId,null,"main",locked);

        private static string RetainedLegalContentDigest(Original state,long id,long objectId,long? agreementId,
            long? companyId,long? mainId,string kind,bool locked,bool sectionDeletionLegacy=false)
        {
            var owner = state.Identity;
            if (state.Epoch == Guid.Empty || id <= 0 || objectId <= 0 || agreementId is <=0 || companyId is <=0 || mainId is <=0 ||
                (!sectionDeletionLegacy || kind!="dop" || mainId is null) && (agreementId is null || companyId is null) ||
                state.ContractId != id || owner.ObjectId != objectId || owner.AgreementId != agreementId ||
                owner.CompanyId != companyId || owner.BaseId != mainId || owner.StageOf.HasValue ||
                owner.Kind != kind || state.Locked != locked || locked && (state.LockedAt is null ||
                string.IsNullOrEmpty(state.LockedBy)) || state.Content.Length != 64)
                throw new SqlWriteDependencyException("Не подтверждены реквизиты или подпись сохраняемого документа.");
            return RetainedContentDigest(state);
        }

        // Read-only preservation of a direct physical stage; not a new
        // signature or stage writer. Use the same native content reader and
        // signature evidence as a retained legal MAIN/DS.
        internal static string ReadRetainedStageContent(SqlConnection conn,SqlTransaction tx,long id,
            SqlSectionIdentity parent,bool locked,CancellationToken token,bool computedRest=false,long? nestedDopParent=null)
        {
            if(nestedDopParent is not null && (nestedDopParent<=0 || nestedDopParent==parent.ContractId || parent.Kind!="main"))
                throw new SqlWriteDependencyException("Не подтверждён сохраняемый этап ДС.");
            if(computedRest && locked)throw new SqlWriteDependencyException("Расчётный остаток не является подписываемым документом.");
            var state=Read(conn,tx,id,parent.ProtocolEpoch,token,includeContent:true,retainReadLocks:true,retainedComputedRest:computedRest);
            var owner=state.Identity;
            if(state.Epoch==Guid.Empty || id<=0 || parent.ContractId<=0 ||
                state.ContractId!=id || owner.Kind!="kp" || owner.StageOf!=(nestedDopParent??parent.ContractId) || owner.BaseId is not null ||
                owner.ObjectId!=parent.ObjectId || owner.AgreementId!=parent.AgreementId || owner.CompanyId!=parent.CompanyId ||
                state.Locked!=locked || locked && (state.LockedAt is null || string.IsNullOrEmpty(state.LockedBy)) ||
                state.Content.Length!=64)
                throw new SqlWriteDependencyException("Изменился исходный сохраняемый этап.");
            return RetainedContentDigest(state);
        }

        private static string RetainedContentDigest(Original state)
        {
            var owner=state.Identity;
            // The common Content already hashes all native signed client
            // fields/rows. Include its exact identity and signature fields too,
            // using the same scalar codec (NULL, UTF-16, datetime precision).
            return SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                writer.Write((byte)1);
                writer.Write(state.Epoch.ToByteArray());
                foreach (var value in new object?[] { state.ContractId, owner.ObjectId, owner.Kind,
                    owner.AgreementId, owner.BaseId, owner.StageOf, owner.CompanyId, owner.Form, owner.TagId,
                    state.Locked, state.LockedBy, state.LockedAt, state.Content })
                    SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(value));
            });
        }

        private static Original Read(SqlConnection conn, SqlTransaction tx, long id, Guid epoch,
            CancellationToken token, bool includeContent, bool retainReadLocks = false,bool retainedComputedRest=false)
        {
            if(retainedComputedRest && (!includeContent || !retainReadLocks))throw new ArgumentException("Read-only computed rest content required.");
            // Scoped writes hold the canonical document lifecycle fences.
            // A PK update lock pins the selected header; never acquire a
            // database-wide or legacy revision lock to protect this graph.
            var shared = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(HOLDLOCK)";
            var hint = retainReadLocks ? shared : tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(UPDLOCK,HOLDLOCK)";
            // A retained signed peer is read-only. Keep its exact content
            // ranges shared until commit rather than granting an update lock.
            var contentHold = retainReadLocks && tx.IsolationLevel != IsolationLevel.Snapshot
                ? " WITH(HOLDLOCK,FORCESEEK)" : "";
            using var cmd = new SqlCommand(
                "SELECT c.object_id,c.kind,c.agreement_id,c.base_contract_id,c.stage_of,c.company_id,c.form,t.id," +
                "c.locked,c.locked_by,c.locked_at" +
                (includeContent
                    ? ",c.name,c.number,c.[date],c.ks_site_part,c.annex_number,c.smr_mode,c.vat_rate,c.smr_amount," +
                      "c.smr_percent,c.transport_amount,c.pnr_amount,c.declared_material,c.declared_total,c.discount_percent," +
                      $"c.stage_sum,c.kp_phase,c.m2_mode,o.name,co.name,{SqlSectionOrderOriginal.AgreementVersionHexSql},t.[key],t.rules," +
                      "b.id,b.object_id,b.kind,b.agreement_id,b.number,b.locked,b.stage_rest,b.company_id," +
                      "pdoc.id,pdoc.object_id,pdoc.kind,pdoc.agreement_id,pdoc.number,pdoc.locked,pdoc.stage_rest,pdoc.company_id"
                    : "") +
                " FROM dbo.contracts c" + hint +
                " JOIN dbo.objects o" + shared + " ON o.id=c.object_id" +
                " LEFT JOIN dbo.agreements g" + shared + " ON g.id=c.agreement_id AND g.object_id=c.object_id" +
                " LEFT JOIN dbo.companies co" + shared + " ON co.id=c.company_id" +
                " LEFT JOIN dbo.tags t" + shared + " ON DATALENGTH(c.form)>0 AND t.[key]=c.form" +
                " AND DATALENGTH(t.[key])=DATALENGTH(c.form) AND CONVERT(varbinary(64),t.[key])=CONVERT(varbinary(64),c.form)" +
                (includeContent ? " LEFT JOIN dbo.contracts b" + shared + " ON b.id=c.base_contract_id" +
                    " LEFT JOIN dbo.contracts pdoc" + shared + " ON pdoc.id=c.stage_of" : "") +
                (retainedComputedRest ? " WHERE c.id=@id AND c.stage_rest=1 AND c.locked=0 AND o.archived=0" +
                    " AND NOT EXISTS(SELECT 1 FROM dbo.acts a"+shared+" WHERE a.contract_id=c.id)"
                    : " WHERE c.id=@id AND c.stage_rest=0 AND o.archived=0") +
                " AND (c.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0))" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.meta m" + shared +
                " WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND m.[value] IS NOT NULL)" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml" + shared + " WHERE ml.document_id=c.id AND" +
                " (c.agreement_id IS NULL OR ml.agreement_id<>c.agreement_id));" +
                (includeContent ? $"""
                    SELECT sy.id,sy.parent_id,sy.name,sy.[order],sy.smr_amount,sy.source_num,sy.stage_sys_src
                    FROM dbo.systems sy{contentHold} WHERE sy.contract_id=@id ORDER BY sy.id;
                    SELECT p.id,p.system_id,p.parent_id,p.catalog_item_id,p.num,p.name,p.unit,p.qty,p.price,
                           p.note,p.[order],p.work_price,p.area_manual,p.basis,p.extra_json,p.formulas,p.out_of_kp,p.stage_src
                    FROM dbo.positions p{contentHold} JOIN dbo.systems sy{contentHold} ON sy.id=p.system_id
                    WHERE sy.contract_id=@id ORDER BY p.id;
                    SELECT id,object_id,stage_rest,stage_sum FROM dbo.contracts{contentHold} WHERE stage_of=@id ORDER BY id;
                    """ : ""), conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read() || reader.IsDBNull(1) || reader.IsDBNull(6) || reader.IsDBNull(8))
                throw new SqlWriteDependencyException("Документ или его юридическая карточка недоступны.");
            long? OptionalId(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
            var owner = new Owner(SqlInteger.ReadInt64(reader, 0), reader.GetString(1), OptionalId(2), OptionalId(3),
                OptionalId(4), OptionalId(5), reader.GetString(6), OptionalId(7));
            var locked = reader.GetBoolean(8);
            var by = reader.IsDBNull(9) ? null : reader.GetString(9);
            DateTime? at = reader.IsDBNull(10) ? null : reader.GetDateTime(10);
            if (owner.Kind is not ("kp" or "main" or "dop"))
                throw new SqlWriteDependencyException("Неизвестный вид документа.");
            string content = "";
            if (includeContent)
            {
                // Canonical native scalars, including NULL, exact FLOAT bits
                // and UTF-16. Stream into the existing bounded fingerprint.
                content = SqlWriteFingerprint.ComputeEvidence(writer =>
                {
                    writer.Write((byte)2);
                    WriteRowDigest(writer, 11);
                    if (reader.Read() || !reader.NextResult())
                        throw new InvalidDataException("Неоднозначные реквизиты подписи.");
                    for (int result = 0; result < 3; result++)
                    {
                        writer.Write(result);
                        while (reader.Read())
                        {
                            token.ThrowIfCancellationRequested();
                            writer.Write(true);
                            WriteRowDigest(writer, 0);
                        }
                        writer.Write(false);
                        if (reader.NextResult() != (result < 2))
                            throw new InvalidDataException("Неполный состав сметы для подписи.");
                    }
                });
            }
            else if (reader.Read() || reader.NextResult())
                throw new InvalidDataException("Неоднозначные реквизиты подписи.");
            token.ThrowIfCancellationRequested();
            return new(epoch, id, owner, locked, by, at, content);

            // The outer stream hashes fixed-size row digests, not the entire text payload.
            // Preserve the existing per-row scalar budget without a small whole-estimate limit.
            void WriteRowDigest(BinaryWriter writer, int start) =>
                writer.Write(SqlWriteFingerprint.ComputeEvidenceBytes(w => WriteRow(w, start), out _));

            void WriteRow(BinaryWriter writer, int start)
            {
                writer.Write(reader.FieldCount - start);
                for (int ordinal = start; ordinal < reader.FieldCount; ordinal++)
                {
                    token.ThrowIfCancellationRequested();
                    SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(
                        reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal)));
                }
            }
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Expected exact contract signature intent.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            var before = Read(conn, tx, original.ContractId, original.Epoch, default, includeContent: true);
            if (before != original)
                throw new SqlWriteDependencyException("Смета или подпись изменились после подтверждения.");
            var changed = ApplyContractLocked(conn, tx, original.ContractId, desired, user, at)
                ?? throw new DBConcurrencyException("Состояние подписи изменилось.");
            var expected = before with { Locked = desired, LockedBy = user, LockedAt = at };
            if (changed.Locked != expected.Locked || changed.LockedBy != expected.LockedBy ||
                changed.LockedAt != expected.LockedAt)
                throw new DBConcurrencyException("Подпись или содержание сметы не подтверждены.");
            // Like the KS signature writer, provisionally record the exact
            // requested receipt before the existing terminal native read.
            // If any audit/journal trigger changes the graph, rollback removes
            // both the business mutation and receipt in this transaction.
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,
                Value(before, c.Target.Field), Value(expected, c.Target.Field))));
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            var after = Read(conn, tx, original.ContractId, original.Epoch, default, includeContent: true);
            if (after != expected)
                throw new DBConcurrencyException("Подпись или содержание сметы не подтверждены.");
            return receipt;
        }

        private static SqlWriteValue Value(Original original, string field) => field switch
        {
            "locked" => SqlWriteValue.From(original.Locked),
            "locked_by" => SqlWriteValue.From(original.LockedBy),
            "locked_at" => SqlWriteValue.From(original.LockedAt),
            _ => throw new ArgumentException("Unknown signature field.")
        };

        // The later authoritative card is a separate Snapshot, not the
        // transaction-local receipt. Other content changes do not erase a
        // confirmed signature; only compare its owner and exact three fields.
        internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(
            SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token)
        {
            if (contractId != original.ContractId) return null;
            var actual = Read(conn, tx, contractId, original.Epoch, token, includeContent: false);
            return actual.Identity != original.Identity ? null :
                Intent.Changes.ToDictionary(c => c.Target, c => Value(actual, c.Target.Field));
        }
    }
}
