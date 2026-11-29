using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateBatchMoveTests
{
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void NoncontiguousSelectionMovesAsOneOrderedBlockWithComponents(int direction)
    {
        var rows = new EstimateDragPlan.Position[]
        {
            new(1, 7, null, 0), new(2, 7, null, 1), new(20, 7, 2, 2),
            new(3, 7, null, 3), new(4, 7, null, 4), new(40, 7, 4, 5),
            new(5, 7, null, 6), new(6, 8, null, 0)
        };
        var sections = new EstimateDragPlan.Section[] { new(7, null, 0, "П1"), new(8, null, 1, "П2") };
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(
            EstimateDragPlan.PlanStep(rows, new long[] { 40, 2, 20 }, direction));
        Assert.Equal(new long[] { 2, 4 }, step.Roots);
        var plan = EstimateDragPlan.PlacePositions(rows, sections, step.Roots, step.SystemId, step.AfterId);
        Assert.Equal(direction < 0 ? new long[] { 2, 20, 4, 40, 1, 3, 5, 6 }
            : new long[] { 1, 3, 5, 2, 20, 4, 40, 6 }, plan.Assignments.Select(a => a.Id));
        Assert.False(EstimateDragPlan.ChangesPositionSystems(rows, plan));
    }

    [Fact]
    public void RejectsMixedSystemsAndBoundaryWithoutPartialMovement()
    {
        var rows = new EstimateDragPlan.Position[] { new(1, 7, null, 0), new(2, 7, null, 1), new(3, 8, null, 0) };
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 2 }, -1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 2 }, 1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 3 }, 1));
        Assert.Null(EstimateDragPlan.PlanStep(rows, new long[] { 1, 99 }, 1));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(10)]
    [InlineData(100)]
    public void BlockOrderDoesNotDependOnSelectionEnumeration(int count)
    {
        var rows = Enumerable.Range(1, count + 2).Select(id =>
            new EstimateDragPlan.Position(id, 7, null, id - 1)).ToArray();
        var ids = Enumerable.Range(2, count).Reverse().Select(id => (long)id).ToArray();
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(EstimateDragPlan.PlanStep(rows, ids, -1));
        Assert.Equal(ids.Reverse(), step.Roots);
        Assert.Null(step.AfterId);
    }
}
