namespace GmcSmeta.Core.Tests;

public sealed class ContextMenuOpeningIoSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void EstimateMenuReadsFormatMetadataAndNotClipboardPayload()
    {
        var menu = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("var clipboardPreview = ReadClipboardMenuAvailability();", menu);
        Assert.DoesNotContain("ReadRowsClipboard()", menu);
        Assert.DoesNotContain("Clipboard.GetDataObject", menu);
        Assert.Contains("await PasteRowsAsync(clipboardPreview)", menu);
        Assert.Contains("await ReplaceRowsAsync(clipboardPreview)", menu);
        var metadata = Source("ClipboardMenuMetadata.cs");
        Assert.Contains("GetClipboardSequenceNumber()", metadata);
        Assert.Contains("IsClipboardFormatAvailable(UnicodeText)", metadata);
        Assert.DoesNotContain("Clipboard.GetDataObject", metadata);
        Assert.DoesNotContain("OpenClipboard(", metadata);
    }

    [Fact]
    public void MenuExecutionRechecksSequenceAndActualOwnershipAndParsesOnce()
    {
        var clipboard = Source("EstimateView.Clipboard.cs");
        Assert.Equal(2, clipboard.Split("if (!MenuClipboardCurrent(menuClipboard)) return;").Length - 1);
        Assert.Contains("menu.AcceptsActual(isInternal, !string.IsNullOrWhiteSpace(systemText))", clipboard);
        Assert.Contains("EstimateClipboardPolicy.IsOwned(", clipboard);
        Assert.Contains("EstimateClipboardPolicy.IsExternalText(", clipboard);
        Assert.Contains("await PasteExcelAsync(text)", clipboard);
        Assert.Contains("validatedText ?? (Clipboard.ContainsText() ? Clipboard.GetText()", Source("EstimateView.Sections.cs"));
    }

    [Fact]
    public void DocumentFileMenuUsesAppliedModeAndDeferredPtoGateBeforePersistedMode()
    {
        var code = Source("MainWindow.xaml.cs");
        var start = code.IndexOf("private void AddDocumentFileMenu(", StringComparison.Ordinal);
        var end = code.IndexOf("private void OpenContractDocuments(", start, StringComparison.Ordinal);
        var actionEnd = code.IndexOf("private void CardLetters_Click(", end, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start && actionEnd > end);
        var menu = code[start..end];
        var action = code[end..actionEnd];
        Assert.Contains("if (WorkspaceModules.PtoAvailable && PtoModeVisibility == Visibility.Visible)", menu);
        Assert.DoesNotContain("PtoUserSettings.Enabled", menu);
        Assert.DoesNotContain("File.Exists(", menu);
        Assert.DoesNotContain("Directory.Exists(", menu);
        Assert.Contains("if (ValidTarget()) OpenContractDocuments(doc, true)", menu);
        Assert.Contains("(pto && (!WorkspaceModules.PtoAvailable || !PtoUserSettings.Enabled))", action);
        Assert.Contains("CanOpenContractWorkspace(doc)", action);
        var pto = Source("MainWindow.Pto.cs");
        Assert.Contains("var enabled=WorkspaceModules.PtoAvailable && PtoUserSettings.Enabled", pto);
        Assert.Contains("if(!WorkspaceModules.PtoAvailable) { InitializePtoMenu(); return; }", pto);
        Assert.Contains("PtoUserSettings.Enabled=PtoModeToggle.IsChecked", pto);
        Assert.Contains("PtoModeVisibility=PtoMenuItem.Visibility=", pto);
    }
}
