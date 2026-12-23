using System.Data;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Typed S-01 owner for order issue. Files are generated and published before
/// submission; this adapter has no file I/O, no global revision and no own transaction.
/// The write transaction proves local person/company/object/agreement state,
/// inserts the exact access_lists receipt through the existing
/// SqlServerPeopleAccess.ExportRegistration, records the shared journal and
/// verifies the terminal native row before COMMIT.
/// </summary>
internal sealed class SqlOrderIssueCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_order_issue";
    internal const string OrderField = "order_issue";
    internal const string SiteField = "order_site";
    internal const string DocumentField = "order_document";
    internal const string PersonField = "order_person";
    internal const string CompanyField = "order_company";

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal string Folder { get; }
    internal string Payload { get; }
    internal long PersonId { get; }
    internal long CompanyId { get; }
    internal string? RememberSite { get; }

    public sealed record Snapshot(SqlWriteFeedCursor Cursor, long ObjectId, long? DocumentId, AccessSite Site,
        IReadOnlyList<PeoplePerson> People, IReadOnlyList<AccessCompany> Companies,
        IReadOnlyList<AccessHistory> History, string SiteState, string DocumentState,
        IReadOnlyDictionary<long, string> PersonStates, IReadOnlyDictionary<long, string> CompanyStates);

    private readonly long objectId;
    private readonly long? documentId;
    private readonly SqlWriteFeedCursor basisCursor;
    private readonly string siteState, documentState, personState, companyState;
    private readonly SqlServerPeopleAccess.ExportRegistration registration;
    private readonly SqlWriteScopePlan scope;
    private long terminalRegistration;

    private SqlOrderIssueCommand(string nonce, Snapshot basis, long personId, long companyId,
        string folder, string payload, string? rememberSite, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned schema32 nonce required.", nameof(nonce));
        ArgumentNullException.ThrowIfNull(basis);
        if (basis.Cursor.IsPartial) throw new ArgumentException("Complete basis cursor required.", nameof(basis));
        if (basis.ObjectId <= 0 || basis.Site.Id != basis.ObjectId)
            throw new ArgumentException("Object basis required.", nameof(basis));
        if (!basis.PersonStates.TryGetValue(personId, out var selectedPerson) ||
            basis.People.All(p => p.Id != personId))
            throw new SqlWriteDependencyException("Ответственное лицо отсутствует в исходном снимке.");
        if (!basis.CompanyStates.TryGetValue(companyId, out var selectedCompany) ||
            basis.Companies.All(c => c.Id != companyId))
            throw new SqlWriteDependencyException("Организация отсутствует в исходном снимке.");
        if (!string.Equals(basis.SiteState, SqlServerPeopleAccess.OrderSiteDigest(basis.Site), StringComparison.Ordinal) ||
            !string.Equals(selectedPerson, SqlServerPeopleAccess.OrderPersonDigest(
                basis.People.Single(p => p.Id == personId)), StringComparison.Ordinal) ||
            !string.Equals(selectedCompany, SqlServerPeopleAccess.OrderCompanyDigest(
                basis.Companies.Single(c => c.Id == companyId)), StringComparison.Ordinal))
            throw new ArgumentException("Basis digests do not match the displayed snapshot.", nameof(basis));
        if (basis.DocumentId is long id && id <= 0)
            throw new ArgumentException("Invalid document identity.", nameof(basis));
        if (session == Guid.Empty || operation == Guid.Empty)
            throw new ArgumentException("Operation and session identities required.", nameof(operation));
        registration = new SqlServerPeopleAccess.ExportRegistration(basis.ObjectId, "order", folder, payload,
            operation, rememberSite);
        FixtureNonce = nonce;
        objectId = basis.ObjectId;
        documentId = basis.DocumentId;
        basisCursor = basis.Cursor;
        PersonId = personId;
        CompanyId = companyId;
        Folder = folder;
        Payload = payload;
        RememberSite = rememberSite;
        siteState = basis.SiteState;
        documentState = basis.DocumentState;
        personState = selectedPerson;
        companyState = selectedCompany;
        var change = new SqlWriteChange(new SqlWriteTarget(SqlWriteEntity.Object, objectId, OrderField),
            SqlWriteValue.From(null), SqlWriteValue.From(OrderProof(folder, payload)));
        var expectations = new SqlWriteExpectation[]
        {
            new(new(SqlWriteEntity.Object, objectId, SiteField), SqlWriteValue.From(siteState)),
            new(new(SqlWriteEntity.Object, objectId, DocumentField), SqlWriteValue.From(documentState)),
            new(new(SqlWriteEntity.Object, personId, PersonField), SqlWriteValue.From(personState)),
            new(new(SqlWriteEntity.Object, companyId, CompanyField), SqlWriteValue.From(companyState))
        };
        Intent = new SqlWriteIntent(operation, session, FixtureKind, [change], expectations,
            protocolEpoch: basis.Cursor.ProtocolEpoch);
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new SqlWriteScopeKey(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new SqlWriteScopeKey(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new SqlWriteScopeKey(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(change.Target, SqlWriteLockMode.Exclusive)
        };
        requests.AddRange(expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)));
        scope = new SqlWriteScopePlan(requests);
    }

    internal static string OrderProof(string folder, string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder + "\n" + payload)));

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection, string nonce, long objectId,
        long? documentId, SqlWriteFeedCursor displayed, CancellationToken token = default)
    {
        if (objectId <= 0) throw new ArgumentOutOfRangeException(nameof(objectId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var site = SqlServerPeopleAccess.ReadOrderSiteTx(conn, tx, objectId, documentId, lockRows: false, ct);
            var directory = SqlServerPeopleAccess.ReadDirectory(conn, tx, showInactive: false, ct);
            var companies = SqlServerPeopleAccess.ReadOrderCompaniesTx(conn, tx, ct);
            var history = SqlServerPeopleAccess.ReadOrderHistoryTx(conn, tx, objectId, ct);
            var documentState = SqlServerPeopleAccess.ReadOrderDocumentStateTx(conn, tx, objectId, documentId,
                lockRows: false, ct);
            var personStates = directory.People.ToDictionary(p => p.Id, SqlServerPeopleAccess.OrderPersonDigest);
            var companyStates = companies.ToDictionary(c => c.Id, SqlServerPeopleAccess.OrderCompanyDigest);
            return new Snapshot(cursor, objectId, documentId, site, directory.People, companies, history,
                SqlServerPeopleAccess.OrderSiteDigest(site), documentState, personStates, companyStates);
        }, token);
    }

    internal static SqlOrderIssueCommand Create(string nonce, Snapshot basis, long personId, long companyId,
        string folder, string payload, string? rememberSite, Guid operation, Guid session) =>
        new(nonce, basis, personId, companyId, folder, payload, rememberSite, operation, session);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(intent, Intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact order issue intent required.");
    }

    private static string Expected(SqlWriteIntent intent, SqlWriteEntity entity, long id, string field) =>
        intent.Expectations.SingleOrDefault(e => e.Target == new SqlWriteTarget(entity, id, field))?.Expected.Value as string
        ?? throw new ArgumentException("Complete order issue expectations required.", nameof(intent));

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return scope;
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (Expected(intent, SqlWriteEntity.Object, objectId, SiteField) != siteState ||
            Expected(intent, SqlWriteEntity.Object, objectId, DocumentField) != documentState ||
            Expected(intent, SqlWriteEntity.Object, PersonId, PersonField) != personState ||
            Expected(intent, SqlWriteEntity.Object, CompanyId, CompanyField) != companyState)
            throw new ArgumentException("Order issue expectations do not match the command.", nameof(intent));
        foreach (var file in RegisteredFiles())
        {
            if (!File.Exists(file) || !string.Equals(Path.GetExtension(file), ".docx", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Не все Word-файлы приказов созданы; журнал приказов не изменён.");
        }
        if (!Directory.Exists(Folder))
            throw new IOException("Папка приказов отсутствует; запись в историю запрещена.");
        if (SqlServerPeopleAccess.OrderSiteDigest(SqlServerPeopleAccess.ReadOrderSiteTx(conn, tx, objectId, documentId,
                lockRows: true, CancellationToken.None)) != siteState)
            throw new SqlWriteDependencyException("Объект, договор или реквизиты изменились. Откройте окно заново.");
        if (SqlServerPeopleAccess.ReadOrderDocumentStateTx(conn, tx, objectId, documentId, lockRows: true,
                CancellationToken.None) != documentState)
            throw new SqlWriteDependencyException("Документ приказа изменился. Откройте окно заново.");
        if (SqlServerPeopleAccess.ReadOrderPersonStateForUpdate(conn, tx, PersonId, CancellationToken.None) != personState)
            throw new SqlWriteDependencyException("Ответственное лицо изменилось. Откройте окно заново.");
        if (SqlServerPeopleAccess.ReadOrderCompanyStateForUpdate(conn, tx, CompanyId, CancellationToken.None) != companyState)
            throw new SqlWriteDependencyException("Организация изменилась. Откройте окно заново.");
    }

    private IReadOnlyList<string> RegisteredFiles()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(Payload);
        return doc.RootElement.TryGetProperty("Files", out var files) && files.ValueKind == System.Text.Json.JsonValueKind.Array
            ? files.EnumerateArray().Select(f => f.GetString()).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f!).ToArray()
            : [];
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, out _);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        var receipt = ApplyCore(conn, tx, intent, out var id);
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        // The provisional journal insert can run triggers. Verify the exact
        // physical row and generated identity after that insert, before COMMIT.
        registration.RequireRegisteredExport(conn, tx, id);
        var earlier = Interlocked.CompareExchange(ref terminalRegistration, id, 0);
        if (earlier != 0 && earlier != id)
            throw new SqlWriteDependencyException("Физическая запись приказа уже закреплена за этой операцией.");
        return receipt;
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, out long id)
    {
        RequireIntent(intent);
        var (generatedId, _) = registration.Apply(conn, tx);
        id = generatedId;
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent,
            [new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)]);
        // The exact native access_lists row is rechecked after the business
        // INSERT and the shared journal receipt, under held locks, before COMMIT.
        registration.RequireRegisteredExport(conn, tx, id);
        return receipt;
    }

    internal Task<Snapshot> CaptureReadbackAsync(string connection, SqlWriteExecutionResult result,
        CancellationToken token = default)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        return CaptureOwnedSchema32Async(connection, FixtureNonce, objectId, documentId, basisCursor, token);
    }

    internal bool AssessReadback(Snapshot snapshot, SqlWriteExecutionResult result)
    {
        _ = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (!snapshot.Cursor.IsCompletedContinuationOf(basisCursor)) return false;
        if (terminalRegistration <= 0) return false;
        var id = terminalRegistration;
        var matches = snapshot.History.Where(h => h.Id == id).ToArray();
        if (matches.Length != 1) return false;
        var row = matches[0];
        if (row.ObjectId != objectId || row.Kind != "order" || !string.Equals(row.File, Folder, StringComparison.Ordinal) ||
            !string.Equals(row.Data, Payload, StringComparison.Ordinal)) return false;
        var duplicates = snapshot.History.Count(h => string.Equals(h.Data, Payload, StringComparison.Ordinal));
        return duplicates == 1;
    }
}
