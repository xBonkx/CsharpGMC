namespace GmcSmeta.Core.Tests;

public sealed class ScopedDialogKeyboardSourceTests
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
    public void PromptDelegatesEnterAndEscapeToDialogButtons()
    {
        var source = Source("PromptDialog.cs");
        Assert.Contains("bool allowDefault = true", source);
        Assert.Contains("IsDefault = allowDefault, TabIndex = 1", source);
        Assert.Contains("IsCancel = true, TabIndex = 2", source);
        Assert.Contains("TabIndex = 0", source);
        Assert.Contains("Box.Focus(); Box.SelectAll();", source);
        Assert.DoesNotContain("Box.KeyDown", source);
    }

    [Theory]
    [InlineData("MaterialsMarkupDialog.cs", "apply.Click += (_, _) => Apply();", "TabIndex = 7")]
    [InlineData("EstimateView.CostSummary.cs", "ok.Click += (_, _) => Apply();", "TabIndex = 2")]
    public void BulkFinancialPromptRequiresExplicitConfirmation(string file, string action, string cancelIndex)
    {
        var source = Source(file);
        if (file == "EstimateView.CostSummary.cs")
            source = source.Split("public sealed class SummaryMarkupDialog : Window")[1];
        Assert.Contains(action, source);
        Assert.Contains("IsCancel = true, " + cancelIndex, source);
        Assert.DoesNotContain("IsDefault = true", source);
    }

    [Fact]
    public void SectionMoveRequiresExplicitSelectionAndConfirmation()
    {
        var source = Source("SectionPickerDialog.cs");
        Assert.Contains("SelectedIndex = -1, TabIndex = 0", source);
        Assert.Contains("IsEnabled = false, TabIndex = 1", source);
        Assert.Contains("ok.IsEnabled = SelectedSectionId is not null", source);
        Assert.Contains("if (SelectedSectionId is not null) DialogResult = true", source);
        Assert.Contains("IsCancel = true, TabIndex = 2", source);
        Assert.DoesNotContain("IsDefault = true", source);
        Assert.Contains("Loaded += (_, _) => { if (_sections.IsEnabled) _sections.Focus(); else create?.Focus(); }", source);
    }
}
