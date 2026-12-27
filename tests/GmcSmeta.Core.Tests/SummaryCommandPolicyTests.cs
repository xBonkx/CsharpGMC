using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryCommandPolicyTests
{
    [Theory]
    [InlineData("kp","pos","w_ucost",15,15,"A",null)]
    [InlineData("kp","pos","w_usell",15,15,"A",null)]
    [InlineData("kp","pos","w_usell",15,16,"A",null)]
    [InlineData("kp","pos","w_usell",0,15,"A",null)]
    [InlineData("kp","pos","w_ucost",15,15,"",null)]
    [InlineData("kp","pos","markup",15,15,"A",null)]
    [InlineData("kp","pos","m_ucost",15,15,"A",null)]
    [InlineData("same","pos","w_usell",15,15,"A",null)]
    [InlineData("sup","pos","w_usell",15,15,"A","A")]
    [InlineData("sup","pos","w_ucost",15,15,"A","A")]
    [InlineData("sup","pos","w_usell",15,16,"A",null)]
    [InlineData("sup","pos","w_usell",0,15,"A",null)]
    [InlineData("sup","pos","w_ucost",15,15,"",null)]
    [InlineData("sup","system","w_usell",15,15,"A",null)]
    [InlineData("kp","system","w_ucost",15,15,"A",null)]
    public void SingleRowSupplierWorkUsesOnlyItsExactDisplayedSupplierPosition(string mode, string kind,
        string column, long position, long member, string supplier, string? expected)
    {
        Assert.Equal(expected, SummaryCommandPolicy.SingleRowWorkSupplier(mode, kind, column, position, [member], supplier));
        Assert.Null(SummaryCommandPolicy.SingleRowWorkSupplier(mode, kind, column, position, [member, 32], supplier));
    }

    [Theory]
    [InlineData("pos", "supplier", false, false, 1, 1, true, true)]
    [InlineData("pos", "supplier", false, false, 3, 0, true, true)]
    [InlineData("system", "supplier", false, false, 5, 0, true, true)]
    [InlineData("system", "supplier", false, false, 0, 0, false, false)]
    [InlineData("total", "supplier", false, false, 5, 0, false, false)]
    [InlineData("pos", "name", false, false, 1, 1, true, false)]
    [InlineData("pos", "unit", false, false, 1, 1, true, false)]
    [InlineData("pos", "qty", false, false, 2, 1, false, false)]
    [InlineData("pos", "qty", false, false, 1, 1, false, true)]
    [InlineData("pos", "m_uprice", false, true, 1, 1, false, true)]
    [InlineData("pos", "m_ucost", false, false, 1, 1, true, true)]
    [InlineData("system", "m_uprice", false, false, 5, 0, true, false)]
    [InlineData("system", "w_usell", false, false, 5, 0, true, false)]
    [InlineData("system", "w_ucost", false, false, 5, 0, true, true)]
    [InlineData("system", "name", false, false, 5, 0, false, false)]
    [InlineData("system", "m_ucost", false, false, 0, 0, false, false)]
    [InlineData("total", "w_ucost", false, false, 5, 0, false, false)]
    [InlineData("extra", "t_cost", true, false, 0, 0, true, true)]
    [InlineData("extra", "t_sell", true, false, 0, 0, true, false)]
    [InlineData("extra", "t_cost", false, false, 0, 0, false, false)]
    public void SamePermissionForOpeningAndCommitting(string kind, string column, bool transport,
        bool work, int count, long id, bool locked, bool expected) =>
        Assert.Equal(expected, SummaryCommandPolicy.CanEdit(kind, column, transport, work, count, id, locked));

    [Fact]
    public void SupplierTargetIncludesGroupAndPositionOnlyOnce()
    {
        (string Kind, IReadOnlyList<long> Ids)[] rows =
            [("system", new long[] { 4, 9 }), ("pos", new long[] { 4 }), ("pos", new long[] { 6 })];
        Assert.Equal(new long[] { 4, 6, 9 }, SummaryCommandPolicy.SupplierTargetIds(rows));
    }

    [Fact]
    public void PositionOnlySelectionRejectsOverlapAndMismatchedPhysicalRowsButSupplierUnionIsUnchanged()
    {
        (string Kind,long PositionId,IReadOnlyList<long> Ids)[] valid = [("pos",0,[9,4]),("pos",2,[2])];
        Assert.Equal(new long[]{9,4,2},SummaryCommandPolicy.ExactPositionSelection(valid));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([..valid,("pos",4,[4])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([("pos",0,[4,4])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([..valid,("pos",8,[7])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([("pos",4,[4,5])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([("pos",0,[4])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([..valid,("pos",0,[0,8])]));
        Assert.Empty(SummaryCommandPolicy.ExactPositionSelection([..valid,("system",0,[5,6])]));
        Assert.Equal(new long[]{4,9},SummaryCommandPolicy.SupplierTargetIds([("system",new long[]{4,9}),("pos",new long[]{4})]));
    }

    [Theory]
    [InlineData("total", 5)]
    [InlineData("extra", 5)]
    [InlineData("pos", 0)]
    [InlineData("system", -1)]
    public void SupplierTargetRejectsEntireMixedInvalidSelection(string kind, long id)
    {
        (string Kind, IReadOnlyList<long> Ids)[] rows =
            [("pos", new long[] { 4 }), (kind, new long[] { id })];
        Assert.Empty(SummaryCommandPolicy.SupplierTargetIds(rows));
    }

    [Fact]
    public void SupplierTargetRejectsEmptyGroup()
    {
        (string Kind, IReadOnlyList<long> Ids)[] rows =
            [("pos", new long[] { 4 }), ("system", Array.Empty<long>())];
        Assert.Empty(SummaryCommandPolicy.SupplierTargetIds(rows));
    }

    [Fact]
    public void SupplierSelectionDeduplicatesWithoutSilentlyDroppingInvalidIds()
    {
        Assert.Equal(new long[] { 4, 9 }, SummaryCommandPolicy.SupplierSelection(new long[] { 4, 9, 4 }));
        Assert.Empty(SummaryCommandPolicy.SupplierSelection(Array.Empty<long>()));
        Assert.Throws<ArgumentException>(() => SummaryCommandPolicy.SupplierSelection(new long[] { 4, 0 }));
        Assert.Throws<ArgumentException>(() => SummaryCommandPolicy.SupplierSelection(new long[] { -1, 4 }));
    }

    [Theory]
    [InlineData("purchase_price", true)]
    [InlineData("work_cost", true)]
    [InlineData("transport_cost", true)]
    [InlineData("supplier", true)]
    [InlineData("work_sell", false)]
    [InlineData("price", false)]
    [InlineData("name", false)]
    [InlineData("unit", false)]
    [InlineData("qty", false)]
    [InlineData("transport_amount", false)]
    [InlineData("unknown", false)]
    public void SignedDocumentOnlyAllowsInternalCosts(string field, bool allowed) =>
        Assert.Equal(allowed, SummaryCommandPolicy.CanWriteField(field, true));
}
