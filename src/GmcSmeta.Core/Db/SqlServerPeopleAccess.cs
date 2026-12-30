using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Uses the EXISTING Python/SQL Server tables dbo.people, dbo.cars and dbo.access_lists.
/// No parallel employee database. All mutations require a verified pilot, serialized revision
/// lock and one SQL transaction. Data from other objects is never returned in object history.
/// </summary>
public sealed partial class SqlServerPeopleAccess
{
    private readonly string _connectionString;
    public SqlServerPeopleAccess(string connectionString, CancellationToken token = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        token.ThrowIfCancellationRequested();
        _connectionString = connectionString;
        using var conn = Open(token);
        foreach (var table in new[] { "people", "cars", "access_lists" })
        {
            using var check = new SqlCommand("SELECT OBJECT_ID(@name, N'U')", conn);
            check.Parameters.Add("@name", SqlDbType.NVarChar, 128).Value = "dbo." + table;
            token.ThrowIfCancellationRequested();
            var value = token.CanBeCanceled
                ? check.ExecuteScalarAsync(token).GetAwaiter().GetResult()
                : check.ExecuteScalar();
            token.ThrowIfCancellationRequested();
            if (value is DBNull or null)
                throw new InvalidOperationException("В тестовой базе отсутствует таблица SQL Server: " + table);
        }
    }

