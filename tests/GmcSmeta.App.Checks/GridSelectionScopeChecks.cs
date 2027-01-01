using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.App;

internal static class GridSelectionScopeChecks
{
    internal static void Run()
    {
        var a = new Row("A");
        var b = new Row("B");
        var c = new Row("C");
        IEnumerable<object> PrefixOnly()
        {
            yield return a;
            yield return b;
            throw new InvalidOperationException("Found references must stop the scan.");
        }
        Require(GridRowSequence.MissingReferences(PrefixOnly(), new object[] { b, a }) is null,
            "Reference matching must stop after the requested subset is found.");
        var equalForeign = new Row("B");
        var missing = GridRowSequence.MissingReferences(new object[] { a, b, c },
            new object[] { a, equalForeign });
        Require(missing is { Count: 1 } && missing.Contains(equalForeign) && !missing.Contains(b),
            "Only the exact missing instance may remain in the subset.");
        Require(GridRowSequence.MissingReferences(PrefixOnly(), Array.Empty<object>()) is null,
            "An empty subset must not enumerate the live source.");
        var owned = new HashSet<object>(ReferenceEqualityComparer.Instance) { a, equalForeign };
        Require(ReferenceEquals(GridRowSequence.RemovePresentReferences(new object[] { a, b, c }, owned), owned) &&
            owned.Count == 1 && owned.Contains(equalForeign) && !owned.Contains(b),
            "Owned reference lookup must consume only its own set and reject equal foreign instances.");
        owned = new(ReferenceEqualityComparer.Instance) { a, b };
        Require(GridRowSequence.RemovePresentReferences(PrefixOnly(), owned) is null && owned.Count == 0,
            "Owned reference lookup must stop at the exact requested subset.");
        var borrowed = new HashSet<object>(ReferenceEqualityComparer.Instance) { a, b };
        Require(GridRowSequence.MissingReferences(PrefixOnly(), borrowed) is null && borrowed.Count == 2,
            "Ordinary reference lookup must never consume a caller-owned subset.");
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ItemsSource = new[] { a, b, c }
        };
        var first = new DataGridTextColumn { Header = "A", Binding = new Binding(nameof(Row.Name)) };
        var second = new DataGridTextColumn { Header = "B", Binding = new Binding(nameof(Row.Name)) };
        grid.Columns.Add(first);
        grid.Columns.Add(second);
        // Поячеечное выделение существует только у приборенного грида: на нереализованной
        // сетке WPF хранит выделение по строкам и второй Add в ту же строку отвергает.
        var host = new Window { Content = grid, Width = 400, Height = 240, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        grid.UpdateLayout();
        Require(!GridSelectionScope.HasSelection(grid), "Empty selection must be distinguished from explicit cells.");
        foreach (var row in new[] { a, b })
            foreach (var column in new[] { first, second })
                grid.SelectedCells.Add(new DataGridCellInfo(row, column));
        Require(GridSelectionScope.HasSelection(grid), "Cell range must not be interpreted as all rows.");
        Require(GridSelectionScope.MatchesRows(grid, new[] { a, b }),
            "Captured rectangle must match the two exact rows.");
        Require(!GridSelectionScope.MatchesRows(grid, new[] { a, new Row("B") }) &&
            !GridSelectionScope.MatchesRows(grid, Array.Empty<Row>()),
            "Foreign or empty scope cannot replace a live rectangle.");
        Require(ContextMenuTarget.MenuScopeCurrent(grid, new[] { a, b }, b) &&
            !ContextMenuTarget.MenuScopeCurrent(grid, new[] { a, b }, new Row("B")),
            "Menu must reject an equal hit from another snapshot.");
        Require(GridSelectionScope.Rows(grid).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(new object[] { a, b }),
            "Rectangle projects to each row exactly once, not every cell.");
        grid.SelectedCells.Add(new DataGridCellInfo(c, second));
        Require(GridSelectionScope.Rows(grid, first).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(new object[] { a, b }),
            "Clear must not modify row C just because a different column is selected.");
        Require(GridSelectionScope.ContainsCell(grid, new DataGridCellInfo(b, first)),
            "Right-click in a rectangle must retain it.");
        Require(!GridSelectionScope.ContainsCell(grid, new DataGridCellInfo(c, first)),
            "Different cell in selected row is not part of the rectangle.");
        grid.UnselectAllCells();
        grid.CurrentCell = new DataGridCellInfo(a, first);
        grid.UnselectAllCells();
        Require(!GridSelectionScope.HasSelection(grid), "Current cell alone is not a selection.");
        Require(GridSelectionScope.MatchesRows(grid, Array.Empty<Row>()),
            "Explicit empty scope must remain valid without selecting an anchor.");
        Require(GridSelectionScope.RestoreCell(grid, b, first), "Valid cell restore failed.");
        Require(GridSelectionScope.RestoreCell(grid, b, first) && grid.SelectedCells.Count == 1,
            "Repeated restoration must not duplicate a cell.");
        var staleEqualRow = new Row("B");
        var staleCell = new DataGridCellInfo(staleEqualRow, first);
        Require(GridSelectionScope.IsCurrentRow(grid, b) &&
            !GridSelectionScope.IsCurrentRow(grid, staleEqualRow),
            "Command membership must use the current row instance, not value equality.");
        Require(!GridSelectionScope.ContainsCell(grid, staleCell),
            "An equal row from another snapshot is not the selected row.");
        Require(GridSelectionScope.RestoreCurrentCell(grid, b, first) &&
            ReferenceEquals(grid.CurrentCell.Item, b) && grid.CurrentCell.Column == first,
            "Current cell must restore the exact visible row and column.");
        Require(!GridSelectionScope.RestoreCurrentCell(grid, staleEqualRow, first) &&
            ReferenceEquals(grid.CurrentCell.Item, b),
            "Equal foreign row must not replace the current cell.");
        Require(!GridSelectionScope.RestoreCurrentCell(grid, b, new DataGridTextColumn()) &&
            !GridSelectionScope.RestoreCurrentCell(grid, b, null),
            "Foreign or absent column cannot restore the current cell.");
        var visibleCapture = GridSelectionScope.CaptureVisibleCells<Row>(grid);
        Require(visibleCapture.Length == 1 && ReferenceEquals(visibleCapture[0].Item, b) &&
            visibleCapture[0].Column == first,
            "Shared capture must preserve exact cell reference and column.");
        Require(!GridSelectionScope.RestoreCell(grid, staleEqualRow, first),
            "An equal row from another snapshot must not be added.");
        Require(!GridSelectionScope.SelectSingleCell(grid, staleCell) &&
            grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, b),
            "A stale target must not clear or move the real selection.");
        Require(!GridSelectionScope.RestoreResolvedCells(grid,
            new[] { new DataGridCellInfo(a, first), new DataGridCellInfo(c, first) },
            () => !grid.SelectedCells.Contains(new DataGridCellInfo(a, first))) &&
            grid.SelectedCells.Count == 2 && grid.SelectedCells.Contains(new DataGridCellInfo(a, first)) &&
            !grid.SelectedCells.Contains(new DataGridCellInfo(c, first)),
            "A retired restore must preserve the first accepted cell and not add the next cell.");
        grid.SelectedCells.Remove(new DataGridCellInfo(a, first));
        Require(!GridSelectionScope.RestoreResolvedCells(grid,
            Array.Empty<DataGridCellInfo>(), () => false),
            "An empty retired restore must not authorize viewport publication.");
        Require(GridSelectionScope.RestoreResolvedCells(grid,
            new[] { staleCell, new DataGridCellInfo(b, first) }, () => true) &&
            grid.SelectedCells.Count == 1,
            "Shared restore must reject foreign rows and preserve existing cells.");
        var oldCell = new DataGridCellInfo(b, first);
        var supersedingCell = new DataGridCellInfo(c, first);
        GridSelectionScope.ReplaceResolvedCellsAndCurrent(grid, new[] { supersedingCell }, oldCell,
            () => grid.SelectedCells.Contains(oldCell));
        Require(!grid.SelectedCells.Contains(oldCell) && !grid.SelectedCells.Contains(supersedingCell),
            "A paste selection retired by its first removal must not publish the remaining cells.");
        Require(GridSelectionScope.RestoreCell(grid, b, first), "Restore old test selection.");
        var captured = GridSelectionScope.CaptureCells<Row>(grid, row => row.Name == "B" ? 2L : 1L);
        var replacement = new Row("B2");
        grid.ItemsSource = new[] { a, replacement, c };
        GridSelectionScope.RestoreCells(grid, new[] { a, replacement, c }, captured,
            row => ReferenceEquals(row, replacement) ? 2L : 1L);
        Require(grid.SelectedCells.Count == 1 &&
            ReferenceEquals(grid.SelectedCells[0].Item, replacement) && grid.SelectedCells[0].Column == first,
            "Refresh must restore the exact column on the replacement row.");
        var duplicate = new Row("B3");
        grid.ItemsSource = new[] { replacement, duplicate, c };
        GridSelectionScope.RestoreCells(grid, new[] { replacement, duplicate, c }, captured, _ => 2L);
        Require(grid.SelectedCells.Count == 0, "Ambiguous identity must not restore any cell.");
        Require(GridSelectionScope.RestoreCellsAndCurrent(grid, new[] { replacement, duplicate, c },
            captured, _ => 2L, 2L, first) is null,
            "Ambiguous identity must not restore the keyboard anchor.");
        grid.ItemsSource = new[] { a, b, c };
        var scans = 0;
        var restoredAnchor = GridSelectionScope.RestoreCellsAndCurrent(grid,
            new[] { a, b, c }.Select(row => { scans++; return row; }),
            captured, row => ReferenceEquals(row, b) ? 2L : 1L, 2L, second);
        Require(ReferenceEquals(restoredAnchor, b) && scans == 3 &&
            ReferenceEquals(grid.CurrentCell.Item, b) && grid.CurrentCell.Column == second &&
            grid.SelectedCells.Count == 1 && grid.SelectedCells[0].Column == first,
            "Selection and current anchor must share one identity scan and retain independent columns.");
        var keyedAnchor = GridSelectionScope.RestoreKeyedCellsAndCurrent(grid, new[] { a, b, c },
            new[] { (("system", 2L), (DataGridColumn)first) },
            row => ReferenceEquals(row, b) ? ("system", 2L) : ("position", 2L),
            (("system", 2L), second));
        Require(ReferenceEquals(keyedAnchor, b) && grid.SelectedCells.Count == 1 &&
            ReferenceEquals(grid.SelectedCells[0].Item, b),
            "Composite keys must distinguish sections and positions with equal numeric IDs.");
        Require(GridSelectionScope.RestoreKeyedCellsAndCurrent(grid, mustNotScan(),
            new[] { (("system", 2L), (DataGridColumn)first) },
            row => ("system", 2L), (("system", 2L), second), isCurrent: () => false) is null,
            "Retired owner must not enumerate or change selection.");
        IEnumerable<Row> mustNotScan() => Enumerable.Range(0, 1).Select<int, Row>(_ =>
            throw new InvalidOperationException("Retired owner scan"));
        var state = GridSelectionScope.CaptureState<Row>(grid, row => ReferenceEquals(row, b) ? 2L : 1L);
        Require(state.Cells.Length == 1 && state.Cells[0].Id == 2L && state.Cells[0].Column == first &&
            state.CurrentId == 2L && state.Column == second,
            "Shared state must capture selection and current cell independently.");
        grid.UnselectAllCells();
        Require(GridSelectionScope.RestoreCellsAndCurrent(grid, new[] { new Row("B") },
            captured, _ => 2L, 2L, first) is null && grid.SelectedCells.Count == 0,
            "An equal row in a detached candidate list must never become selected.");
        var anchorOnly = GridSelectionScope.CaptureState<Row>(grid, row => ReferenceEquals(row, b) ? 2L : 1L);
        Require(anchorOnly.Cells.Length == 0 && anchorOnly.CurrentId == 2L && anchorOnly.Column == second,
            "Current cell alone must never become selected cells in the captured state.");
        grid.SelectedCells.Add(new DataGridCellInfo(a, first));
        var mustNotEnumerate = Enumerable.Range(0, 1).Select<int, Row>(_ =>
            throw new InvalidOperationException("Empty capture must not scan visible rows."));
        GridSelectionScope.RestoreCells(grid, mustNotEnumerate, [], _ => 1L);
        Require(grid.SelectedCells.Count == 0, "Empty capture must clear the rebound selection.");
        var newSnapshotRow = new Row("new snapshot");
        IEnumerable<Row> RetiredCandidates()
        {
            yield return b;
            grid.ItemsSource = new[] { newSnapshotRow };
            grid.SelectedCells.Add(new DataGridCellInfo(newSnapshotRow, first));
            yield return c;
        }
        Require(GridSelectionScope.RestoreCellsAndCurrent(grid, RetiredCandidates(),
            captured, row => ReferenceEquals(row, b) ? 2L : 1L, 2L, first) is null &&
            grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, newSnapshotRow),
            "A retired restore must not clear a selection on the new snapshot.");
        grid.ItemsSource = new[] { a, b, c };
        Require(GridSelectionScope.SelectRows(grid, new[] { a, b }), "Group selection failed.");
        Require(grid.SelectedCells.Count == 4 &&
            GridSelectionScope.Rows(grid).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(new object[] { a, b }),
            "Group selection must select all visible columns on just the requested rows.");
        grid.UnselectAllCells();
        second.Visibility = Visibility.Collapsed;
        Require(!GridSelectionScope.RestoreCell(grid, c, second), "Hidden column must not be restored.");
        Require(!GridSelectionScope.RestoreCurrentCell(grid, c, second),
            "Hidden column must not become CurrentCell.");
        Require(GridSelectionScope.CaptureVisibleCells<Row>(grid).All(cell => cell.Column == first),
            "Hidden column must not appear in the shared capture.");
        grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        grid.SelectedItems.Clear();
        grid.SelectedItems.Add(c);
        Require(GridSelectionScope.IsSelectedRow(grid, c) &&
            !GridSelectionScope.IsSelectedRow(grid, new Row("C")),
            "FullRow command selection must reject equal foreign instances.");
        Require(GridSelectionScope.Rows(grid).SequenceEqual(new object[] { c }, ReferenceEqualityComparer.Instance),
            "Existing FullRow command scopes must remain unchanged.");
        Require(GridSelectionScope.MatchesRows(grid, new[] { c }) &&
            !GridSelectionScope.MatchesRows(grid, new[] { new Row("C") }),
            "FullRow commands must use the exact same instance guard.");
        grid.SelectedItems.Add(a);
        var orderedRows = grid.SelectedItems.Cast<Row>().ToArray();
        Require(orderedRows.Length == 2 && GridSelectionScope.MatchesRows(grid, orderedRows) &&
            !GridSelectionScope.MatchesRows(grid, orderedRows.Reverse().ToArray()),
            "FullRow recheck must preserve the order of exact selected instances.");
        // Summary restores the anchor first; Materials restores it last.
        // Move rows in the same list from CurrentCellChanged, not a new source.
        foreach (var currentFirst in new[] { true, false })
        {
            grid.SelectionUnit = DataGridSelectionUnit.Cell;
            var live = new System.Collections.ObjectModel.ObservableCollection<Row>(new[] { a, b, c });
            grid.ItemsSource = live;
            grid.UpdateLayout();
            grid.CurrentCell = new DataGridCellInfo(a, first);
            grid.UnselectAllCells();
            var changed = false;
            void MoveDuringAnchor(object? sender, EventArgs e)
            {
                grid.CurrentCellChanged -= MoveDuringAnchor;
                changed = true;
                live.Move(2, 1);
            }
            grid.CurrentCellChanged += MoveDuringAnchor;
            var requested = new DataGridCellInfo(c, first);
            var completed = GridSelectionScope.RestoreResolvedCells(grid, new[] { requested }, () => true,
                new DataGridCellInfo(b, first), currentFirst);
            grid.CurrentCellChanged -= MoveDuringAnchor;
            Require(changed && ReferenceEquals(grid.ItemsSource, live) && !completed,
                "A same-source reset during the anchor must retire the restore before scrolling.");
            if (currentFirst)
                Require(!grid.SelectedCells.Contains(requested),
                    "An anchor-first callback must not reselect the old target after the move.");
        }
        grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        grid.ItemsSource = new[] { a, b, c };
        grid.UpdateLayout();
        var replacementDuringOwnerCheck = new[] { b, c, a };
        var ownerChecks = 0;
        var restored = GridSelectionScope.RestoreResolvedRows(grid, Array.Empty<Row>(), b, null, null, () =>
        {
            if (++ownerChecks != 2) return true;
            grid.ItemsSource = replacementDuringOwnerCheck;
            grid.SelectedItem = c;
            return true;
        });
        Require(!restored && ownerChecks == 2 && ReferenceEquals(grid.ItemsSource, replacementDuringOwnerCheck) &&
            ReferenceEquals(grid.SelectedItem, c),
            "An owner callback that rebinds the same row instances must not lose the new selection.");
        grid.ItemsSource = new[] { a, b, c };
        grid.SelectedItem = a;
        var replacementDuringRetarget = new[] { c, a, b };
        void OnRetargetUnselect(object sender, SelectionChangedEventArgs e)
        {
            grid.SelectionChanged -= OnRetargetUnselect;
            grid.ItemsSource = replacementDuringRetarget;
            grid.SelectedItem = c;
        }
        grid.SelectionChanged += OnRetargetUnselect;
        Require(!GridSelectionScope.SelectSingleRow(grid, b) &&
            ReferenceEquals(grid.ItemsSource, replacementDuringRetarget) && ReferenceEquals(grid.SelectedItem, c),
            "A grid rebound during row retargeting must keep its own selection.");
        // A large mounted FullRow restore consumes only its local reference
        // set; never select a foreign value-equal row or lose its exact anchor.
        var largeLiveRows = Enumerable.Range(0, 40).Select(i => new Row("large " + i)).ToArray();
        var foreign = new Row(largeLiveRows[0].Name);
        var requestedRows = largeLiveRows.Take(34).Append(foreign).ToArray();
        grid.ItemsSource = largeLiveRows;
        grid.UpdateLayout();
        grid.UnselectAll();
        Require(GridSelectionScope.RestoreResolvedRows(grid, requestedRows, largeLiveRows[0], largeLiveRows[1], first, () => true) &&
            ReferenceEquals(grid.SelectedItem, largeLiveRows[0]) && ReferenceEquals(grid.CurrentCell.Item, largeLiveRows[1]) &&
            ReferenceEquals(grid.CurrentCell.Column, first) && grid.SelectedItems.Count == 34 &&
            grid.SelectedItems.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(largeLiveRows.Take(34)),
            "Large resolved-row restore must preserve only exact live rows and its keyboard anchor.");
        // Captured WPF cells include the old source index. Reordering the same
        // collection must not select the new occupant of that index.
        grid.SelectionUnit = DataGridSelectionUnit.Cell;
        var batch = new EstimateGridRowUpdates.BatchRows<Row>([a, b, c]);
        grid.ItemsSource = batch;
        grid.CurrentCell = new DataGridCellInfo(c, first);
        grid.UnselectAllCells();
        grid.SelectedCells.Add(new DataGridCellInfo(c, first));
        var capturedLiveCells = GridSelectionScope.CaptureVisibleCells<Row>(grid);
        var anchorBefore = grid.CurrentCell;
        grid.UnselectAllCells();
        grid.CurrentCell = default;
        batch.ReplaceSnapshot([a, c, b]); // c: 2 -> 1; b now occupies 2
        Require(GridSelectionScope.RestoreResolvedCells(grid, capturedLiveCells, () => true, anchorBefore) &&
            ReferenceEquals(grid.ItemsSource, batch) && ReferenceEquals(grid.CurrentCell.Item, c) &&
            grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, c) &&
            grid.SelectedCells[0].Column == first,
            "An exact selection moving from index 2 to 1 must not select the new row at index 2.");
        CheckDeletePreviewSelection(grid, a, b, c, first, second);
        CheckLargeViewport(grid, first);
        host.Close();
        Console.WriteLine("Grid selection scope checks passed (no SQL).");
    }

    private static void CheckDeletePreviewSelection(DataGrid grid, Row a, Row b, Row c,
        DataGridColumn first, DataGridColumn second)
    {
        // Real FullRow WPF control, no SQL. In both historical ABA cases the
        // old selected-row test passes, but the newer focus owns the rollback.
        grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        grid.ItemsSource = new[] { a, b, c };
        second.Visibility = Visibility.Visible;
        grid.UpdateLayout();
        void SelectA()
        {
            grid.SelectedItem = a;
            grid.CurrentCell = new DataGridCellInfo(a, first);
        }
        SelectA();
        using (var watch = new EstimateView.DeletePreviewSelectionWatch(grid))
        {
            Require(watch.IsCurrent, "Unchanged preview selection can restore the deleted rows.");
            grid.CurrentCell = new DataGridCellInfo(a, second);
            Require(GridSelectionScope.MatchesRows(grid, new[] { a }) && !watch.IsCurrent,
                "Changing the active column must not restore the superseded deletion selection.");
            SelectA();
            Require(GridSelectionScope.MatchesRows(grid, new[] { a }) && !watch.IsCurrent,
                "Returning to the original cell does not restore ownership of the old selection.");
        }
        using (var watch = new EstimateView.DeletePreviewSelectionWatch(grid))
        {
            Require(watch.IsCurrent, "A fresh selection capture must not inherit a prior watch's change.");
            grid.SelectedItem = b;
            SelectA();
            Require(GridSelectionScope.MatchesRows(grid, new[] { a }) && !watch.IsCurrent,
                "An intervening selection cannot be erased by returning to the same exact rows.");
        }
        using (var watch = new EstimateView.DeletePreviewSelectionWatch(grid))
        {
            Require(watch.IsCurrent, "Unchanged selection after a fresh capture is still current.");
            watch.Dispose();
            Require(!watch.IsCurrent, "A retired preview watcher must never offer restoration.");
        }
        grid.UnselectAll();
        grid.CurrentCell = default;
        using (var watch = new EstimateView.DeletePreviewSelectionWatch(grid))
        {
            Require(!GridSelectionScope.HasSelection(grid) && watch.IsCurrent,
                "A preview with no surviving selected rows may restore its original selection when untouched.");
            SelectA();
            grid.UnselectAll();
            grid.CurrentCell = default;
            Require(!GridSelectionScope.HasSelection(grid) && !watch.IsCurrent,
                "A newer selection that returns to the empty state still supersedes the pending deletion.");
        }
        grid.SelectionUnit = DataGridSelectionUnit.Cell;
        second.Visibility = Visibility.Collapsed;
    }

    private sealed class CountedView(System.Collections.IList rows) : ListCollectionView(rows)
    {
        internal int Passes;
        protected override System.Collections.IEnumerator GetEnumerator()
        {
            Passes++;
            return base.GetEnumerator();
        }
    }

    private static void CheckLargeViewport(DataGrid grid, DataGridColumn column)
    {
        grid.SelectionUnit = DataGridSelectionUnit.Cell;
        var rows = Enumerable.Range(1, 2601).Select(i => new Row($"R{i}")).ToArray();
        var view = new CountedView(rows);
        grid.ItemsSource = view;
        var targets = rows.TakeLast(48).Select(row => (row.Name, column)).ToArray();
        var anchor = rows[^1];
        Row? Restore() => GridSelectionScope.RestoreKeyedCellsAndCurrent(grid, targets,
            (Row row) => row.Name, (anchor.Name, column), currentFirst: true);
        Require(ReferenceEquals(Restore(), anchor), "A late viewport anchor must be restored.");
        int before = view.Passes;
        Require(ReferenceEquals(Restore(), anchor) && view.Passes - before == 1 &&
            grid.SelectedCells.Count == targets.Length && grid.SelectedCells.All(cell =>
                rows.TakeLast(48).Any(row => ReferenceEquals(cell.Item, row))) &&
            ReferenceEquals(grid.CurrentCell.Item, anchor),
            "48 selected rows of 2601 must be resolved from the current view in one pass.");

        // CurrentCellChanged may synchronously install an equal-looking row from
        // another visit. Never select any of the retired 48 cells after that.
        grid.CurrentCell = new DataGridCellInfo(rows[0], column);
        var replacement = new[] { new Row(anchor.Name) };
        bool moved = false;
        void Rebind(object? _, EventArgs __)
        {
            grid.CurrentCellChanged -= Rebind;
            moved = true;
            grid.ItemsSource = replacement;
            var cell = new DataGridCellInfo(replacement[0], column);
            if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
        }
        grid.CurrentCellChanged += Rebind;
        var abandoned = Restore();
        grid.CurrentCellChanged -= Rebind;
        Require(moved && abandoned is null && ReferenceEquals(grid.ItemsSource, replacement) &&
            grid.SelectedCells.Count == 1 && ReferenceEquals(grid.SelectedCells[0].Item, replacement[0]),
            "A rebound viewport must keep the new exact selection.");
    }

    private sealed record Row(string Name);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

