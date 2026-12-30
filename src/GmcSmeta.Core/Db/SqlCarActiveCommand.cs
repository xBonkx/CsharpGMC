using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Shared typed S-01 directory active toggle; cars and employees have distinct durable kinds/targets.
/// Reuses the original legacy UPDATE/DML count and the exact post-write
/// directory image; the intent carries the displayed original active values,
/// the shared executor journals the receipt and the terminal image is proved
/// after that journal inside the same transaction, before COMMIT.
/// No meta.rev, no legacy AppLock and no own transaction/COMMIT.
/// </summary>
internal sealed class SqlCarActiveCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_car_active";
    internal const string PersonFixtureKind = "fixture32_person_active";
    internal const string ActiveField = "active";
    internal const string PersonIdentityField = "directory_identity";
    // One atomic intent is bounded by the shared domain scope budget, never split.
    internal const int MaxTargets = SqlWriteScopeLocks.MaxDomainRequests - 2;
    internal const int MaxPersonTargets = MaxTargets / 2;

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;
    internal bool IsPerson => Kind == PersonFixtureKind;

    private readonly SqlWriteScopePlan scope;
    private readonly SqlWriteFeedCursor? basisCursor;

    internal sealed record Snapshot(SqlWriteFeedCursor Cursor,
        IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars, bool PersonActiveReady = false, bool PersonCreateReady = false, bool CarCreateReady = false,
        bool PersonReorderReady = false, bool CarReorderReady = false,
        SqlServerPeopleAccess.DirectoryDeleteAdmission? PersonDeletion=null,SqlServerPeopleAccess.DirectoryDeleteAdmission? CarDeletion=null,
        SqlServerPeopleAccess.DirectoryHistoryPair? DeletionHistory=null);

    private SqlCarActiveCommand(string nonce, SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned schema32 nonce required.", nameof(nonce));
        ArgumentNullException.ThrowIfNull(intent);
        var person = intent.Kind == PersonFixtureKind;
        var entity = person ? SqlWriteEntity.Person : SqlWriteEntity.Car;
        if ((!person && intent.Kind != FixtureKind) || intent.ProtocolEpoch is null || intent.Changes.Count == 0 ||
            intent.Changes.Count > (person ? MaxPersonTargets : MaxTargets))
            throw new ArgumentException("Exact bounded directory active intent required.", nameof(intent));
        if (basisCursor?.IsPartial == true)
            throw new ArgumentException("A complete basis cursor is required.", nameof(basisCursor));
        var seen = new HashSet<long>();
        foreach (var change in intent.Changes)
            if (change.Target.Entity != entity || change.Target.Field != ActiveField ||
                change.Expected.Value is not bool || change.Desired.Value is not bool ||
                !seen.Add(change.Target.Id))
                throw new ArgumentException("Only exact boolean directory active changes are admitted.", nameof(intent));
        if (person && !HasExactPersonIntentShape(intent))
            throw new ArgumentException("Exact retained employee identity required.", nameof(intent));
        FixtureNonce = nonce;
        Intent = intent;
        this.basisCursor = basisCursor;
        var requests = intent.Changes.Select(change => SqlPlainPositionRead.FieldScope(change.Target, SqlWriteLockMode.Exclusive));
        scope = new SqlWriteScopePlan(person ? requests.Concat(intent.Changes.Select(change =>
            new SqlWriteScopeRequest(new SqlWriteScopeKey(entity, change.Target.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared))) : requests);
    }

    internal static bool HasExactPersonIntentShape(SqlWriteIntent intent) =>
        intent.Kind == PersonFixtureKind && intent.ProtocolEpoch is not null &&
        intent.Changes.Count is > 0 and <= MaxPersonTargets && intent.Expectations.Count == 2 * intent.Changes.Count &&
        intent.Changes.All(c => c.Target.Entity == SqlWriteEntity.Person && c.Target.Field == ActiveField &&
            c.Expected.Value is bool before && c.Desired.Value is bool after && before != after &&
            intent.Expectations.Any(e => e.Target == new SqlWriteTarget(SqlWriteEntity.Person,c.Target.Id,PersonIdentityField) &&
                e.Expected.Value is string { Length:64 } digest && digest.All(ch=>ch is >= '0' and <= '9' or >= 'A' and <= 'F')));

    internal static Task<Snapshot> CaptureOwnedSchema32Async(string connection, string nonce,
        bool showInactive, SqlWriteFeedCursor? displayed = null, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            return ReadSnapshot(conn,tx,cursor,showInactive,ct);
        }, token);

    // Reuse the same directory projection for active and generated-row readback
    // inside one owned snapshot. No new read for creation until its own exact
    // optional capability and compatible generated reader are installed.
    internal static Snapshot ReadSnapshot(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,
        bool showInactive,CancellationToken token)
    {
        var directory=SqlServerPeopleAccess.ReadDirectory(conn,tx,showInactive,token);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,token);
        var createKind=SqlPersonCreateCommand.FixtureKind;
        var createAdmitted=SqlWriteProtocolAdmission.IsFixture32Kind(createKind) &&
            SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(createKind) && kinds.Contains(createKind);
        var personActiveAdmitted=kinds.Contains(PersonFixtureKind);
        var shape=(personActiveAdmitted || createAdmitted) && SqlServerPeopleAccess.ReviewedPersonActiveShape(conn,tx);
        var createReady=false;
        if(createAdmitted && shape)
        {
            try { createReady=SqlServerPeopleAccess.ReviewedPersonCreateShape(conn,tx,activeShapeProven:true); }
            catch(SqlException) when(!token.IsCancellationRequested) { } // optional proof must not revoke the read-only directory
        }
        var carKind=SqlCarCreateCommand.FixtureKind;
        var carReady=false;
        if(SqlWriteProtocolAdmission.IsFixture32Kind(carKind) &&
            SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(carKind) && kinds.Contains(carKind))
        {
            try { carReady=SqlServerPeopleAccess.ReviewedCarCreateShape(conn,tx); }
            catch(SqlException) when(!token.IsCancellationRequested) { } // optional proof must not revoke read-only directory
        }
        bool ReorderReady(bool person)
        {
            var kind=person?SqlDirectoryReorderCommand.PersonFixtureKind:SqlDirectoryReorderCommand.FixtureKind;
            if(!SqlWriteProtocolAdmission.IsFixture32Kind(kind)||!kinds.Contains(kind))return false;
            try{return SqlServerPeopleAccess.ReviewedDirectoryReorderShape(conn,tx,person);}
            catch(SqlException) when(!token.IsCancellationRequested){return false;}
        }
        SqlServerPeopleAccess.DirectoryHistoryPair? deleteHistory=null;bool historyAttempted=false;
        SqlServerPeopleAccess.DirectoryDeleteAdmission? Deletion(bool person)
        {
            var deleteKind=person?SqlPersonDeleteCommand.FixtureKind:SqlCarDeleteCommand.FixtureKind;
            if(!SqlWriteProtocolAdmission.IsFixture32Kind(deleteKind)||!kinds.Contains(deleteKind))return null;
            try
            {
                if(!(person?SqlServerPeopleAccess.ReviewedPersonDeleteShape(conn,tx):SqlServerPeopleAccess.ReviewedCarDeleteShape(conn,tx)))return null;
                if(!historyAttempted){historyAttempted=true;deleteHistory=SqlServerPeopleAccess.ReadDirectoryDeleteHistory(conn,tx,person,token);}
                return deleteHistory is null?null:SqlServerPeopleAccess.ReadDirectoryDeleteAdmission(conn,tx,person,deleteHistory.For(person),token);
            }
            // Optional destructive command must remain unavailable on any
            // unreviewed history, not invalidate the read-only directory.
            catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlException or InvalidDataException or
                System.Text.Json.JsonException or SqlWriteDependencyException or InvalidCastException or OverflowException) { return null; }
        }
        return new(cursor,directory.People,directory.Cars,personActiveAdmitted && shape,createReady,carReady,
            ReorderReady(true),ReorderReady(false),Deletion(true),Deletion(false),deleteHistory);
    }

    internal static SqlCarActiveCommand Create(string nonce, Snapshot basis,
        IReadOnlyCollection<long> ids, bool active, Guid operation, Guid session, bool person = false)
    {
        if (basis is null || basis.Cursor.IsPartial || person && !basis.PersonActiveReady)
            throw new SqlWriteDependencyException("Нет подтверждённого снимка или разрешения справочника S-01.");
        var targets = ids.Distinct().Order().ToArray();
        if (ids.Count == 0 || ids.Count != targets.Length || targets.Any(id => id <= 0) ||
            targets.Length > (person ? MaxPersonTargets : MaxTargets))
            throw new ArgumentException("Выберите существующие строки для одного атомарного изменения.", nameof(ids));
        var personRows = person ? basis.People.ToDictionary(row=>row.Id) : null;
        var byId = person ? personRows!.ToDictionary(row => row.Key, row => row.Value.Active)
            : basis.Cars.ToDictionary(row => row.Id, row => row.Active);
        var entity = person ? SqlWriteEntity.Person : SqlWriteEntity.Car;
        var changes = new List<SqlWriteChange>(targets.Length);
        var dependencies = new List<SqlWriteExpectation>();
        foreach (var id in targets)
        {
            if (!byId.TryGetValue(id, out var before))
                throw new SqlWriteDependencyException("Строка отсутствует в отображённом снимке.");
            if (before == active)
                throw new ArgumentException("Строка уже имеет требуемое состояние.", nameof(ids));
            changes.Add(new(new SqlWriteTarget(entity, id, ActiveField), SqlWriteValue.From(before), SqlWriteValue.From(active)));
            if (person)
                dependencies.Add(new(new(entity,id,PersonIdentityField),
                    SqlWriteValue.From(PersonIdentity(personRows![id]))));
        }
        var intent = new SqlWriteIntent(operation, session, person ? PersonFixtureKind : FixtureKind, changes, dependencies,
            protocolEpoch: basis.Cursor.ProtocolEpoch);
        return new SqlCarActiveCommand(nonce, intent, basis.Cursor);
    }

    // Active is its own exact CAS field; the remaining displayed native employee
    // values survive Undo/Redo as a stable digest, independent of the toggle.
    internal static string PersonIdentity(PeoplePerson row) => SqlServerPeopleAccess.OrderStateDigest("person-active-identity",
        row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),row.Fio,row.Post,row.Birth,row.Note,
        row.FioGen,row.PostGen,row.SortOrder.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private bool MatchesPerson(PeoplePerson row, SqlWriteChange change, bool after) =>
        row.Active == (bool)(after ? change.Desired : change.Expected).Value! &&
        Intent.Expectations.Single(e => e.Target == new SqlWriteTarget(SqlWriteEntity.Person,row.Id,PersonIdentityField))
            .Expected.Equals(SqlWriteValue.From(PersonIdentity(row)));

    private void VerifyPersonRows(SqlConnection conn, SqlTransaction tx, bool after)
    {
        var rows=SqlServerPeopleAccess.ReadPeopleActiveForUpdate(conn,tx,Intent.Changes.Select(c=>c.Target.Id).ToArray());
        if (Intent.Changes.Any(change=>!rows.TryGetValue(change.Target.Id,out var row)||!MatchesPerson(row,change,after)))
            throw new SqlWriteDependencyException("Сотрудник изменён или отсутствует. Обновите справочник.");
    }

    internal SqlCarActiveCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result,
        Guid operation, SqlWriteFeedCursor? basisCursor = null)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result)
            .CreateInverse(operation, Kind);
        return new SqlCarActiveCommand(FixtureNonce, inverse, basisCursor);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(intent, Intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact car active intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    { RequireIntent(intent); return scope; }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (IsPerson)
        {
            if (!SqlServerPeopleAccess.ReviewedPersonActiveShape(conn,tx)) throw new SqlWriteDependencyException("Структура справочника сотрудников изменилась.");
            VerifyPersonRows(conn,tx,after:false);
            return;
        }
        var current = SqlServerPeopleAccess.ReadCarActiveForUpdate(conn, tx,
            intent.Changes.Select(change => change.Target.Id).ToArray());
        foreach (var change in intent.Changes)
            if (!current.TryGetValue(change.Target.Id, out var active) ||
                !change.Expected.Equals(SqlWriteValue.From(active)))
                throw new SqlWriteDependencyException("Автомобиль изменён или удалён. Обновите справочник.");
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
        SqlServerPeopleAccess.ApplyActiveCore(conn, tx, person: IsPerson, values);
        var receipt = new SqlWriteReceipt(intent,
            intent.Changes.Select(change => new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        // Provisional receipt: the final native image must be proved after the
        // business DML and journal receipt, under the same held locks.
        if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        if (IsPerson) VerifyPersonRows(conn,tx,after:true);
        else SqlServerPeopleAccess.VerifyCarActive(conn, tx, values);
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
        if (IsPerson)
        {
            var people = snapshot.People.ToDictionary(row => row.Id);
            return Intent.Changes.All(change=>people.TryGetValue(change.Target.Id,out var row)&&MatchesPerson(row,change,after:true));
        }
        var byId = snapshot.Cars.ToDictionary(car => car.Id);
        foreach (var change in Intent.Changes)
            if (!byId.TryGetValue(change.Target.Id, out var row) ||
                row.Active != (bool)change.Desired.Value!)
                return false;
        return true;
    }
}
