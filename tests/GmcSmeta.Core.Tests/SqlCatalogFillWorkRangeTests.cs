using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCatalogFillWorkRangeTests
{
    private static readonly SqlCatalogFillWorkRanges.Indexes Indexes = new("ix systems", "ix positions", "ix]cat", "ix acts", "ix procurement");

    [Fact]
    public void MetadataAndCommandTextRequireTheNamedNativeKeyAndBoundBeforeSort()
    {
        var proof = SqlCatalogFillWorkRanges.IndexProofSql;
        foreach (var filter in new[] { "k.key_ordinal=1", "k.is_included_column=0", "i.type IN(1,2)",
            "i.has_filter=0", "i.is_disabled=0", "i.is_hypothetical=0", "TYPE_ID(N'bigint')",
            "c.user_type_id=c.system_type_id", "c.max_length=8", "c.is_computed=0" })
            Assert.Contains(filter, proof);
        var sql = SqlCatalogFillWorkRanges.PositionSql(Indexes, true);
        Assert.Contains("FORCESEEK ([ix systems] (contract_id))", sql);
        Assert.Contains("FORCESEEK ([ix positions] (system_id))", sql);
        Assert.Contains("INNER LOOP JOIN", sql);
        Assert.Contains("IF @@ROWCOUNT >= @take THROW", sql);
        Assert.Contains("FROM bounded ORDER BY display_order,system_id,position_order,id", sql);
        Assert.DoesNotContain("HOLDLOCK", SqlCatalogFillWorkRanges.PositionSql(Indexes, false));

        sql = SqlCatalogFillWorkRanges.CatalogSql(Indexes, 2, true);
        Assert.Contains("VALUES (@id0),(@id1)", sql);
        Assert.Contains("TOP(@totalTake)", sql);
        Assert.Contains("TOP(@keyTake)", sql);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([ix]]cat] (catalog_item_id))", sql);
        Assert.Contains("p.catalog_item_id=wanted.id", sql);
        Assert.DoesNotContain("p.work_price>0", sql);
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([ix acts] (position_id))", SqlCatalogFillWorkRanges.ActSql(Indexes, 2));
        Assert.Contains("HOLDLOCK,ROWLOCK,FORCESEEK ([ix procurement] (position_id))",
            SqlCatalogFillWorkRanges.ProcurementSql(Indexes, 2));
        Assert.Contains("(5,N'dbo.procurement',N'position_id')", proof);
    }

    [Fact]
    public void LocalDonorWinsAndOwnNewPriceCannotEraseFallbackMembership()
    {
        static FillWorkRatePlan.Row Item(long id, string name, long catalog, double? price, bool main = true) =>
            new(id, name, catalog, price, main, "Sys", name);
        var rows = new[] { Item(1, "x", 10, null), Item(2, "x", 12, -1, false),
            Item(3, "y", 13, null), Item(4, "z", 97, 0, false), Item(5, "u", 14, null), Item(6, "v", 15, 0) };
        var first = SqlCatalogFillWorkRanges.NeededCatalogKeys(rows, new HashSet<long>());
        Assert.Equal(new long[] { 13, 14 }, first);
        rows[2] = rows[2] with { Work = 64 };
        var after = SqlCatalogFillWorkRanges.NeededCatalogKeys(rows, new HashSet<long> { 3 });
        Assert.Equal(first, after);
    }

    [Fact]
    public void UnorderedCompleteRangeKeepsLatestPositiveNotOwnPriceAndSaturationFailsClosed()
    {
        var winners = new SqlCatalogFillWorkRanges.Winners(new HashSet<long> { 50 });
        winners.Observe(1, 21, 100d);
        winners.Observe(1, 50, 900d);
        winners.Observe(1, 48, 0d);
        winners.Observe(1, 32, Math.BitIncrement(100d));
        winners.Observe(1, 27, 105d);
        Assert.Equal(new FillWorkRatePlan.Source(32, Math.BitIncrement(100d)), winners.Latest[1]);
        for (var i = 5; i < SqlCatalogFillWorkRanges.MaxHistoryPerKey; i++)
            winners.Observe(1, i + 100, null);
        Assert.Throws<SqlWriteDependencyException>(() => winners.Observe(1, 999, 300d));
    }

    [Fact]
    public void EntireCatalogReadIsBoundedEvenWhenNoIndividualKeyOverflows()
    {
        var winners = new SqlCatalogFillWorkRanges.Winners(new HashSet<long>());
        for (var i = 1; i <= SqlCatalogFillWorkRanges.MaxHistoryTotal; i++)
            winners.Observe(i / 100 + 1, i, 80d);
        Assert.Throws<SqlWriteDependencyException>(() =>
            winners.Observe(SqlCatalogFillWorkRanges.MaxCatalogKeys, 100_000, 88d));
    }
}
