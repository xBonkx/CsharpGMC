using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private long _markAnchorId;

    private void SetMarked(Ks2RowVm row, bool marked)
    {
        marked &= row.CanMark;
        if (marked) _markedIds.Add(row.Id);
        else _markedIds.Remove(row.Id);
        row.Marked = marked;
    }

    private bool IsCurrentMarkRow(Ks2RowVm row) => CanUseTree &&
        _visibleRows.TryGetValue(row.Id, out var current) && ReferenceEquals(row, current);

    private bool TryMarkFromMouse(Ks2RowVm row, MouseButtonEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var shift = (modifiers & ModifierKeys.Shift) != 0;
        var control = (modifiers & ModifierKeys.Control) != 0;
        if ((!shift && !control) || !IsCurrentMarkRow(row)) return false;
        e.Handled = true;
        if (shift) MarkRange(row, additive: control);
        else ToggleMarked(row);
        return true;
    }

    private void TreeMark_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || (Keyboard.Modifiers & ModifierKeys.Control) == 0 ||
            ActsTree.SelectedItem is not Ks2RowVm row || !IsCurrentMarkRow(row)) return;
        e.Handled = true;
        ToggleMarked(row);
    }

    private void ToggleMarked(Ks2RowVm row)
    {
        if (!row.CanMark) return;
        _updatingSelection = true;
        try
        {
            SetMarked(row, !_markedIds.Contains(row.Id));
            _markAnchorId = row.Id;
        }
        finally { _updatingSelection = false; }
        UpdateSelectedButtons();
    }

    private void MarkRange(Ks2RowVm target, bool additive)
    {
        // Only expanded groups participate; signed acts can never be marked.
        var rows = ActsTree.Items.OfType<Ks3GroupVm>()
            .Where(g => ActsTree.ItemContainerGenerator.ContainerFromItem(g) is TreeViewItem { IsExpanded: true })
            .SelectMany(g => g.Acts).ToList();
        var last = rows.FindIndex(r => r.Id == target.Id);
        if (last < 0) return;
        var first = rows.FindIndex(r => r.Id == (_markAnchorId != 0 ? _markAnchorId : _selectedActId));
        if (first < 0) first = last;
        _markAnchorId = rows[first].Id;
        _updatingSelection = true;
        try
        {
            if (!additive)
                foreach (var row in _visibleRows.Values) SetMarked(row, false);
            for (var i = Math.Min(first, last); i <= Math.Max(first, last); i++)
                if (rows[i].CanMark) SetMarked(rows[i], true);
        }
        finally { _updatingSelection = false; }
        UpdateSelectedButtons();
    }

    private void AppendMarkedMergeCommand(ContextMenu menu, Func<bool> stillCurrent, Func<bool>? cardCurrent = null)
    {
        if (_scope?.LegalAgreementId is null) return;
        var ids = MarkedActs().Select(r => r.Id).ToHashSet();
        if (ids.Count < 2) return;
        var item = new MenuItem { Header = $"Объединить отмеченные КС-2 ({ids.Count})…" };
        item.Click += (_, _) =>
        {
            if (stillCurrent() && MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids))
                _ = MergeMarkedAsync(cardCurrent);
        };
        menu.Items.Add(item);
    }
}
