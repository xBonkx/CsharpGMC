using System.Data;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Company = GmcSmeta.Core.Db.SqlServerWorkspace.NativeCompany;
using Contract = GmcSmeta.Core.Db.SqlServerWorkspace.NewContractData;

namespace GmcSmeta.Core.Db;

// Empty document in an existing folder. An annex additionally requires the application capability.
internal sealed class SqlEmptyKpCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_empty_kp_create";
    // Leave room for index and key lookup locks without a five-thousand
    // key membership footprint. Includes the newly inserted document.
    internal const int MaxMembers = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal sealed record Member(long Id, long? Order, long? CompanyId);
    internal sealed record Basis(long ObjectId, string Name, string? Form, IReadOnlyList<Member> Members,
        IReadOnlyList<Company> NativeCompanies, SqlWriteFeedCursor Cursor)
    {
        internal SqlExcelCreateCommand.LegalChoice? Agreement { get; init; }
        internal IReadOnlyList<long> LegalMembers { get; init; } = [];
        internal bool CanImportExcel { get; init; }
        internal IReadOnlyList<CompanyInfo> Companies => NativeCompanies.Select(c => c.Display).ToArray();
        internal long? DefaultCompanyId => Members.Where(m => m.CompanyId is not null)
            .MaxBy(m => (m.Order, m.Id))?.CompanyId;
    }

    internal sealed record PublishedResult(long Id, bool Superseded, SqlWriteFeedCursor Cursor,
        Workspace.ScopedObjectNavigation? Navigation = null);

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Basis original;
    private readonly Contract desired;
    private readonly Company? company;
    private readonly decimal vat;

    internal SqlEmptyKpCreateCommand(string nonce, Basis original, Contract input, Guid operation, Guid owner)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || original.Cursor.IsPartial ||
            original.ObjectId is <= 0 or > int.MaxValue || original.Members.Count >= MaxMembers ||
            original.Form is not (null or "") || input.BaseContractId.HasValue ||
            (original.Agreement is null && (input.Kind != "kp" || input.AgreementId.HasValue || !string.IsNullOrEmpty(input.AnnexNumber))))
            throw new SqlWriteDependencyException("Создание доступно только для пустого обычного КП.");

        FixtureNonce = nonce;
        this.original = original with { Members = Array.AsReadOnly(original.Members.ToArray()), LegalMembers = original.LegalMembers.ToArray() };
        desired = SqlServerWorkspace.ValidateContract(input);
        company = desired.CompanyId is long selected
            ? original.NativeCompanies.SingleOrDefault(entry => entry.Display.Id == selected) : null;
        if (desired.CompanyId.HasValue && company is not { VatBits: not null })
            throw new SqlWriteDependencyException("Организация или её ставка НДС не подтверждены.");
        vat = company?.Display.VatRate ?? 22m;
        if (company is not null && !double.IsFinite(company.Vat!.Value))
            throw new SqlWriteDependencyException("Ставка НДС не подтверждена.");

        ValidateAgreement(original, desired, company);

        // Reject malformed UTF-16 instead of letting the digest normalize it
        // differently from the database text we are comparing.
        foreach (var value in new[] { original.Name, desired.Name, desired.Number, desired.Date, company?.Display.Name })
            if (value is not null) _ = StrictUtf8.GetByteCount(value);
        var target = new SqlWriteTarget(SqlWriteEntity.Object, original.ObjectId, original.Agreement is null ? "empty_kp_create" : "empty_annex_create");
        var fingerprint = SqlActSignatureCommand.Digest(new
        {
            ObjectName = original.Name, original.Form, this.original.Members, Selected = company?.Display,
            Vat = company?.VatBits, desired.Name, desired.Number, desired.Date
        });
        if (original.Agreement is { } agreement)
            fingerprint = SqlActSignatureCommand.Digest(new { folder = fingerprint, agreement.Native,
                this.original.LegalMembers, desired.AgreementId, desired.AnnexNumber });
        Intent = new(operation, owner, FixtureKind,
            [new(target, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            [new(new(SqlWriteEntity.Object, original.ObjectId, "empty_kp_original"), SqlWriteValue.From(fingerprint))],
            protocolEpoch: original.Cursor.ProtocolEpoch);
    }

    internal static Task<Basis> CaptureAsync(string connection, string nonce, long objectId, SqlWriteFeedCursor displayed, long? agreementId = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
            var enabled = cursor.IsCompletedContinuationOf(displayed)
                ? SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token) : null;
            if (enabled is null || !enabled.Contains(FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
                throw new SqlWriteDependencyException("Создание пустого КП не допущено в этой сессии.");
            Basis basis;
            try { basis = Read(conn, tx, objectId, cursor, locked: false, token); }
            catch (SqlException error) when (error.Number==8622)
            {
                // Capture only. Never diagnose a failed write, terminal read or reconciliation here.
                throw new SqlEmptyKpFolderIndex.CaptureFailure(conn.DataSource,conn.Database,cursor,error);
            }
            if (basis.Members.Count >= MaxMembers)
                throw new SqlWriteDependencyException("Слишком много документов для независимого создания КП в этом объекте.");
            basis = CaptureAgreement(conn, tx, basis, enabled, agreementId, token);
            return basis with { NativeCompanies = SqlServerWorkspace.ReadNativeCompanies(conn, tx, token),
                CanImportExcel = enabled.Contains(SqlExcelCreateCommand.FixtureKind) };
        }, default);

    internal static Basis Read(SqlConnection conn, SqlTransaction tx, long id, SqlWriteFeedCursor cursor,
        bool locked, CancellationToken token, bool allowTaggedFolder = false)
    {
        // A rev-free membership check must not silently use a table scan to
        // lock a single object. Without a usable object_id seek, fail closed.
        // Do not order in SQL before TOP: an index whose second key is not
        // id could first sort and lock the whole matching range.
        var membershipHint = locked ? " WITH (HOLDLOCK,FORCESEEK) " : " WITH (FORCESEEK) ";
        var objectHint = locked ? " WITH (HOLDLOCK) " : " ";
        using var cmd = new SqlCommand("SELECT name,form FROM dbo.objects" + objectHint + "WHERE id=@id AND archived=0;" +
            "SELECT TOP(@limit) id,[order],company_id FROM dbo.contracts" + membershipHint +
            "WHERE object_id=@id;", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = MaxMembers + 1;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0))
            throw new SqlWriteDependencyException("Объект не найден или архивирован.");
        var name = reader.GetString(0);
        var form = reader.IsDBNull(1) ? null : reader.GetString(1);
        if (!allowTaggedFolder && form is not (null or ""))
            throw new SqlWriteDependencyException("Нужен обычный объект без специальной формы.");
        if (reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Не подтверждён полный состав документов объекта.");
        var members = new List<Member>();
        while (reader.Read())
            members.Add(new(SqlInteger.ReadInt64(reader, 0), reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1),
                reader.IsDBNull(2) ? null : SqlInteger.ReadInt64(reader, 2)));
        if (members.Count > MaxMembers || reader.NextResult())
            throw new SqlWriteDependencyException("Не подтверждён полный состав документов объекта.");
        members.Sort((left, right) => left.Id.CompareTo(right.Id));
        return new(id, name, form, members.AsReadOnly(), [], cursor);
    }

    private void RequireSelectedCompany(SqlConnection conn, SqlTransaction tx) =>
        RequireSelectedCompany(conn, tx, company);

    internal static void RequireSelectedCompany(SqlConnection conn, SqlTransaction tx, Company? company)
    {
        if (company is null) return;
        using var cmd = new SqlCommand("SELECT name,vat_rate FROM dbo.companies WITH (HOLDLOCK) WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = company.Display.Id;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0) || reader.GetString(0) != company.Display.Name ||
            reader.GetValue(1) is not double native || BitConverter.DoubleToInt64Bits(native) != company.VatBits || reader.Read())
            throw new SqlWriteDependencyException("Организация или ставка НДС изменились.");
    }

    internal static bool MatchesMembership(Basis original, Basis actual, Member? added = null) =>
        original.ObjectId == actual.ObjectId && original.Name == actual.Name && original.Form == actual.Form &&
        (added is null || actual.Members.Count == original.Members.Count + 1 &&
            actual.Members.Count(m => m == added) == 1) &&
        original.Members.SequenceEqual(added is null ? actual.Members : actual.Members.Where(m => m.Id != added.Id));

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Expected exact empty KP create intent.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        List<SqlWriteScopeRequest> scopes = [
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)
        ];
        AddAgreementScopes(scopes, desired);
        return new(scopes);
    }

    internal static void ValidateAgreement(Basis original, Contract desired, Company? company)
    {
        if (original.Agreement is { } legal)
        {
            var card = legal.Target;
            if (desired.Kind != "main" || card.Id <= 0 || card.Archived || card.ObjectId != original.ObjectId ||
                desired.AgreementId != card.Id || desired.Number != card.Number || desired.Date != card.Date ||
                desired.CompanyId != card.CompanyId || company is null || legal.Company.Id != company.Display.Id ||
                legal.NativeVat is not double native || BitConverter.DoubleToInt64Bits(native) != company.VatBits ||
                desired.AnnexNumber is not { Length: <= 200 })
                throw new SqlWriteDependencyException("Реквизиты приложения не совпадают с юридическим договором.");
            _ = StrictUtf8.GetByteCount(desired.AnnexNumber);
        }
    }

    internal static Basis CaptureAgreement(SqlConnection conn, SqlTransaction tx, Basis basis,
        IReadOnlySet<string> enabled, long? agreementId, CancellationToken token)
    {
        if (agreementId is long key)
        {
            if (!enabled.Contains(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind) ||
                !SqlExcelCreateCommand.ReviewedLegalShape(conn, tx, token))
                throw new SqlWriteDependencyException("Создание приложения не допущено в этой сессии.");
            basis = basis with
            {
                Agreement = SqlExcelCreateCommand.ReadLegal(conn, tx, basis.ObjectId, key, false, token).SingleOrDefault()
                    ?? throw new SqlWriteDependencyException("Не подтверждён юридический договор."),
                LegalMembers = SqlExcelCreateCommand.ReadLegalMembers(conn, tx, basis.ObjectId, key, false, null, token)
            };
        }
        return basis;
    }

    internal static void AddAgreementScopes(List<SqlWriteScopeRequest> scopes, Contract desired)
    {
        if (desired.AgreementId is long key)
        {
            scopes.Add(new(new(SqlWriteEntity.Agreement, key, SqlWriteScopeRole.State), SqlWriteLockMode.Shared));
            scopes.Add(new(new(SqlWriteEntity.Agreement, key, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
            scopes.Add(new(new(SqlWriteEntity.Agreement, key, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        }
    }

    internal static void RequireAgreement(SqlConnection conn, SqlTransaction tx, Basis original, long? generated)
    {
        if (original.Agreement is not { } legal) return;
        using var capability = new SqlCommand(
            "SELECT 1 FROM dbo.gmc_write_adapters WITH (HOLDLOCK) WHERE protocol_version=2 AND enabled=1 AND kind=@kind", conn, tx);
        capability.Parameters.AddWithValue("@kind", SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind);
        var key = legal.Target.Id;
        if (capability.ExecuteScalar() is not 1 || !SqlExcelCreateCommand.ReviewedLegalShape(conn, tx, default) ||
            !SqlExcelCreateCommand.MatchesLegal(legal, SqlExcelCreateCommand.ReadLegal(conn, tx, original.ObjectId, key, true, default)) ||
            !original.LegalMembers.SequenceEqual(SqlExcelCreateCommand.ReadLegalMembers(conn, tx, original.ObjectId, key, true, generated, default)))
            throw new SqlWriteDependencyException("Изменились договор, состав приложений или допуск записи.");
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default) ||
            !MatchesMembership(original, Read(conn, tx, original.ObjectId, original.Cursor, locked: true, default)))
            throw new SqlWriteDependencyException("Объект или состав его документов изменились.");
        RequireSelectedCompany(conn, tx);
        RequireAgreement(conn, tx, original, null);
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Empty KP creation requires protected post-journal verification.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        var id = original.ObjectId;
        var next = checked((int)((original.Members.Max(m => m.Order) ?? 0L) + 1));
        var created = SqlServerWorkspace.InsertEmptyContract(conn, tx, id, desired, vat, original.Form ?? "", verifiedOrder: next);
        if (created.Id > int.MaxValue || created.Order != next)
            throw new DBConcurrencyException("Не подтверждены ID и порядок нового КП.");
        if (desired.AgreementId is long key)
        {
            if (SqlServerAgreements.AttachNewDocument(conn, tx, created.Id, key, validateNewAnnex: true) != key)
                throw new DBConcurrencyException("Приложение не привязано к выбранному договору.");
            SqlServerAgreements.SetAnnexNumber(conn, tx, created.Id, desired.AnnexNumber);
        }
        var audit = SqlServerWorkspace.LogCreatedEmptyContract(conn, tx, created.Id, id, original.Name, desired, captureExact: true)
            ?? throw new DBConcurrencyException("Не подтверждена запись истории создания КП.");
        var change = intent.Changes.Single();
        var generated = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [created.Id]);
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = generated };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

        SqlServerWorkspace.VerifyCreatedContract(conn, tx, created, id, desired, (double)vat, original.Form ?? "", agreementId: desired.AgreementId);
        RequireAgreement(conn, tx, original, created.Id);
        RequireEmptyAndAudit(conn, tx, created.Id, audit);
        RequireSelectedCompany(conn, tx);
        if (!MatchesMembership(original, Read(conn, tx, id, original.Cursor, locked: true, default),
                new Member(created.Id, created.Order, desired.CompanyId)) ||
            SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), SqlWriteGeneratedIds.PayloadBytes(1), default) is not { } stored ||
            !generated.AsSpan().SequenceEqual(stored))
            throw new SqlWriteDependencyException("Изменились состав объекта или квитанция создания КП.");
        return receipt;
    }

    internal static void RequireEmptyAndAudit(SqlConnection conn, SqlTransaction tx, long id,
        SqlServerWorkspace.WorkspaceAuditEvidence audit,
        string failure = "Созданное КП больше не является пустым обычным КП.")
    {
        // Positions of this document are owned through systems; no system
        // means no position. Refuse changes made by either audit trigger.
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit, CASE WHEN EXISTS(
                SELECT 1 FROM dbo.contracts c WHERE c.id=@id AND c.stage_no IS NULL AND c.stage_sum IS NULL
                    AND c.locked_at IS NULL AND c.declared_material IS NULL AND c.declared_total IS NULL
                    AND c.transport_cost IS NULL AND c.pnr_cost IS NULL AND c.consumables_cost IS NULL
                    AND c.other_cost IS NULL AND c.reserve_cost IS NULL
                    AND DATALENGTH(c.source_file)=0 AND DATALENGTH(c.source_sheet)=0
                    AND DATALENGTH(c.m2_mode)=0 AND DATALENGTH(c.note)=0 AND DATALENGTH(c.ks_site_part)=0
                    AND DATALENGTH(c.locked_by)=0 AND DATALENGTH(c.transport_note)=0
                    AND NOT EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=c.id OR base_contract_id=c.id)
                    AND NOT
            """ + " " + SqlServerWorkspace.KpArchiveExistsForContractSql + """
            ) THEN 1 ELSE 0 END);
            SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
            FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
        cmd.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || !SqlFlag.Read(reader, 0) || reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException(failure);
        SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
    }

    internal Task<PublishedResult> ReadConfirmedAsync(string connection, Guid owner, SqlWriteExecutionResult result)
    {
        var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async<PublishedResult>(connection, FixtureNonce, (conn, tx, token) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, original.Cursor);
            if (!cursor.IsCompletedContinuationOf(original.Cursor))
                throw new SqlWriteDependencyException("Не подтверждён снимок объекта нового КП.");
            var id = DecodeConfirmedId(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), SqlWriteGeneratedIds.PayloadBytes(1), token), ack.GeneratedIdentity);
            var objectId = checked((int)original.ObjectId);
            // Do not reopen an archived, moved, converted or missing document.
            // These are later changes, not grounds for retrying the INSERT.
            if (desired.AgreementId is null && !CanPublish(conn, tx, objectId, id, token)) return new(id, true, cursor);
            var navigation = Workspace.ReadScopedObjectNavigation(conn, tx, objectId, checked((int)id), cursor, token);
            if (desired.AgreementId is long key)
            {
                var doc = navigation.Documents.SingleOrDefault(d => d.Id == id);
                return !navigation.Object.Archived && doc is { Kind: "main", IsStage: false, BaseContractId: null,
                    LegalIdentity: { ActiveCard: true } card } && doc.ObjectId == objectId && card.AgreementId == key &&
                    card.AnnexNumber == desired.AnnexNumber && card.CompanyId == desired.CompanyId &&
                    doc.CompanyId == desired.CompanyId && doc.Name == desired.Name && doc.Number == desired.Number && doc.Date == desired.Date
                    ? new(id, false, cursor, navigation) : new(id, true, cursor);
            }
            // The navigation reader already handles schemas without legal
            // metadata, and retains the native agreement ID when present.
            return navigation.Documents.Single(d => d.Id == id).LegalIdentity?.AgreementId is not null
                ? new(id, true, cursor) : new(id, false, cursor, navigation);
        }, default);
    }

    internal long DecodeConfirmedId(byte[]? stored, byte[]? acknowledged)
    {
        // Journal lookup decodes the base receipt only. Its generated-ID
        // bytes are retrieved independently from the same journal row.
        if (stored is null || acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(stored))
            throw new InvalidDataException("Не подтверждён собственный ID нового КП.");
        var id = SqlWriteGeneratedIds.Decode(stored, Intent, FixtureNonce, 1).Single();
        if (id > int.MaxValue) throw new InvalidDataException("Неверный ID нового КП.");
        return id;
    }

    private static bool CanPublish(SqlConnection conn, SqlTransaction tx, long objectId, long id, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit, CASE WHEN EXISTS(
                SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                WHERE c.id=@id AND c.object_id=@object AND o.archived=0 AND c.kind=N'kp'
                    AND c.stage_of IS NULL AND c.stage_no IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
                    AND DATALENGTH(c.form)=0 AND NOT
            """ + " " + SqlServerWorkspace.KpArchiveExistsInSnapshotSql + ") THEN 1 ELSE 0 END);", conn, tx);
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }
}
