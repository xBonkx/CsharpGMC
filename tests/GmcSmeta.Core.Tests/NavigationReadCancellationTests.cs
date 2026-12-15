using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class NavigationReadCancellationTests
{
    [Theory]
    [InlineData("navigation")]
    [InlineData("consistent")]
    [InlineData("metadata")]
    [InlineData("cards")]
    public void CancelledReadNeverTouchesClosedSqlConnection(string route)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var connection = new SqlConnection();
        var token = cancellation.Token;
        var obj = new ObjectRow(1, "Object", "", "", false, "");
        Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            switch (route)
            {
                case "navigation": Workspace.ReadNavigation(connection, token); break;
                case "consistent": Workspace.ReadConsistentNavigation(connection, token); break;
                case "metadata": Workspace.ObjectCardMetadataMatches(connection, obj, Array.Empty<DocRow>(), token); break;
                case "cards": Workspace.ReadObjectDocuments(connection, obj, Array.Empty<DocRow>(), NavigationMode.Kp, token); break;
            }
        });
    }

    [Fact]
    public void NavigationUsesTheGuardedRevisionBatchOnBothSidesOfProjection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var workspacePath = Path.Combine("src", "GmcSmeta.Core", "Domain", "Workspace.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, workspacePath))) root = root.Parent;
        Assert.NotNull(root);
        var workspace = File.ReadAllText(Path.Combine(root!.FullName, workspacePath));
        var begin = workspace.IndexOf("public static (List<ObjectRow> Objects, List<DocRow> Documents) ReadConsistentNavigation", StringComparison.Ordinal);
        Assert.True(begin >= 0);
        var read = workspace.IndexOf("var data = ReadNavigation(conn, token)", begin, StringComparison.Ordinal);
        var before = workspace.IndexOf("SqlReadCancellation.Revision(conn, token)", begin, StringComparison.Ordinal);
        Assert.True(before > begin && read > before);
        var after = workspace.IndexOf("SqlReadCancellation.Revision(conn, token)", read, StringComparison.Ordinal);
        Assert.True(after > read);
        var bridge = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlReadCancellation.cs"));
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(connection, token);", bridge);
        Assert.DoesNotContain("SqlServerDatabase.Revision", bridge);
    }

    [Theory]
    [InlineData("MainWindow.xaml.cs", "_startupReadCancellation?.Cancel();")]
    [InlineData("MainWindow.xaml.cs", "Workspace.ReadConsistentNavigation(connection, token)")]
    [InlineData("MainWindow.StartupRead.cs", "await Task.Run(() => ReadStartupData(token), token)")]
    [InlineData("MainWindow.xaml.cs", "if (_startupClosed || token.IsCancellationRequested)")]
    [InlineData("MainWindow.NavigationTree.cs", "navigation_tree_nodes")]
    [InlineData("MainWindow.NavigationTree.cs", "NavigationReusePolicy.SameBranch(oldGroup, group)")]
    [InlineData("MainWindow.NavigationTree.cs", "ReconcileNavigationItems(yearNode.Items, desiredObjects)")]
    [InlineData("MainWindow.NavigationTree.cs", "finally { _syncingNavigation = wasSyncing; }")]
    [InlineData("MainWindow.Navigation.cs", "CancelNavigationRefresh();")]
    [InlineData("MainWindow.Navigation.cs", "Workspace.ReadConsistentNavigation(read, token)")]
    [InlineData("MainWindow.ObjectCards.cs", "Workspace.ObjectCardMetadataMatches(read, o, documentsSnapshot, token)")]
    public void WorkerAndPublicationFencesAreWired(string file, string expected)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains(expected, File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file)));
    }
}
