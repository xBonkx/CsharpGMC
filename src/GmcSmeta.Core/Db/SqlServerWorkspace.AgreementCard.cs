using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    public sealed record AgreementCardSnapshot(ObjectProperties Properties,
        SqlServerKsRequisites.Values Print, AgreementPresentation.Requisites? Agreement,
        string Contractor, IReadOnlyList<ObjectTag> Tags, string Revision)
    {
        public string SignedLegalPdf { get; init; } = "";
        public IReadOnlyList<SqlServerAgreementFiles.SignedFile> SignedLegalFiles { get; init; } = Array.Empty<SqlServerAgreementFiles.SignedFile>();
        public bool LegalEnabled { get; init; }
        public bool RequiresLegalSelection { get; init; }
        public IReadOnlyList<SqlServerAgreements.Values> LegalCards { get; init; } = Array.Empty<SqlServerAgreements.Values>();
        public SqlServerAgreements.Values? SelectedLegal { get; init; }
        public IReadOnlyList<SqlServerAgreements.Company> LegalCompanies { get; init; } = Array.Empty<SqlServerAgreements.Company>();
        public IReadOnlyList<AgreementCardDocument> Documents { get; init; } = Array.Empty<AgreementCardDocument>();
        internal SqlWriteFeedCursor? ScopedCursor { get; init; }
        internal SqlOwnedEmptyAgreementCreate.Original? OwnedLegalCreateBasis { get; init; }
        internal SqlOwnedAgreementSubjectCommand.Original? OwnedSubjectBasis { get; init; }
        internal SqlKsCustomerSignerCommand.Basis? OwnedSigner { get; init; }
        internal SqlAgreementCompanyCommand.Basis? OwnedCompany { get; init; }
        internal SqlOwnedAgreementSubjectCommand.Original? OwnedAddressBasis { get; init; }
        internal SqlServerAgreementFiles.ScopedHistory? ScopedPdfHistory { get; init; }
    }

    public sealed record AgreementCardDocument(DocRow Document, string Contractor)
    {
        public string Name => Document.Kind == "main" ? AgreementPresentation.AnnexTitle(Document) : Document.NavigationName;
        public string Number => Document.Number;
        public string Date => Document.Date;
        public bool CanEdit => !Document.Locked && !Document.IsStage;
        public bool CanEditOwnedApplication => CanEdit && Document is
            { Kind: "main", BaseContractId: null, StageRest: false,
              LegalIdentity: { ActiveCard: true, AgreementId: > 0 } };
    }

    public static AgreementCardSnapshot ReadAgreementCard(string connectionString, int objectId, long? legalId = null)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var revision = SqlServerDatabase.Revision(conn);
            var snapshot = ReadAgreementCardCore(conn, objectId, legalId, revision, null, null, default);
            if (!string.IsNullOrWhiteSpace(revision) && revision == SqlServerDatabase.Revision(conn))
                return snapshot;
        }
        throw new InvalidOperationException("Реквизиты изменились во время чтения. Откройте страницу заново.");
    }

    internal static Task<AgreementCardSnapshot> ReadAgreementCardOwnedSchema32Async(string connectionString,
        string nonce, int objectId, long? requestedLegalId = null, CancellationToken token = default,
        SqlWriteFeedCursor? displayed = null,
        Func<SqlConnection, SqlTransaction, SqlWriteFeedCursor, long>? resolveCreatedId = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            // Creation proof and the card it selects must see the same native rows.
            var legalId = resolveCreatedId?.Invoke(conn, tx, cursor) ?? requestedLegalId;
            var card = ReadAgreementCardCore(conn, objectId, legalId, "", tx, cursor, ct);
            if (legalId is null && card.LegalEnabled && !card.RequiresLegalSelection &&
                card.LegalCards.Count == 0 && card.Documents.Count == 0)
                card = card with { OwnedLegalCreateBasis = SqlOwnedEmptyAgreementCreate.CaptureForCard(conn, tx, objectId, cursor, ct) };
            else if (card.SelectedLegal is not null)
            {
                var fields=SqlOwnedAgreementSubjectCommand.CaptureForCard(conn,tx,card,cursor,ct);
                // Do not probe a signer on common read-only schemas or a shared/linked card.
                var signer=fields.SignerEnabled && fields.Address is { } guard ? SqlKsCustomerSignerCommand.Capture(conn,tx,cursor.ProtocolEpoch,
                    guard.MainId,guard.ObjectId,guard.AgreementId,card.Print,ct).Editable : null;
                card=card with { OwnedCompany=SqlAgreementCompanyCommand.Capture(conn,tx,card,cursor,ct),
                    OwnedSubjectBasis=fields.Subject,OwnedAddressBasis=fields.Address,
                    OwnedSigner=SqlKsCustomerSignerCommand.MatchesCard(signer,fields.Address) ? signer : null };
            }
            return card;
        }, token);

    private static AgreementCardSnapshot ReadAgreementCardCore(SqlConnection conn, int objectId, long? legalId,
        string revision, SqlTransaction? tx, SqlWriteFeedCursor? cursor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var properties = ReadObject(conn, objectId, tx);
        var print = SqlServerKsRequisites.ReadShared(conn, objectId, tx);
        var metadata = Workspace.ReadObjectDocumentMetadata(conn, objectId, tx, token);
        var enabled = SqlServerAgreements.Enabled(conn, tx, token);
        if (tx is not null && !enabled)
            throw new SqlWriteDependencyException("Юридическая схема S-01 недоступна.");
        var cards = enabled ? SqlServerAgreements.ReadEnabled(conn, objectId, tx, token)
            : Array.Empty<SqlServerAgreements.Values>();
        var selected = SelectLegalCard(cards, legalId);
        var requiresLegalSelection = enabled && legalId is null && cards.Count > 1;
        if (selected is not null) print = selected.Print;
        var agreement = enabled ? (selected is { CompanyId: long companyId } ?
            new AgreementPresentation.Requisites(selected.Number, selected.Date, companyId) : null) : AgreementPresentation.Resolve(metadata);
        // Legal picker already needs the full signatory list; its names
        // are the same company names used in the document projection.
        var legalCompanies = enabled ? SqlServerAgreements.Companies(conn, tx, token)
            : Array.Empty<SqlServerAgreements.Company>();
        var companies = enabled
            ? legalCompanies.ToDictionary(c => c.Id, c => c.Name)
            : Companies(conn, token).ToDictionary(c => c.Id, c => c.Name);
        string CompanyName(long? id) => id is long key && companies.TryGetValue(key, out var name) ? name : "";
        var company = CompanyName(agreement?.CompanyId);
        // Legal identity is explicit, never inferred from number/date or
        // the first agreement on the construction object. A new legal
        // card has no annexes yet. Legacy object-wide behavior remains.
        if (enabled && metadata.Any(d => d.LegalIdentity is null))
            throw new SqlWriteDependencyException("Состав юридической карточки не подтверждён.");
        var documents = metadata.Where(d => IsAgreementCardDocument(d, objectId, enabled, selected?.Id))
            .Select(d => new AgreementCardDocument(d, CompanyName(d.CompanyId))).ToArray();
        var tags = ObjectTags(conn, properties.Form, tx);
        var pdfHistory = tx is not null && cursor is not null && selected is not null
            ? SqlServerAgreementFiles.CaptureHistory(conn, tx, objectId, selected.Id, cursor, token) : null;
        var signedFiles = selected is null ? Array.Empty<SqlServerAgreementFiles.SignedFile>()
            : tx is null ? SqlServerAgreementFiles.ReadSigned(conn, objectId, selected.Id)
            : pdfHistory!.Files;
        var signedPdf = signedFiles.FirstOrDefault()?.Path ?? "";
        token.ThrowIfCancellationRequested();
        return new(properties, print, agreement, company, tags, revision)
        {
            Documents = documents, SignedLegalPdf = signedPdf, SignedLegalFiles = signedFiles,
            LegalEnabled = enabled, RequiresLegalSelection = requiresLegalSelection, LegalCards = cards,
            SelectedLegal = selected, LegalCompanies = legalCompanies,
            ScopedCursor = cursor, ScopedPdfHistory = pdfHistory
        };
    }

    public static SqlServerAgreements.Values? SelectLegalCard(IReadOnlyList<SqlServerAgreements.Values> cards, long? legalId)
    {
        if (legalId == 0) return null; // Explicit new card.
        if (legalId is long chosen)
            return cards.SingleOrDefault(c => c.Id == chosen)
                ?? throw new InvalidOperationException("Выбранный договор удалён, архивирован или относится к другому объекту.");
        return cards.Count == 1 ? cards[0] : null;
    }

    private static bool IsAgreementCardDocumentKind(string kind) => kind is "main" or "dop";

    internal static bool IsAgreementCardDocument(DocRow row, int objectId, bool legalEnabled, long? selectedLegalId) =>
        row.ObjectId == objectId && IsAgreementCardDocumentKind(row.Kind) &&
        (!legalEnabled || (selectedLegalId is long legal &&
            row.LegalIdentity is { ActiveCard: true } identity && identity.AgreementId == legal));

    private static HashSet<(long Id, string Kind, int? BaseContractId, int? StageOf)> ReadAgreementDocumentLinks(SqlConnection conn, long objectId, long legalId,
        int expectedCount, SqlTransaction tx)
    {
        using var cmd = new SqlCommand(
            "SELECT TOP (@limit) c.id,c.object_id,c.kind,c.base_contract_id,c.stage_of FROM dbo.agreements a " +
            "JOIN dbo.objects o ON o.id=a.object_id AND o.archived=0 " +
            "LEFT JOIN dbo.contracts c ON c.agreement_id=a.id " +
            "AND c.kind IN (N'main',N'dop') AND (" +
            "(DATALENGTH(CONVERT(nvarchar(max),c.kind))=8 AND CONVERT(varbinary(max),CONVERT(nvarchar(max),c.kind))=CONVERT(varbinary(max),N'main')) OR " +
            "(DATALENGTH(CONVERT(nvarchar(max),c.kind))=6 AND CONVERT(varbinary(max),CONVERT(nvarchar(max),c.kind))=CONVERT(varbinary(max),N'dop'))) " +
            "WHERE a.object_id=@object AND a.id=@legal AND a.archived=0", conn, tx);
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.Parameters.Add("@legal", SqlDbType.BigInt).Value = legalId;
        // Order is immaterial: any extra qualifying row makes the count fail.
        cmd.Parameters.Add("@limit", SqlDbType.BigInt).Value = (long)expectedCount + 1;
        using var reader = cmd.ExecuteReader();
        // An active, empty card has a NULL contract row. Zero rows means
        // the legal card or its active owner no longer matches.
        if (!reader.Read())
            throw new DBConcurrencyException("Договор удалён, архивирован или относится к другому объекту.");
        var links = new HashSet<(long Id, string Kind, int? BaseContractId, int? StageOf)>();
        do
        {
            if (reader.IsDBNull(0)) continue;
            // Do not hide cross-object links from the write proof as we do in
            // the display. They are inconsistent and must fail closed.
            if (reader.IsDBNull(1) || SqlInteger.ReadInt64(reader, 1) != objectId)
                throw new DBConcurrencyException("Документ юридической карточки относится к другому объекту.");
            links.Add((SqlInteger.ReadInt64(reader, 0), reader.GetString(2),
                reader.IsDBNull(3) ? null : SqlInteger.ReadInt32(reader, 3),
                reader.IsDBNull(4) ? null : SqlInteger.ReadInt32(reader, 4)));
        } while (reader.Read());
        return links;
    }

    // One transaction for ordinary card properties and all shared print fields.
    // No contract rows, local KS site parts, acts, or historical files are changed.
    public static long? SaveAgreementCard(string connectionString, int objectId,
        ObjectProperties properties, SqlServerKsRequisites.Values print, string expectedRevision, SqlServerAgreements.Values? legal = null,
        AgreementCardSnapshot? original = null)
    {
        RequirePilotDatabase(connectionString);
        var clean = ValidateObject(properties);
        ValidateSharedPrint(objectId, print);
        if (legal is not null && legal.ObjectId != objectId)
            throw new ArgumentException("Договор относится к другому объекту.");
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        // New legal cards and legacy callers retain the strict revision guard.
        if (original is null || legal?.Id == 0)
            CheckRevision(conn, tx, expectedRevision);
        else if (string.IsNullOrWhiteSpace(expectedRevision) ||
            string.IsNullOrWhiteSpace(SqlServerDatabase.LockRevision(conn, tx)))
            throw new DBConcurrencyException("Отсутствует исходная ревизия карточки.");
        using (var check = new SqlCommand("SELECT archived FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            var archived = check.ExecuteScalar();
            if (archived is null or DBNull || Convert.ToBoolean(archived, CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Карточка удалена или находится в архиве.");
        }
        if (original is not null)
            RequireAgreementCardScope(conn, tx, objectId, expectedRevision, original, clean, legal);
        // Legal-card signatories must not overwrite object-level fallback values.
        var legacyPrintFields = legal is null
            ? "customer_full=@customer_full,cust_org=@cust_org,cust_post=@cust_post,cust_name=@cust_name," +
              "second_role=@second_role,second_org=@second_org,second_post=@second_post,second_name=@second_name," +
              "work_title=@work_title,works_start=@works_start,"
            : "";
        using var update = new SqlCommand(
            "UPDATE dbo.objects SET name=@name,customer=@customer,address=@address,folder=@folder,note=@note,form=@form," +
            legacyPrintFields + "site_full=@site_full WHERE id=@id", conn, tx);
        AddObjectFields(update, clean);
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        void Set(string key, string value) => update.Parameters.Add(key, SqlDbType.NVarChar, -1).Value = value.Trim();
        Set("@site_full", print.SiteFull);
        if (legal is null)
        {
            Set("@customer_full", print.CustomerFull);
            Set("@cust_org", print.CustomerOrganization);
            Set("@cust_post", print.CustomerPosition);
            Set("@cust_name", print.CustomerName);
            Set("@second_role", print.SecondRole);
            Set("@second_org", print.SecondOrganization);
            Set("@second_post", print.SecondPosition);
            Set("@second_name", print.SecondName);
            Set("@work_title", print.WorkTitle);
            Set("@works_start", print.WorksStart);
        }
        if (update.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Карточка больше не существует.");
        long? savedLegalId = legal is null
            ? null : SqlServerAgreements.Save(conn, tx, legal with { Print = print });
        Log(conn, tx, "object", objectId, "ks_requisites", "Обновлены общие реквизиты карточки договора", null, objectId);
        BumpRevision(conn, tx);
        // Verify the exact existing legal scope after all writes, including
        // audit/revision triggers, before publishing a successful save.
        if (original is not null && legal is { Id: > 0 } existing)
        {
            if (savedLegalId != existing.Id)
                throw new DBConcurrencyException("Изменился идентификатор юридической карточки.");
            RequireSameAgreementDocuments(original.Documents, ReadAgreementDocumentLinks(conn, objectId, existing.Id, original.Documents.Count, tx));
        }
        tx.Commit();
        return savedLegalId;
    }

    internal static WorkspaceAuditEvidence LogOwnedAgreementSubject(SqlConnection conn, SqlTransaction tx, long objectId) =>
        Log(conn, tx, "object", objectId, "ks_requisites", "Обновлены общие реквизиты карточки договора",
            null, objectId, captureExact: true) ?? throw new DBConcurrencyException("Не получена запись аудита.");

    public static void ValidateSharedPrint(long objectId, SqlServerKsRequisites.Values print)
    {
        if (print.ObjectId != objectId || !string.IsNullOrEmpty(print.SitePart))
            throw new ArgumentException("Ожидались общие реквизиты именно этой карточки, без части объекта приложения.");
        foreach (var value in new[] { print.CustomerFull, print.SiteFull, print.CustomerOrganization,
            print.CustomerPosition, print.CustomerName, print.SecondRole, print.SecondOrganization,
            print.SecondPosition, print.SecondName, print.WorkTitle, print.WorksStart })
            if (value is null || value.Length > 2000)
                throw new ArgumentException("Реквизиты превышают ограничение 2000 символов.");
        if (print.WorksStart.Trim().Length > 0 && !DateTime.TryParseExact(print.WorksStart.Trim(),
            "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Дата начала работ должна быть в формате дд.мм.гггг.");
    }
}
