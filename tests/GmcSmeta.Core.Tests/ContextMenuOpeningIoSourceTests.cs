namespace GmcSmeta.Core.Tests;

public sealed class ContextMenuOpeningIoSourceTests
{
    private static string Source(string file) => AppResourceSource.ReadSource(file);

    [Theory]
    [InlineData("EstimateView.Materials.cs", "MaterialsGrid_ContextMenuOpening")]
    [InlineData("EstimateView.CostSummary.cs", "SummaryGrid_ContextMenuOpening")]
    [InlineData("ProcurementPane.xaml.cs", "BuyGrid_ContextMenuOpening")]
    [InlineData("EstimateView.InlineStages.cs", "ShowInlineStageMenu")]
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
        var bodyStart = source.IndexOf('{', start);
        Assert.True(bodyStart >= start && bodyStart < end);
        var body = source[bodyStart..end];
        Assert.DoesNotMatch(
            @"\b(?:SqlServer\w*\s*\.|SqlConnection\b|SqlCommand\b|File\s*\.\s*Exists\s*\(|Directory\s*\.\s*Exists\s*\(|GetAwaiter\s*\(|ExecuteReader(?:Async)?\s*\(|ReadSharedExtras\s*\()",
            body);
    }

    [Fact]
    public void ExtraMoveMenuUsesBoundedNeighbourProbeAfterExistingAdmission()
    {
        var source = Source("ActsEditorView.ExtraMenu.cs");
        var start = source.IndexOf("private void AddExtraMoveCommands(", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task MoveExtraFromMenuAsync(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = source[start..end];
        var guard = body.IndexOf("if (_scopedExtraMovePreparing || !CanMoveExtra(row, actId, revision) || _rows is null) return;", StringComparison.Ordinal);
        var probe = body.IndexOf("KsExtraOrdering.FindVisibleNeighbours(_rows, row,", StringComparison.Ordinal);
        Assert.True(guard >= 0 && probe > guard);
        Assert.Contains("!r.IsSection && r.SystemId == selected.SystemId && (!r.OutOfKp || r.InAct)", body);
        Assert.Contains("if (!before && !after) return;", body);
        Assert.Contains("-1, before);", body);
        Assert.Contains("1, after);", body);
        Assert.Contains("await MoveExtraFromMenuAsync(row, actId, revision, direction, menuCurrent)", body);
        Assert.DoesNotContain(".ToArray()", body);
        Assert.DoesNotContain("Array.IndexOf(", body);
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
        Assert.Equal(2, clipboard.Split("if (!TryReadRowsClipboard(menuClipboard,").Length - 1);
        var read = clipboard.IndexOf("snapshot = ReadRowsClipboard();", StringComparison.Ordinal);
        var before = clipboard.IndexOf("if (!MenuClipboardCurrent(menuClipboard)) return false;", StringComparison.Ordinal);
        var after = clipboard.IndexOf("return MenuClipboardCurrent(menuClipboard);", StringComparison.Ordinal);
        Assert.True(before >= 0 && read > before && after > read);
        Assert.Contains("catch (System.Runtime.InteropServices.ExternalException)", clipboard[read..after]);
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
        // Hiding a command is not sufficient: direct and card handlers must
        // still reach an availability guard before constructing the window.
        var modules = Source("WorkspaceModules.cs");
        foreach (var feature in new[] { "Pto", "Passports", "Metal" })
            Assert.Contains($"public static bool {feature}Available => false;", modules);
        Assert.True(action.IndexOf("(pto && (!WorkspaceModules.PtoAvailable", StringComparison.Ordinal) <
                    action.IndexOf("new PtoWindow(", StringComparison.Ordinal));
        var cardStart = code.IndexOf("private void CardPto_Click(", StringComparison.Ordinal);
        var cardEnd = code.IndexOf("private bool CardDocumentCurrent(", cardStart, StringComparison.Ordinal);
        Assert.True(cardStart >= 0 && cardEnd > cardStart);
        Assert.Contains("OpenContractDocuments(doc, true)", code[cardStart..cardEnd]);
        var ptoLaunch = pto.IndexOf("private void Pto_Click(", StringComparison.Ordinal);
        Assert.True(ptoLaunch >= 0);
        var ptoBody = pto[ptoLaunch..];
        Assert.Contains("if(!WorkspaceModules.PtoAvailable)return;", ptoBody);
        Assert.True(ptoBody.IndexOf("if(!WorkspaceModules.PtoAvailable)return;", StringComparison.Ordinal) <
                    ptoBody.IndexOf("new PtoWindow(", StringComparison.Ordinal));
        var objectTools = Source("MainWindow.Passports.cs");
        Assert.Contains("if (!WorkspaceModules.PassportsAvailable) return;", objectTools);
        Assert.True(objectTools.IndexOf("if (!WorkspaceModules.PassportsAvailable) return;", StringComparison.Ordinal) <
                    objectTools.IndexOf("new PassportsWindow(", StringComparison.Ordinal));
        Assert.Contains("if (WorkspaceModules.PtoAvailable && PtoUserSettings.Enabled)", objectTools);
        Assert.True(objectTools.IndexOf("if (WorkspaceModules.PtoAvailable && PtoUserSettings.Enabled)", StringComparison.Ordinal) <
                    objectTools.IndexOf("new PtoWindow(", StringComparison.Ordinal));
        Assert.Contains("if (WorkspaceModules.PassportsAvailable && mode != NavigationMode.Contracts)", code);
        var metal = Source("MainWindow.Metal.cs");
        Assert.Contains("if (!WorkspaceModules.MetalAvailable) return;", metal);
        foreach (var launch in new[] { "new MetalRegisterWindow(", "new MetalWarehouseWindow(" })
        {
            Assert.Contains(launch, metal);
            Assert.True(metal.IndexOf("if (!WorkspaceModules.MetalAvailable) return;", StringComparison.Ordinal) <
                        metal.IndexOf(launch, StringComparison.Ordinal));
        }
        // These are active independent services, not deferred PTO/metal/passports.
        foreach (var service in new[] { "new LettersWindow(", "new PeopleWindow(", "new OrdersWindow(" })
            Assert.Contains(service, objectTools);
    }
}
