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
        Assert.Contains("new SqlCommand(ActSheetPositionsQuery(), conn)", source);
        Assert.Contains("D(15), SqlFlag.Read(r, 16)", source);
        Assert.Contains("closedByOthers.GetValueOrDefault(positionId)", source);
        Assert.DoesNotContain("ReadTracked(", source);
        Assert.Contains("public static Dictionary<long, decimal> ReadIssued", source);
        Assert.Contains("SqlReadCancellation.Register(read, token)", source);
    }
}
