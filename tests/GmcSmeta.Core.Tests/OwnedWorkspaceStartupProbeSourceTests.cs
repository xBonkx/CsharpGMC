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
        var admission = probe.IndexOf("SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async", StringComparison.Ordinal);
        Assert.True(parse >= 0 && admission > parse);
        Assert.DoesNotContain("new MainWindow", probe);
        Assert.DoesNotContain("SqlServerDatabase.Open(", probe);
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
