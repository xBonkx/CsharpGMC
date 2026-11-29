namespace GmcSmeta.Core.Tests;

public sealed class SpecUpdateConfirmationSourceTests
{
    [Fact]
    public void SpecificationPreviewRequiresExplicitApplyAndSupportsEscape()
    {
        const string relative = "src/GmcSmeta.App/EstimateView.SpecUpdate.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("Content = \"Отмена\", IsCancel = true", source);
        Assert.Contains("cancel.Click += (_, _) => DialogResult = false;", source);
        Assert.Contains("Content = \"Применить выбранное\", MinWidth = 175", source);
        Assert.Contains("IsDefault = false, IsEnabled = _changes.Count > 0", source);
        Assert.Contains("if (SelectedKeys.Count == 0)", source);
        Assert.Contains("dialog.ShowDialog() != true || !CanChangeHeader(snapshot, revision, false)", source);
    }
}
