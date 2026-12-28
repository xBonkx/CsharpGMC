using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One protected native list issue, not an order or a standalone export.
/// The immutable plan is also the input to the existing XLSX exporter. The
/// publisher acquires the file lease after a successful CreateNew and retains
/// it through submission/unknown-COMMIT recovery. There is deliberately no Undo.
/// </summary>
internal sealed class SqlAccessListIssueCommand : ISqlWriteAdapter, IDisposable
{
    internal const string FixtureKind = "fixture32_list_issue";
    internal const string ListField = "list_issue", OwnerField = "list_owner", PeopleField = "list_people",
        CarsField = "list_cars", CompanyField = "list_company";
    internal const int MaxSelected = (SqlWriteScopeLocks.MaxDomainRequests - 5) / 2;
    private const int MaxPayloadUtf16Bytes = 4 * 1024 * 1024;
    private static readonly int IdBytes = SqlWriteGeneratedIds.PayloadBytes(1);
    internal static readonly int GeneratedBytes = IdBytes + 32;

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal string FilePath => file.Proof.Path;
    internal string Payload => plan.Payload;
    internal Plan Prepared => plan;

    internal sealed record Snapshot(SqlWriteFeedCursor Cursor, AccessSite Site,
        IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars,
        IReadOnlyList<AccessCompany> Companies, bool ListIssueReady);

    internal sealed record PersonWitness(AccessPerson Person, bool Active)
    {
        internal static PersonWitness From(PeoplePerson p) => new(new(p.Id, p.Fio, p.Post, p.Birth), p.Active);
        internal string Digest => SqlServerPeopleAccess.OrderStateDigest("list-person", I(Person.Id), Person.Fio,
            Person.Post, Person.Birth, Active ? "1" : "0");
    }

    internal sealed record CarWitness(AccessCar Car, bool Active)
    {
        internal static CarWitness From(PeopleCar c) => new(new(c.Id, c.Model, c.Plate), c.Active);
        internal string Digest => SqlServerPeopleAccess.OrderStateDigest("list-car", I(Car.Id), Car.Model,
            Car.Plate, Active ? "1" : "0");
    }

    // No mutable UI selection or live directory reference is retained. The
    // output and stored JSON use exactly the same ordered AccessSnapshot.
    internal sealed class Plan
    {
        internal SqlWriteFeedCursor Cursor { get; }
        internal AccessSite Site { get; }
        internal AccessCompany? Company { get; }
        internal AccessSnapshot Document { get; }
        internal IReadOnlyList<PersonWitness> People { get; }
        internal IReadOnlyList<CarWitness> Cars { get; }
        internal string Payload { get; }
        internal string OwnerDigest { get; }
        internal string? CompanyDigest { get; }
        internal string PeopleDigest { get; }
        internal string CarsDigest { get; }

