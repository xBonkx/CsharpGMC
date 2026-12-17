namespace GmcSmeta.Core.Tests;

public sealed class KsEmbeddedGroupNavigationSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void EmbeddedGroupRejectsARevokedVisitBeforeAndAfterSynchronousCommit()
    {
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        Assert.Contains("visit == _groupPresentationVersion && ReferenceEquals(overview, _allActs)", host);
        Assert.Contains("!CanAttach() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || !CanAttach()", host);
        Assert.Contains("bool StillInstalled() => CanAttach() && ReferenceEquals(EditorGroupHost.Content, report)", host);
    }

    [Fact]
    public void RestoreRequiresActualInstallationAndSuspendsOnlyASettledSavedGroup()
    {
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        Assert.Contains("ReferenceEquals(report, _publishedGroupReport)", host);
        Assert.Contains("new PendingGroup(overview, selection)", host);
        Assert.Contains("overview.TryRestoreGroup(pending.Selection)", host);
        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("return report.IsScopedReadOnly || report.IsEmbeddedInstalled;", tree);
        var commit = host.IndexOf("report.IsEmbeddedInstalled = true;", StringComparison.Ordinal);
        Assert.True(commit > host.LastIndexOf("if (!StillInstalled()) return false;", StringComparison.Ordinal));
        Assert.Contains("IsEmbeddedInstalled = false;", Source("KsGroupReportWindow.xaml.cs"));
    }
}
