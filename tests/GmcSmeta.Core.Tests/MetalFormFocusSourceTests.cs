namespace GmcSmeta.Core.Tests;

public sealed class MetalFormFocusSourceTests
{
    private static string Form()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MetalDialogs.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "MetalDialogs.cs"));
        return source[..source.IndexOf("internal sealed class MetalOperationDialog", StringComparison.Ordinal)];
    }

    [Fact]
    public void MetalFormFocusTriesEligibleFieldsInTabOrderAndFallsBackToCancel()
    {
        var source = Form();
        Assert.Contains("c.IsEnabled && c.Focusable && c.IsVisible && c.IsTabStop", source);
        Assert.Contains(".OrderBy(c => c.TabIndex)", source);
        Assert.Contains("if (first.Focus()) return;", source);
        Assert.Contains("cancel.Focus();", source);
    }

    [Fact]
    public void MetalFormCancelPrecedesExplicitWriteAction()
    {
        var source = Form();
        Assert.Contains("IsDefault = false, TabIndex = _nextRow + 1", source);
        Assert.Contains("IsCancel = true, IsDefault = false, MinWidth = 100, TabIndex = _nextRow", source);
        Assert.DoesNotContain("IsDefault = true", source);
    }
}