        internal Plan(Snapshot basis, IReadOnlyList<long> personIds, IReadOnlyList<long> carIds,
            long? companyId, string intro, Guid operation)
        {
            ArgumentNullException.ThrowIfNull(basis);
            ArgumentNullException.ThrowIfNull(personIds);
            ArgumentNullException.ThrowIfNull(carIds);
            ArgumentNullException.ThrowIfNull(intro);
            if (!basis.ListIssueReady || basis.Cursor.IsPartial || basis.Site.Id <= 0 ||
                basis.Site.LegalAgreementRequired || basis.Site.AgreementId is not null || basis.Site.AgreementCompanyId is not null)
                throw new SqlWriteDependencyException("Нет подтверждённого допуска к выдаче списка выбранного объекта.");
            if (operation == Guid.Empty || personIds.Count == 0 || personIds.Count > MaxSelected ||
                carIds.Count > MaxSelected - personIds.Count || personIds.Any(id => id <= 0) || carIds.Any(id => id <= 0) ||
                personIds.Distinct().Count() != personIds.Count || carIds.Distinct().Count() != carIds.Count || companyId is <= 0)
                throw new ArgumentException("Выберите точный непустой состав одного списка в пределах атомарного допуска.");
            Cursor = basis.Cursor;
            Site = basis.Site;
            var people = basis.People.ToDictionary(p => p.Id, PersonWitness.From);
            var cars = basis.Cars.ToDictionary(c => c.Id, CarWitness.From);
            People = Array.AsReadOnly(personIds.Select(id => people.TryGetValue(id, out var item) ? item :
                throw new SqlWriteDependencyException("Сотрудник отсутствует в отображённом снимке.")).ToArray());
            Cars = Array.AsReadOnly(carIds.Select(id => cars.TryGetValue(id, out var item) ? item :
                throw new SqlWriteDependencyException("Автомобиль отсутствует в отображённом снимке.")).ToArray());
            if (companyId is long selectedCompany)
                Company = basis.Companies.SingleOrDefault(c => c.Id == selectedCompany) ??
                    throw new SqlWriteDependencyException("Организация отсутствует в отображённом снимке.");
            var letterhead = AccessListLetterhead.ForCompany(Company);
            Document = new(Array.AsReadOnly(People.Select(p => p.Person).ToArray()),
                Array.AsReadOnly(Cars.Select(c => c.Car).ToArray()), intro, letterhead.Requisites,
                Company?.Id, Company?.Name ?? "", letterhead.Signer, operation);
            // Reject malformed UTF-16 rather than losing a native label through JSON
            // or hashing replacement characters. Preserve all valid whitespace verbatim.
            var strictUtf8 = new UTF8Encoding(false, true);
            foreach (var value in People.SelectMany(p => new[] { p.Person.Fio, p.Person.Post, p.Person.Birth })
                .Concat(Cars.SelectMany(c => new[] { c.Car.Model, c.Car.Plate }))
                .Concat(new[]{ Site.Name, Site.Address, Site.SiteFull, Site.WorkTitle, Site.Folder, Site.Customer,
                    Site.ContractNumber, Site.ContractDate, intro, letterhead.Requisites, letterhead.Signer, Company?.Name ?? "",
                    Company?.Address ?? "", Company?.InnKpp ?? "", Company?.SignerPost ?? "", Company?.SignerName ?? "" }))
                _ = strictUtf8.GetByteCount(value);
            Payload = JsonSerializer.Serialize(Document);
            if (Payload.Length > MaxPayloadUtf16Bytes / sizeof(char))
                throw new ArgumentException("Снимок списка слишком велик для существующего просмотра истории.");
            OwnerDigest = SqlServerPeopleAccess.OrderSiteDigest(Site);
            CompanyDigest = Company is null ? null : SqlServerPeopleAccess.OrderCompanyDigest(Company);
            // Durable Person addresses are deliberately reserved for the exact
            // soft-toggle adapter. Retain the complete ordered witness digest
            // on the owning Object instead of extending protocol v2.
            PeopleDigest = SqlServerPeopleAccess.OrderStateDigest("list-people", People.Select(p => p.Digest).ToArray());
            CarsDigest = SqlServerPeopleAccess.OrderStateDigest("list-cars", Cars.Select(c => c.Digest).ToArray());
        }
    }

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection, string nonce, long objectId,
        bool showInactive, SqlWriteFeedCursor displayed, CancellationToken token = default)
    {
        if (objectId <= 0) throw new ArgumentOutOfRangeException(nameof(objectId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var site = SqlServerPeopleAccess.ReadOrderSiteTx(conn, tx, objectId, null, false, ct, accessList: true);
            var ready = SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind) &&
                SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(FixtureKind) &&
                SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct).Contains(FixtureKind) &&
                SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct);
            if (ready)
            {
                try { _ = SqlServerPeopleAccess.RequireAccessListIssueRange(conn, tx, ct); }
                catch (SqlWriteDependencyException) { ready = false; }
            }
            // The read-only history path stays cheap when the optional writer
            // is not installed; never load the directory just to refuse it.
            if (!ready) return new Snapshot(cursor, site, [], [], [], false);
            var directory = SqlServerPeopleAccess.ReadDirectory(conn, tx, showInactive, ct);
            var companies = SqlServerPeopleAccess.ReadOrderCompaniesTx(conn, tx, ct);
            return new Snapshot(cursor, site, directory.People, directory.Cars, companies, true);
        }, token);
    }

    internal static Plan Prepare(Snapshot basis, IReadOnlyList<long> personIds, IReadOnlyList<long> carIds,
        long? companyId, string intro, Guid operation) => new(basis, personIds, carIds, companyId, intro, operation);

    private readonly Plan plan;
    private readonly AccessListPublishedFile file;
    private readonly string author;
    private readonly SqlServerPeopleAccess.ExportRegistration registration;
    private readonly SqlWriteScopePlan scope;

    private SqlAccessListIssueCommand(string nonce, Plan plan, AccessListPublishedFile published, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || session == Guid.Empty)
            throw new ArgumentException("Exact owned schema32 nonce and session required.");
        ArgumentNullException.ThrowIfNull(plan);
        FixtureNonce = nonce;
        this.plan = plan;
        file = published;
        author = Environment.UserName;
        var strictUtf8 = new UTF8Encoding(false, true);
        _ = strictUtf8.GetByteCount(FilePath);
        _ = strictUtf8.GetByteCount(author);
        registration = new SqlServerPeopleAccess.ExportRegistration(plan.Site.Id, "list", FilePath, plan.Payload,
            plan.Document.OperationId, rememberSite: null);
        var owner = plan.Site.Id;
        var target = new SqlWriteTarget(SqlWriteEntity.Object, owner, ListField);
        var proof = SqlServerPeopleAccess.OrderStateDigest("list-issue", FilePath, I(file.Proof.Length), file.Proof.Sha256,
            plan.Payload, author);
        var changes = new SqlWriteChange[] { new(target, SqlWriteValue.From(null), SqlWriteValue.From(proof)) };
        var expectations = new List<SqlWriteExpectation>
        {
            new(new(SqlWriteEntity.Object, owner, OwnerField), SqlWriteValue.From(plan.OwnerDigest)),
            new(new(SqlWriteEntity.Object, owner, PeopleField), SqlWriteValue.From(plan.PeopleDigest)),
            new(new(SqlWriteEntity.Object, owner, CarsField), SqlWriteValue.From(plan.CarsDigest))
        };
        var locks = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, owner, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, owner, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, owner, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(target, SqlWriteLockMode.Exclusive)
        };
        if (plan.Company is { } company)
        {
            expectations.Add(new(new(SqlWriteEntity.Company, company.Id, CompanyField), SqlWriteValue.From(plan.CompanyDigest)));
            locks.Add(new(new(SqlWriteEntity.Company, company.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
        }
        foreach (var p in plan.People) AddDirectory(SqlWriteEntity.Person, p.Person.Id);
        foreach (var c in plan.Cars) AddDirectory(SqlWriteEntity.Car, c.Car.Id);
        Intent = new(plan.Document.OperationId, session, Kind, changes, expectations, protocolEpoch: plan.Cursor.ProtocolEpoch);
        scope = new(locks);
        SqlWriteScopeLocks.RequireDomainBudget(scope);

        void AddDirectory(SqlWriteEntity entity, long id)
        {
            // Shares the actual existing directory active field resource;
            // future name/model writers must obey the same identity scope.
            locks.Add(SqlPlainPositionRead.FieldScope(new(entity, id, SqlCarActiveCommand.ActiveField), SqlWriteLockMode.Shared));
            locks.Add(new(new(entity, id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
        }
    }

    // The existing PeopleDocuments exporter supplies byte evidence from its
    // own successfully flushed CreateNew stream, before releasing the file.
    // Do not accept a later arbitrary path/hash or caller-supplied JSON.
    internal static SqlAccessListIssueCommand OpenPublished(string nonce, Plan plan, AccessListPublishedFile.Evidence evidence, Guid session)
    {
        var published = AccessListPublishedFile.Open(evidence, plan);
        try { return new(nonce, plan, published, session); }
        catch { published.Dispose(); throw; }
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(Intent, intent) && Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact list issue intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        file.RequireUnchanged();
        RequireExactNativeBasis(conn, tx);
    }

    private void RequireExactNativeBasis(SqlConnection conn, SqlTransaction tx)
    {
        var site = SqlServerPeopleAccess.ReadOrderSiteTx(conn, tx, plan.Site.Id, null, true, default, accessList: true);
        if (site != plan.Site)
            throw new SqlWriteDependencyException("Объект изменился. Откройте список заново.");
        var people = SqlServerPeopleAccess.ReadPeopleActiveForUpdate(conn, tx, plan.People.Select(p => p.Person.Id).ToArray());
        var cars = SqlServerPeopleAccess.ReadAccessListCarsForUpdate(conn, tx, plan.Cars.Select(c => c.Car.Id).ToArray(), default);
        if (people.Count != plan.People.Count || plan.People.Any(p => !people.TryGetValue(p.Person.Id, out var current) ||
                PersonWitness.From(current) != p) || cars.Count != plan.Cars.Count ||
            plan.Cars.Any(c => !cars.TryGetValue(c.Car.Id, out var current) || current != c))
            throw new SqlWriteDependencyException("Выбранные люди или автомобили изменились. Откройте список заново.");
        if (plan.Company is { } company && SqlServerPeopleAccess.ReadOrderCompanyForUpdate(conn, tx, company.Id, default) != company)
            throw new SqlWriteDependencyException("Реквизиты организации изменились. Откройте список заново.");
    }

    // Never allow the generic executor dispatch to register this operation
    // without the mandatory after-journal native+generated proof.
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("List issue requires typed ApplyAndRecord dispatch.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var range = SqlServerPeopleAccess.RequireAccessListIssueRange(conn, tx, default);
        var (id, existing) = registration.Apply(conn, tx, range);
        if (existing) throw new SqlWriteDependencyException("Уже существует запись этой операции; повтор регистрации запрещён.");
        registration.RequireRegisteredExport(conn, tx, id, range);
        var native = SqlServerPeopleAccess.ReadAccessListIssueNative(conn, tx, plan.Site.Id, id, true, default);
        if (!MatchesNative(native, id)) throw new SqlWriteDependencyException("Не подтверждена исходная запись выданного списка.");
        var generated = EncodeGenerated(intent, id, native!);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = generated };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        // Triggers can run on both business and journal INSERT. Require exact
        // generated identity, native row including author/time, and source
        // witnesses after the last DML before the shared transaction commits.
        registration.RequireRegisteredExport(conn, tx, id, range);
        var current = SqlServerPeopleAccess.ReadAccessListIssueNative(conn, tx, plan.Site.Id, id, true, default);
        if (current != native || !MatchesNative(current, id))
            throw new SqlWriteDependencyException("Точная запись выданного списка изменилась после журнала.");
        RequireExactNativeBasis(conn, tx);
        file.RequireUnchanged();
        if (SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), GeneratedBytes, default) is not { } stored ||
            !stored.AsSpan().SequenceEqual(generated))
            throw new SqlWriteDependencyException("Не подтверждена квитанция выдачи списка.");
        return receipt;
    }

    private static string I(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string NativeDigest(AccessHistory row) => SqlServerPeopleAccess.OrderStateDigest("list-native",
        I(row.Id), I(row.ObjectId), row.Kind, I(row.CreatedAt.Ticks), row.File, row.User, row.Data);

    internal bool MatchesNative(AccessHistory? row, long id) => row is not null && id > 0 && row.Id == id &&
        row.ObjectId == plan.Site.Id && row.Kind == "list" && row.File == FilePath && row.User == author && row.Data == plan.Payload;

    internal byte[] EncodeGenerated(SqlWriteIntent intent, long id, AccessHistory row)
    {
        RequireIntent(intent);
        if (!MatchesNative(row, id)) throw new InvalidDataException("Invalid list issue native identity.");
        var generated = new byte[GeneratedBytes];
        SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [id]).CopyTo(generated, 0);
        Convert.FromHexString(NativeDigest(row)).CopyTo(generated, IdBytes);
        return generated;
    }

    internal (long Id, string NativeDigest) DecodeConfirmed(byte[]? stored, byte[]? acknowledged)
    {
        if (stored is null || stored.Length != GeneratedBytes || acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(stored))
            throw new InvalidDataException("Нет подтверждённого ID и точной нативной квитанции списка.");
        return (SqlWriteGeneratedIds.Decode(stored[..IdBytes], Intent, FixtureNonce, 1).Single(),
            Convert.ToHexString(stored.AsSpan(IdBytes)));
    }

    internal bool MatchesReadback(AccessHistory? row, long id, string nativeDigest) =>
        MatchesNative(row, id) && NativeDigest(row!) == nativeDigest;

    internal sealed record PublishedResult(long Id, bool NativeExact, bool FileExact,
        SqlWriteFeedCursor Cursor, AccessHistory? Row);

    // Direct ACK and independently reconciled journal ACK use the same durable
    // generated evidence. A failed/missing verification never authorizes replay.
    internal async Task<PublishedResult> ReadConfirmedAsync(string connection, Guid ownerSession,
        SqlWriteExecutionResult result, CancellationToken token = default)
    {
        var ack = SqlWriteReceipt.RequireConfirmed(ownerSession, Intent, result);
        var readback = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, FixtureNonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, plan.Cursor);
            if (!cursor.IsCompletedContinuationOf(plan.Cursor))
                throw new SqlWriteDependencyException("Не подтверждён снимок выдачи списка.");
            var evidence = DecodeConfirmed(SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), GeneratedBytes, ct), ack.GeneratedIdentity);
            var row = SqlServerPeopleAccess.ReadAccessListIssueNative(conn, tx, plan.Site.Id, evidence.Id, false, ct);
            var exact = MatchesReadback(row, evidence.Id, evidence.NativeDigest);
            return new PublishedResult(evidence.Id, exact, false, cursor, exact ? row : null);
        }, token).ConfigureAwait(false);
        return readback with { FileExact = await Task.Run(file.IsUnchanged, token).ConfigureAwait(false) };
    }

    public void Dispose() => file.Dispose();
}

