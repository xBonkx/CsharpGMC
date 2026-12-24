using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateDragPlanTests
{
    private static readonly EstimateDragPlan.Section[] Sections =
    {
        new(1, null, 0, "П1"), new(2, 1, 1, "П1-1"),
        new(3, null, 2, "В1"), new(4, 3, 3, "В1-1"),
    };
    private static readonly EstimateDragPlan.Position[] Positions =
    {
        new(10, 1, null, 0), new(11, 1, 10, 1),
        new(12, 1, null, 2), new(20, 3, null, 0),
        new(21, 3, 20, 1), new(22, 3, null, 2)
    };

    [Fact]
    public void ComponentSelectionMovesWholeRootAndEverySibling()
    {
        var p = EstimateDragPlan.PlacePositions(Positions, Sections,
            new long[] { 11 }, 3, 20);
        Assert.True(p.Changed);
        Assert.Equal(new long[] { 10 }, p.MovedRoots);
        Assert.Equal(new long[] { 20, 21, 10, 11, 22 },
            p.Assignments.Where(x => x.SystemId == 3)
                .OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(new long[] { 12 },
            p.Assignments.Where(x => x.SystemId == 1).Select(x => x.Id));
    }

    [Fact]
    public void MultipleRootsPreserveUserSelectionOrder()
    {
        var p = EstimateDragPlan.PlacePositions(Positions, Sections,
            new long[] { 22, 12 }, 3, null);
        Assert.Equal(new long[] { 22, 12, 20 },
            p.Assignments.Where(x => x.SystemId == 3 && x.Id is 22 or 12 or 20)
                .OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(Positions.Length, p.Assignments.Count);
    }

    [Fact]
    public void ParentEstimateReorderPreservesSystemAndComponentIdentity()
    {
        var plan = EstimateDragPlan.PlacePositions(Positions, Sections, new long[] { 12 }, 1, null);
        Assert.True(plan.Changed);
        Assert.False(EstimateDragPlan.ChangesPositionSystems(Positions, plan));
        Assert.Equal(new long[] { 12, 10, 11 }, plan.Assignments.Where(x => x.SystemId == 1)
            .OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(Positions.Select(x => x.Id).Order(), plan.Assignments.Select(x => x.Id).Order());
        var cross = EstimateDragPlan.PlacePositions(Positions, Sections, new long[] { 12 }, 3, null);
        Assert.True(EstimateDragPlan.ChangesPositionSystems(Positions, cross));
    }

    [Fact]
    public void MovingAfterSelfIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlacePositions(Positions, Sections,
                new long[] { 11 }, 1, 10));
    }

    [Fact]
    public void MovingSystemMovesItsSubsectionsTogether()
    {
        var moved = EstimateDragPlan.PlaceGroup(Sections, 1, 3);
        Assert.True(moved.Changed);
        Assert.Equal(new long[] { 3, 4, 1, 2 },
            moved.Assignments.OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(1, moved.Assignments.Single(x => x.Id == 2).ParentId);
    }

    [Fact]
    public void MovingSubsectionToDifferentSystemReparentsOnlySubsection()
    {
        var moved = EstimateDragPlan.PlaceSubsection(Sections, 2, 3, 4);
        Assert.True(moved.Changed);
        Assert.Equal(3, moved.Assignments.Single(x => x.Id == 2).ParentId);
        Assert.Equal(new long[] { 1, 3, 4, 2 },
            moved.Assignments.OrderBy(x => x.Order).Select(x => x.Id));
    }

    [Fact]
    public void ReparentingIsDifferentFromReorderingWithinOneSystem()
    {
        var reordered = EstimateDragPlan.PlaceSubsection(Sections, 2, 1, null);
        Assert.False(EstimateDragPlan.ReparentsSection(Sections, reordered, 2));

        var moved = EstimateDragPlan.PlaceSubsection(Sections, 2, 3, null);
        Assert.True(EstimateDragPlan.ReparentsSection(Sections, moved, 2));
        Assert.False(EstimateDragPlan.ReparentsSection(Sections, moved, 4));
    }

    [Fact]
    public void DraggingSubsectionAsSystemMovesWholeParentGroupLikePython()
    {
        var moved = EstimateDragPlan.PlaceGroup(Sections, 2, 4);
        Assert.Equal(new long[] { 3, 4, 1, 2 },
            moved.Assignments.OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(1, moved.Assignments.Single(x => x.Id == 2).ParentId);
    }

    [Fact]
    public void InvalidSectionTreeIsRejectedBeforeDrag()
    {
        var bad = new[]
        {
            new EstimateDragPlan.Section(1, 2, 0, "Цикл"),
            new EstimateDragPlan.Section(2, 1, 1, "Цикл")
        };
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlaceGroup(bad, 1, null));
        var self = Sections.Select(x => x.Id == 2 ? x with { ParentId = 2 } : x).ToArray();
        var nested = Sections.Select(x => x.Id == 4 ? x with { ParentId = 2 } : x).ToArray();
        var foreign = Sections.Select(x => x.Id == 4 ? x with { ParentId = 999 } : x).ToArray();
        foreach (var malformed in new[] { self, nested, foreign })
            Assert.Throws<InvalidOperationException>(() =>
                EstimateDragPlan.PlaceSubsection(malformed, 2, 3, null));
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlaceSubsection(Sections, 2, 2, null));
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlaceSubsection(Sections, 2, 3, 2));
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlaceSubsection(Sections, 1, 3, null));
    }

    [Fact]
    public void SubsectionCanGoFirstUnderNewSystem()
    {
        var moved = EstimateDragPlan.PlaceSubsection(Sections, 2, 3, null);
        Assert.Equal(new long[] { 1, 3, 2, 4 },
            moved.Assignments.OrderBy(x => x.Order).Select(x => x.Id));
    }

    [Fact]
    public void RejectForeignPositionAndUnrelatedAnchor()
    {
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlacePositions(Positions, Sections, new long[] { 999 }, 3, null));
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlacePositions(Positions, Sections, new long[] { 10 }, 3, 12));
        Assert.Throws<InvalidOperationException>(() =>
            EstimateDragPlan.PlaceGroup(Sections, 1, 2));
    }

    [Fact]
    public void SamePlaceDoesNotForceRevisionBump()
    {
        var plan = EstimateDragPlan.PlacePositions(Positions, Sections,
            new long[] { 10 }, 1, null);
        Assert.False(plan.Changed);
        var sections = EstimateDragPlan.PlaceGroup(Sections, 1, null);
        Assert.False(sections.Changed);
    }

    [Fact]
    public void LargeDocumentCanBeOrderedWithoutDroppingAnyIds()
    {
        var rows = Enumerable.Range(1, 2501)
            .Select(i => new EstimateDragPlan.Position(i, 1, null, i-1)).ToArray();
        var plan = EstimateDragPlan.PlacePositions(rows,
            new[] { new EstimateDragPlan.Section(1, null, 0, "П1") },
            new long[] { 2501 }, 1, null);
        Assert.Equal(2501, plan.Assignments.Count);
        Assert.Equal(2501L, plan.Assignments.OrderBy(x => x.Order).First().Id);
        Assert.Equal(2501, plan.Assignments.Select(x => x.Id).Distinct().Count());
    }
    [Fact]
    public void TenThousandRowsMoveInOneStableTreeWithoutChangingIdentities()
    {
        // Large real-world estimates mix top-level positions and components.
        // Every position ID must appear exactly once, no child can be orphaned,
        // and the plan must not rely on 2,100 SQL parameters.
        var sections = new[]
        {
            new EstimateDragPlan.Section(1, null, 0, "Приток"),
            new EstimateDragPlan.Section(2, null, 1, "Вытяжка")
        };
        var rows = new List<EstimateDragPlan.Position>(10_000);
        for (var i = 0; i < 5_000; i++)
        {
            var root = 2L * i + 1L;
            rows.Add(new EstimateDragPlan.Position(root, 1, null, 2 * i));
            rows.Add(new EstimateDragPlan.Position(root + 1, 1, root, 2 * i + 1));
        }
        var selected = new long[] { 1, 500, 9_999 };
        var moved = EstimateDragPlan.PlacePositions(rows, sections, selected, 2, null);

        Assert.True(moved.Changed);
        Assert.Equal(new long[] { 1, 499, 9_999 }, moved.MovedRoots);
        Assert.Equal(10_000, moved.Assignments.Count);
        Assert.Equal(10_000, moved.Assignments.Select(x => x.Id).Distinct().Count());
        var byId = moved.Assignments.ToDictionary(x => x.Id);
        foreach (var child in rows.Where(x => x.ParentId is not null))
        {
            Assert.Equal(byId[child.ParentId!.Value].SystemId, byId[child.Id].SystemId);
            Assert.Equal(byId[child.ParentId.Value].Order + 1, byId[child.Id].Order);
        }
        var target = moved.Assignments.Where(x => x.SystemId == 2)
            .OrderBy(x => x.Order).Select(x => x.Id).ToArray();
        Assert.Equal(new long[] { 1, 2, 499, 500, 9_999, 10_000 }, target);
        Assert.Equal(9_994, moved.Assignments.Count(x => x.SystemId == 1));
    }

    [Fact]
    public void LargeWideDocumentUsesOneSectionIndexAndPreservesEveryComponent()
    {
        const int count = EstimateDragPlan.MaxPositions;
        var sections = new CountedSections(Enumerable.Range(1, count).Select(i =>
            new EstimateDragPlan.Section(i, i % 2 == 0 ? i - 1L : null, i - 1, "Раздел")).ToArray());
        var rows = Enumerable.Range(1, count).Select(i =>
            new EstimateDragPlan.Position(i, i % 2 == 0 ? i - 1L : i,
                i % 2 == 0 ? i - 1L : null, (i - 1) % 2)).ToArray();
        // Both components and roots may be selected; repeated root membership
        // resolves once. The empty destination is itself a subsection.
        var selected = new long[] { count - 2, 1, 2, 7 };
        var plan = EstimateDragPlan.PlacePositions(rows, sections, selected, count, null);
        Assert.True(plan.Changed);
        Assert.Equal(new long[] { count - 3, 1, 7 }, plan.MovedRoots);
        Assert.Equal(count, plan.Assignments.Count);
        var byId = plan.Assignments.ToDictionary(x => x.Id);
        Assert.Equal(new long[] { count - 3, count - 2, 1, 2, 7, 8 },
            plan.Assignments.Where(x => x.SystemId == count).Select(x => x.Id));
        for (var i = 1; i < count; i += 2)
        {
            Assert.Equal(byId[i].SystemId, byId[i + 1].SystemId);
            Assert.Equal(byId[i].Order + 1, byId[i + 1].Order);
        }
        // Count actual source enumeration rather than asserting wall-clock time.
        // A per-position section search visits ~50 million entries here.
        Assert.InRange(sections.Visits, count, 4L * count);
        Assert.Throws<InvalidOperationException>(() => EstimateDragPlan.PlacePositions(
            rows.Select(r => r.Id == count ? r with { SystemId = count + 1 } : r).ToArray(),
            sections, selected, count, null));
    }

    [Fact]
    public void LargeSectionTreeReusesValidatedMembershipForGroupAndSubsectionOrder()
    {
        const int count = EstimateDragPlan.MaxPositions;
        var rows = Enumerable.Range(1, count).Select(i =>
            new EstimateDragPlan.Section(i, i % 2 == 0 ? i - 1L : null, i - 1, "Раздел")).ToArray();
        var groupSections = new CountedSections(rows);
        var group = EstimateDragPlan.PlaceGroup(groupSections, count, 2);
        Assert.Equal(new long[] { 1, 2, count - 1, count }, group.Assignments.Take(4).Select(x => x.Id));
        Assert.Equal(count, group.Assignments.Select(x => x.Id).Distinct().Count());
        Assert.All(group.Assignments.Where(x => x.ParentId != null), x => Assert.Equal(x.Id - 1, x.ParentId));
        Assert.InRange(groupSections.Visits, count, 4L * count);

        var subSections = new CountedSections(rows);
        var sub = EstimateDragPlan.PlaceSubsection(subSections, count, 1, 2);
        Assert.Equal(new long[] { 1, 2, count, 3 }, sub.Assignments.Take(4).Select(x => x.Id));
        Assert.Equal(count, sub.Assignments.Select(x => x.Id).Distinct().Count());
        Assert.Equal(1L, sub.Assignments.Single(x => x.Id == count).ParentId);
        Assert.InRange(subSections.Visits, count, 4L * count);
    }

    private sealed class CountedSections(EstimateDragPlan.Section[] rows) : IReadOnlyCollection<EstimateDragPlan.Section>
    {
        public int Count => rows.Length;
        public long Visits { get; private set; }

        public IEnumerator<EstimateDragPlan.Section> GetEnumerator()
        {
            foreach (var row in rows)
            {
                Visits++;
                yield return row;
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void SectionArrowDestinationIsLimitedToSiblingGroup()
    {
        var sections = Sections.Concat(new[]
        {
            new EstimateDragPlan.Section(5, 1, 4, "Подраздел"),
            new EstimateDragPlan.Section(6, null, 5, "Раздел")
        }).ToArray();
        var root = Assert.IsType<EstimateDragPlan.SectionStepDestination>(
            EstimateDragPlan.PlanSectionStep(sections, 6, -1));
        Assert.Null(root.ParentId);
        Assert.Equal(1L, root.AfterId);
        var sub = Assert.IsType<EstimateDragPlan.SectionStepDestination>(
            EstimateDragPlan.PlanSectionStep(sections, 5, -1));
        Assert.Equal(1L, sub.ParentId);
        Assert.Null(sub.AfterId);
        Assert.Null(EstimateDragPlan.PlanSectionStep(sections, 2, -1));
        Assert.Null(EstimateDragPlan.PlanSectionStep(sections, 5, 1));
        Assert.Null(EstimateDragPlan.PlanSectionStep(sections, 999, 1));
        Assert.Null(EstimateDragPlan.PlanSectionStep(sections, 5, 0));
    }

    [Fact]
    public void LongSectionJumpOffersStartAndExplicitSiblingAnchors()
    {
        var sections = Enumerable.Range(1, 200).Select(i =>
            new EstimateDragPlan.Section(i, null, i, "Раздел")).ToArray();
        var choices = EstimateDragPlan.SectionJumpChoices(sections, 200);
        Assert.Equal(199, choices.Count);
        Assert.Null(choices[0].AfterId);
        Assert.DoesNotContain(choices, c => c.AfterId is 199 or 200);
        Assert.Equal(choices.Count, choices.Select(c => c.Label).Distinct().Count());
        var first = EstimateDragPlan.PlaceGroup(sections, 200, choices[0].AfterId);
        Assert.Equal(200L, first.Assignments[0].Id);
        var middle = EstimateDragPlan.PlaceGroup(sections, 200, 100);
        Assert.Equal(200L, middle.Assignments[100].Id);
        var lastChoice = EstimateDragPlan.SectionJumpChoices(sections, 1).Last();
        Assert.Equal(200L, lastChoice.AfterId);
        Assert.StartsWith("В конец", lastChoice.Label);
    }

    [Fact]
    public void SubsectionJumpNeverOffersUnrelatedParentOrCurrentPlace()
    {
        var sections = Sections.Concat(new[] {
            new EstimateDragPlan.Section(5, 1, 4, "Подраздел"),
            new EstimateDragPlan.Section(6, 1, 5, "Подраздел")
        }).ToArray();
        var choices = EstimateDragPlan.SectionJumpChoices(sections, 5);
        Assert.Equal(new long?[] { null, 6 }, choices.Select(c => c.AfterId));
        Assert.Equal("В начало системы", choices[0].Label);
        Assert.Empty(EstimateDragPlan.SectionJumpChoices(sections, 4));
        Assert.Empty(EstimateDragPlan.SectionJumpChoices(sections, 999));
        Assert.Empty(EstimateDragPlan.SectionJumpChoices(
            new[] { new EstimateDragPlan.Section(1, 1, 0, "Цикл") }, 1));
    }

    [Fact]
    public void ExplicitSubsectionJumpOffersOtherParentsEvenWhenItIsTheOnlyChild()
    {
        var sections=Sections.Concat(new[]{new EstimateDragPlan.Section(5,null,4,"В1")}).ToArray();
        Assert.Empty(EstimateDragPlan.SectionJumpChoices(sections,2));
        var choices=EstimateDragPlan.SectionJumpChoices(sections,2,allowReparent:true);
        Assert.Equal(new long[]{3,4,5},choices.Select(c=>c.PickerId));
        Assert.Equal(new long?[]{3,3,5},choices.Select(c=>c.ParentId));
        Assert.Equal(new long?[]{null,4,null},choices.Select(c=>c.AfterId));
        Assert.Equal(choices.Count,choices.Select(c=>c.Label).Distinct().Count());
        foreach(var choice in choices)
        {
            var moved=EstimateDragPlan.PlaceSubsection(sections,2,choice.ParentId!.Value,choice.AfterId);
            Assert.True(EstimateDragPlan.ReparentsSection(sections,moved,2));
            Assert.Equal(choice.ParentId,moved.Assignments.Single(e=>e.Id==2).ParentId);
            if(choice.AfterId is long after)
                Assert.Equal(moved.Assignments.Single(e=>e.Id==after).Order+1,moved.Assignments.Single(e=>e.Id==2).Order);
        }

        // Include sibling destinations without replacing them or confusing
        // their start anchor with another parent's start.
        var more=sections.Append(new EstimateDragPlan.Section(8,1,1,"Ещё подраздел")).ToArray();
        var mixed=EstimateDragPlan.SectionJumpChoices(more,8,allowReparent:true);
        Assert.Equal(new long[]{1,3,4,5},mixed.Select(c=>c.PickerId));
        Assert.Equal(mixed.Count,mixed.Select(c=>c.PickerId).Distinct().Count());
        Assert.All(EstimateDragPlan.SectionJumpChoices(more,1,allowReparent:true),c=>Assert.Null(c.ParentId));
        Assert.Empty(EstimateDragPlan.SectionJumpChoices(more.Append(new(9,8,0,"Вложенный")).ToArray(),2,allowReparent:true));
    }

    [Fact]
    public void MovingLastRootsToOtherSectionKeepsTheirSourceOrder()
    {
        var rows = new[]
        {
            new EstimateDragPlan.Position(1, 1, null, 0),
            new EstimateDragPlan.Position(2, 1, null, 1),
            new EstimateDragPlan.Position(3, 2, null, 0),
            new EstimateDragPlan.Position(4, 2, null, 1)
        };
        var sections = new[]
        {
            new EstimateDragPlan.Section(1, null, 0, "A"),
            new EstimateDragPlan.Section(2, null, 1, "B")
        };
        var result = EstimateDragPlan.PlacePositions(rows, sections, new long[] { 1, 2 }, 2, 4);
        Assert.Equal(new long[] { 3, 4, 1, 2 }, result.Assignments
            .Where(x => x.SystemId == 2).OrderBy(x => x.Order).Select(x => x.Id));
        Assert.Equal(new[] { 0, 1, 2, 3 }, result.Assignments
            .Where(x => x.SystemId == 2).OrderBy(x => x.Order).Select(x => x.Order));
    }

}
