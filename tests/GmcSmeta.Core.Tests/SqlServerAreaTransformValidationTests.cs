using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>Unsafe structural edits must fail before connecting to SQL Server.</summary>
public sealed class SqlServerAreaTransformValidationTests
{
    private const string Production =
        "Server=localhost;Database=GmcSmetaProduction;Integrated Security=True;TrustServerCertificate=True";

    [Fact]
    public void CollapseCannotWriteProductionDatabase()
    {
        var result = SqlServerDatabase.CollapseArea(Production, 10, false, "rev");
        Assert.False(result.Saved);
        Assert.Equal("rev", result.Revision);
        Assert.Contains("GmcSmetaPilot_", result.Error!);
    }

    [Fact]
    public void WholeContractCollapseCannotWriteProductionDatabase()
    {
        var result = SqlServerDatabase.CollapseArea(Production, 10, true, "rev");
        Assert.False(result.Saved);
        Assert.Contains("GmcSmetaPilot_", result.Error!);
    }

    [Fact]
    public void ExpandCannotWriteProductionDatabase()
    {
        var result = SqlServerDatabase.ExpandArea(Production, 10, null, "rev");
        Assert.False(result.Saved);
        Assert.Contains("GmcSmetaPilot_", result.Error!);
    }

    [Fact]
    public void InvalidIdsDoNotAttemptSqlConnection()
    {
        var collapse = SqlServerDatabase.CollapseArea(Production, 0, false, "rev");
        var expand = SqlServerDatabase.ExpandArea(Production, 10, -1, "rev");
        Assert.False(collapse.Saved);
        Assert.False(expand.Saved);
    }

    [Fact]
    public void AreaTransformsUseOriginalScopeAndBatchChildDependencyRead()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerDatabase.AreaCollapse.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerDatabase.AreaCollapse.cs"));
        Assert.Equal(2, source.Split("before = RequireDocumentBaseline(conn, tx", StringSplitOptions.None).Length - 1);
        Assert.Equal(3, source.Split("DocumentWriteReceipt(conn, tx", StringSplitOptions.None).Length - 1);
        Assert.Contains("SELECT p.id,p.extra_json,p.system_id,", source);
        Assert.Contains("SqlFlag.Read(r, 3)", source);
        Assert.Contains("SqlFlag.Read(r, 4)", source);
        Assert.DoesNotContain("AreaReferenced(conn, tx, child.Id)", source);
        var ui = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.AreaCollapse.cs"));
        Assert.Contains("AcceptMoveReceipt(receipt)", ui);
        Assert.Contains("_cellWriteBaselineRevision == revision", ui);
    }

    [Fact]
    public void InvalidConnectionStringCannotOpenConnection()
    {
        var result = SqlServerDatabase.ExpandArea("Invalid=This", 10, null, "rev");
        Assert.False(result.Saved);
    }
}
