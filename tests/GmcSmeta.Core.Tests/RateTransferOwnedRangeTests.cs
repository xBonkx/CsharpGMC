using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class RateTransferOwnedRangeTests
{
    [Fact]
    public void OwnedRateHoldHintsPreserveEveryAliasAndRequireSeeks()
    {
        const string input = "FROM dbo.positions src JOIN dbo.systems rootSystem ON rootSystem.id=src.system_id " +
            "JOIN dbo.positions allocated ON allocated.stage_src=src.id JOIN dbo.contracts stageDoc ON stageDoc.id=1 " +
            "WHERE NOT EXISTS(SELECT 1 FROM dbo.meta AS km WHERE km.[key]=N'x') " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links AS map WHERE map.document_id=stageDoc.id)";
        const string hint = " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
        var expected = new[] { "dbo.positions src", "dbo.systems rootSystem", "dbo.positions allocated", "dbo.contracts stageDoc",
            "dbo.meta AS km", "dbo.agreement_migration_links AS map" }.Aggregate(input,
                (sql, table) => sql.Replace(table, table + hint, StringComparison.Ordinal));
        Assert.Equal(expected, SqlServerRateTransfer.HoldRateTables(input));
        Assert.Equal("FROM dbo.tags t" + hint + " WHERE t.[key]=@tag", SqlServerRateTransfer.HoldRateTables("FROM dbo.tags t WHERE t.[key]=@tag"));
    }

    [Fact]
    public void SingleCustomerPriceDoesNotReadSupplierCaptionsButKeepsProcurementIdentity()
    {
        var legacy = SqlServerRateTransfer.RatePositionsSql(includeSupplierName: true);
        var onePrice = SqlServerRateTransfer.RatePositionsSql(includeSupplierName: false);
        Assert.Contains("sp.name, pr.supplier_id", legacy);
        Assert.Contains("LEFT JOIN dbo.suppliers sp", legacy);
        Assert.Contains("NULL AS supplier_name, pr.supplier_id", onePrice);
        Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", onePrice);
        Assert.DoesNotContain("dbo.suppliers", SqlServerRateTransfer.HoldRateTables(onePrice));
        Assert.DoesNotContain("N'suppliers'", SqlServerRateTransfer.OwnedRateIndexedRangesSql);
    }

    [Fact]
    public void IndexProofCoversOwnerAndNegativeFactWindowsWithNativeLeadingKeys()
    {
        var sql = SqlServerRateTransfer.OwnedRateIndexedRangesSql;
        foreach (var range in new[] { "(N'systems',N'contract_id',127,0)", "(N'positions',N'system_id',127,0)",
            "(N'positions',N'stage_src',127,0)", "(N'act_lines',N'position_id',127,0)",
            "(N'procurement',N'position_id',127,1)", "(N'agreement_migration_links',N'document_id',127,1)",
            "(N'tags',N'key',231,1)", "(N'meta',N'key',231,1)" })
            Assert.Contains(range, sql);
        foreach (var shape in new[] { "t.is_memory_optimized=0", "i.type IN(1,2)", "i.is_disabled=0", "i.is_hypothetical=0",
            "i.has_filter=0", "i.allow_row_locks=1", "k.key_ordinal=1", "k.is_included_column=0", "c.is_computed=0",
            "c.user_type_id=c.system_type_id", "c.system_type_id=w.type_id", "i.is_unique=1", "i.ignore_dup_key=0", "x.key_ordinal>1" })
            Assert.Contains(shape, sql);
    }
}
