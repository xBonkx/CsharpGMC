using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryCommandPolicyTests
{
    [Theory]
    [InlineData("pos", "name", false, false, 1, 1, true, false)]
    [InlineData("pos", "unit", false, false, 1, 1, true, false)]
    [InlineData("pos", "qty", false, false, 2, 1, false, false)]
    [InlineData("pos", "qty", false, false, 1, 1, false, true)]
    [InlineData("pos", "m_uprice", false, true, 1, 1, false, false)]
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