/// <summary>Retain the existing file, rather than rewriting the workbook or
/// testing just its name. Windows read sharing prevents write/delete while the
/// lease is held; exact path+length+SHA is rechecked on the worker at terminal
/// proof and readback. Disposing releases the handle, never deletes the file.</summary>
internal sealed class AccessListPublishedFile : IDisposable
{
    internal const long MaxFileBytes = 32 * 1024 * 1024;
    // Opaque proof: no public/internal constructor, init properties, record
    // clone/with, or ability to substitute another plan or path after export.
    internal sealed class Evidence
    {
        internal string Path { get; }
        internal long Length { get; }
        internal string Sha256 { get; }
        internal SqlAccessListIssueCommand.Plan Plan { get; }

        private Evidence(string path, long length, string sha256, SqlAccessListIssueCommand.Plan plan) =>
            (Path, Length, Sha256, Plan) = (path, length, sha256, plan);

        internal static Evidence ConfirmWritten(FileStream output, SqlAccessListIssueCommand.Plan plan)
        {
            ArgumentNullException.ThrowIfNull(output);
            ArgumentNullException.ThrowIfNull(plan);
            if (!output.CanRead || !output.CanWrite) throw new IOException("Поток сохранённого XLSX не подтверждён.");
            var full = ExactPath(output.Name);
            output.Flush(true);
            var position = output.Position;
            try
            {
                var (length, sha) = ReadBytes(output);
                return new(full, length, sha, plan);
            }
            finally { output.Position = position; }
        }

