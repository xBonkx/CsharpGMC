namespace GmcSmeta.Core.Tests;

public sealed class OwnedWorkspaceStartupProbeSourceTests
{
    [Fact]
    public void ExplicitOwnedProbeCannotFallThroughToOrdinaryWpf()
    {
        var startup = Source("StartupEntryPoint.cs");
        var gate = startup.IndexOf("return OwnedWorkspaceStartupProbe.Run(args);", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        Assert.True(gate < startup.IndexOf("DemoMode.IsRequested", StringComparison.Ordinal));
        Assert.True(startup.IndexOf("return RunApplication();", StringComparison.Ordinal) > gate);
        var probe = Source("OwnedWorkspaceStartupProbe.cs");
        var parse = probe.IndexOf("SqlWorkspaceStartupAdmission.TryParseOwnedProbe", StringComparison.Ordinal);
        var admission = probe.IndexOf("Workspace.ReadOwnedStartupNavigationAsync(connectionString, nonce!, epoch, timeout.Token)", StringComparison.Ordinal);
        Assert.True(parse >= 0 && admission > parse);
        Assert.DoesNotContain("new MainWindow", probe);
        Assert.DoesNotContain("SqlServerDatabase.Open(", probe);
        // Malformed feed metadata is an expected admission rejection, not an
        // unhandled process error or a reason to print the underlying payload.
        var rejection = probe.IndexOf("catch (Exception ex) when (", admission, StringComparison.Ordinal);
        Assert.True(rejection > admission);
        Assert.Contains("or InvalidDataException or", probe[rejection..]);
        Assert.Contains("ex.GetType().Name", probe[rejection..]);
        Assert.Contains("return 1;", probe[rejection..]);
        Assert.DoesNotContain("ex.Message", probe[rejection..]);
        var app = Source("App.xaml.cs");
        var directGate = app.IndexOf("SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(e.Args)", StringComparison.Ordinal);
        Assert.True(directGate >= 0);
        Assert.True(directGate < app.IndexOf("DemoMode.IsRequested(e.Args)", StringComparison.Ordinal));
        Assert.True(directGate < app.IndexOf("InstallWindowBranding(demo", StringComparison.Ordinal));
        Assert.True(directGate < app.IndexOf("window = new MainWindow();", StringComparison.Ordinal));
        Assert.Contains("Shutdown(2);", app[directGate..app.IndexOf("DemoMode.IsRequested(e.Args)", StringComparison.Ordinal)]);
    }

    [Fact]
    public void StartupAndRefreshUseTheSameProjectionWithEpochBoundSnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Domain", "Workspace.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var workspace = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var projection = workspace.IndexOf("private static (List<ObjectRow> Objects, List<DocRow> Documents) ReadOwnedNavigationProjection", StringComparison.Ordinal);
        Assert.True(projection >= 0);
        var refresh = workspace.IndexOf("ReadOwnedNavigationAsync(", projection, StringComparison.Ordinal);
        var startup = workspace.IndexOf("ReadOwnedStartupNavigationAsync(", refresh, StringComparison.Ordinal);
        var end = workspace.IndexOf("internal sealed record ScopedObjectNavigation", startup, StringComparison.Ordinal);
        Assert.True(refresh > projection && startup > refresh && end > startup);
        Assert.Contains("Totals.ReadSqlBatch(conn, null, out _, rehearsalSchema: 32, token: token, transaction: tx)", workspace[projection..refresh]);
        Assert.Contains("ReadNavigationMetadata(conn, null, totals, token, tx)", workspace[projection..refresh]);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)", workspace[refresh..startup]);
        Assert.Contains("ReadOwnedNavigationProjection(conn, tx, ct)", workspace[refresh..startup]);
        Assert.Contains("ArgumentNullException.ThrowIfNull(displayed);", workspace[refresh..startup]);
        Assert.Contains("return (navigation.Objects, navigation.Documents, cursor);", workspace[refresh..startup]);
        Assert.Contains("SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(connection, nonce, expectedEpoch", workspace[startup..end]);
        Assert.Contains("ReadOwnedNavigationProjection(conn, tx, ct)", workspace[startup..end]);
        Assert.Contains("return (navigation.Objects, navigation.Documents, cursor);", workspace[startup..end]);
        Assert.DoesNotContain("SqlServerDatabase.Revision", workspace[projection..end]);
        var admission = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlWorkspaceStartupAdmission.cs"));
        var epoch = admission.IndexOf("RequireEpoch(expectedEpoch, cursor.ProtocolEpoch);", StringComparison.Ordinal);
        var read = admission.IndexOf("return read(conn, tx, cursor, cancellation);", StringComparison.Ordinal);
        Assert.True(epoch >= 0 && read > epoch);
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}
