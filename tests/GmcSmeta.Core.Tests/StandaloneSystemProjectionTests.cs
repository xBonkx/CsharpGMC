using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class StandaloneSystemProjectionTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteTarget System(long id,string field="smr_amount")=>new(SqlWriteEntity.System,id,field);
    private static SqlWriteTarget Mode(long id=8)=>new(SqlWriteEntity.Contract,id,"smr_mode");
    private static SqlWriteChange Inverse(SqlWriteChange c)=>new(c.Target,c.Desired,c.Expected);

    private static Dictionary<SqlWriteTarget,SqlWriteValue> Cells()
    {
        var cells=Enumerable.Range(1,33000).ToDictionary(
            id=>new SqlWriteTarget(SqlWriteEntity.Position,id,"price"),_=>V(9d));
        for(long id=1;id<=154;id++)
        {
            cells.Add(System(id),V(id==1?null:(object)4d));
            cells.Add(System(id,"contract_id"),V(8L));
            cells.Add(System(id,"stage_sys_src"),V(null));
        }
        cells.Add(Mode(),V("systems"));
        return cells;
    }

    [Fact]
    public void BulkAmountProjectionSharesImmutableGraphAndExactUndoWithoutNativeSeal()
    {
        var before=new SqlLinkedFinancialGraph.Snapshot(8,Cells());
        var changes=Enumerable.Range(1,9).Select(id=>new SqlWriteChange(System(id),before.Cells[System(id)],V((double)id))).ToArray();
        // One no-op is still a valid exact target in a prepared projection.
        var expected=changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        Assert.Throws<ArgumentException>(()=>before.ProjectCells(changes));
        var after=before.ProjectSystemAmounts(changes);
        Assert.Same(before.Cells.Keys,after.Cells.Keys);
        Assert.Equal(before.Cells.Count,after.Cells.Count);
        Assert.False(after.HasCompleteNativeSnapshot);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(before,after,changes));
        Assert.Equal(expected,SqlLinkedFinancialGraph.Changes(before,after));
        Assert.Same(before.Cells[System(10)],after.Cells[System(10)]);
        Assert.Same(before.Cells[new(SqlWriteEntity.Position,1,"price")],after.Cells[new(SqlWriteEntity.Position,1,"price")]);
        var inverse=changes.Select(Inverse).ToArray();
        var restored=after.ProjectSystemAmounts(inverse);
        Assert.Same(before.Cells.Keys,restored.Cells.Keys);
        Assert.True(SqlLinkedFinancialGraph.IsExactCellChanges(after,restored,inverse));
        Assert.True(SqlLinkedFinancialGraph.Same(before,restored));
        Assert.False(restored.HasCompleteNativeSnapshot);
        Assert.Null(before.Cells[System(1)].Value);
        Assert.Equal(V(1d),after.Cells[System(1)]);
    }

    [Fact]
    public void BulkProjectionRejectsForeignOrStaleOrNonsystemTargetsAndRetainsModeInverse()
    {
        var cells=Cells();
        cells[System(3,"contract_id")]=V(99L);
        cells[System(4,"stage_sys_src")]=V(5L);
        var basis=new SqlLinkedFinancialGraph.Snapshot(8,cells);
        var good=new SqlWriteChange(System(2),V(4d),V(6d));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,good]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(new(SqlWriteEntity.Position,1,"price"),V(9d),V(1d))]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(System(3),V(4d),V(1d))]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(System(4),V(4d),V(1d))]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(Mode(99),V("systems"),V("pos"))]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(Mode(),V("sum"),V("pos"))]));
        Assert.Throws<ArgumentException>(()=>basis.ProjectSystemAmounts([good,new(System(550),V(null),V(1d))]));
        Assert.Throws<SqlWriteDependencyException>(()=>basis.ProjectSystemAmounts([good,new(System(5),V(5d),V(1d))]));
        var mode=new SqlWriteChange(Mode(),V("systems"),V("pos"));
        var changed=basis.ProjectSystemAmounts([good,mode]);
        Assert.Equal(V("pos"),changed.Cells[Mode()]);
        Assert.True(SqlLinkedFinancialGraph.Same(basis,changed.ProjectSystemAmounts([Inverse(good),Inverse(mode)])));
    }
}
