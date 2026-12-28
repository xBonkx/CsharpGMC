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
        Assert.Contains("EnableProbedEmptyTrashAsync(item, doc, dop: true, menuCurrent);", flow);
        var shared = flow.Split("private async Task EnableProbedEmptyTrashAsync")[1].Split("private bool EmptyKpTrashAffects")[0];
        Assert.Contains("bool CanOffer() => dop ? CanOfferOwnedEmptyDopTrash(doc) : CanOfferOwnedEmptyKpTrash(doc);", shared);
        Assert.Contains("if (!menuCurrent() || !CanOffer() ||", shared);
        Assert.Contains("await CaptureEmptyTrashAsync(connection, nonce, shown, doc, dop, token: probe.Token)", shared);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand.FixtureKind", flow);
        Assert.Contains("await DopCommand.CaptureAsync(connection, nonce, shown, doc, operation, _emptyKpTrashSession, token)", flow);
    }

    [Fact]
    public void ExactFamilyIsProvedBeforeEnablingAndTheSameCommandIsConsumedOnce()
    {
        var flow = Source("MainWindow.EmptyKpTrash.cs");
        var probe = flow.Split("private async Task EnableProbedEmptyTrashAsync")[1].Split("private bool EmptyKpTrashAffects")[0];
        var capture = probe.IndexOf("await CaptureEmptyTrashAsync(", StringComparison.Ordinal);
        var enable = probe.IndexOf("item.IsEnabled = true", StringComparison.Ordinal);
        var disabled = probe.IndexOf("item.IsEnabled = false", StringComparison.Ordinal);
        Assert.True(disabled >= 0 && disabled < capture && capture < enable);
        Assert.Contains("!ReferenceEquals(item.Tag, probe)", probe[capture..enable]);
        Assert.Contains("!review.Current(this, doc)", probe[capture..enable]);
        Assert.Contains("probe.IsCancellationRequested", probe[capture..enable]);
        Assert.Contains("item.Unloaded += Cancel;", probe[..capture]);
        Assert.Contains("item.Unloaded -= Cancel;", probe[enable..]);
        var owner = flow.Split("internal bool Current(MainWindow shell, DocRow doc)")[1].Split("internal Task EnableProbedEmptyDopTrashAsync")[0];
        foreach (var fence in new[]{"ReferenceEquals(Document, doc)", "ReferenceEquals(Page, shell.PageHost.Content)",
            "ReferenceEquals(Server, shell._serverConn)", "ReferenceEquals(Shown, shell.ScopedShellCursor)",
            "Connection == shell._sqlConnectionString", "Nonce == shell.ScopedShellNonce",
            "Visit == shell._estimateOpenGeneration", "Generation == shell._navigationDataGeneration",
            "shell.CurrentMode == (Dop ? NavigationMode.Contracts : NavigationMode.Kp)", "shell.DocumentLocallyCurrent(doc)",
            "Dop ? Command.Adapter is DopCommand", "shell.EmptyDopParentSettled(doc)", "Command.RetainedMain == doc.BaseContractId",
            "Command.Id == doc.Id", "Command.ObjectId == doc.ObjectId", "Command.Cursor.IsCompletedContinuationOf(Shown)"})
            Assert.Contains(fence, owner);
        var click = flow.Split("internal Task RunOwnedEmptyDopTrashAsync")[1].Split("private async Task<ForwardTrash>")[0];
        Assert.Contains("RunReviewedEmptyTrashAsync(doc, dop: true, item);", click);
        Assert.Contains("if (item is null) return RunOwnedEmptyTrashAsync(doc, dop);", click);
        var consume = click.IndexOf("item.Tag = null;", StringComparison.Ordinal);
        var disableClick = click.IndexOf("item.IsEnabled = false;", StringComparison.Ordinal);
        var recheck = click.IndexOf("review is not null && review.Dop == dop && review.Current(this, doc)", StringComparison.Ordinal);
        Assert.True(consume >= 0 && disableClick > consume && recheck > disableClick);
        Assert.Contains("return RunOwnedEmptyTrashAsync(doc, dop, review: review);", click[recheck..]);
        Assert.Contains("command=review?.Command??await CaptureEmptyTrashAsync(connection,nonce,shown,doc,dop);", flow);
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
