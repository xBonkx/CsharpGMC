namespace GmcSmeta.Core.Tests;

public sealed class EmptyDopTrashUiSourceTests
{
    [Fact]
    public void LinkedDopCanOnlyOpenAnActuallyPairedMoveFromBothOwnedMenus()
    {
        var estimate = Source("EstimateView.DocumentActions.cs");
        var tree = Source("MainWindow.xaml.cs");
        var flow = Source("MainWindow.EmptyKpTrash.cs");
        Assert.Contains("EnableProbedEmptyDopTrashAsync(delete, document", estimate);
        Assert.Contains("EnableProbedEmptyDopTrashAsync(delete, doc", tree);
        Assert.Contains("DopCommand.RequirePairAvailable(", flow);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand.FixtureKind", flow);
        Assert.Contains("menuCurrent() || !CanOfferOwnedEmptyDopTrash(doc)", flow);
    }

    [Fact]
    public void ForwardDopUsesSameQueueAndReadbackAndNeverEntersLegacyDiscard()
    {
        var flow = Source("MainWindow.EmptyKpTrash.cs");
        var legacy = Source("MainWindow.Deletion.cs");
        Assert.Contains("await DopCommand.CaptureAsync(", flow);
        Assert.Contains("WorkspaceDeletionDialog.Confirm(", flow);
        Assert.Contains("IsCancel = true, IsDefault = true", Source("WorkspaceDeletionDialog.cs"));
        Assert.Single(flow.Split("queue.EnqueueScoped(", StringSplitOptions.None).Skip(1));
        Assert.Single(flow.Split("ReconcileOwnedSchema32(", StringSplitOptions.None).Skip(1));
        Assert.Contains("command.ReadConfirmedEntry(", flow);
        var route = legacy[legacy.IndexOf("private async void DeleteSqlServerContractFlow", StringComparison.Ordinal)..];
        var owned = route[..route.IndexOf("if (!CanDeleteWorkspace", StringComparison.Ordinal)];
        Assert.Contains("await RunOwnedEmptyDopTrashAsync(doc);", owned);
        Assert.Contains("return;", owned);
        Assert.DoesNotContain("PrepareContractDeleteWithDiscard", owned);
    }

    private static string Source(string name)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, name));
    }
}
