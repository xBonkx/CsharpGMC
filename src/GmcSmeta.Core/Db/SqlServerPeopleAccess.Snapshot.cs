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

    private const string PersonRows = "SELECT id,fio,post,birth,note,fio_gen,post_gen,active,sort_order FROM dbo.people ";
    private const string CarRows = "SELECT id,model,plate,note,active,sort_order FROM dbo.cars ";

    // DML counts do not prove the final row after triggers (including triggers on meta.rev).
    // Compare exact persisted fields by PK within the same transaction, before COMMIT.
    private static void VerifySavedPerson(SqlConnection conn, SqlTransaction tx, PeoplePerson expected)
    {
        using var cmd = Command(conn, tx, PersonRows + "WHERE id=@id", ("@id", expected.Id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || ReadPerson(reader) != expected || reader.Read())
            throw new DBConcurrencyException("Сохранённые данные сотрудника не совпадают с отправленными.");
    }

    private static void VerifySavedCar(SqlConnection conn, SqlTransaction tx, PeopleCar expected)
    {
        using var cmd = Command(conn, tx, CarRows + "WHERE id=@id", ("@id", expected.Id));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || ReadCar(reader) != expected || reader.Read())
            throw new DBConcurrencyException("Сохранённые данные автомобиля не совпадают с отправленными.");
    }

    // Check the whole selected batch once after all DML, including triggers on meta.rev.
    // The deletion/deactivation decision remains the one taken under the existing history locks.
    private static void VerifyDirectoryMutation(SqlConnection conn, SqlTransaction tx, bool person,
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

    private static (IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars) ReadDirectory(
        SqlConnection conn, bool showInactive, CancellationToken token)
    {
        var people = new List<PeoplePerson>();
        var cars = new List<PeopleCar>();
        var active = showInactive ? "" : "WHERE active=1 ";
        // Two independent result sets on the same legacy revision-fenced
        // connection. No MARS and no change to the filters or sort keys.
        using (var cmd = Command(conn, null,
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
        var sortedCars = cars.OrderBy(x => x.SortOrder == 0 ? int.MaxValue : x.SortOrder)
            .ThenBy(x => x.Model).ThenBy(x => x.Plate).ToArray();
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
