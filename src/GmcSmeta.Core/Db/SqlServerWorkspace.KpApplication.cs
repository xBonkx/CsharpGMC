using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // One in-place conversion to an explicitly chosen existing card. First-card
    // creation and tag changes are not admitted by this adapter.
    internal sealed class SqlKpApplicationCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_kp_application";
        private static readonly string[] Fields =
            ["kind", "number", "date", "name", "company_id", "vat_rate", "note", "form", "agreement_id", "annex_number"];
        internal sealed record Card(long Id, long ObjectId, string Number, DateTime? Date, long? Company,
            SqlWriteValue CompanyVat, string Version);
        internal sealed record Basis(Guid Epoch, long Id, long ObjectId, Card Selected, IReadOnlyList<SqlWriteValue> Header);
        private sealed record Native(Card Card, SqlWriteValue[] Header, SqlWriteValue[] Collateral, long[] Members,
            (bool Present, string? Text) Ks3);
        private readonly Basis original;
        private readonly ContractProperties value;
        private readonly SqlWriteValue[] expected;

        public string Kind => FixtureKind;
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }

        internal SqlKpApplicationCommand(string nonce, Basis basis, ContractProperties submitted, Guid operation, Guid owner)
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || basis.Epoch == Guid.Empty || basis.Id <= 0 ||
                basis.ObjectId <= 0 || basis.Selected is not { Id: > 0 } selected ||
                selected.ObjectId != basis.ObjectId || basis.Header.Count != Fields.Length ||
                basis.Header[0].Value is not "kp" || basis.Header[8].Value is not null ||
                basis.Header[9].Value is not (null or "") ||
                submitted.Kind != "main" || submitted.BaseContractId.HasValue || submitted.AgreementId != selected.Id ||
                submitted.AnnexNumber is not { Length: <= 200 } || submitted.Form != (basis.Header[7].Value as string ?? ""))
                throw new SqlWriteDependencyException("Требуется обычное КП и выбранный действующий юридический договор этого объекта.");

            value = NormalizeContractProperties(basis.Id, submitted);
            if (!StringComparer.Ordinal.Equals(value.Number, selected.Number) ||
                SqlServerAgreements.Date(value.Date) != selected.Date ||
                value.CompanyId != selected.Company)
                throw new SqlWriteDependencyException("Реквизиты приложения не совпадают с выбранным юридическим договором.");

            FixtureNonce = nonce;
            original = basis with { Header = Array.AsReadOnly(basis.Header.ToArray()) };
            expected = Project(original, value);
            var changes = Fields.Select((f, index) => new SqlWriteChange(Target(f), original.Header[index], expected[index]))
                .Where(c => !c.Expected.Equals(c.Desired));
            var proof = Fields.Select((f, index) => new SqlWriteExpectation(Target(f), original.Header[index])).Append(
                new(new(SqlWriteEntity.Agreement, selected.Id, "application_owner"), SqlWriteValue.From(
                    SqlActSignatureCommand.Digest(new { selected.Id, selected.ObjectId, selected.Number,
                        selected.Date, selected.Company, selected.Version,
                        VatBits = selected.CompanyVat.Value is double vat ? (long?)BitConverter.DoubleToInt64Bits(vat) : null }))));
            Intent = new(operation, owner, FixtureKind, changes, proof, protocolEpoch: basis.Epoch);
        }

        // Match the existing display-based UPDATE, without replacing an
        // untouched native NULL by the empty display text in the receipt.
        private static SqlWriteValue[] Project(Basis basis, ContractProperties value)
        {
            var raw = basis.Header;
            var projected = raw.ToArray();
            void PutText(int i, string text)
            {
                if (!StringComparer.Ordinal.Equals(raw[i].Value as string ?? "", text))
                    projected[i] = SqlWriteValue.From(text);
            }
            PutText(0, "main");
            PutText(1, value.Number);
            PutText(2, value.Date);
            PutText(3, value.Name);
            projected[4] = SqlWriteValue.From(value.CompanyId);
            var vat = ResolveContractCompanyVat((long?)raw[4].Value, value.CompanyId, (double)raw[5].Value!,
                value.VatRate, _ => (double?)basis.Selected.CompanyVat.Value);
            // The legacy comparator deliberately treats +/-0 as unchanged.
            if (!(raw[5].Value is double oldVat && oldVat.Equals(vat))) projected[5] = SqlWriteValue.From(vat);
            PutText(6, value.Note);
            projected[8] = SqlWriteValue.From(value.AgreementId);
            PutText(9, value.AnnexNumber!.Trim());
            return projected;
        }

        private SqlWriteTarget Target(string field) => new(SqlWriteEntity.Contract, original.Id, field);

        private void RequireExact(SqlWriteIntent intent)
        {
            if (!StringComparer.Ordinal.Equals(intent.RequestFingerprint, Intent.RequestFingerprint))
                throw new ArgumentException("Ожидалась точная операция оформления КП.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            return new(new[] {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Agreement, original.Selected.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract, original.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract, original.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract, original.Id, SqlWriteScopeRole.Structure), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Contract, original.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)
            }.Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Оформление требует конечной сверки после журнала.");

        // Bounds the key-range locks that fence concurrent children, acts and
        // changes to the chosen agreement. Do not silently use a table scan.
        internal static bool ReviewedIndexes(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        {
            using var cmd = new SqlCommand("""
                SELECT CASE WHEN NOT EXISTS (
                    SELECT 1 FROM (VALUES
                        (N'contracts',N'IX_s1_subject_base',N'base_contract_id'),
                        (N'contracts',N'IX_s1_subject_stage',N'stage_of'),
                        (N'acts',N'IX_s1_subject_acts',N'contract_id'),
                        (N'contracts',N'IX_s1_subject_member',N'agreement_id'),
                        (N'agreements',N'IX_s1_subject_agreement_owner',N'object_id')
                    ) needed(tbl,idx,col)
                    WHERE NOT EXISTS (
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
            using var registration = SqlReadCancellation.Register(cmd, token);
            return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
        }

        internal sealed record Form(ContractInfo Info, IReadOnlyList<CompanyInfo> Companies,
            IReadOnlyList<SqlServerAgreements.Values> Cards, IReadOnlyDictionary<long, Basis> BasisByCard);

        internal static Form CaptureFormInSnapshot(SqlConnection conn, SqlTransaction tx, Guid epoch,
            DocRow displayed, CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            if (!ReviewedIndexes(conn, tx, token) ||
                Workspace.ReadDocumentMetadata(conn, displayed.Id, token, tx) is not
                    { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null,
                      Locked: false, LegalIdentity: { AgreementId: null, AnnexNumber: "" } } fresh ||
                HeaderMetadata(fresh) != HeaderMetadata(displayed))
                throw new SqlWriteDependencyException("Изменились исходное КП или допуск оформления.");

            using var cmd = new SqlCommand("""
                SELECT c.kind,c.number,c.[date],c.name,c.company_id,c.vat_rate,c.note,c.form,c.agreement_id,c.annex_number
                FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id AND o.archived=0
                WHERE c.id=@id AND c.object_id=@object AND c.stage_no IS NULL
                  AND (c.note IS NULL OR DATALENGTH(c.note)<=262144);
                SELECT TOP(101) a.id,a.number,a.agreement_date,a.company_id,co.vat_rate,a.row_version,co.id
                FROM dbo.agreements a WITH(FORCESEEK(IX_s1_subject_agreement_owner(object_id)))
                LEFT JOIN dbo.companies co ON co.id=a.company_id
                WHERE a.object_id=@object AND a.archived=0 ORDER BY a.id;
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = (long)displayed.Id;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = (long)displayed.ObjectId;
            var basis = new Dictionary<long, Basis>();
            using (var registration = SqlReadCancellation.Register(cmd, token))
            using (var reader = SqlReadCancellation.ExecuteReader(cmd, token))
            {
                if (!reader.Read() || reader.FieldCount != Fields.Length)
                    throw new SqlWriteDependencyException("Не подтверждён заголовок КП.");
                var header = Array.AsReadOnly(Enumerable.Range(0, Fields.Length)
                    .Select(i => SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i))).ToArray());
                if (header[0].Value is not "kp" || header[8].Value is not null || header[9].Value is not (null or "") ||
                    reader.Read() || !reader.NextResult())
                    throw new SqlWriteDependencyException("Изменилась принадлежность КП.");
                while (reader.Read())
                {
                    if (basis.Count == 100 || !reader.IsDBNull(3) && reader.IsDBNull(6))
                        throw new SqlWriteDependencyException("Не удалось подтвердить полный список юридических договоров.");
                    var id = reader.GetInt64(0);
                    var card = ReadCard(reader, start: 1, id, displayed.ObjectId);
                    basis.Add(id, new(epoch, displayed.Id, displayed.ObjectId, card, header));
                }
                if (reader.NextResult()) throw new DBConcurrencyException("Неоднозначный список юридических договоров.");
            }
            if (basis.Count == 0)
                throw new SqlWriteDependencyException("Нет действующего юридического договора. Создание первой карточки через эту команду S-01 ещё не подключено.");
            var cards = SqlServerAgreements.ReadEnabled(conn, displayed.ObjectId, tx, token);
            if (!cards.Select(c => c.Id).SequenceEqual(basis.Keys))
                throw new SqlWriteDependencyException("Не подтверждён полный список юридических договоров.");
            var info = ReadContractPropertiesRow(conn, tx, displayed.Id).Display;
            var companies = ReadNativeCompanies(conn, tx, token).Select(c => c.Display).ToArray();
            return new(info, companies, cards, basis);
        }

        private static Card ReadCard(System.Data.Common.DbDataReader reader, int start, long agreement, long objectId) =>
            new(agreement, objectId, reader.GetString(start),
                reader.IsDBNull(start + 1) ? null : reader.GetDateTime(start + 1),
                reader.IsDBNull(start + 2) ? null : reader.GetInt64(start + 2),
                SqlWriteValue.From(reader.IsDBNull(start + 3) ? null : reader.GetValue(start + 3)),
                Convert.ToHexString((byte[])reader.GetValue(start + 4)));

        internal bool MatchesPublished(SqlConnection conn, SqlTransaction tx, SqlWriteExecutionResult result,
            CancellationToken token)
        {
            _ = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            if (!ReviewedIndexes(conn, tx, token)) return false;
            try
            {
                var current = Read(conn, tx, original.Id, original.ObjectId, original.Selected.Id, false, token);
                return current.Card == original.Selected && current.Header.SequenceEqual(expected) &&
                    current.Members.Contains(original.Id);
            }
            catch (SqlWriteDependencyException) { return false; }
        }

        private static Native Read(SqlConnection conn, SqlTransaction tx, long id, long objectId, long agreement,
            bool write, CancellationToken token = default, WorkspaceAuditEvidence? audit = null)
        {
            var hold = write ? " WITH(HOLDLOCK)" : "";
            var lockRow = write ? " WITH(UPDLOCK,HOLDLOCK)" : "";
            var range = write ? ",HOLDLOCK" : "";
            using var cmd = new SqlCommand($$"""
                SELECT c.kind,c.number,c.[date],c.name,c.company_id,c.vat_rate,c.note,c.form,c.agreement_id,c.annex_number,
                       c.smr_mode,c.smr_percent,c.smr_amount,c.transport_amount,c.pnr_amount,c.transport_cost,
                       c.transport_note,c.ks_site_part,c.discount_percent,c.declared_material,c.declared_total,
                       c.stage_sum,c.pnr_cost,c.consumables_cost,c.other_cost,c.reserve_cost,
                       c.kp_phase,c.m2_mode,c.source_file,c.source_sheet,c.[order],c.created_at,c.locked_by,c.locked_at,
                       a.number,a.agreement_date,a.company_id,co.vat_rate,a.row_version
                FROM dbo.contracts c{{lockRow}}
                JOIN dbo.objects o{{hold}} ON o.id=c.object_id AND o.archived=0
                JOIN dbo.agreements a{{hold}} ON a.id=@agreement AND a.object_id=o.id AND a.archived=0
                LEFT JOIN dbo.companies co{{hold}} ON co.id=a.company_id
                WHERE c.id=@id AND c.object_id=@object AND (a.company_id IS NULL OR co.id IS NOT NULL)
                  AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.base_contract_id IS NULL
                  AND c.stage_rest=0 AND c.locked=0
                  AND (c.note IS NULL OR DATALENGTH(c.note)<=262144)
                  AND (c.transport_note IS NULL OR DATALENGTH(c.transport_note)<=262144)
                  AND NOT EXISTS(SELECT 1 FROM dbo.meta{{hold}} WHERE [key]=@archive AND [value] IS NOT NULL)
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links{{hold}} WHERE document_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_base(base_contract_id)){{range}}) WHERE base_contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_stage(stage_of)){{range}}) WHERE stage_of=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts WITH(FORCESEEK(IX_s1_subject_acts(contract_id)){{range}}) WHERE contract_id=@id);
                SELECT TOP(1001) id,object_id FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_member(agreement_id)){{range}})
                  WHERE agreement_id=@agreement ORDER BY id;
                SELECT TOP(101) id FROM dbo.agreements WITH(FORCESEEK(IX_s1_subject_agreement_owner(object_id)){{range}})
                  WHERE object_id=@object AND archived=0 ORDER BY id;
                SELECT DATALENGTH([value]),CASE WHEN DATALENGTH([value])<=65536 THEN [value] END
                    FROM dbo.meta{{hold}} WHERE [key]=@ks3;
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreement;
            cmd.Parameters.Add("@archive", SqlDbType.NVarChar, 512).Value = KpArchiveKey(id);
            cmd.Parameters.Add("@ks3", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.Key(agreement);
            if (audit is not null)
            {
                cmd.CommandText += """
                    SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                    FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                    """;
                cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
                cmd.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
            }
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            static SqlWriteDependencyException Refused() => new(
                "Не подтверждены исходное КП, действующий юридический договор или отсутствие дочерних документов и КС.");
            if (!reader.Read() || reader.FieldCount != 39) throw Refused();
            var header = new SqlWriteValue[Fields.Length];
            var collateral = new SqlWriteValue[24];
            SqlWriteValue At(int i) => SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i));
            for (var i = 0; i < header.Length; i++) header[i] = At(i);
            for (var i = 0; i < collateral.Length; i++) collateral[i] = At(header.Length + i);
            var card = ReadCard(reader, start: 34, agreement, objectId);
            if (reader.Read() || !reader.NextResult()) throw Refused();
            var members = new List<long>();
            while (reader.Read())
            {
                if (SqlInteger.ReadInt64(reader, 1) != objectId || members.Count == 1000) throw Refused();
                members.Add(SqlInteger.ReadInt64(reader, 0));
            }
            if (!reader.NextResult()) throw Refused();
            var cards = 0;
            while (reader.Read()) if (++cards > 100) throw Refused();
            if (!reader.NextResult()) throw Refused();
            (bool Present, string? Text) ks3 = (false, null);
            if (reader.Read())
            {
                if (!reader.IsDBNull(0) && SqlInteger.ReadInt64(reader, 0) > 65536) throw Refused();
                ks3 = (true, reader.IsDBNull(1) ? null : reader.GetString(1));
                if (SqlServerKsExplicitGroups.ParseLedger(ks3.Text).Groups.Length != 0 || reader.Read())
                    throw Refused();
            }
            if (audit is not null)
            {
                if (!reader.NextResult()) throw Refused();
                RequireExactWorkspaceAudit(reader, audit);
            }
            else if (reader.NextResult()) throw Refused();
            return new(card, header, collateral, members.ToArray(), ks3);
        }

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            if (!ReviewedIndexes(conn, tx, default))
                throw new SqlWriteDependencyException("Не подтверждены адресные индексы оформления.");
            var before = Read(conn, tx, original.Id, original.ObjectId, original.Selected.Id, true);
            if (before.Card != original.Selected || !before.Header.SequenceEqual(original.Header) ||
                before.Members.Length >= 1000 || before.Members.Contains(original.Id))
                throw new SqlWriteDependencyException("Реквизиты КП или выбранного юридического договора изменились.");
            if (!ApplyContractProperties(conn, tx, original.Id, value, original: null, out var audit, captureAudit: true) ||
                audit is null)
                throw new DBConcurrencyException("Не подтверждено оформление ожидаемого КП.");

            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            var terminal = Read(conn, tx, original.Id, original.ObjectId, original.Selected.Id, true, audit: audit);
            if (terminal.Card != before.Card || terminal.Ks3 != before.Ks3 || !terminal.Header.SequenceEqual(expected) ||
                !terminal.Collateral.SequenceEqual(before.Collateral) ||
                !terminal.Members.SequenceEqual(before.Members.Append(original.Id).Order()))
                throw new DBConcurrencyException("Итоговые реквизиты или точная принадлежность приложения не подтверждены.");
            return receipt;
        }
    }
}
