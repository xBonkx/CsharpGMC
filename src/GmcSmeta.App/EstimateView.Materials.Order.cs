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
        DataGrid Grid, ObservableCollection<MaterialsRow> PublishedRows, MaterialsRow[] Section, MaterialsRow[] FullSection,
        MaterialsRow[] Selection, MaterialsRow[] Moving, bool Families,
        Func<bool> OwnerCurrent, Func<bool> DragCurrent, Func<bool> DisclosureCurrent);

    private bool MaterialsOrderEnabled =>
        _scopedFeedKinds?.Contains(SqlPositionOrderCommand.FixtureKind) == true &&
        _materialsFeedKinds?.Contains(SqlPositionOrderCommand.FixtureKind) == true &&
        (MaterialsSystemFilter?.SelectedItem as MatSystemOption)?.Id is null &&
        _scopedStructureIdentity is { } identity && SqlPositionOrderOriginal.SupportsMaterialsOrderOwner(identity) &&
        (identity.StageOf is null || _scopedArticleOriginal is
            { StageGroup: true, StageHasTarget: false, LegalHasActs: false, Locked.Value: false } stage &&
            stage.LegalOwner == identity);

    private bool ScopedMaterialsOrderReady => MaterialsOrderEnabled && ScopedMaterialsDragReady && !_materialsBusy &&
        _materialsPendingOrder is not { IsDisplayed: true };

    private MaterialsOrderBasis? CaptureMaterialsOrder(MaterialsRow[] selection)
    {
        if (!ScopedMaterialsOrderReady || selection.Length is < 1 or >= MaxMaterialsOrderPreviewRows ||
            selection.Any(row => row is { IsGroup: true } or { IsSub: true } or { IsWork: true } or
                { IsSystemHeader: true } ||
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
        // Section is the exact visible slice used for preview. The already
        // published canonical hierarchy owns every physical root and child,
        // even while its disclosure hides components from the grid.
        if (section.Length > MaxMaterialsOrderPreviewRows || selection.Length >= section.Length ||
            !section.ToHashSet(ReferenceEqualityComparer.Instance).IsSupersetOf(selection) ||
            published.FirstOrDefault(row => row.SystemId == system && row.IsSystemHeader) is not { IsExpanded: true } header)
            return null;
        var built=_materialsBuilt;
        var complete=built.Where(row=>row.SystemId==system && !row.IsSystemHeader)
            .Take(MaxMaterialsOrderPreviewRows+1).ToArray();
        if(complete.Length>MaxMaterialsOrderPreviewRows) return null;
        var families=complete.Any(row=>row.IsSub || row.HasChildren);
        // Same full projection and fold witness as the existing cross-section
        // preview. No hidden ID is inferred from a visible count or group.
        var collapsed=families ? CaptureTransferExpansion(published,null) : null;
        if (families ? !identity.StageOf.HasValue || collapsed is null ||
            !MatchesStageMaterialsFamilies(data,complete,header,system) :
            section.Any(row => row.IsGroup || row.IsSub || row.HasChildren ||
                row.Source is not { ParentId: null, IsAreaSummary: false } || row.Source.Id != row.PositionId) ||
            !section.Select(row => row.Source).SequenceEqual(data.Positions.Where(p => p.SystemId == system)) ||
            section.Any(row => !ReferenceEquals(row.Parent, header)) ||
            !section.SequenceEqual(complete,ReferenceEqualityComparer.Instance)) return null;
        var selectedIds=selection.Select(row=>row.PositionId).ToHashSet();
        var moving=families ? section.Where(row=>selectedIds.Contains(row.Source!.ParentId??row.PositionId)).ToArray() : selection;
        if (moving.Length>=section.Length) return null;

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
        bool DisclosureCurrent() => collapsed is null ||
            collapsed.SetEquals(built.Where(row=>row.HasChildren && !row.IsExpanded).Select(MaterialTransferKey));
        bool OwnerCurrent() => ScopedMaterialsDragViewCurrent && MaterialsOrderEnabled &&
            ReferenceEquals(built,_materialsBuilt) && ReferenceEquals(grid, MaterialsGrid) && header.IsExpanded && ReferenceEquals(window, Window.GetWindow(this)) &&
            nonce == _scopedReadNonce && session == _scopedSession && connection == _sqlConnectionString &&
            revision == _materialsRevision && visit == _materialsFeedVisit && load == _materialsLoadVersion &&
            order == _materialsOrderVersion && identity == _scopedStructureIdentity && ReferenceEquals(estimate, _estimate) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(displayed, _scopedMaterialsCursor) &&
            ReferenceEquals(displayed, _materialsFeedBasis) && ReferenceEquals(observed, _scopedFeedCursor) &&
            ReferenceEquals(materialObserved, _materialsFeedObserved) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(data, _materialsKpPublished);
        bool DragCurrent() => OwnerCurrent() && !_materialsBusy && !_scopedWritePending &&
            ReferenceEquals(grid.ItemsSource, published) && GridSelectionScope.MatchesRows(grid, selection);
        return DragCurrent() && DisclosureCurrent() ? new(estimate, identity, grid, published, section, complete, selection,
            moving, families, OwnerCurrent, DragCurrent, DisclosureCurrent) : null;
    }

    internal static bool MatchesStageMaterialsFamilies(CostMaterialsData data,MaterialsRow[] section,MaterialsRow header,long system)
    {
        var native=data.Positions.Where(row=>row.SystemId==system).Take(MaxMaterialsOrderPreviewRows+1).ToArray();
        if (native.Length>MaxMaterialsOrderPreviewRows || native.Length!=section.Length || native.Select(row=>row.Id).Distinct().Count()!=native.Length) return false;
        // Reuse the canonical Materials projection's root/child bands, not
        // raw rank order (historical child ranks can be interleaved).
        var bands=MaterialsProjection.KpBands.From(native,default);
        var expected=bands.Get(false,system).SelectMany(root=>new[]{root}.Concat(bands.Get(true,root.Id))).ToArray();
        if (expected.Length!=native.Length || !section.Select(row=>row.Source)
            .SequenceEqual(expected,ReferenceEqualityComparer.Instance)) return false;
        MaterialsRow? parent=null;
        foreach(var row in section)
        {
            if (row.IsGroup || row.IsWork || row.HasFact || row.Source is not { IsAreaSummary:false, NativeProcurementId:null } source ||
                source.Id!=row.PositionId || row.IsSub!=source.ParentId.HasValue) return false;
            if (row.IsSub)
            {
                if(parent is null || source.ParentId!=parent.PositionId || !ReferenceEquals(row.Parent,parent) ||
                    row.HasChildren || row.Num.Length!=0) return false;
            }
            else
            {
                var hasChildren=bands.Get(true,row.PositionId).Count!=0;
                if(!ReferenceEquals(row.Parent,header) || row.HasChildren!=hasChildren) return false;
                parent=row;
            }
        }
        return true;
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
        var numbers = rows.Skip(first).Take(requested.Count).Where(row=>!row.IsSub).Select(row => row.Num).ToArray();
        var destinations = requested.Select((id, i) => (id, index: first + i)).ToDictionary(x => x.id, x => x.index);
        var selected = preview.Basis.Moving.OrderBy(row => destinations[row.PositionId]).ToArray();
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
        var number=0;
        for (var i = 0; i < requested.Count; i++)
        {
            if (!preview.IsDisplayed || !preview.Basis.OwnerCurrent()) return;
            var row=rows[first+i];
            if(row.IsSub) continue;
            var next=numbers[number++];
            if (row.Num == next) continue;
            row.Num = next;
            row.NotifyOrderNumber();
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
        var shown = basis.FullSection.Select(row => row.PositionId).ToArray();
        var nativeRequested=basis.Families
            ? MaterialsSectionOrder.PlanFamilies(basis.FullSection.Select((row,i)=>new EstimateDragPlan.Position(
                row.PositionId,row.SystemId,row.Source!.ParentId,i)).ToArray(),source.Roots,after)
            : MaterialsSectionOrder.Plan(shown, source.Roots, after);
        if (nativeRequested is null) return;
        // Preview only the exact visible subset; native order always includes
        // collapsed components and their original relative child ranks.
        var visible=basis.Section.Select(row=>row.PositionId).ToHashSet();
        var requested=nativeRequested.Where(visible.Contains).ToArray();
        if (CreateMaterialsOrderPreview(basis, requested) is not { } preview ||
            !MaterialsDragCurrent(source) || !basis.DragCurrent() || !basis.DisclosureCurrent() || _scopedReadNonce is not { } nonce)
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
            if (!preview.IsDisplayed || !basis.OwnerCurrent() || !basis.DisclosureCurrent()) return;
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
                if (!original.MatchesMaterialsOrder(shown,basis.Families))
                    throw new SqlWriteDependencyException("Изменился исходный порядок или состав раздела.");
                var command = SqlPositionOrderCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session,
                    Guid.NewGuid(), nativeRequested,stageMaterialFamilies:basis.Families);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            _materialsBusy = false;
            _scopedWritePending = false;
            preparing = false;
            if (!Current() || !SelectionCurrent() || !basis.DisclosureCurrent())
                throw new SqlWriteDependencyException("Материалы или выделение изменились. Порядок не отправлен.");
            // The drag loop has already ended here. Only the exact preview
            // and its frozen document still authorize admission. SQL, receipt,
            // undo and authoritative readback all reuse the position-order path.
            await SubmitScopedEstimateAsync(prepared, "Перестановка материалов", "order", "",
                recoveryPositions: source.Roots,
                ownerBeforeAdmission: () => Current() && SelectionCurrent() && basis.DisclosureCurrent(),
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
