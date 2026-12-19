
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
        SqlAreaBySystemCommand.Original original, IReadOnlyList<long> summaries)
    {
        var originals = original.Image.Snapshot.Rows("positions").ToDictionary(r => SqlInteger.RequireInt64(r["id"]));
        var count = 0;
        for (var index = 0; index < summaries.Count; index++)
        {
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
        if (!SetAreaMode(conn, tx, original.Identity.ContractId, ""))
            throw new DBConcurrencyException("Режим м² изменился во время собственной отмены.");
        AreaLog(conn, tx, original.Identity.ContractId, original.Identity.ObjectId,
            $"{original.Title}: м² развёрнуто обратно — {count} строк");
    }
}
