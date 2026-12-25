using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedTerminalShapeCountTests
{
    [Fact]
    public void SyntheticOrChangedMembershipDoesNotAcquireNativeOrCheckedShapeProof()
    {
        var price=new SqlWriteTarget(SqlWriteEntity.Position,17,"price");
        var mode=new SqlWriteTarget(SqlWriteEntity.Contract,7,"smr_mode");
        var before=new SqlLinkedFinancialGraph.Snapshot(7,new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [price]=SqlWriteValue.From(1d), [mode]=SqlWriteValue.From("sum") });
        var after=new SqlLinkedFinancialGraph.Snapshot(7,new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [price]=SqlWriteValue.From(2d), [mode]=SqlWriteValue.From("sum") });
        Assert.Single(SqlLinkedFinancialGraph.Changes(before,after));
        Assert.False(after.HasCompleteNativeSnapshot);
        Assert.False(after.TryCopyCheckedShapeCounts(new int[7])); // no actual native predecessor
        var wrongKey=new SqlLinkedFinancialGraph.Snapshot(7,new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [new(SqlWriteEntity.Position,18,"price")]=SqlWriteValue.From(2d), [mode]=SqlWriteValue.From("sum") });
        Assert.False(SqlLinkedFinancialGraph.Snapshot.SameMembership(before,wrongKey));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlLinkedFinancialGraph.Changes(before,wrongKey));
        var wrongOwner=new SqlLinkedFinancialGraph.Snapshot(8,after.Cells.ToDictionary());
        Assert.False(SqlLinkedFinancialGraph.Snapshot.SameMembership(before,wrongOwner));
        Assert.False(wrongKey.HasCompleteNativeSnapshot);
        Assert.False(wrongKey.TryCopyCheckedShapeCounts(new int[7]));
    }

    [Fact]
    public void NativeShapeCardinalitiesAreNotNativeAuthorityAndCurrentDecoderStillChecksRows()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null && !Directory.Exists(Path.Combine(dir.FullName,"src","GmcSmeta.Core")))dir=dir.Parent;
        Assert.NotNull(dir);
        var source=File.ReadAllText(Path.Combine(dir!.FullName,"src","GmcSmeta.Core","Db","SqlLinkedFinancialGraph.cs"));
        Assert.Contains("HasCompleteNativeSnapshot => nativeCellCounts is not null",source);
        Assert.Contains("private int[]? checkedShapeCounts",source);
        int check=source.IndexOf("before.Cells.Keys.Any(k=>!after.Cells.ContainsKey(k))",StringComparison.Ordinal);
        int retain=source.IndexOf("Interlocked.CompareExchange(ref after.checkedShapeCounts",StringComparison.Ordinal);
        Assert.True(check>=0&&retain>check);
        Assert.Contains("if (!Snapshot.SameMembership(before,after))",source);
        int use=source.IndexOf("else if(graph.TryCopyCheckedShapeCounts(counts))",StringComparison.Ordinal);
        int perRow=source.IndexOf("!MatchesTermCells(reader,graph,entity,id)",use,StringComparison.Ordinal);
        int count=source.IndexOf("if(count!=counts[i]) return false;",perRow,StringComparison.Ordinal);
        Assert.True(use>=0&&perRow>use&&count>perRow);
        Assert.Contains("DecodeWarmLinkedTermsCurrent(reader,graph,token,positionTail:true)",source);
    }
}
