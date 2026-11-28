namespace GmcSmeta.Core.Tests;

public sealed class ShipmentWriteAccessSourceTests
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
    public void ShipmentWritePolicyMatchesWorkspaceAndChecksLiveObject()
    {
        var source = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(connectionString);", source);
        Assert.Contains("SqlSchemaCompatibility.IsWritablePilot(conn.Database, conn.DataSource)", source);
        Assert.Contains("DATABASEPROPERTYEX(DB_NAME(),'Updateability')", source);
        Assert.Contains("ISNULL(archived,0)=0", source);
    }

    [Fact]
    public void SnapshotPermissionControlsWriteAffordancesAndRows()
    {
        var loader = Source("GmcSmeta.App/ShipmentsPane.Loading.cs");
        var pane = Source("GmcSmeta.App/ShipmentsPane.xaml.cs");
        Assert.Contains("var editable = obj.CanWrite &&", loader);
        Assert.Contains("_snapshotCanWrite = snapshot.Object.CanWrite;", loader);
        Assert.Contains("NewShipmentButton.IsEnabled = _snapshotCanWrite;", loader);
        Assert.Contains("private bool IsEditable => _snapshotCanWrite &&", pane);
        Assert.Contains("DeleteShipmentButton.IsEnabled = _snapshotCanWrite;", pane);
        Assert.Contains("FixedCheck.IsEnabled = _snapshotCanWrite &&", pane);
        Assert.Contains("_revision == revision && _snapshotCanWrite &&", pane);
    }

    [Theory]
    [InlineData("Export_Click")]
    [InlineData("ExportPdf_Click")]
    public void ReadOnlyShipmentStillAllowsExport(string method)
    {
        var pane = Source("GmcSmeta.App/ShipmentsPane.xaml.cs").Replace("\r\n", "\n");
        Assert.Contains("private async void " + method + "(object sender, RoutedEventArgs e)\n    {\n        if (!CanStartRead", pane);
    }
}
