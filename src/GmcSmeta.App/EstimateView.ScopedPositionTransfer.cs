using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedPositionTransferPreparing;

    private sealed class ScopedTransferSelectionWatch : IDisposable
    {
        private readonly DataGrid _grid;
        private readonly INotifyCollectionChanged? _items;
        internal bool Changed { get; private set; }

        internal ScopedTransferSelectionWatch(DataGrid grid, bool watchItems = false)
        {
            _grid = grid;
            _grid.SelectionChanged += OnSelectionChanged;
            // A CollectionView can reset or replace rows without changing its
            // ItemsSource reference. A pointer gesture owns its original layout.
            if (watchItems) _items = _grid.Items;
            if (_items is not null) _items.CollectionChanged += OnItemsChanged;
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, _grid)) Changed = true;
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Changed = true;

        public void Dispose()
        {
            _grid.SelectionChanged -= OnSelectionChanged;
            if (_items is not null) _items.CollectionChanged -= OnItemsChanged;
        }
    }

    private bool ScopedPositionTransferVisitCurrent(long visit) =>
        !_detached && IsLoaded && EstimateTablePanel.IsVisible && visit == _scopedEstimateVisit;

    private bool ScopedPositionTransferContextReady(EstimateDocument snapshot) =>
        _scopedReadNonce is not null &&
        _scopedFeedKinds?.Contains(SqlPositionTransferCommand.FixtureKind) == true &&
        !snapshot.MoneyFromStages && !_inlineStagesOn &&
        _scopedStructureIdentity is { } identity && SqlPositionTransferOriginal.SupportsOwner(identity) &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady;

    private bool CanStartScopedPositionTransfer(IReadOnlyList<EditableEstimateRow> selection, bool allowAreaSummary = false) =>
        _estimate is { } snapshot && ScopedPositionTransferContextReady(snapshot) &&
        CommandSelectionCurrent(selection, allowAreaSummary) &&
        selection.Count > 0 && selection.All(row => !row.IsSystem && row.Id > 0);

    // The picker and worker both yield to the dispatcher. Pin the displayed
    // and observed feeds, the same table visit, and the exact selected rows.
    private Func<bool>? CaptureScopedPositionTransferOwner(EditableEstimateRow[] selection, bool allowAreaSummary = false)
    {
        if (!CanStartScopedPositionTransfer(selection, allowAreaSummary) || _estimate is not { } snapshot ||
            _scopedCursor is not { IsPartial: false } cursor || _scopedReadNonce is not { } nonce ||
            _scopedStructureIdentity is not { } identity || Window.GetWindow(this) is not { } window)
            return null;
        var observed = _scopedFeedCursor;
        if (observed is not null && !observed.IsCompletedContinuationOf(cursor)) return null;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var items = EstimateGrid.ItemsSource;
        return () => ScopedPositionTransferVisitCurrent(visit) && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(items, EstimateGrid.ItemsSource) &&
            session == _scopedSession && nonce == _scopedReadNonce &&
            connection == _sqlConnectionString && identity == _scopedStructureIdentity &&
            ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(observed, _scopedFeedCursor) &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() &&
            ReferenceEquals(snapshot, _estimate) && CommandSelectionCurrent(selection, allowAreaSummary);
    }

    private async Task MoveScopedPositionBlockAsync(long[] roots, long target, long? after,
        EditableEstimateRow[] selection, Func<bool>? ownerCurrent = null, bool allowAreaSummary = false)
    {
        if (_scopedPositionTransferPreparing) return;
        ownerCurrent ??= CaptureScopedPositionTransferOwner(selection, allowAreaSummary);
        if (ownerCurrent is null || !ownerCurrent() || _estimate is not { } snapshot ||
            _scopedStructureIdentity is not { } identity || _scopedReadNonce is not { } nonce) return;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var selectionBasis = selection.Select(row => (Id: (long)(row.Source.ParentPositionId ?? row.Id), row.Name)).ToArray();
        roots = roots.ToArray();
        using var selectionWatch = new ScopedTransferSelectionWatch(EstimateGrid);
        bool OwnerCurrent() => !selectionWatch.Changed && ownerCurrent();
        _scopedPositionTransferPreparing = true;
        try
        {
            // Prepare from the original displayed native data. The worker must
            // never read mutable grid rows or re-capture a different selection.
            var (prepared, preview, moneyPending, description) = await Task.Run(() =>
            {
                if (!selectionBasis.Select(row => row.Id).ToHashSet().SetEquals(roots))
                    throw new SqlWriteDependencyException("Выделение изменилось. Повторите перенос.");
                var original = SqlPositionTransferOriginal.FromDisplayed(identity, snapshot);
                var command = SqlPositionTransferCommand.CreateOwnedSchema32(nonce, original,
                    Guid.NewGuid(), session, Guid.NewGuid(), roots, target, after);
                var draft = SqlWriteExecutor.Prepare(command.Intent, command);
                var model = EstimateMovePreview.TryCreate(snapshot, roots, target, after, allowCrossSystem: true, out var pending);
                return (draft, model, pending, string.Join(", ", selectionBasis.Select(row => row.Name)));
            });
            if (!OwnerCurrent() || !CanStartScopedPositionTransfer(selection, allowAreaSummary))
            {
                if (ScopedPositionTransferVisitCurrent(visit))
                    SetStatus("Перенос не отправлен: смета или выделение изменились.", true);
                return;
            }
            var display = ScopedMoveDisplay(snapshot, preview, moneyPending, target);
            await SubmitScopedEstimateAsync(prepared,
                "Перенос позиций", "system_id", description,
                recoveryPositions: roots, ownerBeforeAdmission: OwnerCurrent,
                cellOutcome: display.Complete, displayAccepted: display.Begin);
        }
        catch (Exception ex)
        {
            if (ScopedPositionTransferVisitCurrent(visit)) SetStatus(ex.Message, true);
        }
        finally { _scopedPositionTransferPreparing = false; }
    }

    // The picker admits only one genuine m² root, the same source row as
    // drag/drop. Group projections and mixed selections do not opt in.
    private bool ScopedPickerIncludesAreaRoot(IReadOnlyList<EditableEstimateRow> selection) =>
        _isKp && !_doc.IsStage && !IsMovePickerPinned &&
        selection is [{ IsAreaSummary: true } row] && IsLiveDragRow(row);

    private bool CanStartScopedPositionTransferFromPicker(IReadOnlyList<EditableEstimateRow> selection) =>
        CanStartScopedPositionTransfer(selection, ScopedPickerIncludesAreaRoot(selection));

    private bool ScopedPickerAreaDestinationCurrent(long target, long? after)
    {
        if (RowViewIndex.FindSection(checked((int)target)) is not { } section || !IsLiveDragRow(section))
            return false;
        // Last root in the destination (or its header when empty) must be a
        // live drop target, not a row found only in the native graph.
        return after is null || RowViewIndex.ByPositionId.GetValueOrDefault(checked((int)after.Value)) is { } anchor &&
            anchor.Source.SystemId == target && anchor.Source.ParentPositionId is null && IsLiveDragRow(anchor);
    }

    private async Task MoveScopedPositionsFromPickerAsync()
    {
        if (_scopedPositionTransferPreparing || !GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            _estimate is not { } snapshot) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var allowAreaSummary = ScopedPickerIncludesAreaRoot(selection);
        if (!EstimateTablePanel.IsVisible ||
            CaptureScopedPositionTransferOwner(selection, allowAreaSummary) is not { } capturedOwner) return;
        var visit = _scopedEstimateVisit;
        using var selectionWatch = new ScopedTransferSelectionWatch(EstimateGrid);
        bool OwnerCurrent() => !selectionWatch.Changed && capturedOwner() &&
            (!allowAreaSummary || ScopedPickerIncludesAreaRoot(selection));
        var selectionBasis = selection.Select(row => (row.SortKey, Id: (long)(row.Source.ParentPositionId ?? row.Id))).ToArray();
        long[] roots;
        long target;
        long? after;
        _scopedPositionTransferPreparing = true;
        try
        {
            var pickerBasis = await Task.Run(() =>
            {
                var frozenRoots = selectionBasis.OrderBy(row => row.SortKey).Select(row => row.Id).Distinct().ToArray();
                var moving = frozenRoots.ToHashSet();
                var sources = new HashSet<int>();
                var sections = new List<(int Id, string Name)>();
                var lastBySystem = new Dictionary<long, long?>();
                foreach (var row in snapshot.Rows)
                {
                    if (row.IsSystem) sections.Add((row.SystemId, row.Name));
                    else if (moving.Contains(row.Id)) sources.Add(row.SystemId);
                    else if (row.ParentPositionId is null) lastBySystem[row.SystemId] = row.Id;
                }
                var choices = sections.Where(row => sources.Count != 1 || !sources.Contains(row.Id))
                    .Select(row => (Id: (long)row.Id, row.Name)).ToArray();
                return (frozenRoots, choices, lastBySystem);
            });
            if (!OwnerCurrent() || !CanStartScopedPositionTransferFromPicker(selection)) return;
            var targets = allowAreaSummary ? pickerBasis.choices.Where(choice =>
                ScopedPickerAreaDestinationCurrent(choice.Id, pickerBasis.lastBySystem.GetValueOrDefault(choice.Id))).ToArray()
                : pickerBasis.choices;
            if (targets.Length == 0) return;
            var picker = new SectionPickerDialog(targets) { Owner = Window.GetWindow(this) };
            if (picker.ShowDialog() != true || picker.SelectedSectionId is not long selectedTarget ||
                !targets.Any(item => item.Id == selectedTarget)) return;
            if (!OwnerCurrent() || !CanStartScopedPositionTransferFromPicker(selection))
            {
                if (ScopedPositionTransferVisitCurrent(visit))
                    SetStatus("Перенос не отправлен: смета или выделение изменились.", true);
                return;
            }
            roots = pickerBasis.frozenRoots;
            target = selectedTarget;
            after = pickerBasis.lastBySystem.GetValueOrDefault(target);
        }
        catch (Exception ex)
        {
            if (ScopedPositionTransferVisitCurrent(visit)) SetStatus(ex.Message, true);
            return;
        }
        finally { _scopedPositionTransferPreparing = false; }

        // The modal's original selection remains pinned during preparation
        // and through the shared FIFO's last pre-admission check.
        await MoveScopedPositionBlockAsync(roots, target, after, selection,
            () => OwnerCurrent() && (!allowAreaSummary || ScopedPickerAreaDestinationCurrent(target, after)),
            allowAreaSummary);
    }
}
