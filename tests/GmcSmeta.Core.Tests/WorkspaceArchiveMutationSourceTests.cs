namespace GmcSmeta.Core.Tests;

public sealed class WorkspaceArchiveMutationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void ArchiveAndYearChangeGuardUnsettledEditorsBeforeAndAfterDialog()
    {
        var source = Source("MainWindow.xaml.cs");
        var start = source.IndexOf("private bool CanChangeObjectArchive(", StringComparison.Ordinal);
        var end = source.IndexOf("private void SaveObjectRename(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var routes = source[start..end];
        Assert.Contains("_workspaceDeletionBusy || _workspaceDeletionUncertain", routes);
        Assert.Contains("pair.Value.CanTransferDocument", routes);
        Assert.Contains("_docs.Any(d => d.Id == pair.Key && d.ObjectId != obj.Id)", routes);
        Assert.Equal(2, routes.Split("!CanChangeObjectArchive(obj) || CaptureObjectMutation(obj)").Length - 1);
        Assert.Equal(2, routes.Split("!ObjectMutationCurrent(obj, target) || !CanChangeObjectArchive(obj)").Length - 1);
    }

    [Fact]
    public void RenameAndObjectPropertiesRetainCapturedIdentity()
    {
        var main = Source("MainWindow.xaml.cs");
        var rename = main[main.IndexOf("private void RenameObject(", StringComparison.Ordinal)..];
        Assert.Contains("!Equals(obj, target)) return;", rename);
        var sql = Source("MainWindow.SqlServer.cs");
        Assert.Contains("!ObjectMutationCurrent(targetObject, snapshot)", sql);
        Assert.Contains("_startupClosed || _workspaceDeletionBusy || _workspaceDeletionUncertain", sql);
    }
}
