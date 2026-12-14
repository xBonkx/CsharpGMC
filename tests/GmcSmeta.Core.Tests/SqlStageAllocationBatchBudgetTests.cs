using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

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

    [Fact]
    public void PutRemainingOnExistingAllocationBindsBothSectionEdgesButNotDerivedMoney()
    {
        const long full = 1, stage = 2, source = 3, sourceSection = 4, targetSection = 5;
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var group = new SqlStageCreationCommand.Original(epoch, full, 1, null, "КП", "header",
            [new(stage, 1, false, false, "Этап", false)], false, null);
        var parent = new SqlStageAllocationCommand.Node(source, null, null, sourceSection, null,
            SqlWriteValue.From(10d), SqlWriteValue.From(""), "copy", null);
        var allocated = parent with { Id = 6, SourceId = source, SystemId = targetSection, SourceSystem = sourceSection,
            Quantity = SqlWriteValue.From(4d) };
        var row = new SqlStageAllocationCommand.Row(source, [parent],
            new Dictionary<long, IReadOnlyList<SqlStageAllocationCommand.Node>> { [stage] = [allocated] },
            [new(stage, allocated.Id, allocated.Quantity)]);

        string Fingerprint(long? fromParent, long? toParent, string sourceDigest, string targetDigest)
        {
            var original = new SqlStageAllocationCommand.Original(group, [stage], [row], false,
                new Dictionary<(long, long), SqlStageAllocationCommand.Section>
                {
                    [(full, sourceSection)] = new(sourceSection, fromParent, sourceDigest),
                    [(stage, sourceSection)] = new(targetSection, toParent, targetDigest)
                });
            return SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original,
                StageBatchPlanner.Action.PutRemaining, stage, operation, session)!.Intent.RequestFingerprint;
        }

        var baseline = Fingerprint(20, 21, "before", "before");
        Assert.NotEqual(baseline, Fingerprint(22, 21, "before", "before"));
        Assert.NotEqual(baseline, Fingerprint(20, 22, "before", "before"));
        Assert.Equal(baseline, Fingerprint(20, 21, "after", "after"));
    }
}
