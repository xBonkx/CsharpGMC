using System.Windows;
using GmcSmeta.Core;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // At most a viewport, never a partial Materials projection or editable row.
    internal sealed record MaterialsOpeningRow(string Number, string Name, string Unit, string Quantity,
        string Sale, string Purchase, bool Header);
    private int? _materialsOpeningViewportVersion;
    private (int Version, Action Show)? _prewarmedMaterialsOpening;

    private void OfferMaterialsOpeningViewport(int version, IReadOnlyList<MaterialsOpeningRow> rows, Func<bool> current, bool prewarm)
    {
        if (!current()) return;
        // The first click may arrive after the formatter produced its prefix, but before SQL finishes.
        if (prewarm && _visibleEstimateMode == "estimate")
            _prewarmedMaterialsOpening = (version, () => ShowMaterialsOpeningViewport(version, rows, current));
        else ShowMaterialsOpeningViewport(version, rows, current);
    }

    private void ShowPrewarmedMaterialsOpening()
    {
        if (_visibleEstimateMode != "materials" || _prewarmedMaterialsOpening is not { } pending) return;
        _prewarmedMaterialsOpening = null;
        if (pending.Version == _materialsLoadVersion) pending.Show();
    }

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
        if (_prewarmedMaterialsOpening?.Version == version) _prewarmedMaterialsOpening = null;
        if (_materialsOpeningViewportVersion != version) return;
        _materialsOpeningViewportVersion = null;
        if (MaterialsView is not { } view) return;
        view.MaterialsOpeningLayer.Visibility = Visibility.Collapsed;
        view.MaterialsOpeningRows.ItemsSource = null;
    }
}
