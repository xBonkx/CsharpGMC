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
    public void ContractTileUsesTheSingleDisplayedParentAndExistingEmptyDopWriter()
    {
        var cards = App("MainWindow.ObjectCards.cs");
        Assert.Contains("documents.Cards is [var onlyCard]", cards);
        Assert.Contains("DocumentMetadata(onlyDocument) == DocumentMetadata(onlyCard.Document)", cards);
        Assert.Contains("Создать допсоглашение…", cards);
        var shell = App("MainWindow.xaml.cs");
        Assert.Contains("ReferenceEquals(dopTile, _objectCardItems.LastOrDefault())", shell);
        Assert.Contains("DocumentMetadata(current) == DocumentMetadata(parent)", shell);
        Assert.Contains("RunOwnedEmptyDopAsync(parent, nonce, singleDocumentCardCurrent: TileCurrent)", shell);
        var flow = App("MainWindow.EmptyDop.cs");
        Assert.Contains("Take(2).ToArray() is [var doc]", flow);
        Assert.Contains("basis.Folder.Members.Count != 1", flow);
        Assert.Contains("singleDocumentCardCurrent?.Invoke() != false", flow);
        Assert.Contains("!OriginalCurrent() || !basis.Folder.Cursor.IsCompletedContinuationOf(ScopedShellCursor)", flow);
        Assert.Contains("if(dialog.ShowDialog()!=true) return;", flow);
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
        Assert.Contains("allowCopy: false, allowExcelImport: CanStartExcel()", write);
        Assert.Contains("bool CanStartExcel() => basis.CanImportExcel && CanOpenExcelImport && !_shellTrashBusy && _excelCreatePending is null", write);
        var modal = write.IndexOf("dialog.ShowDialog() != true", StringComparison.Ordinal);
        var recheck = write.IndexOf("if (!Current() || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))", modal, StringComparison.Ordinal);
        var excel = write.IndexOf("if (dialog.ImportExcelRequested)", StringComparison.Ordinal);
        var empty = write.IndexOf("var command = new SqlEmptyKpCreateCommand", StringComparison.Ordinal);
        Assert.True(modal >= 0 && recheck > modal && excel > recheck && empty > excel);
        Assert.Contains("if (!CanStartExcel())", write[excel..empty]);
        Assert.Contains("await ImportExcelForObjectAsync(obj.Id, () => _excelCreatePending is null && Current());", write[excel..empty]);
        Assert.Contains("return; // File/preview cancellation must not fall through", write[excel..empty]);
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
