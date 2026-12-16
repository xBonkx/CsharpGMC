namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialSupplierCreateCommandTests
{
    private static string Source(string directory, string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", directory, file));
    }

    [Fact]
    public void LegacyAndOwnedUseTheSamePlanProcurementInsert()
    {
        var batch = Source("GmcSmeta.Core/Db", "SqlServerCostOperations.Batch.cs");
        Assert.Contains("MaterialSupplierInsertSql(csv,", batch);
        Assert.Contains("N'buy',N'plan',N'',N'',N'',N'',0,N'',p.name", batch);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("SqlServerCostOperations.MaterialSupplierInsertSql(", writer);
    }
}
