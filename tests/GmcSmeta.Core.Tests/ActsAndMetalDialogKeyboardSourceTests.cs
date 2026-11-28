namespace GmcSmeta.Core.Tests;

public sealed class ActsAndMetalDialogKeyboardSourceTests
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
    [InlineData("ActDiscountDialog.cs", "_mode.Focus()", "IsCancel=true")]
    [InlineData("ActSectionAmountsDialog.cs", "_grid.Focus()", "IsCancel=true")]
    [InlineData("KsActPropertiesDialog.cs", "num.Focus()", "IsCancel = true")]
    [InlineData("KsCloseSectionsDialog.cs", "first.Focus()", "IsCancel = true")]
    [InlineData("MetalDialogs.cs", "first.Focus()", "IsCancel = true")]
    public void WriteCapableDialogsHaveNoImplicitDefaultAndFocusInput(string file, string focus, string cancel)
    {
        var code = Source(file);
        Assert.DoesNotContain("IsDefault=true", code);
        Assert.DoesNotContain("IsDefault = true", code);
        Assert.Contains(focus, code);
        Assert.Contains(cancel, code);
        Assert.Contains("TabIndex", code);
    }

    [Fact]
    public void OpeningMetalPreviewEscCancelsAndStartsOnGrid()
    {
        var code = Source("MetalDialogs.cs");
        Assert.Contains("Content = \"Закрыть\", IsCancel = true", code);
        Assert.Contains("Loaded += (_, _) => grid.Focus();", code);
        Assert.Contains("approve.Click += (_, _) => DialogResult = true;", code);
    }
}
