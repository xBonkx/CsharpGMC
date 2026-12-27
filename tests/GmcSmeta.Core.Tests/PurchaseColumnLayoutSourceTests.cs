namespace GmcSmeta.Core.Tests;

public sealed class PurchaseColumnLayoutSourceTests
{
    [Fact]
    public void PurchaseToggleSharesColumnsLayoutGateAndRestoresOnlyCheckboxOnRefusal()
    {
        var source = AppResourceSource.ReadSource("EstimateView.xaml.cs");
        var handler = source.Split("private void PurchaseToggle_Changed(", StringSplitOptions.None)[1]
            .Split("private void Columns_Click(", StringSplitOptions.None)[0];
        var ready = handler.IndexOf("_applyingPurchaseVisibility || !_uiSettingsReady) return;", StringComparison.Ordinal);
        var guarded = handler.IndexOf("if (_detached || !TableColumnMenu.CanChange(EstimateGrid))", StringComparison.Ordinal);
        var visibility = handler.IndexOf("PurchaseColumn.Visibility = PurchaseToggle.IsChecked == true", StringComparison.Ordinal);
        var choice = handler.IndexOf("_uiSettings.ChoosePurchaseVisibility(PurchaseToggle.IsChecked == true);", StringComparison.Ordinal);
        var save = handler.IndexOf("SaveEstimateUiSettings();", StringComparison.Ordinal);
        Assert.True(ready >= 0 && guarded > ready && visibility > guarded && choice > visibility && save > choice);
        var refused = handler[guarded..visibility];
        Assert.Contains("_applyingPurchaseVisibility = true;", refused);
        Assert.Contains("try { PurchaseToggle.IsChecked = PurchaseColumn.Visibility == Visibility.Visible; }", refused);
        Assert.Contains("finally { _applyingPurchaseVisibility = false; }", refused);
        Assert.Contains("return;", refused);
        Assert.DoesNotMatch(@"PurchaseColumn\.Visibility\s*=(?!=)", refused);
        Assert.DoesNotContain("ChoosePurchaseVisibility", refused);
        Assert.DoesNotContain("SaveEstimateUiSettings", refused);
        Assert.DoesNotContain("CommitEdit", handler);
        Assert.DoesNotContain("CancelEdit", handler);

        var columns = source.Split("private void ShowEstimateColumns(", StringSplitOptions.None)[1];
        Assert.Contains("if (_detached || !TableColumnMenu.CanChange(EstimateGrid)) return;", columns);
        var policy = AppResourceSource.ReadSource("TableColumnMenu.cs");
        Assert.Contains("grid.IsEnabled && !GridEditInteraction.HasLayoutBlockingEdit(grid)", policy);
    }
}
