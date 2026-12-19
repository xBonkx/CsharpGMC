namespace GmcSmeta.Core.Tests;

public sealed class ScopedDopEntryTests
{
    [Fact]
    public void BothEntryPointsUseTheExactMainDocumentAndNeverFallBackToLegacyInS01()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var editorRelay = shell.Split("internal void CreateDopAgreement(", 2)[1]
            .Split("internal void DeleteCurrentDocument(", 2)[0];
        Assert.Contains("if (ScopedShellNonce is { } nonce)", editorRelay);
        var scoped = editorRelay.Split("return; //", 2)[0];
        Assert.Contains("CanOfferOwnedEmptyDop(doc)", scoped);
        Assert.Contains("RunOwnedEmptyDopAsync(doc, nonce)", scoped);
        Assert.DoesNotContain("NewContractFlow", scoped);
        var menu = shell.Split("var dop = ContextMenuIcons.Create", 2)[1]
            .Split("menu.Items.Add(dop);", 2)[0];
        Assert.Contains("CanOfferOwnedEmptyDop(doc)", menu);
        Assert.Contains("if (menuNonce is null) RunDocumentWrite", menu);
        Assert.Contains("else if (ValidDocumentTarget()", menu);
        Assert.Contains("RunOwnedEmptyDopAsync(doc, menuNonce)", menu);
        Assert.Contains("else if (doc.Kind == \"main\")", shell);
    }
}
