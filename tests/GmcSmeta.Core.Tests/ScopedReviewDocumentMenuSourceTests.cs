namespace GmcSmeta.Core.Tests;

public sealed class ScopedReviewDocumentMenuSourceTests
{
    [Fact]
    public void TheReviewMenusSwitchToTheirOwnedRoutesAndF5ResolvesTheMoveFirst()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        var menu = Read("EstimateView.DocumentActions.cs");
        Assert.Contains("Current() && CanOpenScopedRateTransfer()", menu);
        Assert.Contains("Current() && CanStartScopedAreaBySystem(snapshot)", menu);
        Assert.Contains("Current() && CanExpandOwnScopedArea(snapshot)", menu);
        Assert.Contains("Current() && main.CanOfferOwnedContractTransfer(document, this)", menu);
        Assert.Contains("CollapseAreaWhole_Click, \"Layers\", () => Write(false)", menu);
        Assert.Contains("CollapseAreaRectWhole_Click, \"Layers\", () => Write(false)", menu);
        Assert.Contains("CollapseAreaRectSystem_Click, \"Layers\", () => Write(false)", menu);
        var nav = Read("MainWindow.Navigation.cs");
        var refresh = nav[nav.IndexOf("private async void RefreshWorkspaceNavigation()", StringComparison.Ordinal)..];
        Assert.Contains("if (HasOwnedContractTransferToSettle) { await RecoverOwnedContractTransferAsync(); return; }", refresh);
    }
}
