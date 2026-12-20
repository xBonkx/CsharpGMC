using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    private DateTime _snapshotDay;
    private bool _restoringBuySelection;
    private bool _applyingBuySnapshot;
    private int _buyViewportGeneration;
    private ObservableCollection<ProcurementPreviewRow>? _buyDisplay;
    private bool _buyDisplayGrouped;
    private BuyDisplayKey[] _buyDisplayKeys = Array.Empty<BuyDisplayKey>();
    private Dictionary<long, int>? _buyVisibleIndex;
    private Dictionary<long, int>? _buyRowIndex;

    private sealed record BuyFilterKey(string Category, string Systems, string? Supplier,
        string Search, bool OpenOnly, bool MissingCost, string Mode, string Sort);
    private BuyFilterKey? _publishedBuyFilter;
    private BuyFilterKey CurrentBuyFilter() => new(_activeCategory,
        string.Join(",", _selectedSystemIds.OrderBy(id => id)),
        (ProcurementSupplierFilter.SelectedItem as ProcurementSupplierFilterChoice)?.Key,
        ProcurementSearchBox.Text, _openOnly, _missingCost, _viewMode, _viewSort);

    // Keep this deliberately conservative: only unchanged view dependencies
    // can reuse a previous filter/group plan. Notes are not searched; prices
    // affect order only in cost sorts and membership in the missing-cost filter.
    internal static bool SameBuyPlanInputs(ProcurementPreviewRow old, ProcurementPreviewRow next,
        bool hasSearch, bool missingCost, string sort) =>
        old.PositionId == next.PositionId && old.SystemId == next.SystemId &&
        old.ParentSystemId == next.ParentSystemId && old.SystemName == next.SystemName &&
        old.BuyName == next.BuyName && old.Name == next.Name && old.Unit == next.Unit &&
        old.Supplier == next.Supplier && old.StatusCode == next.StatusCode &&
        old.Stage == next.Stage && old.Work == next.Work && old.Source == next.Source &&
        old.QuantityValue == next.QuantityValue && old.LastIssueDate == next.LastIssueDate &&
        old.OriginalIndex == next.OriginalIndex && old.FlagItems.SequenceEqual(next.FlagItems) &&
        (!hasSearch || (old.OrderRef == next.OrderRef && old.InvoiceRef == next.InvoiceRef &&
            old.Replacement == next.Replacement)) &&
        (!missingCost || string.IsNullOrWhiteSpace(old.CostPrice) == string.IsNullOrWhiteSpace(next.CostPrice)) &&
        (sort is not ("cost_up" or "cost_down") || old.CostValue == next.CostValue);

    private bool TryReuseBuyPlan(IReadOnlyList<(int Index, ProcurementPreviewRow Row)> replacements)
    {
        if (_buyDisplay is not { } display || _buyVisibleIndex is not { } visibleIndex ||
            visibleIndex.Count != display.Count || _buyDisplayKeys.Length != display.Count ||
            _publishedBuyFilter is null || _categoryRefreshPending ||
            _publishedBuyFilter != CurrentBuyFilter() ||
            BuyGrid.ItemsSource is not ListCollectionView view ||
            !ReferenceEquals(view.SourceCollection, display)) return false;
        var filter = _publishedBuyFilter;
        var hasSearch = ProcurementScopeFilter.PrepareSearch(filter.Search).Length > 0;
        if (!replacements.All(x => SameBuyPlanInputs(_allRows[x.Index], x.Row,
            hasSearch, filter.MissingCost, filter.Sort)))
            return false;
        // Validate every affected visible slot BEFORE touching either collection.
        // The index belongs to the last accepted membership/order/group plan.
        var visibleChanges = new List<(int Index, ProcurementPreviewRow Row)>();
        foreach (var (i, row) in replacements)
        {
            if (!visibleIndex.TryGetValue(row.PositionId, out var slot)) continue;
            if ((uint)slot >= (uint)display.Count ||
                !ReferenceEquals(display[slot], _allRows[i]) ||
                _buyDisplayKeys[slot] != BuyDisplayKey.Of(_allRows[i])) return false;
            visibleChanges.Add((slot, row));
        }
        foreach (var (i, row) in replacements)
        {
            var old = _allRows[i];
            row.GroupLabel = old.GroupLabel;
            row.GroupTitle = old.GroupTitle;
            row.GroupDisplayNumber = old.GroupDisplayNumber;
            row.GroupIdentity = old.GroupIdentity;
            _allRows[i] = row;
        }
        // A hidden update needs no selection, key, grouping or WPF work.
        if (visibleChanges.Count == 0)
        {
            StartupTrace.Sample("procurement_delta_hidden_plan", replacements.Count, display.Count);
            return true;
        }
        PublishBuyDisplayChange(view, () =>
        {
            foreach (var (slot, row) in visibleChanges)
                display[slot] = row;
        });
        StartupTrace.Sample("procurement_delta_reused_plan", replacements.Count, display.Count);
        return true;
    }

    internal readonly record struct BuyDisplayKey(long Id, string Label, string Identity,
        string Title, string Number)
    {
        public static BuyDisplayKey Of(ProcurementPreviewRow row) =>
            new(row.PositionId, row.GroupLabel, row.GroupIdentity,
                row.GroupTitle, row.GroupDisplayNumber);
    }

    internal static bool SameBuyRowReferences(IList<ProcurementPreviewRow> current,
        IReadOnlyList<ProcurementPreviewRow> next) => GridRowSequence.SameReferences(current, next);

    /// <summary>Update the current view in place only when its membership, order and groups agree.
    /// Otherwise rebuild from the in-memory projection, not from SQL.</summary>
    private void ApplyBuyDisplay(List<ProcurementPreviewRow> display, bool grouped)
    {
        // The planner mutates group captions on reused row objects. Compare
        // detached keys (including header title/number), not the mutated rows.
        var keys = display.Select(BuyDisplayKey.Of).ToArray();
        var currentView = BuyGrid.ItemsSource as ListCollectionView;
        var canReplace = _buyDisplay is not null && currentView is not null &&
            ReferenceEquals(currentView.SourceCollection, _buyDisplay) &&
            _buyDisplayGrouped == grouped && _buyDisplay.Count == display.Count &&
            _buyDisplayKeys.SequenceEqual(keys);

        // A no-op filter or a committed update outside the visible subset
        // must not clear selection, queue scrolling or start another history
        // request. Snapshot callers still explicitly reload history at the
        // newly accepted revision after this method returns.
        if (canReplace && SameBuyRowReferences(_buyDisplay!, display))
            return;

        var target = canReplace ? _buyDisplay! : new ObservableCollection<ProcurementPreviewRow>(display);
        var view = canReplace ? currentView! : new ListCollectionView(target);
        if (!canReplace && grouped)
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProcurementPreviewRow.GroupLabel)));

        PublishBuyDisplayChange(view, () =>
        {
            if (canReplace)
            {
                for (var i = 0; i < display.Count; i++)
                    if (!ReferenceEquals(target[i], display[i]))
                        target[i] = display[i];
            }
            else
            {
                // Publish plan metadata before the synchronous ItemsSource events.
                _buyDisplay = target;
                _buyDisplayGrouped = grouped;
                _buyDisplayKeys = keys;
                _buyVisibleIndex = GridRowSequence.UniqueIndices(keys, key => key.Id);
                BuyGrid.ItemsSource = view;
            }
        });
    }

    // Both sparse and structural publication use the same selection/viewport
    // lifecycle. Do not construct another full display merely to restore state.
    private void PublishBuyDisplayChange(ListCollectionView expectedView, Action publish)
    {
        var state = GridSelectionScope.CaptureState<ProcurementPreviewRow>(BuyGrid, row => row.PositionId);
        var viewport = GridViewportOffsets.Capture(BuyGrid) ?? new GridViewportOffsets(0, 0);
        var generation = ++_buyViewportGeneration;
        var attachment = _attachmentGeneration;
        var reload = _reloadGeneration;
        // The existing report visit counter also fences hide/show without unload.
        var visit = _controlExportVisibilityGeneration;
        bool CurrentView() => IsLoaded && BuyReadAdmissionCurrent &&
            generation == _buyViewportGeneration && attachment == _attachmentGeneration &&
            reload == _reloadGeneration && visit == _controlExportVisibilityGeneration &&
            ReferenceEquals(BuyGrid.ItemsSource, expectedView) &&
            ReferenceEquals(expectedView.SourceCollection, _buyDisplay) &&
            !GridEditInteraction.HasLayoutBlockingEdit(BuyGrid);

        var wasRestoring = _restoringBuySelection;
        _restoringBuySelection = true;
        try
        {
            publish();
            if (CurrentView())
                GridSelectionScope.RestoreKeyedCellsAndCurrent(BuyGrid, expectedView.OfType<ProcurementPreviewRow>(),
                    state.Cells, row => row.PositionId,
                    state.CurrentId is { } id && state.Column is { } column ? (id, column) : null,
                    isCurrent: CurrentView);
        }
        finally { _restoringBuySelection = wasRestoring; }

        if (!CurrentView()) return;
        // A nested current publication must not clear its caller's suppression.
        // Publish its live selection once the outer synchronous event has unwound.
        if (wasRestoring)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (CurrentView()) PublishBuySelection();
            }));
        else PublishBuySelection();
        if (CurrentView())
            viewport.RestoreDeferred(BuyGrid, () => IsVisible && CurrentView());
    }



    private async Task<bool> TryPatchCommittedBuyRowsAsync(IReadOnlyList<long> ids, string revision,
        Func<bool>? permitPublication = null, CellWriteBaseline? committedBaseline = null)
    {
        if (!LegacyBuyAdmissionCurrent || !IsLoaded || _needsReloadAfterAttach || ids.Count == 0 || ids.Count > SqlServerProcurement.MaxIncrementalBuyRows ||
            _snapshotDay != DateTime.Today ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false } ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var day = _snapshotDay;
        using var operationTiming = StartupTrace.BeginOperation();
        using var readTiming = StartupTrace.MeasureElapsed("procurement_delta_read");
        var rows = await Task.Run(() =>
            SqlServerProcurement.ReadChangedBuyRows(_connectionString, _contractId, ids, revision));
        if (!LegacyBuyAdmissionCurrent || !IsLoaded || attachment != _attachmentGeneration || generation != _reloadGeneration ||
            rows is null || _snapshotDay != day ||
            !SqlServerProcurement.CanPublishBuyDelta(ids, rows.Select(row => row.PositionId).ToArray(), day, DateTime.Today) ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false } ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
        readTiming?.Dispose();
        using var projectionTiming = StartupTrace.Measure("procurement_delta_prepare");
        if (!TryPrepareBuyReplacements(rows, ids.Count, out var replacements)) return false;
        // The inline queue may accept newer edits while SQL reads the checkpoint.
        // The caller can veto publication before we replace even one live row.
        if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
        if (permitPublication is not null && !permitPublication()) return false;
        projectionTiming?.Dispose();
        using var bindTiming = StartupTrace.Measure("procurement_delta_bind");
        _applyingBuySnapshot = true;
        try
        {
            PublishBuyReplacements(replacements);
            if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
                throw new InvalidOperationException("Не удалось опубликовать сверку закупок: открыт редактор.");
            _revision = revision;
            // A sparse read at the exact acknowledged revision can retain only
            // the evidence supplied by that transaction, never an older snapshot.
            _buyWriteBaseline = committedBaseline?.ContractId == _contractId ? committedBaseline : null;
            _buyWriteBaselineRevision = revision;
        }
        finally { _applyingBuySnapshot = false; }
        bindTiming?.Dispose();
        StartupTrace.Sample("procurement_delta_rows", ids.Count, _allRows.Count);
        if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
        return true;
    }

    private bool TryPrepareBuyReplacements(IReadOnlyList<SqlServerProcurement.BuyRow> rows, int count,
        out List<(int Index, ProcurementPreviewRow Row)> replacements)
    {
        // The full readback replaces the list and invalidates this index.
        // Incremental readback only replaces items at existing indices.
        var index = _buyRowIndex ??= GridRowSequence.UniqueIndices(_allRows, row => row.PositionId);
        replacements = new();
        if (index is null) return false;
        foreach (var row in rows)
        {
            if (row.Work || !index.TryGetValue(row.PositionId, out var i)) return false;
            var old = _allRows[i];
            if (old.SnapshotStructure != row.Structure ||
                old.SystemId != row.SystemId || old.ParentSystemId != row.ParentSystemId ||
                old.OutOfKp != row.OutOfKp || old.IsSub != (row.ParentPositionId is not null) ||
                old.SystemName != row.SystemName || old.EstimateName != row.Name) return false;
            replacements.Add((i, BuildBuyPreview(row, old.RowNumber, old.GroupNumber, old.OriginalIndex)));
        }
        return replacements.Count == count;
    }

    private void PublishBuyReplacements(IReadOnlyList<(int Index, ProcurementPreviewRow Row)> replacements)
    {
        if (GridEditInteraction.HasLayoutBlockingEdit(BuyGrid))
            throw new InvalidOperationException("Завершите редактирование строки и обновите закупки.");
        if (!TryReuseBuyPlan(replacements))
        {
            var suppliersChanged = replacements.Any(x => _allRows[x.Index].Supplier != x.Row.Supplier);
            var categoriesChanged = replacements.Any(x =>
                _allRows[x.Index].StatusCode != x.Row.StatusCode ||
                _allRows[x.Index].Work != x.Row.Work || _allRows[x.Index].Source != x.Row.Source ||
                !_allRows[x.Index].FlagItems.SequenceEqual(x.Row.FlagItems));
            foreach (var (i, row) in replacements) _allRows[i] = row;
            if (suppliersChanged || _buyCellSession is not null) RebuildScopeFilters();
            if (categoriesChanged || _categoryRefreshPending || _buyCellSession is not null) UpdateCategoryCounts();
            ApplyProcurementFilters();
        }
    }

    private async Task<bool> TryPatchScopedBuyRowsAsync(ScopedBuyPending pending)
    {
        // Structural removal also changes the remaining order, filters and
        // category counts. Publish a coherent full projection instead.
        if (pending.Command.Adapter is SqlServerProcurement.OwnedExtraDelete or SqlServerProcurement.OwnedExtraCreate
            or SqlServerProcurement.OwnedLinkedNoteCreate or SqlServerProcurement.OwnedFirstReceipt) return false;
        if (_applyingBuySnapshot || _scopedBuyNonce is not { } nonce || _scopedBuySnapshot is not { } basis ||
            _scopedBuyHistoryCursor is not { } observed || !IsLoaded || _needsReloadAfterAttach || _snapshotDay != DateTime.Today ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false } ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
        var ids = (pending.Command.Adapter switch
        {
            SqlProcurementFieldCommand scalar => scalar.PositionIds,
            SqlMaterialSupplierCreateCommand { IsProcurementAssignment: true } supplier => supplier.ProcurementPositionIds,
            SqlMixedCellWriteCommand mixed => mixed.OwnedLogicalKeys().Select(key => key.Id),
            SqlServerProcurement.OwnedSheetInvoiceWrite invoice => invoice.PositionIds,
            SqlServerProcurement.OwnedExtraEdit edit => new[] { edit.PositionId },
            _ => throw new InvalidOperationException("Неизвестная операция закупок.")
        }).Distinct().ToArray();
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var visit = _controlExportVisibilityGeneration;
        bool RecoveryVisitLost() => pending.JournalRecovery && (!IsVisible ||
            visit != _controlExportVisibilityGeneration || !ReferenceEquals(pending.Owner, Window.GetWindow(this)));
        if (RecoveryVisitLost()) return false;
        bool Superseded() => attachment != _attachmentGeneration || generation != _reloadGeneration ||
            !ReferenceEquals(basis, _scopedBuySnapshot) || !ReferenceEquals(pending, _pendingScopedBuy) ||
            !ReferenceEquals(observed, _scopedBuyHistoryCursor) || RecoveryVisitLost();
        var delta = await SqlServerProcurement.ReadBuyDeltaOwnedSchema32Async(_connectionString, nonce,
            _contractId, ids, observed, _snapshotDay, historyBasis: basis.Cursor);
        if (!IsLoaded || Superseded() ||
            _snapshotDay != DateTime.Today || delta is null ||
            BuyGrid.ItemsSource is not ListCollectionView { IsEditingItem: false } ||
            GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
        if (delta.HistoryDiscontinuity || !delta.ObservedCursor.IsCompletedContinuationOf(pending.Cursor))
        {
            // Exact own COMMIT is already confirmed; an incompatible journal
            // cannot be used for projection or Undo. Settle the known outcome
            // without repeating SQL, preserve the last admitted watermark and
            // let the owner close/reopen the workspace.
            _scopedBuySnapshot = null;
            _needsReloadAfterAttach = true;
            CompleteScopedBuyReadback(pending, continuation: false, matches: false);
            SetStatus("SQL подтвердил запись в прежней истории. Заново откройте закупки; не повторяйте запись.");
            return true;
        }
        if (!TryPrepareBuyReplacements(delta.Rows, ids.Length, out var replacements)) return false;
        var merged = SqlServerProcurement.TryMergeOwnedBuyDelta(basis, delta);
        if (merged is null) return false;
        var matches = RequireScopedBuyReadback(pending, merged);
        _applyingBuySnapshot = true;
        var published = false;
        try
        {
            PublishBuyReplacements(replacements);
            if (!IsLoaded || Superseded() || _snapshotDay != DateTime.Today ||
                GridEditInteraction.HasLayoutBlockingEdit(BuyGrid)) return false;
            _scopedBuySnapshot = merged;
            _scopedBuyHistoryCursor = delta.ObservedCursor;
            published = true;
        }
        finally
        {
            _applyingBuySnapshot = false;
            // Partial rebind must not authorize the old snapshot, but a
            // superseded visit must not revoke a newer owner's evidence.
            if (!published && !Superseded())
            {
                _scopedBuySnapshot = null;
                _needsReloadAfterAttach = true;
            }
        }
        CompleteScopedBuyReadback(pending, continuation: true, matches: matches);
        StartupTrace.Sample("procurement_scoped_delta_rows", ids.Length, _allRows.Count);
        if (MovementHistoryExpander?.IsExpanded == true) _ = LoadSelectedMovementHistoryAsync();
        return true;
    }

    private async Task RefreshCommittedBuyRowsAsync(IReadOnlyList<long> ids, string revision,
        bool forceFull = false, CellWriteBaseline? committedBaseline = null)
    {
        if (!IsLoaded)
        {
            _revision = "";
            _needsReloadAfterAttach = true;
            throw new InvalidOperationException("SQL-запись подтверждена, но окно закрыто до сверки. Не повторяйте запись.");
        }
        try
        {
            if (!forceFull && await TryPatchCommittedBuyRowsAsync(ids.Distinct().ToArray(), revision,
                committedBaseline: committedBaseline)) return;
        }
        catch (Exception)
        {
            // The write was already committed. Never repeat it because a display refresh failed.
            _revision = "";
        }
        StartupTrace.Sample("procurement_delta_fallback", ids.Count);
        try
        {
            if (!await ReloadAsync(preserveStatus: true))
                throw new InvalidOperationException("Снимок не опубликован: окно или запрос изменились.");
        }
        catch (Exception ex)
        {
            _revision = "";
            throw new InvalidOperationException("SQL-запись подтверждена, но не удалось перечитать закупки: " +
                ex.Message + ". Обновите таблицу, не повторяйте запись.", ex);
        }
    }
}
