using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ActSheetMovementProjectionTests
{
    [Fact]
    public void QueryKeepsMovementExistenceSeparateFromNetQuantity()
    {
        var query = SqlServerActs.ActSheetPositionsQuery();
        Assert.Contains("SUM(CASE WHEN m.kind=N'out' THEN m.qty WHEN m.kind=N'back' THEN -m.qty ELSE 0 END)", query);
        Assert.Contains("WHERE ms.contract_id=@cid AND mp.parent_id IS NULL GROUP BY m.position_id", query);
        Assert.Contains("mt.position_id IS NOT NULL OR EXISTS", query);
        Assert.Contains("pr.position_id=p.id AND ISNULL(pr.stage,N'')<>N''", query);
        Assert.Contains("LEFT JOIN movement_totals mt ON mt.position_id=p.id", query);
        Assert.Contains("LEFT JOIN dbo.act_lines al ON al.act_id=@act AND al.position_id=p.id", query);
        Assert.DoesNotContain("WHERE m.kind IN", query);
        Assert.EndsWith("ORDER BY sy.[order], sy.id, p.[order], p.id", query);
    }

    [Fact]
    public void SheetUsesSinglePositionProjectionAndKeepsStandaloneIssuedReader()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerActs.Grid.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("new SqlCommand(ActSheetPositionsQuery(), conn, transaction)", source);
        Assert.Contains("transaction?.IsolationLevel == IsolationLevel.Snapshot", source);
        Assert.Contains("systemsQuery + \"; \" + ClosedByActsQuery + \"; \"", source);
        Assert.Contains("ActSheetPositionsQuery(), conn, transaction", source);
        var batchStart = source.IndexOf("if (transaction?.IsolationLevel == IsolationLevel.Snapshot)", StringComparison.Ordinal);
        var batchEnd = source.IndexOf("// Preserve separate executions for callers without Snapshot.", batchStart, StringComparison.Ordinal);
        Assert.True(batchStart >= 0 && batchEnd > batchStart);
        var batch = source[batchStart..batchEnd];
        Assert.Contains("ReadSystems(r);", batch);
        Assert.Contains("ReadClosedQuantities(r, token)", batch);
        Assert.Contains("ReadPositions(r, closedByOthers);", batch);
        Assert.Equal(2, batch.Split("Next();", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (!hasNext) throw", batch);
        Assert.Contains("if (hasMore) throw", batch);
        Assert.Contains("ClosedByActs(conn, contractId, actId, transaction, token)", source[batchEnd..]);
        Assert.Contains("a.id != @exclude", SqlServerActs.ClosedByActsQuery);
        Assert.DoesNotContain("SUM(", SqlServerActs.ClosedByActsQuery);
        Assert.Contains("D(15), SqlFlag.Read(r, 16)", source);
        Assert.Contains("closedByOthers.GetValueOrDefault(positionId)", source);
        Assert.DoesNotContain("ReadTracked(", source);
        Assert.Contains("public static Dictionary<long, decimal> ReadIssued", source);
        Assert.Contains("SqlReadCancellation.Register(read, token)", source);

        var progress = File.ReadAllText(Path.Combine(root!.FullName,
            "src/GmcSmeta.Core/Db/SqlServerActs.ProgressSummary.cs"));
        Assert.Contains("ReadPair(systemsQuery, positionsQuery, ReadSystems, ReadPositions);", progress);
        Assert.Contains("ReadPair(aggregatesQuery, IssuedQuery, ReadAggregates,", progress);
        Assert.Contains("ReadIssuedQuantities(r, token, visibleIds)", progress);
        Assert.Contains("if (batched && positions.Count == 0)", progress);
        Assert.Contains("SUM(al.qty), SUM(al.qty*al.price)", progress);
        Assert.Contains("issued = ReadIssued(conn, contractId, transaction, token);", progress);
        Assert.Contains("if (!hasNext) throw", progress);
        Assert.Contains("if (hasMore) throw", progress);
        Assert.Contains("visibleIds is not null && !visibleIds.Contains(pid)", source);
    }
}
