namespace GmcSmeta.Core.Tests;

public sealed class RemainingDialogKeyboardSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("MaterialsMarkupDialog.cs", "_factor.Focus()", "IsCancel = true")]
    [InlineData("CatalogPickerWindow.cs", "_filter.Focus()", "cancel.IsCancel = true")]
    [InlineData("EstimateView.SystemCopy.cs", "_name.Focus()", "IsCancel = true")]
    [InlineData("ProcurementShopOrderPreview.cs", "_number.Focus()", "allowDefault: false")]
    public void ExplicitActionAndInputFocus(string file, string focus, string cancel)
    {
        var code = Source(file);
        Assert.DoesNotContain("IsDefault = true", code);
        Assert.Contains("TabIndex", code);
        Assert.Contains(focus, code);
        Assert.Contains(cancel, code);
    }

    [Theory]
    [InlineData("CompareDialog", "ComboA.Focus()")]
    [InlineData("StagesDialog", "CloseButton.Focus()")]
    public void ReadWindowsHaveKeyboardNavigation(string name, string focus)
    {
        var xaml = Source(name + ".xaml");
        Assert.Contains("TabIndex=\"0\"", xaml);
        Assert.Contains("IsCancel=\"True\"", xaml);
        Assert.Contains(focus, Source(name + ".xaml.cs"));
    }

    [Fact]
    public void StageLoadDoesNotStealKeyboardFocus()
    {
        Assert.Contains("SearchBox.IsEnabled && !IsKeyboardFocusWithin && IsActive", Source("StagesDialog.xaml.cs"));
    }
}
