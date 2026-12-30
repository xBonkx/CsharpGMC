using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact old IDs that would disappear or be reassigned by the
/// restricted trash workflow. A document snapshot does not own its object.</summary>
public sealed class TrashDependencyScope
{
    private readonly HashSet<long> _objects, _contracts, _agreements;
    private TrashDependencyScope(HashSet<long> objects, HashSet<long> contracts, HashSet<long> agreements)
    {
        _objects = objects; _contracts = contracts; _agreements = agreements;
    }

    public static TrashDependencyScope FromSnapshot(JsonElement snapshot)
    {
        HashSet<long> Ids(string section) => snapshot.TryGetProperty(section, out var rows)
            ? rows.EnumerateArray().Select(row => row.GetProperty("id").GetInt64()).ToHashSet()
            : [];
        return new(Ids("objects"), Ids("contracts"), Ids("agreements"));
    }

    internal bool OwnsObject => _objects.Count != 0;
    internal long? SingleObject => _objects.Count == 1 ? _objects.Single() : null;
    internal bool OwnsDocument => _contracts.Count != 0;
    internal bool OwnsAgreement => _agreements.Count != 0;
    public bool MatchesObject(long? id) => id is long value && _objects.Contains(value);
    public bool MatchesDocument(long? id) => id is long value && _contracts.Contains(value);
    public bool MatchesAgreement(long? id) => id is long value && _agreements.Contains(value);

    // Letters and PTO use PascalCase in persisted JSON and read case-insensitively.
    // Accept the historical snake_case spelling too; never ignore an ambiguous,
    // malformed or nonintegral context that cannot be classified safely.
    public bool MatchesPayload(string payload)
    {
        using var doc = JsonDocument.Parse(payload);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Некорректный архивный JSON.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool match = false;
        foreach (var field in doc.RootElement.EnumerateObject())
        {
            var key = field.Name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
            if (key is not ("objectid" or "contractid" or "agreementid")) continue;
            if (!seen.Add(key)) throw new InvalidDataException("Неоднозначная ссылка архивного JSON.");
            if (field.Value.ValueKind == JsonValueKind.Null) continue;
            if (field.Value.ValueKind != JsonValueKind.Number ||
                !field.Value.TryGetInt64(out var id) || id <= 0)
                throw new InvalidDataException("Некорректный ID архивной ссылки.");
            match |= key switch
            {
                "objectid" => MatchesObject(id),
                "contractid" => MatchesDocument(id),
                _ => MatchesAgreement(id)
            };
        }
        return match;
    }
}

public static partial class SqlServerTrash
{
    private sealed record DependencyTable(string Name, string Label, bool ObjectOnly,
        string Projection, int ObjectIndex = -1, int DocumentIndex = -1,
        int AgreementIndex = -1, int PayloadIndex = -1);

    // These are independently stored archives, without the FK guarantees of
    // DumpContracts. Historical versions matter even if a current row is gone.
    // No archive, PDF or UNC path is opened, rewritten or deleted here.
    private static readonly DependencyTable[] ExternalDependencyTables =
    [
        new("gmc_letters", "письма", false, "payload_json", PayloadIndex: 0),
        new("gmc_letter_history", "история писем", false, "payload_json", PayloadIndex: 0),
        new("gmc_pto_packages", "комплекты ПТО", false, "object_id,contract_id,payload_json",
            ObjectIndex: 0, DocumentIndex: 1, PayloadIndex: 2),
        new("gmc_pto_history", "история ПТО", false, "object_id,payload_json",
            ObjectIndex: 0, PayloadIndex: 1),
        new("gmc_pto_object_profiles", "реквизиты ПТО", true, "object_id", ObjectIndex: 0),
        new("gmc_pto_releases", "выпуски ПТО", true, "object_id", ObjectIndex: 0),
        new("gmc_passports", "паспорта", true, "object_id", ObjectIndex: 0),
        new("gmc_passport_history", "история паспортов", true, "object_id", ObjectIndex: 0),
        new("gmc_passport_exports", "экспорт паспортов", true, "object_id", ObjectIndex: 0),
        new("agreement_migration_links", "история юридических привязок", false,
            "document_id,agreement_id", DocumentIndex: 0, AgreementIndex: 1)
    ];

    // Only physical object_id projections below are admitted as reviewed soft references;
    // a new unrelated module or an unreviewed external table must disable protected deletion.
    internal static readonly string ExternalObjectTableSql=string.Join(",",ExternalDependencyTables
        .Where(t=>t.ObjectIndex>=0).Select(t=>"N'"+t.Name+"'"));

