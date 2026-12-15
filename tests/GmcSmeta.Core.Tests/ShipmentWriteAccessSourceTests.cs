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

    [Fact]
    public void LegacyShipmentUsesLiveHostAdmissionAndRejectsScopedSqlBeforeRevision()
    {
        var shell = Source("GmcSmeta.App/MainWindow.SqlServer.cs");
        var modal = shell.IndexOf("new ShipmentsWindow(", StringComparison.Ordinal);
        Assert.True(modal >= 0);
        var route = shell[shell.LastIndexOf("private void OpenShipments(", modal, StringComparison.Ordinal)..modal];
        Assert.Contains("CaptureDocumentFileRoute(connection)", route);
        Assert.Contains("DocumentFileRouteCurrent(route)", route);
        Assert.Contains("if (route.Nonce is not null)", route);
        Assert.Contains("OpenOwnedTreeWorkspace(doc, \"shipments\")", route);
        Assert.Contains("!CanOpenContractWorkspace(doc)", route);
        var owned = shell[shell.IndexOf("private async void OpenOwnedTreeWorkspace", StringComparison.Ordinal)..
            shell.IndexOf("private void OpenCompare", StringComparison.Ordinal)];
        Assert.Contains("DocumentLocallyCurrent(doc)", owned);
        Assert.Contains("CanStartDocumentMutation(doc)", owned);
        Assert.Contains("Workspace.ReadOwnedDocumentLinkMetadataAsync", owned);
        Assert.Contains("else if (workspace == \"shipments\")", owned);
        Assert.Contains("() => false, nonce", owned);
        var menu = Source("GmcSmeta.App/MainWindow.xaml.cs");
        Assert.Contains("else if (ScopedShellNonce is not null && parent is { Archived: false }", menu);
        Assert.Contains("RunDocumentCommand(() => OpenShipments(doc))", menu);
        Assert.Contains("() => ScopedShellNonce is null", shell[modal..]);
        Assert.Contains("() => _scopedReadNonce is null && !_detached", Source("GmcSmeta.App/EstimateView.xaml.cs"));
        var pane = Source("GmcSmeta.App/ShipmentsPane.xaml.cs");
        Assert.Contains("private bool CanStartWrite => LegacyAdmissionCurrent", pane);
        Assert.Contains("private bool LegacyAdmissionCurrent => _scopedNonce is null", pane);
        Assert.Contains("private bool CanStartRead => ReadAdmissionCurrent", pane);
        Assert.Contains("private bool HasPublishedShipment => _scopedNonce is null", pane);
        Assert.Contains("bool CurrentTarget() => LegacyAdmissionCurrent", pane);
        var deferred = pane.IndexOf("Dispatcher.Yield(DispatcherPriority.Background)", StringComparison.Ordinal);
        var commit = pane.IndexOf("LinesGrid.CommitEdit(DataGridEditingUnit.Row", deferred, StringComparison.Ordinal);
        Assert.Contains("!LegacyAdmissionCurrent", pane[deferred..commit]);
        var read = Source("GmcSmeta.App/ShipmentsPane.Loading.cs");
        Assert.True(read.IndexOf("RequireLegacyWorkspace(conn, token)", StringComparison.Ordinal) <
            read.IndexOf("string Revision()", StringComparison.Ordinal));
        var background = read.IndexOf("var snapshot = nonce is null", StringComparison.Ordinal);
        var publish = read.IndexOf("PublishShipmentSnapshot(snapshot, gridState, targetId);", background, StringComparison.Ordinal);
        Assert.Contains("if (!ReadAdmissionCurrent)", read[background..publish]);
        var incremental = Source("GmcSmeta.Core/Db/SqlServerShipments.cs");
        var deltaStart = incremental.IndexOf("public static ShipmentChanges? ReadChangedRows(", StringComparison.Ordinal);
        var deltaGuard = incremental.IndexOf("RequireLegacyWorkspace(conn)", deltaStart, StringComparison.Ordinal);
        var deltaRevision = incremental.IndexOf("SqlServerDatabase.Revision(conn)", deltaStart, StringComparison.Ordinal);
        Assert.True(deltaStart >= 0 && deltaGuard > deltaStart && deltaRevision > deltaGuard);
        var readPermission = pane.IndexOf("private bool CanStartRead => ReadAdmissionCurrent", StringComparison.Ordinal);
        var endReadPermission = pane.IndexOf(";", readPermission, StringComparison.Ordinal);
        Assert.DoesNotContain("_snapshotCanWrite", pane[readPermission..endReadPermission]);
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
