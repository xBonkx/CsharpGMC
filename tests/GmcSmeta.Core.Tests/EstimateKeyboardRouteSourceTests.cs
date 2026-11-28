namespace GmcSmeta.Core.Tests;

public sealed class EstimateKeyboardRouteSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void AltInsertUsesNormalizedSystemKey()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("var key = e.Key == Key.System ? e.SystemKey : e.Key;", source);
        Assert.Contains("if (inTable && key == Key.Insert)", source);
        Assert.Contains("AddSubsection_Click(sender, e);", source);
    }

    [Fact]
    public void SectionKeyboardCommandsUseExistingGuardedRoutes()
    {
        var source = Source("EstimateView.Undo.cs");
        Assert.Contains("RenameSection_Click(sender, e);", source);
        Assert.Contains("DeleteSection_Click(sender, e);", source);
        Assert.Contains("ReferenceEquals(EstimateGrid.CurrentItem, selectedSection)", source);
        Assert.Contains("if (e.IsRepeat) return;", source);
        Assert.Contains("!CommandSelectionCurrent(selection) || selection.Any(row => row.IsSystem)", source);
        Assert.Contains("TextBoxBase or PasswordBox or ComboBox", source);
    }

    [Fact]
    public void SharedKeyboardMenuNeverFallsBackToStaleSelectedItem()
    {
        var source = Source("ContextMenuTarget.cs");
        Assert.Contains("grid.IsEnabled && grid.IsKeyboardFocusWithin", source);
        Assert.Contains("ReferenceEquals(cell.Item, grid.CurrentItem)", source);
        Assert.Contains("grid.Items.Contains(cell.Item) && grid.SelectedItems.Contains(cell.Item)", source);
        Assert.Contains("grid.Columns.Contains(cell.Column) ? cell : default", source);
        Assert.Contains("grid.SelectedItems.Contains(current) ? current : null", source);
        Assert.DoesNotContain("grid.SelectedItem as T", source);
    }

    [Fact]
    public void RepeatMutationShortcutsAreConsumedBeforeDispatch()
    {
        var source = Source("EstimateView.Undo.cs");
        var guard = source.IndexOf("if (e.IsRepeat && IsOneShotEstimateShortcut", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        Assert.True(guard < source.IndexOf("GridEditInteraction.TryPasteInEditingCell", StringComparison.Ordinal));
        Assert.Contains("ModifierKeys.Control => key is Key.V or Key.D or Key.K or Key.M or Key.Oem4 or Key.Oem6", source);
        Assert.Contains("ModifierKeys.Control | ModifierKeys.Alt => key == Key.Insert", source);
        Assert.Contains("ModifierKeys.Alt => key is Key.Up or Key.Down", source);
        Assert.Contains("if (!inTable) return false;", source);
    }

    [Fact]
    public void KeyboardMenuRejectsStaleCellAndLeavesEditorMenuAlone()
    {
        var source = Source("EstimateView.TemporaryView.cs");
        Assert.Contains("Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox", source);
        Assert.Contains("!EstimateGrid.IsKeyboardFocusWithin", source);
        Assert.Contains("!EstimateGrid.SelectedItems.Contains(targetCell.Item)", source);
        Assert.Contains("!ReferenceEquals(EstimateGrid.CurrentItem, targetCell.Item)", source);
    }
}
