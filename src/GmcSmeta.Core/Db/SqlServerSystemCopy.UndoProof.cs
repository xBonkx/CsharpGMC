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

    internal static string SystemDependencySql(bool removed)
    {
        const string hint = " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
        var probes = Incoming.Where(edge => edge.Target != Side.Contract).Select(edge =>
        {
            // Only a proved direct child of one of our copied roots is
            // allowed before deletion. A matching ID alone is not ownership.
            var own = !removed && edge is { Table: "positions", Column: "parent_id" } ?
                " WHERE NOT EXISTS(SELECT 1 FROM @expectedPositions own" +
                " WHERE own.id=d.id AND own.parent_id=m.id AND d.system_id=@target)" : "";
            return "EXISTS(SELECT 1 FROM dbo." + edge.Table + " d" + hint +
                " JOIN @" + Table(edge.Target) + " m ON d.[" + edge.Column + "]=m.id" + own + ")";
        }).ToList();
        probes.Add("EXISTS(SELECT 1 FROM @systems m JOIN dbo.positions d" + hint +
            " ON d.system_id=m.id WHERE NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=d.id))");
        if (removed)
        {
            probes.Add("EXISTS(SELECT 1 FROM @systems m JOIN dbo.systems d" + hint + " ON d.id=m.id)");
            probes.Add("EXISTS(SELECT 1 FROM @positions m JOIN dbo.positions d" + hint + " ON d.id=m.id)");
        }
        return MapsSql + SqlSystemCopyCommand.PositionShapeSql +
            string.Concat(probes.Select(p => "IF " + p + " THROW 51007,N'Копия системы используется или изменилась',1;\n"));
    }

    internal static void RequireSystemEdgesUnoccupied(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        IReadOnlyList<SqlSystemCopyCommand.Position> positions, bool removed)
    {
        using var cmd = Bind(conn, tx, map, SystemDependencySql(removed));
        SqlSystemCopyCommand.BindPositionShape(cmd, positions);
        cmd.ExecuteNonQuery();
    }

    internal const string SystemRemovalSql = MapsSql + SqlSystemCopyCommand.PositionShapeSql + """
        DELETE p FROM @expectedPositions m JOIN dbo.positions p
            ON p.id=m.id AND p.system_id=@target AND p.parent_id=m.parent_id AND p.[order]=m.ord
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
            WHERE m.parent_id IS NOT NULL OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>@childCount THROW 51007,N'Не подтверждено удаление собственных комплектующих',1;
        -- No row may be removed by a cascading parent FK, even if it is our own:
        -- the receipt covers the explicit deletes and every dependent range stays locked.
        IF EXISTS(SELECT 1 FROM @positions m JOIN dbo.positions d WITH (ROWLOCK,HOLDLOCK,FORCESEEK)
            ON d.parent_id=m.id)
            THROW 51007,N'Обнаружена дочерняя ссылка перед удалением собственных позиций',1;
        DELETE p FROM @expectedPositions m JOIN dbo.positions p
            ON p.id=m.id AND p.system_id=@target AND p.[order]=m.ord
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
            WHERE p.parent_id IS NULL AND m.parent_id IS NULL OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>@rootCount THROW 51007,N'Не подтверждено удаление собственных позиций',1;
        DELETE FROM dbo.systems WHERE id=@target AND contract_id=@doc AND [order]=@order
            AND (parent_id=@parent OR (parent_id IS NULL AND @parent IS NULL));
        IF @@ROWCOUNT<>1 THROW 51007,N'Не подтверждено удаление собственной системы',1;
        UPDATE dbo.systems SET [order]=[order]-1 WHERE contract_id=@doc AND [order]>@order;
        IF @@ROWCOUNT<>@shifted THROW 51007,N'Не подтверждён восстановленный порядок',1;
        """;

    internal static void RemoveOnlySystemCopy(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        IReadOnlyList<SqlSystemCopyCommand.Position> positions, long contract, long? parent, int newOrder, int shifted)
    {
        using var cmd = Bind(conn, tx, map, SystemRemovalSql);
        SqlSystemCopyCommand.BindPositionShape(cmd, positions);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)parent ?? DBNull.Value;
        cmd.Parameters.Add("@order", SqlDbType.Int).Value = newOrder;
        cmd.Parameters.Add("@shifted", SqlDbType.Int).Value = shifted;
        var children = positions.Count(p => p.ParentId is not null);
        cmd.Parameters.Add("@childCount", SqlDbType.Int).Value = children;
        cmd.Parameters.Add("@rootCount", SqlDbType.Int).Value = positions.Count - children;
        cmd.ExecuteNonQuery();
    }
}
