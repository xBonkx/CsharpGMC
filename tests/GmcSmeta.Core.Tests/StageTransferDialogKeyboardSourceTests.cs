namespace GmcSmeta.Core.Tests;

public sealed class StageTransferDialogKeyboardSourceTests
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
    [InlineData("StageLinksDialog", "LinksGrid", "LinksGrid.Focus()")]
    [InlineData("StageMoneyDialog", "SmrBox", "CancelButton.Focus()")]
    [InlineData("StageSystemsMoneyDialog", "SystemsGrid", "SystemsGrid.Focus()")]
    [InlineData("RateTransferDialog", "SourceCombo", "SourceSearch.Focus()")]
    [InlineData("ReplaceDialog", "TakeName", "TakeName.Focus()")]
    public void DialogHasExplicitTabOrderAndSafeInitialFocus(string name, string first, string focus)
    {
        var xaml = Source(name + ".xaml");
        var code = Source(name + ".xaml.cs");
        Assert.Contains("x:Name=\"" + first + "\" TabIndex=\"0\"", xaml);
        Assert.Contains("IsCancel=\"True\"", xaml);
        Assert.DoesNotContain("IsDefault=\"True\"", xaml);
        Assert.Contains(focus, code);
    }

    [Fact]
    public void StageSystemsRejectFailedGridCommitBeforeReadingAmounts()
    {
        var code = Source("StageSystemsMoneyDialog.xaml.cs");
        var guard = code.IndexOf("if (!GridEditInteraction.TryCommitEditor(SystemsGrid)", StringComparison.Ordinal);
        var read = code.IndexOf("var values = new Dictionary", StringComparison.Ordinal);
        Assert.True(guard >= 0 && read > guard);
        Assert.Contains("!GridEditInteraction.TryCommitEditor(SystemsGrid)", code);
    }
}
