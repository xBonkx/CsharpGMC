using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    // WPF owns the group containers. The actual rows, IDs, selection and write
    // owner stay in the original canonical ItemsSource; no header is a KsRowVm.
    internal sealed class ActSameGroupHeader : INotifyPropertyChanged
    {
        private readonly Dictionary<KsRowVm, (decimal Now, decimal Left, decimal Amount)> _members = new();
        private decimal _now, _left, _amount;
        internal (string Name, string Unit)? Key { get; }
        public string Caption { get; }
        public string Totals => $"В акте: {Qty(_now)}   ·   Остаток: {Qty(_left)}   ·   {Money.Format(_amount)} ₽";
        public event PropertyChangedEventHandler? PropertyChanged;
        internal ActSameGroupHeader((string Name, string Unit)? key, string caption, IEnumerable<KsRowVm>? members = null)
        {
            Key = key;
            Caption = caption;
            if (key is not null && members is not null)
                foreach (var member in members)
                {
                    var value=member.GroupQuantity;
                    _members.Add(member,value);
                    _now+=value.Now;
                    _left+=value.Left;
                    _amount+=value.Amount;
                }
        }
        internal void Refresh(KsRowVm row)
        {
            if (!_members.TryGetValue(row, out var before)) return;
            var after = row.GroupQuantity;
            if (before == after) return;
            _members[row] = after;
            _now += after.Now - before.Now;
            _left += after.Left - before.Left;
            _amount += after.Amount - before.Amount;
            PropertyChanged?.Invoke(this, new(nameof(Totals)));
        }
    }

    internal static Dictionary<KsRowVm, ActSameGroupHeader>? BuildActSameGroups(
        IReadOnlyList<KsRowVm> rows, SqlServerActs.ActSheetData sheet, Predicate<object>? filter)
    {
        var native = new Dictionary<long, SqlServerActs.ActSheetRow>();
        foreach (var position in sheet.Positions)
            if (!native.TryAdd(position.PositionId, position)) return null;
        var seen = new HashSet<long>();
        var visible = rows.Where(row => !row.IsSection && (filter is null || filter(row))).ToArray();
        foreach (var row in visible)
            if (!seen.Add(row.PositionId) || !native.TryGetValue(row.PositionId, out var position) ||
                position.SystemId != row.SystemId || position.Unit != row.Unit || position.OutOfKp != row.OutOfKp)
                return null;

        var result = new Dictionary<KsRowVm, ActSameGroupHeader>();
        foreach (var group in CostViewGroups.InFirstSeenOrder(visible.Where(row => !row.OutOfKp), row =>
            MaterialsMerge.IdentityKey(native[row.PositionId].Name, native[row.PositionId].Unit)))
        {
            var first = native[group.Members[0].PositionId];
            var header = new ActSameGroupHeader(group.Members.Count > 1 ? group.Key : null,
                first.Name + " · " + first.Unit, group.Members);
            foreach (var member in group.Members) result.Add(member, header);
        }
        // Extras are not estimate positions and have their own native act semantics.
        foreach (var row in visible.Where(row => row.OutOfKp))
            result.Add(row, new ActSameGroupHeader(null, row.Name));
        return result;
    }

    private sealed class ActSameGroupDescription(Dictionary<KsRowVm, ActSameGroupHeader> groups) : GroupDescription
    {
        internal bool Contains(KsRowVm row) => groups.ContainsKey(row);
        internal IEnumerable<KsRowVm> GroupedRows => groups.Where(p=>p.Value.Key is not null).Select(p=>p.Key);
        internal void Refresh(KsRowVm row) => groups.GetValueOrDefault(row)?.Refresh(row);
        internal (string Name, string Unit)? Key(KsRowVm row) => groups.GetValueOrDefault(row)?.Key;
        public override object GroupNameFromItem(object item, int level, CultureInfo culture) =>
            item is KsRowVm row && groups.TryGetValue(row, out var header) ? header : item;
    }

    private bool _actSameGroupEnabled, _changingActSameGroup, _pruningActSameSelection;
    private ViewportKey? _actSameGroupOwner;
    private ActSameGroupDescription? _actSameGroups;
    private GridGroupExpansion<(string Name, string Unit)> _actSameExpansion = new();

    private void SamePositions_Changed(object sender, RoutedEventArgs e)
    {
        if (_changingActSameGroup || ActGrid is null || SamePositionsToggle is null) return;
        if (!ActSearchActive() || ActSearchBlocked() || GridEditInteraction.HasLayoutBlockingEdit(ActGrid))
        {
            SetActSameToggle(_actSameGroupEnabled);
            return;
        }
        _actSameGroupEnabled = SamePositionsToggle.IsChecked == true;
        PreserveQuantityViewport(() => FilterRows(ActSearchActive));
    }

    private void SetActSameToggle(bool enabled)
    {
        _changingActSameGroup = true;
        try { SamePositionsToggle.IsChecked = enabled; }
        finally { _changingActSameGroup = false; }
    }

    // Keep the existing filter on actual rows first, and group only those
    // admitted rows. Never feed headers or guessed members to native commands.
    private bool ApplyActSameGroupView(ICollectionView view, Func<bool>? isCurrent)
    {
        if (!_actSameGroupEnabled && view.GroupDescriptions?.Any(group => group is ActSameGroupDescription) != true) return false;
        if (view.GroupDescriptions is not { } descriptions || !view.CanGroup) return false;
        var owner = new ViewportKey(_connectionString, _contractId, _actId);
        if (_actSameGroupOwner != owner)
        {
            _actSameGroupOwner = owner;
            _actSameExpansion = new();
        }
        var filter = CaptureActFilter().Active ? BuildActRowFilter() : null;
        var plan = _actSameGroupEnabled && _rows is not null && _sheet is not null
            ? BuildActSameGroups(_rows, _sheet, filter) : null;
        if (isCurrent?.Invoke() == false) return true;
        if (plan is null && _actSameGroupEnabled)
        {
            _actSameGroupEnabled = false;
            SetActSameToggle(false);
        }
        if (isCurrent?.Invoke() == false) return true;
        var description = _actSameGroups = plan is null ? null : new(plan);
        using (view.DeferRefresh())
        {
            descriptions.Clear();
            if (description is not null) descriptions.Add(description);
            view.Filter = description is not null ? item => item is KsRowVm row && description.Contains(row) : filter;
        }
        return true;
    }

    private bool RefreshActSameGroupAfterQuantity()
    {
        if (!_actSameGroupEnabled || _rows is null) return false;
        var filter = CaptureActFilter().Active ? BuildActRowFilter() : null;
        // A confirmed quantity can change which physical members pass the
        // existing filters. Avoid resetting the grouped grid for other edits.
        var groups = _actSameGroups;
        if (groups is null || _rows.Any(row =>
            (!row.IsSection && (filter is null || filter(row))) != groups.Contains(row)))
            PreserveQuantityViewport(() => FilterRows());
        return true;
    }

    private void RestoreActSameGroup(ToggleButton toggle)
    {
        if (toggle.DataContext is CollectionViewGroup { Name: ActSameGroupHeader { Key: { } key } })
            _actSameExpansion.Restore(key, expanded => toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, expanded));
        else toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }

    private void ActSameGroupDisclosure_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton toggle) RestoreActSameGroup(toggle);
    }

    private void ActSameGroupDisclosure_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is ToggleButton toggle) RestoreActSameGroup(toggle);
    }

    private void ActSameGroupDisclosure_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle ||
            toggle.DataContext is not CollectionViewGroup { Name: ActSameGroupHeader { Key: { } key } } group) return;
        if (!_actSameGroupEnabled || !ActSearchActive() || ActSearchBlocked() ||
            GridEditInteraction.HasLayoutBlockingEdit(ActGrid) || _actSameGroups is not { } groups ||
            !group.Items.OfType<KsRowVm>().All(row => groups.Key(row) == key))
        {
            RestoreActSameGroup(toggle);
            return;
        }
        _actSameExpansion.Record(key, toggle.IsChecked == true);
        PruneActSameGroupSelection();
    }

    private bool ActSameGroupRowCollapsed(KsRowVm row) =>
        _actSameGroupEnabled && _actSameGroups?.Key(row) is { } key && !_actSameExpansion.IsExpanded(key);

    private IEnumerable<KsRowVm> ActSelectedRows() =>
        GridSelectionScope.Rows(ActGrid).OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row));

    private bool CurrentActSameGroups => _actSameGroupEnabled && _actSameGroupOwner==new ViewportKey(_connectionString,_contractId,_actId) &&
        ReferenceEquals(ActGrid.ItemsSource,_rows);
    private IEnumerable<KsRowVm> ActSameGroupPreviewRows() => CurrentActSameGroups && _actSameGroups is {} groups ? groups.GroupedRows : [];
    private bool IsActSameGrouped(KsRowVm row)=>CurrentActSameGroups && _actSameGroups?.Key(row) is not null;
    private void RefreshActSameGroupQuantity(KsRowVm row)
    {
        if(CurrentActSameGroups)_actSameGroups?.Refresh(row);
    }

    private void PruneActSameGroupSelection()
    {
        if (!_actSameGroupEnabled || _pruningActSameSelection || !ActSearchActive() ||
            GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) return;
        var source = _rows;
        var groups = _actSameGroups;
        bool Hidden(DataGridCellInfo cell) => cell.Item is KsRowVm row && ActSameGroupRowCollapsed(row);
        var selected = ActGrid.SelectedCells.ToArray();
        var current = ActGrid.CurrentCell;
        if (!Hidden(current) && !selected.Any(Hidden)) return;
        _pruningActSameSelection = true;
        try
        {
            bool Current() => ReferenceEquals(_rows, source) && ReferenceEquals(ActGrid.ItemsSource, source) &&
                ReferenceEquals(groups, _actSameGroups) && _actSameGroupEnabled;
            if (Hidden(current)) ActGrid.CurrentCell = default;
            if (Current())
                GridSelectionScope.TryReplaceResolvedCellsAndCurrent(ActGrid, selected.Where(cell => !Hidden(cell)), null, Current);
        }
        finally { _pruningActSameSelection = false; }
    }
}