    // Legal cards and estimates can point to the same company. Verify each
    // typed directory key once across the entire snapshot.
    internal static IReadOnlyDictionary<string, long[]> DirectoryReferences(JsonElement snapshot)
    {
        IEnumerable<long> Keys(string section, string column) =>
            snapshot.TryGetProperty(section, out var rows)
                ? rows.EnumerateArray().Where(row => row.TryGetProperty(column, out var id) &&
                    id.ValueKind != JsonValueKind.Null).Select(row => row.GetProperty(column).GetInt64())
                : [];
        return new Dictionary<string, long[]>
        {
            ["companies"] = Keys("contracts", "company_id").Concat(Keys("agreements", "company_id")).Distinct().Order().ToArray(),
            ["catalog_items"] = Keys("positions", "catalog_item_id").Distinct().Order().ToArray(),
            ["suppliers"] = Keys("positions", "supplier_id").Concat(Keys("procurement", "supplier_id")).Distinct().Order().ToArray()
        };
    }

    private static HashSet<(string Table, long Id)> RequireNoExternalDependencies(
        SqlConnection conn, SqlTransaction tx, JsonElement snapshot,bool typedDependency=false)
    {
        var verified = new HashSet<(string Table, long Id)>();
        // Under the scoped READ COMMITTED writer, retain shared protection
        // on the exact directory keys until commit. Legacy SERIALIZABLE
        // already retains these locks. No transaction-wide isolation change.
        var hint = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH (HOLDLOCK)" : "";
        foreach (var (table, ids) in DirectoryReferences(snapshot))
        {
            var label = table switch
            {
                "companies" => "организация",
                "catalog_items" => "позиция справочника",
                "suppliers" => "поставщик",
                _ => throw new InvalidDataException("Неизвестный справочник корзины.")
            };
            foreach (var batch in ids.Chunk(256))
            {
                using var command = new SqlCommand { Connection = conn, Transaction = tx };
                var names = new string[batch.Length];
                for (var i = 0; i < batch.Length; i++)
                {
                    names[i] = "@id" + i;
                    command.Parameters.Add(names[i], SqlDbType.BigInt).Value = batch[i];
                }
                command.CommandText = $"SELECT id FROM dbo.[{table}]{hint} WHERE id IN ({string.Join(",", names)})";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (!verified.Add((table, SqlInteger.ReadInt64(reader, 0))))
                        throw new InvalidDataException("Неоднозначная ссылка справочника корзины.");
                if (reader.NextResult()) throw new InvalidDataException("Неоднозначный результат проверки справочника.");
                foreach (var id in batch)
                    if (!verified.Contains((table, id)))
                        throw TrashExternalReferenceFailure($"Отсутствует {label} (ID {id}). Удаление или восстановление отменено.",typedDependency);
            }
        }
        var scope = TrashDependencyScope.FromSnapshot(snapshot);
        if (!scope.OwnsObject && !scope.OwnsDocument && !scope.OwnsAgreement) return verified;

        // Coordinate absent optional module tables with their existing schema
        // writers. SERIALIZABLE/HOLDLOCK also keeps the scanned table ranges
        // stable until capture/delete, restore or forget commits.
        foreach (var resource in new[] { "GMC.Letters.Schema", "GMC.PTO.Schema", "GMC.Passports.Schema" })
        {
            using var schema = new SqlCommand("""
                DECLARE @result int;
                EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Shared',
                    @LockOwner='Transaction',@LockTimeout=15000;
                SELECT @result;
                """, conn, tx);
            schema.Parameters.Add("@resource", SqlDbType.NVarChar, 255).Value = resource;
            if (SqlInteger.RequireInt64(schema.ExecuteScalar()) < 0)
                throw new TimeoutException("Не удалось проверить зависимости корзины.");
        }

        foreach (var table in ExternalDependencyTables)
        {
            if (table.ObjectOnly && !scope.OwnsObject) continue;
            long? nativeOwner = table is { ObjectOnly: true, Projection: "object_id", ObjectIndex: 0,
                DocumentIndex: -1, AgreementIndex: -1, PayloadIndex: -1 } ? scope.SingleObject : null;
            // All identifiers in this query come exclusively from the closed
            // list above. The metadata test itself is parameterized.
            using (var exists = new SqlCommand(nativeOwner.HasValue ? """
                SELECT CASE WHEN OBJECT_ID(@table,N'U') IS NULL THEN NULL
                    WHEN EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(@table,N'U')
                      AND name=N'object_id' AND system_type_id=TYPE_ID(N'bigint') AND user_type_id=system_type_id
                      AND max_length=8 AND is_computed=0) THEN 1 ELSE 0 END;
                """ : "SELECT OBJECT_ID(@table,N'U')", conn, tx))
            {
                exists.Parameters.Add("@table", SqlDbType.NVarChar, 128).Value = "dbo." + table.Name;
                var shape = exists.ExecuteScalar();
                if (shape is null or DBNull) continue;
                if (nativeOwner.HasValue && !Equals(shape, 1)) nativeOwner = null; // retain the original decoder
            }
            // This native BIGINT is the whole relation: one matching row proves a dependency.
            // Return 0/1 rows, retaining HOLDLOCK; without a leading index SQL may still scan.
            // JSON archives and any nonstandard column shape retain the complete decoder.
            RequireNoExternalDependencyRows(conn,tx,scope,table,nativeOwner," WITH (HOLDLOCK)",typedDependency:typedDependency);
        }
        return verified;
    }