        internal bool Matches(long length, string sha) => Length == length && Sha256 == sha;
    }
    internal Evidence Proof { get; }
    private FileStream? lease;

    private AccessListPublishedFile(FileStream lease, Evidence proof) => (this.lease, Proof) = (lease, proof);

    // Publication uses the existing exporter and its exclusive CreateNew
    // stream. Call after workbook.SaveAs and before closing that ReadWrite
    // handle, so the proof cannot accidentally describe later replacement bytes.
    internal static Evidence ConfirmWritten(FileStream output, SqlAccessListIssueCommand.Plan plan) => Evidence.ConfirmWritten(output, plan);

    internal static AccessListPublishedFile Open(Evidence expected, SqlAccessListIssueCommand.Plan plan)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!ReferenceEquals(expected.Plan, plan)) throw new IOException("XLSX сформирован по другому исходному плану выдачи.");
        var full = ExactPath(expected.Path);
        if (full != expected.Path) throw new IOException("Неподтверждённый путь выданного списка.");
        var stream = OpenRead(full);
        try
        {
            var (length, sha) = ReadBytes(stream);
            if (!expected.Matches(length, sha)) throw new IOException("Файл списка изменился после формирования.");
            return new(stream, expected);
        }
        catch { stream.Dispose(); throw; }
    }

    private static string ExactPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(full), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Для выдачи требуется сохранённый XLSX.");
        return full;
    }
    private static FileStream OpenRead(string full) => new(full, FileMode.Open, FileAccess.Read, FileShare.Read);
    private static (long Length, string Sha256) ReadBytes(FileStream stream)
    {
        var length = stream.Length;
        if (length is <= 0 or > MaxFileBytes) throw new IOException("Недопустимый размер файла списка.");
        stream.Position = 0;
        var sha = Convert.ToHexString(SHA256.HashData(stream));
        if (stream.Length != length || stream.Position != length) throw new IOException("Файл списка изменился при чтении.");
        return (length, sha);
    }

    internal bool IsUnchanged()
    {
        var held = Volatile.Read(ref lease);
        if (held is null) return false;
        try
        {
            using var current = OpenRead(Proof.Path);
            var (length, sha) = ReadBytes(current);
            return Proof.Matches(length, sha) && ReferenceEquals(held, Volatile.Read(ref lease));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal void RequireUnchanged()
    {
        if (!IsUnchanged()) throw new IOException("Сохранённый файл списка изменился или недоступен. Выдача не подтверждена.");
    }

    public void Dispose() => Interlocked.Exchange(ref lease, null)?.Dispose();
}
