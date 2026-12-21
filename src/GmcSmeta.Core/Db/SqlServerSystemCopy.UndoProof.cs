using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static partial class SqlKpCopyUndoSql
{
    internal static bool IsSystemSchemaEligible(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)) return false;
        using var cmd = new SqlCommand(SchemaSql(systemOnly: true), conn, tx);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }

    private static string SystemDependencySql(bool removed)
    {
        const string hint = " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
        // There are no owned children in either self-reference in this scope;
        // every such edge is foreign, even if it is in the same document.
        var probes = Incoming.Where(edge => edge.Target != Side.Contract).Select(edge =>
            "EXISTS(SELECT 1 FROM dbo." + edge.Table + " d" + hint +
            " JOIN @" + Table(edge.Target) + " m ON d.[" + edge.Column + "]=m.id)").ToList();
        probes.Add("EXISTS(SELECT 1 FROM @systems m JOIN dbo.positions d" + hint +
            " ON d.system_id=m.id WHERE NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=d.id))");
        if (removed)
        {
            probes.Add("EXISTS(SELECT 1 FROM @systems m JOIN dbo.systems d" + hint + " ON d.id=m.id)");
            probes.Add("EXISTS(SELECT 1 FROM @positions m JOIN dbo.positions d" + hint + " ON d.id=m.id)");
        }
        return MapsSql + string.Concat(probes.Select(p => "IF " + p + " THROW 51007,N'Копия системы используется или изменилась',1;\n"));
    }

    internal static void RequireSystemEdgesUnoccupied(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map, bool removed)
    {
        using var cmd = Bind(conn, tx, map, SystemDependencySql(removed));
        cmd.ExecuteNonQuery();
    }

    internal static void RemoveOnlySystemCopy(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        long contract, int newOrder, int shifted)
    {
        using var cmd = Bind(conn, tx, map, MapsSql + """
            DELETE p FROM @positions m JOIN dbo.positions p ON p.id=m.id AND p.system_id=@target
                JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
                WHERE p.parent_id IS NULL OPTION(FORCE ORDER,LOOP JOIN);
            IF @@ROWCOUNT<>@count THROW 51007,N'Не подтверждено удаление собственных позиций',1;
            DELETE FROM dbo.systems WHERE id=@target AND contract_id=@doc AND parent_id IS NULL AND [order]=@order;
            IF @@ROWCOUNT<>1 THROW 51007,N'Не подтверждено удаление собственной системы',1;
            UPDATE dbo.systems SET [order]=[order]-1 WHERE contract_id=@doc AND [order]>@order;
            IF @@ROWCOUNT<>@shifted THROW 51007,N'Не подтверждён восстановленный порядок',1;
            """);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@order", SqlDbType.Int).Value = newOrder;
        cmd.Parameters.Add("@shifted", SqlDbType.Int).Value = shifted;
        cmd.Parameters.Add("@count", SqlDbType.Int).Value = map.Positions.Count;
        cmd.ExecuteNonQuery();
    }
}
