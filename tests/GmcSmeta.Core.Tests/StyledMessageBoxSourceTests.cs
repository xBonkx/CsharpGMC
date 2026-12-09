namespace GmcSmeta.Core.Tests;

public sealed class StyledMessageBoxSourceTests
{
    private static string Source(string name)
    {
        var path = Path.Combine("src", "GmcSmeta.App", name);
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void ApplicationPromptsUseThemeAndKeepAllResultVariants()
    {
        var source = Source("StyledMessageBox.cs");
        Assert.Contains("global using MessageBox = GmcSmeta.App.StyledMessageBox;", source);
        Assert.Contains("DynamicFormLayout.Apply(dialog)", source);
        Assert.Contains("PythonToolbarButton", source);
        Assert.Contains("PythonToolbarPrimary", source);
        Assert.Contains("MessageBoxButton.OKCancel", source);
        Assert.Contains("MessageBoxButton.YesNoCancel", source);
        Assert.Contains("choices.Contains(defaultResult)", source);
        var safeDefault = source.IndexOf("if (defaultResult == MessageBoxResult.None", StringComparison.Ordinal);
        var fallback = source.IndexOf("return System.Windows.MessageBox.Show", StringComparison.Ordinal);
        Assert.True(safeDefault >= 0 && fallback > safeDefault);
        var defaults = source[safeDefault..fallback];
        Assert.Contains("MessageBoxButton.YesNo => MessageBoxResult.No", defaults);
        Assert.Contains("MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel", defaults);
        Assert.Contains("MessageBoxButton.YesNo => MessageBoxResult.No", source);
        Assert.Contains("e.Key == Key.Escape", source);
        Assert.Contains("result = cancelChoice", source);
        Assert.Contains("app.Dispatcher.CheckAccess()", source);
        Assert.Contains("System.Windows.MessageBox.Show", source);
    }

    [Fact]
    public void ActDeletionUsesDestructivePromptBeforeTheOriginalSnapshotGuardAndWrite()
    {
        var source = Source("ActsEditorView.xaml.cs");
        var start = source.IndexOf("private async void DeleteAct_Click", StringComparison.Ordinal);
        var prompt = source.IndexOf("StyledMessageBox.ConfirmDelete(Window.GetWindow(this)", start, StringComparison.Ordinal);
        var guard = source.IndexOf("RequireCurrentActCommand(target)", prompt, StringComparison.Ordinal);
        var write = source.IndexOf("SqlServerActs.Delete(", guard, StringComparison.Ordinal);
        Assert.True(start >= 0 && prompt > start && guard > prompt && write > guard);
        var dialog = Source("StyledMessageBox.cs");
        Assert.Contains("MessageBoxResult.No, MessageBoxOptions.None, true", dialog);
        Assert.Contains("destructive ? \"Удалить\" : \"Да\"", dialog);
        Assert.Contains("destructive ? \"Отмена\" : \"Нет\"", dialog);
        Assert.Contains("DangerButton", dialog);

        // Dissolving a KS-3 is not deletion, but it changes stored membership.
        var groups = Source("AllContractActsWindow.xaml.cs");
        var dissolve = groups.IndexOf("private async void DissolveSelectedGroup(", StringComparison.Ordinal);
        Assert.True(dissolve >= 0);
        var promptStart = groups.IndexOf("MessageBox.Show(", dissolve, StringComparison.Ordinal);
        var groupWrite = groups.IndexOf("SqlServerKsExplicitGroups.Dissolve(", promptStart, StringComparison.Ordinal);
        Assert.True(promptStart > dissolve && groupWrite > promptStart);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes", groups[promptStart..groupWrite]);
        Assert.Contains("!ReferenceEquals(scope, _scope)", groups[promptStart..groupWrite]);
    }
}
