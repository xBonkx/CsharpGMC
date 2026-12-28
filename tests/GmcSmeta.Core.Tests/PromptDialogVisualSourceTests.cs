namespace GmcSmeta.Core.Tests;

public sealed class PromptDialogVisualSourceTests
{
    [Fact]
    public void SharedPromptUsesStandardChromeAndPreservesInputContract()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/PromptDialog.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, relative));
        // 80b12b10: отзывчивый размер окна; 0eaff098: перенос подписи в общем стиле UiSecondaryText.
        Assert.Contains("ResizeMode = ResizeMode.CanResize", code);
        Assert.Contains("SizeToContent = SizeToContent.Height", code);
        Assert.Contains("DynamicFormLayout.Secondary(label,", code);
        Assert.Contains("TextWrapping\" Value=\"Wrap\"", File.ReadAllText(
            Path.Combine(root.FullName, "src/GmcSmeta.App/Theme/TypographyMetrics.xaml")));
        Assert.Contains("PythonToolbarButton", code);
        Assert.Contains("PythonToolbarPrimary", code);
        Assert.Contains("UiH2Size", code);
        Assert.Contains("AutomationProperties.SetName(Box, label)", code);
        Assert.Contains("Box.Text.Trim()", code);
        Assert.Contains("Box.Focus(); Box.SelectAll();", code);
        // 20954bde: для опасных массовых операций кнопка ОК не является default —
        // признак «кнопка ОК» сохраняется через allowDefault.
        Assert.Contains("IsDefault = allowDefault", code);
        Assert.Contains("int affectedRows, bool multiline = false",code);
        Assert.Contains("allowDefault: affectedRows == 1",code);
        Assert.Contains("if (!multiline) return;",code);
        Assert.Contains("Box.AcceptsReturn = true",code);
        Assert.Contains("Box.TextWrapping = TextWrapping.Wrap",code);
        Assert.Contains("Box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto",code);
        Assert.Contains("IsCancel = true", code);
        Assert.DoesNotContain("string.IsNullOrWhiteSpace", code);
    }
}
