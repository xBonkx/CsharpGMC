using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Use the native writer's scope limit, not a smaller UI-only row cap.
    private const int MaxMaterialsOrderPreviewRows = EstimateDragPlan.MaxPositions;

    private sealed record MaterialsOrderBasis(EstimateDocument Estimate, SqlSectionIdentity Identity,
        DataGrid Grid, ObservableCollection<MaterialsRow> PublishedRows, MaterialsRow[] Section, MaterialsRow[] Selection,
        Func<bool> OwnerCurrent, Func<bool> DragCurrent);

    private bool MaterialsOrderEnabled =>
        _scopedFeedKinds?.Contains(SqlPositionOrderCommand.FixtureKind) == true &&
        _materialsFeedKinds?.Contains(SqlPositionOrderCommand.FixtureKind) == true &&
        (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id is null &&
        _scopedStructureIdentity is { Kind: "kp", Locked: false, StageOf: null, AgreementId: null,
            BaseContractId: null, AnnexNumber: "", Schema32Fixture: true };

    private bool ScopedMaterialsOrderReady => MaterialsOrderEnabled && ScopedMaterialsDragReady && !_materialsBusy &&
        _materialsPendingOrder is not { IsDisplayed: true };

    private MaterialsOrderBasis? CaptureMaterialsOrder(MaterialsRow[] selection)
    {
        if (!ScopedMaterialsOrderReady || selection.Length is < 1 or >= MaxMaterialsOrderPreviewRows ||
            selection.Any(row => row is { IsGroup: true } or { IsSub: true } or { IsWork: true } or
                { HasChildren: true } or { IsSystemHeader: true } ||
                row.Source is not { ParentId: null, IsAreaSummary: false }) ||
            MaterialsGrid is not { ItemsSource: ObservableCollection<MaterialsRow> published } grid ||
            !GridSelectionScope.MatchesRows(grid, selection) ||
            _scopedStructureIdentity is not { } identity || _estimate is not { } estimate ||
            _materialsData is not { } data || _scopedReadNonce is not { } nonce ||
            Window.GetWindow(this) is not { } window) return null;
        var system = selection[0].SystemId;
        if (system is <= 0 or > int.MaxValue || selection.Any(row => row.SystemId != system)) return null;
        var section = published.Where(row => row.SystemId == system && !row.IsSystemHeader)
            .Take(MaxMaterialsOrderPreviewRows + 1).ToArray();
        // Reject hidden positions, components and group rows. Do not infer
        // their placement from the visible neighbours on a filtered grid.
        if (section.Length > MaxMaterialsOrderPreviewRows || selection.Length >= section.Length ||
            !section.ToHashSet(ReferenceEqualityComparer.Instance).IsSupersetOf(selection) ||
            section.Any(row => row.IsGroup || row.IsSub || row.HasChildren ||
                row.Source is not { ParentId: null, IsAreaSummary: false } || row.Source.Id != row.PositionId) ||
            !section.Select(row => row.Source).SequenceEqual(data.Positions.Where(p => p.SystemId == system)) ||
            published.FirstOrDefault(row => row.SystemId == system && row.IsSystemHeader) is not { IsExpanded: true } header ||
            section.Any(row => !ReferenceEquals(row.Parent, header))) return null;

        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var revision = _materialsRevision;
        var owner = _scopedCursor;
        var displayed = _scopedMaterialsCursor;
        var observed = _scopedFeedCursor;
        var materialObserved = _materialsFeedObserved;
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        bool OwnerCurrent() => ScopedMaterialsDragViewCurrent && MaterialsOrderEnabled &&
            ReferenceEquals(grid, MaterialsGrid) && header.IsExpanded && ReferenceEquals(window, Window.GetWindow(this)) &&
            nonce == _scopedReadNonce && session == _scopedSession && connection == _sqlConnectionString &&
            revision == _materialsRevision && visit == _materialsFeedVisit && load == _materialsLoadVersion &&
            order == _materialsOrderVersion && identity == _scopedStructureIdentity && ReferenceEquals(estimate, _estimate) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(displayed, _scopedMaterialsCursor) &&
            ReferenceEquals(displayed, _materialsFeedBasis) && ReferenceEquals(observed, _scopedFeedCursor) &&
            ReferenceEquals(materialObserved, _materialsFeedObserved) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(data, _materialsKpPublished);
        bool DragCurrent() => OwnerCurrent() && !_materialsBusy && !_scopedWritePending &&
            ReferenceEquals(grid.ItemsSource, published) && GridSelectionScope.MatchesRows(grid, selection);
        return DragCurrent() ? new(estimate, identity, grid, published, section, selection, OwnerCurrent, DragCurrent) : null;
    }

    private interface IMaterialsOrderPreview { bool IsDisplayed { get; } }

    private sealed record MaterialsOrderPreview(MaterialsOrderBasis Basis,
        ObservableCollection<MaterialsRow> Rows, GridViewportOffsets? Viewport,
        DataGridCellInfo[] Cells, DataGridCellInfo? Anchor, int First) : IMaterialsOrderPreview
    {
        public bool IsDisplayed => ReferenceEquals(Basis.Grid.ItemsSource, Rows);
    }

    private IMaterialsOrderPreview? _materialsPendingOrder;

    private MaterialsOrderPreview? CreateMaterialsOrderPreview(MaterialsOrderBasis basis, IReadOnlyList<long> requested)
    {
        var first = basis.PublishedRows.IndexOf(basis.Section[0]);
        if (first < 0 || !basis.PublishedRows.Skip(first).Take(basis.Section.Length).SequenceEqual(basis.Section)) return null;
        var originals = basis.Section.ToDictionary(row => row.PositionId);
        if (requested.Count != basis.Section.Length || !requested.ToHashSet().SetEquals(originals.Keys)) return null;
        var grid = basis.Grid;
        return new(basis, basis.PublishedRows, GridViewportOffsets.Capture(grid),
            GridSelectionScope.CaptureVisibleCells<MaterialsRow>(grid),
            GridSelectionScope.IsCurrentVisibleCell(grid, grid.CurrentCell) ? grid.CurrentCell : null, first);
    }

    private static void ApplyMaterialsOrder(MaterialsOrderPreview preview, IReadOnlyList<long> requested)
    {
        if (!preview.IsDisplayed || !preview.Basis.OwnerCurrent()) return;
        var rows = preview.Rows;
        var first = preview.First;
        var numbers = rows.Skip(first).Take(requested.Count).Select(row => row.Num).ToArray();
        var destinations = requested.Select((id, i) => (id, index: first + i)).ToDictionary(x => x.id, x => x.index);
        var selected = preview.Basis.Selection.OrderBy(row => destinations[row.PositionId]).ToArray();
        // Both directions preserve the relative order of moved and untouched rows.
        // This only moves selected rows, including when restoring a noncontiguous selection.
        void Move(IEnumerable<MaterialsRow> sequence, bool left)
        {
            foreach (var row in sequence)
            {
                if (!preview.IsDisplayed || !preview.Basis.OwnerCurrent()) return;
                var source = rows.IndexOf(row);
                var destination = destinations[row.PositionId];
                if (source >= 0 && (left ? source > destination : source < destination))
                    rows.Move(source, destination);
            }
        }
        Move(selected, left: true);
        Move(selected.Reverse(), left: false);
        for (var i = 0; i < requested.Count; i++)
        {
            if (!preview.IsDisplayed || !preview.Basis.OwnerCurrent()) return;
            if (rows[first+i].Num == numbers[i]) continue;
            rows[first+i].Num = numbers[i];
            rows[first+i].NotifyOrderNumber();
        }
    }

    private static void RestoreMaterialsOrderSelection(MaterialsOrderPreview preview, Func<bool> current)
    {
        var grid = preview.Basis.Grid;
        // A Move may temporarily drop WPF cells. Never replace a different selection.
        var selected = preview.Basis.Selection.ToHashSet<object>(ReferenceEqualityComparer.Instance);
        if (!current() || !GridSelectionScope.Rows(grid).All(selected.Contains)) return;
        if (GridSelectionScope.RestoreResolvedCells(grid, preview.Cells, current, preview.Anchor))
            preview.Viewport?.RestoreDeferred(grid, current);
    }

    private async Task ReorderMaterialsSectionAsync(MaterialsDrag source, MaterialsOrderBasis basis, long? after)
    {
        var shown = basis.Section.Select(row => row.PositionId).ToArray();
        if (MaterialsSectionOrder.Plan(shown, source.Roots, after) is not { } requested ||
            CreateMaterialsOrderPreview(basis, requested) is not { } preview ||
            !MaterialsDragCurrent(source) || !basis.DragCurrent() || _scopedReadNonce is not { } nonce)
            return;
        var session = _scopedSession;
        var system = checked((int)basis.Selection[0].SystemId);
        var preparing = true;
        PendingCellOutcome? observedOutcome = null;
        bool Current() => ReferenceEquals(_materialsPendingOrder, preview) && preview.IsDisplayed && basis.OwnerCurrent();
        var selected = basis.Selection.ToHashSet<object>(ReferenceEqualityComparer.Instance);
        bool SelectionCurrent() => selected.SetEquals(GridSelectionScope.Rows(basis.Grid));
        void Complete(PendingCellOutcome outcome)
        {
            observedOutcome = outcome;
            if (outcome != PendingCellOutcome.Rejected || !ReferenceEquals(_materialsPendingOrder, preview)) return;
            _materialsPendingOrder = null;
            // Do not touch a different document/tab or its newer projection.
            // Rejection restores only this exact still-visible temporary list.
            if (!preview.IsDisplayed || !basis.OwnerCurrent()) return;
            ApplyMaterialsOrder(preview, basis.Section.Select(row => row.PositionId).ToArray());
            RestoreMaterialsOrderSelection(preview, () => basis.OwnerCurrent() && preview.IsDisplayed);
        }

        try
        {
            _materialsPendingOrder = preview;
            // This flag blocks another cost-tab edit while native preparation
            // is on the worker. The common FIFO takes over after handoff.
            _materialsBusy = true;
            _scopedWritePending = true;
            ApplyMaterialsOrder(preview, requested);
            RestoreMaterialsOrderSelection(preview, Current);

            var prepared = await Task.Run(() =>
            {
                var original = SqlPositionOrderOriginal.FromDisplayed(basis.Identity, basis.Estimate, system);
                if (original.SystemStageSource is not null || original.Entries.Any(e => e.ParentId is not null ||
                        e.StageSource is not null || e.Outside == true) ||
                    !original.Entries.OrderBy(e => e.Order).ThenBy(e => e.Id).Select(e => e.Id).SequenceEqual(shown))
                    throw new SqlWriteDependencyException("Изменился исходный порядок или состав раздела.");
                var command = SqlPositionOrderCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                    Guid.NewGuid(), requested);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _materialsBusy = false;
            _scopedWritePending = false;
            preparing = false;
            if (!Current() || !SelectionCurrent())
                throw new SqlWriteDependencyException("Материалы или выделение изменились. Порядок не отправлен.");
            // The drag loop has already ended here. Only the exact preview
            // and its frozen document still authorize admission. SQL, receipt,
            // undo and authoritative readback all reuse the position-order path.
            await SubmitScopedEstimateAsync(prepared, "Перестановка материалов", "order", "",
                recoveryPositions: source.Roots,
                ownerBeforeAdmission: () => Current() && SelectionCurrent(),
                cellOutcome: Complete);
            // Confirmed or uncertain stays temporary until the ordinary
            // publication replaces ItemsSource. No replay or fake rollback.
        }
        catch (Exception ex)
        {
            if (observedOutcome is PendingCellOutcome.Confirmed or PendingCellOutcome.Uncertain)
            {
                if (Current()) SetStatus("Порядок требует сверки. Не повторяйте перенос; нажмите F5. " + ex.Message, true);
                return;
            }
            Complete(PendingCellOutcome.Rejected);
            if (basis.OwnerCurrent()) throw;
        }
        finally
        {
            if (preparing)
            {
                _materialsBusy = false;
                _scopedWritePending = false;
            }
        }
    }
}
