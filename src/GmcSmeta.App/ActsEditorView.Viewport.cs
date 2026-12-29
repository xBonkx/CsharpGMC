using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private readonly record struct ViewportKey(string Connection, int Document, long Act);
    internal readonly record struct RowKey(bool Section, long Id);
    private sealed record CellKey(RowKey Row, DataGridColumn Column);
    private sealed record KeyedAnchor(RowKey Row, double Y);
    private sealed record ActViewport(double Vertical, double Horizontal, CellKey? Current, CellKey[] Selected,
        ActFilterState Filter, KeyedAnchor? CurrentAnchor, KeyedAnchor? TopAnchor,
        SortDescription[] Sort);
    private readonly Dictionary<ViewportKey, ActViewport> _actViewports = new();
    private const int ViewportCapacity = 8;
    private const int SelectionCapacity = 4096;

    private static RowKey? ViewRowKey(object? item) => item switch
    {
        KsRowVm { IsSection: true, SystemId: > 0 } section => new(true, section.SystemId),
        KsRowVm { IsSection: false, PositionId: > 0 } position => new(false, position.PositionId),
        _ => null
    };

    private sealed class ActGridOpening(long generation, SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor? cursor,
        Func<bool> visitCurrent, string revision, long actId, int contractId)
    {
        internal readonly long Generation = generation;
        internal readonly SqlServerActs.ActSheetData Sheet = sheet;
        internal readonly SqlWriteFeedCursor? Cursor = cursor;
        internal readonly string Revision = revision;
        internal readonly long ActId = actId;
        internal readonly int ContractId = contractId;
        internal readonly Func<bool> VisitCurrent = visitCurrent;
        internal readonly Stack<Action> Undo = new();
        internal ObservableCollection<KsRowVm>? Source;
        internal bool Retain, Closing, Interacted;
        internal OpeningActView? Projection;
        internal Func<bool>? PresentationCurrent;
        internal GridViewportOffsets? InteractionOffsets;
        internal GridViewportOffsets.ReferenceAnchors? InteractionAnchors;
    }

    private ActGridOpening? _openingGrid;

    internal sealed record OpeningActView(int[] Ordinals, Predicate<object> Filter,
        SortDescription[] Sort, CultureInfo Culture, int Budget)
    {
        internal void Configure(ICollectionView view)
        {
            using (view.DeferRefresh())
            {
                view.Culture = Culture;
                view.Filter = Filter;
                view.SortDescriptions.Clear();
                foreach (var descriptor in Sort) view.SortDescriptions.Add(descriptor);
            }
        }
    }

    internal static OpeningActView PrepareOpeningActView(IReadOnlyList<KsRowVm> rows,
        SqlServerActs.ActSheetData sheet, string[] words, bool onlyAct, bool rest, bool restOutside,
        SortDescription[] sort, CultureInfo? culture, int budget, RowKey? savedTop, CancellationToken token = default)
    {
        // ActGrid.Items can report null before binding. Both WPF views require a non-null culture.
        culture ??= CultureInfo.CurrentCulture;
        // The hierarchical membership pass already has the exact matched row
        // and its canonical ordinal. A sorted opening must not scan the full
        // canonical source again to collect or locate those same candidates.
        var filteredSort = sort.Length != 0 && (words.Length != 0 || onlyAct || rest || restOutside);
        var matchingRows = filteredSort ? new List<KsRowVm>() : null;
        var matchingOrdinals = filteredSort ? new List<int>() : null;
        var filter = BuildActRowFilter(rows, sheet.Systems, words, onlyAct, rest, restOutside,
            filteredSort ? (ordinal, row) => { matchingRows!.Add(row); matchingOrdinals!.Add(ordinal); } : null, token);
        if (sort.Length == 0)
        {
            // The final source stays canonical. Bind only needs the measured prefix
            // of its filtered view, not a second WPF view or every matching ordinal.
            var ordinals = new List<int>(Math.Min(rows.Count, budget));
            var seeking = savedTop.HasValue;
            for (int i = 0; i < rows.Count; ++i)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[i];
                if (!filter(row)) continue;
                if (seeking && ViewRowKey(row) == savedTop)
                {
                    ordinals.Clear();
                    seeking = false;
                }
                // While seeking, retain the first page in case the anchor vanished
                // or no longer matches. Never retain the intervening rows.
                if (ordinals.Count < budget) ordinals.Add(i);
                if (!seeking && ordinals.Count == budget) break;
            }
            return new(ordinals.ToArray(), filter, sort, culture, budget);
        }
        // This detached WPF view uses the very same sort semantics as ActGrid.
        // No financial recalculation or parallel sorting implementation.
        System.Collections.IList candidates = matchingRows is not null ? matchingRows :
            rows is System.Collections.IList source ? source : rows.Where(row => filter(row)).ToList();
        token.ThrowIfCancellationRequested();
        var view = new ListCollectionView(candidates) { Culture = culture };
        using (view.DeferRefresh())
            foreach (var descriptor in sort) view.SortDescriptions.Add(descriptor);
        token.ThrowIfCancellationRequested();
        var start = 0;
        if (savedTop is { } top)
            for (var i = 0; i < view.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (ViewRowKey(view.GetItemAt(i)) == top) { start = i; break; }
            }

        // Bind needs canonical ordinals for just the first sorted viewport.
        // The tail comes from rows itself, not from this temporary sorted view.
        var page = new int[Math.Min(budget, view.Count - start)];
        var slots = new Dictionary<KsRowVm, int>(page.Length);
        for (var i = 0; i < page.Length; i++) slots.Add((KsRowVm)view.GetItemAt(start + i), i);
        for (var i = 0; slots.Count != 0; i++)
        {
            token.ThrowIfCancellationRequested();
            var row = matchingRows is not null ? matchingRows[i] : rows[i];
            if (slots.Remove(row, out var slot)) page[slot] = matchingOrdinals?[i] ?? i;
        }
        return new(page, filter, sort, culture, budget);
    }

    private void ClearOpeningActRows()
    {
        if (_openingGrid is not { Closing: false } opening) return;
        opening.Closing = true;
        try
        {
            if (!opening.Retain && _sheet is null)
            {
                EditorRoot.Visibility = Visibility.Collapsed;
                EditorRoot.IsEnabled = false;
                if (_loadingAct) ActLoadingPanel.Visibility = Visibility.Visible;
            }
            while (opening.Undo.TryPop(out var release)) release();
        }
        finally { _openingGrid = null; }
    }

    internal bool CompleteOpeningActRows(long generation, SqlServerActs.ActSheetData? sheet, SqlWriteFeedCursor? cursor,
        ObservableCollection<KsRowVm>? source, string revision = "")
    {
        if (_openingGrid is not { } opening || opening.Generation != generation) return false;
        opening.Retain = ReferenceEquals(opening.Sheet, sheet) && ReferenceEquals(opening.Cursor, cursor) &&
            (cursor is not null || !string.IsNullOrEmpty(revision) && opening.Revision == revision) && source is not null && ReferenceEquals(opening.Source, source) && ReferenceEquals(source, ActGrid.ItemsSource);
        var keepLiveView = opening.Retain && opening.Interacted;
        ClearOpeningActRows();
        if (keepLiveView && opening.InteractionOffsets is { } offsets && opening.InteractionAnchors is { } anchors)
            offsets.RestoreReferenceAnchorDeferred(ActGrid, anchors, () => generation == _actLoadGeneration &&
                IsLoaded && IsVisible && ReferenceEquals(_sheet, sheet) && ReferenceEquals(_rows, source) &&
                ReferenceEquals(ActGrid.ItemsSource, source) && opening.PresentationCurrent?.Invoke() != false);
        return keepLiveView;
    }

    internal async Task<ObservableCollection<KsRowVm>?> OfferActGridAsync(long generation,
        SqlServerActs.ActSheetData sheet, SqlWriteFeedCursor? cursor, IReadOnlyList<KsRowVm> prefix,
        Func<bool> current, Func<bool> visitCurrent, Func<Task<IReadOnlyList<KsRowVm>>> complete,
        string revision = "", long actId = 0, OpeningActView? projected = null, Func<bool>? presentationCurrent = null,
        ActFooter? linkedFooter = null)
    {
        if (prefix.Count == 0 || !current() || ActGrid.ItemsSource is not null || _openingGrid is not null) return null;
        // Only the real table is interactive. The chrome still represents an unpublished
        // act: neither display old labels/tiles nor allow commands through the parent.
        var chrome = EditorRoot.Children.Cast<UIElement>().Where(child => !ReferenceEquals(child, ActGrid)).ToArray();
        if (chrome.Any(child => child.ReadLocalValue(IsEnabledProperty) != DependencyProperty.UnsetValue)) return null;
        var opening = _openingGrid = new ActGridOpening(generation, sheet, cursor, visitCurrent, revision,
            actId > 0 ? actId : sheet.NativeOwner?.Act ?? 0, _contractId)
        { Projection = projected, PresentationCurrent = presentationCurrent };
        bool Active() => ReferenceEquals(opening, _openingGrid) && !opening.Closing;
        try
        {
            foreach (var child in chrome)
            {
                if (!Active()) return null;
                var wasVisible = child.Visibility == Visibility.Visible;
                opening.Undo.Push(() =>
                {
                    if (wasVisible && child.Visibility == Visibility.Hidden) child.SetCurrentValue(VisibilityProperty, Visibility.Visible);
                    child.ClearValue(IsEnabledProperty);
                });
                child.SetCurrentValue(IsEnabledProperty, false);
                if (!Active()) return null;
                if (wasVisible) child.SetCurrentValue(VisibilityProperty, Visibility.Hidden);
            }
            if (!Active()) return null;
            var readOnly = ActGrid.IsReadOnly;
            var sort = ActGrid.CanUserSortColumns;
            opening.Undo.Push(() =>
            {
                ActGrid.SetCurrentValue(DataGrid.IsReadOnlyProperty, readOnly);
                ActGrid.SetCurrentValue(DataGrid.CanUserSortColumnsProperty, sort);
            });
            ActGrid.SetCurrentValue(DataGrid.IsReadOnlyProperty, true);
            if (!Active()) return null;
            ActGrid.SetCurrentValue(DataGrid.CanUserSortColumnsProperty, false);
            if (!Active()) return null;
            EditorRoot.IsEnabled = true;
            async Task<IReadOnlyList<KsRowVm>> Complete()
            {
                var source = opening.Source!;
                bool Owns() => Active() && current() && ReferenceEquals(ActGrid.ItemsSource, source);
                if (Owns())
                {
                    EditorRoot.Visibility = Visibility.Visible;
                    if (!Owns()) return await complete();
                    ActLoadingPanel.Visibility = Visibility.Collapsed;
                    if (!Owns()) return await complete();
                    // Do not publish a header, editor, signature action or a SQL owner early.
                    // Expose only the canonical compact line, after the exact owned sheet
                    // and collection agree. The normal handoff restores the user's tile mode.
                    if (linkedFooter is { } footer && cursor is { IsPartial:false } &&
                        sheet.NativeOwner == (footer.Act.ContractId, footer.Act.Id) &&
                        footer.Act.ContractId == _contractId && footer.Act.Id == opening.ActId &&
                        footer.Totals.Id == _contractId)
                    {
                        opening.Undo.Push(() =>
                        {
                            if (!opening.Retain && _sheet is null)
                            {
                                TotLine.Text = "";
                                TotLine.Visibility = Visibility.Collapsed;
                            }
                        });
                        SelectionQty.Visibility = Visibility.Collapsed;
                        if (!Owns()) return await complete();
                        ActTotalsStrip.Visibility = Visibility.Visible;
                        if (!Owns()) return await complete();
                        RenderActTotalsLine(footer, Owns);
                        if (!Owns()) return await complete();
                    }
                    if (projected is not null)
                    {
                        ActGrid.UpdateLayout();
                        if (!Owns()) return await complete();
                        GridViewportOffsets.FindScrollViewer(ActGrid)?.ScrollToVerticalOffset(0);
                    }
                    if (source.Count != 0 && !OpeningGridRows.TryTrimToViewport(ActGrid, source,
                        Owns, displayOrder: projected is not null) && Active())
                        ClearOpeningActRows();
                }
                return await complete();
            }
            void Interacted()
            {
                opening.Interacted = true;
                if (projected is null) return;
                // Input happens before the next background portion. Remember
                // the actual anchor after its normal keyboard/mouse handling.
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (!Active() || !current() || !ReferenceEquals(ActGrid.ItemsSource, opening.Source)) return;
                    opening.InteractionOffsets = GridViewportOffsets.Capture(ActGrid);
                    opening.InteractionAnchors = GridViewportOffsets.CaptureReferenceAnchors(ActGrid,
                        ActGrid.CurrentCell.IsValid ? ActGrid.CurrentCell.Item : null, item => ViewRowKey(item) is not null);
                }));
            }
            void Configure(ICollectionView view)
            {
                projected!.Configure(view);
                foreach (var column in ActGrid.Columns)
                {
                    if (!Active() || !current() || !ReferenceEquals(ActGrid.ItemsSource, opening.Source)) return;
                    column.SortDirection = projected.Sort.Where(s => s.PropertyName == column.SortMemberPath)
                        .Select(s => (ListSortDirection?)s.Direction).FirstOrDefault();
                }
            }
            if (await OpeningGridRows.Bind(ActGrid, prefix, () => Active() && current(), opening.Undo,
                Complete, () => opening.Retain, stillOwned: () => Active() && visitCurrent(),
                measuredPrefix: projected?.Budget, mounted: source => opening.Source = source,
                interacted: Interacted, projectedOrder: projected?.Ordinals,
                configure: projected is null ? null : Configure))
                return opening.Source;
        }
        catch
        {
            if (Active()) ClearOpeningActRows();
            throw;
        }
        if (Active()) ClearOpeningActRows();
        return null;
    }

    private void ClearActViewports() => _actViewports.Clear();

    private void RememberActViewport()
    {
        if (_building || _contractId <= 0 || !ActGrid.IsVisible || GridEditInteraction.HasLayoutBlockingEdit(ActGrid)) return;
        long act;
        // Switching away during a checked first frame must remember the
        // actual native act ID, not an earlier published/requested selection.
        if (_loadingAct && _sheet is null && _openingGrid is { Closing: false, Source: not null } opening &&
            opening.Generation == _actLoadGeneration && opening.ContractId == _contractId && opening.VisitCurrent() &&
            ReferenceEquals(ActGrid.ItemsSource, opening.Source) && ActGrid.IsReadOnly &&
            (opening.Cursor is { IsPartial: false } && opening.Sheet.NativeOwner == ((long)_contractId, opening.ActId) ||
             opening.Cursor is null && _scopedReadNonce is null && !string.IsNullOrEmpty(opening.Revision)) &&
            opening.ActId > 0)
            act = opening.ActId;
        else
        {
            if (_loadingAct || _sheet is null || _rows is null || !ReferenceEquals(ActGrid.ItemsSource, _rows) ||
                _actId <= 0 || _publishedActId != _actId) return;
            act = _actId;
        }
        var key = new ViewportKey(_connectionString, _contractId, act);
        CellKey? Cell(DataGridCellInfo cell) => cell.IsValid &&
            cell.Column is { Visibility: Visibility.Visible } column &&
            ViewRowKey(cell.Item) is { } row ? new CellKey(row, column) : null;
        var current = GridSelectionScope.IsCurrentVisibleCell(ActGrid, ActGrid.CurrentCell)
            ? Cell(ActGrid.CurrentCell) : null;
        var selected = ActGrid.SelectedCells.Count <= SelectionCapacity
            ? GridSelectionScope.CaptureVisibleCells<KsRowVm>(ActGrid).Select(Cell).OfType<CellKey>().ToArray()
            : Array.Empty<CellKey>();
        var offsets = GridViewportOffsets.Capture(ActGrid);
        var anchors = GridViewportOffsets.CaptureReferenceAnchors(ActGrid,
            current is not null ? ActGrid.CurrentCell.Item : null, item => ViewRowKey(item) is not null);
        static KeyedAnchor? Keyed(GridViewportOffsets.ReferenceAnchor? anchor) =>
            anchor is { } a && ViewRowKey(a.Item) is { } row ? new(row, a.Y) : null;
        _actViewports.Remove(key);
        if (_actViewports.Count >= ViewportCapacity)
            _actViewports.Remove(_actViewports.Keys.First());
        _actViewports[key] = new ActViewport(offsets?.Vertical ?? 0,
            offsets?.Horizontal ?? 0, current, selected, CaptureActFilter(),
            Keyed(anchors?.Current), Keyed(anchors?.Top), ActGrid.Items.SortDescriptions.ToArray());
    }

    private void RestoreActViewport(long generation)
    {
        var key = new ViewportKey(_connectionString, _contractId, _actId);
        if (_rows is not { } source || !_actViewports.TryGetValue(key, out var saved)) return;
        var sheet = _sheet;
        bool SameFilter() => CaptureActFilter() == saved.Filter;
        bool IsCurrent() => generation == _actLoadGeneration && IsLoaded && ActGrid.IsVisible && SameFilter() &&
            _connectionString == key.Connection && _contractId == key.Document && _actId == key.Act &&
            _publishedActId == key.Act && ReferenceEquals(_sheet, sheet) && ReferenceEquals(_rows, source) &&
            ReferenceEquals(ActGrid.ItemsSource, source) && !GridEditInteraction.HasPendingEdit(ActGrid) &&
            GridEditInteraction.EditingCellContent(ActGrid) is null;
        if (!IsCurrent()) return;
        // Composite section/position IDs remain separate even when equal
        // numerically. One unique-key lookup serves selection and both anchors.
        var wanted = saved.Selected.Select(cell => cell.Row).ToHashSet();
        if (saved.Current is { } active) wanted.Add(active.Row);
        if (saved.CurrentAnchor is { } currentAnchor) wanted.Add(currentAnchor.Row);
        if (saved.TopAnchor is { } topAnchor) wanted.Add(topAnchor.Row);
        var byKey = GridRestoreIdentity.FindUnique(ActGrid.Items.OfType<KsRowVm>().Where(row => !ActSameGroupRowCollapsed(row)), wanted,
            row => ViewRowKey(row) ?? default);
        DataGridCellInfo? current = saved.Current is { } cell && byKey.TryGetValue(cell.Row, out var item) &&
            cell.Column.Visibility == Visibility.Visible && ActGrid.Columns.Contains(cell.Column)
            ? new DataGridCellInfo(item, cell.Column) : null;
        if (!GridSelectionScope.TryReplaceResolvedCellsAndCurrent(ActGrid,
            saved.Selected.Where(selected => byKey.ContainsKey(selected.Row))
                .Select(selected => new DataGridCellInfo(byKey[selected.Row], selected.Column)),
            current, IsCurrent)) return;

        GridViewportOffsets.ReferenceAnchor? Resolve(KeyedAnchor? anchor) =>
            anchor is { } a && byKey.TryGetValue(a.Row, out var row) ? new(row, a.Y) : null;
        if (IsCurrent())
            new GridViewportOffsets(saved.Vertical, saved.Horizontal).RestoreReferenceAnchorDeferred(ActGrid,
                new(Resolve(saved.CurrentAnchor), Resolve(saved.TopAnchor)), IsCurrent);
    }
}
