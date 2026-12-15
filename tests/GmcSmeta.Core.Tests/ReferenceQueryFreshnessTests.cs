using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ReferenceQueryFreshnessTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CatalogPageSelectsOnlyNeededProjections(bool includeUsage)
    {
        var query = SqlServerWorkspaceNavigation.CatalogPageSql(["клапан", "%"], includeUsage);
        Assert.Contains("WITH catalog_page AS (SELECT c.id,c.name,c.unit FROM dbo.catalog_items c WHERE ", query);
        var pageEnd = query.IndexOf("FETCH NEXT @take ROWS ONLY)", StringComparison.Ordinal);
        var priceLookup = query.IndexOf("FROM catalog_page c OUTER APPLY", StringComparison.Ordinal);
        Assert.True(pageEnd >= 0 && priceLookup > pageEnd);
        Assert.Contains("p.price,p.purchase_price", query);
        Assert.Contains("p.catalog_item_id=c.id AND p.price>0 ORDER BY p.id DESC", query);
        Assert.EndsWith("ORDER BY c.name,c.id", query);
        Assert.Contains("LIKE LOWER(@w0) ESCAPE N'~'", query);
        Assert.Contains("LIKE LOWER(@w1) ESCAPE N'~'", query);
        Assert.DoesNotContain("клапан", query);
        Assert.Equal(includeUsage, query.Contains("COUNT_BIG(*)", StringComparison.Ordinal));
        Assert.Equal(!includeUsage, query.Contains("CAST(0 AS bigint)", StringComparison.Ordinal));
    }

    [Fact]
    public void CompatibilityReadersDoNotBypassRevisionFence()
    {
        var source = Source("src/GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs");
        Assert.Contains("CatalogSnapshot(connectionString, query, skip, take).Rows", source);
        Assert.Contains("ReadFreshReference(connectionString, ReadCompanies)", source);
        Assert.Contains("ReadFreshReference(connectionString, ReadTags)", source);
        var helper = Slice(source, "private static IReadOnlyList<T> ReadFreshReference<T>",
            "public static IReadOnlyList<CompanyEntry> ReadCompanies");
        const string revision = "SqlWriteClientAdmission.ReadLegacyRevision(conn)";
        AssertFence(helper, revision, "var rows = read(conn);", "return rows;", "throw new DBConcurrencyException");

        var catalog = Slice(source, "public static (IReadOnlyList<CatalogEntry> Rows, string Revision) CatalogSnapshot",
            "internal static Task<(IReadOnlyList<CatalogEntry> Rows,SqlWriteFeedCursor Cursor)> CatalogOwnedPageAsync");
        Assert.Contains("string Revision() => SqlReadCancellation.Revision(conn, token);", catalog);
        AssertFence(catalog, "Revision()", "var rows = ReadCatalogPage(", "return (rows, before);",
            "throw new DBConcurrencyException");
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(connection, token);",
            Source("src/GmcSmeta.Core/Db/SqlReadCancellation.cs"));
    }

    [Theory]
    [InlineData("ReadCompanies")]
    [InlineData("ReadTags")]
    public void RetainedWindowRejectsMissingRevisionBeforeReadingRows(string reader)
    {
        var source = Source("src/GmcSmeta.App/WorkspaceReferenceWindows.cs");
        var projection = source.IndexOf($"var rows = SqlServerWorkspaceNavigation.{reader}(conn, token);", StringComparison.Ordinal);
        Assert.True(projection >= 0);
        var start = source.LastIndexOf("string Revision()", projection, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var helper = Slice(source[start..], "string Revision()", "}, token);");
        Assert.Contains("SqlServerDatabase.RevisionAsync(conn, token)", helper);
        Assert.Contains("SqlServerDatabase.Revision(conn);", helper);
        AssertFence(helper, "Revision()", $"var rows = SqlServerWorkspaceNavigation.{reader}(conn, token);",
            "return (Rows: rows, Revision: before);", "throw new System.Data.DBConcurrencyException");
        var db = Source("src/GmcSmeta.Core/Db/SqlServerDatabase.cs");
        foreach (var method in new[]
        {
            Slice(db, "public static string Revision(DbConnection conn)", "public static async Task<string> RevisionAsync"),
            Slice(db, "public static async Task<string> RevisionAsync", "public static async Task<SqlConnection> OpenAsync")
        })
        {
            Assert.Contains("cmd.CommandText = SqlWriteClientAdmission.LegacyRevisionSql;", method);
            Assert.Contains("return SqlWriteClientAdmission.DecodeLegacyRevision(", method);
        }
    }

    private static void AssertFence(string source, string revision, string read, string result, string rejection)
    {
        var first = source.IndexOf($"var before = {revision};", StringComparison.Ordinal);
        var load = source.IndexOf(read, StringComparison.Ordinal);
        var second = source.IndexOf($"if (before != {revision})", StringComparison.Ordinal);
        var publish = source.IndexOf(result, StringComparison.Ordinal);
        Assert.True(first >= 0 && first < load && load < second && second < publish);
        Assert.Matches(@"if \(string\.IsNullOrWhiteSpace\(before\).*\r?\n\s*" + rejection, source[first..load]);
        Assert.Contains(rejection, source[second..publish]);
    }

    private static string Slice(string source, string start, string end)
    {
        var first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0, $"Missing {start}");
        var last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last > first, $"Missing {end}");
        return source[first..last];
    }

    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }
}
