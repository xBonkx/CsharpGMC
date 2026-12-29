using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Opt-in properties of a standalone KP or historical unlinked DS.
    // Outgoing legal links and stage mutations remain outside this owner.
    internal sealed class SqlContractHeaderCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_contract_header";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        internal sealed record Owner(long ObjectId, string Number, string Date, long? CompanyId,
            double VatRate, string? Form, string? AnnexNumber, string? NativeNumber = null, string? NativeDate = null, string DocumentKind = "kp")
        {
            internal bool SameNative(Owner other) => this == other &&
                BitConverter.DoubleToInt64Bits(VatRate) == BitConverter.DoubleToInt64Bits(other.VatRate);
        }
        // Transaction-local collateral, not a stale displayed CAS on another
        // user's financial edits. Keep native NULLs, exact FLOAT and datetime2.
        internal sealed record NativeControls(string? SmrMode, string? M2Mode, string? TransportNote, string? KsSitePart,
            SqlWriteValue Discount, SqlWriteValue DeclaredMaterial, SqlWriteValue DeclaredTotal, SqlWriteValue StageSum,
            SqlWriteValue PnrCost, SqlWriteValue ConsumablesCost, SqlWriteValue OtherCost, SqlWriteValue ReserveCost,
            string? KpPhase, string? SourceFile, string? SourceSheet, SqlWriteValue Order, SqlWriteValue CreatedAt,
            SqlWriteValue StageNo, string? LockedBy, SqlWriteValue LockedAt);
        internal sealed record Basis(Guid Epoch, long Id, Owner Identity, ContractPropertiesRow Row,
            NativeControls? Controls = null, IReadOnlyList<NativeCompany>? Companies = null, bool NumberEligible = false,
            ApplicationCard? Card = null, IReadOnlyList<SqlObjectHeaderCommand.TagEvidence>? FormOptions = null, string? Family = null);
        internal sealed record ApplicationCard(long Id, string RowVersion);
        private readonly Basis original;
        private readonly NativeCompany? selectedCompany;
        private sealed record FormFence(SqlObjectHeaderCommand.TagEvidence Before, SqlObjectHeaderCommand.TagEvidence After, string? Family);
        private readonly FormFence? formFence;

        private SqlContractHeaderCommand(string nonce, Basis basis, Guid operation, Guid session,
            IEnumerable<SqlWriteChange> changes, NativeCompany? selected, FormFence? form = null) : this(nonce, basis,
                new SqlWriteIntent(operation, session, FixtureKind, changes,
                    [new(Target(basis.Id, "header_owner"), SqlWriteValue.From(OwnerDigest(basis.Identity))),
                     .. SelectedExpectation(basis.Id, selected),
                     .. (form is null ? [] : new SqlWriteExpectation[] {new(Target(basis.Id, "form_directory"),
                         SqlWriteValue.From(form.Family is null ? SqlActSignatureCommand.Digest(new { form.Before, form.After }) : SqlActSignatureCommand.Digest(form)))}),
                     .. (basis.Card is { } card ? new SqlWriteExpectation[] {new(new(SqlWriteEntity.Agreement, card.Id, "row_version"), SqlWriteValue.From(card.RowVersion))} : [])],
                    protocolEpoch: basis.Epoch), selected, form) { }

        private SqlContractHeaderCommand(string nonce, Basis basis, SqlWriteIntent intent, NativeCompany? selected, FormFence? form)
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || basis.Epoch == Guid.Empty)
                throw new SqlWriteDependencyException("Снимок свойств КП не допущен.");
            FixtureNonce = nonce;
            original = basis with { Companies = null, FormOptions = null };
            selectedCompany = selected;
            formFence = form;
            Intent = intent;
        }

        // Keep the original KP evidence wire shape: adding Kind to that JSON
        // would invalidate the established intent/receipt fingerprint.
        private static string OwnerDigest(Owner owner) => owner.DocumentKind == "kp"
            ? SqlActSignatureCommand.Digest(new
            {
                owner.ObjectId, owner.Number, owner.Date, owner.CompanyId, owner.VatRate,
                owner.Form, owner.AnnexNumber, owner.NativeNumber, owner.NativeDate
            })
            : SqlActSignatureCommand.Digest(owner);

        private static SqlWriteExpectation[] SelectedExpectation(long id, NativeCompany? selected) =>
            selected is null ? [] : [new(Target(id, "company_directory"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { selected.Display.Id, selected.Display.Name, selected.VatBits })))];

        private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

        internal static SqlContractHeaderCommand? Create(string nonce, Basis basis, ContractProperties input,
            Guid operation, Guid session)
        {
            var owner = basis.Identity;
            // Do not normalize compound inputs into an apparently ordinary change.
            var linked = basis.Card is { Id: > 0, RowVersion.Length: 16 } && (owner.DocumentKind is "main" or "dop") &&
                basis.Row.Display.Kind == owner.DocumentKind && basis.Row.Display is { StageOf: null, Locked: false } &&
                (owner.DocumentKind == "dop" ? basis.Family is not null : basis.Row.Display.BaseContractId is null);
            if (linked)
            {
                if (input.Kind != owner.DocumentKind || input.AgreementId != basis.Card!.Id ||
                    input.AnnexNumber != owner.AnnexNumber || input.BaseContractId != basis.Row.Display.BaseContractId ||
                    input.CompanyId != owner.CompanyId || input.VatRate.HasValue ||
                    input.Number != owner.Number || input.Date != owner.Date)
                    throw new SqlWriteDependencyException("Недопустимое изменение связанных реквизитов.");
            }
            else if (basis.Card is not null || owner.DocumentKind is not ("kp" or "dop") || input.Kind != owner.DocumentKind ||
                input.BaseContractId.HasValue || input.AgreementId.HasValue ||
                !string.IsNullOrEmpty(input.AnnexNumber))
                throw new SqlWriteDependencyException("Для этого режима доступны дата, название, организация, НДС и примечание КП.");
            var value = NormalizeContractProperties(basis.Id, linked && input.Kind == "dop"
                ? input with { AgreementId = null } : input);
            var changes = new List<SqlWriteChange>(4);
            NativeCompany? selected = null;
            void Add(string field, string? before, string? after)
            {
                if (!StringComparer.Ordinal.Equals(before, after))
                    changes.Add(new(Target(basis.Id, field), SqlWriteValue.From(before), SqlWriteValue.From(after)));
            }
            Add("name", basis.Row.Name, ResolveOrdinaryContractName(basis.Row.Name, value.Name));
            Add("note", basis.Row.Note, value.Note == basis.Row.Display.Note ? basis.Row.Note : value.Note);
            if (linked && owner.DocumentKind == "dop" && changes.Count != 0)
                throw new SqlWriteDependencyException("В связанном ДС можно изменить только форму.");
            if (linked && value.Form == (owner.Form ?? "")) return changes.Count == 0 ? null : new(nonce, basis, operation, session, changes, selected: null);
            if (value.Form != (owner.Form ?? ""))
            {
                if ((linked ? basis.Family is null : owner.DocumentKind != "kp" || !basis.NumberEligible) || basis.FormOptions is not { } tags ||
                    changes.Count != 0 || !StringComparer.Ordinal.Equals(value.Date, owner.Date.Trim()) ||
                    !StringComparer.Ordinal.Equals(value.Number, owner.Number.Trim()) ||
                    value.CompanyId != owner.CompanyId || value.VatRate.HasValue)
                    throw new SqlWriteDependencyException("Сохраните форму отдельно. Требуется подтверждённый состав документов.");
                SqlObjectHeaderCommand.TagEvidence ExactTag(string key) =>
                    tags.SingleOrDefault(t => StringComparer.Ordinal.Equals(t.Key, key)) ??
                    throw new SqlWriteDependencyException("Выбранной формы нет в снимке справочника.");
                var form = new FormFence(ExactTag(owner.Form ?? ""), ExactTag(value.Form), linked ? basis.Family : null);
                Add("form", owner.Form, value.Form);
                return new(nonce, basis, operation, session, changes, selected: null, form);
            }
            if (owner.DocumentKind == "dop")
            {
                // Historical DS with no parent/legal identity: only company/VAT are owned.
                if (changes.Count != 0 || !StringComparer.Ordinal.Equals(value.Date, owner.Date.Trim()))
                    throw new SqlWriteDependencyException("Для этого ДС доступны только организация и НДС.");
            }
            if (!StringComparer.Ordinal.Equals(value.Number, owner.Number.Trim()))
            {
                if (owner.DocumentKind != "kp" || !basis.NumberEligible)
                    throw new SqlWriteDependencyException("Изменить номер можно только у самостоятельного КП без этапов, ДС и актов.");
                Add("number", owner.NativeNumber, value.Number);
            }
            if (value.CompanyId != owner.CompanyId)
            {
                if (basis.Companies is null)
                    throw new SqlWriteDependencyException("Нет исходного снимка справочника организаций.");
                if (value.CompanyId is long company)
                    selected = basis.Companies.SingleOrDefault(c => c.Display.Id == company) ??
                        throw new SqlWriteDependencyException("Выбранная организация отсутствует в исходном справочнике.");
                changes.Add(new(Target(basis.Id, "company_id"), SqlWriteValue.From(owner.CompanyId),
                    SqlWriteValue.From(value.CompanyId)));
            }
            if (value.CompanyId != owner.CompanyId || value.VatRate.HasValue)
            {
                var nextVat = ResolveContractCompanyVat(owner.CompanyId, value.CompanyId, owner.VatRate,
                    value.VatRate, _ => selected?.Vat);
                if (BitConverter.DoubleToInt64Bits(nextVat) != BitConverter.DoubleToInt64Bits(owner.VatRate))
                {
                    changes.Add(new(Target(basis.Id, "vat_rate"), SqlWriteValue.From(owner.VatRate),
                        SqlWriteValue.From(nextVat)));
                }
            }
            // Match the existing display/normalization without turning an untouched
            // NULL, empty text, or legacy spacing into an explicit change.
            if (!StringComparer.Ordinal.Equals(value.Date, owner.Date.Trim()))
            {
                changes.Add(new(Target(basis.Id, "date"), SqlWriteValue.From(owner.NativeDate),
                    SqlWriteValue.From(value.Date)));
            }
            return changes.Count == 0 ? null : new(nonce, basis, operation, session, changes, selected);
        }

        internal bool IsKpPhaseChange => Intent.Changes is [{ Target.Field: "kp_phase" }];

        internal static SqlContractHeaderCommand? CreateKpPhase(string nonce, Basis basis, string phase,
            Guid operation, Guid session)
        {
            if (phase is null || phase.Length != 0 && !KpWorkflowPhases.ContainsKey(phase))
                throw new ArgumentException("Неизвестный этап подготовки КП.", nameof(phase));
            if (basis.Identity.DocumentKind != "kp" || basis.Row.Display.Kind != "kp" ||
                basis.Row.Display.Locked || basis.Row.Display.StageOf.HasValue ||
                basis.Row.Display.BaseContractId.HasValue || basis.Controls is not { } controls)
                throw new SqlWriteDependencyException("Изменить этап подготовки можно только у самостоятельного неподписанного КП.");
            if ((controls.KpPhase ?? "") == phase) return null;
            return new(nonce, basis, operation, session,
                [new(Target(basis.Id, "kp_phase"), SqlWriteValue.From(controls.KpPhase), SqlWriteValue.From(phase))],
                selected: null);
        }

        internal static bool MatchesNativeControls(NativeControls? before, NativeControls? after, SqlWriteIntent intent)
        {
            if (intent.Changes is not [{ Target.Field: "kp_phase" } phase]) return after == before;
            return before is not null && after == (before with { KpPhase = (string?)phase.Desired.Value });
        }

        internal SqlContractHeaderCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation) =>
            new(FixtureNonce, original, SqlWriteUndoStep.FromConfirmed(session, Intent, result)
                .CreateInverse(operation, FixtureKind), selectedCompany, formFence);

        internal static Basis ReadInSnapshot(SqlConnection conn, SqlTransaction tx, long id, long objectId,
            Guid epoch, CancellationToken token, bool includeCompanies = false, bool includeNumberAdmission = false, long? expectedAgreementId = null)
        {
            var basis = Read(conn, tx, id, objectId, epoch, false, token, expectedAgreementId);
            if (basis.Card is not null)
            {
                if (!includeNumberAdmission || !NumberIndexesPresent(conn, tx, token, linked: true)) return basis;
                var family = ReadFamily(conn, tx, basis, false, token);
                return family is null ? basis : WithForms(basis with { Family = family });
            }
            if (includeCompanies) basis = basis with { Companies = ReadNativeCompanies(conn, tx, token) };
            if (!includeNumberAdmission || !NumberOwnerEligible(basis) ||
                !NumberIndexesPresent(conn, tx, token) || !NumberHasNoIncoming(conn, tx, id, write: false, token))
                return basis;
            return WithForms(basis with { NumberEligible = true });

            Basis WithForms(Basis candidate)
            {
                try
                {
                    var tags = SqlObjectHeaderCommand.ReadTagChoices(conn, tx, token);
                    return tags.Any(tag => StringComparer.Ordinal.Equals(tag.Key, candidate.Identity.Form ?? ""))
                        ? candidate with { FormOptions = tags } : candidate;
                }
                catch (SqlWriteDependencyException) { return candidate; }
            }
        }

        // The selected form is already covered by Owner and the reversible change.
        // Keep every other form native (including NULL) across save, readback and Undo.
        private static string? ReadFamily(SqlConnection conn, SqlTransaction tx, Basis basis, bool write, CancellationToken token) =>
            ReadFamily(conn, tx, basis.Identity.ObjectId, basis.Card!.Id, basis.Id, write, token);

        internal static string? ReadFamily(SqlConnection conn, SqlTransaction tx, long objectId, long agreementId,
            long? selectedForm, bool write, CancellationToken token)
        {
            var hold = write ? ",HOLDLOCK" : "";
            var related = write ? " WITH(HOLDLOCK)" : "";
            using var cmd = new SqlCommand($$"""
                SELECT c.id,c.kind,c.number,c.base_contract_id,c.agreement_id,c.company_id,c.form,
                       c.annex_number,c.vat_rate,c.locked,c.stage_of,c.stage_rest
                FROM dbo.contracts c WITH(FORCESEEK(IX_s1_subject_object_docs(object_id)){{hold}})
                WHERE c.object_id=@object AND c.kind IN (N'main',N'dop') ORDER BY c.id;
                SELECT c.id,a.id,a.signed
                FROM dbo.contracts c WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){{hold}})
                LEFT JOIN dbo.acts a WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{hold}}) ON a.contract_id=c.id
                WHERE c.agreement_id=@agreement ORDER BY c.id,a.id;
                SELECT TOP(1) c.id FROM dbo.contracts c WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){{hold}})
                WHERE c.agreement_id=@agreement AND (
                    EXISTS(SELECT 1 FROM dbo.contracts s WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{hold}})
                           WHERE s.stage_of=c.id)
                    OR EXISTS(SELECT 1 FROM dbo.contracts d WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}})
                              WHERE d.base_contract_id=c.id AND (d.agreement_id IS NULL OR d.agreement_id<>@agreement)))
                UNION ALL SELECT agreement_id FROM dbo.agreement_migration_links{{related}} WHERE agreement_id=@agreement
                UNION ALL SELECT agreement_id FROM dbo.agreement_files{{related}} WHERE agreement_id=@agreement;
                """, conn, tx);
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreementId;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            var docs = new List<SqlServerKsContractScope.Document>();
            var members = new Dictionary<long, object>();
            long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
            string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(r, 0);
                var kind = r.GetString(1);
                var parent = Id(3);
                docs.Add(new(id, objectId, kind, Text(2) ?? "", "", parent, Text(6) ?? "", 0m, ""));
                if (Id(4) != agreementId) continue;
                if (kind is not ("main" or "dop") || r.IsDBNull(9) || Convert.ToBoolean(r.GetValue(9)) ||
                    !r.IsDBNull(10) || r.IsDBNull(11) || Convert.ToBoolean(r.GetValue(11))) return null;
                members.Add(id, new { kind, Number = Text(2), parent, Company = Id(5),
                    Form = id == selectedForm ? null : Text(6), Annex = Text(7), Vat = r.IsDBNull(8) ? null : r.GetValue(8) });
            }
            var mains = docs.Where(d => d.Kind == "main" && members.ContainsKey(d.Id)).Select(d => d.Id).ToHashSet();
            if (selectedForm is long selected && !members.ContainsKey(selected) ||
                members.Count != 0 && mains.Count == 0 ||
                docs.Any(d => members.ContainsKey(d.Id) && d.BaseContractId is long parent &&
                    (d.Kind != "dop" || !mains.Contains(parent)))) return null;
            // Each reporting group must be completely owned by this agreement.
            var covered = new HashSet<long>();
            foreach (var main in mains)
            {
                if (covered.Contains(main)) continue;
                foreach (var doc in SqlServerKsContractScope.ResolveDocuments(main, docs))
                {
                    if (!members.ContainsKey(doc.Id)) return null;
                    covered.Add(doc.Id);
                }
            }
            if (!covered.SetEquals(members.Keys) || !r.NextResult()) return null;
            var seen = new HashSet<long>();
            var acts = new List<long[]>();
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var id = SqlInteger.ReadInt64(r, 0);
                if (!members.ContainsKey(id)) return null;
                seen.Add(id);
                if (Id(1) is not long act) continue;
                if (r.IsDBNull(2) || Convert.ToBoolean(r.GetValue(2))) return null;
                acts.Add([id, act]);
            }
            if (!seen.SetEquals(members.Keys) || !r.NextResult() || r.Read()) return null;
            return SqlActSignatureCommand.Digest(new { members, acts });
        }

        // Reuse the reviewed exact leading keys from the legal fixture. An
        // absent or untrusted index leaves only the previous header fields
        // enabled; no serializable scan across the contracts/acts tables.
        internal static bool NumberIndexesPresent(SqlConnection conn, SqlTransaction tx, CancellationToken token, bool linked = false)
        {
            using var cmd = new SqlCommand("""
                SELECT CASE WHEN NOT EXISTS (
                    SELECT 1 FROM (VALUES
                        (N'contracts',N'IX_s1_subject_member',N'agreement_id'),
                        (N'contracts',N'IX_s1_subject_object_docs',N'object_id'),
                        (N'contracts',N'IX_s1_subject_base',N'base_contract_id'),
                        (N'contracts',N'IX_s1_subject_stage',N'stage_of'),
                        (N'acts',N'IX_s1_subject_acts',N'contract_id')
                    ) AS needed(tbl,idx,col)
                    WHERE (@linked=1 OR needed.col NOT IN (N'object_id',N'agreement_id')) AND NOT EXISTS (
                        SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
                           ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                        JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                        WHERE i.object_id=OBJECT_ID(N'dbo.'+needed.tbl,N'U') AND i.name=needed.idx
                           AND i.type IN (1,2) AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                           AND i.allow_row_locks=1 AND c.name=needed.col
                           AND c.system_type_id=c.user_type_id AND c.system_type_id=TYPE_ID(N'bigint')
                           AND c.is_computed=0)
                ) THEN 1 ELSE 0 END;
                """, conn, tx);
            cmd.Parameters.Add("@linked", SqlDbType.Bit).Value = linked;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
        }

        private static bool NumberOwnerEligible(Basis basis) =>
            basis.Identity.DocumentKind == "kp" && basis.Controls is { StageNo.Value: null };

        private static bool NumberHasNoIncoming(SqlConnection conn, SqlTransaction tx, long id, bool write,
            CancellationToken token)
        {
            var hold = write ? ",HOLDLOCK" : "";
            using var cmd = new SqlCommand($$"""
                SELECT CASE WHEN
                  NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{hold}})
                      WHERE base_contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{hold}})
                      WHERE stage_of=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{hold}})
                      WHERE contract_id=@id)
                  THEN 1 ELSE 0 END;
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
        }

        private static Basis Read(SqlConnection conn, SqlTransaction tx, long id, long objectId,
            Guid epoch, bool write, CancellationToken token, long? expectedAgreementId)
        {
            var hold = write ? " WITH(HOLDLOCK)" : "";
            using var cmd = new SqlCommand(
                "SELECT id FROM dbo.objects" + (write ? " WITH(HOLDLOCK)" : "") +
                " WHERE id=@object AND archived=0;" +
                "SELECT annex_number,number,[date],smr_mode,m2_mode,transport_note,ks_site_part," +
                "discount_percent,declared_material,declared_total,stage_sum,pnr_cost,consumables_cost,other_cost,reserve_cost," +
                "kp_phase,source_file,source_sheet,[order],created_at,stage_no,locked_by,locked_at FROM dbo.contracts" +
                (write ? " WITH(UPDLOCK,HOLDLOCK)" : "") +
                " WHERE id=@id AND object_id=@object AND locked=0 AND stage_rest=0 AND stage_of IS NULL " +
                (expectedAgreementId.HasValue
                    ? "AND ((kind COLLATE Latin1_General_100_BIN2=N'main' AND DATALENGTH(kind)=8 AND base_contract_id IS NULL) " +
                      "OR (kind COLLATE Latin1_General_100_BIN2=N'dop' AND DATALENGTH(kind)=6)) AND stage_no IS NULL AND agreement_id=@agreement "
                    : "AND base_contract_id IS NULL AND kind IN (N'kp', N'dop') AND agreement_id IS NULL AND (annex_number IS NULL OR DATALENGTH(annex_number)=0) ") +
                "AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links" +
                (write ? " WITH(HOLDLOCK)" : "") + " WHERE document_id=@id)" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.meta" + (write ? " WITH(HOLDLOCK)" : "") +
                " WHERE [key]=@archive AND [value] IS NOT NULL);", conn, tx);
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@archive", SqlDbType.NVarChar, 512).Value = KpArchiveKey(id);
            ApplicationCard? card = null;
            if (expectedAgreementId is long agreement)
            {
                if (agreement <= 0) throw new SqlWriteDependencyException("Не выбран юридический договор.");
                cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreement;
                var range = write ? ",HOLDLOCK" : "";
                cmd.CommandText += $$"""
                    SELECT {{SqlSectionOrderOriginal.AgreementVersionHexSql}}
                    FROM dbo.agreements g{{hold}} WHERE g.id=@agreement AND g.object_id=@object AND g.archived=0
                      AND NOT EXISTS (SELECT 1 FROM dbo.contracts member WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){{range}})
                        JOIN dbo.acts a WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{range}}) ON a.contract_id=member.id
                        WHERE member.agreement_id=@agreement AND (a.signed IS NULL OR a.signed<>0));
                    """;
            }
            string? annex, number, date;
            NativeControls controls;
            using (var cancellation = SqlReadCancellation.Register(cmd, token))
            using (var reader = SqlReadCancellation.ExecuteReader(cmd, token))
            {
                if (!reader.Read() || !reader.NextResult() || !reader.Read())
                {
                    // Diagnostic only on failed read admission. The original SQL fence and
                    // all writer/readback checks stay unchanged; do not make a protected
                    // migration/signed agreement look like a stale application.
                    if (!write && expectedAgreementId is long protectedAgreement)
                    {
                        reader.Close();
                        using var why = new SqlCommand("""
                            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.agreement_migration_links m ON m.document_id=c.id AND m.agreement_id=c.agreement_id
                              WHERE c.id=@id AND c.object_id=@object AND c.agreement_id=@agreement) THEN 1 ELSE 0 END,
                              CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.acts a ON a.contract_id=c.id
                              WHERE c.agreement_id=@agreement AND c.object_id=@object AND (a.signed IS NULL OR a.signed<>0)) THEN 1 ELSE 0 END;
                            """, conn, tx);
                        why.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                        why.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                        why.Parameters.Add("@agreement", SqlDbType.BigInt).Value = protectedAgreement;
                        using var whyCancellation = SqlReadCancellation.Register(why, token);
                        using var reason = SqlReadCancellation.ExecuteReader(why, token);
                        if (reason.Read())
                        {
                            var migrated = reason.GetInt32(0) == 1;
                            var signed = reason.GetInt32(1) == 1;
                            if (migrated || signed)
                                throw new SqlWriteDependencyException(migrated && signed
                                    ? "Редактирование реквизитов мигрированного приложения с подписанными КС пока не поддерживается."
                                    : migrated ? "Редактирование реквизитов мигрированного приложения пока не поддерживается."
                                    : "В юридическом договоре есть подписанные КС. Реквизиты защищены от изменения.");
                        }
                    }
                    throw new SqlWriteDependencyException("КП или его юридическая принадлежность изменились.");
                }
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                annex = Text(0);
                number = Text(1);
                date = Text(2);
                SqlWriteValue Scalar(int i) => SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i));
                controls = new(Text(3), Text(4), Text(5), Text(6),
                    Scalar(7), Scalar(8), Scalar(9), Scalar(10), Scalar(11), Scalar(12), Scalar(13), Scalar(14),
                    Text(15), Text(16), Text(17), Scalar(18), Scalar(19), Scalar(20), Text(21), Scalar(22));
                if (reader.Read()) throw new InvalidDataException("Repeated header row.");
                if (expectedAgreementId is long linkedId)
                {
                    if (!reader.NextResult() || !reader.Read() || reader.IsDBNull(0))
                        throw new SqlWriteDependencyException("Договор изменился, архивирован или содержит подписанные КС. Реквизиты приложения не изменены.");
                    card = new(linkedId, reader.GetString(0));
                    if (reader.Read()) throw new InvalidDataException("Repeated legal owner.");
                }
                if (reader.NextResult()) throw new InvalidDataException("Unexpected contract header ownership result.");
            }
            var row = ReadContractPropertiesRow(conn, tx, id, lockForWrite: write);
            if (row.Display.Id != id || row.Display.ObjectId != objectId ||
                (card is null ? row.Display.Kind is not ("kp" or "dop") : row.Display.Kind is not ("main" or "dop")) ||
                row.Display.Locked || row.Display.StageOf.HasValue ||
                (row.Display.BaseContractId.HasValue && (card is null || row.Display.Kind != "dop")))
                throw new SqlWriteDependencyException("Изменился исходный владелец реквизитов КП.");
            return new(epoch, id, new(objectId, row.Display.Number, row.Display.Date,
                row.Display.CompanyId, row.Display.VatRate, row.Form, annex, number, date, row.Display.Kind), row, controls, Card: card);
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Expected exact contract properties intent.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            var scopes = new List<SqlWriteScopeRequest>();
            var guardedOwner = formFence is not null || intent.Changes.Any(c => c.Target.Field == "number");
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
            {
                scopes.Add(new(new(SqlWriteEntity.Object, original.Identity.ObjectId, role), SqlWriteLockMode.Shared));
                scopes.Add(new(new(SqlWriteEntity.Contract, original.Id, role), guardedOwner &&
                    role is SqlWriteScopeRole.Identity or SqlWriteScopeRole.Membership
                        ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared));
            }
            if (original.Card is { } card)
                scopes.Add(new(new(SqlWriteEntity.Agreement, card.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared));
            if (formFence is { } form)
                foreach (var tagId in new[] { form.Before.Id, form.After.Id }.OfType<long>().Distinct())
                    scopes.Add(new(new(SqlWriteEntity.Tag, tagId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
            return new(scopes.Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);

        internal bool MatchesReadback(Basis basis, SqlWriteReceipt receipt) =>
            receipt.OperationId == Intent.OperationId && receipt.ClientSessionId == Intent.ClientSessionId &&
            receipt.RequestFingerprint == Intent.RequestFingerprint &&
            basis.Card == original.Card && basis.Epoch == original.Epoch && basis.Id == original.Id && basis.Identity.SameNative(ProjectOwner(original.Identity, desired: true)) &&
            receipt.Changes.All(c => c.After.Equals(ReadField(basis, c.Target.Field)));

        internal long ObjectId => original.Identity.ObjectId;
        internal long? AgreementId => original.Card?.Id;

        private static SqlWriteValue ReadField(Basis basis, string field) => field switch
        {
            "number" => SqlWriteValue.From(basis.Identity.NativeNumber),
            "date" => SqlWriteValue.From(basis.Identity.NativeDate),
            "form" => SqlWriteValue.From(basis.Identity.Form),
            "name" => SqlWriteValue.From(basis.Row.Name),
            "note" => SqlWriteValue.From(basis.Row.Note),
            "company_id" => SqlWriteValue.From(basis.Identity.CompanyId),
            "vat_rate" => SqlWriteValue.From(basis.Identity.VatRate),
            "kp_phase" => SqlWriteValue.From((basis.Controls ??
                throw new SqlWriteDependencyException("Нет исходного этапа подготовки КП.")).KpPhase),
            _ => throw new ArgumentException("Unexpected contract header field.", nameof(field))
        };

        private Owner ProjectOwner(Owner owner, bool desired)
        {
            foreach (var change in Intent.Changes)
            {
                var value = (desired ? change.Desired : change.Expected).Value;
                owner = change.Target.Field switch
                {
                    "number" => owner with { Number = (string?)value ?? "", NativeNumber = (string?)value },
                    "date" => owner with { Date = (string?)value ?? "", NativeDate = (string?)value },
                    "form" => owner with { Form = (string?)value },
                    "company_id" => owner with { CompanyId = (long?)value },
                    "vat_rate" => owner with { VatRate = (double)value! },
                    _ => owner
                };
            }
            return owner;
        }

        // Prove only the chosen row. The key must support an exact key/range
        // lock, and no coercion of a narrower or differently typed VAT is safe.
        private void RequireSelectedCompany(SqlConnection conn, SqlTransaction tx, Owner desired)
        {
            if (desired.CompanyId is not long id || !Intent.Changes.Any(c => c.Target.Field == "company_id")) return;
            if (selectedCompany is not { } company || id != company.Display.Id)
            {
                // Undo restores the original native pair, not today's directory
                // VAT or label. The original FK target must still exist.
                using var owner = new SqlCommand(
                    "SELECT id FROM dbo.companies WITH (HOLDLOCK) WHERE id=@company", conn, tx);
                owner.Parameters.Add("@company", SqlDbType.BigInt).Value = id;
                if (owner.ExecuteScalar() is null)
                    throw new SqlWriteDependencyException("Исходная организация больше недоступна.");
                return;
            }
            using var cmd = new SqlCommand("""
                IF NOT EXISTS (SELECT 1 FROM sys.columns
                    WHERE object_id=OBJECT_ID(N'dbo.companies') AND name=N'vat_rate'
                    AND system_type_id=62 AND [precision]=53 AND max_length=8)
                OR NOT EXISTS (SELECT 1 FROM sys.indexes i
                    JOIN sys.index_columns ix ON ix.object_id=i.object_id AND ix.index_id=i.index_id
                    JOIN sys.columns c ON c.object_id=ix.object_id AND c.column_id=ix.column_id
                    WHERE i.object_id=OBJECT_ID(N'dbo.companies') AND i.is_unique=1 AND i.is_disabled=0
                    AND i.has_filter=0 AND i.is_hypothetical=0 AND i.type IN (1,2)
                    AND ix.key_ordinal=1 AND c.name=N'id' AND c.system_type_id IN (56,127)
                    AND NOT EXISTS (SELECT 1 FROM sys.index_columns k WHERE k.object_id=i.object_id
                        AND k.index_id=i.index_id AND k.key_ordinal>1))
                    THROW 50000, N'Не подтверждено точное хранение НДС справочника.', 1;
                SELECT name,vat_rate FROM dbo.companies WITH (HOLDLOCK) WHERE id=@company;
                """, conn, tx);
            cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = company.Display.Id;
            using var r = cmd.ExecuteReader();
            if (!r.Read() || (r.IsDBNull(0) ? "" : r.GetString(0)) != company.Display.Name ||
                (r.IsDBNull(1) ? (long?)null : BitConverter.DoubleToInt64Bits(r.GetDouble(1))) != company.VatBits ||
                r.Read())
                throw new SqlWriteDependencyException("Выбранная организация изменилась. Откройте свойства заново.");
        }

        internal bool MatchesFormDirectory(SqlConnection conn, SqlTransaction tx, bool write, CancellationToken token = default) =>
            formFence is not { } form ||
            (form.Family is null || ReadFamily(conn, tx, original, write, token) == form.Family) &&
            SqlObjectHeaderCommand.ReadTag(conn, tx, form.Before.Key, write, token) == form.Before &&
            SqlObjectHeaderCommand.ReadTag(conn, tx, form.After.Key, write, token) == form.After;

        internal static bool SameUnchangedDisplay(ContractInfo before, ContractInfo after)
        {
            static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);
            static long? NullableBits(double? value) => value.HasValue ? Bits(value.Value) : null;
            return (after with { Name = before.Name, Note = before.Note }) == before &&
                Bits(before.VatRate) == Bits(after.VatRate) &&
                Bits(before.SmrPercent) == Bits(after.SmrPercent) &&
                Bits(before.SmrAmount) == Bits(after.SmrAmount) &&
                Bits(before.TransportAmount) == Bits(after.TransportAmount) &&
                Bits(before.PnrAmount) == Bits(after.PnrAmount) &&
                NullableBits(before.TransportCost) == NullableBits(after.TransportCost);
        }

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireExact(intent);
            var before = Read(conn, tx, original.Id, original.Identity.ObjectId, original.Epoch, true, default, AgreementId);
            if (before.Card != original.Card || !before.Identity.SameNative(ProjectOwner(original.Identity, desired: false)))
                throw new SqlWriteDependencyException("Исходные реквизиты КП изменились.");
            foreach (var change in intent.Changes)
            {
                var current = ReadField(before, change.Target.Field);
                if (!current.Equals(change.Expected))
                    throw new SqlWriteConflictException(new(change.Target, change.Expected, current, change.Desired, Isolated: false));
            }
            var guardedOwner = formFence is not null || intent.Changes.Any(c => c.Target.Field == "number");
            if (guardedOwner && original.Card is null && (!NumberOwnerEligible(before) || !NumberIndexesPresent(conn, tx, default) ||
                !NumberHasNoIncoming(conn, tx, original.Id, write: true, default)))
                throw new SqlWriteDependencyException("Не подтверждено самостоятельное КП без связанных этапов, ДС и актов.");
            if (!MatchesFormDirectory(conn, tx, write: true))
                throw new SqlWriteDependencyException("Форма изменилась в справочнике. Откройте свойства заново.");
            var desired = ProjectOwner(before.Identity, desired: true);
            RequireSelectedCompany(conn, tx, desired);
            WriteContractHeaderFields(conn, tx, original.Id,
                intent.Changes.ToDictionary(c => c.Target.Field, c => c.Desired.Value, StringComparer.Ordinal));
            Log(conn, tx, "contract", original.Id, "update",
                IsKpPhaseChange
                    ? $"Подготовка КП: {PhaseTitle((string?)intent.Changes[0].Expected.Value)} → {PhaseTitle((string?)intent.Changes[0].Desired.Value)}"
                    : string.Join("; ", intent.Changes.Select(c =>
                        $"{c.Target.Field}: «{c.Expected.Value ?? ""}» → «{c.Desired.Value ?? ""}»")),
                original.Id, original.Identity.ObjectId);
            // The journal payload is provisional until the exact native readback
            // also sees any effects of the journal's INSERT triggers.
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, ReadField(before, c.Target.Field), c.Desired)));
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            RequireUnchangedSignedHeaderMoney(conn, tx, original.Id, intent.Changes.Select(c => c.Target.Field));
            var after = Read(conn, tx, original.Id, original.Identity.ObjectId, original.Epoch, true, default, AgreementId);
            RequireSelectedCompany(conn, tx, desired);
            if (after.Card != before.Card || !after.Identity.SameNative(desired) || !MatchesNativeControls(before.Controls, after.Controls, intent) ||
                (guardedOwner && original.Card is null && !NumberHasNoIncoming(conn, tx, original.Id, write: true, default)) ||
                !MatchesFormDirectory(conn, tx, write: true) ||
                !SameUnchangedDisplay(before.Row.Display with { Number = desired.Number, Date = desired.Date,
                    CompanyId = desired.CompanyId, VatRate = desired.VatRate, Form = desired.Form ?? "" }, after.Row.Display) ||
                new[] { "name", "note" }.Any(field =>
                !ReadField(after, field).Equals(intent.Changes.SingleOrDefault(c => c.Target.Field == field)?.Desired ??
                    ReadField(before, field))))
                throw new DBConcurrencyException("Проверка реквизитов КП после записи не совпала. Изменения отменены.");
            return receipt;
        }
    }
}
