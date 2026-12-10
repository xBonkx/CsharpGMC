namespace GmcSmeta.Core.Tests;

public sealed class ShipmentObjectScopeSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", name));
    }

    [Theory]
    [InlineData("SetQty")]
    [InlineData("AddRowsBatch")]
    [InlineData("RemoveRowsBatch")]
    [InlineData("Fix")]
    [InlineData("Unfix")]
    [InlineData("DeleteList")]
    [InlineData("SaveDetails")]
    public void SqlMutationChecksExpectedObjectInsideTransaction(string method)
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult " + method + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var guard = source.IndexOf("if (!IsActiveShipment(conn, tx, shipmentId, expectedObjectId))", start, StringComparison.Ordinal);
        var transaction = source.IndexOf("BeginTransaction(IsolationLevel.Serializable)", start, StringComparison.Ordinal);
        var next = source.IndexOf("public static SqlServerDatabase.SaveResult ", start + 1, StringComparison.Ordinal);
        Assert.True(transaction > start && guard > transaction && (next < 0 || guard < next));
        Assert.Contains("long? expectedObjectId = null", source[start..transaction]);
        Assert.Contains("AND (@object IS NULL OR sh.object_id=@object)", source);
    }

    [Theory]
    [InlineData("SaveDetails", "current.Fixed, revision, _objectId)")]
    [InlineData("Fix", "current.Id, revision, _objectId)")]
    [InlineData("Unfix", "current.Id, revision, _objectId)")]
    [InlineData("AddRowsBatch", "entries, revision, current.Fixed, _objectId, scope)")]
    [InlineData("SetQty", "qty, false, revision, current.Fixed, _objectId, scope)")]
    [InlineData("SetQty", "qty, allowOver, revision, current.Fixed, _objectId, scope)")]
    public void UiPassesItsObjectToSqlMutation(string method, string target)
    {
        var source = Source("GmcSmeta.App/ShipmentsPane.xaml.cs").Replace("\r\n", "\n");
        var start = source.IndexOf("SqlServerShipments." + method + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Contains(target, source[start..]);
        Assert.DoesNotContain("IsActiveShipment(conn, tx, shipmentId, null)", Source("GmcSmeta.Core/Db/SqlServerShipments.cs"));
    }
}
