using System.Windows;
using GmcSmeta.Core;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // At most a viewport, never a partial Materials projection or editable row.
    private const int MaterialsOpeningRowLimit = 64;
    private const int MaterialsOpeningMinimumPositions = 512;
    private sealed record MaterialsOpeningRow(string Number, string Name, string Unit, string Quantity,
        string Sale, string Purchase, bool Header);
    private int? _materialsOpeningViewportVersion;

    private void ShowMaterialsOpeningViewport(int version, IReadOnlyList<MaterialsOpeningRow> rows, Func<bool> current)
    {
        if (!current() || !_materialsLoading || _visibleEstimateMode != "materials" || !MaterialsPanel.IsVisible ||
            _materialsData is not null || _materialsBuilt.Count != 0 || MaterialsGrid?.ItemsSource is not null ||
            MaterialsView is not { } view || !string.IsNullOrWhiteSpace(MaterialsSearch.Text) ||
            MaterialsNoCostToggle.IsChecked == true || MaterialsNoPriceToggle.IsChecked == true ||
            MaterialsSystemFilter.SelectedItem is MatSystemOption { Id: not null })
            return;

        _materialsOpeningViewportVersion = version;
        view.MaterialsOpeningRows.ItemsSource = rows;
        if (_materialsOpeningViewportVersion != version || !current())
        {
            HideMaterialsOpeningViewport(version);
            return;
        }
        view.MaterialsOpeningLayer.Visibility = Visibility.Visible;
        StartupTrace.Mark("embedded_materials_opening_viewport_bound");
    }

    private void HideMaterialsOpeningViewport(int version)
    {
        if (_materialsOpeningViewportVersion != version) return;
        _materialsOpeningViewportVersion = null;
        if (MaterialsView is not { } view) return;
        view.MaterialsOpeningLayer.Visibility = Visibility.Collapsed;
        view.MaterialsOpeningRows.ItemsSource = null;
    }
}