    // More conservative than the ordinary transfer's native history check:
    // keep the ORIGINAL archive dependency checks, all shared schema locks
    // and HOLDLOCK ranges for both object owners and every legal/document ID.
    // No special cases, parser changes, skipped histories or data writes.
    internal static void RequireNoIncomingLegalTransferArchive(SqlConnection conn,SqlTransaction tx,
        long source,long destination,IReadOnlyList<long> documents,IReadOnlyList<long> agreements)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            source<=0 || destination<=0 || source==destination ||
            documents.Count is <1 or >SqlWriteScopeLocks.MaxDomainRequests ||
            documents.Any(id=>id<=0) || documents.Distinct().Count()!=documents.Count ||
            agreements.Count is <1 or >2 || agreements.Any(id=>id<=0) || agreements.Distinct().Count()!=agreements.Count)
            throw new SqlWriteDependencyException("Не подтверждён состав приложения для проверки архива.");
        var snapshot=JsonSerializer.SerializeToElement(new
        {
            objects=new[] {new {id=source},new {id=destination}},
            contracts=documents.Select(id=>new {id}).ToArray(),
            agreements=agreements.Select(id=>new {id}).ToArray()
        });
        try { _=RequireNoExternalDependencies(conn,tx,snapshot,typedDependency:true); }
        catch(InvalidDataException error)
        { throw new SqlWriteDependencyException("Не подтверждено отсутствие связей в архиве переноса: "+error.Message); }
    }

    // Only the exact own-copy inverse calls this after its full schema proof.
    // It owns exclusive Contract.Identity; the admitted letter draft holds
    // shared Contract.Identity, preserves the owner and only appends history.
    // Legacy writes are fenced by the runtime. No letter range locks are
    // needed until COMMIT for unrelated owners; inspect both archives strictly.
    internal static void RequireNoIncomingCopyLetterOwners(SqlConnection conn,SqlTransaction tx,long contract)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.Serializable || contract<=0)
            throw new InvalidOperationException("Не подтверждён владелец копии КП.");
        var scope=TrashDependencyScope.FromSnapshot(JsonSerializer.SerializeToElement(new { contracts=new[] { new { id=contract } } }));
        try
        {
            foreach(var table in ExternalDependencyTables.Where(t=>t.Name is "gmc_letters" or "gmc_letter_history"))
                RequireNoExternalDependencyRows(conn,tx,scope,table,null," WITH (READCOMMITTEDLOCK)", " ORDER BY id");
        }
        catch(Exception error) when(error is JsonException or InvalidDataException or InvalidOperationException)
        { throw new SqlWriteDependencyException("Отмена копии КП: не подтверждено отсутствие связей с письмами. " + error.Message); }
    }

    internal static InvalidOperationException TrashExternalReferenceFailure(string message,bool typedDependency)=>
        typedDependency ? new SqlWriteDependencyException(message) : new InvalidOperationException(message);

    internal static bool MatchExternalTrashPayload(TrashDependencyScope scope,string payload,bool typedDependency)
    {
        try { return scope.MatchesPayload(payload); }
        catch(JsonException error) when(typedDependency)
        {
            // A malformed saved archive is a known failed dependency proof;
            // this translates no SQL operation, timeout, or unknown COMMIT.
            throw new SqlWriteDependencyException("Некорректный архивный JSON: "+error.Message);
        }
    }

    private static void RequireNoExternalDependencyRows(SqlConnection conn,SqlTransaction tx,
        TrashDependencyScope scope,DependencyTable table,long? nativeOwner,string hint,string order="",bool typedDependency=false)
    {
        using var check = new SqlCommand(nativeOwner.HasValue
            ? $"SELECT TOP(1) object_id FROM dbo.[{table.Name}]{hint} WHERE object_id=@owner"
            : $"SELECT {table.Projection} FROM dbo.[{table.Name}]{hint}{order}", conn, tx);
        if (nativeOwner is long ownerId) check.Parameters.Add("@owner", SqlDbType.BigInt).Value = ownerId;
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            long? Id(int index) => index < 0 || reader.IsDBNull(index)
                ? null : SqlInteger.ReadInt64(reader, index);
            bool referenced = scope.MatchesObject(Id(table.ObjectIndex)) ||
                scope.MatchesDocument(Id(table.DocumentIndex)) ||
                scope.MatchesAgreement(Id(table.AgreementIndex));
            if (!referenced && table.PayloadIndex >= 0)
            {
                if (reader.IsDBNull(table.PayloadIndex))
                    throw new InvalidDataException("Отсутствует архивный JSON: " + table.Label);
                referenced = MatchExternalTrashPayload(scope,reader.GetString(table.PayloadIndex),typedDependency);
            }
            if (referenced)
                throw TrashExternalReferenceFailure("Есть связанные записи: " + table.Label +
                    ". Удаление или восстановление со сменой ID требует отдельной процедуры.",typedDependency);
        }
    }
}
