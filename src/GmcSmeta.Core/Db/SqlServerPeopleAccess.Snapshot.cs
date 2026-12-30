using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerPeopleAccess
{
    internal static bool IsSameReadRevision(string before, string after) =>
        !string.IsNullOrWhiteSpace(before) && string.Equals(before, after, StringComparison.Ordinal);

    private static string ReadAccessRevision(SqlConnection conn, CancellationToken token) =>
        SqlReadCancellation.Revision(conn, token);

    private const string PersonFields = "id,fio,post,birth,note,fio_gen,post_gen,active,sort_order";
    private const string CarFields = "id,model,plate,note,active,sort_order";
    private const string PersonRows = "SELECT " + PersonFields + " FROM dbo.people ";
    private const string CarRows = "SELECT " + CarFields + " FROM dbo.cars ";

    // DML counts do not prove the final row after triggers (including triggers on meta.rev).
    // Compare exact persisted fields by PK within the same transaction, before COMMIT.
    private static void VerifySavedPerson(SqlConnection conn, SqlTransaction tx, PeoplePerson expected)
    {
        using var cmd = Command(conn, tx, PersonRows + "WHERE id=@id", ("@id", expected.Id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || ReadPerson(reader) != expected || reader.Read())
            throw new DBConcurrencyException("Сохранённые данные сотрудника не совпадают с отправленными.");
    }

    internal static void VerifySavedCar(SqlConnection conn, SqlTransaction tx, PeopleCar expected)
    {
        using var cmd = Command(conn, tx, CarRows + "WHERE id=@id", ("@id", expected.Id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || ReadCar(reader) != expected || reader.Read())
            throw new DBConcurrencyException("Сохранённые данные автомобиля не совпадают с отправленными.");
    }

    // Scoped S-01 verification after the journal receipt: every targeted car
    // must be present with its exact desired active value. One bounded query
    // for the whole atomic intent, not one command per car.
    internal static void VerifyCarActive(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long Id, bool Active)> expected)
    {
        if (expected.Count == 0) return;
        var json = JsonSerializer.Serialize(expected.Select(x => new { id = x.Id, active = x.Active }));
        using var cmd = Command(conn, tx, """
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM OPENJSON(@expected)
                    WITH (id bigint 'strict $.id', active bit 'strict $.active') expected
                    LEFT JOIN dbo.cars actual ON actual.id=expected.id
                WHERE actual.id IS NULL OR actual.active IS NULL
                    OR CONVERT(bit,actual.active)<>expected.active
            ) THEN 1 ELSE 0 END
            """);
        cmd.Parameters.Add("@expected", SqlDbType.NVarChar, -1).Value = json;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 0)
            throw new DBConcurrencyException("Сохранённое состояние автомобиля не совпадает с отправленным.");
    }

    // Read exact original active flags under row locks before DML. The caller
    // already holds the scoped per-target locks and compares them to the intent.
    internal static Dictionary<long, bool> ReadCarActiveForUpdate(SqlConnection conn, SqlTransaction tx,
        IReadOnlyCollection<long> ids)
    {
        var result = new Dictionary<long, bool>();
        if (ids.Count == 0) return result;
        using var cmd = Command(conn, tx, """
            SELECT actual.id, actual.active
            FROM dbo.cars actual WITH (UPDLOCK,HOLDLOCK)
            JOIN OPENJSON(@ids) WITH (id bigint 'strict $') wanted ON wanted.id=actual.id;
            """);
        cmd.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value =
            JsonSerializer.Serialize(ids.Order().ToArray());
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = Convert.ToInt64(reader.GetValue(0));
            if (!result.TryAdd(id, SqlFlag.Read(reader, 1)))
                throw new InvalidDataException("Повтор ID автомобиля при чтении.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Лишний результат чтения автомобилей.");
        return result;
    }

    // Exact bounded native employee image before and after the shared active DML.
    internal static Dictionary<long, PeoplePerson> ReadPeopleActiveForUpdate(SqlConnection conn, SqlTransaction tx,
        IReadOnlyCollection<long> ids)
    {
        var result = new Dictionary<long, PeoplePerson>();
        if (ids.Count == 0) return result;
        using var cmd = Command(conn, tx, """
            SELECT actual.id,actual.fio,actual.post,actual.birth,actual.note,actual.fio_gen,actual.post_gen,actual.active,actual.sort_order
            FROM dbo.people actual WITH (UPDLOCK,HOLDLOCK)
            JOIN OPENJSON(@ids) WITH (id bigint 'strict $') wanted ON wanted.id=actual.id;
            """);
        cmd.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(ids.Order().ToArray());
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var person = ReadPerson(reader);
            if (!result.TryAdd(person.Id,person)) throw new InvalidDataException("Duplicate native employee ID.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected employee result set.");
        return result;
    }

    // This optional writer admits only the reviewed physical PK and columns.
    // Nullable sort_order metadata exists in old copies; ReadPerson still requires
    // a real Int32-range value on every captured/targeted row, never coercing NULL.
    internal static bool ReviewedPersonActiveShape(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = Command(conn,tx,"""
            DECLARE @people int=OBJECT_ID(N'dbo.people',N'U');
            SELECT CASE WHEN @people IS NOT NULL AND
                (SELECT COUNT(*) FROM sys.columns WHERE object_id=@people AND user_type_id=system_type_id AND is_computed=0 AND
                    ((name=N'id' AND system_type_id=TYPE_ID(N'bigint') AND max_length=8 AND is_nullable=0 AND is_identity=1) OR
                     (name IN(N'fio',N'post',N'birth',N'note',N'fio_gen',N'post_gen') AND system_type_id=TYPE_ID(N'nvarchar') AND is_nullable=0) OR
                     (name=N'active' AND system_type_id=TYPE_ID(N'bit') AND max_length=1 AND is_nullable=0) OR
                     (name=N'sort_order' AND system_type_id IN(TYPE_ID(N'int'),TYPE_ID(N'bigint')))))=9 AND
                EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id
                    JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE i.object_id=@people AND i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0 AND
                    k.key_ordinal=1 AND c.name=N'id' AND NOT EXISTS(SELECT 1 FROM sys.index_columns other
                        WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1))
                THEN 1 ELSE 0 END;
            """);
        return Equals(cmd.ExecuteScalar(),1);
    }
    // Check the whole selected batch once after all DML, including triggers on meta.rev.
    // The deletion/deactivation decision remains the one taken under the existing history locks.
    internal static void VerifyDirectoryMutation(SqlConnection conn, SqlTransaction tx, bool person,
        IReadOnlyList<long> ids, bool? active = null, bool sortOrder = false, IReadOnlySet<long>? removed = null)
    {
        if (ids.Count == 0) return;
        var expected = JsonSerializer.Serialize(ids.Select((id, i) => new
        {
            id,
            absent = removed?.Contains(id) == true,
            active = removed is null ? active : false,
            sort_order = sortOrder ? i + 1 : (int?)null
        }));
        var table = person ? "people" : "cars";
        using var cmd = Command(conn, tx, $"""
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM OPENJSON(@expected)
                    WITH (id bigint 'strict $.id', absent bit 'strict $.absent', active bit, sort_order int) expected
                LEFT JOIN dbo.{table} actual ON actual.id=expected.id
                WHERE (expected.absent=1 AND actual.id IS NOT NULL)
                   OR (expected.absent=0 AND (actual.id IS NULL
                       OR (expected.active IS NOT NULL AND (actual.active IS NULL OR actual.active<>expected.active))
                       OR (expected.sort_order IS NOT NULL AND (actual.sort_order IS NULL OR actual.sort_order<>expected.sort_order))))
            ) THEN 1 ELSE 0 END
            """);
        cmd.Parameters.Add("@expected", SqlDbType.NVarChar, -1).Value = expected;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 0)
            throw new DBConcurrencyException("Справочник изменился при сохранении; операция отменена.");
    }

    // The existing import owns a serializable directory transaction. A single
    // terminal key projection confirms employee INSERT evidence and resolves
    // car bulk identities. Use the same .NET key normalization as
    // the original import; SQL collation is not an equivalent identity rule.
    private static (IReadOnlyList<long> People, IReadOnlyList<long> Cars) ConfirmImportIdentities(
        SqlConnection conn, SqlTransaction tx,
        IReadOnlyDictionary<string, (long? Id, string? NativeText)> people, IReadOnlySet<long> peopleBefore,
        IReadOnlyDictionary<string, (long? Id, string? NativeText)> cars, IReadOnlySet<long> carsBefore,
        IReadOnlyDictionary<string, (string Post, string Birth)> newPeopleFields)
    {
        if (people.Count == 0 && cars.Count == 0) return ([], []);
        var peopleFields = newPeopleFields.Count == 0 ? null : newPeopleFields;
        var peopleSelect = peopleFields is null ? "SELECT id,fio,active FROM dbo.people;"
            : """
              SELECT p.id,p.fio,p.active,p.post,p.birth,m.id
              FROM dbo.people AS p LEFT JOIN #people_import_made AS m ON m.id=p.id
                  AND DATALENGTH(m.fio)=DATALENGTH(p.fio)
                  AND CONVERT(varbinary(max),m.fio)=CONVERT(varbinary(max),p.fio);
              """;
        using var cmd = Command(conn, tx, (people.Count == 0 ? "" : peopleSelect) +
            (cars.Count == 0 ? "" : "SELECT id,plate,active FROM dbo.cars;"));
        using var reader = cmd.ExecuteReader();
        IReadOnlyList<long> personIds = people.Count == 0 ? [] : ReadConfirmedImportIds(reader, people, peopleBefore, PeopleRules.PersonKey, peopleFields);
        if (people.Count != 0 && cars.Count != 0 && !reader.NextResult())
            throw new DBConcurrencyException("Не подтверждён состав импортированных автомобилей.");
        IReadOnlyList<long> carIds = cars.Count == 0 ? [] : ReadConfirmedImportIds(reader, cars, carsBefore, PeopleRules.PlateKey);
        if (reader.NextResult())
            throw new DBConcurrencyException("Лишний результат подтверждения импорта.");
        return (personIds, carIds);
    }

    internal static IReadOnlyList<long> ReadConfirmedImportIds(IDataReader reader,
        IReadOnlyDictionary<string, (long? Id, string? NativeText)> expected,
        IReadOnlySet<long> beforeIds, Func<string, string> normalize,
        IReadOnlyDictionary<string, (string Post, string Birth)>? newPeopleFields = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<long>();
        while (reader.Read())
        {
            var native = reader.GetString(1);
            var key = normalize(native);
            if (!expected.TryGetValue(key, out var target)) continue;
            var id = SqlInteger.ReadInt64(reader, 0);
            // Existing rows retain their exact native key and physical ID.
            // New rows must have the exact inserted key and a previously
            // absent ID. A trigger-side duplicate or retarget is not a receipt.
            if (id <= 0 || !string.Equals(native, target.NativeText, StringComparison.Ordinal) ||
                !SqlFlag.Read(reader, 2) ||
                (target.Id is long existing ? existing != id || !beforeIds.Contains(id) : beforeIds.Contains(id)) ||
                !seen.Add(key) || !ids.Add(id))
                throw new DBConcurrencyException("Не подтверждён точный состав импортированных записей.");
            // For a new employee a previously unseen ID is not enough: a trigger
            // can substitute a new row with the same name/title/date.
            if (target.Id is null && newPeopleFields is not null)
            {
                if (reader.IsDBNull(5) || SqlInteger.ReadInt64(reader, 5) != id)
                    throw new DBConcurrencyException("Не подтверждён идентификатор нового сотрудника; импорт отменён.");
                if (!newPeopleFields.TryGetValue(key, out var fields) ||
                    reader.IsDBNull(3) || !string.Equals(reader.GetString(3), fields.Post, StringComparison.Ordinal) ||
                    reader.IsDBNull(4) || !string.Equals(reader.GetString(4), fields.Birth, StringComparison.Ordinal))
                    throw new DBConcurrencyException("Поля нового сотрудника изменились при импорте; операция отменена.");
            }

        }
        if (seen.Count != expected.Count)
            throw new DBConcurrencyException("Часть импортированных записей отсутствует.");
        return Array.AsReadOnly(ids.Order().ToArray());
    }

    private static (IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars) ReadDirectory(
        SqlConnection conn, bool showInactive, CancellationToken token) =>
        ReadDirectory(conn, null, showInactive, token);

    // Same two independent result sets and sort keys; the optional transaction
    // lets the S-01 Snapshot read inside its caller-owned transactional cursor.
    internal static (IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars) ReadDirectory(
        SqlConnection conn, SqlTransaction? tx, bool showInactive, CancellationToken token)
    {
        var people = new List<PeoplePerson>();
        var cars = new List<PeopleCar>();
        var active = showInactive ? "" : "WHERE active=1 ";
        // Two independent result sets on the same legacy revision-fenced
        // connection. No MARS and no change to the filters or sort keys.
        using (var cmd = Command(conn, tx,
            PersonRows +
            active + "ORDER BY sort_order,id;" +
            CarRows +
            active + "ORDER BY sort_order,id;"))
        using (var registration = SqlReadCancellation.Register(cmd, token))
        using (var reader = SqlReadCancellation.ExecuteReader(cmd, token))
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                people.Add(ReadPerson(reader));
            }
            token.ThrowIfCancellationRequested();
            var hasCars = reader.NextResult();
            token.ThrowIfCancellationRequested();
            if (!hasCars) throw new InvalidOperationException("Неполный пакет справочников людей и автомобилей.");
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                cars.Add(ReadCar(reader));
            }
            token.ThrowIfCancellationRequested();
            if (reader.NextResult())
                throw new InvalidOperationException("Лишний результат пакета справочников.");
        }
        token.ThrowIfCancellationRequested();
        var sortedPeople = PeopleRules.SortPeople(people);
        var sortedCars = PeopleRules.SortCars(cars);
        token.ThrowIfCancellationRequested();
        return (sortedPeople, sortedCars);
    }

    // One guarded connection and one outer revision fence for every part of the
    // initial admission view. Existing directory/site/company/history readers
    // are reused without changing their scope, columns or order.
    public (AccessSite? Site, IReadOnlyList<AccessCompany> Companies,
        IReadOnlyList<AccessHistory> History,
        (IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars, string Revision) Directory)
        ReadInitialSnapshot(long? objectId, bool showInactive, CancellationToken token = default)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var conn = Open(token);
            var before = ReadAccessRevision(conn, token);
            var site = objectId is long id ? ReadSite(conn, id, token) : null;
            var companies = site is null ? Array.Empty<AccessCompany>() : ReadCompanies(conn, token);
            var history = objectId is long historyId
                ? ReadHistory(conn, historyId, "list", token)
                : Array.Empty<AccessHistory>();
            var directory = ReadDirectory(conn, showInactive, token);
            var after = ReadAccessRevision(conn, token);
            if (IsSameReadRevision(before, after))
                return (site, companies, history, (directory.People, directory.Cars, after));
        }
        throw new DBConcurrencyException("Данные допуска изменились при чтении или отсутствует ревизия. Откройте список заново.");
    }
}
