namespace GmcSmeta.Core.Tests;

public sealed class ContextMenuOpeningIoSourceTests
{
    private static string Source(string file) => AppResourceSource.ReadSource(file);

    [Theory]
    [InlineData("EstimateView.Materials.cs", "MaterialsGrid_ContextMenuOpening")]
    [InlineData("EstimateView.CostSummary.cs", "SummaryGrid_ContextMenuOpening")]
    [InlineData("ProcurementPane.xaml.cs", "BuyGrid_ContextMenuOpening")]
    [InlineData("StagesDialog.xaml.cs", "StagesGrid_ContextMenuOpening")]
    [InlineData("ActsEditorView.ExtraMenu.cs", "AddExtraMoveCommands")]
    [InlineData("AttachmentWindow.cs", "AttachmentMenu_Opening")]
    public void ReviewedMenuBuildersDoNotDirectlyAccessDatabaseOrFileSystem(string file, string method)
    {
        // This is a narrow static guard over reviewed builders, not proof that
        // every transitive helper is I/O-free. Keep deferred commands separate.
        var source = Source(file).ReplaceLineEndings("\n");
        var start = source.IndexOf("void " + method + "(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing {file}:{method}");
        var end = source.IndexOf("\n    }\n", start, StringComparison.Ordinal);
        Assert.True(end > start, $"Missing method boundary {file}:{method}");
        var body = source[start..end];
        Assert.DoesNotMatch(
            @"\b(?:SqlServer\w*\s*\.|SqlConnection\b|SqlCommand\b|File\s*\.\s*Exists\s*\(|Directory\s*\.\s*Exists\s*\(|GetAwaiter\s*\(|ExecuteReader(?:Async)?\s*\(|ReadSharedExtras\s*\()",
            body);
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
