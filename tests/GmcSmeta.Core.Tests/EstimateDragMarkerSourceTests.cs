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
        Assert.DoesNotContain("_isKp && IsDragPilot()", gate);
        Assert.Contains("selected.IsSystem && !IsDragPilot()", drag);
        Assert.Contains("ScopedPositionOrderAdmitted", drag);
        Assert.Contains("CanStartScopedPositionTransfer", drag);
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
        var guardStart = drag.IndexOf("private bool ScopedDragOwnerCurrent", StringComparison.Ordinal);
        Assert.True(guardStart >= 0);
        var guard = drag[guardStart..drag.IndexOf("private bool DragPayloadCurrent", StringComparison.Ordinal)];
        Assert.Contains("gesture.Visit == _scopedEstimateVisit", guard);
        Assert.Contains("ReferenceEquals(gesture.Source, EstimateGrid.ItemsSource)", guard);
        Assert.Contains("ReferenceEquals(gesture.Window, Window.GetWindow(this))", guard);
        Assert.Contains("DragSelectionMatches(basis.Selection)", guard);
        Assert.DoesNotContain("ScopedEstimateReady", guard);
        Assert.DoesNotContain("EstimateWriteStateCurrent", guard);
        Assert.Contains("ScopedDragOwnerCurrent(basis) &&", drag);
        Assert.Contains("ownerBeforeAdmission: () => OwnerCurrent()", drag);
        Assert.Contains("(!_inlineStagesOn || ScopedInlinePositionOrderReady)", drag);
        Assert.Contains("ownerBeforeAdmission: ownerBeforeAdmission", structure);
        Assert.Contains("OwnerCurrent() && transferOwner()", drag);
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
        Assert.Contains("allowReparent: ScopedSubsectionReparentReady", drag);
        Assert.Contains("await ApplyScopedOrderAsync(snapshot, selected, step.Preview,", drag);
        Assert.Contains("_dragMarkerLayer?.Remove(_dragMarker)", drag);
        Assert.DoesNotContain("row.BorderThickness =", drag);
        Assert.Contains("IsHitTestVisible = false", marker);
        Assert.Contains("ReferenceEquals(_item, row.Item)", marker);
        Assert.Contains("ScrollContentPresenter", marker);
        Assert.Contains("dc.DrawLine", marker);
        Assert.Contains("RefreshDragMarkerAfterScroll()", layout);
    }
}
