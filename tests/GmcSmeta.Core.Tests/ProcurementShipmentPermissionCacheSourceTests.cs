namespace GmcSmeta.Core.Tests;

public sealed class ProcurementShipmentPermissionCacheSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", name));
    }

    [Fact]
    public void ProcurementCacheChecksCurrentWriteabilityAndRevision()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerProcurement.cs");
        Assert.Contains("DATABASEPROPERTYEX(DB_NAME(),'Updateability')", sql);
        Assert.Contains("publishedCanWrite == observedCanWrite", sql);
        Assert.Contains("CanReuseBuySnapshot(revision, Revision(), day, DateTime.Today)", sql);
        Assert.Contains("publishedCanWrite: cachedCanWrite", Source("GmcSmeta.App/ProcurementPane.Loading.cs"));
    }

    [Fact]
    public void ShipmentCacheChecksCurrentWriteabilityBeforeReturningRevisionHit()
    {
        var loader = Source("GmcSmeta.App/ShipmentsPane.Loading.cs");
        var access = loader.IndexOf("var canWrite = SqlServerShipments.CanWriteObject", StringComparison.Ordinal);
        var hit = loader.IndexOf("if (attempt == 0 && cacheMatches", StringComparison.Ordinal);
        Assert.True(access >= 0 && hit > access);
        Assert.Contains("cached.CanWrite == canWrite", loader);
        Assert.Contains("Revision() == revision", loader);
        Assert.Contains("ReadObjectSnapshot(conn, revision, canWrite, token)", loader);
    }

    [Fact]
    public void ProcurementPublishesPermissionBeforeRebindingRows()
    {
        var loader = Source("GmcSmeta.App/ProcurementPane.Loading.cs");
        Assert.True(loader.IndexOf("_snapshotCanWrite = _scopedBuyNonce is null && accepted.CanWrite;", StringComparison.Ordinal) >= 0);
        var permission = loader.IndexOf("_snapshotCanWrite = _scopedBuyNonce is null && accepted.CanWrite;", StringComparison.Ordinal);
        var readOnly = loader.IndexOf("BuyGrid.IsReadOnly = !_snapshotCanWrite;", permission, StringComparison.Ordinal);
        var bind = loader.IndexOf("_allRows = items;", permission, StringComparison.Ordinal);
        Assert.True(permission >= 0 && readOnly > permission && bind > readOnly);
    }
}
