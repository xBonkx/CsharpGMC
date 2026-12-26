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
        Assert.Contains("await CaptureEmptyTrashAsync(connection, nonce, shown, doc, dop: true, token: probe.Token)", flow);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand.FixtureKind", flow);
        Assert.Contains("menuCurrent() || !CanOfferOwnedEmptyDopTrash(doc)", flow);
    }

    [Fact]
    public void ExactFamilyIsProvedBeforeEnablingAndTheSameCommandIsConsumedOnce()
    {
        var flow = Source("MainWindow.EmptyKpTrash.cs");
        var probe = flow.Split("internal async Task EnableProbedEmptyDopTrashAsync")[1].Split("private bool EmptyKpTrashAffects")[0];
        var capture = probe.IndexOf("await CaptureEmptyTrashAsync(", StringComparison.Ordinal);
        var enable = probe.IndexOf("item.IsEnabled = true", StringComparison.Ordinal);
        Assert.True(probe.IndexOf("item.IsEnabled = false", StringComparison.Ordinal) < capture && capture < enable);
        Assert.Contains("!ReferenceEquals(item.Tag, probe)", probe[capture..enable]);
        Assert.Contains("!review.Current(this, doc)", probe[capture..enable]);
        Assert.Contains("probe.IsCancellationRequested", probe[capture..enable]);
        Assert.Contains("item.Unloaded += Cancel;", probe[..capture]);
        Assert.Contains("item.Unloaded -= Cancel;", probe[enable..]);
        var owner = flow.Split("internal bool Current(MainWindow shell, DocRow doc)")[1].Split("internal async Task EnableProbed")[0];
        foreach (var fence in new[]{"ReferenceEquals(Document, doc)", "ReferenceEquals(Page, shell.PageHost.Content)",
            "ReferenceEquals(Server, shell._serverConn)", "ReferenceEquals(Shown, shell.ScopedShellCursor)",
            "Visit == shell._estimateOpenGeneration", "Generation == shell._navigationDataGeneration",
            "shell.EmptyDopParentSettled(doc)", "Command.RetainedMain == doc.BaseContractId"})
            Assert.Contains(fence, owner);
        var click = flow.Split("internal Task RunOwnedEmptyDopTrashAsync")[1].Split("private async Task<ForwardTrash>")[0];
        Assert.Contains("if (item is null) return RunOwnedEmptyTrashAsync(doc, dop: true);", click);
        Assert.True(click.IndexOf("item.Tag = null;",StringComparison.Ordinal) < click.IndexOf("review.Current(this, doc)",StringComparison.Ordinal));
        Assert.Contains("dop: true, review: review", click);
        Assert.Contains("var command = review?.Command ?? await CaptureEmptyTrashAsync(", flow);
        Assert.Contains("Current() && (review is null || review.Current(this, doc))", flow);
        Assert.Contains("RunOwnedEmptyDopTrashAsync(document, delete)", Source("EstimateView.DocumentActions.cs"));
        Assert.Contains("Основное приложение (ID {main}) останется в работе.", flow);
    }

    [Fact]
    public void ObjectCardDeleteIsDisabledUntilTheSamePairedProbeForItsExactDocument()
    {
        var shell = Source("MainWindow.xaml.cs");
        var card = shell.Split("private void DocumentCard_ContextMenuOpening(")[1]
            .Split("private void BindOwnedEmptyDopTrash(")[0];
        Assert.Contains("CanOfferOwnedEmptyDopTrash(target)", card);
        Assert.Contains("DocumentFileRouteCurrent(dopRoute)", card);
        Assert.Contains("button.IsLoaded && button.IsVisible && button.IsEnabled", card);
        Assert.Contains("Equals(button.Tag, id) && mode == CurrentMode && CardDocumentCurrent(target)", card);
        Assert.Contains("ContextMenuIcons.Create(\"Удалить допсоглашение…\", \"Trash\", false, danger: true)", card);
        Assert.Contains("BindOwnedEmptyDopTrash(menu, delete, target,", card);
        var shared = shell.Split("private void BindOwnedEmptyDopTrash(")[1].Split("private sealed record DocumentFileRoute")[0];
        Assert.Contains("EnableProbedEmptyDopTrashAsync(delete, doc", shared);
        Assert.Contains("menu.IsOpen && targetCurrent()", shared);
        Assert.Contains("if (!delete.IsEnabled) return;", shared);
        Assert.Contains("if (targetCurrent()) _ = RunOwnedEmptyDopTrashAsync(doc, delete);", shared);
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
