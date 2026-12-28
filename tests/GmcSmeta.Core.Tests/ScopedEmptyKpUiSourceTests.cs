namespace GmcSmeta.Core.Tests;

public sealed class ScopedEmptyKpUiSourceTests
{
    [Fact]
    public void EmptyKpPickerReturnsToConfirmedObjectWithoutOpeningItsCard()
    {
        var entry = AppResourceSource.ReadSource("MainWindow.EmptyKp.cs");
        var writer = AppResourceSource.ReadSource("MainWindow.OwnedObjectCreate.cs");
        var picker = AppResourceSource.ReadSource("SectionPickerDialog.cs");
        Assert.Contains("+ Новый объект", entry);
        Assert.DoesNotContain("Сначала создайте объект", entry);
        Assert.Contains("if (!picker.CreateRequested)", entry);
        Assert.Contains("await RunOwnedObjectCreateAsync(nonce, onCreated: obj => created = obj)", entry);
        Assert.Contains("selectedId = created is not null ? created.Id", entry);
        Assert.Contains("item.Id == id", picker);
        Assert.Contains("CreateRequested = true; DialogResult = true", picker);
        var confirmed = writer.IndexOf("fresh.Object.Id == created.Id", StringComparison.Ordinal);
        var published = writer.IndexOf("PublishScopedObjectRows(fresh)", StringComparison.Ordinal);
        var returned = writer.IndexOf("onCreated(fresh.Object)", StringComparison.Ordinal);
        Assert.True(confirmed >= 0 && published > confirmed && returned > published);
    }

    [Fact]
    public void PrimaryAndEmptyPageNewKpUseTheProtectedKpRouteInsteadOfCreatingAnObject()
    {
        var markup = AppResourceSource.ReadSource("MainWindow.xaml");
        Assert.Contains("x:Name=\"NewObjectButton\"", markup);
        Assert.Contains("x:Name=\"EmptyNewObjectButton\"", markup);
        Assert.Equal(2, markup.Split("Click=\"NewObject_Click\"", StringSplitOptions.None).Length - 1);

        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        Assert.Contains("CurrentMode == NavigationMode.Kp && ScopedShellNonce is { } nonce", shell);
        Assert.Contains("await RunOwnedPrimaryEmptyKpAsync(nonce);", shell);
        Assert.Contains("else EditObjectProperties(null);", shell);
        Assert.Contains("CanUsePrimaryCreate && e.Key == Key.N", shell);
        var code = AppResourceSource.ReadSource("MainWindow.EmptyKp.cs");
        var entry = code.Split("private async Task RunOwnedPrimaryEmptyKpAsync", 2)[1]
            .Split("private bool EmptyKpPageCurrent", 2)[0];
        Assert.Contains("picker.ShowDialog() != true", entry);
        Assert.Contains("generation != _navigationDataGeneration", entry);
        Assert.Contains("ReferenceEquals(cursor, ScopedShellCursor)", entry);
        Assert.Contains("await RunOwnedEmptyKpAsync(target, nonce, fromTree: true);", entry);
        Assert.DoesNotContain("EditObjectProperties", entry);
    }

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
