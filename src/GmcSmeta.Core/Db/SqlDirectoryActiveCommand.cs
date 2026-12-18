using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Shared typed S-01 owner for the directory active toggle (dbo.people.active
/// and dbo.cars.active). It reuses the original legacy UPDATE/DML count and
/// the exact post-write directory image; the intent carries the displayed
/// original active values, the shared executor journals the receipt and the
/// terminal image is proved after that journal inside the same transaction,
/// before COMMIT. No meta.rev, no legacy AppLock and no own COMMIT.
/// </summary>
internal abstract class SqlDirectoryActiveCommand : ISqlWriteAdapter
{
    internal const string ActiveField = "active";
    // One atomic intent is bounded by the shared domain scope budget, never split.
    internal const int MaxTargets = SqlWriteScopeLocks.MaxDomainRequests - 2;

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind { get; }
    protected bool Person { get; }
    public bool IsPerson => Person;
    protected SqlWriteEntity Entity { get; }

    private readonly SqlWriteScopePlan scope;
    private readonly SqlWriteFeedCursor? basisCursor;

    internal sealed record Snapshot(SqlWriteFeedCursor Cursor,
        IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars);

    protected SqlDirectoryActiveCommand(string nonce, SqlWriteIntent intent,
        SqlWriteFeedCursor? basisCursor, string kind, bool person, SqlWriteEntity entity)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned schema32 nonce required.", nameof(nonce));
        ArgumentNullException.ThrowIfNull(intent);
        if (intent.Kind != kind || intent.ProtocolEpoch is null ||
            intent.Changes.Count == 0 || intent.Changes.Count > MaxTargets)
            throw new ArgumentException("Exact bounded directory active intent required.", nameof(intent));
        if (basisCursor?.IsPartial == true)
            throw new ArgumentException("A complete basis cursor is required.", nameof(basisCursor));
        var seen = new HashSet<long>();
        foreach (var change in intent.Changes)
            if (change.Target.Entity != entity || change.Target.Field != ActiveField ||
                change.Expected.Value is not bool || change.Desired.Value is not bool ||
                !seen.Add(change.Target.Id))
                throw new ArgumentException(
                    person ? "Only exact boolean dbo.people.active changes are admitted."
                        : "Only exact boolean dbo.cars.active changes are admitted.",
                    nameof(intent));
        FixtureNonce = nonce;
        Intent = intent;
        Kind = kind;
        Person = person;
        Entity = entity;
        this.basisCursor = basisCursor;
        scope = new SqlWriteScopePlan(intent.Changes.Select(change =>
            SqlPlainPositionRead.FieldScope(change.Target, SqlWriteLockMode.Exclusive)));
    }

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection, string nonce,
        bool showInactive, SqlWriteFeedCursor? displayed = null, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var directory = SqlServerPeopleAccess.ReadDirectory(conn, tx, showInactive, ct);
            return new Snapshot(cursor, directory.People, directory.Cars);
        }, token);

    protected static SqlWriteIntent CreateIntent(Snapshot basis, bool person,
        IReadOnlyCollection<long> ids, bool active, Guid operation, Guid session, string kind)
    {
        if (basis is null || basis.Cursor.IsPartial)
            throw new SqlWriteDependencyException("Полный исходный снимок справочника обязателен.");
        var targets = ids.Distinct().Order().ToArray();
        if (ids.Count == 0 || ids.Count != targets.Length || targets.Any(id => id <= 0) ||
            targets.Length > MaxTargets)
            throw new ArgumentException(person
                ? "Выберите существующих сотрудников для одного атомарного изменения."
                : "Выберите существующие автомобили для одного атомарного изменения.", nameof(ids));
        var byId = person
            ? basis.People.ToDictionary(row => row.Id, row => row.Active)
            : basis.Cars.ToDictionary(row => row.Id, row => row.Active);
        var changes = new List<SqlWriteChange>(targets.Length);
        foreach (var id in targets)
        {
            if (!byId.TryGetValue(id, out var original))
                throw new SqlWriteDependencyException(person
                    ? "Сотрудник отсутствует в показанном снимке."
                    : "Автомобиль отсутствует в показанном снимке.");
            if (original == active)
                throw new ArgumentException(person
                    ? "Указанный сотрудник уже имеет требуемое состояние."
                    : "Указанный автомобиль уже имеет требуемое состояние.", nameof(ids));
            changes.Add(new(new SqlWriteTarget(person ? SqlWriteEntity.Person : SqlWriteEntity.Car,
                    id, ActiveField),
                SqlWriteValue.From(original), SqlWriteValue.From(active)));
        }
        return new SqlWriteIntent(operation, session, kind, changes,
            protocolEpoch: basis.Cursor.ProtocolEpoch);
    }

    internal SqlDirectoryActiveCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result,
        Guid operation, SqlWriteFeedCursor? basisCursor = null)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result)
            .CreateInverse(operation, Kind);
        return CreateFromIntent(FixtureNonce, inverse, basisCursor);
    }

    protected abstract SqlDirectoryActiveCommand CreateFromIntent(string nonce,
        SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(intent, Intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact directory active intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    { RequireIntent(intent); return scope; }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlServerPeopleAccess.ReadActiveForUpdate(conn, tx, Person,
            intent.Changes.Select(change => change.Target.Id).ToArray());
        foreach (var change in intent.Changes)
            if (!current.TryGetValue(change.Target.Id, out var active) ||
                !change.Expected.Equals(SqlWriteValue.From(active)))
                throw new SqlWriteDependencyException(Person
                    ? "Сотрудник изменён или удалён. Обновите справочник."
                    : "Автомобиль изменён или удалён. Обновите справочник.");
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, record: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, record: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
    {
        RequireIntent(intent);
        var values = intent.Changes
            .Select(change => (change.Target.Id, (bool)change.Desired.Value!)).ToArray();
        // Reuse exactly the legacy UPDATE and SqlDmlCount check; no meta.rev/Bump.
        SqlServerPeopleAccess.ApplyActiveCore(conn, tx, Person, values);
        var receipt = new SqlWriteReceipt(intent,
            intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        // Provisional receipt: the final native image must be proved after the
        // business DML and journal receipt, under the same held locks.
        if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        SqlServerPeopleAccess.VerifyActive(conn, tx, Person, values);
        return receipt;
    }

    internal Task<Snapshot> CaptureReadbackAsync(string connection, SqlWriteExecutionResult result,
        CancellationToken token = default)
    {
        SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        return CaptureOwnedSchema32Async(connection, FixtureNonce, showInactive: true,
            displayed: null, token: token);
    }

    internal bool AssessReadback(Snapshot snapshot, SqlWriteExecutionResult result)
    {
        _ = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
        if (basisCursor is not null && !snapshot.Cursor.IsCompletedContinuationOf(basisCursor))
            return false;
        var byId = Person
            ? snapshot.People.ToDictionary(row => row.Id, row => row.Active)
            : snapshot.Cars.ToDictionary(row => row.Id, row => row.Active);
        foreach (var change in Intent.Changes)
            if (!byId.TryGetValue(change.Target.Id, out var active) ||
                active != (bool)change.Desired.Value!)
                return false;
        return true;
    }
}
