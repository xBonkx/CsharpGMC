namespace GmcSmeta.Core.Tests;

public sealed class SpecUpdateConfirmationSourceTests
{
    [Fact]
    public void SpecificationPreviewRequiresExplicitApplyAndSupportsEscape()
    {
        const string relative = "src/GmcSmeta.App/ExcelExistingUpdatePreviewWindow.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("Content = \"Отмена\", IsCancel = true", source);
        Assert.Contains("cancel.Click += (_, _) => { DialogResult = false; };", source);
        Assert.Contains("Content = \"Применить выбранные изменения\"", source);
        Assert.DoesNotContain("IsDefault = true", source);
        Assert.Contains("_confirm.Click += Confirm;", source);
        Assert.Contains("var selected = plan.Selected();", source);
        Assert.Contains("if (selected.Any(x => !x.SafeToApply))", source);
        Assert.Contains("MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No", source);
        Assert.Contains("if (confirmed == MessageBoxResult.Yes) DialogResult = true;", source);
        var plan = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/ExcelExistingUpdatePlan.cs"));
        Assert.Contains("if (selected.Length == 0) throw new InvalidOperationException", plan);
        var entry = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.SpecificationUpdate.cs"));
        Assert.Contains("preview.ShowDialog() != true || preview.Plan is not { } plan", entry);
        Assert.Contains("!PreviewCurrent() || plan.ContractId != _contractId || plan.Revision != revision", entry);
    }
}
