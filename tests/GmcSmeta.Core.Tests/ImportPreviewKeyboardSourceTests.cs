namespace GmcSmeta.Core.Tests;

public sealed class ImportPreviewKeyboardSourceTests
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
    [InlineData("ExcelExistingUpdatePreviewWindow.cs", "_contracts.Focus()", "IsCancel = true")]
    [InlineData("ExcelImportPreviewWindow.cs", "_objects.Focus()", "IsCancel = true")]
    [InlineData("PeopleImportPreviewWindow.cs", "_fio.Focus()", "IsCancel = true")]
    [InlineData("PtoCertificatesWindow.cs", "types.Focus()", "IsCancel=true")]
    public void PreviewHasOrderedNavigationAndSafeCancel(string file, string focus, string cancel)
    {
        var code = Source(file);
        Assert.Contains("TabIndex", code);
        Assert.Contains(focus, code);
        Assert.Contains(cancel, code);
        Assert.DoesNotContain("IsDefault = true", code);
        Assert.DoesNotContain("IsDefault=true", code);
    }

    [Fact]
    public void ComponentMappingStartsWithTheFirstUnresolvedSelectorBeforeExplicitActions()
    {
        var code=Source("ExcelExistingUpdatePreviewWindow.cs");
        var review=code[code.IndexOf("private static IReadOnlyList<ExcelExistingUpdatePlan.ScopedFamilyMatch>? ReviewFamilyMembers(",StringComparison.Ordinal)..
            code.IndexOf("private void ShowMappingDialog(",StringComparison.Ordinal)];
        Assert.Contains("SelectedIndex=-1",review);
        Assert.Contains("IsEnabled=false",review);
        Assert.Contains("IsCancel=true",review);
        Assert.Contains("selector.SelectionChanged+=(_,_)=>accept.IsEnabled=Pairs() is not null",review);
        Assert.Contains("Control initial=selectors.Count>0 ? selectors[0].Selector : cancel;",review);
        var keyboard=review.IndexOf("ModalFormKeyboard.Configure(dialog,initial,cancel,",StringComparison.Ordinal);
        var show=review.IndexOf("dialog.ShowDialog()==true",StringComparison.Ordinal);
        Assert.True(keyboard>=0 && keyboard<show);
        Assert.Contains("selectors.Select(row=>(Control)row.Selector).Append(accept).Append(cancel).ToArray()",review[keyboard..show]);
        Assert.Contains("accept.Click+=(_,_)=>{if(Pairs() is not null)dialog.DialogResult=true;}",review);
        Assert.DoesNotContain("IsDefault=true",review);
        Assert.DoesNotContain("IsDefault = true",review);
    }

    [Fact]
    public void ExplicitMappingStartsUnselectedAndDisablesConfirm()
    {
        var code = Source("ExcelExistingUpdatePreviewWindow.cs");
        Assert.Contains("TabIndex = 1, IsEnabled = false", code);
        Assert.Contains("choices.SelectedIndex = -1;", code);
        Assert.Contains("accept.IsEnabled = !mapping && choices.SelectedItem is MappingChoice", code);
        Assert.Contains("dialog.Loaded += (_, _) => choices.Focus();", code);
        Assert.Contains("accept.IsEnabled = choices.SelectedItem is MappingChoice;", code);
    }
}
