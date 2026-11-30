using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private Ks2RowVm[] MarkedActs() => _visibleRows.Values
        .Where(r => r.CanMark && _markedIds.Contains(r.Id)).ToArray();

    private void Mark_Changed(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _closed || _updatingSelection ||
            sender is not CheckBox { DataContext: Ks2RowVm row } check ||
            !_visibleRows.TryGetValue(row.Id, out var current) || !ReferenceEquals(row, current))
            return;
        row.Marked = check.IsChecked == true && row.CanMark;
        if (row.Marked) _markedIds.Add(row.Id);
        else _markedIds.Remove(row.Id);
        UpdateSelectedButtons();
    }

    private static bool IsMarkInput(object? source)
    {
        for (var node = source as DependencyObject; node is not null;)
        {
            if (node is System.Windows.Controls.Primitives.ToggleButton) return true;
            if (node is TreeViewItem) return false;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    internal void SyncEditorSelection(long actId)
    {
        if (_closed || (!_groupSelected && _selectedActId == actId)) return;
        _groupSelected = false;
        _selectedActId = actId;
        _selectedGroupKey = _rowViews.TryGetValue(actId, out var row)
            ? GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(row.Info) : "";
        QueueTreeSelection();
    }

    internal void SyncGroupSelection(string key)
    {
        if (_closed || (_groupSelected && _selectedGroupKey == key)) return;
        SetSelectedGroup(key);
        QueueTreeSelection();
    }

    private void CaptureExpansion()
    {
        foreach (var item in ActsTree.Items.OfType<Ks3GroupVm>())
            if (ActsTree.ItemContainerGenerator.ContainerFromItem(item) is TreeViewItem node)
                _expansion[item.Info.Key] = node.IsExpanded;
    }

    private void QueueTreeSelection(bool restoreExpansion = false)
    {
        var version = ++_selectionVersion;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_closed || version != _selectionVersion) return;
            _updatingSelection = true;
            try
            {
                TreeViewItem? target = null;
                TreeViewItem? previous = null;
                foreach (var group in ActsTree.Items.OfType<Ks3GroupVm>())
                {
                    if (ActsTree.ItemContainerGenerator.ContainerFromItem(group) is not TreeViewItem parent)
                        continue;
                    if (restoreExpansion && _expansion.TryGetValue(group.Info.Key, out var expanded))
                        parent.IsExpanded = expanded;
                    if (parent.IsSelected) previous = parent;
                    foreach (var child in group.Acts)
                        if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem node && node.IsSelected)
                            previous = node;
                    if (_groupSelected && group.Info.Key == _selectedGroupKey)
                        target = parent;
                    else if (!_groupSelected && group.Acts.FirstOrDefault(a => a.Id == _selectedActId) is { } act)
                    {
                        parent.IsExpanded = true;
                        parent.UpdateLayout();
                        target = parent.ItemContainerGenerator.ContainerFromItem(act) as TreeViewItem;
                    }
                }
                if (target is not null) target.IsSelected = true;
                else if (previous is not null) previous.IsSelected = false;
            }
            finally { _updatingSelection = false; }
        }), DispatcherPriority.Loaded);
    }
}
