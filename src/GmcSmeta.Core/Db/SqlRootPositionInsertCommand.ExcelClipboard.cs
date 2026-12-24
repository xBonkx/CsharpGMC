using System.Buffers.Binary;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    internal static bool SupportsExcelClipboardTable(Original section, IReadOnlyList<CopiedRow> rows, long? after)
    {
        if (rows.Count == 0 || rows.Count > SqlPositionOrderOriginal.MaxPositions - Members(section).Count ||
            rows.Any(row => row.Children is { Count: > 0 }) || SqlServerDatabase.ValidateCopiedRows(rows) is not null)
            return false;
        if (after is long anchor) return SupportsClipboardRoot(section, rows[0], anchor);
        if (!Admitted(section.Identity) || !section.RequiresProtectedIdentity || section.SystemId <= 0) return false;

        // A heading means the end of this exact section, not ID 0, the
        // previous section's row, or the end of the document. An empty
        // native tree naturally begins at order zero. Keep legacy order
        // without moving existing rows or silently compacting gaps.
        var native = Members(section).OrderBy(entry => entry.Order).ToArray();
        return !native.Where((entry, index) => entry.Order != index || entry.StageSource is not null).Any() &&
            SqlSectionOrderOriginal.MatchesDisplayedTree(native, native.Select(entry => (entry.Id, entry.ParentId)),
                SqlPositionOrderOriginal.MaxPositions, minEntries: 0);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedExcelClipboardTable(string nonce, Original section,
        IReadOnlyList<CopiedRow> rows, IReadOnlyList<long> catalog, long? after, Guid operation, Guid owner)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || rows.Count != catalog.Count || catalog.Any(id => id < 0) ||
            !SupportsExcelClipboardTable(section, rows, after))
            throw new SqlWriteDependencyException("Изменились состав строк, раздел или справочник. Вставка отменена.");
        return new(nonce, section with { Members = Array.AsReadOnly(Members(section).ToArray()) }, operation, owner,
            afterId: after, batch: rows.Select((row, i) => new ClipboardRoot(row with { Children = null }, catalog[i])).ToArray());
    }

    // Only the external table builder can supply an absent (zero) catalog ID.
    // The intent retains exact keys/values for these ordinals under the target
    // section; existing catalog entries still take their own shared scopes.
    private bool AddsExcelCatalogKeys => batch?.Any(row => row.CatalogId == 0)==true;
    private int ExcelCatalogPayloadBytes => AddsExcelCatalogKeys ? batch!.Length * sizeof(long) : 0;
    private int ClipboardBatchPayloadBytes => SqlWriteGeneratedIds.PayloadBytes(batch!.Length)+ExcelCatalogPayloadBytes;

    // Keep historical envelopes unchanged. In the new mode, the same protected
    // request envelope names the position IDs first, followed by one separate
    // catalog ID per input ordinal. Neither repeated catalog IDs nor equal IDs
    // across different tables are evidence of repeated position identities.
    internal byte[] EncodeClipboardBatchIdentity(SqlWriteIntent intent, long[] ids, long[]? catalog)
    {
        if (ids.Length != batch!.Length) throw new InvalidDataException("Состав записанного пакета изменился.");
        return EncodeClipboardCatalogSuffix(SqlWriteGeneratedIds.Encode(intent, FixtureNonce, ids),catalog);
    }

    private byte[] EncodeClipboardCatalogSuffix(byte[] payload,long[]? catalog)
    {
        if (!AddsExcelCatalogKeys) return payload;
        RequireExcelCatalogPayload(catalog);
        var offset = payload.Length;
        Array.Resize(ref payload, checked(offset+ExcelCatalogPayloadBytes));
        foreach (var id in catalog!)
        {
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(offset), id);
            offset += sizeof(long);
        }
        return payload;
    }

    internal (long[] Ids, long[]? Catalog) DecodeClipboardBatchIdentity(byte[] payload,
        SqlWriteGeneratedIds.RequestIdentity source)
    {
        if (payload.Length != ClipboardBatchPayloadBytes)
            throw new InvalidDataException("Неверный размер квитанции вставки.");
        var length = SqlWriteGeneratedIds.PayloadBytes(batch!.Length);
        var ids = SqlWriteGeneratedIds.Decode(payload.Length == length ? payload : payload[..length], source, FixtureNonce, batch.Length);
        if (ids.Any(id => id > int.MaxValue)) throw new InvalidDataException("Некорректный ID позиции.");
        return (ids,DecodeClipboardCatalogSuffix(payload,length));
    }

    private long[]? DecodeClipboardCatalogSuffix(byte[] payload,int length)
    {
        if(payload.Length!=checked(length+ExcelCatalogPayloadBytes))throw new InvalidDataException("Неверный размер квитанции вставки.");
        if (!AddsExcelCatalogKeys) return null;
        var catalog = new long[batch!.Length];
        for (var i = 0; i < catalog.Length; i++)
            catalog[i] = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(length + i * sizeof(long)));
        RequireExcelCatalogPayload(catalog);
        return catalog;
    }

    private void RequireExcelCatalogPayload(long[]? catalog)
    {
        if (catalog is null || catalog.Length != batch!.Length)
            throw new InvalidDataException("Не подтверждён состав справочника в квитанции.");
        var existing = batch.Select(row => row.CatalogId).Where(id => id > 0).ToHashSet();
        var newKeys = new Dictionary<string, long>(StringComparer.Ordinal);
        var newIds = new HashSet<long>();
        for (var i = 0; i < catalog.Length; i++)
        {
            var expected = batch[i].CatalogId;
            if (catalog[i] <= 0 || (expected > 0 ? catalog[i] != expected : existing.Contains(catalog[i])))
                throw new SqlWriteDependencyException("Изменилась принадлежность позиции справочнику.");
            if (expected == 0)
            {
                var key = Catalog.Key(batch[i].Row.Name, batch[i].Row.Unit);
                if (newKeys.TryAdd(key,catalog[i]) ? !newIds.Add(catalog[i]) : newKeys[key]!=catalog[i])
                    throw new SqlWriteDependencyException("Не подтверждено однозначное соответствие новых ключей и позиций справочника.");
            }
        }
    }

    private void RequireRetainedExcelCatalog(SqlConnection conn, SqlTransaction tx, long[]? catalog,
        bool pin, CancellationToken ct)
    {
        if (catalog is not null &&
            !ReadBatchCatalog(conn, tx, batch!.Select(row => row.Row).ToArray(), pin, ct, allowMissing: true).SequenceEqual(catalog))
            throw new SqlWriteDependencyException("Позиции справочника из квитанции вставки изменились.");
    }

    // Holding the exact unique key gap prevents a different operation claiming
    // the same new catalog key before the legacy set-based INSERT.
    internal static string ExcelCatalogKeySeek(SqlConnection conn, SqlTransaction tx,bool pin=true)
    {
        using var command = new SqlCommand("""
            SELECT TOP(1) i.name
            FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.catalog_items',N'U') AND i.type IN(1,2)
              AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0
              AND c.name=N'key' AND c.system_type_id=TYPE_ID(N'nvarchar') AND c.user_type_id=c.system_type_id
              AND c.max_length=1200 AND c.is_nullable=0 AND c.is_computed=0
              AND c.collation_name=CONVERT(sysname,DATABASEPROPERTYEX(DB_NAME(),'Collation'))
              AND NOT EXISTS (SELECT 1 FROM sys.index_columns other
                  WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1)
            ORDER BY i.index_id;
            """, conn, tx);
        var name = command.ExecuteScalar() as string;
        if (string.IsNullOrEmpty(name) || name.Length > 128)
            throw new SqlWriteDependencyException("Структура справочника не позволяет безопасно зарегистрировать новые позиции.");
        return "WITH ("+(pin?"UPDLOCK,HOLDLOCK,":"")+"FORCESEEK ([" + name.Replace("]", "]]", StringComparison.Ordinal) + "] ([key]))) ";
    }

    private void VerifyNewExcelCatalogRows(SqlConnection conn, SqlTransaction tx, long[] catalog)
    {
        var created = catalog.Where((_, i) => batch![i].CatalogId == 0).Distinct().Order().ToArray();
        VerifyCreatedExcelCatalog(conn,tx,created);
    }

    internal static void VerifyCreatedExcelCatalog(SqlConnection conn,SqlTransaction tx,long[] created)
    {
        using var command = new SqlCommand("""
            SELECT masked.id
            FROM #copy_new_catalog masked
            JOIN dbo.catalog_items current_row ON current_row.id=masked.id
            WHERE NOT EXISTS (
                SELECT DATALENGTH(current_row.[key]),CONVERT(varbinary(max),current_row.[key]),
                    DATALENGTH(current_row.name),CONVERT(varbinary(max),current_row.name),
                    DATALENGTH(current_row.unit),CONVERT(varbinary(max),current_row.unit)
                EXCEPT SELECT DATALENGTH(masked.[key]),CONVERT(varbinary(max),masked.[key]),
                    DATALENGTH(masked.name),CONVERT(varbinary(max),masked.name),
                    DATALENGTH(masked.unit),CONVERT(varbinary(max),masked.unit))
            ORDER BY masked.id;
            SELECT COUNT_BIG(*) FROM #copy_new_catalog;
            DROP TABLE #copy_new_catalog;
            """, conn, tx);
        using var reader = command.ExecuteReader();
        foreach (var expected in created)
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != expected)
                throw new SqlWriteDependencyException("Не подтверждены новые записи справочника.");
        if (reader.Read() || !reader.NextResult() || !reader.Read() || reader.GetInt64(0) != created.Length ||
            reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Не подтверждён полный состав новых записей справочника.");
    }
}
