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
        DisplayedMaterialsIndex.SetNestedExpanded(expand);
        MaterialsRefreshExplicitFilter();
    }

    internal void MaterialsToggleChildren_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: {} item } || MaterialsGrid?.Items.Contains(item)!=true ||
            (item is SupplierDisplayRow wrapped && ActiveSupplierMaterialDisplay is not null ? wrapped.Display:item as MaterialsRow)
                is not {HasChildren:true} row || !MaterialsCanChangeDisclosure())return;
        _materialsSearchDisclosure.UpdateQuery(MaterialsSearch.Text);
        if (!row.IsSystemHeader || !_materialsSearchDisclosure.TryToggleSearch(row))
            row.IsExpanded = !row.IsExpanded;
        MaterialsRefreshExplicitFilter();
        e.Handled = true;
    }
}
