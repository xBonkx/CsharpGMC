using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Slots 1–5 are shared with work prices. Slots 10–12 must already identify
// physical rows. Never rebuild a clustered key to make an optional command work.
internal static class SqlCatalogPurchaseIndexes
{
    internal static readonly IReadOnlyList<(string Table, string Key)> Ranges =
        Array.AsReadOnly(new (string, string)[] {
            ("systems","contract_id"), ("positions","system_id"), ("positions","catalog_item_id"),
            ("act_lines","position_id"), ("procurement","position_id"), ("positions","parent_id"),
            ("positions","stage_src"), ("shipment_lines","position_id"), ("movements","position_id"),
            ("contracts","id"), ("objects","id"), ("positions","id")
        });

    internal static int[] Missing(IEnumerable<int> found)
    {
        var slots = found.ToHashSet();
        if (!slots.IsSupersetOf([10,11,12]) || slots.Any(i => i < 1 || i > Ranges.Count))
            throw new InvalidOperationException("Не подтверждены кластерные ключи ID договоров, объектов и позиций. Перестройка запрещена.");
        return Enumerable.Range(1,9).Where(i => !slots.Contains(i)).ToArray();
    }

    internal static string CreateSql(int slot)
    {
        if (slot is < 1 or > 9) throw new ArgumentOutOfRangeException(nameof(slot));
        if (slot is 8 or 9) return SqlRuntimeObjectCreateUpgrade.FirstReceiptPositionIndexDdl(movements: slot == 9);
        var (table,key) = Ranges[slot-1];
        return CreateRangeSql(table,key);
    }

    // Same exact native leading-key setup used by the catalog rename witness.
    internal static string CreatePriceHistorySql()=>CreateRangeSql("price_history","item_id");

    // Existing idle admin path only; company ownership uses the same native range DDL.
    internal static string CreateCompanyReferenceSql(bool contracts)=>
        CreateRangeSql(contracts?"contracts":"agreements","company_id");

    // Generated-system deletion uses the same fixed native range DDL.
    internal static string CreateSystemUndoRangeSql(bool stageSource)=>
        CreateRangeSql("systems",stageSource?"stage_sys_src":"parent_id");

    // Existing document-lifecycle absence predicates require the same guarded
    // native bigint range DDL, with no arbitrary table/key accepted from UI.
    internal static string CreateDocumentLifecycleRangeSql(int slot)
    {
        if(slot<1 || slot>SqlDocumentLifecycleRanges.Ranges.Count)throw new ArgumentOutOfRangeException(nameof(slot));
        var (table,key)=SqlDocumentLifecycleRanges.Ranges[slot-1];
        return CreateRangeSql(table,key);
    }

    internal static string CreateEmptyFolderReferenceRangeSql(int slot)
    {
        if (slot < 1 || slot > SqlEmptyFolderTrashRanges.Preparable.Count)
            throw new ArgumentOutOfRangeException(nameof(slot));
        var (table,key) = SqlEmptyFolderTrashRanges.Preparable[slot-1];
        return CreateRangeSql(table,key);
    }

    internal static string CreateShipmentDraftRemovalRangeSql(int slot)
    {
        if(slot<1 || slot>SqlShipmentDraftRemovalRanges.Ranges.Count)throw new ArgumentOutOfRangeException(nameof(slot));
        var (table,key)=SqlShipmentDraftRemovalRanges.Ranges[slot-1];
        return CreateRangeSql(table,key);
    }

    private static string CreateRangeSql(string table,string key)
    {
        var name = $"IX_gmc_catalog_{table}_{key}";
        return $"""
            IF NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
                WHERE c.object_id=OBJECT_ID(N'dbo.{table}',N'U') AND c.name=N'{key}'
                AND c.system_type_id=TYPE_ID(N'bigint') AND c.user_type_id=c.system_type_id
                AND c.max_length=8 AND c.is_computed=0 AND t.is_memory_optimized=0)
              OR EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.{table}',N'U') AND name=N'{name}')
                THROW 51006,'Cannot prepare the exact catalog range index',1;
            CREATE INDEX [{name}] ON dbo.{table}({key});
            """;
    }

    // Only the verified, idle administrative installation transaction calls this.
    internal static bool Ensure(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Installation transaction required.");
        var found = SqlCatalogFillWorkRanges.IndexNames(conn,tx,SqlCatalogPurchaseSource.IndexSql,default);
        var missing = Missing(found.Keys);
        if (missing.Length == 0) return false;
        foreach (var slot in missing)
        {
            using var create = new SqlCommand(CreateSql(slot),conn,tx) { CommandTimeout = 120 };
            create.ExecuteNonQuery();
        }
        if (!SqlCatalogPurchaseSource.CanSeek(conn,tx,default))
            throw new InvalidOperationException("Не подтверждены все индексы для закупа из справочника.");
        return true;
    }
}
