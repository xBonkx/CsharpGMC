using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlStageAllocationBatchBudgetTests
{
    [Fact]
    public void BudgetReservesEverySeparateDependencyAndCountsBothNativeFields()
    {
        const int dependencies=2; // source row + full group
        var max=SqlWriteBinaryCodec.MaxItems;
        var admitted=SqlStageAllocationCommand.AddAllocationTargets(0,(max-dependencies)/2,dependencies);
        Assert.Equal(max-dependencies,admitted);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(admitted,1,dependencies));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(0,int.MaxValue,dependencies));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageAllocationCommand.AddAllocationTargets(0,1,max));
    }
}
