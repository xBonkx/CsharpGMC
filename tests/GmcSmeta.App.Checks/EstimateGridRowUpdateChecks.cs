using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

internal static class EstimateGridRowUpdateChecks
{
    internal static void Run()
    {
        CheckPendingInsertPlacement();
        CheckBulkInsertPreview();
        CheckDependentDraftDelete();
        CheckLargeDeleteSnapshots();
        CheckMoveSelection();
        CheckReentrantSelectionRestore();
        CheckSparsePublicationDuringReentrantEdit();
        CheckFullPublicationDuringRowEdit();
        foreach (var count in new[] { 0, 300, 2500, 10000, 25000 })
        {
            var rows = Enumerable.Range(1, count).Select(id =>
                new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                    false, id.ToString(), "Воздуховод", "шт", 2m, 10m, 20m,
                    5m, false, "") { SystemId = 1 })).ToArray();
            var source = EstimateGridRowUpdates.CreateSource(rows);
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow
            };
            var column = new DataGridTextColumn();
            grid.Columns.Add(column);
            grid.ItemsSource = source;
            var actions = new List<NotifyCollectionChangedAction>();
            source.CollectionChanged += (_, e) => actions.Add(e.Action);

            if (!EstimateGridRowUpdates.TryReplace(grid, rows) || actions.Count != 0)
                throw new Exception("Unchanged estimate emitted a collection notification.");
            if (count == 0) continue;

            var next = rows.ToArray();
            next[0] = new EditableEstimateRow(rows[0].Source with { Qty = 3m, Amount = 30m });
            next[^1] = new EditableEstimateRow(rows[^1].Source with { Name = "Изменено" });
            grid.SelectedItems.Add(rows[0]);
            grid.SelectedItems.Add(rows[1]);
            grid.CurrentCell = new DataGridCellInfo(rows[0], column);
            if (!EstimateGridRowUpdates.TryReplace(grid, next) ||
                !ReferenceEquals(grid.ItemsSource, source) ||
                actions.Count != 2 || actions.Any(a => a != NotifyCollectionChangedAction.Replace) ||
                !source.SequenceEqual(next, ReferenceEqualityComparer.Instance) ||
                !grid.SelectedItems.Contains(next[0]) || !grid.SelectedItems.Contains(next[1]) ||
                !ReferenceEquals(grid.CurrentCell.Item, next[0]) ||
                !ReferenceEquals(grid.CurrentCell.Column, column))
                throw new Exception("Small estimate update reset grid or lost selection/current cell.");

            actions.Clear();
            var reordered = next.ToArray();
            (reordered[0], reordered[1]) = (reordered[1], reordered[0]);
            var many = next.Select(row => new EditableEstimateRow(row.Source)).ToArray();
            if (EstimateGridRowUpdates.TryReplace(grid, reordered) ||
                EstimateGridRowUpdates.TryReplace(grid, next.Skip(1).ToArray()) ||
                EstimateGridRowUpdates.TryReplace(grid, many) ||
                actions.Count != 0 || !source.SequenceEqual(next, ReferenceEqualityComparer.Instance))
                throw new Exception("Ineligible projection mutated before fallback.");

            // A confirmed selection may be hidden before its SQL receipt. The
            // surviving row stays selected and the ItemsSource is unchanged.
            grid.SelectedItems.Clear();
            grid.SelectedItems.Add(next[1]);
            var afterDelete = next.Skip(1).ToArray();
            if (!EstimateGridRowUpdates.TryRemove(grid, afterDelete) ||
                !ReferenceEquals(grid.ItemsSource, source) ||
                actions.Count != 1 || actions[0] != NotifyCollectionChangedAction.Remove ||
                !source.SequenceEqual(afterDelete, ReferenceEqualityComparer.Instance) ||
                !grid.SelectedItems.Contains(next[1]))
                throw new Exception("Optimistic deletion reset grid or lost surviving selection.");
            actions.Clear();
            if (EstimateGridRowUpdates.TryRemove(grid, afterDelete.Skip(40).ToArray()) || actions.Count != 0)
                throw new Exception("Large delete delta must not partially mutate the collection.");
            var authoritative = afterDelete.ToArray();
            authoritative[0] = new EditableEstimateRow(afterDelete[0].Source with { SortKey = 1, Num = "1" });
            if (EstimateGridRowUpdates.TryReplace(grid, authoritative) || actions.Count != 0 ||
                !EstimateGridRowUpdates.TryReplace(grid, authoritative, allowSortKeyChange: true) ||
                actions.Count != 1 || actions[0] != NotifyCollectionChangedAction.Replace ||
                !grid.SelectedItems.Contains(authoritative[0]))
                throw new Exception("Confirmed deletion readback lost stable position identity.");

            actions.Clear();
            grid.SelectedItems.Clear();
            grid.SelectedItem = authoritative[0];
            grid.CurrentCell = new DataGridCellInfo(authoritative[0], column);
            var remaining = authoritative.Skip(1).ToArray();
            if (!EstimateGridRowUpdates.TryRemove(grid, remaining) ||
                !ReferenceEquals(grid.SelectedItem, remaining[0]) ||
                !ReferenceEquals(grid.CurrentCell.Item, remaining[0]) ||
                actions.Count != 1 || actions[0] != NotifyCollectionChangedAction.Remove)
                throw new Exception("Optimistic deletion did not select the next surviving row.");

            var heading = new EstimateRow(RowKind.System, 0, 0, 0, false, "1", "П1", "", 0m,
                0m, 120m, null, false, "") { SystemId = 1 };
            var pending = new EditableEstimateRow(heading) { IsAmountPending = true };
            if (pending.DisplayAmountText != "…" || pending.TryReuseAuthoritative(heading))
                throw new Exception("Pending financial label leaked into an authoritative row.");
        }
        Console.WriteLine("Estimate grid incremental readback checks OK (0–25000 rows).");
    }

    private static void CheckReentrantSelectionRestore()
    {
        foreach (var sparse in new[] { true, false })
        {
            var rows = Enumerable.Range(1, 3).Select(id =>
                new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                    false, id.ToString(), "Позиция", "шт", 1m, 1m, 1m, null, false, "")
                { SystemId = 1 })).ToArray();
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow
            };
            var column = new DataGridTextColumn();
            grid.Columns.Add(column);
            var source = EstimateGridRowUpdates.CreateSource(rows);
            grid.ItemsSource = source;
            grid.SelectedItem = rows[0];
            grid.CurrentCell = new DataGridCellInfo(rows[0], column);
            var first = rows.ToArray();
            first[0] = new EditableEstimateRow(rows[0].Source with { Name = "Первый снимок" });
            var newer = rows.Select(row => new EditableEstimateRow(row.Source)).ToList();
            var nested = false;
            source.CollectionChanged += (_, _) =>
            {
                if (nested) return;
                nested = true;
                EstimateGridRowUpdates.PublishFull(grid, newer, reuseSource: false);
                grid.SelectedItems.Clear();
                grid.SelectedItem = newer[1];
                grid.CurrentCell = new DataGridCellInfo(newer[1], column);
            };
            if (sparse)
            {
                if (EstimateGridRowUpdates.TryReplace(grid, first, out var attempted) || !attempted)
                    throw new Exception("Superseded estimate sparse refresh reported success or allowed a fallback.");
            }
            else if (EstimateGridRowUpdates.PublishFull(grid, first.ToList(), reuseSource: true, preserveViewport: true))
                throw new Exception("Superseded full estimate publication reported success.");
            if (!nested || ReferenceEquals(grid.ItemsSource, source) ||
                grid.SelectedItems.Count != 1 || !ReferenceEquals(grid.SelectedItem, newer[1]) ||
                !ReferenceEquals(grid.CurrentCell.Item, newer[1]) || !ReferenceEquals(grid.CurrentCell.Column, column))
                throw new Exception("Obsolete estimate selection was restored over a nested publication.");
        }
    }

    private static void CheckSparsePublicationDuringReentrantEdit()
    {
        foreach (var remove in new[] { false, true })
        {
            var rows = Enumerable.Range(1, 4).Select(id =>
                new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                    false, id.ToString(), "Позиция", "шт", 1m, 1m, 1m, null, false, "")
                { SystemId = 1 })).ToArray();
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false };
            grid.Columns.Add(new DataGridTextColumn());
            var source = EstimateGridRowUpdates.CreateSource(rows);
            grid.ItemsSource = source;
            var view = (IEditableCollectionView)grid.Items;
            int events = 0;
            source.CollectionChanged += (_, _) =>
            {
                if (++events == 1) view.EditItem(rows[3]);
            };
            var next = rows.Select((row, i) => i < 2
                ? new EditableEstimateRow(row.Source with { Name = "Новый" }) : row).ToArray();
            bool attempted;
            var published = remove
                ? EstimateGridRowUpdates.TryRemove(grid, new[] { rows[0], rows[3] }, out attempted)
                : EstimateGridRowUpdates.TryReplace(grid, next, out attempted);
            if (published || !attempted || events != 1 || !view.IsEditingItem ||
                !ReferenceEquals(view.CurrentEditItem, rows[3]) || !ReferenceEquals(grid.ItemsSource, source) ||
                (remove ? source.Count != 3 : !ReferenceEquals(source[1], rows[1])))
                throw new Exception("Reentrant КП editor did not stop the sparse batch and reject fallback.");
            view.CommitEdit();
        }
    }

    private static void CheckFullPublicationDuringRowEdit()
    {
        foreach (var reuse in new[] { false, true })
        {
            var rows = Enumerable.Range(1, 3).Select(id =>
                new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                    false, id.ToString(), "Позиция", "шт", 1m, 1m, 1m, null, false, "")
                { SystemId = 1 })).ToArray();
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow
            };
            var column = new DataGridTextColumn();
            grid.Columns.Add(column);
            var source = EstimateGridRowUpdates.CreateSource(rows);
            grid.ItemsSource = source;
            grid.SelectedItem = rows[0];
            grid.CurrentCell = new DataGridCellInfo(rows[0], column);
            var edits = (System.ComponentModel.IEditableCollectionView)grid.Items;
            edits.EditItem(rows[0]);
            var notifications = 0;
            source.CollectionChanged += (_, _) => notifications++;
            var next = rows.Select(row => new EditableEstimateRow(row.Source)).Reverse().ToList();
            if (!edits.IsEditingItem || EstimateGridRowUpdates.TryReplace(grid, next) ||
                EstimateGridRowUpdates.PublishFull(grid, next, reuseSource: reuse) ||
                !edits.IsEditingItem || !ReferenceEquals(grid.ItemsSource, source) ||
                notifications != 0 || !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance) ||
                !ReferenceEquals(grid.SelectedItem, rows[0]) ||
                !ReferenceEquals(grid.CurrentCell.Item, rows[0]))
                throw new Exception("Full estimate fallback replaced an active row transaction.");
            edits.CommitEdit();
            if (!EstimateGridRowUpdates.PublishFull(grid, next, reuseSource: reuse) ||
                !grid.Items.Cast<EditableEstimateRow>().SequenceEqual(next, ReferenceEqualityComparer.Instance))
                throw new Exception("Full estimate projection did not resume after row settlement.");
        }
    }

    private static void CheckMoveSelection()
    {
        var rows = Enumerable.Range(1, 300).Select(id =>
            new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                false, id.ToString(), "Позиция", "шт", 1m, 1m, 1m, null, false, "")
            { SystemId = 1 })).ToArray();
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false,
            SelectionMode = DataGridSelectionMode.Extended,
            SelectionUnit = DataGridSelectionUnit.FullRow
        };
        var column = new DataGridTextColumn();
        grid.Columns.Add(column);
        var source = EstimateGridRowUpdates.CreateSource(rows);
        grid.ItemsSource = source;
        var moved = rows.Where(r => r.Id % 3 == 0).ToArray();
        foreach (var row in moved) grid.SelectedItems.Add(row);
        grid.CurrentCell = new DataGridCellInfo(moved[0], column);
        var ids = moved.Select(r => r.Id).ToHashSet();
        var preview = moved.Concat(rows.Where(r => !ids.Contains(r.Id)))
            .Select((r, i) => new EditableEstimateRow(r.Source with
            {
                SortKey = i, Num = (i + 1).ToString(),
                SystemId = ids.Contains(r.Id) ? 2 : 1,
                Level = ids.Contains(r.Id) ? 2 : 1
            }))
            .ToList();
        var notifications = new List<NotifyCollectionChangedAction>();
        source.CollectionChanged += (_, e) => notifications.Add(e.Action);
        EstimateGridRowUpdates.PublishFull(grid, preview, reuseSource: true, preserveViewport: true,
            preserveAllSelection: true);
        if (!ReferenceEquals(grid.ItemsSource, source) || notifications.Count != 1 ||
            notifications[0] != NotifyCollectionChangedAction.Reset ||
            !grid.SelectedItems.OfType<EditableEstimateRow>().Select(r => r.Id).ToHashSet().SetEquals(ids) ||
            grid.CurrentCell.Item is not EditableEstimateRow active || active.Id != moved[0].Id)
            throw new Exception("Block move lost selected IDs or current cell.");
        if (grid.SelectedItems.OfType<EditableEstimateRow>().Any(r => r.Source.SystemId != 2 || r.Level != 2))
            throw new Exception("Cross-system move selection retained the old system or depth.");
        notifications.Clear();
        EstimateGridRowUpdates.PublishFull(grid, rows.ToList(), reuseSource: true, preserveViewport: true,
            preserveAllSelection: true);
        if (!ReferenceEquals(grid.ItemsSource, source) || notifications.Count != 1 ||
            !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance) ||
            !grid.SelectedItems.OfType<EditableEstimateRow>().Select(r => r.Id).ToHashSet().SetEquals(ids))
            throw new Exception("Move rollback lost selected IDs or original order.");
    }

    private static void CheckLargeDeleteSnapshots()
    {
        foreach (var count in new[] { 300, 2500, 10000, 25000 })
        {
            var rows = Enumerable.Range(1, count).Select(id =>
                new EditableEstimateRow(new EstimateRow(RowKind.Position, 1, id, id,
                    false, id.ToString(), "Позиция", "шт", 1m, 1m, 1m, null, false, "")
                { SystemId = 1 })).ToArray();
            var source = EstimateGridRowUpdates.CreateSource(rows);
            var grid = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow
            };
            var column = new DataGridTextColumn();
            grid.Columns.Add(column);
            grid.ItemsSource = source;
            var actions = new List<NotifyCollectionChangedAction>();
            source.CollectionChanged += (_, e) => actions.Add(e.Action);

            // Noncontiguous mass removal. Select a surviving row as anchor.
            var survivor = rows[1];
            grid.SelectedItem = survivor;
            grid.CurrentCell = new DataGridCellInfo(survivor, column);
            var next = rows.Where((_, index) => index % 2 != 0).ToList();
            EstimateGridRowUpdates.PublishFull(grid, next, preserveViewport: true,
                selectNeighbor: true, reuseSource: true);
            if (!ReferenceEquals(grid.ItemsSource, source) ||
                !source.SequenceEqual(next, ReferenceEqualityComparer.Instance) ||
                actions.Count != 1 || actions[0] != NotifyCollectionChangedAction.Reset ||
                !ReferenceEquals(grid.SelectedItem, survivor) ||
                !ReferenceEquals(grid.CurrentCell.Item, survivor))
                throw new Exception("Large delete replaced source or lost selection.");

            // Authoritative numbering changes many immutable row models.
            actions.Clear();
            var confirmed = next.Select((row, i) => new EditableEstimateRow(
                row.Source with { SortKey = i, Num = (i + 1).ToString() })).ToList();
            EstimateGridRowUpdates.PublishFull(grid, confirmed, preserveViewport: true, reuseSource: true);
            if (!ReferenceEquals(grid.ItemsSource, source) || actions.Count != 1 ||
                actions[0] != NotifyCollectionChangedAction.Reset ||
                !ReferenceEquals(grid.SelectedItem, confirmed[0]) ||
                !ReferenceEquals(grid.CurrentCell.Item, confirmed[0]) ||
                !source.SequenceEqual(confirmed, ReferenceEqualityComparer.Instance))
                throw new Exception("Large readback did not preserve source and stable ID.");

            actions.Clear();
            EstimateGridRowUpdates.PublishFull(grid, confirmed, reuseSource: true);
            if (actions.Count != 0) throw new Exception("Identical bulk projection emitted Reset.");

            // Rollback restores the exact original order, not a series of
            // independent inserts or a rebind.
            EstimateGridRowUpdates.PublishFull(grid, rows.ToList(), preserveViewport: true, reuseSource: true);
            if (!ReferenceEquals(grid.ItemsSource, source) || actions.Count != 1 ||
                actions[0] != NotifyCollectionChangedAction.Reset ||
                !source.SequenceEqual(rows, ReferenceEqualityComparer.Instance) ||
                !ReferenceEquals(grid.SelectedItem, survivor))
                throw new Exception("Large delete rollback lost order or selected identity.");
        }
    }

    private static void CheckDependentDraftDelete()
    {
        EstimateRow Draft(int id, int? parent = null) =>
            new EstimateRow(RowKind.Position, parent is null ? 1 : 2, 0, id,
                parent.HasValue, "", "Новая", "шт", 1m, 10m, 10m, null, false, "")
            { SystemId = 1, ParentPositionId = parent };
        var rows = new[] { Draft(-1), Draft(-2, -1), Draft(-3), Draft(-4, -3) };
        var closure = EstimateView.DraftDeleteClosure(rows, new[] { -1, -2 });
        if (closure is null || !closure.SetEquals(new[] { -1, -2 }))
            throw new Exception("Draft delete did not include children exactly once.");
        if (EstimateView.DraftDeleteClosure(rows, new[] { -2 }) is not { } child ||
            !child.SetEquals(new[] { -2 }))
            throw new Exception("Deleting a component incorrectly included its parent.");
        if (EstimateView.DraftDeleteClosure(rows, new[] { -99 }) is not null ||
            EstimateView.DraftDeleteClosure(rows, new[] { 1 }) is not null ||
            EstimateView.DraftDeleteClosure(new[] { rows[0], rows[0] }, new[] { -1 }) is not null)
            throw new Exception("Invalid draft deletion accepted.");
        var ids = new Dictionary<int, int> { [-1] = 100, [-2] = 98 };
        var mapped = EstimateView.ResolveDraftDeleteIds(closure, id => ids.GetValueOrDefault(id));
        if (mapped is null || !mapped.SequenceEqual(new long[] { 98, 100 }))
            throw new Exception("Draft deletion failed to resolve exact server IDs.");
        if (EstimateView.ResolveDraftDeleteIds(closure, id => id == -1 ? 100 : null) is not null ||
            EstimateView.ResolveDraftDeleteIds(closure, _ => 100) is not null ||
            EstimateView.ResolveDraftDeleteIds(new[] { 1 }, _ => 100) is not null ||
            EstimateView.ResolveDraftDeleteIds(closure, _ => -1) is not null)
            throw new Exception("Missing or invalid server receipt accepted.");
    }

    private static void CheckBulkInsertPreview()
    {
        var heading = new EditableEstimateRow(new EstimateRow(RowKind.System,
            0, 0, 1, false, "1", "Система", "", 0m, 0m, 0m, null, false, "")
            { SystemId = 1 });
        var rows = new[]
        {
            new CopiedRow("Корень", "шт", 3m, 20m, 5m, "note", "{\"qty\":\"=3\"}",
                new[] { new CopiedChild("Комплектующая", "шт", 2m, "child") }),
            new CopiedRow("Следующая", "м", 1m, 5m, null, "", "", null)
        };
        var id = -10;
        var drafts = EstimateView.BuildBulkInsertRows(heading, rows, ref id)
            ?? throw new Exception("Valid batch rejected.");
        if (drafts.Count != 3 || id != -13 || drafts.Any(r => !r.IsVirtual || r.Id >= 0) ||
            drafts[1].Source.ParentPositionId != drafts[0].Id ||
            drafts[0].Source.Formulas != "{\"qty\":\"=3\"}" ||
            drafts[0].Source.PurchasePrice != 5m || drafts[0].DisplayAmountText != "…" ||
            !drafts[1].IsSub || drafts[2].Source.ParentPositionId is not null)
            throw new Exception("Invalid provisional batch identity, hierarchy or financial presentation.");

        var boundary = new CopiedRow("Округление", "шт", 0.5m, 2.00999951m, null, "", "", null) { WorkPrice = 3.33333351m };
        var passiveId = -12;
        var passive = EstimateView.BuildValidatedBulkInsertRows(heading.Source, [boundary], ref passiveId, nativeAmounts: true).Single();
        if (passive.DisplayAmountText != EstimateVisualPolicy.Money(1.01m) || passive.DisplayWorkAmount != 1.666667m ||
            passive.Source.PurchasePrice is not null || passive.Source.Amount != 0m || !passive.IsVirtual)
            throw new Exception("S-01 passive row must display the native-read amount, never an authoritative total.");

        drafts[0].SetEditAmountPreview(false, 60m, 15m);
        if (drafts[0].DisplayAmountText != EstimateVisualPolicy.Money(60m) ||
            drafts[0].Source.Amount != 0m || drafts[0].DisplayWorkAmount != 15m ||
            drafts[1].DisplayAmountText != "")
            throw new Exception("Priced draft projection overwrote confirmed source or exposed child money.");
        drafts[0].SetEditAmountPreview(true);
        if (drafts[0].DisplayAmountText != "…" || drafts[0].DisplayWorkAmountText != "…")
            throw new Exception("New draft edit did not invalidate its previous predicted amount.");
        drafts[0].SetEditAmountPreview(false, 80m);
        if (drafts[0].DisplayAmountText != EstimateVisualPolicy.Money(80m))
            throw new Exception("New predicted draft amount was not published.");
        drafts[0].SetEditAmountPreview(false);
        if (drafts[0].DisplayAmountText != "…")
            throw new Exception("Cleared draft projection lost its pending marker.");

        // SQL identity allocation order need not match source order, and names
        // can be identical. Only the exact receipt ordinals identify drafts.
        var mapping = EstimateView.MapBulkInsertIds(drafts, new long[] { 105, 101, 103 });
        if (mapping is null || mapping[drafts[0].Id] != 105 ||
            mapping[drafts[1].Id] != 101 || mapping[drafts[2].Id] != 103)
            throw new Exception("Batch identity receipt did not map source ordinals.");
        foreach (var bad in new long[][]
        {
            new long[] { 105, 101 }, new long[] { 105, 105, 103 },
            new long[] { 105, -1, 103 }, new long[] { 105, (long)int.MaxValue + 1, 103 }
        })
            if (EstimateView.MapBulkInsertIds(drafts, bad) is not null)
                throw new Exception("Invalid batch identity receipt accepted.");
        if (EstimateView.MapBulkInsertIds(new[] { drafts[0], drafts[0], drafts[2] },
            new long[] { 105, 101, 103 }) is not null)
            throw new Exception("Duplicate local identity accepted.");

        var savedId = id;
        var invalid = new[] { rows[0] with { Name = "" } };
        if (EstimateView.BuildBulkInsertRows(heading, invalid, ref id) is not null || id != savedId)
            throw new Exception("Invalid batch consumed provisional IDs or displayed rows.");

        foreach (var size in new[] { 100, 2500, 5000 })
        {
            var batch = Enumerable.Range(0, size).Select(i => rows[1] with { Name = "Строка " + i }).ToArray();
            var preview = EstimateView.BuildBulkInsertRows(heading, batch, ref id)
                ?? throw new Exception("Valid large batch rejected.");
            if (preview.Capacity != size)
                throw new Exception("Root-only bulk preview grew its preallocated draft list.");
            var source = EstimateGridRowUpdates.CreateSource(new[] { heading });
            var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, ItemsSource = source };
            var actions = new List<NotifyCollectionChangedAction>();
            source.CollectionChanged += (_, e) => actions.Add(e.Action);
            var projection = new List<EditableEstimateRow> { heading };
            projection.AddRange(preview);
            EstimateGridRowUpdates.PublishFull(grid, projection, preserveViewport: true, reuseSource: true);
            if (!ReferenceEquals(grid.ItemsSource, source) || actions.Count != 1 ||
                actions[0] != NotifyCollectionChangedAction.Reset || source.Count != size + 1 ||
                preview.Select(r => r.Id).Distinct().Count() != size)
                throw new Exception("Bulk preview did not use a single collection reset.");
            EstimateGridRowUpdates.PublishFull(grid, new List<EditableEstimateRow> { heading },
                preserveViewport: true, reuseSource: true);
            if (actions.Count != 2 || source.Count != 1 || !ReferenceEquals(source[0], heading))
                throw new Exception("Bulk preview rollback did not restore the confirmed row.");
        }
    }

    private static void CheckPendingInsertPlacement()
    {
        static EditableEstimateRow Row(int id, int system, bool heading = false, int? parent = null) =>
            new(new EstimateRow(heading ? RowKind.System : RowKind.Position,
                heading ? 0 : parent.HasValue ? 2 : 1, id, id,
                parent.HasValue, "", "", "шт", 1m, 0m, 0m, null, false, "")
            { SystemId = system, ParentPositionId = parent });

        var heading = Row(1, 1, true);
        var root = Row(10, 1);
        var component = Row(11, 1, parent: 10);
        var next = Row(12, 1);
        var otherHeading = Row(2, 2, true);
        var other = Row(20, 2);
        var visible = new[] { heading, root, component, next, otherHeading, other };
        if (EstimateView.PendingInsertIndex(visible, 1, 10) != 3 ||
            EstimateView.PendingInsertIndex(visible, 1, null) != 4 ||
            EstimateView.PendingInsertIndex(visible, 2, null) != 6 ||
            EstimateView.PendingInsertIndex(visible, 3, null) != -1 ||
            EstimateView.PendingInsertIndex(visible, 1, 20) != -1)
            throw new Exception("Pending estimate insertion misplaced a row across component/section boundaries.");

        var areaRoot = new EditableEstimateRow(root.Source with { IsAreaSummary = true });
        if (EstimateView.PendingInsertIndex(new[] { heading, areaRoot, component, next }, 1, 10) != 3 ||
            EstimateView.PendingInsertIndex(new[] { heading, areaRoot, next }, 1, 10) != 2)
            throw new Exception("Area-summary insertion must follow the whole block, expanded or collapsed.");

        var pending = new EditableEstimateRow(root.Source with { Id = int.MinValue })
            { IsPendingInsert = true };
        if (!pending.IsVirtual || pending.Id >= 0)
            throw new Exception("A pending position was not isolated from persisted IDs.");
        // Virtual draft identity is valid ONLY for another insertion, and
        // only if the current editor owns that exact object, not just its ID.
        var staleDraft = new EditableEstimateRow(pending.Source) { IsPendingInsert = true };
        var orphanDraft = new EditableEstimateRow(pending.Source with { SystemId = 0 })
            { IsPendingInsert = true };
        if (!EstimateView.IsPendingInsertAnchor(pending, pending) ||
            EstimateView.IsPendingInsertAnchor(pending, staleDraft) ||
            EstimateView.IsPendingInsertAnchor(staleDraft, pending) ||
            EstimateView.IsPendingInsertAnchor(pending, null) ||
            EstimateView.IsPendingInsertAnchor(root, root) ||
            EstimateView.IsPendingInsertAnchor(orphanDraft, orphanDraft))
            throw new Exception("Pending insertion anchor accepted a foreign or invalid row, or rejected its own draft.");

        // A 2500-row section with ten successive local inserts must not
        // cross the next section or lose the anchor on a pending row.
        var large = new List<EditableEstimateRow> { heading, root, component };
        large.AddRange(Enumerable.Range(100, 2500).Select(id => Row(id, 1)));
        large.Add(otherHeading);
        large.Add(other);
        var draftIds = new List<int>();
        var anchorId = root.Id;
        for (var n = 1; n <= 10; n++)
        {
            var draft = new EditableEstimateRow(root.Source with { Id = -n })
                { IsPendingInsert = true };
            var index = EstimateView.PendingInsertIndex(large, 1, anchorId);
            if (index != n + 2)
                throw new Exception("Consecutive pending insertion lost its anchor.");
            large.Insert(index, draft);
            draftIds.Add(draft.Id);
            anchorId = draft.Id;
        }
        if (!large.Skip(3).Take(10).Select(row => row.Id).SequenceEqual(draftIds) ||
            large.Select(row => row.Id).Where(id => id < 0).Distinct().Count() != 10)
            throw new Exception("Multiple pending rows were duplicated or reordered.");
    }
}
