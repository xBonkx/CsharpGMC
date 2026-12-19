namespace GmcSmeta.Core.Tests;

public sealed class ScopedKpApplicationEntryTests
{
    [Fact]
    public void ApplicationEntryPinsTheExistingDocumentAndUsesTheOwnedWriterWithoutLegacyFallback()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var relay = shell.Split("internal void MakeCurrentDocumentContract(", 2)[1]
            .Split("internal void CopyCurrentDocument(", 2)[0];
        var branch = relay.Split("return; //", 2)[0];
        Assert.Contains("if (ScopedShellNonce is not null)", branch);
        Assert.Contains("CanOfferOwnedKpApplication(doc)", branch);
        Assert.Contains("RunOwnedKpApplicationAsync(doc)", branch);
        Assert.DoesNotContain("EditSqlServerContractProperties", branch);
        var menu = shell.Split("var make = ContextMenuIcons.Create", 2)[1]
            .Split("menu.Items.Add(make);", 2)[0];
        Assert.Contains("CanOfferOwnedKpApplication(doc)", menu);
        Assert.Contains("ValidDocumentTarget()", menu);
        Assert.Contains("RunOwnedKpApplicationAsync(doc)", menu);
        Assert.Contains("Оформить как приложение к существующему договору", menu);
    }
}
