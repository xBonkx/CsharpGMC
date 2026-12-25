using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinarySummaryWorkFifoDeltaTests
{
    private static CostSummaryRow Native(long id,double? workCost,double? workSell,double plan=5d)
    {
        var row=SqlServerCostSummary.MapNativeSummaryPosition(id,2,"QA","m",2d,10d,
            plan,workCost,workSell,null,"","","",true,null);
        var roots=new List<CostSummaryRow>{row};
        SqlServerCostSummary.FinalizePrivateSummaryRows(roots,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true));
        return roots.Single();
    }

    private static SqlWriteAppliedChange Work(long id,string field,double? before,double? after) =>
        new(new(SqlWriteEntity.Position,id,field),SqlWriteValue.From(before),SqlWriteValue.From(after));

    [Fact]
    public void ThirtyNativeWorkReceiptsAdvanceOneExactIndexedSnapshotAndOwnInverse()
    {
        var raw=Enumerable.Range(1,31).Select(i=>SqlServerCostSummary.MapNativeSummaryPosition(i,2,"QA","m",2d,10d,
            5d,i%2==0?null:3d,i%2==0?4d:null,null,"","","",true,null)).ToList();
        var original=SqlServerCostSummary.FinalizePrivateSummaryRows(raw,default,
            new SqlServerCostSummary.SummaryComponentCosts(captureNative:true),openingBounds:true)!
            .Attach(new([(2L,"system",false)],raw,[],[],0m));
        var opening=CostSummaryAmounts.PrepareSnapshot(original);
        var seed=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        Assert.NotSame(original,seed.Data);
        Assert.Same(opening.Amounts,seed.Amounts);
        Assert.Same(seed,CostSummaryAmounts.TryPrepareIndexedSnapshot(opening));
        Assert.True(seed.Exact);
        Assert.Same(seed,CostSummaryAmounts.TryPrepareIndexedSnapshot(seed));
        Assert.All(original.Rows.Zip(seed.Data.Rows),pair=>Assert.Same(pair.First,pair.Second));
        Assert.Null(CostSummaryAmounts.TryPrepareIndexedSnapshot(CostSummaryAmounts.PrepareSnapshot(original with {})));

        var changes=Enumerable.Range(1,30).Select(i=>i%2==0
            ? Work(i,"work_cost",null,7d+i) : Work(i,"work_sell",null,8d+i)).ToArray();
        var mask=changes.ToDictionary(c=>c.Target.Id,c=>SqlPositionFeedProjection.GroupFor(c.Target.Field));
        var ids=mask.Keys.ToHashSet();
        var selected=Assert.IsAssignableFrom<IReadOnlyDictionary<long,CostSummaryRow>>(SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,ids,default));
        Assert.Equal(30,selected.Count);
        Assert.Equal(30,SqlServerCostSummary.SelectUniqueSummaryRows(original,ids,default)!.Count);
        Assert.All(selected,pair=>Assert.Same(original.Rows[(int)pair.Key-1],pair.Value));
        Assert.Null(SqlServerCostSummary.SelectUniqueSummaryRows(seed.Data,new HashSet<long>{1,32},default));
        var duplicate=original with {Rows=SqlServerCostSummary.OwnFinancialRows([..original.Rows,original.Rows[0]],default)};
        Assert.Null(SqlServerCostSummary.SelectUniqueSummaryRows(duplicate,ids,default));
        var observed=changes.Select(c=>c.Target.Field=="work_cost"
            ? Native(c.Target.Id,(double?)c.After.Value,4d)
            : Native(c.Target.Id,3d,(double?)c.After.Value)).ToArray();
        for(int i=0;i<changes.Length;i++)
        {
            Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(original.Rows[i],changes[i],before:true));
            Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(observed[i],changes[i],before:false));
            Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(observed[i] with {},changes[i],before:false));
        }
        var projected=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(seed.Data,mask,observed,out _));
        Assert.Same(original.Rows[30],projected.Rows[30]);
        Assert.Equal(30,CostRowPreview.TryGetChangedIndices(seed.Data.Rows,projected.Rows)!.Count);
        var terminal=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(seed,projected));
        Assert.True(terminal.Exact);
        Assert.Equal(CostSummaryAmounts.Calculate(projected),terminal.Amounts);
        Assert.Equal(opening.Amounts.MaterialCost,terminal.Amounts.MaterialCost);
        Assert.Equal(opening.Amounts.MaterialSell,terminal.Amounts.MaterialSell);
        Assert.True(terminal.Amounts.WorkCost>opening.Amounts.WorkCost);
        Assert.True(terminal.Amounts.WorkSell>opening.Amounts.WorkSell);

        // Only the exact native same roots may restore their old raw NULLs.
        var restored=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryPatchPlanningRows(projected,mask,original.Rows.Take(30).ToArray(),out _));
        var inverse=Assert.IsType<CostSummaryAmounts.Snapshot>(CostSummaryAmounts.TryUpdateSnapshot(terminal,restored));
        Assert.True(inverse.Exact);
        Assert.Equal(opening.Amounts,inverse.Amounts);
        Assert.All(original.Rows.Zip(restored.Rows),pair=>Assert.Same(pair.First,pair.Second));
    }

    [Fact]
    public void WorkReceiptRejectsRoundEqualWrongBitsNullZeroOtherRoleAndUntouchedPlanDrift()
    {
        var old=Native(1,null,4d);
        var current=Native(1,2.67500049d,4d);
        var receipt=Work(1,"work_cost",null,2.67500049d);
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(old,receipt,true));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,0d,4d),receipt,true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(current,receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(1,2.67499951d,4d),receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(Native(2,2.67500049d,4d),receipt,false));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(current,Work(1,"purchase_price",null,2.67500049d),false));
        var changedPlan=Native(1,2.67500049d,4d,Math.BitIncrement(5d));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(changedPlan,receipt,false));
        Assert.False(SqlServerCostSummary.CanPatchPlanningRow(old,changedPlan,SqlPositionFeedFields.WorkCost));
        Assert.False(SqlServerCostSummary.MatchesNativeSummaryWork(current with {NativeProcurementId=9},receipt,false));
    }
}
