using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridSearchSectionDisclosure<MaterialsRow> _materialsSearchDisclosure = new();

    private bool MaterialsCanChangeDisclosure()
    {
        if (_detached || _materialsLoading || _materialsBusy ||
            _materialsViewProjection.IsPending || MaterialsGrid is not { } grid)
            return false;
        if (HasGridEdit(grid))
        {
            SetStatus("Завершите редактирование ячейки перед изменением вида.", true);
            return false;
        }
        return true;
    }

    private void MaterialsSetNestedExpanded(bool expand)
    {
        if (!MaterialsCanChangeDisclosure()) return;
        _materialsSearchDisclosure.ExpandSearchSections();
        _materialsVisibleRows.SetNestedExpanded(expand);
        MaterialsRefreshExplicitFilter();
    }

    internal void MaterialsToggleChildren_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MaterialsRow row } ||
            !row.HasChildren || !MaterialsCanChangeDisclosure() ||
            MaterialsGrid?.Items.Contains(row) != true) return;
        _materialsSearchDisclosure.UpdateQuery(MaterialsSearch.Text);
        if (!row.IsSystemHeader || !_materialsSearchDisclosure.TryToggleSearch(row))
            row.IsExpanded = !row.IsExpanded;
        MaterialsRefreshExplicitFilter();
        e.Handled = true;
    }
}
