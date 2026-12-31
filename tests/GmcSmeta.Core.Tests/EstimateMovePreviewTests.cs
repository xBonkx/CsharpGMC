using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateMovePreviewTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static EstimateDocument Document(bool manual, bool extraComponents = false)
    {
        EstimateRow Header(int sy, int sort, string num) => new(RowKind.System, 0, sort, 0,
            false, num, "П" + sy, "", 0, 0, 10, null, false, "") { SystemId = sy };
        EstimateRow Row(int id, int sy, int sort, string num, int? parent = null) =>
            new(RowKind.Position, parent is null ? 1 : 2, sort, id, parent is not null,
                num, "Позиция", "шт", 1, 5, 5, null, false, "")
            { SystemId = sy, ParentPositionId = parent, Formulas = "qty=2+3" };
        var rows = new[] { Header(7, 0, "1"), Row(1, 7, 1, "2"), Row(2, 7, 2, "3"),
            Row(20, 7, 3, "", 2), Row(3, 7, 4, "4"), Header(8, 5, "5"), Row(4, 8, 6, "6") };
        if (extraComponents)
        {
            rows = rows.Take(4).Concat(new[] { Row(21, 7, 4, "", 2), Row(22, 7, 5, "", 2) })
                .Concat(rows.Skip(4)).Select((r, i) => r with { SortKey = i }).ToArray();
        }
        if (manual) rows = rows.Select(r => r with { Num = "X" + r.Id }).ToArray();
        var pos = rows.Where(r => !r.IsSystem).ToArray();
        // Reuse a normal calculator fixture to obtain an authoritative count.
        using var table = new System.Data.DataTable();
        table.Columns.Add("key", typeof(string)); table.Columns.Add("rules", typeof(string));
        table.Rows.Add("qa", "{}");
        using var reader = table.CreateDataReader();
        var totals = Totals.CalculateOne(TagRules.Read(reader),
            new TotalsContract(1, "main", "qa", 22m, "sum", 0m, 0m, 0m, 0m, 0m),
            new[] { new TotalsSystem(7, 0m), new TotalsSystem(8, 0m) },
            pos.Select(r => new TotalsPosition(r.SystemId, r.Qty, r.Price, 0m, r.OutOfKp, r.IsSub)).ToArray(), pos.Length);
        return new EstimateDocument(1, "", "", "", "", "qa", 22m, false, false, "", 2,
            pos.Length, rows, pos, totals) { PrintManualNumbering = manual };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameSectionMoveKeepsOutsideRowsWithTheirNativeRoot(bool manual)
    {
        var baseline = Document(manual, extraComponents: true);
        var number = 1;
        var rows = baseline.Rows.Select(r =>
        {
            var row = r.Id is 3 or 21 ? r with { OutOfKp = true } : r;
            return manual ? row : row with { Num = row.IsSub || row.OutOfKp ? "" : (number++).ToString() };
        }).ToArray();
        var doc = baseline with { Rows = rows, PositionsInOrder = rows.Where(r => !r.IsSystem).ToArray() };
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(doc, new long[] { 2 }, 7, null));
        var entries = doc.PositionsInOrder.Where(r => r.SystemId == 7)
            .Select(r => new SqlSectionOrderOriginal.Entry(r.Id, r.ParentPositionId, r.SortKey, Outside: r.OutOfKp)).ToArray();
        var order = preview.PositionsInOrder.Where(r => r.SystemId == 7).Select(r => (long)r.Id).ToArray();
        Assert.Equal(new long[] { 2, 20, 21, 22, 1, 3 }, order);
        SqlPositionOrderCommand.RequireComponentOrder(entries, order);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlPositionOrderCommand.RequireComponentOrder(entries, new long[] { 2, 20, 3, 21, 22, 1 }));
        Assert.All(preview.PositionsInOrder.Where(r => r.Id is 3 or 21), r => Assert.True(r.OutOfKp));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReordersRootsAndChildrenWithoutChangingConfirmedMoney(bool manual)
    {
        var doc = Document(manual);
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(doc, new long[] { 2, 3 }, 7, null));
        Assert.Equal(new[] { 2, 20, 3, 1, 4 }, preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 3, 4 }, doc.PositionsInOrder.Select(r => r.Id));
        Assert.Same(doc.Totals, preview.Totals);
        Assert.Equal(Enumerable.Range(0, 7), preview.Rows.Select(r => r.SortKey));
        Assert.All(preview.PositionsInOrder, r => Assert.Equal("qty=2+3", r.Formulas));
        Assert.Equal(manual ? new[] { "X2", "X20", "X3", "X1", "X4" } :
            new[] { "2", "", "3", "4", "6" }, preview.PositionsInOrder.Select(r => r.Num));
    }

    [Fact]
    public void AreaSummaryMovesAsWholeBlockWithStableChildrenAndTotals()
    {
        var original = Document(false, extraComponents: true);
        var rows = original.Rows.Select(r => !r.IsSystem && r.Id == 2
            ? r with { IsAreaSummary = true } : r).ToArray();
        var doc = original with { Rows = rows, PositionsInOrder = rows.Where(r => !r.IsSystem).ToArray() };
        var root = doc.PositionsInOrder.Single(r => r.Id == 2);
        var up = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(doc, new[] { root }, -1));
        Assert.Equal(new[] { 2, 20, 21, 22, 1, 3, 4 }, up.Preview.PositionsInOrder.Select(r => r.Id));
        var down = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(up.Preview, new long[] { 2 }, 7, 3));
        Assert.Equal(new[] { 1, 3, 2, 20, 21, 22, 4 }, down.Preview.PositionsInOrder.Select(r => r.Id));
        Assert.True(down.Preview.PositionsInOrder.Single(r => r.Id == 2).IsAreaSummary);
        Assert.All(down.Preview.PositionsInOrder.Where(r => r.Id is 20 or 21 or 22),
            r => Assert.Equal(2, r.ParentPositionId));
        Assert.Same(doc.Totals, down.Preview.Totals);
        Assert.Equal(new[] { 1, 2, 20, 21, 22, 3, 4 }, doc.PositionsInOrder.Select(r => r.Id));
    }

    [Fact]
    public void ConsecutiveStepsPlanAgainstLatestPreviewNotOriginalSnapshot()
    {
        var original = Document(false);
        var current = original;
        var accepted = new List<EstimateDocument>();
        foreach (var direction in new[] { -1, -1, 1, 1, -1 })
        {
            var order = current.PositionsInOrder.Select(r => new EstimateDragPlan.Position(
                r.Id, r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
            var step = Assert.IsType<EstimateDragPlan.StepDestination>(
                EstimateDragPlan.PlanStep(order, new long[] { 3 }, direction));
            current = Assert.IsType<EstimateDocument>(
                EstimateMovePreview.TryCreate(current, step.Roots, step.SystemId, step.AfterId));
            accepted.Add(current);
        }
        Assert.Equal(new[] { 1, 2, 20, 3, 4 }, original.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 3, 2, 20, 4 }, accepted[0].PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 3, 1, 2, 20, 4 }, accepted[1].PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 3, 4 }, accepted[3].PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 3, 2, 20, 4 }, current.PositionsInOrder.Select(r => r.Id));
        Assert.All(accepted, doc => Assert.Same(original.Totals, doc.Totals));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedCrossSystemMovesKeepIdentityAndFlagEveryOwnershipChange(bool manual)
    {
        var original = Document(manual, extraComponents: true);
        var first = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(original, new long[] { 2 }, 8, 4,
                allowCrossSystem: true));
        Assert.True(first.ChangesMoneyOwner);
        Assert.Equal(8L, first.ExpandDestination);
        Assert.Equal(new[] { 1, 3, 4, 2, 20, 21, 22 },
            first.Preview.PositionsInOrder.Select(r => r.Id));
        Assert.All(first.Preview.PositionsInOrder.Where(r => r.Id is 2 or 20 or 21 or 22),
            r => Assert.Equal(8, r.SystemId));

        var reorder = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(first.Preview, new long[] { 2 }, 8, null,
                allowCrossSystem: true));
        Assert.False(reorder.ChangesMoneyOwner);
        Assert.Null(reorder.ExpandDestination);
        Assert.Equal(new[] { 1, 3, 2, 20, 21, 22, 4 },
            reorder.Preview.PositionsInOrder.Select(r => r.Id));
        var back = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(reorder.Preview, new long[] { 2 }, 7, 1,
                allowCrossSystem: true));
        Assert.True(back.ChangesMoneyOwner);
        Assert.Equal(7L, back.ExpandDestination);
        Assert.Equal(original.Rows, back.Preview.Rows);
        Assert.Same(original.Totals, first.Preview.Totals);
        Assert.Same(original.Totals, reorder.Preview.Totals);
        Assert.Same(original.Totals, back.Preview.Totals);

        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(original with { MoneyFromStages = true },
            new long[] { 2 }, 8, 4, allowCrossSystem: true));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(original,
            new long[] { 20 }, 8, 4, allowCrossSystem: true));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(original,
            new long[] { 2 }, 8, 1, allowCrossSystem: true));
    }

    [Fact]
    public void AreaRootTransferKeepsComponentsAtEndOfTheOtherSystemWithoutChangingTotals()
    {
        var original = Document(false, extraComponents: true);
        var rows = original.Rows.Select(r => r.Id == 2 ? r with { IsAreaSummary = true } : r).ToArray();
        var doc = original with { Rows = rows, PositionsInOrder = rows.Where(r => !r.IsSystem).ToArray() };
        var move = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(doc, [2L], 8, 4, allowCrossSystem: true));
        Assert.Equal(new[] { 1, 3, 4, 2, 20, 21, 22 }, move.Preview.PositionsInOrder.Select(r => r.Id));
        Assert.True(move.Preview.PositionsInOrder.Single(r => r.Id == 2).IsAreaSummary);
        Assert.All(move.Preview.PositionsInOrder.Where(r => r.ParentPositionId == 2), r => Assert.Equal(8, r.SystemId));
        Assert.Same(doc.Totals, move.Preview.Totals);
    }

    [Fact]
    public void QueuedSubsectionTransferKeepsPositionsAndRejectsNestedDestination()
    {
        var original = SectionDocument(false);
        var first = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanSectionPlacement(original, 8, 9, null, allowReparent: true));
        Assert.True(first.ChangesMoneyOwner);
        Assert.Equal(9L, first.ExpandDestination);
        Assert.Equal(9L, first.Destination.ParentId);
        Assert.Equal(new[] { 7, 9, 8 }, first.Preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(8, first.Preview.PositionsInOrder.Single(r => r.Id == 4).SystemId);
        Assert.Equal(9, first.Preview.Rows.Single(r => r.IsSystem && r.SystemId == 8).ParentSystemId);
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 8, 8, null, allowReparent: true));
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 8, 7, 9, allowReparent: true));
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(original with { MoneyFromStages = true },
            8, 9, null, allowReparent: true));
        var back = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 8, 7, null, allowReparent: true));
        Assert.True(back.ChangesMoneyOwner);
        Assert.Equal(original.Rows, back.Preview.Rows);
        Assert.Same(original.Totals, back.Preview.Totals);
    }

    [Fact]
    public void QueuedPositionPlacementsUseTheLatestOrderAndExactRootIds()
    {
        var original = Document(false, extraComponents: true);
        var first = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(original, new long[] { 3 }, 7, null));
        Assert.Equal(new[] { 3, 1, 2, 20, 21, 22, 4 },
            first.Preview.PositionsInOrder.Select(r => r.Id));
        var second = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanPositionPlacement(first.Preview, new long[] { 2 }, 7, 3));
        Assert.Equal(new[] { 3, 2, 20, 21, 22, 1, 4 },
            second.Preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(3L, second.Destination.AfterId);
        Assert.Equal(new long[] { 2 }, second.Destination.Roots);
        Assert.Equal(new[] { 1, 2, 20, 21, 22, 3, 4 }, original.PositionsInOrder.Select(r => r.Id));
        Assert.Same(original.Totals, second.Preview.Totals);
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(second.Preview, new long[] { 20 }, 7, null));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(second.Preview, new long[] { 2 }, 8, null));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(second.Preview, new long[] { 2 }, 7, 20));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(second.Preview, new long[] { 2 }, 7, 3));
        Assert.Null(EstimateMovePreview.TryPlanPositionPlacement(second.Preview, new long[] { 2, 2 }, 7, null));
    }

    [Fact]
    public void QueuedSectionPlacementUsesSameParentAndRejectsNoOp()
    {
        var original = SectionDocument(false, lastIsSubsection: true);
        var first = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanSectionPlacement(original, 9, 7, null));
        Assert.Equal(new[] { 7, 9, 8 }, first.Preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 9, 7, null));
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 9, 8, null));
        Assert.Null(EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 7, null, 8));
        var back = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanSectionPlacement(first.Preview, 9, 7, 8));
        Assert.Equal(original.Rows, back.Preview.Rows);
    }

    [Fact]
    public void MixedArrowSeriesUsesActualCurrentRowsAndPreservesOwnership()
    {
        var original = Document(false, extraComponents: true);
        var current = original;
        EstimateRow Position(int id) => current.PositionsInOrder.Single(r => r.Id == id);
        EstimateRow Header(int id) => current.Rows.Single(r => r.IsSystem && r.SystemId == id);

        var first = Assert.IsType<EstimateMovePreview.ComponentArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(current, new[] { Position(22) }, -1));
        Assert.Equal(22L, first.PositionId);
        Assert.Equal(7L, first.SystemId);
        current = first.Preview;
        var second = Assert.IsType<EstimateMovePreview.ComponentArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(current, new[] { Position(22) }, -1));
        current = second.Preview;
        Assert.Equal(new[] { 1, 2, 22, 20, 21, 3, 4 }, current.PositionsInOrder.Select(r => r.Id));
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(current, new[] { Position(22) }, -1));

        var root = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(current, new[] { Position(2) }, -1));
        current = root.Preview;
        Assert.Equal(new[] { 2, 22, 20, 21, 1, 3, 4 }, current.PositionsInOrder.Select(r => r.Id));

        var section = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(current, new[] { Header(8) }, -1));
        Assert.Null(section.Destination.ParentId);
        Assert.Null(section.Destination.AfterId);
        current = section.Preview;
        Assert.Equal(new[] { 8, 7 }, current.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(new[] { 4, 2, 22, 20, 21, 1, 3 }, current.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 21, 22, 3, 4 }, original.PositionsInOrder.Select(r => r.Id));
        Assert.All(current.PositionsInOrder, r =>
        {
            var before = original.PositionsInOrder.Single(p => p.Id == r.Id);
            Assert.Equal(before.SystemId, r.SystemId);
            Assert.Equal(before.ParentPositionId, r.ParentPositionId);
            Assert.Equal(before.Formulas, r.Formulas);
        });
        Assert.Same(original.Totals, current.Totals);
    }

    [Fact]
    public void SubsectionSeriesRejectsStaleRowsAndNeverReparents()
    {
        var original = SectionDocument(false, lastIsSubsection: true);
        var selected = original.Rows.Single(r => r.IsSystem && r.SystemId == 9);
        var first = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(original, new[] { selected }, -1));
        Assert.Equal(7L, first.Destination.ParentId);
        Assert.Null(first.Destination.AfterId);
        var next = first.Preview;
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(next, new[] { selected }, 1));
        var current = next.Rows.Single(r => r.IsSystem && r.SystemId == 9);
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(next, new[] { current }, -1));
        var back = Assert.IsType<EstimateMovePreview.SectionArrowStep>(
            EstimateMovePreview.TryPlanArrowStep(next, new[] { current }, 1));
        Assert.Equal(7L, back.Destination.ParentId);
        Assert.Equal(8L, back.Destination.AfterId);
        Assert.Equal(original.Rows, back.Preview.Rows);
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(next,
            new[] { current, next.PositionsInOrder[0] }, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReusedRootArrowOrderMatchesFreshPlacementAcrossMixedMoves(bool manual)
    {
        var original = Document(manual, extraComponents: true);
        var current = original;
        for (var i = 0; i < 32; i++)
        {
            var roots = current.PositionsInOrder.Where(r => r.SystemId == 7 && r.ParentPositionId is null).ToArray();
            // Alternate multi-root and singleton moves with their inverse.
            var (selection, direction) = (i % 4) switch
            {
                0 => (roots.Take(2).ToArray(), 1),
                1 => (roots.Skip(1).ToArray(), -1),
                2 => (new[] { roots[1] }, -1),
                _ => (new[] { roots[0] }, 1)
            };
            var before = current.Rows.ToArray();
            var arrow = Assert.IsType<EstimateMovePreview.PositionsArrowStep>(
                EstimateMovePreview.TryPlanArrowStep(current, selection, direction));
            var destination = arrow.Destination;
            // The public placement route has no prepared vector: it builds a
            // fresh one after the same complete snapshot validation.
            var fresh = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(current,
                destination.Roots, destination.SystemId, destination.AfterId));
            Assert.Equal(fresh.Rows.ToArray(), arrow.Preview.Rows.ToArray());
            Assert.Equal(fresh.PositionsInOrder.ToArray(), arrow.Preview.PositionsInOrder.ToArray());
            Assert.Same(original.Totals, arrow.Preview.Totals);
            Assert.Equal(before, current.Rows.ToArray());
            current = arrow.Preview;
        }
        Assert.Equal(original.Rows.ToArray(), current.Rows.ToArray());
    }

    [Fact]
    public void PreparedRootOrderDoesNotBypassCompleteSnapshotOrBoundaryChecks()
    {
        var doc = Document(false, extraComponents: true);
        var selected = new[] { doc.PositionsInOrder.Single(r => r.Id == 2) };
        Assert.IsType<EstimateMovePreview.PositionsArrowStep>(EstimateMovePreview.TryPlanArrowStep(doc, selected, 1));
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(doc with
        { PositionsInOrder = doc.PositionsInOrder.Reverse().ToArray() }, selected, 1));
        var duplicate = doc.Rows.Select(r => r.Id == 3 && !r.IsSystem ? r with { Id = 1 } : r).ToArray();
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(doc with
        { Rows = duplicate, PositionsInOrder = duplicate.Where(r => !r.IsSystem).ToArray() }, selected, 1));
        var sparse = doc.Rows.Select(r => r.Id == 4 && !r.IsSystem ? r with { SortKey = 999 } : r).ToArray();
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(doc with
        { Rows = sparse, PositionsInOrder = sparse.Where(r => !r.IsSystem).ToArray() }, selected, 1));
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(doc, new[] { doc.PositionsInOrder.Single(r => r.Id == 3) }, 1));
        Assert.Null(EstimateMovePreview.TryPlanArrowStep(doc, new[] { selected[0], doc.PositionsInOrder.Single(r => r.Id == 4) }, 1));
    }

    [Fact]
    public void SingleRootStepUsesTheSamePreviewWithoutMovingAComponentAlone()
    {
        var doc = Document(false);
        var order = doc.PositionsInOrder.Select(r => new EstimateDragPlan.Position(r.Id,
            r.SystemId, r.ParentPositionId, r.SortKey)).ToArray();
        var step = Assert.IsType<EstimateDragPlan.StepDestination>(EstimateDragPlan.PlanStep(order, new long[] { 2 }, -1));
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(doc, step.Roots, step.SystemId, step.AfterId));
        Assert.Equal(new[] { 2, 20, 1, 3, 4 }, preview.PositionsInOrder.Select(r => r.Id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CrossSystemBlockPreviewKeepsIdsHierarchyAndMarksMoneyPending(bool manual, bool subsection)
    {
        var doc = Document(manual);
        if (subsection)
        {
            var nested = doc.Rows.Select(r => r.SystemId != 8 ? r : r.IsSystem
                ? r with { ParentSystemId = 7, Level = 1 }
                : r with { Level = 2 }).ToArray();
            doc = doc with { Rows = nested, PositionsInOrder = nested.Where(r => !r.IsSystem).ToArray() };
        }
        // Selecting a component and its parent does not duplicate that root.
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreate(
            doc, new long[] { 20, 2, 3 }, 8, 4, allowCrossSystem: true, out var moneyPending));
        Assert.True(moneyPending);
        Assert.Equal(new[] { 1, 4, 2, 20, 3 }, preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 3, 4 }, doc.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(Enumerable.Range(0, 7), preview.Rows.Select(r => r.SortKey));
        var moved = preview.PositionsInOrder.Where(r => r.Id is 2 or 20 or 3).ToArray();
        Assert.All(moved, r =>
        {
            Assert.Equal(8, r.SystemId);
            Assert.Equal((subsection ? 2 : 1) + (r.IsSub ? 1 : 0), r.Level);
            var prior = doc.PositionsInOrder.Single(p => p.Id == r.Id);
            Assert.Equal(prior.Formulas, r.Formulas);
            Assert.Equal(prior.ParentPositionId, r.ParentPositionId);
            Assert.Equal(prior.Amount, r.Amount);
            Assert.Equal(7, prior.SystemId);
        });
        Assert.Equal(2, moved.Single(r => r.Id == 20).ParentPositionId);
        Assert.Same(doc.Totals, preview.Totals); // UI must show pending, not these values as fresh totals.
        Assert.Equal(manual ? new[] { "X1", "X4", "X2", "X20", "X3" } :
            new[] { "2", "4", "5", "", "6" }, preview.PositionsInOrder.Select(r => r.Num));
    }

    [Theory]
    [InlineData(false, -1)]
    [InlineData(false, 1)]
    [InlineData(true, -1)]
    [InlineData(true, 1)]
    public void ComponentStepSwapsOnlyAdjacentSiblings(bool manual, int direction)
    {
        var doc = Document(manual, extraComponents: true);
        var preview = Assert.IsType<EstimateDocument>(
            EstimateMovePreview.TryCreateComponentStep(doc, 21, direction));
        var expected = direction < 0 ? new[] { 1, 2, 21, 20, 22, 3, 4 } :
            new[] { 1, 2, 20, 22, 21, 3, 4 };
        Assert.Equal(expected, preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(new[] { 1, 2, 20, 21, 22, 3, 4 }, doc.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(Enumerable.Range(0, doc.Rows.Count), preview.Rows.Select(r => r.SortKey));
        foreach (var row in preview.PositionsInOrder)
        {
            var original = doc.PositionsInOrder.Single(p => p.Id == row.Id);
            Assert.Equal(original, row with { SortKey = original.SortKey });
        }
        Assert.Same(doc.Totals, preview.Totals);
    }

    [Fact]
    public void ComponentStepNeverCrossesParentOrUsesRootAsComponent()
    {
        var doc = Document(false, extraComponents: true);
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc, 20, -1));
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc, 22, 1));
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc, 2, 1));
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc, 999, 1));
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc, 21, 0));
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc with { Positions = 999 }, 21, 1));
        var bad = doc.Rows.Select(r => r.Id == 22 ? r with { SystemId = 8 } : r).ToArray();
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc with
        {
            Rows = bad, PositionsInOrder = bad.Where(r => !r.IsSystem).ToArray()
        }, 21, 1));
        var nested = doc.Rows.Select(r => r.Id == 22 ? r with { ParentPositionId = 21 } : r).ToArray();
        Assert.Null(EstimateMovePreview.TryCreateComponentStep(doc with
        {
            Rows = nested, PositionsInOrder = nested.Where(r => !r.IsSystem).ToArray()
        }, 21, -1));
    }

    private static EstimateDocument SectionDocument(bool manual, bool lastIsSubsection = false)
    {
        var doc = Document(manual);
        var nested = doc.Rows.Select(r => r.SystemId != 8 ? r : r.IsSystem
            ? r with { ParentSystemId = 7, Level = 1 }
            : r with { Level = 2 }).ToList();
        var last = nested.First(r => r.IsSystem) with
        {
            SystemId = 9, SortKey = nested.Count, Name = "П9",
            Num = manual ? "manual-9" : "7",
            ParentSystemId = lastIsSubsection ? 7 : null,
            Level = lastIsSubsection ? 1 : 0
        };
        nested.Add(last);
        return doc with { Systems = 3, Rows = nested,
            PositionsInOrder = nested.Where(r => !r.IsSystem).ToArray() };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WholeSystemMovesWithSubsectionsAndAllPositionIds(bool manual)
    {
        var doc = SectionDocument(manual);
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreateSection(
            doc, 7, null, 9, allowReparent: false, out var moneyPending));
        Assert.False(moneyPending);
        Assert.Equal(new[] { 9, 7, 8 }, preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(new[] { 7, 8, 9 }, doc.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(7, preview.Rows.Single(r => r.IsSystem && r.SystemId == 8).ParentSystemId);
        Assert.Equal(doc.PositionsInOrder.Select(r => r.Id), preview.PositionsInOrder.Select(r => r.Id));
        Assert.Equal(Enumerable.Range(0, doc.Rows.Count), preview.Rows.Select(r => r.SortKey));
        Assert.Equal(manual ? new[] { "manual-9", "X0", "X1", "X2", "X20", "X3", "X0", "X4" } :
            new[] { "1", "2", "3", "4", "", "5", "6", "7" }, preview.Rows.Select(r => r.Num));
        Assert.Same(doc.Totals, preview.Totals);
    }

    [Fact]
    public void SiblingSubsectionReorderDoesNotChangeMoney()
    {
        var doc = SectionDocument(false, lastIsSubsection: true);
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreateSection(
            doc, 8, 7, 9, allowReparent: false, out var moneyPending));
        Assert.False(moneyPending);
        Assert.Equal(new[] { 7, 9, 8 }, preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(7, preview.Rows.Single(r => r.IsSystem && r.SystemId == 8).ParentSystemId);
        Assert.Equal(8, preview.PositionsInOrder.Single(r => r.Id == 4).SystemId);
        Assert.Same(doc.Totals, preview.Totals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SubsectionReparentKeepsPositionOwnershipAndRequiresMoneyReadback(bool manual)
    {
        var doc = SectionDocument(manual);
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreateSection(
            doc, 8, 9, null, allowReparent: true, out var moneyPending));
        Assert.True(moneyPending);
        Assert.Equal(new[] { 7, 9, 8 }, preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        var moved = preview.Rows.Single(r => r.IsSystem && r.SystemId == 8);
        Assert.Equal(9, moved.ParentSystemId);
        Assert.Equal(1, moved.Level);
        Assert.Equal(7, doc.Rows.Single(r => r.IsSystem && r.SystemId == 8).ParentSystemId);
        var position = preview.PositionsInOrder.Single(r => r.Id == 4);
        Assert.Equal(8, position.SystemId);
        Assert.Equal(2, position.Level);
        Assert.Equal("qty=2+3", position.Formulas);
        Assert.Same(doc.Totals, preview.Totals);
        Assert.Null(EstimateMovePreview.TryCreateSection(doc, 8, 9, null, false, out moneyPending));
        Assert.False(moneyPending);
        Assert.Null(EstimateMovePreview.TryCreateSection(doc with { MoneyFromStages = true },
            8, 9, null, true, out moneyPending));
        Assert.False(moneyPending);
    }

    [Fact]
    public void SectionPreviewRejectsInvalidTargetAndIncompleteSnapshot()
    {
        var doc = SectionDocument(false);
        Assert.Null(EstimateMovePreview.TryCreateSection(doc, 8, 999, null, true, out _));
        Assert.Null(EstimateMovePreview.TryCreateSection(doc, 8, null, null, true, out _));
        Assert.Null(EstimateMovePreview.TryCreateSection(doc, 7, 9, null, true, out _));
        Assert.Null(EstimateMovePreview.TryCreateSection(doc, 7, null, 7, true, out _));
        Assert.Null(EstimateMovePreview.TryCreateSection(doc with { Systems = 99 }, 7, null, 9, true, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectionSiblingOrderDoesNotInheritThePositionMutationBudget(bool manual)
    {
        var basis = SectionDocument(manual);
        var template = basis.PositionsInOrder.First();
        var rows = new List<EstimateRow> { basis.Rows.First() };
        var count = EstimateDragPlan.MaxPositions + 1;
        for (var i = 1; i <= count; i++)
            rows.Add(template with { Id = i, SortKey = i, Num = manual ? $"p{i}" : (i + 1).ToString() });
        rows.AddRange(basis.Rows.Where(r => r.IsSystem && r.SystemId != 7).Select((r, i) =>
            r with { SortKey = count + i + 1, Num = manual ? r.Num : (count + i + 2).ToString() }));
        var document = basis with
        {
            Rows = rows, Positions = count, PositionsInOrder = rows.Where(r => !r.IsSystem).ToArray(),
            Totals = basis.Totals with { Positions = count }
        };
        var preview = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreateSection(
            document, 7, null, 9, allowReparent: false, out var moneyPending));
        Assert.False(moneyPending);
        Assert.Equal(new[] { 9, 7, 8 }, preview.Rows.Where(r => r.IsSystem).Select(r => r.SystemId));
        Assert.Equal(document.PositionsInOrder.Select(r => r.Id), preview.PositionsInOrder.Select(r => r.Id));
        Assert.Same(document.Totals, preview.Totals);
        foreach (var pair in document.PositionsInOrder.Zip(preview.PositionsInOrder))
            Assert.Equal(pair.First, pair.Second with { SortKey = pair.First.SortKey, Num = pair.First.Num });
        // Position mutation and money-owner changes retain their original budget.
        Assert.Null(EstimateMovePreview.TryCreate(document, new long[] { 1 }, 7, null));
        Assert.Null(EstimateMovePreview.TryCreateSection(document, 8, 9, null, true, out _));
        Assert.Null(EstimateMovePreview.TryCreateSection(document with { Positions = count - 1 },
            7, null, 9, false, out _));
        var back = Assert.IsType<EstimateDocument>(EstimateMovePreview.TryCreateSection(
            preview, 7, null, null, false, out _));
        Assert.Equal(document.Rows, back.Rows);
    }

    [Fact]
    public void CrossSystemMoneyFromStagesAndInvalidSnapshotRemainAuthoritativeOnly()
    {
        var doc = Document(false);
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 2, 3 }, 8, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc with { MoneyFromStages = true },
            new long[] { 2, 3 }, 8, null, allowCrossSystem: true, out var moneyPending));
        Assert.False(moneyPending);
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 999 }, 8, null,
            allowCrossSystem: true, out moneyPending));
        Assert.False(moneyPending);
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 999 }, 7, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc with { Positions = 99 }, new long[] { 2 }, 7, null));
        Assert.Null(EstimateMovePreview.TryCreate(doc, new long[] { 2 }, 7, 20));
    }

    // Bind once to the actual production renumberer, without widening its private API.
    private static readonly Func<EstimateDocument, List<EstimateRow>, EstimateDocument?> Renumber =
        typeof(EstimateMovePreview).GetMethod("Renumber", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static)!.CreateDelegate<Func<EstimateDocument, List<EstimateRow>, EstimateDocument?>>();

    [Theory]
    [InlineData("ru-RU", false)]
    [InlineData("en-US", false)]
    [InlineData("ar-SA", false)]
    [InlineData("ru-RU", true)]
    public void ReorderNumberingMatchesLegacyCultureSpecialRowsAndManualLabels(string culture, bool manual)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(culture);
            var baseline = Document(manual, extraComponents: true);
            int number = 1;
            var rows = baseline.Rows.Select(original =>
            {
                var row = original.IsSystem && original.SystemId == 7
                    ? original with { Name = "\u0411\u0435\u0437 \u0441\u0438\u0441\u0442\u0435\u043c\u044b" }
                    : original.Id == 3 ? original with { OutOfKp = true } : original;
                string num = manual ? row.Id == 20 ? null! : row.Id == 21 ? "" : row.Num :
                    row.IsSystem ? row.SystemId == 7 ? "" : (number++).ToString() :
                    row.IsSub || row.OutOfKp ? "" : (number++).ToString();
                return row with { Num = num };
            }).ToArray();
            var doc = baseline with { Rows = rows, PositionsInOrder = rows.Where(r => !r.IsSystem).ToArray() };
            Assert.Null(LegacyRenumber(doc, rows.Skip(1).ToList()));
            Assert.Null(Renumber(doc, rows.Skip(1).ToList()));
            var oldNext = rows.ToList();
            var next = rows.ToList();
            (oldNext[1], oldNext[6]) = (oldNext[6], oldNext[1]);
            (next[1], next[6]) = (next[6], next[1]);
            var expected = Assert.IsType<EstimateDocument>(LegacyRenumber(doc, oldNext));
            var observed = Assert.IsType<EstimateDocument>(Renumber(doc, next));
            Assert.Equal(expected.Rows.ToArray(), observed.Rows.ToArray());
            Assert.Equal(expected.PositionsInOrder.ToArray(), observed.PositionsInOrder.ToArray());
            Assert.Same(doc.Totals, observed.Totals);
            Assert.Same(rows[3], observed.Rows[3]); // component in place stays the exact row
            Assert.Equal(Enumerable.Range(0, rows.Length), doc.Rows.Select(r => r.SortKey));
            Assert.Equal(1, doc.Rows[1].Id);
            Assert.Equal(3, observed.Rows[1].Id);
            if (manual) Assert.Null(observed.Rows.Single(r => r.Id == 20).Num);
            else
            {
                // Reject wrong original numbering (including null instead of
                // empty) rather than silently accepting a new display basis.
                foreach (var (index, badNumber) in new (int, string?)[] { (0, null), (0, "1"), (1, "01"), (1, ""), (3, null), (3, "0") })
                {
                    var invalid = rows.ToArray();
                    invalid[index] = rows[index] with { Num = badNumber! };
                    var wrong = doc with { Rows = invalid, PositionsInOrder = invalid.Where(r => !r.IsSystem).ToArray() };
                    var same = invalid.ToList();
                    Assert.Null(LegacyRenumber(wrong, invalid.ToList()));
                    Assert.Null(Renumber(wrong, same));
                    Assert.Equal(invalid, same.ToArray());
                }
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(300)]
    [InlineData(2500)]
    [InlineData(25000)]
    public void ReorderNumberingAllocatesOnlyChangedLabels(int count)
    {
        var basis = Document(false);
        var rows = new EstimateRow[count];
        rows[0] = basis.Rows[0];
        var template = basis.Rows[1];
        for (var i = 1; i < count; i++)
            rows[i] = template with { Id = i, SortKey = i, Num = (i + 1).ToString() };
        var doc = basis with
        {
            Rows = rows, Systems = 1, Positions = count - 1,
            PositionsInOrder = rows[1..], Totals = basis.Totals with { Positions = count - 1 }
        };
        // Same adjacent root swap every repetition; each private planner call
        // receives its own mutable next list, never the source snapshot.
        List<EstimateRow> AdjacentSwap()
        {
            var next = rows.ToList();
            (next[1], next[2]) = (next[2], next[1]);
            return next;
        }
        var exact = Assert.IsType<EstimateDocument>(LegacyRenumber(doc, AdjacentSwap()));
        var preview = Assert.IsType<EstimateDocument>(Renumber(doc, AdjacentSwap()));
        Assert.Equal(exact.Rows.ToArray(), preview.Rows.ToArray());
        Assert.Equal(exact.PositionsInOrder.ToArray(), preview.PositionsInOrder.ToArray());
        Assert.Same(rows[^1], preview.Rows[^1]);
        Assert.Same(doc.Totals, preview.Totals);
        (long Bytes, long Rows) Measure(bool legacy, int n)
        {
            long result = 0;
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < n; i++)
                result += (legacy ? LegacyRenumber(doc, AdjacentSwap()) : Renumber(doc, AdjacentSwap()))!.Rows.Count;
            return (GC.GetAllocatedBytesForCurrentThread() - start, result);
        }
        int repeats = count > 10000 ? 32 : count > 1000 ? 128 : 1000;
        _ = Measure(true, repeats);
        _ = Measure(false, repeats);
        var before = Measure(true, repeats);
        var after = Measure(false, repeats);
        Assert.Equal((long)count * repeats, before.Rows);
        Assert.Equal(before.Rows, after.Rows);
        output.WriteLine($"{count} rows, {repeats} adjacent swaps: {before.Bytes} -> {after.Bytes} bytes");
        Assert.True(after.Bytes < before.Bytes, $"Expected less allocation: {before.Bytes} -> {after.Bytes} bytes");
    }

    // Verbatim previous production numbering logic for behavior/allocation parity.
    private static EstimateDocument? LegacyRenumber(EstimateDocument source, List<EstimateRow> next)
    {
        if (next.Count != source.Rows.Count) return null;
        // Exact reader convention; manual labels are never rewritten.
        int number = 1;
        string Number(EstimateRow row) => source.PrintManualNumbering ? row.Num :
            row.IsSystem ? (row.Name == "Без системы" ? "" : (number++).ToString()) :
            row.IsSub || row.OutOfKp ? "" : (number++).ToString();
        if (!source.Rows.All(r => r.Num == Number(r))) return null;
        number = 1;
        for (var i = 0; i < next.Count; i++)
        {
            var row = next[i];
            var num = Number(row);
            if (row.SortKey != i || row.Num != num) next[i] = row with { SortKey = i, Num = num };
        }
        return source with { Rows = next, PositionsInOrder = next.Where(r => !r.IsSystem).ToArray() };
    }
}
