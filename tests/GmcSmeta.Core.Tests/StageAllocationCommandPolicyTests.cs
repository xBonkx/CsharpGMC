using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageAllocationCommandPolicyTests
{
    [Fact]
    public void DirectQuantityKeepsSixDecimalBankersRoundingAndLimits()
    {
        Assert.Equal((1.234566m, (string?)null),
            StageAllocationCommandPolicy.PrepareQuantity(1, 2, 1.2345665m, null));
        Assert.Equal((1.234568m, (string?)null),
            StageAllocationCommandPolicy.PrepareQuantity(1, 2, 1.2345675m, null));
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(0, 2, 1m, null).Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 0, 1m, null).Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, -0.000001m, null).Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, NumberText.MaxNumber + 1m, null).Error);

        // A single display unit or a hidden native FLOAT difference must
        // still run the scoped commitment check; legacy epsilon stays intact.
        Assert.False(SqlServerStages.ScopedRootQuantityChanges(SqlWriteValue.From(3d), 3m));
        Assert.True(SqlServerStages.ScopedRootQuantityChanges(SqlWriteValue.From(3d), 3.000001m));
        Assert.True(SqlServerStages.ScopedRootQuantityChanges(SqlWriteValue.From(3.0000001d), 3m));
        Assert.True(SqlServerStages.ScopedRootQuantityChanges(SqlWriteValue.From(null), 3m));
        Assert.False(StageMutationPolicy.ChangesQuantity(3m, 3.000001m));
    }

    [Fact]
    public void FormulaMustMatchNormalizedPositiveQuantity()
    {
        Assert.Null(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 12m, "=3*4").Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 13m, "=3*4").Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 12m, "3*4").Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 12m, "=12").Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 0m, "=2-2").Error);
        Assert.NotNull(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 0.000001m, "=1/1000000").Error);
        Assert.Null(StageAllocationCommandPolicy.PrepareQuantity(1, 2, 0m, null).Error);

        const string original = "{\"price\":\"=2*3\",\"qty\":\"=1+2\",\"extra\":{\"x\":4}}";
        var changed = SqlServerStages.StageQtyFormulas(original, "=6/2");
        Assert.Equal("=6/2", EstimateCellFormula.Read(changed, "qty"));
        Assert.Equal("=2*3", EstimateCellFormula.Read(changed, "price"));
        using var parsed = System.Text.Json.JsonDocument.Parse(changed);
        Assert.Equal(4, parsed.RootElement.GetProperty("extra").GetProperty("x").GetInt32());
        Assert.Throws<InvalidOperationException>(() => SqlServerStages.StageQtyFormulas("{", "=1+2"));
    }

    [Fact]
    public void SnapshotAndTransferKeepOriginalTolerance()
    {
        Assert.True(StageAllocationCommandPolicy.MatchesQuantity(2m, 2.000001m));
        Assert.False(StageAllocationCommandPolicy.MatchesQuantity(2m, 2.0000011m));
        Assert.False(StageAllocationCommandPolicy.HasTransferableRest(-2m));
        Assert.False(StageAllocationCommandPolicy.HasTransferableRest(0.000001m));
        Assert.True(StageAllocationCommandPolicy.HasTransferableRest(0.0000011m));
        Assert.Equal(0m, StageAllocationCommandPolicy.ComputedRest(-2m));
        Assert.Equal(0.000002m, StageAllocationCommandPolicy.ComputedRest(0.0000015m));
    }

    [Fact]
    public void ChildScalingPreservesHistoricRoundingAndTinySourceFallback()
    {
        Assert.Equal(1.235d, StageAllocationCommandPolicy.ScaleChild(1.2345d, 1m, 1m), 10);
        Assert.Equal(-1.235d, StageAllocationCommandPolicy.ScaleChild(-1.2345d, 1m, 1m), 10);
        Assert.Equal(3d, StageAllocationCommandPolicy.ScaleChild(12d, 8m, 2m), 10);
        Assert.Equal(12d, StageAllocationCommandPolicy.ScaleChild(12d, 0.000001m, 2m));

        // A no-op is the exact native value, not just the same displayed qty.
        Assert.True(SqlServerStages.MatchesNativeStageChildQuantity(3d, 3d));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(3.0000001d, 3d));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(null, 0d));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(-0d, 0d));
        Assert.True(SqlServerStages.MatchesNativeStageChildQuantity(-0d, -0d));
        Assert.False(SqlServerStages.MatchesNativeStageChildQuantity(double.NaN, double.NaN));
    }

    [Fact]
    public void BatchInputRejectsForeignTargetDuplicateRowsAndInvalidAction()
    {
        var ids = new[] { 1L };
        var stages = new[] { 10L, 11L };
        var rows = new[] { new StageBatchPlanner.Snapshot(1, 10m, 5m, new[] { 2m, 3m }) };
        Assert.Null(StageAllocationCommandPolicy.BatchInputError(1, 10, StageBatchPlanner.Action.PutRemaining, ids, stages, rows));
        Assert.Null(StageAllocationCommandPolicy.BatchInputError(1, null, StageBatchPlanner.Action.ReturnSelected, ids, stages, rows));
        Assert.NotNull(StageAllocationCommandPolicy.BatchInputError(1, 12, StageBatchPlanner.Action.PutRemaining, ids, stages, rows));
        Assert.NotNull(StageAllocationCommandPolicy.BatchInputError(1, 10, StageBatchPlanner.Action.ReturnSelected, ids, stages, rows));
        Assert.NotNull(StageAllocationCommandPolicy.BatchInputError(1, 10, StageBatchPlanner.Action.PutRemaining, new[] { 1L, 1L }, stages, rows));
        Assert.NotNull(StageAllocationCommandPolicy.BatchInputError(1, 10, (StageBatchPlanner.Action)99, ids, stages, rows));
        Assert.NotNull(StageAllocationCommandPolicy.BatchInputError(1, 10, StageBatchPlanner.Action.PutRemaining, ids, new[] { 10L, 10L }, rows));
    }
}
