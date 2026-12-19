namespace GmcSmeta.Core.Tests;

public sealed class ScopedEmptyKpUiSourceTests
{
    [Fact]
    public void TreeEmptyKpWorksOnlyForTheValidatedClickedObjectAndNeverCallsLegacyInScopedMode()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var menu = shell.Split("void AddObjectCommand(string title", 2)[1]
            .Split("AddObjectCommand(\"Импорт КП в эту папку", 2)[0];
        Assert.Contains("ownedEmptyKp && MenuCurrent() && CanOfferEmptyKp(selected, menuMode)", menu);
        Assert.Contains("ReferenceEquals(currentNode, target)", menu);
        Assert.Contains("action(fresh)", menu);
        Assert.Contains("RunOwnedEmptyKpAsync(obj, nonce, fromTree: true)", menu);
        Assert.Contains("if (menuNonce is { } nonce)", menu);
        Assert.Contains("else NewContractFlow(obj.Id)", menu);
        Assert.Contains("ownedEmptyKp: true", menu);
    }

    [Fact]
    public void EmptyKpTreeUsesTheSameProtectedWriterAndShowsWhyTheCommandDidNotRun()
    {
        var code = AppResourceSource.ReadSource("MainWindow.EmptyKp.cs");
        Assert.Contains("CaptureOwnedObjectHeaderContext(obj, nonce, page: !fromTree)", code);
        Assert.Contains("(!origin.Page || visit == _emptyKpPageVisit", code);
        Assert.Contains("CanLeaveScopedEstimate()", code);
        Assert.Contains("ReportEmptyKp(", code);
        Assert.Contains("MessageBox.Show(this, message, \"Новое КП\"", code);
        Assert.Contains("SqlEmptyKpCreateCommand.CaptureAsync(connection, nonce, obj.Id, displayed)", code);
        Assert.Contains("ReconcileOwnedSchema32", code);
        Assert.Contains("return; // a recovery click never opens a new form", code);
    }
}
