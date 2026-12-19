using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class EmptyKpEntryTests
{
    static string App(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void HeaderAndTileUseOneEmptyOnlyCommandWithoutTouchingLegacyOrLegalCards()
    {
        var xaml = XDocument.Parse(App("MainWindow.xaml"));
        Assert.Equal(2, xaml.Descendants().Count(e => e.Name.LocalName == "Button" && (string?)e.Attribute("Click") == "ObjectNewContract_Click"));
        var shell = App("MainWindow.xaml.cs").Split("private void ObjectNewContract_Click(")[1].Split("private void NewContractFlow")[0];
        Assert.Contains("RunOwnedEmptyKpAsync(obj, nonce)", shell);
        Assert.Contains("CanOpenOwnedObjectLegalCard(obj)", shell);
        var legacy = shell.IndexOf("NewContractFlow(obj.Id)", StringComparison.Ordinal);
        Assert.InRange(shell.IndexOf("return; //", StringComparison.Ordinal), 1, legacy - 1);
        var page = App("MainWindow.ObjectCards.cs");
        Assert.Contains("CanOfferEmptyKp(o, mode)", page);
        var write = App("MainWindow.EmptyKp.cs");
        Assert.Contains("allowCopy: false, allowExcelImport: false", write);
        Assert.Contains("dialog.KindCombo.IsEnabled = false", write);
        Assert.Contains("_shellTrashOrder.Reserve()", write);
        var settle = write.Split("private async Task ResolveEmptyKpAsync(")[1];
        Assert.Contains("ReconcileOwnedSchema32", settle);
        var reconcile = settle.IndexOf("ReconcileOwnedSchema32", StringComparison.Ordinal);
        var guard = settle.IndexOf("if (!SameShell()) throw new SqlWriteDependencyException(\"Изменилось подключение КП.\")", reconcile, StringComparison.Ordinal);
        var settleNonApp = settle.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_emptyKpSession, intent, result, journalOnly: true)", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && guard > reconcile && settleNonApp > guard);
        Assert.DoesNotContain("EnqueueScoped", settle);
        Assert.DoesNotContain("ExecutePrepared", settle);
        Assert.True(settle.IndexOf("ReadConfirmedAsync", StringComparison.Ordinal) < settle.IndexOf("PublishScopedObjectRows", StringComparison.Ordinal));
        Assert.Contains("OpenEstimate(target.Id)", settle);
        Assert.DoesNotContain("CreateEmptyContract(", write);
    }
}
