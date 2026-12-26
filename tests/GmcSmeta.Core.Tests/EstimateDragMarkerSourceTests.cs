namespace GmcSmeta.Core.Tests;

public sealed class EstimateDragMarkerSourceTests
{
    [Fact]
    public void OrdinaryScopedPositionDragIsNotLimitedToPilotCatalogs()
    {
        Assert.Contains(GmcSmeta.Core.Db.SqlPositionOrderCommand.FixtureKind,
            GmcSmeta.Core.Db.SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.Contains(GmcSmeta.Core.Db.SqlPositionTransferCommand.FixtureKind,
            GmcSmeta.Core.Db.SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var drag = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.DragDrop.cs"));
        var gate = drag[drag.IndexOf("private bool CanDragEstimate", StringComparison.Ordinal)..
            drag.IndexOf("private IReadOnlyList<EditableEstimateRow> DragRows", StringComparison.Ordinal)];
        Assert.Contains("IsDragPilot() && (CanReorderEstimateRows || CanQueueMovePlacement)", gate);
        Assert.DoesNotContain("private bool CanDragEstimate => _isKp", gate);
        Assert.Contains("ScopedPositionOrderAdmitted", drag);
        Assert.Contains("ScopedPositionTransferContextReady", drag);
        Assert.Contains("CaptureScopedPositionTransferOwner(selected, allowAreaSummary: true)", drag);
    }

    [Fact]
    public void OrdinaryScopedRootSystemDragUsesTheExistingGuardedOrderWriter()
    {
        Assert.Contains(GmcSmeta.Core.Db.SqlSectionOrderCommand.FixtureKind,
            GmcSmeta.Core.Db.SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var drag = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var move = drag.Split("private void EstimateGrid_DragMouseMove(", 2)[1]
            .Split("private bool TryDragTarget(", 2)[0];
        Assert.DoesNotContain("selected.IsSystem && !IsDragPilot()", move);
        Assert.Contains("selected.IsSystem && _scopedReadNonce is null && !IsDragPilot()", move);
        Assert.Contains("ScopedStructureReady(scopedSnapshot, selection, reorder: true)", move);
        Assert.Contains("selected.ParentSystemId is null ? DragKind.RootSystem : DragKind.Subsection", move);

        var drop = drag.Split("private async Task DropScopedOrderAsync(", 2)[1]
            .Split("private void QueueDragPlacement(", 2)[0];
        Assert.Contains("!DragPayloadCurrent(source)", drop);
        Assert.Contains("!ScopedStructureReady(snapshot, selected, reorder: true)", drop);
        Assert.Contains("source.Kind == DragKind.Subsection ? destination.SystemId : null", drop);
        Assert.Contains("ownerBeforeAdmission: () => OwnerCurrent()", drop);
        Assert.Contains("SqlSectionOrderCommand.FixtureKind", drop);
    }

    [Fact]
    public void OrdinaryScopedSubsectionDragUsesItsOwnReparentCommandAndShowsMoneyAsPending()
    {
        var drag = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var target = drag.Split("if (data.Kind == DragKind.Subsection)", 2)[1]
            .Split("// Python:", 2)[0];
        Assert.Contains("movingSection.ParentSystemId != rootSystemId &&", target);
        Assert.Contains("data.ScopedSnapshot is not null && !ScopedSubsectionReparentReady", target);
        Assert.Contains("x.ParentSystemId == rootSystemId", target);

        var drop = drag.Split("private async Task DropScopedOrderAsync(", 2)[1]
            .Split("private void QueueDragPlacement(", 2)[0];
        Assert.Contains("selected[0].ParentSystemId != parent &&", drop);
        Assert.Contains("source.Kind == DragKind.Subsection && ScopedSubsectionReparentReady;", drop);
        Assert.Contains("TryPlanSectionPlacement(snapshot, source.Ids[0], parent,", drop);
        Assert.Contains("destination.AfterId, allowReparent: allowReparent)", drop);
        Assert.Contains("!step.ChangesMoneyOwner || allowReparent", drop);
        Assert.DoesNotContain("IsDragPilot()", target + drop);
        Assert.Contains("moneyPending: step.ChangesMoneyOwner", drop);
        Assert.Contains("ScopedMoveDisplay(snapshot, preview, moneyPending", AppResourceSource.ReadSource("EstimateView.ScopedStructure.cs"));
    }

    [Fact]
    public void OrdinaryContractAndAnnexDragReuseThePickerTransferScopeWithoutEnablingReorder()
    {
        var drag = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var gate = drag.Split("private bool CanDragEstimate", 2)[1]
            .Split("private IReadOnlyList<EditableEstimateRow> DragRows", 2)[0];
        Assert.Contains(": ScopedPositionTransferContextReady(snapshot)", gate);
        Assert.Contains(": _isKp && IsDragPilot() && (CanReorderEstimateRows || CanQueueMovePlacement)", gate);
        Assert.DoesNotContain("=> _isKp &&", gate);
        Assert.Contains("(!_isKp && item.IsSystem)", drag);
        Assert.Contains("(!_isKp && data.Kind != DragKind.Rows)", drag);
        Assert.Contains("if (!_isKp && sameSystem) return false;", drag);

        var route = AppResourceSource.ReadSource("EstimateView.ScopedPositionTransfer.cs");
        Assert.Contains("CaptureScopedPositionTransferOwner(selection, allowAreaSummary) is not", route);
        Assert.Contains("SqlPositionTransferOriginal.SupportsOwner(identity)", route);
        Assert.Contains("await MoveScopedPositionBlockAsync(roots, target, after, selection,", route);
        Assert.Contains("await MoveScopedPositionBlockAsync(source.Ids, destination.SystemId, destination.AfterId, selected,", drag);
    }

    [Fact]
    public void PositionDropOnSystemHeaderShowsThatRowsWillBeInsertedBelowIt()
    {
        var drag = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var target = drag.Split("var targetSystem = (long)on.Source.SystemId;", 2)[1]
            .Split("private void EstimateGrid_DragOver", 2)[0];
        Assert.Contains("if (on.IsSystem) before = false;", target);
        Assert.Contains("else if (!positions.TryGetAnchor(", target);
        Assert.Contains("destination = new DragDestination(targetSystem, anchor,", target);
    }

    [Fact]
    public void SelectedGripDoesNotRebuildSelectionAtTheDragThreshold()
    {
        var drag = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "EstimateView.DragDrop.cs"));
        var down = drag[drag.IndexOf("private void EstimateGrid_DragMouseDown", StringComparison.Ordinal)..
            drag.IndexOf("private void EstimateGrid_DragMouseUp", StringComparison.Ordinal)];
        var move = drag[drag.IndexOf("private void EstimateGrid_DragMouseMove", StringComparison.Ordinal)..
            drag.IndexOf("private bool TryDragTarget(", StringComparison.Ordinal)];
        Assert.Contains("var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();", down);
        Assert.Contains("var selection = gesture.Selection;", move);
        Assert.Contains("!DragSelectionCurrent(selection)", move);
        Assert.DoesNotContain("SelectedItems.Clear()", move);
        Assert.DoesNotContain("SelectedItems.Add(", move);
        Assert.DoesNotContain("new List<EditableEstimateRow> { selected }", move);
        Assert.Contains("gesture.Visit != _scopedEstimateVisit", move);
        Assert.Contains("!ReferenceEquals(gesture.Source, EstimateGrid.ItemsSource)", move);
    }

    [Fact]
    public void ScopedGesturePinsViewAcrossDragLoopAndFifoHandoff()
    {
        var app = AppResourceSource.AppDirectory();
        var drag = File.ReadAllText(Path.Combine(app, "EstimateView.DragDrop.cs"));
        var structure = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedStructure.cs"));
        var guardStart = drag.IndexOf("private bool ScopedDragContextCurrent", StringComparison.Ordinal);
        Assert.True(guardStart >= 0);
        var guard = drag[guardStart..drag.IndexOf("private bool DragPayloadCurrent", StringComparison.Ordinal)];
        Assert.Contains("gesture.Visit == _scopedEstimateVisit", guard);
        Assert.Contains("ReferenceEquals(gesture.Source, EstimateGrid.ItemsSource)", guard);
        Assert.Contains("ReferenceEquals(gesture.Window, Window.GetWindow(this))", guard);
        Assert.Contains("basis.SelectionWatch is { Changed: false }", guard);
        Assert.Contains("ScopedDragContextCurrent(basis) && DragSelectionMatches(basis.Selection)", guard);
        Assert.DoesNotContain("ScopedEstimateReady", guard);
        Assert.DoesNotContain("EstimateWriteStateCurrent", guard);
        Assert.Contains("ScopedDragOwnerCurrent(basis) &&", drag);
        Assert.Contains("ownerBeforeAdmission: () => OwnerCurrent()", drag);
        Assert.Contains("(!_inlineStagesOn || ScopedInlinePositionOrderReady)", drag);
        Assert.Contains("ownerBeforeAdmission: ownerBeforeAdmission", structure);
        Assert.Contains("OwnerCurrent() && transferOwner()", drag);
    }

    [Fact]
    public void HoverLeaseCannotReplaceTheIndependentDropAndFifoAdmission()
    {
        var drag = AppResourceSource.ReadSource("EstimateView.DragDrop.cs");
        var transfer = AppResourceSource.ReadSource("EstimateView.ScopedPositionTransfer.cs");
        var gesture = drag[drag.IndexOf("private void EstimateGrid_DragMouseMove(", StringComparison.Ordinal)..
            drag.IndexOf("private bool TryDragTarget(", StringComparison.Ordinal)];
        var watch = gesture.IndexOf("using var selectionWatch", StringComparison.Ordinal);
        var routed = gesture.IndexOf("DragDrop.DoDragDrop(", StringComparison.Ordinal);
        Assert.True(watch >= 0 && routed > watch);
        Assert.DoesNotContain("selectionWatch.Dispose", gesture);
        Assert.Contains("_items.CollectionChanged += OnItemsChanged", transfer);
        Assert.Contains("_items.CollectionChanged -= OnItemsChanged", transfer);
        var drop = drag[drag.IndexOf("private async void EstimateGrid_Drop(", StringComparison.Ordinal)..
            drag.IndexOf("private void QueueDragPlacement(", StringComparison.Ordinal)];
        var freshTarget = drop.IndexOf("TryDragTarget(e, out var source", StringComparison.Ordinal);
        var exactSelection = drop.IndexOf("!DragSelectionCurrent(basis.Selection)", StringComparison.Ordinal);
        var transferOwner = drop.IndexOf("CaptureScopedPositionTransferOwner(selected, allowAreaSummary: true)", StringComparison.Ordinal);
        var write = drop.IndexOf("await MoveScopedPositionBlockAsync", StringComparison.Ordinal);
        Assert.True(freshTarget >= 0 && exactSelection > freshTarget && transferOwner > exactSelection && write > transferOwner);
        Assert.Contains("ownerCurrent: () => OwnerCurrent() && transferOwner()", drop[write..]);
        Assert.Contains("ScopedPositionOrderBasisCurrent(basis)", drop[write..]);
        var eligibility = transfer[transfer.IndexOf("private bool ScopedPositionTransferContextReady(", StringComparison.Ordinal)..
            transfer.IndexOf("private async Task MoveScopedPositionBlockAsync(", StringComparison.Ordinal)];
        Assert.Contains("SqlPositionTransferCommand.FixtureKind", eligibility);
        Assert.Contains("!snapshot.MoneyFromStages && !_inlineStagesOn", eligibility);
        Assert.Contains("SqlPositionTransferOriginal.SupportsOwner(identity)", eligibility);
        Assert.Contains("ScopedStructureContextReady(snapshot) && ScopedOrderViewReady", eligibility);
        Assert.Contains("CommandSelectionCurrent(selection, allowAreaSummary)", eligibility);
        Assert.Contains("if (!CanStartScopedPositionTransfer(selection, allowAreaSummary)", eligibility);
        var worker = transfer[transfer.IndexOf("private async Task MoveScopedPositionBlockAsync(", StringComparison.Ordinal)..];
        var capture = worker.IndexOf("using var selectionWatch = new ScopedTransferSelectionWatch(EstimateGrid, watchItems: true);", StringComparison.Ordinal);
        var prepare = worker.IndexOf("await Task.Run", StringComparison.Ordinal);
        var admission = worker.IndexOf("ownerBeforeAdmission: OwnerCurrent", StringComparison.Ordinal);
        Assert.True(capture >= 0 && prepare > capture && admission > prepare);
        Assert.Contains("!selectionWatch.Changed && ownerCurrent()", worker[capture..prepare]);
    }

    [Fact]
    public void InsertionIndicatorIsLayoutIndependentAndDropRevalidatesTarget()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.DragDrop.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var drag = File.ReadAllText(Path.Combine(app, "EstimateView.DragDrop.cs"));
        var marker = File.ReadAllText(Path.Combine(app, "EstimateInsertionAdorner.cs"));
        var layout = File.ReadAllText(Path.Combine(app, "EstimateView.ColumnLayout.cs"));
        Assert.Contains("EstimateGrid.InputHitTest(point)", drag);
        Assert.Contains("new Rect(EstimateGrid.RenderSize).Contains(point)", drag);
        Assert.Contains("TryDragTarget(e, out var source", drag);
        Assert.Contains("_scopedCursor?.IsCompletedContinuationOf(basis.Cursor) == true", drag);
        Assert.Contains("basis.Nonce == _scopedReadNonce && basis.Owner == _scopedSession", drag);
        Assert.Contains("basis.Connection == _sqlConnectionString && basis.Identity == _scopedStructureIdentity", drag);
        Assert.Contains("_scopedCursor is { IsPartial: false }", drag);
        Assert.Contains("!DragSelectionCurrent(basis.Selection)", drag);
        Assert.Contains("var selected = basis.Selection;", drag);
        Assert.True(drag.IndexOf("payload = payload with { Scoped = new", StringComparison.Ordinal) <
            drag.IndexOf("DragDrop.DoDragDrop(", StringComparison.Ordinal));
        var structure = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedStructure.cs"));
        Assert.Contains("SqlSectionOrderCommand.SupportsReparentOwner(identity)", structure);
        Assert.Contains("await DropScopedOrderAsync(snapshot, source, destination)", drag);
        Assert.Contains("allowCrossSystem: false", drag);
        Assert.Contains("await ApplyScopedOrderAsync(snapshot, selected, step.Preview,", drag);
        Assert.Contains("ClearDragMarker() => EstimateInsertionAdorner.Clear(ref _dragMarker)", drag);
        Assert.Contains("marker._layer?.Remove(marker)", marker);
        Assert.Contains("marker = null;", marker);
        Assert.DoesNotContain("row.BorderThickness =", drag);
        Assert.Contains("IsHitTestVisible = false", marker);
        Assert.Contains("ReferenceEquals(_item, row.Item)", marker);
        Assert.Contains("ScrollContentPresenter", marker);
        Assert.Contains("dc.DrawLine", marker);
        Assert.Contains("RefreshDragMarkerAfterScroll()", layout);
    }
}
