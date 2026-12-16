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
    [Fact]
    public void OwnedSupplierCreationChecksClassificationAndNativeTouchBeforeUndoAndAfterJournal()
    {
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("EstimateStatistics.IsWorkName(original.Name)", writer);
        Assert.Contains("Area.IsSummary(reader.GetString(7))", writer);
        Assert.Contains("OUTPUT inserted.id,inserted.updated_at,inserted.updated_by", writer);
        Assert.Contains("ReadNative(conn, tx, delete ? prior : null, default, requireKeyShape: true)", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("ReadNative(conn, tx, delete ? null : proof, default)", writer[journal..]);
        Assert.Contains("reader.GetDateTime(14) == proof.UpdatedAt", writer[journal..]);
        Assert.Contains("Exact(15, proof.UpdatedBy)", writer[journal..]);
    }
}
