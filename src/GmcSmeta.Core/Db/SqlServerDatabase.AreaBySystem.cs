
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerDatabase
{
    // Same native shape, note, key and price rounding as InsertAreaSummary +
    // SumSourceRows, without using trigger-modified rows as evidence.
    internal static Dictionary<string, object?> ProjectAreaSummary(long id, long system, int order,
        AreaCollapsePlan.Group group, AreaCollapsePlan.SummaryValues amounts, string? areaSource = null) => new(StringComparer.Ordinal)
    {
        ["id"]=id, ["system_id"]=system, ["parent_id"]=null, ["catalog_item_id"]=null,
        ["num"]="", ["basis"]="", ["name"]=group.Title, ["unit"]="м2", ["qty"]=(double)amounts.Qty,
        ["price"]=(double)amounts.Price, ["purchase_price"]=(double?)amounts.PurchasePrice,
        ["note"]=AreaSummaryNote, ["extra_json"]=AreaSummaryMetadata(group.Key,areaSource), ["source_row"]=null,
        ["order"]=order, ["out_of_kp"]=false, ["formulas"]="", ["stage_src"]=null,
        ["area_manual"]=null, ["work_price"]=null, ["cost_note"]="", ["cost_color"]="",
        ["work_sell"]=null, ["work_cost"]=null,
    };

    internal static void ExpandOwnAreaBySystemInTransaction(SqlConnection conn, SqlTransaction tx,
        SqlAreaBySystemCommand.Original original, IReadOnlyList<long> summaries, IReadOnlyList<int> affectedGroups, bool clearMode,
        Func<long, string?, string?> requireProtectedMetadata, long? removeOwnedSystem=null)
    {
        var originals = original.Image.Snapshot.Rows("positions").ToDictionary(r => SqlInteger.RequireInt64(r["id"]));
        var count = 0;
        foreach (var index in affectedGroups)
        {
            var group = original.Groups[index];
            var summary = summaries[index];
            foreach (var child in group.Rows)
            {
                RestoreAreaChild(conn, tx, summary, child.Id, child.SystemId, child.Order,
                    requireProtectedMetadata(child.Id, (string?)originals[child.Id]["extra_json"]));
                count++;
            }
            DeleteAreaSummary(conn, tx, summary, requireOwnedUnreferenced: true);
        }
        if (removeOwnedSystem is long system)
        {
            if (!clearMode || original.NewWholeSystemOrder is not int order)
                throw new DBConcurrencyException("Не подтверждена полная отмена служебного раздела м².");
            RequireAreaTargetEdges(conn,tx,system,empty:true);
            using var cleanup=new SqlCommand(AreaExpandCleanupSql+"""
                 AND [order]=@order AND parent_id IS NULL AND stage_sys_src IS NULL AND smr_amount IS NULL
                 AND DATALENGTH(heading)=0 AND DATALENGTH(source_num)=0
                 AND name COLLATE Latin1_General_100_BIN2=@name AND DATALENGTH(name)=DATALENGTH(@name)
                """,conn,tx);
            cleanup.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
            cleanup.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            cleanup.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=Area.AllSystems;
            cleanup.Parameters.Add("@order",SqlDbType.Int).Value=order;
            if (SqlDmlCount.Execute(cleanup)!=1) throw new DBConcurrencyException("Служебный раздел м² изменился.");
        }
        // Restore the exact native home and order; never renumber or erase a
        // section which already existed before the current collapse.
        // An untouched sibling still needs the original m² mode.
        if (clearMode && !SetAreaMode(conn, tx, original.Identity.ContractId, ""))
            throw new DBConcurrencyException("Режим м² изменился во время собственной отмены.");
        AreaLog(conn, tx, original.Identity.ContractId, original.Identity.ObjectId,
            $"{original.Title}: м² развёрнуто обратно — {count} строк");
    }

    // The full КП image excludes incoming links from other documents. The same
    // reviewed system-schema prerequisite as system-copy Undo covers these seek ranges.
    internal static void RequireAreaTargetEdges(SqlConnection conn, SqlTransaction tx, long id, bool empty,
        IReadOnlyList<long>? removedSummaries = null, bool removedSystem = false, CancellationToken token = default)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
        var probes = new List<string>
        {
            "EXISTS(SELECT 1 FROM dbo.systems"+hint+" WHERE parent_id=@id)",
            "EXISTS(SELECT 1 FROM dbo.systems"+hint+" WHERE stage_sys_src=@id)"
        };
        if (empty) probes.Add("EXISTS(SELECT 1 FROM dbo.positions"+hint+" WHERE system_id=@id)");
        if (removedSystem) probes.Add("EXISTS(SELECT 1 FROM dbo.systems"+hint+" WHERE id=@id)");
        if (removedSummaries is not null)
        {
            var incoming = SqlKpCopyUndoSql.Incoming.Where(e => e.Target == SqlKpCopyUndoSql.Side.Position)
                .Select(e => (e.Table,e.Column)).Append(("positions","id"));
            foreach (var (table,column) in incoming)
                probes.Add("EXISTS(SELECT 1 FROM OPENJSON(@removed) WITH(id bigint '$') src JOIN dbo."+table+
                    " d"+hint+" ON d.["+column+"]=src.id)");
        }
        using var cmd = new SqlCommand("SELECT CONVERT(bit,CASE WHEN "+string.Join(" OR ",probes)+
            " THEN 0 ELSE 1 END);",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        if (removedSummaries is not null)
            cmd.Parameters.Add("@removed",SqlDbType.NVarChar,-1).Value=System.Text.Json.JsonSerializer.Serialize(removedSummaries);
        using var cancel = SqlReadCancellation.Register(cmd,token);
        if (!SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token)))
            throw new SqlWriteDependencyException("Служебный раздел м² занят или изменился.");
    }

    // Only the already verified live sibling summaries of THIS preimage
    // receive the renewed journal pointer; all physical fields stay native.
    internal static void RefreshOwnAreaLocators(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long> ids,
        IReadOnlyList<int> groups,SqlAreaBySystemCommand.Original original,string marker)
    {
        if(groups.Count==0)return;
        // Group scope, exact preimage and generated IDs are already checked by
        // the adapter. Reuse its native metadata serializer (never name search).
        using var update=new SqlCommand("""
            UPDATE p SET extra_json=w.metadata
            FROM dbo.positions p
            JOIN OPENJSON(@rows) WITH(id bigint,metadata nvarchar(max)) w ON w.id=p.id
            WHERE p.parent_id IS NULL;
            """,conn,tx);
        update.Parameters.Add("@rows",SqlDbType.NVarChar,-1).Value=System.Text.Json.JsonSerializer.Serialize(
            groups.Select(group=>new {id=ids[group],metadata=AreaSummaryMetadata(original.Groups[group].Key,marker)}));
        if(SqlDmlCount.Execute(update)!=groups.Count) throw new DBConcurrencyException("Не подтверждён состав служебных строк м².");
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
