using System.Windows;

namespace GmcSmeta.App;

public partial class CostSummaryPane
{
    private void ClearCostMaterialSearch_Click(object sender, RoutedEventArgs e)
    {
        MaterialSearch.Clear();
        MaterialSearch.Focus();
    }
}
