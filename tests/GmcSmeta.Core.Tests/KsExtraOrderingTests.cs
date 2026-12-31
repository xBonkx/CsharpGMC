using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsExtraOrderingTests
{
    private static readonly KsExtraOrdering.Row[] Example =
    {
        new(10,false,true),
        new(20,true,false), // hidden: belongs to a different KS
        new(30,true,true),
        new(40,false,true),
        new(50,true,true)
    };

    private sealed class MenuRow(long systemId, bool isSection = false, bool outOfKp = false, bool inAct = false)
    {
        public long SystemId { get; } = systemId;
        public bool IsSection { get; } = isSection;
        public bool OutOfKp { get; } = outOfKp;
        public bool InAct { get; } = inAct;
    }

    private static bool IsVisibleMenuRow(MenuRow row, MenuRow selected) =>
        !row.IsSection && row.SystemId == selected.SystemId && (!row.OutOfKp || row.InAct);

    private static (bool Before, bool After) LegacyMenuNeighbours(MenuRow[] rows, MenuRow selected)
    {
        var peers = rows.Where(r => IsVisibleMenuRow(r, selected)).ToArray();
        var index = Array.IndexOf(peers, selected);
        return (index > 0, index >= 0 && index < peers.Length - 1);
    }

    [Fact]
    public void MenuNeighboursMatchFilteredArrayForMissingHiddenDistinctAndRepeatedRows()
    {
        var first = new MenuRow(1);
        var selected = new MenuRow(1, outOfKp: true, inAct: true);
        var last = new MenuRow(1);
        var hidden = new MenuRow(1, outOfKp: true);
        var section = new MenuRow(1, isSection: true);
        var otherSystem = new MenuRow(2);
        var sameValuesDifferentReference = new MenuRow(1, outOfKp: true, inAct: true);
        MenuRow[][] cases =
        [
            [],
            [selected],
            [first, selected, last],
            [otherSystem, hidden, selected, section],
            [hidden, first, section, selected, otherSystem, last],
            [sameValuesDifferentReference, selected, sameValuesDifferentReference],
            [selected, hidden, selected, last],
            [first, sameValuesDifferentReference, last],
            [section, otherSystem, hidden]
        ];
        foreach (var rows in cases)
        foreach (var target in new[] { first, selected, last, hidden, section, otherSystem, sameValuesDifferentReference })
            Assert.Equal(LegacyMenuNeighbours(rows, target),
                KsExtraOrdering.FindVisibleNeighbours(rows, target, IsVisibleMenuRow));

        Assert.Equal((false, true),
            KsExtraOrdering.FindVisibleNeighbours(new[] { selected, selected }, selected, IsVisibleMenuRow));
        Assert.Equal((false, false),
            KsExtraOrdering.FindVisibleNeighbours(new[] { selected }, sameValuesDifferentReference, IsVisibleMenuRow));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(2500)]
    [InlineData(10000)]
    public void MenuNeighbourDiscoveryStopsAtFirstVisibleSuccessor(int rowCount)
    {
        var rows = Enumerable.Range(0, rowCount).Select(_ => new MenuRow(1)).ToArray();
        var legacyVisits = 0;
        var peers = rows.Where(r =>
        {
            legacyVisits++;
            return IsVisibleMenuRow(r, rows[0]);
        }).ToArray();
        Assert.Equal(rowCount, peers.Length);
        Assert.Equal(rowCount, legacyVisits);

        var visits = 0;
        bool CountVisible(MenuRow row, MenuRow selected)
        {
            visits++;
            return IsVisibleMenuRow(row, selected);
        }

        Assert.Equal((false, true), KsExtraOrdering.FindVisibleNeighbours(rows, rows[0], CountVisible));
        Assert.Equal(2, visits);
        visits = 0;
        Assert.Equal((true, false), KsExtraOrdering.FindVisibleNeighbours(rows, rows[^1], CountVisible));
        Assert.Equal(rowCount, visits);
        visits = 0;
        Assert.Equal((false, false), KsExtraOrdering.FindVisibleNeighbours(rows, new MenuRow(1), CountVisible));
        Assert.Equal(rowCount, visits);
    }

    [Fact]
    public void MoveDownSkipsHiddenExtraButKeepsItsIdentity()
    {
        var order=KsExtraOrdering.Plan(Example,30,1);
        Assert.Equal(new long[] {10,20,40,30,50},order);
    }

    [Fact]
    public void MoveUpAndDownAtBordersAreSafeNoOps()
    {
        var upper=new[] {new KsExtraOrdering.Row(30,true,true),new KsExtraOrdering.Row(10,false,true)};
        Assert.Equal(upper.Select(r=>r.Id),KsExtraOrdering.Plan(upper,30,-1));
        Assert.Equal(Example.Select(r=>r.Id),KsExtraOrdering.Plan(Example,50,1));
    }

    [Fact]
    public void AnchorMovementSupportsBeforeAndAfter()
    {
        var before=KsExtraOrdering.Plan(Example,50,anchorId:10,before:true);
        var after=KsExtraOrdering.Plan(Example,50,anchorId:10,before:false);
        Assert.Equal(new long[]{50,10,20,30,40},before);
        Assert.Equal(new long[]{10,50,20,30,40},after);
    }

    [Fact]
    public void HiddenExtraCannotBeMovedOrUsedAsAnchor()
    {
        Assert.Throws<InvalidOperationException>(()=>KsExtraOrdering.Plan(Example,20,1));
        Assert.Throws<InvalidOperationException>(()=>KsExtraOrdering.Plan(Example,30,anchorId:20));
        Assert.Throws<InvalidOperationException>(()=>KsExtraOrdering.Plan(Example,10,1));
    }

    [Fact]
    public void DuplicatePositionIdsCannotBeReordered()
    {
        var same=new[]{new KsExtraOrdering.Row(1,true,true),
                       new KsExtraOrdering.Row(1,false,true)};
        Assert.Throws<ArgumentException>(()=>KsExtraOrdering.Plan(same,1,1));
    }
}
