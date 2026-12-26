using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CatalogMutationScopeTests
{
    [Theory]
    [InlineData(0, "rev")]
    [InlineData(-1, "rev")]
    [InlineData(1, "")]
    [InlineData(1, "  ")]
    public void MissingIdentityOrRevisionIsRejected(long itemId, string revision)
    {
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerCatalog.ValidateMutationScope(itemId, revision, 0));
    }

    [Fact]
    public void CountMustBeNonnegativeButZeroIsValid()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlServerCatalog.ValidateMutationScope(1, "rev", -1));
        SqlServerCatalog.ValidateMutationScope(1, "rev", 0);
        SqlServerCatalog.ValidateMutationScope(1, "rev", long.MaxValue);
    }

    [Fact]
    public void CatalogWindowPassesConfirmedUsageToBothWriters()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "WorkspaceQueryWindows.cs"));
        Assert.Contains("UpdateCatalogItem(_connectionString, item.Id, newName, newUnit, revision, item.Uses, preview)", ui);
        Assert.Contains("DeleteCatalogItem(_connectionString, item.Id, revision, item.Uses)", ui);
        Assert.Contains("_writablePilot && _catalogRouteCurrent() && !string.IsNullOrWhiteSpace(_revision)", ui);
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCatalog.cs"));
        Assert.Equal(2, sql.Split("RequireUsageCount(conn, tx, itemId, expectedUses);").Length - 1);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(sql, @"DeleteRoot\(conn,\s*tx,\s*itemId\);").Count);
        Assert.Contains("COUNT_BIG(*) FROM dbo.positions WITH (UPDLOCK,HOLDLOCK)", sql);
        Assert.Contains("SqlDmlCount.Execute(prices,", sql);
        Assert.Contains("Catalog price history was not redirected.", sql);
        Assert.Contains("SqlDmlCount.Execute(redirect,", sql);
        Assert.Contains("expectedUses is long uses && redirected != uses", sql);
        Assert.Contains("RedirectCatalogPositions(conn,tx,itemId,null,expectedUses);", sql);
        Assert.Contains("RedirectCatalogPositions(conn,tx,itemId,mergeInto,expectedUses);", sql);
        Assert.Contains("UPDATE dbo.positions SET catalog_item_id=@other WHERE catalog_item_id=@id", sql);
        Assert.Contains("mergeInto is long destination?destination:DBNull.Value", sql);
        Assert.Contains("Catalog positions were not redirected.", sql);
        Assert.Contains("Catalog item was not deleted.", sql);
        Assert.Contains("SqlDmlCount.Execute(update) != 1", sql);
        Assert.Contains("SqlDmlCount.Execute(cmd) != 1", sql);
        Assert.Contains("CaptureCatalogLinks(conn, tx, itemId, mergeInto);", sql);
        Assert.Contains("CaptureCatalogLinks(conn, tx, itemId, null);", sql);
        Assert.Contains("BumpRevision(conn, tx);\n            RequireCatalogLinks(conn, tx, itemId, mergeInto);\n            tx.Commit();", sql.Replace("\r\n", "\n"));
        Assert.Contains("BumpRevision(conn, tx);\n        RequireCatalogLinks(conn, tx, itemId, null);\n        tx.Commit();", sql.Replace("\r\n", "\n"));
        Assert.Contains("BumpRevision(conn, tx);\n        RequireRenamedCatalogItem(conn, tx, itemId, key, name, unit);\n        tx.Commit();", sql.Replace("\r\n", "\n"));
        Assert.Contains("LEFT JOIN dbo.positions p ON p.id=w.id", sql);
        Assert.Contains("FULL OUTER JOIN (SELECT id,contract_id,price,purchase_price,[date],created_at", sql);
        Assert.Contains("CONVERT(binary(8),p.purchase_price)", sql);
        Assert.Contains("DATALENGTH(p.[date])", sql);
        Assert.Contains("p.catalog_item_id<>@other", sql);
        Assert.Contains("CROSS JOIN #catalog_target_witness w", sql);
        Assert.Contains("DATALENGTH(c.unit)", sql);
    }
    [Fact]
    public void MergeConfirmationBindsExactDestinationAndExplicitAbsence()
    {
        var destination = new SqlServerCatalog.MergeTarget(2, "Клапан", "шт", 5);
        var preview = new SqlServerCatalog.MergePreview(1, "key", "rev", destination);
        SqlServerCatalog.RequireMergePreview(preview, 1, "key", "rev", destination);
        foreach (var changed in new SqlServerCatalog.MergeTarget?[] { null,
            destination with { Id = 3 }, destination with { Uses = 6 }, destination with { Name = "Другой" } })
            Assert.Throws<DBConcurrencyException>(() =>
                SqlServerCatalog.RequireMergePreview(preview, 1, "key", "rev", changed));
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerCatalog.RequireMergePreview(preview, 4, "key", "rev", destination));
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerCatalog.RequireMergePreview(preview, 1, "other", "rev", destination));
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerCatalog.RequireMergePreview(preview, 1, "key", "new", destination));
        var absent = preview with { Target = null };
        SqlServerCatalog.RequireMergePreview(absent, 1, "key", "rev", null);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerCatalog.RequireMergePreview(absent, 1, "key", "rev", destination));
    }

}
