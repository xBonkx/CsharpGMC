using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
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
    private EstimateInsertionAdorner? _treeDragMarker;
    private const string DragFormat = "GmcSmeta.Ks2.Tree";
    private string? _acceptedDropTarget;
    private (long TargetId, bool Before)? _acceptedReorder;
    private KsTreeDragFeedback? _treeDragFeedback;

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
        _dragActId = CanUseTree && _clickNode?.DataContext is Ks2RowVm row ? row.Id : 0;
    }

    private async void TreeDragMove(object sender, MouseEventArgs e)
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
        if (_scope?.LegalAgreementId is null || _acts.SingleOrDefault(a => a.Id == id) is not { Signed: false })
        {
            OverviewStatus.Text = _scope?.LegalAgreementId is null
                ? "Для переноса нужен юридический договор."
                : "КС-2 подписана. Сначала снимите статус подписания.";
            QueueTreeSelection();
            return;
        }
        var payload = CaptureTreeDrag(id);
        if (payload is null)
        {
            QueueTreeSelection();
            return;
        }
        _acceptedDropTarget = null;
        _acceptedReorder = null;
        _treeDragFeedback = KsTreeDragFeedback.Start(ActsTree, FindActTreeItem(id));
        DragDropEffects outcome;
        _treeDragInProgress = true;
        try
        {
            _scopedOverviewPollCancellation?.Cancel();
            outcome = DragDrop.DoDragDrop(ActsTree, new DataObject(DragFormat, payload), DragDropEffects.Move);
        }
        finally
        {
            _treeDragInProgress = false;
            ClearTreeDragMarker();
            _treeDragFeedback?.Dispose();
            _treeDragFeedback = null;
            QueueTreeSelection();
        }
        var target = _acceptedDropTarget;
        var reorder = _acceptedReorder;
        _acceptedDropTarget = null;
        _acceptedReorder = null;
        if (outcome == DragDropEffects.Move && reorder is { } order)
        {
            await ReorderActAsync(payload, order.TargetId, order.Before);
            return;
        }
        // The native drag loop must be finished before opening a modal dialog
        // or starting a mutation that disables/rebuilds the tree.
        if (outcome != DragDropEffects.Move || target is null || !CanDropTreePayload(payload, target)) return;
        if (payload.Ids.Length == 1) await TransferAsync(payload.Ids[0], target);
        else await ConfirmMarkedTransferAsync(payload.From, target, payload.Ids, () => CanDropTreePayload(payload, target));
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

    private bool CanTransfer(long id, string to) => TransferBlockReason(id, to) is null;

    private static bool HasGroupDeductions(SqlServerKsContractScope.Scope scope, string key) =>
        scope.ExplicitGroups.Groups.Any(g => g.Number == key && g.Deductions is { IsEmpty: false });

    private enum GroupTransferState { Ready, Signed, Withheld }

    private static GroupTransferState TransferState(KsWorkspaceProjection.Ks3Group group, Func<string,bool> withheld) =>
        group.Acts.Any(a => a.Signed) ? GroupTransferState.Signed :
        withheld(group.Key) ? GroupTransferState.Withheld : GroupTransferState.Ready;

    private string? TransferBlockReason(long id, string to)
    {
        if (!CanUseTree) return "Дождитесь сохранения или обновите список КС.";
        if (_scope is not { LegalAgreementId:not null } scope || !HasGroupWriteSnapshot(scope))
            return "Для переноса нужен действующий юридический договор и доступ к записи.";
        var act = _acts.SingleOrDefault(a => a.Id == id);
        if (act is null) return "КС-2 больше не найдена. Обновите список.";
        var from = KsWorkspaceProjection.GroupKey(act);
        var source = _groups.SingleOrDefault(g => g.Key == from);
        var target = _groups.SingleOrDefault(g => g.Key == to);
        if (from == to) return "КС-2 уже находится в этой КС-3.";
        if (source is null || target is null) return "Группа КС-3 изменилась. Обновите список.";
        bool Withheld(string key) => HasGroupDeductions(scope, key);
        var sourceState = TransferState(source, Withheld);
        if (act.Signed || sourceState == GroupTransferState.Signed)
            return $"В КС-3 № {from} есть подписанные КС-2. Сначала снимите статус подписания.";
        var targetState = TransferState(target, Withheld);
        if (targetState == GroupTransferState.Signed)
            return $"В КС-3 № {to} есть подписанные КС-2. Сначала снимите статус подписания.";
        if (sourceState == GroupTransferState.Withheld || targetState == GroupTransferState.Withheld)
            return "Сначала обнулите удержания затронутых КС-3.";
        return null;
    }

    private DateTime? RequiredTransferDate(string to, IReadOnlyCollection<long> ids)
    {
        var target = _groups.Single(g => g.Key == to);
        var latest = _acts.Where(a => ids.Contains(a.Id)).Max(a => a.Date.Date);
        return latest > target.Date.Date ? latest : null;
    }

    private string TransferDateNotice(string to, DateTime date) =>
        $"Дата КС-3 № {to}: {_groups.Single(g => g.Key == to).Date:dd.MM.yyyy} → {date:dd.MM.yyyy}. " +
        "Дата справки должна быть не раньше включённых КС-2. Даты и номера самих КС-2 не изменятся.";

    // WPF drag events may originate from an inner visual rather than a row.
    private TreeViewItem? DragTargetAt(DragEventArgs e) =>
        TreeItemAt(ActsTree.InputHitTest(e.GetPosition(ActsTree)));

    private static string? DragTargetKey(TreeViewItem? item) => item?.DataContext switch
    {
        Ks3GroupVm group => group.Info.Key,
        Ks2RowVm row => KsWorkspaceProjection.GroupKey(row.Info),
        _ => null
    };

    private TreeViewItem? FindActTreeItem(long id)
    {
        foreach (var group in ActsTree.Items)
        {
            if (ActsTree.ItemContainerGenerator.ContainerFromItem(group) is not TreeViewItem parent) continue;
            foreach (var child in parent.Items)
                if (child is Ks2RowVm row && row.Id == id)
                    return parent.ItemContainerGenerator.ContainerFromItem(child) as TreeViewItem;
        }
        return null;
    }

    // Cross-group drops change membership; snap them to the receiving header.
    // Same-group drops use the actual child row and an insertion edge.
    internal static TreeViewItem GroupDragTarget(TreeViewItem item) =>
        item.DataContext is Ks2RowVm && ItemsControl.ItemsControlFromItemContainer(item) is TreeViewItem parent
            ? parent : item;

    private static FrameworkElement? TreeDragHeader(TreeViewItem item) =>
        item.Template?.FindName("HeaderBorder", item) as FrameworkElement;

    private void MarkTreeDragTarget(FrameworkElement header, bool before = false) =>
        (_treeDragMarker ??= EstimateInsertionAdorner.Attach(ActsTree))?.ShowHeader(header, before);

    private long[]? GetReorder(TreeTransferPayload payload, long targetId, bool before)
    {
        if (!ReferenceEquals(payload.Owner, this) || !ReferenceEquals(payload.Scope, _scope) ||
            !CanUseTree || payload.Marked || payload.Ids.Length != 1 ||
            !_visibleRows.TryGetValue(payload.Ids[0], out var source) || !source.CanMark ||
            !_visibleRows.TryGetValue(targetId, out var target) || !target.CanMark ||
            KsWorkspaceProjection.GroupKey(source.Info) != payload.From ||
            KsWorkspaceProjection.GroupKey(target.Info) != payload.From)
            return null;
        var group = _groups.SingleOrDefault(g => g.Key == payload.From);
        if (group is null || group.Acts.Any(a => !_visibleRows.ContainsKey(a.Id))) return null;
        return KsWorkspaceProjection.ReorderWithinGroup(group, payload.Ids[0], targetId, before);
    }

    private static bool IsBeforeTarget(TreeViewItem item, DragEventArgs e) =>
        TreeDragHeader(item) is { } header &&
        e.GetPosition(header).Y < header.ActualHeight / 2;

    private async Task ReorderActAsync(TreeTransferPayload payload, long targetId, bool before)
    {
        if (GetReorder(payload, targetId, before) is not { } ids ||
            _scope is not { LegalAgreementId: not null } scope ||
            !HasGroupWriteSnapshot(scope)) return;
        if (!TryBeginGroupMutation())
        {
            OverviewStatus.Text = "Завершите редактирование или дождитесь сохранения.";
            return;
        }
        Action? restore=null;
        try
        {
            OverviewStatus.Text = "Сохраняю порядок КС-2…";
            await RunGroupWriteAsync(scope,()=>SqlServerKsExplicitGroups.SaveActOrder(
                _connectionString,_contractId,payload.From,ids,scope.Revision!,scope),
                basis=>SqlKsGroupCommand.CreateOwnedSchema32(_scopedNonce!,basis,
                    SqlServerKsExplicitGroups.GroupOperation.Order,payload.From,ids,Guid.NewGuid(),_groupSession),
                command=>restore=ShowPreparedActOrder(payload.From,command));
            RememberGroupMutationResult(scope, payload.From, ids);
        }
        catch (Exception ex)
        {
            restore?.Invoke();
            if (!_closed) MessageBox.Show(Window.GetWindow(this),
                "Изменение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "Порядок КС-2", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try { if (_mutating) await FinishGroupMutationAsync(); }
            finally { restore?.Invoke(); }
        }
    }

    // Sort only the current visual collection, never the authoritative group members or print order.
    private Action? ShowPreparedActOrder(string key,SqlKsGroupCommand command)
    {
        if(!_mutating || _closed || command.PreparedOrder is not {Count:>1} order ||
            !ReferenceEquals(ActsTree.ItemsSource,_treeRows.Groups) ||
            _treeRows.Groups.FirstOrDefault(g=>g.Info.Key==key) is not { } group || group.Acts.Count!=order.Count ||
            CollectionViewSource.GetDefaultView(group.Acts) is not ListCollectionView view || !view.CanSort ||
            view.CustomSort is not null || view.SortDescriptions.Count!=0 || view.Filter is not null ||
            view.GroupDescriptions.Count!=0 || view.Count!=order.Count) return null;
        var ranks=order.Select((a,i)=>(a.Id,Index:i)).ToDictionary(x=>x.Id,x=>x.Index);
        if(group.Acts.Any(row=>!ranks.TryGetValue(row.Id,out var i) || row.Info!=order[i] || row.Info.Signed)) return null;
        var sort=Comparer<Ks2RowVm>.Create((a,b)=>ranks[a!.Id].CompareTo(ranks[b!.Id]));
        void Set(System.Collections.IComparer? value)
        {
            var wasUpdating=_updatingSelection;
            _updatingSelection=true;
            try { view.CustomSort=value; }
            finally { _updatingSelection=wasUpdating; }
        }
        void Restore()
        {
            // A detached view must not interrupt refusal handling or terminal readback.
            try { if(ReferenceEquals(view.CustomSort,sort)) Set(null); }
            catch(InvalidOperationException) { }
        }
        try { Set(sort); } catch { Restore(); throw; }
        return Restore;
    }

    private void ClearTreeDragMarker() => EstimateInsertionAdorner.Clear(ref _treeDragMarker);

    private void TreeDragLeave(object sender, DragEventArgs e)
    {
        if (new Rect(ActsTree.RenderSize).Contains(e.GetPosition(ActsTree))) return;
        ClearTreeDragMarker();
        _treeDragFeedback?.Hide();
    }

    private void TreeDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        _treeDragFeedback?.Move(e.GetPosition(ActsTree));
        if (e.Data.GetDataPresent(DragFormat, false) &&
            e.Data.GetData(DragFormat, false) is TreeTransferPayload payload &&
            ReferenceEquals(payload.Owner, this) && ReferenceEquals(payload.Scope, _scope) &&
            DragTargetAt(e) is { } item && DragTargetKey(item) is string key)
        {
            if (key == payload.From && item.DataContext is Ks2RowVm target)
            {
                var before = IsBeforeTarget(item, e);
                if (GetReorder(payload, target.Id, before) is not null &&
                    TreeDragHeader(item) is { } header)
                {
                    e.Effects = DragDropEffects.Move;
                    MarkTreeDragTarget(header, before);
                    OverviewStatus.Text = "Изменение порядка КС-2 в КС-3 № " + key;
                    return;
                }
                OverviewStatus.Text = "Порядок не изменён. Перемещайте по одному акту в полностью видимой неподписанной группе.";
                ClearTreeDragMarker();
                return;
            }
            if (CanDropTreePayload(payload, key))
            {
                e.Effects = DragDropEffects.Move;
                if (TreeDragHeader(GroupDragTarget(item)) is { } groupHeader) MarkTreeDragTarget(groupHeader);
                var date = RequiredTransferDate(key, payload.Ids);
                OverviewStatus.Text = date is DateTime newDate
                    ? $"Перенос в КС-3 № {key}: потребуется подтвердить дату {newDate:dd.MM.yyyy}."
                    : $"Перенос в КС-3 № {key}";
                return;
            }
            OverviewStatus.Text = payload.Ids.Select(id => TransferBlockReason(id, key))
                .FirstOrDefault(reason => reason is not null) ?? "Состав КС изменился. Обновите список.";
        }
        ClearTreeDragMarker();
    }

    private void TreeDrop(object sender, DragEventArgs e)
    {
        ClearTreeDragMarker();
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        _acceptedDropTarget = null;
        _acceptedReorder = null;
        if (!e.Data.GetDataPresent(DragFormat, false) || e.Data.GetData(DragFormat, false) is not TreeTransferPayload payload ||
            DragTargetAt(e) is not { } item || DragTargetKey(item) is not string key) return;
        if (key == payload.From && item.DataContext is Ks2RowVm row)
        {
            var before = IsBeforeTarget(item, e);
            if (GetReorder(payload, row.Id, before) is null) return;
            _acceptedReorder = (row.Id, before);
            e.Effects = DragDropEffects.Move;
            return;
        }
        if (!CanDropTreePayload(payload, key)) return;
        _acceptedDropTarget = key;
        e.Effects = DragDropEffects.Move;
    }

    private async Task TransferAsync(long id, string to, Func<bool>? cardCurrent = null, bool confirm = false)
    {
        if (TransferBlockReason(id, to) is { } reason)
        {
            OverviewStatus.Text = reason;
            return;
        }
        var scope = _scope;
        var act = _acts.Single(a => a.Id == id);
        var ids = new[] { id };
        var date = RequiredTransferDate(to, ids);
        if (confirm || date is not null)
        {
            var dateNotice = date is DateTime newDate ? "\n\n" + TransferDateNotice(to, newDate) : "";
            if (MessageBox.Show(Window.GetWindow(this),
                $"Перенести КС-2 № {act.Number} в КС-3 № {to}?" + dateNotice,
                "Перенос КС-2", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!ReferenceEquals(scope, _scope) || !CanTransfer(id, to) || RequiredTransferDate(to, ids) != date) return;
        }
        await ReassignAsync(KsWorkspaceProjection.GroupKey(act), to, ids, false, date, cardCurrent);
    }

    private async Task TransferToNewGroupAsync(KsWorkspaceProjection.Ks3Group group, SqlServerActs.ActInfo act,
        Func<bool> sourceCurrent)
    {
        if (_scope is not { LegalAgreementId: not null } scope) return;
        bool Current() => sourceCurrent() && ReferenceEquals(scope, _scope) && HasGroupWriteSnapshot(scope) &&
            group.Acts.All(a => !a.Signed) && group.Acts.Any(a => ReferenceEquals(a, act)) &&
            !HasGroupDeductions(scope, group.Key);
        if (!Current() || KsActPropertiesDialog.NewGroup(Window.GetWindow(this), _groups, act.Date.Date) is not { } destination ||
            !Current() || _groups.Any(g => string.Equals(g.Key, destination.Key, StringComparison.OrdinalIgnoreCase))) return;
        // The same reviewed group writer saves the new group and the surviving
        // source membership together; it never renumbers any original KS-2.
        await ReassignAsync(group.Key, destination.Key, new[] { act.Id },
            rename: false, date: destination.Date, cardCurrent: Current);
    }

    internal async Task ReassignAsync(string from, string to, long[] ids, bool rename, DateTime? date = null, Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { LegalAgreementId: not null } scope ||
            !HasGroupWriteSnapshot(scope)) return;
        var began = false;
        try
        {
            _ = scope.ExplicitGroups.Reassign(scope, from, to, ids, rename, date);
            if (!(began = TryBeginGroupMutation(cardCurrent)))
            {
                OverviewStatus.Text = "Не удалось начать перенос: завершите редактирование или дождитесь сохранения.";
                return;
            }
            OverviewStatus.Text = "Сохраняю состав КС-3…";
            await RunGroupWriteAsync(scope,()=>SqlServerKsExplicitGroups.Reassign(
                _connectionString,_contractId,ids,from,to,rename,scope.Revision!,date,scope),
                basis=>SqlKsGroupCommand.CreateOwnedSchema32(_scopedNonce!,basis,
                    SqlServerKsExplicitGroups.GroupOperation.Reassign,to,ids,Guid.NewGuid(),_groupSession,from,rename,date));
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
            if (began) await FinishGroupMutationAsync();
        }
    }

    private void TreeContextMenu(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (!CanUseTree) return;
        var item = ContextMenuTarget.IsKeyboardInvocation(e)
            ? ContextMenuTarget.KeyboardTreeNode(ActsTree) : TreeItemAt(e.OriginalSource);
        if (item is null) return;
        if (item.DataContext is Ks2RowVm row)
        {
            ShowActActionsMenu(row, item);
            return;
        }
        // An unchanged group can keep its displayed container across a refresh.
        if (item.DataContext is Ks3GroupVm vm && _groups.SingleOrDefault(g => g.Key == vm.Info.Key) is { } group)
            ShowGroupActionsMenu(group, item, includeNavigationAndExport: true);
    }

    private void ShowGroupActionsMenu(KsWorkspaceProjection.Ks3Group group, FrameworkElement anchor,
        bool includeNavigationAndExport, Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { } scope ||
            !(_scopedNonce is not null ? _scopedCursor is not null : !string.IsNullOrWhiteSpace(scope.Revision)) ||
            !_groups.Any(g => ReferenceEquals(g, group))) return;
        var key = group.Key;
        var menuCursor = _scopedCursor;
        bool StillCurrent() => cardCurrent?.Invoke() != false && anchor.IsLoaded && anchor.IsVisible && CanUseTree && ReferenceEquals(scope, _scope) &&
            ReferenceEquals(menuCursor, _scopedCursor) && _groups.Any(g => ReferenceEquals(g, group));
        var editable = HasGroupWriteSnapshot(scope) && scope.LegalAgreementId is not null && group.Acts.All(a => !a.Signed);
        var deductions = HasGroupDeductions(scope, key);
        var compositionReason = !editable
            ? group.Acts.Any(a => a.Signed) ? "В этой КС-3 есть подписанная КС-2. Состав защищён."
                : "Обновите список КС. Нужен действующий юридический договор и доступ к записи."
            : deductions ? "Сначала обнулите удержания этой КС-3." : null;
        var menu = new ContextMenu { PlacementTarget = anchor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Add(string title, bool enabled, Action action)
        {
            var entry = new MenuItem { Header = title, IsEnabled = enabled };
            entry.Click += (_, _) => { if (StillCurrent()) action(); };
            menu.Items.Add(entry);
            return entry;
        }

        static void ExplainDisabled(MenuItem entry, string reason)
        {
            if (entry.IsEnabled) return;
            entry.ToolTip = reason;
            ToolTipService.SetShowOnDisabled(entry, true);
        }
        if (includeNavigationAndExport) Add("Открыть КС-3", true, () => OpenGroupKs3(key));
        Add("Изменить номер и дату КС-3…", editable, () => EditGroupNumber(group, cardCurrent));
        Add("Удержания…", editable, () => EditDeductions(group, cardCurrent));
        Add("Скорректировать начальные стоимости…", HasGroupWriteSnapshot(scope) && scope.LegalAgreementId is not null,
            () => EditInitialCosts(cardCurrent));
        // A displayed group is a partition of the same immutable, unique act rows.
        // TransferBlockReason treats a signed member or any group deduction as
        // a bar for the entire group, not just for the selected act. Compute that
        // display hint once per group. It never authorizes a transfer.
        var otherKeys = new HashSet<string>(StringComparer.Ordinal);
        if (compositionReason is null)
        {
            var withheld = scope.ExplicitGroups.Groups.Where(g => g.Deductions is { IsEmpty: false })
                .Select(g => g.Number).ToHashSet(StringComparer.Ordinal);
            foreach (var other in _groups)
                if (other.Key != key && other.Acts.Count != 0 &&
                    TransferState(other, withheld.Contains) == GroupTransferState.Ready)
                    otherKeys.Add(other.Key);
        }
        bool TransferMenuCurrent() => StillCurrent() && HasGroupWriteSnapshot(scope);
        var add = new MenuItem { Header = "Добавить существующую КС-2", IsEnabled = otherKeys.Count != 0 };
        DeferTransferChoices(add, TransferMenuCurrent, () =>
        {
            foreach (var act in _acts.Where(a => otherKeys.Contains(KsWorkspaceProjection.GroupKey(a))))
            {
                var id = act.Id;
                var entry = new MenuItem { Header = $"КС-2 № {act.Number} · {act.SourceName}" };
                entry.Click += async (_, _) => { if (StillCurrent()) await TransferAsync(id, key, cardCurrent); };
                add.Items.Add(entry);
            }
        });
        ExplainDisabled(add, compositionReason ?? (_groups.Any(g => g.Key != key)
            ? "Нет подходящей КС-2 из другой КС-3 без подписанных актов и удержаний."
            : "Нет другой КС-3, из которой можно добавить КС-2."));
        menu.Items.Add(add);
        AppendMarkedMergeCommand(menu, StillCurrent, cardCurrent);
        AddMarkedTransferCommands(menu, group, StillCurrent, otherKeys);
        var edit = new MenuItem { Header = "Перенести КС-2 из этой КС-3",
            IsEnabled = compositionReason is null && group.Acts.Count != 0 };
        DeferTransferChoices(edit, TransferMenuCurrent, () =>
        {
            foreach (var act in group.Acts)
            {
                var entry = new MenuItem { Header = $"КС-2 № {act.Number} · {act.SourceName}" };
                DeferTransferChoices(entry, TransferMenuCurrent, () =>
                    AddSingleActTransferDestinations(entry, group, act, compositionReason is null, StillCurrent, cardCurrent));
                edit.Items.Add(entry);
            }
        });
        ExplainDisabled(edit, compositionReason ?? "Нет КС-2 для переноса.");
        menu.Items.Add(edit);
        // An automatic group has no saved membership to remove. A deliberate
        // split uses the separate reassignment above and keeps the act numbers.
        var saved = scope.ExplicitGroups.Groups.Any(g => g.Number == key) &&
            group.Acts.All(a => a.ExplicitKs3Group == key);
        var dissolve = Add("Разъединить КС-3", editable && !deductions && saved,
            () => { if (_groups.Any(g => g.Key == key)) { if (cardCurrent is null) SetSelectedAct(group.Acts[0]); DissolveSelectedGroup(group, cardCurrent); } });
        ExplainDisabled(dissolve, compositionReason ??
            "КС-3 собрана по номерам актов. Сохранённой группы для разъединения нет. Используйте перенос в новую КС-3.");
        if (includeNavigationAndExport)
        {
            menu.Items.Add(new Separator());
            Add("Сохранить комплект в Excel…", true, () => OpenGroupKs3(key, "excel"));
            Add("Сохранить комплект в PDF…", true, () => OpenGroupKs3(key, "pdf"));
        }
        OpenOverviewMenu(menu);
    }

    // A native WPF submenu requires a child for keyboard/arrow discovery. The
    // placeholder cannot execute. Build exactly the level that was opened;
    // a child SubmenuOpened also bubbles to its parent, so ignore that event.
    private static void DeferTransferChoices(MenuItem entry, Func<bool> current, Action populate)
    {
        if (!entry.IsEnabled) return;
        var placeholder = new MenuItem { Header = "Список КС…", IsEnabled = false };
        entry.Items.Add(placeholder);
        entry.SubmenuOpened += (_, args) =>
        {
            if (!ReferenceEquals(args.OriginalSource, entry)) return;
            if (!current())
            {
                entry.IsSubmenuOpen = false;
                entry.IsEnabled = false;
                entry.Items.Clear();
                return;
            }
            if (!entry.Items.Contains(placeholder)) return;
            populate();
            entry.Items.Remove(placeholder);
        };
    }

    private void AddSingleActTransferDestinations(MenuItem entry, KsWorkspaceProjection.Ks3Group group,
        SqlServerActs.ActInfo act, bool canCreate, Func<bool> stillCurrent,
        Func<bool>? cardCurrent = null, bool confirm = false)
    {
        foreach (var target in _groups.Where(g => CanTransfer(act.Id, g.Key)))
        {
            bool Current() => stillCurrent() && _groups.Any(g => ReferenceEquals(g, target)) &&
                CanTransfer(act.Id, target.Key);
            var destination = new MenuItem { Header = "КС-3 № " + target.Key };
            destination.Click += async (_, _) =>
            {
                if (Current()) await TransferAsync(act.Id, target.Key, confirm ? Current : cardCurrent, confirm);
            };
            entry.Items.Add(destination);
        }
        if (!canCreate) return;
        var create = new MenuItem { Header = "В новую КС-3…" };
        create.Click += async (_, _) => { if (stillCurrent()) await TransferToNewGroupAsync(group, act, stillCurrent); };
        entry.Items.Add(create);
    }

    private void AddMarkedTransferCommands(ContextMenu menu, KsWorkspaceProjection.Ks3Group group,
        Func<bool> stillCurrent, HashSet<string> otherKeys)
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
        Task Move(string to) => ConfirmMarkedTransferAsync(from, to, ids, () => CanMove(to));

        if (from != group.Key)
        {
            var addMarked = new MenuItem { Header = $"Добавить отмеченные КС-2 ({ids.Length})",
                IsEnabled = otherKeys.Contains(from) };
            addMarked.Click += async (_, _) => await Move(group.Key);
            menu.Items.Add(addMarked);
            return;
        }

        var moveMarked = new MenuItem { Header = $"Перенести отмеченные КС-2 ({ids.Length})",
            IsEnabled = otherKeys.Count != 0 };
        DeferTransferChoices(moveMarked,
            () => stillCurrent() && _scope is { } scope && HasGroupWriteSnapshot(scope) &&
                MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids), () =>
        {
            foreach (var target in _groups.Where(g => otherKeys.Contains(g.Key)))
            {
                var to = target.Key;
                var destination = new MenuItem { Header = "КС-3 № " + to };
                destination.Click += async (_, _) => await Move(to);
                moveMarked.Items.Add(destination);
            }
        });
        menu.Items.Add(moveMarked);
    }

    private async void EditGroupNumber(KsWorkspaceProjection.Ks3Group group, Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { } scope || group.Acts.Any(a => a.Signed)) return;
        var input = new TextBox { Text = group.Key,
            Margin = LayoutSpacing.Get("LayoutDialogActionRowGap") };
        var datePicker = new DatePicker { SelectedDate = group.Date, Margin = LayoutSpacing.Get("LayoutDialogActionRowGap") };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutComfortableDialogInset") };
        panel.Children.Add(new TextBlock { Text = "Номер КС-3 (номера КС-2 не изменятся)" });
        panel.Children.Add(input);
        panel.Children.Add(new TextBlock { Text = "Дата КС-3" });
        panel.Children.Add(datePicker);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = LayoutSpacing.Get("LayoutDialogActionGap") };
        var ok = new Button { Content = "Сохранить" };
        DynamicFormLayout.StyleActions(ok, cancel);
        actions.Children.Add(cancel);
        actions.Children.Add(ok);
        panel.Children.Add(actions);
        var dialog = new Window { Title = "Изменить номер и дату КС-3", Width = 410, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Owner = Window.GetWindow(this), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel };
        DateTime? acceptedDate = null;
        string? acceptedNumber = null;
        ok.Click += (_, _) =>
        {
            if (!KsCreateActDialog.TryParseVisibleDate(datePicker, out var parsed))
            {
                MessageBox.Show(dialog, "Проверьте дату КС-3.", "Изменить номер и дату КС-3",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                datePicker.Focus();
                return;
            }
            acceptedDate = parsed.Date;
            acceptedNumber = input.Text.Trim();
            dialog.DialogResult = true;
        };
        ModalFormKeyboard.Configure(dialog, input, cancel, input, datePicker, cancel, ok);
        dialog.Loaded += (_, _) => { if (input.IsKeyboardFocused) input.SelectAll(); };
        if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope)) return;
        if (acceptedDate is not DateTime date || acceptedNumber is not string number) return;
        if (number == group.Key && date.Date == group.Date.Date) return;
        await ReassignAsync(group.Key, number, group.Acts.Select(a => a.Id).ToArray(), true, date.Date, cardCurrent);
    }
}