    private SqlConnection Open(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(_connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(_connectionString);
        if (!conn.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
        {
            conn.Dispose();
            throw new InvalidOperationException("Операции с персоналом разрешены только на GmcSmetaPilot_*.");
        }
        return conn;
    }
    private static void Execute(SqlConnection conn, SqlTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = Command(conn, tx, sql, args);
        cmd.ExecuteNonQuery();
    }
    private static SqlCommand Command(SqlConnection conn, SqlTransaction? tx, string sql,
        params (string, object?)[] args)
    {
        var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
        foreach (var (key, value) in args)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd;
    }
    private static void AppLock(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = Command(conn, tx, """
            DECLARE @code int;
            EXEC @code = sys.sp_getapplock @Resource=N'GMC.PeopleAccess',
              @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000;
            SELECT @code;
            """);
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) < 0)
            throw new TimeoutException("Изменения справочника заблокированы другим пользователем.");
    }
    private static void CheckRevision(SqlConnection conn, SqlTransaction tx, string expected)
    {
        var rev = SqlServerDatabase.LockRevision(conn, tx) ?? "";
        if (!IsSameReadRevision(expected, rev))
            throw new DBConcurrencyException("Нет актуальной ревизии или данные изменились в другом окне. Обновите справочник перед сохранением.");
    }
    private static string Bump(SqlConnection conn, SqlTransaction tx)
    {
        var rev = Environment.UserName + "@" + Environment.MachineName + "|people|" + Guid.NewGuid().ToString("N");
        using var cmd = Command(conn, tx,
            "UPDATE dbo.meta SET [value]=@rev WHERE [key]=N'rev'", ("@rev", rev));
        if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Отсутствует ревизия meta.rev.");
        return rev;
    }
    private static void CheckObject(SqlConnection conn, SqlTransaction tx, long objectId)
    {
        using var cmd = Command(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.objects WITH (HOLDLOCK) WHERE id=@id",
            ("@id", objectId));
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1)
            throw new InvalidOperationException("Объект не найден в этой базе.");
    }

    public (IReadOnlyList<PeoplePerson> People, IReadOnlyList<PeopleCar> Cars, string Revision) Load(
        bool showInactive, CancellationToken token = default)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var conn = Open(token);
            var before = ReadAccessRevision(conn, token);
            var directory = ReadDirectory(conn, showInactive, token);
            var after = ReadAccessRevision(conn, token);
            if (IsSameReadRevision(before, after))
                return (directory.People, directory.Cars, after);
        }
        throw new DBConcurrencyException("Справочник меняется в другом окне или отсутствует ревизия. Повторите загрузку.");
    }

    // SQL Server copies may store sort_order as INT or BIGINT.
    // SqlInteger checks the Int32 range instead of requiring an exact provider type.
    internal static PeoplePerson ReadPerson(IDataRecord reader) =>
        new(SqlInteger.ReadInt64(reader, 0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
            SqlFlag.Read(reader, 7), SqlInteger.ReadInt32(reader, 8));

    internal static PeopleCar ReadCar(IDataRecord reader) =>
        new(Convert.ToInt64(reader.GetValue(0)), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), SqlFlag.Read(reader, 4), SqlInteger.ReadInt32(reader, 5));

    internal static PeoplePerson NormalizePerson(PeoplePerson row)
    {
        var fio = PeopleRules.Clean(row.Fio);
        if (fio.Length == 0 || fio.Length > 255 || row.Post.Length > 128 ||
            row.FioGen.Length > 255 || row.PostGen.Length > 128 || row.Birth.Length > 32)
            throw new ArgumentException("Проверьте ФИО, должность и допустимую длину полей.");
        return row with { Fio = fio, Post = PeopleRules.Clean(row.Post), Birth = PeopleRules.BirthNorm(row.Birth), Selected = false };
    }

    // Same native INSERT for the legacy Add and the new typed candidate.
    // OUTPUT INTO works with installed SQL write guards. Generated ID is the
    // inserted one, never inferred from a name or MAX(id).
    internal static long InsertPersonCore(SqlConnection conn, SqlTransaction tx, PeoplePerson row)
    {
        using var cmd = Command(conn, tx, """
            DECLARE @made TABLE(id bigint NOT NULL);
            INSERT dbo.people(fio,fio_gen,post,post_gen,birth,note,active,created_at,sort_order)
            OUTPUT INSERTED.id INTO @made(id) VALUES(@fio,@fg,@post,@pg,@birth,@note,@active,SYSUTCDATETIME(),@ord);
            IF (SELECT COUNT_BIG(*) FROM @made)<>1 THROW 51007,'Unexpected employee insertion',1;
            SET @id=(SELECT id FROM @made);
            """, ("@fio", row.Fio), ("@fg", row.FioGen), ("@post", row.Post),
            ("@pg", row.PostGen), ("@birth", row.Birth), ("@note", row.Note),
            ("@active", row.Active), ("@ord", row.SortOrder));
        var id=cmd.Parameters.Add("@id",SqlDbType.BigInt);
        id.Direction=ParameterDirection.Output;
        cmd.ExecuteNonQuery();
        var result=SqlInteger.RequireInt64(id.Value);
        if(result<=0) throw new DBConcurrencyException("Нет достоверного ID нового сотрудника.");
        return result;
    }

    public (long Id, string Revision) SavePerson(PeoplePerson row, string expectedRevision)
    {
        row = NormalizePerson(row);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        var key = PeopleRules.PersonKey(row.Fio);
        using (var check = Command(conn, tx, "SELECT id,fio FROM dbo.people WITH (UPDLOCK,HOLDLOCK)"))
        using (var reader = check.ExecuteReader())
            while (reader.Read())
                if (Convert.ToInt64(reader.GetValue(0)) != row.Id && PeopleRules.PersonKey(reader.GetString(1)) == key)
                    throw new InvalidOperationException("Сотрудник с таким ФИО уже существует.");
        long id = row.Id;
        if (id == 0)
        {
            id = InsertPersonCore(conn, tx, row);
        }
        else
        {
            using var cmd = Command(conn, tx, """
                UPDATE dbo.people SET fio=@fio,fio_gen=@fg,post=@post,post_gen=@pg,
                birth=@birth,note=@note,active=@active,sort_order=@ord WHERE id=@id
                """, ("@fio", row.Fio), ("@fg", row.FioGen), ("@post", row.Post),
                ("@pg", row.PostGen), ("@birth", row.Birth),
                ("@note", row.Note), ("@active", row.Active), ("@ord", row.SortOrder), ("@id", row.Id));
            if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Сотрудник удалён другим пользователем.");
        }
        var rev = Bump(conn, tx);
        VerifySavedPerson(conn, tx, row with { Id = id });
        tx.Commit();
        return (id, rev);
    }

    internal static PeopleCar NormalizeCar(PeopleCar row)
    {
        var model = PeopleRules.Clean(row.Model);
        var plate = PeopleRules.Clean(row.Plate).ToUpperInvariant();
        if (model.Length > 128 || plate.Length > 32 || (model.Length == 0 && plate.Length == 0))
            throw new ArgumentException("Укажите марку или госномер (не более 128/32 символов).");
        return row with { Model = model, Plate = plate, Selected = false };
    }

    // One native insert shared by the old Add and the scoped car candidate.
    // OUTPUT INTO preserves the generated identity with installed write guards.
    internal static long InsertCarCore(SqlConnection conn, SqlTransaction tx, PeopleCar row)
    {
        using var cmd = Command(conn, tx, """
            DECLARE @made TABLE(id bigint NOT NULL);
            INSERT dbo.cars(model,plate,note,active,created_at,sort_order)
            OUTPUT INSERTED.id INTO @made(id) VALUES(@model,@plate,@note,@active,SYSUTCDATETIME(),@ord);
            IF (SELECT COUNT_BIG(*) FROM @made)<>1 THROW 51007,'Unexpected car insertion',1;
            SET @id=(SELECT id FROM @made);
            """, ("@model", row.Model), ("@plate", row.Plate), ("@note", row.Note),
            ("@active", row.Active), ("@ord", row.SortOrder));
        var id=cmd.Parameters.Add("@id",SqlDbType.BigInt);
        id.Direction=ParameterDirection.Output;
        cmd.ExecuteNonQuery();
        var result=SqlInteger.RequireInt64(id.Value);
        if(result<=0) throw new DBConcurrencyException("Exact generated car ID missing.");
        return result;
    }

    public (long Id, string Revision) SaveCar(PeopleCar row, string expectedRevision)
    {
        row = NormalizeCar(row);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        var key = PeopleRules.PlateKey(row.Plate);
        if (key.Length != 0)
        {
            using var check = Command(conn, tx, "SELECT id,plate FROM dbo.cars WITH (UPDLOCK,HOLDLOCK)");
            using var reader = check.ExecuteReader();
            while (reader.Read())
                if (Convert.ToInt64(reader.GetValue(0)) != row.Id && PeopleRules.PlateKey(reader.GetString(1)) == key)
                    throw new InvalidOperationException("Автомобиль с таким госномером уже существует.");
        }
        long id = row.Id;
        if (id == 0)
        {
            id = InsertCarCore(conn, tx, row);
        }
        else
        {
            using var cmd = Command(conn, tx,
                "UPDATE dbo.cars SET model=@model,plate=@plate,note=@note,active=@active,sort_order=@ord WHERE id=@id",
                ("@model", row.Model), ("@plate", row.Plate), ("@note", row.Note), ("@active", row.Active),
                ("@ord", row.SortOrder), ("@id", row.Id));
            if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Автомобиль удалён другим пользователем.");
        }
        var rev = Bump(conn, tx);
        VerifySavedCar(conn, tx, row with { Id = id });
        tx.Commit();
        return (id, rev);
    }

    public string SetActive(bool person, long id, bool active, string expectedRevision) =>
        SetActiveBatch(person, new[] { id }, active, expectedRevision);

    private static long[] ValidSelection(IReadOnlyCollection<long> ids, string expectedRevision)
    {
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw new DBConcurrencyException("Нет актуальной ревизии справочника.");
        if (ids.Count == 0 || ids.Count > 50000 || ids.Any(id => id <= 0) ||
            ids.Count != ids.Distinct().Count())
            throw new ArgumentException("Выберите существующие записи без повторений.");
        return ids.ToArray();
    }

    public string SetActiveBatch(bool person, IReadOnlyCollection<long> ids, bool active, string expectedRevision)
    {
        var selected = ValidSelection(ids, expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(_connectionString);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        ApplyActiveCore(conn, tx, person, selected, active);
        var rev = Bump(conn, tx);
        VerifyDirectoryMutation(conn, tx, person, selected, active: active);
        tx.Commit();
        return rev;
    }

    // Caller supplies admission, revision/receipt ordering and COMMIT. The
    // original UPDATE/DML count is shared by the legacy batch and the typed
    // S-01 car active adapter; no transaction or meta.rev is opened here.
    internal static void ApplyActiveCore(SqlConnection conn, SqlTransaction tx, bool person,
        IReadOnlyCollection<long> ids, bool active) =>
        ApplyActiveCore(conn, tx, person, ids.Select(id => (id, active)).ToArray());

    internal static void ApplyActiveCore(SqlConnection conn, SqlTransaction tx, bool person,
        IReadOnlyList<(long Id, bool Active)> values)
    {
        foreach (var (id, active) in values)
        {
            using var cmd = Command(conn, tx,
                "UPDATE dbo." + (person ? "people" : "cars") + " SET active=@active WHERE id=@id",
                ("@active", active), ("@id", id));
            if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Запись больше не существует.");
        }
    }

    public string Reorder(bool person, IReadOnlyList<long> ids, string expectedRevision)
    {
        if (ids.Count != ids.Distinct().Count() || ids.Any(id => id <= 0))
            throw new ArgumentException("Невозможно применить порядок: повторяющиеся или пустые ID.");
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        ApplyDirectoryOrderCore(conn,tx,person,ids.Select((id,i)=>new DirectoryOrderWrite(id,i+1,null)).ToArray());
        var rev = Bump(conn, tx);
        VerifyDirectoryMutation(conn, tx, person, ids, sortOrder: true);
        tx.Commit();
        return rev;
    }

    public string DeleteOrDeactivate(bool person, long id, string expectedRevision) =>
        DeleteOrDeactivateBatch(person, new[] { id }, expectedRevision).Revision;

    public (string Revision, int Deleted, int Deactivated) DeleteOrDeactivateBatch(
        bool person, IReadOnlyCollection<long> ids, string expectedRevision)
    {
        var selected = ValidSelection(ids, expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(_connectionString);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        var removed = new HashSet<long>();
        foreach (var id in selected)
            if (!DeleteOrDeactivateCore(conn, tx, person, id)) removed.Add(id);
        var rev = Bump(conn, tx);
        VerifyDirectoryMutation(conn, tx, person, selected, removed: removed);
        // Triggers on directory mutations or on the revision can add references after the
        // original deletion decision. Verify the whole removed ID set before COMMIT.
        if (removed.Count != 0 && HasDirectoryReferences(conn, tx, person, removed))
            throw new DBConcurrencyException("После удаления появились ссылки в истории допусков; операция отменена.");
        tx.Commit();
        return (rev, removed.Count, selected.Length - removed.Count);
    }

    private static bool DeleteOrDeactivateCore(SqlConnection conn, SqlTransaction tx, bool person, long id)
    {
        // Immutable list/order history protects both legacy and C# reference shapes.
        var used = HasDirectoryReferences(conn, tx, person, [id]);
        ApplyDirectoryDeleteOrDeactivateCore(conn,tx,person,id,used);
        return used;
    }

    // Called only after the scoped writer's positive, held absence proof.
    internal static void DeleteUnreferencedDirectoryCore(SqlConnection conn,SqlTransaction tx,bool person,long id)=>
        ApplyDirectoryDeleteOrDeactivateCore(conn,tx,person,id,used:false);

    private static void ApplyDirectoryDeleteOrDeactivateCore(SqlConnection conn,SqlTransaction tx,bool person,long id,bool used)
    {
        using var cmd = Command(conn, tx,
            (used ? "UPDATE dbo." : "DELETE FROM dbo.") + (person ? "people" : "cars") +
            (used ? " SET active=0 WHERE id=@id" : " WHERE id=@id"),
            ("@id", id));
        if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Запись не найдена.");
    }

    // One bounded input set, and the same exact history predicate for admission
    // and terminal verification. Do not query access history once per removed ID.
    private static bool HasDirectoryReferences(SqlConnection conn, SqlTransaction tx, bool person,
        IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return false;
        using var check = Command(conn, tx, """
            ;WITH wanted AS (
                SELECT id FROM OPENJSON(@ids) WITH (id bigint 'strict $.id')
            ), refs AS (
                SELECT x.person_id AS id FROM dbo.access_lists a
                CROSS APPLY (
                    SELECT person_id FROM OPENJSON(
                        CASE WHEN ISJSON(a.data)=1 THEN a.data ELSE N'{}' END,@lower)
                        WITH (person_id BIGINT '$.id')
                    UNION ALL
                    SELECT person_id FROM OPENJSON(
                        CASE WHEN ISJSON(a.data)=1 THEN a.data ELSE N'{}' END,@upper)
                        WITH (person_id BIGINT '$.Id')
                ) x
                UNION ALL
                SELECT x.id FROM dbo.access_lists a
                CROSS APPLY (VALUES
                    (TRY_CONVERT(BIGINT, JSON_VALUE(
                        CASE WHEN ISJSON(a.data)=1 THEN a.data ELSE N'{}' END,'$.person_id'))),
                    (TRY_CONVERT(BIGINT, JSON_VALUE(
                        CASE WHEN ISJSON(a.data)=1 THEN a.data ELSE N'{}' END,'$.PersonId')))
                ) x(id)
                WHERE @person=1 AND a.kind=N'order'
            )
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM wanted JOIN refs ON refs.id=wanted.id
            ) THEN 1 ELSE 0 END;
            """, ("@person", person), ("@lower", person ? "$.people" : "$.cars"),
            ("@upper", person ? "$.People" : "$.Cars"));
        check.Parameters.Add("@ids", SqlDbType.NVarChar, -1).Value =
            JsonSerializer.Serialize(ids.Select(id => new { id }));
        return SqlInteger.RequireInt64(check.ExecuteScalar()) != 0;
    }

    public PeopleImportResult Import(PeopleImportPreview preview, string expectedRevision)
    {
        if (preview.People.Count + preview.Cars.Count > 50000)
            throw new ArgumentException("Слишком большой импорт: разделите файл на части.");
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        var keys = new Dictionary<string, (long? Id, string? NativeText)>(StringComparer.Ordinal);
        var peopleBefore = new HashSet<long>();
        using (var cmd = Command(conn, tx, "SELECT id,fio FROM dbo.people WITH (UPDLOCK,HOLDLOCK)"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var id = SqlInteger.ReadInt64(r, 0);
                var native = r.GetString(1);
                peopleBefore.Add(id);
                TrackImportTarget(keys, PeopleRules.PersonKey(native), id, native);
            }
        var plates = new Dictionary<string, (long? Id, string? NativeText)>(StringComparer.Ordinal);
        var carsBefore = new HashSet<long>();
        using (var cmd = Command(conn, tx, "SELECT id,plate FROM dbo.cars WITH (UPDLOCK,HOLDLOCK)"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                var id = SqlInteger.ReadInt64(r, 0);
                var native = r.GetString(1);
                carsBefore.Add(id);
                var k = PeopleRules.PlateKey(native);
                if (k.Length > 0) TrackImportTarget(plates, k, id, native);
            }

        var addPeople = new DataTable();
        foreach (var (name, type) in new[] { ("fio", typeof(string)), ("fio_gen", typeof(string)),
            ("post", typeof(string)), ("post_gen", typeof(string)), ("birth", typeof(string)),
            ("note", typeof(string)), ("active", typeof(bool)), ("created_at", typeof(DateTime)),
            ("sort_order", typeof(int)) })
            addPeople.Columns.Add(name, type);
        var addCars = new DataTable();
        foreach (var (name, type) in new[] { ("model", typeof(string)), ("plate", typeof(string)),
            ("note", typeof(string)), ("active", typeof(bool)), ("created_at", typeof(DateTime)),
            ("sort_order", typeof(int)) })
            addCars.Columns.Add(name, type);
        var existingP = 0;
        var existingC = 0;
        var reviewedPeople = new Dictionary<string, (long? Id, string? NativeText)>(StringComparer.Ordinal);
        var newPeopleFields = new Dictionary<string, (string Post, string Birth)>(StringComparer.Ordinal);
        foreach (var row in preview.People)
        {
            var fio = PeopleRules.Clean(row.Fio);
            if (fio.Length == 0 || fio.Length > 255) continue;
            var key = PeopleRules.PersonKey(fio);
            if (reviewedPeople.ContainsKey(key)) continue;
            var post = PeopleRules.Clean(row.Post);
            var birth = PeopleRules.BirthNorm(row.Birth);
            if (post.Length > 128 || birth.Length > 32)
                throw new ArgumentException("Слишком длинное поле в Excel.");
            if (keys.TryGetValue(key, out var found))
            {
                if (found.Id is not long id)
                    throw new InvalidOperationException("Импорт отменён: в справочнике несколько сотрудников с совпадающим ФИО. Проверьте записи в справочнике.");
                // Never overwrite an existing manual value.
                using var update = Command(conn, tx, """
                    UPDATE dbo.people SET active=1,
                    post=CASE WHEN DATALENGTH(post)=0 THEN @post ELSE post END,
                    birth=CASE WHEN DATALENGTH(birth)=0 THEN @birth ELSE birth END WHERE id=@id
                    """, ("@post", post), ("@birth", birth), ("@id", id));
                if (SqlDmlCount.Execute(update) != 1)
                    throw new DBConcurrencyException("Сотрудник больше не существует.");
                existingP++;
                reviewedPeople.Add(key, found);
            }
            else
            {
                addPeople.Rows.Add(fio, "", post, "", birth, "", true, DateTime.UtcNow, 0);
                reviewedPeople.Add(key, (null, fio));
                newPeopleFields.Add(key, (post, birth));
            }
        }
        var reviewedCars = new Dictionary<string, (long? Id, string? NativeText)>(StringComparer.Ordinal);
        foreach (var row in preview.Cars)
        {
            var model = PeopleRules.Clean(row.Model);
            var plate = PeopleRules.Clean(row.Plate).ToUpperInvariant();
            if (model.Length > 128 || plate.Length > 32 || (model.Length == 0 && plate.Length == 0))
                continue;
            var key = PeopleRules.PlateKey(plate);
            // Empty plates cannot be reliably matched by identity; don't create duplicates
            // from repeated inputs with no unique identifier.
            if (key.Length == 0 || reviewedCars.ContainsKey(key)) continue;
            if (plates.TryGetValue(key, out var found))
            {
                if (found.Id is not long id)
                    throw new InvalidOperationException("Импорт отменён: в справочнике несколько автомобилей с совпадающим госномером. Проверьте записи в справочнике.");
                using var update = Command(conn, tx, "UPDATE dbo.cars SET active=1 WHERE id=@id", ("@id", id));
                if (SqlDmlCount.Execute(update) != 1)
                    throw new DBConcurrencyException("Автомобиль больше не существует.");
                existingC++;
                reviewedCars.Add(key, found);
            }
            else
            {
                addCars.Rows.Add(model, plate, "", true, DateTime.UtcNow, 0);
                reviewedCars.Add(key, (null, plate));
            }
        }
        InsertImportedPeople(conn, tx, addPeople);
        Bulk(conn, tx, "dbo.cars", addCars);
        if (addPeople.Rows.Count + addCars.Rows.Count + existingP + existingC > 0)
            Bump(conn, tx);
        // Confirm the INSERT output and the terminal rows under the original
        // directory locks, after DML/revision triggers and before COMMIT.
        var (personIds, carIds) = ConfirmImportIdentities(conn, tx,
            reviewedPeople, peopleBefore, reviewedCars, carsBefore, newPeopleFields);
        var result = new PeopleImportResult(addPeople.Rows.Count, existingP, addCars.Rows.Count, existingC)
        { PeopleIds = personIds, CarIds = carIds };
        tx.Commit();
        return result;
    }

    private static void TrackImportTarget(Dictionary<string, (long? Id, string? NativeText)> targets,
        string key, long id, string nativeText)
    {
        // Keep ambiguous keys in the index, but reject only when the workbook references one.
        if (!targets.TryAdd(key, (id, nativeText))) targets[key] = (null, null);
    }

    private static void InsertImportedPeople(SqlConnection conn, SqlTransaction tx, DataTable data)
    {
        if (data.Rows.Count == 0) return;
        // Use the physical column types and collation, not tempdb defaults.
        Execute(conn, tx, """
            SELECT TOP (0) IDENTITY(int,1,1) AS ordinal,fio,fio_gen,post,post_gen,birth,note,active,created_at,sort_order
            INTO #people_import_stage FROM dbo.people;
            CREATE UNIQUE CLUSTERED INDEX ix_people_import_stage ON #people_import_stage(ordinal);
            SELECT TOP (0) CONVERT(bigint,id) AS id,fio INTO #people_import_made FROM dbo.people;
            CREATE UNIQUE CLUSTERED INDEX ix_people_import_made ON #people_import_made(id);
            """);
        Bulk(conn, tx, "#people_import_stage", data);
        // Keep 500-row business insert batches (including trigger execution and
        // constraint checking) without 50,000 individual client commands.
        using var insert = Command(conn, tx, """
            SET NOCOUNT ON;
            DECLARE @offset int=0, @count int=(SELECT COUNT(*) FROM #people_import_stage);
            WHILE @offset < @count
            BEGIN
                INSERT dbo.people(fio,fio_gen,post,post_gen,birth,note,active,created_at,sort_order)
                OUTPUT INSERTED.id,INSERTED.fio INTO #people_import_made(id,fio)
                SELECT TOP (500) fio,fio_gen,post,post_gen,birth,note,active,created_at,sort_order
                FROM #people_import_stage WHERE ordinal > @offset AND ordinal <= @offset + 500
                ORDER BY ordinal;
                SET @offset += 500;
            END;
            """);
        insert.CommandTimeout = 120;
        insert.ExecuteNonQuery();
    }

    private static void Bulk(SqlConnection conn, SqlTransaction tx, string table, DataTable data)
    {
        if (data.Rows.Count == 0) return;
        // Cars still use a direct business-table bulk import and must not skip
        // installed write guards (including on privileged legacy sessions).
        using var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers, tx)
        {
            DestinationTableName = table, BatchSize = 500, BulkCopyTimeout = 120
        };
        foreach (DataColumn column in data.Columns)
            copy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        copy.WriteToServer(data);
    }

    public AccessSite Site(long objectId, CancellationToken token = default)
    {
        using var conn = Open(token);
        return ReadSite(conn, objectId, token);
    }

    private static AccessSite ReadSite(SqlConnection conn, long objectId, CancellationToken token)
    {
        using var cmd = Command(conn, null, """
            SELECT o.id,o.name,o.address,o.site_full,o.work_title,o.folder,
            COALESCE(NULLIF(o.cust_org,N''),o.customer),
            ISNULL((SELECT TOP(1) c.number FROM dbo.contracts c
                WHERE c.object_id=o.id AND c.kind IN (N'main',N'dop',N'kp')
                ORDER BY CASE c.kind WHEN N'main' THEN 0 WHEN N'dop' THEN 1 ELSE 2 END,c.id),N''),
            ISNULL((SELECT TOP(1) c.date FROM dbo.contracts c
                WHERE c.object_id=o.id AND c.kind IN (N'main',N'dop',N'kp')
                ORDER BY CASE c.kind WHEN N'main' THEN 0 WHEN N'dop' THEN 1 ELSE 2 END,c.id),N'')
            FROM dbo.objects o WHERE o.id=@id
            """, ("@id", objectId));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var found = r.Read();
        token.ThrowIfCancellationRequested();
        if (!found) throw new InvalidOperationException("Объект не найден.");
        return new AccessSite(Convert.ToInt64(r.GetValue(0)), r.GetString(1), r.GetString(2), r.GetString(3),
            r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetString(8));
    }

    public IReadOnlyList<AccessCompany> Companies(CancellationToken token = default)
    {
        using var conn = Open(token);
        return ReadCompanies(conn, token);
    }

    private static IReadOnlyList<AccessCompany> ReadCompanies(SqlConnection conn, CancellationToken token)
    {
        using var cmd = Command(conn, null,
            "SELECT id,name,address,inn_kpp,signer_post,signer_name FROM dbo.companies ORDER BY [order],id");
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<AccessCompany>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new AccessCompany(Convert.ToInt64(r.GetValue(0)), r.GetString(1), r.GetString(2),
                r.GetString(3), r.GetString(4), r.GetString(5)));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    public IReadOnlyList<AccessHistory> History(long objectId, string kind, CancellationToken token = default)
    {
        if (kind is not ("list" or "order")) throw new ArgumentException("Недопустимый тип истории.");
        using var conn = Open(token);
        return ReadHistory(conn, objectId, kind, token);
    }

    private static IReadOnlyList<AccessHistory> ReadHistory(SqlConnection conn, long objectId, string kind, CancellationToken token)
    {
        using var cmd = Command(conn, null, """
            SELECT a.id,a.object_id,a.kind,a.created_at,a.[file],a.[user],a.[data]
            FROM dbo.access_lists a INNER JOIN dbo.objects o ON o.id=a.object_id
            WHERE a.object_id=@oid AND a.kind=@kind ORDER BY a.id DESC
            """, ("@oid", objectId), ("@kind", kind));
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<AccessHistory>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new AccessHistory(Convert.ToInt64(r.GetValue(0)), Convert.ToInt64(r.GetValue(1)), r.GetString(2), r.GetDateTime(3),
                r.GetString(4), r.GetString(5), r.GetString(6)));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    // A replay of an export token must identify the very same immutable receipt.
    internal static bool MatchesExportReceipt(string storedFile, string storedPayload,
        string file, string payload) =>
        string.Equals(storedFile, file, StringComparison.Ordinal) &&
        string.Equals(storedPayload, payload, StringComparison.Ordinal);

    // The same exact receipt contract is used for replay, terminal proof and recovery.
    internal static long? ReadMatchingExportReceipt(IDataReader reader, long objectId, string kind,
        string file, string payloadJson, long? expectedId = null)
    {
        if (!reader.Read()) return MatchExpectedId(null);
        var id = SqlInteger.ReadInt64(reader, 0);
        if (id <= 0 || reader.IsDBNull(1) || reader.IsDBNull(2) ||
            SqlInteger.ReadInt64(reader, 1) != objectId ||
            !string.Equals(reader.GetString(2), kind, StringComparison.Ordinal) ||
            reader.IsDBNull(3) || reader.IsDBNull(4) ||
            !MatchesExportReceipt(reader.GetString(3), reader.GetString(4), file, payloadJson))
            throw new InvalidOperationException("Идентификатор экспорта относится к другому файлу или снимку. Повтор запрещён.");
        if (reader.Read() || reader.NextResult())
            throw new InvalidOperationException("Обнаружены дубли записи экспорта. Проверьте историю.");
        return MatchExpectedId(id);

        long? MatchExpectedId(long? actual)
        {
            if (expectedId.HasValue && actual != expectedId)
                throw new DBConcurrencyException("Не подтверждена точная запись экспорта.");
            return actual;
        }
    }

    private static long? FindExportReceipt(SqlConnection conn, SqlTransaction? tx, long objectId,
        string kind, string file, string payloadJson, Guid operationId, long? expectedId = null,
        string? ownedListRange = null)
    {
        if (ownedListRange is not null && (kind != "list" || tx is null))
            throw new ArgumentException("Owned list range requires a list write transaction.");
        var hints = ownedListRange is null ? (tx is null ? "WITH (READCOMMITTEDLOCK)" : "WITH (UPDLOCK,HOLDLOCK)") :
            SqlCatalogFillWorkRanges.Seek(ownedListRange, "object_id", hold: true)
                .Replace("WITH (", "WITH (UPDLOCK,", StringComparison.Ordinal);
        using var cmd = Command(conn, tx, $$"""
            SELECT TOP (2) id,object_id,kind,[file],[data] FROM dbo.access_lists {{hints}}
            WHERE object_id=@oid AND kind=@kind AND
            JSON_VALUE(CASE WHEN ISJSON([data])=1 THEN [data] ELSE N'{}' END, '$.OperationId')=@operation
            """, ("@oid", objectId), ("@kind", kind), ("@operation", operationId.ToString()));
        using var reader = cmd.ExecuteReader();
        return ReadMatchingExportReceipt(reader, objectId, kind, file, payloadJson, expectedId);
    }

    /// <summary>
    /// Called only AFTER file creation and validation. OperationId makes a retry detectable
    /// after an uncertain COMMIT; callers must not blindly run the export a second time.
    /// </summary>
    public (long Id, string Revision) RegisterExport(long objectId, string kind, string file,
        string payloadJson, Guid operationId, string expectedRevision, string? rememberSite = null)
    {
        var registration = new ExportRegistration(objectId, kind, file, payloadJson, operationId, rememberSite);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        AppLock(conn, tx);
        CheckRevision(conn, tx, expectedRevision);
        var (id, existing) = registration.Apply(conn, tx);
        if (existing) return (id, expectedRevision);
        var rev = Bump(conn, tx);
        registration.RequireRegisteredExport(conn, tx, id);
        tx.Commit();
        return (id, rev);
    }

    // One prepared command for both kinds; caller owns admission, transaction and final proof.
    internal sealed class ExportRegistration
    {
        private readonly long objectId;
        private readonly string kind, file, payloadJson;
        private readonly Guid operationId;
        private readonly string? rememberSite;

        internal ExportRegistration(long objectId, string kind, string file, string payloadJson,
            Guid operationId, string? rememberSite)
        {
            if (kind is not ("list" or "order") || operationId == Guid.Empty)
                throw new ArgumentException("Неизвестный тип экспорта или пустой идентификатор операции.");
            if (kind == "list" && !File.Exists(file))
                throw new IOException("Файл списка не создан; запись в историю запрещена.");
            if (kind == "order" && !Directory.Exists(file))
                throw new IOException("Папка приказов отсутствует; запись в историю запрещена.");
            using var doc = JsonDocument.Parse(payloadJson);
            if (kind == "order")
            {
                if (!doc.RootElement.TryGetProperty("Files", out var files) ||
                    files.ValueKind != JsonValueKind.Array || files.GetArrayLength() == 0)
                    throw new ArgumentException("В документе приказов отсутствует перечень файлов.");
                foreach (var name in files.EnumerateArray())
                {
                    var generated = name.GetString();
                    if (string.IsNullOrWhiteSpace(generated) || !File.Exists(generated) ||
                        !string.Equals(Path.GetExtension(generated), ".docx", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Не все Word-файлы созданы; журнал приказов не изменён.");
                }
            }
            if (!doc.RootElement.TryGetProperty("OperationId", out var op) ||
                !Guid.TryParse(op.GetString(), out var parsed) || parsed != operationId)
                throw new ArgumentException("Операция не соответствует неизменяемому snapshot.");
            (this.objectId, this.kind, this.file, this.payloadJson, this.operationId, this.rememberSite)
                = (objectId, kind, file, payloadJson, operationId, rememberSite);
        }

        internal (long Id, bool Existing) Apply(SqlConnection conn, SqlTransaction tx, string? ownedListRange = null)
        {
            CheckObject(conn, tx, objectId);
            var existingId = FindExportReceipt(conn, tx, objectId, kind, file, payloadJson, operationId, ownedListRange: ownedListRange);
            if (existingId.HasValue)
                return (existingId.Value, true);
            if (kind == "order" && !string.IsNullOrWhiteSpace(rememberSite))
            {
                var siteName = PeopleRules.Clean(rememberSite);
                if (siteName.Length > 4000)
                    throw new ArgumentException("Полное название стройки слишком длинное.");
                Execute(conn, tx, """
                    UPDATE dbo.objects SET site_full=@site
                    WHERE id=@id AND NULLIF(LTRIM(RTRIM(site_full)),N'') IS NULL
                    """, ("@site", siteName), ("@id", objectId));
            }
            using var insert = Command(conn, tx, """
                DECLARE @made TABLE(id bigint NOT NULL);
                INSERT dbo.access_lists(object_id,kind,created_at,[user],[file],[data])
                OUTPUT INSERTED.id INTO @made(id)
                VALUES(@oid,@kind,SYSUTCDATETIME(),@user,@path,@json);
                SET @id = (SELECT id FROM @made);
                """, ("@oid", objectId), ("@kind", kind), ("@user", Environment.UserName),
                ("@path", file), ("@json", payloadJson));
            var id = insert.Parameters.Add("@id", SqlDbType.BigInt);
            id.Direction = ParameterDirection.Output;
            insert.ExecuteNonQuery();
            return (SqlInteger.RequireInt64(id.Value), false);
        }

        // OUTPUT is pre-trigger. Recheck the immutable receipt and generated identity after the caller's last DML.
        internal void RequireRegisteredExport(SqlConnection conn, SqlTransaction tx, long id, string? ownedListRange = null) =>
            FindExportReceipt(conn, tx, objectId, kind, file, payloadJson, operationId, expectedId: id, ownedListRange: ownedListRange);
    }

    public bool WasRegistered(long objectId, string kind, string file, string payloadJson, Guid operationId) =>
        FindRegisteredExport(objectId, kind, file, payloadJson, operationId).HasValue;

    public long? FindRegisteredExport(long objectId, string kind, string file, string payloadJson, Guid operationId)
    {
        if (kind is not ("list" or "order") || operationId == Guid.Empty)
            throw new ArgumentException("Неизвестный тип экспорта или пустой идентификатор операции.");
        if (System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("Подтверждение регистрации требует независимого чтения после COMMIT.");
        using var conn = Open();
        return FindExportReceipt(conn, null, objectId, kind, file, payloadJson, operationId);
    }
}
