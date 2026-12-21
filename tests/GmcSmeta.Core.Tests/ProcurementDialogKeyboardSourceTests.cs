namespace GmcSmeta.Core.Tests;

public sealed class ProcurementDialogKeyboardSourceTests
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
    public void SharedChromePreservesOptInDefaultAndEscape()
    {
        var code = Source("ProcurementDialogChrome.cs");
        Assert.Contains("primary.IsDefault = allowDefault;", code);
        Assert.Contains("cancel.IsCancel = true;", code);
        Assert.Contains("bool allowDefault = true", code);
    }

    [Theory]
    [InlineData("ProcurementExtraDialog.cs", "_name", 4, 5, "save")]
    [InlineData("ProcurementMovementDialog.cs", "_document", 5, 6, "save")]
    [InlineData("ProcurementOrderDialog.cs", "_source", 10, 11, "save")]
    [InlineData("ProcurementRequestDialog.cs", "_supplier", 9, 10, "_make")]
    public void WriteDialogsRequireExplicitActionAndFocusAnInput(
        string file, string initial, int actionIndex, int cancelIndex, string action)
    {
        var code = Source(file);
        Assert.Contains("allowDefault: false", code);
        Assert.Contains(initial + ".Focus()", code);
        Assert.Contains(action + ".TabIndex = " + actionIndex + ";", code);
        Assert.Contains("cancel.TabIndex = " + cancelIndex + ";", code);
        Assert.DoesNotContain("IsDefault = true", code);
    }
}
