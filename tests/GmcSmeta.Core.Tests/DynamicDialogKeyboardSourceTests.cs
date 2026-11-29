namespace GmcSmeta.Core.Tests;

public sealed class DynamicDialogKeyboardSourceTests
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
    public void PasteConfirmationDefaultsToNoAction()
    {
        var code = Source("EstimateView.Sections.cs");
        Assert.Contains("IsDefault = !confirmation, IsCancel = !confirmation", code);
        Assert.Contains("window.Loaded += (_, _) => cancel.Focus();", code);
    }

    [Theory]
    [InlineData("EstimateView.Import.Structured.cs", "_items[0].Check.Focus()", "accept.TabIndex = _items.Count")]
    [InlineData("EstimateView.CostSummary.cs", "_percent.SelectAll()", "TabIndex = 1")]
    [InlineData("PeopleWindow.xaml.cs", "boxes[0].SelectAll()", "TabIndex = boxes.Count")]
    public void EditingDialogsRequireExplicitAction(string file, string focus, string tabs)
    {
        var code = Source(file);
        Assert.DoesNotContain("IsDefault = true", code);
        Assert.Contains(focus, code);
        Assert.Contains(tabs, code);
        Assert.Contains("IsCancel = true", code);
    }

    [Fact]
    public void ExcelAppendRetainsExplicitNoDefaultConfirmation()
    {
        var code = Source("EstimateView.Import.Structured.cs");
        Assert.Contains("MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No", code);
        Assert.DoesNotContain("DialogResult = true;\n            Close();", code);
    }
}
