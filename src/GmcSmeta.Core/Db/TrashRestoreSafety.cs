using System.Text.Json;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Conservative preflight for restoring *open* KP / non-archived objects only.
/// No mutation is allowed when a snapshot carries signed/issued/linked history or
/// a foreign key that could be silently nulled by the legacy restore algorithm.
/// This is not a replacement for server-side role checks in the same transaction.
/// </summary>
public static class TrashRestoreSafety
{
    private static readonly string[] ProtectedSections =
    [
        "acts", "act_lines", "shipments", "shipment_lines", "movements",
        "procurement", "smr_costs", "spec_revisions", "attachments",
        "access_lists", "contract_links", "price_links", "metal_links", "agreement_files"
    ];

    // SQL snapshot decoding resolves column names without regard to case,
    // but JsonElement.TryGetProperty is case-sensitive. Require canonical
    // names for fields used by the preflight, and reject ambiguous duplicates.
    private static readonly HashSet<string> GuardedColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "archived", "locked", "kind", "object_id", "contract_id", "system_id", "position_id",
        "parent_id", "stage_of", "stage_rest", "stage_sys_src", "stage_src",
        "agreement_id", "annex_number", "company_id", "base_contract_id",
        "catalog_item_id", "supplier_id"
    };

    public static void ValidateSnapshot(JsonElement root, string kind, bool allowStage = false,
        bool allowStageAgreement = false)
        => ValidateSnapshotCore(root, kind, allowStage, allowStageAgreement, emptyRestSource: null);

    internal const string EmptyRestMarker = "s1_empty_rest_v1";

    // An ordinary/legacy call never opts into this shape. A marker alone is
    // not authority: the caller supplies the source witness of its own delete.
    internal static void ValidateEmptyRestSnapshot(JsonElement root, string source) =>
        ValidateSnapshotCore(root, "contract", allowStage: true, allowStageAgreement: true, emptyRestSource: source);

    internal const string ProcurementKpMarker = "s1_kp_procurement_v1";
    internal const string LegacyAreaKpMarker = "s1_kp_legacy_area_v1";

    internal static void ValidatePopulatedKpCapture(JsonElement root, bool withProcurement = false,
        bool marked = false, bool legacyArea = false) =>
        ValidateSnapshotCore(root, "contract", allowStage: false, allowStageAgreement: false,
            emptyRestSource: null, typedDependency: true, withProcurement: withProcurement, marked: marked, legacyArea: legacyArea);

    private static void ValidateSnapshotCore(JsonElement root, string kind, bool allowStage, bool allowStageAgreement,
        string? emptyRestSource, bool typedDependency = false, bool withProcurement = false, bool marked = false, bool legacyArea = false)
    {
        InvalidOperationException Dependency(string message) => typedDependency ?
            new SqlWriteDependencyException(message) : new InvalidOperationException(message);
        if (root.ValueKind != JsonValueKind.Object || kind is not ("object" or "contract"))
            throw new InvalidDataException("Недопустимый снимок корзины.");

        var reviewedMarker=withProcurement ? ProcurementKpMarker : legacyArea ? LegacyAreaKpMarker : null;
        if (withProcurement && legacyArea || marked && reviewedMarker is null || reviewedMarker is not null &&
            (kind != "contract" || allowStage || emptyRestSource is not null ||
             root.TryGetProperty(reviewedMarker,out _)!=marked))
            throw new InvalidDataException("Некорректный проверяемый снимок КП.");
        var protectedRows = ProtectedSections.Where(section => !withProcurement || section != "procurement")
            .Select(section => (Section: section, Count: Rows(root, section).Count))
            .Where(item => item.Count > 0).ToArray();
        if (protectedRows.Length > 0)
            throw Dependency("Нельзя восстановить связанные данные: " +
                string.Join("; ", protectedRows.Select(item => $"{ProtectedSectionLabel(item.Section)} — {item.Count}")) +
                ". Требуется отдельная процедура удаления.");

        // Forward schema changes must never be dropped silently by the restore loop.
        // Only explicitly supported, independent table groups may contain rows.
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "objects", "contracts", "systems", "positions", "agreements", "kp_source_links"
        };
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
        {
            if (!seen.Add(field.Name))
                throw new InvalidDataException("Повтор раздела корзины.");
            if (kind == "object" && field.Name == SqlServerTrash.SavedFolderMode.Section)
            {
                _ = SqlServerTrash.SavedFolderMode.Decode(root);
                continue;
            }
            if (emptyRestSource is not null && field.Name == EmptyRestMarker) continue;
            if (marked && field.Name == reviewedMarker) continue;
            if (allowed.Contains(field.Name) || ProtectedSections.Contains(field.Name, StringComparer.Ordinal))
                continue;
            // Reject even empty unknown groups: a schema change requires a reviewed
            // restore implementation, not silent best-effort omission.
            throw new InvalidDataException("Неизвестный раздел корзины: " + field.Name);
        }

        var objects = Rows(root, "objects");
        var contracts = Rows(root, "contracts");
        var systems = Rows(root, "systems");
        var positions = Rows(root, "positions");
        if (kind == "object" && objects.Count != 1 ||
            kind == "contract" && (objects.Count != 0 || contracts.Count != 1))
            throw new InvalidDataException("Количество корневых записей не совпадает.");

        var linkedStage = allowStage && kind == "contract" && HasReference(contracts[0], "stage_of");
        if (emptyRestSource is not null)
        {
            var stage = contracts[0];
            string[] empty = ["systems", "positions", "procurement", "movements", "acts", "act_lines", "shipment_lines",
                "smr_costs", "attachments", "spec_revisions", "contract_links", "price_links"];
            if (!linkedStage || emptyRestSource.Length != 64 || !emptyRestSource.All(char.IsAsciiHexDigit) ||
                !TryText(root, EmptyRestMarker, out var saved) || saved != emptyRestSource || seen.Count != empty.Length + 2 ||
                empty.Any(k => !root.TryGetProperty(k, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != 0) ||
                stage.GetProperty("stage_rest").ValueKind != JsonValueKind.True || stage.GetProperty("locked").ValueKind != JsonValueKind.True ||
                stage.GetProperty("stage_sum").ValueKind != JsonValueKind.Null ||
                !TryText(stage, "locked_by", out var lockOwner) || lockOwner != SqlServerStages.RestAutomaticLockOwner ||
                !stage.GetProperty("locked_at").TryGetDateTime(out _))
                throw new InvalidDataException("Снимок не подтверждает пустой штатно заблокированный остаток.");
        }
        var objectIds = Ids(objects);
        var legalCards = Rows(root, "agreements");
        _ = Ids(legalCards);
        foreach (var legal in legalCards)
        {
            if (kind != "object") throw new InvalidDataException("Договор должен восстанавливаться вместе со своим объектом.");
            MustReference(legal, "object_id", objectIds);
            if (HasReference(legal, "company_id")) RequirePositiveReference(legal, "company_id");
            if (!IsFalse(legal, "archived"))
                throw new InvalidOperationException("Архивный или неполный юридический договор не восстанавливается автоматически.");
        }
        var contractIds = Ids(contracts);
        var systemIds = Ids(systems);
        var positionIds = Ids(positions);

        foreach (var obj in objects)
            if (!IsFalse(obj, "archived"))
                throw new InvalidOperationException("Архивный объект не восстанавливается автоматически.");

        foreach (var contract in contracts)
        {
            if ((emptyRestSource is null && !IsFalse(contract, "locked")) ||
                !TryText(contract, "kind", out var type) || type != "kp" ||
                (!linkedStage && HasReference(contract, "stage_of")) || (emptyRestSource is null && !IsFalseOrMissing(contract, "stage_rest")))
                throw Dependency("Только незакрытые КП допускаются к восстановлению.");
            if (kind == "object")
            {
                MustReference(contract, "object_id", objectIds);
            }
            else
                RequirePositiveReference(contract, "object_id");

            if (linkedStage)
                RequirePositiveReference(contract, "stage_of");
            // A legal annex number is never admitted for KP. Only the scoped
            // stage lifecycle may retain an external agreement ID, with its
            // exact live parent/card checked by the SQL transaction.
            if (HasAnnexNumber(contract) || HasReference(contract, "agreement_id") && !(linkedStage && allowStageAgreement))
                throw Dependency("КП содержит юридическую связь приложения. Требуется отдельная проверка.");
            if (HasReference(contract, "agreement_id")) RequirePositiveReference(contract, "agreement_id");
            // Directory records remain in place; SQL validates their existence
            // both before deletion and before restoration, without clearing IDs.
            if (HasReference(contract, "company_id")) RequirePositiveReference(contract, "company_id");
            if (HasReference(contract, "base_contract_id"))
                throw Dependency("Внешние ссылки КП требуют отдельной проверки.");
        }

        var sourceLinks = Rows(root, "kp_source_links");
        _ = Ids(sourceLinks);
        foreach (var link in sourceLinks)
        {
            if (kind != "contract" || linkedStage || contractIds.Contains(link.GetProperty("id").GetInt64()) ||
                link.EnumerateObject().Any(p => p.Name is not ("id" or "base_contract_id" or "object_id" or "kind")) ||
                !TryText(link, "kind", out var linkedKind) || linkedKind is not ("kp" or "main"))
                throw new InvalidOperationException("Недопустимая связь с исходным КП в корзине.");
            MustReference(link, "base_contract_id", contractIds);
            RequirePositiveReference(link, "object_id");
            if (link.GetProperty("object_id").GetInt64() != contracts[0].GetProperty("object_id").GetInt64())
                throw Dependency("Производный документ принадлежит другому объекту.");
        }

        foreach (var system in systems)
        {
            MustReference(system, "contract_id", contractIds);
            OptionalReference(system, "parent_id", systemIds);
            if (!linkedStage && HasReference(system, "stage_sys_src"))
                throw Dependency("Ссылки этапов не проверены.");
        }

        foreach (var position in positions)
        {
            MustReference(position, "system_id", systemIds);
            OptionalReference(position, "parent_id", positionIds);
            foreach (var field in new[] { "catalog_item_id", "supplier_id" })
                if (HasReference(position, field)) RequirePositiveReference(position, field);
            if (!linkedStage && HasReference(position, "stage_src"))
                throw Dependency("Внешние ссылки позиции требуют проверки.");
        }
        if (withProcurement)
        {
            var procurement = Rows(root, "procurement");
            _ = Ids(procurement);
            var owners = new HashSet<long>();
            if (procurement.Count == 0) throw new InvalidDataException("В проверяемом снимке отсутствуют закупки КП.");
            foreach (var row in procurement)
            {
                MustReference(row, "position_id", positionIds);
                if (!owners.Add(row.GetProperty("position_id").GetInt64()))
                    throw new InvalidDataException("Повтор закупки позиции КП.");
                if (HasReference(row, "supplier_id")) RequirePositiveReference(row, "supplier_id");
            }
        }
        // A parent inside the dump is not necessarily owned by the same
        // estimate. Cross-document hierarchy must never be recreated.
        var systemOwners = systems.ToDictionary(row => row.GetProperty("id").GetInt64(),
            row => row.GetProperty("contract_id").GetInt64());
        ValidateParentOwners(systems, systemOwners);
        var positionOwners = positions.ToDictionary(row => row.GetProperty("id").GetInt64(),
            row => systemOwners[row.GetProperty("system_id").GetInt64()]);
        ValidateParentOwners(positions, positionOwners);
        ValidateParentGraph(systems);
        ValidateParentGraph(positions);
    }

    private static string ProtectedSectionLabel(string key) => key switch
    {
        "acts" => "акты КС", "act_lines" => "строки актов КС",
        "shipments" => "ведомости выдачи", "shipment_lines" => "строки выдачи",
        "movements" => "движения материалов", "procurement" => "закупки",
        "smr_costs" => "себестоимость СМР", "spec_revisions" => "редакции спецификаций",
        "attachments" => "вложения", "access_lists" => "допуски",
        "contract_links" => "ссылки других документов", "price_links" => "ссылки истории цен",
        "metal_links" => "связи металла", "agreement_files" => "файлы договора",
        _ => key
    };

    // A child can have an older ID than its parent (e.g. after regrouping).
    // Topological order, independent of ID assignment; fail closed on missing
    // parents or cycles. Iterative traversal avoids recursion on deep trees.
    public static IReadOnlyList<T> ParentFirst<T>(IReadOnlyList<T> rows,
        Func<T, long> id, Func<T, long?> parent) => ParentFirst(rows,id,parent,precedence:null);

    // Optional precedence preserves equal native order/ID ties without
    // relaxing parent foreign-key dependencies. With no extra edges the
    // same root/child and ID priority preserves the existing insert order.
    internal static IReadOnlyList<T> ParentFirst<T>(IReadOnlyList<T> rows,
        Func<T, long> id, Func<T, long?> parent,IEnumerable<(long Before,long After)>? precedence)
    {
        var byId = rows.ToDictionary(id);
        var parents = rows.ToDictionary(id,parent);
        var remaining = rows.ToDictionary(id,_=>0);
        var successors = new Dictionary<long,HashSet<long>>();
        var ready = new PriorityQueue<T, (int Child, long Id)>();
        void RequireBefore(long first,long next)
        {
            if (!byId.ContainsKey(first) || !byId.ContainsKey(next))
                throw new InvalidOperationException("Отсутствует родительская строка корзины.");
            if (!successors.TryGetValue(first,out var list)) successors[first]=list=new();
            if (list.Add(next)) remaining[next]++;
        }
        foreach (var (child,p) in parents)
            if (p is long parentId) RequireBefore(parentId,child);
        if (precedence is not null)
            foreach (var (first,next) in precedence) RequireBefore(first,next);
        void Enqueue(long key) => ready.Enqueue(byId[key],(parents[key] is null?0:1,key));
        foreach (var (key,count) in remaining)
            if (count==0) Enqueue(key);
        var result = new List<T>(rows.Count);
        while (ready.TryDequeue(out var row, out _))
        {
            result.Add(row);
            if (successors.TryGetValue(id(row),out var list))
                foreach (var next in list)
                    if (--remaining[next]==0) Enqueue(next);
        }
        if (result.Count != rows.Count)
            throw new InvalidOperationException("Циклическая связь родительских строк корзины.");
        return result;
    }

    private static void ValidateParentOwners(IReadOnlyList<JsonElement> rows,
        IReadOnlyDictionary<long, long> owners)
    {
        foreach (var row in rows)
        {
            if (!HasReference(row, "parent_id")) continue;
            var id = row.GetProperty("id").GetInt64();
            var parentId = row.GetProperty("parent_id").GetInt64();
            if (owners[id] != owners[parentId])
                throw new InvalidOperationException("Родительская строка корзины принадлежит другому документу.");
        }
    }

    private static void RequirePositiveReference(JsonElement row, string field)
    {
        if (!row.TryGetProperty(field, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out var id) || id <= 0)
            throw new InvalidOperationException("Недопустимая ссылка корзины: " + field);
    }

    private static void ValidateParentGraph(IReadOnlyList<JsonElement> rows)
    {
        _ = ParentFirst(rows, row => row.GetProperty("id").GetInt64(),
            row => HasReference(row, "parent_id") ? row.GetProperty("parent_id").GetInt64() : null);
    }

    // A rowversion is generated again by SQL Server; unlike a binary file
    // or other payload it is not user data. No other byte array may vanish.
    public static bool ShouldStoreColumn(string table, string column, object? value)
    {
        if (table == "agreements" && column == "row_version" && value is byte[])
            return false;
        if (value is byte[])
            throw new InvalidOperationException("Снимок не сохраняет двоичное поле: " + table + "." + column);
        return true;
    }

    // Do not ignore old fields after a schema change or silently discard
    // non-null binary content that the current decoder cannot restore.
    public static void RequireRestorableColumn(string table, string column,
        string? dataType, JsonElement value)
    {
        if (dataType is null)
            throw new InvalidDataException("Неизвестное поле снимка корзины: " + table + "." + column);
        if (dataType is "varbinary" or "binary" or "image" &&
            value.ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("Неподдерживаемое двоичное поле снимка: " + table + "." + column);
    }

    // Prefer a remapped row over an existing row with the old ID. If a
    // mandatory copied target has not been inserted yet, abort rather than
    // accidentally linking to an unrelated existing row.
    public static (long? Value, bool Deferred) ResolveForeignKey(long oldId,
        IReadOnlyDictionary<long, long> mapped, IReadOnlySet<long> copied,
        bool nullable, Func<long, bool> exists, string column)
    {
        if (mapped.TryGetValue(oldId, out var newId))
            return (newId, false);
        if (copied.Contains(oldId))
        {
            if (nullable) return (null, true);
            throw new InvalidOperationException("Обязательная ссылка корзины ещё не восстановлена: " + column);
        }
        if (!exists(oldId))
            throw new InvalidOperationException("Внешняя ссылка корзины отсутствует: " + column);
        return (oldId, false);
    }

    // A snapshot can outlive the schema that created it. Never let the
    // legacy column filter silently discard an independently stored agreement.
    public static void ValidateLegalSchema(JsonElement root, bool legalEnabled)
    {
        if (!legalEnabled && (Rows(root, "agreements").Count > 0 ||
            Rows(root, "agreement_files").Count > 0 ||
            Rows(root, "contracts").Any(c => HasReference(c, "agreement_id") || HasAnnexNumber(c))))
            throw new InvalidOperationException("Снимок содержит юридические реквизиты. Требуется совместимая схема договоров.");
    }

    public static void ValidateForget(JsonElement root, string kind)
    {
        ValidateSnapshot(root, kind);
        if (Rows(root, "agreements").Count > 0)
            throw new InvalidOperationException("Снимок содержит самостоятельные юридические договоры. Окончательное удаление требует отдельного согласования.");
    }

    // Legal cards have a reviewed complete SQL row snapshot, unlike legacy
    // optional columns. Missing/unknown/duplicate fields must not default away.
    public static void ValidateLegalColumns(JsonElement root, IEnumerable<string> columns)
    {
        var expected = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        foreach (var card in Rows(root, "agreements"))
        {
            var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in card.EnumerateObject())
                if (!actual.Add(property.Name))
                    throw new InvalidDataException("Повтор поля юридического договора в корзине.");
            if (!actual.SetEquals(expected))
                throw new InvalidOperationException("Состав полей юридического договора изменился. Восстановление без потери реквизитов невозможно.");
        }
    }

    private static bool HasAnnexNumber(JsonElement row) =>
        row.TryGetProperty("annex_number", out var value) &&
        value.ValueKind != JsonValueKind.Null &&
        (value.ValueKind != JsonValueKind.String || !string.IsNullOrEmpty(value.GetString()));

    private static List<JsonElement> Rows(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var token)) return [];
        if (token.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Повреждён раздел корзины: " + name);
        var result = new List<JsonElement>();
        foreach (var row in token.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Повреждена строка корзины: " + name);
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in row.EnumerateObject())
            {
                if (!fields.Add(field.Name))
                    throw new InvalidDataException("Повтор поля в строке корзины: " + name);
                if (GuardedColumns.Contains(field.Name) &&
                    !string.Equals(field.Name, field.Name.ToLowerInvariant(), StringComparison.Ordinal))
                    throw new InvalidDataException("Неканоническое имя поля в снимке корзины: " + field.Name);
            }
            result.Add(row);
        }
        return result;
    }

    private static HashSet<long> Ids(IReadOnlyList<JsonElement> rows)
    {
        var result = new HashSet<long>();
        foreach (var row in rows)
        {
            if (!row.TryGetProperty("id", out var value) ||
                !value.TryGetInt64(out var id) || id <= 0 || !result.Add(id))
                throw new InvalidDataException("Отсутствует ID или найден повтор ID в корзине.");
        }
        return result;
    }

    private static bool TryText(JsonElement row, string field, out string text)
    {
        text = "";
        if (!row.TryGetProperty(field, out var value) ||
            value.ValueKind != JsonValueKind.String) return false;
        text = value.GetString() ?? "";
        return true;
    }

    private static bool IsFalse(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) &&
        value.ValueKind == JsonValueKind.False;

    // SQL bit conversion accepts numbers as well as booleans. A malformed
    // non-boolean flag must never be treated as an ordinary editable KP.
    private static bool IsFalseOrMissing(JsonElement row, string field) =>
        !row.TryGetProperty(field, out var value) ||
        value.ValueKind is JsonValueKind.False or JsonValueKind.Null;

    private static bool HasReference(JsonElement row, string field) =>
        row.TryGetProperty(field, out var value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    private static void MustReference(JsonElement row, string field, HashSet<long> allowed)
    {
        if (!row.TryGetProperty(field, out var value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out var id) || !allowed.Contains(id))
            throw new InvalidOperationException("Несовпадающая связь корзины: " + field);
    }

    private static void OptionalReference(JsonElement row, string field, HashSet<long> allowed)
    {
        if (!HasReference(row, field)) return;
        MustReference(row, field, allowed);
    }
}
