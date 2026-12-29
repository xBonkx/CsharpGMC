namespace GmcSmeta.Core.Tests;

public sealed class MainAndAddMenuParitySourceTests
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
    public void MainMenuRetainsLocalHelpAndSeparatesPilotCommands()
    {
        var code = Source("MainWindow.Navigation.cs");
        Assert.Contains("new[] { LettersMenuItem, MetalWarehouseMenuItem, MetalRegisterMenuItem }", code);
        Assert.Contains("if (writes && !SqlWritesEnabled) return;", code);
        Assert.DoesNotContain("OpenWorkspaceHelp", code);
        Assert.Contains("Резервные копии SQL Server", code);
        Assert.Contains("Сведения о подключении SQL Server", code);
        Assert.Contains("top.Items.Add(settings);", code);
    }

    [Fact]
    public void FontScaleMenuUsesCapturedOwnerAndRepresentsNonPresetPreference()
    {
        var code = Source("MainWindow.Navigation.cs");
        Assert.Contains("SelectFontScale(fontMenu, option, scale)", code);
        Assert.Contains("!fontMenu.Items.OfType<MenuItem>().Any(option => option.IsChecked)", code);
        Assert.Contains("Текущий масштаб", code);
        Assert.Contains("IsEnabled = false,", code);
        Assert.Contains("!fontMenu.Items.Contains(selected)", code);
        Assert.Contains("fontMenu.Items.Remove(option)", code);
        Assert.Contains("option.IsChecked = ReferenceEquals(option, selected)", code);
        Assert.Contains("_uiSettings.FontScale = scale;", code);
    }

    [Fact]
    public void MainMenuPopupHasExplicitOwnerAndPtoModeKeepsLocalVisibility()
    {
        var xaml = Source("MainWindow.xaml");
        Assert.Contains("PlacementTarget=\"{Binding RelativeSource={RelativeSource TemplatedParent}}\"", xaml);
        Assert.Contains("IsOpen=\"{TemplateBinding IsSubmenuOpen}\"", xaml);
        var pto = Source("MainWindow.Pto.cs");
        Assert.Contains("PtoModeToggle.IsChecked=enabled", pto);
        Assert.Contains("PtoModeVisibility=PtoMenuItem.Visibility=", pto);
        Assert.Contains("!PtoUserSettings.Enabled", pto);
    }

    [Fact]
    public void AddMenuUsesPythonGroupsAndCapturedSelectionForEveryCommand()
    {
        var code = Source("EstimateView.xaml.cs");
        var start = code.IndexOf("private void AddOptions_Click", StringComparison.Ordinal);
        var end = code.IndexOf("private void EstimateSearch_TextChanged", start, StringComparison.Ordinal);
        var menu = code[start..end];
        Assert.True(menu.IndexOf("Group(\"Строки\")", StringComparison.Ordinal) <
            menu.IndexOf("Group(\"Системы\")", StringComparison.Ordinal));
        Assert.True(menu.IndexOf("Group(\"Системы\")", StringComparison.Ordinal) <
            menu.IndexOf("Group(\"Готовые позиции\")", StringComparison.Ordinal));
        Assert.Contains("SequenceEqual(selected, ReferenceEqualityComparer.Instance)", menu);
        Assert.Contains("if (!item.IsEnabled || !Ready())", menu);
        Assert.Contains("nonce is null || scopedGuard is null ? Current() :", menu);
        Assert.Contains("CanEditEstimateHeader(_contractId, _objectId)", menu);
        Assert.Contains("glyph: \"Copy\"", menu);
        Assert.Contains("glyph: \"Download\"", menu);
        Assert.Contains("Загрузить строки из файла Excel…", menu);
        Assert.Contains("M4 6h16M4 12h9M4 18h9 M18 14v6M15 17h6", Source("Theme/ToolbarIcons.xaml"));
    }
    [Fact]
    public void AddMenuOffersStructuredExcelOnlyThroughTheSameScopedAdmissionAsItsHandler()
    {
        var menu = Source("EstimateView.xaml.cs").Split("private void AddOptions_Click", StringSplitOptions.None)[1]
            .Split("private void EstimateSearch_TextChanged", StringSplitOptions.None)[0];
        var option = menu.Split("Add(\"Загрузить строки из файла Excel…\", ImportFile_Click,", StringSplitOptions.None)[1]
            .Split(");", StringSplitOptions.None)[0];
        Assert.Contains("scopedGuard: () => CanRequestScopedExcelAppend(snapshot)", option);
        var import = Source("EstimateView.Import.cs");
        Assert.Contains("if(!CanRequestScopedExcelAppend(snapshot))",import);
        Assert.Contains("if(!CanStartScopedExcelAppend(snapshot))return;",import);
        Assert.Contains("if (!RouteIdentityCurrent() || !CanStartScopedExcelAppend(snapshot))", import);
        Assert.Contains("ImportStructuredExcelFile(picker.FileName, revision, null, RouteIdentityCurrent)", import);
    }

    [Fact]
    public void AddMenuOffersClipboardPasteThroughNativeOwnerAndExactCell()
    {
        var menu = Source("EstimateView.xaml.cs").Split("private void AddOptions_Click", StringSplitOptions.None)[1]
            .Split("private void EstimateSearch_TextChanged", StringSplitOptions.None)[0];
        Assert.Contains("scopedGuard: ScopedPasteMenuReady", menu);
        Assert.Contains("PasteRowsAsync(clipboardPreview, ScopedPasteMenuOwnerCurrent)", menu);
        Assert.Contains("PasteRows_Click(menuSender, args)", menu); // retain legacy path
        Assert.Contains("EstimateGrid.CurrentCell.Equals(pasteCell)", menu);
        Assert.Contains("ReferenceEquals(row, EstimateGrid.CurrentItem)", menu);
        Assert.Contains("ReferenceEquals(pasteCell.Column, EstimateGrid.CurrentColumn)", menu);
        Assert.Contains("ReferenceEquals(pasteCursor, _scopedCursor)", menu);
        Assert.Contains("clipboardPreview.MatchesSequence(ClipboardMenuMetadata.Sequence)", menu);
        Assert.Contains("SequenceEqual(selected, ReferenceEqualityComparer.Instance)", menu);
        var clipboard = Source("EstimateView.Clipboard.cs");
        Assert.Contains("FirstClipboardShortcutReady()", clipboard);
        Assert.Contains("CanStartScopedClipboardRoot(anchor)", clipboard);
        Assert.Contains("CanPasteScopedNumber(anchor, Field(cell.Column))", clipboard);
        Assert.Contains("CanStartScopedExcelTablePaste(anchor)", clipboard);
        var paste = clipboard.Split("private async Task PasteRowsAsync(", StringSplitOptions.None)[1]
            .Split("if (!isInternal) ClipboardIsOurs = false;", StringSplitOptions.None)[0];
        Assert.Contains("Func<bool>? menuOwnerCurrent = null", paste);
        Assert.Contains("_scopedReadNonce != clipboardOwner || menuOwnerCurrent?.Invoke() == false", paste);
        Assert.Contains("out var snapshotRead) || menuOwnerCurrent?.Invoke() == false", paste);
    }
}