// The existing five stock checks opt in to one strict, no-SQL focus witness.
// A positive selection never substitutes for an unobserved keyboard focus.
internal sealed class A1358FocusWitness
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_A1358_STRICT_FOCUS") == "1";
    internal static string OfflineConnection() =>
        @"Data Source=np:\\.\pipe\gmc-no-db-" + Guid.NewGuid().ToString("N") +
        ";Initial Catalog=master;Integrated Security=true;Connect Timeout=1;ConnectRetryCount=0";
    private readonly DataGrid grid;
    private readonly object source, row;
    private readonly DataGridColumn column;
    private readonly System.Windows.IInputElement focused;
    private readonly string panel;
    private readonly int mountedCount;
    private A1358FocusWitness(DataGrid grid, object source, object row, DataGridColumn column,
        System.Windows.IInputElement focused, string panel)
    {
        (this.grid, this.source, this.row, this.column, this.focused, this.panel) =
            (grid, source, row, column, focused, panel);
        mountedCount=grid.Items.Count;
    }
    private static void Need(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("A1358 " + message); }
    internal static void VerifyAdmission() { if (Enabled) RequireIsolation(); }
    internal static IDisposable? EnterPrivateProfile() => Enabled ? new PrivateProfile() : null;
    private sealed class PrivateProfile : IDisposable
    {
        private readonly string? estimate=EstimateUiSettings.CheckProfileDirectory, table=TableColumnMenu.TestProfileDirectory;
        private readonly string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gmc-a1358-"+Guid.NewGuid().ToString("N"));
        internal PrivateProfile()
        {
            RequireIsolation(); System.IO.Directory.CreateDirectory(path);
            EstimateUiSettings.CheckProfileDirectory=path; TableColumnMenu.TestProfileDirectory=path;
        }
        public void Dispose()
        {
            EstimateUiSettings.CheckProfileDirectory=estimate; TableColumnMenu.TestProfileDirectory=table;
            System.IO.Directory.Delete(path,true);
        }
    }
    private static void RequireIsolation()
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1" &&
             string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")),
             "strict focus requires private desktop and no SQL target");
    }
    private static IEnumerable<DataGridCell> Cells(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is DataGridCell cell) yield return cell;
            foreach (var nested in Cells(child)) yield return nested;
        }
    }
    private static bool Selected(DataGrid grid, object row, DataGridColumn column) =>
        ReferenceEquals(grid.CurrentCell.Item, row) && ReferenceEquals(grid.CurrentCell.Column, column) &&
        (grid.SelectionUnit == DataGridSelectionUnit.FullRow
            ? ReferenceEquals(grid.SelectedItem, row)
            : grid.SelectedCells.Any(c => ReferenceEquals(c.Item, row) && ReferenceEquals(c.Column, column)));
    internal static A1358FocusWitness? Capture(DataGrid grid, object row, DataGridColumn column, string panel)
    {
        if (!Enabled) return null;
        RequireIsolation();
        var source = grid.ItemsSource;
        grid.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);
        var window = Window.GetWindow(grid);
        window?.UpdateLayout();
        Need(source is not null && ReferenceEquals(source,grid.ItemsSource) && grid.IsLoaded && grid.IsEnabled && grid.IsVisible &&
            grid.Items.Cast<object>().Any(item=>ReferenceEquals(item,row)) && column.Visibility==Visibility.Visible &&
            window is not null && window.IsVisible,
            $"{panel} mounted selectable guard source={source is not null} loaded={grid.IsLoaded} enabled={grid.IsEnabled} visible={grid.IsVisible} column={column.Visibility} window={window?.IsVisible}");
        grid.CurrentCell = new DataGridCellInfo(row, column);
        if (grid.SelectionUnit == DataGridSelectionUnit.FullRow) grid.SelectedItem = row;
        else if (!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        grid.ScrollIntoView(row, column);
        DataGridCell? cell=null;
        // Realize the existing product cell before one focus attempt, never
        // force another read/hold the tail/restart editor or re-focus after it.
        for(int i=0;i<6 && cell is null;i++)
        {
            window!.UpdateLayout(); grid.UpdateLayout();
            grid.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Loaded);
            if(!ReferenceEquals(source,grid.ItemsSource)) break;
            var mounted=grid.ItemContainerGenerator.ContainerFromItem(row) as DataGridRow;
            if(mounted is null || !ReferenceEquals(mounted.Item,row)) continue;
            for(DependencyObject? node=column.GetCellContent(mounted);node is not null;node=System.Windows.Media.VisualTreeHelper.GetParent(node))
                if(node is DataGridCell found)
                {
                    if(found.IsLoaded && found.IsVisible && found.IsEnabled && found.Focusable &&
                        ReferenceEquals(found.Column,column) && ReferenceEquals(found.DataContext,row) &&
                        mounted.IsAncestorOf(found)) cell=found;
                    break;
                }
        }
        Need(cell is not null,$"{panel} real cell NOT_REALIZED row={grid.ItemContainerGenerator.ContainerFromItem(row) is DataGridRow} content={column.GetCellContent(row) is not null} column={column.DisplayIndex} source_exact={ReferenceEquals(source,grid.ItemsSource)}");
        window!.Activate();
        cell!.Focus();
        grid.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
        var focus = System.Windows.Input.Keyboard.FocusedElement;
        Need(ReferenceEquals(grid.ItemsSource, source) && Selected(grid,row,column) &&
             focus is not null && cell.IsKeyboardFocusWithin && grid.IsKeyboardFocusWithin,
             panel + " keyboard focus NOT_EXERCISED");
        return new(grid, source!, row, column, focus!, panel);
    }
    internal void Retained(string phase)
    {
        Need(ReferenceEquals(grid.ItemsSource, source) && Selected(grid,row,column) &&
             ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, focused) && grid.IsKeyboardFocusWithin &&
             Cells(grid).Any(c => ReferenceEquals(c.Column,column) && ReferenceEquals(c.DataContext,row) && c.IsKeyboardFocusWithin),
             panel + " " + phase + " lost actual source/cell/focus");
        Need(!phase.Contains("opening-tail",StringComparison.Ordinal) || grid.Items.Count>mountedCount,
            $"{panel} tail not observed after actual focus {mountedCount}->{grid.Items.Count}");
        Console.WriteLine($"A1358_FOCUS_PASS panel={panel} phase={phase} current=true selection=true focus=OBSERVED same_source=true mounted={mountedCount}->{grid.Items.Count}");
    }
    internal void Rebuilt(Func<object,long> identity, string phase)
    {
        var current = grid.CurrentCell.Item;
        Need(current is not null && identity(current)==identity(row) && Selected(grid,current,column) &&
            grid.IsKeyboardFocusWithin && Cells(grid).Any(c=>ReferenceEquals(c.Column,column) &&
                ReferenceEquals(c.DataContext,current) && c.IsKeyboardFocusWithin),
            panel + " " + phase + " lost rebuilt logical cell/keyboard focus");
        Console.WriteLine($"A1358_FOCUS_PASS panel={panel} phase={phase} current=true selection=true focus=OBSERVED logical_key=true");
    }
    private sealed record Keyed(long Key, string Name);
    internal static void CheckCommonGuards()
    {
        if (!Enabled) return;
        RequireIsolation();
        var a = new Keyed(1,"a");
        var b = new Keyed(2,"b");
        var grid = new DataGrid { AutoGenerateColumns=false, SelectionUnit=DataGridSelectionUnit.Cell,
            CanUserAddRows=false, ItemsSource=new[] {a,b} };
        var first = new DataGridTextColumn { Header="first" };
        var second = new DataGridTextColumn { Header="second" };
        grid.Columns.Add(first); grid.Columns.Add(second);
        using var host = new GmcSmeta.App.Checks.ViewportColumnFitChecks.Host();
        host.Layout(grid);
        var b2=new Keyed(2,"rebuilt"); grid.ItemsSource=new[] {a,b2}; host.Layout(grid);
        var selected=new[]{(2L,(DataGridColumn)first)};
        var current=(2L,(DataGridColumn)second);
        var resolved=GridSelectionScope.RestoreKeyedCellsAndCurrent(grid, new[]{a,b2}, selected, x=>x.Key,current);
        Need(ReferenceEquals(resolved,b2) && ReferenceEquals(grid.CurrentCell.Item,b2) &&
            ReferenceEquals(grid.CurrentCell.Column,second) && grid.SelectedCells.Count==1 &&
            ReferenceEquals(grid.SelectedCells[0].Item,b2) && ReferenceEquals(grid.SelectedCells[0].Column,first),
            "common unique key/current/selection did not resolve");
        var dup=new Keyed(2,"ambiguous"); grid.ItemsSource=new[]{b2,dup}; host.Layout(grid);
        Need(GridSelectionScope.RestoreKeyedCellsAndCurrent(grid,new[]{b2,dup},selected,x=>x.Key,current) is null &&
            grid.SelectedCells.Count==0,"common ambiguous key was restored");
        var fresh=new Keyed(3,"fresh"); grid.ItemsSource=new[]{fresh}; host.Layout(grid);
        grid.CurrentCell=new DataGridCellInfo(fresh,first);
        if(!grid.SelectedCells.Contains(grid.CurrentCell)) grid.SelectedCells.Add(grid.CurrentCell);
        Need(GridSelectionScope.RestoreKeyedCellsAndCurrent(grid,new[]{b2},selected,x=>x.Key,current,
            isCurrent:()=>false) is null && Selected(grid,fresh,first),"common retired callback displaced new source");
        Console.WriteLine("A1358_KEY_GUARDS_PASS unique=true ambiguous_refused=true retired_source_preserved=true");
    }
}
