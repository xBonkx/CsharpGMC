
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Same native shape, note, key and price rounding as InsertAreaSummary +
    // SumSourceRows, without using trigger-modified rows as evidence.
    internal static Dictionary<string, object?> ProjectAreaSummary(long id, long system, int order,
        AreaCollapsePlan.Group group, AreaCollapsePlan.SummaryValues amounts) => new(StringComparer.Ordinal)
    {
        ["id"]=id, ["system_id"]=system, ["parent_id"]=null, ["catalog_item_id"]=null,
        ["num"]="", ["basis"]="", ["name"]=group.Title, ["unit"]="м2", ["qty"]=(double)amounts.Qty,
        ["price"]=(double)amounts.Price, ["purchase_price"]=(double?)amounts.PurchasePrice,
        ["note"]=AreaSummaryNote, ["extra_json"]=AreaSummaryMetadata(group.Key), ["source_row"]=null,
        ["order"]=order, ["out_of_kp"]=false, ["formulas"]="", ["stage_src"]=null,
        ["area_manual"]=null, ["work_price"]=null, ["cost_note"]="", ["cost_color"]="",
        ["work_sell"]=null, ["work_cost"]=null,
    };

    internal static void ExpandOwnAreaBySystemInTransaction(SqlConnection conn, SqlTransaction tx,
        SqlAreaBySystemCommand.Original original, IReadOnlyList<long> summaries, int? onlyGroup, bool clearMode)
    {
        var originals = original.Image.Snapshot.Rows("positions").ToDictionary(r => SqlInteger.RequireInt64(r["id"]));
        var count = 0;
        for (var index = 0; index < summaries.Count; index++)
        {
            if (onlyGroup is int selected && index != selected) continue;
            var group = original.Groups[index];
            var summary = summaries[index];
            foreach (var child in group.Rows)
            {
                RestoreAreaChild(conn, tx, summary, child.Id, child.SystemId, child.Order,
                    (string?)originals[child.Id]["extra_json"]);
                count++;
            }
            DeleteAreaSummary(conn, tx, summary, requireOwnedUnreferenced: true);
        }
        // The children never left their own sections or changed [order].
        // No renumber or synthetic section cleanup is part of this inverse.
        // An untouched sibling still needs the original sys/sys_rect mode.
        if (clearMode && !SetAreaMode(conn, tx, original.Identity.ContractId, ""))
            throw new DBConcurrencyException("Режим м² изменился во время собственной отмены.");
        AreaLog(conn, tx, original.Identity.ContractId, original.Identity.ObjectId,
            $"{original.Title}: м² развёрнуто обратно — {count} строк");
    }

    // Recreating a selected group can append it after its untouched siblings.
    // Restore the exact free slot of the deleted summary to keep their order.
    internal static void RestoreOwnAreaSummaryOrder(SqlConnection conn, SqlTransaction tx, long id, long system, int order)
    {
        using var update = new SqlCommand("""
            UPDATE dbo.positions SET [order]=@order
            WHERE id=@id AND system_id=@system AND parent_id IS NULL AND [order]<>@order;
            """, conn, tx);
        update.Parameters.Add("@order", SqlDbType.Int).Value = order;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        update.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
        SqlDmlCount.Execute(update);
    }

}
