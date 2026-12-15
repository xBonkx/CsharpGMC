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
        Assert.Contains("_writablePilot && !string.IsNullOrWhiteSpace(_revision)", ui);
        var sql = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerCatalog.cs"));
        Assert.Equal(2, sql.Split("RequireUsageCount(conn, tx, itemId, expectedUses);").Length - 1);
        Assert.Equal(2, sql.Split("DeleteRoot(conn, tx, itemId);").Length - 1);
        Assert.Contains("COUNT_BIG(*) FROM dbo.positions WITH (UPDLOCK,HOLDLOCK)", sql);
        Assert.Contains("SqlDmlCount.Execute(prices,", sql);
        Assert.Contains("Catalog price history was not redirected.", sql);
        Assert.Contains("SqlDmlCount.Execute(redirect,", sql);
        Assert.Contains("expectedUses is long uses && redirected != uses", sql);
        Assert.Contains("SqlDmlCount.Execute(detach,", sql);
        Assert.Contains("expectedUses is long uses && detached != uses", sql);
        Assert.Contains("Catalog item was not deleted.", sql);
        Assert.Contains("SqlDmlCount.Execute(update) != 1", sql);
        Assert.Contains("SqlDmlCount.Execute(cmd) != 1", sql);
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
