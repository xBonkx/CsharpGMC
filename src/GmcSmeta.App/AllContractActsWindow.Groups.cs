using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private Point _dragStart;
    private long _dragActId;
    private TreeViewItem? _clickNode;
    private bool _ignoreMouseSelection;
    private const string DragFormat = "GmcSmeta.Ks2.Tree";

    private void CloseGroupReport()
    {
        ReportInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private static TreeViewItem? TreeItemAt(object? source)
    {
        for (var node = source as DependencyObject; node is not null;)
        {
            if (node is TreeViewItem item) return item;
            node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private void TreeDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(ActsTree);
        _ignoreMouseSelection = IsMarkInput(e.OriginalSource);
        _clickNode = _ignoreMouseSelection ? null : TreeItemAt(e.OriginalSource);
        if (_clickNode?.DataContext is Ks2RowVm markRow && TryMarkFromMouse(markRow, e))
        {
            _ignoreMouseSelection = true;
            _clickNode = null;
            _dragActId = 0;
            return;
        }
        if (_clickNode?.DataContext is Ks2RowVm anchorRow) _markAnchorId = anchorRow.Id;
        _dragActId = CanUseTree && _scope?.LegalAgreementId is not null &&
            _clickNode?.DataContext is Ks2RowVm row && !row.Info.Signed ? row.Id : 0;
    }

    private void TreeDragMove(object sender, MouseEventArgs e)
    {
        if (_dragActId == 0 || _loading || e.LeftButton != MouseButtonState.Pressed)
        {
            _dragActId = 0;
            return;
        }
        var now = e.GetPosition(ActsTree);
        if (Math.Abs(now.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(now.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var id = _dragActId;
        _dragActId = 0;
        _clickNode = null;
        try { DragDrop.DoDragDrop(ActsTree, new DataObject(DragFormat, id), DragDropEffects.Move); }
        finally { QueueTreeSelection(); }
    }

    private void TreeClickUp(object sender, MouseButtonEventArgs e)
    {
        var node = _clickNode;
        _ignoreMouseSelection = false;
        _clickNode = null;
        _dragActId = 0;
        if (node is not null && ReferenceEquals(node, TreeItemAt(e.OriginalSource)) &&
            !IsMarkInput(e.OriginalSource) && node.DataContext is { } data)
            NavigateTreeNode(data);
    }

    private string? TargetKey(object? source) => TreeItemAt(source)?.DataContext switch
    {
        Ks3GroupVm group => group.Info.Key,
        Ks2RowVm row => KsWorkspaceProjection.GroupKey(row.Info),
        _ => null
    };

    private bool CanTransfer(long id, string to)
    {
        if (!CanUseTree || _scope?.LegalAgreementId is null) return false;
        var act = _acts.SingleOrDefault(a => a.Id == id);
        if (act is null || act.Signed) return false;
        var from = KsWorkspaceProjection.GroupKey(act);
        var source = _groups.SingleOrDefault(g => g.Key == from);
        var target = _groups.SingleOrDefault(g => g.Key == to);
        return from != to && source is not null && target is not null &&
            source.Acts.All(a => !a.Signed) && target.Acts.All(a => !a.Signed) && target.Date.Date >= act.Date.Date;
    }

    private void TreeDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DragFormat) && e.Data.GetData(DragFormat) is long id &&
            TargetKey(e.OriginalSource) is string key && CanTransfer(id, key)
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void TreeDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.Data.GetDataPresent(DragFormat) || e.Data.GetData(DragFormat) is not long id ||
            TargetKey(e.OriginalSource) is not string key || !CanTransfer(id, key)) return;
        await TransferAsync(id, key);
    }

    private async Task TransferAsync(long id, string to)
    {
        if (!CanTransfer(id, to)) return;
        var act = _acts.Single(a => a.Id == id);
        await ReassignAsync(KsWorkspaceProjection.GroupKey(act), to, new[] { id }, false);
    }

    private async Task ReassignAsync(string from, string to, long[] ids, bool rename, DateTime? date = null)
    {
        if (!CanUseTree || _scope is not { LegalAgreementId: not null, Revision: { } revision } scope ||
            string.IsNullOrWhiteSpace(revision)) return;
        try
        {
            _ = scope.ExplicitGroups.Reassign(scope, from, to, ids, rename, date);
            if (!TryBeginGroupMutation()) return;
            OverviewStatus.Text = "Сохраняю состав КС-3…";
            var result = await Task.Run(() => SqlServerKsExplicitGroups.Reassign(
                _connectionString, _contractId, ids, from, to, rename, revision, date));
            if (!result.Saved) throw new InvalidOperationException(result.Error);
            _markedIds.ExceptWith(ids);
            RememberGroupMutationResult(scope, to, ids);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(Window.GetWindow(this),
                "Изменение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_mutating) await FinishGroupMutationAsync();
        }
    }

    private void TreeContextMenu(object sender, MouseButtonEventArgs e)
    {
        if (!CanUseTree || TreeItemAt(e.OriginalSource) is not { } item) return;
        if (item.DataContext is Ks2RowVm row)
        {
            e.Handled = true;
            ShowActActionsMenu(row, item);
            return;
        }
        if (item.DataContext is not Ks3GroupVm vm) return;
        var group = _groups.SingleOrDefault(g => g.Key == vm.Info.Key);
        if (group is null) return;
        e.Handled = true;
        ShowGroupActionsMenu(group, item, includeNavigationAndExport: true);
    }

    private void ShowGroupActionsMenu(KsWorkspaceProjection.Ks3Group group, FrameworkElement anchor,
        bool includeNavigationAndExport)
    {
        if (!CanUseTree || _scope is not { } scope || string.IsNullOrWhiteSpace(scope.Revision) ||
            !_groups.Any(g => ReferenceEquals(g, group))) return;
        var key = group.Key;
        bool StillCurrent() => anchor.IsLoaded && anchor.IsVisible && CanUseTree && ReferenceEquals(scope, _scope) &&
            _groups.Any(g => ReferenceEquals(g, group));
        var editable = scope.LegalAgreementId is not null && group.Acts.All(a => !a.Signed);
        var menu = new ContextMenu { PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string title, bool enabled, Action action)
        {
            var entry = new MenuItem { Header = title, IsEnabled = enabled };
            entry.Click += (_, _) => { if (StillCurrent()) action(); };
            menu.Items.Add(entry);
        }
        if (includeNavigationAndExport) Add("Открыть КС-3", true, () => OpenGroupKs3(key));
        Add("Изменить номер и дату КС-3…", editable, () => EditGroupNumber(group));
        Add("Скорректировать начальные стоимости…", _scope?.LegalAgreementId is not null,
            () => EditInitialCosts());
        var add = new MenuItem { Header = "Добавить существующую КС-2", IsEnabled = editable };
        foreach (var act in _acts.Where(a => CanTransfer(a.Id, key)))
        {
            var id = act.Id;
            var entry = new MenuItem { Header = $"КС-2 № {act.Number} · {act.SourceName}" };
            entry.Click += async (_, _) => { if (StillCurrent()) await TransferAsync(id, key); };
            add.Items.Add(entry);
        }
        if (add.Items.Count == 0) add.IsEnabled = false;
        menu.Items.Add(add);
        AppendMarkedMergeCommand(menu, StillCurrent);
        AddMarkedTransferCommands(menu, group, StillCurrent);
        var edit = new MenuItem { Header = "Перенести КС-2 из этой КС-3", IsEnabled = editable };
        foreach (var act in group.Acts)
        {
            var id = act.Id;
            var entry = new MenuItem { Header = $"КС-2 № {act.Number} · {act.SourceName}" };
            foreach (var target in _groups.Where(g => CanTransfer(id, g.Key)))
            {
                var to = target.Key;
                var destination = new MenuItem { Header = "КС-3 № " + to };
                destination.Click += async (_, _) => { if (StillCurrent()) await TransferAsync(id, to); };
                entry.Items.Add(destination);
            }
            var separate = new MenuItem { Header = "Исключить в отдельную КС-3…" };
            separate.Click += (_, _) => { if (StillCurrent()) EditGroupNumber(group, id); };
            entry.Items.Add(separate);
            edit.Items.Add(entry);
        }
        menu.Items.Add(edit);
        Add("Разъединить КС-3", editable && group.Acts.All(a => a.ExplicitKs3Group == key),
            () => { if (_groups.Any(g => g.Key == key)) { SetSelectedAct(group.Acts[0]); DissolveSelectedGroup(group); } });
        if (includeNavigationAndExport)
        {
            menu.Items.Add(new Separator());
            Add("Сохранить комплект в Excel…", true, () => OpenGroupKs3(key, "excel"));
            Add("Сохранить комплект в PDF…", true, () => OpenGroupKs3(key, "pdf"));
        }
        menu.IsOpen = true;
    }

    private void AddMarkedTransferCommands(ContextMenu menu, KsWorkspaceProjection.Ks3Group group,
        Func<bool> stillCurrent)
    {
        var marked = MarkedActs();
        if (marked.Length < 2) return;
        var ids = marked.Select(r => r.Id).ToArray();
        var origins = marked.Select(r => KsWorkspaceProjection.GroupKey(r.Info)).Distinct().ToArray();
        if (origins.Length != 1)
        {
            menu.Items.Add(new MenuItem { Header = "Пакетный перенос: отметьте КС-2 из одной исходной КС-3",
                IsEnabled = false });
            return;
        }
        var from = origins[0];
        bool CanMove(string to) => stillCurrent() && MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids) &&
            ids.All(id => CanTransfer(id, to));
        async Task Move(string to)
        {
            if (!CanMove(to)) return;
            if (MessageBox.Show(Window.GetWindow(this),
                    $"Перенести {ids.Length} отмеченных КС-2 из КС-3 № {from} в КС-3 № {to}? Номера КС-2 сохранятся.",
                    "Пакетный перенос КС-2", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes || !CanMove(to)) return;
            // Reassign already accepts multiple IDs from the same origin and
            // validates the complete destination atomically. Never loop writes.
            await ReassignAsync(from, to, ids, false);
        }

        if (from != group.Key)
        {
            var addMarked = new MenuItem { Header = $"Добавить отмеченные КС-2 ({ids.Length})",
                IsEnabled = CanMove(group.Key) };
            addMarked.Click += async (_, _) => await Move(group.Key);
            menu.Items.Add(addMarked);
            return;
        }

        var moveMarked = new MenuItem { Header = $"Перенести отмеченные КС-2 ({ids.Length})" };
        foreach (var target in _groups.Where(g => g.Key != from && ids.All(id => CanTransfer(id, g.Key))))
        {
            var to = target.Key;
            var destination = new MenuItem { Header = "КС-3 № " + to };
            destination.Click += async (_, _) => await Move(to);
            moveMarked.Items.Add(destination);
        }
        moveMarked.IsEnabled = moveMarked.Items.Count > 0;
        menu.Items.Add(moveMarked);
    }

    private async void EditGroupNumber(KsWorkspaceProjection.Ks3Group group, long? separateId = null)
    {
        if (!CanUseTree || _scope is not { } scope || group.Acts.Any(a => a.Signed)) return;
        var act = separateId is long id ? group.Acts.SingleOrDefault(a => a.Id == id) : null;
        if (separateId is not null && act is null) return;
        var input = new TextBox { Text = act is null ? group.Key : KsWorkspaceProjection.GroupKey(act.Number),
            Margin = new Thickness(0, 8, 0, 12) };
        var datePicker = new DatePicker { SelectedDate = act?.Date ?? group.Date, Margin = new Thickness(0, 8, 0, 12) };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Номер КС-3 (номера КС-2 не изменятся)" });
        panel.Children.Add(input);
        panel.Children.Add(new TextBlock { Text = "Дата КС-3" });
        panel.Children.Add(datePicker);
        var ok = new Button { Content = "Сохранить", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(ok);
        var dialog = new Window { Title = act is null ? "Изменить номер и дату КС-3" : "Исключить в отдельную КС-3", Width = 410, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel };
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope)) return;
        var number = input.Text.Trim();
        if (datePicker.SelectedDate is not DateTime date) return;
        if (act is null && number == group.Key && date.Date == group.Date.Date) return;
        if (act is not null && _groups.Any(g => string.Equals(g.Key, number, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(Window.GetWindow(this), "Для отдельной КС-3 укажите свободный номер.",
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        await ReassignAsync(group.Key, number,
            act is null ? group.Acts.Select(a => a.Id).ToArray() : new[] { act.Id },
            act is null, date.Date);
    }
}
